using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace AkashicRecords.App.Views;

/// <summary>
/// The small coloured label of a list row's kind (« Film », « Série », « Manga »…), mockup collections-listes #1–#4.
/// Its own background and ink (contrast well over 4.5:1 whatever the page behind it), the same in both looks. The phone
/// has the same set (collections/Wishes.kt kindColors).
/// </summary>
internal static class KindPills
{
    // (background, ink) per key: « Watch » + WatchlistCategory, or a WishLists kind code.
    private static (uint Bg, uint Ink) Colors(string key) => key switch
    {
        "WatchFilm" => (0xFF4A2A2E, 0xFFF4CDD1),
        "WatchFilmAnimation" or "JeuVideo" or "Jeu" => (0xFF2B3650, 0xFFCAD7F7),
        "WatchSeries" or "JeuSociete" => (0xFF24402F, 0xFFC2EACE),
        "WatchAnime" or "BD" => (0xFF4A3A22, 0xFFF2DAAA),
        "Manga" => (0xFF3F2C44, 0xFFE8CCF0),
        "Livre" or "Artbook" => (0xFF2B3A44, 0xFFC8DFEA),
        _ => (0xFF35363A, 0xFFE0E0E0),
    };

    private static SolidColorBrush Brush(uint argb)
    {
        var b = new SolidColorBrush(Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb));
        b.Freeze();
        return b;
    }

    public static Border Pill(string text, string key)
    {
        var (bg, ink) = Colors(key);
        return new Border
        {
            Background = Brush(bg),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(8, 2, 8, 3),
            Margin = new Thickness(10, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = text, FontSize = 11.5, Foreground = Brush(ink) },
        };
    }
}
