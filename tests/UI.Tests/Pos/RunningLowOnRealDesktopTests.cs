using System.Windows.Input;
using Catalog.Application.Commands;
using Integration.Tests;
using Inventory.UI.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Platform.Application.Abstractions.Authorization;
using Platform.Presentation.Actions;
using Platform.Presentation.Mvvm;
using POS.UI.ViewModels;
using static Integration.Tests.FailureTestKit;

namespace UI.Tests.Pos;

/// <summary>
/// MISS-14c (owner's choices 2026-12-19) on the production-like offline desktop: the till says when a product added leaves its level or
/// fewer in the till's warehouse (the shop-wide 5, or the product's own reorder level); the Stock screen lists what is running low and
/// changes the shop-wide number.
/// </summary>
[Collection(nameof(RealDesktop))]
public sealed class RunningLowOnRealDesktopTests
{
    private static UiActionRunner Runner(IServiceProvider services) => new(services.GetRequiredService<IServiceScopeFactory>(), NullLogger<UiActionRunner>.Instance);

    private static async Task Run(ViewModelBase vm, ICommand command)
    {
        Assert.True(command.CanExecute(null), "the command was not executable");
        command.Execute(null);
        for (var i = 0; i < 1000 && vm.IsBusy; i++) await Task.Delay(10);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task The_till_says_what_is_left_once_a_product_runs_low_and_the_stock_screen_lists_it()
    {
        await using var desktop = await OfflineDesktop.StartAsync();
        var services = desktop.Services;
        var shop = await CreateShopAsync(services, name: "Cola", stock: 10m);
        var vm = new PosViewModel(Runner(services), services.GetRequiredService<ICurrentUser>());
        await vm.OnNavigatedToAsync();
        await Run(vm, vm.OpenSessionCommand);

        // 3 in the cart: 7 left, above the shop-wide 5
        (vm.ProductCode, vm.QuantityText) = (shop.Sku, "3");
        await Run(vm, vm.AddCommand);
        Assert.Null(vm.RunningLowNotice);

        // 3 more: 4 left once this sale is done
        (vm.ProductCode, vm.QuantityText) = (shop.Sku, "3");
        await Run(vm, vm.AddCommand);
        Assert.True(vm.HasRunningLowNotice);
        Assert.Contains("4", vm.RunningLowNotice);
        Assert.Contains("Cola", vm.RunningLowNotice);

        // the product's own level of 2: with 7 in the cart, 3 are left - above it
        using (var scope = services.CreateScope())
            Assert.True((await scope.ServiceProvider.GetRequiredService<SetReorderLevelCommandHandler>().HandleAsync(new SetReorderLevelCommand(shop.ProductId, 2m))).IsSuccess);
        (vm.ProductCode, vm.QuantityText) = (shop.Sku, "1");
        await Run(vm, vm.AddCommand);
        Assert.Null(vm.RunningLowNotice);

        // the Stock screen: nothing is sold yet (10 on hand), Cola's own level is 2 - nothing running low
        var stock = new StockViewModel(Runner(services));
        await stock.OnNavigatedToAsync();
        Assert.Empty(stock.RunningLow);
        Assert.Equal("5", stock.ShopWideText);

        using (var scope = services.CreateScope())
            Assert.True((await scope.ServiceProvider.GetRequiredService<SetReorderLevelCommandHandler>().HandleAsync(new SetReorderLevelCommand(shop.ProductId, null))).IsSuccess);
        stock.ShopWideText = "10";   // its own level cleared: the shop-wide 10 applies
        await Run(stock, stock.SaveShopWideCommand);
        Assert.Null(stock.ErrorMessage);
        var row = Assert.Single(stock.RunningLow);
        Assert.Equal(("Cola", "10"), (row.Item.ProductName, row.LeftText));
        Assert.Contains("10", row.LevelText);
        Assert.Contains("1", stock.RunningLowTabText);
    }
}
