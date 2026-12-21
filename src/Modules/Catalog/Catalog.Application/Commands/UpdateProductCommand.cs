using Platform.Application.Abstractions.Authorization;
using Catalog.Domain.ValueObjects;
using Catalog.Application.Repositories;
using Catalog.Application.Abstractions;
using Platform.Core.Results;

namespace Catalog.Application.Commands;

// ============================================================
// UpdateProductCommand
// ============================================================

public sealed record UpdateProductCommand(
    Guid ProductId,
    string Name,
    Guid CategoryId,
    Guid UnitId,
    decimal SalePrice,
    decimal? CostPrice = null,
    string? Description = null);

public sealed class UpdateProductCommandHandler(
    IProductRepository productRepository,
    ICategoryRepository categoryRepository,
    IUnitRepository unitRepository,
    ICatalogUnitOfWork unitOfWork,
    IAuthorizationService authorization,
    Platform.Application.Abstractions.Auditing.IBusinessEventSink? businessEvents = null)
{
    public async Task<Result> HandleAsync(
        UpdateProductCommand command,
        CancellationToken cancellationToken = default)
    {
        var allowed = await authorization.AuthorizeAsync(Catalog.Application.Security.CatalogCapabilities.EditProduct, cancellationToken);
        if (allowed.IsFailure) return allowed;

        var product = await productRepository.GetByIdAsync(new ProductId(command.ProductId), cancellationToken);
        if (product is null)
            return Result.Failure(Error.NotFound("Catalog.Product.NotFound", $"Product '{command.ProductId}' was not found."));

        var categoryId = new CategoryId(command.CategoryId);
        if (!await categoryRepository.ExistsAsync(categoryId, cancellationToken))
            return Result.Failure(Error.NotFound("Catalog.Product.CategoryNotFound", $"Category '{command.CategoryId}' was not found."));

        var unitId = new UnitId(command.UnitId);
        if (!await unitRepository.ExistsAsync(unitId, cancellationToken))
            return Result.Failure(Error.NotFound("Catalog.Product.UnitNotFound", $"Unit '{command.UnitId}' was not found."));

        // Reads hide the cost price from callers without catalog.cost.view (they see null). Such a caller cannot set it either: their
        // edit keeps the stored cost, so editing a name or a price never erases a cost they were not allowed to see (FIX-01c).
        var costPrice = await authorization.IsAllowedAsync(Catalog.Application.Security.CatalogCapabilities.ViewCost, cancellationToken)
            ? command.CostPrice
            : product.CostPrice;

        var priceBefore = product.SalePrice;
        var updateResult = product.Update(command.Name, categoryId, unitId, command.SalePrice, costPrice, command.Description);
        if (updateResult.IsFailure)
            return updateResult;

        productRepository.Update(product);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        // FIX-05: a changed sale price is a price change for the audit log (after the commit, best effort)
        if (product.SalePrice != priceBefore)
        {
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            await Platform.Application.Abstractions.Auditing.BusinessEventSinkExtensions.TryRecordAsync(businessEvents,
                Platform.Application.Abstractions.Auditing.BusinessEvent.Create("catalog", "product.price-changed", "product", command.ProductId.ToString(),
                    $"Sale price of {product.Sku} changed from {priceBefore.ToString("0.00", inv)} to {product.SalePrice.ToString("0.00", inv)}."));
        }

        return Result.Success();
    }
}

// ============================================================
// SetReorderLevelCommand (MISS-14c)
// ============================================================

/// <summary>MISS-14c (owner, 2026-12-19): the product's own reorder level; null = the shop-wide number applies. Saved with the product's edit.</summary>
public sealed record SetReorderLevelCommand(Guid ProductId, decimal? ReorderLevel);

public sealed class SetReorderLevelCommandHandler(
    IProductRepository productRepository,
    ICatalogUnitOfWork unitOfWork,
    IAuthorizationService authorization,
    Platform.Application.Abstractions.Auditing.IBusinessEventSink? businessEvents = null)
{
    public async Task<Result> HandleAsync(SetReorderLevelCommand command, CancellationToken cancellationToken = default)
    {
        var allowed = await authorization.AuthorizeAsync(Catalog.Application.Security.CatalogCapabilities.EditProduct, cancellationToken);
        if (allowed.IsFailure) return allowed;

        var product = await productRepository.GetByIdAsync(new ProductId(command.ProductId), cancellationToken);
        if (product is null)
            return Result.Failure(Error.NotFound("Catalog.Product.NotFound", $"Product '{command.ProductId}' was not found."));

        var before = product.ReorderLevel;
        var set = product.SetReorderLevel(command.ReorderLevel);
        if (set.IsFailure || before == product.ReorderLevel) return set;

        productRepository.Update(product);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        var inv = System.Globalization.CultureInfo.InvariantCulture;
        string Level(decimal? l) => l?.ToString("0.###", inv) ?? "the shop-wide number";
        await Platform.Application.Abstractions.Auditing.BusinessEventSinkExtensions.TryRecordAsync(businessEvents,
            Platform.Application.Abstractions.Auditing.BusinessEvent.Create("catalog", "product.reorder-level-changed", "product", command.ProductId.ToString(),
                $"Reorder level of {product.Sku} changed from {Level(before)} to {Level(product.ReorderLevel)}."));
        return Result.Success();
    }
}
