using Customers.Contracts.Interfaces;
using Customers.Contracts.Models;
using Inventory.Contracts.Interfaces;
using Inventory.Contracts.Models;
using Microsoft.Extensions.DependencyInjection;
using Purchasing.Contracts.Interfaces;
using Purchasing.Contracts.Models;
using Reporting.Application.Queries;
using Reporting.Contracts.Interfaces;
using Reporting.Infrastructure.DependencyInjection;
using Sales.Contracts.Interfaces;
using Sales.Contracts.Models;
using Suppliers.Contracts.Interfaces;
using Suppliers.Contracts.Models;

namespace Reporting.Tests.Application;

public sealed class ReportingApplicationTests
{
    private static readonly DateTime Jan1 = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Jan31 = new(2026, 1, 31, 23, 59, 59, DateTimeKind.Utc);

    // ------------------------------------------------------------------ stubs of the other modules' read contracts

    private sealed class StubSales(IReadOnlyList<SaleSummaryResult> sales, IReadOnlyList<RefundGivenResult>? refunds = null,
        IReadOnlyDictionary<Guid, decimal>? onAccount = null) : ISalesReader
    {
        public (DateTime From, DateTime To)? LastRange { get; private set; }

        public Task<SaleSummaryResult?> FindByIdAsync(Guid saleId, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<SaleSummaryResult>> GetRecentAsync(int limit = 50, CancellationToken cancellationToken = default)
            => throw new NotSupportedException("FIX-12: the report reads the completed sales of its range, not a recent list");

        // like the real reader: every COMPLETED sale in the inclusive range, no count limit
        public Task<IReadOnlyList<CompletedSaleResult>> GetCompletedBetweenAsync(DateTime fromUtc, DateTime toUtc, CancellationToken cancellationToken = default)
        {
            LastRange = (fromUtc, toUtc);
            return Task.FromResult<IReadOnlyList<CompletedSaleResult>>(sales
                .Where(x => x.Status == SaleStatusContract.Completed && x.CompletedAt is { } at && at >= fromUtc && at <= toUtc)
                .Select(x => new CompletedSaleResult(x.SaleId, x.CompletedAt!.Value, x.GrandTotal, 0m, onAccount?.GetValueOrDefault(x.SaleId) ?? 0m)).ToList());
        }

        public Task<ReturnableSaleResult?> GetReturnableAsync(Guid saleId, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<Guid>> FindCompletedByReceiptNumberAsync(string receiptNumber, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        // MISS-10c: like the real reader - the refunds given in the inclusive range
        public Task<IReadOnlyList<CostOfSalesEntry>> GetCostOfSalesBetweenAsync(DateTime fromUtc, DateTime toUtc, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<CostOfSalesEntry>>([]);
        public Task<IReadOnlyList<RefundGivenResult>> GetRefundsBetweenAsync(DateTime fromUtc, DateTime toUtc, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<RefundGivenResult>>((refunds ?? []).Where(r => r.ProcessedAtUtc >= fromUtc && r.ProcessedAtUtc <= toUtc).ToList());
    }

    /// <summary>The shop's time zone as the report sees it (FIX-12); tests never depend on the computer's own zone.</summary>
    private sealed class ZoneClock(TimeZoneInfo zone) : TimeProvider
    {
        public override TimeZoneInfo LocalTimeZone => zone;
    }

    private sealed class StubInventory(IReadOnlyList<StockLevelDto> levels) : IInventoryReader
    {
        public Task<StockLevelDto?> GetStockLevelAsync(Guid stockItemId, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<StockLevelDto?> GetStockLevelByProductAsync(Guid catalogProductId, Guid warehouseId, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<StockLevelDto>> GetAllStockLevelsAsync(CancellationToken cancellationToken = default) => Task.FromResult(levels);

        public Task<decimal> GetTotalOnHandAsync(Guid catalogProductId, CancellationToken cancellationToken = default) => Task.FromResult(0m);
        public Task<IReadOnlyList<WarehouseDto>> GetAllWarehousesAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class StubPurchasing(PurchaseSummaryResult summary) : IPurchaseOrderReader
    {
        public Task<PurchaseOrderResult?> GetAsync(Guid orderId, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<PurchaseOrderResult>> ListRecentAsync(int limit = 50, PurchaseOrderStatusContract? status = null, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public Task<PurchaseSummaryResult> GetSummaryAsync(CancellationToken cancellationToken = default) => Task.FromResult(summary);
    }

    private sealed class StubCustomers(CustomerSummaryResult summary) : ICustomerReader
    {
        public Task<IReadOnlyList<CustomerLookupResult>> SearchAsync(string text, int limit = 25, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<CustomerSummaryResult> GetSummaryAsync(CancellationToken cancellationToken = default) => Task.FromResult(summary);
    }

    private sealed class StubSuppliers(SupplierSummaryResult summary) : ISupplierReader
    {
        public Task<IReadOnlyList<SupplierLookupResult>> SearchAsync(string text, int limit = 25, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<SupplierSummaryResult> GetSummaryAsync(CancellationToken cancellationToken = default) => Task.FromResult(summary);
    }

    private static SaleSummaryResult Sale(SaleStatusContract status, decimal total, DateTime? completedAt, DateTime? createdAt = null)
        => new(Guid.NewGuid(), status, null, total, 1, createdAt ?? (completedAt ?? Jan1).AddMinutes(-5), completedAt);

    private static ServiceProvider Build(Action<IServiceCollection>? configure = null)
    {
        var services = new ServiceCollection();
        services.AddReportingCore();
        // These tests are about report content; the authorization boundary is covered in ReportingAuthorizationTests.
        services.AddSingleton<Platform.Application.Abstractions.Authorization.IAuthorizationService, global::Tests.Common.Security.AllowAllAuthorizationService>();
        services.AddSingleton<TimeProvider>(new ZoneClock(TimeZoneInfo.Utc));   // UTC days unless a test chooses a zone
        configure?.Invoke(services);
        return services.BuildServiceProvider();
    }

    // ------------------------------------------------------------------ sales report

    [Fact]
    public async Task SalesReport_CountsOnlyCompletedSalesInsideTheRange()
    {
        var sales = new[]
        {
            Sale(SaleStatusContract.Completed, 10m, Jan1.AddDays(2)),
            Sale(SaleStatusContract.Completed, 30m, Jan1.AddDays(5)),
            Sale(SaleStatusContract.Cancelled, 500m, Jan1.AddDays(3)),
            Sale(SaleStatusContract.Draft, 500m, null),
            Sale(SaleStatusContract.Confirmed, 500m, null),
            Sale(SaleStatusContract.Completed, 999m, Jan1.AddDays(60))   // outside the range
        };
        await using var sp = Build(s => s.AddSingleton<ISalesReader>(new StubSales(sales)));

        var r = await sp.GetRequiredService<GetSalesReportQueryHandler>().HandleAsync(new GetSalesReportQuery(Jan1, Jan31));

        Assert.True(r.IsSuccess, r.IsFailure ? r.Error.ToString() : null);
        Assert.Equal(2, r.Value.SaleCount);
        Assert.Equal(40m, r.Value.GrandTotal);
        Assert.Equal(20m, r.Value.AverageSale);
        Assert.Equal(31, r.Value.Days.Count);
        Assert.False(r.Value.IsTruncated);
    }

    [Fact]
    public async Task SalesReport_RejectsABadRange_BeforeTouchingSales()
    {
        await using var sp = Build();
        var handler = sp.GetRequiredService<GetSalesReportQueryHandler>();

        Assert.Equal("Reporting.Range.Invalid", (await handler.HandleAsync(new GetSalesReportQuery(Jan31, Jan1))).Error.Code);
        Assert.Equal("Reporting.Range.TooLong", (await handler.HandleAsync(new GetSalesReportQuery(Jan1, Jan1.AddDays(400)))).Error.Code);
    }

    [Fact]
    public async Task SalesReport_WithoutTheSalesModule_IsUnavailable()
    {
        await using var sp = Build();

        var r = await sp.GetRequiredService<GetSalesReportQueryHandler>().HandleAsync(new GetSalesReportQuery(Jan1, Jan31));

        Assert.True(r.IsFailure);
        Assert.Equal("Reporting.Source.Unavailable", r.Error.Code);
    }

    [Fact]
    public async Task SalesReport_reads_every_sale_completed_in_the_range_however_many()
    {
        // FIX-12: the earlier report scanned the 2000 most recent sales and could stop short; now nothing is left out
        var sales = Enumerable.Range(0, 5000).Select(i => Sale(SaleStatusContract.Completed, 1m, Jan1.AddDays(10).AddSeconds(i))).ToList();
        var stub = new StubSales(sales);
        await using var sp = Build(s => s.AddSingleton<ISalesReader>(stub));

        var r = await sp.GetRequiredService<GetSalesReportQueryHandler>().HandleAsync(new GetSalesReportQuery(Jan1, Jan31));

        Assert.Equal((5000, 5000m, false), (r.Value.SaleCount, r.Value.GrandTotal, r.Value.IsTruncated));
        Assert.Equal((Jan1, Jan31), stub.LastRange);
    }

    [Fact]
    public async Task SalesReport_counts_a_sale_on_the_shops_local_day_not_the_UTC_day()
    {
        // a shop at UTC+2: a sale at 23:30 UTC on 1 January was made at 01:30 on 2 January there
        var cairo = TimeZoneInfo.CreateCustomTimeZone("Test+2", TimeSpan.FromHours(2), "Test+2", "Test+2");
        var localJan1 = new DateTime(2026, 1, 1, 0, 0, 0) - TimeSpan.FromHours(2);   // the shop's 1 January starts at 22:00 UTC the day before
        var localJan3End = new DateTime(2026, 1, 4, 0, 0, 0) - TimeSpan.FromHours(2) - TimeSpan.FromTicks(1);
        var sales = new[]
        {
            Sale(SaleStatusContract.Completed, 10m, new DateTime(2026, 1, 1, 23, 30, 0, DateTimeKind.Utc)),   // local 2 January 01:30
            Sale(SaleStatusContract.Completed, 5m, new DateTime(2025, 12, 31, 22, 15, 0, DateTimeKind.Utc)),  // local 1 January 00:15
        };
        await using var sp = Build(s =>
        {
            s.AddSingleton<ISalesReader>(new StubSales(sales));
            s.AddSingleton<TimeProvider>(new ZoneClock(cairo));
        });

        var r = await sp.GetRequiredService<GetSalesReportQueryHandler>().HandleAsync(
            new GetSalesReportQuery(DateTime.SpecifyKind(localJan1, DateTimeKind.Utc), DateTime.SpecifyKind(localJan3End, DateTimeKind.Utc)));

        Assert.Equal([new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 2), new DateOnly(2026, 1, 3)], r.Value.Days.Select(d => d.Date).ToArray());
        Assert.Equal([5m, 10m, 0m], r.Value.Days.Select(d => d.Total).ToArray());
        Assert.Equal(15m, r.Value.GrandTotal);
    }

    [Fact]
    public async Task SalesReport_takes_off_the_refunds_given_in_the_range_on_their_own_day()
    {
        // MISS-10c
        var sales = new[] { Sale(SaleStatusContract.Completed, 12m, Jan1.AddDays(1)) };
        var refunds = new[]
        {
            new RefundGivenResult(Guid.NewGuid(), Guid.NewGuid(), Jan1.AddDays(2), 2.5m),
            new RefundGivenResult(Guid.NewGuid(), Guid.NewGuid(), Jan31.AddDays(2), 99m),   // after the range
        };
        await using var sp = Build(s => s.AddSingleton<ISalesReader>(new StubSales(sales, refunds)));

        var r = await sp.GetRequiredService<GetSalesReportQueryHandler>().HandleAsync(new GetSalesReportQuery(Jan1, Jan31));

        Assert.Equal((12m, 2.5m, 9.5m), (r.Value.GrandTotal, r.Value.RefundTotal, r.Value.NetTotal));
        Assert.Equal(2.5m, r.Value.Days.Single(d => d.Date == DateOnly.FromDateTime(Jan1.AddDays(2))).Refunds);
    }

    /// <summary>MISS-12c: the accounts module as the report sees it - the money through all accounts in a range.</summary>
    private sealed class StubAccounts(decimal received, decimal paidOut) : CustomerAccounts.Contracts.Interfaces.ICustomerAccountReader
    {
        public Task<CustomerAccounts.Contracts.Models.AccountMoneyTotals> GetMoneyBetweenAsync(DateTime from, DateTime to, CancellationToken cancellationToken = default)
            => Task.FromResult(new CustomerAccounts.Contracts.Models.AccountMoneyTotals(received, paidOut));

        public Task<CustomerAccounts.Contracts.Models.CustomerAccountResult> GetAccountAsync(Guid customerId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<CustomerAccounts.Contracts.Models.CustomerAccountResult>> GetAccountsAsync(IReadOnlyCollection<Guid>? customerIds = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<CustomerAccounts.Contracts.Models.AccountStatementResult> GetStatementAsync(Guid customerId, DateTime from, DateTime to, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<decimal> GetReturnAccountPartAsync(Guid customerId, Guid saleId, decimal refundAmount, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    [Fact]
    public async Task SalesReport_shows_sales_on_account_apart_from_the_money_taken()
    {
        // MISS-12c (owner's formula): money taken = net takings - sold on account + payments on accounts
        var onAccount = Sale(SaleStatusContract.Completed, 40m, Jan1.AddDays(1));
        var sales = new[] { onAccount, Sale(SaleStatusContract.Completed, 60m, Jan1.AddDays(2)) };
        var refunds = new[] { new RefundGivenResult(Guid.NewGuid(), onAccount.SaleId, Jan1.AddDays(3), 10m, ToAccount: 10m) };
        await using var sp = Build(s =>
        {
            s.AddSingleton<ISalesReader>(new StubSales(sales, refunds, new Dictionary<Guid, decimal> { [onAccount.SaleId] = 40m }));
            s.AddSingleton<CustomerAccounts.Contracts.Interfaces.ICustomerAccountReader>(new StubAccounts(received: 25m, paidOut: 5m));
        });

        var r = (await sp.GetRequiredService<GetSalesReportQueryHandler>().HandleAsync(new GetSalesReportQuery(Jan1, Jan31))).Value;

        Assert.Equal((90m, 30m, 20m, 80m), (r.NetTotal, r.SoldOnAccount, r.AccountPayments, r.MoneyTaken));
        Assert.True(r.HasAccounts);

        await using var without = Build(s => s.AddSingleton<ISalesReader>(new StubSales(sales, refunds)));
        var plain = (await without.GetRequiredService<GetSalesReportQueryHandler>().HandleAsync(new GetSalesReportQuery(Jan1, Jan31))).Value;
        Assert.False(plain.HasAccounts);
        Assert.Equal(plain.NetTotal, plain.MoneyTaken);
    }

    [Fact]
    public async Task SalesReport_follows_daylight_saving_when_grouping_days()
    {
        // a zone at UTC+1 in winter and UTC+2 in summer (last Sunday of March 01:00 UTC -> last Sunday of October 01:00 UTC)
        var rule = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(DateTime.MinValue.Date, DateTime.MaxValue.Date, TimeSpan.FromHours(1),
            TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 2, 0, 0), 3, 5, DayOfWeek.Sunday),
            TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 3, 0, 0), 10, 5, DayOfWeek.Sunday));
        var zone = TimeZoneInfo.CreateCustomTimeZone("Test+1/+2", TimeSpan.FromHours(1), "Test+1/+2", "Winter", "Summer", [rule]);
        var sales = new[]
        {
            Sale(SaleStatusContract.Completed, 7m, new DateTime(2026, 7, 1, 22, 30, 0, DateTimeKind.Utc)),   // summer: 00:30 on 2 July
            Sale(SaleStatusContract.Completed, 3m, new DateTime(2026, 1, 15, 22, 30, 0, DateTimeKind.Utc)),  // winter: 23:30 on 15 January
        };
        await using var sp = Build(s =>
        {
            s.AddSingleton<ISalesReader>(new StubSales(sales));
            s.AddSingleton<TimeProvider>(new ZoneClock(zone));
        });

        var summer = await sp.GetRequiredService<GetSalesReportQueryHandler>().HandleAsync(
            new GetSalesReportQuery(new DateTime(2026, 6, 30, 22, 0, 0, DateTimeKind.Utc), new DateTime(2026, 7, 2, 21, 59, 59, DateTimeKind.Utc)));
        var winter = await sp.GetRequiredService<GetSalesReportQueryHandler>().HandleAsync(
            new GetSalesReportQuery(new DateTime(2026, 1, 14, 23, 0, 0, DateTimeKind.Utc), new DateTime(2026, 1, 16, 22, 59, 59, DateTimeKind.Utc)));

        Assert.Equal([0m, 7m], summer.Value.Days.Select(d => d.Total).ToArray());          // 1 and 2 July
        Assert.Equal(new DateOnly(2026, 7, 2), summer.Value.Days[1].Date);
        Assert.Equal([3m, 0m], winter.Value.Days.Select(d => d.Total).ToArray());          // 15 and 16 January
        Assert.Equal(new DateOnly(2026, 1, 15), winter.Value.Days[0].Date);
    }

    // ------------------------------------------------------------------ the other reports

    [Fact]
    public async Task InventorySnapshot_SummarisesStockLevels()
    {
        var p1 = Guid.NewGuid();
        var p2 = Guid.NewGuid();
        var w = Guid.NewGuid();
        var levels = new[]
        {
            new StockLevelDto(Guid.NewGuid(), p1, w, null, 7m),
            new StockLevelDto(Guid.NewGuid(), p2, w, null, 0m)
        };
        await using var sp = Build(s => s.AddSingleton<IInventoryReader>(new StubInventory(levels)));

        var r = await sp.GetRequiredService<GetInventorySnapshotQueryHandler>().HandleAsync(new GetInventorySnapshotQuery());

        Assert.Equal(2, r.Value.StockItemCount);
        Assert.Equal(2, r.Value.ProductCount);
        Assert.Equal(7m, r.Value.TotalOnHand);
        Assert.Equal(1, r.Value.OutOfStockCount);
    }

    [Fact]
    public async Task PurchasingOverview_PassesTheSummaryThrough()
    {
        await using var sp = Build(s => s.AddSingleton<IPurchaseOrderReader>(new StubPurchasing(new PurchaseSummaryResult(10, 1, 2, 5, 2, 500m, 120m))));

        var r = await sp.GetRequiredService<GetPurchasingOverviewQueryHandler>().HandleAsync(new GetPurchasingOverviewQuery());

        Assert.Equal(10, r.Value.TotalOrders);
        Assert.Equal(5, r.Value.Received);
        Assert.Equal(500m, r.Value.ReceivedValue);
        Assert.Equal(120m, r.Value.OpenValue);
    }

    [Fact]
    public async Task PurchasingOverview_CountsPartlyReceivedAsAwaitingGoods_AndClosedShortAsDone()
    {
        // FIX-09: 10 orders = 1 draft, 2 placed + 1 partly received, 3 received + 1 closed short, 2 cancelled
        await using var sp = Build(s => s.AddSingleton<IPurchaseOrderReader>(new StubPurchasing(
            new PurchaseSummaryResult(10, 1, 2, 3, 2, 500m, 120m, PartiallyReceived: 1, Closed: 1))));

        var r = await sp.GetRequiredService<GetPurchasingOverviewQueryHandler>().HandleAsync(new GetPurchasingOverviewQuery());

        Assert.Equal((1, 3, 4, 2), (r.Value.Draft, r.Value.Submitted, r.Value.Received, r.Value.Cancelled));
        Assert.Equal(r.Value.TotalOrders, r.Value.Draft + r.Value.Submitted + r.Value.Received + r.Value.Cancelled);
    }

    [Fact]
    public async Task CustomerAndSupplierSummaries_PassTheCountsThrough()
    {
        await using var sp = Build(s =>
        {
            s.AddSingleton<ICustomerReader>(new StubCustomers(new CustomerSummaryResult(9, 7, 2)));
            s.AddSingleton<ISupplierReader>(new StubSuppliers(new SupplierSummaryResult(4, 3, 1)));
        });

        var customers = await sp.GetRequiredService<GetCustomerSummaryQueryHandler>().HandleAsync(new GetCustomerSummaryQuery());
        var suppliers = await sp.GetRequiredService<GetSupplierSummaryQueryHandler>().HandleAsync(new GetSupplierSummaryQuery());

        Assert.Equal((9, 7, 2), (customers.Value.Total, customers.Value.Active, customers.Value.Inactive));
        Assert.Equal((4, 3, 1), (suppliers.Value.Total, suppliers.Value.Active, suppliers.Value.Inactive));
    }

    [Fact]
    public async Task EachReport_IsUnavailable_WhenItsModuleIsNotInstalled()
    {
        await using var sp = Build();

        Assert.Equal("Reporting.Source.Unavailable", (await sp.GetRequiredService<GetInventorySnapshotQueryHandler>().HandleAsync(new GetInventorySnapshotQuery())).Error.Code);
        Assert.Equal("Reporting.Source.Unavailable", (await sp.GetRequiredService<GetPurchasingOverviewQueryHandler>().HandleAsync(new GetPurchasingOverviewQuery())).Error.Code);
        Assert.Equal("Reporting.Source.Unavailable", (await sp.GetRequiredService<GetCustomerSummaryQueryHandler>().HandleAsync(new GetCustomerSummaryQuery())).Error.Code);
        Assert.Equal("Reporting.Source.Unavailable", (await sp.GetRequiredService<GetSupplierSummaryQueryHandler>().HandleAsync(new GetSupplierSummaryQuery())).Error.Code);
    }

    // ------------------------------------------------------------------ overview

    [Fact]
    public async Task Overview_ReportsEverySectionIndependently_WhenSomeModulesAreMissing()
    {
        await using var sp = Build(s =>
        {
            s.AddSingleton<ICustomerReader>(new StubCustomers(new CustomerSummaryResult(2, 2, 0)));
            s.AddSingleton<ISalesReader>(new StubSales([Sale(SaleStatusContract.Completed, 12m, Jan1.AddDays(1))]));
        });

        var r = await sp.GetRequiredService<GetBusinessOverviewQueryHandler>().HandleAsync(new GetBusinessOverviewQuery(Jan1, Jan31));

        Assert.True(r.IsSuccess);
        Assert.True(r.Value.Sales.IsAvailable);
        Assert.Equal(12m, r.Value.Sales.Data!.GrandTotal);
        Assert.True(r.Value.Customers.IsAvailable);
        Assert.False(r.Value.Inventory.IsAvailable);
        Assert.False(r.Value.Purchasing.IsAvailable);
        Assert.False(r.Value.Suppliers.IsAvailable);
        Assert.Equal("Reporting.Source.Unavailable", r.Value.Inventory.ErrorCode);
        Assert.Contains("Inventory", r.Value.Inventory.Message);
    }

    [Fact]
    public async Task Overview_WithNoModulesAtAll_StillSucceeds_WithEverySectionUnavailable()
    {
        await using var sp = Build();

        var r = await sp.GetRequiredService<GetBusinessOverviewQueryHandler>().HandleAsync(new GetBusinessOverviewQuery(Jan1, Jan31));

        Assert.True(r.IsSuccess);
        Assert.All(new[] { r.Value.Sales.IsAvailable, r.Value.Inventory.IsAvailable, r.Value.Purchasing.IsAvailable, r.Value.Customers.IsAvailable, r.Value.Suppliers.IsAvailable }, Assert.False);
    }

    [Fact]
    public async Task Overview_WithABadRange_FailsAsAWhole()
    {
        await using var sp = Build();

        var r = await sp.GetRequiredService<GetBusinessOverviewQueryHandler>().HandleAsync(new GetBusinessOverviewQuery(Jan31, Jan1));

        Assert.Equal("Reporting.Range.Invalid", r.Error.Code);
    }

    // ------------------------------------------------------------------ contract

    [Fact]
    public async Task Contract_Provider_MapsOkUnavailableAndFailure()
    {
        await using var sp = Build(s => s.AddSingleton<ICustomerReader>(new StubCustomers(new CustomerSummaryResult(3, 2, 1))));
        var provider = sp.GetRequiredService<IReportProvider>();

        var ok = await provider.GetCustomerSummaryAsync();
        var unavailable = await provider.GetSupplierSummaryAsync();
        var failure = await provider.GetSalesReportAsync(Jan31, Jan1);

        Assert.True(ok.IsSuccess);
        Assert.Equal(3, ok.Data!.Total);
        Assert.False(unavailable.IsSuccess);
        Assert.True(unavailable.IsUnavailable);
        Assert.Equal("Reporting.Source.Unavailable", unavailable.ErrorCode);
        Assert.False(failure.IsSuccess);
        Assert.False(failure.IsUnavailable);
        Assert.Equal("Reporting.Range.Invalid", failure.ErrorCode);
    }

    [Fact]
    public async Task Contract_Provider_SalesReportCarriesTheDailyBreakdown()
    {
        var sales = new[] { Sale(SaleStatusContract.Completed, 25m, Jan1.AddDays(1).AddHours(4)) };
        await using var sp = Build(s => s.AddSingleton<ISalesReader>(new StubSales(sales)));

        var r = await sp.GetRequiredService<IReportProvider>().GetSalesReportAsync(Jan1, Jan1.AddDays(2));

        Assert.True(r.IsSuccess);
        Assert.Equal(3, r.Data!.Days.Count);
        Assert.Equal(25m, r.Data.Days[1].Total);
        Assert.Equal(1, r.Data.SaleCount);
    }

    [Fact]
    public async Task Contract_Provider_OverviewMapsEverySection()
    {
        await using var sp = Build(s =>
        {
            s.AddSingleton<IPurchaseOrderReader>(new StubPurchasing(new PurchaseSummaryResult(1, 1, 0, 0, 0, 0m, 9m)));
            s.AddSingleton<ISupplierReader>(new StubSuppliers(new SupplierSummaryResult(5, 4, 1)));
        });

        var o = await sp.GetRequiredService<IReportProvider>().GetBusinessOverviewAsync(Jan1, Jan31);

        Assert.Equal(9m, o.Purchasing.Data!.OpenValue);
        Assert.Equal(5, o.Suppliers.Data!.Total);
        Assert.True(o.Sales.IsUnavailable);
        Assert.True(o.Inventory.IsUnavailable);
        Assert.True(o.Customers.IsUnavailable);
    }

    [Fact]
    public async Task Contract_Provider_OverviewWithABadRange_FailsEverySection()
    {
        await using var sp = Build();

        var o = await sp.GetRequiredService<IReportProvider>().GetBusinessOverviewAsync(Jan31, Jan1);

        Assert.All(new[] { o.Sales.ErrorCode, o.Inventory.ErrorCode, o.Purchasing.ErrorCode, o.Customers.ErrorCode, o.Suppliers.ErrorCode }, c => Assert.Equal("Reporting.Range.Invalid", c));
        Assert.False(o.Sales.IsUnavailable);
    }

    [Fact]
    public async Task Contract_ExposesNoDomainTypes()
    {
        Assert.DoesNotContain(typeof(IReportProvider).Assembly.GetReferencedAssemblies(), a => a.Name!.StartsWith("Reporting.Domain", StringComparison.Ordinal));
        await Task.CompletedTask;
    }
}
