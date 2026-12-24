using Accounting.UI.Screens;
using Client.Desktop.Screens;
using Client.Desktop.Screens.Licensing;
using Client.Desktop.Shell;
using Client.Licensing.Application;
using CustomerAccounts.Application.Commands;
using CustomerAccounts.UI.Screens;
using Customers.Application.Commands;
using Customers.Application.Queries;
using Customers.UI.Screens;
using Fiscal.UI.Screens;
using Integration.Tests;
using Licensing.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Platform.Application.Abstractions.Authorization;
using Platform.Application.Abstractions.Licensing;
using Platform.Presentation.Actions;
using Platform.Presentation.Screens;
using POS.Contracts.Interfaces;
using POS.Contracts.Models;
using POS.UI.Screens;
using Purchasing.UI.Screens;
using Suppliers.UI.Screens;
using Tests.Common.Security;
using UI.Tests.Pos;
using static Integration.Tests.FailureTestKit;

namespace UI.Tests.Licensing;

/// <summary>
/// MISS-18b on the production-like offline desktop with really signed licenses: what each package opens, and a shop going from the trial down
/// to Till - what it entered stays, credit is no longer given but can still be collected, and Shop opens it all again.
/// </summary>
[Collection(nameof(RealDesktop))]
public sealed class PackagesOnRealDesktopTests
{
    private static async Task<T> InScopeAsync<T>(OfflineDesktop desktop, Func<IServiceProvider, Task<T>> work)
    {
        using var scope = desktop.Services.CreateScope();
        return await work(scope.ServiceProvider);
    }

    private static async Task<ShellViewModel> ShellAsync(OfflineDesktop desktop)
    {
        var services = desktop.Services;
        var licensing = services.GetRequiredService<ILicenseEntitlementService>();
        var navigation = new NavigationBuilder(
            [new DesktopScreens(), new PosScreens(), new CustomersScreens(), new CustomerAccountsScreens(), new SuppliersScreens(), new PurchasingScreens(), new AccountingScreens(), new FiscalScreens()],
            services.GetRequiredService<ICapabilityCatalog>(), licensing, new PackageOffers(licensing));
        var shell = new ShellViewModel(new UiActionRunner(services.GetRequiredService<IServiceScopeFactory>(), NullLogger<UiActionRunner>.Instance), navigation,
            services.GetRequiredService<ICurrentUser>(), new FakeScreenFactory(), services.GetRequiredService<ILicenseService>());
        await shell.RefreshAsync();
        return shell;
    }

    private static string Menu(ShellViewModel shell, ScreenAvailability availability)
        => string.Join(" ", shell.Groups.SelectMany(g => g.Entries).Where(e => e.Availability == availability).Select(e => e.Screen.Id).Order(StringComparer.Ordinal));

    private static void Issue(SignedLicenseWorld licenses, ProductPlan plan, params ProductExtra[] extras)
        => licenses.Issue(OfflineDesktop.Start, OfflineDesktop.Start.AddYears(1), [.. ProductPlans.ModulesOf(plan, extras)]);

    [Theory]
    [InlineData("till", "", "accounts.profit fiscal.receipts purchasing.orders suppliers.list", "accounts.customers accounts.expenses accounts.suppliers customers.list")]
    [InlineData("till", "e-receipts", "accounts.profit purchasing.orders suppliers.list", "accounts.customers accounts.expenses accounts.suppliers customers.list")]
    [InlineData("shop", "", "accounts.profit fiscal.receipts", "accounts.expenses accounts.suppliers")]
    [InlineData("shop-plus", "", "fiscal.receipts", "")]
    [InlineData("shop-plus", "e-receipts", "", "")]
    public async Task Each_package_locks_what_it_leaves_out_and_keeps_the_shops_records_readable(string plan, string extra, string locked, string readOnly)
    {
        var clock = new TestClock(OfflineDesktop.Start);
        using var licenses = new SignedLicenseWorld(OfflineDesktop.Start, clock);
        Issue(licenses, ProductPlans.FindPlan(plan)!, [.. ProductPlans.Extras.Where(e => e.Id == extra)]);
        await using var desktop = await OfflineDesktop.StartAsync(null, keepFiles: false, licenses, clock);

        var shell = await ShellAsync(desktop);

        Assert.Equal(locked, Menu(shell, ScreenAvailability.LicenseLocked));
        Assert.Equal(readOnly, Menu(shell, ScreenAvailability.ReadOnly));
        Sold(await SellForCashAsync(desktop, await CreateShopAsync(desktop.Services)));   // every package sells
    }

    [Fact]
    public async Task From_the_trial_down_to_Till_nothing_is_lost_and_Shop_opens_it_again()
    {
        var clock = new TestClock(OfflineDesktop.Start);
        using var licenses = new SignedLicenseWorld(OfflineDesktop.Start, clock) { Features = [ProductPlans.TrialFeature] };
        licenses.Issue(OfflineDesktop.Start, OfflineDesktop.Start.AddDays(ProductPlans.TrialDays), [.. ProductPlans.Modules.Select(m => m.Id)]);

        Shop shop;
        Guid customer;
        string folder;
        await using (var trial = await OfflineDesktop.StartAsync(null, keepFiles: true, licenses, clock))
        {
            folder = trial.Host.Folder;
            Assert.Equal((string.Empty, string.Empty), (Menu(await ShellAsync(trial), ScreenAvailability.LicenseLocked), Menu(await ShellAsync(trial), ScreenAvailability.ReadOnly)));
            shop = await CreateShopAsync(trial.Services);
            var created = await InScopeAsync(trial, sp => sp.GetRequiredService<CreateCustomerCommandHandler>().HandleAsync(new CreateCustomerCommand("C-1", "Ahmed Ali")));
            customer = created.Value;
            Assert.True((await InScopeAsync(trial, sp => sp.GetRequiredService<SetCreditTermsCommandHandler>().HandleAsync(new SetCreditTermsCommand(customer, 500m, 30)))).IsSuccess);
            Sold(await SellOnCreditAsync(trial, shop, customer));
        }

        try
        {
            licenses.Features = [];
            Issue(licenses, ProductPlans.Till);
            decimal owed;
            await using (var till = await OfflineDesktop.StartAsync(folder, keepFiles: true, licenses, clock))
            {
                var customers = await InScopeAsync(till, sp => sp.GetRequiredService<ListCustomersQueryHandler>().HandleAsync(new ListCustomersQuery()));
                Assert.Contains(customers.Value.Items, c => c.Name == "Ahmed Ali");
                owed = (await InScopeAsync(till, sp => sp.GetRequiredService<IPOSReader>().GetCustomerAccountAsync(customer)))!.Balance;
                Assert.True(owed > 0m);

                var credit = await SellOnCreditAsync(till, shop, customer);   // no new credit...
                Assert.Equal(SecurityErrors.LicenseRestrictedCode, credit.ErrorCode);
                var added = await InScopeAsync(till, sp => sp.GetRequiredService<CreateCustomerCommandHandler>().HandleAsync(new CreateCustomerCommand("C-2", "Someone new")));
                Assert.Equal(SecurityErrors.LicenseRestrictedCode, added.Error.Code);
                Sold(await SellForCashAsync(till, shop));   // ...but the till sells as before
            }

            Issue(licenses, ProductPlans.Shop);
            await using var back = await OfflineDesktop.StartAsync(folder, keepFiles: false, licenses, clock);
            Assert.Equal(owed, (await InScopeAsync(back, sp => sp.GetRequiredService<IPOSReader>().GetCustomerAccountAsync(customer)))!.Balance);
            Sold(await SellOnCreditAsync(back, shop, customer));
        }
        finally
        {
            IntegrationHost.DeleteFolder(folder);
        }
    }

    private static void Sold(POSCheckoutResult sale) => Assert.True(sale.IsSuccess, $"{sale.ErrorCode}: {sale.ErrorMessage}");

    private static async Task<POSCheckoutResult> SellForCashAsync(OfflineDesktop desktop, Shop shop)
    {
        var (_, cartId) = await OpenCartAsync(desktop.Services, shop, 1m);
        return await CheckoutAsync(desktop.Services, cartId);
    }

    private static async Task<POSCheckoutResult> SellOnCreditAsync(OfflineDesktop desktop, Shop shop, Guid customer)
    {
        var (_, cartId) = await OpenCartAsync(desktop.Services, shop, 1m);
        Assert.True((await InScopeAsync(desktop, sp => sp.GetRequiredService<IPOSService>().SetCustomerAsync(cartId, customer))).IsSuccess);
        var total = (await InScopeAsync(desktop, sp => sp.GetRequiredService<IPOSReader>().GetCartAsync(cartId)))!.Total;
        return await InScopeAsync(desktop, sp => sp.GetRequiredService<IPOSService>().CheckoutWithPaymentsAsync(cartId, [new POSPaymentRequest(POSPaymentMethod.Account, Amount: total)]));
    }
}
