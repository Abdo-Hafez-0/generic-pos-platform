namespace Catalog.Contracts.Interfaces
{
    using Catalog.Contracts.Models;

    /// <summary>
    /// MISS-16 (owner, 2026-12-22: a product file may name each product's tax rate): the tax rates a file can name - implemented by the module
    /// that owns them (Pricing), so Catalog never depends on it. Without that module a tax rate in a file is a mistake in its row.
    /// </summary>
    public interface IProductImportTaxRates
    {
        /// <summary>The rates in use (inactive ones are left out).</summary>
        Task<IReadOnlyList<ImportTaxRate>> ListAsync(CancellationToken cancellationToken = default);
    }
}

namespace Catalog.Contracts.Models
{
    /// <summary>A tax rate a product file can name by its code, its name or its percentage; <paramref name="Rate"/> is a fraction (0.14 for 14%).</summary>
    public sealed record ImportTaxRate(Guid TaxRateId, string Code, string Name, decimal Rate);
}
