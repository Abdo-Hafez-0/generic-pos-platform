using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using CashManagement.Contracts.Interfaces;
using CashManagement.Contracts.Models;
using CashManagement.UI.Resources;

namespace CashManagement.UI.ViewModels;

/// <summary>A line of the report as the screen shows it; amounts keep their order in a right-to-left language.</summary>
public sealed record ReportRow(string Left, string Right, bool Bold, bool Rule);

/// <summary>
/// MISS-17b (owner, 2026-12-22): the report of a shift beside the list. It opens and prints by itself when the shift is closed - a printer
/// problem is only told, the shift stays closed; "Report so far" for whoever sees the expected cash; a closed shift's from the recent shifts.
/// The till writes the lines (IShiftReports): the screen shows exactly what the paper says. Without the till there are no reports.
/// </summary>
public sealed partial class CashDrawerViewModel
{
    private bool _hasReports;
    private bool _isReportOpen;
    private bool _canPrintReport;
    private string _reportTitle = string.Empty;
    private Guid _reportOf;
    private ICommand? _reportSoFarCommand, _shiftReportCommand, _printReportCommand, _closeReportCommand;

    public ObservableCollection<ReportRow> ReportLines { get; } = [];

    public bool IsReportOpen
    {
        get => _isReportOpen;
        private set { if (Set(ref _isReportOpen, value)) Raise(nameof(ShowsShiftActions)); }
    }

    /// <summary>Pay in or out, count and close: beside the list unless a report is there.</summary>
    public bool ShowsShiftActions => HasOpenShift && !IsReportOpen;

    /// <summary>"Report so far" would tell what the drawer should hold, so only whoever sees that anyway gets it.</summary>
    public bool OffersReportSoFar => _hasReports && SeesExpected;

    public bool CanPrintReport { get => _canPrintReport; private set => Set(ref _canPrintReport, value); }
    public string ReportTitle { get => _reportTitle; private set => Set(ref _reportTitle, value); }

    public ICommand ReportSoFarCommand => _reportSoFarCommand ??= Command(() => ShowReportAsync(Session!.SessionId), () => Session is not null && OffersReportSoFar);

    public ICommand ShiftReportCommand => _shiftReportCommand ??= Command<ShiftRow>(row => ShowReportAsync(row!.Shift.SessionId), row => row is { HasReport: true });

    public ICommand PrintReportCommand => _printReportCommand ??= Command(PrintReportAsync, () => IsReportOpen && CanPrintReport);

    public ICommand CloseReportCommand => _closeReportCommand ??= Command(() => { CloseReport(); return Task.CompletedTask; }, () => IsReportOpen);

    private async Task<bool> ShowReportAsync(Guid sessionId)
    {
        var read = await _runner.QueryAsync((scope, ct) => scope.Get<IShiftReports>().GetAsync(sessionId, ct));
        if (!Accept(read)) return false;
        if (read.Value.Page is not { } page) { Fail(read.Value.ErrorMessage ?? string.Empty); return false; }

        ReportLines.Clear();
        foreach (var line in page.Lines)
            ReportLines.Add(new ReportRow(line.Left, line.Right.Length == 0 ? string.Empty : "\u200E" + line.Right + "\u200E", line.Bold, line.Rule));
        (_reportOf, ReportTitle, CanPrintReport) = (sessionId, page.Title.Trim('*', ' '), read.Value.CanPrint);
        IsReportOpen = true;
        StatusMessage = null;   // "printed" was said of the report before
        return true;
    }

    private async Task PrintReportAsync()
    {
        var printed = await PrintAsync(_reportOf);
        if (printed is { } problem) Fail(problem);
        else StatusMessage = CashText.ReportPrinted;
    }

    /// <summary>The shift is closed whatever happens here: its closing message stays, and what went wrong is told beside it.</summary>
    private async Task ShowReportAfterClosingAsync(Guid sessionId)
    {
        var closed = StatusMessage;
        var shown = await ShowReportAsync(sessionId);
        StatusMessage = closed;
        if (!shown || !CanPrintReport) return;
        if (await PrintAsync(sessionId) is { } problem) ErrorMessage = string.Format(CultureInfo.CurrentCulture, CashText.ReportNotPrinted, problem);
        StatusMessage = closed;
    }

    /// <summary>Null when it was printed, else why not.</summary>
    private async Task<string?> PrintAsync(Guid sessionId)
    {
        var printed = await _runner.QueryAsync((scope, ct) => scope.Get<IShiftReports>().PrintAsync(sessionId, ct));
        if (!Accept(printed)) return ErrorMessage ?? string.Empty;
        return printed.Value.IsSuccess ? null : printed.Value.ErrorMessage ?? string.Empty;
    }

    private void CloseReport()
    {
        IsReportOpen = false;
        ReportLines.Clear();
    }
}
