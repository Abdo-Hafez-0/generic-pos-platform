using Catalog.Contracts.Interfaces;
using Catalog.Contracts.Models;
using Inventory.Application.Abstractions;
using Inventory.Application.Repositories;
using Inventory.Application.Security;
using Inventory.Domain.Entities;
using Platform.Application.Abstractions.Auditing;
using Platform.Application.Abstractions.Authorization;
using Platform.Core.Results;

namespace Inventory.Application.Queries;

// ============================================================
// Running low (MISS-14c)
// ============================================================

/// <summary>
/// One product running low in one warehouse: what is left and the level it is held to - its own reorder level (<see cref="OwnLevel"/>) or
/// the shop-wide number.
/// </summary>
public sealed record RunningLowItem(Guid ProductId, string Sku, string ProductName, Guid WarehouseId, string WarehouseName, decimal OnHand, decimal Level, bool OwnLevel);

/// <summary>The shop-wide number and the products at or under their level (in one warehouse, or every one).</summary>
public sealed record RunningLowResult(decimal ShopWideLevel, IReadOnlyList<RunningLowItem> Items);

/// <summary>
/// MISS-14c (owner, 2026-12-19): the Stock screen's "Running low" - every active product with this many or fewer left in a warehouse (its
/// own reorder level from Catalog, else the shop-wide number), least left first. Read as the stock screen is (no permission check).
/// </summary>
public sealed record GetRunningLowQuery(Guid? WarehouseId = null);

public sealed class GetRunningLowQueryHandler(
    IStockItemRepository stockItems,
    IInventoryBalanceRepository balances,
    IWarehouseRepository warehouses,
    IInventorySettingsRepository settings,
    IProductLookup products)
{
    public async Task<Result<RunningLowResult>> HandleAsync(GetRunningLowQuery query, CancellationToken cancellationToken = default)
    {
        var shopWide = (await settings.GetAsync(cancellationToken))?.RunningLowDefault ?? InventorySettings.StartingRunningLowDefault;
        var onHand = (await balances.GetAllAsync(cancellationToken)).ToDictionary(b => b.StockItemId, b => b.OnHand.Value);
        var names = (await warehouses.GetAllAsync(cancellationToken)).ToDictionary(w => w.Id.Value, w => w.Name);
        var known = new Dictionary<Guid, ProductLookupResult?>();

        var items = new List<RunningLowItem>();
        foreach (var item in await stockItems.GetAllAsync(cancellationToken))
        {
            if (query.WarehouseId is { } only && item.WarehouseId.Value != only) continue;
            if (!known.TryGetValue(item.CatalogProductId, out var product))
                known[item.CatalogProductId] = product = await products.FindByIdAsync(item.CatalogProductId, cancellationToken);
            if (product is null || product.Status != ProductStatusContract.Active) continue;   // nothing to reorder

            var left = onHand.GetValueOrDefault(item.Id, 0m);
            var level = product.ReorderLevel ?? shopWide;
            if (left > level) continue;
            items.Add(new RunningLowItem(product.ProductId, product.Sku, product.Name, item.WarehouseId.Value,
                names.GetValueOrDefault(item.WarehouseId.Value, item.WarehouseId.Value.ToString("D")), left, level, product.ReorderLevel is not null));
        }

        return Result.Success(new RunningLowResult(shopWide, items
            .OrderBy(i => i.OnHand - i.Level).ThenBy(i => i.ProductName, StringComparer.CurrentCultureIgnoreCase).ToList()));
    }
}

/// <summary>MISS-14c: the shop-wide number changed (on the Stock screen) - by those who may adjust stock; audited.</summary>
public sealed record SetRunningLowDefaultCommand(decimal Level);

public sealed class SetRunningLowDefaultCommandHandler(
    IInventorySettingsRepository settings,
    IInventoryUnitOfWork unitOfWork,
    IAuthorizationService authorization,
    IBusinessEventSink? businessEvents = null,
    TimeProvider? timeProvider = null)
{
    public async Task<Result> HandleAsync(SetRunningLowDefaultCommand command, CancellationToken cancellationToken = default)
    {
        var allowed = await authorization.AuthorizeAsync(InventoryCapabilities.AdjustStock, cancellationToken);
        if (allowed.IsFailure) return allowed;

        var now = (timeProvider ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        var current = await settings.GetAsync(cancellationToken);
        var isNew = current is null;
        current ??= InventorySettings.Start(now);
        var before = current.RunningLowDefault;
        var set = current.SetRunningLowDefault(command.Level, now);
        if (set.IsFailure) return set;
        if (isNew) await settings.AddAsync(current, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        var inv = System.Globalization.CultureInfo.InvariantCulture;
        await businessEvents.TryRecordAsync(BusinessEvent.Create(InventoryCapabilities.Module, "inventory.running-low-changed", "settings", null,
            $"Running low (shop-wide) changed from {before.ToString("0.###", inv)} to {current.RunningLowDefault.ToString("0.###", inv)}."));
        return Result.Success();
    }
}
