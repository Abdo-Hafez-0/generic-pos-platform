using System.Globalization;
using System.Windows.Input;
using Integration.Tests;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Platform.Presentation.Actions;
using Platform.Presentation.Mvvm;
using Purchasing.UI.ViewModels;
using Suppliers.Application.Commands;
using UI.Tests.Pos;
using static Integration.Tests.FailureTestKit;

namespace UI.Tests.Purchasing;

/// <summary>
/// MISS-15b (owner's choices 2026-12-21) on the production-like offline desktop: right after a delivery is received, the screen offers its
/// labels - the quantity that arrived as the number of each - and prints them on the label printer; "Not now" drops the offer.
/// </summary>
[Collection(nameof(RealDesktop))]
public sealed class LabelsAfterReceivingOnRealDesktopTests
{
    private static async Task Run(ViewModelBase vm, ICommand command, object? parameter = null)
    {
        Assert.True(command.CanExecute(parameter), "the command was not executable");
        command.Execute(parameter);
        for (var i = 0; i < 1000 && vm.IsBusy; i++) await Task.Delay(10);
        Assert.False(vm.IsBusy);
    }

    private static string Number(decimal value) => value.ToString(CultureInfo.CurrentCulture);

    [Fact]
    public async Task The_labels_of_a_delivery_are_offered_with_the_quantity_that_arrived_and_printed()
    {
        await using var desktop = await OfflineDesktop.StartAsync();
        var shop = await CreateShopAsync(desktop.Services, name: "Cola Can", salePrice: 2.5m, stock: 10m);
        using (var scope = desktop.Services.CreateScope())
            Assert.True((await scope.ServiceProvider.GetRequiredService<CreateSupplierCommandHandler>().HandleAsync(new CreateSupplierCommand("S-001", "Fresh Water Co"))).IsSuccess);
        var vm = new PurchaseOrdersViewModel(new UiActionRunner(desktop.Services.GetRequiredService<IServiceScopeFactory>(), NullLogger<UiActionRunner>.Instance));
        await vm.OnNavigatedToAsync();

        await Run(vm, vm.NewOrderCommand);
        vm.SupplierText = "fresh";
        await Run(vm, vm.FindSupplierCommand);
        await Run(vm, vm.CreateCommand);
        (vm.LineCode, vm.LineQuantity, vm.LineCost) = (shop.Sku, Number(12m), Number(1.1m));
        await Run(vm, vm.AddLineCommand);
        await Run(vm, vm.SubmitCommand);
        Assert.False(vm.HasLabelOffer);

        // a first delivery of 5: offered 5 labels, dismissed
        vm.Lines.Single().ReceiveNow = Number(5m);
        await Run(vm, vm.ReceiveCommand);
        Assert.Null(vm.ErrorMessage);
        Assert.True(vm.HasLabelOffer);
        Assert.Equal(("Cola Can", "5"), (vm.ReceivedLabels.Single().Name, vm.ReceivedLabels.Single().CopiesText));
        await Run(vm, vm.DismissLabelsCommand);
        Assert.False(vm.HasLabelOffer);
        Assert.Empty(desktop.Labels.Printed);

        // the rest (7): offered 7, two fewer printed
        await Run(vm, vm.ReceiveCommand);
        Assert.Equal("7", vm.ReceivedLabels.Single().CopiesText);
        vm.ReceivedLabels.Single().CopiesText = "5";
        await Run(vm, vm.PrintReceivedLabelsCommand);
        Assert.Null(vm.ErrorMessage);
        Assert.False(vm.HasLabelOffer);
        var label = Assert.Single(desktop.Labels.Printed);
        Assert.Equal(("Cola Can", shop.Sku, 2.5m, 5), (label.ProductName, label.Code, label.Price, label.Copies));
    }
}
