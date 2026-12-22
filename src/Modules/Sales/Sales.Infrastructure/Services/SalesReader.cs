using Microsoft.EntityFrameworkCore;
using Catalog.Contracts.Interfaces;
using Sales.Contracts.Interfaces;
using Sales.Contracts.Models;
using Sales.Domain.Enums;
using Sales.Domain.ValueObjects;
using Sales.Infrastructure.Persistence;

namespace Sales.Infrastructure.Services;

/// <summary>
/// Implements ISalesReader — exposes read-only Sales data to other modules through Contracts.
///
/// This service reads from SalesDbContext but never exposes domain entities or EF types.
/// Other modules (POS, Reporting) consume this through ISalesReader from Sales.Contracts.
///
/// Architecture reference: Module Map §24 (POS consumes Sales.Contracts).
/// </summary>
/// MISS-13a: <paramref name="products"/> (Catalog.Contracts, optional) gives today's cost for lines sold before costs were recorded.
internal sealed class SalesReader(SalesDbContext dbContext, IProductLookup? products = null) : ISalesReader
{
    public async Task<SaleSummaryResult?> FindByIdAsync(Guid saleId, CancellationToken cancellationToken = default)
    {
        var sale = await dbContext.Sales
            .Include(s => s.Items)
            .FirstOrDefaultAsync(s => s.Id == new SaleId(saleId), cancellationToken);

        if (sale is null)
            return null;

        return new SaleSummaryResult(
            SaleId: sale.Id.Value,
            Status: ToContract(sale.Status),
            Reference: sale.Reference,
            GrandTotal: sale.GrandTotal.Amount,
            ItemCount: sale.Items.Count,
            CreatedAt: sale.CreatedAt,
            CompletedAt: sale.CompletedAt,
            CustomerId: sale.CustomerId,
            CustomerName: sale.CustomerName);
    }

    public async Task<IReadOnlyList<SaleSummaryResult>> GetRecentAsync(
        int limit = 50,
        CancellationToken cancellationToken = default)
    {
        var sales = await dbContext.Sales
            .Include(s => s.Items)
            .OrderByDescending(s => s.CreatedAt)
            .Take(limit)
            .ToListAsync(cancellationToken);

        return sales.Select(sale => new SaleSummaryResult(
            SaleId: sale.Id.Value,
            Status: ToContract(sale.Status),
            Reference: sale.Reference,
            GrandTotal: sale.GrandTotal.Amount,
            ItemCount: sale.Items.Count,
            CreatedAt: sale.CreatedAt,
            CompletedAt: sale.CompletedAt,
            CustomerId: sale.CustomerId,
            CustomerName: sale.CustomerName)).ToList().AsReadOnly();
    }

    public async Task<IReadOnlyList<CompletedSaleResult>> GetCompletedBetweenAsync(DateTime fromUtc, DateTime toUtc, CancellationToken cancellationToken = default)
    {
        var sales = await CompletedBetweenAsync(fromUtc, toUtc, cancellationToken);
        return sales.Select(s => new CompletedSaleResult(s.Id.Value, DateTime.SpecifyKind(s.CompletedAt!.Value, DateTimeKind.Utc), s.GrandTotal.Amount, s.TaxTotal.Amount, s.OnAccount))
            .ToList().AsReadOnly();
    }

    public async Task<IReadOnlyList<CompletedSaleDetailResult>> GetCompletedDetailsBetweenAsync(DateTime fromUtc, DateTime toUtc, CancellationToken cancellationToken = default)
    {
        var sales = await CompletedBetweenAsync(fromUtc, toUtc, cancellationToken);
        return sales.Select(s => new CompletedSaleDetailResult(s.Id.Value, DateTime.SpecifyKind(s.CompletedAt!.Value, DateTimeKind.Utc), s.GrandTotal.Amount, s.TaxTotal.Amount,
                s.Items.Sum(i => i.Discount.Amount),
                s.Items.Select(i => new CompletedSaleLineResult(i.CatalogProductId, i.ProductName, i.Quantity.Value, i.LineTotal.Amount)).ToList()))
            .ToList().AsReadOnly();
    }

    private async Task<List<Sales.Domain.Entities.Sale>> CompletedBetweenAsync(DateTime fromUtc, DateTime toUtc, CancellationToken cancellationToken)
    {
        var (from, to) = (AsUtc(fromUtc), AsUtc(toUtc));

        // Totals are computed from the lines (Sale.GrandTotal), so the lines are loaded - read-only, nothing is tracked.
        return await dbContext.Sales.AsNoTracking()
            .Include(s => s.Items)
            .Where(s => s.Status == SaleStatus.Completed && s.CompletedAt != null && s.CompletedAt >= from && s.CompletedAt <= to)
            .OrderBy(s => s.CompletedAt)
            .ToListAsync(cancellationToken);
    }

    public async Task<ReturnableSaleResult?> GetReturnableAsync(Guid saleId, CancellationToken cancellationToken = default)
    {
        var id = new SaleId(saleId);
        var sale = await dbContext.Sales.AsNoTracking()
            .Include(s => s.Items)
            .FirstOrDefaultAsync(s => s.Id == id && s.Status == SaleStatus.Completed, cancellationToken);
        if (sale is null) return null;

        var returned = await dbContext.Returns.AsNoTracking()
            .Include(r => r.Items)
            .Where(r => r.OriginalSaleId == id && r.Status == ReturnStatus.Processed)
            .SelectMany(r => r.Items)
            .ToListAsync(cancellationToken);

        var lines = sale.Items.Select(item =>
        {
            var back = returned.Where(r => r.OriginalSaleItemId == item.Id).ToList();
            return new ReturnableLineResult(item.Id.Value, item.CatalogProductId, item.ProductSku, item.ProductName, item.Quantity.Value,
                back.Sum(r => r.Quantity.Value), item.LineTotal.Amount, back.Sum(r => r.RefundAmount.Amount), item.TaxRate);
        }).ToList();

        return new ReturnableSaleResult(sale.Id.Value, DateTime.SpecifyKind(sale.CompletedAt ?? sale.CreatedAt, DateTimeKind.Utc), sale.CustomerName,
            sale.GrandTotal.Amount, lines.Sum(l => l.RefundedAmount), lines) { CustomerId = sale.CustomerId };
    }

    public async Task<IReadOnlyList<Guid>> FindCompletedByReceiptNumberAsync(string receiptNumber, CancellationToken cancellationToken = default)
    {
        // The receipt prints "S-" and the first 8 hexadecimal characters of the sale's id (POS); SQLite keeps the id as text.
        var key = (receiptNumber ?? string.Empty).Trim().ToUpperInvariant();
        if (key.StartsWith("S-", StringComparison.Ordinal)) key = key[2..];
        if (key.Length != 8 || !key.All(Uri.IsHexDigit)) return [];

        var pattern = key + "%";
        var sales = await dbContext.Sales.FromSqlInterpolated($"SELECT * FROM sal_Sales WHERE Id LIKE {pattern}")
            .AsNoTracking()
            .Where(s => s.Status == SaleStatus.Completed)
            .OrderByDescending(s => s.CompletedAt)
            .Select(s => s.Id)
            .ToListAsync(cancellationToken);
        return sales.Select(s => s.Value).ToList();
    }

    public async Task<IReadOnlyList<RefundGivenResult>> GetRefundsBetweenAsync(DateTime fromUtc, DateTime toUtc, CancellationToken cancellationToken = default)
    {
        var (from, to) = (AsUtc(fromUtc), AsUtc(toUtc));
        var returns = await dbContext.Returns.AsNoTracking()
            .Include(r => r.Items)
            .Where(r => r.Status == ReturnStatus.Processed && r.ProcessedAt != null && r.ProcessedAt >= from && r.ProcessedAt <= to)
            .OrderBy(r => r.ProcessedAt)
            .ToListAsync(cancellationToken);
        // MISS-13d: the tax inside each refund, in the original sale's share (a return gives back its lines' prices with their tax)
        var saleIds = returns.Select(r => r.OriginalSaleId).Distinct().ToList();
        var originals = saleIds.Count == 0 ? [] : await dbContext.Sales.AsNoTracking().Include(s => s.Items)
            .Where(s => saleIds.Contains(s.Id)).ToListAsync(cancellationToken);
        var taxShare = originals.ToDictionary(s => s.Id, s => s.GrandTotal.Amount == 0m ? 0m : s.TaxTotal.Amount / s.GrandTotal.Amount);
        return returns.Select(r => new RefundGivenResult(r.Id.Value, r.OriginalSaleId.Value, DateTime.SpecifyKind(r.ProcessedAt!.Value, DateTimeKind.Utc),
            r.TotalRefundAmount.Amount, r.ToAccount)
        {
            TaxIncluded = decimal.Round(r.TotalRefundAmount.Amount * taxShare.GetValueOrDefault(r.OriginalSaleId), 2, MidpointRounding.AwayFromZero),
        }).ToList().AsReadOnly();
    }

    public async Task<IReadOnlyList<CostOfSalesEntry>> GetCostOfSalesBetweenAsync(DateTime fromUtc, DateTime toUtc, CancellationToken cancellationToken = default)
    {
        var (from, to) = (AsUtc(fromUtc), AsUtc(toUtc));

        var sales = await dbContext.Sales.AsNoTracking()
            .Include(s => s.Items)
            .Where(s => s.Status == SaleStatus.Completed && s.CompletedAt != null && s.CompletedAt >= from && s.CompletedAt <= to)
            .ToListAsync(cancellationToken);

        var returns = await dbContext.Returns.AsNoTracking()
            .Include(r => r.Items)
            .Where(r => r.Status == ReturnStatus.Processed && r.ProcessedAt != null && r.ProcessedAt >= from && r.ProcessedAt <= to)
            .ToListAsync(cancellationToken);

        // the sale lines the returns point at (their sale may lie outside the period)
        var returnedLineIds = returns.SelectMany(r => r.Items).Select(i => i.OriginalSaleItemId).Distinct().ToList();
        var returnedLines = returnedLineIds.Count == 0
            ? new Dictionary<SaleItemId, Sales.Domain.Entities.SaleItem>()
            : (await dbContext.Sales.AsNoTracking()
                .SelectMany(s => s.Items)
                .Where(i => returnedLineIds.Contains(i.Id))
                .ToListAsync(cancellationToken)).ToDictionary(i => i.Id);

        var todaysCost = new Dictionary<Guid, decimal?>();
        async Task<decimal?> TodaysCostAsync(Guid productId)
        {
            if (todaysCost.TryGetValue(productId, out var known)) return known;
            var cost = products is null ? null : (await products.FindByIdAsync(productId, cancellationToken))?.CostPrice;
            todaysCost[productId] = cost;
            return cost;
        }

        var entries = new List<CostOfSalesEntry>(sales.Count + returns.Count);
        foreach (var sale in sales)
        {
            var (cost, fromToday, missing) = (0m, 0m, 0);
            foreach (var item in sale.Items)
            {
                var unitCost = item.UnitCost ?? await TodaysCostAsync(item.CatalogProductId);
                if (unitCost is not { } unit) { missing++; continue; }
                var lineCost = unit * item.Quantity.Value;
                cost += lineCost;
                if (item.UnitCost is null) fromToday += lineCost;
            }
            entries.Add(new CostOfSalesEntry(DateTime.SpecifyKind(sale.CompletedAt!.Value, DateTimeKind.Utc), sale.Id.Value, null,
                Math.Round(cost, 2, MidpointRounding.AwayFromZero), Math.Round(fromToday, 2, MidpointRounding.AwayFromZero), missing));
        }

        foreach (var ret in returns)
        {
            var (cost, fromToday, missing) = (0m, 0m, 0);
            foreach (var item in ret.Items.Where(i => i.BackToStock))   // damaged units give no cost back: they are a loss
            {
                returnedLines.TryGetValue(item.OriginalSaleItemId, out var saleLine);
                var recorded = saleLine?.UnitCost;
                var unitCost = recorded ?? await TodaysCostAsync(item.CatalogProductId);
                if (unitCost is not { } unit) { missing++; continue; }
                var lineCost = unit * item.Quantity.Value;
                cost += lineCost;
                if (recorded is null) fromToday += lineCost;
            }
            entries.Add(new CostOfSalesEntry(DateTime.SpecifyKind(ret.ProcessedAt!.Value, DateTimeKind.Utc), ret.OriginalSaleId.Value, ret.Id.Value,
                Math.Round(cost, 2, MidpointRounding.AwayFromZero), Math.Round(fromToday, 2, MidpointRounding.AwayFromZero), missing));
        }

        return entries.OrderBy(e => e.AtUtc).ToList().AsReadOnly();
    }

    public async Task<IReadOnlyList<TopSellerResult>> GetTopSellersAsync(DateTime fromUtc, DateTime toUtc, int count, CancellationToken cancellationToken = default)
    {
        if (count <= 0) return [];
        var (from, to) = (AsUtc(fromUtc), AsUtc(toUtc));

        // one row per (sale, product): a product counts once per sale whatever the quantity
        var rows = await dbContext.Sales.AsNoTracking()
            .Where(s => s.Status == SaleStatus.Completed && s.CompletedAt != null && s.CompletedAt >= from && s.CompletedAt <= to)
            .SelectMany(s => s.Items, (s, i) => new { SaleId = s.Id, i.CatalogProductId, At = s.CompletedAt })   // a join (SQLite has no APPLY)
            .ToListAsync(cancellationToken);

        return rows
            .GroupBy(r => r.CatalogProductId)
            .Select(g => (Product: g.Key, Sales: g.Select(r => r.SaleId).Distinct().Count(), Last: g.Max(r => r.At)))
            .OrderByDescending(x => x.Sales).ThenByDescending(x => x.Last)
            .Take(count)
            .Select(x => new TopSellerResult(x.Product, x.Sales))
            .ToList().AsReadOnly();
    }

    private static DateTime AsUtc(DateTime value)
        => value.Kind == DateTimeKind.Local ? value.ToUniversalTime() : DateTime.SpecifyKind(value, DateTimeKind.Utc);

    private static SaleStatusContract ToContract(SaleStatus status) => status switch
    {
        SaleStatus.Draft => SaleStatusContract.Draft,
        SaleStatus.Confirmed => SaleStatusContract.Confirmed,
        SaleStatus.Completed => SaleStatusContract.Completed,
        SaleStatus.Cancelled => SaleStatusContract.Cancelled,
        _ => SaleStatusContract.Draft
    };
}
