using Accounting.Application.Commands;
using Accounting.Application.Queries;
using Accounting.Contracts.Models;
using CashManagement.Contracts.Interfaces;
using Inventory.Contracts.Interfaces;
using Microsoft.Extensions.DependencyInjection;
using Purchasing.Application.Commands;
using Purchasing.Contracts.Interfaces;
using Suppliers.Application.Commands;
using static Integration.Tests.FailureTestKit;

namespace Integration.Tests;

/// <summary>
/// MISS-13c on the real host and SQLite file: receiving a purchase order puts its value on the supplier's account in the receiving
/// transaction (a failure there leaves nothing received), a return takes it off, and a cash payment leaves the drawer with it.
/// </summary>
[Collection(HostCollection.Name)]
public sealed class SupplierAccountsIntegrationTests
{
    private static async Task<T> InScopeAsync<T>(IServiceProvider services, Func<IServiceProvider, Task<T>> work)
    {
        using var scope = services.CreateScope();
        return await work(scope.ServiceProvider);
    }

    /// <summary>A submitted order of 20 x 1.25 of the shop's product from a new supplier.</summary>
    private static Task<(Guid Supplier, Guid Order)> OrderAsync(IntegrationHost host, Shop shop) => InScopeAsync(host.Services, async sp =>
    {
        var supplier = await sp.GetRequiredService<CreateSupplierCommandHandler>().HandleAsync(new CreateSupplierCommand("SUP-1", "Acme Supplies"));
        var order = await sp.GetRequiredService<CreatePurchaseOrderCommandHandler>().HandleAsync(new CreatePurchaseOrderCommand(supplier.Value));
        Assert.True((await sp.GetRequiredService<AddPurchaseOrderLineCommandHandler>().HandleAsync(new AddPurchaseOrderLineCommand(order.Value, shop.Sku, 20m, 1.25m))).IsSuccess);
        Assert.True((await sp.GetRequiredService<SubmitPurchaseOrderCommandHandler>().HandleAsync(new SubmitPurchaseOrderCommand(order.Value))).IsSuccess);
        return (supplier.Value, order.Value);
    });

    private static Task<Platform.Core.Results.Result<int>> ReceiveAsync(IntegrationHost host, Guid order, Shop shop)
        => InScopeAsync(host.Services, sp => sp.GetRequiredService<ReceivePurchaseOrderCommandHandler>().HandleAsync(new ReceivePurchaseOrderCommand(order, shop.WarehouseId)));

    private static async Task<decimal> OwedAsync(IntegrationHost host, Guid supplier)
    {
        var rows = await InScopeAsync(host.Services, sp => sp.GetRequiredService<ListSupplierAccountRowsQueryHandler>().HandleAsync(new ListSupplierAccountRowsQuery(SupplierIds: [supplier])));
        Assert.True(rows.IsSuccess, rows.IsFailure ? rows.Error.ToString() : null);
        return Assert.Single(rows.Value).Account.Balance;
    }

    [Fact]
    public async Task A_delivery_is_owed_a_return_comes_off_and_a_cash_payment_leaves_the_drawer()
    {
        await using var host = await IntegrationHost.StartAllAsync();
        var shop = await CreateShopAsync(host.Services);   // the drawer MAIN is open with 50
        await OpenCashDrawerAsync(host.Services, openingFloat: 50m);
        var (supplier, order) = await OrderAsync(host, shop);

        Assert.True((await ReceiveAsync(host, order, shop)).IsSuccess);
        Assert.Equal(25m, await OwedAsync(host, supplier));

        var line = (await InScopeAsync(host.Services, sp => sp.GetRequiredService<IPurchaseOrderReader>().GetAsync(order)))!.Lines[0].LineId;
        var returned = await InScopeAsync(host.Services, sp => sp.GetRequiredService<ReturnToSupplierCommandHandler>()
            .HandleAsync(new ReturnToSupplierCommand(order, "Damaged", [new ReturnLineQuantity(line, 4m)])));
        Assert.True(returned.IsSuccess, returned.IsFailure ? returned.Error.ToString() : null);
        Assert.Equal(20m, await OwedAsync(host, supplier));

        var paid = await InScopeAsync(host.Services, sp => sp.GetRequiredService<SupplierAccountCommandsHandler>()
            .HandleAsync(new PaySupplierCommand(supplier, 15m, AccountingPaymentMethodContract.Cash, "Invoice 77")));
        Assert.True(paid.IsSuccess, paid.IsFailure ? paid.Error.ToString() : null);
        Assert.Equal(5m, await OwedAsync(host, supplier));
        var drawer = await InScopeAsync(host.Services, sp => sp.GetRequiredService<ICashSessionReader>().GetOpenSessionAsync("MAIN"));
        Assert.Equal(35m, drawer!.Balance);
        Assert.Equal(3L, await CountAsync(host, "acct_SupplierEntries"));
    }

    [Fact]
    public async Task When_the_supplier_account_cannot_be_written_nothing_of_the_delivery_is_received()
    {
        await using var host = await IntegrationHost.StartAllAsync();
        var shop = await CreateShopAsync(host.Services);
        var (supplier, order) = await OrderAsync(host, shop);
        var stockBefore = await OnHandAsync(host, shop.ProductId);

        await using (await FailInsertsAsync(host, "acct_SupplierEntries"))
        {
            // the database refuses the entry: the transaction is rolled back (the exception reaches the screen's runner as a plain failure)
            await Assert.ThrowsAnyAsync<Exception>(() => ReceiveAsync(host, order, shop));
        }

        Assert.Equal(stockBefore, await OnHandAsync(host, shop.ProductId));
        Assert.Equal(0L, await CountAsync(host, "acct_SupplierEntries"));
        Assert.Equal(0m, await OwedAsync(host, supplier));

        Assert.True((await ReceiveAsync(host, order, shop)).IsSuccess);   // and it can be received afterwards
        Assert.Equal(25m, await OwedAsync(host, supplier));
        Assert.Equal(stockBefore + 20m, await OnHandAsync(host, shop.ProductId));
    }
}
