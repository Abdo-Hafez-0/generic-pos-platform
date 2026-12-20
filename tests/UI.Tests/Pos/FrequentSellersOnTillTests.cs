using System.Windows.Input;
using Integration.Tests;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Platform.Application.Abstractions.Authorization;
using Platform.Presentation.Actions;
using POS.UI.ViewModels;
using static Integration.Tests.FailureTestKit;

namespace UI.Tests.Pos;

/// <summary>
/// MISS-14b (owner's choices 2026-12-19) through the cashier screen on the real modules (the integration host: its clock is the computer's,
/// as the sales are stamped): what sold lately is a button when the till is opened or resumed, and a tap adds one of it.
/// </summary>
[Collection(HostCollection.Name)]
public sealed class FrequentSellersOnTillTests
{
    private static async Task Run(PosViewModel vm, ICommand command, object? parameter = null)
    {
        Assert.True(command.CanExecute(parameter), "the command was not executable");
        command.Execute(parameter);
        for (var i = 0; i < 1000 && vm.IsBusy; i++) await Task.Delay(10);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task A_product_sold_lately_is_a_button_when_the_till_is_resumed_and_a_tap_adds_one()
    {
        await using var host = await IntegrationHost.StartAllAsync();
        var shop = await CreateShopAsync(host.Services, name: "Cola Can", stock: 20m);
        await OpenCashDrawerAsync(host.Services);
        var (_, cartId) = await OpenCartAsync(host.Services, shop, 2m);
        Assert.True((await CheckoutAsync(host.Services, cartId)).IsSuccess);

        var vm = new PosViewModel(new UiActionRunner(host.Services.GetRequiredService<IServiceScopeFactory>(), NullLogger<UiActionRunner>.Instance),
            host.Services.GetRequiredService<ICurrentUser>());
        await vm.OnNavigatedToAsync();   // the till the sale was made on is resumed (the signed-in user's)
        Assert.True(vm.HasOpenSession);

        Assert.True(vm.HasFrequentSellers);
        var button = Assert.Single(vm.FrequentSellers);
        Assert.Equal(("Cola Can", 2.5m.ToString("N2")), (button.Name, button.PriceText));

        vm.QuantityText = "5";   // the owner's rule: a frequent seller adds one, whatever the quantity box says
        await Run(vm, vm.AddFrequentCommand, button);
        Assert.Null(vm.ErrorMessage);
        Assert.Equal(1m, vm.Items.Single().Quantity);
        await Run(vm, vm.AddFrequentCommand, button);
        Assert.Equal(2m, vm.Items.Single().Quantity);
    }
}
