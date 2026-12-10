using Sales.Contracts.Models;

namespace Sales.Contracts.Interfaces;

/// <summary>
/// Allows other modules to create a new Sale and add items, through a stable contract.
/// 
/// This is the contract that POS will use to drive a sale without depending on Sales.Application
/// or Sales.Infrastructure directly.
///
/// Implemented by Sales.Infrastructure.Services.SalesService.
/// Consumed by: POS (Stage 5D).
///
/// Cross-module contract: uses only DTOs/results, never Sales.Domain entities.
/// Architecture reference: Module Map §24 (POS Dependency on Sales.Contracts).
/// </summary>
public interface ISalesService
{
    /// <summary>Creates a new Sale, optionally for a customer (FIX-11, stored as a snapshot). Returns the new SaleId on success.</summary>
    Task<CreateSaleResult> CreateSaleAsync(
        string? reference = null,
        string? notes = null,
        SaleCustomer? customer = null,
        CancellationToken cancellationToken = default);

    /// <summary>Adds an item to a Draft Sale. Returns the new SaleItemId on success.</summary>
    Task<AddSaleItemResult> AddItemAsync(
        Guid saleId,
        Guid catalogProductId,
        decimal quantity,
        decimal unitPrice,
        decimal discount = 0m,
        decimal taxRate = 0m,
        Guid? warehouseId = null,
        CancellationToken cancellationToken = default);

    /// <summary>Confirms a Draft Sale (no more item changes allowed).</summary>
    Task<SaleOperationResult> ConfirmSaleAsync(Guid saleId, CancellationToken cancellationToken = default);

    /// <summary>Completes a Confirmed Sale and records the SalesTransaction.</summary>
    /// MISS-12c: <paramref name="onAccount"/> - how much of it went on the customer's account (a snapshot; 0 = all paid).
    Task<SaleOperationResult> CompleteSaleAsync(Guid saleId, string? transactionReference = null, CancellationToken cancellationToken = default,
        decimal onAccount = 0m);

    /// <summary>Cancels a Draft or Confirmed Sale.</summary>
    Task<SaleOperationResult> CancelSaleAsync(Guid saleId, string reason, CancellationToken cancellationToken = default);

    /// <summary>
    /// MISS-10: records a return against a COMPLETED sale - never more units than were sold minus earlier returns; each line's refund is
    /// its share of what the customer paid for it (after discounts, tax included); the reason is required. Stock and money are the
    /// caller's (POS) to move, in the same transaction.
    /// </summary>
    Task<RecordReturnResult> RecordReturnAsync(Guid saleId, IReadOnlyList<ReturnLineRequest> lines, string reason,
        CancellationToken cancellationToken = default);

    /// <summary>MISS-12c: how much of a recorded return's refund went back to the customer's account (a snapshot from the till).</summary>
    Task<SaleOperationResult> RecordReturnToAccountAsync(Guid returnId, decimal amount, CancellationToken cancellationToken = default);
}
