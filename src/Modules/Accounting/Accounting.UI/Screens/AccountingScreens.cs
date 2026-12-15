using Accounting.Application.Security;
using Accounting.UI.Resources;
using Accounting.UI.ViewModels;
using Accounting.UI.Views;
using Platform.Presentation.Screens;

namespace Accounting.UI.Screens;

/// <summary>
/// MISS-13b (owner's choice 2026-12-12: separate screens under a new "Accounts" section): "Expenses", shown to holders of
/// accounting.expense.view (every licence state: the shop's records stay readable). Changes are authorized by the handlers.
/// "Supplier accounts" (13c) joins it; "Profit" (13d) follows.
/// </summary>
public sealed class AccountingScreens : IScreenProvider
{
    public const string ExpensesScreenId = "accounts.expenses";
    public const string SupplierAccountsScreenId = "accounts.suppliers";

    public IReadOnlyCollection<ScreenDescriptor> GetScreens() =>
    [
        new ScreenDescriptor(ExpensesScreenId, AccountingCapabilities.Module, ScreenGroups.Accounts, () => AccountingText.ScreenTitle,
            typeof(ExpensesView), typeof(ExpensesViewModel), AccountingCapabilities.ViewExpenses, Order: 1),
        // MISS-13c: what the shop owes its suppliers; handles the Suppliers screen's "Account..."
        new ScreenDescriptor(SupplierAccountsScreenId, AccountingCapabilities.Module, ScreenGroups.Accounts, () => AccountingText.SupplierAccountsTitle,
            typeof(SupplierAccountsView), typeof(SupplierAccountsViewModel), SupplierAccountCapabilities.ViewSupplierAccounts, Order: 2,
            Handles: [ScreenRequests.SupplierAccount]),
    ];
}
