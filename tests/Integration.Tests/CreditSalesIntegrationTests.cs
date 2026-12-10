using CashManagement.Contracts.Interfaces;
using CustomerAccounts.Application.Commands;
using CustomerAccounts.Contracts.Interfaces;
using Customers.Application.Commands;
using Microsoft.Extensions.DependencyInjection;
using POS.Application.Commands;
using POS.Application.Security;
using POS.Contracts.Interfaces;
using POS.Contracts.Models;
using Users.Application.Commands;
using static Integration.Tests.FailureTestKit;

namespace Integration.Tests;

/// <summary>
/// MISS-12b on the real host and SQLite file: a sale (or its rest) goes on the attached customer's account in the checkout's transaction,
/// within their limit and only for someone allowed to sell on credit (the money in their favour needs no permission); a payment towards the
/// account goes into the drawer; a return of a credit sale lowers what is owed first, and "Keep on account" keeps the whole refund on it.
/// </summary>
[Collection(HostCollection.Name)]
public sealed class CreditSalesIntegrationTests
{
    private const string CashierPassword = "till drawer passphrase 42";

    private static async Task<T> InScopeAsync<T>(IServiceProvider services, Func<IServiceProvider, Task<T>> work)
    {
        using var scope = services.CreateScope();
        return await work(scope.ServiceProvider);
    }

    private static async Task<Guid> CustomerAsync(IntegrationHost host, decimal limit, string code = "C-1")
    {
        var created = await InScopeAsync(host.Services, sp => sp.GetRequiredService<CreateCustomerCommandHandler>().HandleAsync(new CreateCustomerCommand(code, "Ahmed Ali")));
        Assert.True(created.IsSuccess, created.IsFailure ? created.Error.ToString() : null);
        if (limit > 0m)
        {
            var terms = await InScopeAsync(host.Services, sp => sp.GetRequiredService<SetCreditTermsCommandHandler>().HandleAsync(new SetCreditTermsCommand(created.Value, limit, 30)));
            Assert.True(terms.IsSuccess, terms.IsFailure ? terms.Error.ToString() : null);
        }

        return created.Value;
    }

    /// <summary>A cart with <paramref name="quantity"/> of the shop's product (2.50 each), the customer attached.</summary>
    private static async Task<Guid> CartForAsync(IntegrationHost host, Shop shop, Guid? customerId, decimal quantity)
    {
        var (_, cartId) = await OpenCartAsync(host.Services, shop, quantity);
        if (customerId is { } id)
        {
            var set = await InScopeAsync(host.Services, sp => sp.GetRequiredService<IPOSService>().SetCustomerAsync(cartId, id));
            Assert.True(set.IsSuccess, set.ErrorMessage);
        }

        return cartId;
    }

    private static Task<POSCheckoutResult> PayAsync(IntegrationHost host, Guid cartId, params POSPaymentRequest[] parts)
        => InScopeAsync(host.Services, sp => sp.GetRequiredService<IPOSService>().CheckoutWithPaymentsAsync(cartId, parts));

    private static POSPaymentRequest OnAccount(decimal amount) => new(POSPaymentMethod.Account, Amount: amount);

    private static Task<POSCustomerAccount?> AccountAsync(IntegrationHost host, Guid customerId)
        => InScopeAsync(host.Services, sp => sp.GetRequiredService<IPOSReader>().GetCustomerAccountAsync(customerId));

    private static async Task<decimal> DrawerAsync(IntegrationHost host)
        => (await InScopeAsync(host.Services, sp => sp.GetRequiredService<ICashSessionReader>().GetOpenSessionAsync("MAIN")))!.Balance;

    /// <summary>Signs in a cashier who may sell and hold a till, plus <paramref name="extra"/> permissions.</summary>
    private static async Task SignInCashierAsync(IntegrationHost host, params string[] extra)
    {
        var cashier = await InScopeAsync(host.Services, sp => sp.GetRequiredService<CreateUserCommandHandler>().HandleAsync(new CreateUserCommand("cashier", "Cashier")));
        var role = await InScopeAsync(host.Services, sp => sp.GetRequiredService<CreateRoleCommandHandler>().HandleAsync(new CreateRoleCommand("Cashier")));
        foreach (var capability in new[] { POSCapabilities.ManageSession, POSCapabilities.CreateSale }.Concat(extra))
            await InScopeAsync(host.Services, sp => sp.GetRequiredService<GrantPermissionCommandHandler>().HandleAsync(new GrantPermissionCommand(role.Value, capability)));
        await InScopeAsync(host.Services, sp => sp.GetRequiredService<AssignRoleCommandHandler>().HandleAsync(new AssignRoleCommand(cashier.Value, role.Value)));
        await InScopeAsync(host.Services, sp => sp.GetRequiredService<SetUserPasswordCommandHandler>().HandleAsync(new SetUserPasswordCommand(cashier.Value, CashierPassword, false)));
        var signedIn = await InScopeAsync(host.Services, sp => sp.GetRequiredService<SignInCommandHandler>().HandleAsync(new SignInCommand("cashier", CashierPassword)));
        Assert.True(signedIn.IsSuccess, signedIn.IsFailure ? signedIn.Error.ToString() : null);
    }

    [Fact]
    public async Task The_rest_of_a_sale_goes_on_the_account_with_the_cash_part_in_the_drawer_and_the_payments_say_how()
    {
        await using var host = await IntegrationHost.StartAllAsync();
        var shop = await CreateShopAsync(host.Services, salePrice: 2.5m, stock: 10m);   // the drawer opens with 50
        var customer = await CustomerAsync(host, limit: 100m);
        var cartId = await CartForAsync(host, shop, customer, 4m);                       // 10.00

        var sale = await PayAsync(host, cartId, new POSPaymentRequest(POSPaymentMethod.Cash, TenderedAmount: 3m, Amount: 3m), OnAccount(7m));

        Assert.True(sale.IsSuccess, sale.ErrorMessage);
        Assert.Equal((7m, 7m), (sale.OnAccount, sale.AccountBalanceAfter));
        var account = await AccountAsync(host, customer);
        Assert.Equal((7m, 93m, false), (account!.Balance, account.Available, account.IsOverdue));
        Assert.Equal(53m, await DrawerAsync(host));                                       // only the cash part
        Assert.Equal(1, await CountAsync(host, "pay_Payments", "Method = 4 AND ReferenceType = 'sale'"));   // "Account": how it was paid
        Assert.Equal(1, await CountAsync(host, "cacc_Entries", "Kind = 2"));
        Assert.Equal(7m, Convert.ToDecimal(await ScalarAsync(host, "SELECT OnAccount FROM sal_Sales"), System.Globalization.CultureInfo.InvariantCulture));   // MISS-12c: Sales keeps it
    }

    [Fact]
    public async Task Without_a_limit_or_a_customer_nothing_goes_on_an_account_and_nothing_is_saved()
    {
        await using var host = await IntegrationHost.StartAllAsync();
        var shop = await CreateShopAsync(host.Services, salePrice: 2.5m, stock: 10m);
        var noCredit = await CustomerAsync(host, limit: 0m);

        var refused = await PayAsync(host, await CartForAsync(host, shop, noCredit, 1m), OnAccount(2.5m));
        Assert.Equal("POS.Checkout.NoCredit", refused.ErrorCode);

        var nobody = await PayAsync(host, await CartForAsync(host, shop, null, 1m), OnAccount(2.5m));
        Assert.Equal("POS.Checkout.AccountNeedsCustomer", nobody.ErrorCode);

        var twice = await PayAsync(host, await CartForAsync(host, shop, noCredit, 2m), OnAccount(2.5m), OnAccount(2.5m));
        Assert.Equal("POS.Checkout.OneAccountPart", twice.ErrorCode);

        Assert.Equal(0, await CountAsync(host, "sal_Sales"));
        Assert.Equal(0, await CountAsync(host, "cacc_Entries"));
        Assert.Equal(10m, await OnHandAsync(host, shop.ProductId));
    }

    [Fact]
    public async Task Going_over_the_limit_needs_its_own_permission_and_selling_on_credit_needs_one_too()
    {
        await using var host = await IntegrationHost.StartAllAsync();
        var shop = await CreateShopAsync(host.Services, salePrice: 2.5m, stock: 20m);
        var customer = await CustomerAsync(host, limit: 10m);
        await SignInCashierAsync(host, POSCapabilities.SellOnCredit);

        Assert.True((await PayAsync(host, await CartForAsync(host, shop, customer, 2m), OnAccount(5m))).IsSuccess);
        var over = await PayAsync(host, await CartForAsync(host, shop, customer, 4m), OnAccount(10m));   // 15 of 10
        Assert.Equal("POS.Checkout.OverLimit", over.ErrorCode);
        Assert.Contains("5.00 is available", over.ErrorMessage);

        await host.SignInAdministratorAsync();                                           // the administrator may go over
        var allowed = await PayAsync(host, await CartForAsync(host, shop, customer, 4m), OnAccount(10m));
        Assert.True(allowed.IsSuccess, allowed.ErrorMessage);
        Assert.Equal(15m, (await AccountAsync(host, customer))!.Balance);
    }

    [Fact]
    public async Task Money_paid_in_is_spent_from_the_account_without_the_credit_permission_and_cash_payments_go_into_the_drawer()
    {
        await using var host = await IntegrationHost.StartAllAsync();
        var shop = await CreateShopAsync(host.Services, salePrice: 2.5m, stock: 10m);
        var customer = await CustomerAsync(host, limit: 0m);
        await SignInCashierAsync(host);                                                  // may sell, may not sell on credit

        var deposit = await InScopeAsync(host.Services, sp => sp.GetRequiredService<IPOSService>()
            .ReceiveAccountPaymentAsync(customer, 6m, POSPaymentMethod.Cash, note: "deposit"));
        Assert.True(deposit.IsSuccess, deposit.ErrorMessage);
        Assert.Equal(-6m, deposit.BalanceAfter);
        Assert.Equal(56m, await DrawerAsync(host));
        Assert.Equal(1, await CountAsync(host, "cash_Movements", "Kind = 5"));
        Assert.Equal(1, await CountAsync(host, "pay_Payments", "ReferenceType = 'account-payment' AND Direction = 1"));

        var fromAccount = await PayAsync(host, await CartForAsync(host, shop, customer, 2m), OnAccount(5m));
        Assert.True(fromAccount.IsSuccess, fromAccount.ErrorMessage);
        Assert.Equal(-1m, fromAccount.AccountBalanceAfter);

        var credit = await PayAsync(host, await CartForAsync(host, shop, customer, 2m), OnAccount(5m));   // 1.00 left in their favour
        Assert.Equal("Security.Forbidden", credit.ErrorCode);
        Assert.Equal(-1m, (await AccountAsync(host, customer))!.Balance);
    }

    [Fact]
    public async Task A_cash_payment_needs_an_open_drawer_and_a_refused_payment_saves_nothing()
    {
        await using var host = await IntegrationHost.StartAllAsync();
        await CreateShopAsync(host.Services);
        var customer = await CustomerAsync(host, limit: 50m);
        await CloseCashDrawerAsync(host.Services);

        var refused = await InScopeAsync(host.Services, sp => sp.GetRequiredService<IPOSService>().ReceiveAccountPaymentAsync(customer, 5m, POSPaymentMethod.Cash));
        Assert.Equal("POS.AccountPayment.CashDrawerNotOpen", refused.ErrorCode);
        Assert.Equal(0, await CountAsync(host, "pay_Payments"));
        Assert.Equal(0, await CountAsync(host, "cacc_Entries"));

        var byCard = await InScopeAsync(host.Services, sp => sp.GetRequiredService<IPOSService>().ReceiveAccountPaymentAsync(customer, 5m, POSPaymentMethod.Card));
        Assert.True(byCard.IsSuccess, byCard.ErrorMessage);
        Assert.StartsWith("P-", byCard.ReceiptNumber);
        Assert.Equal("POS.AccountPayment.MethodInvalid",
            (await InScopeAsync(host.Services, sp => sp.GetRequiredService<IPOSService>().ReceiveAccountPaymentAsync(customer, 5m, POSPaymentMethod.Account))).ErrorCode);
    }

    [Fact]
    public async Task A_return_of_a_credit_sale_lowers_what_is_owed_first_and_only_the_paid_part_goes_back_in_cash()
    {
        await using var host = await IntegrationHost.StartAllAsync();
        var shop = await CreateShopAsync(host.Services, salePrice: 2.5m, stock: 10m);
        var customer = await CustomerAsync(host, limit: 100m);
        var sale = await PayAsync(host, await CartForAsync(host, shop, customer, 4m),     // 10.00: 3.00 cash, 7.00 on account
            new POSPaymentRequest(POSPaymentMethod.Cash, TenderedAmount: 3m, Amount: 3m), OnAccount(7m));
        Assert.True(sale.IsSuccess, sale.ErrorMessage);

        var returnable = await InScopeAsync(host.Services, sp => sp.GetRequiredService<IPOSReader>().GetReturnableSaleAsync(sale.SaleId));
        Assert.Equal((customer, 7m, true), (returnable!.CustomerId, returnable.AccountPart, returnable.CanKeepOnAccount));
        var line = Assert.Single(returnable.Lines);
        var drawer = await DrawerAsync(host);

        var all = await InScopeAsync(host.Services, sp => sp.GetRequiredService<IPOSService>().RefundSaleAsync(sale.SaleId,
            [new POSRefundLineRequest(line.SaleItemId, 4m)], "Wrong size", POSPaymentMethod.Cash));

        Assert.True(all.IsSuccess, all.ErrorMessage);
        Assert.Equal((10m, 7m, 0m), (all.RefundTotal, all.ToAccount, all.AccountBalanceAfter));
        Assert.Equal(drawer - 3m, await DrawerAsync(host));                              // only the 3.00 paid in cash
        Assert.Equal(0m, (await AccountAsync(host, customer))!.Balance);
        Assert.Equal(1, await CountAsync(host, "pay_Payments", "Direction = 2 AND Method = 4"));
        Assert.Equal(1, await CountAsync(host, "pay_Payments", "Direction = 2 AND Method = 1"));
        Assert.Equal(7m, Convert.ToDecimal(await ScalarAsync(host, "SELECT ToAccount FROM sal_Returns"), System.Globalization.CultureInfo.InvariantCulture));   // MISS-12c
    }

    [Fact]
    public async Task Keep_on_account_puts_the_whole_refund_on_the_account_and_no_cash_moves()
    {
        await using var host = await IntegrationHost.StartAllAsync();
        var shop = await CreateShopAsync(host.Services, salePrice: 2.5m, stock: 10m);
        var customer = await CustomerAsync(host, limit: 0m);
        var cartId = await CartForAsync(host, shop, customer, 2m);
        var sale = await CheckoutAsync(host.Services, cartId, tendered: 5m);             // paid in cash, to the customer
        Assert.True(sale.IsSuccess, sale.ErrorMessage);
        var line = (await InScopeAsync(host.Services, sp => sp.GetRequiredService<IPOSReader>().GetReturnableSaleAsync(sale.SaleId)))!.Lines[0];
        var drawer = await DrawerAsync(host);

        var kept = await InScopeAsync(host.Services, sp => sp.GetRequiredService<IPOSService>().RefundSaleAsync(sale.SaleId,
            [new POSRefundLineRequest(line.SaleItemId, 1m)], "Store credit", POSPaymentMethod.Account));

        Assert.True(kept.IsSuccess, kept.ErrorMessage);
        Assert.Equal((2.5m, 2.5m, -2.5m), (kept.RefundTotal, kept.ToAccount, kept.AccountBalanceAfter));
        Assert.Equal(drawer, await DrawerAsync(host));
        Assert.Equal(2.5m, (await AccountAsync(host, customer))!.InFavour);

        // a sale made to nobody cannot keep its refund on an account
        var anonymous = await CheckoutAsync(host.Services, await CartForAsync(host, shop, null, 1m), tendered: 5m);
        var anonymousLine = (await InScopeAsync(host.Services, sp => sp.GetRequiredService<IPOSReader>().GetReturnableSaleAsync(anonymous.SaleId)))!.Lines[0];
        var refused = await InScopeAsync(host.Services, sp => sp.GetRequiredService<IPOSService>().RefundSaleAsync(anonymous.SaleId,
            [new POSRefundLineRequest(anonymousLine.SaleItemId, 1m)], "Store credit", POSPaymentMethod.Account));
        Assert.Equal("POS.Refund.AccountNeedsCustomer", refused.ErrorCode);
    }

    [Fact]
    public async Task The_till_reads_the_account_line_through_its_own_contract()
    {
        await using var host = await IntegrationHost.StartAllAsync();
        var customer = await CustomerAsync(host, limit: 500m);
        Assert.True((await InScopeAsync(host.Services, sp => sp.GetRequiredService<SetOpeningBalanceCommandHandler>()
            .HandleAsync(new SetOpeningBalanceCommand(customer, 120m, "from the notebook")))).IsSuccess);

        var account = await AccountAsync(host, customer);

        Assert.Equal((500m, 120m, 380m, 0m), (account!.CreditLimit, account.Balance, account.Available, account.InFavour));
        Assert.Equal(120m, account.Owes);
        Assert.Equal(120m, (await InScopeAsync(host.Services, sp => sp.GetRequiredService<ICustomerAccountReader>().GetAccountAsync(customer))).Balance);
    }
}
