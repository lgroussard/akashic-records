using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace AkashicRecords.App.Themes;

/// <summary>
/// « Personnalisation », part 2 (docs/look-tweaks/SPEC.md §7.2): the icons a section or a button can take. A value is
/// « app:&lt;name&gt; » (one of <see cref="All"/>, the same path data as the phone's LookIcons.kt), « emoji:&lt;text&gt; » or
/// « img:&lt;base64 PNG&gt; » (the user's own picture, 96×96).
/// </summary>
public static class LookIcons
{
    /// <summary>The shared icons: 24×24, drawn as strokes (keep in step with LookIcons.kt).</summary>
    public static readonly (string Name, string Label, string Path)[] All =
    {
        ("livre", "Livre", "M4 19V6a2 2 0 0 1 2-2h12v15H6a2 2 0 0 0-2 2M8 8h6"),
        ("cuisine", "Cuisine", "M12 3v18M5 8c0 4 3 6 7 6c4 0 7-2 7-6M8 21h8"),
        ("horloge", "Horloge", "M20 12a8 8 0 1 1-16 0a8 8 0 1 1 16 0M12 7v5l3 2"),
        ("courbe", "Courbe", "M3 20l6-6l4 4l8-9M15 9h6v6"),
        ("calendrier", "Calendrier", "M6 5h12a2 2 0 0 1 2 2v11a2 2 0 0 1-2 2H6a2 2 0 0 1-2-2V7a2 2 0 0 1 2-2zM4 10h16M9 3v4M15 3v4"),
        ("musique", "Musique", "M9 18V6l11-2v12M9 18a3 3 0 1 1-6 0a3 3 0 1 1 6 0M20 16a3 3 0 1 1-6 0a3 3 0 1 1 6 0"),
        ("photo", "Photo", "M5 6h14a2 2 0 0 1 2 2v9a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V8a2 2 0 0 1 2-2zM15.5 12.5a3.5 3.5 0 1 1-7 0a3.5 3.5 0 1 1 7 0M8 6l1.5-2h5L16 6"),
        ("coeur", "Cœur", "M12 21C12 21 5 16.5 5 11a4 4 0 0 1 7-2.5a4 4 0 0 1 7 2.5c0 5.5-7 10-7 10z"),
        ("grille", "Grille", "M4 4h16v16H4zM4 9h16M9 9v11"),
        ("etoile", "Étoile", "M12 3l2.6 5.6l6 0.7l-4.5 4l1.3 6L12 16.4l-5.4 2.9l1.3-6l-4.5-4l6-0.7z"),
        ("feuille", "Feuille", "M5 20c8 0 14-6 14-16C9 4 5 10 5 20zM5 20l8-8"),
        ("document", "Document", "M6 3h9l4 4v14H6zM14 3v5h5M9 13h7M9 17h5"),
        ("sourire", "Sourire", "M21 12a9 9 0 1 1-18 0a9 9 0 1 1 18 0M8 14c1 1.3 2.3 2 4 2c1.7 0 3-0.7 4-2M9 9h0.01M15 9h0.01"),
        ("maison", "Maison", "M3 11l9-7l9 7v9H3zM9 20v-6h6v6"),
        ("eclat", "Éclat", "M12 2v4M12 18v4M2 12h4M18 12h4M5 5l3 3M16 16l3 3M5 19l3-3M16 8l3-3"),
        ("tasse", "Tasse", "M4 8h12v6a5 5 0 0 1-5 5H9a5 5 0 0 1-5-5zM16 10h2a2 2 0 0 1 0 4h-2M8 3v2M12 3v2"),
    };

    public const int ImageSize = 96;
    public const int MaxImageChars = 48 * 1024;

    /// <summary>True when <paramref name="value"/> is an icon value this version can draw.</summary>
    public static bool Valid(string? value) => value switch
    {
        null => false,
        _ when value.StartsWith("app:", StringComparison.Ordinal) => All.Any(i => i.Name == value[4..]),
        _ when value.StartsWith("emoji:", StringComparison.Ordinal) => value.Length > 6 && value.Length <= 6 + 16,
        _ when value.StartsWith("img:", StringComparison.Ordinal) => value.Length > 4 && value.Length <= 4 + MaxImageChars,
        _ => false,
    };

    /// <summary>The icon drawn <paramref name="size"/> px square, app icons in <paramref name="ink"/> (null = the text
    /// colour of the button or control around it); null when the value is not one this version knows.</summary>
    public static FrameworkElement? Build(string? value, Brush? ink, double size)
    {
        if (!Valid(value)) return null;
        if (value!.StartsWith("app:", StringComparison.Ordinal))
        {
            var data = All.First(i => i.Name == value[4..]).Path;
            return new Viewbox
            {
                Width = size, Height = size, Stretch = Stretch.Uniform,
                Child = new Canvas
                {
                    Width = 24, Height = 24,
                    Children =
                    {
                        Stroked(new System.Windows.Shapes.Path
                        {
                            Data = Geometry.Parse(data), StrokeThickness = 1.8, Fill = Brushes.Transparent,
                            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
                        }, ink),
                    },
                },
            };
        }
        if (value.StartsWith("emoji:", StringComparison.Ordinal))
            return new TextBlock
            {
                Text = value[6..], FontSize = size * 0.85, LineHeight = size, VerticalAlignment = VerticalAlignment.Center,
                FontFamily = new FontFamily("Segoe UI Emoji"), TextAlignment = TextAlignment.Center,
            };
        if (Decode(value[4..]) is not { } image) return null;
        return new Border
        {
            Width = size, Height = size, CornerRadius = new CornerRadius(size * 0.22), ClipToBounds = true,
            Background = new ImageBrush(image) { Stretch = Stretch.UniformToFill },
        };
    }

    private static System.Windows.Shapes.Path Stroked(System.Windows.Shapes.Path path, Brush? ink)
    {
        if (ink is not null) path.Stroke = ink;
        else path.SetBinding(Shape.StrokeProperty, new System.Windows.Data.Binding("Foreground")
        {
            RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(Control), 1),
            FallbackValue = Brushes.Black,
        });
        return path;
    }

    private static BitmapSource? Decode(string base64)
    {
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.StreamSource = new MemoryStream(Convert.FromBase64String(base64));
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (ex is FormatException or NotSupportedException or IOException or InvalidOperationException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>« Ma propre image… »: the picture cropped to its centre square, 96×96 PNG, as an « img: » value; null
    /// when it can't be read (or is still too large once small).</summary>
    public static string? FromFile(string path)
    {
        try
        {
            var source = new BitmapImage();
            source.BeginInit();
            source.UriSource = new Uri(path);
            source.CacheOption = BitmapCacheOption.OnLoad;
            source.EndInit();
            var side = Math.Min(source.PixelWidth, source.PixelHeight);
            if (side <= 0) return null;
            BitmapSource square = new CroppedBitmap(source, new Int32Rect((source.PixelWidth - side) / 2, (source.PixelHeight - side) / 2, side, side));
            foreach (var target in new[] { ImageSize, 72, 56 })
            {
                var scaled = new TransformedBitmap(square, new ScaleTransform((double)target / side, (double)target / side));
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(scaled));
                using var stream = new MemoryStream();
                encoder.Save(stream);
                var text = Convert.ToBase64String(stream.ToArray());
                if (text.Length <= MaxImageChars) return "img:" + text;
            }
            return null;
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or UriFormatException or InvalidOperationException or ArgumentException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
