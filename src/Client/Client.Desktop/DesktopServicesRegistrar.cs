using Audit.UI.Screens;
using CashManagement.UI.Screens;
using CustomerAccounts.UI.Screens;
using Accounting.UI.Screens;
using Fiscal.UI.Screens;
using Catalog.UI.Screens;
using Client.Desktop.Screens;
using Client.Desktop.Shell;
using Inventory.UI.Screens;
using Client.Host.Hosting;
using Customers.UI.Screens;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Platform.Presentation.Actions;
using Platform.Presentation.Screens;
using POS.UI.Screens;
using Pricing.UI.Screens;
using Purchasing.UI.Screens;
using Reporting.UI.Screens;
using Sales.UI.Screens;
using Suppliers.UI.Screens;
using Users.UI.Screens;
using Users.Application.Security;

namespace Client.Desktop;

/// <summary>
/// Registers Client.Desktop WPF services into the DI container.
/// This is the Desktop shell's participation in the host composition.
///
/// Registered services:
/// - MainWindow (Transient) — WPF shell window, created once per application lifetime.
/// - SignInWindow (Transient) + a factory — the Stage 11 start screen (first-run setup / sign-in / password change).
/// - DesktopSession — the start screen, the shell window in the signed-in user's language, sign-out and language changes (FIX-13b).
/// - The shell (FIX-01a): IUiActionRunner (one DI scope per user action), NavigationBuilder, the WPF screen factory, ShellViewModel.
/// - The screens of the module UIs (IScreenProvider), one registration per module UI.
///
/// This registrar intentionally does NOT register business services (those belong to their modules) or database access.
/// </summary>
internal sealed class DesktopServicesRegistrar : IHostingModule
{
    public void RegisterServices(HostBuilderContext context, IServiceCollection services)
    {
        services.AddTransient<MainWindow>();
        services.AddTransient<SignInWindow>();
        services.AddSingleton<DesktopSession>();
        // PKG-03a: the folder of the shop's data, where this installation's own settings are kept too
        services.AddSingleton<Client.Host.Hosting.IStartupPreparation>(_ => new Shell.OneCopyStep(
            System.IO.Path.GetDirectoryName(Client.Host.Configuration.LocalSettingsFile.For(context.Configuration).Path)!));

        // FIX-01a: the shell. Singletons only: a screen's view model lives as long as the signed-in session, and reaches scoped services
        // (handlers, contexts) per action through IUiActionRunner.
        services.AddSingleton<IUiActionRunner, UiActionRunner>();
        // FIX-13a: receipts with Arabic (or any non-ASCII text) are drawn with a Windows font and printed as a picture
        services.AddSingleton<Platform.Application.Abstractions.Hardware.IReceiptImageRenderer, Client.Desktop.Printing.WpfReceiptImageRenderer>();
        services.AddSingleton<Platform.Application.Abstractions.Licensing.IPackageOffers, Client.Desktop.Screens.Licensing.PackageOffers>();   // MISS-18b
        services.AddSingleton<NavigationBuilder>();
        services.AddSingleton<IScreenFactory, WpfScreenFactory>();
        services.AddSingleton<ShellViewModel>();
        services.AddSingleton<IShellNavigation>(sp => sp.GetRequiredService<ShellViewModel>());
        services.AddSingleton<Platform.Presentation.Printing.IDocumentPrinter, Client.Desktop.Printing.WpfDocumentPrinter>();   // MISS-12d: A4 pages
        services.AddSingleton<IApplicationRestarter, DesktopRestarter>();   // MISS-04d: "Restart now" after a confirmed restore

        // Screens declared by the module UIs (IScreenProvider), one per module UI.
        services.AddSingleton<IScreenProvider, DesktopScreens>(); // license screen (FIX-01e, done first)
        services.AddSingleton<IScreenProvider, PosScreens>();   // FIX-01b
        services.AddSingleton<IScreenProvider, CatalogScreens>(); // FIX-01c
        services.AddSingleton<IScreenProvider, InventoryScreens>(); // FIX-01c
        services.AddSingleton<IScreenProvider, SalesScreens>();     // FIX-01c
        services.AddSingleton<IScreenProvider, CustomersScreens>(); // FIX-01d
        services.AddSingleton<IScreenProvider, SuppliersScreens>(); // FIX-01d
        services.AddSingleton<IScreenProvider, CashScreens>();      // FIX-01d
        services.AddSingleton<IScreenProvider, FiscalScreens>();    // MISS-11a
        services.AddSingleton<IScreenProvider, CustomerAccountsScreens>();   // MISS-12c
        services.AddSingleton<IScreenProvider, AccountingScreens>();   // MISS-13b
        services.AddSingleton<IShellNoticeProvider, FiscalShellNotice>();   // MISS-11a-3: electronic receipts that need attention
        services.AddSingleton<IScreenProvider, ReportingScreens>(); // FIX-01d
        services.AddSingleton<IScreenProvider, AuditScreens>();     // FIX-01d
        services.AddSingleton<IScreenProvider, PricingScreens>();   // FIX-01d
        services.AddSingleton<IScreenProvider, PurchasingScreens>(); // FIX-01d
        services.AddSingleton<IScreenProvider, UsersScreens>();     // FIX-01e
    }
}

