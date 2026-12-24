using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Client.Launcher;

/// <summary>
/// PKG-01: GenericPOS.exe. Starts the application the updater made active (see <see cref="LaunchPlanner"/>), and exits.
/// If anything about the updates cannot be handled, it starts the installed application as it is: an update problem must never
/// keep the shop from selling. Only when the installed application itself is missing does it show an error.
/// </summary>
internal static class Program
{
    /// <summary>Set for the application: restart through the launcher (so a newly activated update is used).</summary>
    public const string LauncherPathVariable = "GENERICPOS_LAUNCHER_PATH";

    /// <summary>Set for the application: the active versions the launcher did not start ("target@version: reason" lines).</summary>
    public const string HeldBackVariable = "GENERICPOS_LAUNCHER_HELD_BACK";

    /// <summary>Set for the application: the module versions laid over the core ("module@version" lines; empty = none).</summary>
    public const string ModulesVariable = "GENERICPOS_LAUNCHER_MODULES";

    /// <summary>The installed application the launcher used (read back by the launcher when the application restarts through it).</summary>
    public const string AppDirectoryVariable = "GENERICPOS_LAUNCHER_APPDIR";

    [STAThread]
    private static int Main(string[] args)
    {
        var launcherPath = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "GenericPOS.exe");
        var settings = LauncherSettings.Resolve(AppContext.BaseDirectory, args, Environment.GetEnvironmentVariable);
        var log = new LauncherLog(new UpdateFolders(settings.UpdateRoot).LauncherDirectory);

        ProcessStartInfo start;
        try
        {
            if (settings.SharedDataFolder is { } shared) Platform.Infrastructure.Persistence.SharedFolder.Ensure(shared);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.Write($"The shop's folder could not be made: {ex.Message}");   // the application says so itself
        }

        try
        {
            start = Prepare(settings, launcherPath, LauncherSettings.ApplicationArguments(args), log);
        }
        catch (DataNeedsUpdateException ex)
        {
            log.Write($"Nothing was started: {ex.Message}. The version before it does not fit the shop's data.");
            ShowError(UpdateDamaged);
            return 4;
        }

        if (!File.Exists(start.FileName))
        {
            log.Write($"The application was not found at {start.FileName}.");
            ShowError($"Matjar cannot start: the application was not found in\n{Path.GetDirectoryName(start.FileName)}\n\nPlease install Matjar again.");
            return 2;
        }

        try
        {
            using var process = Process.Start(start);
            log.Write($"Started {start.FileName} (core {start.Environment[UpdaterRunningHostVersion]}).");
            return 0;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            log.Write($"Could not start {start.FileName}: {ex.Message}");
            ShowError("Matjar cannot start: " + ex.Message);
            return 3;
        }
    }

    /// <summary>In both languages: the launcher does not know the shop's.</summary>
    public const string UpdateDamaged =
        "Matjar cannot start, because files of its last update are missing or were changed.\n\nYour shop's data is safe. Please contact your vendor.\n\n" +
        "\u200Fلا يمكن فتح متجر لأن بعض ملفات آخر تحديث مفقودة أو تغيّرت.\n\n\u200Fبيانات متجرك سليمة. يُرجى التواصل مع المورّد.";

    public const string UpdaterRunningHostVersion = "GENERICPOS_Updater__RunningHostVersion";

    /// <exception cref="DataNeedsUpdateException">Only an update that cannot be started fits the shop's data.</exception>
    /// <summary>What to start and with what settings; falls back to the installed application when the update folders cannot be used.</summary>
    public static ProcessStartInfo Prepare(LauncherSettings settings, string launcherPath, IReadOnlyList<string> applicationArgs, LauncherLog log)
    {
        var folder = settings.AppDirectory;
        var version = settings.BaselineHostVersion;
        var heldBack = new List<HeldBack>();
        IReadOnlyList<ModuleOverlay> laidOver = [];
        var folders = new UpdateFolders(settings.UpdateRoot, settings.RunsDirectory);
        try
        {
            var planner = new LaunchPlanner(settings, folders);
            LaunchPlan plan;
            while (true)
            {
                plan = planner.Plan();
                try
                {
                    folder = new RunFolders(folders).Prepare(plan, settings.AppDirectory);
                    break;
                }
                catch (DamagedUpdateException damaged)
                {
                    planner.HoldBack(damaged);   // without it (each version is held back once, so this ends)
                }
            }

            version = plan.RunningHostVersion;
            laidOver = plan.Modules;
            heldBack.AddRange(plan.HeldBack);
            foreach (var held in plan.HeldBack)
                log.Write($"Not started: {held.Target} {held.Version} - {held.Reason}.");
            if (plan.Modules.Count > 0)
                log.Write($"Modules laid over core {plan.CoreVersion}: {string.Join(", ", plan.Modules.Select(m => m.ModuleId + " " + m.Version))}.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or NotSupportedException)
        {
            if (NeedsAnUpdate(folders, settings)) throw new DataNeedsUpdateException("the updates could not be prepared: " + ex.Message);
            log.Write($"The updates could not be prepared ({ex.Message}); the installed application is started.");
            (folder, version, laidOver) = (settings.AppDirectory, settings.BaselineHostVersion, []);
            heldBack.Add(new HeldBack("updates", "-", "the update folder could not be used: " + ex.Message));
        }

        var start = new ProcessStartInfo(Path.Combine(folder, LauncherSettings.ApplicationExe))
        {
            WorkingDirectory = folder,
            UseShellExecute = false
        };
        foreach (var arg in applicationArgs) start.ArgumentList.Add(arg);
        start.Environment[UpdaterRunningHostVersion] = version;
        start.Environment["GENERICPOS_Updater__UpdateRoot"] = settings.UpdateRoot;
        start.Environment[LauncherPathVariable] = launcherPath;
        start.Environment[AppDirectoryVariable] = settings.AppDirectory;   // a restart through the launcher finds the same installation
        start.Environment[ModulesVariable] = string.Join("\n", laidOver.Select(m => $"{m.ModuleId}@{m.Version}"));
        start.Environment[HeldBackVariable] = string.Join("\n", heldBack.Select(h => $"{h.Target}@{h.Version}: {h.Reason}"));
        return start;
    }

    /// <summary>The installed application alone does not fit the shop's data any more.</summary>
    private static bool NeedsAnUpdate(UpdateFolders folders, LauncherSettings settings)
    {
        try
        {
            return folders.ActiveVersions().Any(a => folders.DataNeedsNewerThan(a.Target, a.Target == UpdateFolders.CoreTarget ? settings.BaselineHostVersion : null));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static void ShowError(string text)
    {
        if (OperatingSystem.IsWindows()) _ = MessageBoxW(IntPtr.Zero, text, "Matjar", 0x10 /* MB_ICONERROR */);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(IntPtr owner, string text, string caption, uint type);
}

/// <summary>A short log of what the launcher did (launcher/launcher.log in the update folder; restarted when it grows past 1 MB).</summary>
internal sealed class LauncherLog(string directory)
{
    private const long MaxBytes = 1024 * 1024;

    public string Path => System.IO.Path.Combine(directory, "launcher.log");

    public void Write(string line)
    {
        try
        {
            Directory.CreateDirectory(directory);
            if (File.Exists(Path) && new FileInfo(Path).Length > MaxBytes) File.Delete(Path);
            File.AppendAllText(Path, $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz} {line}{Environment.NewLine}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // the launcher never fails because of its log
        }
    }
}
