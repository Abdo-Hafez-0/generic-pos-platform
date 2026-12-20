using Microsoft.Extensions.DependencyInjection;
using Sales.Contracts.Interfaces;

namespace Sales.Tests.Contracts;

/// <summary>MISS-14b: the products in the most completed sales of a period - how many sales had them, not the quantity.</summary>
public sealed class TopSellersTests : IAsyncLifetime
{
    private readonly StubProductLookup _products = new();
    private SalesTestDatabase _db = null!;

    public async Task InitializeAsync() => _db = await SalesTestDatabase.CreateAsync(_products);
    public async Task DisposeAsync() => await _db.DisposeAsync();

    private async Task SellAsync(bool complete, params (Guid Product, decimal Qty)[] lines)
    {
        using var scope = _db.CreateScope();
        var sales = scope.ServiceProvider.GetRequiredService<ISalesService>();
        var sale = await sales.CreateSaleAsync();
        foreach (var (product, qty) in lines)
            Assert.True((await sales.AddItemAsync(sale.SaleId, product, qty, unitPrice: 2m)).IsSuccess);
        if (!complete) return;
        Assert.True((await sales.ConfirmSaleAsync(sale.SaleId)).IsSuccess);
        Assert.True((await sales.CompleteSaleAsync(sale.SaleId)).IsSuccess);
    }

    private Guid Product(string sku)
    {
        var id = Guid.NewGuid();
        _products.Register(id, sku: sku);
        return id;
    }

    [Fact(DisplayName = "Top sellers (MISS-14b): counted by sales, not quantity; drafts and other periods left out; at most the count asked")]
    public async Task CountedBySales_MostFirst()
    {
        var (cola, water, bread, milk) = (Product("COLA"), Product("WATER"), Product("BREAD"), Product("MILK"));
        await SellAsync(true, (cola, 1m), (water, 50m));
        await SellAsync(true, (cola, 2m), (bread, 1m));
        await SellAsync(true, (cola, 1m), (bread, 1m));
        await SellAsync(false, (milk, 9m));   // never completed

        using var scope = _db.CreateScope();
        var reader = scope.ServiceProvider.GetRequiredService<ISalesReader>();
        var now = DateTime.UtcNow;

        var top = await reader.GetTopSellersAsync(now.AddHours(-1), now.AddHours(1), 10);
        Assert.Equal([(cola, 3), (bread, 2), (water, 1)], top.Select(t => (t.CatalogProductId, t.SaleCount)));
        Assert.Equal(2, (await reader.GetTopSellersAsync(now.AddHours(-1), now.AddHours(1), 2)).Count);
        Assert.Empty(await reader.GetTopSellersAsync(now.AddDays(-40), now.AddDays(-10), 10));
    }
}
