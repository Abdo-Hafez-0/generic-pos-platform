using Platform.Core.Modules;

namespace CustomerAccounts.Infrastructure.Module;

/// <summary>
/// The CustomerAccounts module's runtime manifest (MISS-12: selling on credit). It needs the Customers module: an account belongs to a customer.
/// Runtime manifest only: package hashes/signatures belong to the update system (Updates.Contracts), not here.
/// </summary>
public sealed class CustomerAccountsModuleManifest : IModuleManifest
{
    public static readonly CustomerAccountsModuleManifest Instance = new();

    private CustomerAccountsModuleManifest() { }

    public ModuleId ModuleId => new("customer-accounts");
    public string Name => "Customer accounts";
    public ModuleVersion Version => new(1, 0, 0);
    public string Publisher => "GenericPOS Platform";
    public ModuleVersion MinimumPlatformVersion => new(1, 0, 0);
    public ModuleVersion? MaximumPlatformVersion => null;

    public IReadOnlyList<ModuleDependency> Dependencies =>
    [
        new ModuleDependency(new ModuleId("customers"), VersionRange.AtLeast(new ModuleVersion(1, 0, 0)))
    ];

    public IReadOnlyList<IFeatureDescriptor> ProvidedFeatures =>
    [
        new CustomerAccountsFeatureDescriptor(new FeatureId("customer-accounts.credit"), "Selling on credit to customers' accounts")
    ];

    public int DatabaseSchemaVersion => 1;

    private sealed record CustomerAccountsFeatureDescriptor(FeatureId Id, string DisplayName) : IFeatureDescriptor;
}
