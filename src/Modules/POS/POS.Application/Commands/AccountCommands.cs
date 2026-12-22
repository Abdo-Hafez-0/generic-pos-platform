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

/// <summary>
/// MISS-12c: money in the customer's favour given back to them - Cash (out of this till's drawer shift), Card, or Other (bank transfer;
/// <see cref="MethodDetail"/> says how). <see cref="Note"/> is printed and kept on the account's entry.
/// </summary>
public sealed record PayOutAccountCommand(Guid CustomerId, decimal Amount, POSPaymentMethod Method, string? MethodDetail = null, string? Note = null);

/// <summary>
/// MISS-12c - "Pay out..." on the Customer accounts screen (owner's decisions 2026-12-10: through the till's own operations; anyone who may
/// sell, as with refunds). Payments records the money paid back (reference "account-payout"); cash leaves this till's drawer shift as an
/// AccountPayout movement (an open shift holding the amount); the ledger pays it out of the money in the customer's favour - one transaction.
/// The paid-out receipt is always printed when a printer is set up (signed by the customer); audited.
/// </summary>
public sealed class PayOutAccountCommandHandler(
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
    public const string ReferenceType = "account-payout";

    public async Task<Result<AccountPaymentOutcome>> HandleAsync(PayOutAccountCommand command, CancellationToken cancellationToken = default)
    {
        var allowed = await authorization.AuthorizeAsync(POS.Application.Security.POSCapabilities.CreateSale, cancellationToken);
        if (allowed.IsFailure) return Result.Failure<AccountPaymentOutcome>(allowed.Error);

        if (accountLedger is null)
            return Result.Failure<AccountPaymentOutcome>(Error.Conflict("POS.AccountPayout.AccountsUnavailable",
                "Paying money out of a customer's account needs the customer accounts module, which is not installed."));
        if (command.Amount <= 0m || decimal.Round(command.Amount, 2) != command.Amount)
            return Result.Failure<AccountPaymentOutcome>(Error.Validation("POS.AccountPayout.AmountInvalid", "Enter the amount to give back: more than zero, at most 2 decimals."));
        if (command.Method is not (POSPaymentMethod.Cash or POSPaymentMethod.Card or POSPaymentMethod.Other))
            return Result.Failure<AccountPaymentOutcome>(Error.Validation("POS.AccountPayout.MethodInvalid", "Choose how the money goes back: cash, card or other."));
        if (command.Method == POSPaymentMethod.Other && string.IsNullOrWhiteSpace(command.MethodDetail))
            return Result.Failure<AccountPaymentOutcome>(Error.Validation("POS.AccountPayout.MethodDetailRequired", "Describe how the money goes back (for example: bank transfer)."));

        if (customers is null) return Result.Failure<AccountPaymentOutcome>(PosCustomers.Unavailable());
        var customer = await customers.FindByIdAsync(command.CustomerId, cancellationToken);
        if (customer is null)
            return Result.Failure<AccountPaymentOutcome>(Error.NotFound("POS.AccountPayout.CustomerNotFound", "That customer was not found."));

        var payoutId = Guid.NewGuid();
        Func<Task<Result<decimal>>> commit = () => CommitAsync(command, payoutId, cancellationToken);
        var committed = atomicOperation is null ? await commit() : await atomicOperation.ExecuteAsync(commit, cancellationToken);
        if (committed.IsFailure) return Result.Failure<AccountPaymentOutcome>(committed.Error);

        var name = PosReceiptFactory.CustomerName(customer.Code, customer.Name);
        await businessEvents.TryRecordAsync(BusinessEvent.Create("pos", "account.paid-out", "customer", command.CustomerId.ToString(),
            $"{Money(command.Amount)} given back by {command.Method.ToString().ToLowerInvariant()} out of the account of {name}; balance now {Money(committed.Value)}.",
            $"payout={payoutId}"));

        var notices = new List<POSHardwareNotice>();
        var options = receiptOptions ?? new PosReceiptOptions();
        if (receiptPrinter is not null)
        {
            var receipt = PayOutReceipt(command, payoutId, name, committed.Value, options);
            await AccountDevices.NoticeIfFailedAsync(notices, "receipt printer", "the paid-out receipt could not be printed", "money was given back",
                () => receiptPrinter.PrintAsync(receipt, CancellationToken.None));
        }

        if (options.AutoOpenDrawerOnCashSale && cashDrawer is not null && command.Method == POSPaymentMethod.Cash)
            await AccountDevices.NoticeIfFailedAsync(notices, "cash drawer", "the cash drawer could not be opened", "money was given back",
                () => cashDrawer.OpenAsync(CancellationToken.None));
        return Result.Success(new AccountPaymentOutcome(payoutId, command.Amount, committed.Value, notices));
    }

    private async Task<Result<decimal>> CommitAsync(PayOutAccountCommand command, Guid payoutId, CancellationToken cancellationToken)
    {
        var by = currentUser is { IsAuthenticated: true } me ? me.UserName : null;
        var note = string.IsNullOrWhiteSpace(command.Note) ? null : command.Note.Trim();

        // the account first: it refuses more than the money in the customer's favour
        var account = await accountLedger!.PayOutAsync(new AccountMoneyRequest(command.CustomerId, "payout", payoutId, command.Amount, note, by), cancellationToken);
        if (!account.IsSuccess)
            return Result.Failure<decimal>(Error.Conflict(account.ErrorCode ?? "POS.AccountPayout.AccountFailed", $"{account.ErrorMessage} Nothing was saved."));

        if (paymentService is not null)
        {
            var paid = await paymentService.RecordRefundAsync(new RecordRefundRequest(ReferenceType, payoutId, command.Amount,
                (PaymentMethodContract)(int)command.Method, command.MethodDetail, by), cancellationToken);
            if (!paid.IsSuccess)
                return Result.Failure<decimal>(Error.Failure("POS.AccountPayout.PaymentFailed", $"The money given back could not be recorded: {paid.ErrorMessage} Nothing was saved."));
        }

        if (command.Method == POSPaymentMethod.Cash && cashRecorder is not null && cashShifts is not null)
        {
            var drawer = (cashOptions ?? new PosCashOptions()).DrawerCode;
            var shift = await cashShifts.GetOpenSessionAsync(drawer, cancellationToken);
            if (shift is null)
                return Result.Failure<decimal>(Error.Conflict("POS.AccountPayout.CashDrawerNotOpen",
                    $"The cash drawer '{drawer}' has no open shift. Open it on the Cash drawer screen, or give the money back by card. Nothing was saved."));
            if (shift.Balance < command.Amount)
                return Result.Failure<decimal>(Error.Conflict("POS.AccountPayout.NotEnoughCash",
                    await DrawerCash.TooLittleAsync(authorization, shift.Balance, Money(command.Amount), cancellationToken) + " Nothing was saved."));

            var cash = await cashRecorder.RecordMovementAsync(new RecordCashMovementRequest(shift.SessionId, CashMovementKindContract.AccountPayout, command.Amount,
                Reason: note, ReferenceType: ReferenceType, ReferenceId: payoutId, RecordedBy: by), cancellationToken);
            if (!cash.IsSuccess)
                return Result.Failure<decimal>(Error.Failure("POS.AccountPayout.CashFailed", $"The cash could not be taken from the drawer: {cash.ErrorMessage} Nothing was saved."));
        }

        return Result.Success(account.BalanceAfter);
    }

    /// <summary>The printer-independent paid-out receipt: the customer, the money given back and how, the balance after it, the signature.</summary>
    public ReceiptDocument PayOutReceipt(PayOutAccountCommand command, Guid payoutId, string customer, decimal balanceAfter, PosReceiptOptions options)
    {
        var clock = timeProvider ?? TimeProvider.System;
        var method = command.Method == POSPaymentMethod.Other && !string.IsNullOrWhiteSpace(command.MethodDetail)
            ? $"{command.Method} ({command.MethodDetail.Trim()})"
            : command.Method.ToString();
        return new ReceiptDocument(options.StoreName, options.HeaderLines ?? [], "P-" + payoutId.ToString("N")[..8].ToUpperInvariant(),
            TimeZoneInfo.ConvertTime(clock.GetUtcNow(), clock.LocalTimeZone), currentUser is { IsAuthenticated: true } me ? me.UserName : null, [], command.Amount,
            new ReceiptPayment(method, command.Amount), options.FooterLines ?? [],
            Account: new ReceiptAccount(customer, balanceAfter, Note: string.IsNullOrWhiteSpace(command.Note) ? null : command.Note.Trim()) { IsPayOut = true });
    }

    private static string Money(decimal value) => value.ToString("0.00", CultureInfo.InvariantCulture);
}

/// <summary>What the receipt printer or the drawer could not do after money moved (the money stands; a missing device is not a problem).</summary>
internal static class AccountDevices
{
    public static async Task NoticeIfFailedAsync(List<POSHardwareNotice> notices, string device, string what, string done, Func<Task<Result>> call)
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
            notices.Add(new POSHardwareNotice(device, result.Error.Code, $"The {done} and saved, but {what}: {result.Error.Description}"));
    }
}

/// <summary>MISS-12d: the short statement of the customer attached to the till's sale, on the receipt printer.</summary>
public sealed record PrintAccountStatementCommand(Guid CustomerId);

/// <summary>
/// MISS-12d (owner, 2026-12-10: "Print statement" on the till's account line): anyone who may sell; the statement itself is built and
/// printed by the customer accounts module (CustomerAccounts.Contracts IAccountStatementSlips), in the language the app is showing.
/// </summary>
public sealed class PrintAccountStatementCommandHandler(IAuthorizationService authorization, IAccountStatementSlips? slips = null)
{
    public async Task<Result> HandleAsync(PrintAccountStatementCommand command, CancellationToken cancellationToken = default)
    {
        var allowed = await authorization.AuthorizeAsync(POS.Application.Security.POSCapabilities.CreateSale, cancellationToken);
        if (allowed.IsFailure) return allowed;
        if (slips is null)
            return Result.Failure(Error.Conflict("POS.AccountStatement.AccountsUnavailable", "Statements need the customer accounts module, which is not installed."));

        var printed = await slips.PrintShortAsync(command.CustomerId, cancellationToken);
        return printed.IsSuccess ? Result.Success()
            : Result.Failure(Error.Failure("POS.AccountStatement.Failed", printed.ErrorMessage ?? "The statement could not be printed."));
    }
}
