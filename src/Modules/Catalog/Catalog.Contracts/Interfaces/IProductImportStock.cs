namespace Catalog.Contracts.Interfaces
{
    using Catalog.Contracts.Models;

    /// <summary>
    /// MISS-16 (owner, 2026-12-22: a product file may hold the opening stock): puts the opening stock of products an import has just added into
    /// one warehouse - implemented by the module that owns stock (Inventory), so Catalog never depends on it.
    /// </summary>
    public interface IProductImportStock
    {
        /// <summary>The warehouses that can take stock (active ones), by name.</summary>
        Task<IReadOnlyList<ImportWarehouse>> ListWarehousesAsync(CancellationToken cancellationToken = default);

        /// <summary>The signed-in person may receive stock.</summary>
        Task<bool> CanReceiveAsync(CancellationToken cancellationToken = default);

        /// <summary>Records the stock of products that never had any in this warehouse, all of it or none; joins the caller's transaction.</summary>
        Task<ProductImportStep> ReceiveAsync(Guid warehouseId, IReadOnlyList<ImportedProductStock> products, CancellationToken cancellationToken = default);
    }
}

namespace Catalog.Contracts.Models
{
    public sealed record ImportWarehouse(Guid WarehouseId, string Name);

    public sealed record ImportedProductStock(Guid ProductId, decimal Quantity);
}
