using System.IO;
using System.Text.Json;
using Client.Host.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Platform.Application.Abstractions.Installation;
using Platform.Core.Modules;

namespace Client.Desktop;

/// <summary>
/// PKG-03b: what the installer and the release build ask of the application instead of opening it. Nothing is started and no data is opened.
///   --prepare-computer               what only an administrator may do (<see cref="IComputerPreparation"/>); 0 = all done, 1 = something was not allowed
///   --write-module-versions          <see cref="ModuleVersionsFile"/> next to the application: the module versions it contains
/// </summary>
public static class SetupTasks
{
    /// <summary>Read by the launcher: a module update older than the module the application already contains is no longer used.</summary>
    public const string ModuleVersionsFile = "module-versions.json";

    /// <summary>The exit code, or null when the application was started normally.</summary>
    public static int? Run(IReadOnlyList<string> args)
    {
        if (args.Contains("--prepare-computer"))
        {
            using var services = Compose();
            return Prepare(services.GetServices<IComputerPreparation>());
        }

        if (args.Contains("--write-module-versions"))
        {
            using var services = Compose();
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, ModuleVersionsFile), ModuleVersions(services.GetServices<IModule>()));
            return 0;
        }

        return null;
    }

    public static int Prepare(IEnumerable<IComputerPreparation> preparations)
    {
        var failed = 0;
        foreach (var preparation in preparations)
        {
            try
            {
                preparation.Prepare();
            }
            catch (Exception ex)   // each on its own: one that Windows refuses must not keep the others from being done
            {
                System.Diagnostics.Trace.TraceError("Not prepared: {0}: {1}", preparation.Name, ex.Message);
                failed = 1;
            }
        }

        return failed;
    }

    public static string ModuleVersions(IEnumerable<IModule> modules)
        => JsonSerializer.Serialize(modules.OrderBy(m => m.Manifest.ModuleId.Value, StringComparer.Ordinal).ToDictionary(m => m.Manifest.ModuleId.Value, m => m.Manifest.Version.ToString()),
            new JsonSerializerOptions { WriteIndented = true });

    /// <summary>The services of the real application, not started.</summary>
    private static ServiceProvider Compose()
    {
        var configuration = new ConfigurationBuilder().SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile("appsettings.json", optional: false).AddEnvironmentVariables("GENERICPOS_").Build();
        var context = new HostBuilderContext(new Dictionary<object, object>()) { Configuration = configuration, HostingEnvironment = new SetupEnvironment() };
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddLogging();
        services.AddPlatformServices(configuration);
        foreach (var module in DesktopComposition.HostingModules())
            module.RegisterServices(context, services);
        return services.BuildServiceProvider();
    }

    private sealed class SetupEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Production;
        public string ApplicationName { get; set; } = "Client.Desktop";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
