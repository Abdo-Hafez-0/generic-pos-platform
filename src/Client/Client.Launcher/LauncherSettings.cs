using System.Text.Json;
using VendorTrust;

namespace Client.Launcher;

/// <summary>
/// Where the launcher finds the installed application and the updater's folders. Read the way the application reads them (its
/// appsettings.json, then GENERICPOS_ environment variables), so both always look at the same update folder.
/// </summary>
/// <param name="RunsDirectory">
/// Where the folders the application runs from are assembled; null = "runs" in the update folder. PKG-03a: with a shop shared by the
/// computer's Windows users the update folder can be written by all of them, so each user runs from copies in a folder of their own.
/// </param>
/// <param name="TrustedKeys">The vendor's keys (id -> public key) the launcher was built with (PKG-05): what an update must be signed with.</param>
/// <param name="SharedDataFolder">The shared shop's folder, to be made with its permissions when missing; null when not shared.</param>
internal sealed record LauncherSettings(string AppDirectory, string UpdateRoot, string BaselineHostVersion, int MaxStartupAttempts,
    string? RunsDirectory = null, IReadOnlyDictionary<string, string>? TrustedKeys = null, string? SharedDataFolder = null)
{
    public const string ApplicationExe = "Client.Desktop.exe";
    public const string EnvironmentPrefix = "GENERICPOS_";

    /// <summary>
    /// The installed application is the "app" folder next to GenericPOS.exe; "--app &lt;folder&gt;" or GENERICPOS_LAUNCHER_APPDIR
    /// choose another (development, tests).
    /// </summary>
    public static LauncherSettings Resolve(string launcherDirectory, IReadOnlyList<string> args, Func<string, string?> environment)
    {
        var appDirectory = ArgumentValue(args, "--app") ?? environment(EnvironmentPrefix + "LAUNCHER_APPDIR") ?? Path.Combine(launcherDirectory, "app");
        appDirectory = Path.GetFullPath(appDirectory);

        var file = ReadSettings(Path.Combine(appDirectory, "appsettings.json"));
        string? Value(string key) => environment(EnvironmentPrefix + key.Replace(":", "__", StringComparison.Ordinal)) is { Length: > 0 } fromEnvironment
            ? fromEnvironment
            : file.TryGetValue(key, out var fromFile) && fromFile.Length > 0 ? fromFile : null;
        string? Setting(string name) => Value("Updater:" + name);

        // the same rule as the application's (DatabaseOptions, AddClientUpdater)
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var name = Value("Database:ApplicationSubDirectory") ?? "GenericPOS";
        var shared = Value("Database:DatabaseFolder") == "CommonApplicationData"
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), name)
            : null;
        var root = Setting("UpdateRoot") ?? (shared is null ? Path.Combine(local, "GenericPOS", "Updates") : Path.Combine(shared, "Updates"));
        root = Path.GetFullPath(root);
        var runs = shared is not null && root.StartsWith(shared + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ? Path.Combine(local, name, "Runs") : null;

        var configured = new List<VendorKey>();
        for (var i = 0; i < 20; i++)
            if (Setting($"TrustedKeys:{i}:KeyId") is { } keyId && Setting($"TrustedKeys:{i}:PublicKey") is { } publicKey)
                configured.Add(new VendorKey(keyId, publicKey));
        var keys = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var key in BuiltInKeys.For(BuiltInKeys.Update, configured)) keys[key.KeyId] = key.PublicKey;

        var attempts = int.TryParse(Setting("MaxStartupAttempts"), out var max) && max > 0 ? max : 2;
        return new LauncherSettings(appDirectory, root, Setting("BaselineHostVersion") ?? "1.0.0", attempts, runs, keys, shared);
    }

    /// <summary>The arguments the launcher keeps for itself; the others are handed to the application.</summary>
    public static IReadOnlyList<string> ApplicationArguments(IReadOnlyList<string> args)
    {
        var rest = new List<string>();
        for (var i = 0; i < args.Count; i++)
        {
            if (string.Equals(args[i], "--app", StringComparison.OrdinalIgnoreCase)) { i++; continue; }
            rest.Add(args[i]);
        }

        return rest;
    }

    private static string? ArgumentValue(IReadOnlyList<string> args, string name)
    {
        for (var i = 0; i < args.Count - 1; i++)
            if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase)) return args[i + 1];
        return null;
    }

    /// <summary>Every setting of the file by its path ("Updater:TrustedKeys:0:KeyId"), as the application's configuration names them.</summary>
    private static Dictionary<string, string> ReadSettings(string appSettingsPath)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (!File.Exists(appSettingsPath)) return values;
            using var document = JsonDocument.Parse(File.ReadAllText(appSettingsPath), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            Add(string.Empty, document.RootElement);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            // an unreadable appsettings.json: the defaults are used; the application reports its own configuration problems
        }

        return values;

        void Add(string path, JsonElement element)
        {
            var prefix = path.Length == 0 ? path : path + ":";
            if (element.ValueKind == JsonValueKind.Object)
                foreach (var property in element.EnumerateObject()) Add(prefix + property.Name, property.Value);
            else if (element.ValueKind == JsonValueKind.Array)
                foreach (var (item, i) in element.EnumerateArray().Select((item, i) => (item, i))) Add(prefix + i, item);
            else if (element.ValueKind is JsonValueKind.String or JsonValueKind.Number)
                values[path] = element.ToString();
        }
    }
}
