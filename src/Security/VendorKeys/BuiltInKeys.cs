using System.Text.Json;

namespace VendorTrust;

/// <summary>A vendor PUBLIC key: base64 of the DER SubjectPublicKeyInfo, NIST P-256.</summary>
internal sealed record VendorKey(string KeyId, string PublicKey);

/// <summary>
/// PKG-05: the vendor's public keys this program was built with. (One source file compiled into each program part that checks signatures, see
/// VendorKeys.props.) One key pair has one purpose. Several keys of a purpose are trusted at once, so that a key can be replaced.
/// </summary>
internal static partial class BuiltInKeys
{
    public const string Licence = "licence";
    public const string Update = "update";
    public const string CloudBackup = "cloudBackup";

    /// <summary>Only a Debug build also trusts keys from the configuration.</summary>
    public const bool TrustsConfiguredKeys =
#if TRUST_CONFIGURED_KEYS
        true;
#else
        false;
#endif

    /// <summary>The keys to trust for a purpose: the built-in ones, then (Debug build only) the configured ones.</summary>
    public static IReadOnlyList<VendorKey> For(string purpose, IEnumerable<VendorKey> configured)
        => Combine(Parse(Json, purpose), configured, TrustsConfiguredKeys);

    internal static IReadOnlyList<VendorKey> Combine(IReadOnlyList<VendorKey> builtIn, IEnumerable<VendorKey> configured, bool trustConfigured)
        => trustConfigured ? [.. builtIn, .. configured] : builtIn;

    internal static IReadOnlyList<VendorKey> Parse(string json, string purpose)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.GetProperty(purpose).EnumerateArray()
            .Select(k => new VendorKey(k.GetProperty("keyId").GetString()!, k.GetProperty("publicKey").GetString()!)).ToList();
    }
}
