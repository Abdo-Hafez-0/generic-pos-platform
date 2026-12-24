using Client.Updater.Application;
using Client.Updater.Domain;
using Client.Updater.Infrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Platform.Application.Modules;
using Platform.Core.Modules;
using Updates.Contracts;

namespace Updater.Tests;

/// <summary>
/// PKG-02: the first start of a new version changes the data of a REAL database file, protected by a real copy: nothing pending, a good
/// change, a failing one, a cut-off start, a version that never starts properly, and no previous version to go back to.
/// </summary>
public sealed class DataUpdateStepTests : IDisposable
{
    private readonly UpdateWorld _w = new();
    private readonly string _db;
    private readonly FakeRunning _running = new();

    public DataUpdateStepTests()
    {
        _db = Path.Combine(_w.Dir, "shop.db");
        Sql("CREATE TABLE T (V TEXT); INSERT INTO T VALUES ('before')");
    }

    public void Dispose() => _w.Dispose();

    // ---- a start

    private DataUpdateStep Step(IModuleMigrator[] migrators, IDataSafeguard? safeguard = null)
    {
        return new DataUpdateStep(_db, _w.Store, safeguard ?? new SqliteDataSafeguard(_db, _w.Store), migrators, Service(), _w.Options, _w.Clock, NullLogger<DataUpdateStep>.Instance);
    }

    private UpdateService Service() => new(_w.Store, _w.PackageVerifier, _w.Client, _w.Installed, _w.Migrations, _w.Safeguard, _w.Options, _w.Clock,
        NullLogger<UpdateService>.Instance, _w.Events, _running);

    private async Task<UpdateJournal> ActivateAsync(string module = "catalog", string version = "1.1.0", PackageMigration? migration = null)
    {
        var installed = await _w.Service.InstallAsync(_w.PublishModule(module, version, s => s with { Migration = migration }));
        Assert.True(installed.IsSuccess);
        _running.Versions[module] = version;
        return installed.Value;
    }

    private UpdateJournal Journal(Guid id) => _w.Store.LoadJournal(id)!;

    private string[] Copies() => Directory.Exists(_w.Store.RestoreDir) ? Directory.GetFiles(_w.Store.RestoreDir, "*.bak", SearchOption.AllDirectories) : [];

    private void Sql(string sql)
    {
        using var c = new SqliteConnection($"Data Source={_db};Pooling=False");
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private string Value()
    {
        using var c = new SqliteConnection($"Data Source={_db};Pooling=False");
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT V FROM T";
        return (string)cmd.ExecuteScalar()!;
    }

    private Migrator Good(string module = "catalog") => new(module, this, () => Sql("UPDATE T SET V = 'after'"));

    private Migrator Failing(string module = "sales") => new(module, this, () =>
    {
        Sql("UPDATE T SET V = 'damaged'");
        throw new InvalidOperationException("boom");
    });

    /// <summary>The process ends in the middle of the change: nothing after it runs.</summary>
    private Migrator CutOff() => new("catalog", this, () =>
    {
        Sql("UPDATE T SET V = 'half'");
        throw new PowerCut();
    });

    // ---- tests

    [Fact]
    public async Task With_nothing_to_change_no_copy_is_made()
    {
        var idle = new Migrator("catalog", this, () => { }) { Pending = false };

        await Step([idle]).PrepareAsync();

        Assert.Equal(0, idle.Calls);
        Assert.Empty(Copies());
    }

    [Fact]
    public async Task A_new_shop_has_nothing_to_protect()
    {
        File.Delete(_db);
        var migrator = Good();

        await Step([migrator]).PrepareAsync();

        Assert.Equal(0, migrator.Calls);
        Assert.False(File.Exists(_db));
    }

    [Fact]
    public async Task A_good_change_is_kept_and_the_update_remembers_the_data_before_it()
    {
        var journal = await ActivateAsync();
        var step = Step([Good()]);

        await step.PrepareAsync();

        Assert.Equal("after", Value());
        var recorded = Journal(journal.PackageId);
        Assert.False(recorded.BinaryRollbackSafe);              // the package did not say that the previous version can work with the new data
        Assert.Equal(Assert.Single(Copies()), recorded.RestorePointPath);
        step.MarkHealthy();
        Assert.False(File.Exists(step.NotePath));
    }

    [Fact]
    public async Task A_package_that_says_its_data_fits_the_previous_version_keeps_saying_so()
    {
        var journal = await ActivateAsync(migration: new PackageMigration(1, 2, OldBinaryCompatibleWithNewSchema: true));

        await Step([Good()]).PrepareAsync();

        Assert.True(Journal(journal.PackageId).BinaryRollbackSafe);
    }

    [Fact]
    public async Task A_failing_change_puts_everything_back_and_the_previous_version_is_active_again()
    {
        var journal = await ActivateAsync();
        var good = Good();

        var stopped = await Assert.ThrowsAsync<DataUpdateException>(() => Step([good, Failing()]).PrepareAsync());

        Assert.Equal((DataUpdateFailure.WentBack, 1, "before"), (stopped.Failure, good.Calls, Value()));   // the first module's change is gone too
        Assert.Null(_w.Store.ReadActive("catalog"));
        Assert.Equal(UpdateState.RolledBack, Journal(journal.PackageId).State);

        _running.Versions["catalog"] = "1.0.0";
        await Step([]).PrepareAsync();                          // the previous version starts as always
        Assert.Equal("before", Value());
    }

    [Fact]
    public async Task Without_a_previous_version_the_data_is_put_back_and_the_start_stops()
    {
        var stopped = await Assert.ThrowsAsync<DataUpdateException>(() => Step([Failing()]).PrepareAsync());

        Assert.Equal((DataUpdateFailure.DataPutBack, "before"), (stopped.Failure, Value()));
        await Step([Good()]).PrepareAsync();                    // a corrected version finds the data whole
        Assert.Equal("after", Value());
        Assert.Empty(Copies());                                 // nothing to go back to: no copy is left behind
    }

    [Fact]
    public async Task A_cut_off_update_is_put_back_and_tried_once_more()
    {
        await ActivateAsync();
        await Assert.ThrowsAsync<PowerCut>(() => CutStartAsync());
        Assert.Equal("half", Value());

        var seen = new List<string>();
        var second = new Migrator("catalog", this, () => { seen.Add(Value()); Sql("UPDATE T SET V = 'after'"); });
        await Step([second]).PrepareAsync();

        Assert.Equal(["before"], seen);                         // it started from the whole data again
        Assert.Equal("after", Value());
    }

    [Fact]
    public async Task An_update_cut_off_twice_is_given_up()
    {
        await ActivateAsync();
        await Assert.ThrowsAsync<PowerCut>(() => CutStartAsync());
        await Assert.ThrowsAsync<PowerCut>(() => CutStartAsync());

        var stopped = await Assert.ThrowsAsync<DataUpdateException>(() => Step([Good()]).PrepareAsync());

        Assert.Equal((DataUpdateFailure.WentBack, "before"), (stopped.Failure, Value()));
        Assert.Null(_w.Store.ReadActive("catalog"));
    }

    [Fact]
    public async Task A_new_version_that_never_shows_a_window_is_undone_with_its_data()
    {
        await ActivateAsync();
        var change = Good();
        await Step([change]).PrepareAsync();                    // start 1: the data is changed, then the application ends
        change.Pending = false;
        await Step([change]).PrepareAsync();                    // start 2: the same

        var stopped = await Assert.ThrowsAsync<DataUpdateException>(() => Step([change]).PrepareAsync());

        Assert.Equal((DataUpdateFailure.WentBack, "before"), (stopped.Failure, Value()));
    }

    [Fact]
    public async Task Once_a_window_was_shown_the_data_is_never_put_back()
    {
        await ActivateAsync();
        var change = Good();
        var first = Step([change]);
        await first.PrepareAsync();
        first.MarkHealthy();
        change.Pending = false;
        Sql("UPDATE T SET V = 'sold today'");

        for (var start = 0; start < 5; start++) await Step([change]).PrepareAsync();

        Assert.Equal("sold today", Value());
    }

    [Fact]
    public async Task When_the_copy_cannot_be_made_nothing_is_changed()
    {
        await ActivateAsync();
        var change = Good();

        var stopped = await Assert.ThrowsAsync<DataUpdateException>(() => Step([change], new FakeSafeguard { FailCreate = true }).PrepareAsync());

        Assert.Equal((DataUpdateFailure.WentBack, 0, "before"), (stopped.Failure, change.Calls, Value()));
    }

    [Fact]
    public async Task When_the_data_cannot_be_put_back_the_copy_stays_and_the_next_start_does_it_first()
    {
        await ActivateAsync();
        var blocked = new BlockedRestore(new SqliteDataSafeguard(_db, _w.Store));

        var stopped = await Assert.ThrowsAsync<DataUpdateException>(() => Step([Failing()], blocked).PrepareAsync());
        Assert.Equal((DataUpdateFailure.DataNotPutBack, "damaged"), (stopped.Failure, Value()));
        Assert.Equal("1.1.0", _w.Store.ReadActive("catalog")!.Version);   // the previous version never meets the damaged data
        Assert.Single(Copies());

        var seen = new List<string>();
        await Step([new Migrator("catalog", this, () => seen.Add(Value()))]).PrepareAsync();
        Assert.Equal(["before"], seen);
    }

    [Fact]
    public async Task A_later_confirmed_update_removes_the_older_copy()
    {
        await ActivateAsync();
        await Step([Good()]).PrepareAsync();
        await _w.Service.ConfirmHealthyAsync("catalog");
        var first = Assert.Single(Copies());

        _w.Installed.Modules.RemoveAll(m => m.Id.Value == "catalog");
        _w.Installed.Modules.Add(FakeManifestModule.Module("catalog", "1.1.0"));
        var step = Step([Good()]);
        step.MarkHealthy();
        await ActivateAsync(version: "1.2.0");
        await step.PrepareAsync();
        await _w.Service.ConfirmHealthyAsync("catalog");

        Assert.NotEqual(first, Assert.Single(Copies()));
    }

    /// <summary>A start whose process dies inside the change: the step's own handling never runs, only the note and the copy stay.</summary>
    private async Task CutStartAsync()
    {
        var step = Step([CutOff()], new NoRestore(new SqliteDataSafeguard(_db, _w.Store), _w.Store.RestoreDir));
        await step.PrepareAsync();
    }

    // ---- PKG-03b: a newer version was installed over an update, or an older installer over newer data

    [Fact]
    public async Task An_older_version_does_not_open_data_a_newer_one_has_changed()
    {
        var catalog = new Migrator("catalog", this, () => { }) { Pending = false, Known = ["1"], Applied = ["1", "2-newer"] };

        var refused = await Assert.ThrowsAsync<DataUpdateException>(() => Step([catalog]).PrepareAsync());

        Assert.Equal(DataUpdateFailure.DataIsNewer, refused.Failure);
        Assert.Equal("before", Value());
        Assert.Empty(Copies());
    }

    [Fact]
    public async Task The_changes_of_another_module_in_the_same_history_are_not_taken_for_newer_ones()
    {
        var catalog = new Migrator("catalog", this, () => { }) { Pending = false, Known = ["1"], Applied = ["1", "2"] };
        var sales = new Migrator("sales", this, () => { }) { Pending = false, Known = ["2"], Applied = ["1", "2"] };

        await Step([catalog, sales]).PrepareAsync();
    }

    [Theory]
    [InlineData(true, UpdateState.RolledBack, true)]
    [InlineData(true, UpdateState.Superseded, false)]
    [InlineData(false, UpdateState.RolledBack, false)]
    public async Task Going_back_is_allowed_only_from_an_update_that_said_the_version_before_it_fits(bool fits, UpdateState state, bool opens)
    {
        var journal = await ActivateAsync(migration: new PackageMigration(1, 2, fits));
        journal.State = state;
        journal.MigrationRequired = true;
        _w.Store.SaveJournal(journal);
        _running.Versions["catalog"] = "1.0.0";
        var catalog = new Migrator("catalog", this, () => { }) { Pending = false, Known = ["1"], Applied = ["1", "2-newer"] };

        if (opens) await Step([catalog]).PrepareAsync();
        else await Assert.ThrowsAsync<DataUpdateException>(() => Step([catalog]).PrepareAsync());
    }

    [Fact]
    public async Task A_newer_installed_version_ends_the_older_update()
    {
        var journal = await ActivateAsync(version: "1.1.0");
        _running.Versions["catalog"] = "1.2.0";   // came with the installer

        await Service().RecoverAsync();

        Assert.Null(_w.Store.ReadActive("catalog"));
        Assert.Equal(UpdateState.Superseded, Journal(journal.PackageId).State);
        Assert.False(Directory.Exists(_w.Store.VersionDir("catalog", "1.1.0")));
    }

    [Theory]
    [InlineData("1.1.0")]   // the update runs
    [InlineData("1.0.0")]   // it waits for a restart
    public async Task An_update_that_is_not_older_stays_active(string runs)
    {
        await ActivateAsync(version: "1.1.0");
        _running.Versions["catalog"] = runs;

        await Service().RecoverAsync();

        Assert.Equal("1.1.0", _w.Store.ReadActive("catalog")?.Version);
        Assert.DoesNotContain(_w.Store.ListJournals(), j => j.State == UpdateState.Superseded);
    }

    private sealed class PowerCut : Exception;

    /// <summary>Stands for the dead process: a restore it would have done after the cut never happens.</summary>
    private sealed class NoRestore(IDataSafeguard inner, string restoreDirectory) : IDataSafeguard
    {
        private int _allowed = File.Exists(Path.Combine(restoreDirectory, "data-update.json")) ? 1 : 0;   // the one at its beginning
        public Task<Platform.Core.Results.Result<string>> CreateRestorePointAsync(Guid packageId, CancellationToken cancellationToken = default) => inner.CreateRestorePointAsync(packageId, cancellationToken);
        public Task<Platform.Core.Results.Result> RestoreAsync(string restorePoint, CancellationToken cancellationToken = default)
            => _allowed-- > 0 ? inner.RestoreAsync(restorePoint, cancellationToken) : throw new PowerCut();
    }

    private sealed class BlockedRestore(IDataSafeguard inner) : IDataSafeguard
    {
        public Task<Platform.Core.Results.Result<string>> CreateRestorePointAsync(Guid packageId, CancellationToken cancellationToken = default) => inner.CreateRestorePointAsync(packageId, cancellationToken);
        public Task<Platform.Core.Results.Result> RestoreAsync(string restorePoint, CancellationToken cancellationToken = default)
            => Task.FromResult(Platform.Core.Results.Result.Failure(Platform.Core.Results.Error.Failure("x", "the file is in use")));
    }

    private sealed class FakeRunning : IRunningVersions
    {
        public Dictionary<string, string> Versions { get; } = [];
        public ModuleVersion? Of(string targetId) => Versions.TryGetValue(targetId, out var v) ? ModuleVersion.Parse(v) : null;
    }

    private sealed class Migrator(string module, DataUpdateStepTests owner, Action change) : IModuleMigrator
    {
        public bool Pending { get; set; } = true;
        public int Calls { get; private set; }
        public IReadOnlyCollection<string> Known { get; init; } = [];
        public IReadOnlyList<string> Applied { get; init; } = [];
        public Task<IReadOnlyList<string>> GetAppliedAsync(CancellationToken cancellationToken = default) => Task.FromResult(Applied);
        public ModuleId ModuleId { get; } = new(module);
        public Task<IReadOnlyList<string>> GetPendingAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<string>>(Pending ? ["change-1"] : []);

        public Task MigrateAsync(CancellationToken cancellationToken = default)
        {
            Assert.NotEmpty(owner.Copies());   // never without a copy
            Calls++;
            change();
            return Task.CompletedTask;
        }
    }
}
