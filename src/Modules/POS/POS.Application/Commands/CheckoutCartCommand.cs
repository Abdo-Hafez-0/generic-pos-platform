using CashManagement.Contracts.Interfaces;
using CashManagement.Contracts.Models;
using CustomerAccounts.Contracts.Interfaces;
using CustomerAccounts.Contracts.Models;
using Fiscal.Contracts.Interfaces;
using Fiscal.Contracts.Models;
using Platform.Application.Abstractions.Auditing;
using Platform.Application.Abstractions.Authorization;
using Platform.Application.Abstractions.Data;
using Inventory.Contracts.Interfaces;
using Payments.Contracts.Interfaces;
using Payments.Contracts.Models;
using Platform.Application.Abstractions.Hardware;
using Platform.Core.Results;
using POS.Application.Devices;
using POS.Application.Abstractions;
using POS.Application.Repositories;
using POS.Contracts.Models;
using POS.Domain.Entities;
using POS.Domain.Enums;
using POS.Domain.ValueObjects;
using Sales.Contracts.Interfaces;

namespace POS.Application.Commands;

// ============================================================
// CheckoutCartCommand
// ============================================================

/// <summary>
/// Hands the cart to Sales and completes the transaction.
///
/// ORCHESTRATION (POS owns the flow; each module owns its own data and lifecycle):
///   1. Validate cart (open, not empty) and session (open).
///   2. Re-validate stock for every line      -> Inventory.Contracts IStockAvailabilityChecker
///   3. Create the sale                       -> Sales.Contracts ISalesService
///   4. Add every line with the cart's price snapshot (Sales persists its own snapshot)
///   5. Confirm the sale
///   6. Issue stock for every line            -> Inventory.Contracts IStockIssueService
///   7. Complete the sale (records the SalesTransaction)
///   8. Mark the cart checked out (stores the SaleId) and SAVE. The sale is now final.
///   9. Peripherals (optional hardware): print the receipt and, for a cash payment, open the drawer. A problem here is reported
///      as a HardwareNotice on the result; it can never undo, roll back or alter the saved sale.
///
/// PAYMENTS (optional): when the command carries a payment request, the payment for the cart total is
/// recorded through Payments.Contracts after the sale is confirmed and before stock is issued. If the
/// Payments module is not installed the request is rejected up front; without a request nothing is
/// recorded. No real payment processing is performed. If stock issue fails the payment is voided.
///
/// CASH DRAWER (optional CashManagement module, FIX-04; decisions by the user): a CASH payment is also recorded as a CashSale movement
/// in the open shift of this till's drawer (<see cref="PosCashOptions.DrawerCode"/>), INSIDE the same transaction, for the cart total
/// (the change goes back to the customer), with the sale as its idempotent reference. A cash sale is refused when that drawer has no
/// open shift, so the drawer's expected balance always matches the cash taken. Without the CashManagement module nothing is recorded.
///
/// CONSISTENCY: steps 1-8 run as ONE database transaction (IAtomicOperation) across the Sales, Payments, Inventory and POS
/// contexts: the sale, its lines, the payment, the stock movements and the checked-out cart are committed together or not at
/// all. Any failure (a rejected step, an exception, a crash) leaves NO partial state, and the database does the rolling back -
/// nothing is cancelled or voided afterwards. Hosts that register no IAtomicOperation (unit-test hosts) fall back to the earlier
/// step-by-step flow with compensation (cancel the sale, void the payment).
/// </summary>
/// <summary>
/// Checks out a cart. <see cref="Payment"/> is a single payment for the whole total (its Amount may be left out); <see cref="Payments"/>
/// (FIX-10) is a split payment - every part names its amount and the amounts add up to the total. Give one or the other.
/// </summary>
/// MISS-11c: <see cref="Buyer"/> names the buyer when the electronic receipt needs it (Egypt: at or above 150,000 EGP).
/// MISS-12b: a part paid <see cref="POSPaymentMethod.Account"/> goes on the attached customer's account (at most one such part), in the same
/// transaction: it needs "Sell on credit" unless the money in the customer's favour pays it, and going over their credit limit needs "Go over
/// the credit limit" (never possible without a limit).
public sealed record CheckoutCartCommand(Guid CartId, string? TransactionReference = null, POSPaymentRequest? Payment = null,
    IReadOnlyList<POSPaymentRequest>? Payments = null, POSBuyer? Buyer = null);

/// <summary>A successful checkout: the sale, and the payment/change when a payment was recorded.</summary>
public sealed record CheckoutOutcome(Guid SaleId, Guid? PaymentId, decimal ChangeDue, IReadOnlyList<POSHardwareNotice>? HardwareNotices = null,
    IReadOnlyList<Guid>? PaymentIds = null, decimal OnAccount = 0m, decimal? AccountBalanceAfter = null);   // MISS-12b

public sealed class CheckoutCartCommandHandler(
    IPosCartRepository cartRepository,
    IPosSessionRepository sessionRepository,
    IStockAvailabilityChecker stockAvailabilityChecker,
    IStockIssueService stockIssueService,
    ISalesService salesService,
    IPosUnitOfWork unitOfWork,
    IAuthorizationService authorization,
    IPaymentService? paymentService = null,
    IReceiptPrinter? receiptPrinter = null,
    ICashDrawer? cashDrawer = null,
    PosReceiptOptions? receiptOptions = null,
    TimeProvider? timeProvider = null,
    IAtomicOperation? atomicOperation = null,
    ICashMovementRecorder? cashRecorder = null,
    ICashSessionReader? cashShifts = null,
    PosCashOptions? cashOptions = null,
    IBusinessEventSink? businessEvents = null,
    IFiscalRecorder? fiscalRecorder = null,
    IFiscalSetupReader? fiscalSetup = null,
    ICustomerAccountReader? accountReader = null,
    ICustomerAccountLedger? accountLedger = null)
{
    /// <summary>MISS-12b: what went on the customer's account, their balance after it, whether credit was used and whether over the limit.</summary>
    private sealed record AccountCharge(decimal Amount, decimal BalanceAfter, bool UsedCredit, bool OverLimit);

    /// <summary>What a committed checkout leaves behind for the peripherals step.</summary>
    private sealed record Committed(PosCart Cart, PosSession Session, Guid SaleId, IReadOnlyList<Guid> PaymentIds, decimal ChangeDue,
        IReadOnlyList<POSPaymentRequest> Parts, string? FiscalNotBuilt = null, FiscalReceiptMark? FiscalMark = null, AccountCharge? Account = null)
    {
        public Guid? PaymentId => PaymentIds.Count > 0 ? PaymentIds[0] : null;
    }

    private bool Transactional => atomicOperation is not null;

    /// <summary>Cash payments go into a drawer shift only when the CashManagement module is installed.</summary>
    private bool TracksCash => cashRecorder is not null && cashShifts is not null;

    public async Task<Result<CheckoutOutcome>> HandleAsync(
        CheckoutCartCommand command,
        CancellationToken cancellationToken = default)
    {
        var allowed = await authorization.AuthorizeAsync(POS.Application.Security.POSCapabilities.CreateSale, cancellationToken);
        if (allowed.IsFailure) return Result.Failure<CheckoutOutcome>(allowed.Error);

        // 1-8. One transaction, started BEFORE the cart is read: two checkouts of the same cart (a double click, two terminals) are
        // serialised by the database, and the second one finds the cart already checked out instead of selling it twice.
        Func<Task<Result<Committed>>> commit = () => CommitSaleAsync(command, cancellationToken);
        var committed = atomicOperation is null
            ? await commit()
            : await atomicOperation.ExecuteAsync(commit, cancellationToken);
        if (committed.IsFailure) return Result.Failure<CheckoutOutcome>(committed.Error);

        // 8b. The audit log (FIX-05): after the commit, best effort - it can never undo or delay the sale.
        var done = committed.Value;
        await businessEvents.TryRecordAsync(SaleCompleted(done));

        // 9. Peripherals. The sale is complete and saved; from here on only hardware can go wrong, and that can never undo it.
        var notices = await RunPeripheralsAsync(done);
        if (done.FiscalNotBuilt is { } reason)   // MISS-11a-2: the sale stands; the electronic receipt needs attention
            notices = [.. notices, new POSHardwareNotice("electronic receipt", "Fiscal.Document.NotBuilt",
                $"The sale was completed and saved, but its electronic receipt could not be made: {reason} Tell the person who manages electronic receipts.")];
        return Result.Success(new CheckoutOutcome(done.SaleId, done.PaymentId, done.ChangeDue, notices, done.PaymentIds,
            done.Account?.Amount ?? 0m, done.Account?.BalanceAfter));
    }

    private async Task<Result<Committed>> CommitSaleAsync(CheckoutCartCommand command, CancellationToken cancellationToken)
    {
        // 1. Cart and session
        var cart = await cartRepository.GetByIdAsync(new PosCartId(command.CartId), cancellationToken);
        if (cart is null)
            return Result.Failure<Committed>(Error.NotFound(
                "POS.Checkout.CartNotFound", $"Cart '{command.CartId}' was not found."));

        if (cart.Status != PosCartStatus.Open)
            return Result.Failure<Committed>(Error.Conflict(
                "POS.Checkout.CartNotOpen", "Only an open cart can be checked out."));

        if (cart.Items.Count == 0)
            return Result.Failure<Committed>(Error.Validation(
                "POS.Checkout.CartEmpty", "An empty cart cannot be checked out."));

        var session = await sessionRepository.GetByIdAsync(cart.SessionId, cancellationToken);
        if (session is null || session.Status != PosSessionStatus.Open)
            return Result.Failure<Committed>(Error.Conflict(
                "POS.Checkout.SessionNotOpen", "The cart's POS session is not open."));

        // 1b. Optional payment(s): need the Payments module; the parts must add up to the total; only cash may be tendered above its part
        var parts = PaymentParts(command, cart.Total.Amount);
        if (parts.Count > 0)
        {
            if (paymentService is null)
                return Result.Failure<Committed>(Error.Conflict(
                    "POS.Checkout.PaymentsUnavailable", "A payment was requested but the Payments module is not installed."));

            var checkedParts = CheckParts(parts, cart.Total.Amount);
            if (checkedParts.IsFailure) return Result.Failure<Committed>(checkedParts.Error);
        }

        // 1b''. MISS-12b: the part on the customer's account - refused before anything is written when it cannot go on it
        var onAccount = parts.Where(p => p.Method == POSPaymentMethod.Account).Sum(p => p.Amount ?? 0m);
        var credit = (Used: false, OverLimit: false);
        if (onAccount > 0m)
        {
            var allowed = await CheckAccountAsync(cart, onAccount, cancellationToken);
            if (allowed.IsFailure) return Result.Failure<Committed>(allowed.Error);
            credit = allowed.Value;
        }

        // 1b'. MISS-11c (owner's decision: asked at the till): the electronic receipt of a large sale names its buyer - refused before anything is written
        if (fiscalSetup is not null && await fiscalSetup.GetBuyerRuleAsync(cancellationToken) is { } buyerRule && buyerRule.Applies(cart.Total.Amount)
            && !new POSFiscalBuyerRule(buyerRule.Threshold, buyerRule.NationalIdLength).IsSatisfiedBy(command.Buyer))
            return Result.Failure<Committed>(Error.Validation("POS.Checkout.BuyerRequired",
                $"A sale of {Money(buyerRule.Threshold)} or more must name its buyer for the electronic receipt: the buyer's name and {buyerRule.NationalIdLength}-digit national ID."));

        // 1c. Cash goes into an open drawer shift (FIX-04): without one the cash sale is refused before anything is written.
        Guid? cashShiftId = null;
        var cashKept = parts.Where(p => p.Method == POSPaymentMethod.Cash).Sum(p => p.Amount!.Value);
        if (parts.Any(p => p.Method == POSPaymentMethod.Cash) && TracksCash)
        {
            var drawer = (cashOptions ?? new PosCashOptions()).DrawerCode;
            var shift = await cashShifts!.GetOpenSessionAsync(drawer, cancellationToken);
            if (shift is null)
                return Result.Failure<Committed>(Error.Conflict(
                    "POS.Checkout.CashDrawerNotOpen",
                    $"The cash drawer '{drawer}' has no open shift. Open it on the Cash drawer screen before taking cash."));

            cashShiftId = shift.SessionId;
        }

        // 2. Stock re-validation (stock may have changed since items were added)
        foreach (var item in cart.Items)
        {
            var available = await stockAvailabilityChecker.IsAvailableAsync(
                item.CatalogProductId, session.WarehouseId, item.Quantity.Value, cancellationToken);
            if (!available)
                return Result.Failure<Committed>(Error.Conflict(
                    "POS.Checkout.InsufficientStock",
                    $"Insufficient stock for '{item.ProductName}' (quantity {item.Quantity.Value})."));
        }

        // 3. Create the sale in Sales (through Sales.Contracts only)
        // FIX-11: the customer chosen at the till goes to Sales as a snapshot (Sales never asks Customers)
        var created = await salesService.CreateSaleAsync(
            reference: $"POS-{command.CartId:N}",
            notes: $"POS cashier: {session.CashierReference}",
            customer: cart.CustomerId is { } customerId ? new Sales.Contracts.Models.SaleCustomer(customerId, cart.CustomerCode!, cart.CustomerName!) : null,
            cancellationToken: cancellationToken);
        if (!created.IsSuccess)
            return Result.Failure<Committed>(Error.Failure(
                "POS.Checkout.CreateSaleFailed", Describe(created.ErrorCode, created.ErrorMessage)));

        var saleId = created.SaleId;

        // 4. Add lines — the cart's price snapshot is passed to Sales, with each line's discount (its own plus its share of a cart
        //    discount - FIX-08c) and its tax rate snapshot (FIX-08b); Sales computes the same amounts with the same rule.
        foreach (var line in cart.PricedLines)
        {
            var item = line.Item;
            var added = await salesService.AddItemAsync(
                saleId,
                item.CatalogProductId,
                item.Quantity.Value,
                item.UnitPrice.Amount,
                discount: line.Amounts.Discount,
                taxRate: item.TaxRate,
                warehouseId: session.WarehouseId,
                cancellationToken: cancellationToken);

            if (!added.IsSuccess)
            {
                await CancelQuietlyAsync(saleId, "POS checkout failed while adding items.", cancellationToken);
                return Result.Failure<Committed>(Error.Failure(
                    "POS.Checkout.AddItemFailed",
                    $"Sales rejected '{item.ProductName}': {Describe(added.ErrorCode, added.ErrorMessage)} {Outcome}"));
            }
        }

        // 5. Confirm
        var confirmed = await salesService.ConfirmSaleAsync(saleId, cancellationToken);
        if (!confirmed.IsSuccess)
        {
            await CancelQuietlyAsync(saleId, "POS checkout failed while confirming.", cancellationToken);
            return Result.Failure<Committed>(Error.Failure(
                "POS.Checkout.ConfirmFailed",
                $"{Describe(confirmed.ErrorCode, confirmed.ErrorMessage)} {Outcome}"));
        }

        // 5b. Record the payment(s) (optional Payments module): one record per part, together the cart total (FIX-10)
        var paymentIds = new List<Guid>();
        var changeDue = 0m;
        foreach (var part in parts)
        {
            var payment = await paymentService!.RecordPaymentAsync(new RecordPaymentRequest(
                "sale", saleId, part.Amount!.Value, (PaymentMethodContract)(int)part.Method,
                part.MethodDetail, part.TenderedAmount, session.CashierReference), cancellationToken);

            if (!payment.IsSuccess)
            {
                if (!Transactional) await VoidQuietlyAsync(paymentIds, "POS checkout failed while recording the payment.", cancellationToken);
                await CancelQuietlyAsync(saleId, "POS checkout failed while recording the payment.", cancellationToken);
                return Result.Failure<Committed>(Error.Failure(
                    "POS.Checkout.PaymentFailed",
                    $"The payment could not be recorded: {Describe(payment.ErrorCode, payment.ErrorMessage)} {Outcome}"));
            }

            paymentIds.Add(payment.PaymentId);
            changeDue += payment.ChangeDue;
        }

        // 6. Issue stock through Inventory.Contracts
        var issued = 0;
        foreach (var item in cart.Items)
        {
            var issue = await stockIssueService.IssueStockAsync(
                item.CatalogProductId,
                session.WarehouseId,
                item.Quantity.Value,
                reference: $"POS sale {saleId}",
                cancellationToken: cancellationToken);

            if (!issue.IsSuccess)
            {
                if (!Transactional)   // compensate: the payments were taken for a sale that will not complete
                    await VoidQuietlyAsync(paymentIds, "POS checkout failed while issuing stock.", cancellationToken);

                await CancelQuietlyAsync(saleId, "POS checkout failed while issuing stock.", cancellationToken);
                var note = !Transactional && issued > 0
                    ? $" {issued} line(s) were already issued from Inventory and need a manual stock correction."
                    : string.Empty;
                return Result.Failure<Committed>(Error.Failure(
                    "POS.Checkout.StockIssueFailed",
                    $"Could not issue stock for '{item.ProductName}': {Describe(issue.ErrorCode, issue.ErrorMessage)} {Outcome}{note}"));
            }

            issued++;
        }

        // 6b. The cash taken goes into the drawer shift (FIX-04), in the same transaction as the sale.
        if (cashShiftId is { } cashShift)
        {
            // only the cash kept goes into the drawer: the cash parts of the sale (the change went back to the customer)
            var recorded = await cashRecorder!.RecordMovementAsync(new RecordCashMovementRequest(
                cashShift, CashMovementKindContract.CashSale, cashKept,
                ReferenceType: "sale", ReferenceId: saleId, RecordedBy: session.CashierReference), cancellationToken);

            if (!recorded.IsSuccess)
            {
                if (!Transactional)
                    await VoidQuietlyAsync(paymentIds, "POS checkout failed while recording the cash in the drawer.", cancellationToken);

                await CancelQuietlyAsync(saleId, "POS checkout failed while recording the cash in the drawer.", cancellationToken);
                var stockNote = !Transactional && issued > 0
                    ? $" {issued} line(s) were already issued from Inventory and need a manual stock correction."
                    : string.Empty;
                return Result.Failure<Committed>(Error.Failure(
                    "POS.Checkout.CashDrawerFailed",
                    $"The cash could not be recorded in the drawer: {Describe(recorded.ErrorCode, recorded.ErrorMessage)} {Outcome}{stockNote}"));
            }
        }

        // 6b'. MISS-12b: the part on the customer's account, in the same transaction as the sale (once per sale)
        AccountCharge? accountCharge = null;
        if (onAccount > 0m)
        {
            var charged = await accountLedger!.ChargeSaleAsync(new ChargeSaleToAccountRequest(cart.CustomerId!.Value, saleId, onAccount, credit.OverLimit,
                session.CashierReference), cancellationToken);
            if (!charged.IsSuccess)
            {
                if (!Transactional)
                    await VoidQuietlyAsync(paymentIds, "POS checkout failed while putting the sale on the customer's account.", cancellationToken);

                await CancelQuietlyAsync(saleId, "POS checkout failed while putting the sale on the customer's account.", cancellationToken);
                return Result.Failure<Committed>(Error.Failure("POS.Checkout.AccountFailed",
                    $"The sale could not go on the customer's account: {Describe(charged.ErrorCode, charged.ErrorMessage)} {Outcome}"));
            }

            accountCharge = new AccountCharge(onAccount, charged.BalanceAfter, credit.Used, credit.OverLimit);
        }

        // 6c. MISS-11a-2: the fiscal document, in the same transaction as the sale (the Fiscal module is optional). Not saved = no sale.
        string? fiscalNotBuilt = null;
        FiscalReceiptMark? fiscalMark = null;
        if (fiscalRecorder is not null)
        {
            var fiscal = await fiscalRecorder.RecordAsync(FiscalSale(cart, session, saleId, parts, command.Buyer), cancellationToken);
            if (!fiscal.IsSuccess)
            {
                if (!Transactional)
                    await VoidQuietlyAsync(paymentIds, "POS checkout failed while saving the electronic receipt.", cancellationToken);

                await CancelQuietlyAsync(saleId, "POS checkout failed while saving the electronic receipt.", cancellationToken);
                return Result.Failure<Committed>(Error.Failure("POS.Checkout.FiscalFailed",
                    $"The electronic receipt could not be saved: {Describe(fiscal.ErrorCode, fiscal.ErrorMessage)} {Outcome}"));
            }

            fiscalNotBuilt = fiscal.NotBuiltReason;
            fiscalMark = fiscal.Mark;   // MISS-11c-2: the QR printed on the receipt
        }

        // 7. Complete the sale
        var completed = await salesService.CompleteSaleAsync(saleId, command.TransactionReference, cancellationToken, onAccount);   // MISS-12c: Sales keeps the part on account
        if (!completed.IsSuccess)
            return Result.Failure<Committed>(Error.Failure(
                "POS.Checkout.CompleteSaleFailed",
                Transactional
                    ? $"Sales could not complete the sale: {Describe(completed.ErrorCode, completed.ErrorMessage)} {Outcome}"
                    : $"Stock was issued but Sales could not complete sale '{saleId}': {Describe(completed.ErrorCode, completed.ErrorMessage)} The sale remains Confirmed and the cart open.{(paymentIds.Count == 0 ? string.Empty : $" {paymentIds.Count} payment(s) stay recorded.")}"));

        // 8. Record the outcome in POS
        var checkedOut = cart.MarkCheckedOut(saleId);
        if (checkedOut.IsFailure)
            return Result.Failure<Committed>(checkedOut.Error);

        await unitOfWork.SaveChangesAsync(cancellationToken);

        return Result.Success(new Committed(cart, session, saleId, paymentIds, changeDue, parts, fiscalNotBuilt, fiscalMark, accountCharge));
    }

    /// <summary>
    /// MISS-12b (owner's decisions 2026-12-07): a part on the account needs an attached customer and the customer accounts module; the money in
    /// the customer's favour is spent without any permission; anything more is credit ("Sell on credit"), within the limit unless the seller may
    /// go over it - and never without a limit (no credit until a manager sets one). The ledger applies the same rule again when it charges.
    /// </summary>
    private async Task<Result<(bool Used, bool OverLimit)>> CheckAccountAsync(PosCart cart, decimal onAccount, CancellationToken cancellationToken)
    {
        if (accountReader is null || accountLedger is null)
            return Result.Failure<(bool, bool)>(Error.Conflict("POS.Checkout.AccountsUnavailable",
                "Selling on a customer's account needs the customer accounts module, which is not installed."));
        if (cart.CustomerId is not { } customerId)
            return Result.Failure<(bool, bool)>(Error.Validation("POS.Checkout.AccountNeedsCustomer",
                "Choose the customer first: a sale goes on the account of the customer attached to it."));

        var account = await accountReader.GetAccountAsync(customerId, cancellationToken);
        if (onAccount <= account.InFavour) return Result.Success((false, false));   // paid from the money in their favour

        var mayCredit = await authorization.AuthorizeAsync(POS.Application.Security.POSCapabilities.SellOnCredit, cancellationToken);
        if (mayCredit.IsFailure) return Result.Failure<(bool, bool)>(mayCredit.Error);

        var after = account.Balance + onAccount;
        if (after <= account.CreditLimit) return Result.Success((true, false));
        if (account.CreditLimit <= 0m)
            return Result.Failure<(bool, bool)>(Error.Conflict("POS.Checkout.NoCredit", account.InFavour > 0m
                ? $"This customer has no credit; only the {Money(account.InFavour)} in their favour can be used."
                : "This customer has no credit. A manager sets a credit limit on the Customers screen."));
        if (!await authorization.IsAllowedAsync(POS.Application.Security.POSCapabilities.OverCreditLimit, cancellationToken))
            return Result.Failure<(bool, bool)>(Error.Conflict("POS.Checkout.OverLimit",
                $"This would take the customer over their credit limit of {Money(account.CreditLimit)}: {Money(account.Available)} is available. Going over it needs someone allowed to go over credit limits."));
        return Result.Success((true, true));
    }

    /// <summary>MISS-11a-2: the sale as the tax authority's document needs it - the priced lines (tax included), the total, how it was paid.</summary>
    private FiscalDocumentRequest FiscalSale(PosCart cart, PosSession session, Guid saleId, IReadOnlyList<POSPaymentRequest> parts, POSBuyer? buyer)
    {
        var priced = cart.PricedLines;
        var paid = parts.Count > 0
            ? parts.Select(p => new FiscalPaymentRequest(p.Method.ToString(), p.Amount ?? 0m)).ToList()
            : [];
        return new FiscalDocumentRequest(FiscalDocumentKindContract.Sale, saleId, "S-" + saleId.ToString("N")[..8].ToUpperInvariant(),
            (timeProvider ?? TimeProvider.System).GetUtcNow().UtcDateTime,
            priced.Select(l => new FiscalLineRequest(l.Item.CatalogProductId, l.Item.ProductSku, l.Item.ProductName, l.Item.Quantity.Value, l.Item.UnitPrice.Amount,
                l.Amounts.Discount, l.Amounts.Total, l.Item.TaxRate, l.Amounts.Tax)).ToList(),
            cart.Total.Amount, cart.TaxTotal.Amount, paid, session.CashierReference,
            buyer is not null && !string.IsNullOrWhiteSpace(buyer.Name) ? buyer.Name.Trim() : cart.CustomerName,   // MISS-11c: the buyer named at the till
            BuyerNationalId: string.IsNullOrWhiteSpace(buyer?.NationalId) ? null : buyer.NationalId.Trim());
    }

    /// <summary>The payment parts of a checkout: the split payment as given, or the single payment for the whole total.</summary>
    private static IReadOnlyList<POSPaymentRequest> PaymentParts(CheckoutCartCommand command, decimal total)
        => command.Payments is { } several
            ? several
            : command.Payment is { } one ? [one with { Amount = one.Amount ?? total }] : [];

    /// <summary>
    /// FIX-10 rules, checked before anything is written: every part pays something; card/other parts carry no tendered amount; cash may be
    /// tendered above its part (that is the change) but not below; the parts add up exactly to the total.
    /// </summary>
    private static Result CheckParts(IReadOnlyList<POSPaymentRequest> parts, decimal total)
    {
        foreach (var part in parts)
        {
            if (part.Amount is not { } amount || amount <= 0m)
                return Result.Failure(Error.Validation("POS.Checkout.PaymentAmountInvalid", "Every payment needs an amount greater than zero."));
            if (decimal.Round(amount, 2) != amount)
                return Result.Failure(Error.Validation("POS.Checkout.PaymentAmountInvalid", "A payment amount has at most 2 decimals."));
            if (part.Method != POSPaymentMethod.Cash && part.TenderedAmount is not null)
                return Result.Failure(Error.Validation("POS.Checkout.TenderedOnlyForCash", "Only cash is tendered; a card or other payment is the exact amount."));
            if (part.Method == POSPaymentMethod.Other && string.IsNullOrWhiteSpace(part.MethodDetail))
                return Result.Failure(Error.Validation("POS.Checkout.MethodDetailRequired", "Describe the \"Other\" payment (for example: bank transfer, voucher)."));
            if (part.TenderedAmount is { } tendered && tendered < amount)
                return Result.Failure(Error.Validation(
                    "POS.Checkout.TenderInsufficient", $"The cash tendered ({Money(tendered)}) does not cover {(parts.Count == 1 ? "the total" : "its part")} ({Money(amount)})."));
        }

        if (parts.Count(p => p.Method == POSPaymentMethod.Account) > 1)
            return Result.Failure(Error.Validation("POS.Checkout.OneAccountPart", "Only one part of a sale can go on the customer's account."));

        var paid = parts.Sum(p => p.Amount!.Value);
        if (paid != total)
            return Result.Failure(Error.Validation("POS.Checkout.PaymentsDoNotMatchTotal",
                paid < total
                    ? $"The payments add up to {Money(paid)}; {Money(total - paid)} of the total {Money(total)} is still due."
                    : $"The payments add up to {Money(paid)}, more than the total {Money(total)}. Only cash gives change: enter the cash handed over as tendered."));
        return Result.Success();
    }

    private static string Money(decimal value) => value.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);

    private async Task VoidQuietlyAsync(IEnumerable<Guid> paymentIds, string reason, CancellationToken cancellationToken)
    {
        foreach (var id in paymentIds)
            await paymentService!.VoidPaymentAsync(id, reason, cancellationToken);
    }

    private async Task<IReadOnlyList<POSHardwareNotice>> RunPeripheralsAsync(Committed done)
    {
        var options = receiptOptions ?? new PosReceiptOptions();
        var notices = new List<POSHardwareNotice>();

        // No cancellation token: the sale is finished, so the cashier's cancellation must not hide that. Device calls are bounded by their own timeouts.
        if (options.AutoPrintReceipt && receiptPrinter is not null)
        {
            var payments = done.Parts.Select(PosReceiptFactory.ToReceiptPayment).ToList();
            var clock = timeProvider ?? TimeProvider.System;
            var receipt = PosReceiptFactory.CreateWithPayments(done.Cart, done.Session, done.SaleId, payments, options, clock.GetUtcNow(), clock.LocalTimeZone)
                with
                {
                    Fiscal = PosReceiptFactory.ToReceiptFiscal(done.FiscalMark),
                    // MISS-12b (owner's decision): a sale on account shows the customer's new balance and is signed when credit was used
                    Account = done.Account is { } account
                        ? new ReceiptAccount(PosReceiptFactory.CustomerName(done.Cart.CustomerCode, done.Cart.CustomerName), account.BalanceAfter, SignatureLine: account.UsedCredit)
                        : null,
                };
            await NoticeIfFailedAsync(notices, "receipt printer", "the receipt could not be printed",
                () => receiptPrinter.PrintAsync(receipt, CancellationToken.None));
        }

        if (options.AutoOpenDrawerOnCashSale && cashDrawer is not null && done.Parts.Any(p => p.Method == POSPaymentMethod.Cash))
        {
            await NoticeIfFailedAsync(notices, "cash drawer", "the cash drawer could not be opened",
                () => cashDrawer.OpenAsync(CancellationToken.None));
        }

        return notices;
    }

    private static BusinessEvent SaleCompleted(Committed done)
    {
        var total = done.Cart.Total.Amount.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
        var paid = done.Parts.Count switch
        {
            0 => "no payment recorded",
            1 => $"paid by {done.Parts[0].Method.ToString().ToLowerInvariant()}",
            _ => "paid by " + string.Join(" + ", done.Parts.Select(p => $"{p.Method.ToString().ToLowerInvariant()} {Money(p.Amount!.Value)}")),
        };
        var discount = done.Cart.DiscountTotal.Amount;
        var discounted = discount > 0m ? $" after a discount of {discount.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)}" : string.Empty;
        // MISS-12b: whose account it went on and the balance after it; going over the limit is said plainly (owner: an audited permission)
        var account = done.Account is { } a
            ? $" {Money(a.Amount)} on the account of {PosReceiptFactory.CustomerName(done.Cart.CustomerCode, done.Cart.CustomerName)}, balance now {Money(a.BalanceAfter)}{(a.OverLimit ? ", OVER the credit limit" : string.Empty)}."
            : string.Empty;
        return BusinessEvent.Create("pos", "sale.completed", "sale", done.SaleId.ToString(),
            $"Sale of {done.Cart.Items.Count} line(s), total {total}{discounted}, {paid}.{account}",
            $"cart={done.Cart.Id.Value};session={done.Session.Id.Value};warehouse={done.Session.WarehouseId};payment={done.PaymentId?.ToString() ?? "none"}");
    }

    private static async Task NoticeIfFailedAsync(List<POSHardwareNotice> notices, string device, string what, Func<Task<Result>> call)
    {
        Result result;
        try
        {
            result = await HardwareGuard.RunAsync(device, call);
        }
        catch (Exception ex)
        {
            result = HardwareErrors.Failed(device, ex.Message);
        }

        // A missing device is the normal case, not a problem to report.
        if (result.IsFailure && !HardwareErrors.IsNotConfigured(result.Error))
            notices.Add(new POSHardwareNotice(device, result.Error.Code, $"The sale was completed and saved, but {what}: {result.Error.Description}"));
    }

    /// <summary>What the cashier is told about the state of the data after a failed checkout.</summary>
    private string Outcome => Transactional
        ? "Nothing was saved: no sale, payment or stock change was made."
        : "The sale was cancelled.";

    private async Task CancelQuietlyAsync(Guid saleId, string reason, CancellationToken cancellationToken)
    {
        // The transaction rolls the sale back; only the step-by-step fallback has to cancel it by hand.
        if (Transactional) return;

        // Best effort: the original failure is what the cashier needs to see.
        await salesService.CancelSaleAsync(saleId, reason, cancellationToken);
    }

    private static string Describe(string? code, string? message)
        => $"[{code}] {message}";
}
