using Inventory.Contracts.Models;

namespace Inventory.Contracts.Interfaces;

/// <summary>
/// Allows other modules to read current inventory state.
///
/// Implemented by Inventory.Infrastructure.Services.InventoryReader.
/// Consumed by future modules: Sales, POS, Purchasing, Reporting.
///
/// Cross-module contract: never exposes Inventory.Domain types.
/// Architecture reference: Architecture §18 (Module.Contracts).
/// </summary>
public interface IInventoryReader
{
    /// <summary>Gets the current stock level for a specific stock item. Returns null if not found.</summary>
    Task<StockLevelDto?> GetStockLevelAsync(Guid stockItemId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the current stock level for a catalog product in a specific warehouse.
    /// Returns null if no StockItem is registered for this product/warehouse combination.
    /// </summary>
    Task<StockLevelDto?> GetStockLevelByProductAsync(
        Guid catalogProductId,
        Guid warehouseId,
        CancellationToken cancellationToken = default);

    /// <summary>Gets all current stock levels. Suitable for stock overview screens.</summary>
    Task<IReadOnlyList<StockLevelDto>> GetAllStockLevelsAsync(CancellationToken cancellationToken = default);

    /// <summary>MISS-13a: how much of a catalog product is on hand in every warehouse together (0 when it has no stock item).</summary>
    Task<decimal> GetTotalOnHandAsync(Guid catalogProductId, CancellationToken cancellationToken = default);

    /// <summary>
    /// MISS-14c: the shop-wide "running low" number - a product without its own reorder level is running low when this many or fewer are
    /// left in a warehouse (5 until the shop changes it on the Stock screen).
    /// </summary>
    Task<decimal> GetRunningLowDefaultAsync(CancellationToken cancellationToken = default) => Task.FromResult(5m);

    /// <summary>Gets all warehouses.</summary>
    Task<IReadOnlyList<WarehouseDto>> GetAllWarehousesAsync(CancellationToken cancellationToken = default);
}
