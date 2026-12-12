namespace Sales.Contracts.Models;

/// <summary>
/// MISS-13a: the cost of the goods of one completed sale (<see cref="ReturnId"/> null, at its completion) or of one processed return (at the
/// moment the refund was given; <see cref="Cost"/> is then what comes OFF the cost of what was sold).
/// </summary>
/// <param name="Cost">The cost of the units, always positive: quantity x the unit cost recorded on the sale line (or today's cost, see below).</param>
/// <param name="CostFromTodaysPrice">The part of <see cref="Cost"/> taken from the product's cost today, for lines sold before costs were recorded.</param>
/// <param name="LinesWithoutCost">Lines with no cost at all (none recorded and none today) - left out of <see cref="Cost"/>; reports say so.</param>
public sealed record CostOfSalesEntry(DateTime AtUtc, Guid SaleId, Guid? ReturnId, decimal Cost, decimal CostFromTodaysPrice, int LinesWithoutCost)
{
    public bool IsReturn => ReturnId is not null;
}
