using CashManagement.Application.Commands;
using CashManagement.Application.Security;
using CashManagement.Contracts.Interfaces;
using CashManagement.Contracts.Models;
using CashManagement.Infrastructure.DependencyInjection;
using CashManagement.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Platform.Application.Abstractions.Authorization;
using Tests.Common;
using Tests.Common.Security;

namespace CashManagement.Tests.Security;

public sealed class CashManagementAuthorizationTests
{
    private static async Task<(TestModuleDatabase<CashManagementDbContext> Db, ScriptedAuthorizationService Auth)> StartAsync(params string[] allowed)
    {
        var auth = new ScriptedAuthorizationService(allowed);
        var db = await TestModuleDatabase<CashManagementDbContext>.CreateAsync(s =>
        {
            s.AddCashManagementCore();
            s.AddSingleton<IAuthorizationService>(auth);
        });
        return (db, auth);
    }

    private static Task<int> SessionCountAsync(TestModuleDatabase<CashManagementDbContext> db)
        => db.InScopeAsync(sp => sp.GetRequiredService<CashManagementDbContext>().CashSessions.CountAsync());

    private sealed class SignedIn(string userName) : ICurrentUser
    {
        public bool IsAuthenticated => true;
        public Guid UserId { get; } = Guid.NewGuid();
        public string UserName => userName;
        public string DisplayName => userName;
    }

    [Fact]
    public async Task The_drawer_records_the_signed_in_user_whatever_name_the_caller_passes()
    {
        var auth = new ScriptedAuthorizationService(CashManagementCapabilities.ManageSessions, CashManagementCapabilities.RecordMovement);
        await using var db = await TestModuleDatabase<CashManagementDbContext>.CreateAsync(s =>
        {
            s.AddCashManagementCore();
            s.AddSingleton<IAuthorizationService>(auth);
            s.AddSingleton<ICurrentUser>(new SignedIn("ann"));
        });
        using var scope = db.CreateScope();
        var sp = scope.ServiceProvider;

        var id = (await sp.GetRequiredService<OpenCashSessionCommandHandler>().HandleAsync(new OpenCashSessionCommand("main", "bob", 100m))).Value;
        Assert.True((await sp.GetRequiredService<RecordCashMovementCommandHandler>().HandleAsync(
            new RecordCashMovementCommand(id, global::CashManagement.Domain.Enums.CashMovementKind.PayOut, 20m, "milk", RecordedBy: "bob"))).IsSuccess);
        Assert.True((await sp.GetRequiredService<CloseCashSessionCommandHandler>().HandleAsync(new CloseCashSessionCommand(id, 80m, "bob"))).IsSuccess);

        var session = await sp.GetRequiredService<global::CashManagement.Application.Queries.GetCashSessionQueryHandler>()
            .HandleAsync(new global::CashManagement.Application.Queries.GetCashSessionQuery(id));
        Assert.Equal(("ann", "ann", "ann"), (session!.OpenedBy, session.ClosedBy, Assert.Single(session.Movements).RecordedBy));
    }

    [Fact]
    public async Task Opening_closing_and_recording_cash_each_need_their_capability()
    {
        var (db, auth) = await StartAsync();
        await using var _ = db;
        using var scope = db.CreateScope();
        var sp = scope.ServiceProvider;

        var open = await sp.GetRequiredService<OpenCashSessionCommandHandler>().HandleAsync(new OpenCashSessionCommand("main", "ann", 100m));
        var close = await sp.GetRequiredService<CloseCashSessionCommandHandler>().HandleAsync(new CloseCashSessionCommand(Guid.NewGuid(), 100m, "ann"));
        var movement = await sp.GetRequiredService<RecordCashMovementCommandHandler>().HandleAsync(
            new RecordCashMovementCommand(Guid.NewGuid(), global::CashManagement.Domain.Enums.CashMovementKind.PayOut, 50m, "take the money"));

        Assert.Equal(SecurityErrors.ForbiddenCode, open.Error.Code);
        Assert.Equal(SecurityErrors.ForbiddenCode, close.Error.Code);
        Assert.Equal(SecurityErrors.ForbiddenCode, movement.Error.Code);
        Assert.Contains(CashManagementCapabilities.ManageSessions, auth.Asked);
        Assert.Contains(CashManagementCapabilities.RecordMovement, auth.Asked);
        Assert.Equal(0, await SessionCountAsync(db));
    }

    [Fact]
    public async Task With_the_capability_a_session_opens()
    {
        var (db, _) = await StartAsync(CashManagementCapabilities.ManageSessions);
        await using var _2 = db;
        using var scope = db.CreateScope();

        var open = await scope.ServiceProvider.GetRequiredService<OpenCashSessionCommandHandler>().HandleAsync(new OpenCashSessionCommand("main", "ann", 100m));

        Assert.True(open.IsSuccess, open.IsFailure ? open.Error.ToString() : null);
        Assert.Equal(1, await SessionCountAsync(db));
    }

    [Fact]
    public async Task The_contract_other_modules_use_does_not_ask_for_a_second_permission()
    {
        var (db, auth) = await StartAsync(CashManagementCapabilities.ManageSessions);
        await using var _ = db;
        Guid session;
        using (var scope = db.CreateScope())
            session = (await scope.ServiceProvider.GetRequiredService<OpenCashSessionCommandHandler>().HandleAsync(new OpenCashSessionCommand("main", "ann", 100m))).Value;
        auth.Asked.Clear();
        using var other = db.CreateScope();

        var result = await other.ServiceProvider.GetRequiredService<ICashMovementRecorder>().RecordMovementAsync(
            new RecordCashMovementRequest(session, CashMovementKindContract.CashSale, 12m, null, "sale", Guid.NewGuid(), "pos"));

        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.Empty(auth.Asked);
    }

    [Fact]
    public async Task Without_the_permission_nothing_on_the_drawer_gives_the_expected_cash_away()
    {
        var (db, auth) = await StartAsync(CashManagementCapabilities.ManageSessions, CashManagementCapabilities.RecordMovement);
        await using var _ = db;
        var id = (await db.InScopeAsync(sp => sp.GetRequiredService<OpenCashSessionCommandHandler>().HandleAsync(new OpenCashSessionCommand("main", "ann", 100m)))).Value;
        await db.InScopeAsync(sp => sp.GetRequiredService<ICashMovementRecorder>().RecordMovementAsync(
            new RecordCashMovementRequest(id, CashMovementKindContract.CashSale, 37m, null, "sale", Guid.NewGuid(), "pos")));
        Task<Platform.Core.Results.Result<RecordedCashMovement>> PayOut(decimal amount) => db.InScopeAsync(sp => sp.GetRequiredService<RecordCashMovementCommandHandler>()
            .HandleAsync(new RecordCashMovementCommand(id, global::CashManagement.Domain.Enums.CashMovementKind.PayOut, amount, "milk")));
        Task<global::CashManagement.Application.DTOs.DrawerShiftDto?> Drawer() => db.InScopeAsync(sp => sp.GetRequiredService<global::CashManagement.Application.Queries.GetDrawerShiftQueryHandler>()
            .HandleAsync(new global::CashManagement.Application.Queries.GetDrawerShiftQuery("main")));

        Assert.Null((await PayOut(7m)).Value.BalanceAfter);
        var tooMuch = await PayOut(500m);
        Assert.Equal("CashManagement.Movement.InsufficientCash", tooMuch.Error.Code);
        Assert.DoesNotContain("130", tooMuch.Error.Description);
        var blind = (await Drawer())!;
        Assert.Null(blind.Balance);
        Assert.Equal([null, -7m], blind.Movements.Select(m => m.SignedAmount));   // the sale's amount is left out, the pay-out made by hand is not
        Assert.Equal([null, 7m], blind.Movements.Select(m => m.Amount));

        auth.Allowed.Add(CashManagementCapabilities.ViewExpected);
        var full = (await Drawer())!;
        Assert.Equal(130m, full.Balance);
        Assert.Equal([37m, -7m], full.Movements.Select(m => m.SignedAmount));
        Assert.Contains("130", (await PayOut(500m)).Error.Description);
        Assert.Equal(120m, (await PayOut(10m)).Value.BalanceAfter);
    }

    [Fact]
    public async Task The_shift_for_a_report_has_its_movements_and_when_the_one_before_it_closed()
    {
        var (db, _) = await StartAsync(CashManagementCapabilities.ManageSessions);
        await using var _2 = db;
        Task<Guid> Open(string drawer) => db.InScopeAsync(async sp => (await sp.GetRequiredService<OpenCashSessionCommandHandler>().HandleAsync(new OpenCashSessionCommand(drawer, "ann", 10m))).Value);
        Task Close(Guid id) => db.InScopeAsync(sp => sp.GetRequiredService<CloseCashSessionCommandHandler>().HandleAsync(new CloseCashSessionCommand(id, 9m, "ann")));
        Task<CashShiftResult?> Shift(Guid id) => db.InScopeAsync(sp => sp.GetRequiredService<ICashSessionReader>().GetShiftAsync(id));

        var first = await Open("main");
        await Close(first);
        await Close(await Open("back"));   // another drawer says nothing about this one
        var second = await Open("main");

        var closed = (await Shift(first))!;
        Assert.Equal((10m, 9m, -1m), (closed.Expected, closed.Counted, closed.Variance));
        Assert.Null(closed.PreviousClosedAtUtc);
        var open = (await Shift(second))!;
        Assert.Equal((null, closed.ClosedAtUtc), (open.ClosedAtUtc, open.PreviousClosedAtUtc));
        Assert.Null(await Shift(Guid.NewGuid()));
    }

    [Fact]
    public void Every_capability_is_declared_once_owned_by_cash_management_and_sensitive()
    {
        var catalog = new CapabilityCatalog([new CashManagementCapabilityProvider()]);

        Assert.Equal(CashManagementCapabilities.All.Count, catalog.All.Count);
        Assert.All(catalog.All, c => Assert.Equal("cash-management", c.Module));
        Assert.All(catalog.All, c => Assert.True(c.IsSensitive));
    }
}
