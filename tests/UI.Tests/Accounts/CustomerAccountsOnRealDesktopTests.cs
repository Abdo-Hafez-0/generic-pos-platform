using System.Globalization;
using System.Windows.Input;
using CashManagement.Contracts.Interfaces;
using CustomerAccounts.UI.Resources;
using CustomerAccounts.UI.ViewModels;
using Customers.Application.Commands;
using Integration.Tests;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Platform.Presentation.Actions;
using Platform.Presentation.Mvvm;
using Platform.Presentation.Screens;
using UI.Tests.Pos;
using static Integration.Tests.FailureTestKit;

namespace UI.Tests.Accounts;

/// <summary>
/// MISS-12c (owner's choices 2026-12-10) on the production-like offline desktop: the Customer accounts screen lists customers with their
/// accounts; the panel beside it sets the credit terms and the opening balance, takes a payment and pays out money in the customer's favour
/// (through the till's cash desk: the drawer moves for cash); "Only owing" is the overdue list; the statement shows the entries full width;
/// the Customers screen's "Account..." opens the chosen customer's account.
/// </summary>
[Collection(nameof(RealDesktop))]
public sealed class CustomerAccountsOnRealDesktopTests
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

    private static async Task<(Guid Sara, Guid Omar)> CustomersAsync(OfflineDesktop desktop)
    {
        using var scope = desktop.Services.CreateScope();
        var create = scope.ServiceProvider.GetRequiredService<CreateCustomerCommandHandler>();
        var sara = await create.HandleAsync(new CreateCustomerCommand("C-1", "Sara Ahmed"));
        var omar = await create.HandleAsync(new CreateCustomerCommand("C-2", "Omar Hassan"));
        Assert.True(sara.IsSuccess && omar.IsSuccess);
        return (sara.Value, omar.Value);
    }

    private static async Task<decimal> DrawerAsync(OfflineDesktop desktop)
    {
        using var scope = desktop.Services.CreateScope();
        return (await scope.ServiceProvider.GetRequiredService<ICashSessionReader>().GetOpenSessionAsync("MAIN"))!.Balance;
    }

    [Fact]
    public async Task Terms_an_opening_balance_and_a_payment_from_the_panel_then_the_statement_full_width()
    {
        await using var desktop = await OfflineDesktop.StartAsync();
        await CreateShopAsync(desktop.Services);   // the drawer is open with 50
        var (sara, _) = await CustomersAsync(desktop);
        var vm = new CustomerAccountsViewModel(Runner(desktop.Services));
        await vm.OnNavigatedToAsync();

        Assert.True(vm.CanManage && vm.CanTakeMoney);
        Assert.Equal(["C-1", "C-2"], vm.Accounts.Select(a => a.Row.Code));
        Assert.Equal(("–", AccountsText.NoCredit), (vm.Accounts[0].OwesText, vm.Accounts[0].LimitText));

        vm.Selected = vm.Accounts.Single(a => a.Row.CustomerId == sara);
        await Run(vm, vm.TermsCommand);
        (vm.LimitText, vm.DaysText) = ("500", "15");
        await Run(vm, vm.SaveFormCommand);
        Assert.Null(vm.ErrorMessage);
        Assert.Equal(N(500m), vm.Selected!.LimitText);

        await Run(vm, vm.OpeningCommand);
        (vm.AmountText, vm.NoteText) = ("120", "from the notebook");
        await Run(vm, vm.SaveFormCommand);
        Assert.Equal(N(120m), vm.Selected!.OwesText);
        Assert.False(vm.OpeningCommand.CanExecute(null));                     // entered once

        await Run(vm, vm.ReceiveCommand);
        Assert.Equal(120m.ToString("0.00", CultureInfo.CurrentCulture), vm.AmountText);   // starts at what they owe
        vm.AmountText = "50";
        await Run(vm, vm.SaveFormCommand);
        Assert.Null(vm.ErrorMessage);
        Assert.Contains("P-", vm.StatusMessage);
        Assert.Equal(N(70m), vm.Selected!.OwesText);
        Assert.Equal(100m, await DrawerAsync(desktop));                       // cash into this computer's drawer

        vm.OnlyOwing = true;                                                  // the overdue list
        for (var i = 0; i < 200 && vm.IsBusy; i++) await Task.Delay(10);
        Assert.Equal(["C-1"], vm.Accounts.Select(a => a.Row.Code));

        vm.Selected = vm.Accounts.Single();
        vm.StatementFrom = OfflineDesktop.Start.LocalDateTime.Date.AddDays(-1);   // the desktop's clock stands on 1 June 2026
        vm.StatementTo = OfflineDesktop.Start.LocalDateTime.Date.AddDays(1);
        await Run(vm, vm.StatementCommand);
        Assert.True(vm.IsStatementShown);
        Assert.False(vm.IsListShown);
        Assert.Collection(vm.StatementLines,
            opening => Assert.Equal((AccountsText.KindOpening, N(120m), "from the notebook"), (opening.WhatText, opening.ChargedText, opening.Note)),
            payment => Assert.Equal((N(50m), N(70m)), (payment.PaidText, payment.BalanceText)));
        Assert.StartsWith(AccountsText.KindPayment + " ‎P-", vm.StatementLines[1].WhatText);
        Assert.Equal((N(0m), N(70m)), (vm.OpeningBalanceText, vm.ClosingBalanceText));

        await Run(vm, vm.BackToAccountsCommand);
        Assert.True(vm.IsListShown);
    }

    [Fact]
    public async Task Money_in_their_favour_is_paid_out_never_more_and_a_card_deposit_leaves_the_drawer_alone()
    {
        await using var desktop = await OfflineDesktop.StartAsync();
        await CreateShopAsync(desktop.Services);
        var (_, omar) = await CustomersAsync(desktop);
        var vm = new CustomerAccountsViewModel(Runner(desktop.Services));
        await vm.OnNavigatedToAsync();
        vm.Selected = vm.Accounts.Single(a => a.Row.CustomerId == omar);
        Assert.False(vm.PayOutCommand.CanExecute(null));                     // nothing in his favour yet

        await Run(vm, vm.ReceiveCommand);
        (vm.AmountText, vm.IsCard) = ("30", true);                            // a deposit by card
        await Run(vm, vm.SaveFormCommand);
        Assert.Equal((N(30m), 50m), (vm.Selected!.InFavourText, await DrawerAsync(desktop)));

        await Run(vm, vm.PayOutCommand);
        Assert.Equal(30m.ToString("0.00", CultureInfo.CurrentCulture), vm.AmountText);   // starts at what is in his favour
        vm.AmountText = "31";
        await Run(vm, vm.SaveFormCommand);
        Assert.NotNull(vm.ErrorMessage);                                      // never more than is in his favour
        Assert.True(vm.IsMoneyForm);

        vm.AmountText = "10";
        await Run(vm, vm.SaveFormCommand);
        Assert.Null(vm.ErrorMessage);
        Assert.Equal((N(20m), 40m), (vm.Selected!.InFavourText, await DrawerAsync(desktop)));   // cash out of the drawer
    }

    [Fact]
    public async Task Account_on_the_Customers_screen_opens_the_chosen_customers_account()
    {
        await using var desktop = await OfflineDesktop.StartAsync();
        var (_, omar) = await CustomersAsync(desktop);
        var vm = new CustomerAccountsViewModel(Runner(desktop.Services));
        await vm.OnNavigatedToAsync();

        await vm.OnRequestAsync(new ScreenRequest(ScreenRequests.CustomerAccount, omar));

        Assert.Equal("C-2 Omar Hassan", vm.SelectedTitle);
        Assert.Equal(omar, Assert.Single(vm.Accounts).Row.CustomerId);
    }
}
