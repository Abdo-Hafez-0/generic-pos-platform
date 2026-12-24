using System.Text.Json;
using Client.Desktop;
using Client.Desktop.Shell;
using Client.Updater.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Platform.Application.Abstractions.Installation;

namespace UI.Tests;

/// <summary>PKG-03b: what the installer and the release build ask of the application.</summary>
public sealed class SetupTasksTests
{
    private sealed class Preparation(Action work) : IComputerPreparation
    {
        public string Name => "test";
        public void Prepare() => work();
    }

    [Fact]
    public void One_preparation_Windows_refuses_does_not_keep_the_others_from_being_done()
    {
        var done = 0;

        var exitCode = SetupTasks.Prepare([new Preparation(() => throw new UnauthorizedAccessException()), new Preparation(() => done++)]);

        Assert.Equal(1, exitCode);
        Assert.Equal(1, done);
        Assert.Equal(0, SetupTasks.Prepare([new Preparation(() => done++)]));
    }

    [Fact]
    public void A_normal_start_is_not_a_setup_task() => Assert.Null(SetupTasks.Run(["--safe"]));

    [Fact]
    public void The_module_versions_name_every_module_of_the_application()
    {
        using var services = DesktopCompositionTests.ServicesForViews();
        var modules = services.GetServices<Platform.Core.Modules.IModule>().ToList();
        Assert.Contains(modules, m => m.Manifest.ModuleId.Value == "pos");

        var written = JsonSerializer.Deserialize<Dictionary<string, string>>(SetupTasks.ModuleVersions(modules))!;

        Assert.All(modules, m => Assert.Equal(m.Manifest.Version.ToString(), written[m.Manifest.ModuleId.Value]));
    }

    [Fact]
    public void Data_of_a_newer_version_has_its_own_message()
        => Assert.Equal(Client.Desktop.Resources.ShellText.DataIsNewer, DataUpdateMessage.For(DataUpdateFailure.DataIsNewer));
}
