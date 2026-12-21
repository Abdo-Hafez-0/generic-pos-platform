using Catalog.Application.Commands;
using Catalog.Application.Queries;
using Catalog.Contracts.Interfaces;
using Microsoft.Extensions.DependencyInjection;

namespace Catalog.Tests.Application;

/// <summary>MISS-14c: a product's own reorder level - kept with the product, read by other modules, cleared back to the shop-wide number.</summary>
public sealed class ReorderLevelTests
{
    [Fact]
    public async Task The_reorder_level_is_set_read_through_the_contract_and_cleared()
    {
        await using var db = await CatalogTestDatabase.CreateAsync();
        using var scope = db.CreateScope();
        var sp = scope.ServiceProvider;
        var category = (await sp.GetRequiredService<CreateCategoryCommandHandler>().HandleAsync(new CreateCategoryCommand("Drinks"))).Value.Value;
        var unit = (await sp.GetRequiredService<CreateUnitCommandHandler>().HandleAsync(new CreateUnitCommand("Piece", "pc"))).Value.Value;
        var cola = (await sp.GetRequiredService<CreateProductCommandHandler>().HandleAsync(new CreateProductCommand("COLA-1", "Cola", category, unit, 2.5m))).Value.Value;
        var set = sp.GetRequiredService<SetReorderLevelCommandHandler>();

        Assert.Null((await sp.GetRequiredService<IProductLookup>().FindByIdAsync(cola))!.ReorderLevel);   // the shop-wide number

        Assert.True((await set.HandleAsync(new SetReorderLevelCommand(cola, 12m))).IsSuccess);
        Assert.Equal(12m, (await sp.GetRequiredService<IProductLookup>().FindByIdAsync(cola))!.ReorderLevel);
        Assert.Equal(12m, (await sp.GetRequiredService<GetProductByIdQueryHandler>().HandleAsync(new GetProductByIdQuery(cola))).Value.ReorderLevel);

        Assert.Equal("Catalog.Product.ReorderLevelNegative", (await set.HandleAsync(new SetReorderLevelCommand(cola, -1m))).Error.Code);
        Assert.Equal("Catalog.Product.ReorderLevelDecimals", (await set.HandleAsync(new SetReorderLevelCommand(cola, 1.2345m))).Error.Code);
        Assert.Equal("Catalog.Product.NotFound", (await set.HandleAsync(new SetReorderLevelCommand(Guid.NewGuid(), 1m))).Error.Code);

        Assert.True((await set.HandleAsync(new SetReorderLevelCommand(cola, null))).IsSuccess);
        Assert.Null((await sp.GetRequiredService<IProductLookup>().FindByIdAsync(cola))!.ReorderLevel);
    }
}
