using System.IO;
using System.Windows.Media.Imaging;
using AkashicRecords.Infrastructure.Configuration;
using AkashicRecords.Infrastructure.Storage;

namespace AkashicRecords.App.Views;

/// <summary>Where a BitmapImage of a stored picture reads from (between BeginInit and EndInit).</summary>
internal static class MediaImage
{
    /// <summary>Default mode: the file itself, as always. In a profile slot: its decrypted bytes, in memory only.</summary>
    public static void SetSource(BitmapImage bitmap, string fullPath)
    {
        if (AppPaths.InSlot) bitmap.StreamSource = new MemoryStream(DataFiles.ReadAllBytes(fullPath), writable: false);
        else bitmap.UriSource = new Uri(fullPath);
    }
}
