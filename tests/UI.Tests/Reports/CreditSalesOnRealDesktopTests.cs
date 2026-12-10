using System.Globalization;
using System.Windows.Input;
using CustomerAccounts.Application.Commands;
using Customers.Application.Commands;
using Integration.Tests;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Platform.Application.Abstractions.Authorization;
using Platform.Presentation.Actions;
using Platform.Presentation.Mvvm;
using POS.UI.ViewModels;
using Reporting.UI.Resources;
using Reporting.UI.ViewModels;
using Sales.UI.ViewModels;
using UI.Tests.Pos;
using static Integration.Tests.FailureTestKit;

namespace UI.Tests.Reports;

/// <summary>
/// MISS-12c (owner's choices) on the production-like offline desktop: a sale partly on a customer's account and a payment towards it, made
/// at the till, show in the Business overview as "Sold on account", "Payments on accounts" and "Money taken", and in Sales history's
/// "On account" column.
/// </summary>
[Collection(nameof(RealDesktop))]
public sealed class CreditSalesOnRealDesktopTests
{
    private static UiActionRunner Runner(IServiceProvider services)
        => new(services.GetRequiredService<IServiceScopeFactory>(), NullLogger<UiActionRunner>.Instance);

    private static async Task Run(ViewModelBase vm, ICommand command, object? parameter = null)
    {
        Assert.True(command.CanExecute(parameter), "the command was not executable");
        command.Execute(parameter);
        for (var i = 0; i < 1000 && vm.IsBusy; i++) await Task.Delay(10);
        Assert.False(vm.IsBusy);
    }

    private static string N(decimal value) => value.ToString("N2", CultureInfo.CurrentCulture);

    [Fact]
    public async Task A_sale_on_account_and_a_payment_show_apart_from_the_money_taken()
    {
        await using var desktop = await OfflineDesktop.StartAsync();
        var shop = await CreateShopAsync(desktop.Services, salePrice: 2.5m, stock: 10m);
        using (var scope = desktop.Services.CreateScope())
        {
            var customer = await scope.ServiceProvider.GetRequiredService<CreateCustomerCommandHandler>().HandleAsync(new CreateCustomerCommand("C-1", "Sara Ahmed"));
            Assert.True(customer.IsSuccess);
            Assert.True((await scope.ServiceProvider.GetRequiredService<SetCreditTermsCommandHandler>().HandleAsync(new SetCreditTermsCommand(customer.Value, 100m, 30))).IsSuccess);
        }

        // at the till: 10.00 - 4.00 in cash, the rest on Sara's account; then she pays 2.50 towards it
        var pos = new PosViewModel(Runner(desktop.Services), desktop.Services.GetRequiredService<ICurrentUser>());
        await pos.OnNavigatedToAsync();
        await Run(pos, pos.OpenSessionCommand);
        (pos.ProductCode, pos.QuantityText) = (shop.Sku, "4");
        await Run(pos, pos.AddCommand);
        pos.CustomerSearch = "C-1";
        await Run(pos, pos.FindCustomerCommand);
        (pos.PaymentMethod, pos.PaymentAmountText) = (pos.PaymentMethods[0], 4m.ToString(CultureInfo.CurrentCulture));
        await Run(pos, pos.AddPaymentCommand);
        await Run(pos, pos.PutOnAccountCommand);
        Assert.Null(pos.ErrorMessage);
        pos.CustomerSearch = "C-1";
        await Run(pos, pos.FindCustomerCommand);
        await Run(pos, pos.StartAccountPaymentCommand);
        pos.AccountPaymentAmountText = 2.5m.ToString(CultureInfo.CurrentCulture);
        await Run(pos, pos.TakeAccountPaymentCommand);
        Assert.Null(pos.ErrorMessage);

        // the desktop host's TimeProvider stands still on 1 June 2026 (the accounts module uses it); Sales stamps the real time: a period
        // from May 2026 to today holds both
        var overview = new BusinessOverviewViewModel(Runner(desktop.Services)) { FromDate = new DateTime(2026, 5, 1), ToDate = DateTime.Today };
        await Run(overview, overview.ShowCommand);
        var sales = overview.Cards.Single(c => c.Title == ReportsText.SalesCard).Lines.ToDictionary(l => l.Label, l => l.Value);
        Assert.Equal(N(10m), sales[ReportsText.NetTakings]);
        Assert.Contains(N(6m), sales[ReportsText.SoldOnAccount]);
        Assert.Equal(N(2.5m), sales[ReportsText.AccountPayments]);
        Assert.Equal(N(6.5m), sales[ReportsText.MoneyTaken]);   // 10.00 - 6.00 on account + 2.50 paid in

        var history = new SalesHistoryViewModel(Runner(desktop.Services));
        await history.OnNavigatedToAsync();
        Assert.Equal(N(6m), Assert.Single(history.Sales).OnAccountText);
    }
}
