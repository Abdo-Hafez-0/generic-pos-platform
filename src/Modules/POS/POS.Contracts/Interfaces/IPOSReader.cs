using POS.Contracts.Models;

namespace POS.Contracts.Interfaces;

/// <summary>
/// Read-only POS API (POS read models for the UI and other modules).
/// Implemented by POS.Infrastructure.Services.POSReader.
/// </summary>
public interface IPOSReader
{
    Task<POSSessionResult?> GetSessionAsync(Guid sessionId, CancellationToken cancellationToken = default);

    Task<POSCartResult?> GetCartAsync(Guid cartId, CancellationToken cancellationToken = default);

    /// <summary>The session's open cart, or null when none has been started.</summary>
    Task<POSCartResult?> GetCurrentCartAsync(Guid sessionId, CancellationToken cancellationToken = default);

    /// <summary>The cashier's most recent session that is still open (to resume it), or null.</summary>
    Task<POSSessionResult?> FindOpenSessionAsync(string cashierReference, CancellationToken cancellationToken = default);

    /// <summary>The active warehouses a session can sell from, ordered by name.</summary>
    Task<IReadOnlyList<POSWarehouseResult>> GetWarehousesAsync(CancellationToken cancellationToken = default);

    /// <summary>MISS-10b: a completed sale with what can still be returned of it, or null when there is no completed sale with that id.</summary>
    Task<POSReturnableSale?> GetReturnableSaleAsync(Guid saleId, CancellationToken cancellationToken = default);

    /// <summary>MISS-10b: the completed sale a printed receipt number points at ("S-1A2B3C4D"; the "S-" may be left out).</summary>
    Task<POSFindReturnResult> FindReturnableSaleAsync(string receiptNumber, CancellationToken cancellationToken = default);

    /// <summary>MISS-11a-3: the till's line about electronic receipts waiting too long (null when none, or without the Fiscal module).</summary>
    Task<POSFiscalNotice?> GetFiscalNoticeAsync(CancellationToken cancellationToken = default) => Task.FromResult<POSFiscalNotice?>(null);

    /// <summary>MISS-12b: the customer's account for the till's line (null without the customer accounts module).</summary>
    Task<POSCustomerAccount?> GetCustomerAccountAsync(Guid customerId, CancellationToken cancellationToken = default) => Task.FromResult<POSCustomerAccount?>(null);

    /// <summary>MISS-11c: when a sale must name its buyer for the electronic receipt (null when never, or without the Fiscal module).</summary>
    Task<POSFiscalBuyerRule?> GetFiscalBuyerRuleAsync(CancellationToken cancellationToken = default) => Task.FromResult<POSFiscalBuyerRule?>(null);
}
