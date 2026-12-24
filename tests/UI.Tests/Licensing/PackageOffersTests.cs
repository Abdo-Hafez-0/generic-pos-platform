using System.Globalization;
using Client.Desktop.Resources;
using Client.Desktop.Screens.Licensing;
using Licensing.Contracts;
using Platform.Application.Abstractions.Authorization;
using Platform.Core.Licensing;
using Platform.Core.Modules;
using Platform.Presentation.Resources;
using Platform.Presentation.Screens;

namespace UI.Tests.Licensing;

/// <summary>MISS-18b (owner, 2026-12-23): a part outside the shop's package stays in the menu, and its sentence names what includes it.</summary>
public sealed class PackageOffersTests
{
    private static readonly string[] Till = [.. ProductPlans.Till.Modules];

    private static PackageOffers Offers(FakeLicensing licensing) => new(licensing);

    [Theory]
    [InlineData("customers", "\"Shop\"")]
    [InlineData("customer-accounts", "\"Shop\"")]
    [InlineData("purchasing", "\"Shop\"")]
    [InlineData("accounting", "\"Shop Plus\"")]
    [InlineData("fiscal", "extra \"E-receipts\"")]
    [InlineData("cloud-backup", "extra \"Cloud backup\"")]
    public void A_part_outside_the_package_names_the_smallest_package_or_the_extra_that_includes_it(string module, string named)
    {
        var sentence = Offers(new FakeLicensing(Till)).WhyLeftOut(new ModuleId(module));

        Assert.Contains(named, sentence);
        Assert.Contains("data is safe", sentence);
    }

    [Theory]
    [InlineData(LicenseState.Unlicensed)]
    [InlineData(LicenseState.Expired)]
    [InlineData(LicenseState.Suspended)]
    [InlineData(LicenseState.Revoked)]
    [InlineData(LicenseState.Invalid)]
    public void Without_a_license_in_force_no_package_is_offered(LicenseState state)
        => Assert.Null(Offers(new FakeLicensing(Till) { State = state }).WhyLeftOut(new ModuleId("customers")));

    [Fact]
    public void Nothing_is_said_about_a_bought_part_or_one_that_is_not_sold()
    {
        var offers = Offers(new FakeLicensing(Till));

        Assert.All(Till, m => Assert.Null(offers.WhyLeftOut(new ModuleId(m))));
        Assert.Null(offers.WhyLeftOut(new ModuleId("backup")));
        Assert.Null(offers.WhyLeftOut(new ModuleId("licensing")));
    }

    [Theory]
    [InlineData("en")]
    [InlineData("ar")]
    public void Every_package_extra_and_part_has_a_name_in_both_languages(string language)
    {
        var culture = CultureInfo.GetCultureInfo(language);
        string? Name(string key) => PackageText.ResourceManager.GetResourceSet(language == "en" ? CultureInfo.InvariantCulture : culture, true, false)!
            .GetString(key.Replace('-', '_'));

        Assert.All(ProductPlans.Plans, p => Assert.False(string.IsNullOrWhiteSpace(Name("Plan_" + p.Id)), p.Id));
        Assert.All(ProductPlans.Extras, e => Assert.False(string.IsNullOrWhiteSpace(Name("Extra_" + e.Id)), e.Id));
        Assert.All(ProductPlans.Modules, m => Assert.False(string.IsNullOrWhiteSpace(Name("Module_" + m.Id)), m.Id));
        if (language == "en")
        {
            Assert.All(ProductPlans.Plans, p => Assert.Equal(p.Name, Name("Plan_" + p.Id)));
            Assert.All(ProductPlans.Modules, m => Assert.Equal(m.Name, Name("Module_" + m.Id)));
        }
    }

    // ------------------------------------------------------------------ the menu

    private static NavigationEntry Entry(FakeLicensing licensing, ScreenDescriptor screen)
    {
        var catalog = new CapabilityCatalog(
        [
            new CapabilityProvider(
                new CapabilityDescriptor("suppliers.manage", "suppliers", "Suppliers", "d"),
                new CapabilityDescriptor("customers.view", "customers", "Customers", "d", LicenseRequirement.None),
                new CapabilityDescriptor("catalog.cost.view", "catalog", "Costs", "d", LicenseRequirement.None),
                new CapabilityDescriptor("pos.credit.sell", "pos", "Credit", "d", LicensedWith: "customer-accounts"))
        ]);
        return Assert.Single(Assert.Single(new NavigationBuilder([new ScreenProvider(screen)], catalog, licensing, Offers(licensing))
            .Build(["suppliers.manage", "customers.view", "catalog.cost.view", "pos.credit.sell"])).Entries);
    }

    [Fact]
    public void A_licensed_screen_outside_the_package_is_locked_and_names_the_package()
    {
        var entry = Entry(new FakeLicensing(Till), Screens.Of("suppliers.list", "suppliers", ScreenGroups.People, "suppliers.manage"));

        Assert.Equal(ScreenAvailability.LicenseLocked, entry.Availability);
        Assert.Contains("\"Shop\"", entry.Reason);
        Assert.DoesNotContain("Active", entry.Reason);
    }

    [Fact]
    public void A_screen_of_the_shops_own_records_opens_to_read_and_says_so()
    {
        var entry = Entry(new FakeLicensing(Till), Screens.Of("customers.list", "customers", ScreenGroups.People, "customers.view"));

        Assert.True(entry is { Availability: ScreenAvailability.ReadOnly, IsReadOnly: true, IsAvailable: true });
        Assert.Contains("\"Shop\"", entry.Reason);
        Assert.EndsWith(PresentationText.StaysReadable, entry.Reason);
    }

    [Fact]
    public void A_screen_that_works_figures_out_is_locked_outside_the_package_but_not_when_the_license_has_ended()
    {
        var profit = Screens.Of("accounts.profit", "accounting", ScreenGroups.Accounts, "catalog.cost.view") with { LockedOutsidePackage = true };

        var locked = Entry(new FakeLicensing(Till), profit);
        Assert.Equal(ScreenAvailability.LicenseLocked, locked.Availability);
        Assert.Contains("\"Shop Plus\"", locked.Reason);

        Assert.Equal(ScreenAvailability.Available, Entry(new FakeLicensing { State = LicenseState.Expired }, profit).Availability);
        Assert.Equal(ScreenAvailability.Available, Entry(new FakeLicensing([.. ProductPlans.ShopPlus.Modules]), profit).Availability);
    }

    [Fact]
    public void A_capability_sold_with_another_module_is_locked_by_that_module()
    {
        var credit = Screens.Of("pos.credit", "pos", ScreenGroups.Sales, "pos.credit.sell");

        Assert.Contains("\"Shop\"", Entry(new FakeLicensing(Till), credit).Reason);
        Assert.Null(Entry(new FakeLicensing([.. ProductPlans.Shop.Modules]), credit).Reason);
    }
}
