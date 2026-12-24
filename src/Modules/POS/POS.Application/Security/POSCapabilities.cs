using Platform.Application.Abstractions.Authorization;

namespace POS.Application.Security;

/// <summary>The capabilities the POS module's operations check (declared to the platform catalog by <see cref="POSCapabilityProvider"/>).</summary>
public static class POSCapabilities
{
    public const string Module = "pos";

    public const string ManageSession = "pos.session.manage";
    public const string CreateSale = "pos.sale.create";
    public const string ReprintReceipt = "pos.receipt.reprint";
    public const string OpenDrawer = "pos.drawer.open";
    public const string PrintLabel = "pos.label.print";
    public const string GiveDiscounts = "pos.discount.give";   // FIX-08c
    public const string LateReturns = "pos.return.late";       // MISS-10 (owner): a return after the shop's time limit
    /// <summary>MISS-18b: selling on credit is sold with customer accounts (the Shop package); collecting what is owed never needs it.</summary>
    private const string CreditModule = "customer-accounts";

    public const string SellOnCredit = "pos.credit.sell";       // MISS-12b: put a sale on the customer's account
    public const string OverCreditLimit = "pos.credit.overlimit";   // MISS-12 (owner): go over a customer's credit limit
    public const string ManageDevices = "devices.manage";      // MISS-07b: no license needed - a shop can always set up and test its devices

    public static IReadOnlyList<CapabilityDescriptor> All { get; } =
    [
        new(ManageSession, Module, "Open and close POS sessions", "Open a till session for a warehouse and close it.", LicenseRequirement.Module),
        new(CreateSale, Module, "Sell", "Start a cart, add, change and remove items, read the scale and check out.", LicenseRequirement.Module, IsSensitive: true),
        new(ReprintReceipt, Module, "Reprint receipts", "Print the receipt of a completed sale again.", LicenseRequirement.Module),
        new(OpenDrawer, Module, "Open the cash drawer", "Open the cash drawer without a sale.", LicenseRequirement.Module, IsSensitive: true),
        new(PrintLabel, Module, "Print product labels", "Print shelf or product labels.", LicenseRequirement.Module),
        new(GiveDiscounts, Module, "Give discounts", "Give a discount on a line or on the whole cart at the till, up to the configured maximum.", LicenseRequirement.Module, IsSensitive: true),
        new(LateReturns, Module, "Accept late returns", "Accept a return after the shop's time limit for returns (refunds within the limit only need \"Sell\").", LicenseRequirement.Module, IsSensitive: true),
        new(SellOnCredit, Module, "Sell on credit", "Put a sale (or what is left to pay of it) on the customer's account, within their credit limit. Spending money in the customer's favour needs only \"Sell\".", LicenseRequirement.Module, IsSensitive: true, LicensedWith: CreditModule),
        new(OverCreditLimit, Module, "Go over the credit limit", "Put a sale on a customer's account even when it takes them over their credit limit (never for a customer without a limit).", LicenseRequirement.Module, IsSensitive: true, LicensedWith: CreditModule),
        new(ManageDevices, Module, "Set up devices", "Choose and test the receipt printer, cash drawer, barcode scanner and label printer (a test can open the drawer).", LicenseRequirement.None, IsSensitive: true)
    ];
}

public sealed class POSCapabilityProvider : ICapabilityProvider
{
    public IReadOnlyCollection<CapabilityDescriptor> GetCapabilities() => POSCapabilities.All;
}
