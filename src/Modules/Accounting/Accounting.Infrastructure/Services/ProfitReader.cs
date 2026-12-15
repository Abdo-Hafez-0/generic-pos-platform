using Accounting.Application.Queries;
using Accounting.Contracts.Interfaces;
using Accounting.Contracts.Models;

namespace Accounting.Infrastructure.Services;

/// <summary>MISS-13d: the profit for the Business overview (see <see cref="IProfitReader"/>): no permission check, the caller checks its own.</summary>
internal sealed class ProfitReader(ProfitCalculator calculator) : IProfitReader
{
    public async Task<ProfitSummary?> GetProfitAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
    {
        if (!calculator.HasSales) return null;
        var report = await calculator.ExecuteAsync(from, to, cancellationToken);
        if (report.IsFailure) return null;
        var t = report.Value.Total;
        return new ProfitSummary(t.NetSales, t.CostOfSales, t.Expenses, t.LinesWithoutCost, t.CostFromTodaysPrice);
    }
}
