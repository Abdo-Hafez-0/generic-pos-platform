using Inventory.Application.Abstractions;
using Inventory.Application.Repositories;
using Inventory.Domain.Entities;
using Inventory.Domain.Enums;
using Inventory.Domain.ValueObjects;
using Platform.Application.Abstractions.Authorization;
using Platform.Core.Results;

namespace Inventory.Application.Commands;

/// <summary>MISS-16b: the opening stock of products an import has just added, all in one warehouse and one save (a file may hold thousands).</summary>
public sealed record ReceiveOpeningStockCommand(Guid WarehouseId, IReadOnlyList<OpeningStockLine> Lines);

public sealed record OpeningStockLine(Guid CatalogProductId, decimal Quantity);

/// <summary>
/// Only for products without any stock record in the warehouse: a product that has one is counted on the Stock screen, never overwritten by a
/// file. The products themselves are the caller's (Catalog adds them in the same transaction).
/// </summary>
public sealed class ReceiveOpeningStockCommandHandler(
    IWarehouseRepository warehouses,
    IStockItemRepository stockItems,
    IStockMovementRepository movements,
    IInventoryBalanceRepository balances,
    IInventoryUnitOfWork unitOfWork,
    IAuthorizationService authorization)
{
    public const string Reference = "Opening stock (import)";

    public async Task<Result<int>> HandleAsync(ReceiveOpeningStockCommand command, CancellationToken cancellationToken = default)
    {
        var allowed = await authorization.AuthorizeAsync(Inventory.Application.Security.InventoryCapabilities.ReceiveStock, cancellationToken);
        if (allowed.IsFailure) return Result.Failure<int>(allowed.Error);

        var warehouseId = new WarehouseId(command.WarehouseId);
        var warehouse = await warehouses.GetByIdAsync(warehouseId, cancellationToken);
        if (warehouse is null) return Result.Failure<int>(Error.NotFound("Inventory.OpeningStock.WarehouseNotFound", "The warehouse was not found."));
        if (!warehouse.IsActive) return Result.Failure<int>(Error.Conflict("Inventory.OpeningStock.WarehouseInactive", "Stock cannot be added to an inactive warehouse."));

        var known = (await stockItems.GetByWarehouseAsync(warehouseId, cancellationToken)).Select(i => i.CatalogProductId).ToHashSet();
        foreach (var line in command.Lines)
        {
            if (!known.Add(line.CatalogProductId))
                return Result.Failure<int>(Error.Conflict("Inventory.OpeningStock.AlreadyStocked", "A product already has stock in this warehouse; its opening stock cannot be added again."));
            var quantity = Quantity.Create(line.Quantity);
            if (quantity.IsFailure) return Result.Failure<int>(quantity.Error);
            if (quantity.Value <= Quantity.Zero)
                return Result.Failure<int>(Error.Validation("Inventory.OpeningStock.QuantityMustBePositive", "An opening stock must be greater than zero."));

            var item = StockItem.Create(line.CatalogProductId, warehouseId, null);
            if (item.IsFailure) return Result.Failure<int>(item.Error);
            var movement = StockMovement.Record(item.Value.Id, MovementType.StockIn, quantity.Value, Reference);
            if (movement.IsFailure) return Result.Failure<int>(movement.Error);
            var balance = InventoryBalance.Create(item.Value.Id);
            if (balance.IsFailure) return Result.Failure<int>(balance.Error);
            var increased = balance.Value.Increase(quantity.Value);
            if (increased.IsFailure) return Result.Failure<int>(increased.Error);

            await stockItems.AddAsync(item.Value, cancellationToken);
            await movements.AddAsync(movement.Value, cancellationToken);
            await balances.AddAsync(balance.Value, cancellationToken);
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success(command.Lines.Count);
    }
}
