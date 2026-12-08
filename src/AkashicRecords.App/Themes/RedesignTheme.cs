using System.Windows;
using Microsoft.Win32;
using AkashicRecords.Infrastructure.Configuration;

namespace AkashicRecords.App.Themes;

/// <summary>
/// « Style de l'app » and « Thème »: the redesigned look of a section, as ONE resource dictionary merged into the
/// section's root. It is built from three files in Themes\Redesign (see README.md there):
///   &lt;Section&gt;.xaml        the section's layout styles (merges the shared Base.xaml + Styles.xaml),
///   &lt;Section&gt;.Light.xaml  its colour tokens in light,
///   &lt;Section&gt;.Dark.xaml   the same keys in dark.
/// Removing the dictionary gives back the classic screen untouched, since the classic views resolve the same keys
/// from the app's resources.
/// </summary>
public static class RedesignTheme
{
    /// <summary>The redesigned sections. Each name is the stem of its three files: adding a section = its files + one
    /// member here.</summary>
    public enum Section
    {
        Recettes, Journal, Calendrier, Collections, Photos, Documents, Budget, Musique,
        Organisation, Notes, Poesie, ArchiveArt, References,
    }

    public const string Classic = AppConfig.ClassicAppStyle;

    /// <summary>True when this computer uses the redesigned screens (a capture can force it, see App --style).</summary>
    public static bool IsNew(AppConfig config) => (App.StyleOverride ?? config.AppStyle) != Classic;

    /// <summary>True when the redesigned screens use their dark token sets: « Sombre », or « Comme le système » while
    /// Windows asks apps to be dark (a capture can force it, see App --theme).</summary>
    public static bool IsDark(AppConfig config) => (App.ThemeOverride ?? config.AppTheme) switch
    {
        AppConfig.DarkAppTheme => true,
        AppConfig.LightAppTheme => false,
        _ => SystemUsesDark(),
    };

    /// <summary>Windows' « mode d'application » (Paramètres › Personnalisation › Couleurs): false when unknown.</summary>
    public static bool SystemUsesDark()
    {
        try
        {
            return Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "AppsUseLightTheme", 1) is int value && value == 0;
        }
        catch
        {
            return false;
        }
    }

    private static bool _watching;
    private static bool _lastSystemDark;

    /// <summary>Raised on the UI thread when Windows switches its apps between light and dark.</summary>
    public static event Action? SystemThemeChanged;

    /// <summary>Starts following Windows' light/dark setting (once, for the life of the app).</summary>
    public static void WatchSystemTheme()
    {
        if (_watching) return;
        _watching = true;
        _lastSystemDark = SystemUsesDark();
        SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            if (e.Category != UserPreferenceCategory.General) return;
            var dark = SystemUsesDark();
            if (dark == _lastSystemDark) return;
            _lastSystemDark = dark;
            Application.Current?.Dispatcher.BeginInvoke(() => SystemThemeChanged?.Invoke());
        };
    }

    // The app's classic brush keys, pointed at the section's tokens so the classic controls kept in a redesigned
    // screen (the recipe form behind « Modifier », the journal's buttons) take its colours.
    private static readonly (string Classic, string Token)[] BrushAliases =
    {
        ("TextBrush", "Rd.Ink"), ("TextMutedBrush", "Rd.InkMuted"), ("TextFaintBrush", "Rd.InkFaint"),
        ("Surface1Brush", "Rd.Surface"), ("Surface2Brush", "Rd.Field"), ("Surface3Brush", "Rd.Tint"),
        ("AppBorderBrush", "Rd.FieldLine"), ("BorderStrongBrush", "Rd.Line"),
        ("AccentBrush", "Rd.Accent"), ("AccentSoftBrush", "Rd.Tint"),
    };

    // Brushes that fill whole areas of a screen (the page, its second tone, full-width bands) and the surfaces on it.
    private static readonly string[] PageKeys = { "Rd.Page", "Rd.PageAlt", "Rd.Cal.TodayBg", "Rd.Coll.HeroBg", "Rd.Music.Bg", "Rd.Music.PillBg" };
    private static readonly string[] SurfaceKeys = { "Rd.Surface", "Rd.Field", "Rd.RuledPaper" };

    private static void Translucent(ResourceDictionary tokens, string[] keys, double opacity)
    {
        if (opacity >= 1) return;
        foreach (var key in keys)
        {
            if (!tokens.Contains(key) || tokens[key] is not System.Windows.Media.Brush brush) continue;
            var clone = brush.CloneCurrentValue();
            clone.Opacity = brush.Opacity * opacity;
            clone.Freeze();
            tokens[key] = clone;
        }
    }

    /// <summary>True when the open screen paints its own (translucent) page, so the window's dark backdrop behind the
    /// section must step aside (MainWindow). Raised by the views when that changes.</summary>
    public static event Action? PageOwnershipChanged;

    public static void RaisePageOwnershipChanged() => PageOwnershipChanged?.Invoke();

    private static ResourceDictionary Load(string file) =>
        new() { Source = new Uri($"/AkashicRecords.App;component/Themes/Redesign/{file}.xaml", UriKind.Relative) };

    /// <summary>The section's own colour tokens, without the user's changes (edit mode compares with them).</summary>
    public static ResourceDictionary OriginTokens(Section section, bool dark) => Load($"{section}.{(dark ? "Dark" : "Light")}");

    /// <summary>The section's own title font (its Rd.Font.Display source), without the user's changes.</summary>
    public static string OriginDisplayFont(Section section) =>
        Load(section.ToString())["Rd.Font.Display"] is System.Windows.Media.FontFamily f ? f.Source : "";

    /// <summary>The section's whole dictionary for the given theme: layout styles + the light or dark tokens.</summary>
    public static ResourceDictionary Create(Section section, bool dark)
    {
        var tokens = Load($"{section}.{(dark ? "Dark" : "Light")}");
        var layout = Load(section.ToString());
        var dictionary = new ResourceDictionary();
        // « Personnalisation »: the user's colours, title font and shapes over the section's own (LookTweaks).
        LookTweaks.Apply(section.ToString(), dark, tokens, dictionary);
        // The desktop shows through the page a little (Base.xaml: Rd.PageOpacity), cards and fields barely (Rd.SurfaceOpacity).
        // « Personnalisation » may set the page's opacity; cards and fields then stay 0.08 more opaque than the page.
        var chosen = LookTweaks.PageOpacity(section.ToString(), dark);
        Translucent(tokens, PageKeys, chosen ?? layout["Rd.PageOpacity"] as double? ?? 1);
        Translucent(tokens, SurfaceKeys, chosen is { } p ? Math.Min(1, p + 0.08) : layout["Rd.SurfaceOpacity"] as double? ?? 1);
        dictionary.MergedDictionaries.Add(layout);
        // Last, so a token set may also override a shared base value (Base.xaml) for its section.
        dictionary.MergedDictionaries.Add(tokens);
        foreach (var (classic, token) in BrushAliases) dictionary[classic] = tokens[token];
        return dictionary;
    }
}
