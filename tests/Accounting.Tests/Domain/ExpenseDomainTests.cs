using Accounting.Domain.Entities;
using Accounting.Domain.Enums;

namespace Accounting.Tests.Domain;

public sealed class ExpenseDomainTests
{
    private static readonly DateTime At = new(2026, 12, 10, 9, 0, 0, DateTimeKind.Utc);
    private static readonly DateOnly Today = new(2026, 12, 10);

    private static ExpenseCategory Rent() => ExpenseCategory.Create("Rent", 1, At).Value;

    private static Expense Record(decimal amount = 500m, AccountingPaymentMethod method = AccountingPaymentMethod.BankTransfer, string? note = null, DateOnly? day = null)
        => Expense.Record(day ?? Today, Today, Rent(), amount, method, note, "ann", At).Value;

    [Fact]
    public void An_expense_keeps_its_day_category_amount_method_and_who_recorded_it()
    {
        var category = Rent();
        var expense = Expense.Record(Today.AddDays(-3), Today, category, 1250.5m, AccountingPaymentMethod.Cash, "  December rent  ", "ann", At).Value;

        Assert.Equal((Today.AddDays(-3), category.Id, 1250.5m, AccountingPaymentMethod.Cash), (expense.SpentOn, expense.CategoryId, expense.Amount, expense.Method));
        Assert.Equal(("December rent", "ann", At, false), (expense.Note, expense.RecordedBy, expense.RecordedAt, expense.IsCancelled));
        Assert.Matches("^E-[0-9A-F]{8}$", expense.Number);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-5")]
    [InlineData("10.555")]
    [InlineData("100000001")]
    public void The_amount_is_more_than_zero_with_at_most_2_decimals(string amount)
        => Assert.True(Expense.Record(Today, Today, Rent(), decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture),
            AccountingPaymentMethod.BankTransfer, null, null, At).IsFailure);

    [Fact]
    public void An_expense_cannot_be_for_a_day_still_to_come()
    {
        var result = Expense.Record(Today.AddDays(1), Today, Rent(), 10m, AccountingPaymentMethod.BankTransfer, null, null, At);

        Assert.Equal("Accounting.Expense.DayInFuture", result.Error.Code);
    }

    [Fact]
    public void Paid_another_way_the_note_says_how()
    {
        Assert.Equal("Accounting.Expense.NoteRequired", Expense.Record(Today, Today, Rent(), 10m, AccountingPaymentMethod.Other, " ", null, At).Error.Code);
        Assert.True(Expense.Record(Today, Today, Rent(), 10m, AccountingPaymentMethod.Other, "Owner's card", null, At).IsSuccess);
    }

    [Fact]
    public void A_hidden_category_takes_no_new_expense()
    {
        var category = Rent();
        category.SetActive(false, At);

        Assert.Equal("Accounting.Expense.CategoryInactive", Expense.Record(Today, Today, category, 10m, AccountingPaymentMethod.BankTransfer, null, null, At).Error.Code);
    }

    [Fact]
    public void A_correction_changes_the_day_category_and_note_but_never_the_amount()
    {
        var expense = Record(note: "old");
        var water = ExpenseCategory.Create("Water", 2, At).Value;

        Assert.True(expense.Correct(Today.AddDays(-1), Today, water, "new", At.AddHours(1)).IsSuccess);

        Assert.Equal((Today.AddDays(-1), water.Id, "new", 500m), (expense.SpentOn, expense.CategoryId, expense.Note, expense.Amount));
    }

    [Fact]
    public void A_cancelled_expense_needs_a_reason_stays_marked_and_cannot_be_changed()
    {
        var expense = Record();

        Assert.Equal("Accounting.Expense.CancelReasonRequired", expense.Cancel("  ", "bob", At).Error.Code);
        Assert.True(expense.Cancel("Typed twice", "bob", At).IsSuccess);

        Assert.Equal((true, "Typed twice", "bob"), (expense.IsCancelled, expense.CancelReason, expense.CancelledBy));
        Assert.Equal("Accounting.Expense.AlreadyCancelled", expense.Cancel("Again", "bob", At).Error.Code);
        Assert.Equal("Accounting.Expense.Cancelled", expense.Correct(Today, Today, Rent(), null, At).Error.Code);
    }

    [Fact]
    public void A_category_needs_a_name_of_at_most_60_characters()
    {
        Assert.True(ExpenseCategory.Create(" ", 1, At).IsFailure);
        Assert.True(ExpenseCategory.Create(new string('x', 61), 1, At).IsFailure);
        Assert.Equal("Rent", ExpenseCategory.Create("  Rent ", 1, At).Value.Name);
    }
}
