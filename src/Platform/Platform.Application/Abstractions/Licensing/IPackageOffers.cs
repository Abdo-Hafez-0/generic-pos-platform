using Platform.Core.Modules;

namespace Platform.Application.Abstractions.Licensing;

/// <summary>
/// MISS-18b: the sentence for a part of the product the shop did not buy - it names the package or extra that includes it (owner,
/// 2026-12-23). Implemented by the desktop, which knows the packages the product is sold in; the rest of the platform only shows it.
/// </summary>
public interface IPackageOffers
{
    /// <summary>
    /// The sentence, in the display language, when a license is in force and does not include <paramref name="module"/>; null when the module
    /// is included, is not sold by package, or no license is in force (then the license itself is what needs attention).
    /// </summary>
    string? WhyLeftOut(ModuleId module);
}
