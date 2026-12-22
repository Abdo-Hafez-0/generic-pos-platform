using CashManagement.Application.Commands;
using CashManagement.Application.DTOs;
using CashManagement.Application.Queries;
using CashManagement.Contracts.Interfaces;
using CashManagement.Contracts.Models;
using CashManagement.Domain.Enums;

namespace CashManagement.Infrastructure.Services;

/// <summary>
/// Implements ICashMovementRecorder from CashManagement.Contracts by wrapping the record handler.
///
/// FIX-06: an UNEXPECTED failure (database locked or unavailable, disk error) reaches the calling module as a failed result with a plain
/// sentence, never as an exception or database text; the details go to the log.
/// </summary>
internal sealed class CashMovementRecorder(RecordCashMovementCommandHandler handler, Microsoft.Extensions.Logging.ILogger<CashMovementRecorder>? logger = null) : ICashMovementRecorder
{
    public async Task<RecordCashMovementResult> RecordMovementAsync(RecordCashMovementRequest request, CancellationToken cancellationToken = default)
    {
        Platform.Core.Results.Result<RecordedCashMovement> result;
        try
        {
            result = await handler.ExecuteAsync(new RecordCashMovementCommand(
                request.SessionId, (CashMovementKind)(int)request.Kind, request.Amount, request.Reason,
                request.ReferenceType, request.ReferenceId, request.RecordedBy), cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Microsoft.Extensions.Logging.LoggerExtensions.LogError(logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<CashMovementRecorder>.Instance, ex,
                "Recording a cash movement in session {SessionId} failed unexpectedly.", request.SessionId);
            return RecordCashMovementResult.Failure("CashManagement.OperationFailed",
                "The cash could not be recorded in the drawer and the drawer was not changed. Try again; if it keeps failing, contact support.");
        }

        return result.IsSuccess
            ? RecordCashMovementResult.Success(result.Value.MovementId, result.Value.BalanceAfter!.Value)
            : RecordCashMovementResult.Failure(result.Error.Code, result.Error.Description);
    }
}

/// <summary>Implements ICashSessionReader from CashManagement.Contracts (read-only).</summary>
internal sealed class CashSessionReader(GetCashSessionQueryHandler getHandler, GetOpenCashSessionQueryHandler openHandler,
    CashManagement.Application.Repositories.ICashSessionRepository sessions) : ICashSessionReader
{
    public async Task<CashSessionResult?> GetOpenSessionAsync(string drawerCode, CancellationToken cancellationToken = default)
        => ToResult(await openHandler.HandleAsync(new GetOpenCashSessionQuery(drawerCode, IncludeMovements: false), cancellationToken));   // MISS-06a

    public async Task<CashSessionResult?> GetSessionAsync(Guid sessionId, CancellationToken cancellationToken = default)
        => ToResult(await getHandler.HandleAsync(new GetCashSessionQuery(sessionId, IncludeMovements: false), cancellationToken));

    public async Task<CashShiftResult?> GetShiftAsync(Guid sessionId, CancellationToken cancellationToken = default)   // MISS-17
    {
        if (await getHandler.HandleAsync(new GetCashSessionQuery(sessionId), cancellationToken) is not { } s) return null;
        var previous = await sessions.GetPreviousClosedAtAsync(s.DrawerCode, s.OpenedAt, cancellationToken);
        return new CashShiftResult(s.SessionId, s.DrawerCode, s.OpenedBy, Utc(s.OpenedAt), s.OpeningFloat, s.ExpectedAmount ?? s.Balance,
            s.ClosedAt is { } closed ? Utc(closed) : null, s.ClosedBy, s.CountedAmount, s.Variance, s.Notes,
            s.Movements.Select(m => new CashShiftMovementResult((CashMovementKindContract)(int)m.Kind, m.Amount, m.Reason, m.RecordedBy, Utc(m.RecordedAt))).ToList(),
            previous is { } p ? Utc(p) : null);
    }

    private static DateTime Utc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);

    private static CashSessionResult? ToResult(CashSessionDto? s)
        => s is null
            ? null
            : new CashSessionResult(s.SessionId, s.DrawerCode, s.OpenedBy, s.OpeningFloat, s.Balance, s.Status == CashSessionStatus.Open, s.OpenedAt);
}
