using System.Globalization;
using Client.Desktop.Resources;
using Licensing.Contracts;
using Platform.Application.Abstractions.Licensing;
using Platform.Core.Modules;

namespace Client.Desktop.Screens.Licensing;

/// <summary>MISS-18b: names the package or extra that includes a part the shop did not buy (see <see cref="IPackageOffers"/>).</summary>
public sealed class PackageOffers(ILicenseEntitlementService licensing) : IPackageOffers
{
    public string? WhyLeftOut(ModuleId module)
    {
        if (!licensing.LeavesOut(module)) return null;

        if (ProductPlans.SmallestPlanWith(module.Value) is { } plan)
            return string.Format(CultureInfo.CurrentCulture, PackageText.InPackage, PackageNames.Of(plan));

        return ProductPlans.ExtraWith(module.Value) is { } extra
            ? string.Format(CultureInfo.CurrentCulture, PackageText.InExtra, PackageNames.Of(extra))
            : null;
    }
}

/// <summary>The packages, extras and parts of the product in the display language. Something this version does not know keeps its own name.</summary>
public static class PackageNames
{
    public static string Of(ProductPlan plan) => Find("Plan", plan.Id) ?? plan.Name;

    public static string Of(ProductExtra extra) => Find("Extra", extra.Id) ?? extra.Name;

    public static string OfModule(string moduleId) => Find("Module", moduleId) ?? moduleId;

    private static string? Find(string kind, string id)
        => PackageText.ResourceManager.GetString($"{kind}_{id.ToLowerInvariant().Replace('-', '_')}", PackageText.Culture);
}
