namespace Catalog.Contracts.Models;

/// <summary>MISS-13a: the outcome of blending a delivery into a product's average cost - the cost before (null: none yet) and after.</summary>
public sealed record ProductCostUpdateResult(bool IsSuccess, decimal? PreviousCost, decimal NewCost, string? ErrorCode, string? ErrorMessage)
{
    public static ProductCostUpdateResult Success(decimal? previousCost, decimal newCost) => new(true, previousCost, newCost, null, null);

    public static ProductCostUpdateResult Failure(string errorCode, string errorMessage) => new(false, null, 0m, errorCode, errorMessage);
}
