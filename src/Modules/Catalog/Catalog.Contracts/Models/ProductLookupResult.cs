namespace Catalog.Contracts.Models;

/// <summary>
/// Immutable DTO representing a product as seen by other modules through Catalog.Contracts.
///
/// This record is the contract boundary — no Catalog domain entities cross this line.
/// Other modules (Inventory, Sales, POS) consume ProductLookupResult, never Product.
///
/// Architecture reference: Module Map §10 (Catalog Contracts).
/// </summary>
public sealed record ProductLookupResult(
    Guid ProductId,
    string Sku,
    string Name,
    string? Description,
    Guid CategoryId,
    string CategoryName,
    Guid UnitId,
    string UnitName,
    string UnitAbbreviation,
    decimal SalePrice,
    decimal? CostPrice,
    ProductStatusContract Status)
{
    /// <summary>MISS-14c: running low at this many or fewer in a warehouse; null = the shop-wide number (Inventory's).</summary>
    public decimal? ReorderLevel { get; init; }

    /// <summary>MISS-15a: the product's barcodes, in the order they were assigned (empty when it has none, or the source does not load them).</summary>
    public IReadOnlyList<string> Barcodes { get; init; } = [];
}
