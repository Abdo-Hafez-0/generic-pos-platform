using CustomerAccounts.Application.Security;
using CustomerAccounts.UI.Resources;
using CustomerAccounts.UI.ViewModels;
using CustomerAccounts.UI.Views;
using Platform.Presentation.Screens;

namespace CustomerAccounts.UI.Screens;

/// <summary>
/// MISS-12c (owner's choice 2026-12-10: a screen of its own): "Customer accounts" under Customers and suppliers, shown to holders of
/// accounts.account.view (every licence state: a shop can always see what it is owed). It handles "customer.account" - the Customers
/// screen's "Account..." on each row. Changes are authorized by the handlers.
/// </summary>
public sealed class CustomerAccountsScreens : IScreenProvider
{
    public const string ScreenId = "accounts.customers";

    public IReadOnlyCollection<ScreenDescriptor> GetScreens() =>
    [
        new ScreenDescriptor(ScreenId, CustomerAccountsCapabilities.Module, ScreenGroups.People, () => AccountsText.ScreenTitle,
            typeof(CustomerAccountsView), typeof(CustomerAccountsViewModel), CustomerAccountsCapabilities.ViewAccounts, Order: 1,
            Handles: [ScreenRequests.CustomerAccount]),
    ];
}
