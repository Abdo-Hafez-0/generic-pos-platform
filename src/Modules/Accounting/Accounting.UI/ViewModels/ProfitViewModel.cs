using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows.Input;
using Accounting.Application.Commands;
using Accounting.Application.Models;
using Accounting.Application.Queries;
using Accounting.UI.Resources;
using Platform.Presentation.Actions;
using Platform.Presentation.Mvvm;
using Platform.Presentation.Screens;

namespace Accounting.UI.ViewModels;

/// <summary>One day or month of the profit as the list shows it.</summary>
public sealed record ProfitRow(string WhenText, string SaleCountText, string NetSalesText, string CostText, string GrossText, string ExpensesText, string NetText, bool IsLoss);

/// <summary>
/// MISS-13d - the Profit screen (owner's choices 2026-12-12: under "Accounts", by day and by month, with the export, for those who may see
/// costs): From / To (the 1st of this month to today at first), By day | By month, the lines and the period's totals (net sales, cost of
/// what was sold, gross profit, expenses, net profit), a warning when sale lines have no cost, and "Export to Excel..." - one workbook for the
/// shop's accountant (the view asks where to save it). Every action through the per-action runner.
/// </summary>
public sealed class ProfitViewModel : ViewModelBase, INavigationAware
{
    private readonly IUiActionRunner _runner;
    private DateTime _from, _to;
    private bool _byMonth;
    private ProfitReport? _report;
    private string? _netSales, _cost, _gross, _expenses, _net, _warning, _resultInfo;
    private bool _isLoss;

    public ProfitViewModel(IUiActionRunner runner, TimeProvider? clock = null)
    {
        _runner = runner;
        var today = (clock ?? TimeProvider.System).GetLocalNow().Date;
        (_from, _to) = (new DateTime(today.Year, today.Month, 1), today);
        ShowCommand = Command(() => LoadAsync(CancellationToken.None));
    }

    public ObservableCollection<ProfitRow> Lines { get; } = [];

    public ICommand ShowCommand { get; }

    public DateTime From { get => _from; set => Set(ref _from, value.Date); }
    public DateTime To { get => _to; set => Set(ref _to, value.Date); }

    public bool ByDay { get => !_byMonth; set { if (value) SetByMonth(false); } }
    public bool ByMonth { get => _byMonth; set { if (value) SetByMonth(true); } }

    private void SetByMonth(bool byMonth)
    {
        if (_byMonth == byMonth) return;
        _byMonth = byMonth;
        Raise(nameof(ByDay));
        Raise(nameof(ByMonth));
        Raise(nameof(WhenHeader));
        Fill();
    }

    public string WhenHeader => _byMonth ? AccountingText.Month : AccountingText.Day;

    public string? NetSalesText { get => _netSales; private set => Set(ref _netSales, value); }
    public string? CostText { get => _cost; private set => Set(ref _cost, value); }
    public string? GrossText { get => _gross; private set => Set(ref _gross, value); }
    public string? ExpensesText { get => _expenses; private set => Set(ref _expenses, value); }
    public string? NetText { get => _net; private set => Set(ref _net, value); }

    /// <summary>The period ends in a loss (net profit below zero).</summary>
    public bool IsLoss { get => _isLoss; private set => Set(ref _isLoss, value); }

    /// <summary>Sale lines without a cost, or costs taken from today's cost (sales before costs were recorded): the profit is less sure.</summary>
    public string? Warning { get => _warning; private set { if (Set(ref _warning, value)) Raise(nameof(HasWarning)); } }

    public bool HasWarning => Warning is not null;

    public string? ResultInfo { get => _resultInfo; private set => Set(ref _resultInfo, value); }

    /// <summary>The file name the save dialog offers: "accounts 2026-12-01 to 2026-12-15.xlsx".</summary>
    public string ExportFileName => string.Format(CultureInfo.InvariantCulture, "accounts {0:yyyy-MM-dd} to {1:yyyy-MM-dd}.xlsx", From, To);

    public Task OnNavigatedToAsync(CancellationToken cancellationToken = default) => BusyAsync(() => LoadAsync(cancellationToken));

    private async Task LoadAsync(CancellationToken cancellationToken)
    {
        if (To < From)
        {
            Fail(AccountingText.PeriodInvalid);
            return;
        }

        var query = new GetProfitQuery(DateOnly.FromDateTime(From), DateOnly.FromDateTime(To));
        var loaded = await _runner.RunAsync((scope, ct) => scope.Get<GetProfitQueryHandler>().HandleAsync(query, ct), cancellationToken);
        if (!Accept(loaded)) return;

        _report = loaded.Value;
        var t = _report.Total;
        (NetSalesText, CostText, GrossText, ExpensesText, NetText) = (Money(t.NetSales), Money(t.CostOfSales), Signed(t.GrossProfit), Money(t.Expenses), Signed(t.NetProfit));
        IsLoss = t.NetProfit < 0m;
        var notes = new List<string>();
        if (t.LinesWithoutCost > 0) notes.Add(string.Format(CultureInfo.CurrentCulture, AccountingText.LinesWithoutCost, t.LinesWithoutCost));
        if (t.CostFromTodaysPrice != 0m) notes.Add(string.Format(CultureInfo.CurrentCulture, AccountingText.CostFromToday, Money(t.CostFromTodaysPrice)));
        Warning = notes.Count == 0 ? null : string.Join(" ", notes);
        Fill();
    }

    private void Fill()
    {
        Lines.Clear();
        if (_report is null) return;
        foreach (var l in _byMonth ? _report.Months : _report.Days)
        {
            var when = _byMonth
                ? l.Day.ToDateTime(TimeOnly.MinValue).ToString("Y", CultureInfo.CurrentCulture)
                : "‎" + l.Day.ToDateTime(TimeOnly.MinValue).ToString("d", CultureInfo.CurrentCulture) + "‎";
            Lines.Add(new ProfitRow(when, l.SaleCount.ToString(CultureInfo.CurrentCulture), Money(l.NetSales), Money(l.CostOfSales), Signed(l.GrossProfit),
                Money(l.Expenses), Signed(l.NetProfit), l.NetProfit < 0m));
        }

        ResultInfo = Lines.Count == 0 ? AccountingText.NothingInPeriod : null;
    }

    /// <summary>"Export to Excel...": the period's workbook written to <paramref name="path"/> (chosen in the view's save dialog).</summary>
    public Task ExportAsync(string path) => BusyAsync(async () =>
    {
        if (To < From)
        {
            Fail(AccountingText.PeriodInvalid);
            return;
        }

        var command = new ExportAccountsWorkbookCommand(DateOnly.FromDateTime(From), DateOnly.FromDateTime(To));
        var built = await _runner.RunAsync((scope, ct) => scope.Get<ExportAccountsWorkbookCommandHandler>().HandleAsync(command, ct));
        if (!Accept(built)) return;
        try
        {
            await File.WriteAllBytesAsync(path, built.Value);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Fail(string.Format(CultureInfo.CurrentCulture, AccountingText.ExportNotSaved, ex.Message));
            return;
        }

        StatusMessage = string.Format(CultureInfo.CurrentCulture, AccountingText.Exported, Path.GetFileName(path));
    });

    private static string Money(decimal value) => ExpensesViewModel.Money(value);

    private static string Signed(decimal value) => value < 0m ? "‎-" + Money(-value) + "‎" : Money(value);

    private void Fail(string? message)
    {
        ErrorMessage = string.IsNullOrWhiteSpace(message) ? AccountingText.ActionFailed : message;
        StatusMessage = null;
    }
}
