namespace Catalog.Contracts.Models;

/// <summary>MISS-14a: a product found by the till's search: what to show (name, SKU, the barcode, the catalogue price, the unit) and what was matched.</summary>
public sealed record ProductSuggestion(Guid ProductId, string Sku, string Name, string? Barcode, decimal SalePrice, string UnitAbbreviation);
