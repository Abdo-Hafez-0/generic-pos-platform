using Platform.Core.Modules;

namespace Accounting.Infrastructure.Module;

/// <summary>
/// The Accounting module's runtime manifest (MISS-13: accounting-lite - expenses; supplier accounts and profit follow). It needs no other
/// module: cash goes through the till's cash desk when the till is installed (an optional contract), never a dependency.
/// Runtime manifest only: package hashes/signatures belong to the update system (Updates.Contracts), not here.
/// </summary>
public sealed class AccountingModuleManifest : IModuleManifest
{
    public static readonly AccountingModuleManifest Instance = new();

    private AccountingModuleManifest() { }

    public ModuleId ModuleId => new("accounting");
    public string Name => "Accounting";
    public ModuleVersion Version => new(1, 0, 0);
    public string Publisher => "GenericPOS Platform";
    public ModuleVersion MinimumPlatformVersion => new(1, 0, 0);
    public ModuleVersion? MaximumPlatformVersion => null;

    public IReadOnlyList<ModuleDependency> Dependencies => [];

    public IReadOnlyList<IFeatureDescriptor> ProvidedFeatures =>
    [
        new AccountingFeatureDescriptor(new FeatureId("accounting.expenses"), "The shop's expenses by category")
    ];

    public int DatabaseSchemaVersion => 1;

    private sealed record AccountingFeatureDescriptor(FeatureId Id, string DisplayName) : IFeatureDescriptor;
}
