namespace Sales.Contracts.Models;

/// <summary>A completed sale reduced to what reports need (FIX-12): when it was completed (UTC) and its totals.</summary>
public sealed record CompletedSaleResult(Guid SaleId, DateTime CompletedAt, decimal GrandTotal, decimal TaxTotal, decimal OnAccount = 0m);   // MISS-12c

/// <summary>MISS-17: a completed sale with its lines, for a shift's report. Amounts include tax; <paramref name="Discount"/> was already taken off.</summary>
public sealed record CompletedSaleDetailResult(Guid SaleId, DateTime CompletedAt, decimal GrandTotal, decimal TaxTotal, decimal Discount,
    IReadOnlyList<CompletedSaleLineResult> Lines);

/// <summary>MISS-17: a line of a completed sale, as it was sold.</summary>
public sealed record CompletedSaleLineResult(Guid CatalogProductId, string ProductName, decimal Quantity, decimal LineTotal);
