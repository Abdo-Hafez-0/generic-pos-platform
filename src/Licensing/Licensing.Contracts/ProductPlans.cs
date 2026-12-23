namespace Licensing.Contracts;

/// <summary>A module the product is made of, with the name the vendor sees.</summary>
public sealed record ProductModule(string Id, string Name);

/// <summary>A package a shop can buy (MISS-18). "Plan" in code, because "package" already means a signed update file.</summary>
/// <param name="Modules">Every module the plan holds, the ones of the smaller plans included.</param>
public sealed record ProductPlan(string Id, string Name, IReadOnlyList<string> Modules);

/// <summary>Something sold on top of any plan.</summary>
public sealed record ProductExtra(string Id, string Name, IReadOnlyList<string> Modules);

/// <summary>What a licence's module list amounts to. <paramref name="Plan"/> is null for a list made up by hand.</summary>
public sealed record PlanSummary(ProductPlan? Plan, IReadOnlyList<ProductExtra> Extras, bool IsTrial);

/// <summary>
/// The packages Matjar is sold in, written once for the licence server's administration and for the application. A signed licence still
/// lists modules, and those alone decide what runs: a plan is only a name for such a list. Prices are the vendor's own and are not here.
/// The architecture tests compare this list with the modules' manifests (every module is sold somewhere, nothing a module needs is missing).
/// </summary>
public static class ProductPlans
{
    /// <summary>How long a trial runs.</summary>
    public const int TrialDays = 30;

    /// <summary>The feature that marks a licence as a trial. Setting a plan on the licence takes it away.</summary>
    public const string TrialFeature = "trial";

    private static readonly ProductModule[] TillModules =
    [
        new("catalog", "Products"),
        new("inventory", "Stock"),
        new("sales", "Sales"),
        new("pos", "Till"),
        new("pricing", "Prices and tax"),
        new("payments", "Payments"),
        new("cash-management", "Cash drawer"),
        new("users", "Users and permissions"),
        new("audit", "Activity log"),
        new("reporting", "Business overview")
    ];

    private static readonly ProductModule[] ShopModules =
    [
        new("customers", "Customers"),
        new("customer-accounts", "Customer accounts"),
        new("suppliers", "Suppliers"),
        new("purchasing", "Purchase orders")
    ];

    private static readonly ProductModule[] ShopPlusModules = [new("accounting", "Expenses, supplier accounts and profit")];

    private static readonly ProductModule[] ExtraModules = [new("fiscal", "E-receipts"), new("cloud-backup", "Cloud backup")];

    public static ProductPlan Till { get; } = new("till", "Till", Ids(TillModules));

    public static ProductPlan Shop { get; } = new("shop", "Shop", [.. Till.Modules, .. Ids(ShopModules)]);

    public static ProductPlan ShopPlus { get; } = new("shop-plus", "Shop Plus", [.. Shop.Modules, .. Ids(ShopPlusModules)]);

    public static ProductExtra EReceipts { get; } = new("e-receipts", "E-receipts", ["fiscal"]);

    public static ProductExtra CloudBackup { get; } = new("cloud-backup", "Cloud backup", ["cloud-backup"]);

    /// <summary>The plans from the smallest to the largest; each holds the one before it.</summary>
    public static IReadOnlyList<ProductPlan> Plans { get; } = [Till, Shop, ShopPlus];

    public static IReadOnlyList<ProductExtra> Extras { get; } = [EReceipts, CloudBackup];

    /// <summary>Every module that is sold, in a plan or as an extra.</summary>
    public static IReadOnlyList<ProductModule> Modules { get; } = [.. TillModules, .. ShopModules, .. ShopPlusModules, .. ExtraModules];

    public static ProductPlan? FindPlan(string? id)
        => Plans.FirstOrDefault(p => string.Equals(p.Id, id?.Trim(), StringComparison.OrdinalIgnoreCase));

    public static ProductExtra? FindExtra(string? id)
        => Extras.FirstOrDefault(e => string.Equals(e.Id, id?.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>The smallest plan that holds the module; null for an extra's module and for one that is not sold.</summary>
    public static ProductPlan? SmallestPlanWith(string moduleId)
        => Plans.FirstOrDefault(p => p.Modules.Contains(moduleId, StringComparer.OrdinalIgnoreCase));

    /// <summary>The extra that holds the module, if one does.</summary>
    public static ProductExtra? ExtraWith(string moduleId)
        => Extras.FirstOrDefault(e => e.Modules.Contains(moduleId, StringComparer.OrdinalIgnoreCase));

    /// <summary>The modules a licence for this plan and these extras lists.</summary>
    public static IReadOnlyList<string> ModulesOf(ProductPlan plan, IEnumerable<ProductExtra> extras)
        => [.. plan.Modules.Concat(extras.SelectMany(e => e.Modules)).Distinct(StringComparer.Ordinal)];

    /// <summary>Reads a licence's lists back as a plan and its extras. The plan is null unless the modules are exactly those of one.</summary>
    public static PlanSummary Describe(IEnumerable<string> modules, IEnumerable<string> features)
    {
        var rest = modules.Select(m => m.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var extras = Extras.Where(e => e.Modules.All(rest.Contains)).ToList();
        rest.ExceptWith(extras.SelectMany(e => e.Modules));

        return new PlanSummary(
            Plans.FirstOrDefault(p => rest.SetEquals(p.Modules)),
            extras,
            features.Any(f => string.Equals(f.Trim(), TrialFeature, StringComparison.OrdinalIgnoreCase)));
    }

    private static string[] Ids(ProductModule[] modules) => [.. modules.Select(m => m.Id)];
}
