using Sales.Contracts.Models;

namespace Sales.Contracts.Interfaces;

/// <summary>
/// Allows other modules (POS, Reporting) to read Sales information through a stable contract.
///
/// Implemented by Sales.Infrastructure.Services.SalesReader.
/// Consumed by: POS (Stage 5D), Reporting (future).
///
/// Cross-module contract: never exposes Sales.Domain types or SalesDbContext.
/// Architecture reference: Module Map §24 (POS Dependency), §36 (Reporting).
/// </summary>
public interface ISalesReader
{
    /// <summary>Finds a sale by its ID. Returns null if not found.</summary>
    Task<SaleSummaryResult?> FindByIdAsync(Guid saleId, CancellationToken cancellationToken = default);

    /// <summary>Returns a list of recent sales (most recent first), limited to the given count.</summary>
    Task<IReadOnlyList<SaleSummaryResult>> GetRecentAsync(int limit = 50, CancellationToken cancellationToken = default);

    /// <summary>
    /// FIX-12: EVERY sale COMPLETED in [<paramref name="fromUtc"/>, <paramref name="toUtc"/>] (inclusive, UTC), oldest first - no count limit,
    /// so a report over a busy period is never cut off. Reporting limits the range itself (at most 366 days).
    /// </summary>
    Task<IReadOnlyList<CompletedSaleResult>> GetCompletedBetweenAsync(DateTime fromUtc, DateTime toUtc, CancellationToken cancellationToken = default);

    /// <summary>MISS-17: the same sales as <see cref="GetCompletedBetweenAsync"/> with their discounts and lines, oldest first.</summary>
    Task<IReadOnlyList<CompletedSaleDetailResult>> GetCompletedDetailsBetweenAsync(DateTime fromUtc, DateTime toUtc, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<CompletedSaleDetailResult>>([]);

    /// <summary>MISS-10: a COMPLETED sale with its lines, what was already returned and refunded; null when there is no such completed sale.</summary>
    Task<ReturnableSaleResult?> GetReturnableAsync(Guid saleId, CancellationToken cancellationToken = default);

    /// <summary>
    /// MISS-10: the completed sales a receipt number points at ("S-" and the first 8 characters of the sale's id, as printed; the "S-" may be
    /// left out), newest first - normally one.
    /// </summary>
    Task<IReadOnlyList<Guid>> FindCompletedByReceiptNumberAsync(string receiptNumber, CancellationToken cancellationToken = default);

    /// <summary>
    /// MISS-10c: every refund GIVEN in [<paramref name="fromUtc"/>, <paramref name="toUtc"/>] (inclusive, UTC; the processed returns), oldest
    /// first - a refund counts on the day it was given, whatever the day of its sale.
    /// </summary>
    Task<IReadOnlyList<RefundGivenResult>> GetRefundsBetweenAsync(DateTime fromUtc, DateTime toUtc, CancellationToken cancellationToken = default);

    /// <summary>
    /// MISS-13a: the cost of what was sold - one entry per sale COMPLETED in [<paramref name="fromUtc"/>, <paramref name="toUtc"/>] (inclusive,
    /// UTC) and one per return PROCESSED in it (on the day the refund was given, as takings count it), oldest first. Each line uses the cost
    /// recorded when it was sold; a line sold before costs were recorded uses the product's cost today. Units returned as damaged give no
    /// cost back (they are a loss). The caller groups by its own day and decides who may see costs (Sales does not check catalog.cost.view).
    /// </summary>
    Task<IReadOnlyList<CostOfSalesEntry>> GetCostOfSalesBetweenAsync(DateTime fromUtc, DateTime toUtc, CancellationToken cancellationToken = default);

    /// <summary>
    /// MISS-14b: the products in the most sales completed between two times (UTC, both included) - how many sales had each product, not
    /// the quantity - most first (ties: the later sold first), at most <paramref name="count"/>.
    /// </summary>
    Task<IReadOnlyList<TopSellerResult>> GetTopSellersAsync(DateTime fromUtc, DateTime toUtc, int count, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<TopSellerResult>>([]);
}
