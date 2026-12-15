using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using Accounting.Application.Commands;
using Accounting.Application.Models;
using Accounting.Application.Queries;
using Accounting.Application.Security;
using Accounting.Contracts.Interfaces;
using Accounting.Contracts.Models;
using Accounting.UI.Resources;
using Platform.Application.Abstractions.Authorization;
using Platform.Presentation.Actions;
using Platform.Presentation.Mvvm;
using Platform.Presentation.Screens;

namespace Accounting.UI.ViewModels;

/// <summary>One supplier and their account as the list shows it ("–" where there is nothing).</summary>
public sealed record SupplierAccountRow(SupplierAccountRowResult Row)
{
    public SupplierAccountResult Account => Row.Account;
    public string OwedText => Account.Owed > 0m ? ExpensesViewModel.Money(Account.Owed) : "–";
    public string InFavourText => Account.InFavour > 0m ? ExpensesViewModel.Money(Account.InFavour) : "–";
    public string StatusText => Row.IsActive ? string.Empty : AccountingText.Inactive;
}

/// <summary>One line of a supplier's statement: when, what (with its document), owed more or less, the balance after it, the note and who.</summary>
public sealed record SupplierStatementRow(string WhenText, string WhatText, string AddedText, string PaidText, string BalanceText, string? Note, string? By);

public enum SupplierPanelMode
{
    Summary,
    Opening,
    Pay,
}

/// <summary>
/// MISS-13c - the Supplier accounts screen (owner's choices 2026-12-12: like Customer accounts, under "Accounts"):
///   - the suppliers with what the shop owes each and what is in its favour; "Only owing" lists the suppliers owed, most owed first;
///   - beside the list, the chosen supplier's account: what is owed and its buttons - Statement, Pay supplier..., Opening balance... - each
///     form in the same panel;
///   - the statement full width in place of the list (From / To, Back to suppliers).
/// Reading needs accounting.supplier.view; paying and the opening balance accounting.supplier.manage (checked by the handlers). Cash comes out
/// of this computer's drawer through the till's cash desk. The Suppliers screen's "Account..." opens the chosen supplier's account.
/// </summary>
public sealed class SupplierAccountsViewModel : ViewModelBase, INavigationAware, IScreenRequestHandler
{
    private readonly IUiActionRunner _runner;
    private readonly TimeProvider _clock;
    private string _searchText = string.Empty;
    private bool _onlyOwing, _canManage, _canUseCash, _isStatementShown;
    private SupplierAccountRow? _selected;
    private string? _resultInfo, _statementTitle, _openingText, _closingText;
    private SupplierPanelMode _panelMode;
    private string _amountText = string.Empty, _noteText = string.Empty;
    private AccountingPaymentMethodContract _method = AccountingPaymentMethodContract.BankTransfer;
    private DateTime _statementFrom, _statementTo;

    public SupplierAccountsViewModel(IUiActionRunner runner, TimeProvider? clock = null)
    {
        _runner = runner;
        _clock = clock ?? TimeProvider.System;
        var today = _clock.GetLocalNow().Date;
        (_statementFrom, _statementTo) = (new DateTime(today.Year, today.Month, 1).AddMonths(-1), today);   // as customers': from the 1st of last month

        SearchCommand = Command(() => LoadAsync(CancellationToken.None));
        PayCommand = Command(() => OpenForm(SupplierPanelMode.Pay), () => Selected is not null && CanManage && IsSummary);
        OpeningCommand = Command(() => OpenForm(SupplierPanelMode.Opening), () => Selected is { Account.HasOpening: false } && CanManage && IsSummary);
        CancelFormCommand = Command(() => { PanelMode = SupplierPanelMode.Summary; return Task.CompletedTask; }, () => !IsSummary);
        SaveFormCommand = Command(SaveFormAsync, () => Selected is not null && !IsSummary);
        StatementCommand = Command(ShowStatementAsync, () => Selected is not null);
        BackToListCommand = Command(() => { IsStatementShown = false; return Task.CompletedTask; }, () => IsStatementShown);
    }

    public ObservableCollection<SupplierAccountRow> Accounts { get; } = [];
    public ObservableCollection<SupplierStatementRow> StatementLines { get; } = [];

    public ICommand SearchCommand { get; }
    public ICommand PayCommand { get; }
    public ICommand OpeningCommand { get; }
    public ICommand CancelFormCommand { get; }
    public ICommand SaveFormCommand { get; }
    public ICommand StatementCommand { get; }
    public ICommand BackToListCommand { get; }

    public string SearchText { get => _searchText; set => Set(ref _searchText, value); }

    /// <summary>Only the suppliers the shop owes, most owed first.</summary>
    public bool OnlyOwing { get => _onlyOwing; set { if (Set(ref _onlyOwing, value)) _ = BusyAsync(() => LoadAsync(CancellationToken.None)); } }

    public string? ResultInfo { get => _resultInfo; private set => Set(ref _resultInfo, value); }

    /// <summary>The signed-in person may pay suppliers and enter opening balances.</summary>
    public bool CanManage { get => _canManage; private set => Set(ref _canManage, value); }

    /// <summary>This computer keeps a cash drawer: cash can be paid from it.</summary>
    public bool CanUseCash { get => _canUseCash; private set => Set(ref _canUseCash, value); }

    public SupplierAccountRow? Selected
    {
        get => _selected;
        set
        {
            if (!Set(ref _selected, value)) return;
            PanelMode = SupplierPanelMode.Summary;
            foreach (var name in new[] { nameof(HasSelection), nameof(SelectedTitle), nameof(BalanceLabel), nameof(BalanceText) }) Raise(name);
        }
    }

    public bool HasSelection => Selected is not null;
    public string? SelectedTitle => Selected is { } s ? $"{s.Row.Code} {s.Row.Name}" : null;

    /// <summary>"The shop owes" / "In the shop's favour" / "Nothing owed".</summary>
    public string? BalanceLabel => Selected?.Account is not { } a ? null
        : a.Balance > 0m ? AccountingText.ShopOwes : a.Balance < 0m ? AccountingText.InShopsFavour : AccountingText.NothingOwed;

    public string? BalanceText => Selected?.Account is not { } a ? null : a.Balance == 0m ? string.Empty : ExpensesViewModel.Money(Math.Abs(a.Balance));

    // ---- the panel's forms

    public SupplierPanelMode PanelMode
    {
        get => _panelMode;
        private set
        {
            if (!Set(ref _panelMode, value)) return;
            foreach (var name in new[] { nameof(IsSummary), nameof(IsOpeningForm), nameof(IsPayForm), nameof(FormTitle), nameof(SaveText) }) Raise(name);
        }
    }

    public bool IsSummary => PanelMode == SupplierPanelMode.Summary;
    public bool IsOpeningForm => PanelMode == SupplierPanelMode.Opening;
    public bool IsPayForm => PanelMode == SupplierPanelMode.Pay;
    public string FormTitle => PanelMode switch { SupplierPanelMode.Opening => AccountingText.OpeningTitle, SupplierPanelMode.Pay => AccountingText.PayTitle, _ => string.Empty };
    public string SaveText => PanelMode == SupplierPanelMode.Pay ? AccountingText.PayButton : AccountingText.Save;

    /// <summary>The amount of the opening balance (negative: in the shop's favour) or of the payment.</summary>
    public string AmountText { get => _amountText; set => Set(ref _amountText, value); }

    public string NoteText { get => _noteText; set => Set(ref _noteText, value); }

    public bool IsCash { get => _method == AccountingPaymentMethodContract.Cash; set { if (value) SetMethod(AccountingPaymentMethodContract.Cash); } }
    public bool IsBankTransfer { get => _method == AccountingPaymentMethodContract.BankTransfer; set { if (value) SetMethod(AccountingPaymentMethodContract.BankTransfer); } }
    public bool IsOther { get => _method == AccountingPaymentMethodContract.Other; set { if (value) SetMethod(AccountingPaymentMethodContract.Other); } }

    private void SetMethod(AccountingPaymentMethodContract method)
    {
        _method = method;
        foreach (var name in new[] { nameof(IsCash), nameof(IsBankTransfer), nameof(IsOther) }) Raise(name);
    }

    // ---- the statement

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
            var manage = scope.Find<IAuthorizationService>() is { } authorization && await authorization.IsAllowedAsync(SupplierAccountCapabilities.ManageSupplierAccounts, ct);
            var cash = scope.Find<IAccountingCashDesk>() is { } desk && await desk.CanUseCashAsync(ct);
            return (manage, cash);
        }, cancellationToken);
        (CanManage, CanUseCash) = may.IsSuccess ? may.Value : (false, false);
        await LoadAsync(cancellationToken);
    });

    /// <summary>"Account..." on the Suppliers screen: this supplier's account, chosen.</summary>
    public async Task OnRequestAsync(ScreenRequest request, CancellationToken cancellationToken = default)
    {
        if (!string.Equals(request.Kind, ScreenRequests.SupplierAccount, StringComparison.OrdinalIgnoreCase)) return;
        await BusyAsync(async () =>
        {
            (_onlyOwing, IsStatementShown) = (false, false);
            Raise(nameof(OnlyOwing));
            await LoadAsync(cancellationToken, [request.Id]);
            Selected = Accounts.FirstOrDefault(a => a.Row.SupplierId == request.Id);
        });
    }

    private async Task LoadAsync(CancellationToken cancellationToken, IReadOnlyCollection<Guid>? only = null)
    {
        var query = new ListSupplierAccountRowsQuery(SearchText.Trim(), OnlyOwing, only);
        var loaded = await _runner.RunAsync((scope, ct) => scope.Get<ListSupplierAccountRowsQueryHandler>().HandleAsync(query, ct), cancellationToken);
        if (!Accept(loaded)) return;

        var selectedId = Selected?.Row.SupplierId;
        Accounts.Clear();
        foreach (var row in loaded.Value) Accounts.Add(new SupplierAccountRow(row));
        _selected = null;
        Selected = Accounts.FirstOrDefault(a => a.Row.SupplierId == selectedId);
        ResultInfo = Accounts.Count == 0 ? OnlyOwing ? AccountingText.NoneOwed : AccountingText.NoSuppliers : null;
    }

    private Task OpenForm(SupplierPanelMode mode)
    {
        if (Selected?.Account is not { } a) return Task.CompletedTask;
        (ErrorMessage, StatusMessage, NoteText) = (null, null, string.Empty);
        SetMethod(AccountingPaymentMethodContract.BankTransfer);
        AmountText = mode == SupplierPanelMode.Pay && a.Owed > 0m ? a.Owed.ToString("0.00", CultureInfo.CurrentCulture) : string.Empty;
        PanelMode = mode;
        return Task.CompletedTask;
    }

    private async Task SaveFormAsync()
    {
        if (Selected is not { } row) return;
        var supplierId = row.Row.SupplierId;
        var note = string.IsNullOrWhiteSpace(NoteText) ? null : NoteText.Trim();
        var opening = PanelMode == SupplierPanelMode.Opening;
        if (!decimal.TryParse(AmountText, NumberStyles.Number, CultureInfo.CurrentCulture, out var amount) || decimal.Round(amount, 2) != amount
            || amount == 0m || (!opening && amount < 0m))
        {
            Fail(AccountingText.AmountInvalid);
            return;
        }

        string done;
        if (opening)
        {
            var entered = await _runner.RunAsync((scope, ct) => scope.Get<SupplierAccountCommandsHandler>().HandleAsync(new SetSupplierOpeningCommand(supplierId, amount, note), ct));
            if (!Accept(entered)) return;
            done = string.Format(CultureInfo.CurrentCulture, AccountingText.OpeningSaved, row.Row.Name);
        }
        else
        {
            var method = _method;
            var paid = await _runner.RunAsync((scope, ct) => scope.Get<SupplierAccountCommandsHandler>().HandleAsync(new PaySupplierCommand(supplierId, amount, method, note), ct));
            if (!Accept(paid)) return;
            done = string.Format(CultureInfo.CurrentCulture, AccountingText.SupplierPaid, ExpensesViewModel.Money(amount), row.Row.Name, paid.Value.PaymentNumber)
                   + (paid.Value.DrawerCode is { } drawer ? " " + string.Format(CultureInfo.CurrentCulture, AccountingText.TakenFromDrawer, drawer) : string.Empty)
                   + (paid.Value.DeviceNotice is { } notice ? " " + notice : string.Empty);
        }

        PanelMode = SupplierPanelMode.Summary;
        await LoadAsync(CancellationToken.None);
        StatusMessage = done;
    }

    private async Task ShowStatementAsync()
    {
        if (Selected is not { } row) return;
        if (StatementTo < StatementFrom)
        {
            Fail(AccountingText.PeriodInvalid);
            return;
        }

        var from = DateTime.SpecifyKind(StatementFrom, DateTimeKind.Local).ToUniversalTime();
        var to = DateTime.SpecifyKind(StatementTo.AddDays(1), DateTimeKind.Local).ToUniversalTime();
        var supplierId = row.Row.SupplierId;
        var statement = await _runner.RunAsync((scope, ct) => scope.Get<GetSupplierStatementQueryHandler>().HandleAsync(new GetSupplierStatementQuery(supplierId, from, to), ct));
        if (!Accept(statement)) return;

        StatementLines.Clear();
        foreach (var line in statement.Value.Lines) StatementLines.Add(ToRow(line));
        StatementTitle = string.Format(CultureInfo.CurrentCulture, AccountingText.StatementOf, $"{row.Row.Code} {row.Row.Name}");
        OpeningBalanceText = Signed(statement.Value.OpeningBalance);
        ClosingBalanceText = Signed(statement.Value.ClosingBalance);
        (ErrorMessage, StatusMessage) = (null, StatementLines.Count == 0 ? AccountingText.StatementEmpty : null);
        IsStatementShown = true;
    }

    private static SupplierStatementRow ToRow(SupplierStatementLine line)
    {
        var what = line.Kind switch
        {
            SupplierEntryKindResult.Opening => AccountingText.KindOpening,
            SupplierEntryKindResult.Received => $"{AccountingText.KindReceived} ‎{line.Document}‎",
            SupplierEntryKindResult.Returned => $"{AccountingText.KindReturned} ‎{line.Document}‎",
            _ => $"{AccountingText.KindPayment} ‎{line.PaymentNumber}‎ · {(line.Method is { } m ? ExpensesViewModel.MethodName(m) : string.Empty)}",
        };
        var local = DateTime.SpecifyKind(line.At, DateTimeKind.Utc).ToLocalTime();
        return new SupplierStatementRow("‎" + local.ToString("g", CultureInfo.CurrentCulture) + "‎", what,
            line.Amount > 0m ? ExpensesViewModel.Money(line.Amount) : string.Empty,
            line.Amount < 0m ? ExpensesViewModel.Money(-line.Amount) : string.Empty,
            Signed(line.BalanceAfter), line.Note, line.RecordedBy);
    }

    /// <summary>A balance: what the shop owes as it is, money in its favour with a minus (kept in its order in Arabic).</summary>
    private static string Signed(decimal balance) => balance < 0m ? "‎-" + ExpensesViewModel.Money(-balance) + "‎" : ExpensesViewModel.Money(balance);

    private void Fail(string? message)
    {
        ErrorMessage = string.IsNullOrWhiteSpace(message) ? AccountingText.ActionFailed : message;
        StatusMessage = null;
    }
}
