using Accounting.Application.Commands;
using Accounting.Application.Models;
using Accounting.Application.Queries;
using Accounting.Application.Security;
using Accounting.Contracts.Interfaces;
using Accounting.Contracts.Models;
using Accounting.Domain.Entities;
using Accounting.Domain.Enums;
using Accounting.Infrastructure.DependencyInjection;
using Accounting.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Platform.Application.Abstractions.Auditing;
using Platform.Application.Abstractions.Authorization;
using Platform.Application.Abstractions.Data;
using Platform.Core.Results;
using Suppliers.Contracts.Interfaces;
using Suppliers.Contracts.Models;
using Tests.Common;
using Tests.Common.Security;

namespace Accounting.Tests.Application;

/// <summary>Suppliers known to the tests (the Suppliers module's contracts, as a stub).</summary>
internal sealed class StubSuppliers : ISupplierLookup, ISupplierReader
{
    public Dictionary<Guid, SupplierLookupResult> Known { get; } = [];

    public Guid Add(string code, string name, SupplierStatusContract status = SupplierStatusContract.Active)
    {
        var id = Guid.NewGuid();
        Known[id] = new SupplierLookupResult(id, code, name, null, null, status);
        return id;
    }

    public Task<SupplierLookupResult?> FindByIdAsync(Guid supplierId, CancellationToken cancellationToken = default) => Task.FromResult(Known.GetValueOrDefault(supplierId));
    public Task<SupplierLookupResult?> FindByCodeAsync(string code, CancellationToken cancellationToken = default) => Task.FromResult(Known.Values.FirstOrDefault(s => s.Code == code));

    public Task<IReadOnlyList<SupplierLookupResult>> SearchAsync(string text, int limit = 25, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<SupplierLookupResult>>(Known.Values.Where(s => s.Name.Contains(text, StringComparison.OrdinalIgnoreCase) || s.Code.Contains(text, StringComparison.OrdinalIgnoreCase)).ToList());

    public Task<SupplierSummaryResult> GetSummaryAsync(CancellationToken cancellationToken = default) => Task.FromResult(new SupplierSummaryResult(Known.Count, Known.Count, 0));

    public Task<IReadOnlyList<SupplierLookupResult>> ListAsync(int skip, int take, bool activeOnly = true, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<SupplierLookupResult>>(Known.Values.Where(s => !activeOnly || s.Status == SupplierStatusContract.Active).ToList());

    public Task<IReadOnlyList<SupplierLookupResult>> FindByIdsAsync(IReadOnlyCollection<Guid> supplierIds, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<SupplierLookupResult>>(supplierIds.Where(Known.ContainsKey).Select(id => Known[id]).ToList());
}

internal sealed class SuppliersFixture(TestModuleDatabase<AccountingDbContext> db, StubSuppliers suppliers, FakeCashDesk desk, RecordingEvents events, TestClock clock) : IAsyncDisposable
{
    public StubSuppliers Suppliers { get; } = suppliers;
    public FakeCashDesk Desk { get; } = desk;
    public RecordingEvents Events { get; } = events;
    public TestClock Clock { get; } = clock;

    public static async Task<SuppliersFixture> StartAsync(IAuthorizationService? authorization = null)
    {
        var suppliers = new StubSuppliers();
        var desk = new FakeCashDesk();
        var events = new RecordingEvents();
        var clock = new TestClock(new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero));
        var db = await TestModuleDatabase<AccountingDbContext>.CreateAsync(s =>
        {
            s.AddAccountingCore();
            s.AddSingleton<ISupplierLookup>(suppliers);
            s.AddSingleton<ISupplierReader>(suppliers);
            s.AddSingleton<IAccountingCashDesk>(desk);
            s.AddSingleton<IAtomicOperation>(new CountingAtomic());
            s.AddSingleton<IBusinessEventSink>(events);
            s.AddSingleton<ICurrentUser>(new Ann());
            s.AddSingleton<TimeProvider>(clock);
            if (authorization is not null) s.AddSingleton(authorization);
        });
        return new SuppliersFixture(db, suppliers, desk, events, clock);
    }

    public Task<T> InScope<T>(Func<IServiceProvider, Task<T>> action) => db.InScopeAsync(action);

    public Task<SupplierLedgerOutcome> Received(Guid supplier, decimal amount, Guid? delivery = null, string document = "PO-000001")
        => InScope(sp => sp.GetRequiredService<ISupplierLedger>().RecordGoodsReceivedAsync(new SupplierGoodsRequest(supplier, "delivery", delivery ?? Guid.NewGuid(), amount, document)));

    public Task<SupplierLedgerOutcome> Returned(Guid supplier, decimal amount, Guid? id = null, string document = "SR-000001")
        => InScope(sp => sp.GetRequiredService<ISupplierLedger>().RecordGoodsReturnedAsync(new SupplierGoodsRequest(supplier, "supplier-return", id ?? Guid.NewGuid(), amount, document)));

    public Task<Result<SupplierPaymentOutcome>> Pay(Guid supplier, decimal amount, AccountingPaymentMethodContract method = AccountingPaymentMethodContract.BankTransfer, string? note = null)
        => InScope(sp => sp.GetRequiredService<SupplierAccountCommandsHandler>().HandleAsync(new PaySupplierCommand(supplier, amount, method, note)));

    public Task<Result<SupplierAccountResult>> Opening(Guid supplier, decimal amount, string? note = null)
        => InScope(sp => sp.GetRequiredService<SupplierAccountCommandsHandler>().HandleAsync(new SetSupplierOpeningCommand(supplier, amount, note)));

    public Task<Result<IReadOnlyList<SupplierAccountRowResult>>> Rows(string? text = null, bool onlyOwing = false, IReadOnlyCollection<Guid>? ids = null)
        => InScope(sp => sp.GetRequiredService<ListSupplierAccountRowsQueryHandler>().HandleAsync(new ListSupplierAccountRowsQuery(text, onlyOwing, ids)));

    public Task<Result<SupplierStatementResult>> Statement(Guid supplier, DateTime from, DateTime to)
        => InScope(sp => sp.GetRequiredService<GetSupplierStatementQueryHandler>().HandleAsync(new GetSupplierStatementQuery(supplier, from, to)));

    public async Task<decimal> Balance(Guid supplier) => (await Rows(ids: [supplier])).Value.Single().Account.Balance;

    public ValueTask DisposeAsync() => db.DisposeAsync();
}

public sealed class SupplierAccountTests
{
    private static readonly DateTime At = new(2026, 12, 10, 9, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void What_is_owed_is_the_opening_plus_goods_received_less_goods_returned_and_payments()
    {
        var account = SupplierAccount.Open(Guid.NewGuid(), At).Value;

        Assert.True(account.SetOpening(100m, "notebook", "ann", At).IsSuccess);
        Assert.True(account.RecordReceived(250.555m, "delivery", Guid.NewGuid(), "PO-1", "ann", At).IsSuccess);   // rounded to 250.56
        Assert.True(account.RecordReturned(50m, "supplier-return", Guid.NewGuid(), "SR-1", "ann", At).IsSuccess);
        var paid = account.Pay(400m, AccountingPaymentMethod.Cash, null, "ann", At);

        Assert.True(paid.IsSuccess);
        Assert.Equal(-99.44m, account.Balance);   // paid more than owed: in the shop's favour
        Assert.Equal((0m, 99.44m), (account.Owed, account.InFavour));
        Assert.Equal([1, 2, 3, 4], account.Entries.Select(e => e.Number));
        Assert.Equal([100m, 250.56m, -50m, -400m], account.Entries.Select(e => e.Amount));
        Assert.Matches("^SP-[0-9A-F]{8}$", paid.Value.PaymentNumber);
    }

    [Fact]
    public void The_opening_is_entered_once_and_a_payment_needs_a_note_when_paid_another_way()
    {
        var account = SupplierAccount.Open(Guid.NewGuid(), At).Value;

        Assert.True(account.SetOpening(-20m, null, null, At).IsSuccess);
        Assert.Equal("Accounting.SupplierAccount.OpeningAlreadySet", account.SetOpening(5m, null, null, At).Error.Code);
        Assert.Equal("Accounting.SupplierPayment.NoteRequired", account.Pay(10m, AccountingPaymentMethod.Other, " ", null, At).Error.Code);
        Assert.Equal("Accounting.SupplierPayment.AmountDecimals", account.Pay(10.001m, AccountingPaymentMethod.BankTransfer, null, null, At).Error.Code);
        Assert.Equal("Accounting.SupplierEntry.AmountInvalid", account.Pay(0m, AccountingPaymentMethod.BankTransfer, null, null, At).Error.Code);
    }

    [Fact]
    public async Task Purchasing_puts_deliveries_and_returns_on_the_account_once_each()
    {
        await using var f = await SuppliersFixture.StartAsync();
        var acme = f.Suppliers.Add("S-1", "Acme");
        var delivery = Guid.NewGuid();

        Assert.Equal(300m, (await f.Received(acme, 300m, delivery)).BalanceAfter);
        Assert.Equal("Accounting.SupplierEntry.DuplicateReference", (await f.Received(acme, 300m, delivery)).ErrorCode);
        Assert.Equal(260m, (await f.Returned(acme, 40m)).BalanceAfter);
        Assert.Equal(260m, await f.Balance(acme));
    }

    [Fact]
    public async Task A_cash_payment_leaves_the_drawer_in_the_same_operation_and_is_audited()
    {
        await using var f = await SuppliersFixture.StartAsync();
        var acme = f.Suppliers.Add("S-1", "Acme");
        await f.Received(acme, 300m);

        var paid = await f.Pay(acme, 120m, AccountingPaymentMethodContract.Cash, "Invoice 77");

        Assert.True(paid.IsSuccess, paid.IsFailure ? paid.Error.Description : null);
        Assert.Equal((180m, "MAIN"), (paid.Value.Account.Balance, paid.Value.DrawerCode));
        var (kind, request) = Assert.Single(f.Desk.Moves);
        Assert.Equal(("out", "supplier-payment", 120m), (kind, request.ReferenceType, request.Amount));
        Assert.Equal($"Paid to supplier S-1 Acme ({paid.Value.PaymentNumber}) - Invoice 77", request.Reason);
        Assert.Equal(1, f.Desk.DrawerOpened);
        Assert.Contains(f.Events.Events, e => e.Action == "accounting.supplier-paid" && e.EntityId == acme.ToString() && e.Summary!.Contains("balance 180.00"));
    }

    [Fact]
    public async Task When_the_drawer_refuses_the_cash_the_payment_is_not_saved()
    {
        await using var f = await SuppliersFixture.StartAsync();
        var acme = f.Suppliers.Add("S-1", "Acme");
        await f.Received(acme, 300m);
        f.Desk.RefuseWith = "The drawer holds 50.00, less than 120.00.";

        var paid = await f.Pay(acme, 120m, AccountingPaymentMethodContract.Cash);

        Assert.Equal("The drawer holds 50.00, less than 120.00. Nothing was saved.", paid.Error.Description);
        Assert.Equal(300m, await f.Balance(acme));
    }

    [Fact]
    public async Task The_opening_balance_is_entered_once_and_is_the_first_line_of_the_statement()
    {
        await using var f = await SuppliersFixture.StartAsync();
        var acme = f.Suppliers.Add("S-1", "Acme");

        Assert.Equal(500m, (await f.Opening(acme, 500m, "from the notebook")).Value.Balance);
        Assert.Equal("Accounting.SupplierAccount.OpeningAlreadySet", (await f.Opening(acme, 10m)).Error.Code);
        f.Clock.Advance(TimeSpan.FromHours(1));
        await f.Received(acme, 200m, document: "PO-000007");
        f.Clock.Advance(TimeSpan.FromHours(1));
        var paid = await f.Pay(acme, 650m);
        f.Clock.Advance(TimeSpan.FromDays(2));
        await f.Returned(acme, 20m, document: "SR-000002");

        var statement = await f.Statement(acme, new DateTime(2026, 12, 10, 12, 30, 0, DateTimeKind.Utc), new DateTime(2026, 12, 11, 0, 0, 0, DateTimeKind.Utc));

        Assert.Equal(500m, statement.Value.OpeningBalance);   // the opening was entered at 12:00, before the statement starts
        Assert.Equal([SupplierEntryKindResult.Received, SupplierEntryKindResult.Payment], statement.Value.Lines.Select(l => l.Kind));
        Assert.Equal(("PO-000007", paid.Value.PaymentNumber), (statement.Value.Lines[0].Document, statement.Value.Lines[1].PaymentNumber));
        Assert.Equal(AccountingPaymentMethodContract.BankTransfer, statement.Value.Lines[1].Method);
        Assert.Equal(50m, statement.Value.ClosingBalance);
        Assert.Equal(30m, await f.Balance(acme));
    }

    [Fact]
    public async Task The_list_shows_every_active_supplier_and_only_owing_the_ones_the_shop_owes_most_first()
    {
        await using var f = await SuppliersFixture.StartAsync();
        var acme = f.Suppliers.Add("S-1", "Acme");
        var bolt = f.Suppliers.Add("S-2", "Bolt");
        var cedar = f.Suppliers.Add("S-3", "Cedar");
        await f.Received(acme, 100m);
        await f.Received(cedar, 900m);
        await f.Opening(bolt, -30m);

        var all = (await f.Rows()).Value;
        Assert.Equal(["Acme", "Bolt", "Cedar"], all.Select(r => r.Name));
        Assert.Equal((0m, 30m), (all[1].Account.Owed, all[1].Account.InFavour));

        var owing = (await f.Rows(onlyOwing: true)).Value;
        Assert.Equal(["Cedar", "Acme"], owing.Select(r => r.Name));
        Assert.Equal(["Bolt"], (await f.Rows("bol")).Value.Select(r => r.Name));
    }

    [Fact]
    public async Task Seeing_accounts_needs_view_and_paying_needs_manage()
    {
        var authorization = new ScriptedAuthorizationService(SupplierAccountCapabilities.ViewSupplierAccounts);
        await using var f = await SuppliersFixture.StartAsync(authorization);
        var acme = f.Suppliers.Add("S-1", "Acme");

        Assert.True((await f.Rows()).IsSuccess);
        Assert.True((await f.Pay(acme, 10m)).IsFailure);
        Assert.True((await f.Opening(acme, 10m)).IsFailure);
        Assert.True((await f.Received(acme, 10m)).IsSuccess);   // Purchasing's trusted call: it authorized its own user
        Assert.Contains(SupplierAccountCapabilities.ManageSupplierAccounts, authorization.Asked);
    }

    [Fact]
    public void The_module_declares_the_supplier_capabilities_view_for_every_licence_state()
    {
        var all = new AccountingCapabilityProvider().GetCapabilities().ToDictionary(c => c.Code);

        Assert.Equal(LicenseRequirement.None, all[SupplierAccountCapabilities.ViewSupplierAccounts].License);
        Assert.Equal(LicenseRequirement.Module, all[SupplierAccountCapabilities.ManageSupplierAccounts].License);
    }
}
