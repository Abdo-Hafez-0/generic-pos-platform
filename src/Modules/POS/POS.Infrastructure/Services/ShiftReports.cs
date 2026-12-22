using CashManagement.Contracts.Interfaces;
using CashManagement.Contracts.Models;
using POS.Application.Queries;

namespace POS.Infrastructure.Services;

/// <summary>MISS-17: the till puts the report of a shift together for the Cash drawer screen (CashManagement.Contracts IShiftReports).</summary>
internal sealed class ShiftReports(GetShiftReportQueryHandler handler) : IShiftReports
{
    public async Task<ShiftReportOutcome> GetAsync(Guid sessionId, CancellationToken cancellationToken = default)
    {
        var report = await handler.HandleAsync(new GetShiftReportQuery(sessionId), cancellationToken);
        return report.IsSuccess ? new ShiftReportOutcome(report.Value, null, null) : new ShiftReportOutcome(null, report.Error.Code, report.Error.Description);
    }
}
