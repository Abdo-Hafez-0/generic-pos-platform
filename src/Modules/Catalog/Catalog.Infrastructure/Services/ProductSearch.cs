using Catalog.Application.Queries;
using Catalog.Contracts.Interfaces;
using Catalog.Contracts.Models;
using Catalog.Domain.Enums;
using Catalog.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Catalog.Infrastructure.Services;

/// <summary>
/// MISS-14a: the till's search as you type. The active products (their name, SKU, barcodes, price and unit - a few thousand at most in a
/// shop) are read and matched in memory by <see cref="ProductSearchMatcher"/>: similar spellings cannot be asked of SQL, and a shop's
/// catalogue is small enough to be read whole after the till's short pause.
/// </summary>
internal sealed class ProductSearch(CatalogDbContext dbContext) : IProductSearch
{
    public const int MaxLimit = 50;

    public async Task<IReadOnlyList<ProductSuggestion>> SearchAsync(string text, int limit = 8, CancellationToken cancellationToken = default)
    {
        if (ProductSearchMatcher.Normalize(text).Length == 0) return [];

        var products = await dbContext.Products.AsNoTracking()
            .Where(p => p.Status == ProductStatus.Active)
            .Select(p => new { p.Id, p.Sku, p.Name, p.SalePrice, p.UnitId, Barcodes = p.Barcodes.Select(b => b.Value).ToList() })
            .ToListAsync(cancellationToken);
        var units = await dbContext.Units.AsNoTracking().ToDictionaryAsync(u => u.Id, u => u.Abbreviation, cancellationToken);

        return products
            .Select(p => (Product: p, Rank: ProductSearchMatcher.Rank(text, p.Sku, p.Name, p.Barcodes)))
            .Where(m => m.Rank is not null)
            .OrderBy(m => m.Rank)
            .ThenBy(m => m.Product.Name, Comparer<string>.Create(ProductSearchMatcher.CompareNames))
            .Take(Math.Clamp(limit, 1, MaxLimit))
            .Select(m =>
            {
                var q = ProductSearchMatcher.Normalize(text);
                var barcode = m.Product.Barcodes.FirstOrDefault(b => ProductSearchMatcher.Normalize(b).StartsWith(q, StringComparison.Ordinal)) ?? m.Product.Barcodes.FirstOrDefault();
                return new ProductSuggestion(m.Product.Id.Value, m.Product.Sku, m.Product.Name, barcode, m.Product.SalePrice, units.GetValueOrDefault(m.Product.UnitId) ?? string.Empty);
            })
            .ToList();
    }
}
