using System.Globalization;
using CashManagement.Contracts.Models;
using POS.Application.Printing;

namespace POS.Tests.Application;

/// <summary>MISS-17b: the lines of the end-of-day report, the same on screen and on paper, in the language the app is showing.</summary>
public sealed class ShiftReportSlipTests
{
    private static readonly DateTime Opened = new(2026, 12, 22, 7, 0, 0, DateTimeKind.Utc);

    private static ShiftReportResult Report(bool closed = true, bool busy = true) => new(
        Guid.NewGuid(), "MAIN", "ann", Opened, closed ? Opened.AddHours(10) : null, closed ? "omar" : null, closed && busy ? "short of change" : null, Opened.AddHours(10), busy,
        busy ? 4 : 0, busy ? 45.3m : 0m, busy ? 1m : 0m, busy ? 44.3m : 0m, busy ? 5.44m : 0m, busy ? 1 : 0, busy ? 11.4m : 0m, busy ? 1.4m : 0m,
        busy ? [new("Cash", null, 16.5m, 11.4m), new("Other", "Bank transfer", 22.8m, 0m), new("Account", null, 5m, 0m)] : [],
        busy ? [new("Cash", null, 3m, 0m)] : [],
        busy ? [new("ann", 3, 34.3m), new(null, 1, 10m)] : [],
        busy ? [new(Guid.NewGuid(), "Cola", 9m, 21.5m), new(Guid.NewGuid(), "Cheese", 0.25m, 3m)] : [],
        busy ? [new(true, 20m, "more change", "ann", Opened.AddHours(1)), new(false, 5m, "milk", "ann", Opened.AddHours(2))] : [],
        new ShiftCash(50m, busy ? 16.5m : 0m, busy ? 11.4m : 0m, busy ? 3m : 0m, 0m, busy ? 20m : 0m, busy ? 5m : 0m, busy ? 73.1m : 50m,
            closed ? (busy ? 73m : 50m) : null, closed ? (busy ? -0.1m : 0m) : null),
        busy ? new ShiftOutside(1, 10m, 1, 2.5m) : new ShiftOutside(0, 0m, 0, 0m));

    private static ShiftReportPage In(string language, ShiftReportResult report)
    {
        var (before, own) = (CultureInfo.CurrentUICulture, ShiftReportText.Culture);
        (CultureInfo.CurrentUICulture, ShiftReportText.Culture) = (CultureInfo.GetCultureInfo(language), CultureInfo.GetCultureInfo(language));
        try { return ShiftReportSlip.Build(report, TimeZoneInfo.CreateCustomTimeZone("shop", TimeSpan.FromHours(2), "shop", "shop")); }
        finally { (CultureInfo.CurrentUICulture, ShiftReportText.Culture) = (before, own); }
    }

    private static string[] Written(ShiftReportPage page) => page.Lines.Select(l => l.Rule ? "---" : l.Right.Length == 0 ? l.Left : $"{l.Left} | {l.Right}").ToArray();

    [Fact]
    public void A_busy_closed_shift_is_written_out_section_by_section_in_the_shops_time()
    {
        var page = In("en", Report());
        Assert.Equal("*** SHIFT REPORT ***", page.Title);
        Assert.Equal(
        [
            "Drawer | MAIN", "Opened | 2026-12-22 09:00", "Opened by | ann", "Closed | 2026-12-22 19:00", "Closed by | omar",
            "---", "SALES", "Sales (4) | 45.30", "Discounts | -1.00", "Refunds (1) | -11.40", "Net sales | 32.90", "Tax included | 4.04",
            "---", "HOW IT WAS PAID", "Cash | 16.50", "Cash - given back | -11.40", "Bank transfer | 22.80", "On account | 5.00",
            "---", "MONEY FOR CUSTOMER ACCOUNTS", "Cash | 3.00",
            "---", "SALES PER CASHIER", "ann (3) | 34.30", "Not at the till (1) | 10.00",
            "---", "TOP PRODUCTS", "9 x Cola | 21.50", "0.25 x Cheese | 3.00",
            "---", "PAID IN AND OUT", "22/12 10:00 ann | 20.00", "more change", "22/12 11:00 ann | -5.00", "milk",
            "---", "CASH IN THE DRAWER", "Opening float | 50.00", "Cash sales | 16.50", "Cash refunds | -11.40", "Account payments | 3.00", "Paid in | 20.00", "Paid out | -5.00",
            "Expected | 73.10", "Counted | 73.00", "Difference | -0.10",
            "---", "WITH NO SHIFT OPEN BEFORE THIS ONE", "Sales (1) | 10.00", "Refunds (1) | -2.50",
            "---", "NOTES", "short of change",
        ], Written(page));
    }

    [Fact]
    public void A_shift_still_open_says_so_first_and_has_no_count()
    {
        var page = In("en", Report(closed: false));
        Assert.Equal("*** REPORT SO FAR ***", page.Title);
        Assert.Equal("The shift is not closed yet", page.Lines[0].Left);
        Assert.Contains("Up to | 2026-12-22 19:00", Written(page));
        Assert.DoesNotContain(page.Lines, l => l.Left is "Counted" or "Difference" or "Closed");
    }

    [Fact]
    public void Another_drawer_or_a_quiet_day_has_only_its_cash()
        => Assert.Equal(["Drawer | MAIN", "Opened | 2026-12-22 09:00", "Opened by | ann", "Closed | 2026-12-22 19:00", "Closed by | omar",
            "---", "CASH IN THE DRAWER", "Opening float | 50.00", "Expected | 50.00", "Counted | 50.00", "Difference | 0.00"], Written(In("en", Report(busy: false))));

    [Fact]
    public void In_Arabic_every_text_is_Arabic_and_the_lines_are_the_same()
    {
        var (english, arabic) = (In("en", Report()), In("ar", Report()));
        Assert.Equal("*** تقرير الوردية ***", arabic.Title);
        Assert.Equal(english.Lines.Select(l => l.Right), arabic.Lines.Select(l => l.Right));
        string[] data = ["Bank transfer", "ann (3)", "9 x Cola", "0.25 x Cheese", "22/12 10:00 ann", "22/12 11:00 ann", "more change", "milk", "short of change"];
        Assert.All(arabic.Lines.Where(l => !l.Rule && !data.Contains(l.Left)), l => Assert.Contains(l.Left, c => c is >= '\u0600' and <= '\u06FF'));
    }
}
