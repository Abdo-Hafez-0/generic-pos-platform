using Catalog.Contracts.Interfaces;
using Catalog.Contracts.Models;
using Inventory.Application.Commands;
using Inventory.Application.Repositories;
using Inventory.Application.Security;
using Microsoft.Extensions.Logging;
using Platform.Application.Abstractions.Authorization;

namespace Inventory.Infrastructure.Services;

/// <summary>MISS-16b: implements Catalog's <see cref="IProductImportStock"/>. An unexpected failure becomes a failed step with a plain sentence (FIX-06).</summary>
internal sealed class ProductImportStock(
    IWarehouseRepository warehouses, ReceiveOpeningStockCommandHandler handler, IAuthorizationService authorization, ILogger<ProductImportStock>? logger = null) : IProductImportStock
{
    public async Task<IReadOnlyList<ImportWarehouse>> ListWarehousesAsync(CancellationToken cancellationToken = default)
        => (await warehouses.GetActiveAsync(cancellationToken)).OrderBy(w => w.Name, StringComparer.CurrentCultureIgnoreCase).Select(w => new ImportWarehouse(w.Id.Value, w.Name)).ToList();

    public Task<bool> CanReceiveAsync(CancellationToken cancellationToken = default) => authorization.IsAllowedAsync(InventoryCapabilities.ReceiveStock, cancellationToken);

    public async Task<ProductImportStep> ReceiveAsync(Guid warehouseId, IReadOnlyList<ImportedProductStock> products, CancellationToken cancellationToken = default)
    {
        try
        {
            var received = await handler.HandleAsync(
                new ReceiveOpeningStockCommand(warehouseId, products.Select(p => new OpeningStockLine(p.ProductId, p.Quantity)).ToList()), cancellationToken);
            return received.IsSuccess ? ProductImportStep.Success : ProductImportStep.Failure(received.Error.Code, received.Error.Description);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger?.LogError(ex, "Recording the opening stock of {Count} imported products failed unexpectedly.", products.Count);
            return ProductImportStep.Failure(InventoryContractErrors.OperationFailedCode, "The opening stock could not be recorded.");
        }
    }
}
