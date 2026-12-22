using Platform.Application.Abstractions.Authorization;
using CashManagement.Domain.Entities;
using CashManagement.Domain.Enums;
using CashManagement.Domain.ValueObjects;
using Platform.Core.Results;

namespace CashManagement.Application.Abstractions
{
    /// <summary>Saves changes to the CashManagement module's own persistence (CashManagementDbContext).</summary>
    public interface ICashManagementUnitOfWork
    {
        Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
    }
}

namespace CashManagement.Application.Repositories
{
    public interface ICashSessionRepository
    {
        /// <summary>Loads the session; with its movements unless <paramref name="includeMovements"/> is false (MISS-06a: recording one more).</summary>
        Task<CashSession?> GetByIdAsync(CashSessionId id, CancellationToken cancellationToken = default, bool includeMovements = true);

        /// <summary>The open session of the drawer (code already upper-case), with its movements unless asked not to, or null.</summary>
        Task<CashSession?> GetOpenByDrawerAsync(string drawerCode, CancellationToken cancellationToken = default, bool includeMovements = true);

        /// <summary>MISS-06a: whether a movement of this kind with this reference is already stored in the session (an indexed lookup).</summary>
        Task<bool> HasMovementAsync(CashSessionId sessionId, CashMovementKind kind, string referenceType, Guid referenceId, CancellationToken cancellationToken = default);

        Task AddAsync(CashSession session, CancellationToken cancellationToken = default);

        Task<(IReadOnlyList<CashSession> Items, int TotalCount)> ListAsync(
            string? drawerCode, CashSessionStatus? status, int skip, int take, CancellationToken cancellationToken = default);

        /// <summary>MISS-17: when the drawer's last shift closed by <paramref name="openedAt"/> was closed; null when there is none.</summary>
        Task<DateTime?> GetPreviousClosedAtAsync(string drawerCode, DateTime openedAt, CancellationToken cancellationToken = default);
    }
}

namespace CashManagement.Application.DTOs
{
    public sealed record CashMovementDto(
        Guid MovementId, CashMovementKind Kind, decimal Amount, decimal SignedAmount, string? Reason,
        string? ReferenceType, Guid? ReferenceId, string? RecordedBy, DateTime RecordedAt);

    public sealed record CashSessionDto(
        Guid SessionId, string DrawerCode, string OpenedBy, decimal OpeningFloat, decimal Balance, CashSessionStatus Status,
        DateTime OpenedAt, DateTime? ClosedAt, string? ClosedBy, decimal? CountedAmount, decimal? ExpectedAmount, decimal? Variance,
        string? Notes, IReadOnlyList<CashMovementDto> Movements);

    public sealed record CashSessionSummaryDto(
        Guid SessionId, string DrawerCode, string OpenedBy, CashSessionStatus Status, DateTime OpenedAt, DateTime? ClosedAt, decimal? Variance);

    /// <summary>MISS-17: a movement as the drawer screen may show it; the amount is null for someone who may not see the expected cash.</summary>
    public sealed record DrawerMovementDto(Guid MovementId, CashMovementKind Kind, decimal? Amount, decimal? SignedAmount, string? Reason, string? RecordedBy, DateTime RecordedAt);

    /// <summary>MISS-17: the open shift as the drawer screen may show it; <see cref="Balance"/> is null for someone who may not see the expected cash.</summary>
    public sealed record DrawerShiftDto(Guid SessionId, string DrawerCode, string OpenedBy, decimal OpeningFloat, decimal? Balance, DateTime OpenedAt,
        IReadOnlyList<DrawerMovementDto> Movements);

    public sealed record PagedCashSessions(IReadOnlyList<CashSessionSummaryDto> Items, int TotalCount, int Page, int PageSize);
}

namespace CashManagement.Application.Commands
{
    using CashManagement.Application.Abstractions;
    using CashManagement.Application.Repositories;

    /// <summary>
    /// Who did it: the SIGNED-IN user whenever someone is signed in, whatever name the caller passed (the same rule as the POS till session,
    /// Stage 11), so a drawer can never be opened, counted or paid out in someone else's name. The supplied name is used only by hosts without
    /// authentication.
    /// </summary>
    /// <summary>The cash entries of the audit log (FIX-05): recorded after the commit, best effort.</summary>
    internal static class CashAudit
    {
        public static string Money(decimal amount) => amount.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);

        public static Task RecordAsync(Platform.Application.Abstractions.Auditing.IBusinessEventSink? sink, string action, Guid sessionId, string summary, string? details = null)
            => Platform.Application.Abstractions.Auditing.BusinessEventSinkExtensions.TryRecordAsync(sink,
                Platform.Application.Abstractions.Auditing.BusinessEvent.Create("cash-management", action, "cash-session", sessionId.ToString(), summary, details));
    }

    internal static class CashActor
    {
        public static string? Resolve(ICurrentUser? currentUser, string? supplied)
            => currentUser is { IsAuthenticated: true } ? currentUser.UserName : supplied;
    }

    /// <summary>Opens a shift for a drawer. A drawer can have only one open session.</summary>
    public sealed record OpenCashSessionCommand(string DrawerCode, string OpenedBy, decimal OpeningFloat, string? Notes = null);

    public sealed class OpenCashSessionCommandHandler(ICashSessionRepository sessions, ICashManagementUnitOfWork unitOfWork, IAuthorizationService authorization, ICurrentUser? currentUser = null,
        Platform.Application.Abstractions.Auditing.IBusinessEventSink? businessEvents = null)
    {
        public async Task<Result<Guid>> HandleAsync(OpenCashSessionCommand command, CancellationToken cancellationToken = default)
        {
            var allowed = await authorization.AuthorizeAsync(CashManagement.Application.Security.CashManagementCapabilities.ManageSessions, cancellationToken);
            if (allowed.IsFailure) return Result.Failure<Guid>(allowed.Error);

            var created = CashSession.Open(command.DrawerCode, CashActor.Resolve(currentUser, command.OpenedBy)!, command.OpeningFloat, command.Notes);
            if (created.IsFailure) return Result.Failure<Guid>(created.Error);

            if (await sessions.GetOpenByDrawerAsync(created.Value.DrawerCode, cancellationToken, includeMovements: false) is not null)
                return Result.Failure<Guid>(Error.Conflict(
                    "CashManagement.OpenSession.AlreadyOpen", $"Drawer '{created.Value.DrawerCode}' already has an open session."));

            await sessions.AddAsync(created.Value, cancellationToken);
            await unitOfWork.SaveChangesAsync(cancellationToken);
            await CashAudit.RecordAsync(businessEvents, "cash.shift-opened", created.Value.Id.Value,   // FIX-05
                $"Drawer {created.Value.DrawerCode} opened with a float of {CashAudit.Money(command.OpeningFloat)}.");
            return Result.Success(created.Value.Id.Value);
        }
    }

    public sealed record RecordCashMovementCommand(
        Guid SessionId, CashMovementKind Kind, decimal Amount, string? Reason = null,
        string? ReferenceType = null, Guid? ReferenceId = null, string? RecordedBy = null);

    /// <summary><paramref name="BalanceAfter"/> is null for someone who may not see the expected cash (MISS-17).</summary>
    public sealed record RecordedCashMovement(Guid MovementId, decimal? BalanceAfter);

    public sealed class RecordCashMovementCommandHandler(ICashSessionRepository sessions, ICashManagementUnitOfWork unitOfWork, IAuthorizationService authorization, ICurrentUser? currentUser = null,
        Platform.Application.Abstractions.Auditing.IBusinessEventSink? businessEvents = null)
    {
        public async Task<Result<RecordedCashMovement>> HandleAsync(RecordCashMovementCommand command, CancellationToken cancellationToken = default)
        {
            var allowed = await authorization.AuthorizeAsync(CashManagement.Application.Security.CashManagementCapabilities.RecordMovement, cancellationToken);
            if (allowed.IsFailure) return Result.Failure<RecordedCashMovement>(allowed.Error);

            // FIX-05: a movement made at the drawer (pay-in, pay-out) is audited here. Cash sales come through the contract (ExecuteAsync)
            // inside the checkout transaction and are covered by the POS "sale.completed" entry.
            var recorded = await ExecuteAsync(command, cancellationToken);
            if (recorded.IsSuccess)
            {
                var kind = command.Kind switch
                {
                    CashMovementKind.PayIn => "pay-in", CashMovementKind.PayOut => "pay-out",
                    CashMovementKind.CashSale => "cash-sale", CashMovementKind.AccountPayment => "account-payment", CashMovementKind.AccountPayout => "account-payout", _ => "cash-refund"
                };
                await CashAudit.RecordAsync(businessEvents, "cash." + kind, command.SessionId,
                    $"{kind} of {CashAudit.Money(command.Amount)}{(string.IsNullOrWhiteSpace(command.Reason) ? string.Empty : ": " + command.Reason)}; balance {CashAudit.Money(recorded.Value.BalanceAfter ?? 0m)}.",
                    $"movement={recorded.Value.MovementId}");
            }

            // MISS-17: the drawer is counted without knowing what it should hold - neither the balance nor a refusal gives the number away
            if (await authorization.IsAllowedAsync(CashManagement.Application.Security.CashManagementCapabilities.ViewExpected, cancellationToken)) return recorded;
            if (recorded.IsSuccess) return Result.Success(recorded.Value with { BalanceAfter = null });
            return recorded.Error.Code == "CashManagement.Movement.InsufficientCash"
                ? Result.Failure<RecordedCashMovement>(Error.Conflict(recorded.Error.Code, "There is not that much cash in the drawer."))
                : recorded;
        }

        /// <summary>The same operation WITHOUT the capability check, for trusted calls from other modules through this module's
        /// contracts (they run inside an operation the user was already authorized for). Not reachable from UI or other modules.</summary>
        internal async Task<Result<RecordedCashMovement>> ExecuteAsync(RecordCashMovementCommand command, CancellationToken cancellationToken = default)
        {
            // MISS-06a: the shift is read WITHOUT its earlier movements (its balance is kept with it); "once per reference" is checked
            // against the stored movements with an indexed lookup, and a unique index in the database guards it as well.
            var session = await sessions.GetByIdAsync(new CashSessionId(command.SessionId), cancellationToken, includeMovements: false);
            if (session is null)
                return Result.Failure<RecordedCashMovement>(Error.NotFound(
                    "CashManagement.RecordMovement.SessionNotFound", $"Cash session '{command.SessionId}' was not found."));

            if (!string.IsNullOrWhiteSpace(command.ReferenceType) && command.ReferenceId is { } referenceId && referenceId != Guid.Empty)
            {
                var type = command.ReferenceType.Trim().ToLowerInvariant();
                if (await sessions.HasMovementAsync(session.Id, command.Kind, type, referenceId, cancellationToken))
                    return Result.Failure<RecordedCashMovement>(Error.Conflict(
                        "CashManagement.Movement.DuplicateReference", $"A {command.Kind} movement for {type} '{referenceId}' is already recorded in this session."));
            }

            var recorded = session.RecordMovement(
                command.Kind, command.Amount, command.Reason, command.ReferenceType, command.ReferenceId, CashActor.Resolve(currentUser, command.RecordedBy));
            if (recorded.IsFailure) return Result.Failure<RecordedCashMovement>(recorded.Error);

            await unitOfWork.SaveChangesAsync(cancellationToken);
            return Result.Success(new RecordedCashMovement(recorded.Value.Id.Value, session.Balance));
        }
    }

    /// <summary>Closes a shift with the counted amount; the variance against the expected balance is stored.</summary>
    public sealed record CloseCashSessionCommand(Guid SessionId, decimal CountedAmount, string ClosedBy, string? Notes = null);

    public sealed record ClosedCashSession(decimal ExpectedAmount, decimal CountedAmount, decimal Variance);

    public sealed class CloseCashSessionCommandHandler(ICashSessionRepository sessions, ICashManagementUnitOfWork unitOfWork, IAuthorizationService authorization, ICurrentUser? currentUser = null,
        Platform.Application.Abstractions.Auditing.IBusinessEventSink? businessEvents = null)
    {
        public async Task<Result<ClosedCashSession>> HandleAsync(CloseCashSessionCommand command, CancellationToken cancellationToken = default)
        {
            var allowed = await authorization.AuthorizeAsync(CashManagement.Application.Security.CashManagementCapabilities.ManageSessions, cancellationToken);
            if (allowed.IsFailure) return Result.Failure<ClosedCashSession>(allowed.Error);

            var session = await sessions.GetByIdAsync(new CashSessionId(command.SessionId), cancellationToken, includeMovements: false);
            if (session is null)
                return Result.Failure<ClosedCashSession>(Error.NotFound(
                    "CashManagement.CloseSession.SessionNotFound", $"Cash session '{command.SessionId}' was not found."));

            var closed = session.Close(command.CountedAmount, CashActor.Resolve(currentUser, command.ClosedBy)!, command.Notes);
            if (closed.IsFailure) return Result.Failure<ClosedCashSession>(closed.Error);

            await unitOfWork.SaveChangesAsync(cancellationToken);
            var outcome = new ClosedCashSession(session.ExpectedAmount!.Value.Value, session.CountedAmount!.Value.Value, session.Variance!.Value);
            await CashAudit.RecordAsync(businessEvents, "cash.shift-closed", command.SessionId,   // FIX-05
                $"Drawer {session.DrawerCode} closed: expected {CashAudit.Money(outcome.ExpectedAmount)}, counted {CashAudit.Money(outcome.CountedAmount)}, difference {CashAudit.Money(outcome.Variance)}.");
            return Result.Success(outcome);
        }
    }
}

namespace CashManagement.Application.Queries
{
    using CashManagement.Application.DTOs;
    using CashManagement.Application.Repositories;

    internal static class CashMapping
    {
        public static CashSessionDto ToDto(this CashSession s) => new(
            s.Id.Value, s.DrawerCode, s.OpenedBy, s.OpeningFloat.Value, s.Balance, s.Status, s.OpenedAt, s.ClosedAt, s.ClosedBy,
            s.CountedAmount?.Value, s.ExpectedAmount?.Value, s.Variance, s.Notes,
            s.Movements.OrderBy(m => m.RecordedAt).Select(m => new CashMovementDto(
                m.Id.Value, m.Kind, m.Amount, m.SignedAmount, m.Reason, m.ReferenceType, m.ReferenceId, m.RecordedBy, m.RecordedAt)).ToList());
    }

    /// <summary><paramref name="IncludeMovements"/> false (MISS-06a): the shift and its balance only - what another module asks for before a sale.</summary>
    public sealed record GetCashSessionQuery(Guid SessionId, bool IncludeMovements = true);

    public sealed class GetCashSessionQueryHandler(ICashSessionRepository sessions)
    {
        public async Task<CashSessionDto?> HandleAsync(GetCashSessionQuery query, CancellationToken cancellationToken = default)
            => (await sessions.GetByIdAsync(new CashSessionId(query.SessionId), cancellationToken, query.IncludeMovements))?.ToDto();
    }

    public sealed record GetOpenCashSessionQuery(string DrawerCode, bool IncludeMovements = true);

    public sealed class GetOpenCashSessionQueryHandler(ICashSessionRepository sessions)
    {
        public async Task<CashSessionDto?> HandleAsync(GetOpenCashSessionQuery query, CancellationToken cancellationToken = default)
            => string.IsNullOrWhiteSpace(query.DrawerCode)
                ? null
                : (await sessions.GetOpenByDrawerAsync(query.DrawerCode.Trim().ToUpperInvariant(), cancellationToken, query.IncludeMovements))?.ToDto();
    }

    /// <summary>MISS-17: the drawer's open shift for the Cash drawer screen.</summary>
    public sealed record GetDrawerShiftQuery(string DrawerCode);

    /// <summary>
    /// MISS-17 (owner 2026-12-22): cashiers count without seeing what should be there. Without the permission to see the expected cash the
    /// balance is left out, and so are the amounts of the till's own movements (adding them up would give it away); what was paid in or out by
    /// hand, and the opening float, stay readable. <see cref="GetOpenCashSessionQuery"/> is for the module's contract, never for a screen.
    /// </summary>
    public sealed class GetDrawerShiftQueryHandler(ICashSessionRepository sessions, IAuthorizationService authorization)
    {
        public async Task<DrawerShiftDto?> HandleAsync(GetDrawerShiftQuery query, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(query.DrawerCode)) return null;
            var shift = await sessions.GetOpenByDrawerAsync(query.DrawerCode.Trim().ToUpperInvariant(), cancellationToken);
            if (shift is null) return null;

            var all = await authorization.IsAllowedAsync(CashManagement.Application.Security.CashManagementCapabilities.ViewExpected, cancellationToken);
            return new DrawerShiftDto(shift.Id.Value, shift.DrawerCode, shift.OpenedBy, shift.OpeningFloat.Value, all ? shift.Balance : null, shift.OpenedAt,
                shift.Movements.OrderBy(m => m.RecordedAt).Select(m =>
                {
                    var shown = all || m.Kind is CashMovementKind.PayIn or CashMovementKind.PayOut;
                    return new DrawerMovementDto(m.Id.Value, m.Kind, shown ? m.Amount : null, shown ? m.SignedAmount : null, m.Reason, m.RecordedBy, m.RecordedAt);
                }).ToList());
        }
    }

    public sealed record ListCashSessionsQuery(string? DrawerCode = null, CashSessionStatus? Status = null, int Page = 1, int PageSize = 50);

    public sealed class ListCashSessionsQueryHandler(ICashSessionRepository sessions)
    {
        public const int MaxPageSize = 200;

        public async Task<PagedCashSessions> HandleAsync(ListCashSessionsQuery query, CancellationToken cancellationToken = default)
        {
            var page = Math.Max(1, query.Page);
            var size = Math.Clamp(query.PageSize, 1, MaxPageSize);
            var drawer = string.IsNullOrWhiteSpace(query.DrawerCode) ? null : query.DrawerCode.Trim().ToUpperInvariant();

            var (items, total) = await sessions.ListAsync(drawer, query.Status, (page - 1) * size, size, cancellationToken);
            return new PagedCashSessions(
                items.Select(s => new CashSessionSummaryDto(s.Id.Value, s.DrawerCode, s.OpenedBy, s.Status, s.OpenedAt, s.ClosedAt, s.Variance)).ToList(),
                total, page, size);
        }
    }
}
