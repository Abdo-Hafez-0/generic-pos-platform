using Platform.Application.Abstractions.Authorization;
using Customers.Contracts.Interfaces;
using Inventory.Contracts.Interfaces;
using Platform.Core.Results;
using Purchasing.Contracts.Interfaces;
using Reporting.Domain.Calculations;
using Reporting.Domain.ValueObjects;
using Sales.Contracts.Interfaces;
using Sales.Contracts.Models;
using Suppliers.Contracts.Interfaces;

namespace Reporting.Application.DTOs
{
    /// <summary>One day's sales; MISS-10c: the refunds given that day and the takings kept.</summary>
    public sealed record DailySalesDto(DateOnly Date, int SaleCount, decimal Total, decimal Refunds = 0m)
    {
        public decimal Net => Total - Refunds;
    }

    /// <summary>The period's sales; MISS-10c: the refunds given in the period (on the day they were given) and the takings kept.</summary>
    public sealed record SalesReportDto(
        DateTime From, DateTime To, int SaleCount, decimal GrandTotal, decimal AverageSale, IReadOnlyList<DailySalesDto> Days, bool IsTruncated,
        decimal RefundTotal = 0m)
    {
        public decimal NetTotal => GrandTotal - RefundTotal;

        /// <summary>MISS-12c: the customer accounts module is installed - the overview shows the three lines below.</summary>
        public bool HasAccounts { get; init; }

        /// <summary>MISS-12c: put on customers' accounts by sales in the range, less what returns gave back to accounts.</summary>
        public decimal SoldOnAccount { get; init; }

        /// <summary>MISS-12c: received for customers' accounts in the range (payments, deposits) less what was paid back out of them.</summary>
        public decimal AccountPayments { get; init; }

        /// <summary>MISS-12c (owner's formula): the money that came in - net takings, less what was sold on account, plus the payments on accounts.</summary>
        public decimal MoneyTaken => NetTotal - SoldOnAccount + AccountPayments;
    }

    public sealed record InventorySnapshotDto(int StockItemCount, int ProductCount, decimal TotalOnHand, int OutOfStockCount);

    public sealed record PurchasingOverviewDto(
        int TotalOrders, int Draft, int Submitted, int Received, int Cancelled, decimal ReceivedValue, decimal OpenValue);

    public sealed record PartySummaryDto(int Total, int Active, int Inactive);

    /// <summary>One section of the overview: available with data, or unavailable/failed with the reason.</summary>
    public sealed record OverviewSection<T>(bool IsAvailable, T? Data, string? ErrorCode, string? Message)
    {
        public static OverviewSection<T> From(Result<T> result)
            => result.IsSuccess
                ? new(true, result.Value, null, null)
                : new(false, default, result.Error.Code, result.Error.Description);
    }

    public sealed record BusinessOverviewDto(
        DateTime From,
        DateTime To,
        OverviewSection<SalesReportDto> Sales,
        OverviewSection<InventorySnapshotDto> Inventory,
        OverviewSection<PurchasingOverviewDto> Purchasing,
        OverviewSection<PartySummaryDto> Customers,
        OverviewSection<PartySummaryDto> Suppliers)
    {
        /// <summary>MISS-13d: the Profit card - null when it is not shown (the user may not see costs).</summary>
        public OverviewSection<Accounting.Contracts.Models.ProfitSummary>? Profit { get; init; }
    }
}

namespace Reporting.Application
{
    /// <summary>Shared error for a report whose source module is not installed (an optional dependency, not a fault).</summary>
    public static class ReportingErrors
    {
        public const string SourceUnavailable = "Reporting.Source.Unavailable";

        public static Error Unavailable(string module)
            => Error.Conflict(SourceUnavailable, $"The {module} module is not installed, so this report is unavailable.");
    }
}

namespace Reporting.Application.Queries
{
    using Reporting.Application.DTOs;

    /// <summary>
    /// Completed sales in a range, from Sales.Contracts. FIX-12: EVERY sale completed in the range is read (Sales' ranged query; no
    /// 2000-sale scan window any more, so IsTruncated is always false), and the daily breakdown uses the shop's local calendar days (the time
    /// zone of the computer, from TimeProvider) instead of UTC dates.
    /// </summary>
    public sealed record GetSalesReportQuery(DateTime From, DateTime To);

    public sealed class GetSalesReportQueryHandler(IAuthorizationService authorization, ISalesReader? salesReader = null, TimeProvider? clock = null,
        CustomerAccounts.Contracts.Interfaces.ICustomerAccountReader? accounts = null)
    {
        public async Task<Result<SalesReportDto>> HandleAsync(GetSalesReportQuery query, CancellationToken cancellationToken = default)
        {
            var allowed = await authorization.AuthorizeAsync(Reporting.Application.Security.ReportingCapabilities.ViewReports, cancellationToken);
            if (allowed.IsFailure) return Result.Failure<SalesReportDto>(allowed.Error);

            var range = DateRange.Create(query.From, query.To);
            if (range.IsFailure) return Result.Failure<SalesReportDto>(range.Error);
            if (salesReader is null) return Result.Failure<SalesReportDto>(ReportingErrors.Unavailable("Sales"));

            var completed = await salesReader.GetCompletedBetweenAsync(range.Value.From, range.Value.To, cancellationToken);

            var refunds = await salesReader.GetRefundsBetweenAsync(range.Value.From, range.Value.To, cancellationToken);   // MISS-10c

            var facts = completed.Select(s => new SaleFact(s.CompletedAt, s.GrandTotal));
            var figures = SalesCalculator.Calculate(facts, range.Value, (clock ?? TimeProvider.System).LocalTimeZone,
                refunds.Select(r => new RefundFact(r.ProcessedAtUtc, r.Amount)));

            // MISS-12c: sales on account apart from the money taken (the till's snapshots in Sales; the payments from the accounts module)
            var money = accounts is null ? null : await accounts.GetMoneyBetweenAsync(range.Value.From, range.Value.To, cancellationToken);
            return Result.Success(new SalesReportDto(
                range.Value.From, range.Value.To, figures.SaleCount, figures.GrandTotal, figures.AverageSale,
                figures.Days.Select(d => new DailySalesDto(d.Date, d.SaleCount, d.Total, d.Refunds)).ToList(), IsTruncated: false, figures.RefundTotal)
            {
                HasAccounts = accounts is not null,
                SoldOnAccount = accounts is null ? 0m : completed.Sum(s => s.OnAccount) - refunds.Sum(r => r.ToAccount),   // without the module: money taken = net takings
                AccountPayments = money?.Net ?? 0m,
            });
        }
    }

    public sealed record GetInventorySnapshotQuery;

    public sealed class GetInventorySnapshotQueryHandler(IAuthorizationService authorization, IInventoryReader? inventoryReader = null)
    {
        public async Task<Result<InventorySnapshotDto>> HandleAsync(GetInventorySnapshotQuery query, CancellationToken cancellationToken = default)
        {
            var allowed = await authorization.AuthorizeAsync(Reporting.Application.Security.ReportingCapabilities.ViewReports, cancellationToken);
            if (allowed.IsFailure) return Result.Failure<InventorySnapshotDto>(allowed.Error);

            if (inventoryReader is null) return Result.Failure<InventorySnapshotDto>(ReportingErrors.Unavailable("Inventory"));

            var levels = await inventoryReader.GetAllStockLevelsAsync(cancellationToken);
            var figures = StockCalculator.Calculate(levels.Select(l => new StockFact(l.CatalogProductId, l.OnHand)));
            return Result.Success(new InventorySnapshotDto(figures.StockItemCount, figures.ProductCount, figures.TotalOnHand, figures.OutOfStockCount));
        }
    }

    public sealed record GetPurchasingOverviewQuery;

    public sealed class GetPurchasingOverviewQueryHandler(IAuthorizationService authorization, IPurchaseOrderReader? purchaseOrderReader = null)
    {
        public async Task<Result<PurchasingOverviewDto>> HandleAsync(GetPurchasingOverviewQuery query, CancellationToken cancellationToken = default)
        {
            var allowed = await authorization.AuthorizeAsync(Reporting.Application.Security.ReportingCapabilities.ViewReports, cancellationToken);
            if (allowed.IsFailure) return Result.Failure<PurchasingOverviewDto>(allowed.Error);

            if (purchaseOrderReader is null) return Result.Failure<PurchasingOverviewDto>(ReportingErrors.Unavailable("Purchasing"));

            var s = await purchaseOrderReader.GetSummaryAsync(cancellationToken);
            // FIX-09: a partly received order still awaits goods; an order closed short is finished like a received one
            return Result.Success(new PurchasingOverviewDto(
                s.TotalOrders, s.Draft, s.Submitted + s.PartiallyReceived, s.Received + s.Closed, s.Cancelled, s.ReceivedValue, s.OpenValue));
        }
    }

    public sealed record GetCustomerSummaryQuery;

    public sealed class GetCustomerSummaryQueryHandler(IAuthorizationService authorization, ICustomerReader? customerReader = null)
    {
        public async Task<Result<PartySummaryDto>> HandleAsync(GetCustomerSummaryQuery query, CancellationToken cancellationToken = default)
        {
            var allowed = await authorization.AuthorizeAsync(Reporting.Application.Security.ReportingCapabilities.ViewReports, cancellationToken);
            if (allowed.IsFailure) return Result.Failure<PartySummaryDto>(allowed.Error);

            if (customerReader is null) return Result.Failure<PartySummaryDto>(ReportingErrors.Unavailable("Customers"));

            var s = await customerReader.GetSummaryAsync(cancellationToken);
            return Result.Success(new PartySummaryDto(s.Total, s.Active, s.Inactive));
        }
    }

    public sealed record GetSupplierSummaryQuery;

    public sealed class GetSupplierSummaryQueryHandler(IAuthorizationService authorization, ISupplierReader? supplierReader = null)
    {
        public async Task<Result<PartySummaryDto>> HandleAsync(GetSupplierSummaryQuery query, CancellationToken cancellationToken = default)
        {
            var allowed = await authorization.AuthorizeAsync(Reporting.Application.Security.ReportingCapabilities.ViewReports, cancellationToken);
            if (allowed.IsFailure) return Result.Failure<PartySummaryDto>(allowed.Error);

            if (supplierReader is null) return Result.Failure<PartySummaryDto>(ReportingErrors.Unavailable("Suppliers"));

            var s = await supplierReader.GetSummaryAsync(cancellationToken);
            return Result.Success(new PartySummaryDto(s.Total, s.Active, s.Inactive));
        }
    }

    /// <summary>
    /// MISS-13d (owner, 2026-12-12): the profit of the overview's period - only for those who may see costs (null: no card). The period's
    /// UTC bounds are turned back into the shop's calendar days (the computer's time zone).
    /// </summary>
    public sealed class GetProfitCardQueryHandler(IAuthorizationService authorization, Accounting.Contracts.Interfaces.IProfitReader? profit = null, TimeProvider? clock = null,
        IUnattendedWorkGate? package = null)
    {
        public const string SeeCosts = "catalog.cost.view";

        public async Task<OverviewSection<Accounting.Contracts.Models.ProfitSummary>?> HandleAsync(DateTime fromUtc, DateTime toUtc, CancellationToken cancellationToken = default)
        {
            if (!await authorization.IsAllowedAsync(SeeCosts, cancellationToken)) return null;
            if (package?.IsLeftOut("accounting") == true) return null;   // MISS-18b: profit comes with a larger package
            if (profit is null) return OverviewSection<Accounting.Contracts.Models.ProfitSummary>.From(Result.Failure<Accounting.Contracts.Models.ProfitSummary>(ReportingErrors.Unavailable("Accounting")));

            var zone = (clock ?? TimeProvider.System).LocalTimeZone;
            DateOnly Day(DateTime utc) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), zone));
            var summary = await profit.GetProfitAsync(Day(fromUtc), Day(toUtc), cancellationToken);
            return OverviewSection<Accounting.Contracts.Models.ProfitSummary>.From(summary is null
                ? Result.Failure<Accounting.Contracts.Models.ProfitSummary>(ReportingErrors.Unavailable("Sales"))
                : Result.Success(summary));
        }
    }

    /// <summary>All reports at once. Each section succeeds or fails on its own; only an invalid range fails the whole overview.</summary>
    public sealed record GetBusinessOverviewQuery(DateTime From, DateTime To);

    public sealed class GetBusinessOverviewQueryHandler(
        GetSalesReportQueryHandler sales,
        GetInventorySnapshotQueryHandler inventory,
        GetPurchasingOverviewQueryHandler purchasing,
        GetCustomerSummaryQueryHandler customers,
        GetSupplierSummaryQueryHandler suppliers,
        IAuthorizationService authorization,
        GetProfitCardQueryHandler? profit = null)
    {
        public async Task<Result<BusinessOverviewDto>> HandleAsync(GetBusinessOverviewQuery query, CancellationToken cancellationToken = default)
        {
            var allowed = await authorization.AuthorizeAsync(Reporting.Application.Security.ReportingCapabilities.ViewReports, cancellationToken);
            if (allowed.IsFailure) return Result.Failure<BusinessOverviewDto>(allowed.Error);

            var range = DateRange.Create(query.From, query.To);
            if (range.IsFailure) return Result.Failure<BusinessOverviewDto>(range.Error);

            return Result.Success(new BusinessOverviewDto(
                range.Value.From,
                range.Value.To,
                OverviewSection<SalesReportDto>.From(await sales.HandleAsync(new GetSalesReportQuery(query.From, query.To), cancellationToken)),
                OverviewSection<InventorySnapshotDto>.From(await inventory.HandleAsync(new GetInventorySnapshotQuery(), cancellationToken)),
                OverviewSection<PurchasingOverviewDto>.From(await purchasing.HandleAsync(new GetPurchasingOverviewQuery(), cancellationToken)),
                OverviewSection<PartySummaryDto>.From(await customers.HandleAsync(new GetCustomerSummaryQuery(), cancellationToken)),
                OverviewSection<PartySummaryDto>.From(await suppliers.HandleAsync(new GetSupplierSummaryQuery(), cancellationToken)))
            {
                Profit = profit is null ? null : await profit.HandleAsync(range.Value.From, range.Value.To, cancellationToken),   // MISS-13d
            });
        }
    }
}
