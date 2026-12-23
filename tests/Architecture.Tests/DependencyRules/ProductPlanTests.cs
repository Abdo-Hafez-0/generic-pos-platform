using System.Reflection;
using Licensing.Contracts;
using Platform.Core.Modules;
using Xunit;

namespace Architecture.Tests.DependencyRules;

/// <summary>MISS-18: the packages Matjar is sold in, compared with the modules that really exist.</summary>
public sealed class ProductPlanTests
{
    private static IReadOnlyList<IModuleManifest> Manifests()
        => Directory.GetFiles(AppContext.BaseDirectory, "*.Infrastructure.dll")
            .SelectMany(file => Assembly.LoadFrom(file).GetTypes())
            .Where(t => t is { IsAbstract: false, IsInterface: false } && typeof(IModuleManifest).IsAssignableFrom(t))
            .Select(t => t.GetField("Instance", BindingFlags.Public | BindingFlags.Static)?.GetValue(null))
            .OfType<IModuleManifest>()
            .ToList();

    [Fact(DisplayName = "ARCH-LIC-020: Every module is sold in a package or as an extra, and nothing else is")]
    public void PlansAndExtras_HoldExactlyTheProductsModules()
        => Assert.Equal(
            Manifests().Select(m => m.ModuleId.Value).Order(StringComparer.Ordinal),
            ProductPlans.Modules.Select(m => m.Id).Order(StringComparer.Ordinal));

    [Fact(DisplayName = "ARCH-LIC-021: Every package, with or without an extra, holds all the modules its modules need")]
    public void EveryPlan_IsComplete()
    {
        var needs = Manifests().ToDictionary(m => m.ModuleId.Value, m => m.Dependencies.Select(d => d.RequiredModuleId.Value).ToList());
        foreach (var plan in ProductPlans.Plans)
            foreach (var extras in new[] { [], ProductPlans.Extras })
            {
                var modules = ProductPlans.ModulesOf(plan, extras);
                var missing = modules.SelectMany(m => needs[m]).Except(modules).ToList();
                Assert.True(missing.Count == 0, $"{plan.Name} lacks {string.Join(", ", missing)}.");
            }
    }

    [Fact(DisplayName = "ARCH-LIC-022: Each package holds the one before it, and every module list reads back as its package")]
    public void Plans_Grow_AndReadBack()
    {
        for (var i = 1; i < ProductPlans.Plans.Count; i++)
            Assert.Empty(ProductPlans.Plans[i - 1].Modules.Except(ProductPlans.Plans[i].Modules));

        foreach (var plan in ProductPlans.Plans)
        {
            Assert.Same(plan, ProductPlans.Describe(plan.Modules, []).Plan);
            var full = ProductPlans.Describe(ProductPlans.ModulesOf(plan, ProductPlans.Extras).Reverse(), ["Trial"]);
            Assert.Same(plan, full.Plan);
            Assert.Equal(ProductPlans.Extras, full.Extras);
            Assert.True(full.IsTrial);
        }

        Assert.Null(ProductPlans.Describe(["pos"], []).Plan);
        Assert.Same(ProductPlans.Shop, ProductPlans.SmallestPlanWith("purchasing"));
        Assert.Null(ProductPlans.SmallestPlanWith("fiscal"));
        Assert.Same(ProductPlans.EReceipts, ProductPlans.ExtraWith("fiscal"));
    }
}
