using Fiscal.Saudi;
using Platform.Application.Abstractions.Installation;

namespace Fiscal.Infrastructure.Services;

/// <summary>
/// PKG-03b: the till's ZATCA signing key for the whole computer, made by the installer (Windows lets no one else add it) and used when the
/// till is onboarded. Made on every computer, wherever the shop is: a key that is never used is harmless.
/// </summary>
public sealed class ZatcaKeyPreparation(IZatcaKeyStore keys) : IComputerPreparation
{
    public string Name => "the till's Saudi signing key";

    public void Prepare()
    {
        if (!keys.Exists()) keys.Create().Dispose();
    }
}
