using System.Globalization;
using CustomerAccounts.Application.Printing;
using CustomerAccounts.Contracts.Interfaces;
using CustomerAccounts.Contracts.Models;
using Microsoft.Extensions.DependencyInjection;
using Tests.Common.Hardware;
using Tests.Common.Security;

namespace CustomerAccounts.Tests.Application;

/// <summary>
/// MISS-12d (owner's decisions 2026-12-10): the short statement on the receipt printer - the customer, the balance before, the last 10
/// entries, the balance now, what is overdue and the limit - in the language the app is showing; printed from the accounts screen
/// ("View customer accounts") or for the till through the contract; audited.
/// </summary>
public sealed class StatementSlipTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

    private static CustomerAccountResult Account(decimal balance, decimal limit = 600m, decimal overdue = 0m, DateTime? dueSince = null)
        => new(Guid.NewGuid(), true, limit, 30, balance, Math.Max(0m, limit - balance), Math.Max(0m, -balance), overdue, null, dueSince);

    private static AccountStatementLine Line(AccountEntryKindContract kind, decimal amount, decimal after, int day)
        => new(Guid.NewGuid(), new DateTime(2026, 12, day, 10, 0, 0, DateTimeKind.Utc), kind, amount, after, kind.ToString().ToLowerInvariant(),
            Guid.Parse("1a2b3c4d-0000-0000-0000-000000000000"), null, null, "ann");

    private static T InCulture<T>(string name, Func<T> work)
    {
        var (culture, ui) = (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture);
        CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(name);
        try { return work(); }
        finally { (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture) = (culture, ui); }
    }

    [Fact]
    public void The_slip_shows_the_balance_before_the_entries_the_balance_now_what_is_overdue_and_the_limit()
    {
        var slip = InCulture("en-US", () => StatementSlip.Build("C001 Sara Ahmed", Account(87.5m, overdue: 30m, dueSince: new DateTime(2026, 11, 2, 9, 0, 0, DateTimeKind.Utc)),
            [Line(AccountEntryKindContract.Sale, 50m, 95m, 8), Line(AccountEntryKindContract.Payment, -7.5m, 87.5m, 10)], balanceBefore: 45m, At, TimeZoneInfo.Utc));

        Assert.Equal("*** STATEMENT ***", slip.Title);
        Assert.Collection(slip.Lines,
            l => Assert.Equal(("Customer", "C001 Sara Ahmed"), (l.Left, l.Right)),
            l => Assert.Equal(("Printed", "2026-12-10 12:00"), (l.Left, l.Right)),
            l => Assert.True(l.Rule),
            l => Assert.Equal(("Balance before", "45.00"), (l.Left, l.Right)),
            l => Assert.Equal(("08/12 Sale S-1A2B3C4D", "50.00"), (l.Left, l.Right)),
            l => Assert.Equal(("10/12 Payment P-1A2B3C4D", "-7.50"), (l.Left, l.Right)),
            l => Assert.True(l.Rule),
            l => Assert.Equal(("BALANCE OWED", "87.50", true), (l.Left, l.Right, l.Bold)),
            l => Assert.Equal(("Overdue since 02/11", "30.00"), (l.Left, l.Right)),
            l => Assert.Equal("Limit 600.00 - available 512.50", l.Left));
    }

    [Fact]
    public void In_Arabic_the_slip_is_written_in_Arabic_and_money_in_favour_says_so()
    {
        var slip = InCulture("ar-EG", () => StatementSlip.Build("C002 Omar", Account(-20m, limit: 0m), [], 0m, At, TimeZoneInfo.Utc));

        Assert.Equal("*** كشف حساب ***", slip.Title);
        Assert.Contains(slip.Lines, l => l.Left == "لا حركات على الحساب بعد.");
        Assert.Contains(slip.Lines, l => (l.Left, l.Right) == ("رصيد لصالحك", "20.00"));
        Assert.Contains(slip.Lines, l => l.Left == "بلا آجل");
    }

    [Fact]
    public async Task Printing_takes_the_last_ten_entries_and_the_balance_before_them_and_is_audited()
    {
        await using var f = await AccountsFixture.StartAsync();
        var sara = f.Customers.Add("C1");
        await f.SetTerms(sara, 1000m);
        for (var i = 1; i <= 12; i++) await f.Charge(sara, Guid.NewGuid(), i);   // 1 + 2 + ... + 12 = 78

        var printed = await f.InScope(sp => sp.GetRequiredService<PrintStatementSlipCommandHandler>().HandleAsync(new PrintStatementSlipCommand(sara)));

        Assert.True(printed.IsSuccess, printed.IsFailure ? printed.Error.ToString() : null);
        var receipt = Assert.Single(f.Printer.Printed);
        Assert.Equal(("Corner Shop", "Thank you"), (receipt.StoreName, receipt.FooterLines.Single()));
        var lines = receipt.Slip!.Lines;
        Assert.Equal(10, lines.Count(l => l.Left.Contains(" S-", StringComparison.Ordinal)));
        Assert.Equal("3.00", lines.Single(l => l.Left == "Balance before").Right);   // the 1 and 2 before the last ten
        Assert.Equal("78.00", lines.Single(l => l.Bold).Right);
        Assert.Contains(f.Events.Events, e => e.Action == "accounts.statement-printed");
    }

    [Fact]
    public async Task The_screen_needs_the_view_permission_and_the_till_goes_through_the_contract()
    {
        await using var denied = await AccountsFixture.StartAsync(new ScriptedAuthorizationService());
        var sara = denied.Customers.Add("C1");

        var refused = await denied.InScope(sp => sp.GetRequiredService<PrintStatementSlipCommandHandler>().HandleAsync(new PrintStatementSlipCommand(sara)));
        var forTill = await denied.InScope(sp => sp.GetRequiredService<IAccountStatementSlips>().PrintShortAsync(sara));

        Assert.True(refused.IsFailure);
        Assert.True(forTill.IsSuccess, forTill.ErrorMessage);   // the till checked its own permission first
        Assert.Single(denied.Printer.Printed);
    }

    [Fact]
    public async Task A_printer_that_fails_is_said_plainly()
    {
        await using var f = await AccountsFixture.StartAsync();
        var sara = f.Customers.Add("C1");
        f.Printer.Mode = FakeMode.Unavailable;

        var printed = await f.InScope(sp => sp.GetRequiredService<IAccountStatementSlips>().PrintShortAsync(sara));

        Assert.False(printed.IsSuccess);
        Assert.StartsWith("The statement could not be printed", printed.ErrorMessage);
    }
}
