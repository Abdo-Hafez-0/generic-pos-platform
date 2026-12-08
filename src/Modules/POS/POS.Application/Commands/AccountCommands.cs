using System.Globalization;
using CashManagement.Contracts.Interfaces;
using CashManagement.Contracts.Models;
using CustomerAccounts.Contracts.Interfaces;
using CustomerAccounts.Contracts.Models;
using Customers.Contracts.Interfaces;
using Customers.Contracts.Models;
using Payments.Contracts.Interfaces;
using Payments.Contracts.Models;
using Platform.Application.Abstractions.Auditing;
using Platform.Application.Abstractions.Authorization;
using Platform.Application.Abstractions.Data;
using Platform.Application.Abstractions.Hardware;
using Platform.Core.Results;
using POS.Application.Devices;
using POS.Contracts.Models;

namespace POS.Application.Commands;

/// <summary>
/// MISS-12b: a customer pays towards their account at the till. <see cref="Method"/> is Cash, Card or Other (Other needs
/// <see cref="MethodDetail"/>); <see cref="Note"/> is printed on the payment receipt and kept on the account's entry.
/// </summary>
public sealed record ReceiveAccountPaymentCommand(Guid CustomerId, decimal Amount, POSPaymentMethod Method, string? MethodDetail = null, string? Note = null);

/// <summary>A payment received: its id (the receipt's "P-..." number), the amount, the customer's balance after it, and what the devices could not do.</summary>
public sealed record AccountPaymentOutcome(Guid PaymentId, decimal Amount, decimal BalanceAfter, IReadOnlyList<POSHardwareNotice> HardwareNotices);

/// <summary>
/// MISS-12b - "Receive payment..." at the till (owner's decisions 2026-12-07/08: anyone who can sell may take it, like a refund; a till mode).
///
/// ORCHESTRATION (POS owns the flow; each module owns its data):
///   1. Anyone who may sell (pos.sale.create). The customer must exist and be active (Customers.Contracts).
///   2. The payment is recorded as money received -> Payments.Contracts (optional module), referenced "account-payment" + the payment's id.
///   3. A cash payment goes into this till's drawer shift as an AccountPayment movement -> CashManagement.Contracts (optional); it needs an
///      open shift, like a cash sale.
///   4. The account is credited -> CustomerAccounts.Contracts (needed): it pays what is owed (oldest charges first), anything above stays in
///      the customer's favour.
/// CONSISTENCY: 2-4 run as ONE database transaction (IAtomicOperation). The audit entry is written after the commit.
/// PERIPHERALS (after the commit): the payment receipt is always printed when a receipt printer is set up, and the drawer opens for cash
/// (PosReceipt:AutoOpenDrawerOnCashSale). A device problem never undoes the payment: it is reported. A payment makes no e-receipt (not a sale).
/// </summary>
public sealed class ReceiveAccountPaymentCommandHandler(
    IAuthorizationService authorization,
    ICustomerAccountLedger? accountLedger = null,
    ICustomerLookup? customers = null,
    IPaymentService? paymentService = null,
    ICashMovementRecorder? cashRecorder = null,
    ICashSessionReader? cashShifts = null,
    PosCashOptions? cashOptions = null,
    IAtomicOperation? atomicOperation = null,
    IBusinessEventSink? businessEvents = null,
    ICurrentUser? currentUser = null,
    PosReceiptOptions? receiptOptions = null,
    IReceiptPrinter? receiptPrinter = null,
    ICashDrawer? cashDrawer = null,
    TimeProvider? timeProvider = null)
{
    public const string ReferenceType = "account-payment";

    private bool TracksCash => cashRecorder is not null && cashShifts is not null;

    public async Task<Result<AccountPaymentOutcome>> HandleAsync(ReceiveAccountPaymentCommand command, CancellationToken cancellationToken = default)
    {
        var allowed = await authorization.AuthorizeAsync(POS.Application.Security.POSCapabilities.CreateSale, cancellationToken);
        if (allowed.IsFailure) return Result.Failure<AccountPaymentOutcome>(allowed.Error);

        if (accountLedger is null)
            return Result.Failure<AccountPaymentOutcome>(Error.Conflict("POS.AccountPayment.AccountsUnavailable",
                "Payments towards a customer's account need the customer accounts module, which is not installed."));
        if (command.Amount <= 0m || decimal.Round(command.Amount, 2) != command.Amount)
            return Result.Failure<AccountPaymentOutcome>(Error.Validation("POS.AccountPayment.AmountInvalid", "Enter the amount paid: more than zero, at most 2 decimals."));
        if (command.Method is not (POSPaymentMethod.Cash or POSPaymentMethod.Card or POSPaymentMethod.Other))
            return Result.Failure<AccountPaymentOutcome>(Error.Validation("POS.AccountPayment.MethodInvalid", "Choose how the customer paid: cash, card or other."));
        if (command.Method == POSPaymentMethod.Other && string.IsNullOrWhiteSpace(command.MethodDetail))
            return Result.Failure<AccountPaymentOutcome>(Error.Validation("POS.AccountPayment.MethodDetailRequired", "Describe how the customer paid (for example: bank transfer)."));

        // 1. The customer (the till attaches only active customers; one may have been made inactive since)
        if (customers is null) return Result.Failure<AccountPaymentOutcome>(PosCustomers.Unavailable());
        var customer = await customers.FindByIdAsync(command.CustomerId, cancellationToken);
        if (customer is null)
            return Result.Failure<AccountPaymentOutcome>(Error.NotFound("POS.AccountPayment.CustomerNotFound", "That customer was not found."));
        if (customer.Status != CustomerStatusContract.Active)
            return Result.Failure<AccountPaymentOutcome>(Error.Conflict("POS.AccountPayment.CustomerInactive", $"Customer {customer.Code} is not active."));

        var paymentId = Guid.NewGuid();
        Func<Task<Result<decimal>>> commit = () => CommitAsync(command, paymentId, cancellationToken);
        var committed = atomicOperation is null ? await commit() : await atomicOperation.ExecuteAsync(commit, cancellationToken);
        if (committed.IsFailure) return Result.Failure<AccountPaymentOutcome>(committed.Error);

        var name = PosReceiptFactory.CustomerName(customer.Code, customer.Name);
        await businessEvents.TryRecordAsync(BusinessEvent.Create("pos", "account.payment-received", "customer", command.CustomerId.ToString(),
            $"{Money(command.Amount)} received by {command.Method.ToString().ToLowerInvariant()} towards the account of {name}; balance now {Money(committed.Value)}.",
            $"payment={paymentId}"));

        var notices = await RunPeripheralsAsync(command, paymentId, name, committed.Value);
        return Result.Success(new AccountPaymentOutcome(paymentId, command.Amount, committed.Value, notices));
    }

    private async Task<Result<decimal>> CommitAsync(ReceiveAccountPaymentCommand command, Guid paymentId, CancellationToken cancellationToken)
    {
        var by = currentUser is { IsAuthenticated: true } me ? me.UserName : null;
        var note = string.IsNullOrWhiteSpace(command.Note) ? null : command.Note.Trim();

        // 2. Money received
        if (paymentService is not null)
        {
            var recorded = await paymentService.RecordPaymentAsync(new RecordPaymentRequest(ReferenceType, paymentId, command.Amount,
                (PaymentMethodContract)(int)command.Method, command.MethodDetail, null, by), cancellationToken);
            if (!recorded.IsSuccess)
                return Result.Failure<decimal>(Error.Failure("POS.AccountPayment.PaymentFailed", $"The payment could not be recorded: {recorded.ErrorMessage} Nothing was saved."));
        }

        // 3. Cash into this till's drawer shift
        if (command.Method == POSPaymentMethod.Cash && TracksCash)
        {
            var drawer = (cashOptions ?? new PosCashOptions()).DrawerCode;
            var shift = await cashShifts!.GetOpenSessionAsync(drawer, cancellationToken);
            if (shift is null)
                return Result.Failure<decimal>(Error.Conflict("POS.AccountPayment.CashDrawerNotOpen",
                    $"The cash drawer '{drawer}' has no open shift. Open it on the Cash drawer screen before taking cash. Nothing was saved."));

            var cash = await cashRecorder!.RecordMovementAsync(new RecordCashMovementRequest(shift.SessionId, CashMovementKindContract.AccountPayment, command.Amount,
                Reason: note, ReferenceType: ReferenceType, ReferenceId: paymentId, RecordedBy: by), cancellationToken);
            if (!cash.IsSuccess)
                return Result.Failure<decimal>(Error.Failure("POS.AccountPayment.CashFailed", $"The cash could not be recorded in the drawer: {cash.ErrorMessage} Nothing was saved."));
        }

        // 4. The account
        var account = await accountLedger!.ReceivePaymentAsync(new AccountMoneyRequest(command.CustomerId, "payment", paymentId, command.Amount, note, by), cancellationToken);
        if (!account.IsSuccess)
            return Result.Failure<decimal>(Error.Failure("POS.AccountPayment.AccountFailed", $"The payment could not go on the customer's account: {account.ErrorMessage} Nothing was saved."));
        return Result.Success(account.BalanceAfter);
    }

    private async Task<IReadOnlyList<POSHardwareNotice>> RunPeripheralsAsync(ReceiveAccountPaymentCommand command, Guid paymentId, string customer, decimal balanceAfter)
    {
        var options = receiptOptions ?? new PosReceiptOptions();
        var notices = new List<POSHardwareNotice>();
        if (receiptPrinter is not null)
        {
            var receipt = PaymentReceipt(command, paymentId, customer, balanceAfter, options);
            await NoticeIfFailedAsync(notices, "receipt printer", "the payment receipt could not be printed", () => receiptPrinter.PrintAsync(receipt, CancellationToken.None));
        }

        if (options.AutoOpenDrawerOnCashSale && cashDrawer is not null && command.Method == POSPaymentMethod.Cash)
            await NoticeIfFailedAsync(notices, "cash drawer", "the cash drawer could not be opened", () => cashDrawer.OpenAsync(CancellationToken.None));
        return notices;
    }

    /// <summary>The printer-independent payment receipt: the customer, the money received and how, the balance after it, the note.</summary>
    public ReceiptDocument PaymentReceipt(ReceiveAccountPaymentCommand command, Guid paymentId, string customer, decimal balanceAfter, PosReceiptOptions options)
    {
        var clock = timeProvider ?? TimeProvider.System;
        var method = command.Method == POSPaymentMethod.Other && !string.IsNullOrWhiteSpace(command.MethodDetail)
            ? $"{command.Method} ({command.MethodDetail.Trim()})"
            : command.Method.ToString();
        return new ReceiptDocument(
            options.StoreName,
            options.HeaderLines ?? [],
            "P-" + paymentId.ToString("N")[..8].ToUpperInvariant(),
            TimeZoneInfo.ConvertTime(clock.GetUtcNow(), clock.LocalTimeZone),
            currentUser is { IsAuthenticated: true } me ? me.UserName : null,
            [],
            command.Amount,
            new ReceiptPayment(method, command.Amount),
            options.FooterLines ?? [],
            Account: new ReceiptAccount(customer, balanceAfter, IsPayment: true, Note: string.IsNullOrWhiteSpace(command.Note) ? null : command.Note.Trim()));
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

        if (result.IsFailure && !HardwareErrors.IsNotConfigured(result.Error))
            notices.Add(new POSHardwareNotice(device, result.Error.Code, $"The payment was received and saved, but {what}: {result.Error.Description}"));
    }

    private static string Money(decimal value) => value.ToString("0.00", CultureInfo.InvariantCulture);
}
