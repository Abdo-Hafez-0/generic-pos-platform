namespace Sales.Contracts.Models;

/// <summary>MISS-14b: a product and in how many completed sales of a period it was (the till's frequent sellers).</summary>
public sealed record TopSellerResult(Guid CatalogProductId, int SaleCount);
