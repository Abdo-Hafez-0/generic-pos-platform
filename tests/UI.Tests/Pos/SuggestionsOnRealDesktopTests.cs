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
/// MISS-14a (owner's choices 2026-12-19) through the cashier screen on the production-like offline desktop: typing shows the matching
/// products after a short pause; a tap adds one with the quantity typed; the arrow keys and Enter add the one picked; nothing that matches
/// shows nothing; the exact code typed still adds at once.
/// </summary>
[Collection(nameof(RealDesktop))]
public sealed class SuggestionsOnRealDesktopTests
{
    private static async Task Run(PosViewModel vm, ICommand command, object? parameter = null)
    {
        Assert.True(command.CanExecute(parameter), "the command was not executable");
        command.Execute(parameter);
        for (var i = 0; i < 1000 && vm.IsBusy; i++) await Task.Delay(10);
        Assert.False(vm.IsBusy);
    }

    private static async Task<bool> OpensAsync(PosViewModel vm)
    {
        for (var i = 0; i < 300 && !vm.IsSuggestionsOpen; i++) await Task.Delay(10);
        return vm.IsSuggestionsOpen;
    }

    [Fact]
    public async Task Typing_suggests_products_and_a_tap_or_the_arrow_keys_add_one()
    {
        var delay = PosViewModel.SuggestionDelay;
        PosViewModel.SuggestionDelay = TimeSpan.FromMilliseconds(30);
        try
        {
            await using var desktop = await OfflineDesktop.StartAsync();
            var services = desktop.Services;
            var shop = await CreateShopAsync(services, name: "Cola Can", salePrice: 2.5m, stock: 10m);
            var vm = new PosViewModel(new UiActionRunner(services.GetRequiredService<IServiceScopeFactory>(), NullLogger<UiActionRunner>.Instance), services.GetRequiredService<ICurrentUser>());
            await vm.OnNavigatedToAsync();
            await Run(vm, vm.OpenSessionCommand);

            // a word of the name, one letter wrong
            vm.ProductCode = "cloa";
            Assert.True(await OpensAsync(vm));
            var row = Assert.Single(vm.Suggestions);
            Assert.Equal(("Cola Can", shop.Sku), (row.Name, row.Product.Sku));
            Assert.Equal(2.5m.ToString("N2"), row.PriceText);

            vm.QuantityText = "3";
            await Run(vm, vm.ChooseSuggestionCommand, row);
            Assert.Equal(3m, vm.Items.Single().Quantity);
            Assert.False(vm.IsSuggestionsOpen);
            Assert.Equal(string.Empty, vm.ProductCode);
            Assert.Null(vm.ErrorMessage);

            // the arrow key picks it, Enter adds it
            vm.ProductCode = "can";
            Assert.True(await OpensAsync(vm));
            vm.NextSuggestionCommand.Execute(null);
            Assert.Same(vm.Suggestions[0], vm.Highlighted);
            await Run(vm, vm.AddCommand);
            Assert.Equal(4m, vm.Items.Single().Quantity);

            // nothing matches: nothing is shown
            vm.ProductCode = "zzzz";
            await Task.Delay(300);
            Assert.False(vm.IsSuggestionsOpen);
            Assert.Empty(vm.Suggestions);

            // the exact code still adds at once (as a scan typed by the scanner does)
            vm.ProductCode = shop.Sku;
            await Run(vm, vm.AddCommand);
            Assert.Equal(5m, vm.Items.Single().Quantity);
        }
        finally
        {
            PosViewModel.SuggestionDelay = delay;
        }
    }
}
