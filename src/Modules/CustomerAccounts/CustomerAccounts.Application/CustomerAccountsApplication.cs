using CustomerAccounts.Domain.Entities;
using CustomerAccounts.Domain.Enums;
using CustomerAccounts.Domain.ValueObjects;
using Platform.Application.Abstractions.Authorization;

namespace CustomerAccounts.Application.Abstractions
{
    /// <summary>Saves changes to the CustomerAccounts module's own persistence (CustomerAccountsDbContext).</summary>
    public interface ICustomerAccountsUnitOfWork
    {
        Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
    }
}

namespace CustomerAccounts.Application.Repositories
{
    public interface ICustomerAccountRepository
    {
        /// <summary>The customer's account WITHOUT its entries (its balance is kept with it), or null.</summary>
        Task<CustomerAccount?> GetByCustomerAsync(Guid customerId, CancellationToken cancellationToken = default);

        Task AddAsync(CustomerAccount account, CancellationToken cancellationToken = default);

        /// <summary>Whether an entry of this kind with this reference is already on the account (an indexed lookup).</summary>
        Task<bool> HasEntryAsync(CustomerAccountId accountId, AccountEntryKind kind, string referenceType, Guid referenceId, CancellationToken cancellationToken = default);

        /// <summary>The entries that can raise the balance (opening, sales, money paid out), oldest first - for "oldest paid first".</summary>
        Task<IReadOnlyList<AccountEntry>> GetChargesAsync(CustomerAccountId accountId, CancellationToken cancellationToken = default);

        /// <summary>The same for several accounts at once (lists of accounts).</summary>
        Task<IReadOnlyDictionary<CustomerAccountId, IReadOnlyList<AccountEntry>>> GetChargesAsync(IReadOnlyCollection<CustomerAccountId> accountIds, CancellationToken cancellationToken = default);

        /// <summary>What a sale put on the account and what its returns took off it already.</summary>
        Task<(decimal Charged, decimal Returned)> GetSaleOnAccountAsync(CustomerAccountId accountId, Guid saleId, CancellationToken cancellationToken = default);

        /// <summary>The entries recorded from <paramref name="from"/> (included) to <paramref name="to"/> (excluded), in their order.</summary>
        Task<IReadOnlyList<AccountEntry>> GetEntriesAsync(CustomerAccountId accountId, DateTime from, DateTime to, CancellationToken cancellationToken = default);

        /// <summary>The balance right after the last entry recorded before <paramref name="at"/> (0 when there is none).</summary>
        Task<decimal> GetBalanceBeforeAsync(CustomerAccountId accountId, DateTime at, CancellationToken cancellationToken = default);

        /// <summary>The accounts of these customers, or every account when <paramref name="customerIds"/> is null (without entries).</summary>
        Task<IReadOnlyList<CustomerAccount>> ListAsync(IReadOnlyCollection<Guid>? customerIds, CancellationToken cancellationToken = default);

        /// <summary>MISS-12c: the entries of these kinds on every account, recorded from <paramref name="from"/> (included) to <paramref name="to"/> (included).</summary>
        /// <summary>MISS-12d: the last <paramref name="count"/> entries of the account, oldest first.</summary>
        Task<IReadOnlyList<AccountEntry>> GetLastEntriesAsync(CustomerAccountId accountId, int count, CancellationToken cancellationToken = default);

        Task<IReadOnlyList<AccountEntry>> GetEntriesOfKindsAsync(IReadOnlyCollection<AccountEntryKind> kinds, DateTime from, DateTime to, CancellationToken cancellationToken = default);
    }
}

namespace CustomerAccounts.Application.Security
{
    /// <summary>The capabilities the CustomerAccounts module's operations check (declared to the platform catalog by <see cref="CustomerAccountsCapabilityProvider"/>).</summary>
    public static class CustomerAccountsCapabilities
    {
        public const string Module = "customer-accounts";

        /// <summary>See balances, limits and statements. What a customer owes is personal; reading it never depends on the licence (the data is the shop's).</summary>
        public const string ViewAccounts = "accounts.account.view";

        /// <summary>A manager's: set a customer's credit limit and days to pay, and enter the opening balance (owner, 2026-12-07).</summary>
        public const string ManageAccounts = "accounts.account.manage";

        public static IReadOnlyList<CapabilityDescriptor> All { get; } =
        [
            new(ViewAccounts, Module, "View customer accounts",
                "See what customers owe, their credit limits, who is overdue and their statements. Available in every license state: the shop must always see what it is owed.",
                LicenseRequirement.None, IsSensitive: true),
            new(ManageAccounts, Module, "Manage customer accounts",
                "Set a customer's credit limit and days to pay, and enter what they already owed when the shop started keeping accounts.",
                LicenseRequirement.Module, IsSensitive: true)
        ];
    }

    public sealed class CustomerAccountsCapabilityProvider : ICapabilityProvider
    {
        public IReadOnlyCollection<CapabilityDescriptor> GetCapabilities() => CustomerAccountsCapabilities.All;
    }
}

namespace CustomerAccounts.Application.Queries
{
    using CustomerAccounts.Application.Repositories;
    using CustomerAccounts.Application.Security;
    using CustomerAccounts.Contracts.Models;
    using Platform.Core.Results;

    internal static class AccountMapping
    {
        public static CustomerAccountResult ToResult(this CustomerAccount account, IEnumerable<AccountEntry> charges, DateTime now) => new(
            account.CustomerId, true, account.CreditLimit, account.DaysToPay, account.Balance, account.Available, account.InFavour,
            account.OverdueAmount(charges, now), account.Balance > 0m ? account.OldestUnpaidAt : null, account.DueSince(now)) { HasOpening = account.HasOpening };

        public static CustomerAccountResult NoAccount(Guid customerId) => new(
            customerId, false, 0m, CustomerAccount.DefaultDaysToPay, 0m, 0m, 0m, 0m, null, null);

        public static AccountStatementLine ToLine(this AccountEntry e) => new(
            e.Id.Value, e.RecordedAt, (AccountEntryKindContract)(int)e.Kind, e.Amount, e.BalanceAfter, e.ReferenceType, e.ReferenceId, e.SaleId, e.Note, e.RecordedBy);
    }

    /// <summary>A customer's account (a customer without one is shown with no credit and nothing owed).</summary>
    public sealed record GetCustomerAccountQuery(Guid CustomerId);

    public sealed class GetCustomerAccountQueryHandler(ICustomerAccountRepository accounts, IAuthorizationService authorization, TimeProvider? timeProvider = null)
    {
        public async Task<Result<CustomerAccountResult>> HandleAsync(GetCustomerAccountQuery query, CancellationToken cancellationToken = default)
        {
            var allowed = await authorization.AuthorizeAsync(CustomerAccountsCapabilities.ViewAccounts, cancellationToken);
            if (allowed.IsFailure) return Result.Failure<CustomerAccountResult>(allowed.Error);
            return Result.Success(await ExecuteAsync(query, cancellationToken));
        }

        /// <summary>The same WITHOUT the capability check, for trusted calls through this module's contracts (e.g. the till showing the balance).</summary>
        internal async Task<CustomerAccountResult> ExecuteAsync(GetCustomerAccountQuery query, CancellationToken cancellationToken = default)
        {
            var account = await accounts.GetByCustomerAsync(query.CustomerId, cancellationToken);
            if (account is null) return AccountMapping.NoAccount(query.CustomerId);

            var charges = account.Balance > 0m ? await accounts.GetChargesAsync(account.Id, cancellationToken) : [];
            return account.ToResult(charges, (timeProvider ?? TimeProvider.System).GetUtcNow().UtcDateTime);
        }
    }

    /// <summary>Accounts, most owed first. <see cref="OnlyOwing"/>: only customers who owe something; <see cref="OnlyOverdue"/>: only the overdue.</summary>
    public sealed record ListCustomerAccountsQuery(IReadOnlyCollection<Guid>? CustomerIds = null, bool OnlyOwing = false, bool OnlyOverdue = false);

    public sealed class ListCustomerAccountsQueryHandler(ICustomerAccountRepository accounts, IAuthorizationService authorization, TimeProvider? timeProvider = null)
    {
        public async Task<Result<IReadOnlyList<CustomerAccountResult>>> HandleAsync(ListCustomerAccountsQuery query, CancellationToken cancellationToken = default)
        {
            var allowed = await authorization.AuthorizeAsync(CustomerAccountsCapabilities.ViewAccounts, cancellationToken);
            if (allowed.IsFailure) return Result.Failure<IReadOnlyList<CustomerAccountResult>>(allowed.Error);
            return Result.Success(await ExecuteAsync(query, cancellationToken));
        }

        internal async Task<IReadOnlyList<CustomerAccountResult>> ExecuteAsync(ListCustomerAccountsQuery query, CancellationToken cancellationToken = default)
        {
            var now = (timeProvider ?? TimeProvider.System).GetUtcNow().UtcDateTime;
            var list = await accounts.ListAsync(query.CustomerIds, cancellationToken);
            if (query.OnlyOwing || query.OnlyOverdue) list = list.Where(a => a.Balance > 0m).ToList();
            if (query.OnlyOverdue) list = list.Where(a => a.IsOverdue(now)).ToList();

            var owing = list.Where(a => a.Balance > 0m).Select(a => a.Id).ToList();
            var charges = owing.Count > 0 ? await accounts.GetChargesAsync(owing, cancellationToken) : new Dictionary<CustomerAccountId, IReadOnlyList<AccountEntry>>();
            return list
                .Select(a => a.ToResult(charges.TryGetValue(a.Id, out var c) ? c : [], now))
                .OrderByDescending(a => a.Balance)
                .ToList();
        }
    }

    /// <summary>MISS-12c: a customer and their account, as the Customer accounts screen lists them.</summary>
    public sealed record AccountRowResult(Guid CustomerId, string Code, string Name, bool IsActive, CustomerAccountResult Account);

    /// <summary>
    /// MISS-12c (owner's choices 2026-12-10): the Customer accounts screen's list - customers with their accounts. <see cref="Text"/> searches
    /// customers (code, name, e-mail, phone); without it the first <see cref="ListAccountRowsQueryHandler.PageSize"/> active customers by code.
    /// <see cref="OnlyOwing"/> / <see cref="OnlyOverdue"/>: the overdue list - only accounts that owe / are overdue, most owed first.
    /// </summary>
    public sealed record ListAccountRowsQuery(string? Text = null, bool OnlyOwing = false, bool OnlyOverdue = false, IReadOnlyCollection<Guid>? CustomerIds = null);

    public sealed class ListAccountRowsQueryHandler(ListCustomerAccountsQueryHandler accounts, IAuthorizationService authorization,
        Customers.Contracts.Interfaces.ICustomerReader? customers = null)
    {
        public const int PageSize = 200;

        public async Task<Result<IReadOnlyList<AccountRowResult>>> HandleAsync(ListAccountRowsQuery query, CancellationToken cancellationToken = default)
        {
            var allowed = await authorization.AuthorizeAsync(CustomerAccountsCapabilities.ViewAccounts, cancellationToken);
            if (allowed.IsFailure) return Result.Failure<IReadOnlyList<AccountRowResult>>(allowed.Error);
            if (customers is null) return Result.Success<IReadOnlyList<AccountRowResult>>([]);

            var text = query.Text?.Trim() ?? string.Empty;
            IReadOnlyList<Customers.Contracts.Models.CustomerLookupResult> people;
            IReadOnlyList<CustomerAccountResult> found;
            if (query.CustomerIds is { Count: > 0 } ids)
            {
                people = await customers.FindByIdsAsync(ids, cancellationToken);
                found = await accounts.ExecuteAsync(new ListCustomerAccountsQuery(ids), cancellationToken);
            }
            else if (query.OnlyOwing || query.OnlyOverdue)
            {
                found = await accounts.ExecuteAsync(new ListCustomerAccountsQuery(null, query.OnlyOwing, query.OnlyOverdue), cancellationToken);
                people = await customers.FindByIdsAsync(found.Select(a => a.CustomerId).ToList(), cancellationToken);
                if (text.Length > 0) people = people.Where(p => Matches(p, text)).ToList();
            }
            else
            {
                people = text.Length > 0 ? await customers.SearchAsync(text, PageSize, cancellationToken) : await customers.ListAsync(0, PageSize, true, cancellationToken);
                found = await accounts.ExecuteAsync(new ListCustomerAccountsQuery(people.Select(p => p.CustomerId).ToList()), cancellationToken);
            }

            var byCustomer = found.ToDictionary(a => a.CustomerId);
            var rows = people.Select(p => new AccountRowResult(p.CustomerId, p.Code, p.Name, p.Status == Customers.Contracts.Models.CustomerStatusContract.Active,
                byCustomer.TryGetValue(p.CustomerId, out var a) ? a : AccountMapping.NoAccount(p.CustomerId)));
            rows = query.OnlyOwing || query.OnlyOverdue
                ? rows.OrderByDescending(r => query.OnlyOverdue ? r.Account.Overdue : r.Account.Balance).ThenBy(r => r.Code, StringComparer.OrdinalIgnoreCase)
                : rows.OrderBy(r => r.Code, StringComparer.OrdinalIgnoreCase);
            return Result.Success<IReadOnlyList<AccountRowResult>>(rows.ToList());
        }

        private static bool Matches(Customers.Contracts.Models.CustomerLookupResult p, string text)
            => p.Code.Contains(text, StringComparison.OrdinalIgnoreCase) || p.Name.Contains(text, StringComparison.OrdinalIgnoreCase)
               || (p.Phone ?? string.Empty).Contains(text, StringComparison.OrdinalIgnoreCase) || (p.Email ?? string.Empty).Contains(text, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A customer's statement from <see cref="From"/> to <see cref="To"/> (UTC; To excluded).</summary>
    public sealed record GetAccountStatementQuery(Guid CustomerId, DateTime From, DateTime To);

    public sealed class GetAccountStatementQueryHandler(ICustomerAccountRepository accounts, IAuthorizationService authorization)
    {
        public async Task<Result<AccountStatementResult>> HandleAsync(GetAccountStatementQuery query, CancellationToken cancellationToken = default)
        {
            var allowed = await authorization.AuthorizeAsync(CustomerAccountsCapabilities.ViewAccounts, cancellationToken);
            if (allowed.IsFailure) return Result.Failure<AccountStatementResult>(allowed.Error);
            return await ExecuteAsync(query, cancellationToken);
        }

        internal async Task<Result<AccountStatementResult>> ExecuteAsync(GetAccountStatementQuery query, CancellationToken cancellationToken = default)
        {
            if (query.To <= query.From)
                return Result.Failure<AccountStatementResult>(Error.Validation("CustomerAccounts.Statement.PeriodInvalid", "The statement's end must be after its start."));

            var account = await accounts.GetByCustomerAsync(query.CustomerId, cancellationToken);
            if (account is null) return Result.Success(new AccountStatementResult(query.CustomerId, query.From, query.To, 0m, [], 0m));

            var opening = await accounts.GetBalanceBeforeAsync(account.Id, query.From, cancellationToken);
            var lines = (await accounts.GetEntriesAsync(account.Id, query.From, query.To, cancellationToken)).Select(e => e.ToLine()).ToList();
            return Result.Success(new AccountStatementResult(query.CustomerId, query.From, query.To, opening, lines, lines.Count > 0 ? lines[^1].BalanceAfter : opening));
        }
    }

    /// <summary>
    /// MISS-12c: the money that moved through all accounts in a period (the Business overview's "Payments on accounts"): payments and
    /// deposits received, and money in customers' favour paid back. Amounts are TEXT in SQLite, so they are added up here.
    /// </summary>
    public sealed class GetAccountMoneyQueryHandler(ICustomerAccountRepository accounts)
    {
        internal async Task<AccountMoneyTotals> ExecuteAsync(DateTime from, DateTime to, CancellationToken cancellationToken = default)
        {
            var entries = await accounts.GetEntriesOfKindsAsync([AccountEntryKind.Payment, AccountEntryKind.PaidOut], from, to, cancellationToken);
            return new AccountMoneyTotals(
                -entries.Where(e => e.Kind == AccountEntryKind.Payment).Sum(e => e.Amount),
                entries.Where(e => e.Kind == AccountEntryKind.PaidOut).Sum(e => e.Amount));
        }
    }

    /// <summary>How much of a refund from a sale would go to the account (see CustomerAccount.AccountPartOfReturn).</summary>
    public sealed class GetReturnAccountPartQueryHandler(ICustomerAccountRepository accounts)
    {
        internal async Task<decimal> ExecuteAsync(Guid customerId, Guid saleId, decimal refundAmount, CancellationToken cancellationToken = default)
        {
            var account = await accounts.GetByCustomerAsync(customerId, cancellationToken);
            if (account is null) return 0m;
            var (charged, returned) = await accounts.GetSaleOnAccountAsync(account.Id, saleId, cancellationToken);
            return account.AccountPartOfReturn(refundAmount, charged, returned);
        }
    }
}

namespace CustomerAccounts.Application.Commands
{
    using CustomerAccounts.Application.Abstractions;
    using CustomerAccounts.Application.Queries;
    using CustomerAccounts.Application.Repositories;
    using CustomerAccounts.Application.Security;
    using CustomerAccounts.Contracts.Models;
    using Customers.Contracts.Interfaces;
    using Customers.Contracts.Models;
    using Platform.Application.Abstractions.Auditing;
    using Platform.Core.Results;

    /// <summary>Who did it: the signed-in user whenever someone is signed in (as the till and the cash drawer), otherwise the name given.</summary>
    internal static class AccountActor
    {
        public static string? Resolve(ICurrentUser? currentUser, string? supplied)
            => currentUser is { IsAuthenticated: true } ? currentUser.UserName : supplied;
    }

    /// <summary>The account entries of the audit log: recorded after the commit, best effort.</summary>
    internal static class AccountAudit
    {
        public static Task RecordAsync(IBusinessEventSink? sink, string action, Guid customerId, string summary, string? details = null)
            => sink.TryRecordAsync(BusinessEvent.Create(CustomerAccountsCapabilities.Module, action, "customer-account", customerId.ToString(), summary, details));
    }

    internal static class AccountCustomers
    {
        /// <summary>An account is opened or changed by a manager only for an existing, active customer.</summary>
        public static async Task<Result<CustomerLookupResult>> FindActiveAsync(ICustomerLookup customers, Guid customerId, CancellationToken cancellationToken)
        {
            var customer = await customers.FindByIdAsync(customerId, cancellationToken);
            if (customer is null)
                return Result.Failure<CustomerLookupResult>(Error.NotFound("CustomerAccounts.Customer.NotFound", "The customer was not found."));
            if (customer.Status != CustomerStatusContract.Active)
                return Result.Failure<CustomerLookupResult>(Error.Conflict("CustomerAccounts.Customer.Inactive", "The customer is inactive. Reactivate it first."));
            return Result.Success(customer);
        }
    }

    /// <summary>A manager sets a customer's credit limit (0 = no credit) and the days they have to pay (owner, 2026-12-07).</summary>
    public sealed record SetCreditTermsCommand(Guid CustomerId, decimal CreditLimit, int DaysToPay);

    public sealed class SetCreditTermsCommandHandler(
        ICustomerAccountRepository accounts, ICustomerAccountsUnitOfWork unitOfWork, IAuthorizationService authorization, ICustomerLookup customers,
        GetCustomerAccountQueryHandler reader, ICurrentUser? currentUser = null, IBusinessEventSink? businessEvents = null, TimeProvider? timeProvider = null)
    {
        public async Task<Result<CustomerAccountResult>> HandleAsync(SetCreditTermsCommand command, CancellationToken cancellationToken = default)
        {
            var allowed = await authorization.AuthorizeAsync(CustomerAccountsCapabilities.ManageAccounts, cancellationToken);
            if (allowed.IsFailure) return Result.Failure<CustomerAccountResult>(allowed.Error);

            var customer = await AccountCustomers.FindActiveAsync(customers, command.CustomerId, cancellationToken);
            if (customer.IsFailure) return Result.Failure<CustomerAccountResult>(customer.Error);

            var now = (timeProvider ?? TimeProvider.System).GetUtcNow().UtcDateTime;
            var account = await accounts.GetByCustomerAsync(command.CustomerId, cancellationToken);
            var isNew = account is null;
            if (account is null)
            {
                var opened = CustomerAccount.Open(command.CustomerId, now);
                if (opened.IsFailure) return Result.Failure<CustomerAccountResult>(opened.Error);
                account = opened.Value;
            }

            var (oldLimit, oldDays) = (account.CreditLimit, account.DaysToPay);
            var set = account.SetTerms(command.CreditLimit, command.DaysToPay, AccountActor.Resolve(currentUser, null), now);
            if (set.IsFailure) return Result.Failure<CustomerAccountResult>(set.Error);

            if (isNew) await accounts.AddAsync(account, cancellationToken);
            await unitOfWork.SaveChangesAsync(cancellationToken);

            await AccountAudit.RecordAsync(businessEvents, "accounts.terms-changed", command.CustomerId,
                $"{customer.Value.Code} {customer.Value.Name}: credit limit {CustomerAccount.Money(command.CreditLimit)}, {command.DaysToPay} days to pay"
                + (isNew ? " (account opened)." : $" (was {CustomerAccount.Money(oldLimit)}, {oldDays} days)."));
            return Result.Success(await reader.ExecuteAsync(new GetCustomerAccountQuery(command.CustomerId), cancellationToken));
        }
    }

    /// <summary>
    /// A manager enters what the customer already owed (positive) or had in their favour (negative) when the shop started keeping accounts -
    /// once per customer, audited, the first line of the statement (owner, 2026-12-07).
    /// </summary>
    public sealed record SetOpeningBalanceCommand(Guid CustomerId, decimal Amount, string? Note = null);

    public sealed class SetOpeningBalanceCommandHandler(
        ICustomerAccountRepository accounts, ICustomerAccountsUnitOfWork unitOfWork, IAuthorizationService authorization, ICustomerLookup customers,
        GetCustomerAccountQueryHandler reader, ICurrentUser? currentUser = null, IBusinessEventSink? businessEvents = null, TimeProvider? timeProvider = null)
    {
        public async Task<Result<CustomerAccountResult>> HandleAsync(SetOpeningBalanceCommand command, CancellationToken cancellationToken = default)
        {
            var allowed = await authorization.AuthorizeAsync(CustomerAccountsCapabilities.ManageAccounts, cancellationToken);
            if (allowed.IsFailure) return Result.Failure<CustomerAccountResult>(allowed.Error);

            var customer = await AccountCustomers.FindActiveAsync(customers, command.CustomerId, cancellationToken);
            if (customer.IsFailure) return Result.Failure<CustomerAccountResult>(customer.Error);
            if (decimal.Round(command.Amount, 2) != command.Amount)
                return Result.Failure<CustomerAccountResult>(Error.Validation("CustomerAccounts.Account.OpeningDecimals", "The opening balance has at most 2 decimals."));

            var now = (timeProvider ?? TimeProvider.System).GetUtcNow().UtcDateTime;
            var account = await accounts.GetByCustomerAsync(command.CustomerId, cancellationToken);
            var isNew = account is null;
            if (account is null)
            {
                var opened = CustomerAccount.Open(command.CustomerId, now);
                if (opened.IsFailure) return Result.Failure<CustomerAccountResult>(opened.Error);
                account = opened.Value;
            }

            var charges = isNew || command.Amount > 0m ? [] : await accounts.GetChargesAsync(account.Id, cancellationToken);
            var entry = account.SetOpening(command.Amount, command.Note, AccountActor.Resolve(currentUser, null), now, charges);
            if (entry.IsFailure) return Result.Failure<CustomerAccountResult>(entry.Error);

            if (isNew) await accounts.AddAsync(account, cancellationToken);
            await unitOfWork.SaveChangesAsync(cancellationToken);

            await AccountAudit.RecordAsync(businessEvents, "accounts.opening-entered", command.CustomerId,
                $"{customer.Value.Code} {customer.Value.Name}: opening balance {CustomerAccount.Money(command.Amount)}"
                + (command.Amount < 0m ? " in the customer's favour" : " owed") + $"; balance {CustomerAccount.Money(account.Balance)}.",
                $"entry={entry.Value.Id.Value}");
            return Result.Success(await reader.ExecuteAsync(new GetCustomerAccountQuery(command.CustomerId), cancellationToken));
        }
    }

    /// <summary>
    /// The changes another module makes to an account inside ITS operation (the till's checkout, a refund, a payment received), for a user it
    /// already authorized - reached only through this module's contracts (CustomerAccountLedger). A customer without an account gets one
    /// (no credit), so money can be kept in their favour before any limit is set. Every change is once per reference.
    /// </summary>
    public sealed class CustomerAccountLedgerOperations(
        ICustomerAccountRepository accounts, ICustomerAccountsUnitOfWork unitOfWork, ICurrentUser? currentUser = null, TimeProvider? timeProvider = null)
    {
        internal async Task<Result<(AccountEntry? Entry, decimal BalanceAfter)>> ChargeSaleAsync(ChargeSaleToAccountRequest request, CancellationToken cancellationToken = default)
        {
            var account = await GetOrOpenAsync(request.CustomerId, cancellationToken);
            if (account.IsFailure) return Result.Failure<(AccountEntry?, decimal)>(account.Error);
            if (await Duplicate(account.Value.Account, AccountEntryKind.Sale, "sale", request.SaleId, cancellationToken) is { } duplicate)
                return Result.Failure<(AccountEntry?, decimal)>(duplicate);

            var entry = account.Value.Account.ChargeSale(request.Amount, request.SaleId, request.AllowOverLimit, Actor(request.RecordedBy), Now());
            return await SaveAsync(account.Value, entry, cancellationToken);
        }

        internal async Task<Result<(AccountEntry? Entry, decimal BalanceAfter)>> ReceivePaymentAsync(AccountMoneyRequest request, CancellationToken cancellationToken = default)
        {
            var account = await GetOrOpenAsync(request.CustomerId, cancellationToken);
            if (account.IsFailure) return Result.Failure<(AccountEntry?, decimal)>(account.Error);
            if (await Duplicate(account.Value.Account, AccountEntryKind.Payment, request.ReferenceType, request.ReferenceId, cancellationToken) is { } duplicate)
                return Result.Failure<(AccountEntry?, decimal)>(duplicate);

            var charges = await ChargesIfOwingAsync(account.Value, cancellationToken);
            var entry = account.Value.Account.ReceivePayment(request.Amount, request.ReferenceType, request.ReferenceId, request.Note, Actor(request.RecordedBy), Now(), charges);
            return await SaveAsync(account.Value, entry, cancellationToken);
        }

        internal async Task<Result<(AccountEntry? Entry, decimal BalanceAfter)>> RecordReturnAsync(AccountReturnRequest request, CancellationToken cancellationToken = default)
        {
            if (request.RefundAmount <= 0m)
                return Result.Failure<(AccountEntry?, decimal)>(Error.Validation("CustomerAccounts.Entry.AmountInvalid", "The amount must be greater than zero."));

            if (request.KeepInFavour)
            {
                // MISS-12b: the customer keeps the whole refund on the account (an account is opened for it if they have none)
                var opened = await GetOrOpenAsync(request.CustomerId, cancellationToken);
                if (opened.IsFailure) return Result.Failure<(AccountEntry?, decimal)>(opened.Error);
                if (!opened.Value.IsNew && await Duplicate(opened.Value.Account, AccountEntryKind.Return, "return", request.ReturnId, cancellationToken) is { } again)
                    return Result.Failure<(AccountEntry?, decimal)>(again);

                var kept = opened.Value.Account.Return(request.RefundAmount, request.SaleId, request.ReturnId, Actor(request.RecordedBy), Now(),
                    await ChargesIfOwingAsync(opened.Value, cancellationToken), keepInFavour: true);
                return await SaveAsync(opened.Value, kept, cancellationToken);
            }

            var account = await accounts.GetByCustomerAsync(request.CustomerId, cancellationToken);
            if (account is null) return Result.Success<(AccountEntry?, decimal)>((null, 0m));   // nothing was ever put on an account
            if (await Duplicate(account, AccountEntryKind.Return, "return", request.ReturnId, cancellationToken) is { } duplicate)
                return Result.Failure<(AccountEntry?, decimal)>(duplicate);

            var (charged, returned) = await accounts.GetSaleOnAccountAsync(account.Id, request.SaleId, cancellationToken);
            var part = account.AccountPartOfReturn(request.RefundAmount, charged, returned);
            if (part <= 0m) return Result.Success<(AccountEntry?, decimal)>((null, account.Balance));

            var charges = await accounts.GetChargesAsync(account.Id, cancellationToken);
            var entry = account.Return(part, request.SaleId, request.ReturnId, Actor(request.RecordedBy), Now(), charges);
            return await SaveAsync((account, false), entry, cancellationToken);
        }

        internal async Task<Result<(AccountEntry? Entry, decimal BalanceAfter)>> PayOutAsync(AccountMoneyRequest request, CancellationToken cancellationToken = default)
        {
            var account = await accounts.GetByCustomerAsync(request.CustomerId, cancellationToken);
            if (account is null)
                return Result.Failure<(AccountEntry?, decimal)>(Error.Conflict("CustomerAccounts.PayOut.MoreThanInFavour", "The customer has no money in their favour."));
            if (await Duplicate(account, AccountEntryKind.PaidOut, request.ReferenceType, request.ReferenceId, cancellationToken) is { } duplicate)
                return Result.Failure<(AccountEntry?, decimal)>(duplicate);

            var entry = account.PayOut(request.Amount, request.ReferenceType, request.ReferenceId, request.Note, Actor(request.RecordedBy), Now());
            return await SaveAsync((account, false), entry, cancellationToken);
        }

        private async Task<Result<(CustomerAccount Account, bool IsNew)>> GetOrOpenAsync(Guid customerId, CancellationToken cancellationToken)
        {
            var account = await accounts.GetByCustomerAsync(customerId, cancellationToken);
            if (account is not null) return Result.Success((account, false));

            var opened = CustomerAccount.Open(customerId, Now());
            return opened.IsFailure ? Result.Failure<(CustomerAccount, bool)>(opened.Error) : Result.Success((opened.Value, true));
        }

        private async Task<IReadOnlyCollection<AccountEntry>> ChargesIfOwingAsync((CustomerAccount Account, bool IsNew) account, CancellationToken cancellationToken)
            => account.IsNew || account.Account.Balance <= 0m ? [] : await accounts.GetChargesAsync(account.Account.Id, cancellationToken);

        private async Task<Error?> Duplicate(CustomerAccount account, AccountEntryKind kind, string? referenceType, Guid referenceId, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(referenceType) || referenceId == Guid.Empty) return null;   // the entry itself refuses a missing reference
            var type = referenceType.Trim().ToLowerInvariant();
            return await accounts.HasEntryAsync(account.Id, kind, type, referenceId, cancellationToken)
                ? Error.Conflict("CustomerAccounts.Entry.DuplicateReference", $"A {kind} entry for {type} '{referenceId}' is already on this account.")
                : null;
        }

        private async Task<Result<(AccountEntry? Entry, decimal BalanceAfter)>> SaveAsync((CustomerAccount Account, bool IsNew) account, Result<AccountEntry> entry, CancellationToken cancellationToken)
        {
            if (entry.IsFailure) return Result.Failure<(AccountEntry?, decimal)>(entry.Error);
            if (account.IsNew) await accounts.AddAsync(account.Account, cancellationToken);
            await unitOfWork.SaveChangesAsync(cancellationToken);
            return Result.Success<(AccountEntry?, decimal)>((entry.Value, account.Account.Balance));
        }

        private string? Actor(string? supplied) => AccountActor.Resolve(currentUser, supplied);

        private DateTime Now() => (timeProvider ?? TimeProvider.System).GetUtcNow().UtcDateTime;
    }
}
