using POS.Contracts.Models;

namespace POS.Contracts.Interfaces;

/// <summary>
/// The POS write API for the platform/UI: session handling, cart editing and checkout.
///
/// Implemented by POS.Infrastructure.Services.POSService. Uses only IDs, primitives and result
/// records — never POS.Domain types.
///
/// Checkout orchestrates Catalog, Inventory and Sales through THEIR Contracts. Payments are recorded only
/// when requested and the optional Payments module is installed; no real payment processing exists.
/// </summary>
public interface IPOSService
{
    Task<POSOpenSessionResult> OpenSessionAsync(string cashierReference, Guid warehouseId, CancellationToken cancellationToken = default);

    Task<POSOperationResult> CloseSessionAsync(Guid sessionId, CancellationToken cancellationToken = default);

    /// <summary>Starts a cart for the session, or returns the session's existing open cart.</summary>
    Task<POSStartCartResult> StartCartAsync(Guid sessionId, CancellationToken cancellationToken = default);

    /// <summary>Adds a product identified by barcode or SKU. Validates the product and stock.</summary>
    Task<POSAddItemResult> AddProductAsync(Guid cartId, string productCode, decimal quantity = 1m, CancellationToken cancellationToken = default);

    Task<POSOperationResult> RemoveProductAsync(Guid cartId, Guid productId, CancellationToken cancellationToken = default);

    Task<POSOperationResult> ChangeQuantityAsync(Guid cartId, Guid productId, decimal quantity, CancellationToken cancellationToken = default);

    Task<POSOperationResult> ClearCartAsync(Guid cartId, CancellationToken cancellationToken = default);

    /// <summary>Gives a discount on the line of a product (percentage or tax-included amount); value 0 removes it. FIX-08c.</summary>
    Task<POSOperationResult> SetLineDiscountAsync(Guid cartId, Guid productId, POSDiscountKind kind, decimal value, CancellationToken cancellationToken = default);

    /// <summary>Gives a discount on the whole cart (percentage or tax-included amount), spread over the lines; value 0 removes it. FIX-08c.</summary>
    Task<POSOperationResult> SetCartDiscountAsync(Guid cartId, POSDiscountKind kind, decimal value, CancellationToken cancellationToken = default);

    /// <summary>
    /// FIX-11: finds ACTIVE customers whose code, name, e-mail or phone contains the text (through the optional Customers module); the result
    /// holds only code and name. Allowed to anyone who may sell.
    /// </summary>
    Task<POSCustomerSearchResult> FindCustomersAsync(string text, CancellationToken cancellationToken = default);

    /// <summary>FIX-11: makes an active customer the customer of the cart's sale; null removes the customer. Allowed to anyone who may sell.</summary>
    Task<POSOperationResult> SetCustomerAsync(Guid cartId, Guid? customerId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Creates, confirms and completes the sale in Sales and issues stock from Inventory. If <paramref name="payment"/> is given,
    /// the payment for the cart total is recorded through the optional Payments module between confirming the sale and issuing stock.
    /// </summary>
    /// MISS-11c: <paramref name="buyer"/> names the buyer when the electronic receipt needs it (see IPOSReader.GetFiscalBuyerRuleAsync).
    Task<POSCheckoutResult> CheckoutAsync(Guid cartId, string? transactionReference = null, POSPaymentRequest? payment = null, CancellationToken cancellationToken = default,
        POSBuyer? buyer = null);

    /// <summary>
    /// FIX-10: checks out with a split payment - several parts (cash, card, other), each naming its amount; the amounts add up to the cart
    /// total, only cash may be tendered above its amount (the change). Every part is recorded in the same transaction as the sale.
    /// </summary>
    Task<POSCheckoutResult> CheckoutWithPaymentsAsync(Guid cartId, IReadOnlyList<POSPaymentRequest> payments, string? transactionReference = null, CancellationToken cancellationToken = default,
        POSBuyer? buyer = null);

    /// <summary>
    /// MISS-10: takes items of a completed sale back and gives the money back the way the cashier chose (cash from this till's drawer, card,
    /// or other with <paramref name="methodDetail"/>); lines go back on the shelf or are written off as damaged. One transaction: all or nothing.
    /// Anyone who may sell; a sale past the shop's limit also needs the late-returns permission. MISS-11e: <paramref name="buyer"/> names the
    /// buyer when the return's electronic receipt needs it (see <see cref="POSReturnableSale.Fiscal"/>). MISS-12b: a sale made to a customer gives
    /// back to their account first what they still owe of it (<see cref="POSRefundResult.ToAccount"/>); <see cref="POSPaymentMethod.Account"/>
    /// keeps the whole refund on their account.
    /// </summary>
    Task<POSRefundResult> RefundSaleAsync(Guid saleId, IReadOnlyList<POSRefundLineRequest> lines, string reason, POSPaymentMethod method,
        string? methodDetail = null, CancellationToken cancellationToken = default, POSBuyer? buyer = null);

    /// <summary>
    /// MISS-12b: a customer pays towards their account at the till - cash (into this till's drawer shift), card, or other with
    /// <paramref name="methodDetail"/>; anything above what they owe stays in their favour. A payment receipt is printed. Anyone who may sell.
    /// </summary>
    Task<POSAccountPaymentResult> ReceiveAccountPaymentAsync(Guid customerId, decimal amount, POSPaymentMethod method, string? methodDetail = null,
        string? note = null, CancellationToken cancellationToken = default);

    /// <summary>MISS-12d: the customer's short statement on the receipt printer (the balance before, the last 10 entries, the balance now).</summary>
    Task<POSOperationResult> PrintAccountStatementAsync(Guid customerId, CancellationToken cancellationToken = default);
}
