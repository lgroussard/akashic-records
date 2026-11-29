namespace AkashicRecords.Infrastructure.Persistence;

/// <summary>
/// Pictures and videos share the same rows (Photo, JournalPhoto) and folders: what a stored file is comes from its
/// extension, kept from the file it was imported from. The phone uses the same list (media/Videos.kt).
/// </summary>
public static class MediaKinds
{
    public static readonly IReadOnlyList<string> VideoExtensions = [".mp4", ".mov", ".m4v", ".webm", ".mkv", ".3gp"];

    private static readonly HashSet<string> Videos = new(VideoExtensions, StringComparer.OrdinalIgnoreCase);

    /// <summary>True when the path (relative or full, its name as stored) is a video.</summary>
    public static bool IsVideo(string? path) => !string.IsNullOrEmpty(path) && Videos.Contains(Path.GetExtension(path));

    /// <summary>The MIME type of a video by its extension.</summary>
    public static string VideoContentType(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".mov" => "video/quicktime",
        ".webm" => "video/webm",
        ".mkv" => "video/x-matroska",
        ".3gp" => "video/3gpp",
        ".m4v" => "video/x-m4v",
        _ => "video/mp4",
    };

    /// <summary>File dialog filter for the places that take pictures and videos.</summary>
    public const string PicturesAndVideosFilter =
        "Images et vidéos|*.jpg;*.jpeg;*.png;*.gif;*.bmp;*.webp;*.mp4;*.mov;*.m4v;*.webm;*.mkv;*.3gp"
        + "|Images|*.jpg;*.jpeg;*.png;*.gif;*.bmp;*.webp|Vidéos|*.mp4;*.mov;*.m4v;*.webm;*.mkv;*.3gp";
}
