using System.IO.Compression;
using System.Xml.Linq;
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
using Sales.Contracts.Interfaces;
using Sales.Contracts.Models;
using Suppliers.Contracts.Interfaces;
using Tests.Common;
using Tests.Common.Security;

namespace Accounting.Tests.Application;

/// <summary>The Sales module's reader as a stub: what was sold, refunded and what it cost, all at midday UTC (the same calendar day everywhere).</summary>
internal sealed class StubSales : ISalesReader
{
    public List<CompletedSaleResult> Sold { get; } = [];
    public List<RefundGivenResult> Refunds { get; } = [];
    public List<CostOfSalesEntry> Costs { get; } = [];

    public static DateTime Noon(DateOnly day) => day.ToDateTime(new TimeOnly(12, 0), DateTimeKind.Utc);

    public void Sale(DateOnly day, decimal total, decimal tax, decimal cost, decimal fromToday = 0m, int missing = 0)
    {
        var id = Guid.NewGuid();
        Sold.Add(new CompletedSaleResult(id, Noon(day), total, tax));
        Costs.Add(new CostOfSalesEntry(Noon(day), id, null, cost, fromToday, missing));
    }

    public void Refund(DateOnly day, decimal amount, decimal tax, decimal costBack)
    {
        var (sale, ret) = (Guid.NewGuid(), Guid.NewGuid());
        Refunds.Add(new RefundGivenResult(ret, sale, Noon(day), amount) { TaxIncluded = tax });
        Costs.Add(new CostOfSalesEntry(Noon(day), sale, ret, costBack, 0m, 0));
    }

    public Task<IReadOnlyList<CompletedSaleResult>> GetCompletedBetweenAsync(DateTime fromUtc, DateTime toUtc, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<CompletedSaleResult>>(Sold.Where(s => s.CompletedAt >= fromUtc && s.CompletedAt <= toUtc).ToList());

    public Task<IReadOnlyList<RefundGivenResult>> GetRefundsBetweenAsync(DateTime fromUtc, DateTime toUtc, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<RefundGivenResult>>(Refunds.Where(r => r.ProcessedAtUtc >= fromUtc && r.ProcessedAtUtc <= toUtc).ToList());

    public Task<IReadOnlyList<CostOfSalesEntry>> GetCostOfSalesBetweenAsync(DateTime fromUtc, DateTime toUtc, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<CostOfSalesEntry>>(Costs.Where(c => c.AtUtc >= fromUtc && c.AtUtc <= toUtc).ToList());

    public Task<SaleSummaryResult?> FindByIdAsync(Guid saleId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<IReadOnlyList<SaleSummaryResult>> GetRecentAsync(int limit = 50, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<ReturnableSaleResult?> GetReturnableAsync(Guid saleId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<IReadOnlyList<Guid>> FindCompletedByReceiptNumberAsync(string receiptNumber, CancellationToken cancellationToken = default) => throw new NotSupportedException();
}

public sealed class ProfitTests
{
    private static readonly DateOnly Nov30 = new(2026, 11, 30);
    private static readonly DateOnly Dec1 = new(2026, 12, 1);
    private static readonly DateOnly Dec2 = new(2026, 12, 2);

    private sealed record Env(TestModuleDatabase<AccountingDbContext> Db, StubSales Sales, StubSuppliers Suppliers) : IAsyncDisposable
    {
        public Task<T> InScope<T>(Func<IServiceProvider, Task<T>> action) => Db.InScopeAsync(action);
        public ValueTask DisposeAsync() => Db.DisposeAsync();
    }

    private static async Task<Env> StartAsync(IAuthorizationService? authorization = null, bool withSales = true, bool leftOut = false)
    {
        var sales = new StubSales();
        var suppliers = new StubSuppliers();
        var db = await TestModuleDatabase<AccountingDbContext>.CreateAsync(s =>
        {
            s.AddAccountingCore();
            if (withSales) s.AddSingleton<ISalesReader>(sales);
            s.AddSingleton<ISupplierLookup>(suppliers);
            s.AddSingleton<ISupplierReader>(suppliers);
            s.AddSingleton<IAccountingCashDesk>(new FakeCashDesk());
            s.AddSingleton<IAtomicOperation>(new CountingAtomic());
            s.AddSingleton<IBusinessEventSink>(new RecordingEvents());
            s.AddSingleton<ICurrentUser>(new Ann());
            s.AddSingleton<TimeProvider>(new TestClock(new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero)));
            if (authorization is not null) s.AddSingleton(authorization);
            s.AddSingleton<IUnattendedWorkGate>(new Gate(leftOut));
        });
        return new Env(db, sales, suppliers);
    }

    private sealed class Gate(bool leftOut) : IUnattendedWorkGate
    {
        public bool IsLicensed(string capability) => true;
        public bool IsLeftOut(string module) => leftOut && module == AccountingCapabilities.Module;
    }

    [Fact]
    public async Task Outside_the_shops_package_there_is_no_profit_and_no_workbook_but_the_expenses_can_be_read()
    {
        await using var e = await StartAsync(leftOut: true);
        e.Sales.Sale(Dec1, total: 114m, tax: 14m, cost: 60m);
        await Expense(e, Dec1, 40m);

        Assert.Equal(SecurityErrors.LicenseRestrictedCode, (await Profit(e, Dec1, Dec2)).Error.Code);
        var export = await e.InScope(sp => sp.GetRequiredService<ExportAccountsWorkbookCommandHandler>().HandleAsync(new ExportAccountsWorkbookCommand(Dec1, Dec2)));
        Assert.Equal(SecurityErrors.LicenseRestrictedCode, export.Error.Code);
        Assert.True((await e.InScope(sp => sp.GetRequiredService<ListExpensesQueryHandler>().HandleAsync(new ListExpensesQuery(Dec1, Dec2)))).IsSuccess);
    }

    private static async Task Expense(Env e, DateOnly day, decimal amount, AccountingPaymentMethodContract method = AccountingPaymentMethodContract.BankTransfer)
    {
        var category = await e.InScope(sp => sp.GetRequiredService<ExpenseCategoryCommandsHandler>().HandleAsync(new AddExpenseCategoryCommand("Rent " + Guid.NewGuid().ToString("N")[..4])));
        var recorded = await e.InScope(sp => sp.GetRequiredService<ExpenseCommandsHandler>().HandleAsync(new RecordExpenseCommand(day, category.Value.CategoryId, amount, method)));
        Assert.True(recorded.IsSuccess, recorded.IsFailure ? recorded.Error.Description : null);
    }

    private static Task<Result<ProfitReport>> Profit(Env e, DateOnly from, DateOnly to)
        => e.InScope(sp => sp.GetRequiredService<GetProfitQueryHandler>().HandleAsync(new GetProfitQuery(from, to)));

    [Fact]
    public async Task Profit_is_sales_without_tax_less_refunds_less_the_cost_of_what_was_sold_less_expenses_by_day_and_month()
    {
        await using var e = await StartAsync();
        e.Sales.Sale(Nov30, total: 114m, tax: 14m, cost: 60m);
        e.Sales.Sale(Dec1, total: 228m, tax: 28m, cost: 120m);
        e.Sales.Sale(Dec1, total: 57m, tax: 7m, cost: 30m, fromToday: 30m);
        e.Sales.Refund(Dec2, amount: 57m, tax: 7m, costBack: 30m);
        await Expense(e, Dec1, 40m);
        await Expense(e, Nov30, 10m);

        var report = (await Profit(e, Nov30, Dec2)).Value;

        Assert.Equal([Nov30, Dec1, Dec2], report.Days.Select(d => d.Day));
        var dec1 = report.Days[1];
        Assert.Equal((2, 250m, 150m, 100m, 40m, 60m), (dec1.SaleCount, dec1.NetSales, dec1.CostOfSales, dec1.GrossProfit, dec1.Expenses, dec1.NetProfit));
        var dec2 = report.Days[2];
        Assert.Equal((-50m, -30m, -20m, -20m), (dec2.NetSales, dec2.CostOfSales, dec2.GrossProfit, dec2.NetProfit));   // a refund on its own day

        Assert.Equal([new DateOnly(2026, 11, 1), Dec1], report.Months.Select(m => m.Day));
        Assert.Equal((100m, 60m, 10m, 30m), (report.Months[0].NetSales, report.Months[0].CostOfSales, report.Months[0].Expenses, report.Months[0].NetProfit));
        Assert.Equal((200m, 120m, 40m, 40m), (report.Months[1].NetSales, report.Months[1].CostOfSales, report.Months[1].Expenses, report.Months[1].NetProfit));
        Assert.Equal((300m, 180m, 120m, 50m, 70m), (report.Total.NetSales, report.Total.CostOfSales, report.Total.GrossProfit, report.Total.Expenses, report.Total.NetProfit));
        Assert.Equal(30m, report.Total.CostFromTodaysPrice);   // the second sale's cost came from today's cost
    }

    [Fact]
    public async Task Lines_without_a_cost_are_counted_so_the_screen_can_warn()
    {
        await using var e = await StartAsync();
        e.Sales.Sale(Dec1, total: 100m, tax: 0m, cost: 40m, missing: 2);

        Assert.Equal(2, (await Profit(e, Dec1, Dec1)).Value.Total.LinesWithoutCost);
    }

    [Fact]
    public async Task Profit_needs_the_see_costs_permission_the_sales_module_and_a_valid_period()
    {
        await using var denied = await StartAsync(new ScriptedAuthorizationService(AccountingCapabilities.ViewExpenses));
        Assert.True((await Profit(denied, Dec1, Dec2)).IsFailure);

        await using var noSales = await StartAsync(withSales: false);
        Assert.Equal("Accounting.Profit.SalesUnavailable", (await Profit(noSales, Dec1, Dec2)).Error.Code);
        Assert.Null(await noSales.InScope(sp => sp.GetRequiredService<IProfitReader>().GetProfitAsync(Dec1, Dec2)));

        await using var e = await StartAsync();
        Assert.Equal("Accounting.Profit.PeriodInvalid", (await Profit(e, Dec2, Dec1)).Error.Code);
        Assert.Equal("Accounting.Profit.PeriodTooLong", (await Profit(e, Dec1.AddDays(-732), Dec1)).Error.Code);
        Assert.Equal(ProfitCapabilities.ViewProfit, "catalog.cost.view");
    }

    [Fact]
    public async Task The_profit_reader_gives_the_overview_the_periods_totals()
    {
        await using var e = await StartAsync();
        e.Sales.Sale(Dec1, total: 114m, tax: 14m, cost: 60m);
        await Expense(e, Dec2, 15m);

        var summary = await e.InScope(sp => sp.GetRequiredService<IProfitReader>().GetProfitAsync(Dec1, Dec2));

        Assert.Equal((100m, 60m, 40m, 15m, 25m), (summary!.NetSales, summary.CostOfSales, summary.GrossProfit, summary.Expenses, summary.NetProfit));
    }

    [Fact]
    public async Task The_workbook_has_the_four_sheets_with_the_periods_figures()
    {
        await using var e = await StartAsync();
        e.Sales.Sale(Dec1, total: 114m, tax: 14m, cost: 60m);
        await Expense(e, Dec1, 25m);
        var acme = e.Suppliers.Add("S-1", "Acme");
        Assert.True((await e.InScope(sp => sp.GetRequiredService<SupplierAccountCommandsHandler>()
            .HandleAsync(new PaySupplierCommand(acme, 80m, AccountingPaymentMethodContract.BankTransfer, "transfer 9")))).IsSuccess);

        var bytes = await e.InScope(sp => sp.GetRequiredService<ExportAccountsWorkbookCommandHandler>().HandleAsync(new ExportAccountsWorkbookCommand(Dec1, new DateOnly(2026, 12, 10))));

        Assert.True(bytes.IsSuccess, bytes.IsFailure ? bytes.Error.Description : null);
        using var zip = new ZipArchive(new MemoryStream(bytes.Value), ZipArchiveMode.Read);
        XNamespace main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        XDocument Part(string name) { using var s = zip.GetEntry(name)!.Open(); return XDocument.Load(s); }
        Assert.Equal(4, Part("xl/workbook.xml").Descendants(main + "sheet").Count());

        string Text(XElement row) => string.Join("|", row.Elements(main + "c").Select(c => c.Value));
        var sales = Part("xl/worksheets/sheet1.xml").Descendants(main + "row").Select(Text).ToList();
        Assert.Equal(3, sales.Count);                                      // header, 1 Dec, total
        Assert.EndsWith("|1|114|14|0|100|60|40", sales[1]);
        var expenses = Part("xl/worksheets/sheet2.xml").Descendants(main + "row").Select(Text).ToList();
        Assert.Contains("|25|", expenses[1]);
        var payments = Part("xl/worksheets/sheet3.xml").Descendants(main + "row").Select(Text).ToList();
        Assert.Contains("|S-1|Acme|80|", payments[1]);
        Assert.Contains("transfer 9", payments[1]);
        var profit = Part("xl/worksheets/sheet4.xml").Descendants(main + "row").Select(Text).ToList();
        Assert.Equal("2026-12|100|60|40|25|15", profit[1]);
    }
}
