using System.Windows;
using System.Windows.Documents;

namespace AkashicRecords.App.Views;

/// <summary>
/// Small text (9–11.5 px) on the screens shared by both looks: <c>new TextBlock { …, FontSize = 11 }.SmallText()</c>
/// keeps that size in Classique and takes 12 px in Nouveau, through the Ui.Fs* keys (App.xaml for Classique,
/// Themes\Redesign\Base.xaml for Nouveau, which the section's styler merges into its root).
/// </summary>
public static class SmallTextExtensions
{
    public static T SmallText<T>(this T element) where T : FrameworkElement
    {
        var size = (double)element.GetValue(TextElement.FontSizeProperty);
        var key = size switch
        {
            <= 9 => "Ui.Fs9",
            <= 9.5 => "Ui.Fs9_5",
            <= 10 => "Ui.Fs10",
            <= 10.5 => "Ui.Fs10_5",
            <= 11 => "Ui.Fs11",
            _ => "Ui.Fs11_5",
        };
        element.SetResourceReference(TextElement.FontSizeProperty, key);
        return element;
    }

    /// <summary>
    /// For the tool windows, which have no Nouveau look of their own (no section styler): in Nouveau, their small text
    /// takes 12 px too; in Classique nothing changes. Call once from the window's constructor.
    /// </summary>
    public static void UseStyleSizes(this FrameworkElement root)
    {
        if (!Themes.RedesignTheme.IsNew(new AkashicRecords.Infrastructure.Configuration.ConfigService().Load())) return;
        var sizes = new ResourceDictionary();
        foreach (var key in new[] { "Ui.Fs9", "Ui.Fs9_5", "Ui.Fs10", "Ui.Fs10_5", "Ui.Fs11", "Ui.Fs11_5" }) sizes[key] = 12.0;
        root.Resources.MergedDictionaries.Add(sizes);
        // The window's own faint grey (key "Faint", #6B6B85: 3.1–3.7:1 on these dark backgrounds) becomes readable.
        // Its own key, not a merged one: a window's own resources win over merged dictionaries. Text that should follow
        // takes it with DynamicResource; text built in code uses FaintText.
        if (root.Resources.Contains("Faint")) root.Resources["Faint"] = NouveauFaint;
    }

    /// <summary>#8A8AA8: 5.1:1 on #1A1A2E, 4.8:1 on #20203A (the tool windows' backgrounds).</summary>
    private static readonly System.Windows.Media.Brush NouveauFaint = Frozen(0x8A, 0x8A, 0xA8);

    private static System.Windows.Media.Brush Frozen(byte r, byte g, byte b)
    {
        var brush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    /// <summary>
    /// Faint grey for small TEXT built in code on a dark tool window: the readable one in Nouveau, <paramref name="classic"/>
    /// unchanged in Classique. Not for bars and swatches: those keep their colour.
    /// </summary>
    public static System.Windows.Media.Brush FaintText(System.Windows.Media.Brush classic) =>
        Themes.RedesignTheme.IsNew(new AkashicRecords.Infrastructure.Configuration.ConfigService().Load()) ? NouveauFaint : classic;
}
