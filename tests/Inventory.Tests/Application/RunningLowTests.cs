using Catalog.Contracts.Models;
using Inventory.Application.Commands;
using Inventory.Application.Queries;
using Inventory.Application.Security;
using Inventory.Contracts.Interfaces;
using Microsoft.Extensions.DependencyInjection;
using Tests.Common.Security;

namespace Inventory.Tests.Application;

/// <summary>MISS-14c: "Running low" - a reorder level per product, the shop-wide number for the rest, per warehouse, least left first.</summary>
public sealed class RunningLowTests
{
    private static async Task<Guid> WarehouseAsync(IServiceProvider sp, string code)
        => (await sp.GetRequiredService<CreateWarehouseCommandHandler>().HandleAsync(new CreateWarehouseCommand("Shop " + code, code))).Value;

    private static async Task StockAsync(IServiceProvider sp, Guid product, Guid warehouse, decimal quantity)
        => Assert.True((await sp.GetRequiredService<AddStockCommandHandler>().HandleAsync(new AddStockCommand(product, warehouse, quantity))).IsSuccess);

    [Fact]
    public async Task Products_at_or_under_their_level_are_listed_per_warehouse_least_left_first()
    {
        var lookup = new StubProductLookup();
        var (cola, water, rice, soap) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        lookup.Register(cola, "COLA", "Cola");                           // the shop-wide number (5)
        lookup.Register(water, "WATER", "Water", reorderLevel: 20m);     // its own level
        lookup.Register(rice, "RICE", "Rice", reorderLevel: 2m);
        lookup.Register(soap, "SOAP", "Soap", status: ProductStatusContract.Inactive);
        await using var db = await InventoryTestDatabase.CreateAsync(lookup);
        using var scope = db.CreateScope();
        var sp = scope.ServiceProvider;
        var (main, back) = (await WarehouseAsync(sp, "MAIN"), await WarehouseAsync(sp, "BACK"));
        await StockAsync(sp, cola, main, 5m);     // at the shop-wide number
        await StockAsync(sp, cola, back, 6m);     // above it
        await StockAsync(sp, water, main, 12m);   // under its own level
        await StockAsync(sp, rice, main, 3m);     // above its own level
        await StockAsync(sp, soap, main, 1m);     // inactive: not reordered

        var all = (await sp.GetRequiredService<GetRunningLowQueryHandler>().HandleAsync(new GetRunningLowQuery())).Value;

        Assert.Equal(5m, all.ShopWideLevel);
        Assert.Equal([("WATER", 12m, 20m, true), ("COLA", 5m, 5m, false)], all.Items.Select(i => (i.Sku, i.OnHand, i.Level, i.OwnLevel)));
        Assert.All(all.Items, i => Assert.Equal(main, i.WarehouseId));
        Assert.Empty((await sp.GetRequiredService<GetRunningLowQueryHandler>().HandleAsync(new GetRunningLowQuery(back))).Value.Items);
    }

    [Fact]
    public async Task The_shop_wide_number_is_changed_by_those_who_may_adjust_stock_and_read_by_the_till()
    {
        var lookup = new StubProductLookup();
        var cola = Guid.NewGuid();
        lookup.Register(cola, "COLA", "Cola");
        await using var db = await InventoryTestDatabase.CreateAsync(lookup);
        using var scope = db.CreateScope();
        var sp = scope.ServiceProvider;
        await StockAsync(sp, cola, await WarehouseAsync(sp, "MAIN"), 8m);

        Assert.Equal(5m, await sp.GetRequiredService<IInventoryReader>().GetRunningLowDefaultAsync());
        Assert.Empty((await sp.GetRequiredService<GetRunningLowQueryHandler>().HandleAsync(new GetRunningLowQuery())).Value.Items);

        Assert.True((await sp.GetRequiredService<SetRunningLowDefaultCommandHandler>().HandleAsync(new SetRunningLowDefaultCommand(10m))).IsSuccess);
        Assert.Equal("Inventory.Settings.RunningLowNegative", (await sp.GetRequiredService<SetRunningLowDefaultCommandHandler>().HandleAsync(new SetRunningLowDefaultCommand(-1m))).Error.Code);

        Assert.Equal(10m, await sp.GetRequiredService<IInventoryReader>().GetRunningLowDefaultAsync());
        Assert.Single((await sp.GetRequiredService<GetRunningLowQueryHandler>().HandleAsync(new GetRunningLowQuery())).Value.Items);
    }

    [Fact]
    public async Task Changing_the_shop_wide_number_needs_adjust_stock()
    {
        await using var db = await InventoryTestDatabase.CreateAsync(authorization: new ScriptedAuthorizationService(InventoryCapabilities.ReceiveStock));
        using var scope = db.CreateScope();

        Assert.True((await scope.ServiceProvider.GetRequiredService<SetRunningLowDefaultCommandHandler>().HandleAsync(new SetRunningLowDefaultCommand(3m))).IsFailure);
    }
}
