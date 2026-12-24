namespace Platform.Application.Abstractions.Installation;

/// <summary>
/// PKG-03b: something a part of the application needs from Windows that only an administrator may do. The installer runs all of them once,
/// as administrator (Client.Desktop.exe --prepare-computer), at every installation and upgrade; doing it again must change nothing.
/// </summary>
public interface IComputerPreparation
{
    /// <summary>For the installer's log.</summary>
    string Name { get; }

    /// <summary>Throws when Windows does not allow it. The installation still succeeds: the part concerned says so when it is needed.</summary>
    void Prepare();
}
