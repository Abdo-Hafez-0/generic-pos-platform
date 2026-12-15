using Accounting.Application.Security;
using Accounting.UI.Resources;
using Accounting.UI.ViewModels;
using Accounting.UI.Views;
using Platform.Presentation.Screens;

namespace Accounting.UI.Screens;

/// <summary>
/// MISS-13b (owner's choice 2026-12-12: separate screens under a new "Accounts" section): "Expenses", shown to holders of
/// accounting.expense.view (every licence state: the shop's records stay readable). Changes are authorized by the handlers.
/// "Supplier accounts" (13c) and "Profit" (13d) join it.
/// </summary>
public sealed class AccountingScreens : IScreenProvider
{
    public const string ExpensesScreenId = "accounts.expenses";

    public IReadOnlyCollection<ScreenDescriptor> GetScreens() =>
    [
        new ScreenDescriptor(ExpensesScreenId, AccountingCapabilities.Module, ScreenGroups.Accounts, () => AccountingText.ScreenTitle,
            typeof(ExpensesView), typeof(ExpensesViewModel), AccountingCapabilities.ViewExpenses, Order: 1),
    ];
}
