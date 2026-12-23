using System.Globalization;
using System.Windows.Input;
using CashManagement.UI.Resources;
using CashManagement.UI.ViewModels;
using Integration.Tests;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Platform.Application.Abstractions.Authorization;
using Platform.Presentation.Actions;
using Platform.Presentation.Mvvm;
using Tests.Common.Hardware;
using UI.Tests.Pos;

namespace UI.Tests.Finance;

/// <summary>FIX-01d: the cash drawer screen on the production-like offline desktop.</summary>
[Collection(nameof(RealDesktop))]
public sealed class CashDrawerOnRealDesktopTests
{
    private static async Task Run(ViewModelBase vm, ICommand command, object? parameter = null)
    {
        Assert.True(command.CanExecute(parameter), "the command was not executable");
        command.Execute(parameter);
        for (var i = 0; i < 1000 && vm.IsBusy; i++) await Task.Delay(10);
        Assert.False(vm.IsBusy);
    }

    private static string Money(decimal value) => value.ToString(CultureInfo.CurrentCulture);

    [Fact]
    public async Task A_shift_is_opened_paid_in_and_out_counted_and_closed_with_the_difference_kept()
    {
        await using var desktop = await OfflineDesktop.StartAsync();
        var user = desktop.Services.GetRequiredService<ICurrentUser>();
        var vm = new CashDrawerViewModel(new UiActionRunner(desktop.Services.GetRequiredService<IServiceScopeFactory>(), NullLogger<UiActionRunner>.Instance), user);
        await vm.OnNavigatedToAsync();
        Assert.True(vm.HasNoOpenShift);

        vm.OpeningFloat = Money(100m);
        await Run(vm, vm.OpenCommand);
        Assert.True(vm.HasOpenShift);
        Assert.Equal(user.UserName, vm.Session!.OpenedBy);
        Assert.Equal(100m, vm.Session.Balance);

        (vm.Kind, vm.Amount, vm.Reason) = (vm.Kinds.Single(k => k.Name == CashText.PayOut), Money(20m), "milk for the staff room");
        await Run(vm, vm.RecordCommand);
        (vm.Kind, vm.Amount, vm.Reason) = (vm.Kinds.Single(k => k.Name == CashText.PayIn), Money(5m), "more change");
        await Run(vm, vm.RecordCommand);
        Assert.Null(vm.ErrorMessage);
        Assert.Equal(85m, vm.Session!.Balance);
        Assert.Equal(2, vm.Movements.Count);
        Assert.All(vm.Movements, m => Assert.Equal(user.UserName, m.Movement.RecordedBy));

        vm.Counted = Money(84m);
        await Run(vm, vm.CloseCommand);
        Assert.True(vm.HasNoOpenShift);
        Assert.Equal(string.Format(CultureInfo.CurrentCulture, CashText.ShiftClosed, 85m, 84m, -1m), vm.StatusMessage);
        Assert.Equal(-1m, Assert.Single(vm.RecentShifts).Shift.Variance);
    }

    /// <summary>MISS-17: everything but the expected cash is allowed.</summary>
    private sealed class CannotSeeExpected(IAuthorizationService inner) : IAuthorizationService
    {
        private const string Hidden = "cash.expected.view";
        public Task<Platform.Core.Results.Result> AuthorizeAsync(string capability, CancellationToken cancellationToken = default)
            => capability == Hidden ? Task.FromResult(Platform.Core.Results.Result.Failure(SecurityErrors.Forbidden(capability))) : inner.AuthorizeAsync(capability, cancellationToken);
        public Task<bool> IsAllowedAsync(string capability, CancellationToken cancellationToken = default)
            => capability == Hidden ? Task.FromResult(false) : inner.IsAllowedAsync(capability, cancellationToken);
    }

    private sealed class CashierHost : Client.Host.Hosting.IHostingModule
    {
        public void RegisterServices(Microsoft.Extensions.Hosting.HostBuilderContext context, IServiceCollection services)
        {
            var registered = services.Last(d => d.ServiceType == typeof(IAuthorizationService));
            services.Add(new ServiceDescriptor(typeof(IAuthorizationService),
                sp => new CannotSeeExpected((IAuthorizationService)(registered.ImplementationFactory?.Invoke(sp) ?? ActivatorUtilities.CreateInstance(sp, registered.ImplementationType!))),
                registered.Lifetime));
        }
    }

    [Fact]
    public async Task A_cashier_counts_without_seeing_the_expected_cash_and_reads_the_difference_after_closing()
    {
        await using var desktop = await OfflineDesktop.StartAsync(extra: [new CashierHost()]);
        var vm = new CashDrawerViewModel(new UiActionRunner(desktop.Services.GetRequiredService<IServiceScopeFactory>(), NullLogger<UiActionRunner>.Instance),
            desktop.Services.GetRequiredService<ICurrentUser>());
        await vm.OnNavigatedToAsync();
        Assert.Equal((false, false), (vm.SeesExpected, vm.CountsBlind));   // no shift yet: nothing to say

        vm.OpeningFloat = Money(100m);
        await Run(vm, vm.OpenCommand);
        Assert.Equal((false, true), (vm.SeesExpected, vm.CountsBlind));
        (vm.Kind, vm.Amount, vm.Reason) = (vm.Kinds.Single(k => k.Name == CashText.PayOut), Money(20m), "milk");
        await Run(vm, vm.RecordCommand);
        Assert.Equal(CashText.MovementRecordedBlind, vm.StatusMessage);
        Assert.Null(vm.Session!.Balance);

        vm.Counted = Money(79m);
        await Run(vm, vm.CloseCommand);
        Assert.Equal(string.Format(CultureInfo.CurrentCulture, CashText.ShiftClosed, 80m, 79m, -1m), vm.StatusMessage);
    }

    private sealed class PrinterHost(FakeReceiptPrinter printer) : Client.Host.Hosting.IHostingModule
    {
        public void RegisterServices(Microsoft.Extensions.Hosting.HostBuilderContext context, IServiceCollection services)
            => services.AddSingleton<Platform.Application.Abstractions.Hardware.IReceiptPrinter>(printer);
    }

    private static CashDrawerViewModel Drawer(OfflineDesktop desktop)
        => new(new UiActionRunner(desktop.Services.GetRequiredService<IServiceScopeFactory>(), NullLogger<UiActionRunner>.Instance), desktop.Services.GetRequiredService<ICurrentUser>());

    private static async Task OpenThenCloseAsync(CashDrawerViewModel vm)
    {
        await vm.OnNavigatedToAsync();
        vm.OpeningFloat = Money(100m);
        await Run(vm, vm.OpenCommand);
        vm.Counted = Money(98m);
        await Run(vm, vm.CloseCommand);
    }

    [Fact]
    public async Task Closing_shows_the_report_and_prints_it_and_the_recent_shifts_print_it_again()
    {
        var printer = new FakeReceiptPrinter();
        await using var desktop = await OfflineDesktop.StartAsync(extra: [new PrinterHost(printer)]);
        var vm = Drawer(desktop);
        await OpenThenCloseAsync(vm);

        Assert.True(vm.IsReportOpen);
        Assert.Null(vm.ErrorMessage);
        Assert.Equal(string.Format(CultureInfo.CurrentCulture, CashText.ShiftClosed, 100m, 98m, -2m), vm.StatusMessage);
        var paper = Assert.Single(printer.Printed);
        Assert.Contains(paper.Slip!.Lines, l => l.Right == "-2.00");
        Assert.Empty(paper.FooterLines);
        Assert.Equal(paper.Slip.Lines.Select(l => (l.Left, l.Right)), vm.ReportLines.Select(l => (l.Left, l.Right.Trim('\u200E'))));   // screen and paper agree

        await Run(vm, vm.CloseReportCommand);
        Assert.False(vm.IsReportOpen);
        await Run(vm, vm.ShiftReportCommand, Assert.Single(vm.RecentShifts));
        await Run(vm, vm.PrintReportCommand);
        Assert.Equal(CashText.ReportPrinted, vm.StatusMessage);
        Assert.Equal(paper.Slip.Lines, printer.Printed[1].Slip!.Lines);
    }

    [Fact]
    public async Task A_printer_problem_never_undoes_the_closing()
    {
        var printer = new FakeReceiptPrinter { Mode = FakeMode.Throws };
        await using var desktop = await OfflineDesktop.StartAsync(extra: [new PrinterHost(printer)]);
        var vm = Drawer(desktop);
        await OpenThenCloseAsync(vm);

        Assert.True(vm.HasNoOpenShift);
        Assert.Equal(-2m, Assert.Single(vm.RecentShifts).Shift.Variance);
        Assert.Equal(string.Format(CultureInfo.CurrentCulture, CashText.ShiftClosed, 100m, 98m, -2m), vm.StatusMessage);
        Assert.StartsWith(string.Format(CultureInfo.CurrentCulture, CashText.ReportNotPrinted, string.Empty), vm.ErrorMessage);
        Assert.True(vm.IsReportOpen);

        printer.Mode = FakeMode.Works;
        await Run(vm, vm.PrintReportCommand);
        Assert.Null(vm.ErrorMessage);
        Assert.Single(printer.Printed);
    }

    [Fact]
    public async Task The_report_so_far_is_for_whoever_sees_the_expected_cash_and_without_a_printer_it_only_shows()
    {
        await using (var desktop = await OfflineDesktop.StartAsync(extra: [new PrinterHost(new FakeReceiptPrinter { Mode = FakeMode.NotConfigured })]))
        {
            var vm = Drawer(desktop);
            await vm.OnNavigatedToAsync();
            Assert.False(vm.OffersReportSoFar);
            vm.OpeningFloat = Money(100m);
            await Run(vm, vm.OpenCommand);
            Assert.Equal((true, true), (vm.OffersReportSoFar, vm.ShowsShiftActions));
            Assert.False(Assert.Single(vm.RecentShifts).HasReport);

            await Run(vm, vm.ReportSoFarCommand);
            Assert.Null(vm.ErrorMessage);
            Assert.Equal((true, false, false), (vm.IsReportOpen, vm.ShowsShiftActions, vm.CanPrintReport));
            await Run(vm, vm.CloseReportCommand);
            Assert.True(vm.ShowsShiftActions);
        }

        await using var till = await OfflineDesktop.StartAsync(extra: [new CashierHost()]);
        var cashier = Drawer(till);
        await cashier.OnNavigatedToAsync();
        cashier.OpeningFloat = Money(100m);
        await Run(cashier, cashier.OpenCommand);
        Assert.False(cashier.OffersReportSoFar);
        Assert.False(cashier.ReportSoFarCommand.CanExecute(null));
    }

    [Fact]
    public async Task Bad_amounts_are_refused_in_plain_words_and_nothing_is_recorded()
    {
        await using var desktop = await OfflineDesktop.StartAsync();
        var vm = new CashDrawerViewModel(new UiActionRunner(desktop.Services.GetRequiredService<IServiceScopeFactory>(), NullLogger<UiActionRunner>.Instance),
            desktop.Services.GetRequiredService<ICurrentUser>());
        await vm.OnNavigatedToAsync();

        vm.OpeningFloat = "-5";
        await Run(vm, vm.OpenCommand);
        Assert.Equal(CashText.FloatInvalid, vm.ErrorMessage);
        Assert.True(vm.HasNoOpenShift);

        vm.OpeningFloat = Money(10m);
        await Run(vm, vm.OpenCommand);
        (vm.Amount, vm.Reason) = ("0", "nothing");
        await Run(vm, vm.RecordCommand);
        Assert.Equal(CashText.AmountInvalid, vm.ErrorMessage);

        // taking out more than is in the drawer is refused by the domain, in its own words
        (vm.Kind, vm.Amount, vm.Reason) = (vm.Kinds.Single(k => k.Name == CashText.PayOut), Money(50m), "too much");
        await Run(vm, vm.RecordCommand);
        Assert.NotNull(vm.ErrorMessage);
        Assert.DoesNotContain("Exception", vm.ErrorMessage);
        Assert.Empty(vm.Movements);
        Assert.Equal(10m, vm.Session!.Balance);
    }

    [Fact]
    public async Task A_sale_at_the_till_needs_an_open_drawer_shift_and_its_cash_shows_on_the_drawer_screen()
    {
        // FIX-04 through the screens: the cashier is told to open the drawer, the sale is not made; once the shift is open the cash goes in.
        await using var desktop = await OfflineDesktop.StartAsync();
        var services = desktop.Services;
        var user = services.GetRequiredService<ICurrentUser>();
        var runner = new UiActionRunner(services.GetRequiredService<IServiceScopeFactory>(), NullLogger<UiActionRunner>.Instance);
        var shop = await FailureTestKit.CreateShopAsync(services, salePrice: 2.5m, stock: 10m);

        var drawer = new CashDrawerViewModel(runner, user);
        await drawer.OnNavigatedToAsync();
        drawer.Counted = Money(50m);
        await Run(drawer, drawer.CloseCommand);                       // the kit opened MAIN: close it, as at the end of a day
        Assert.True(drawer.HasNoOpenShift);

        var till = new POS.UI.ViewModels.PosViewModel(runner, user);
        await till.OnNavigatedToAsync();
        await Run(till, till.OpenSessionCommand);
        (till.ProductCode, till.QuantityText) = (shop.Sku, "2");
        await Run(till, till.AddCommand);

        await Run(till, till.CheckoutCommand);
        Assert.Contains("Cash drawer screen", till.ErrorMessage);      // refused in plain words, nothing sold
        Assert.Equal(2m, till.Items.Single().Quantity);

        drawer.OpeningFloat = Money(100m);
        await Run(drawer, drawer.OpenCommand);
        await Run(till, till.CheckoutCommand);
        Assert.Null(till.ErrorMessage);
        Assert.Empty(till.Items);

        await drawer.OnNavigatedToAsync();
        Assert.Equal(105m, drawer.Session!.Balance);                  // float 100 + the 5.00 sale
        var sale = Assert.Single(drawer.Movements);
        Assert.Equal((CashText.CashSale, 5m, user.UserName), (sale.KindText, sale.Movement.Amount, sale.Movement.RecordedBy));
        Assert.Equal(0, desktop.Network.Requests);
    }
}
