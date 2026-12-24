using Client.Desktop.Resources;
using Client.Updater.Infrastructure;

namespace Client.Desktop.Shell;

/// <summary>PKG-02: what the shop is told when a new version could not prepare its data - first that nothing was lost, then what to do.</summary>
public static class DataUpdateMessage
{
    public static string For(DataUpdateFailure failure) => failure switch
    {
        DataUpdateFailure.WentBack => ShellText.DataUpdateWentBack,
        DataUpdateFailure.DataPutBack => ShellText.DataUpdatePutBack,
        DataUpdateFailure.DataIsNewer => ShellText.DataIsNewer,
        _ => ShellText.DataUpdateNotPutBack
    };
}
