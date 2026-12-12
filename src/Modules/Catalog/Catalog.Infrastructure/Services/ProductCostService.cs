using Microsoft.EntityFrameworkCore;
using Catalog.Contracts.Interfaces;
using Catalog.Contracts.Models;
using Catalog.Domain.ValueObjects;
using Catalog.Infrastructure.Persistence;

namespace Catalog.Infrastructure.Services;

/// <summary>MISS-13a: implements <see cref="IProductCostService"/> - the product's average cost, updated when goods are received.</summary>
internal sealed class ProductCostService(CatalogDbContext dbContext) : IProductCostService
{
    public async Task<ProductCostUpdateResult> ApplyReceivedCostAsync(Guid productId, decimal quantityOnHandBefore, decimal receivedQuantity,
        decimal unitCost, CancellationToken cancellationToken = default)
    {
        var id = new ProductId(productId);
        var product = await dbContext.Products.FirstOrDefaultAsync(p => p.Id == id, cancellationToken);
        if (product is null)
            return ProductCostUpdateResult.Failure("Catalog.Product.NotFound", "The product was not found.");

        var previous = product.CostPrice;
        var applied = product.ApplyReceivedCost(quantityOnHandBefore, receivedQuantity, unitCost);
        if (applied.IsFailure)
            return ProductCostUpdateResult.Failure(applied.Error.Code, applied.Error.Description);

        await dbContext.SaveChangesAsync(cancellationToken);
        return ProductCostUpdateResult.Success(previous, product.CostPrice!.Value);
    }
}
