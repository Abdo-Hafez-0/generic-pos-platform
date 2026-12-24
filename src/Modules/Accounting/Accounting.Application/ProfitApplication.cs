using Platform.Application.Abstractions.Authorization;

namespace Accounting.Application.Security
{
    /// <summary>
    /// MISS-13d (owner, 2026-12-12): profit is shown to those who may see costs - the catalog's existing "see costs" permission (its code, so
    /// this module needs no reference to Catalog).
    /// </summary>
    public static class ProfitCapabilities
    {
        public const string ViewProfit = "catalog.cost.view";

        /// <summary>
        /// MISS-18b: may this person see profit now? The see-costs permission belongs to the catalog, so it says nothing about this module being
        /// in the shop's package: the gate does. Expenses and supplier accounts already entered stay readable on their own screens.
        /// </summary>
        internal static async Task<Platform.Core.Results.Result> AuthorizeAsync(IAuthorizationService authorization, IUnattendedWorkGate? package, CancellationToken cancellationToken)
        {
            var allowed = await authorization.AuthorizeAsync(ViewProfit, cancellationToken);
            if (allowed.IsFailure) return allowed;
            return package?.IsLeftOut(AccountingCapabilities.Module) == true
                ? SecurityErrors.NotInPackage("Profit is not in the shop's package. The License screen shows what the package includes.")
                : allowed;
        }
    }
}

namespace Accounting.Application.Models
{
    /// <summary>
    /// One day (or month) of profit: sales with tax, the tax in them, refunds (with tax) and their tax, net sales (without tax, less refunds),
    /// the cost of what was sold (less returns to stock), gross profit, expenses, net profit.
    /// </summary>
    public sealed record ProfitLine(
        DateOnly Day, int SaleCount, decimal Sales, decimal SalesTax, decimal Refunds, decimal RefundsTax, decimal CostOfSales, decimal Expenses,
        int LinesWithoutCost, decimal CostFromTodaysPrice)
    {
        public decimal NetSales => Sales - SalesTax - (Refunds - RefundsTax);
        public decimal GrossProfit => NetSales - CostOfSales;
        public decimal NetProfit => GrossProfit - Expenses;
    }

    /// <summary>The profit of a period: each day, each month (Day = the 1st), the whole period.</summary>
    public sealed record ProfitReport(DateOnly From, DateOnly To, IReadOnlyList<ProfitLine> Days, IReadOnlyList<ProfitLine> Months, ProfitLine Total);
}

namespace Accounting.Application.Queries
{
    using Accounting.Application.Models;
    using Accounting.Application.Repositories;
    using Accounting.Application.Security;
    using Platform.Core.Results;
    using Sales.Contracts.Interfaces;

    /// <summary>
    /// MISS-13d: works out the profit of the shop's days <paramref name="From"/> to <paramref name="To"/> (both included). Sales, refunds and the
    /// cost of what was sold are counted on the shop's calendar day they happened (the computer's time zone); expenses on the day they are for.
    /// </summary>
    public sealed class ProfitCalculator(IExpenseRepository expenses, ISalesReader? sales = null, TimeProvider? timeProvider = null)
    {
        /// <summary>The longest period worked out at once: two years and a day.</summary>
        public const int MaxDays = 732;

        public bool HasSales => sales is not null;

        internal async Task<Result<ProfitReport>> ExecuteAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
        {
            if (to < from)
                return Result.Failure<ProfitReport>(Error.Validation("Accounting.Profit.PeriodInvalid", "The last day must not be before the first."));
            if (to.DayNumber - from.DayNumber >= MaxDays)
                return Result.Failure<ProfitReport>(Error.Validation("Accounting.Profit.PeriodTooLong", "Choose a period of at most two years."));
            if (sales is null)
                return Result.Failure<ProfitReport>(Error.Conflict("Accounting.Profit.SalesUnavailable", "Profit needs the sales module, which is not installed."));

            var zone = (timeProvider ?? TimeProvider.System).LocalTimeZone;
            var fromUtc = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(from.ToDateTime(TimeOnly.MinValue), DateTimeKind.Unspecified), zone);
            var toUtc = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(to.AddDays(1).ToDateTime(TimeOnly.MinValue), DateTimeKind.Unspecified), zone).AddTicks(-1);
            DateOnly Day(DateTime utc) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), zone));

            var sold = await sales.GetCompletedBetweenAsync(fromUtc, toUtc, cancellationToken);
            var refunds = await sales.GetRefundsBetweenAsync(fromUtc, toUtc, cancellationToken);
            var costs = await sales.GetCostOfSalesBetweenAsync(fromUtc, toUtc, cancellationToken);
            var spent = await expenses.ListAsync(from, to, null, includeCancelled: false, cancellationToken);

            var days = new Dictionary<DateOnly, ProfitLine>();
            ProfitLine Of(DateOnly day) => days.TryGetValue(day, out var line) ? line : new ProfitLine(day, 0, 0m, 0m, 0m, 0m, 0m, 0m, 0, 0m);
            void Put(ProfitLine line) => days[line.Day] = line;

            foreach (var s in sold) { var l = Of(Day(s.CompletedAt)); Put(l with { SaleCount = l.SaleCount + 1, Sales = l.Sales + s.GrandTotal, SalesTax = l.SalesTax + s.TaxTotal }); }
            foreach (var r in refunds) { var l = Of(Day(r.ProcessedAtUtc)); Put(l with { Refunds = l.Refunds + r.Amount, RefundsTax = l.RefundsTax + r.TaxIncluded }); }
            foreach (var c in costs)
            {
                var l = Of(Day(c.AtUtc));
                var sign = c.IsReturn ? -1m : 1m;   // a return to stock gives its cost back
                Put(l with
                {
                    CostOfSales = l.CostOfSales + sign * c.Cost,
                    CostFromTodaysPrice = l.CostFromTodaysPrice + sign * c.CostFromTodaysPrice,
                    LinesWithoutCost = l.LinesWithoutCost + (c.IsReturn ? 0 : c.LinesWithoutCost),
                });
            }
            foreach (var e in spent) { var l = Of(e.SpentOn); Put(l with { Expenses = l.Expenses + e.Amount }); }

            var list = days.Values.Where(d => d.Day >= from && d.Day <= to).OrderBy(d => d.Day).ToList();
            var months = list.GroupBy(d => new DateOnly(d.Day.Year, d.Day.Month, 1)).Select(g => Sum(g.Key, g)).ToList();
            return Result.Success(new ProfitReport(from, to, list, months, Sum(from, list)));
        }

        private static ProfitLine Sum(DateOnly day, IEnumerable<ProfitLine> lines)
        {
            var all = lines.ToList();
            return new ProfitLine(day, all.Sum(l => l.SaleCount), all.Sum(l => l.Sales), all.Sum(l => l.SalesTax), all.Sum(l => l.Refunds), all.Sum(l => l.RefundsTax),
                all.Sum(l => l.CostOfSales), all.Sum(l => l.Expenses), all.Sum(l => l.LinesWithoutCost), all.Sum(l => l.CostFromTodaysPrice));
        }
    }

    /// <summary>The Profit screen's report (by day and by month) - for those who may see costs.</summary>
    public sealed record GetProfitQuery(DateOnly From, DateOnly To);

    public sealed class GetProfitQueryHandler(ProfitCalculator calculator, IAuthorizationService authorization, IUnattendedWorkGate? package = null)
    {
        public async Task<Result<ProfitReport>> HandleAsync(GetProfitQuery query, CancellationToken cancellationToken = default)
        {
            var allowed = await ProfitCapabilities.AuthorizeAsync(authorization, package, cancellationToken);
            if (allowed.IsFailure) return Result.Failure<ProfitReport>(allowed.Error);
            return await calculator.ExecuteAsync(query.From, query.To, cancellationToken);
        }
    }
}

namespace Accounting.Application.Commands
{
    using System.Globalization;
    using Accounting.Application.Queries;
    using Accounting.Application.Repositories;
    using Accounting.Application.Resources;
    using Accounting.Application.Security;
    using Accounting.Domain.Enums;
    using Platform.Application.Abstractions.Auditing;
    using Platform.Application.Export;
    using Platform.Core.Results;
    using Suppliers.Contracts.Interfaces;

    /// <summary>
    /// MISS-13d (owner, 2026-12-12: one Excel workbook for the shop's accountant): the period's workbook - sales by day, the expenses, the
    /// supplier payments, profit by month - in the language the app shows. Returns the file's bytes; the screen saves them where the user chose.
    /// </summary>
    public sealed record ExportAccountsWorkbookCommand(DateOnly From, DateOnly To);

    public sealed class ExportAccountsWorkbookCommandHandler(
        ProfitCalculator calculator,
        IExpenseRepository expenses,
        ISupplierAccountRepository supplierAccounts,
        IAuthorizationService authorization,
        ISupplierReader? suppliers = null,
        IBusinessEventSink? businessEvents = null,
        TimeProvider? timeProvider = null,
        IUnattendedWorkGate? package = null)
    {
        public async Task<Result<byte[]>> HandleAsync(ExportAccountsWorkbookCommand command, CancellationToken cancellationToken = default)
        {
            var allowed = await ProfitCapabilities.AuthorizeAsync(authorization, package, cancellationToken);
            if (allowed.IsFailure) return Result.Failure<byte[]>(allowed.Error);

            var profit = await calculator.ExecuteAsync(command.From, command.To, cancellationToken);
            if (profit.IsFailure) return Result.Failure<byte[]>(profit.Error);

            var rtl = (ExportText.Culture ?? CultureInfo.CurrentUICulture).TextInfo.IsRightToLeft;
            var book = new XlsxWorkbook();
            static XlsxWorkbook.Money M(decimal value) => new(value);

            // 1. sales by day
            var salesSheet = book.AddSheet(ExportText.SalesSheet,
                [ExportText.Day, ExportText.SaleCount, ExportText.SalesWithTax, ExportText.Tax, ExportText.Refunds, ExportText.NetSales, ExportText.CostOfSales, ExportText.GrossProfit], rtl);
            foreach (var d in profit.Value.Days)
                book.AddRow(salesSheet, d.Day, d.SaleCount, M(d.Sales), M(d.SalesTax), M(d.Refunds), M(d.NetSales), M(d.CostOfSales), M(d.GrossProfit));
            var t = profit.Value.Total;
            book.AddRow(salesSheet, ExportText.Total, t.SaleCount, M(t.Sales), M(t.SalesTax), M(t.Refunds), M(t.NetSales), M(t.CostOfSales), M(t.GrossProfit));

            // 2. the expenses that count
            var categories = (await expenses.ListCategoriesAsync(cancellationToken)).ToDictionary(c => c.Id, c => c.Name);
            var expenseSheet = book.AddSheet(ExportText.ExpensesSheet, [ExportText.Day, ExportText.Number, ExportText.Category, ExportText.Amount, ExportText.PaidBy, ExportText.Note, ExportText.By], rtl);
            var spent = (await expenses.ListAsync(command.From, command.To, null, includeCancelled: false, cancellationToken)).OrderBy(e => e.SpentOn).ThenBy(e => e.RecordedAt).ToList();
            foreach (var e in spent)
                book.AddRow(expenseSheet, e.SpentOn, e.Number, categories.GetValueOrDefault(e.CategoryId, "?"), M(e.Amount), Method(e.Method), e.Note, e.RecordedBy);
            book.AddRow(expenseSheet, ExportText.Total, null, null, M(spent.Sum(e => e.Amount)));

            // 3. supplier payments
            var zone = (timeProvider ?? TimeProvider.System).LocalTimeZone;
            var fromUtc = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(command.From.ToDateTime(TimeOnly.MinValue), DateTimeKind.Unspecified), zone);
            var toUtc = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(command.To.AddDays(1).ToDateTime(TimeOnly.MinValue), DateTimeKind.Unspecified), zone);
            var payments = await supplierAccounts.GetPaymentsAsync(fromUtc, toUtc, cancellationToken);
            var names = suppliers is null || payments.Count == 0
                ? new Dictionary<Guid, (string Code, string Name)>()
                : (await suppliers.FindByIdsAsync(payments.Select(p => p.SupplierId).Distinct().ToList(), cancellationToken)).ToDictionary(s => s.SupplierId, s => (s.Code, s.Name));
            var paymentSheet = book.AddSheet(ExportText.PaymentsSheet, [ExportText.Day, ExportText.Number, ExportText.SupplierCode, ExportText.Supplier, ExportText.Amount, ExportText.PaidBy, ExportText.Note, ExportText.By], rtl);
            foreach (var (supplierId, entry) in payments)
            {
                var who = names.GetValueOrDefault(supplierId, (string.Empty, supplierId.ToString()));
                book.AddRow(paymentSheet, TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(entry.RecordedAt, DateTimeKind.Utc), zone), entry.PaymentNumber,
                    who.Item1, who.Item2, M(-entry.Amount), entry.Method is { } m ? Method(m) : null, entry.Note, entry.RecordedBy);
            }
            book.AddRow(paymentSheet, ExportText.Total, null, null, null, M(payments.Sum(p => -p.Entry.Amount)));

            // 4. profit by month
            var profitSheet = book.AddSheet(ExportText.ProfitSheet,
                [ExportText.Month, ExportText.NetSales, ExportText.CostOfSales, ExportText.GrossProfit, ExportText.Expenses, ExportText.NetProfit], rtl);
            foreach (var m in profit.Value.Months)
                book.AddRow(profitSheet, m.Day.ToString("yyyy-MM", CultureInfo.InvariantCulture), M(m.NetSales), M(m.CostOfSales), M(m.GrossProfit), M(m.Expenses), M(m.NetProfit));
            book.AddRow(profitSheet, ExportText.Total, M(t.NetSales), M(t.CostOfSales), M(t.GrossProfit), M(t.Expenses), M(t.NetProfit));
            if (t.LinesWithoutCost > 0)
                book.AddRow(profitSheet, string.Format(CultureInfo.CurrentCulture, ExportText.LinesWithoutCost, t.LinesWithoutCost));

            await businessEvents.TryRecordAsync(BusinessEvent.Create(AccountingCapabilities.Module, "accounting.workbook-exported", "accounts-workbook", null,
                $"The accounts workbook for {command.From:yyyy-MM-dd} to {command.To:yyyy-MM-dd} was exported."));
            return Result.Success(book.ToBytes());
        }

        private static string Method(AccountingPaymentMethod method) => method switch
        {
            AccountingPaymentMethod.Cash => ExportText.Cash,
            AccountingPaymentMethod.BankTransfer => ExportText.BankTransfer,
            _ => ExportText.Other,
        };
    }
}
