using System.Globalization;
using Accounting.Application.Commands;
using Accounting.Application.Models;
using Accounting.Application.Queries;
using Accounting.Application.Security;
using Accounting.Contracts.Interfaces;
using Accounting.Contracts.Models;
using Accounting.Infrastructure.DependencyInjection;
using Accounting.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Platform.Application.Abstractions.Auditing;
using Platform.Application.Abstractions.Authorization;
using Platform.Application.Abstractions.Data;
using Platform.Core.Results;
using Tests.Common;
using Tests.Common.Security;

namespace Accounting.Tests.Application;

/// <summary>The till's cash desk as a stub: it records what was asked and can refuse (no open shift, too little cash).</summary>
internal sealed class FakeCashDesk : IAccountingCashDesk
{
    public bool Available { get; set; } = true;
    public string? RefuseWith { get; set; }
    public List<(string Kind, AccountingCashRequest Request)> Moves { get; } = [];
    public int DrawerOpened { get; private set; }

    public Task<bool> CanUseCashAsync(CancellationToken cancellationToken = default) => Task.FromResult(Available);

    public Task<AccountingCashResult> TakeCashAsync(AccountingCashRequest request, CancellationToken cancellationToken = default) => Move("out", request);

    public Task<AccountingCashResult> ReturnCashAsync(AccountingCashRequest request, CancellationToken cancellationToken = default) => Move("in", request);

    public Task<string?> OpenDrawerAsync(CancellationToken cancellationToken = default)
    {
        DrawerOpened++;
        return Task.FromResult<string?>(null);
    }

    private Task<AccountingCashResult> Move(string kind, AccountingCashRequest request)
    {
        if (RefuseWith is { } why) return Task.FromResult(AccountingCashResult.Failure("POS.AccountingCash.DrawerNotOpen", why));
        Moves.Add((kind, request));
        return Task.FromResult(AccountingCashResult.Success("MAIN"));
    }
}

/// <summary>Runs the work as it is (an in-memory database has no shared transaction) and counts the operations.</summary>
internal sealed class CountingAtomic : IAtomicOperation
{
    public int Operations { get; private set; }
    public bool IsActive { get; private set; }

    public async Task<Result<T>> ExecuteAsync<T>(Func<Task<Result<T>>> work, CancellationToken cancellationToken = default)
    {
        Operations++;
        IsActive = true;
        try { return await work(); }
        finally { IsActive = false; }
    }
}

internal sealed class RecordingEvents : IBusinessEventSink
{
    public List<BusinessEvent> Events { get; } = [];

    public Task RecordAsync(BusinessEvent businessEvent, CancellationToken cancellationToken = default)
    {
        Events.Add(businessEvent);
        return Task.CompletedTask;
    }
}

internal sealed class Ann : ICurrentUser
{
    public bool IsAuthenticated => true;
    public Guid UserId { get; } = Guid.NewGuid();
    public string UserName => "ann";
    public string DisplayName => "Ann";
}

internal sealed class ExpensesFixture(TestModuleDatabase<AccountingDbContext> db, FakeCashDesk desk, CountingAtomic atomic, RecordingEvents events) : IAsyncDisposable
{
    /// <summary>The shop's clock: 10 December 2026, midday UTC (the same calendar day in every time zone the tests run in).</summary>
    public static readonly DateOnly Today = DateOnly.FromDateTime(new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero).ToLocalTime().DateTime);

    public FakeCashDesk Desk { get; } = desk;
    public CountingAtomic Atomic { get; } = atomic;
    public RecordingEvents Events { get; } = events;

    public static async Task<ExpensesFixture> StartAsync(IAuthorizationService? authorization = null, bool withDesk = true)
    {
        var desk = new FakeCashDesk();
        var atomic = new CountingAtomic();
        var events = new RecordingEvents();
        var db = await TestModuleDatabase<AccountingDbContext>.CreateAsync(s =>
        {
            s.AddAccountingCore();
            if (withDesk) s.AddSingleton<IAccountingCashDesk>(desk);
            s.AddSingleton<IAtomicOperation>(atomic);
            s.AddSingleton<IBusinessEventSink>(events);
            s.AddSingleton<ICurrentUser>(new Ann());
            s.AddSingleton<TimeProvider>(new TestClock(new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero)));
            if (authorization is not null) s.AddSingleton(authorization);
        });
        return new ExpensesFixture(db, desk, atomic, events);
    }

    public Task<T> InScope<T>(Func<IServiceProvider, Task<T>> action) => db.InScopeAsync(action);

    public Task<Result<int>> AddStarting()
        => InScope(sp => sp.GetRequiredService<AddStartingCategoriesCommandHandler>().HandleAsync(new AddStartingCategoriesCommand()));

    public Task<Result<ExpenseCategoryResult>> AddCategory(string name)
        => InScope(sp => sp.GetRequiredService<ExpenseCategoryCommandsHandler>().HandleAsync(new AddExpenseCategoryCommand(name)));

    public Task<Result<ExpenseCategoryResult>> ChangeCategory(Guid id, string name, bool active)
        => InScope(sp => sp.GetRequiredService<ExpenseCategoryCommandsHandler>().HandleAsync(new ChangeExpenseCategoryCommand(id, name, active)));

    public Task<Result<IReadOnlyList<ExpenseCategoryResult>>> Categories(bool includeHidden = false)
        => InScope(sp => sp.GetRequiredService<ListExpenseCategoriesQueryHandler>().HandleAsync(new ListExpenseCategoriesQuery(includeHidden)));

    public Task<Result<ExpenseOutcome>> Record(Guid category, decimal amount, AccountingPaymentMethodContract method = AccountingPaymentMethodContract.BankTransfer,
        string? note = null, DateOnly? day = null)
        => InScope(sp => sp.GetRequiredService<ExpenseCommandsHandler>().HandleAsync(new RecordExpenseCommand(day ?? Today, category, amount, method, note)));

    public Task<Result<ExpenseOutcome>> Correct(Guid expense, Guid category, string? note, DateOnly? day = null)
        => InScope(sp => sp.GetRequiredService<ExpenseCommandsHandler>().HandleAsync(new CorrectExpenseCommand(expense, day ?? Today, category, note)));

    public Task<Result<ExpenseOutcome>> Cancel(Guid expense, string reason = "Typed twice")
        => InScope(sp => sp.GetRequiredService<ExpenseCommandsHandler>().HandleAsync(new CancelExpenseCommand(expense, reason)));

    public Task<Result<ExpenseListResult>> List(DateOnly? from = null, DateOnly? to = null, Guid? category = null, bool includeCancelled = false)
        => InScope(sp => sp.GetRequiredService<ListExpensesQueryHandler>().HandleAsync(
            new ListExpensesQuery(from ?? Today.AddDays(-30), to ?? Today, category, includeCancelled)));

    public ValueTask DisposeAsync() => db.DisposeAsync();
}

public sealed class ExpenseApplicationTests
{
    private static async Task<(ExpensesFixture F, Guid Rent)> WithRentAsync(IAuthorizationService? authorization = null, bool withDesk = true)
    {
        var f = await ExpensesFixture.StartAsync(authorization, withDesk);
        var rent = await f.AddCategory("Rent");
        return (f, rent.Value.CategoryId);
    }

    [Fact]
    public async Task The_starting_categories_are_added_once_in_the_language_the_app_shows()
    {
        var culture = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = new CultureInfo("ar-EG");
            await using var f = await ExpensesFixture.StartAsync();

            var added = await f.AddStarting();
            var again = await f.AddStarting();

            Assert.Equal(11, added.Value);
            Assert.Equal(0, again.Value);
            var names = (await f.Categories()).Value.Select(c => c.Name).ToList();
            Assert.Equal(11, names.Count);
            Assert.Equal("إيجار", names[0]);
            Assert.Equal("أخرى", names[^1]);
        }
        finally
        {
            CultureInfo.CurrentUICulture = culture;
        }
    }

    [Fact]
    public async Task The_english_starting_list_begins_with_rent_and_ends_with_other()
    {
        var culture = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = new CultureInfo("en-US");
            await using var f = await ExpensesFixture.StartAsync();
            await f.AddStarting();

            var names = (await f.Categories()).Value.Select(c => c.Name).ToList();
            Assert.Equal(["Rent", "Salaries and wages", "Electricity"], names.Take(3));
            Assert.Equal("Other", names[^1]);
        }
        finally
        {
            CultureInfo.CurrentUICulture = culture;
        }
    }

    [Fact]
    public async Task No_starting_list_when_the_shop_already_has_a_category()
    {
        var (f, _) = await WithRentAsync();
        await using var _f = f;

        Assert.Equal(0, (await f.AddStarting()).Value);
        Assert.Single((await f.Categories()).Value);
    }

    [Fact]
    public async Task A_bank_transfer_expense_is_listed_counted_and_audited_without_touching_the_drawer()
    {
        var (f, rent) = await WithRentAsync();
        await using var _f = f;

        var recorded = await f.Record(rent, 1500m, note: "December");
        var list = await f.List();

        Assert.True(recorded.IsSuccess, recorded.IsFailure ? recorded.Error.Description : null);
        Assert.Null(recorded.Value.DrawerCode);
        Assert.Empty(f.Desk.Moves);
        Assert.Equal(0, f.Desk.DrawerOpened);
        var row = Assert.Single(list.Value.Expenses);
        Assert.Equal(("Rent", 1500m, AccountingPaymentMethodContract.BankTransfer, "December", "ann"), (row.CategoryName, row.Amount, row.Method, row.Note, row.RecordedBy));
        Assert.Equal((1500m, 1), (list.Value.Total, list.Value.Counted));
        Assert.Contains(f.Events.Events, e => e.Action == "accounting.expense-recorded" && e.EntityId == row.ExpenseId.ToString() && e.Summary!.Contains("1500.00"));
    }

    [Fact]
    public async Task A_cash_expense_comes_out_of_the_drawer_in_the_same_operation_and_opens_it()
    {
        var (f, rent) = await WithRentAsync();
        await using var _f = f;

        var recorded = await f.Record(rent, 200m, AccountingPaymentMethodContract.Cash, "Plumber");

        Assert.True(recorded.IsSuccess, recorded.IsFailure ? recorded.Error.Description : null);
        Assert.Equal("MAIN", recorded.Value.DrawerCode);
        var (kind, request) = Assert.Single(f.Desk.Moves);
        Assert.Equal(("out", "expense", recorded.Value.Expense.ExpenseId, 200m), (kind, request.ReferenceType, request.ReferenceId, request.Amount));
        Assert.Equal($"Expense {recorded.Value.Expense.Number}: Rent - Plumber", request.Reason);
        Assert.Equal(1, f.Atomic.Operations);
        Assert.Equal(1, f.Desk.DrawerOpened);
    }

    [Fact]
    public async Task When_the_drawer_refuses_the_cash_nothing_is_saved()
    {
        var (f, rent) = await WithRentAsync();
        await using var _f = f;
        f.Desk.RefuseWith = "The cash drawer 'MAIN' has no open shift.";

        var recorded = await f.Record(rent, 200m, AccountingPaymentMethodContract.Cash);

        Assert.True(recorded.IsFailure);
        Assert.Equal("The cash drawer 'MAIN' has no open shift. Nothing was saved.", recorded.Error.Description);
        Assert.Empty((await f.List()).Value.Expenses);
        Assert.DoesNotContain(f.Events.Events, e => e.Action == "accounting.expense-recorded");
    }

    [Fact]
    public async Task Cash_is_refused_where_no_drawer_is_kept()
    {
        var (f, rent) = await WithRentAsync(withDesk: false);
        await using var _f = f;

        var recorded = await f.Record(rent, 50m, AccountingPaymentMethodContract.Cash);

        Assert.Equal("Accounting.Expense.CashUnavailable", recorded.Error.Code);
        Assert.True((await f.Record(rent, 50m)).IsSuccess);   // a bank transfer still works
    }

    [Fact]
    public async Task An_expense_for_an_earlier_day_is_listed_on_that_day_and_one_for_tomorrow_is_refused()
    {
        var (f, rent) = await WithRentAsync();
        await using var _f = f;

        Assert.True((await f.Record(rent, 10m, day: ExpensesFixture.Today.AddDays(-40))).IsSuccess);
        Assert.Equal("Accounting.Expense.DayInFuture", (await f.Record(rent, 10m, day: ExpensesFixture.Today.AddDays(1))).Error.Code);

        Assert.Empty((await f.List()).Value.Expenses);   // the last 30 days
        Assert.Single((await f.List(ExpensesFixture.Today.AddDays(-45))).Value.Expenses);
    }

    [Fact]
    public async Task A_correction_changes_the_category_day_and_note_and_is_audited()
    {
        var (f, rent) = await WithRentAsync();
        await using var _f = f;
        var water = (await f.AddCategory("Water")).Value.CategoryId;
        var recorded = await f.Record(rent, 80m, note: "wrong");

        var corrected = await f.Correct(recorded.Value.Expense.ExpenseId, water, "Water bill", ExpensesFixture.Today.AddDays(-2));

        Assert.True(corrected.IsSuccess, corrected.IsFailure ? corrected.Error.Description : null);
        var row = Assert.Single((await f.List()).Value.Expenses);
        Assert.Equal(("Water", "Water bill", ExpensesFixture.Today.AddDays(-2), 80m), (row.CategoryName, row.Note, row.SpentOn, row.Amount));
        Assert.Contains(f.Events.Events, e => e.Action == "accounting.expense-corrected" && e.Summary!.Contains("was Rent"));
    }

    [Fact]
    public async Task A_cancelled_cash_expense_puts_the_cash_back_and_stops_counting()
    {
        var (f, rent) = await WithRentAsync();
        await using var _f = f;
        var kept = await f.Record(rent, 30m);
        var cash = await f.Record(rent, 70m, AccountingPaymentMethodContract.Cash);

        var cancelled = await f.Cancel(cash.Value.Expense.ExpenseId, "Entered by mistake");

        Assert.True(cancelled.IsSuccess, cancelled.IsFailure ? cancelled.Error.Description : null);
        Assert.Equal("MAIN", cancelled.Value.DrawerCode);
        Assert.Equal(("in", "expense-cancel", 70m), (f.Desk.Moves[^1].Kind, f.Desk.Moves[^1].Request.ReferenceType, f.Desk.Moves[^1].Request.Amount));

        var counting = (await f.List()).Value;
        Assert.Equal((30m, 1), (counting.Total, counting.Counted));
        Assert.Equal(kept.Value.Expense.ExpenseId, Assert.Single(counting.Expenses).ExpenseId);

        var all = (await f.List(includeCancelled: true)).Value;
        Assert.Equal(2, all.Expenses.Count);
        Assert.Equal((30m, 1), (all.Total, all.Counted));
        var gone = all.Expenses.Single(e => e.IsCancelled);
        Assert.Equal(("Entered by mistake", "ann"), (gone.CancelReason, gone.CancelledBy));
        Assert.Contains(f.Events.Events, e => e.Action == "accounting.expense-cancelled" && e.Details == "reason=Entered by mistake");

        Assert.Equal("Accounting.Expense.AlreadyCancelled", (await f.Cancel(cash.Value.Expense.ExpenseId)).Error.Code);
    }

    [Fact]
    public async Task A_cash_expense_is_not_cancelled_when_the_cash_cannot_go_back()
    {
        var (f, rent) = await WithRentAsync();
        await using var _f = f;
        var cash = await f.Record(rent, 70m, AccountingPaymentMethodContract.Cash);
        f.Desk.RefuseWith = "The cash drawer 'MAIN' has no open shift.";

        var cancelled = await f.Cancel(cash.Value.Expense.ExpenseId);

        Assert.True(cancelled.IsFailure);
        Assert.EndsWith("The expense was not cancelled.", cancelled.Error.Description);
        Assert.False(Assert.Single((await f.List(includeCancelled: true)).Value.Expenses).IsCancelled);
    }

    [Fact]
    public async Task Categories_can_be_renamed_hidden_and_shown_but_never_take_a_name_twice()
    {
        var (f, rent) = await WithRentAsync();
        await using var _f = f;
        var water = (await f.AddCategory("Water")).Value;

        Assert.Equal("Accounting.Category.NameTaken", (await f.AddCategory(" rent ")).Error.Code);
        Assert.Equal("Accounting.Category.NameTaken", (await f.ChangeCategory(water.CategoryId, "RENT", true)).Error.Code);

        Assert.True((await f.ChangeCategory(water.CategoryId, "Water and sewage", false)).IsSuccess);
        Assert.Equal(["Rent"], (await f.Categories()).Value.Select(c => c.Name));
        Assert.Equal(["Rent", "Water and sewage"], (await f.Categories(includeHidden: true)).Value.Select(c => c.Name));
        Assert.Equal("Accounting.Expense.CategoryInactive", (await f.Record(water.CategoryId, 10m)).Error.Code);
        Assert.Contains(f.Events.Events, e => e.Action == "accounting.category-changed" && e.Summary!.Contains("renamed from 'Water'") && e.Summary!.Contains("hidden"));
    }

    [Fact]
    public async Task Seeing_expenses_needs_view_and_changing_them_needs_manage()
    {
        var authorization = new ScriptedAuthorizationService(AccountingCapabilities.ViewExpenses);
        await using var f = await ExpensesFixture.StartAsync(authorization);

        Assert.True((await f.List()).IsSuccess);
        Assert.True((await f.Categories()).IsSuccess);
        Assert.True((await f.AddStarting()).IsFailure);
        Assert.True((await f.AddCategory("Rent")).IsFailure);
        Assert.True((await f.Record(Guid.NewGuid(), 10m)).IsFailure);
        Assert.Contains(AccountingCapabilities.ManageExpenses, authorization.Asked);
    }

    [Fact]
    public async Task A_period_ends_after_it_starts_and_is_at_most_a_year()
    {
        await using var f = await ExpensesFixture.StartAsync();

        Assert.Equal("Accounting.Expenses.PeriodInvalid", (await f.List(ExpensesFixture.Today, ExpensesFixture.Today.AddDays(-1))).Error.Code);
        Assert.Equal("Accounting.Expenses.PeriodTooLong", (await f.List(ExpensesFixture.Today.AddDays(-367), ExpensesFixture.Today)).Error.Code);
        Assert.True((await f.List(ExpensesFixture.Today.AddDays(-366), ExpensesFixture.Today)).IsSuccess);
    }

    [Fact]
    public async Task The_expense_reader_gives_other_modules_the_expenses_that_count_oldest_day_first()
    {
        var (f, rent) = await WithRentAsync();
        await using var _f = f;
        await f.Record(rent, 10m, day: ExpensesFixture.Today);
        await f.Record(rent, 20m, day: ExpensesFixture.Today.AddDays(-5));
        var cancelled = await f.Record(rent, 40m, day: ExpensesFixture.Today.AddDays(-1));
        await f.Cancel(cancelled.Value.Expense.ExpenseId);

        var read = await f.InScope(sp => sp.GetRequiredService<IExpenseReader>().GetExpensesAsync(ExpensesFixture.Today.AddDays(-10), ExpensesFixture.Today));

        Assert.Equal([20m, 10m], read.Select(e => e.Amount));
        Assert.All(read, e => Assert.Equal("Rent", e.CategoryName));
    }

    [Fact]
    public void The_module_declares_view_for_every_licence_state_and_manage_for_the_licensed_module()
    {
        var all = new AccountingCapabilityProvider().GetCapabilities().ToDictionary(c => c.Code);

        Assert.Equal(LicenseRequirement.None, all[AccountingCapabilities.ViewExpenses].License);
        Assert.Equal(LicenseRequirement.Module, all[AccountingCapabilities.ManageExpenses].License);
        Assert.All(all.Values, c => Assert.Equal("accounting", c.Module));
    }
}
