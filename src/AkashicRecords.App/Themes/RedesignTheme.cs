using System.Windows;

namespace AkashicRecords.App.Themes;

/// <summary>
/// « Style de l'app »: the redesigned look of a section, as ONE resource dictionary merged into the section's root
/// (Themes\Redesign\&lt;Section&gt;.xaml = shared base values + shared styles + the section's own tokens). Removing it
/// gives back the classic screen untouched, since the classic views resolve the same keys from the app's resources.
/// </summary>
public static class RedesignTheme
{
    public enum Section { Recettes, Journal }

    public const string Classic = Infrastructure.Configuration.AppConfig.ClassicAppStyle;

    /// <summary>True when this computer uses the redesigned screens (a capture can force it, see App --style).</summary>
    public static bool IsNew(Infrastructure.Configuration.AppConfig config) => (App.StyleOverride ?? config.AppStyle) != Classic;

    // The app's classic brush keys, pointed at the section's tokens so the classic controls kept in a redesigned
    // screen (the recipe form behind « Modifier », the journal's buttons) take its colours.
    private static readonly (string Classic, string Token)[] BrushAliases =
    {
        ("TextBrush", "Rd.Ink"), ("TextMutedBrush", "Rd.InkMuted"), ("TextFaintBrush", "Rd.InkFaint"),
        ("Surface1Brush", "Rd.Surface"), ("Surface2Brush", "Rd.Field"), ("Surface3Brush", "Rd.Tint"),
        ("AppBorderBrush", "Rd.FieldLine"), ("BorderStrongBrush", "Rd.Line"),
        ("AccentBrush", "Rd.Accent"), ("AccentSoftBrush", "Rd.Tint"),
    };

    public static ResourceDictionary Create(Section section)
    {
        var tokens = new ResourceDictionary
        {
            Source = new Uri($"/AkashicRecords.App;component/Themes/Redesign/{section}.xaml", UriKind.Relative),
        };
        var dictionary = new ResourceDictionary();
        dictionary.MergedDictionaries.Add(tokens);
        foreach (var (classic, token) in BrushAliases) dictionary[classic] = tokens[token];
        return dictionary;
    }
}
