using System.Globalization;
using System.Windows.Input;
using POS.Contracts.Interfaces;
using POS.Contracts.Models;
using POS.UI.Resources;

namespace POS.UI.ViewModels;

/// <summary>
/// MISS-12b - selling on credit at the till (owner's choices 2026-12-08):
///   - one line under the attached customer: what they owe, the limit, what is overdue (warning colour), with "Receive payment..." beside it;
///   - a big "On account" button beside Checkout puts everything still due on the account in one tap (a split pays the rest through the
///     payment box first); it reads "From account" when the money in the customer's favour pays it all;
///   - "Receive payment..." is a till mode like return mode: the amount, Cash | Card | Other, a note, a big "Take payment";
///   - a return of a sale made to a customer says what comes off their account, and offers "Keep on account".
/// The till only asks; every rule is checked again by the handlers (POS.Application).
/// </summary>
public sealed partial class PosViewModel
{
    private static readonly PaymentChoice KeepOnAccountChoice = new(POSPaymentMethod.Account, PosText.KeepOnAccount);

    private POSCustomerAccount? _customerAccount;
    private Guid? _cartCustomerId;
    private bool _canSellOnCredit;
    private bool _isPaymentMode;
    private string _accountPaymentAmountText = string.Empty;
    private string _accountPaymentNote = string.Empty;
    private PaymentChoice _accountPaymentMethod = null!;

    public ICommand PutOnAccountCommand { get; private set; } = null!;
    public ICommand StartAccountPaymentCommand { get; private set; } = null!;
    public ICommand TakeAccountPaymentCommand { get; private set; } = null!;
    public ICommand PrintStatementCommand { get; private set; } = null!;

    private void InitAccount()
    {
        _accountPaymentMethod = PaymentMethods[0];
        PutOnAccountCommand = Command(PutOnAccountAsync, () => CanPutOnAccount);
        StartAccountPaymentCommand = Command(() => { EnterPaymentMode(); return Task.CompletedTask; }, () => HasAccountLine && !IsReturnMode && !IsPaymentMode);
        TakeAccountPaymentCommand = Command(TakeAccountPaymentAsync, () => CanTakeAccountPayment);
        PrintStatementCommand = Command(PrintStatementAsync, () => HasAccountLine && !IsReturnMode && !IsPaymentMode);
    }

    // ---- the attached customer's account line

    /// <summary>The attached customer's account (null: no customer, or no customer accounts module).</summary>
    public POSCustomerAccount? CustomerAccount
    {
        get => _customerAccount;
        private set
        {
            if (!Set(ref _customerAccount, value)) return;
            foreach (var name in new[] { nameof(HasAccountLine), nameof(AccountText), nameof(AccountOverdueText), nameof(IsAccountOverdue), nameof(CanPutOnAccount),
                         nameof(OnAccountText), nameof(ShowsOnAccount), nameof(PaymentModeAccountText) }) Raise(name);
        }
    }

    /// <summary>The signed-in person may sell on credit (pos.credit.sell); the handler checks again.</summary>
    public bool CanSellOnCredit
    {
        get => _canSellOnCredit;
        private set
        {
            if (Set(ref _canSellOnCredit, value)) { Raise(nameof(ShowsOnAccount)); Raise(nameof(CanPutOnAccount)); }
        }
    }

    public bool HasAccountLine => CustomerAccount is not null;

    /// <summary>"Owes 1,250.00 of 5,000.00", "Owes 300.00 · no credit", "40.00 in their favour · limit 500.00", "Owes nothing · no credit".</summary>
    public string? AccountText => CustomerAccount is { } a ? AccountLine(a) : null;

    /// <summary>"300.00 overdue since 02/11/2026" (null when nothing is overdue).</summary>
    public string? AccountOverdueText => CustomerAccount is { IsOverdue: true, DueSince: { } since } a
        ? string.Format(CultureInfo.CurrentCulture, PosText.AccountOverdue, a.Overdue, Ltr(since.ToLocalTime().ToString("d", CultureInfo.CurrentCulture)))
        : null;

    public bool IsAccountOverdue => CustomerAccount?.IsOverdue == true;

    private static string AccountLine(POSCustomerAccount a)
    {
        var balance = a.Balance switch
        {
            > 0m when a.CreditLimit > 0m => string.Format(CultureInfo.CurrentCulture, PosText.AccountOwesOfLimit, a.Balance, a.CreditLimit),
            > 0m => string.Format(CultureInfo.CurrentCulture, PosText.AccountOwes, a.Balance),
            < 0m => string.Format(CultureInfo.CurrentCulture, PosText.AccountInFavour, a.InFavour),
            _ => PosText.AccountOwesNothing,
        };
        if (a.Balance > 0m && a.CreditLimit > 0m) return balance;   // "Owes 1,250.00 of 5,000.00" says the limit already
        return balance + " · " + (a.CreditLimit > 0m ? string.Format(CultureInfo.CurrentCulture, PosText.AccountLimit, a.CreditLimit) : PosText.AccountNoCredit);
    }

    /// <summary>The cart's customer as last shown: another one (or none) means the account line is out of date until it is read again.</summary>
    private void OnCartCustomer(Guid? customerId)
    {
        _cartCustomerId = customerId;
        if (CustomerAccount is { } shown && shown.CustomerId != customerId) CustomerAccount = null;
    }

    private async Task RefreshAccountAsync(CancellationToken cancellationToken)
    {
        if (_cartCustomerId is not { } customerId)
        {
            CustomerAccount = null;
            return;
        }

        var read = await _runner.QueryAsync((scope, ct) => scope.Get<IPOSReader>().GetCustomerAccountAsync(customerId, ct), cancellationToken);
        CustomerAccount = read.IsSuccess && _cartCustomerId == customerId ? read.Value : null;   // a failed read only hides the line
    }

    // ---- "On account" beside Checkout

    /// <summary>The button shows for an attached customer whose money in their favour can pay, or to someone allowed to sell on credit.</summary>
    public bool ShowsOnAccount => CustomerAccount is { } a && (CanSellOnCredit || a.InFavour > 0m);

    /// <summary>"From account" when the money in the customer's favour pays all that is due; "On account" otherwise.</summary>
    public string OnAccountText => CustomerAccount?.PaysFromFavour(AmountDue) == true ? PosText.FromAccount : PosText.OnAccount;

    public bool CanPutOnAccount => ShowsOnAccount && _cartId.HasValue && Items.Count > 0 && AmountDue > 0m && !IsBusy
        && Payments.All(p => p.Request.Method != POSPaymentMethod.Account);

    private async Task PutOnAccountAsync()
    {
        if (_cartId is not { } cartId || _sessionId is not { } sessionId) return;

        var (total, due) = (Total, AmountDue);
        _scanner?.BindCart(null);   // a scan must not land in the cart that is being sold
        try
        {
            await SellAsync(cartId, sessionId, total, new POSPaymentRequest(POSPaymentMethod.Account, Amount: due));
        }
        finally
        {
            BindScanner();
        }
    }

    /// <summary>"They owe 950.00 now.", "They owe nothing now.", "40.00 is in their favour now."</summary>
    private static string BalanceNow(decimal balance) => balance switch
    {
        > 0m => string.Format(CultureInfo.CurrentCulture, PosText.BalanceNowOwes, balance),
        < 0m => string.Format(CultureInfo.CurrentCulture, PosText.BalanceNowInFavour, -balance),
        _ => PosText.BalanceNowNothing,
    };

    // ---- "Receive payment..." mode

    public bool IsPaymentMode
    {
        get => _isPaymentMode;
        private set
        {
            if (!Set(ref _isPaymentMode, value)) return;
            foreach (var name in new[] { nameof(IsSelling), nameof(PaymentModeTitle), nameof(PaymentModeAccountText) }) Raise(name);
            BindScanner();
        }
    }

    /// <summary>"Receive payment from C-0012 Ahmed Ali".</summary>
    public string? PaymentModeTitle => IsPaymentMode ? string.Format(CultureInfo.CurrentCulture, PosText.PaymentModeTitle, CustomerText) : null;

    /// <summary>The customer's account line again, with what is overdue, above the payment.</summary>
    public string? PaymentModeAccountText => IsPaymentMode && CustomerAccount is { } a
        ? AccountOverdueText is { } overdue ? AccountLine(a) + " · " + overdue : AccountLine(a)
        : null;

    /// <summary>The amount the customer pays, as typed (it starts at what they owe).</summary>
    public string AccountPaymentAmountText { get => _accountPaymentAmountText; set => Set(ref _accountPaymentAmountText, value); }

    /// <summary>Cash, card or other.</summary>
    public PaymentChoice AccountPaymentMethod
    {
        get => _accountPaymentMethod;
        set
        {
            if (!Set(ref _accountPaymentMethod, value)) return;
            foreach (var name in new[] { nameof(IsAccountPaymentCash), nameof(IsAccountPaymentCard), nameof(IsAccountPaymentOther), nameof(AccountPaymentNeedsNote) }) Raise(name);
        }
    }

    // the Cash | Card | Other segments
    public bool IsAccountPaymentCash { get => AccountPaymentMethod.Method == POSPaymentMethod.Cash; set { if (value) AccountPaymentMethod = PaymentMethods[0]; } }
    public bool IsAccountPaymentCard { get => AccountPaymentMethod.Method == POSPaymentMethod.Card; set { if (value) AccountPaymentMethod = PaymentMethods[1]; } }
    public bool IsAccountPaymentOther { get => AccountPaymentMethod.Method == POSPaymentMethod.Other; set { if (value) AccountPaymentMethod = PaymentMethods[2]; } }

    /// <summary>Printed on the payment receipt and kept on the account; for "Other" it also says how they paid (required).</summary>
    public string AccountPaymentNote { get => _accountPaymentNote; set => Set(ref _accountPaymentNote, value); }

    public bool AccountPaymentNeedsNote => AccountPaymentMethod.Method == POSPaymentMethod.Other;

    public bool CanTakeAccountPayment => IsPaymentMode && !IsBusy && _cartCustomerId.HasValue && !string.IsNullOrWhiteSpace(AccountPaymentAmountText)
        && (!AccountPaymentNeedsNote || !string.IsNullOrWhiteSpace(AccountPaymentNote));

    private void EnterPaymentMode()
    {
        IsRecentShown = false;
        AccountPaymentMethod = PaymentMethods[0];
        AccountPaymentNote = string.Empty;
        AccountPaymentAmountText = CustomerAccount is { Owes: > 0m } a ? a.Owes.ToString("0.00", CultureInfo.CurrentCulture) : string.Empty;
        (ErrorMessage, StatusMessage) = (null, null);
        IsPaymentMode = true;
    }

    private void LeavePaymentMode() => IsPaymentMode = false;

    private async Task TakeAccountPaymentAsync()
    {
        if (_cartCustomerId is not { } customerId) return;
        if (!decimal.TryParse(AccountPaymentAmountText, NumberStyles.Number, CultureInfo.CurrentCulture, out var amount) || amount <= 0m || decimal.Round(amount, 2) != amount)
        {
            Fail(PosText.PaymentAmountInvalid);
            return;
        }

        var method = AccountPaymentMethod.Method;
        var note = string.IsNullOrWhiteSpace(AccountPaymentNote) ? null : AccountPaymentNote.Trim();
        var detail = method == POSPaymentMethod.Other ? note : null;
        var taken = await _runner.QueryAsync((scope, ct) => scope.Get<IPOSService>().ReceiveAccountPaymentAsync(customerId, amount, method, detail, note, ct));
        if (!Accept(taken)) return;
        if (!taken.Value.IsSuccess)
        {
            Fail(taken.Value.ErrorMessage);
            return;
        }

        LeavePaymentMode();
        await RefreshAccountAsync(CancellationToken.None);
        HardwareMessage = taken.Value.HardwareNotices is { Count: > 0 } notices ? string.Join(" ", notices.Select(n => n.Message)) : null;
        StatusMessage = string.Format(CultureInfo.CurrentCulture, PosText.AccountPaymentReceived, taken.Value.Amount, AccountPaymentMethod.Text,
            Ltr(taken.Value.ReceiptNumber), BalanceNow(taken.Value.BalanceAfter));
    }

    /// <summary>MISS-12d (owner's choice): the attached customer's short statement on the receipt printer.</summary>
    private async Task PrintStatementAsync()
    {
        if (_cartCustomerId is not { } customerId) return;
        var printed = await _runner.QueryAsync((scope, ct) => scope.Get<IPOSService>().PrintAccountStatementAsync(customerId, ct));
        if (!Accept(printed)) return;
        if (!printed.Value.IsSuccess)
        {
            Fail(printed.Value.ErrorMessage);
            return;
        }

        StatusMessage = PosText.StatementPrinted;
    }

    // ---- a return of a sale made to a customer

    /// <summary>
    /// "40.00 comes off what the customer owes; 20.00 goes back by Cash." / "All 60.00 is kept on the customer's account." (null: nothing goes
    /// to an account).
    /// </summary>
    public string? ReturnAccountText
    {
        get
        {
            if (ReturnSale is not { } sale || RefundTotal <= 0m) return null;
            if (RefundMethod.Method == POSPaymentMethod.Account)
                return string.Format(CultureInfo.CurrentCulture, PosText.ReturnKeptOnAccount, RefundTotal);
            var toAccount = sale.AccountPartOf(RefundTotal);
            if (toAccount <= 0m) return null;
            return toAccount >= RefundTotal
                ? string.Format(CultureInfo.CurrentCulture, PosText.ReturnAllToAccount, toAccount)
                : string.Format(CultureInfo.CurrentCulture, PosText.ReturnPartToAccount, toAccount, RefundTotal - toAccount, RefundMethod.Text);
        }
    }
}
