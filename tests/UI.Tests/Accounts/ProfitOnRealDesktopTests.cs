using System.IO.Compression;
using System.Windows.Input;
using Accounting.Application.Commands;
using Accounting.Contracts.Models;
using Accounting.UI.ViewModels;
using Integration.Tests;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Platform.Presentation.Actions;
using Platform.Presentation.Mvvm;
using POS.Contracts.Interfaces;
using POS.Contracts.Models;
using Reporting.UI.ViewModels;
using UI.Tests.Pos;
using static Integration.Tests.FailureTestKit;

namespace UI.Tests.Accounts;

/// <summary>
/// MISS-13d (owner's choices 2026-12-12) on the production-like offline desktop: a till sale and an expense make the Profit screen's figures
/// (by day and by month), "Export to Excel" writes the workbook, and the Business overview shows the Profit card.
/// </summary>
[Collection(nameof(RealDesktop))]
public sealed class ProfitOnRealDesktopTests
{
    private static UiActionRunner Runner(IServiceProvider services)
        => new(services.GetRequiredService<IServiceScopeFactory>(), NullLogger<UiActionRunner>.Instance);

    private static async Task Settle(ViewModelBase vm)
    {
        for (var i = 0; i < 1000 && vm.IsBusy; i++) await Task.Delay(10);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task A_sale_and_an_expense_make_the_profit_the_workbook_and_the_overview_card()
    {
        await using var desktop = await OfflineDesktop.StartAsync();
        var shop = await CreateShopAsync(desktop.Services);   // Cola, 2.50, cost 1.00 (no tax)
        var clock = desktop.Services.GetRequiredService<TimeProvider>();
        using (var scope = desktop.Services.CreateScope())
        {
            var pos = scope.ServiceProvider.GetRequiredService<IPOSService>();
            var session = await pos.OpenSessionAsync("cashier-1", shop.WarehouseId);
            var cart = await pos.StartCartAsync(session.SessionId);
            Assert.True((await pos.AddProductAsync(cart.CartId, shop.Sku, 4m)).IsSuccess);
            Assert.True((await pos.CheckoutAsync(cart.CartId, payment: new POSPaymentRequest(POSPaymentMethod.Cash, TenderedAmount: 10m))).IsSuccess);
        }

        using (var scope = desktop.Services.CreateScope())
        {
            var category = await scope.ServiceProvider.GetRequiredService<ExpenseCategoryCommandsHandler>().HandleAsync(new AddExpenseCategoryCommand("Water"));
            var spent = await scope.ServiceProvider.GetRequiredService<ExpenseCommandsHandler>().HandleAsync(new RecordExpenseCommand(
                DateOnly.FromDateTime(clock.GetLocalNow().DateTime), category.Value.CategoryId, 1.5m, AccountingPaymentMethodContract.BankTransfer));
            Assert.True(spent.IsSuccess, spent.IsFailure ? spent.Error.Description : null);
        }

        var vm = new ProfitViewModel(Runner(desktop.Services), clock);
        await vm.OnNavigatedToAsync();
        // the test host's clock is fixed (2026-06-01, the expense's day) while Sales stamps the sale with the real time: show both days
        (vm.From, vm.To) = (clock.GetLocalNow().Date, DateTime.Today);
        vm.ShowCommand.Execute(null);
        await Settle(vm);

        Assert.Null(vm.ErrorMessage);
        var net = decimal.Parse(vm.NetText!.Trim('‎', '-'));
        Assert.Equal((10m, 4m, 6m, 1.5m), (decimal.Parse(vm.NetSalesText!), decimal.Parse(vm.CostText!), decimal.Parse(vm.GrossText!), decimal.Parse(vm.ExpensesText!)));
        Assert.Equal(4.5m, net);
        Assert.False(vm.IsLoss);
        Assert.Equal(2, vm.Lines.Count);   // the expense's day and the sale's day
        vm.ByMonth = true;
        Assert.Equal(2, vm.Lines.Count);
        Assert.Equal("1", vm.Lines[^1].SaleCountText);

        var path = Path.Combine(Path.GetTempPath(), $"matjar-accounts-{Guid.NewGuid():N}.xlsx");
        try
        {
            await vm.ExportAsync(path);
            Assert.Null(vm.ErrorMessage);
            Assert.Contains(Path.GetFileName(path), vm.StatusMessage);
            using (var zip = ZipFile.OpenRead(path))
                Assert.Equal(4, zip.Entries.Count(e => e.FullName.StartsWith("xl/worksheets/", StringComparison.Ordinal)));

            // Arabic chosen in the header while the thread still has the old language: the sheets read right to left
            Platform.Presentation.Localization.UiCulture.Apply("ar");
            System.Globalization.CultureInfo.CurrentUICulture = System.Globalization.CultureInfo.GetCultureInfo("en");
            await vm.ExportAsync(path);
            using var arabic = ZipFile.OpenRead(path);
            using var sheet = new StreamReader(arabic.GetEntry("xl/worksheets/sheet1.xml")!.Open());
            Assert.Contains("rightToLeft=\"1\"", sheet.ReadToEnd());
        }
        finally
        {
            Platform.Presentation.Localization.UiCulture.Apply("en");
            if (File.Exists(path)) File.Delete(path);
        }

        var overview = new BusinessOverviewViewModel(Runner(desktop.Services));
        await overview.OnNavigatedToAsync();
        await Settle(overview);
        var card = Assert.Single(overview.Cards, c => c.Title == Reporting.UI.Resources.ReportsText.ProfitCard);
        Assert.True(card.IsAvailable, card.Message);
        Assert.Equal(5, card.Lines.Count);
    }
}
