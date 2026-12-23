using CashManagement.Contracts.Interfaces;
using CashManagement.Contracts.Models;
using POS.Application.Printing;
using POS.Application.Queries;

namespace POS.Infrastructure.Services;

/// <summary>MISS-17: the till puts the report of a shift together, writes it out and prints it for the Cash drawer screen (CashManagement.Contracts IShiftReports).</summary>
internal sealed class ShiftReports(GetShiftReportQueryHandler handler, PrintShiftReportCommandHandler printer, TimeProvider? timeProvider = null) : IShiftReports
{
    public async Task<ShiftReportOutcome> GetAsync(Guid sessionId, CancellationToken cancellationToken = default)
    {
        var report = await handler.HandleAsync(new GetShiftReportQuery(sessionId), cancellationToken);
        if (report.IsFailure) return new ShiftReportOutcome(null, report.Error.Code, report.Error.Description);
        return new ShiftReportOutcome(report.Value, null, null, ShiftReportSlip.Build(report.Value, (timeProvider ?? TimeProvider.System).LocalTimeZone),
            await printer.HasPrinterAsync(cancellationToken));
    }

    public async Task<ShiftReportPrintOutcome> PrintAsync(Guid sessionId, CancellationToken cancellationToken = default)
    {
        var printed = await printer.HandleAsync(new PrintShiftReportCommand(sessionId), cancellationToken);
        return printed.IsSuccess ? new ShiftReportPrintOutcome(true, null, null) : new ShiftReportPrintOutcome(false, printed.Error.Code, printed.Error.Description);
    }
}
