using System.Windows;
using System.Windows.Media;
using AkashicRecords.Infrastructure.Configuration;

namespace AkashicRecords.App.Themes;

/// <summary>
/// « Style des widgets » on the desktop widgets and toasts (Film du jour, Plats de la semaine, Rappels bureau, the music
/// save pill, the calendar card). Each window declares its classic colours, fonts and sizes as <c>W.*</c> keys in its own
/// Window.Resources (Classique = exactly those) and puts this styler on its card (the outer Border, which resolves its own
/// resources before the window's). In Nouveau the card gets its section's dictionary (<see cref="RedesignTheme.Create"/>,
/// light or dark after « Thème ») with the <c>W.*</c> keys pointed at the section's tokens, text at 12 px or more.
/// Independent of « Style de l'app », as on the phone.
/// </summary>
public sealed class WidgetStyler
{
    /// <summary>How opaque a Nouveau widget's card is: the desktop shows through a little, as in the classic card (#EE).</summary>
    public const double CardOpacity = 0.94;

    private readonly FrameworkElement _root;
    private readonly RedesignTheme.Section _section;
    private readonly AppConfig _config;
    private readonly (string Key, string Token)[] _aliases;
    private readonly IReadOnlyDictionary<string, object> _values;
    private readonly Dictionary<bool, ResourceDictionary> _built = new();
    private bool? _appliedDark; // null: Classique
    private bool _applied;
    private int _builtLook = -1; // LookTweaks.Version the cards in _built were made with

    /// <param name="values">Literal values in Nouveau (sizes, radius) for the window's <c>W.*</c> keys.</param>
    /// <param name="aliases">The window's <c>W.*</c> keys pointed at the section's tokens in Nouveau. The key « W.Bg » is
    /// made <see cref="CardOpacity"/> opaque.</param>
    public WidgetStyler(FrameworkElement root, RedesignTheme.Section section, AppConfig config,
        IReadOnlyDictionary<string, object> values, params (string Key, string Token)[] aliases)
    {
        _root = root;
        _section = section;
        _config = config;
        _values = values;
        _aliases = aliases;
    }

    /// <summary>The common Nouveau values of every widget: Inter / the section's display face, 12 px minimum, round card.</summary>
    public static Dictionary<string, object> NouveauValues(double title) => new()
    {
        ["W.Size.Header"] = 12.0, ["W.Size.Body"] = 12.0, ["W.Size.Small"] = 12.0, ["W.Size.Title"] = title,
        ["W.Radius"] = new CornerRadius(16),
    };

    /// <summary>The common aliases: the window's W.* keys onto the shared tokens every section defines.</summary>
    public static (string, string)[] CommonAliases =>
    [
        ("W.Bg", "Rd.Page"), ("W.Line", "Rd.Line"), ("W.Header", "Rd.AccentText"), ("W.Ink", "Rd.Ink"),
        ("W.Soft", "Rd.InkSoft"), ("W.Muted", "Rd.InkMuted"), ("W.Accent", "Rd.AccentText"),
        ("W.Tile", "Rd.Tint"), ("W.TileHover", "Rd.TintStrong"),
        ("W.ButtonBg", "Rd.Tint"), ("W.ButtonInk", "Rd.Ink"), ("W.ButtonHoverBg", "Rd.Accent"), ("W.ButtonHoverInk", "Rd.OnAccent"),
        ("W.Font", "Rd.Font.Sans"), ("W.Font.Title", "Rd.Font.Display"),
    ];

    /// <summary>True when this computer's widgets use the Nouveau look (a capture's --style forces it, see App).</summary>
    public static bool IsNewFor(AppConfig config) => (App.StyleOverride ?? config.WidgetStyle) != AppConfig.ClassicAppStyle;

    public bool IsNew => IsNewFor(_config);

    /// <summary>Brings the card in line with « Style des widgets » and « Thème »; true when something changed.</summary>
    public bool Apply()
    {
        bool? want = IsNew ? RedesignTheme.IsDark(_config) : null;
        // A change of « Personnalisation » (edit mode, or a sync) makes every card built before it stale: built again.
        var stale = _builtLook != LookTweaks.Version;
        if (stale)
        {
            _built.Clear();
            _builtLook = LookTweaks.Version;
        }
        if (_applied && want == _appliedDark && !(stale && want is not null)) return false;
        _root.Resources.MergedDictionaries.Clear();
        if (want is { } dark)
        {
            if (!_built.TryGetValue(dark, out var dictionary)) _built[dark] = dictionary = Build(dark);
            _root.Resources.MergedDictionaries.Add(dictionary);
        }
        _appliedDark = want;
        _applied = true;
        return true;
    }

    private ResourceDictionary Build(bool dark)
    {
        var dictionary = RedesignTheme.Create(_section, dark);
        foreach (var (key, token) in _aliases)
        {
            var value = dictionary[token];
            if (key == "W.Bg" && value is Brush brush)
            {
                // The token as it is (Create made the page brushes 0.88 opaque for the pages), at the widget's opacity.
                var card = brush.CloneCurrentValue();
                card.Opacity = CardOpacity;
                card.Freeze();
                value = card;
            }
            dictionary[key] = value;
        }
        foreach (var (key, value) in _values) dictionary[key] = value;
        return dictionary;
    }
}
