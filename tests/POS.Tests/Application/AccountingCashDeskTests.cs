using Accounting.Contracts.Models;
using CashManagement.Contracts.Interfaces;
using CashManagement.Contracts.Models;
using POS.Application.Devices;
using POS.Infrastructure.Services;
using Tests.Common.Hardware;

namespace POS.Tests.Application;

/// <summary>MISS-13b: the till as the accounting module's cash desk - expenses paid in cash leave this computer's drawer shift.</summary>
public sealed class AccountingCashDeskTests
{
    private sealed class Drawer : ICashMovementRecorder, ICashSessionReader
    {
        public CashSessionResult? Open { get; set; } = new(Guid.NewGuid(), "BACK", "ann", 100m, 300m, true, DateTime.UtcNow);
        public List<RecordCashMovementRequest> Movements { get; } = [];
        public string? AskedFor { get; private set; }

        public Task<RecordCashMovementResult> RecordMovementAsync(RecordCashMovementRequest request, CancellationToken cancellationToken = default)
        {
            Movements.Add(request);
            return Task.FromResult(RecordCashMovementResult.Success(Guid.NewGuid(), 0m));
        }

        public Task<CashSessionResult?> GetOpenSessionAsync(string drawerCode, CancellationToken cancellationToken = default)
        {
            AskedFor = drawerCode;
            return Task.FromResult(Open);
        }

        public Task<CashSessionResult?> GetSessionAsync(Guid sessionId, CancellationToken cancellationToken = default) => Task.FromResult(Open);
    }

    private static readonly AccountingCashRequest Rent = new("expense", Guid.NewGuid(), 120m, "Expense E-1A2B3C4D: Rent");

    [Fact]
    public async Task Cash_for_an_expense_is_a_pay_out_of_this_computers_drawer_shift_with_its_reason_and_reference()
    {
        var drawer = new Drawer();
        var desk = new AccountingCashDesk(drawer, drawer, new PosCashOptions { DrawerCode = "BACK" });

        var taken = await desk.TakeCashAsync(Rent);

        Assert.True(await desk.CanUseCashAsync());
        Assert.Equal((true, "BACK"), (taken.IsSuccess, taken.DrawerCode));
        Assert.Equal("BACK", drawer.AskedFor);
        var movement = Assert.Single(drawer.Movements);
        Assert.Equal((drawer.Open!.SessionId, CashMovementKindContract.PayOut, 120m), (movement.SessionId, movement.Kind, movement.Amount));
        Assert.Equal(("Expense E-1A2B3C4D: Rent", "expense", Rent.ReferenceId), (movement.Reason, movement.ReferenceType, movement.ReferenceId));
    }

    [Fact]
    public async Task Cash_given_back_is_a_pay_in()
    {
        var drawer = new Drawer();
        var desk = new AccountingCashDesk(drawer, drawer);

        Assert.True((await desk.ReturnCashAsync(Rent with { ReferenceType = "expense-cancel" })).IsSuccess);

        Assert.Equal(CashMovementKindContract.PayIn, Assert.Single(drawer.Movements).Kind);
    }

    [Fact]
    public async Task No_open_shift_or_too_little_cash_and_nothing_is_taken()
    {
        var drawer = new Drawer { Open = null };
        var desk = new AccountingCashDesk(drawer, drawer);

        Assert.Equal("POS.AccountingCash.DrawerNotOpen", (await desk.TakeCashAsync(Rent)).ErrorCode);

        drawer.Open = new CashSessionResult(Guid.NewGuid(), "MAIN", "ann", 50m, 100m, true, DateTime.UtcNow);
        var short_ = await desk.TakeCashAsync(Rent);
        Assert.Equal("POS.AccountingCash.NotEnoughCash", short_.ErrorCode);
        Assert.Equal("The drawer holds less than 120.00.", short_.ErrorMessage);   // MISS-17: the number only for who may see the expected cash
        var manager = new AccountingCashDesk(drawer, drawer, authorization: new global::Tests.Common.Security.ScriptedAuthorizationService("cash.expected.view"));
        Assert.Equal("The drawer holds 100.00, less than 120.00.", (await manager.TakeCashAsync(Rent)).ErrorMessage);

        Assert.True((await desk.ReturnCashAsync(Rent)).IsSuccess);   // putting cash back needs no cash in the drawer
        Assert.Single(drawer.Movements);
    }

    [Fact]
    public async Task Without_the_cash_module_there_is_no_cash()
    {
        var desk = new AccountingCashDesk();

        Assert.False(await desk.CanUseCashAsync());
        Assert.Equal("POS.AccountingCash.Unavailable", (await desk.TakeCashAsync(Rent)).ErrorCode);
    }

    [Fact]
    public async Task The_drawer_opens_as_for_a_cash_sale_and_a_device_problem_is_only_reported()
    {
        var cashDrawer = new FakeCashDrawer();
        Assert.Null(await new AccountingCashDesk(cashDrawer: cashDrawer).OpenDrawerAsync());
        Assert.Equal(1, cashDrawer.Opened);

        Assert.Null(await new AccountingCashDesk(receiptOptions: new PosReceiptOptions { AutoOpenDrawerOnCashSale = false }, cashDrawer: cashDrawer).OpenDrawerAsync());
        Assert.Equal(1, cashDrawer.Opened);

        cashDrawer.Mode = FakeMode.NotConfigured;   // no drawer device on this computer: nothing to report
        Assert.Null(await new AccountingCashDesk(cashDrawer: cashDrawer).OpenDrawerAsync());

        cashDrawer.Mode = FakeMode.Unavailable;
        Assert.StartsWith("The cash drawer could not be opened", await new AccountingCashDesk(cashDrawer: cashDrawer).OpenDrawerAsync());
    }
}
