using Client.Host.Hosting;
using Client.Updater.Application;
using Client.Updater.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Platform.Presentation.Localization;
using System.Windows;

namespace Client.Desktop;

/// <summary>
/// Application entry point and composition root for the WPF desktop shell.
///
/// Startup sequence:
///   1. WPF Application.OnStartup fires
///   2. Create the application host via ApplicationHostBuilder
///   3. Register the hosting modules of DesktopComposition
///   4. Build the host
///   5. Start the host asynchronously (DI, logging, config, services are initialized)
///   6. Show the sign-in window (Stage 11: first-run setup / sign-in / password change); closing it exits.
///      Once it has rendered, the start was healthy (FIX-03): activated updates that really run are confirmed
///   7. Resolve the main window from DI and show it
///   8. On exit: stop the host gracefully
///
/// IMPORTANT rules for this class:
/// - Do NOT put business logic here.
/// - Do NOT access databases here.
/// - Do NOT query business data here.
/// - This class only creates the host and shows the main window.
/// - The main window itself must also contain no business logic.
/// </summary>
public partial class App : Application
{
    private IApplicationHost? _applicationHost;
    private Shell.CrashHandling? _crashes;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // PKG-03b: the installer and the release build ask for one task and no window
        if (SetupTasks.Run(e.Args) is { } done)
        {
            Shutdown(done);
            return;
        }

        // MISS-05: from the very start, a failure nobody handles is written as a crash report (and the person told plainly)
        _crashes = new Shell.CrashHandling(
            message => MessageBox.Show(message, Client.Desktop.Resources.ShellText.CrashTitle, MessageBoxButton.OK, MessageBoxImage.Error),
            Shutdown);
        _crashes.Attach(Dispatcher);

        // MISS-11c-3: a module's own window (the till's registration) gets the dark title bar in the dark theme too
        Platform.Presentation.Screens.OwnedWindows.Decorate = window => { if (window is Window w) Themes.TitleBar.Follow(w); };

        try
        {
            // MISS-04d: after "Restart now" (a confirmed restore) wait until the previous copy has ended, so the data files are free.
            Shell.RestartHandoff.WaitForPreviousInstance();

            // Build the application host from the desktop composition (DesktopComposition: platform, client components, every module).
            var builder = ApplicationHostBuilder.Create();
            foreach (var module in DesktopComposition.HostingModules())
                builder.WithModule(module);
            _applicationHost = builder.Build();

            // Start all hosted services (logging, configuration, module discovery, etc.)
            await _applicationHost.StartAsync();
            _crashes.Use(_applicationHost.Services);   // reports now go to the Logs folder next to the data, with the modules

            // Log successful startup.
            var logger = _applicationHost.Services.GetRequiredService<ILogger<App>>();
            logger.LogInformation(
                "GenericPOS application started. Environment: {Environment}",
                Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT") ?? "Production");

            // Stage 11: nobody reaches the shell without signing in. The start screen handles first-run setup (create the first
            // administrator), sign-in and the forced change of a temporary password, in the installation's language (Ui:Culture, FIX-01a;
            // an unknown value falls back to English). Closing it exits the application.
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var session = _applicationHost.Services.GetRequiredService<DesktopSession>();
            UiCulture.ApplyFormatting(session.InstallationLanguage);   // numbers and dates: the installation's, whatever the screen language
            logger.LogInformation("Installation language: {Culture}.", UiCulture.Resolve(session.InstallationLanguage).Name);
            if (!session.ShowSignIn(signIn => signIn.ContentRendered += (_, _) => _ = ConfirmHealthyStartAsync(_applicationHost.Services, logger)))
            {
                logger.LogInformation("Nobody signed in; the application exits.");
                Shutdown(exitCode: 0);
                return;
            }

            // FIX-13b: the shell window (resolved from DI in DesktopSession) in the signed-in user's own language
            await session.OpenShellAsync();
        }
        catch (Shell.AlreadyOpenException ex)
        {
            // PKG-03a: the shop is open already: its window comes to the front, or the person is told where it is open
            if (!Shell.OneCopy.ShowOpenCopy(ex.Other))
            {
                UiCulture.Apply(_applicationHost!.Services.GetRequiredService<DesktopSession>().InstallationLanguage);
                Say(Shell.OneCopy.Message(ex.Other, Environment.UserName), MessageBoxImage.Information);
            }

            Shutdown(exitCode: 0);
        }
        catch (DataUpdateException ex)
        {
            // PKG-02: the new version could not prepare the shop's data. It is as it was; the previous version comes back if there is one.
            System.Diagnostics.Debug.WriteLine(ex);
            _crashes.Use(_applicationHost!.Services);   // the host was built; only its start was stopped
            _crashes.OnStartupFailure(ex);
            UiCulture.Apply(_applicationHost.Services.GetRequiredService<DesktopSession>().InstallationLanguage);
            Say(Shell.DataUpdateMessage.For(ex.Failure), MessageBoxImage.Warning);
            if (ex.Failure == DataUpdateFailure.WentBack) new Shell.DesktopRestarter().Restart();
            else Shutdown(exitCode: 1);
        }
        catch (Exception ex)
        {
            // If host startup fails, show a plain statement and exit cleanly. The exception itself (database text, paths) goes to the log
            // and a crash report only (MISS-05: the reporter never throws).
            try
            {
                if (_applicationHost is not null) _crashes.Use(_applicationHost.Services);   // built but not started: still next to the data
            }
            catch (InvalidOperationException)
            {
                // the host was never built: the report goes to %LOCALAPPDATA%\GenericPOS\Logs
            }

            _crashes.OnStartupFailure(ex);

            System.Diagnostics.Debug.WriteLine(ex);
            MessageBox.Show(
                StartupFailure.Describe(ex),
                "Startup Error",
                MessageBoxButton.OK,
                MessageBoxImage.Error);

            Shutdown(exitCode: 1);
        }
    }

    /// <summary>A message before any window exists, in the language already applied (read from right to left in Arabic).</summary>
    private static void Say(string text, MessageBoxImage image)
        => MessageBox.Show(text, Client.Desktop.Resources.ShellText.CrashTitle, MessageBoxButton.OK, image, MessageBoxResult.OK,
            System.Globalization.CultureInfo.CurrentUICulture.TextInfo.IsRightToLeft ? MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign : MessageBoxOptions.None);

    /// <summary>
    /// FIX-03: the host started (every hosted service, migrations, the fail-fast module lifecycle) and the start screen is shown - a
    /// healthy start, without waiting for anyone to sign in. Never fails the application.
    /// </summary>
    private static async Task ConfirmHealthyStartAsync(IServiceProvider services, ILogger logger)
    {
        services.GetService<IDataUpdateGuard>()?.MarkHealthy();   // PKG-02: first, and before anyone can work: the data is never put back from now on
        try
        {
            if (services.GetService<StartupHealthConfirmation>() is not { } confirmation) return;
            foreach (var target in await confirmation.ConfirmAsync())
                logger.LogInformation("Healthy start confirmed for the update of {Target}.", target);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Confirming the healthy start failed; the application continues.");
        }
    }

    protected override async void OnExit(ExitEventArgs e)
    {
        if (_applicationHost is not null)
        {
            try
            {
                await _applicationHost.StopAsync();
            }
            catch (Exception ex)
            {
                // Log shutdown errors to debug output since logging may already be torn down.
                System.Diagnostics.Debug.WriteLine($"Error during host shutdown: {ex.Message}");
            }
        }

        base.OnExit(e);
    }
}
