using System.IO;
using System.Threading.Tasks;
using AkashicRecords.Domain;

namespace AkashicRecords.App.Views;

/// <summary>
/// When a picture or video was taken, for the Archives' import: the date inside the file first (EXIF « prise de vue »
/// for photos, HEIC included; the recording date for videos), read through Windows' own file properties; else the date
/// in its file name (PhotoNameDate: screenshots, pictures saved from a messaging app); else none. The phone does the
/// same (archives/PhotoTakenDate.kt).
/// </summary>
internal static class PhotoTakenDate
{
    private static readonly string[] Properties = { "System.Photo.DateTaken", "System.Media.DateEncoded" };

    /// <param name="originalName">The name the file had, when it is stored under another (a Corbeille item).</param>
    public static async Task<DateTime?> ReadAsync(string sourceFilePath, string? originalName = null)
    {
        try
        {
            var file = await global::Windows.Storage.StorageFile.GetFileFromPathAsync(Path.GetFullPath(sourceFilePath));
            var found = await file.Properties.RetrievePropertiesAsync(Properties);
            foreach (var name in Properties)
            {
                if (found.TryGetValue(name, out var value) && value is DateTimeOffset when && when.Year >= 1990)
                    return when.LocalDateTime;
            }
        }
        catch (Exception) { } // unreadable properties: the name may still tell
        return PhotoNameDate.Parse(originalName ?? Path.GetFileName(sourceFilePath));
    }
}
