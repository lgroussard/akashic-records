using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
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
    /// a plain grey square stands in for it when the hub cannot be reached.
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
            return;
        }
        if (!File.Exists(fullPath) && SlotObjects.NameOf(fullPath) is not null)
        {
            if (bitmap.DecodePixelWidth is > 0 and <= PreviewWidth && SlotObjects.ReadThumbnail(fullPath) is { } preview)
            {
                bitmap.StreamSource = new MemoryStream(preview, writable: false);
                return;
            }
            try
            {
                bitmap.StreamSource = new MemoryStream(DataFiles.ReadAllBytes(fullPath), writable: false);
            }
            catch (FileNotFoundException)
            {
                bitmap.StreamSource = new MemoryStream(Placeholder.Value, writable: false);
            }
            return;
        }
        bitmap.StreamSource = new MemoryStream(DataFiles.ReadAllBytes(fullPath), writable: false);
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
