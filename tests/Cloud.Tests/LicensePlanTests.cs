using Cloud.Contracts;
using Cloud.Contracts.Admin;
using LicenseServer.Application;
using Licensing.Contracts;

namespace Cloud.Tests;

/// <summary>MISS-18a: licenses made and changed by package, extras and trial.</summary>
public sealed class LicensePlanTests : IDisposable
{
    private readonly CloudWorld _w = new();

    public void Dispose() => _w.Dispose();

    private async Task<string> CustomerAsync()
    {
        ResultAssert.Ok(await _w.Modules.RegisterProductModulesAsync(_w.Actor));
        return (await _w.NewCustomerAsync()).Id.ToString();
    }

    private async Task<CreateLicenseResponse> TrialAsync()
        => ResultAssert.Ok(await _w.Licenses.CreateTrialAsync(_w.Actor, new CreateTrialLicenseRequest(await CustomerAsync())));

    [Fact]
    public async Task APaidLicense_ListsThePackagesModules_AndRunsAYear()
    {
        var customer = await CustomerAsync();

        var r = ResultAssert.Ok(await _w.Licenses.CreateForPlanAsync(_w.Actor, new CreatePlanLicenseRequest(customer, " Shop ", ["E-Receipts", "e-receipts"]))).License;

        Assert.Equal([.. ProductPlans.Shop.Modules, "fiscal"], r.Modules);
        Assert.Empty(r.Features);
        Assert.Equal("genericpos", r.ProductId);
        Assert.Equal(CloudWorld.Start, r.ValidFrom);
        Assert.Equal(CloudWorld.Start.AddYears(1), r.ValidUntil);
        Assert.Equal("shop", r.Plan);
        Assert.Equal(["e-receipts"], r.Extras);
        Assert.False(r.IsTrial);
    }

    [Fact]
    public async Task ATrial_HasEverything_ForThirtyDays()
    {
        var r = (await TrialAsync()).License;

        Assert.Equal(ProductPlans.Modules.Select(m => m.Id).Order(), r.Modules.Order());
        Assert.True(r.IsTrial);
        Assert.Equal(CloudWorld.Start.AddDays(30), r.ValidUntil);
    }

    [Fact]
    public async Task APaidPackageOnATrial_KeepsTheLicenseAndInstallation_AndReachesTheShopAtItsRenewal()
    {
        var trial = await TrialAsync();
        var id = trial.License.LicenseId;
        var installation = await _w.ActivateAsync(trial);
        _w.Clock.Advance(TimeSpan.FromDays(40));   // the trial ran out before the shop paid

        var paid = ResultAssert.Ok(await _w.Licenses.SetPlanAsync(_w.Actor, id, new SetPlanRequest("till")));

        Assert.Equal(id, paid.LicenseId);
        Assert.Equal(installation, paid.InstallationId);
        Assert.Equal("till", paid.Plan);
        Assert.False(paid.IsTrial);
        Assert.Equal(_w.Clock.GetUtcNow().AddYears(1), paid.ValidUntil);

        var renewal = await _w.Issuance().RenewAsync(new RenewalRequest(id, installation, 1));
        var payload = LicenseSerializer.TryParsePayload(renewal.License!.Payload)!;
        Assert.Equal(ProductPlans.Till.Modules, payload.Modules);
        Assert.Empty(payload.Features);
        Assert.Equal(paid.ValidUntil, payload.ValidUntil);
    }

    [Fact]
    public async Task ChangingAPaidPackage_KeepsItsExpiry_AndItsOtherFeatures()
    {
        var customer = await CustomerAsync();
        var until = CloudWorld.Start.AddMonths(8);
        var id = ResultAssert.Ok(await _w.Licenses.CreateForPlanAsync(_w.Actor, new CreatePlanLicenseRequest(customer, "till", ValidUntil: until))).License.LicenseId;
        ResultAssert.Ok(await _w.Licenses.SetEntitlementsAsync(_w.Actor, id, new SetEntitlementsRequest(ProductPlans.Till.Modules, ["special"])));

        var up = ResultAssert.Ok(await _w.Licenses.SetPlanAsync(_w.Actor, id, new SetPlanRequest("shop-plus", ["cloud-backup"])));
        Assert.Equal(until, up.ValidUntil);
        Assert.Equal(["special"], up.Features);
        Assert.Equal("shop-plus", up.Plan);

        var renewed = ResultAssert.Ok(await _w.Licenses.SetPlanAsync(_w.Actor, id, new SetPlanRequest("shop", null, until.AddYears(1))));
        Assert.Equal(until.AddYears(1), renewed.ValidUntil);
        Assert.Empty(renewed.Extras!);
        ResultAssert.Fails(await _w.Licenses.SetPlanAsync(_w.Actor, id, new SetPlanRequest("shop", null, until)), CloudErrorCodes.Validation);
    }

    [Fact]
    public async Task WrongRequests_AreRefused_AndSayWhatExists()
    {
        var customer = await CustomerAsync();
        var id = ResultAssert.Ok(await _w.Licenses.CreateForPlanAsync(_w.Actor, new CreatePlanLicenseRequest(customer, "till"))).License.LicenseId;

        var plan = await _w.Licenses.CreateForPlanAsync(_w.Actor, new CreatePlanLicenseRequest(customer, "gold"));
        ResultAssert.Fails(plan, CloudErrorCodes.Validation);
        Assert.Contains("till, shop, shop-plus", plan.Error!.Message);

        var extra = await _w.Licenses.SetPlanAsync(_w.Actor, id, new SetPlanRequest("till", ["scale"]));
        ResultAssert.Fails(extra, CloudErrorCodes.Validation);
        Assert.Contains("e-receipts, cloud-backup", extra.Error!.Message);

        ResultAssert.Fails(await _w.Licenses.SetPlanAsync(_w.Actor, Guid.NewGuid(), new SetPlanRequest("till")), CloudErrorCodes.NotFound);
        ResultAssert.Fails(await _w.Licenses.CreateTrialAsync(_w.Actor, new CreateTrialLicenseRequest("nobody")), CloudErrorCodes.Validation);

        await _w.Licenses.RevokeAsync(_w.Actor, id, null);
        ResultAssert.Fails(await _w.Licenses.SetPlanAsync(_w.Actor, id, new SetPlanRequest("shop")), CloudErrorCodes.InvalidState);
    }

    [Fact]
    public async Task ModulesNotRegisteredYet_AreRefused_AndRegisteringThemAllIsSafeToRepeat()
    {
        var customer = (await _w.NewCustomerAsync()).Id.ToString();
        ResultAssert.Fails(await _w.Licenses.CreateForPlanAsync(_w.Actor, new CreatePlanLicenseRequest(customer, "till")), CloudErrorCodes.Validation);

        await _w.NewModuleAsync("fiscal");
        await _w.Modules.RetireAsync(_w.Actor, "fiscal");
        Assert.Equal(ProductPlans.Modules.Count - 1, ResultAssert.Ok(await _w.Modules.RegisterProductModulesAsync(_w.Actor)).Count);
        Assert.Empty(ResultAssert.Ok(await _w.Modules.RegisterProductModulesAsync(_w.Actor)));

        ResultAssert.Ok(await _w.Licenses.CreateForPlanAsync(_w.Actor, new CreatePlanLicenseRequest(customer, "till")));
        // A retired module stays retired: nothing new is sold with it.
        ResultAssert.Fails(await _w.Licenses.CreateForPlanAsync(_w.Actor, new CreatePlanLicenseRequest(customer, "till", ["e-receipts"])), CloudErrorCodes.Validation);
    }

    [Fact]
    public async Task AHandMadeList_IsSpecial_AndTheAuditLogNamesThePackage()
    {
        var special = (await _w.NewLicenseAsync(["catalog", "pos"])).License;
        Assert.Null(special.Plan);
        Assert.False(special.IsTrial);

        var customer = (await _w.NewCustomerAsync("Other shop")).Id.ToString();
        ResultAssert.Ok(await _w.Modules.RegisterProductModulesAsync(_w.Actor));
        var id = ResultAssert.Ok(await _w.Licenses.CreateTrialAsync(_w.Actor, new CreateTrialLicenseRequest(customer))).License.LicenseId;
        await _w.Licenses.SetPlanAsync(_w.Actor, id, new SetPlanRequest("shop", ["e-receipts"]));

        var log = await _w.Operations.QueryAuditAsync(new AdminPortal.Application.AuditFilter(null, "license.plan", null, null, null, null), null, null);
        Assert.Contains("Trial ended; package set to Shop + E-receipts", Assert.Single(log.Items).Summary);
    }
}
