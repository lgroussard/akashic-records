using AkashicRecords.Infrastructure.Configuration;

namespace AkashicRecords.App;

/// <summary>Windows file dialogs opened by the app: in a profile slot they add nothing to Windows' Recent Items.</summary>
internal static class ProfileDialogs
{
    /// <summary>Call on every file or folder dialog before ShowDialog.</summary>
    public static T Quiet<T>(T dialog) where T : Microsoft.Win32.CommonItemDialog
    {
        if (AppPaths.InSlot) dialog.AddToRecent = false;
        return dialog;
    }
}
