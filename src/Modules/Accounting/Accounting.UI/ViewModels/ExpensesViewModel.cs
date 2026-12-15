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

/// <summary>One expense as the list shows it.</summary>
public sealed record ExpenseRow(ExpenseResult Expense)
{
    public string DayText => ExpensesViewModel.Day(Expense.SpentOn);
    public string AmountText => ExpensesViewModel.Money(Expense.Amount);
    public string MethodText => ExpensesViewModel.MethodName(Expense.Method);
    public string StatusText => Expense.IsCancelled ? AccountingText.Cancelled : string.Empty;
    public bool IsCancelled => Expense.IsCancelled;

    /// <summary>The note, or why it was cancelled.</summary>
    public string? NoteText => Expense.IsCancelled
        ? string.Format(CultureInfo.CurrentCulture, AccountingText.CancelledBecause, Expense.CancelReason) + (Expense.Note is { } n ? " · " + n : string.Empty)
        : Expense.Note;
}

/// <summary>A category in the filter, the form or the categories editor (the filter's first entry is "All categories", with no ID).</summary>
public sealed record CategoryItem(Guid? CategoryId, string Name, bool IsActive)
{
    public string DisplayName => IsActive ? Name : string.Format(CultureInfo.CurrentCulture, AccountingText.HiddenCategory, Name);
    public override string ToString() => DisplayName;
}

/// <summary>What the side panel shows.</summary>
public enum ExpensePanelMode
{
    None,
    New,
    Correct,
    Cancel,
    Categories,
}

/// <summary>
/// MISS-13b - the Expenses screen (owner's choices 2026-12-12: a screen of its own under "Accounts"; date, category, amount, note, paid by Cash
/// out of the drawer shift, Bank transfer or Other; a starting list of categories the shop can change):
///   - the expenses of a period (from the 1st of this month to today at first), of one category or all, and what they come to;
///   - "New expense" (the screen's main action), Edit and "Cancel expense..." on each row, "Categories..." - each in a panel beside the list.
/// Reading needs accounting.expense.view; every change accounting.expense.manage (checked by the handlers). Cash is offered when this
/// computer keeps a cash drawer (the till's cash desk). Every action through the per-action runner.
/// </summary>
public sealed class ExpensesViewModel : ViewModelBase, INavigationAware
{
    private readonly IUiActionRunner _runner;
    private readonly TimeProvider _clock;
    private DateTime _from, _to, _formDay;
    private CategoryItem? _filterCategory, _formCategory, _selectedCategory;
    private bool _showCancelled, _canManage, _canUseCash;
    private ExpenseRow? _selected, _editing;
    private string? _totalText, _resultInfo;
    private ExpensePanelMode _panelMode;
    private string _amountText = string.Empty, _noteText = string.Empty, _reasonText = string.Empty, _categoryName = string.Empty, _newCategoryName = string.Empty;
    private bool _categoryShown = true;
    private AccountingPaymentMethodContract _method = AccountingPaymentMethodContract.BankTransfer;
    private IReadOnlyList<ExpenseCategoryResult> _categories = [];

    public ExpensesViewModel(IUiActionRunner runner, TimeProvider? clock = null)
    {
        _runner = runner;
        _clock = clock ?? TimeProvider.System;
        var today = Today;
        (_from, _to) = (new DateTime(today.Year, today.Month, 1), today);

        SearchCommand = Command(() => LoadAsync(CancellationToken.None));
        NewCommand = Command(() => OpenForm(ExpensePanelMode.New, null), () => CanManage);
        EditRowCommand = Command<ExpenseRow>(row => OpenForm(ExpensePanelMode.Correct, row), row => CanManage && row is { IsCancelled: false });
        CancelRowCommand = Command<ExpenseRow>(row => OpenForm(ExpensePanelMode.Cancel, row), row => CanManage && row is { IsCancelled: false });
        CategoriesCommand = Command(OpenCategoriesAsync, () => CanManage);
        SaveFormCommand = Command(SaveFormAsync, () => PanelMode is ExpensePanelMode.New or ExpensePanelMode.Correct or ExpensePanelMode.Cancel);
        ClosePanelCommand = Command(() => { PanelMode = ExpensePanelMode.None; return Task.CompletedTask; }, () => PanelMode != ExpensePanelMode.None);
        SaveCategoryCommand = Command(SaveCategoryAsync, () => SelectedCategory is not null);
        AddCategoryCommand = Command(AddCategoryAsync, () => !string.IsNullOrWhiteSpace(NewCategoryName));
    }

    public ObservableCollection<ExpenseRow> Expenses { get; } = [];

    /// <summary>The filter's categories: "All categories" first, then every category (hidden ones marked).</summary>
    public ObservableCollection<CategoryItem> FilterCategories { get; } = [];

    /// <summary>The form's categories: the shown ones (and the expense's own when it is hidden).</summary>
    public ObservableCollection<CategoryItem> FormCategories { get; } = [];

    /// <summary>The categories editor's list: every category.</summary>
    public ObservableCollection<CategoryItem> AllCategories { get; } = [];

    public ICommand SearchCommand { get; }
    public ICommand NewCommand { get; }
    public ICommand EditRowCommand { get; }
    public ICommand CancelRowCommand { get; }
    public ICommand CategoriesCommand { get; }
    public ICommand SaveFormCommand { get; }
    public ICommand ClosePanelCommand { get; }
    public ICommand SaveCategoryCommand { get; }
    public ICommand AddCategoryCommand { get; }

    public DateTime From { get => _from; set => Set(ref _from, value.Date); }
    public DateTime To { get => _to; set => Set(ref _to, value.Date); }

    public CategoryItem? FilterCategory
    {
        get => _filterCategory;
        set { if (Set(ref _filterCategory, value) && !IsBusy) _ = BusyAsync(() => LoadAsync(CancellationToken.None)); }
    }

    public bool ShowCancelled
    {
        get => _showCancelled;
        set { if (Set(ref _showCancelled, value)) _ = BusyAsync(() => LoadAsync(CancellationToken.None)); }
    }

    public ExpenseRow? Selected { get => _selected; set => Set(ref _selected, value); }

    /// <summary>"Total 1,250.00 · 7 expenses".</summary>
    public string? TotalText { get => _totalText; private set => Set(ref _totalText, value); }

    public string? ResultInfo { get => _resultInfo; private set => Set(ref _resultInfo, value); }

    /// <summary>The signed-in person may record, correct and cancel expenses and change the categories.</summary>
    public bool CanManage { get => _canManage; private set => Set(ref _canManage, value); }

    /// <summary>This computer keeps a cash drawer: cash can be taken from it.</summary>
    public bool CanUseCash { get => _canUseCash; private set => Set(ref _canUseCash, value); }

    // ---- the panel

    public ExpensePanelMode PanelMode
    {
        get => _panelMode;
        private set
        {
            if (!Set(ref _panelMode, value)) return;
            foreach (var name in new[] { nameof(IsPanelOpen), nameof(IsListMode), nameof(IsExpenseForm), nameof(IsNewForm), nameof(IsCorrectForm), nameof(IsCancelForm),
                         nameof(IsCategoriesPanel), nameof(IsFormOpen), nameof(IsEditingExisting), nameof(PanelTitle), nameof(SaveText) })
                Raise(name);
        }
    }

    public bool IsPanelOpen => PanelMode != ExpensePanelMode.None;

    /// <summary>The list has the whole width (the panel is closed): the minor columns are shown.</summary>
    public bool IsListMode => PanelMode == ExpensePanelMode.None;
    public bool IsExpenseForm => PanelMode is ExpensePanelMode.New or ExpensePanelMode.Correct;
    public bool IsNewForm => PanelMode == ExpensePanelMode.New;
    public bool IsCorrectForm => PanelMode == ExpensePanelMode.Correct;
    public bool IsCancelForm => PanelMode == ExpensePanelMode.Cancel;
    public bool IsCategoriesPanel => PanelMode == ExpensePanelMode.Categories;

    /// <summary>A form with Save is open (not the categories editor, which saves each category itself).</summary>
    public bool IsFormOpen => PanelMode is ExpensePanelMode.New or ExpensePanelMode.Correct or ExpensePanelMode.Cancel;

    /// <summary>An expense already recorded is being corrected or cancelled.</summary>
    public bool IsEditingExisting => PanelMode is ExpensePanelMode.Correct or ExpensePanelMode.Cancel;

    public string PanelTitle => PanelMode switch
    {
        ExpensePanelMode.New => AccountingText.NewExpense,
        ExpensePanelMode.Correct => string.Format(CultureInfo.CurrentCulture, AccountingText.CorrectTitle, _editing?.Expense.Number),
        ExpensePanelMode.Cancel => string.Format(CultureInfo.CurrentCulture, AccountingText.CancelTitle, _editing?.Expense.Number),
        ExpensePanelMode.Categories => AccountingText.CategoriesTitle,
        _ => string.Empty,
    };

    public string SaveText => PanelMode switch
    {
        ExpensePanelMode.New => AccountingText.RecordExpense,
        ExpensePanelMode.Cancel => AccountingText.CancelExpense,
        _ => AccountingText.Save,
    };

    /// <summary>The expense being corrected or cancelled, in one line ("E-1A2B3C4D · Rent · 500.00 · cash").</summary>
    public string? EditingSummary => _editing is { } row
        ? $"{row.Expense.Number} · {row.DayText} · {row.Expense.CategoryName} · {row.AmountText} · {row.MethodText}"
        : null;

    /// <summary>Cancelling a cash expense puts the cash back into the drawer.</summary>
    public bool CancelPutsCashBack => _editing?.Expense.Method == AccountingPaymentMethodContract.Cash;

    public DateTime FormDay { get => _formDay; set => Set(ref _formDay, value.Date); }
    public CategoryItem? FormCategory { get => _formCategory; set => Set(ref _formCategory, value); }
    public string AmountText { get => _amountText; set => Set(ref _amountText, value); }
    public string NoteText { get => _noteText; set => Set(ref _noteText, value); }
    public string ReasonText { get => _reasonText; set => Set(ref _reasonText, value); }

    // the Cash | Bank transfer | Other segments
    public bool IsCash { get => _method == AccountingPaymentMethodContract.Cash; set { if (value) SetMethod(AccountingPaymentMethodContract.Cash); } }
    public bool IsBankTransfer { get => _method == AccountingPaymentMethodContract.BankTransfer; set { if (value) SetMethod(AccountingPaymentMethodContract.BankTransfer); } }
    public bool IsOther { get => _method == AccountingPaymentMethodContract.Other; set { if (value) SetMethod(AccountingPaymentMethodContract.Other); } }

    private void SetMethod(AccountingPaymentMethodContract method)
    {
        _method = method;
        foreach (var name in new[] { nameof(IsCash), nameof(IsBankTransfer), nameof(IsOther) }) Raise(name);
    }

    // ---- the categories editor

    public CategoryItem? SelectedCategory
    {
        get => _selectedCategory;
        set
        {
            if (!Set(ref _selectedCategory, value)) return;
            CategoryName = value?.Name ?? string.Empty;
            CategoryShown = value?.IsActive ?? true;
            Raise(nameof(HasSelectedCategory));
        }
    }

    public bool HasSelectedCategory => SelectedCategory is not null;
    public string CategoryName { get => _categoryName; set => Set(ref _categoryName, value); }
    public bool CategoryShown { get => _categoryShown; set => Set(ref _categoryShown, value); }
    public string NewCategoryName { get => _newCategoryName; set => Set(ref _newCategoryName, value); }

    // ---- loading

    public Task OnNavigatedToAsync(CancellationToken cancellationToken = default) => BusyAsync(async () =>
    {
        var may = await _runner.QueryAsync(async (scope, ct) =>
        {
            var manage = scope.Find<IAuthorizationService>() is { } authorization && await authorization.IsAllowedAsync(AccountingCapabilities.ManageExpenses, ct);
            var cash = scope.Find<IAccountingCashDesk>() is { } desk && await desk.CanUseCashAsync(ct);
            return (manage, cash);
        }, cancellationToken);
        (CanManage, CanUseCash) = may.IsSuccess ? may.Value : (false, false);

        // the starting list of categories, once (owner: "a starting list the shop can change")
        if (CanManage) await _runner.RunAsync((scope, ct) => scope.Get<AddStartingCategoriesCommandHandler>().HandleAsync(new AddStartingCategoriesCommand(), ct), cancellationToken);
        await LoadCategoriesAsync(cancellationToken);
        await LoadAsync(cancellationToken);
    });

    private async Task LoadCategoriesAsync(CancellationToken cancellationToken)
    {
        var loaded = await _runner.RunAsync((scope, ct) => scope.Get<ListExpenseCategoriesQueryHandler>().HandleAsync(new ListExpenseCategoriesQuery(IncludeHidden: true), ct), cancellationToken);
        if (!Accept(loaded)) return;
        _categories = loaded.Value;

        var filter = _filterCategory?.CategoryId;
        FilterCategories.Clear();
        FilterCategories.Add(new CategoryItem(null, AccountingText.AllCategories, true));
        foreach (var c in _categories) FilterCategories.Add(new CategoryItem(c.CategoryId, c.Name, c.IsActive));
        _filterCategory = FilterCategories.FirstOrDefault(c => c.CategoryId == filter) ?? FilterCategories[0];
        Raise(nameof(FilterCategory));

        var chosen = _selectedCategory?.CategoryId;
        AllCategories.Clear();
        foreach (var c in _categories) AllCategories.Add(new CategoryItem(c.CategoryId, c.Name, c.IsActive));
        SelectedCategory = AllCategories.FirstOrDefault(c => c.CategoryId == chosen);
    }

    private async Task LoadAsync(CancellationToken cancellationToken)
    {
        if (To < From)
        {
            Fail(AccountingText.PeriodInvalid);
            return;
        }

        var query = new ListExpensesQuery(DateOnly.FromDateTime(From), DateOnly.FromDateTime(To), FilterCategory?.CategoryId, ShowCancelled);
        var loaded = await _runner.RunAsync((scope, ct) => scope.Get<ListExpensesQueryHandler>().HandleAsync(query, ct), cancellationToken);
        if (!Accept(loaded)) return;

        var selectedId = Selected?.Expense.ExpenseId;
        Expenses.Clear();
        foreach (var e in loaded.Value.Expenses) Expenses.Add(new ExpenseRow(e));
        Selected = Expenses.FirstOrDefault(e => e.Expense.ExpenseId == selectedId);
        TotalText = string.Format(CultureInfo.CurrentCulture, AccountingText.TotalLine, Money(loaded.Value.Total), loaded.Value.Counted);
        ResultInfo = Expenses.Count == 0 ? AccountingText.NoExpenses : null;
    }

    private Task OpenForm(ExpensePanelMode mode, ExpenseRow? row)
    {
        (ErrorMessage, StatusMessage) = (null, null);
        _editing = row;
        FormCategories.Clear();
        foreach (var c in _categories.Where(c => c.IsActive || c.CategoryId == row?.Expense.CategoryId))
            FormCategories.Add(new CategoryItem(c.CategoryId, c.Name, c.IsActive));

        if (row is null)
        {
            FormDay = Today;
            FormCategory = null;
            AmountText = string.Empty;
            NoteText = string.Empty;
            SetMethod(CanUseCash ? AccountingPaymentMethodContract.Cash : AccountingPaymentMethodContract.BankTransfer);
        }
        else
        {
            var e = row.Expense;
            FormDay = e.SpentOn.ToDateTime(TimeOnly.MinValue);
            FormCategory = FormCategories.FirstOrDefault(c => c.CategoryId == e.CategoryId);
            AmountText = e.Amount.ToString("0.00", CultureInfo.CurrentCulture);
            NoteText = e.Note ?? string.Empty;
            SetMethod(e.Method);
        }

        ReasonText = string.Empty;
        PanelMode = mode;
        foreach (var name in new[] { nameof(PanelTitle), nameof(EditingSummary), nameof(CancelPutsCashBack) }) Raise(name);
        return Task.CompletedTask;
    }

    private async Task SaveFormAsync()
    {
        var note = string.IsNullOrWhiteSpace(NoteText) ? null : NoteText.Trim();
        string done;
        switch (PanelMode)
        {
            case ExpensePanelMode.New:
            {
                if (FormCategory?.CategoryId is not { } categoryId)
                {
                    Fail(AccountingText.ChooseCategory);
                    return;
                }

                if (!decimal.TryParse(AmountText, NumberStyles.Number, CultureInfo.CurrentCulture, out var amount) || amount <= 0m || decimal.Round(amount, 2) != amount)
                {
                    Fail(AccountingText.AmountInvalid);
                    return;
                }

                var command = new RecordExpenseCommand(DateOnly.FromDateTime(FormDay), categoryId, amount, _method, note);
                var recorded = await _runner.RunAsync((scope, ct) => scope.Get<ExpenseCommandsHandler>().HandleAsync(command, ct));
                if (!Accept(recorded)) return;
                var e = recorded.Value.Expense;
                done = string.Format(CultureInfo.CurrentCulture, AccountingText.Recorded, e.Number, e.CategoryName, Money(e.Amount))
                       + (recorded.Value.DrawerCode is { } drawer ? " " + string.Format(CultureInfo.CurrentCulture, AccountingText.TakenFromDrawer, drawer) : string.Empty)
                       + (recorded.Value.DeviceNotice is { } notice ? " " + notice : string.Empty);
                break;
            }

            case ExpensePanelMode.Correct:
            {
                if (_editing is not { } row) return;
                if (FormCategory?.CategoryId is not { } categoryId)
                {
                    Fail(AccountingText.ChooseCategory);
                    return;
                }

                var command = new CorrectExpenseCommand(row.Expense.ExpenseId, DateOnly.FromDateTime(FormDay), categoryId, note);
                var corrected = await _runner.RunAsync((scope, ct) => scope.Get<ExpenseCommandsHandler>().HandleAsync(command, ct));
                if (!Accept(corrected)) return;
                done = string.Format(CultureInfo.CurrentCulture, AccountingText.Corrected, row.Expense.Number);
                break;
            }

            case ExpensePanelMode.Cancel:
            {
                if (_editing is not { } row) return;
                if (string.IsNullOrWhiteSpace(ReasonText))
                {
                    Fail(AccountingText.ReasonRequired);
                    return;
                }

                var command = new CancelExpenseCommand(row.Expense.ExpenseId, ReasonText.Trim());
                var cancelled = await _runner.RunAsync((scope, ct) => scope.Get<ExpenseCommandsHandler>().HandleAsync(command, ct));
                if (!Accept(cancelled)) return;
                done = string.Format(CultureInfo.CurrentCulture, AccountingText.CancelledDone, row.Expense.Number)
                       + (cancelled.Value.DrawerCode is { } drawer ? " " + string.Format(CultureInfo.CurrentCulture, AccountingText.PutBackInDrawer, drawer) : string.Empty);
                break;
            }

            default:
                return;
        }

        PanelMode = ExpensePanelMode.None;
        await LoadAsync(CancellationToken.None);
        StatusMessage = done;
    }

    private async Task OpenCategoriesAsync()
    {
        (ErrorMessage, StatusMessage, NewCategoryName) = (null, null, string.Empty);
        await LoadCategoriesAsync(CancellationToken.None);
        PanelMode = ExpensePanelMode.Categories;
    }

    private async Task SaveCategoryAsync()
    {
        if (SelectedCategory?.CategoryId is not { } id) return;
        var command = new ChangeExpenseCategoryCommand(id, CategoryName, CategoryShown);
        var changed = await _runner.RunAsync((scope, ct) => scope.Get<ExpenseCategoryCommandsHandler>().HandleAsync(command, ct));
        if (!Accept(changed)) return;
        await LoadCategoriesAsync(CancellationToken.None);
        await LoadAsync(CancellationToken.None);
        StatusMessage = string.Format(CultureInfo.CurrentCulture, AccountingText.CategorySaved, changed.Value.Name);
    }

    private async Task AddCategoryAsync()
    {
        var command = new AddExpenseCategoryCommand(NewCategoryName);
        var added = await _runner.RunAsync((scope, ct) => scope.Get<ExpenseCategoryCommandsHandler>().HandleAsync(command, ct));
        if (!Accept(added)) return;
        NewCategoryName = string.Empty;
        await LoadCategoriesAsync(CancellationToken.None);
        SelectedCategory = AllCategories.FirstOrDefault(c => c.CategoryId == added.Value.CategoryId);
        StatusMessage = string.Format(CultureInfo.CurrentCulture, AccountingText.CategoryAdded, added.Value.Name);
    }

    /// <summary>The shop's calendar day now, on the app's clock (the one the handlers use).</summary>
    private DateTime Today => _clock.GetLocalNow().Date;

    internal static string Money(decimal value) => value.ToString("N2", CultureInfo.CurrentCulture);

    /// <summary>A day, between left-to-right marks so it keeps its order in Arabic.</summary>
    internal static string Day(DateOnly day) => "‎" + day.ToDateTime(TimeOnly.MinValue).ToString("d", CultureInfo.CurrentCulture) + "‎";

    internal static string MethodName(AccountingPaymentMethodContract method) => method switch
    {
        AccountingPaymentMethodContract.Cash => AccountingText.Cash,
        AccountingPaymentMethodContract.BankTransfer => AccountingText.BankTransfer,
        _ => AccountingText.Other,
    };

    private void Fail(string? message)
    {
        ErrorMessage = string.IsNullOrWhiteSpace(message) ? AccountingText.ActionFailed : message;
        StatusMessage = null;
    }
}
