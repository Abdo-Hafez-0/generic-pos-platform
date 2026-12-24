using System.Reflection;
using Client.Desktop;
using Client.Desktop.Shell;
using Client.Host.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Platform.Presentation.Actions;
using Platform.Presentation.Screens;

namespace UI.Tests;

/// <summary>
/// The REAL desktop composition (platform services + <see cref="DesktopComposition"/>, as the host registers them) with nothing started: no database,
/// no window. Guards FIX-01 decision 1 for every screen any module UI declares now or later: a view model lives as long as the signed-in
/// session, so everything it takes in its constructor must be a singleton; scoped services are reached per action through the runner.
/// </summary>
public sealed class DesktopCompositionTests
{
    private static readonly Lazy<IServiceCollection> Services = new(Compose);

    /// <summary>The real desktop composition, for tests that build the screens views (MISS-08 hit tests).</summary>
    internal static ServiceProvider ServicesForViews() => Services.Value.BuildServiceProvider();

    private static IServiceCollection Compose()
    {
        var services = new ServiceCollection();
        var context = new HostBuilderContext(new Dictionary<object, object>())
        {
            Configuration = new ConfigurationBuilder().Build(),
            HostingEnvironment = new TestEnvironment(),
        };

        // In the order GenericApplicationHost uses: platform services first, then every hosting module.
        services.AddPlatformServices(context.Configuration);
        foreach (var module in DesktopComposition.HostingModules())
            module.RegisterServices(context, services);

        return services;
    }

    private sealed class TestEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Production;
        public string ApplicationName { get; set; } = "Client.Desktop";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    /// <summary>The constructor ActivatorUtilities would use: the public one with the most parameters.</summary>
    private static ParameterInfo[] ConstructorOf(Type type)
        => type.GetConstructors().OrderByDescending(c => c.GetParameters().Length).First().GetParameters();

    private static IEnumerable<string> NonSingletonDependencies(Type type, IServiceCollection services)
    {
        foreach (var parameter in ConstructorOf(type))
        {
            var registrations = services.Where(d => d.ServiceType == parameter.ParameterType).ToList();
            if (registrations.Count == 0)
            {
                if (!parameter.HasDefaultValue)
                    yield return $"{type.Name}({parameter.ParameterType.Name}) is not registered";
                continue;
            }

            if (registrations.Any(d => d.Lifetime != ServiceLifetime.Singleton))
                yield return $"{type.Name}({parameter.ParameterType.Name}) is {registrations.First(d => d.Lifetime != ServiceLifetime.Singleton).Lifetime}";
        }
    }

    /// <summary>PKG-02: a module with tables that forgets this would change the shop's data at its start without a copy and without a way back.</summary>
    [Fact]
    public async Task Every_module_with_tables_changes_its_data_under_the_updaters_protection()
    {
        await using var services = Services.Value.BuildServiceProvider();
        var withTables = services.GetServices<Platform.Core.Modules.IModule>().Select(m => m.Manifest).Where(m => m.DatabaseSchemaVersion > 0).Select(m => m.ModuleId.Value);
        var protectedModules = services.GetServices<Platform.Application.Modules.IModuleMigrator>().Select(m => m.ModuleId.Value);

        Assert.Equal(withTables.Order(StringComparer.Ordinal), protectedModules.Order(StringComparer.Ordinal));
        var preparations = services.GetServices<Client.Host.Hosting.IStartupPreparation>().OrderBy(p => p.Order).ToList();
        Assert.IsType<Client.Desktop.Shell.OneCopyStep>(preparations[0]);     // PKG-03a: nothing touches the data of a shop open elsewhere
        var last = preparations[^1];
        Assert.IsType<Client.Updater.Infrastructure.DataUpdateStep>(last);   // after a restored backup was put in place
    }

    [Fact]
    public void The_shell_services_are_singletons()
    {
        foreach (var type in new[] { typeof(IUiActionRunner), typeof(NavigationBuilder), typeof(IScreenFactory), typeof(ShellViewModel) })
            Assert.Equal(ServiceLifetime.Singleton, Assert.Single(Services.Value, d => d.ServiceType == type).Lifetime);
    }

    [Fact]
    public void The_shell_and_every_declared_screen_view_model_depend_only_on_singletons()
    {
        using var provider = Services.Value.BuildServiceProvider();
        var screens = provider.GetServices<IScreenProvider>().SelectMany(p => p.GetScreens()).ToList();

        var violations = NonSingletonDependencies(typeof(ShellViewModel), Services.Value)
            .Concat(screens.SelectMany(s => NonSingletonDependencies(s.ViewModelType, Services.Value)))
            .ToList();

        Assert.True(violations.Count == 0, "Reach scoped services through IUiActionRunner instead:\n  " + string.Join("\n  ", violations));
    }

    [Fact]
    public void Every_screen_view_model_and_the_shell_can_be_created_from_the_root_with_scope_validation_on()
    {
        // FIX-07: the constructor check above sees only direct parameters. Building every screen's view model (and the shell) from the ROOT
        // provider with scope validation on also catches a singleton that captures a scoped service further down - which would keep one
        // scope (and its tracking contexts) alive for the whole session. The real host does not validate scopes in Production.
        using var provider = Services.Value.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        var screens = provider.GetServices<IScreenProvider>().SelectMany(p => p.GetScreens()).ToList();
        Assert.NotEmpty(screens);

        var failures = new List<string>();
        foreach (var type in screens.Select(s => s.ViewModelType).Append(typeof(ShellViewModel)).Distinct())
        {
            try
            {
                Assert.NotNull(ActivatorUtilities.CreateInstance(provider, type));
            }
            catch (InvalidOperationException ex)
            {
                failures.Add($"{type.Name}: {ex.Message}");
            }
        }

        Assert.True(failures.Count == 0, "A view model reaches a scoped service from the root:\n  " + string.Join("\n  ", failures));
    }

    private sealed class CapturesAScopedService(DesktopCompositionTests.HoldsAScopedServiceIndirectly inner)
    {
        public object Inner => inner;
    }

    internal sealed class HoldsAScopedServiceIndirectly(Platform.Application.Abstractions.Authorization.IPermissionProvider permissions)
    {
        public object Permissions => permissions;
    }

    [Fact]
    public void The_root_check_reports_a_scoped_service_captured_indirectly()
    {
        var services = new ServiceCollection();
        foreach (var d in Services.Value) ((ICollection<ServiceDescriptor>)services).Add(d);
        services.AddSingleton<HoldsAScopedServiceIndirectly>();   // a singleton that captured a scoped service
        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });

        Assert.Empty(NonSingletonDependencies(typeof(CapturesAScopedService), services));   // the direct check cannot see it...
        Assert.Throws<InvalidOperationException>(() => ActivatorUtilities.CreateInstance(provider, typeof(CapturesAScopedService)));   // ...this one does
    }

    private sealed class HoldsAScopedService(Platform.Application.Abstractions.Authorization.IPermissionProvider permissions)
    {
        public object Permissions => permissions;
    }

    [Fact]
    public void The_guard_reports_a_view_model_that_holds_a_scoped_service()
        => Assert.Contains("is Scoped", Assert.Single(NonSingletonDependencies(typeof(HoldsAScopedService), Services.Value)));

    [Fact]
    public void Every_declared_screen_view_loads_its_xaml()
    {
        using var provider = Services.Value.BuildServiceProvider();
        var screens = provider.GetServices<IScreenProvider>().SelectMany(p => p.GetScreens()).ToList();
        Assert.NotEmpty(screens);

        // XAML is parsed when the view is constructed (a missing resource or a bad binding path in markup throws there), on the WPF
        // thread that holds the application's theme (MISS-08: the views build on the shared control styles).
        WpfThread.Run(() =>
        {
            foreach (var screen in screens)
            {
                var view = (System.Windows.FrameworkElement)Activator.CreateInstance(screen.ViewType)!;
                view.Measure(new System.Windows.Size(1000, 700));
                view.Arrange(new System.Windows.Rect(0, 0, 1000, 700));
            }
        });
    }

    [Fact]
    public void Every_declared_screen_is_valid_and_names_a_capability_some_module_declares()
    {
        using var provider = Services.Value.BuildServiceProvider();

        // Building the navigation validates every declaration (IDs, groups, views) and refuses duplicates.
        var navigation = ActivatorUtilities.CreateInstance<NavigationBuilder>(provider);
        var catalog = provider.GetRequiredService<Platform.Application.Abstractions.Authorization.ICapabilityCatalog>();

        Assert.All(navigation.Screens.Where(s => s.RequiredCapability is not null),
            s => Assert.True(catalog.Find(s.RequiredCapability!) is not null, $"Screen '{s.Id}' requires the undeclared capability '{s.RequiredCapability}'."));
    }
}
