using System.Collections.Concurrent;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AkashicRecords.Infrastructure.Configuration;
using AkashicRecords.Infrastructure.Persistence;
using AkashicRecords.Infrastructure.Storage;

namespace AkashicRecords.App.Views;

/// <summary>
/// What a video shows where a picture would: its poster frame (VideoFrames), kept in memory for the run. Default mode:
/// also kept on disk (cache\posters, next to the app). In a profile slot: the small preview the hub keeps for it, or
/// made from its content, in memory only.
/// </summary>
internal static class VideoPosters
{
    private const int Side = 400;
    private static readonly ConcurrentDictionary<string, byte[]> Memory = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>True when a stored file (full path) is a video.</summary>
    public static bool IsVideo(string fullPath) => MediaKinds.IsVideo(MediaStorage.DisplayName(fullPath));

    /// <summary>The poster's JPEG bytes, or a plain dark picture when there is none (no tool, file absent).</summary>
    public static byte[] Jpeg(string fullPath)
    {
        if (Memory.TryGetValue(fullPath, out var known)) return known;
        var made = Make(fullPath);
        if (made is null) return Placeholder.Value; // not remembered: the file may arrive later
        if (Memory.Count > 500) Memory.Clear();
        Memory[fullPath] = made;
        return made;
    }

    /// <summary>Default mode: where a video's poster is kept on disk (null when the video is absent). The key lives in
    /// VideoFrames.PosterCacheFile so that intake (Infrastructure) can purge the same file before moving a video.</summary>
    public static string? CacheFile(string fullPath) => VideoFrames.PosterCacheFile(AppPaths.Base, fullPath);

    private static byte[]? Make(string fullPath)
    {
        try
        {
            if (AppPaths.InSlot)
            {
                if (!File.Exists(fullPath) && SlotObjects.ReadThumbnail(fullPath) is { } preview) return preview;
                return VideoFrames.PosterOfStored(fullPath, Side);
            }
            if (CacheFile(fullPath) is not { } cached) return null;
            if (File.Exists(cached)) return File.ReadAllBytes(cached);
            var jpeg = VideoFrames.PosterOfStored(fullPath, Side);
            if (jpeg is null) return null;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(cached)!);
                File.WriteAllBytes(cached, jpeg);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            return jpeg;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>The round "play" mark laid over a video's tile.</summary>
    public static FrameworkElement Badge(double diameter = 38) => new Border
    {
        Width = diameter,
        Height = diameter,
        CornerRadius = new CornerRadius(diameter / 2),
        Background = new SolidColorBrush(Color.FromArgb(0xA0, 0, 0, 0)),
        BorderBrush = new SolidColorBrush(Color.FromArgb(0xD0, 0xFF, 0xFF, 0xFF)),
        BorderThickness = new Thickness(1.5),
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        IsHitTestVisible = false,
        Child = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M 0,0 L 0,14 L 12,7 Z"),
            Fill = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(3, 0, 0, 0),
        },
    };

    // A flat dark 16:9 JPEG, made once.
    private static readonly Lazy<byte[]> Placeholder = new(() =>
    {
        const int w = 160, h = 90;
        var pixels = new byte[w * h * 4];
        for (var i = 0; i < pixels.Length; i += 4) { pixels[i] = 0x30; pixels[i + 1] = 0x22; pixels[i + 2] = 0x22; pixels[i + 3] = 0xFF; }
        var source = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, pixels, w * 4);
        var encoder = new JpegBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var output = new MemoryStream();
        encoder.Save(output);
        return output.ToArray();
    });
}
