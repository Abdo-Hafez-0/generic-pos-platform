using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Client.Launcher;

/// <summary>One file of an update as its signed package lists it (the path with forward slashes).</summary>
internal sealed record SignedFile(string Path, string Sha256, long Length);

/// <summary>
/// PKG-03a: what a deployed version must consist of, read from the signed manifest the updater left beside it (.package/manifest.json).
/// The update folder is shared by every Windows user of the computer, so nothing in it is believed because it is there: the signature is
/// checked against the keys of the INSTALLED application (which only an administrator can change), and each file against its signed hash
/// while it is copied (<see cref="CopyTo"/>).
/// </summary>
internal sealed record SignedVersion(string Directory, string Digest, IReadOnlyList<SignedFile> Files)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Null with the reason in <paramref name="problem"/> when the version is not one the vendor signed for this target.</summary>
    public static SignedVersion? Read(string directory, string target, string version, IReadOnlyDictionary<string, string> trustedKeys, out string? problem)
    {
        problem = "its folder is missing";
        if (!System.IO.Directory.Exists(directory)) return null;

        problem = "its signed file list is missing or damaged";
        try
        {
            var envelope = JsonSerializer.Deserialize<Envelope>(File.ReadAllText(Path.Combine(directory, UpdateFolders.PackageInfoFolder, "manifest.json")), Json);
            if (envelope is not { Manifest: { Length: > 0 } text, Signature: { Length: > 0 } signature, KeyId: { Length: > 0 } keyId }) return null;

            var signed = Convert.FromBase64String(text);
            if (envelope.Algorithm != "ES256" || !trustedKeys.TryGetValue(keyId, out var publicKey) || !IsSigned(signed, Convert.FromBase64String(signature), publicKey))
            {
                problem = "it is not signed by the vendor";
                return null;
            }

            var manifest = JsonSerializer.Deserialize<Manifest>(Encoding.UTF8.GetString(signed), Json);
            if (manifest?.Files is not { Count: > 0 } files) return null;
            if (manifest.TargetId != target || manifest.Version != version)
            {
                problem = $"its files are those of {manifest.TargetId} {manifest.Version}";
                return null;
            }

            if (files.Any(f => !IsInside(directory, f.Path))) return null;

            problem = null;
            return new SignedVersion(directory, Convert.ToHexString(SHA256.HashData(signed)), files);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or FormatException or CryptographicException)
        {
            return null;
        }
    }

    public bool Holds(string file) => Files.Any(f => string.Equals(f.Path, file, StringComparison.OrdinalIgnoreCase));

    /// <summary>These bytes are the listed file.</summary>
    public bool IsSigned(string file, byte[] content)
        => Files.Any(f => f.Path == file && string.Equals(f.Sha256, Convert.ToHexString(SHA256.HashData(content)), StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Copies exactly the listed files. What is hashed is what is written, so a file changed at the same moment cannot slip through.
    /// Throws <see cref="DamagedUpdateException"/> when a file is missing or is not the signed one.
    /// </summary>
    public void CopyTo(string destination, string target, string version)
    {
        var buffer = new byte[128 * 1024];
        foreach (var file in Files)
        {
            var source = Path.Combine(Directory, file.Path);
            if (!File.Exists(source)) throw new DamagedUpdateException(target, version, $"its file {file.Path} is missing");

            var written = Path.Combine(destination, file.Path);
            System.IO.Directory.CreateDirectory(Path.GetDirectoryName(written)!);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            using (var from = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var to = new FileStream(written, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                int read;
                while ((read = from.Read(buffer)) > 0)
                {
                    hash.AppendData(buffer, 0, read);
                    to.Write(buffer, 0, read);
                }
            }

            if (!string.Equals(Convert.ToHexString(hash.GetHashAndReset()), file.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new DamagedUpdateException(target, version, $"its file {file.Path} was changed after it was installed");
        }
    }

    private static bool IsSigned(byte[] data, byte[] signature, string publicKey)
    {
        using var key = ECDsa.Create();
        key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKey), out _);
        return key.VerifyData(data, signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
    }

    private static bool IsInside(string directory, string? path)
        => !string.IsNullOrWhiteSpace(path)
           && Path.GetFullPath(Path.Combine(directory, path)).StartsWith(Path.GetFullPath(directory) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    private sealed record Envelope(string? Manifest, string? KeyId, string? Algorithm, string? Signature);

    private sealed record Manifest(string? TargetId, string? Version, List<SignedFile>? Files);
}

/// <summary>A deployed version is not what the vendor signed; the launcher holds it back and plans again.</summary>
internal sealed class DamagedUpdateException(string target, string version, string reason) : Exception($"{target} {version}: {reason}")
{
    public string Target { get; } = target;
    public string Version { get; } = version;
    public string Reason { get; } = reason;
}

/// <summary>
/// The version that must run cannot, and the one before it does not fit the shop's data any more (PKG-02): starting it could write wrong
/// data, so nothing is started and the shop is told.
/// </summary>
internal sealed class DataNeedsUpdateException(string reason) : Exception(reason);
