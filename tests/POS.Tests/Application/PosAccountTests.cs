using CustomerAccounts.Contracts.Interfaces;
using CustomerAccounts.Contracts.Models;
using Customers.Contracts.Interfaces;
using Customers.Contracts.Models;
using Microsoft.Extensions.DependencyInjection;
using Payments.Contracts.Interfaces;
using Payments.Contracts.Models;
using Platform.Application.Abstractions.Authorization;
using Platform.Application.Abstractions.Hardware;
using POS.Application.Security;
using POS.Contracts.Interfaces;
using POS.Contracts.Models;
using Tests.Common.Hardware;
using Tests.Common.Security;

namespace POS.Tests.Application;

/// <summary>
/// MISS-12b: what POS asks of the customer accounts module (through its contracts only) and what it prints - the credit receipt with the
/// customer's balance and a signature line, the payment receipt; credit and going over the limit are checked before anything is written.
/// </summary>
public sealed class PosAccountTests
{
    private sealed class FakeAccounts : ICustomerAccountReader, ICustomerAccountLedger
    {
        public CustomerAccountResult Account { get; set; } = null!;
        public List<ChargeSaleToAccountRequest> Charges { get; } = [];
        public List<AccountMoneyRequest> Payments { get; } = [];

        public Task<CustomerAccountResult> GetAccountAsync(Guid customerId, CancellationToken cancellationToken = default) => Task.FromResult(Account);

        public Task<IReadOnlyList<CustomerAccountResult>> GetAccountsAsync(IReadOnlyCollection<Guid>? customerIds = null, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<CustomerAccountResult>>([Account]);

        public Task<AccountStatementResult> GetStatementAsync(Guid customerId, DateTime from, DateTime to, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public Task<decimal> GetReturnAccountPartAsync(Guid customerId, Guid saleId, decimal refundAmount, CancellationToken cancellationToken = default)
            => Task.FromResult(0m);

        public Task<AccountMoneyTotals> GetMoneyBetweenAsync(DateTime from, DateTime to, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public Task<AccountEntryOutcome> ChargeSaleAsync(ChargeSaleToAccountRequest request, CancellationToken cancellationToken = default)
        {
            Charges.Add(request);
            Account = Account with { Balance = Account.Balance + request.Amount };
            return Task.FromResult(AccountEntryOutcome.Success(Guid.NewGuid(), request.Amount, Account.Balance));
        }

        public Task<AccountEntryOutcome> ReceivePaymentAsync(AccountMoneyRequest request, CancellationToken cancellationToken = default)
        {
            Payments.Add(request);
            Account = Account with { Balance = Account.Balance - request.Amount };
            return Task.FromResult(AccountEntryOutcome.Success(Guid.NewGuid(), request.Amount, Account.Balance));
        }

        public Task<AccountEntryOutcome> RecordReturnAsync(AccountReturnRequest request, CancellationToken cancellationToken = default)
            => Task.FromResult(AccountEntryOutcome.Success(null, 0m, Account.Balance));

        public Task<AccountEntryOutcome> PayOutAsync(AccountMoneyRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class StubCustomers(CustomerLookupResult customer) : ICustomerLookup
    {
        public Task<CustomerLookupResult?> FindByIdAsync(Guid customerId, CancellationToken cancellationToken = default)
            => Task.FromResult<CustomerLookupResult?>(customerId == customer.CustomerId ? customer : null);

        public Task<CustomerLookupResult?> FindByCodeAsync(string code, CancellationToken cancellationToken = default) => Task.FromResult<CustomerLookupResult?>(null);
    }

    private sealed class StubPayments : IPaymentService
    {
        public List<RecordPaymentRequest> Recorded { get; } = [];

        public Task<RecordPaymentResult> RecordPaymentAsync(RecordPaymentRequest request, CancellationToken cancellationToken = default)
        {
            Recorded.Add(request);
            return Task.FromResult(RecordPaymentResult.Success(Guid.NewGuid(), 0m));
        }

        public Task<RecordPaymentResult> RecordRefundAsync(RecordRefundRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<PaymentOperationResult> VoidPaymentAsync(Guid paymentId, string reason, CancellationToken cancellationToken = default)
            => Task.FromResult(PaymentOperationResult.Success());
    }

    private static readonly CustomerLookupResult Jane = new(Guid.NewGuid(), "C-7", "Jane Doe", null, null, CustomerStatusContract.Active);

    private sealed record Till(PosTestDatabase Db, FakeAccounts Accounts, StubPayments Payments, FakeReceiptPrinter Printer, Guid CartId);

    /// <summary>A till whose cart holds 3 x 10.00 for Jane, whose account has <paramref name="limit"/> and <paramref name="balance"/>.</summary>
    private static async Task<Till> TillAsync(decimal limit, decimal balance, params string[] allowed)
    {
        var accounts = new FakeAccounts
        {
            Account = new CustomerAccountResult(Jane.CustomerId, true, limit, 30, balance, Math.Max(0m, limit - balance), Math.Max(0m, -balance), 0m, null, null),
        };
        var payments = new StubPayments();
        var printer = new FakeReceiptPrinter();
        var db = await PosTestDatabase.CreateAsync(paymentService: payments, configureServices: s =>
        {
            s.AddSingleton<ICustomerAccountReader>(accounts);
            s.AddSingleton<ICustomerAccountLedger>(accounts);
            s.AddSingleton<ICustomerLookup>(new StubCustomers(Jane));
            s.AddSingleton<IReceiptPrinter>(printer);
            if (allowed.Length > 0) s.AddSingleton<IAuthorizationService>(new ScriptedAuthorizationService([.. allowed, POSCapabilities.ManageSession]));
        });
        var product = db.Catalog.Register("SKU-1", "Item", 10m, null);
        db.Inventory.SetStock(product, 100m);
        using var scope = db.CreateScope();
        var pos = scope.ServiceProvider.GetRequiredService<IPOSService>();
        var session = await pos.OpenSessionAsync("cashier-7", Guid.NewGuid());
        var cart = await pos.StartCartAsync(session.SessionId);
        Assert.True((await pos.AddProductAsync(cart.CartId, "SKU-1", 3m)).IsSuccess);
        Assert.True((await pos.SetCustomerAsync(cart.CartId, Jane.CustomerId)).IsSuccess);
        return new Till(db, accounts, payments, printer, cart.CartId);
    }

    private static async Task<POSCheckoutResult> CheckoutAsync(Till till, params POSPaymentRequest[] parts)
    {
        using var scope = till.Db.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IPOSService>().CheckoutWithPaymentsAsync(till.CartId, parts);
    }

    [Fact]
    public async Task A_sale_on_account_prints_the_customer_their_new_balance_and_a_signature_line()
    {
        var till = await TillAsync(limit: 100m, balance: 40m);
        await using var _ = till.Db;

        var sale = await CheckoutAsync(till, new POSPaymentRequest(POSPaymentMethod.Cash, TenderedAmount: 10m, Amount: 10m),
            new POSPaymentRequest(POSPaymentMethod.Account, Amount: 20m));

        Assert.True(sale.IsSuccess, sale.ErrorMessage);
        Assert.Equal((20m, 60m), (sale.OnAccount, sale.AccountBalanceAfter));
        Assert.Equal(20m, till.Db.Sales.CompletedOnAccount);   // MISS-12c: Sales keeps the part on account
        var charge = Assert.Single(till.Accounts.Charges);
        Assert.Equal((Jane.CustomerId, sale.SaleId, 20m, false), (charge.CustomerId, charge.SaleId, charge.Amount, charge.AllowOverLimit));
        Assert.Contains(till.Payments.Recorded, p => p.Method == PaymentMethodContract.Account && p.Amount == 20m);

        var printed = Assert.Single(till.Printer.Printed);
        Assert.Equal(new ReceiptAccount("C-7 Jane Doe", 60m, SignatureLine: true), printed.Account);
        Assert.Contains(printed.AllPayments, p => p.Method == "On account" && p.Amount == 20m);
    }

    [Fact]
    public async Task Spending_the_money_in_their_favour_needs_no_credit_permission_and_no_signature()
    {
        var till = await TillAsync(limit: 0m, balance: -50m, POSCapabilities.CreateSale);   // may sell, not on credit
        await using var _ = till.Db;

        var sale = await CheckoutAsync(till, new POSPaymentRequest(POSPaymentMethod.Account, Amount: 30m));

        Assert.True(sale.IsSuccess, sale.ErrorMessage);
        Assert.Equal(new ReceiptAccount("C-7 Jane Doe", -20m, SignatureLine: false), Assert.Single(till.Printer.Printed).Account);
    }

    [Theory]
    [InlineData(100, 0, "Security.Forbidden", new[] { POSCapabilities.CreateSale })]                                    // no credit permission
    [InlineData(100, 80, "POS.Checkout.OverLimit", new[] { POSCapabilities.CreateSale, POSCapabilities.SellOnCredit })]  // 110 of 100
    [InlineData(0, 0, "POS.Checkout.NoCredit", new[] { POSCapabilities.CreateSale, POSCapabilities.SellOnCredit, POSCapabilities.OverCreditLimit })]
    public async Task Credit_and_going_over_the_limit_are_refused_before_anything_is_written(double limit, double balance, string code, string[] allowed)
    {
        var till = await TillAsync((decimal)limit, (decimal)balance, allowed);
        await using var _ = till.Db;

        var sale = await CheckoutAsync(till, new POSPaymentRequest(POSPaymentMethod.Account, Amount: 30m));

        Assert.Equal(code, sale.ErrorCode);
        Assert.Empty(till.Accounts.Charges);
        Assert.Empty(till.Payments.Recorded);
        Assert.Empty(till.Printer.Printed);
    }

    [Fact]
    public async Task Someone_allowed_to_go_over_the_limit_may_and_the_ledger_is_told()
    {
        var till = await TillAsync(limit: 100m, balance: 80m, POSCapabilities.CreateSale, POSCapabilities.SellOnCredit, POSCapabilities.OverCreditLimit);
        await using var _ = till.Db;

        var sale = await CheckoutAsync(till, new POSPaymentRequest(POSPaymentMethod.Account, Amount: 30m));

        Assert.True(sale.IsSuccess, sale.ErrorMessage);
        Assert.True(Assert.Single(till.Accounts.Charges).AllowOverLimit);
    }

    [Fact]
    public async Task A_payment_towards_the_account_prints_a_payment_receipt_with_the_balance_after_it()
    {
        var till = await TillAsync(limit: 100m, balance: 75m);
        await using var _ = till.Db;

        POSAccountPaymentResult paid;
        using (var scope = till.Db.CreateScope())
            paid = await scope.ServiceProvider.GetRequiredService<IPOSService>().ReceiveAccountPaymentAsync(Jane.CustomerId, 50m, POSPaymentMethod.Card, note: "half");

        Assert.True(paid.IsSuccess, paid.ErrorMessage);
        Assert.Equal(25m, paid.BalanceAfter);
        Assert.Equal(("payment", paid.PaymentId, 50m, "half"), (till.Accounts.Payments[0].ReferenceType, till.Accounts.Payments[0].ReferenceId, till.Accounts.Payments[0].Amount,
            till.Accounts.Payments[0].Note));
        var payment = Assert.Single(till.Payments.Recorded);
        Assert.Equal(("account-payment", paid.PaymentId, PaymentMethodContract.Card), (payment.ReferenceType, payment.ReferenceId, payment.Method));

        var printed = Assert.Single(till.Printer.Printed);
        Assert.Equal(paid.ReceiptNumber, printed.Reference);
        Assert.Equal(new ReceiptAccount("C-7 Jane Doe", 25m, IsPayment: true, Note: "half"), printed.Account);
        Assert.Equal((50m, "Card"), (printed.Total, printed.Payment!.Method));
        Assert.Empty(printed.Lines);
    }

    private sealed class FakeSlips : IAccountStatementSlips
    {
        public List<Guid> Printed { get; } = [];

        public Task<(bool IsSuccess, string? ErrorMessage)> PrintShortAsync(Guid customerId, CancellationToken cancellationToken = default)
        {
            Printed.Add(customerId);
            return Task.FromResult<(bool, string?)>((true, null));
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Print_statement_at_the_till_needs_the_right_to_sell_and_asks_the_accounts_module(bool maySell)
    {
        // MISS-12d
        var slips = new FakeSlips();
        await using var db = await PosTestDatabase.CreateAsync(configureServices: s =>
        {
            s.AddSingleton<IAccountStatementSlips>(slips);
            s.AddSingleton<IAuthorizationService>(new ScriptedAuthorizationService(maySell ? [POSCapabilities.CreateSale] : []));
        });
        using var scope = db.CreateScope();

        var printed = await scope.ServiceProvider.GetRequiredService<IPOSService>().PrintAccountStatementAsync(Jane.CustomerId);

        Assert.Equal(maySell, printed.IsSuccess);
        Assert.Equal(maySell ? [Jane.CustomerId] : [], slips.Printed);
    }
}
