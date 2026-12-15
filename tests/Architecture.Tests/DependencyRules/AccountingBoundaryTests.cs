using System.Reflection;
using NetArchTest.Rules;
using Platform.Core.Modules;
using Tests.Common;

namespace Architecture.Tests.DependencyRules;

/// <summary>
/// Architecture tests for the Accounting module. ARCH-ACC-001 .. ARCH-ACC-016 (MISS-13).
/// Protects: layering (Domain/Application/Contracts/Infrastructure/UI), Contracts-only cross-module communication,
/// no reverse dependencies from Platform or other modules, no HTTP, no licensing/update coupling, offline operation.
/// </summary>
public sealed class AccountingBoundaryTests
{
    private static readonly string[] ForbiddenOtherModuleLayers = ["Catalog.Domain", "Catalog.Application", "Catalog.Infrastructure", "Catalog.UI", "Inventory.Domain", "Inventory.Application", "Inventory.Infrastructure", "Inventory.UI", "Sales.Domain", "Sales.Application", "Sales.Infrastructure", "Sales.UI", "POS.Domain", "POS.Application", "POS.Infrastructure", "POS.UI", "Customers.Domain", "Customers.Application", "Customers.Infrastructure", "Customers.UI", "Suppliers.Domain", "Suppliers.Application", "Suppliers.Infrastructure", "Suppliers.UI", "Purchasing.Domain", "Purchasing.Application", "Purchasing.Infrastructure", "Purchasing.UI", "Pricing.Domain", "Pricing.Application", "Pricing.Infrastructure", "Pricing.UI", "Payments.Domain", "Payments.Application", "Payments.Infrastructure", "Payments.UI", "Users.Domain", "Users.Application", "Users.Infrastructure", "Users.UI", "Audit.Domain", "Audit.Application", "Audit.Infrastructure", "Audit.UI", "Reporting.Domain", "Reporting.Application", "Reporting.Infrastructure", "Reporting.UI", "CashManagement.Domain", "CashManagement.Application", "CashManagement.Infrastructure", "CashManagement.UI", "Fiscal.Domain", "Fiscal.Application", "Fiscal.Infrastructure", "Fiscal.UI", "CustomerAccounts.Domain", "CustomerAccounts.Application", "CustomerAccounts.Infrastructure", "CustomerAccounts.UI"];
    private static readonly string[] AllowedContracts = ["Suppliers.Contracts", "Sales.Contracts"];   // MISS-13c: supplier accounts belong to suppliers; MISS-13d: profit reads the sales (optional uses; the till implements the cash desk)

    private static void AssertNoDep(Assembly assembly, string forbidden, string because)
    {
        var result = Types.InAssembly(assembly).Should().NotHaveDependencyOn(forbidden).GetResult();
        Assert.True(result.IsSuccessful,
            $"{assembly.GetName().Name} must not depend on {forbidden}. {because} Failing types: " + string.Join(", ", result.FailingTypeNames ?? []));
    }

    private static IEnumerable<string> Refs(Assembly a) => a.GetReferencedAssemblies().Select(r => r.Name!);

    [Fact(DisplayName = "ARCH-ACC-001: Accounting.Domain must not depend on EF Core")]
    public void Domain_NoEfCore() => AssertNoDep(Assemblies.AccountingDomain, "Microsoft.EntityFrameworkCore", "Domain must be persistence-free.");

    [Fact(DisplayName = "ARCH-ACC-002: Accounting.Domain must not depend on WPF")]
    public void Domain_NoWpf() => AssertNoDep(Assemblies.AccountingDomain, "System.Windows", "Domain must be UI-free.");

    [Fact(DisplayName = "ARCH-ACC-003: Accounting.Domain must not depend on HTTP or ASP.NET Core")]
    public void Domain_NoHttp()
    {
        AssertNoDep(Assemblies.AccountingDomain, "System.Net.Http", "Domain must be transport-free.");
        AssertNoDep(Assemblies.AccountingDomain, "Microsoft.AspNetCore", "Domain must be transport-free.");
    }

    [Fact(DisplayName = "ARCH-ACC-004: Accounting.Domain must not depend on Accounting.Infrastructure, Accounting.Application or Accounting.UI")]
    public void Domain_NoOuterLayers()
    {
        AssertNoDep(Assemblies.AccountingDomain, "Accounting.Infrastructure", "Dependency direction is inward.");
        AssertNoDep(Assemblies.AccountingDomain, "Accounting.Application", "Dependency direction is inward.");
        AssertNoDep(Assemblies.AccountingDomain, "Accounting.UI", "Dependency direction is inward.");
    }

    [Fact(DisplayName = "ARCH-ACC-005: Accounting.Application must not depend on Accounting.Infrastructure or Accounting.UI")]
    public void Application_NoInfrastructureOrUi()
    {
        AssertNoDep(Assemblies.AccountingApplication, "Accounting.Infrastructure", "Application must not know persistence.");
        AssertNoDep(Assemblies.AccountingApplication, "Accounting.UI", "Application must not know the UI.");
    }

    [Fact(DisplayName = "ARCH-ACC-006: Accounting.Application must not depend on EF Core, HTTP or WPF")]
    public void Application_NoEfHttpWpf()
    {
        AssertNoDep(Assemblies.AccountingApplication, "Microsoft.EntityFrameworkCore", "Application uses repository abstractions.");
        AssertNoDep(Assemblies.AccountingApplication, "System.Net.Http", "Business logic must be offline-capable.");
        AssertNoDep(Assemblies.AccountingApplication, "System.Windows", "Application is UI-free.");
    }

    [Fact(DisplayName = "ARCH-ACC-007: Accounting.Contracts must not depend on Accounting.Domain, Application or Infrastructure")]
    public void Contracts_NoImplementationLayers()
    {
        AssertNoDep(Assemblies.AccountingContracts, "Accounting.Domain", "Contracts expose only DTOs/interfaces.");
        AssertNoDep(Assemblies.AccountingContracts, "Accounting.Application", "Contracts expose only DTOs/interfaces.");
        AssertNoDep(Assemblies.AccountingContracts, "Accounting.Infrastructure", "Contracts expose only DTOs/interfaces.");
        AssertNoDep(Assemblies.AccountingContracts, "Microsoft.EntityFrameworkCore", "Contracts expose no EF types.");
    }

    [Fact(DisplayName = "ARCH-ACC-008: Accounting.Infrastructure must not depend on Accounting.UI or WPF")]
    public void Infrastructure_NoUi()
    {
        AssertNoDep(Assemblies.AccountingInfrastructure, "Accounting.UI", "Infrastructure must not know the UI.");
        AssertNoDep(Assemblies.AccountingInfrastructure, "System.Windows", "Infrastructure is UI-free.");
    }

    [Fact(DisplayName = "ARCH-ACC-009: Accounting must not reference any other module's Domain, Application, Infrastructure or UI")]
    public void NoOtherModuleImplementations()
    {
        foreach (var assembly in Assemblies.AllAccountingAssemblies)
            foreach (var forbidden in ForbiddenOtherModuleLayers)
            {
                AssertNoDep(assembly, forbidden, "Cross-module communication is through Contracts only.");
                Assert.DoesNotContain(Refs(assembly), n => n == forbidden);
            }
    }

    [Fact(DisplayName = "ARCH-ACC-010: Accounting.Domain and Accounting.Contracts must not reference any other module")]
    public void DomainAndContracts_ReferenceNoOtherModule()
    {
        string[] modules = ["Catalog.", "Inventory.", "Sales.", "POS.", "Customers.", "Suppliers.", "Purchasing.", "Pricing.", "Payments.", "Users.", "Audit.", "Reporting.", "CashManagement.", "Fiscal.", "CustomerAccounts."];
        foreach (var assembly in new[] { Assemblies.AccountingDomain, Assemblies.AccountingContracts })
            foreach (var module in modules)
                Assert.DoesNotContain(Refs(assembly), n => n.StartsWith(module, StringComparison.Ordinal));
    }

    [Fact(DisplayName = "ARCH-ACC-011: Accounting.Application and Infrastructure reference other modules only through the allowed *.Contracts")]
    public void CrossModuleReferences_AreContractsOnly_AndMatchTheAllowedSet()
    {
        string[] modules = ["Catalog.", "Inventory.", "Sales.", "POS.", "Customers.", "Suppliers.", "Purchasing.", "Pricing.", "Payments.", "Users.", "Audit.", "Reporting.", "CashManagement.", "Fiscal.", "CustomerAccounts."];
        foreach (var assembly in new[] { Assemblies.AccountingApplication, Assemblies.AccountingInfrastructure })
        {
            var moduleRefs = Refs(assembly).Where(n => modules.Any(m => n.StartsWith(m, StringComparison.Ordinal))).OrderBy(n => n).ToList();
            Assert.All(moduleRefs, n => Assert.EndsWith(".Contracts", n));
            Assert.All(moduleRefs, n => Assert.Contains(n, AllowedContracts));
        }

        // The application layer is where cross-module use cases live: it must actually use the contracts the module is designed around.
        var applicationRefs = Refs(Assemblies.AccountingApplication).ToList();
        Assert.All(AllowedContracts, c => Assert.Contains(c, applicationRefs));
    }

    [Fact(DisplayName = "ARCH-ACC-012: Platform must not depend on Accounting")]
    public void Platform_NoDependencyOnAccounting()
    {
        foreach (var assembly in Assemblies.AllPlatformAssemblies)
            AssertNoDep(assembly, "Accounting.", "Platform never depends on a business module.");
    }

    [Fact(DisplayName = "ARCH-ACC-013: Accounting must not depend on licensing, update or server implementation (and has no HTTP)")]
    public void NoLicensingUpdateOrHttp()
    {
        string[] forbidden = ["Client.Licensing", "Client.Updater", "LicenseServer", "UpdateServer", "Updates.", "Licensing.Contracts", "System.Net.Http", "Microsoft.AspNetCore"];
        foreach (var assembly in Assemblies.AllAccountingAssemblies)
            foreach (var f in forbidden)
                AssertNoDep(assembly, f, "Business modules are offline and know nothing about licensing or updates.");
    }

    [Fact(DisplayName = "ARCH-ACC-014: The Accounting runtime manifest declares exactly its allowed module dependencies and no package security fields")]
    public void Manifest_MatchesTheDependencyDeclaration()
    {
        var manifestType = Assemblies.AccountingInfrastructure.GetTypes().Single(t => t.Name == "AccountingModuleManifest");
        var instance = (IModuleManifest)manifestType.GetField("Instance")!.GetValue(null)!;
        var hard = new string[] {  };

        Assert.Equal("accounting", instance.ModuleId.Value);
        Assert.Equal(hard.Select(h => h.Replace(".Contracts", "").ToLowerInvariant()).OrderBy(x => x),
            instance.Dependencies.Select(d => d.RequiredModuleId.Value).OrderBy(x => x));
        Assert.DoesNotContain(typeof(IModuleManifest).GetProperties().Select(p => p.Name), n => n is "PackageHash" or "Signature" or "SigningKeyId");
    }

    [Fact(DisplayName = "ARCH-ACC-015: Other modules reach Accounting only through Accounting.Contracts (no cycles)")]
    public void NoReverseDependencies()
    {
        // the module depends on no other module; the till (POS) implements its cash desk and may depend on its contracts only (ARCH-POS-023)
        foreach (var assembly in Assemblies.AllModuleAssemblies.Where(a => !a.GetName().Name!.StartsWith("Accounting.", StringComparison.Ordinal)))
            Assert.DoesNotContain(Refs(assembly), n => n.StartsWith("Accounting.", StringComparison.Ordinal) && n != "Accounting.Contracts");
    }

    [Fact(DisplayName = "ARCH-ACC-016: Accounting.UI references only Application, Contracts and Platform.Core (no Infrastructure, Domain or persistence)")]
    public void Ui_ProjectReferences_AreRestricted()
    {
        var csproj = File.ReadAllText(Path.Combine(RepoPaths.Root(), "src", "Modules", "Accounting", "Accounting.UI", "Accounting.UI.csproj"));

        Assert.Contains("Accounting.Application", csproj);
        Assert.DoesNotContain("Accounting.Infrastructure", csproj);
        Assert.DoesNotContain("Accounting.Domain", csproj);
        Assert.DoesNotContain("EntityFramework", csproj);
        Assert.DoesNotContain("Microsoft.Data.Sqlite", csproj);
    }
}
