using Accounting.Domain.Entities;
using Accounting.Domain.Enums;
using Accounting.Domain.ValueObjects;
using Platform.Application.Abstractions.Authorization;

namespace Accounting.Application.Repositories
{
    public interface ISupplierAccountRepository
    {
        /// <summary>The supplier's account WITHOUT its entries (its balance is kept with it), or null.</summary>
        Task<SupplierAccount?> GetBySupplierAsync(Guid supplierId, CancellationToken cancellationToken = default);

        Task AddAsync(SupplierAccount account, CancellationToken cancellationToken = default);

        /// <summary>Whether an entry of this kind with this reference is already on the account.</summary>
        Task<bool> HasEntryAsync(SupplierAccountId accountId, SupplierEntryKind kind, string referenceType, Guid referenceId, CancellationToken cancellationToken = default);

        /// <summary>The accounts of these suppliers, or every account when <paramref name="supplierIds"/> is null (without entries).</summary>
        Task<IReadOnlyList<SupplierAccount>> ListAsync(IReadOnlyCollection<Guid>? supplierIds, CancellationToken cancellationToken = default);

        /// <summary>The entries recorded from <paramref name="from"/> (included) to <paramref name="to"/> (excluded), in their order.</summary>
        Task<IReadOnlyList<SupplierEntry>> GetEntriesAsync(SupplierAccountId accountId, DateTime from, DateTime to, CancellationToken cancellationToken = default);

        /// <summary>The balance right after the last entry recorded before <paramref name="at"/> (0 when there is none).</summary>
        Task<decimal> GetBalanceBeforeAsync(SupplierAccountId accountId, DateTime at, CancellationToken cancellationToken = default);

        /// <summary>MISS-13d: every payment to any supplier recorded from <paramref name="from"/> (included) to <paramref name="to"/> (excluded), with its supplier.</summary>
        Task<IReadOnlyList<(Guid SupplierId, SupplierEntry Entry)>> GetPaymentsAsync(DateTime from, DateTime to, CancellationToken cancellationToken = default);
    }
}

namespace Accounting.Application.Security
{
    /// <summary>MISS-13c: the supplier accounts' capabilities (declared with the expenses' by <see cref="AccountingCapabilityProvider"/>).</summary>
    public static class SupplierAccountCapabilities
    {
        /// <summary>See what the shop owes its suppliers and their statements - every licence state (the shop's own records).</summary>
        public const string ViewSupplierAccounts = "accounting.supplier.view";

        /// <summary>Pay suppliers and enter opening balances (owner, 2026-12-12: "Manage supplier accounts").</summary>
        public const string ManageSupplierAccounts = "accounting.supplier.manage";

        public static IReadOnlyList<CapabilityDescriptor> All { get; } =
        [
            new(ViewSupplierAccounts, AccountingCapabilities.Module, "View supplier accounts",
                "See what the shop owes each supplier and their statements. Available in every license state: the shop's records stay readable.",
                LicenseRequirement.None, IsSensitive: true),
            new(ManageSupplierAccounts, AccountingCapabilities.Module, "Manage supplier accounts",
                "Pay suppliers - cash comes out of this computer's drawer - and enter what the shop already owed them when it started keeping accounts.",
                LicenseRequirement.Module, IsSensitive: true)
        ];
    }
}

namespace Accounting.Application.Models
{
    using Accounting.Contracts.Models;

    /// <summary>What an entry on a supplier's account is (mirrors Accounting.Domain's SupplierEntryKind for the screen).</summary>
    public enum SupplierEntryKindResult
    {
        Opening = 1,
        Received = 2,
        Returned = 3,
        Payment = 4
    }

    /// <summary>A supplier's account: what the shop owes (Balance; negative = in the shop's favour). A supplier without one owes nothing.</summary>
    public sealed record SupplierAccountResult(Guid SupplierId, bool HasAccount, decimal Balance, bool HasOpening)
    {
        public decimal Owed => Balance > 0m ? Balance : 0m;
        public decimal InFavour => Balance < 0m ? -Balance : 0m;
    }

    /// <summary>A supplier and their account, as the Supplier accounts screen lists them.</summary>
    public sealed record SupplierAccountRowResult(Guid SupplierId, string Code, string Name, bool IsActive, SupplierAccountResult Account);

    public sealed record SupplierStatementLine(
        Guid EntryId, DateTime At, SupplierEntryKindResult Kind, decimal Amount, decimal BalanceAfter, string? Document, string? PaymentNumber,
        AccountingPaymentMethodContract? Method, string? Note, string? RecordedBy);

    /// <summary>A supplier's statement: the balance before <see cref="From"/>, the entries until <see cref="To"/> (excluded), the balance after.</summary>
    public sealed record SupplierStatementResult(Guid SupplierId, DateTime From, DateTime To, decimal OpeningBalance, IReadOnlyList<SupplierStatementLine> Lines, decimal ClosingBalance);

    /// <summary>A payment made: the account after it, its number, the drawer the cash left, what the drawer device could not do.</summary>
    public sealed record SupplierPaymentOutcome(SupplierAccountResult Account, string PaymentNumber, string? DrawerCode, string? DeviceNotice);
}

namespace Accounting.Application.Queries
{
    using Accounting.Application.Models;
    using Accounting.Application.Repositories;
    using Accounting.Application.Security;
    using Accounting.Contracts.Models;
    using Platform.Core.Results;
    using Suppliers.Contracts.Interfaces;
    using Suppliers.Contracts.Models;

    internal static class SupplierAccountMapping
    {
        public static SupplierAccountResult ToResult(this SupplierAccount a) => new(a.SupplierId, true, a.Balance, a.HasOpening);

        public static SupplierAccountResult None(Guid supplierId) => new(supplierId, false, 0m, false);

        public static SupplierStatementLine ToLine(this SupplierEntry e) => new(
            e.Id.Value, e.RecordedAt, (SupplierEntryKindResult)(int)e.Kind, e.Amount, e.BalanceAfter, e.Document,
            e.Kind == SupplierEntryKind.Payment ? e.PaymentNumber : null, e.Method is { } m ? (AccountingPaymentMethodContract)(int)m : null, e.Note, e.RecordedBy);
    }

    /// <summary>
    /// The Supplier accounts screen's list: suppliers with their accounts. <see cref="Text"/> searches suppliers (code, name...); without it the
    /// first <see cref="ListSupplierAccountRowsQueryHandler.PageSize"/> active suppliers by name. <see cref="OnlyOwing"/>: only the suppliers the
    /// shop owes, most owed first.
    /// </summary>
    public sealed record ListSupplierAccountRowsQuery(string? Text = null, bool OnlyOwing = false, IReadOnlyCollection<Guid>? SupplierIds = null);

    public sealed class ListSupplierAccountRowsQueryHandler(ISupplierAccountRepository accounts, IAuthorizationService authorization, ISupplierReader? suppliers = null)
    {
        public const int PageSize = 200;

        public async Task<Result<IReadOnlyList<SupplierAccountRowResult>>> HandleAsync(ListSupplierAccountRowsQuery query, CancellationToken cancellationToken = default)
        {
            var allowed = await authorization.AuthorizeAsync(SupplierAccountCapabilities.ViewSupplierAccounts, cancellationToken);
            if (allowed.IsFailure) return Result.Failure<IReadOnlyList<SupplierAccountRowResult>>(allowed.Error);
            if (suppliers is null) return Result.Success<IReadOnlyList<SupplierAccountRowResult>>([]);   // the suppliers module is not installed

            var text = query.Text?.Trim() ?? string.Empty;
            IReadOnlyList<SupplierLookupResult> people;
            IReadOnlyList<SupplierAccount> found;
            if (query.SupplierIds is { Count: > 0 } ids)
            {
                people = await suppliers.FindByIdsAsync(ids, cancellationToken);
                found = await accounts.ListAsync(ids, cancellationToken);
            }
            else if (query.OnlyOwing)
            {
                found = (await accounts.ListAsync(null, cancellationToken)).Where(a => a.Balance > 0m).ToList();
                people = await suppliers.FindByIdsAsync(found.Select(a => a.SupplierId).ToList(), cancellationToken);
                if (text.Length > 0) people = people.Where(p => p.Code.Contains(text, StringComparison.OrdinalIgnoreCase) || p.Name.Contains(text, StringComparison.OrdinalIgnoreCase)).ToList();
            }
            else
            {
                people = text.Length > 0 ? await suppliers.SearchAsync(text, PageSize, cancellationToken) : await suppliers.ListAsync(0, PageSize, true, cancellationToken);
                found = await accounts.ListAsync(people.Select(p => p.SupplierId).ToList(), cancellationToken);
            }

            var bySupplier = found.ToDictionary(a => a.SupplierId);
            var rows = people.Select(p => new SupplierAccountRowResult(p.SupplierId, p.Code, p.Name, p.Status == SupplierStatusContract.Active,
                bySupplier.TryGetValue(p.SupplierId, out var a) ? a.ToResult() : SupplierAccountMapping.None(p.SupplierId)));
            rows = query.OnlyOwing
                ? rows.OrderByDescending(r => r.Account.Balance).ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase)
                : rows.OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase);
            return Result.Success<IReadOnlyList<SupplierAccountRowResult>>(rows.ToList());
        }
    }

    /// <summary>A supplier's statement from <see cref="From"/> to <see cref="To"/> (UTC; To excluded).</summary>
    public sealed record GetSupplierStatementQuery(Guid SupplierId, DateTime From, DateTime To);

    public sealed class GetSupplierStatementQueryHandler(ISupplierAccountRepository accounts, IAuthorizationService authorization)
    {
        public async Task<Result<SupplierStatementResult>> HandleAsync(GetSupplierStatementQuery query, CancellationToken cancellationToken = default)
        {
            var allowed = await authorization.AuthorizeAsync(SupplierAccountCapabilities.ViewSupplierAccounts, cancellationToken);
            if (allowed.IsFailure) return Result.Failure<SupplierStatementResult>(allowed.Error);
            if (query.To <= query.From)
                return Result.Failure<SupplierStatementResult>(Error.Validation("Accounting.SupplierStatement.PeriodInvalid", "The statement's end must be after its start."));

            var account = await accounts.GetBySupplierAsync(query.SupplierId, cancellationToken);
            if (account is null) return Result.Success(new SupplierStatementResult(query.SupplierId, query.From, query.To, 0m, [], 0m));

            var opening = await accounts.GetBalanceBeforeAsync(account.Id, query.From, cancellationToken);
            var lines = (await accounts.GetEntriesAsync(account.Id, query.From, query.To, cancellationToken)).Select(e => e.ToLine()).ToList();
            return Result.Success(new SupplierStatementResult(query.SupplierId, query.From, query.To, opening, lines, lines.Count > 0 ? lines[^1].BalanceAfter : opening));
        }
    }
}

namespace Accounting.Application.Commands
{
    using System.Globalization;
    using Accounting.Application.Abstractions;
    using Accounting.Application.Models;
    using Accounting.Application.Queries;
    using Accounting.Application.Repositories;
    using Accounting.Application.Security;
    using Accounting.Contracts.Interfaces;
    using Accounting.Contracts.Models;
    using Platform.Application.Abstractions.Auditing;
    using Platform.Application.Abstractions.Data;
    using Platform.Core.Results;
    using Suppliers.Contracts.Interfaces;
    using Suppliers.Contracts.Models;

    internal static class SupplierSupport
    {
        public const string PaymentReference = "supplier-payment";

        public static Task AuditAsync(IBusinessEventSink? sink, string action, Guid supplierId, string summary, string? details = null)
            => sink.TryRecordAsync(BusinessEvent.Create(AccountingCapabilities.Module, action, "supplier-account", supplierId.ToString(), summary, details));

        public static async Task<Result<SupplierLookupResult>> FindAsync(ISupplierLookup? suppliers, Guid supplierId, CancellationToken cancellationToken)
        {
            if (suppliers is null)
                return Result.Failure<SupplierLookupResult>(Error.Conflict("Accounting.Supplier.ModuleMissing", "Supplier accounts need the suppliers module, which is not installed."));
            var supplier = await suppliers.FindByIdAsync(supplierId, cancellationToken);
            return supplier is null
                ? Result.Failure<SupplierLookupResult>(Error.NotFound("Accounting.Supplier.NotFound", "The supplier was not found."))
                : Result.Success(supplier);
        }

        public static string Money(decimal value) => value.ToString("0.00", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// What the shop already owed the supplier (positive) or had in its favour (negative) when it started keeping supplier accounts - once per
    /// supplier, audited, the first line of the statement (owner, 2026-12-12: for shops moving from a notebook).
    /// </summary>
    public sealed record SetSupplierOpeningCommand(Guid SupplierId, decimal Amount, string? Note = null);

    /// <summary>
    /// Money paid to a supplier (owner, 2026-12-12): Cash out of this computer's drawer shift (the till's cash desk, in the same transaction),
    /// Bank transfer or Other (with a note saying how). A payment above what is owed stays in the shop's favour.
    /// </summary>
    public sealed record PaySupplierCommand(Guid SupplierId, decimal Amount, AccountingPaymentMethodContract Method, string? Note = null);

    public sealed class SupplierAccountCommandsHandler(
        ISupplierAccountRepository accounts,
        IAccountingUnitOfWork unitOfWork,
        IAuthorizationService authorization,
        ISupplierLookup? suppliers = null,
        IAccountingCashDesk? cashDesk = null,
        IAtomicOperation? atomicOperation = null,
        ICurrentUser? currentUser = null,
        IBusinessEventSink? businessEvents = null,
        TimeProvider? timeProvider = null)
    {
        public async Task<Result<SupplierAccountResult>> HandleAsync(SetSupplierOpeningCommand command, CancellationToken cancellationToken = default)
        {
            var allowed = await authorization.AuthorizeAsync(SupplierAccountCapabilities.ManageSupplierAccounts, cancellationToken);
            if (allowed.IsFailure) return Result.Failure<SupplierAccountResult>(allowed.Error);
            var supplier = await SupplierSupport.FindAsync(suppliers, command.SupplierId, cancellationToken);
            if (supplier.IsFailure) return Result.Failure<SupplierAccountResult>(supplier.Error);
            if (decimal.Round(command.Amount, 2) != command.Amount)
                return Result.Failure<SupplierAccountResult>(Error.Validation("Accounting.SupplierAccount.OpeningDecimals", "The opening balance has at most 2 decimals."));

            var now = ExpenseSupport.Now(timeProvider);
            var (account, isNew) = await GetOrOpenAsync(command.SupplierId, now, cancellationToken);
            if (account is null) return Result.Failure<SupplierAccountResult>(Error.Validation("Accounting.SupplierAccount.SupplierRequired", "A supplier is required."));

            var entry = account.SetOpening(command.Amount, command.Note, ExpenseSupport.Actor(currentUser), now);
            if (entry.IsFailure) return Result.Failure<SupplierAccountResult>(entry.Error);
            if (isNew) await accounts.AddAsync(account, cancellationToken);
            await unitOfWork.SaveChangesAsync(cancellationToken);

            await SupplierSupport.AuditAsync(businessEvents, "accounting.supplier-opening-entered", command.SupplierId,
                $"{supplier.Value.Code} {supplier.Value.Name}: opening balance {SupplierSupport.Money(command.Amount)}"
                + (command.Amount < 0m ? " in the shop's favour" : " owed") + $"; balance {SupplierSupport.Money(account.Balance)}.",
                $"entry={entry.Value.Id.Value}");
            return Result.Success(account.ToResult());
        }

        public async Task<Result<SupplierPaymentOutcome>> HandleAsync(PaySupplierCommand command, CancellationToken cancellationToken = default)
        {
            var allowed = await authorization.AuthorizeAsync(SupplierAccountCapabilities.ManageSupplierAccounts, cancellationToken);
            if (allowed.IsFailure) return Result.Failure<SupplierPaymentOutcome>(allowed.Error);
            var supplier = await SupplierSupport.FindAsync(suppliers, command.SupplierId, cancellationToken);
            if (supplier.IsFailure) return Result.Failure<SupplierPaymentOutcome>(supplier.Error);
            var cash = command.Method == AccountingPaymentMethodContract.Cash;
            if (cash && (cashDesk is null || !await cashDesk.CanUseCashAsync(cancellationToken)))
                return Result.Failure<SupplierPaymentOutcome>(Error.Conflict("Accounting.SupplierPayment.CashUnavailable",
                    "Cash can only be taken from a cash drawer kept on this computer. Choose bank transfer or other."));

            var now = ExpenseSupport.Now(timeProvider);
            Func<Task<Result<(SupplierAccount Account, SupplierEntry Entry, string? Drawer)>>> work = async () =>
            {
                var (account, isNew) = await GetOrOpenAsync(command.SupplierId, now, cancellationToken);
                if (account is null)
                    return Result.Failure<(SupplierAccount, SupplierEntry, string?)>(Error.Validation("Accounting.SupplierAccount.SupplierRequired", "A supplier is required."));
                var paid = account.Pay(command.Amount, (AccountingPaymentMethod)(int)command.Method, command.Note, ExpenseSupport.Actor(currentUser), now);
                if (paid.IsFailure) return Result.Failure<(SupplierAccount, SupplierEntry, string?)>(paid.Error);

                string? drawer = null;
                if (cash)
                {
                    var reason = $"Paid to supplier {supplier.Value.Code} {supplier.Value.Name} ({paid.Value.PaymentNumber})" + (paid.Value.Note is { } n ? " - " + n : string.Empty);
                    var taken = await cashDesk!.TakeCashAsync(new AccountingCashRequest(SupplierSupport.PaymentReference, paid.Value.Id.Value, command.Amount,
                        reason.Length > 200 ? reason[..200] : reason), cancellationToken);
                    if (!taken.IsSuccess)
                        return Result.Failure<(SupplierAccount, SupplierEntry, string?)>(Error.Conflict(taken.ErrorCode ?? "Accounting.SupplierPayment.CashFailed",
                            $"{taken.ErrorMessage} Nothing was saved."));
                    drawer = taken.DrawerCode;
                }

                if (isNew) await accounts.AddAsync(account, cancellationToken);
                await unitOfWork.SaveChangesAsync(cancellationToken);
                return Result.Success((account, paid.Value, drawer));
            };
            var committed = atomicOperation is null ? await work() : await atomicOperation.ExecuteAsync(work, cancellationToken);
            if (committed.IsFailure) return Result.Failure<SupplierPaymentOutcome>(committed.Error);

            var (done, entry, drawerCode) = committed.Value;
            await SupplierSupport.AuditAsync(businessEvents, "accounting.supplier-paid", command.SupplierId,
                $"{entry.PaymentNumber}: {SupplierSupport.Money(command.Amount)} paid to {supplier.Value.Code} {supplier.Value.Name} by {command.Method.ToString().ToLowerInvariant()}"
                + (drawerCode is { } d ? $" from drawer {d}" : string.Empty) + $"; balance {SupplierSupport.Money(done.Balance)}.",
                entry.Note is null ? $"entry={entry.Id.Value}" : $"entry={entry.Id.Value}; note={entry.Note}");
            var notice = cash ? await cashDesk!.OpenDrawerAsync(CancellationToken.None) : null;
            return Result.Success(new SupplierPaymentOutcome(done.ToResult(), entry.PaymentNumber, drawerCode, notice));
        }

        private async Task<(SupplierAccount? Account, bool IsNew)> GetOrOpenAsync(Guid supplierId, DateTime now, CancellationToken cancellationToken)
        {
            var account = await accounts.GetBySupplierAsync(supplierId, cancellationToken);
            if (account is not null) return (account, false);
            var opened = SupplierAccount.Open(supplierId, now);
            return opened.IsSuccess ? (opened.Value, true) : (null, false);
        }
    }

    /// <summary>
    /// The goods Purchasing reports inside ITS operation (a delivery received, a return sent), for a user it already authorized - reached only
    /// through this module's contracts (SupplierLedger). Every delivery and return is recorded once.
    /// </summary>
    public sealed class SupplierLedgerOperations(
        ISupplierAccountRepository accounts, IAccountingUnitOfWork unitOfWork, ICurrentUser? currentUser = null, TimeProvider? timeProvider = null)
    {
        internal Task<Result<decimal>> ReceivedAsync(SupplierGoodsRequest request, CancellationToken cancellationToken = default)
            => RecordAsync(request, SupplierEntryKind.Received, cancellationToken);

        internal Task<Result<decimal>> ReturnedAsync(SupplierGoodsRequest request, CancellationToken cancellationToken = default)
            => RecordAsync(request, SupplierEntryKind.Returned, cancellationToken);

        private async Task<Result<decimal>> RecordAsync(SupplierGoodsRequest request, SupplierEntryKind kind, CancellationToken cancellationToken)
        {
            var now = ExpenseSupport.Now(timeProvider);
            var account = await accounts.GetBySupplierAsync(request.SupplierId, cancellationToken);
            var isNew = account is null;
            if (account is null)
            {
                var opened = SupplierAccount.Open(request.SupplierId, now);
                if (opened.IsFailure) return Result.Failure<decimal>(opened.Error);
                account = opened.Value;
            }
            else if (!string.IsNullOrWhiteSpace(request.ReferenceType)
                     && await accounts.HasEntryAsync(account.Id, kind, request.ReferenceType.Trim().ToLowerInvariant(), request.ReferenceId, cancellationToken))
            {
                return Result.Failure<decimal>(Error.Conflict("Accounting.SupplierEntry.DuplicateReference",
                    $"The {request.ReferenceType} '{request.ReferenceId}' is already on this supplier's account."));
            }

            var by = currentUser is { IsAuthenticated: true } me ? me.UserName : request.RecordedBy;
            var entry = kind == SupplierEntryKind.Received
                ? account.RecordReceived(request.Amount, request.ReferenceType, request.ReferenceId, request.Document, by, now)
                : account.RecordReturned(request.Amount, request.ReferenceType, request.ReferenceId, request.Document, by, now);
            if (entry.IsFailure) return Result.Failure<decimal>(entry.Error);

            if (isNew) await accounts.AddAsync(account, cancellationToken);
            await unitOfWork.SaveChangesAsync(cancellationToken);
            return Result.Success(account.Balance);
        }
    }
}
