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
    }
}
