using System.Windows.Input;
using Catalog.UI.ViewModels;
using Integration.Tests;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Platform.Presentation.Actions;
using UI.Tests.Pos;
using static Integration.Tests.FailureTestKit;

namespace UI.Tests.Catalog;

/// <summary>
/// MISS-15a (owner's choices 2026-12-21) on the production-like offline desktop: "Print labels..." on the Products screen puts the products
/// chosen in a panel with how many labels each; Print sends them to the label printer with the till's price and the SKU (no barcode).
/// </summary>
[Collection(nameof(RealDesktop))]
public sealed class LabelsOnRealDesktopTests
{
    private static async Task Run(ProductsViewModel vm, ICommand command, object? parameter = null)
    {
        Assert.True(command.CanExecute(parameter), "the command was not executable");
        command.Execute(parameter);
        for (var i = 0; i < 1000 && vm.IsBusy; i++) await Task.Delay(10);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task Products_chosen_get_their_labels_on_the_label_printer()
    {
        await using var desktop = await OfflineDesktop.StartAsync();
        var shop = await CreateShopAsync(desktop.Services, name: "Cola Can", salePrice: 2.5m);
        var vm = new ProductsViewModel(new UiActionRunner(desktop.Services.GetRequiredService<IServiceScopeFactory>(), NullLogger<UiActionRunner>.Instance));
        await vm.OnNavigatedToAsync();

        Assert.True(vm.CanPrintLabels);
        var row = Assert.Single(vm.Products, p => p.Product.Sku == shop.Sku);
        await Run(vm, vm.LabelRowCommand, row);
        vm.AddLabels([row]);   // chosen again: still once
        Assert.True(vm.IsLabelsOpen);
        var line = Assert.Single(vm.LabelLines);
        Assert.Equal("1", line.CopiesText);

        line.CopiesText = "0";
        await Run(vm, vm.PrintLabelsCommand);
        Assert.NotNull(vm.ErrorMessage);
        Assert.Empty(desktop.Labels.Printed);

        line.CopiesText = "4";
        await Run(vm, vm.PrintLabelsCommand);
        Assert.Null(vm.ErrorMessage);
        Assert.False(vm.IsLabelsOpen);
        var label = Assert.Single(desktop.Labels.Printed);
        Assert.Equal(("Cola Can", shop.Sku, 2.5m, 4), (label.ProductName, label.Code, label.Price, label.Copies));
    }
}
