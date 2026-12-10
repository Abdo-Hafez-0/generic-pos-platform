using System.Globalization;
using System.Windows.Input;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Platform.Application.Abstractions.Authorization;
using Platform.Presentation.Actions;
using POS.Application.Security;
using POS.Contracts.Interfaces;
using POS.Contracts.Models;
using POS.UI.Resources;
using POS.UI.ViewModels;
using Tests.Common.Security;

namespace UI.Tests.Pos;

/// <summary>
/// MISS-12b: selling on credit at the till (owner's choices 2026-12-08) against an in-memory till: the account line under the attached customer,
/// the big "On account" / "From account" button beside Checkout, the "Receive payment" mode, and "Keep on account" in a return.
/// </summary>
public sealed class PosAccountTests
{
    private readonly FakeTill _till = new();
    private readonly FakeScannerInput _scanner;
    private readonly PosViewModel _vm;
    private readonly POSCustomerResult _ahmed = new(Guid.NewGuid(), "C-12", "Ahmed Ali");

    public PosAccountTests() : this(POSCapabilities.SellOnCredit) { }

    private PosAccountTests(params string[] allowed)
    {
        _scanner = new FakeScannerInput(_till);
        var services = new ServiceCollection();
        services.AddSingleton(_till);
        services.AddScoped<FakePosService>();
        services.AddScoped<IPOSService>(sp => sp.GetRequiredService<FakePosService>());
        services.AddScoped<IPOSReader>(sp => sp.GetRequiredService<FakePosService>());
        services.AddSingleton<IAuthorizationService>(new ScriptedAuthorizationService(allowed));
        var runner = new UiActionRunner(services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true }).GetRequiredService<IServiceScopeFactory>(), NullLogger<UiActionRunner>.Instance);
        _vm = new PosViewModel(runner, new FakeCurrentUser(), _scanner);
        _till.Customers.Add(_ahmed);
    }

    private async Task Run(ICommand command, object? parameter = null)
    {
        Assert.True(command.CanExecute(parameter), "the command was not executable");
        command.Execute(parameter);
        for (var i = 0; i < 200 && _vm.IsBusy; i++) await Task.Delay(5);
        Assert.False(_vm.IsBusy);
    }

    /// <summary>A till with 2 x Cola (5.00) in the cart and Ahmed attached, whose account is <paramref name="account"/>.</summary>
    private async Task SellingToAhmedAsync(POSCustomerAccount? account)
    {
        if (account is not null) _till.Accounts[_ahmed.CustomerId] = account;
        _till.AddWarehouse("Main shop");
        _till.Products["COLA-1"] = (Guid.NewGuid(), "Cola", 2.5m);
        await _vm.OnNavigatedToAsync();
        await Run(_vm.OpenSessionCommand);
        (_vm.ProductCode, _vm.QuantityText) = ("COLA-1", "2");
        await Run(_vm.AddCommand);
        _vm.CustomerSearch = "C-12";
        await Run(_vm.FindCustomerCommand);
    }

    private POSCustomerAccount Account(decimal limit, decimal balance, decimal overdue = 0m, DateTime? dueSince = null)
        => new(_ahmed.CustomerId, limit, balance, Math.Max(0m, limit - balance), Math.Max(0m, -balance), overdue, dueSince);

    [Fact]
    public async Task The_attached_customers_account_shows_on_one_line_with_what_is_overdue_in_the_warning()
    {
        var since = new DateTime(2026, 11, 2, 9, 0, 0, DateTimeKind.Utc);
        await SellingToAhmedAsync(Account(limit: 5000m, balance: 1250m, overdue: 300m, dueSince: since));

        Assert.True(_vm.HasAccountLine);
        Assert.Equal(string.Format(CultureInfo.CurrentCulture, PosText.AccountOwesOfLimit, 1250m, 5000m), _vm.AccountText);
        Assert.True(_vm.IsAccountOverdue);
        Assert.Contains(300m.ToString("N2", CultureInfo.CurrentCulture), _vm.AccountOverdueText);
        Assert.True(_vm.StartAccountPaymentCommand.CanExecute(null));

        await Run(_vm.RemoveCustomerCommand);
        Assert.False(_vm.HasAccountLine);                                    // no customer, no line
        Assert.False(_vm.ShowsOnAccount);
    }

    [Theory]
    [InlineData(0, 0, "Owes nothing · no credit")]
    [InlineData(0, 300, "Owes 300.00 · no credit")]
    [InlineData(500, -40, "40.00 in their favour · limit 500.00")]
    public async Task The_line_says_what_is_owed_or_in_their_favour_and_the_limit(double limit, double balance, string expected)
    {
        var previous = (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture);
        (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture) = (CultureInfo.InvariantCulture, CultureInfo.InvariantCulture);
        try
        {
            await SellingToAhmedAsync(Account((decimal)limit, (decimal)balance));
            Assert.Equal(expected, _vm.AccountText);
        }
        finally
        {
            (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture) = previous;
        }
    }

    [Fact]
    public async Task On_account_puts_everything_still_due_on_the_account_after_the_parts_already_taken()
    {
        await SellingToAhmedAsync(Account(limit: 500m, balance: 100m));
        Assert.True(_vm.ShowsOnAccount);
        Assert.Equal(PosText.OnAccount, _vm.OnAccountText);

        (_vm.PaymentMethod, _vm.PaymentAmountText) = (_vm.PaymentMethods[0], "2");
        await Run(_vm.AddPaymentCommand);                                    // 2.00 in cash, 3.00 still due
        await Run(_vm.PutOnAccountCommand);

        Assert.Null(_vm.ErrorMessage);
        Assert.Collection(_till.LastPayments!,
            cash => Assert.Equal((POSPaymentMethod.Cash, 2m), (cash.Method, cash.Amount)),
            account => Assert.Equal((POSPaymentMethod.Account, 3m), (account.Method, account.Amount)));
        Assert.Equal(string.Format(CultureInfo.CurrentCulture, PosText.SaleOnAccount, 5m, 3m,
            string.Format(CultureInfo.CurrentCulture, PosText.BalanceNowOwes, 103m)), _vm.StatusMessage);
        Assert.Empty(_vm.Items);                                             // ready for the next customer
        Assert.False(_vm.HasAccountLine);                                    // the next cart has no customer
    }

    [Fact]
    public async Task The_button_reads_From_account_when_the_money_in_their_favour_pays_it_all()
    {
        await SellingToAhmedAsync(Account(limit: 0m, balance: -20m));

        Assert.Equal(PosText.FromAccount, _vm.OnAccountText);
        await Run(_vm.PutOnAccountCommand);
        Assert.Equal(POSPaymentMethod.Account, Assert.Single(_till.LastPayments!).Method);
    }

    [Fact]
    public async Task Without_the_credit_permission_the_button_shows_only_for_money_in_their_favour()
    {
        var vm = new PosAccountTests(POSCapabilities.CreateSale);   // may sell, may not sell on credit
        await vm.SellingToAhmedAsync(vm.Account(limit: 500m, balance: 0m));
        Assert.False(vm._vm.ShowsOnAccount);

        var favour = new PosAccountTests(POSCapabilities.CreateSale);
        await favour.SellingToAhmedAsync(favour.Account(limit: 0m, balance: -10m));
        Assert.True(favour._vm.ShowsOnAccount);
    }

    [Fact]
    public async Task Receive_payment_is_a_mode_of_its_own_that_starts_at_what_they_owe_and_comes_back_to_the_sale()
    {
        await SellingToAhmedAsync(Account(limit: 500m, balance: 120m));

        await Run(_vm.StartAccountPaymentCommand);

        Assert.True(_vm.IsPaymentMode);
        Assert.False(_vm.IsSelling);
        Assert.False(_vm.StartReturnCommand.CanExecute(null));
        Assert.Equal(120m.ToString("0.00", CultureInfo.CurrentCulture), _vm.AccountPaymentAmountText);
        Assert.Contains("C-12 Ahmed Ali", _vm.PaymentModeTitle);
        Assert.Null(_scanner.BoundCart);                                     // a scan does not land in the sale meanwhile

        _vm.AccountPaymentAmountText = "100";
        _vm.IsAccountPaymentCard = true;
        await Run(_vm.TakeAccountPaymentCommand);

        Assert.Equal((_ahmed.CustomerId, 100m, POSPaymentMethod.Card), (_till.AccountPayments[0].CustomerId, _till.AccountPayments[0].Amount, _till.AccountPayments[0].Method));
        Assert.False(_vm.IsPaymentMode);
        Assert.True(_vm.IsSelling);
        Assert.Single(_vm.Items);                                            // the sale in progress is still there
        Assert.Contains(string.Format(CultureInfo.CurrentCulture, PosText.BalanceNowOwes, 20m), _vm.StatusMessage);
        Assert.Equal(string.Format(CultureInfo.CurrentCulture, PosText.AccountOwesOfLimit, 20m, 500m), _vm.AccountText);   // read again
    }

    [Fact]
    public async Task Other_needs_a_note_and_a_refused_payment_keeps_the_mode_open_with_the_reason()
    {
        await SellingToAhmedAsync(Account(limit: 500m, balance: 50m));
        await Run(_vm.StartAccountPaymentCommand);

        _vm.IsAccountPaymentOther = true;
        Assert.True(_vm.AccountPaymentNeedsNote);
        Assert.False(_vm.TakeAccountPaymentCommand.CanExecute(null));
        _vm.AccountPaymentNote = "bank transfer 7781";
        _till.AccountPaymentRefusal = "The cash drawer has no open shift.";
        await Run(_vm.TakeAccountPaymentCommand);

        Assert.True(_vm.IsPaymentMode);
        Assert.Equal("The cash drawer has no open shift.", _vm.ErrorMessage);

        _till.AccountPaymentRefusal = null;
        await Run(_vm.TakeAccountPaymentCommand);
        var taken = Assert.Single(_till.AccountPayments);
        Assert.Equal((POSPaymentMethod.Other, "bank transfer 7781", "bank transfer 7781"), (taken.Method, taken.Detail, taken.Note));

        await Run(_vm.StartAccountPaymentCommand);
        await Run(_vm.BackToSellingCommand);
        Assert.True(_vm.IsSelling);
    }

    [Fact]
    public async Task Print_statement_on_the_account_line_prints_the_attached_customers_short_statement()
    {
        // MISS-12d (owner's choice)
        await SellingToAhmedAsync(Account(limit: 500m, balance: 120m));

        await Run(_vm.PrintStatementCommand);

        Assert.Contains($"statement:{_ahmed.CustomerId}", _till.Calls);
        Assert.Equal(PosText.StatementPrinted, _vm.StatusMessage);
        await Run(_vm.RemoveCustomerCommand);
        Assert.False(_vm.PrintStatementCommand.CanExecute(null));            // no customer, no statement
    }

    [Fact]
    public async Task A_return_of_a_sale_to_a_customer_says_what_comes_off_the_account_and_offers_Keep_on_account()
    {
        _till.AddWarehouse("Main shop");
        await _vm.OnNavigatedToAsync();
        await Run(_vm.OpenSessionCommand);
        var sale = _till.AddReturnableSale(("Cola", 4m, 0m, 10m, 0m)) with { CustomerId = _ahmed.CustomerId, AccountPart = 7m, CanKeepOnAccount = true };
        _till.ReturnableSales[sale.SaleId] = sale;

        await Run(_vm.StartReturnCommand);
        _vm.ReceiptNumberText = sale.ReceiptNumber;
        await Run(_vm.FindReturnCommand);
        Assert.Contains(_vm.RefundMethods, m => m.Method == POSPaymentMethod.Account);

        _vm.ReturnLines[0].Quantity = 4m;                                    // 10.00 back: 7.00 off the account, 3.00 in cash
        Assert.Equal(string.Format(CultureInfo.CurrentCulture, PosText.ReturnPartToAccount, 7m, 3m, _vm.RefundMethod.Text), _vm.ReturnAccountText);
        _vm.ReturnLines[0].Quantity = 2m;                                    // 5.00 back: all of it off the account
        Assert.Equal(string.Format(CultureInfo.CurrentCulture, PosText.ReturnAllToAccount, 5m), _vm.ReturnAccountText);

        _vm.RefundMethod = _vm.RefundMethods.Single(m => m.Method == POSPaymentMethod.Account);
        Assert.Equal(string.Format(CultureInfo.CurrentCulture, PosText.ReturnKeptOnAccount, 5m), _vm.ReturnAccountText);
        _vm.ReturnReason = "Store credit";
        await Run(_vm.GiveRefundCommand);

        Assert.Equal(POSPaymentMethod.Account, Assert.Single(_till.Refunds).Method);
        Assert.Equal(string.Format(CultureInfo.CurrentCulture, PosText.RefundToAccount, 5m, 5m,
            string.Format(CultureInfo.CurrentCulture, PosText.BalanceNowOwes, 95m)), _vm.StatusMessage);
    }

    [Fact]
    public async Task A_sale_made_to_nobody_offers_no_Keep_on_account()
    {
        _till.AddWarehouse("Main shop");
        await _vm.OnNavigatedToAsync();
        await Run(_vm.OpenSessionCommand);
        var sale = _till.AddReturnableSale(("Cola", 1m, 0m, 2.5m, 0m));

        await Run(_vm.StartReturnCommand);
        _vm.ReceiptNumberText = sale.ReceiptNumber;
        await Run(_vm.FindReturnCommand);
        _vm.ReturnLines[0].Quantity = 1m;

        Assert.DoesNotContain(_vm.RefundMethods, m => m.Method == POSPaymentMethod.Account);
        Assert.Null(_vm.ReturnAccountText);
    }
}
