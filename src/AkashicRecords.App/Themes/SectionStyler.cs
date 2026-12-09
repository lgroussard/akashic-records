using System.Windows;
using System.Windows.Controls;
using AkashicRecords.Infrastructure.Configuration;

namespace AkashicRecords.App.Themes;

/// <summary>A screen that restyles itself when « Style de l'app » or « Thème » changes (Settings, or Windows switching
/// light/dark under « Comme le système »). MainWindow calls it on the open section.</summary>
public interface IStyledSection
{
    void ApplyAppStyle();

    /// <summary>True while the open screen paints its own translucent page (Nouveau): the window's dark section
    /// backdrop then steps aside so the desktop shows through, as in the classic look. Raise
    /// <see cref="RedesignTheme.RaisePageOwnershipChanged"/> when it changes.</summary>
    bool OwnsPage => false;
}

/// <summary>
/// Puts one redesigned section's dictionary (<see cref="RedesignTheme.Create"/>) on a screen's style root in the Nouveau
/// style, and takes it off in Classique. The root must be an element INSIDE the view (not the UserControl itself): the
/// view's own Resources hold the classic values of the keys, and a dictionary merged into those same Resources would lose
/// to them. Dictionaries are built once per theme and kept.
/// </summary>
public sealed class SectionStyler
{
    private readonly FrameworkElement _root;

    private readonly AppConfig _config;
    private readonly Dictionary<(RedesignTheme.Section, bool), ResourceDictionary> _built = new();
    private readonly (string Key, string Token)[] _aliases;
    private (RedesignTheme.Section Section, bool Dark, int Look)? _appliedTheme;
    private int _builtLook;

    /// <param name="aliases">The screen's own classic keys to point at the section's tokens in Nouveau (like the
    /// app-wide brush aliases of <see cref="RedesignTheme.Create"/>).</param>
    public SectionStyler(FrameworkElement root, RedesignTheme.Section? section, AppConfig config, params (string Key, string Token)[] aliases)
    {
        _root = root;
        Section = section;
        _config = config;
        _aliases = aliases;
    }

    /// <summary>The section whose dictionary goes on the root (a screen with tabs of different personalities switches it,
    /// then calls <see cref="Apply"/>); null on a tab that keeps the classic look.</summary>
    public RedesignTheme.Section? Section { get; set; }

    /// <summary>True in the Nouveau style.</summary>
    public bool IsNew => RedesignTheme.IsNew(_config);

    /// <summary>The dictionary on the root now (null in Classique).</summary>
    public ResourceDictionary? Applied { get; private set; }

    /// <summary>Brings the root in line with the settings; true when something changed.</summary>
    public bool Apply()
    {
        (RedesignTheme.Section, bool, int)? want = IsNew && Section is { } section ? (section, RedesignTheme.IsDark(_config), LookTweaks.Version) : null;
        if (want == _appliedTheme) return false;
        _root.Resources.MergedDictionaries.Clear();
        Applied = null;
        // A change of « Personnalisation » makes every dictionary built before it stale.
        if (_builtLook != LookTweaks.Version)
        {
            _built.Clear();
            _builtLook = LookTweaks.Version;
        }
        if (want is { } theme)
        {
            if (!_built.TryGetValue((theme.Item1, theme.Item2), out var dictionary))
            {
                _built[(theme.Item1, theme.Item2)] = dictionary = RedesignTheme.Create(theme.Item1, theme.Item2);
                foreach (var (key, token) in _aliases) dictionary[key] = dictionary[token];
            }
            _root.Resources.MergedDictionaries.Add(dictionary);
            Applied = dictionary;
        }
        // « Taille »: the whole section zoomed a little (1 = as designed; nothing in Classique).
        var scale = want is { } w ? LookTweaks.Scale(w.Item1.ToString(), w.Item2) : 1;
        _root.LayoutTransform = Math.Abs(scale - 1) < 0.001 ? null : new System.Windows.Media.ScaleTransform(scale, scale);
        _root.SetValue(LookScopeProperty, want is { } on ? on.Item1.ToString() : null);
        // Elements with a look of their own (SPEC §7.1), once the screen is laid out.
        LookElements.Schedule(_root, want is { } own ? own.Item1.ToString() : null, want?.Item2 ?? false);
        _appliedTheme = want;
        RedesignTheme.RaisePageOwnershipChanged();
        return true;
    }

    /// <summary>A right-click menu is a popup and does not see the root's resources: it gets the section's dictionary
    /// each time it opens (none in Classique).</summary>
    public void Follow(ContextMenu menu) => menu.Opened += (_, _) =>
    {
        menu.Resources.MergedDictionaries.Clear();
        if (Applied is not null) menu.Resources.MergedDictionaries.Add(Applied);
    };

    /// <summary>On a style root: the section whose Nouveau look it shows (null in Classique). Edit mode finds the open
    /// section with it.</summary>
    public static readonly DependencyProperty LookScopeProperty =
        DependencyProperty.RegisterAttached("LookScope", typeof(string), typeof(SectionStyler), new PropertyMetadata(null));

    public static string? GetLookScope(DependencyObject element) => (string?)element.GetValue(LookScopeProperty);

    /// <summary>The section shown under <paramref name="from"/> (the first style root found), or null.</summary>
    public static string? FindLookScope(DependencyObject? from)
    {
        if (from is null) return null;
        if (GetLookScope(from) is { } scope) return scope;
        var count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(from);
        for (var i = 0; i < count; i++)
            if (FindLookScope(System.Windows.Media.VisualTreeHelper.GetChild(from, i)) is { } found) return found;
        return null;
    }

    /// <summary>The section's brush for a token, or null in Classique / when the key is missing.</summary>
    public System.Windows.Media.Brush? Brush(string key) => Applied?[key] as System.Windows.Media.Brush;
}
