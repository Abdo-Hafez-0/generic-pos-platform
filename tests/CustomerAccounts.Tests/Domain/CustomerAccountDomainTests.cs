using CustomerAccounts.Domain.Entities;
using CustomerAccounts.Domain.Enums;

namespace CustomerAccounts.Tests.Domain;

public sealed class CustomerAccountDomainTests
{
    private static readonly DateTime T0 = new(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc);

    private static CustomerAccount Account(decimal limit = 0m, int days = 30)
    {
        var account = CustomerAccount.Open(Guid.NewGuid(), T0).Value;
        if (limit > 0m || days != 30) Assert.True(account.SetTerms(limit, days, "manager", T0).IsSuccess);
        return account;
    }

    [Fact]
    public void A_new_account_has_no_credit_and_30_days_to_pay()
    {
        var account = Account();

        Assert.Equal((0m, 30, 0m, 0m), (account.CreditLimit, account.DaysToPay, account.Balance, account.Available));
        Assert.Null(account.OldestUnpaidAt);
        Assert.Equal("CustomerAccounts.Account.CustomerRequired", CustomerAccount.Open(Guid.Empty, T0).Error.Code);
    }

    [Theory]
    [InlineData(-1, 30, "CustomerAccounts.Account.LimitNegative")]
    [InlineData(10.005, 30, "CustomerAccounts.Account.LimitDecimals")]
    [InlineData(100, 0, "CustomerAccounts.Account.DaysInvalid")]
    [InlineData(100, 366, "CustomerAccounts.Account.DaysInvalid")]
    public void Terms_are_checked(double limit, int days, string code)
        => Assert.Equal(code, Account().SetTerms((decimal)limit, days, "m", T0).Error.Code);

    [Fact]
    public void Without_a_limit_a_sale_cannot_go_on_the_account()
    {
        var account = Account();

        var charged = account.ChargeSale(10m, Guid.NewGuid(), allowOverLimit: false, "ann", T0);

        Assert.Equal("CustomerAccounts.Charge.NoCredit", charged.Error.Code);
        Assert.Equal(0m, account.Balance);
        Assert.Empty(account.Entries);
    }

    [Fact]
    public void A_sale_within_the_limit_goes_on_the_account_and_one_over_it_needs_the_permission()
    {
        var account = Account(limit: 500m);

        Assert.True(account.ChargeSale(400m, Guid.NewGuid(), false, "ann", T0).IsSuccess);
        var over = account.ChargeSale(150m, Guid.NewGuid(), false, "ann", T0.AddHours(1));
        Assert.Equal("CustomerAccounts.Charge.OverLimit", over.Error.Code);
        Assert.Contains("100.00 is available", over.Error.Description);

        var allowed = account.ChargeSale(150m, Guid.NewGuid(), allowOverLimit: true, "boss", T0.AddHours(2));
        Assert.True(allowed.IsSuccess);
        Assert.Equal((550m, 0m), (account.Balance, account.Available));
        Assert.Equal([1, 2], account.Entries.Select(e => e.Number).ToArray());
        Assert.All(account.Entries, e => Assert.Equal(e.ReferenceId, e.SaleId));   // a sale entry names its sale both ways
        Assert.Equal(550m, allowed.Value.BalanceAfter);
    }

    [Fact]
    public void Money_in_the_customers_favour_is_spent_without_any_credit()
    {
        var account = Account();
        Assert.True(account.ReceivePayment(100m, "payment", Guid.NewGuid(), "deposit", "ann", T0, []).IsSuccess);
        Assert.Equal((-100m, 100m, 0m), (account.Balance, account.InFavour, account.CreditLimit));

        Assert.True(account.ChargeSale(60m, Guid.NewGuid(), false, "ann", T0.AddDays(1)).IsSuccess);
        var tooMuch = account.ChargeSale(60m, Guid.NewGuid(), false, "ann", T0.AddDays(1));

        Assert.Equal("CustomerAccounts.Charge.NoCredit", tooMuch.Error.Code);
        Assert.Contains("40.00 in their favour", tooMuch.Error.Description);
        Assert.Equal(-40m, account.Balance);
        Assert.Null(account.OldestUnpaidAt);
    }

    [Fact]
    public void Payments_pay_the_oldest_charges_first()
    {
        var account = Account(limit: 1000m, days: 30);
        Assert.True(account.ChargeSale(100m, Guid.NewGuid(), false, "a", T0).IsSuccess);
        Assert.True(account.ChargeSale(200m, Guid.NewGuid(), false, "a", T0.AddDays(10)).IsSuccess);
        Assert.Equal(T0, account.OldestUnpaidAt);

        // 120 pays the first sale (100) and 20 of the second: the oldest unpaid is now the second
        Assert.True(account.ReceivePayment(120m, "payment", Guid.NewGuid(), null, "a", T0.AddDays(12), account.Entries).IsSuccess);

        Assert.Equal((180m, 120m), (account.Balance, account.TotalCredited));
        Assert.Equal(T0.AddDays(10), account.OldestUnpaidAt);
    }

    [Fact]
    public void An_account_is_overdue_once_its_oldest_unpaid_charge_is_older_than_the_days_to_pay()
    {
        var account = Account(limit: 1000m, days: 30);
        Assert.True(account.ChargeSale(100m, Guid.NewGuid(), false, "a", T0).IsSuccess);
        Assert.True(account.ChargeSale(50m, Guid.NewGuid(), false, "a", T0.AddDays(20)).IsSuccess);
        Assert.True(account.ReceivePayment(30m, "payment", Guid.NewGuid(), null, "a", T0.AddDays(25), account.Entries).IsSuccess);

        Assert.False(account.IsOverdue(T0.AddDays(30)));
        Assert.Equal(0m, account.OverdueAmount(account.Entries, T0.AddDays(30)));

        var later = T0.AddDays(31);
        Assert.Equal(T0.AddDays(30), account.DueSince(later));
        Assert.Equal(70m, account.OverdueAmount(account.Entries, later));         // 100 due less the 30 paid
        Assert.Equal(120m, account.OverdueAmount(account.Entries, T0.AddDays(51))); // both due: the whole balance

        Assert.True(account.ReceivePayment(120m, "payment", Guid.NewGuid(), null, "a", later, account.Entries).IsSuccess);
        Assert.False(account.IsOverdue(T0.AddDays(100)));
        Assert.Null(account.OldestUnpaidAt);
    }

    [Fact]
    public void The_opening_balance_is_entered_once_either_way_and_is_not_held_to_the_limit()
    {
        var owes = Account();
        Assert.True(owes.SetOpening(750m, "from the notebook", "boss", T0, []).IsSuccess);
        Assert.Equal((750m, T0), (owes.Balance, owes.OldestUnpaidAt));
        Assert.Equal("CustomerAccounts.Account.OpeningAlreadySet", owes.SetOpening(10m, null, "boss", T0, []).Error.Code);

        var inFavour = Account();
        Assert.True(inFavour.SetOpening(-25m, null, "boss", T0, []).IsSuccess);
        Assert.Equal((25m, 25m), (inFavour.InFavour, inFavour.TotalCredited));
        Assert.Equal(AccountEntryKind.Opening, Assert.Single(inFavour.Entries).Kind);

        Assert.Equal("CustomerAccounts.Account.OpeningZero", Account().SetOpening(0m, null, "boss", T0, []).Error.Code);
    }

    [Fact]
    public void A_return_lowers_what_is_owed_first_and_only_up_to_the_sales_part_on_the_account()
    {
        var account = Account(limit: 1000m);
        var sale = Guid.NewGuid();
        Assert.True(account.ChargeSale(80m, sale, false, "a", T0).IsSuccess);   // 80 of a 100 sale on account, 20 paid in cash
        Assert.True(account.ChargeSale(50m, Guid.NewGuid(), false, "a", T0).IsSuccess);

        Assert.Equal(60m, account.AccountPartOfReturn(60m, chargedOnSale: 80m, returnedToAccountBefore: 0m));
        Assert.Equal(30m, account.AccountPartOfReturn(60m, chargedOnSale: 80m, returnedToAccountBefore: 50m));   // 30 left of the sale's charge
        Assert.Equal(0m, account.AccountPartOfReturn(60m, chargedOnSale: 0m, returnedToAccountBefore: 0m));      // a sale paid in full

        Assert.True(account.Return(60m, sale, Guid.NewGuid(), "a", T0.AddDays(1), account.Entries).IsSuccess);
        Assert.Equal(70m, account.Balance);

        // once the customer owes nothing, nothing more of a return goes to the account
        Assert.True(account.ReceivePayment(70m, "payment", Guid.NewGuid(), null, "a", T0.AddDays(2), account.Entries).IsSuccess);
        Assert.Equal(0m, account.AccountPartOfReturn(20m, 80m, 60m));
        Assert.Equal("CustomerAccounts.Return.MoreThanOwed", account.Return(5m, sale, Guid.NewGuid(), "a", T0.AddDays(3), account.Entries).Error.Code);
    }

    [Fact]
    public void A_return_kept_in_favour_may_go_beyond_what_is_owed()
    {
        var account = Account(limit: 1000m);
        var sale = Guid.NewGuid();
        Assert.True(account.ChargeSale(20m, sale, false, "a", T0).IsSuccess);

        Assert.Equal("CustomerAccounts.Return.MoreThanOwed", account.Return(50m, sale, Guid.NewGuid(), "a", T0.AddDays(1), account.Entries).Error.Code);
        Assert.True(account.Return(50m, sale, Guid.NewGuid(), "a", T0.AddDays(1), account.Entries, keepInFavour: true).IsSuccess);

        Assert.Equal((-30m, 30m), (account.Balance, account.InFavour));
        Assert.Null(account.OldestUnpaidAt);
    }

    [Fact]
    public void Only_money_in_the_customers_favour_can_be_paid_out()
    {
        var account = Account();
        Assert.True(account.ReceivePayment(40m, "payment", Guid.NewGuid(), null, "a", T0, []).IsSuccess);

        Assert.Equal("CustomerAccounts.PayOut.MoreThanInFavour", account.PayOut(41m, "payment", Guid.NewGuid(), null, "a", T0).Error.Code);
        Assert.True(account.PayOut(40m, "payment", Guid.NewGuid(), "closing the deposit", "a", T0).IsSuccess);
        Assert.Equal(0m, account.Balance);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void Amounts_must_be_positive(double amount)
    {
        var account = Account(limit: 100m);
        Assert.Equal("CustomerAccounts.Entry.AmountInvalid", account.ChargeSale((decimal)amount, Guid.NewGuid(), false, "a", T0).Error.Code);
        Assert.Equal("CustomerAccounts.Entry.AmountInvalid", account.ReceivePayment((decimal)amount, "payment", Guid.NewGuid(), null, "a", T0, []).Error.Code);
    }

    [Fact]
    public void A_payment_needs_a_reference()
        => Assert.Equal("CustomerAccounts.Entry.ReferenceRequired", Account().ReceivePayment(5m, " ", Guid.NewGuid(), null, "a", T0, []).Error.Code);
}
