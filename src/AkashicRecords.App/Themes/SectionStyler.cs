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
    private RedesignTheme.Section _section;
    private bool _stale;
    private readonly AppConfig _config;
    private readonly Dictionary<(RedesignTheme.Section, bool), ResourceDictionary> _built = new();
    private readonly (string Key, string Token)[] _aliases;
    private bool? _appliedDark;

    /// <param name="aliases">The screen's own classic keys to point at the section's tokens in Nouveau (like the
    /// app-wide brush aliases of <see cref="RedesignTheme.Create"/>).</param>
    public SectionStyler(FrameworkElement root, RedesignTheme.Section section, AppConfig config, params (string Key, string Token)[] aliases)
    {
        _root = root;
        _section = section;
        _config = config;
        _aliases = aliases;
    }

    /// <summary>The section whose dictionary goes on the root (a screen with tabs of different personalities switches it,
    /// then calls <see cref="Apply"/>).</summary>
    public RedesignTheme.Section Section
    {
        get => _section;
        set
        {
            if (value == _section) return;
            _section = value;
            _stale = true;
        }
    }

    /// <summary>True in the Nouveau style.</summary>
    public bool IsNew => RedesignTheme.IsNew(_config);

    /// <summary>The dictionary on the root now (null in Classique).</summary>
    public ResourceDictionary? Applied { get; private set; }

    /// <summary>Brings the root in line with the settings; true when something changed.</summary>
    public bool Apply()
    {
        bool? want = IsNew ? RedesignTheme.IsDark(_config) : null;
        if (want == _appliedDark && !(_stale && want is not null)) return false;
        _stale = false;
        _root.Resources.MergedDictionaries.Clear();
        Applied = null;
        if (want is { } dark)
        {
            if (!_built.TryGetValue((_section, dark), out var dictionary))
            {
                _built[(_section, dark)] = dictionary = RedesignTheme.Create(_section, dark);
                foreach (var (key, token) in _aliases) dictionary[key] = dictionary[token];
            }
            _root.Resources.MergedDictionaries.Add(dictionary);
            Applied = dictionary;
        }
        _appliedDark = want;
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

    /// <summary>The section's brush for a token, or null in Classique / when the key is missing.</summary>
    public System.Windows.Media.Brush? Brush(string key) => Applied?[key] as System.Windows.Media.Brush;
}
