using System.Windows.Input;
using Accounting.UI.ViewModels;
using CashManagement.Contracts.Interfaces;
using Integration.Tests;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Platform.Presentation.Actions;
using Platform.Presentation.Mvvm;
using UI.Tests.Pos;
using static Integration.Tests.FailureTestKit;

namespace UI.Tests.Accounts;

/// <summary>
/// MISS-13b (owner's choices 2026-12-12) on the production-like offline desktop: the Expenses screen starts the shop's list of categories,
/// records an expense paid in cash out of the open drawer shift, corrects it, cancels it (the cash goes back), and changes the categories.
/// </summary>
[Collection(nameof(RealDesktop))]
public sealed class ExpensesOnRealDesktopTests
{
    private static UiActionRunner Runner(IServiceProvider services)
        => new(services.GetRequiredService<IServiceScopeFactory>(), NullLogger<UiActionRunner>.Instance);

    private static async Task Run(ViewModelBase vm, ICommand command, object? parameter = null)
    {
        Assert.True(command.CanExecute(parameter), "the command was not executable");
        command.Execute(parameter);
        await Settle(vm);
    }

    private static async Task Settle(ViewModelBase vm)
    {
        for (var i = 0; i < 1000 && vm.IsBusy; i++) await Task.Delay(10);
        Assert.False(vm.IsBusy);
    }

    private static async Task<decimal> DrawerAsync(OfflineDesktop desktop)
    {
        using var scope = desktop.Services.CreateScope();
        return (await scope.ServiceProvider.GetRequiredService<ICashSessionReader>().GetOpenSessionAsync("MAIN"))!.Balance;
    }

    [Fact]
    public async Task A_cash_expense_from_the_panel_leaves_the_drawer_is_corrected_then_cancelled_and_the_cash_goes_back()
    {
        await using var desktop = await OfflineDesktop.StartAsync();
        await CreateShopAsync(desktop.Services);   // the drawer is open with 50
        var vm = new ExpensesViewModel(Runner(desktop.Services), desktop.Services.GetRequiredService<TimeProvider>());
        await vm.OnNavigatedToAsync();

        Assert.True(vm.CanManage && vm.CanUseCash, vm.ErrorMessage);
        Assert.Equal(12, vm.FilterCategories.Count);   // "All categories" and the starting list of 11
        Assert.Null(vm.FilterCategories[0].CategoryId);
        Assert.Empty(vm.Expenses);

        await Run(vm, vm.NewCommand);
        Assert.True(vm.IsNewForm && vm.IsCash);
        (vm.FormCategory, vm.AmountText, vm.NoteText) = (vm.FormCategories[0], "20", "Plumber");
        await Run(vm, vm.SaveFormCommand);

        Assert.Null(vm.ErrorMessage);
        Assert.False(vm.IsPanelOpen);
        var row = Assert.Single(vm.Expenses);
        Assert.Equal((20m, "Plumber"), (row.Expense.Amount, row.Expense.Note));
        Assert.Contains("MAIN", vm.StatusMessage);
        Assert.Equal(30m, await DrawerAsync(desktop));

        await Run(vm, vm.EditRowCommand, row);
        Assert.True(vm.IsCorrectForm);
        vm.FormCategory = vm.FormCategories[1];
        await Run(vm, vm.SaveFormCommand);
        Assert.Null(vm.ErrorMessage);
        Assert.Equal(vm.FormCategories[1].CategoryId, Assert.Single(vm.Expenses).Expense.CategoryId);
        Assert.Equal(30m, await DrawerAsync(desktop));   // a correction moves no money

        await Run(vm, vm.CancelRowCommand, vm.Expenses[0]);
        Assert.True(vm.IsCancelForm && vm.CancelPutsCashBack);
        vm.ReasonText = "Paid from the owner's pocket";
        await Run(vm, vm.SaveFormCommand);
        Assert.Null(vm.ErrorMessage);
        Assert.Empty(vm.Expenses);
        Assert.Equal(50m, await DrawerAsync(desktop));

        vm.ShowCancelled = true;
        await Settle(vm);
        Assert.True(Assert.Single(vm.Expenses).IsCancelled);
        Assert.False(vm.EditRowCommand.CanExecute(vm.Expenses[0]));
    }

    [Fact]
    public async Task A_new_category_is_added_then_hidden_and_leaves_the_form_but_stays_in_the_filter()
    {
        await using var desktop = await OfflineDesktop.StartAsync();
        var vm = new ExpensesViewModel(Runner(desktop.Services), desktop.Services.GetRequiredService<TimeProvider>());
        await vm.OnNavigatedToAsync();

        await Run(vm, vm.CategoriesCommand);
        Assert.True(vm.IsCategoriesPanel);
        Assert.Equal(11, vm.AllCategories.Count);

        vm.NewCategoryName = "Cleaning";
        await Run(vm, vm.AddCategoryCommand);
        Assert.Null(vm.ErrorMessage);
        Assert.Equal("Cleaning", vm.SelectedCategory?.Name);

        vm.CategoryShown = false;
        await Run(vm, vm.SaveCategoryCommand);
        Assert.Null(vm.ErrorMessage);
        Assert.Contains(vm.FilterCategories, c => c.Name == "Cleaning" && !c.IsActive);

        await Run(vm, vm.NewCommand);
        Assert.DoesNotContain(vm.FormCategories, c => c.Name == "Cleaning");
    }
}
