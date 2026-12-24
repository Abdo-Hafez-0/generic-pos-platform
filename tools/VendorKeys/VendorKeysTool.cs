using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Tools.VendorKeys;

/// <summary>
/// PKG-05: the vendor's keys.
///
///   new licence|update &lt;key-id&gt; &lt;private-folder&gt; &lt;vendor-keys.json&gt;   make a key pair: the private key goes to the folder, the public
///                                                                key into the file. The update key is protected by a password.
///   add cloudBackup &lt;key-id&gt; &lt;public-key&gt; &lt;vendor-keys.json&gt;        add the public key BackupEscrowRecovery new-key made
///   check &lt;vendor-keys.json&gt;                                      is the file fit for a release?
///
/// An existing key is never replaced: licences, updates and backups made with it need it. A new one is added beside it.
/// Exit codes: 0 done, 1 refused (the reason is printed), 2 wrong usage.
/// </summary>
public static partial class VendorKeysTool
{
    public const int ShortestPassword = 12;
    public static readonly string[] Purposes = ["licence", "update", "cloudBackup"];

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$")]
    private static partial Regex KeyIdShape();

    private sealed class Refused(string reason) : Exception(reason);

    private sealed record Entry(string keyId, string publicKey);

    /// <param name="askPassword">Asks for a password without showing it; null = there is nobody to ask.</param>
    public static int Run(string[] args, TextWriter output, TextWriter error, Func<string, string?> askPassword)
    {
        try
        {
            switch (args)
            {
                case ["new", "licence" or "update", var keyId, var folder, var file]:
                    New(args[1], keyId, folder, file, output, askPassword);
                    return 0;
                case ["add", "cloudBackup", var keyId, var publicKey, var file]:
                    Add(file, "cloudBackup", keyId, publicKey);
                    output.WriteLine($"Public key '{keyId}' added to {file}.");
                    return 0;
                case ["check", var file]:
                    foreach (var (purpose, keys) in Checked(file))
                    {
                        if (keys.Count == 0) throw new Refused($"there is no {purpose} key.");
                        output.WriteLine($"{purpose}: {string.Join(", ", keys.Select(k => k.keyId))}");
                    }

                    return 0;
                default:
                    error.WriteLine("Usage:");
                    error.WriteLine("  VendorKeys new licence|update <key-id> <private-folder> <vendor-keys.json>");
                    error.WriteLine("  VendorKeys add cloudBackup <key-id> <public-key> <vendor-keys.json>");
                    error.WriteLine("  VendorKeys check <vendor-keys.json>");
                    return 2;
            }
        }
        catch (Exception ex) when (ex is Refused or IOException or UnauthorizedAccessException or JsonException)
        {
            error.WriteLine($"Refused: {ex.Message}");
            return 1;
        }
    }

    private static void New(string purpose, string keyId, string folder, string file, TextWriter output, Func<string, string?> askPassword)
    {
        CheckNew(Checked(file), keyId);   // before anything is written
        folder = Path.GetFullPath(folder);
        for (var up = new DirectoryInfo(folder); up is not null; up = up.Parent)
        {
            if (File.Exists(Path.Combine(up.FullName, "GenericPOS.sln")))
                throw new Refused($"{folder} is inside the source code ({up.FullName}). A private key must never be there.");
            if (Path.Exists(Path.Combine(up.FullName, ".git")))
                output.WriteLine($"Warning: {up.FullName} is a git folder. Never commit the private key; a folder outside it is safer.");
        }

        var path = Path.Combine(folder, $"{keyId}.{purpose}-key.pem");
        if (File.Exists(path)) throw new Refused($"{path} exists already. A key is never replaced.");

        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string pem;
        if (purpose == "update")
        {
            // whoever has this key can make every shop run a program of theirs; the licence server must open its own key unattended
            var password = askPassword($"A password for the update key (at least {ShortestPassword} characters): ") ?? throw new Refused("run this in a terminal window: it asks for a password.");
            if (password.Length < ShortestPassword) throw new Refused($"the password needs at least {ShortestPassword} characters.");
            if (askPassword("The same password again: ") != password) throw new Refused("the two passwords are not the same.");
            pem = key.ExportEncryptedPkcs8PrivateKeyPem(password, new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, 600_000));
        }
        else
        {
            pem = key.ExportPkcs8PrivateKeyPem();
        }

        Directory.CreateDirectory(folder);
        WriteForThisUserOnly(path, pem);
        Add(file, purpose, keyId, Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()));
        output.WriteLine($"The {purpose} key '{keyId}' was made.");
        output.WriteLine($"  PRIVATE key: {path} - keep it secret, and keep copies in two safe places.");
        output.WriteLine($"  Public key:  added to {file}");
    }

    private static void WriteForThisUserOnly(string path, string text)
    {
        var bytes = Encoding.ASCII.GetBytes(text);
        using var stream = OperatingSystem.IsWindows() ? CreatePrivate(path) : new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        stream.Write(bytes);
        stream.Flush(flushToDisk: true);
        CryptographicOperations.ZeroMemory(bytes);
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static FileStream CreatePrivate(string path)
    {
        using var me = WindowsIdentity.GetCurrent();
        var security = new FileSecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new FileSystemAccessRule(me.User!, FileSystemRights.FullControl, AccessControlType.Allow));
        return new FileInfo(path).Create(FileMode.CreateNew, FileSystemRights.Write, FileShare.None, 4096, FileOptions.None, security);
    }

    // ------------------------------------------------------------------ the public keys file

    private static void Add(string file, string purpose, string keyId, string publicKey)
    {
        var keys = Checked(file);
        CheckNew(keys, keyId);
        keys[purpose].Add(new Entry(keyId, publicKey));
        CheckKeys(keys);
        var temporary = file + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(keys, Json) + Environment.NewLine);
        File.Move(temporary, file, overwrite: true);
    }

    private static void CheckNew(Dictionary<string, List<Entry>> keys, string keyId)
    {
        if (!KeyIdShape().IsMatch(keyId)) throw new Refused("a key id is 1 to 64 letters, digits, dots, dashes or underscores (for example update-2026).");
        if (keys.Values.SelectMany(k => k).Any(k => k.keyId == keyId)) throw new Refused($"there is a key '{keyId}' already.");
    }

    private static Dictionary<string, List<Entry>> Checked(string file)
    {
        var keys = JsonSerializer.Deserialize<Dictionary<string, List<Entry>>>(File.ReadAllText(file)) ?? [];
        if (!keys.Keys.Order(StringComparer.Ordinal).SequenceEqual(Purposes.Order(StringComparer.Ordinal)))
            throw new Refused($"{file} must have exactly: {string.Join(", ", Purposes)}.");
        CheckKeys(keys);
        return keys;
    }

    private static void CheckKeys(Dictionary<string, List<Entry>> keys)
    {
        var all = keys.Values.SelectMany(k => k).ToList();
        foreach (var key in all)
        {
            try
            {
                using var ecdsa = ECDsa.Create();
                var bytes = Convert.FromBase64String(key.publicKey);
                ecdsa.ImportSubjectPublicKeyInfo(bytes, out var read);
                if (read != bytes.Length || ecdsa.ExportParameters(false).Curve.Oid.Value != ECCurve.NamedCurves.nistP256.Oid.Value) throw new CryptographicException();
            }
            catch (Exception ex) when (ex is CryptographicException or FormatException or ArgumentNullException)
            {
                throw new Refused($"'{key.keyId}' is not a P-256 public key.");
            }
        }

        if (all.Select(k => k.keyId).Distinct(StringComparer.Ordinal).Count() != all.Count) throw new Refused("two keys have the same id.");
        if (all.Select(k => k.publicKey).Distinct(StringComparer.Ordinal).Count() != all.Count) throw new Refused("the same key is there twice: one key has one purpose.");
    }

    public static string? AskAtTheConsole(string question)
    {
        if (Console.IsInputRedirected) return null;
        Console.Write(question);
        var typed = new StringBuilder();
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter) break;
            if (key.Key == ConsoleKey.Backspace) typed.Length = Math.Max(0, typed.Length - 1);
            else if (!char.IsControl(key.KeyChar)) typed.Append(key.KeyChar);
        }

        Console.WriteLine();
        return typed.ToString();
    }
}
