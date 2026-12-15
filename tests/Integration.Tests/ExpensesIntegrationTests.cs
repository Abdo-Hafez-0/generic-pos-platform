using Accounting.Application.Commands;
using Accounting.Contracts.Models;
using CashManagement.Contracts.Interfaces;
using Microsoft.Extensions.DependencyInjection;
using static Integration.Tests.FailureTestKit;

namespace Integration.Tests;

/// <summary>
/// MISS-13b on the real host and SQLite file: an expense paid in cash leaves this computer's drawer shift through the till's cash desk in the
/// SAME transaction as the expense - a failure on either side keeps neither; cancelling it puts the cash back.
/// </summary>
[Collection(HostCollection.Name)]
public sealed class ExpensesIntegrationTests
{
    private static async Task<T> InScopeAsync<T>(IServiceProvider services, Func<IServiceProvider, Task<T>> work)
    {
        using var scope = services.CreateScope();
        return await work(scope.ServiceProvider);
    }

    private static async Task<Guid> RentAsync(IntegrationHost host)
    {
        var added = await InScopeAsync(host.Services, sp => sp.GetRequiredService<ExpenseCategoryCommandsHandler>().HandleAsync(new AddExpenseCategoryCommand("Rent")));
        Assert.True(added.IsSuccess, added.IsFailure ? added.Error.ToString() : null);
        return added.Value.CategoryId;
    }

    private static Task<Platform.Core.Results.Result<Accounting.Application.Models.ExpenseOutcome>> RecordAsync(IntegrationHost host, Guid category, decimal amount,
        AccountingPaymentMethodContract method = AccountingPaymentMethodContract.Cash)
        => InScopeAsync(host.Services, sp => sp.GetRequiredService<ExpenseCommandsHandler>().HandleAsync(
            new RecordExpenseCommand(DateOnly.FromDateTime(DateTime.Today), category, amount, method, "Monthly")));

    private static async Task<decimal> DrawerAsync(IntegrationHost host)
        => (await InScopeAsync(host.Services, sp => sp.GetRequiredService<ICashSessionReader>().GetOpenSessionAsync("MAIN")))!.Balance;

    [Fact]
    public async Task A_cash_expense_leaves_the_drawer_and_cancelling_it_puts_the_cash_back()
    {
        await using var host = await IntegrationHost.StartAllAsync();
        await OpenCashDrawerAsync(host.Services, openingFloat: 50m);
        var rent = await RentAsync(host);

        var recorded = await RecordAsync(host, rent, 20m);

        Assert.True(recorded.IsSuccess, recorded.IsFailure ? recorded.Error.ToString() : null);
        Assert.Equal("MAIN", recorded.Value.DrawerCode);
        Assert.Equal(30m, await DrawerAsync(host));
        Assert.Equal(1L, await CountAsync(host, "acct_Expenses"));

        var cancelled = await InScopeAsync(host.Services, sp => sp.GetRequiredService<ExpenseCommandsHandler>().HandleAsync(
            new CancelExpenseCommand(recorded.Value.Expense.ExpenseId, "Paid twice")));

        Assert.True(cancelled.IsSuccess, cancelled.IsFailure ? cancelled.Error.ToString() : null);
        Assert.Equal(50m, await DrawerAsync(host));
    }

    [Fact]
    public async Task More_than_the_drawer_holds_is_refused_and_nothing_is_kept()
    {
        await using var host = await IntegrationHost.StartAllAsync();
        await OpenCashDrawerAsync(host.Services, openingFloat: 50m);
        var rent = await RentAsync(host);

        var recorded = await RecordAsync(host, rent, 80m);

        Assert.Equal("POS.AccountingCash.NotEnoughCash", recorded.Error.Code);
        Assert.Equal(50m, await DrawerAsync(host));
        Assert.Equal(0L, await CountAsync(host, "acct_Expenses"));
    }

    [Fact]
    public async Task When_the_expense_cannot_be_written_the_cash_movement_is_rolled_back_too()
    {
        await using var host = await IntegrationHost.StartAllAsync();
        await OpenCashDrawerAsync(host.Services, openingFloat: 50m);
        var rent = await RentAsync(host);

        await using (await FailInsertsAsync(host, "acct_Expenses"))
        {
            await Assert.ThrowsAnyAsync<Exception>(() => RecordAsync(host, rent, 20m));
        }

        Assert.Equal(50m, await DrawerAsync(host));
        Assert.Equal(0L, await CountAsync(host, "acct_Expenses"));
        Assert.True((await RecordAsync(host, rent, 20m)).IsSuccess);   // and the next one works
        Assert.Equal(30m, await DrawerAsync(host));
    }

    [Fact]
    public async Task Without_an_open_shift_a_cash_expense_is_refused_but_a_bank_transfer_is_not()
    {
        await using var host = await IntegrationHost.StartAllAsync();
        var rent = await RentAsync(host);

        Assert.Equal("POS.AccountingCash.DrawerNotOpen", (await RecordAsync(host, rent, 20m)).Error.Code);
        Assert.True((await RecordAsync(host, rent, 20m, AccountingPaymentMethodContract.BankTransfer)).IsSuccess);
        Assert.Equal(1L, await CountAsync(host, "acct_Expenses"));
    }
}
