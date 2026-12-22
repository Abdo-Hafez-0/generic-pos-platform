using Platform.Application.Abstractions.Authorization;

namespace CashManagement.Application.Security;

/// <summary>The capabilities the CashManagement module's operations check (declared to the platform catalog by <see cref="CashManagementCapabilityProvider"/>).</summary>
public static class CashManagementCapabilities
{
    public const string Module = "cash-management";

    public const string ManageSessions = "cash.session.manage";
    public const string RecordMovement = "cash.movement.record";

    /// <summary>MISS-17 (owner 2026-12-22): the cash that should be in the drawer while the shift is open, and its report so far. The same code
    /// is what the till asks for (<see cref="CashManagement.Contracts.CashCapabilities"/>).</summary>
    public const string ViewExpected = CashManagement.Contracts.CashCapabilities.ViewExpected;

    public static IReadOnlyList<CapabilityDescriptor> All { get; } =
    [
        new(ManageSessions, Module, "Open and close cash sessions", "Open a drawer session and close it with a count.", LicenseRequirement.Module, IsSensitive: true),
        new(RecordMovement, Module, "Record cash movements", "Record cash paid in or out of a drawer.", LicenseRequirement.Module, IsSensitive: true),
        new(ViewExpected, Module, "See the expected cash", "See how much cash should be in the drawer before the shift is counted and closed, and the shift's report so far. Without it the drawer is counted first and the difference shows after closing.", LicenseRequirement.None, IsSensitive: true)
    ];
}

public sealed class CashManagementCapabilityProvider : ICapabilityProvider
{
    public IReadOnlyCollection<CapabilityDescriptor> GetCapabilities() => CashManagementCapabilities.All;
}
