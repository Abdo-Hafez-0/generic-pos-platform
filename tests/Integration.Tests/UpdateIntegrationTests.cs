using System.IO.Compression;
using Client.Host.Hosting;
using Client.Updater.Application;
using Client.Updater.Domain;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Platform.Application.Modules;
using Platform.Core.Modules;
using Security.Es256.Signing;
using Tools.ModulePackager;
using Tools.UpdatePublisher;
using Updates.Contracts;
using static Integration.Tests.FailureTestKit;

namespace Integration.Tests;

/// <summary>
/// Stage 13: the update system integrated with the REAL composition - the modules the lifecycle registered (installed state), the real
/// license, the real authorization, the real restore point of the real database and the module-owned migration contract - on the offline
/// desktop. Packages are built and signed with the vendor's own tools (ModulePackager, UpdatePublisher) and a throw-away key trusted through
/// configuration, exactly as a deployment would trust the vendor's public key.
///
/// The package rules themselves (every verification step, staging, activation, journal, crash recovery, rollback) are proven in depth by
/// Updater.Tests against test doubles; here the question is whether the composed system can be bypassed.
/// </summary>
[Collection(HostCollection.Name)]
public sealed class UpdateIntegrationTests
{
    private static readonly string[] TrustKeys = ["GENERICPOS_Updater__TrustedKeys__0__KeyId", "GENERICPOS_Updater__TrustedKeys__0__PublicKey"];

    private sealed class Vendor : IDisposable
    {
        public Es256Signer Signer { get; } = Es256Signer.GenerateEphemeral("vendor-it");
        public string Dir { get; } = Path.Combine(Path.GetTempPath(), "genericpos-pkg-" + Guid.NewGuid().ToString("N"));

        public Vendor()
        {
            Directory.CreateDirectory(Dir);
            var trusted = Signer.ToTrustedKey();
            Environment.SetEnvironmentVariable(TrustKeys[0], trusted.KeyId);
            Environment.SetEnvironmentVariable(TrustKeys[1], trusted.PublicKey);
        }

        public string Module(string module, string version, string minHost = "1.0.0", PackageDependency[]? dependencies = null, string[]? entitlements = null,
            PackageMigration? migration = null, Es256Signer? signer = null)
        {
            var payload = Path.Combine(Dir, $"payload-{module}-{version}-{Guid.NewGuid():N}");
            Directory.CreateDirectory(payload);
            File.WriteAllText(Path.Combine(payload, $"{module}.Infrastructure.dll"), "binary " + module + " " + version);

            var spec = new PackageSpec(PackageType.Module, module, version, minHost, "net10.0", "GenericPOS Platform", payload,
                Dependencies: dependencies, RequiredModuleEntitlements: entitlements, Migration: migration);
            var draft = ModulePackager.CreateDraft(spec);
            Assert.True(draft.IsSuccess, string.Join("; ", draft.Errors));
            var path = Path.Combine(Dir, $"{module}-{version}-{Guid.NewGuid():N}.gpkg");
            var published = UpdatePublisher.Publish(draft.Draft!, signer ?? Signer, path);
            Assert.True(published.IsSuccess, string.Join("; ", published.Errors));
            return path;
        }

        /// <summary>A signed core package (FIX-03).</summary>
        public string Core(string version)
        {
            var payload = Path.Combine(Dir, $"payload-core-{version}-{Guid.NewGuid():N}");
            Directory.CreateDirectory(payload);
            File.WriteAllText(Path.Combine(payload, "Client.Desktop.dll"), "binary core " + version);

            var draft = ModulePackager.CreateDraft(new PackageSpec(PackageType.Core, "core", version, "1.0.0", "net10.0", "GenericPOS Platform", payload));
            Assert.True(draft.IsSuccess, string.Join("; ", draft.Errors));
            var path = Path.Combine(Dir, $"core-{version}-{Guid.NewGuid():N}.gpkg");
            var published = UpdatePublisher.Publish(draft.Draft!, Signer, path);
            Assert.True(published.IsSuccess, string.Join("; ", published.Errors));
            return path;
        }

        public void Dispose()
        {
            foreach (var key in TrustKeys) Environment.SetEnvironmentVariable(key, null);
            try { Directory.Delete(Dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private static async Task<string?> InstallAsync(IServiceProvider services, string package)
    {
        using var scope = services.CreateScope();
        var result = await scope.ServiceProvider.GetRequiredService<InstallUpdateCommandHandler>().HandleAsync(new InstallUpdateCommand(package));
        return result.IsSuccess ? null : result.Error.Code;
    }

    private static string Tamper(string package)
    {
        var tampered = Path.Combine(Path.GetDirectoryName(package)!, Path.GetFileNameWithoutExtension(package) + "-tampered.gpkg");
        File.Copy(package, tampered);
        using var zip = ZipFile.Open(tampered, ZipArchiveMode.Update);
        var entry = zip.Entries.First(e => e.FullName.StartsWith("payload/", StringComparison.Ordinal));
        var name = entry.FullName;
        entry.Delete();
        using var writer = new StreamWriter(zip.CreateEntry(name).Open());
        writer.Write("a payload the vendor never signed");
        return tampered;
    }

    [Fact]
    public async Task NoPackageCanBypassVerification_LicensingCompatibilityOrDependencies_AndARejectionChangesNothing()
    {
        using var vendor = new Vendor();
        await using var desktop = await OfflineDesktop.StartAsync();
        var shop = await CreateShopAsync(desktop.Services);
        var store = desktop.Services.GetRequiredService<Client.Updater.Infrastructure.UpdateStore>();
        var before = await VerticalSliceOwnershipTests.TableContentsAsync(desktop.Host);

        var rogue = Es256Signer.GenerateEphemeral("vendor-it");   // same key ID, different key: a forged signature
        var attempts = new (string Case, string Package, string Expected)[]
        {
            ("invalid signature", vendor.Module("catalog", "1.1.0", signer: rogue), UpdateErrorCodes.SignatureInvalid),
            ("unknown signing key", vendor.Module("catalog", "1.1.0", signer: Es256Signer.GenerateEphemeral("someone-else")), UpdateErrorCodes.UnknownSigningKey),
            ("invalid hash (payload changed after signing)", Tamper(vendor.Module("catalog", "1.1.0")), UpdateErrorCodes.HashMismatch),
            ("incompatible host version", vendor.Module("catalog", "1.1.0", minHost: "9.0.0"), UpdateErrorCodes.Incompatible),
            ("downgrade of an installed module", vendor.Module("catalog", "0.9.0"), UpdateErrorCodes.Downgrade),
            ("same version as installed", vendor.Module("sales", "1.0.0"), UpdateErrorCodes.AlreadyInstalled),
            ("invalid dependency (needs a newer installed module)", vendor.Module("inventory", "1.1.0", dependencies: [new PackageDependency("catalog", ">=", "2.0.0")]), UpdateErrorCodes.DependencyConflict),
            ("missing dependency", vendor.Module("loyalty", "1.0.0", dependencies: [new PackageDependency("crm", ">=", "1.0.0")]), UpdateErrorCodes.DependencyMissing),
            ("unauthorized (unlicensed) module", vendor.Module("payroll", "1.0.0", entitlements: ["payroll"]), UpdateErrorCodes.LicenseRequired),
            ("schema older than the installed one", vendor.Module("catalog", "1.1.0", migration: new PackageMigration(0, 0, true)), UpdateErrorCodes.InvalidMigration)
        };

        foreach (var (@case, package, expected) in attempts)
            Assert.True(await InstallAsync(desktop.Services, package) == expected, $"{@case}: expected {expected}");

        // nothing was installed or activated, no business data changed, the shop still sells, nothing went to the network
        Assert.Empty(store.ListInstalledTargets());
        Assert.Equal(before.Where(t => !t.Key.StartsWith("aud_", StringComparison.Ordinal)), (await VerticalSliceOwnershipTests.TableContentsAsync(desktop.Host)).Where(t => !t.Key.StartsWith("aud_", StringComparison.Ordinal)));
        Assert.Equal(attempts.Length, await CountAsync(desktop.Host, "aud_AuditEntries", "Action = 'security.update.rejected'"));
        var (_, cartId) = await OpenCartAsync(desktop.Services, shop, 1m);
        Assert.True((await CheckoutAsync(desktop.Services, cartId)).IsSuccess);
        Assert.Equal(0, desktop.Network.Requests);
    }

    [Fact]
    public async Task AValidPackage_IsInstalledAndActivated_ThroughTheAuthorizedHandler_AndTheInstalledStateFollows()
    {
        using var vendor = new Vendor();
        await using var desktop = await OfflineDesktop.StartAsync();
        var package = vendor.Module("catalog", "1.1.0", dependencies: []);

        Assert.Null(await InstallAsync(desktop.Services, package));

        var journal = Assert.Single(desktop.Services.GetRequiredService<Client.Updater.Infrastructure.UpdateStore>().ListJournals());
        Assert.Equal((UpdateState.Activated, "catalog", "1.1.0"), (journal.State, journal.TargetId, journal.Version));
        var catalog = desktop.Services.GetRequiredService<IInstalledStateProvider>().GetInstalledModules().Single(m => m.Id.Value == "catalog");
        Assert.Equal(ModuleVersion.Parse("1.1.0"), catalog.Version);

        // a signed-out operator cannot install anything (updates.manage), and is told so before anything is read from disk
        desktop.Services.GetRequiredService<Platform.Application.Abstractions.Authorization.ISessionManager>().SignOut();
        Assert.Equal(Platform.Application.Abstractions.Authorization.SecurityErrors.NotAuthenticatedCode, await InstallAsync(desktop.Services, vendor.Module("pos", "1.1.0")));
    }

    /// <summary>A module of the new version whose data change damages the shop's data and then fails - the worst case the copy exists for.</summary>
    private sealed class BrokenModule(string databasePath) : IHostingModule, IModuleMigrator
    {
        public void RegisterServices(HostBuilderContext context, IServiceCollection services) => services.AddSingleton<IModuleMigrator>(this);
        public ModuleId ModuleId { get; } = new("broken");
        public Task<IReadOnlyList<string>> GetPendingAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<string>>(["20270101_Broken"]);

        public async Task MigrateAsync(CancellationToken cancellationToken = default)
        {
            await SqlAsync(databasePath, "DELETE FROM cat_Barcodes; UPDATE cat_Products SET Name = 'damaged'");
            throw new InvalidOperationException("the data change failed half way");
        }
    }

    private static async Task SqlAsync(string databasePath, string sql)
    {
        await using var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={databasePath};Pooling=False");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    [Fact]
    public async Task AnUpdatesFirstStart_ChangesTheData_OrPutsItBackAndReturnsToThePreviousVersion()
    {
        // PKG-02 on the real composition: a real pending change of a real module (the user's theme), and a module that fails after it.
        const string RunningHost = "GENERICPOS_Updater__RunningHostVersion";
        using var vendor = new Vendor();
        var updates = Path.Combine(vendor.Dir, "updates");
        var clock = new global::Tests.Common.Security.TestClock(OfflineDesktop.Start);
        using var licenses = OfflineDesktop.NewLicenses(clock);
        string? folder = null;
        try
        {
            Shop shop;
            string database;
            IReadOnlyDictionary<string, string> before;
            await using (var old = await OfflineDesktop.StartAsync(null, keepFiles: true, licenses, clock, updatesFolder: updates))
            {
                folder = old.Host.Folder;
                database = old.Host.DatabasePath;
                shop = await CreateShopAsync(old.Services);
                Assert.Null(await InstallAsync(old.Services, vendor.Core("1.1.0")));
            }

            // the shop's data as the version before the theme left it
            await SqlAsync(database, "ALTER TABLE usr_Users DROP COLUMN Theme; DELETE FROM __EFMigrationsHistory WHERE MigrationId LIKE '%UserTheme'");
            before = await DumpAsync(database);
            var store = new Client.Updater.Infrastructure.UpdateStore(updates);
            Assert.Equal("1.1.0", store.ReadActive("core")?.Version);

            Environment.SetEnvironmentVariable(RunningHost, "1.1.0");
            var stopped = await Assert.ThrowsAsync<Client.Updater.Infrastructure.DataUpdateException>(
                () => OfflineDesktop.StartAsync(folder, keepFiles: true, licenses, clock, [new BrokenModule(database)], updates));
            Assert.Equal(Client.Updater.Infrastructure.DataUpdateFailure.WentBack, stopped.Failure);
            Assert.Equal(before, await DumpAsync(database));          // the theme change that had succeeded is gone too
            Assert.Null(store.ReadActive("core"));                    // the built-in version is active again
            Assert.Equal(UpdateState.RolledBack, Assert.Single(store.ListJournals()).State);

            // the previous version works on as if nothing had happened, and a good update changes the data
            Environment.SetEnvironmentVariable(RunningHost, null);
            await using (var again = await OfflineDesktop.StartAsync(folder, keepFiles: true, licenses, clock, updatesFolder: updates))
            {
                var (_, cartId) = await OpenCartAsync(again.Services, shop, 1m);
                Assert.True((await CheckoutAsync(again.Services, cartId)).IsSuccess);
                Assert.Null(await InstallAsync(again.Services, vendor.Core("1.2.0")));
            }

            await SqlAsync(database, "ALTER TABLE usr_Users DROP COLUMN Theme; DELETE FROM __EFMigrationsHistory WHERE MigrationId LIKE '%UserTheme'");
            Environment.SetEnvironmentVariable(RunningHost, "1.2.0");
            await using var updated = await OfflineDesktop.StartAsync(folder, keepFiles: true, licenses, clock, updatesFolder: updates);
            Assert.Equal("1", await ScalarAsync(updated.Host, "SELECT CAST(COUNT(*) AS TEXT) FROM pragma_table_info('usr_Users') WHERE name = 'Theme'"));
            var journal = store.ListJournals().Single(j => j.Version == "1.2.0");
            Assert.False(journal.BinaryRollbackSafe);
            Assert.True(File.Exists(journal.RestorePointPath));

            updated.Services.GetRequiredService<Client.Updater.Infrastructure.IDataUpdateGuard>().MarkHealthy();
            Assert.Equal(["core"], await updated.Services.GetRequiredService<StartupHealthConfirmation>().ConfirmAsync());
            Assert.False(File.Exists(updated.Services.GetRequiredService<Client.Updater.Infrastructure.DataUpdateStep>().NotePath));
        }
        finally
        {
            Environment.SetEnvironmentVariable(RunningHost, null);
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (folder is not null) IntegrationHost.DeleteFolder(folder);
        }
    }

    /// <summary>Every table with its columns and rows as text.</summary>
    private static async Task<IReadOnlyDictionary<string, string>> DumpAsync(string databasePath)
    {
        await using var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={databasePath};Pooling=False");
        await connection.OpenAsync();
        var dump = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var table in await IntegrationHost.QueryAsync(connection, "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%' AND name <> '__EFMigrationsLock'"))
        {
            await using var command = connection.CreateCommand();
            command.CommandText = $"SELECT * FROM \"{table}\"";
            await using var reader = await command.ExecuteReaderAsync();
            var rows = new List<string> { string.Join("|", Enumerable.Range(0, reader.FieldCount).Select(reader.GetName)) };
            while (await reader.ReadAsync()) rows.Add(string.Join("|", Enumerable.Range(0, reader.FieldCount).Select(i => reader.GetValue(i))));
            dump[table] = string.Join("\n", rows.Order(StringComparer.Ordinal));
        }

        return dump;
    }

    [Fact]
    public async Task AfterAHealthyStart_OnlyTheActivatedUpdatesThatReallyRunAreConfirmed()
    {
        // FIX-03. The core this process runs is 1.1.0 (as the PKG-01 launcher will say); the modules are the built-in ones the module host loaded.
        const string RunningHost = "GENERICPOS_Updater__RunningHostVersion";
        using var vendor = new Vendor();
        Environment.SetEnvironmentVariable(RunningHost, "1.1.0");
        try
        {
            await using var desktop = await OfflineDesktop.StartAsync();
            Assert.Null(await InstallAsync(desktop.Services, vendor.Core("1.1.0")));
            Assert.Null(await InstallAsync(desktop.Services, vendor.Module("catalog", "1.1.0", dependencies: [])));
            var store = desktop.Services.GetRequiredService<Client.Updater.Infrastructure.UpdateStore>();

            var confirmation = desktop.Services.GetRequiredService<StartupHealthConfirmation>();
            Assert.Equal(["core"], await confirmation.ConfirmAsync());
            Assert.Empty(await confirmation.ConfirmAsync());                               // once per process

            var journals = store.ListJournals().ToDictionary(j => j.TargetId);
            Assert.Equal(UpdateState.Confirmed, journals["core"].State);
            Assert.Equal(UpdateState.Activated, journals["catalog"].State);                 // activated on disk, but catalog 1.0.0 runs
            Assert.Equal(ModuleVersion.Parse("1.0.0"), desktop.Services.GetRequiredService<IRunningVersions>().Of("catalog"));
            Assert.Equal(0, desktop.Network.Requests);
        }
        finally
        {
            Environment.SetEnvironmentVariable(RunningHost, null);
        }
    }
}
