using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using Client.Desktop.Resources;
using Client.Desktop.Shell;
using Client.Licensing.Infrastructure;
using Client.Updater.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Platform.Infrastructure.Persistence;

namespace UI.Tests;

/// <summary>PKG-03a: one shop for every Windows user of the computer, open only once.</summary>
public sealed class SharedShopTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("matjar-shared-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void The_application_as_shipped_keeps_one_shop_per_computer()
    {
        using var settings = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "appsettings.json")));
        var database = settings.RootElement.GetProperty("Database");

        // an update brings this file with it: another value here would open an empty shop after the update
        Assert.Equal("CommonApplicationData", database.GetProperty("DatabaseFolder").GetString());
        Assert.Equal("Matjar", database.GetProperty("ApplicationSubDirectory").GetString());
    }

    [Fact]
    public void Licence_updates_and_data_are_in_the_shared_folder_which_every_user_may_change()
    {
        var name = "MatjarTest-" + Guid.NewGuid().ToString("N")[..8];
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), name);
        try
        {
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Database:DatabaseFolder"] = "CommonApplicationData",
                ["Database:ApplicationSubDirectory"] = name,
            }).Build();
            var services = new ServiceCollection();
            services.AddClientLicensing(configuration);
            services.AddClientUpdater(configuration);
            using var provider = services.BuildServiceProvider();

            Assert.Equal(Path.Combine(folder, "genericpos.db"), configuration.GetSection("Database").Get<DatabaseOptions>()!.ResolveDatabasePath());
            Assert.Equal(Path.Combine(folder, "Licensing"), provider.GetRequiredService<LicensingStorageOptions>().Directory);
            Assert.Equal(Path.Combine(folder, "Updates"), provider.GetRequiredService<UpdateStore>().Root);

            // what one user writes there can be changed by the others
            var file = Path.Combine(folder, "Licensing", "x.txt");
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, "x");
            var users = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);
            Assert.Contains(new FileInfo(file).GetAccessControl().GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>(),
                r => r.IdentityReference == users && r.AccessControlType == AccessControlType.Allow && r.FileSystemRights.HasFlag(FileSystemRights.Modify));
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void A_shop_opens_once_and_again_after_it_was_closed()
    {
        using (var first = OneCopy.TryOpen(_folder, out _))
        {
            Assert.NotNull(first);
            Assert.Null(OneCopy.TryOpen(_folder, out var other));
            Assert.Equal((Environment.ProcessId, Environment.UserName), (other!.ProcessId, other.WindowsUser));

            using var another = OneCopy.TryOpen(Directory.CreateDirectory(Path.Combine(_folder, "demo")).FullName, out _);
            Assert.NotNull(another);   // another shop beside it
        }

        using var again = OneCopy.TryOpen(_folder, out _);
        Assert.NotNull(again);
    }

    [Fact]
    public async Task The_start_stops_when_the_shop_is_open_and_the_shop_is_free_again_after_the_host_is_disposed()
    {
        using (var first = new OneCopyStep(_folder))
        {
            await first.PrepareAsync();
            var stopped = await Assert.ThrowsAsync<AlreadyOpenException>(() => new OneCopyStep(_folder).PrepareAsync());
            Assert.Equal(Environment.ProcessId, stopped.Other!.ProcessId);
        }

        using var again = new OneCopyStep(_folder);
        await again.PrepareAsync();
    }

    [Fact]
    public void The_message_names_the_other_Windows_user_only_when_it_is_another()
    {
        Assert.Equal(ShellText.AlreadyOpen, OneCopy.Message(new OpenCopy(1, 1, "Mona"), "mona"));
        Assert.Equal(ShellText.AlreadyOpen, OneCopy.Message(null, "mona"));
        Assert.Contains("Mona", OneCopy.Message(new OpenCopy(1, 2, "Mona"), "ali"));
        Assert.False(OneCopy.ShowOpenCopy(null));
        Assert.False(OneCopy.ShowOpenCopy(new OpenCopy(int.MaxValue, 1, "Mona")));   // it has ended meanwhile
    }
}
