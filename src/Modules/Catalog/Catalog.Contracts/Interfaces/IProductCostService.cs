using Catalog.Contracts.Models;

namespace Catalog.Contracts.Interfaces;

/// <summary>
/// MISS-13a: keeps a product's cost price as the AVERAGE cost of the stock (owner 2026-12-12). Purchasing calls it for every received
/// purchase-order line, inside the receiving transaction, before the stock moves.
///
/// Implemented by Catalog.Infrastructure.Services.ProductCostService. A trusted contract call: the caller (receiving a purchase order) has
/// already been authorized, so it is not authorized again.
/// </summary>
public interface IProductCostService
{
    /// <summary>
    /// Blends <paramref name="receivedQuantity"/> units bought at <paramref name="unitCost"/> into the product's cost:
    /// (on hand x cost + received x unit cost) / (on hand + received). A product with no cost yet, or with nothing (or less than nothing)
    /// on hand, takes the received cost. Saves the product.
    /// </summary>
    /// <param name="quantityOnHandBefore">The product's stock in every warehouse just BEFORE this delivery.</param>
    Task<ProductCostUpdateResult> ApplyReceivedCostAsync(Guid productId, decimal quantityOnHandBefore, decimal receivedQuantity, decimal unitCost,
        CancellationToken cancellationToken = default);
}
