using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using CustomerAccounts.Application.Commands;
using CustomerAccounts.Application.Printing;
using CustomerAccounts.Application.Queries;
using CustomerAccounts.Application.Security;
using CustomerAccounts.Contracts.Interfaces;
using CustomerAccounts.Contracts.Models;
using CustomerAccounts.UI.Resources;
using Platform.Application.Abstractions.Authorization;
using Platform.Core.Results;
using Platform.Presentation.Actions;
using Platform.Presentation.Mvvm;
using Platform.Presentation.Printing;
using Platform.Presentation.Screens;

namespace CustomerAccounts.UI.ViewModels;

/// <summary>One customer and their account as the list shows it ("–" where there is nothing).</summary>
public sealed record AccountRow(AccountRowResult Row)
{
    public CustomerAccountResult Account => Row.Account;
    public string OwesText => Account.Balance > 0m ? Money(Account.Balance) : "–";
    public string InFavourText => Account.InFavour > 0m ? Money(Account.InFavour) : "–";
    public string LimitText => Account.CreditLimit > 0m ? Money(Account.CreditLimit) : AccountsText.NoCredit;
    public string OverdueText => Account.Overdue > 0m ? Money(Account.Overdue) : "–";
    public bool IsOverdue => Account.Overdue > 0m;
    public string DueSinceText => Account.DueSince is { } since ? CustomerAccountsViewModel.LocalDate(since) : string.Empty;

    internal static string Money(decimal value) => value.ToString("N2", CultureInfo.CurrentCulture);
}

/// <summary>One line of a statement: when, what (with its receipt number), charged or paid, the balance after it, the note and who.</summary>
public sealed record StatementRow(string WhenText, string WhatText, string ChargedText, string PaidText, string BalanceText, string? Note, string? By);

/// <summary>What the side panel shows: the account's summary, or one of its forms.</summary>
public enum AccountPanelMode
{
    Summary,
    Terms,
    Opening,
    Receive,
    PayOut,
}

/// <summary>
/// MISS-12c - the Customer accounts screen (owner's choices 2026-12-10):
///   - the list of customers with what they owe, what is in their favour, the limit and what is overdue; "Only owing" / "Only overdue" are
///     the overdue list (most owed first);
///   - beside it, the chosen customer's account: the summary and its buttons - Statement, Receive payment..., Pay out..., Credit terms...,
///     Opening balance... - each form in the same panel;
///   - the statement full width in place of the list (From / To, Back to accounts).
/// Terms and the opening balance are this module's commands (accounts.account.manage); money in and out goes through the till's cash desk
/// (IAccountCashDesk: its permission, this computer's drawer, its receipts) and is offered only when the till is installed. Reading needs
/// accounts.account.view. Every action through the per-action runner.
/// </summary>
public sealed class CustomerAccountsViewModel : ViewModelBase, INavigationAware, IScreenRequestHandler
{
    private readonly IUiActionRunner _runner;
    private readonly IDocumentPrinter? _pagePrinter;
    private readonly ICurrentUser? _currentUser;
    private AccountStatementResult? _statement;   // MISS-12d: the statement on screen, for "Print..."
    private AccountRow? _statementOf;
    private string _searchText = string.Empty;
    private bool _onlyOwing, _onlyOverdue, _canManage, _canTakeMoney, _isStatementShown;
    private AccountRow? _selected;
    private string? _resultInfo;
    private AccountPanelMode _panelMode;
    private string _limitText = string.Empty, _daysText = string.Empty, _amountText = string.Empty, _noteText = string.Empty;
    private AccountMoneyMethodContract _method = AccountMoneyMethodContract.Cash;
    private DateTime _statementFrom, _statementTo;
    private string? _statementTitle, _openingText, _closingText;

    public CustomerAccountsViewModel(IUiActionRunner runner, IDocumentPrinter? pagePrinter = null, ICurrentUser? currentUser = null)
    {
        _runner = runner;
        (_pagePrinter, _currentUser) = (pagePrinter, currentUser);
        // MISS-12d (owner's choices): the short statement on the receipt printer; the full one on A4 through the Windows print dialog
        PrintSlipCommand = Command(PrintSlipAsync, () => Selected is not null && IsSummary);
        PrintPagesCommand = Command(PrintPagesAsync, () => IsStatementShown && _statement is not null && _pagePrinter is not null);
        var today = DateTime.Today;
        (_statementFrom, _statementTo) = (new DateTime(today.Year, today.Month, 1).AddMonths(-1), today);   // owner: from the 1st of last month

        SearchCommand = Command(() => LoadAsync(CancellationToken.None));
        TermsCommand = Command(() => OpenForm(AccountPanelMode.Terms), () => Selected is not null && CanManage && IsSummary);
        OpeningCommand = Command(() => OpenForm(AccountPanelMode.Opening), () => Selected is { Account.HasOpening: false } && CanManage && IsSummary);
        ReceiveCommand = Command(() => OpenForm(AccountPanelMode.Receive), () => Selected is not null && CanTakeMoney && IsSummary);
        PayOutCommand = Command(() => OpenForm(AccountPanelMode.PayOut), () => Selected is { Account.InFavour: > 0m } && CanTakeMoney && IsSummary);
        CancelFormCommand = Command(() => { PanelMode = AccountPanelMode.Summary; return Task.CompletedTask; }, () => !IsSummary);
        SaveFormCommand = Command(SaveFormAsync, () => Selected is not null && !IsSummary);
        StatementCommand = Command(ShowStatementAsync, () => Selected is not null);
        BackToAccountsCommand = Command(() => { IsStatementShown = false; return Task.CompletedTask; }, () => IsStatementShown);
    }

    public ObservableCollection<AccountRow> Accounts { get; } = [];
    public ObservableCollection<StatementRow> StatementLines { get; } = [];

    public ICommand SearchCommand { get; }
    public ICommand TermsCommand { get; }
    public ICommand OpeningCommand { get; }
    public ICommand ReceiveCommand { get; }
    public ICommand PayOutCommand { get; }
    public ICommand CancelFormCommand { get; }
    public ICommand SaveFormCommand { get; }
    public ICommand StatementCommand { get; }
    public ICommand BackToAccountsCommand { get; }
    public ICommand PrintSlipCommand { get; }
    public ICommand PrintPagesCommand { get; }

    /// <summary>A4 printing is available (the desktop's page printer).</summary>
    public bool CanPrintPages => _pagePrinter is not null;

    public string SearchText { get => _searchText; set => Set(ref _searchText, value); }

    /// <summary>The overdue list: only the customers who owe something.</summary>
    public bool OnlyOwing { get => _onlyOwing; set { if (Set(ref _onlyOwing, value)) _ = BusyAsync(() => LoadAsync(CancellationToken.None)); } }

    /// <summary>The overdue list: only the overdue accounts, most overdue first.</summary>
    public bool OnlyOverdue { get => _onlyOverdue; set { if (Set(ref _onlyOverdue, value)) _ = BusyAsync(() => LoadAsync(CancellationToken.None)); } }

    public string? ResultInfo { get => _resultInfo; private set => Set(ref _resultInfo, value); }

    /// <summary>The signed-in person may set limits, days to pay and opening balances (accounts.account.manage).</summary>
    public bool CanManage { get => _canManage; private set => Set(ref _canManage, value); }

    /// <summary>The till is installed and the signed-in person may take and pay out money there.</summary>
    public bool CanTakeMoney { get => _canTakeMoney; private set => Set(ref _canTakeMoney, value); }

    public AccountRow? Selected
    {
        get => _selected;
        set
        {
            if (!Set(ref _selected, value)) return;
            PanelMode = AccountPanelMode.Summary;
            foreach (var name in new[] { nameof(HasSelection), nameof(SelectedTitle), nameof(SummaryLines), nameof(OverdueLine) }) Raise(name);
        }
    }

    public bool HasSelection => Selected is not null;
    public string? SelectedTitle => Selected is { } s ? $"{s.Row.Code} {s.Row.Name}" : null;

    /// <summary>The account in a few lines: what they owe or have in their favour, the limit and what is left of it, the days to pay.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> SummaryLines => Selected?.Account is not { } a ? [] :
    [
        a.Balance >= 0m ? new(AccountsText.Owes, AccountRow.Money(a.Balance)) : new(AccountsText.InFavour, AccountRow.Money(a.InFavour)),
        new(AccountsText.Limit, a.CreditLimit > 0m ? AccountRow.Money(a.CreditLimit) : AccountsText.NoCredit),
        new(AccountsText.Available, AccountRow.Money(a.Available)),
        new(AccountsText.DaysToPay, a.DaysToPay.ToString(CultureInfo.CurrentCulture)),
    ];

    /// <summary>"300.00 overdue since 02/11/2026" (null when nothing is overdue).</summary>
    public string? OverdueLine => Selected?.Account is { IsOverdue: true, DueSince: { } since } a
        ? string.Format(CultureInfo.CurrentCulture, AccountsText.OverdueSince, a.Overdue, LocalDate(since))
        : null;

    // ---- the panel's forms

    public AccountPanelMode PanelMode
    {
        get => _panelMode;
        private set
        {
            if (!Set(ref _panelMode, value)) return;
            foreach (var name in new[] { nameof(IsSummary), nameof(IsTermsForm), nameof(IsOpeningForm), nameof(IsMoneyForm), nameof(FormTitle), nameof(SaveText) }) Raise(name);
        }
    }

    public bool IsSummary => PanelMode == AccountPanelMode.Summary;
    public bool IsTermsForm => PanelMode == AccountPanelMode.Terms;
    public bool IsOpeningForm => PanelMode == AccountPanelMode.Opening;
    public bool IsMoneyForm => PanelMode is AccountPanelMode.Receive or AccountPanelMode.PayOut;

    public string FormTitle => PanelMode switch
    {
        AccountPanelMode.Terms => AccountsText.TermsTitle,
        AccountPanelMode.Opening => AccountsText.OpeningTitle,
        AccountPanelMode.Receive => AccountsText.ReceiveTitle,
        AccountPanelMode.PayOut => AccountsText.PayOutTitle,
        _ => string.Empty,
    };

    public string SaveText => PanelMode switch
    {
        AccountPanelMode.Receive => AccountsText.TakePayment,
        AccountPanelMode.PayOut => AccountsText.PayOutButton,
        _ => AccountsText.Save,
    };

    public string LimitText { get => _limitText; set => Set(ref _limitText, value); }
    public string DaysText { get => _daysText; set => Set(ref _daysText, value); }

    /// <summary>The amount of the opening balance (negative: money in the customer's favour), the payment or the money paid out.</summary>
    public string AmountText { get => _amountText; set => Set(ref _amountText, value); }

    public string NoteText { get => _noteText; set => Set(ref _noteText, value); }

    // the Cash | Card | Bank transfer segments
    public bool IsCash { get => _method == AccountMoneyMethodContract.Cash; set { if (value) SetMethod(AccountMoneyMethodContract.Cash); } }
    public bool IsCard { get => _method == AccountMoneyMethodContract.Card; set { if (value) SetMethod(AccountMoneyMethodContract.Card); } }
    public bool IsBankTransfer { get => _method == AccountMoneyMethodContract.BankTransfer; set { if (value) SetMethod(AccountMoneyMethodContract.BankTransfer); } }

    private void SetMethod(AccountMoneyMethodContract method)
    {
        _method = method;
        foreach (var name in new[] { nameof(IsCash), nameof(IsCard), nameof(IsBankTransfer) }) Raise(name);
    }

    // ---- the statement (full width, in place of the list)

    public bool IsStatementShown { get => _isStatementShown; private set { if (Set(ref _isStatementShown, value)) Raise(nameof(IsListShown)); } }
    public bool IsListShown => !IsStatementShown;
    public DateTime StatementFrom { get => _statementFrom; set => Set(ref _statementFrom, value.Date); }
    public DateTime StatementTo { get => _statementTo; set => Set(ref _statementTo, value.Date); }
    public string? StatementTitle { get => _statementTitle; private set => Set(ref _statementTitle, value); }
    public string? OpeningBalanceText { get => _openingText; private set => Set(ref _openingText, value); }
    public string? ClosingBalanceText { get => _closingText; private set => Set(ref _closingText, value); }

    // ---- loading

    public Task OnNavigatedToAsync(CancellationToken cancellationToken = default) => BusyAsync(async () =>
    {
        var may = await _runner.QueryAsync(async (scope, ct) =>
        {
            var manage = scope.Find<IAuthorizationService>() is { } authorization && await authorization.IsAllowedAsync(CustomerAccountsCapabilities.ManageAccounts, ct);
            var money = scope.Find<IAccountCashDesk>() is { } desk && await desk.CanUseAsync(ct);
            return (manage, money);
        }, cancellationToken);
        (CanManage, CanTakeMoney) = may.IsSuccess ? may.Value : (false, false);
        await LoadAsync(cancellationToken);
    });

    /// <summary>"Account..." on the Customers screen: this customer's account, chosen.</summary>
    public async Task OnRequestAsync(ScreenRequest request, CancellationToken cancellationToken = default)
    {
        if (!string.Equals(request.Kind, ScreenRequests.CustomerAccount, StringComparison.OrdinalIgnoreCase)) return;
        await BusyAsync(async () =>
        {
            (_onlyOwing, _onlyOverdue, IsStatementShown) = (false, false, false);
            Raise(nameof(OnlyOwing));
            Raise(nameof(OnlyOverdue));
            await LoadAsync(cancellationToken, [request.Id]);
            Selected = Accounts.FirstOrDefault(a => a.Row.CustomerId == request.Id);
        });
    }

    private async Task LoadAsync(CancellationToken cancellationToken, IReadOnlyCollection<Guid>? only = null)
    {
        var query = new ListAccountRowsQuery(SearchText.Trim(), OnlyOwing, OnlyOverdue, only);
        var loaded = await _runner.RunAsync((scope, ct) => scope.Get<ListAccountRowsQueryHandler>().HandleAsync(query, ct), cancellationToken);
        if (!Accept(loaded)) return;

        var selectedId = Selected?.Row.CustomerId;
        Accounts.Clear();
        foreach (var row in loaded.Value) Accounts.Add(new AccountRow(row));
        Selected = Accounts.FirstOrDefault(a => a.Row.CustomerId == selectedId);
        ResultInfo = Accounts.Count == 0
            ? OnlyOverdue ? AccountsText.NoneOverdue : OnlyOwing ? AccountsText.NoneOwing : AccountsText.NoResults
            : null;
    }

    private Task OpenForm(AccountPanelMode mode)
    {
        if (Selected?.Account is not { } a) return Task.CompletedTask;
        (ErrorMessage, StatusMessage, NoteText) = (null, null, string.Empty);
        SetMethod(AccountMoneyMethodContract.Cash);
        switch (mode)
        {
            case AccountPanelMode.Terms:
                LimitText = a.CreditLimit.ToString("0.##", CultureInfo.CurrentCulture);
                DaysText = a.DaysToPay.ToString(CultureInfo.CurrentCulture);
                break;
            case AccountPanelMode.Opening:
                AmountText = string.Empty;
                break;
            case AccountPanelMode.Receive:
                AmountText = a.Balance > 0m ? a.Balance.ToString("0.00", CultureInfo.CurrentCulture) : string.Empty;
                break;
            case AccountPanelMode.PayOut:
                AmountText = a.InFavour.ToString("0.00", CultureInfo.CurrentCulture);
                break;
        }

        PanelMode = mode;
        return Task.CompletedTask;
    }

    private async Task SaveFormAsync()
    {
        if (Selected is not { } row) return;
        var customerId = row.Row.CustomerId;
        var note = string.IsNullOrWhiteSpace(NoteText) ? null : NoteText.Trim();
        string? done = null;
        switch (PanelMode)
        {
            case AccountPanelMode.Terms:
                if (!TryAmount(LimitText, allowZero: true, allowNegative: false, out var limit) || !int.TryParse(DaysText, NumberStyles.Integer, CultureInfo.CurrentCulture, out var days))
                {
                    Fail(AccountsText.TermsInvalid);
                    return;
                }

                var terms = await _runner.RunAsync((scope, ct) => scope.Get<SetCreditTermsCommandHandler>().HandleAsync(new SetCreditTermsCommand(customerId, limit, days), ct));
                if (!Accept(terms)) return;
                done = string.Format(CultureInfo.CurrentCulture, AccountsText.TermsSaved, row.Row.Name);
                break;

            case AccountPanelMode.Opening:
                if (!TryAmount(AmountText, allowZero: false, allowNegative: true, out var opening))
                {
                    Fail(AccountsText.AmountInvalid);
                    return;
                }

                var entered = await _runner.RunAsync((scope, ct) => scope.Get<SetOpeningBalanceCommandHandler>().HandleAsync(new SetOpeningBalanceCommand(customerId, opening, note), ct));
                if (!Accept(entered)) return;
                done = string.Format(CultureInfo.CurrentCulture, AccountsText.OpeningSaved, row.Row.Name);
                break;

            case AccountPanelMode.Receive or AccountPanelMode.PayOut:
                if (!TryAmount(AmountText, allowZero: false, allowNegative: false, out var amount))
                {
                    Fail(AccountsText.AmountInvalid);
                    return;
                }

                var (payOut, method) = (PanelMode == AccountPanelMode.PayOut, _method);
                var moved = await _runner.QueryAsync((scope, ct) => payOut
                    ? scope.Get<IAccountCashDesk>().PayOutAsync(customerId, amount, method, note, ct)
                    : scope.Get<IAccountCashDesk>().ReceiveAsync(customerId, amount, method, note, ct));
                if (!Accept(moved)) return;
                if (!moved.Value.IsSuccess)
                {
                    Fail(moved.Value.ErrorMessage);
                    return;
                }

                done = string.Format(CultureInfo.CurrentCulture, payOut ? AccountsText.PaidOut : AccountsText.Received, amount, moved.Value.ReceiptNumber, BalanceNow(moved.Value.BalanceAfter))
                    + (moved.Value.DeviceNotice is { } notice ? " " + notice : string.Empty);
                break;
        }

        PanelMode = AccountPanelMode.Summary;
        await LoadAsync(CancellationToken.None);
        StatusMessage = done;
    }

    private async Task ShowStatementAsync()
    {
        if (Selected is not { } row) return;
        if (StatementTo < StatementFrom)
        {
            Fail(AccountsText.PeriodInvalid);
            return;
        }

        // local days, the last one included
        var from = DateTime.SpecifyKind(StatementFrom, DateTimeKind.Local).ToUniversalTime();
        var to = DateTime.SpecifyKind(StatementTo.AddDays(1), DateTimeKind.Local).ToUniversalTime();
        var customerId = row.Row.CustomerId;
        var statement = await _runner.RunAsync((scope, ct) => scope.Get<GetAccountStatementQueryHandler>().HandleAsync(new GetAccountStatementQuery(customerId, from, to), ct));
        if (!Accept(statement)) return;

        (_statement, _statementOf) = (statement.Value, row);
        StatementLines.Clear();
        foreach (var line in statement.Value.Lines) StatementLines.Add(ToRow(line));
        StatementTitle = string.Format(CultureInfo.CurrentCulture, AccountsText.StatementOf, $"{row.Row.Code} {row.Row.Name}");
        OpeningBalanceText = Signed(statement.Value.OpeningBalance);
        ClosingBalanceText = Signed(statement.Value.ClosingBalance);
        (ErrorMessage, StatusMessage) = (null, StatementLines.Count == 0 ? AccountsText.StatementEmpty : null);
        IsStatementShown = true;
    }

    private async Task PrintSlipAsync()
    {
        if (Selected is not { } row) return;
        var customerId = row.Row.CustomerId;
        var printed = await _runner.RunAsync((scope, ct) => scope.Get<PrintStatementSlipCommandHandler>().HandleAsync(new PrintStatementSlipCommand(customerId), ct));
        if (!Accept(printed)) return;
        StatusMessage = string.Format(CultureInfo.CurrentCulture, AccountsText.SlipPrinted, row.Row.Name);
    }

    private async Task PrintPagesAsync()
    {
        if (_statement is not { } statement || _statementOf is not { } row || _pagePrinter is null) return;
        var shop = await _runner.QueryAsync((scope, ct) => Task.FromResult(scope.Find<StatementPrintOptions>()));
        var document = StatementPages(statement, row, shop.IsSuccess ? shop.Value : null, _currentUser is { IsAuthenticated: true } me ? me.DisplayName : null,
            StatementFrom, StatementTo, DateTime.Now);
        var outcome = await _pagePrinter.PrintAsync(document, $"{AccountsText.Statement} {row.Row.Code} {row.Row.Name}");
        if (outcome.Cancelled) return;
        if (!outcome.Printed)
        {
            Fail(outcome.ErrorMessage);
            return;
        }

        StatusMessage = AccountsText.PagesSent;
    }

    /// <summary>
    /// MISS-12d: the full statement as an A4 document in the language the app shows - the shop's name and receipt lines on top, the customer,
    /// the period, when and by whom it was printed, the limit and days to pay, the balance at the start, every entry, the balance at the end
    /// (bold), what is overdue.
    /// </summary>
    public static PrintableDocument StatementPages(AccountStatementResult statement, AccountRow row, StatementPrintOptions? shop, string? printedBy,
        DateTime from, DateTime to, DateTime printedAt)
    {
        var a = row.Account;
        var header = new List<string>();
        if (!string.IsNullOrWhiteSpace(shop?.StoreName)) header.Add(shop.StoreName);
        header.AddRange(shop?.HeaderLines ?? []);

        var printed = "‎" + printedAt.ToString("g", CultureInfo.CurrentCulture) + "‎";   // keeps its order in Arabic
        List<PrintableField> about =
        [
            new(AccountsText.CustomerLabel, $"{row.Row.Code} {row.Row.Name}", Strong: true),
            new(AccountsText.PeriodLabel, "‎" + from.ToString("d", CultureInfo.CurrentCulture) + " - " + to.ToString("d", CultureInfo.CurrentCulture) + "‎"),
            new(AccountsText.PrintedLabel, printedBy is null ? printed : string.Format(CultureInfo.CurrentCulture, AccountsText.PrintedBy, printed, printedBy)),
            new(AccountsText.Limit, a.CreditLimit > 0m ? AccountRow.Money(a.CreditLimit) : AccountsText.NoCredit),
            new(AccountsText.DaysToPay, a.DaysToPay.ToString(CultureInfo.CurrentCulture)),
        ];

        var rows = statement.Lines.Select(ToRow)
            .Select(r => (IReadOnlyList<string>)[r.WhenText, r.WhatText, r.ChargedText, r.PaidText, r.BalanceText, r.Note ?? string.Empty]).ToList();
        List<PrintableBlock> blocks =
        [
            new PrintableFields(about),
            new PrintableFields([new(AccountsText.OpeningLine, Signed(statement.OpeningBalance))]),
            new PrintableTable(
            [
                new(AccountsText.When, 1.4), new(AccountsText.What, 2.1), new(AccountsText.Charged, 1, IsNumber: true), new(AccountsText.Paid, 1, IsNumber: true),
                new(AccountsText.Balance, 1.1, IsNumber: true), new(AccountsText.Note, 1.6),
            ], rows, [string.Empty, AccountsText.ClosingLine, string.Empty, string.Empty, Signed(statement.ClosingBalance), string.Empty]),
        ];
        if (rows.Count == 0) blocks.Insert(2, new PrintableHeading(AccountsText.StatementEmpty));
        if (a is { IsOverdue: true, DueSince: { } since })
            blocks.Add(new PrintableFields([new(AccountsText.Overdue, string.Format(CultureInfo.CurrentCulture, AccountsText.OverdueSince, a.Overdue, LocalDate(since)), Strong: true)]));

        return new PrintableDocument(string.Format(CultureInfo.CurrentCulture, AccountsText.StatementOf, $"{row.Row.Code} {row.Row.Name}"), header, blocks,
            (AccountsText.Culture ?? CultureInfo.CurrentUICulture).TextInfo.IsRightToLeft)
        {
            PageNumberFormat = AccountsText.PageOf,
        };
    }

    private static StatementRow ToRow(AccountStatementLine line)
    {
        var number = line.ReferenceId is { } id ? id.ToString("N")[..8].ToUpperInvariant() : null;
        var what = line.Kind switch
        {
            AccountEntryKindContract.Opening => AccountsText.KindOpening,
            AccountEntryKindContract.Sale => $"{AccountsText.KindSale} ‎S-{number}‎",
            AccountEntryKindContract.Payment => $"{AccountsText.KindPayment} ‎P-{number}‎",
            AccountEntryKindContract.Return => $"{AccountsText.KindReturn} ‎R-{number}‎",
            _ => $"{AccountsText.KindPaidOut} ‎P-{number}‎",
        };
        return new StatementRow(LocalDate(line.At, withTime: true), what,
            line.Amount > 0m ? AccountRow.Money(line.Amount) : string.Empty,
            line.Amount < 0m ? AccountRow.Money(-line.Amount) : string.Empty,
            Signed(line.BalanceAfter), line.Note, line.RecordedBy);
    }

    /// <summary>A balance: what is owed as it is, money in the customer's favour with a minus (kept in its order in Arabic).</summary>
    private static string Signed(decimal balance) => balance < 0m ? "‎-" + AccountRow.Money(-balance) + "‎" : AccountRow.Money(balance);

    private static string BalanceNow(decimal balance) => balance switch
    {
        > 0m => string.Format(CultureInfo.CurrentCulture, AccountsText.BalanceNowOwes, balance),
        < 0m => string.Format(CultureInfo.CurrentCulture, AccountsText.BalanceNowInFavour, -balance),
        _ => AccountsText.BalanceNowNothing,
    };

    /// <summary>A UTC time on the shop's clock, between left-to-right marks so it keeps its order in Arabic.</summary>
    internal static string LocalDate(DateTime utc, bool withTime = false)
    {
        var local = DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToLocalTime();
        return "‎" + local.ToString(withTime ? "g" : "d", CultureInfo.CurrentCulture) + "‎";
    }

    private static bool TryAmount(string text, bool allowZero, bool allowNegative, out decimal amount)
        => decimal.TryParse(text, NumberStyles.Number, CultureInfo.CurrentCulture, out amount)
           && decimal.Round(amount, 2) == amount && (amount > 0m || (allowZero && amount == 0m) || (allowNegative && amount < 0m));

    private void Fail(string? message)
    {
        ErrorMessage = string.IsNullOrWhiteSpace(message) ? AccountsText.ActionFailed : message;
        StatusMessage = null;
    }
}
