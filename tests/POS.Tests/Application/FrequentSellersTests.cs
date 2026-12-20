using Catalog.Contracts.Models;
using POS.Application.Queries;
using POS.Application.Security;
using Sales.Contracts.Interfaces;
using Sales.Contracts.Models;
using Tests.Common.Security;

namespace POS.Tests.Application;

/// <summary>MISS-14b: the till's frequent sellers - the 8 active products in the most sales of the last 30 days.</summary>
public sealed class FrequentSellersTests
{
    private sealed class TopSales(params Guid[] products) : ISalesReader
    {
        public List<(DateTime From, DateTime To, int Count)> Asked { get; } = [];

        public Task<IReadOnlyList<TopSellerResult>> GetTopSellersAsync(DateTime fromUtc, DateTime toUtc, int count, CancellationToken cancellationToken = default)
        {
            Asked.Add((fromUtc, toUtc, count));
            return Task.FromResult<IReadOnlyList<TopSellerResult>>(products.Select((p, i) => new TopSellerResult(p, 100 - i)).Take(count).ToList());
        }

        public Task<SaleSummaryResult?> FindByIdAsync(Guid saleId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<SaleSummaryResult>> GetRecentAsync(int limit = 50, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<CompletedSaleResult>> GetCompletedBetweenAsync(DateTime fromUtc, DateTime toUtc, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<ReturnableSaleResult?> GetReturnableAsync(Guid saleId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<Guid>> FindCompletedByReceiptNumberAsync(string receiptNumber, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<CostOfSalesEntry>> GetCostOfSalesBetweenAsync(DateTime fromUtc, DateTime toUtc, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<RefundGivenResult>> GetRefundsBetweenAsync(DateTime fromUtc, DateTime toUtc, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private static readonly DateTimeOffset Now = new(2026, 12, 20, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task The_eight_most_sold_active_products_of_the_last_30_days_in_their_order()
    {
        var catalog = new StubCatalog();
        var ids = Enumerable.Range(1, 12).Select(i => catalog.Register($"P{i}", $"Product {i}", salePrice: i)).ToList();
        catalog.Register("GONE", productId: ids[1], status: ProductStatusContract.Inactive);   // the 2nd most sold was made inactive
        var sales = new TopSales([.. ids, Guid.NewGuid()]);
        var handler = new GetFrequentSellersQueryHandler(new ScriptedAuthorizationService(POSCapabilities.CreateSale), sales, catalog, null, new TestClock(Now));

        var found = await handler.HandleAsync(new GetFrequentSellersQuery());

        Assert.Equal(["P1", "P3", "P4", "P5", "P6", "P7", "P8", "P9"], found.Value.Select(p => p.Sku));
        Assert.Equal(3m, found.Value[1].Price);
        var (from, to, count) = Assert.Single(sales.Asked);
        Assert.Equal((Now.UtcDateTime.AddDays(-30), Now.UtcDateTime, 24), (from, to, count));
    }

    [Fact]
    public async Task Selling_is_required_and_without_sales_or_the_catalogue_there_are_none()
    {
        var catalog = new StubCatalog();
        var sales = new TopSales(catalog.Register("P1"));

        Assert.True((await new GetFrequentSellersQueryHandler(new ScriptedAuthorizationService(), sales, catalog).HandleAsync(new GetFrequentSellersQuery())).IsFailure);
        Assert.Empty((await new GetFrequentSellersQueryHandler(new ScriptedAuthorizationService(POSCapabilities.CreateSale), null, catalog).HandleAsync(new GetFrequentSellersQuery())).Value);
        Assert.Empty((await new GetFrequentSellersQueryHandler(new ScriptedAuthorizationService(POSCapabilities.CreateSale), sales).HandleAsync(new GetFrequentSellersQuery())).Value);
    }
}
