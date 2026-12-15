using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sales.Contracts.Interfaces;
using Sales.Contracts.Models;
using Sales.Infrastructure.Persistence;

namespace Sales.Tests.Contracts;

/// <summary>MISS-13a: each sale line records the cost when it is sold; ISalesReader gives the cost of what was sold for a period.</summary>
public sealed class CostOfSalesTests : IAsyncLifetime
{
    private readonly StubProductLookup _products = new();
    private SalesTestDatabase _db = null!;

    public async Task InitializeAsync() => _db = await SalesTestDatabase.CreateAsync(_products);
    public async Task DisposeAsync() => await _db.DisposeAsync();

    private async Task<(Guid SaleId, Guid[] ItemIds)> SellAsync(params (Guid Product, decimal Qty)[] lines)
    {
        using var scope = _db.CreateScope();
        var sales = scope.ServiceProvider.GetRequiredService<ISalesService>();
        var sale = await sales.CreateSaleAsync();
        var items = new List<Guid>();
        foreach (var (product, qty) in lines)
        {
            var added = await sales.AddItemAsync(sale.SaleId, product, qty, unitPrice: 20m);
            Assert.True(added.IsSuccess, added.ErrorMessage);
            items.Add(added.SaleItemId);
        }
        Assert.True((await sales.ConfirmSaleAsync(sale.SaleId)).IsSuccess);
        Assert.True((await sales.CompleteSaleAsync(sale.SaleId)).IsSuccess);
        return (sale.SaleId, items.ToArray());
    }

    private async Task<IReadOnlyList<CostOfSalesEntry>> CostsAsync()
    {
        using var scope = _db.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ISalesReader>()
            .GetCostOfSalesBetweenAsync(DateTime.UtcNow.AddHours(-1), DateTime.UtcNow.AddHours(1));
    }

    private async Task<decimal?> RecordedUnitCostAsync(Guid saleItemId)
    {
        using var scope = _db.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SalesDbContext>();
        return (await db.Sales.AsNoTracking().SelectMany(s => s.Items).ToListAsync()).Single(i => i.Id.Value == saleItemId).UnitCost;
    }

    [Fact(DisplayName = "Sale line (MISS-13a): the product's cost is recorded when the line is added; a later cost change leaves it alone")]
    public async Task SaleLine_RecordsCostSnapshot()
    {
        var product = Guid.NewGuid();
        _products.Register(product, costPrice: 6m);

        var (_, items) = await SellAsync((product, 3m));
        _products.SetCost(product, 9m);

        Assert.Equal(6m, await RecordedUnitCostAsync(items[0]));
        var entry = Assert.Single(await CostsAsync());
        Assert.Equal(18m, entry.Cost);
        Assert.Equal(0m, entry.CostFromTodaysPrice);
        Assert.False(entry.IsReturn);
    }

    [Fact(DisplayName = "Cost of sales (MISS-13a): a line with no recorded cost uses today's cost and says so; with none at all it is counted as missing")]
    public async Task NoRecordedCost_UsesTodaysCost_OrIsMissing()
    {
        var older = Guid.NewGuid();
        var never = Guid.NewGuid();
        _products.Register(older, sku: "OLD");      // no cost when sold (as sales before MISS-13a)
        _products.Register(never, sku: "NEVER");
        await SellAsync((older, 2m), (never, 1m));
        _products.SetCost(older, 5m);

        var entry = Assert.Single(await CostsAsync());

        Assert.Equal(10m, entry.Cost);
        Assert.Equal(10m, entry.CostFromTodaysPrice);
        Assert.Equal(1, entry.LinesWithoutCost);
    }

    [Fact(DisplayName = "Cost of sales (MISS-13a): a return back to stock gives its sale line's cost back; damaged units give none")]
    public async Task Returns_GiveBackCost_OnlyForStock()
    {
        var product = Guid.NewGuid();
        _products.Register(product, costPrice: 4m);
        var (saleId, items) = await SellAsync((product, 5m));
        _products.SetCost(product, 100m);   // the return uses the cost recorded on the sale line, not today's

        using (var scope = _db.CreateScope())
        {
            var sales = scope.ServiceProvider.GetRequiredService<ISalesService>();
            Assert.True((await sales.RecordReturnAsync(saleId, [new ReturnLineRequest(items[0], 2m, BackToStock: true)], "changed mind")).IsSuccess);
        }
        using (var scope = _db.CreateScope())
        {
            var sales = scope.ServiceProvider.GetRequiredService<ISalesService>();
            Assert.True((await sales.RecordReturnAsync(saleId, [new ReturnLineRequest(items[0], 1m, BackToStock: false)], "broken")).IsSuccess);
        }

        var entries = await CostsAsync();

        Assert.Equal(3, entries.Count);
        Assert.Equal(20m, entries.Single(e => !e.IsReturn).Cost);
        var returns = entries.Where(e => e.IsReturn).ToList();
        Assert.Equal([8m, 0m], returns.Select(r => r.Cost).OrderByDescending(c => c).ToArray());
        Assert.All(returns, r => Assert.Equal(saleId, r.SaleId));
    }

    [Fact(DisplayName = "Refunds (MISS-13d): each refund says how much tax it holds, in the original sale's share")]
    public async Task Refund_TaxIncluded_InTheSalesShare()
    {
        var product = Guid.NewGuid();
        _products.Register(product, costPrice: 4m);
        Guid saleId;
        Guid itemId;
        using (var scope = _db.CreateScope())
        {
            var sales = scope.ServiceProvider.GetRequiredService<ISalesService>();
            var sale = await sales.CreateSaleAsync();
            var added = await sales.AddItemAsync(sale.SaleId, product, 3m, unitPrice: 20m, taxRate: 0.14m);
            Assert.True(added.IsSuccess, added.ErrorMessage);
            Assert.True((await sales.ConfirmSaleAsync(sale.SaleId)).IsSuccess);
            Assert.True((await sales.CompleteSaleAsync(sale.SaleId)).IsSuccess);
            (saleId, itemId) = (sale.SaleId, added.SaleItemId);
            Assert.True((await sales.RecordReturnAsync(saleId, [new ReturnLineRequest(itemId, 1m)], "changed mind")).IsSuccess);
        }

        using var read = _db.CreateScope();
        var reader = read.ServiceProvider.GetRequiredService<ISalesReader>();
        var sold = Assert.Single(await reader.GetCompletedBetweenAsync(DateTime.UtcNow.AddHours(-1), DateTime.UtcNow.AddHours(1)));
        var refund = Assert.Single(await reader.GetRefundsBetweenAsync(DateTime.UtcNow.AddHours(-1), DateTime.UtcNow.AddHours(1)));

        Assert.True(sold.TaxTotal > 0m);
        Assert.Equal(decimal.Round(refund.Amount * sold.TaxTotal / sold.GrandTotal, 2, MidpointRounding.AwayFromZero), refund.TaxIncluded);
        Assert.True(refund.TaxIncluded > 0m && refund.TaxIncluded < refund.Amount);
    }

    [Fact(DisplayName = "Cost of sales (MISS-13a): sales outside the period are left out")]
    public async Task OutsidePeriod_LeftOut()
    {
        var product = Guid.NewGuid();
        _products.Register(product, costPrice: 1m);
        await SellAsync((product, 1m));

        using var scope = _db.CreateScope();
        var entries = await scope.ServiceProvider.GetRequiredService<ISalesReader>()
            .GetCostOfSalesBetweenAsync(DateTime.UtcNow.AddDays(-3), DateTime.UtcNow.AddDays(-2));

        Assert.Empty(entries);
    }
}
