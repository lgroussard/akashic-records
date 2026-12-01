using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AkashicRecords.Infrastructure.Persistence;

namespace AkashicRecords.App.Views;

// A recipe's cover (its stored relative path) as a small filled brush for the redesigned list's thumbnails; null
// when there is none or it cannot be read, so the token gradient behind it shows. Decoded small and kept: the
// list is rebuilt on every field edit, and a changed cover gets a new file name.
public sealed class RecipeCoverBrushConverter : IValueConverter
{
    private static readonly Dictionary<string, Brush?> Cache = new();

    public object? Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not string path || path.Length == 0) return null;
        if (Cache.TryGetValue(path, out var cached)) return cached;

        Brush? brush = null;
        try
        {
            var full = MediaStorage.ResolveFullPath(path);
            if (AkashicRecords.Infrastructure.Storage.DataFiles.Exists(full))
            {
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.DecodePixelWidth = 120;
                MediaImage.SetSource(bitmap, full);
                bitmap.EndInit();
                bitmap.Freeze();
                brush = new ImageBrush(bitmap) { Stretch = Stretch.UniformToFill };
                brush.Freeze();
            }
        }
        catch (Exception ex) when (ex is System.IO.IOException or NotSupportedException or ArgumentException or InvalidOperationException
                                   or System.Runtime.InteropServices.COMException)
        {
            brush = null;
        }
        Cache[path] = brush;
        return brush;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
