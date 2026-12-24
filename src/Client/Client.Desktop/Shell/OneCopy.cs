using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using Client.Host.Hosting;

namespace Client.Desktop.Shell;

/// <summary>PKG-03a: the shop is already open on this computer; the start stops before anything touches its data.</summary>
public sealed class AlreadyOpenException(OpenCopy? other) : Exception("The shop is already open on this computer.")
{
    public OpenCopy? Other { get; } = other;
}

/// <summary>Takes the shop for this copy as the very first step of the start, and gives it back when the host is disposed.</summary>
public sealed class OneCopyStep(string dataFolder) : IStartupPreparation, IDisposable
{
    private OneCopy? _open;

    /// <summary>Before a restored backup is put in place (0) and an update changes the data (100).</summary>
    public int Order => -100;

    public Task PrepareAsync(CancellationToken cancellationToken = default)
    {
        _open = OneCopy.TryOpen(dataFolder, out var other) ?? throw new AlreadyOpenException(other);
        return Task.CompletedTask;
    }

    public void Dispose() => _open?.Dispose();
}

/// <summary>Who has the shop open: read from the lock file, for the message only.</summary>
public sealed record OpenCopy(int ProcessId, int SessionId, string WindowsUser);

/// <summary>
/// PKG-03a: a shop is open only once on its computer, whichever Windows user opened it (they share the data, the drawer and the printer).
/// The proof is a file next to the data that the open copy keeps locked: Windows frees it however that copy ends, a crash or a power cut
/// included. Another shop's folder (a demo) has its own file, so it can be open beside this one.
/// </summary>
public sealed class OneCopy : IDisposable
{
    public const string FileName = "matjar.open";
    private const int SharingViolation = unchecked((int)0x80070020);
    private readonly FileStream _file;

    private OneCopy(FileStream file) => _file = file;

    /// <summary>The lock, or null when the shop is already open (<paramref name="other"/> says by whom, when that can be read).</summary>
    public static OneCopy? TryOpen(string dataFolder, out OpenCopy? other)
    {
        other = null;
        var path = Path.Combine(dataFolder, FileName);
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var file = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);
                using var me = Process.GetCurrentProcess();
                file.SetLength(0);
                file.Write(System.Text.Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"{me.Id}\n{me.SessionId}\n{Environment.UserName}")));
                file.Flush();
                return new OneCopy(file);
            }
            catch (IOException ex) when (ex.HResult == SharingViolation)
            {
                if (attempt < 4)   // a virus scanner may hold a file for a moment
                {
                    Thread.Sleep(250);
                    continue;
                }

                other = Read(path);
                return null;
            }
        }
    }

    /// <summary>Brings the open copy's window to the front; false when it belongs to another Windows user or has no window (yet).</summary>
    public static bool ShowOpenCopy(OpenCopy? other)
    {
        if (other is null) return false;
        try
        {
            using var me = Process.GetCurrentProcess();
            using var process = Process.GetProcessById(other.ProcessId);
            if (process.SessionId != me.SessionId || process.ProcessName != me.ProcessName || process.MainWindowHandle == IntPtr.Zero) return false;
            if (IsIconic(process.MainWindowHandle)) ShowWindow(process.MainWindowHandle, 9 /* SW_RESTORE */);
            return SetForegroundWindow(process.MainWindowHandle);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    /// <summary>What to tell the person who tried to open it a second time.</summary>
    public static string Message(OpenCopy? other, string thisWindowsUser)
        => other is { WindowsUser.Length: > 0 } && !string.Equals(other.WindowsUser, thisWindowsUser, StringComparison.OrdinalIgnoreCase)
            ? string.Format(CultureInfo.CurrentCulture, Resources.ShellText.AlreadyOpenByUser, other.WindowsUser)
            : Resources.ShellText.AlreadyOpen;

    public void Dispose() => _file.Dispose();

    private static OpenCopy? Read(string path)
    {
        try
        {
            using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
            var lines = reader.ReadToEnd().Split('\n');
            return lines.Length == 3 && int.TryParse(lines[0], out var process) && int.TryParse(lines[1], out var session) ? new OpenCopy(process, session, lines[2]) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr window, int command);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
}
