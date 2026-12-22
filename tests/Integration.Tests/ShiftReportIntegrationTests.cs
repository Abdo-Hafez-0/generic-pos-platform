using CashManagement.Application.Commands;
using CashManagement.Application.Security;
using CashManagement.Contracts.Interfaces;
using CashManagement.Contracts.Models;
using CashManagement.Domain.Enums;
using CustomerAccounts.Application.Commands;
using Customers.Application.Commands;
using Microsoft.Extensions.DependencyInjection;
using POS.Application.Commands;
using POS.Application.Security;
using POS.Contracts.Interfaces;
using POS.Contracts.Models;
using Pricing.Application.Commands;
using Sales.Contracts.Interfaces;
using Users.Application.Commands;
using static Integration.Tests.FailureTestKit;

namespace Integration.Tests;

/// <summary>
/// MISS-17a on the real host and SQLite file: the figures of a shift agree with what was sold, given back, paid in and out; money for customer
/// accounts stays apart; card sales with no shift open are shown by the next shift; and a cashier is never told what the open drawer should hold.
/// </summary>
[Collection(HostCollection.Name)]
public sealed class ShiftReportIntegrationTests
{
    private const string CashierPassword = "till drawer passphrase 42";

    private static async Task<T> Do<T>(IntegrationHost host, Func<IServiceProvider, Task<T>> work)
    {
        using var scope = host.Services.CreateScope();
        return await work(scope.ServiceProvider);
    }

    private static async Task<Guid> SellAsync(IntegrationHost host, Shop shop, decimal quantity, POSPaymentRequest[] parts, decimal? discount = null, Guid? customer = null)
    {
        var (_, cart) = await OpenCartAsync(host.Services, shop, quantity, shop.Sku);
        if (discount is { } off)
            Assert.True((await Do(host, sp => sp.GetRequiredService<IPOSService>().SetLineDiscountAsync(cart, shop.ProductId, POSDiscountKind.Amount, off))).IsSuccess);
        if (customer is { } id)
            Assert.True((await Do(host, sp => sp.GetRequiredService<IPOSService>().SetCustomerAsync(cart, id))).IsSuccess);
        var sale = await Do(host, sp => sp.GetRequiredService<IPOSService>().CheckoutWithPaymentsAsync(cart, parts));
        Assert.True(sale.IsSuccess, sale.ErrorMessage);
        return sale.SaleId;
    }

    private static POSPaymentRequest Cash(decimal amount) => new(POSPaymentMethod.Cash, TenderedAmount: amount, Amount: amount);
    private static POSPaymentRequest Card(decimal amount) => new(POSPaymentMethod.Card, Amount: amount);
    private static POSPaymentRequest Other(decimal amount, string detail) => new(POSPaymentMethod.Other, MethodDetail: detail, Amount: amount);

    private static async Task RefundAsync(IntegrationHost host, Guid saleId, decimal quantity, POSPaymentMethod method)
    {
        var refunded = await Do(host, async sp =>
        {
            var line = (await sp.GetRequiredService<ISalesReader>().GetReturnableAsync(saleId))!.Lines[0];
            return await sp.GetRequiredService<RefundSaleCommandHandler>().HandleAsync(new RefundSaleCommand(saleId, [new RefundLine(line.SaleItemId, quantity, true)], "Changed mind", method));
        });
        Assert.True(refunded.IsSuccess, refunded.IsFailure ? refunded.Error.ToString() : null);
    }

    private static Task<CashSessionResult?> OpenShiftAsync(IntegrationHost host, string drawer = "MAIN")
        => Do(host, sp => sp.GetRequiredService<ICashSessionReader>().GetOpenSessionAsync(drawer));

    private static Task<ShiftReportOutcome> ReportAsync(IntegrationHost host, Guid shift)
        => Do(host, sp => sp.GetRequiredService<IShiftReports>().GetAsync(shift));

    private static async Task MoveAsync(IntegrationHost host, Guid shift, CashMovementKind kind, decimal amount, string reason)
        => Assert.True((await Do(host, sp => sp.GetRequiredService<RecordCashMovementCommandHandler>().HandleAsync(new RecordCashMovementCommand(shift, kind, amount, reason)))).IsSuccess);

    private static async Task SignInCashierAsync(IntegrationHost host)
    {
        var user = await Do(host, sp => sp.GetRequiredService<CreateUserCommandHandler>().HandleAsync(new CreateUserCommand("mona", "Mona")));
        var role = await Do(host, sp => sp.GetRequiredService<CreateRoleCommandHandler>().HandleAsync(new CreateRoleCommand("Cashier")));
        foreach (var capability in new[] { POSCapabilities.ManageSession, POSCapabilities.CreateSale, CashManagementCapabilities.ManageSessions, CashManagementCapabilities.RecordMovement })
            await Do(host, sp => sp.GetRequiredService<GrantPermissionCommandHandler>().HandleAsync(new GrantPermissionCommand(role.Value, capability)));
        await Do(host, sp => sp.GetRequiredService<AssignRoleCommandHandler>().HandleAsync(new AssignRoleCommand(user.Value, role.Value)));
        await Do(host, sp => sp.GetRequiredService<SetUserPasswordCommandHandler>().HandleAsync(new SetUserPasswordCommand(user.Value, CashierPassword, false)));
        var signedIn = await Do(host, sp => sp.GetRequiredService<SignInCommandHandler>().HandleAsync(new SignInCommand("mona", CashierPassword)));
        Assert.True(signedIn.IsSuccess, signedIn.IsFailure ? signedIn.Error.ToString() : null);
    }

    [Fact]
    public async Task A_busy_shift_adds_up_line_by_line_and_the_closed_report_keeps_the_same_figures()
    {
        await using var host = await IntegrationHost.StartAllAsync();
        var cola = await CreateShopAsync(host.Services, "COLA-1", "Cola", salePrice: 2.5m, stock: 100m);          // the drawer opens with 50
        var bread = await CreateShopAsync(host.Services, "BREAD-1", "Bread", salePrice: 11.4m, stock: 100m, warehouseId: cola.WarehouseId);
        Assert.True((await Do(host, sp => sp.GetRequiredService<CreateTaxRateCommandHandler>().HandleAsync(new CreateTaxRateCommand("STD", "Standard VAT", 0.14m)))).IsSuccess);
        var customer = (await Do(host, sp => sp.GetRequiredService<CreateCustomerCommandHandler>().HandleAsync(new CreateCustomerCommand("C-1", "Ahmed Ali")))).Value;
        Assert.True((await Do(host, sp => sp.GetRequiredService<SetCreditTermsCommandHandler>().HandleAsync(new SetCreditTermsCommand(customer, 100m, 30)))).IsSuccess);
        var shift = (await OpenShiftAsync(host))!.SessionId;

        await SellAsync(host, cola, 3m, [Cash(6.5m)], discount: 1m);                                    // 7.50 - 1.00
        var split = await SellAsync(host, bread, 2m, [Card(12.8m), Other(6m, "Bank transfer"), Other(4m, "voucher")]);   // 22.80, tax 2.80
        await SellAsync(host, cola, 2m, [Account(5m)], customer: customer);                             // on the account
        await RefundAsync(host, split, 1m, POSPaymentMethod.Cash);                                      // 11.40 back in cash, tax 1.40
        Assert.True((await Do(host, sp => sp.GetRequiredService<ReceiveAccountPaymentCommandHandler>()
            .HandleAsync(new ReceiveAccountPaymentCommand(customer, 3m, POSPaymentMethod.Cash)))).IsSuccess);
        await MoveAsync(host, shift, CashMovementKind.PayIn, 20m, "more change");
        await MoveAsync(host, shift, CashMovementKind.PayOut, 5m, "milk");

        await SignInCashierAsync(host);
        await SellAsync(host, cola, 4m, [Cash(10m)]);
        await host.SignInAdministratorAsync();

        var soFar = (await ReportAsync(host, shift)).Report!;
        Assert.False(soFar.IsClosed);
        Assert.Equal((null, null), (soFar.Cash.Counted, soFar.Cash.Difference));

        var closed = await Do(host, sp => sp.GetRequiredService<CloseCashSessionCommandHandler>().HandleAsync(new CloseCashSessionCommand(shift, 73m, "x", "short of small change")));
        Assert.True(closed.IsSuccess);
        var report = (await ReportAsync(host, shift)).Report!;

        Assert.True(report.IsClosed);
        Assert.Equal((4, 45.3m, 1m, 44.3m), (report.SaleCount, report.SalesBeforeDiscounts, report.Discounts, report.Sales));
        Assert.Equal((1, 11.4m, 32.9m), (report.RefundCount, report.Refunds, report.NetSales));
        // 6.50 -> 0.80, 22.80 -> 2.80, 5.00 -> 0.61, 10.00 -> 1.23; the refund 1.40
        Assert.Equal((5.44m, 1.4m, 4.04m), (report.SalesTax, report.RefundsTax, report.NetTax));

        Assert.Equal(
        [
            new("Cash", null, 16.5m, 11.4m), new("Card", null, 12.8m, 0m), new("Other", "Bank transfer", 6m, 0m), new("Other", "voucher", 4m, 0m), new("Account", null, 5m, 0m),
        ], report.Methods);
        Assert.Equal(report.Sales, report.Methods.Sum(m => m.Received));                                // every sale is explained
        Assert.Equal(report.Refunds, report.Methods.Sum(m => m.GivenBack));
        Assert.Equal([new("Cash", null, 3m, 0m)], report.AccountMoney);                                 // never among the money for sales

        Assert.Equal([new("admin", 3, 34.3m), new("mona", 1, 10m)], report.Cashiers);
        Assert.Equal([(9m, "Cola", 21.5m), (2m, "Bread", 22.8m)], report.TopProducts.Select(p => (p.Quantity, p.Name, p.Total)));
        Assert.Equal([(true, 20m, "more change", "admin"), (false, 5m, "milk", "admin")], report.PayInsAndOuts.Select(p => (p.IsPayIn, p.Amount, p.Reason, p.RecordedBy)));

        // 50 + 16.50 - 11.40 + 3 + 20 - 5
        Assert.Equal(new ShiftCash(50m, 16.5m, 11.4m, 3m, 0m, 20m, 5m, 73.1m, 73m, -0.1m), report.Cash);
        Assert.Equal("short of small change", report.Notes);
        Assert.True(report.Outside.IsEmpty);

        Assert.Equal((report.Sales, report.Refunds, report.Cash.Expected), (soFar.Sales, soFar.Refunds, soFar.Cash.Expected));
    }

    private static POSPaymentRequest Account(decimal amount) => new(POSPaymentMethod.Account, Amount: amount);

    [Fact]
    public async Task Card_sales_with_no_shift_open_are_shown_by_the_next_shift_and_another_drawer_has_only_its_cash()
    {
        await using var host = await IntegrationHost.StartAllAsync();
        var shop = await CreateShopAsync(host.Services, salePrice: 2.5m, stock: 100m);
        var first = (await OpenShiftAsync(host))!.SessionId;
        await SellAsync(host, shop, 1m, [Cash(2.5m)]);
        await CloseCashDrawerAsync(host.Services);

        var outside = await SellAsync(host, shop, 4m, [Card(10m)]);
        await RefundAsync(host, outside, 1m, POSPaymentMethod.Card);
        await OpenCashDrawerAsync(host.Services);
        var second = (await OpenShiftAsync(host))!.SessionId;
        await SellAsync(host, shop, 2m, [Card(5m)]);

        var report = (await ReportAsync(host, second)).Report!;
        Assert.Equal((1, 5m, 0), (report.SaleCount, report.Sales, report.RefundCount));
        Assert.Equal(new ShiftOutside(1, 10m, 1, 2.5m), report.Outside);
        var before = (await ReportAsync(host, first)).Report!;                                          // the closed one is not touched by what came later
        Assert.Equal((1, 2.5m, true), (before.SaleCount, before.Sales, before.Outside.IsEmpty));

        await OpenCashDrawerAsync(host.Services, "SAFE", 500m);
        var safe = (await ReportAsync(host, (await OpenShiftAsync(host, "SAFE"))!.SessionId)).Report!;
        Assert.Equal((false, 0, 500m), (safe.HasSales, safe.SaleCount, safe.Cash.Expected));
        Assert.Empty(safe.Methods);
    }

    [Fact]
    public async Task A_cashier_reads_a_closed_shift_but_neither_the_open_one_nor_what_the_drawer_holds()
    {
        await using var host = await IntegrationHost.StartAllAsync();
        var shop = await CreateShopAsync(host.Services, salePrice: 80m, stock: 100m);                   // the drawer opens with 50
        var byCard = await SellAsync(host, shop, 1m, [Card(80m)]);
        await SignInCashierAsync(host);
        var shift = (await OpenShiftAsync(host))!.SessionId;

        var open = await ReportAsync(host, shift);
        Assert.False(open.IsSuccess);
        Assert.Equal(Platform.Application.Abstractions.Authorization.SecurityErrors.ForbiddenCode, open.ErrorCode);

        var refused = await Do(host, async sp =>
        {
            var line = (await sp.GetRequiredService<ISalesReader>().GetReturnableAsync(byCard))!.Lines[0];
            return await sp.GetRequiredService<RefundSaleCommandHandler>().HandleAsync(new RefundSaleCommand(byCard, [new RefundLine(line.SaleItemId, 1m, true)], "x", POSPaymentMethod.Cash));
        });
        Assert.Equal("POS.Refund.NotEnoughCash", refused.Error.Code);
        Assert.Equal("The drawer holds less than the refund of 80.00. Nothing was saved.", refused.Error.Description);

        Assert.True((await Do(host, sp => sp.GetRequiredService<CloseCashSessionCommandHandler>().HandleAsync(new CloseCashSessionCommand(shift, 49m, "x")))).IsSuccess);
        var closed = (await ReportAsync(host, shift)).Report!;
        Assert.Equal((50m, -1m), (closed.Cash.Expected, closed.Cash.Difference));

        Assert.Equal("POS.ShiftReport.ShiftNotFound", (await ReportAsync(host, Guid.NewGuid())).ErrorCode);
    }
}
