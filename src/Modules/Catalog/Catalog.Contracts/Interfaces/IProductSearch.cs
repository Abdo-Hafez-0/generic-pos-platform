using Catalog.Contracts.Models;

namespace Catalog.Contracts.Interfaces;

/// <summary>
/// MISS-14a: the till's search as you type - active products whose name, SKU or barcode match what was typed, best first. "Similar
/// spellings": case and the usual Arabic letter variants are ignored and one wrong letter is allowed in longer words. Read only; no
/// permission check (the caller checks its own). Implemented by Catalog.Infrastructure.
/// </summary>
public interface IProductSearch
{
    Task<IReadOnlyList<ProductSuggestion>> SearchAsync(string text, int limit = 8, CancellationToken cancellationToken = default);
}
