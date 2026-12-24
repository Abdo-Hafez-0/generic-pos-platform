using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Text.Json;
using Security.Es256;
using Security.Es256.Signing;
using Tools.VendorKeys;

namespace Updater.Tests;

/// <summary>PKG-05: the tool that makes the vendor's keys, with throw-away keys in a temporary folder.</summary>
public sealed class VendorKeysTests : IDisposable
{
    private const string Password = "correct horse battery";
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vendor-keys-" + Guid.NewGuid().ToString("N"));
    private readonly string _file;
    private readonly StringWriter _out = new(), _error = new();

    public VendorKeysTests()
    {
        Directory.CreateDirectory(_dir);
        _file = Path.Combine(_dir, "vendor-keys.json");
        File.WriteAllText(_file, """{ "licence": [], "update": [], "cloudBackup": [] }""");
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string Private => Path.Combine(_dir, "private");

    private int Run(params string[] args) => Run(_ => Password, args);

    private int Run(Func<string, string?> ask, params string[] args) => VendorKeysTool.Run(args, _out, _error, ask);

    private TrustedPublicKey Public(string purpose)
    {
        using var json = JsonDocument.Parse(File.ReadAllText(_file));
        var key = json.RootElement.GetProperty(purpose)[0];
        return new TrustedPublicKey(key.GetProperty("keyId").GetString()!, key.GetProperty("publicKey").GetString()!);
    }

    [Theory]
    [InlineData("update", Password)]
    [InlineData("licence", null)]
    public void What_the_private_key_signs_the_public_key_accepts(string purpose, string? password)
    {
        Assert.Equal(0, Run("new", purpose, "k-1", Private, _file));

        var path = Path.Combine(Private, $"k-1.{purpose}-key.pem");
        using var signer = Es256Signer.FromPemFile(path, "k-1", password);
        using var verifier = new Es256Verifier([Public(purpose)]);
        byte[] data = [1, 2, 3];
        Assert.Equal(SignatureCheck.Valid, verifier.Verify("k-1", "ES256", data, signer.Sign(data)));

        var secret = string.Concat(File.ReadAllLines(path)[1..^1]);
        Assert.DoesNotContain(secret[..40], _out.ToString() + _error + File.ReadAllText(_file));
        Assert.DoesNotContain(Password, _out.ToString() + _error);
    }

    [Fact]
    public void The_update_key_cannot_be_opened_without_its_password()
    {
        Run("new", "update", "k-1", Private, _file);
        var path = Path.Combine(Private, "k-1.update-key.pem");

        Assert.ThrowsAny<Exception>(() => Es256Signer.FromPemFile(path, "k-1"));
        Assert.ThrowsAny<CryptographicException>(() => Es256Signer.FromPemFile(path, "k-1", "another password"));
    }

    [Fact]
    public void Only_the_Windows_user_who_made_a_private_key_can_read_it()
    {
        if (!OperatingSystem.IsWindows()) return;
        Run("new", "licence", "k-1", Private, _file);

        var rules = new FileInfo(Path.Combine(Private, "k-1.licence-key.pem")).GetAccessControl().GetAccessRules(true, true, typeof(System.Security.Principal.SecurityIdentifier));

        using var me = System.Security.Principal.WindowsIdentity.GetCurrent();
        Assert.Equal(me.User, Assert.Single(rules.Cast<FileSystemAccessRule>()).IdentityReference);
    }

    [Fact]
    public void Nothing_is_made_without_a_good_password_or_inside_the_source_code_or_over_an_existing_key()
    {
        Assert.Equal(1, Run(_ => null, "new", "update", "k-1", Private, _file));
        Assert.Equal(1, Run(_ => "short", "new", "update", "k-1", Private, _file));
        var answers = new Queue<string>([Password, Password + "x"]);
        Assert.Equal(1, Run(_ => answers.Dequeue(), "new", "update", "k-1", Private, _file));
        var repository = Directory.CreateDirectory(Path.Combine(_dir, "repo")).FullName;
        File.WriteAllText(Path.Combine(repository, "GenericPOS.sln"), "");
        Assert.Equal(1, Run("new", "licence", "k-1", Path.Combine(repository, "a", "b"), _file));
        Assert.False(Directory.Exists(Private));
        Assert.False(Directory.Exists(Path.Combine(repository, "a")));

        Assert.Equal(0, Run("new", "licence", "k-1", Private, _file));
        var made = File.ReadAllText(Path.Combine(Private, "k-1.licence-key.pem"));
        Assert.Equal(1, Run("new", "licence", "k-1", Private, _file));
        Assert.Equal(1, Run("new", "update", "k-1", Private, _file));   // an id names one key
        Assert.Equal(made, File.ReadAllText(Path.Combine(Private, "k-1.licence-key.pem")));
    }

    [Fact]
    public void A_release_needs_a_key_for_every_purpose_and_one_purpose_for_every_key()
    {
        Run("new", "licence", "l", Private, _file);
        Run("new", "update", "u", Private, _file);
        Assert.Equal(1, Run("check", _file));
        Assert.Equal(1, Run("add", "cloudBackup", "b", Public("licence").PublicKey, _file));   // the same key twice
        Assert.Equal(1, Run("add", "cloudBackup", "b", "bm90IGEga2V5", _file));

        using var escrow = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        Assert.Equal(0, Run("add", "cloudBackup", "b", Convert.ToBase64String(escrow.ExportSubjectPublicKeyInfo()), _file));
        Assert.Equal(0, Run("check", _file));
        Assert.Equal(2, Run("new", "cloudBackup", "x", Private, _file));   // BackupEscrowRecovery makes that one
    }
}
