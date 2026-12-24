using Accounting.Contracts.Interfaces;
using Accounting.Contracts.Models;
using Platform.Application.Abstractions.Authorization;
using Reporting.Application;
using Reporting.Application.Queries;
using Tests.Common.Security;

namespace Reporting.Tests.Application;

/// <summary>MISS-13d: the Business overview's Profit card - only for those who may see costs, from the accounting module's profit.</summary>
public sealed class ProfitCardTests
{
    private sealed class StubProfit(ProfitSummary? summary) : IProfitReader
    {
        public List<(DateOnly From, DateOnly To)> Asked { get; } = [];

        public Task<ProfitSummary?> GetProfitAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
        {
            Asked.Add((from, to));
            return Task.FromResult(summary);
        }
    }

    private static readonly DateTime From = new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime To = new(2026, 12, 15, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task No_card_for_someone_who_may_not_see_costs()
    {
        var profit = new StubProfit(new ProfitSummary(100m, 60m, 10m, 0, 0m));
        var card = await new GetProfitCardQueryHandler(new ScriptedAuthorizationService("reporting.view"), profit).HandleAsync(From, To);

        Assert.Null(card);
        Assert.Empty(profit.Asked);
    }

    [Fact]
    public async Task The_card_shows_the_periods_profit_on_the_shops_days()
    {
        var profit = new StubProfit(new ProfitSummary(100m, 60m, 10m, 1, 0m));
        var card = await new GetProfitCardQueryHandler(new ScriptedAuthorizationService(GetProfitCardQueryHandler.SeeCosts), profit, TimeProvider.System).HandleAsync(From, To);

        Assert.True(card!.IsAvailable);
        Assert.Equal((40m, 30m, 1), (card.Data!.GrossProfit, card.Data.NetProfit, card.Data.LinesWithoutCost));
        var local = TimeProvider.System.LocalTimeZone;
        Assert.Equal((DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(From, local)), DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(To, local))), Assert.Single(profit.Asked));
    }

    private sealed class Gate(bool leftOut) : IUnattendedWorkGate
    {
        public bool IsLicensed(string capability) => true;
        public bool IsLeftOut(string module) => leftOut && module == "accounting";
    }

    [Fact]
    public async Task No_card_when_the_shops_package_leaves_profit_out()
    {
        var profit = new StubProfit(new ProfitSummary(100m, 60m, 10m, 0, 0m));
        var allowed = new ScriptedAuthorizationService(GetProfitCardQueryHandler.SeeCosts);

        Assert.Null(await new GetProfitCardQueryHandler(allowed, profit, package: new Gate(true)).HandleAsync(From, To));
        Assert.Empty(profit.Asked);
        Assert.NotNull(await new GetProfitCardQueryHandler(allowed, profit, package: new Gate(false)).HandleAsync(From, To));
    }

    [Fact]
    public async Task Without_the_accounting_or_sales_module_the_card_says_so()
    {
        var allowed = new ScriptedAuthorizationService(GetProfitCardQueryHandler.SeeCosts);

        var noAccounting = await new GetProfitCardQueryHandler(allowed).HandleAsync(From, To);
        var noSales = await new GetProfitCardQueryHandler(allowed, new StubProfit(null)).HandleAsync(From, To);

        Assert.Equal(ReportingErrors.SourceUnavailable, noAccounting!.ErrorCode);
        Assert.Equal(ReportingErrors.SourceUnavailable, noSales!.ErrorCode);
    }
}
