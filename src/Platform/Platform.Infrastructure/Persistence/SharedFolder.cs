using System.Security.AccessControl;
using System.Security.Principal;

namespace Platform.Infrastructure.Persistence;

/// <summary>
/// PKG-03a: the folder of a shop shared by every Windows user of the computer (under ProgramData). By default Windows lets other users read
/// what one user creates there, but not change it; this folder lets every user of the computer change everything in it.
/// The installer makes it; whoever starts Matjar first makes it when there was no installer. An existing folder is never changed.
/// (This file is also compiled into the launcher, which shares no assembly with the solution.)
/// </summary>
internal static class SharedFolder
{
    public static void Ensure(string path)
    {
        if (Directory.Exists(path)) return;

        var folder = Directory.CreateDirectory(path);
        if (!OperatingSystem.IsWindows()) return;

        var security = folder.GetAccessControl();
        security.AddAccessRule(new FileSystemAccessRule(
            new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null),
            FileSystemRights.Modify,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None,
            AccessControlType.Allow));
        folder.SetAccessControl(security);
    }
}
