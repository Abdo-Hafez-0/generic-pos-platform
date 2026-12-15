using Accounting.Domain.Entities;
using Accounting.Domain.ValueObjects;
using Platform.Application.Abstractions.Authorization;

namespace Accounting.Application.Abstractions
{
    /// <summary>Saves changes to the Accounting module's own persistence (AccountingDbContext).</summary>
    public interface IAccountingUnitOfWork
    {
        Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
    }
}

namespace Accounting.Application.Repositories
{
    public interface IExpenseRepository
    {
        /// <summary>Every category, hidden ones included, in their order.</summary>
        Task<IReadOnlyList<ExpenseCategory>> ListCategoriesAsync(CancellationToken cancellationToken = default);

        Task<ExpenseCategory?> GetCategoryAsync(ExpenseCategoryId id, CancellationToken cancellationToken = default);

        Task AddCategoryAsync(ExpenseCategory category, CancellationToken cancellationToken = default);

        Task<Expense?> GetAsync(ExpenseId id, CancellationToken cancellationToken = default);

        Task AddAsync(Expense expense, CancellationToken cancellationToken = default);

        /// <summary>The expenses for the days from <paramref name="from"/> to <paramref name="to"/> (both included), newest day first.</summary>
        Task<IReadOnlyList<Expense>> ListAsync(DateOnly from, DateOnly to, ExpenseCategoryId? categoryId, bool includeCancelled, CancellationToken cancellationToken = default);
    }
}

namespace Accounting.Application.Security
{
    /// <summary>The capabilities the Accounting module's operations check (declared to the platform catalog by <see cref="AccountingCapabilityProvider"/>).</summary>
    public static class AccountingCapabilities
    {
        public const string Module = "accounting";

        /// <summary>See the expenses. Reading the shop's own records never depends on the licence (like the customer accounts).</summary>
        public const string ViewExpenses = "accounting.expense.view";

        /// <summary>Record, correct and cancel expenses and change their categories (owner, 2026-12-12: "Manage expenses").</summary>
        public const string ManageExpenses = "accounting.expense.manage";

        public static IReadOnlyList<CapabilityDescriptor> All { get; } =
        [
            new(ViewExpenses, Module, "View expenses",
                "See the shop's expenses (rent, salaries, bills...) and their totals. Available in every license state: the shop's records stay readable.",
                LicenseRequirement.None, IsSensitive: true),
            new(ManageExpenses, Module, "Manage expenses",
                "Record expenses - cash ones come out of this computer's drawer - correct or cancel them, and change the list of expense categories.",
                LicenseRequirement.Module, IsSensitive: true)
        ];
    }

    public sealed class AccountingCapabilityProvider : ICapabilityProvider
    {
        public IReadOnlyCollection<CapabilityDescriptor> GetCapabilities() => [.. AccountingCapabilities.All, .. SupplierAccountCapabilities.All];   // MISS-13c
    }
}

namespace Accounting.Application.Models
{
    using Accounting.Contracts.Models;

    public sealed record ExpenseCategoryResult(Guid CategoryId, string Name, bool IsActive, int SortOrder);

    /// <summary>One expense as the Expenses screen lists it.</summary>
    public sealed record ExpenseResult(
        Guid ExpenseId, string Number, DateOnly SpentOn, Guid CategoryId, string CategoryName, decimal Amount, AccountingPaymentMethodContract Method,
        string? Note, DateTime RecordedAt, string? RecordedBy, bool IsCancelled, DateTime? CancelledAt, string? CancelledBy, string? CancelReason);

    /// <summary>The expenses of a period and what they come to (cancelled expenses, when listed, are not counted).</summary>
    public sealed record ExpenseListResult(IReadOnlyList<ExpenseResult> Expenses, decimal Total, int Counted);

    /// <summary>A recorded (or cancelled) expense; the drawer the cash moved in, and what the drawer could not do after it.</summary>
    public sealed record ExpenseOutcome(ExpenseResult Expense, string? DrawerCode, string? DeviceNotice);
}

namespace Accounting.Application.Queries
{
    using Accounting.Application.Models;
    using Accounting.Application.Repositories;
    using Accounting.Application.Security;
    using Accounting.Contracts.Models;
    using Platform.Core.Results;

    internal static class ExpenseMapping
    {
        public static ExpenseCategoryResult ToResult(this ExpenseCategory c) => new(c.Id.Value, c.Name, c.IsActive, c.SortOrder);

        public static ExpenseResult ToResult(this Expense e, IReadOnlyDictionary<ExpenseCategoryId, ExpenseCategory> categories) => new(
            e.Id.Value, e.Number, e.SpentOn, e.CategoryId.Value, categories.TryGetValue(e.CategoryId, out var c) ? c.Name : "?", e.Amount,
            (AccountingPaymentMethodContract)(int)e.Method, e.Note, e.RecordedAt, e.RecordedBy, e.IsCancelled, e.CancelledAt, e.CancelledBy, e.CancelReason);
    }

    /// <summary>The expense categories in their order; hidden ones only with <see cref="IncludeHidden"/> (the categories editor).</summary>
    public sealed record ListExpenseCategoriesQuery(bool IncludeHidden = false);

    public sealed class ListExpenseCategoriesQueryHandler(IExpenseRepository expenses, IAuthorizationService authorization)
    {
        public async Task<Result<IReadOnlyList<ExpenseCategoryResult>>> HandleAsync(ListExpenseCategoriesQuery query, CancellationToken cancellationToken = default)
        {
            var allowed = await authorization.AuthorizeAsync(AccountingCapabilities.ViewExpenses, cancellationToken);
            if (allowed.IsFailure) return Result.Failure<IReadOnlyList<ExpenseCategoryResult>>(allowed.Error);

            var all = await expenses.ListCategoriesAsync(cancellationToken);
            return Result.Success<IReadOnlyList<ExpenseCategoryResult>>(all.Where(c => query.IncludeHidden || c.IsActive).Select(c => c.ToResult()).ToList());
        }
    }

    /// <summary>The expenses for the days from <see cref="From"/> to <see cref="To"/> (both included), of one category or all.</summary>
    public sealed record ListExpensesQuery(DateOnly From, DateOnly To, Guid? CategoryId = null, bool IncludeCancelled = false);

    public sealed class ListExpensesQueryHandler(IExpenseRepository expenses, IAuthorizationService authorization)
    {
        /// <summary>The longest period listed at once (a year and a day: a whole year from any day).</summary>
        public const int MaxDays = 367;

        public async Task<Result<ExpenseListResult>> HandleAsync(ListExpensesQuery query, CancellationToken cancellationToken = default)
        {
            var allowed = await authorization.AuthorizeAsync(AccountingCapabilities.ViewExpenses, cancellationToken);
            if (allowed.IsFailure) return Result.Failure<ExpenseListResult>(allowed.Error);
            if (query.To < query.From)
                return Result.Failure<ExpenseListResult>(Error.Validation("Accounting.Expenses.PeriodInvalid", "The last day must not be before the first."));
            if (query.To.DayNumber - query.From.DayNumber >= MaxDays)
                return Result.Failure<ExpenseListResult>(Error.Validation("Accounting.Expenses.PeriodTooLong", "Choose a period of at most a year."));

            var categories = (await expenses.ListCategoriesAsync(cancellationToken)).ToDictionary(c => c.Id);
            var list = await expenses.ListAsync(query.From, query.To, query.CategoryId is { } id ? new ExpenseCategoryId(id) : null, query.IncludeCancelled, cancellationToken);
            var rows = list.Select(e => e.ToResult(categories)).ToList();
            var counted = rows.Where(r => !r.IsCancelled).ToList();
            return Result.Success(new ExpenseListResult(rows, counted.Sum(r => r.Amount), counted.Count));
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
    using Accounting.Application.Resources;
    using Accounting.Application.Security;
    using Accounting.Contracts.Interfaces;
    using Accounting.Contracts.Models;
    using Accounting.Domain.Enums;
    using Platform.Application.Abstractions.Auditing;
    using Platform.Application.Abstractions.Data;
    using Platform.Core.Results;

    internal static class ExpenseSupport
    {
        public const string CashReference = "expense";
        public const string CashBackReference = "expense-cancel";

        /// <summary>Who did it: the signed-in user.</summary>
        public static string? Actor(ICurrentUser? currentUser) => currentUser is { IsAuthenticated: true } me ? me.UserName : null;

        public static DateTime Now(TimeProvider? clock) => (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime;

        /// <summary>The shop's calendar day now.</summary>
        public static DateOnly Today(TimeProvider? clock) => DateOnly.FromDateTime((clock ?? TimeProvider.System).GetLocalNow().DateTime);

        public static string Money(decimal value) => value.ToString("0.00", CultureInfo.InvariantCulture);

        public static Task AuditAsync(IBusinessEventSink? sink, string action, Guid expenseId, string summary, string? details = null)
            => sink.TryRecordAsync(BusinessEvent.Create(AccountingCapabilities.Module, action, "expense", expenseId.ToString(), summary, details));

        /// <summary>The reason the drawer's movement shows: "Expense E-1A2B3C4D: Rent - the note" (at most 200 characters).</summary>
        public static string CashReason(string prefix, Expense expense, string categoryName)
        {
            var text = $"{prefix} {expense.Number}: {categoryName}" + (expense.Note is { } note ? " - " + note : string.Empty);
            return text.Length > 200 ? text[..200] : text;
        }

        public static async Task<Result<IReadOnlyDictionary<ExpenseCategoryId, ExpenseCategory>>> CategoriesAsync(IExpenseRepository expenses, CancellationToken cancellationToken)
            => Result.Success<IReadOnlyDictionary<ExpenseCategoryId, ExpenseCategory>>((await expenses.ListCategoriesAsync(cancellationToken)).ToDictionary(c => c.Id));

        public static bool NameTaken(IEnumerable<ExpenseCategory> categories, string name, ExpenseCategoryId? except)
            => categories.Any(c => c.Id != except && string.Equals(c.Name, name.Trim(), StringComparison.CurrentCultureIgnoreCase));
    }

    /// <summary>
    /// The shop's starting list of categories (owner, 2026-12-12: "a starting list the shop can change"), in the language the app shows -
    /// added once, when the shop has no category at all. Returns how many were added (0 when there were already some).
    /// </summary>
    public sealed record AddStartingCategoriesCommand;

    public sealed class AddStartingCategoriesCommandHandler(IExpenseRepository expenses, IAccountingUnitOfWork unitOfWork, IAuthorizationService authorization,
        TimeProvider? timeProvider = null)
    {
        public async Task<Result<int>> HandleAsync(AddStartingCategoriesCommand command, CancellationToken cancellationToken = default)
        {
            var allowed = await authorization.AuthorizeAsync(AccountingCapabilities.ManageExpenses, cancellationToken);
            if (allowed.IsFailure) return Result.Failure<int>(allowed.Error);
            if ((await expenses.ListCategoriesAsync(cancellationToken)).Count > 0) return Result.Success(0);

            var now = ExpenseSupport.Now(timeProvider);
            var names = ExpenseText.StartingCategories.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var order = 0;
            foreach (var name in names)
            {
                var category = ExpenseCategory.Create(name, ++order, now);
                if (category.IsSuccess) await expenses.AddCategoryAsync(category.Value, cancellationToken);
            }

            await unitOfWork.SaveChangesAsync(cancellationToken);
            return Result.Success(order);
        }
    }

    /// <summary>A new category at the end of the list.</summary>
    public sealed record AddExpenseCategoryCommand(string Name);

    /// <summary>A category renamed, hidden or shown again.</summary>
    public sealed record ChangeExpenseCategoryCommand(Guid CategoryId, string Name, bool IsActive);

    public sealed class ExpenseCategoryCommandsHandler(IExpenseRepository expenses, IAccountingUnitOfWork unitOfWork, IAuthorizationService authorization,
        IBusinessEventSink? businessEvents = null, TimeProvider? timeProvider = null)
    {
        public async Task<Result<ExpenseCategoryResult>> HandleAsync(AddExpenseCategoryCommand command, CancellationToken cancellationToken = default)
        {
            var allowed = await authorization.AuthorizeAsync(AccountingCapabilities.ManageExpenses, cancellationToken);
            if (allowed.IsFailure) return Result.Failure<ExpenseCategoryResult>(allowed.Error);

            var all = await expenses.ListCategoriesAsync(cancellationToken);
            if (ExpenseSupport.NameTaken(all, command.Name ?? string.Empty, null))
                return Result.Failure<ExpenseCategoryResult>(Taken(command.Name!));
            var category = ExpenseCategory.Create(command.Name, all.Count == 0 ? 1 : all.Max(c => c.SortOrder) + 1, ExpenseSupport.Now(timeProvider));
            if (category.IsFailure) return Result.Failure<ExpenseCategoryResult>(category.Error);

            await expenses.AddCategoryAsync(category.Value, cancellationToken);
            await unitOfWork.SaveChangesAsync(cancellationToken);
            await businessEvents.TryRecordAsync(BusinessEvent.Create(AccountingCapabilities.Module, "accounting.category-added", "expense-category",
                category.Value.Id.ToString(), $"Expense category '{category.Value.Name}' added."));
            return Result.Success(category.Value.ToResult());
        }

        public async Task<Result<ExpenseCategoryResult>> HandleAsync(ChangeExpenseCategoryCommand command, CancellationToken cancellationToken = default)
        {
            var allowed = await authorization.AuthorizeAsync(AccountingCapabilities.ManageExpenses, cancellationToken);
            if (allowed.IsFailure) return Result.Failure<ExpenseCategoryResult>(allowed.Error);

            var all = await expenses.ListCategoriesAsync(cancellationToken);
            var id = new ExpenseCategoryId(command.CategoryId);
            var category = await expenses.GetCategoryAsync(id, cancellationToken);
            if (category is null)
                return Result.Failure<ExpenseCategoryResult>(Error.NotFound("Accounting.Category.NotFound", "The category was not found."));
            if (ExpenseSupport.NameTaken(all, command.Name ?? string.Empty, id))
                return Result.Failure<ExpenseCategoryResult>(Taken(command.Name!));

            var (oldName, wasActive) = (category.Name, category.IsActive);
            var now = ExpenseSupport.Now(timeProvider);
            var renamed = category.Rename(command.Name, now);
            if (renamed.IsFailure) return Result.Failure<ExpenseCategoryResult>(renamed.Error);
            category.SetActive(command.IsActive, now);
            await unitOfWork.SaveChangesAsync(cancellationToken);

            var changes = new List<string>();
            if (oldName != category.Name) changes.Add($"renamed from '{oldName}'");
            if (wasActive != category.IsActive) changes.Add(category.IsActive ? "shown again" : "hidden");
            if (changes.Count > 0)
                await businessEvents.TryRecordAsync(BusinessEvent.Create(AccountingCapabilities.Module, "accounting.category-changed", "expense-category",
                    category.Id.ToString(), $"Expense category '{category.Name}' {string.Join(", ", changes)}."));
            return Result.Success(category.ToResult());
        }

        private static Error Taken(string name) => Error.Conflict("Accounting.Category.NameTaken", $"There is already a category named '{name.Trim()}'.");
    }

    /// <summary>
    /// An expense recorded (owner, 2026-12-12): the day it is for, its category, the amount, how it was paid and a note. Paid in cash, the money
    /// comes out of this computer's open drawer shift (a Pay out with the expense as its reason).
    /// </summary>
    public sealed record RecordExpenseCommand(DateOnly SpentOn, Guid CategoryId, decimal Amount, AccountingPaymentMethodContract Method, string? Note = null);

    /// <summary>The day, the category or the note of an expense corrected (the amount and how it was paid never change).</summary>
    public sealed record CorrectExpenseCommand(Guid ExpenseId, DateOnly SpentOn, Guid CategoryId, string? Note = null);

    /// <summary>An expense cancelled, with the reason; cash taken for it goes back into this computer's open drawer shift.</summary>
    public sealed record CancelExpenseCommand(Guid ExpenseId, string Reason);

    /// <summary>
    /// Recording, correcting and cancelling expenses ("Manage expenses"). With cash, the expense and the drawer's movement are ONE transaction
    /// (IAtomicOperation): no open shift, or too little in it, and nothing is saved. The audit entry and opening the drawer come after the commit.
    /// </summary>
    public sealed class ExpenseCommandsHandler(
        IExpenseRepository expenses,
        IAccountingUnitOfWork unitOfWork,
        IAuthorizationService authorization,
        IAccountingCashDesk? cashDesk = null,
        IAtomicOperation? atomicOperation = null,
        ICurrentUser? currentUser = null,
        IBusinessEventSink? businessEvents = null,
        TimeProvider? timeProvider = null)
    {
        public async Task<Result<ExpenseOutcome>> HandleAsync(RecordExpenseCommand command, CancellationToken cancellationToken = default)
        {
            var allowed = await authorization.AuthorizeAsync(AccountingCapabilities.ManageExpenses, cancellationToken);
            if (allowed.IsFailure) return Result.Failure<ExpenseOutcome>(allowed.Error);

            var category = await expenses.GetCategoryAsync(new ExpenseCategoryId(command.CategoryId), cancellationToken);
            if (category is null)
                return Result.Failure<ExpenseOutcome>(Error.NotFound("Accounting.Category.NotFound", "Choose the expense's category."));
            var cash = command.Method == AccountingPaymentMethodContract.Cash;
            if (cash && (cashDesk is null || !await cashDesk.CanUseCashAsync(cancellationToken)))
                return Result.Failure<ExpenseOutcome>(Error.Conflict("Accounting.Expense.CashUnavailable",
                    "Cash can only be taken from a cash drawer kept on this computer. Choose bank transfer or other."));

            var now = ExpenseSupport.Now(timeProvider);
            var recorded = Expense.Record(command.SpentOn, ExpenseSupport.Today(timeProvider), category, command.Amount, (AccountingPaymentMethod)(int)command.Method,
                command.Note, ExpenseSupport.Actor(currentUser), now);
            if (recorded.IsFailure) return Result.Failure<ExpenseOutcome>(recorded.Error);
            var expense = recorded.Value;

            Func<Task<Result<string?>>> work = async () =>
            {
                string? drawer = null;
                if (cash)
                {
                    // the cash first: it refuses when no shift is open or the drawer holds less
                    var taken = await cashDesk!.TakeCashAsync(new AccountingCashRequest(ExpenseSupport.CashReference, expense.Id.Value, expense.Amount,
                        ExpenseSupport.CashReason("Expense", expense, category.Name)), cancellationToken);
                    if (!taken.IsSuccess)
                        return Result.Failure<string?>(Error.Conflict(taken.ErrorCode ?? "Accounting.Expense.CashFailed", $"{taken.ErrorMessage} Nothing was saved."));
                    drawer = taken.DrawerCode;
                }

                await expenses.AddAsync(expense, cancellationToken);
                await unitOfWork.SaveChangesAsync(cancellationToken);
                return Result.Success(drawer);
            };
            var committed = atomicOperation is null ? await work() : await atomicOperation.ExecuteAsync(work, cancellationToken);
            if (committed.IsFailure) return Result.Failure<ExpenseOutcome>(committed.Error);

            await ExpenseSupport.AuditAsync(businessEvents, "accounting.expense-recorded", expense.Id.Value,
                $"Expense {expense.Number}: {category.Name} {ExpenseSupport.Money(expense.Amount)} for {expense.SpentOn:yyyy-MM-dd}, paid by {Method(expense.Method)}"
                + (committed.Value is { } drawerCode ? $" from drawer {drawerCode}" : string.Empty) + ".",
                expense.Note is null ? null : $"note={expense.Note}");
            var notice = cash ? await cashDesk!.OpenDrawerAsync(CancellationToken.None) : null;
            return Result.Success(new ExpenseOutcome(expense.ToResult(new Dictionary<ExpenseCategoryId, ExpenseCategory> { [category.Id] = category }), committed.Value, notice));
        }

        public async Task<Result<ExpenseOutcome>> HandleAsync(CorrectExpenseCommand command, CancellationToken cancellationToken = default)
        {
            var allowed = await authorization.AuthorizeAsync(AccountingCapabilities.ManageExpenses, cancellationToken);
            if (allowed.IsFailure) return Result.Failure<ExpenseOutcome>(allowed.Error);

            var expense = await expenses.GetAsync(new ExpenseId(command.ExpenseId), cancellationToken);
            if (expense is null) return Result.Failure<ExpenseOutcome>(NotFound());
            var categories = (await ExpenseSupport.CategoriesAsync(expenses, cancellationToken)).Value;
            if (!categories.TryGetValue(new ExpenseCategoryId(command.CategoryId), out var category))
                return Result.Failure<ExpenseOutcome>(Error.NotFound("Accounting.Category.NotFound", "Choose the expense's category."));

            var before = $"{(categories.TryGetValue(expense.CategoryId, out var old) ? old.Name : "?")} for {expense.SpentOn:yyyy-MM-dd}, note '{expense.Note}'";
            var corrected = expense.Correct(command.SpentOn, ExpenseSupport.Today(timeProvider), category, command.Note, ExpenseSupport.Now(timeProvider));
            if (corrected.IsFailure) return Result.Failure<ExpenseOutcome>(corrected.Error);
            await unitOfWork.SaveChangesAsync(cancellationToken);

            await ExpenseSupport.AuditAsync(businessEvents, "accounting.expense-corrected", expense.Id.Value,
                $"Expense {expense.Number} corrected: {category.Name} for {expense.SpentOn:yyyy-MM-dd}, note '{expense.Note}' (was {before}).");
            return Result.Success(new ExpenseOutcome(expense.ToResult(categories), null, null));
        }

        public async Task<Result<ExpenseOutcome>> HandleAsync(CancelExpenseCommand command, CancellationToken cancellationToken = default)
        {
            var allowed = await authorization.AuthorizeAsync(AccountingCapabilities.ManageExpenses, cancellationToken);
            if (allowed.IsFailure) return Result.Failure<ExpenseOutcome>(allowed.Error);

            var expense = await expenses.GetAsync(new ExpenseId(command.ExpenseId), cancellationToken);
            if (expense is null) return Result.Failure<ExpenseOutcome>(NotFound());
            var categories = (await ExpenseSupport.CategoriesAsync(expenses, cancellationToken)).Value;
            var categoryName = categories.TryGetValue(expense.CategoryId, out var c) ? c.Name : "?";

            var cash = expense.Method == AccountingPaymentMethod.Cash && !expense.IsCancelled;
            if (cash && (cashDesk is null || !await cashDesk.CanUseCashAsync(cancellationToken)))
                return Result.Failure<ExpenseOutcome>(Error.Conflict("Accounting.Expense.CashUnavailable",
                    "This expense was paid in cash: it can only be cancelled where a cash drawer is kept, so the cash goes back into it."));
            var cancelled = expense.Cancel(command.Reason, ExpenseSupport.Actor(currentUser), ExpenseSupport.Now(timeProvider));
            if (cancelled.IsFailure) return Result.Failure<ExpenseOutcome>(cancelled.Error);

            Func<Task<Result<string?>>> work = async () =>
            {
                string? drawer = null;
                if (cash)
                {
                    var back = await cashDesk!.ReturnCashAsync(new AccountingCashRequest(ExpenseSupport.CashBackReference, expense.Id.Value, expense.Amount,
                        ExpenseSupport.CashReason("Expense cancelled", expense, categoryName)), cancellationToken);
                    if (!back.IsSuccess)
                        return Result.Failure<string?>(Error.Conflict(back.ErrorCode ?? "Accounting.Expense.CashFailed", $"{back.ErrorMessage} The expense was not cancelled."));
                    drawer = back.DrawerCode;
                }

                await unitOfWork.SaveChangesAsync(cancellationToken);
                return Result.Success(drawer);
            };
            var committed = atomicOperation is null ? await work() : await atomicOperation.ExecuteAsync(work, cancellationToken);
            if (committed.IsFailure) return Result.Failure<ExpenseOutcome>(committed.Error);

            await ExpenseSupport.AuditAsync(businessEvents, "accounting.expense-cancelled", expense.Id.Value,
                $"Expense {expense.Number} cancelled: {categoryName} {ExpenseSupport.Money(expense.Amount)}"
                + (committed.Value is { } drawerCode ? $"; the cash went back into drawer {drawerCode}" : string.Empty) + ".",
                $"reason={expense.CancelReason}");
            return Result.Success(new ExpenseOutcome(expense.ToResult(categories), committed.Value, null));
        }

        private static Error NotFound() => Error.NotFound("Accounting.Expense.NotFound", "The expense was not found.");

        private static string Method(AccountingPaymentMethod method) => method switch
        {
            AccountingPaymentMethod.Cash => "cash",
            AccountingPaymentMethod.BankTransfer => "bank transfer",
            _ => "other",
        };
    }
}
