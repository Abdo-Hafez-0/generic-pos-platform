using Platform.Core.Results;

namespace Inventory.Domain.Entities;

/// <summary>
/// MISS-14c: the shop's stock settings (one row). <see cref="RunningLowDefault"/> - owner, 2026-12-19: a product without its own reorder
/// level is running low when this many or fewer are left in a warehouse (5 to start).
/// </summary>
public sealed class InventorySettings
{
    public const int SingleId = 1;
    public const decimal StartingRunningLowDefault = 5m;
    public const decimal MaxRunningLowDefault = 1_000_000m;

    private InventorySettings() { }

    public int Id { get; private set; } = SingleId;
    public decimal RunningLowDefault { get; private set; } = StartingRunningLowDefault;
    public DateTime UpdatedAt { get; private set; }

    public static InventorySettings Start(DateTime at) => new() { UpdatedAt = at };

    public Result SetRunningLowDefault(decimal value, DateTime at)
    {
        if (value < 0m)
            return Result.Failure(Error.Validation("Inventory.Settings.RunningLowNegative", "The number cannot be negative."));
        if (value > MaxRunningLowDefault)
            return Result.Failure(Error.Validation("Inventory.Settings.RunningLowTooLarge", "The number is too large."));
        if (decimal.Round(value, 3) != value)
            return Result.Failure(Error.Validation("Inventory.Settings.RunningLowDecimals", "The number has at most 3 decimals."));
        (RunningLowDefault, UpdatedAt) = (value, at);
        return Result.Success();
    }
}
