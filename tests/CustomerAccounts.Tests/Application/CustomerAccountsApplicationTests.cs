using CustomerAccounts.Application.Commands;
using CustomerAccounts.Application.Queries;
using CustomerAccounts.Application.Security;
using CustomerAccounts.Contracts.Interfaces;
using CustomerAccounts.Contracts.Models;
using CustomerAccounts.Infrastructure.DependencyInjection;
using CustomerAccounts.Infrastructure.Persistence;
using Customers.Contracts.Interfaces;
using Customers.Contracts.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Platform.Application.Abstractions.Auditing;
using Platform.Application.Abstractions.Authorization;
using Tests.Common;
using Tests.Common.Security;

namespace CustomerAccounts.Tests.Application;

/// <summary>Customers known to the tests (the Customers module's lookup, as a stub).</summary>
internal sealed class StubCustomers : ICustomerLookup
{
    public Dictionary<Guid, CustomerLookupResult> Known { get; } = [];

    public Guid Add(string code, CustomerStatusContract status = CustomerStatusContract.Active)
    {
        var id = Guid.NewGuid();
        Known[id] = new CustomerLookupResult(id, code, "Customer " + code, null, "0100", status);
        return id;
    }

    public Task<CustomerLookupResult?> FindByIdAsync(Guid customerId, CancellationToken cancellationToken = default)
        => Task.FromResult(Known.GetValueOrDefault(customerId));

    public Task<CustomerLookupResult?> FindByCodeAsync(string code, CancellationToken cancellationToken = default)
        => Task.FromResult(Known.Values.FirstOrDefault(c => c.Code == code));
}

internal sealed class RecordingBusinessEvents : IBusinessEventSink
{
    public List<BusinessEvent> Events { get; } = [];

    public Task RecordAsync(BusinessEvent businessEvent, CancellationToken cancellationToken = default)
    {
        Events.Add(businessEvent);
        return Task.CompletedTask;
    }
}

internal sealed class SignedIn(string userName) : ICurrentUser
{
    public bool IsAuthenticated => true;
    public Guid UserId { get; } = Guid.NewGuid();
    public string UserName => userName;
    public string DisplayName => userName;
}

/// <summary>The module's real services on an in-memory database, with the Customers lookup, the audit sink, the clock and the user as stubs.</summary>
internal sealed class AccountsFixture(TestModuleDatabase<CustomerAccountsDbContext> db, StubCustomers customers, RecordingBusinessEvents events, TestClock clock,
    global::Tests.Common.Hardware.FakeReceiptPrinter printer)
    : IAsyncDisposable
{
    public TestModuleDatabase<CustomerAccountsDbContext> Db { get; } = db;
    public StubCustomers Customers { get; } = customers;
    public RecordingBusinessEvents Events { get; } = events;
    public TestClock Clock { get; } = clock;

    /// <summary>MISS-12d: the receipt printer the short statements go to.</summary>
    public global::Tests.Common.Hardware.FakeReceiptPrinter Printer { get; } = printer;

    public static async Task<AccountsFixture> StartAsync(IAuthorizationService? authorization = null)
    {
        var customers = new StubCustomers();
        var events = new RecordingBusinessEvents();
        var clock = new TestClock(new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero));
        var printer = new global::Tests.Common.Hardware.FakeReceiptPrinter();
        var db = await TestModuleDatabase<CustomerAccountsDbContext>.CreateAsync(s =>
        {
            s.AddCustomerAccountsCore();
            s.AddSingleton<ICustomerLookup>(customers);
            s.AddSingleton<IBusinessEventSink>(events);
            s.AddSingleton<TimeProvider>(clock);
            s.AddSingleton<ICurrentUser>(new SignedIn("ann"));
            s.AddSingleton<Platform.Application.Abstractions.Hardware.IReceiptPrinter>(printer);
            s.AddSingleton(new CustomerAccounts.Application.Printing.StatementPrintOptions { StoreName = "Corner Shop", FooterLines = ["Thank you"] });
            if (authorization is not null) s.AddSingleton(authorization);
        });
        return new AccountsFixture(db, customers, events, clock, printer);
    }

    public Task<T> InScope<T>(Func<IServiceProvider, Task<T>> action) => Db.InScopeAsync(action);

    public Task<Platform.Core.Results.Result<CustomerAccountResult>> SetTerms(Guid customer, decimal limit, int days = 30)
        => InScope(sp => sp.GetRequiredService<SetCreditTermsCommandHandler>().HandleAsync(new SetCreditTermsCommand(customer, limit, days)));

    public Task<AccountEntryOutcome> Charge(Guid customer, Guid sale, decimal amount, bool overLimit = false)
        => InScope(sp => sp.GetRequiredService<ICustomerAccountLedger>().ChargeSaleAsync(new ChargeSaleToAccountRequest(customer, sale, amount, overLimit, "bob")));

    public Task<AccountEntryOutcome> Pay(Guid customer, decimal amount, Guid? reference = null)
        => InScope(sp => sp.GetRequiredService<ICustomerAccountLedger>().ReceivePaymentAsync(new AccountMoneyRequest(customer, "payment", reference ?? Guid.NewGuid(), amount)));

    public Task<CustomerAccountResult> Account(Guid customer)
        => InScope(sp => sp.GetRequiredService<ICustomerAccountReader>().GetAccountAsync(customer));

    public ValueTask DisposeAsync() => Db.DisposeAsync();
}

public sealed class CustomerAccountsApplicationTests
{
    [Fact]
    public async Task A_customer_without_an_account_has_no_credit_and_owes_nothing()
    {
        await using var f = await AccountsFixture.StartAsync();

        var account = await f.Account(Guid.NewGuid());

        Assert.False(account.HasAccount);
        Assert.Equal((0m, 0m, 30), (account.CreditLimit, account.Balance, account.DaysToPay));
    }

    [Fact]
    public async Task A_manager_sets_the_terms_of_an_active_customer_and_it_is_audited()
    {
        await using var f = await AccountsFixture.StartAsync();
        var customer = f.Customers.Add("C1");

        var opened = await f.SetTerms(customer, 500m, 45);
        var changed = await f.SetTerms(customer, 800m, 30);

        Assert.True(opened.IsSuccess);
        Assert.Equal((800m, 30, 800m), (changed.Value.CreditLimit, changed.Value.DaysToPay, changed.Value.Available));
        Assert.Equal(["accounts.terms-changed", "accounts.terms-changed"], f.Events.Events.Select(e => e.Action).ToArray());
        Assert.Contains("(account opened)", f.Events.Events[0].Summary);
        Assert.Contains("(was 500.00, 45 days)", f.Events.Events[1].Summary);
        Assert.Equal(1, await f.InScope(sp => sp.GetRequiredService<CustomerAccountsDbContext>().Accounts.CountAsync()));
    }

    [Fact]
    public async Task Terms_are_refused_for_an_unknown_or_inactive_customer()
    {
        await using var f = await AccountsFixture.StartAsync();
        var inactive = f.Customers.Add("OLD", CustomerStatusContract.Inactive);

        Assert.Equal("CustomerAccounts.Customer.NotFound", (await f.SetTerms(Guid.NewGuid(), 100m)).Error.Code);
        Assert.Equal("CustomerAccounts.Customer.Inactive", (await f.SetTerms(inactive, 100m)).Error.Code);
        Assert.Equal(0, await f.InScope(sp => sp.GetRequiredService<CustomerAccountsDbContext>().Accounts.CountAsync()));
    }

    [Fact]
    public async Task Sales_go_on_the_account_within_the_limit_once_per_sale_and_survive_a_new_scope()
    {
        await using var f = await AccountsFixture.StartAsync();
        var customer = f.Customers.Add("C1");
        await f.SetTerms(customer, 300m);
        var sale = Guid.NewGuid();

        var first = await f.Charge(customer, sale, 200m);
        var again = await f.Charge(customer, sale, 200m);
        var over = await f.Charge(customer, Guid.NewGuid(), 150m);
        var allowed = await f.Charge(customer, Guid.NewGuid(), 150m, overLimit: true);

        Assert.True(first.IsSuccess);
        Assert.Equal((200m, 200m), (first.Amount, first.BalanceAfter));
        Assert.Equal("CustomerAccounts.Entry.DuplicateReference", again.ErrorCode);
        Assert.Equal("CustomerAccounts.Charge.OverLimit", over.ErrorCode);
        Assert.Equal(350m, allowed.BalanceAfter);

        var account = await f.Account(customer);
        Assert.Equal((350m, 0m, false), (account.Balance, account.Available, account.IsOverdue));
        var entries = await f.InScope(sp => sp.GetRequiredService<CustomerAccountsDbContext>().Entries.OrderBy(e => e.Number).ToListAsync());
        Assert.Equal([1, 2], entries.Select(e => e.Number).ToArray());
        Assert.All(entries, e => Assert.Equal("ann", e.RecordedBy));   // the signed-in user, whatever name was passed
    }

    [Fact]
    public async Task A_payment_for_a_customer_without_an_account_opens_one_with_the_money_in_their_favour()
    {
        await using var f = await AccountsFixture.StartAsync();
        var customer = Guid.NewGuid();

        var deposit = await f.Pay(customer, 100m);
        var spent = await f.Charge(customer, Guid.NewGuid(), 70m);
        var tooMuch = await f.Charge(customer, Guid.NewGuid(), 40m);

        Assert.Equal(-100m, deposit.BalanceAfter);
        Assert.Equal(-30m, spent.BalanceAfter);
        Assert.Equal("CustomerAccounts.Charge.NoCredit", tooMuch.ErrorCode);
        Assert.Equal((true, 30m), ((await f.Account(customer)).HasAccount, (await f.Account(customer)).InFavour));
    }

    [Fact]
    public async Task The_overdue_part_follows_oldest_paid_first_across_scopes()
    {
        await using var f = await AccountsFixture.StartAsync();
        var customer = f.Customers.Add("C1");
        await f.SetTerms(customer, 1000m, 30);

        await f.Charge(customer, Guid.NewGuid(), 100m);
        f.Clock.Advance(TimeSpan.FromDays(20));
        await f.Charge(customer, Guid.NewGuid(), 50m);
        f.Clock.Advance(TimeSpan.FromDays(5));
        await f.Pay(customer, 30m);
        f.Clock.Advance(TimeSpan.FromDays(6));   // day 31: the first sale is due

        var account = await f.Account(customer);

        Assert.Equal((120m, 70m, true), (account.Balance, account.Overdue, account.IsOverdue));
        Assert.Equal(new DateTime(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc), account.OldestUnpaidAt);

        var overdue = await f.InScope(sp => sp.GetRequiredService<ListCustomerAccountsQueryHandler>().HandleAsync(new ListCustomerAccountsQuery(OnlyOverdue: true)));
        Assert.Equal(customer, Assert.Single(overdue.Value).CustomerId);

        await f.Pay(customer, 70m);   // pays the first sale off: the second is not due yet
        account = await f.Account(customer);
        Assert.Equal((50m, 0m, false), (account.Balance, account.Overdue, account.IsOverdue));
    }

    [Fact]
    public async Task A_return_puts_on_the_account_only_what_is_still_owed_of_the_sale()
    {
        await using var f = await AccountsFixture.StartAsync();
        var customer = f.Customers.Add("C1");
        await f.SetTerms(customer, 1000m);
        var sale = Guid.NewGuid();
        await f.Charge(customer, sale, 80m);   // a 100 sale: 80 on the account, 20 paid in cash

        var preview = await f.InScope(sp => sp.GetRequiredService<ICustomerAccountReader>().GetReturnAccountPartAsync(customer, sale, 100m));
        var ledger = (IServiceProvider sp) => sp.GetRequiredService<ICustomerAccountLedger>();
        var returnId = Guid.NewGuid();
        var first = await f.InScope(sp => ledger(sp).RecordReturnAsync(new AccountReturnRequest(customer, sale, returnId, 50m)));
        var again = await f.InScope(sp => ledger(sp).RecordReturnAsync(new AccountReturnRequest(customer, sale, returnId, 50m)));
        var second = await f.InScope(sp => ledger(sp).RecordReturnAsync(new AccountReturnRequest(customer, sale, Guid.NewGuid(), 50m)));
        var nothingLeft = await f.InScope(sp => ledger(sp).RecordReturnAsync(new AccountReturnRequest(customer, sale, Guid.NewGuid(), 10m)));
        var noAccount = await f.InScope(sp => ledger(sp).RecordReturnAsync(new AccountReturnRequest(Guid.NewGuid(), sale, Guid.NewGuid(), 10m)));

        Assert.Equal(80m, preview);
        Assert.Equal((50m, 30m), (first.Amount, first.BalanceAfter));
        Assert.Equal("CustomerAccounts.Entry.DuplicateReference", again.ErrorCode);
        Assert.Equal((30m, 0m), (second.Amount, second.BalanceAfter));   // the other 20 go back in cash or card
        Assert.True(nothingLeft.IsSuccess);
        Assert.Equal((0m, (Guid?)null), (nothingLeft.Amount, nothingLeft.EntryId));
        Assert.Equal(0m, noAccount.Amount);
    }

    [Fact]
    public async Task Keep_in_favour_puts_the_whole_refund_on_the_account_even_for_a_customer_without_one()
    {
        // MISS-12b: "Keep on account" at the till - MISS-10's store credit
        await using var f = await AccountsFixture.StartAsync();
        var owing = f.Customers.Add("C1");
        await f.SetTerms(owing, 1000m);
        var sale = Guid.NewGuid();
        await f.Charge(owing, sale, 30m);   // a 100 sale: 30 on the account, 70 paid in cash
        var ledger = (IServiceProvider sp) => sp.GetRequiredService<ICustomerAccountLedger>();
        var returnId = Guid.NewGuid();

        var kept = await f.InScope(sp => ledger(sp).RecordReturnAsync(new AccountReturnRequest(owing, sale, returnId, 100m, KeepInFavour: true)));
        var again = await f.InScope(sp => ledger(sp).RecordReturnAsync(new AccountReturnRequest(owing, sale, returnId, 100m, KeepInFavour: true)));
        var newcomer = f.Customers.Add("C2");
        var opened = await f.InScope(sp => ledger(sp).RecordReturnAsync(new AccountReturnRequest(newcomer, Guid.NewGuid(), Guid.NewGuid(), 12.5m, KeepInFavour: true)));

        Assert.Equal((100m, -70m), (kept.Amount, kept.BalanceAfter));   // the 30 owed paid off, 70 in their favour
        Assert.Equal("CustomerAccounts.Entry.DuplicateReference", again.ErrorCode);
        Assert.Equal((12.5m, -12.5m), (opened.Amount, opened.BalanceAfter));
        var account = await f.Account(newcomer);
        Assert.Equal((true, 12.5m, 0m), (account.HasAccount, account.InFavour, account.CreditLimit));
    }

    [Fact]
    public async Task The_money_through_all_accounts_in_a_period_is_what_was_received_and_paid_out()
    {
        // MISS-12c: the Business overview's "Payments on accounts"
        await using var f = await AccountsFixture.StartAsync();
        var sara = f.Customers.Add("C1");
        var omar = f.Customers.Add("C2");
        await f.SetTerms(sara, 1000m);
        await f.Charge(sara, Guid.NewGuid(), 80m);   // a sale is not money
        await f.Pay(sara, 30m);
        await f.Pay(omar, 50m);                       // a deposit
        var ledger = (IServiceProvider sp) => sp.GetRequiredService<ICustomerAccountLedger>();
        Assert.True((await f.InScope(sp => ledger(sp).PayOutAsync(new AccountMoneyRequest(omar, "payout", Guid.NewGuid(), 20m)))).IsSuccess);
        var now = f.Clock.GetUtcNow().UtcDateTime;

        var money = await f.InScope(sp => sp.GetRequiredService<ICustomerAccountReader>().GetMoneyBetweenAsync(now.AddHours(-1), now.AddHours(1)));
        var before = await f.InScope(sp => sp.GetRequiredService<ICustomerAccountReader>().GetMoneyBetweenAsync(now.AddDays(-2), now.AddDays(-1)));

        Assert.Equal((80m, 20m, 60m), (money.Received, money.PaidOut, money.Net));
        Assert.Equal(0m, before.Net);
    }

    [Fact]
    public async Task The_opening_balance_is_entered_once_and_is_the_statements_first_line()
    {
        await using var f = await AccountsFixture.StartAsync();
        var customer = f.Customers.Add("C1");
        var handler = (IServiceProvider sp) => sp.GetRequiredService<SetOpeningBalanceCommandHandler>();

        var opening = await f.InScope(sp => handler(sp).HandleAsync(new SetOpeningBalanceCommand(customer, 250m, "from the notebook")));
        var twice = await f.InScope(sp => handler(sp).HandleAsync(new SetOpeningBalanceCommand(customer, 10m)));
        f.Clock.Advance(TimeSpan.FromDays(1));
        await f.Pay(customer, 100m);

        Assert.Equal((250m, 0m), (opening.Value.Balance, opening.Value.CreditLimit));   // not held to the (zero) limit
        Assert.Equal("CustomerAccounts.Account.OpeningAlreadySet", twice.Error.Code);
        Assert.Equal("accounts.opening-entered", Assert.Single(f.Events.Events).Action);

        var from = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        var statement = await f.InScope(sp => sp.GetRequiredService<GetAccountStatementQueryHandler>().HandleAsync(
            new GetAccountStatementQuery(customer, from, from.AddMonths(1))));
        Assert.Equal(0m, statement.Value.OpeningBalance);
        Assert.Equal([AccountEntryKindContract.Opening, AccountEntryKindContract.Payment], statement.Value.Lines.Select(l => l.Kind).ToArray());
        Assert.Equal("from the notebook", statement.Value.Lines[0].Note);
        Assert.Equal(150m, statement.Value.ClosingBalance);

        // a later period starts from the balance before it
        var later = await f.InScope(sp => sp.GetRequiredService<GetAccountStatementQueryHandler>().HandleAsync(
            new GetAccountStatementQuery(customer, from.AddDays(1).AddHours(12), from.AddMonths(1))));
        Assert.Equal((150m, 150m), (later.Value.OpeningBalance, later.Value.ClosingBalance));
        Assert.Empty(later.Value.Lines);
    }

    [Fact]
    public async Task Paying_out_is_limited_to_the_money_in_the_customers_favour()
    {
        await using var f = await AccountsFixture.StartAsync();
        var customer = Guid.NewGuid();
        var ledger = (IServiceProvider sp) => sp.GetRequiredService<ICustomerAccountLedger>();

        var none = await f.InScope(sp => ledger(sp).PayOutAsync(new AccountMoneyRequest(customer, "payment", Guid.NewGuid(), 5m)));
        await f.Pay(customer, 40m);
        var tooMuch = await f.InScope(sp => ledger(sp).PayOutAsync(new AccountMoneyRequest(customer, "payment", Guid.NewGuid(), 50m)));
        var back = await f.InScope(sp => ledger(sp).PayOutAsync(new AccountMoneyRequest(customer, "payment", Guid.NewGuid(), 40m)));

        Assert.Equal("CustomerAccounts.PayOut.MoreThanInFavour", none.ErrorCode);
        Assert.Equal("CustomerAccounts.PayOut.MoreThanInFavour", tooMuch.ErrorCode);
        Assert.Equal(0m, back.BalanceAfter);
    }

    [Fact]
    public async Task The_list_shows_the_most_owed_first_and_can_keep_only_those_who_owe()
    {
        await using var f = await AccountsFixture.StartAsync();
        var (a, b, c) = (f.Customers.Add("A"), f.Customers.Add("B"), Guid.NewGuid());
        await f.SetTerms(a, 1000m);
        await f.SetTerms(b, 1000m);
        await f.Charge(a, Guid.NewGuid(), 50m);
        await f.Charge(b, Guid.NewGuid(), 300m);
        await f.Pay(c, 20m);

        var list = (IServiceProvider sp, ListCustomerAccountsQuery q) => sp.GetRequiredService<ListCustomerAccountsQueryHandler>().HandleAsync(q);
        var all = await f.InScope(sp => list(sp, new ListCustomerAccountsQuery()));
        var owing = await f.InScope(sp => list(sp, new ListCustomerAccountsQuery(OnlyOwing: true)));
        var some = await f.InScope(sp => sp.GetRequiredService<ICustomerAccountReader>().GetAccountsAsync([a, c]));

        Assert.Equal([b, a, c], all.Value.Select(x => x.CustomerId).ToArray());
        Assert.Equal([b, a], owing.Value.Select(x => x.CustomerId).ToArray());
        Assert.Equal([a, c], some.Select(x => x.CustomerId).ToArray());
    }

    [Fact]
    public async Task The_database_itself_keeps_one_account_per_customer()
    {
        await using var f = await AccountsFixture.StartAsync();
        var customer = f.Customers.Add("C1");
        await f.SetTerms(customer, 10m);

        var act = () => f.InScope(async sp =>
        {
            var db = sp.GetRequiredService<CustomerAccountsDbContext>();
            db.Accounts.Add(global::CustomerAccounts.Domain.Entities.CustomerAccount.Open(customer, DateTime.UtcNow).Value);
            return await db.SaveChangesAsync();
        });

        await Assert.ThrowsAsync<DbUpdateException>(act);
    }
}

public sealed class CustomerAccountsAuthorizationTests
{
    [Fact]
    public async Task Terms_and_opening_balances_need_the_manage_permission_and_reading_needs_view()
    {
        var auth = new ScriptedAuthorizationService();
        await using var f = await AccountsFixture.StartAsync(auth);
        var customer = f.Customers.Add("C1");

        var terms = await f.SetTerms(customer, 100m);
        var opening = await f.InScope(sp => sp.GetRequiredService<SetOpeningBalanceCommandHandler>().HandleAsync(new SetOpeningBalanceCommand(customer, 5m)));
        var read = await f.InScope(sp => sp.GetRequiredService<GetCustomerAccountQueryHandler>().HandleAsync(new GetCustomerAccountQuery(customer)));
        var list = await f.InScope(sp => sp.GetRequiredService<ListCustomerAccountsQueryHandler>().HandleAsync(new ListCustomerAccountsQuery()));

        Assert.All([terms.IsFailure, opening.IsFailure, read.IsFailure, list.IsFailure], Assert.True);
        Assert.Equal(0, await f.InScope(sp => sp.GetRequiredService<CustomerAccountsDbContext>().Accounts.CountAsync()));
        Assert.Contains(CustomerAccountsCapabilities.ManageAccounts, auth.Asked);
        Assert.Contains(CustomerAccountsCapabilities.ViewAccounts, auth.Asked);

        auth.Allowed.Add(CustomerAccountsCapabilities.ManageAccounts);
        auth.Allowed.Add(CustomerAccountsCapabilities.ViewAccounts);
        Assert.True((await f.SetTerms(customer, 100m)).IsSuccess);
        Assert.True((await f.InScope(sp => sp.GetRequiredService<GetCustomerAccountQueryHandler>().HandleAsync(new GetCustomerAccountQuery(customer)))).IsSuccess);
    }

    [Fact]
    public void Reading_accounts_never_depends_on_the_licence_and_both_capabilities_are_sensitive()
    {
        var all = CustomerAccountsCapabilities.All.ToDictionary(c => c.Code);

        Assert.Equal(LicenseRequirement.None, all[CustomerAccountsCapabilities.ViewAccounts].License);
        Assert.Equal(LicenseRequirement.Module, all[CustomerAccountsCapabilities.ManageAccounts].License);
        Assert.All(all.Values, c => Assert.True(c.IsSensitive));
        Assert.All(all.Values, c => Assert.Equal("customer-accounts", c.Module));
    }
}
