using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AkashicRecords.Domain;
using AkashicRecords.Infrastructure.Configuration;
using AkashicRecords.Infrastructure.Storage;

namespace AkashicRecords.App.Views;

/// <summary>Where a BitmapImage of a stored picture reads from (between BeginInit and EndInit).</summary>
internal static class MediaImage
{
    /// <summary>A decode this narrow (a grid tile) takes the small preview the hub keeps, when there is one.</summary>
    private const int PreviewWidth = 400;

    /// <summary>
    /// Default mode: the file itself, as always. In a profile slot: its decrypted bytes, in memory only; a file kept on
    /// the hub only (SlotObjects) is fetched into memory, its small preview when the caller asked for a small decode, and
    /// a plain grey square stands in for it when the hub cannot be reached. Either way the picture is turned upright
    /// from its EXIF orientation (the camera's rotation tag), as the editor does.
    /// </summary>
    public static void SetSource(BitmapImage bitmap, string fullPath)
    {
        // A video shows its poster frame wherever a picture would.
        if (VideoPosters.IsVideo(fullPath))
        {
            bitmap.StreamSource = new MemoryStream(VideoPosters.Jpeg(fullPath), writable: false);
            return;
        }
        if (!AppPaths.InSlot)
        {
            bitmap.UriSource = new Uri(fullPath);
            Turn(bitmap, ReadFileHeaderOrientation(fullPath));
            return;
        }
        byte[] bytes;
        if (!File.Exists(fullPath) && SlotObjects.NameOf(fullPath) is not null)
        {
            if (bitmap.DecodePixelWidth is > 0 and <= PreviewWidth && SlotObjects.ReadThumbnail(fullPath) is { } preview)
                bytes = preview;
            else
            {
                try { bytes = DataFiles.ReadAllBytes(fullPath); }
                catch (FileNotFoundException) { bytes = Placeholder.Value; }
            }
        }
        else bytes = DataFiles.ReadAllBytes(fullPath);
        bitmap.StreamSource = new MemoryStream(bytes, writable: false);
        Turn(bitmap, ExifOrientation.Read(bytes.AsSpan(0, Math.Min(bytes.Length, ExifOrientation.HeaderBytes))));
    }

    /// <summary>The EXIF orientation of a plain file on disk (1 when unreadable).</summary>
    public static int ReadFileHeaderOrientation(string fullPath)
    {
        try
        {
            using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096);
            var buffer = new byte[(int)Math.Min(stream.Length, ExifOrientation.HeaderBytes)];
            var read = 0;
            while (read < buffer.Length)
            {
                var n = stream.Read(buffer, read, buffer.Length - read);
                if (n <= 0) break;
                read += n;
            }
            return ExifOrientation.Read(buffer.AsSpan(0, read));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return 1;
        }
    }

    /// <summary>Turns a BitmapImage being set up (between BeginInit and EndInit) upright from the EXIF tag of a plain file.</summary>
    public static void TurnUpright(BitmapImage bitmap, string fullPath) => Turn(bitmap, ReadFileHeaderOrientation(fullPath));

    // BitmapImage turns the decoded picture itself (WPF ignores the EXIF tag); DecodePixelWidth is the turned width.
    private static void Turn(BitmapImage bitmap, int orientation)
    {
        var turns = ExifOrientation.QuarterTurns(orientation);
        if (turns == 0) return;
        bitmap.Rotation = turns switch { 1 => Rotation.Rotate90, 2 => Rotation.Rotate180, _ => Rotation.Rotate270 };
    }

    // A small flat grey PNG, made once.
    private static readonly Lazy<byte[]> Placeholder = new(() =>
    {
        const int size = 64;
        var pixels = new byte[size * size * 4];
        for (var i = 0; i < pixels.Length; i += 4) { pixels[i] = 0x45; pixels[i + 1] = 0x2A; pixels[i + 2] = 0x2A; pixels[i + 3] = 0xFF; }
        var source = BitmapSource.Create(size, size, 96, 96, PixelFormats.Bgra32, null, pixels, size * 4);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var output = new MemoryStream();
        encoder.Save(output);
        return output.ToArray();
    });
}
