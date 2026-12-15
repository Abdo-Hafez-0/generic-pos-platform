using System.Windows.Input;
using Accounting.UI.ViewModels;
using CashManagement.Contracts.Interfaces;
using Integration.Tests;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Platform.Presentation.Actions;
using Platform.Presentation.Mvvm;
using Platform.Presentation.Screens;
using Purchasing.Application.Commands;
using Suppliers.Application.Commands;
using UI.Tests.Pos;
using static Integration.Tests.FailureTestKit;

namespace UI.Tests.Accounts;

/// <summary>
/// MISS-13c (owner's choices 2026-12-12) on the production-like offline desktop: a received purchase order is owed to its supplier on the
/// Supplier accounts screen; the panel pays it in cash out of the drawer and enters another supplier's opening balance; the statement shows
/// the entries full width; the Suppliers screen's "Account..." opens the chosen supplier's account.
/// </summary>
[Collection(nameof(RealDesktop))]
public sealed class SupplierAccountsOnRealDesktopTests
{
    private static UiActionRunner Runner(IServiceProvider services)
        => new(services.GetRequiredService<IServiceScopeFactory>(), NullLogger<UiActionRunner>.Instance);

    private static async Task Run(ViewModelBase vm, ICommand command)
    {
        Assert.True(command.CanExecute(null), "the command was not executable");
        command.Execute(null);
        for (var i = 0; i < 1000 && vm.IsBusy; i++) await Task.Delay(10);
        Assert.False(vm.IsBusy);
    }

    private static async Task<(Guid Acme, Guid Bolt)> ReceivedOrderAsync(OfflineDesktop desktop, Shop shop)
    {
        using var scope = desktop.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var acme = await sp.GetRequiredService<CreateSupplierCommandHandler>().HandleAsync(new CreateSupplierCommand("SUP-1", "Acme Supplies"));
        var bolt = await sp.GetRequiredService<CreateSupplierCommandHandler>().HandleAsync(new CreateSupplierCommand("SUP-2", "Bolt Trading"));
        var order = await sp.GetRequiredService<CreatePurchaseOrderCommandHandler>().HandleAsync(new CreatePurchaseOrderCommand(acme.Value));
        Assert.True((await sp.GetRequiredService<AddPurchaseOrderLineCommandHandler>().HandleAsync(new AddPurchaseOrderLineCommand(order.Value, shop.Sku, 20m, 1.25m))).IsSuccess);
        Assert.True((await sp.GetRequiredService<SubmitPurchaseOrderCommandHandler>().HandleAsync(new SubmitPurchaseOrderCommand(order.Value))).IsSuccess);
        Assert.True((await sp.GetRequiredService<ReceivePurchaseOrderCommandHandler>().HandleAsync(new ReceivePurchaseOrderCommand(order.Value, shop.WarehouseId))).IsSuccess);
        return (acme.Value, bolt.Value);
    }

    [Fact]
    public async Task A_received_order_is_owed_paid_in_cash_from_the_panel_and_shown_on_the_statement()
    {
        await using var desktop = await OfflineDesktop.StartAsync();
        var shop = await CreateShopAsync(desktop.Services);   // the drawer is open with 50
        var (acme, bolt) = await ReceivedOrderAsync(desktop, shop);
        var vm = new SupplierAccountsViewModel(Runner(desktop.Services), desktop.Services.GetRequiredService<TimeProvider>());
        await vm.OnNavigatedToAsync();

        Assert.True(vm.CanManage && vm.CanUseCash, vm.ErrorMessage);
        Assert.Equal(["SUP-1", "SUP-2"], vm.Accounts.Select(a => a.Row.Code));
        Assert.Equal(25m, vm.Accounts[0].Account.Balance);

        vm.Selected = vm.Accounts[0];
        await Run(vm, vm.PayCommand);
        Assert.Equal(25m, decimal.Parse(vm.AmountText));   // what is owed, offered
        (vm.AmountText, vm.IsCash, vm.NoteText) = ("10", true, "Invoice 77");
        await Run(vm, vm.SaveFormCommand);
        Assert.Null(vm.ErrorMessage);
        Assert.Contains("MAIN", vm.StatusMessage);
        Assert.Equal(15m, vm.Selected!.Account.Balance);
        using (var scope = desktop.Services.CreateScope())
            Assert.Equal(40m, (await scope.ServiceProvider.GetRequiredService<ICashSessionReader>().GetOpenSessionAsync("MAIN"))!.Balance);

        await Run(vm, vm.StatementCommand);
        Assert.True(vm.IsStatementShown);
        Assert.Equal(2, vm.StatementLines.Count);
        Assert.Contains("PO", vm.StatementLines[0].WhatText);
        Assert.Contains("SP-", vm.StatementLines[1].WhatText);
        await Run(vm, vm.BackToListCommand);

        // the Suppliers screen's "Account..." for Bolt, then its opening balance in the shop's favour
        await vm.OnRequestAsync(new ScreenRequest(ScreenRequests.SupplierAccount, bolt));
        Assert.Equal(bolt, vm.Selected!.Row.SupplierId);
        await Run(vm, vm.OpeningCommand);
        vm.AmountText = "-30";
        await Run(vm, vm.SaveFormCommand);
        Assert.Null(vm.ErrorMessage);
        Assert.Equal((0m, 30m), (vm.Selected!.Account.Owed, vm.Selected.Account.InFavour));
        Assert.False(vm.OpeningCommand.CanExecute(null));   // entered once

        vm.OnlyOwing = true;
        for (var i = 0; i < 1000 && vm.IsBusy; i++) await Task.Delay(10);
        Assert.Equal(["SUP-1"], vm.Accounts.Select(a => a.Row.Code));
        Assert.Equal(acme, vm.Accounts[0].Row.SupplierId);
    }
}
