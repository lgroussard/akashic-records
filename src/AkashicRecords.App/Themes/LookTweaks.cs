using System.Globalization;
using System.Windows;
using System.Windows.Media;
using AkashicRecords.Infrastructure.Persistence;

namespace AkashicRecords.App.Themes;

/// <summary>
/// « Personnalisation »: the user's changes to the Nouveau look (table LookTweak, synchronised with the phone; rules in
/// docs/look-tweaks/SPEC.md). <see cref="RedesignTheme.Create"/> applies them on top of a section's own tokens, in the
/// order origin &lt; « * » (whole app) &lt; the section. While edit mode is open, an unsaved <see cref="Draft"/> sits on top
/// so the screen shows each change at once.
/// </summary>
public static class LookTweaks
{
    public const string AllScope = "*";

    /// <summary>The title fonts offered (key → WPF family).</summary>
    public static readonly (string Key, string Name, string Family)[] Fonts =
    {
        ("YoungSerif", "Young Serif", "pack://application:,,,/Fonts/#Young Serif, Georgia, Cambria"),
        ("Fraunces", "Fraunces", "pack://application:,,,/Fonts/#Fraunces, Georgia, Cambria"),
        ("Cormorant", "Cormorant Garamond", "pack://application:,,,/Fonts/#Cormorant Garamond, Georgia"),
        ("Caveat", "Caveat", "pack://application:,,,/Fonts/#Caveat, Segoe Print"),
        ("Inter", "Inter", "pack://application:,,,/Fonts/#Inter, Segoe UI"),
    };

    private static List<LookTweak> _stored = new();
    private static bool _loaded;

    /// <summary>Goes up at each change (stored or draft): section dictionaries built for an older version are rebuilt.</summary>
    public static int Version { get; private set; }

    /// <summary>Raised after a change, on the UI thread: MainWindow re-applies the open section's look.</summary>
    public static event Action? Changed;

    /// <summary>The unsaved values of edit mode for <see cref="DraftScope"/> ((mode, key) → value; null = back to the origin).</summary>
    public static Dictionary<(string Mode, string Key), string?> Draft { get; } = new();

    public static string? DraftScope { get; private set; }

    private static LookTweakRepository Repo => new(new SqliteConnectionFactory());

    public static IReadOnlyList<LookTweak> Stored
    {
        get
        {
            EnsureLoaded();
            return _stored;
        }
    }

    private static void EnsureLoaded()
    {
        if (_loaded) return;
        _loaded = true;
        try { _stored = Repo.GetAll().ToList(); }
        catch { _stored = new(); } // a database without the table yet (should not happen after SchemaInitializer)
    }

    /// <summary>Reads the table again (after a sync brought rows) and tells the screens.</summary>
    public static void Reload()
    {
        List<LookTweak> fresh;
        try { fresh = Repo.GetAll().ToList(); }
        catch { return; }
        EnsureLoaded();
        if (fresh.SequenceEqual(_stored)) return;
        _stored = fresh;
        Bump();
    }

    private static void Bump()
    {
        Version++;
        Changed?.Invoke();
    }

    /// <summary>The section being edited (element rows, « el|… », always go there, even when the draft is moved to the
    /// whole app: SPEC §7.1).</summary>
    public static string? DraftSection { get; private set; }

    public static void StartDraft(string scope)
    {
        Draft.Clear();
        DraftScope = scope;
        if (scope != AllScope) DraftSection = scope;
        Bump();
    }

    /// <summary>Writes one value at once, outside the draft (a section icon: SPEC §7.3).</summary>
    public static void SaveNow(string scope, string mode, string key, string? value)
    {
        Repo.Save(scope, new[] { (mode, key, value) });
        _stored = Repo.GetAll().ToList();
        Bump();
    }

    /// <summary>The rows of elements (« el|… ») for <paramref name="section"/> in <paramref name="mode"/>, the draft on
    /// top: key → value.</summary>
    public static Dictionary<string, string> ElementValues(string section, string mode)
    {
        var values = new Dictionary<string, string>();
        foreach (var t in Stored)
            if (t.Scope == section && LookElements.IsElementKey(t.Key) && (t.Mode == "" || t.Mode == mode)) values[t.Key] = t.Value;
        if (DraftSection == section && DraftScope is not null)
            foreach (var ((m, key), value) in Draft)
            {
                if (!LookElements.IsElementKey(key) || (m != "" && m != mode)) continue;
                if (value is null) values.Remove(key);
                else values[key] = value;
            }
        return values;
    }

    /// <summary>True when some element has rows somewhere (or in the draft): otherwise the per-element pass is skipped.</summary>
    public static bool AnyElementRows =>
        Stored.Any(t => LookElements.IsElementKey(t.Key)) || Draft.Keys.Any(k => LookElements.IsElementKey(k.Key));

    /// <summary>Screenshots only: section icons shown without being saved.</summary>
    public static Dictionary<string, string> PreviewNavIcons { get; } = new();

    /// <summary>A section icon (« nav|&lt;Section&gt;|icon » in the whole app's scope), null = the origin.</summary>
    public static string? NavIcon(string navSection) =>
        PreviewNavIcons.TryGetValue(navSection, out var preview) ? preview :
        Stored.FirstOrDefault(t => t.Scope == AllScope && t.Key == LookElements.NavIconKey(navSection))?.Value is { } v && LookIcons.Valid(v) ? v : null;

    public static void SetDraft(string mode, string key, string? value)
    {
        Draft[(mode, key)] = value;
        Bump();
    }

    /// <summary>Moves the unsaved values to another scope (« Appliquer à »).</summary>
    public static void MoveDraft(string scope)
    {
        if (DraftScope == scope) return;
        DraftScope = scope;
        Bump();
    }

    public static void CancelDraft()
    {
        if (DraftScope is null && Draft.Count == 0) return;
        Draft.Clear();
        DraftScope = null;
        DraftSection = null;
        Bump();
    }

    /// <summary>« Garder »: writes the draft, then reads the table back.</summary>
    /// <param name="section">With a whole-app draft: the section on screen, whose own value for each key written is
    /// removed so the whole-app choice shows there (same as the phone).</param>
    public static void SaveDraft(string? section = null)
    {
        if (DraftScope is { } scope && Draft.Count > 0)
        {
            var all = Draft.Select(d => (d.Key.Mode, d.Key.Key, d.Value)).ToList();
            var values = all.Where(v => !LookElements.IsElementKey(v.Key)).ToList();
            var elements = all.Where(v => LookElements.IsElementKey(v.Key)).ToList();
            if (values.Count > 0) Repo.Save(scope, values);
            if (elements.Count > 0 && DraftSection is { } own) Repo.Save(own, elements);
            if (scope == AllScope && section is not null && values.Count > 0)
                Repo.Save(section, values.Select(v => (v.Mode, v.Key, (string?)null)).ToList());
        }
        Draft.Clear();
        DraftScope = null;
        DraftSection = null;
        _stored = Repo.GetAll().ToList();
        Bump();
    }

    /// <summary>« Revenir à l'origine » (a scope) or « Tout remettre à l'origine » (null).</summary>
    public static void Clear(string? scope)
    {
        Repo.Clear(scope);
        Draft.Clear();
        _stored = Repo.GetAll().ToList();
        Bump();
    }

    /// <summary>The sections that have stored changes of their own colours, fonts, shapes or size (« * » included;
    /// element rows and section icons are counted apart).</summary>
    public static IReadOnlyList<string> ChangedScopes =>
        Stored.Where(t => !LookElements.IsElementKey(t.Key) && !LookElements.IsNavKey(t.Key)).Select(t => t.Scope).Distinct().ToList();

    /// <summary>How many elements have their own look (each kind + label once), and how many icons are set.</summary>
    public static (int Elements, int Icons) ChangedCounts()
    {
        var elements = Stored.Where(t => LookElements.IsElementKey(t.Key)).Select(t => LookElements.Parse(t.Key))
            .Where(p => p is not null).Select(p => (p!.Value.Kind, LookElements.Fold(p.Value.Label))).Distinct().Count();
        var icons = Stored.Count(t => LookElements.IsNavKey(t.Key) || (LookElements.Parse(t.Key) is { Prop: "icon" }));
        return (elements, icons);
    }

    /// <summary>The values that apply to <paramref name="scope"/> in <paramref name="mode"/> (light/dark), drafts included.
    /// <paramref name="includeDraft"/> false = what is saved.</summary>
    public static Dictionary<string, string> Resolve(string scope, string mode, bool includeDraft = true)
    {
        var values = new Dictionary<string, string>();
        foreach (var layer in new[] { AllScope, scope })
        {
            foreach (var t in Stored)
                if (t.Scope == layer && (t.Mode == "" || t.Mode == mode)) values[t.Key] = t.Value;
            if (includeDraft && DraftScope == layer)
                foreach (var ((m, key), value) in Draft)
                {
                    if (m != "" && m != mode) continue;
                    if (value is null) values.Remove(key);
                    else values[key] = value;
                }
        }
        return values;
    }

    public static string ModeOf(bool dark) => dark ? "dark" : "light";

    /// <summary>« Taille »: the zoom of the section (1 = as designed).</summary>
    public static double Scale(string scope, bool dark) =>
        Resolve(scope, ModeOf(dark)).TryGetValue("textScale", out var s) &&
        double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)
            ? Math.Clamp(v, 0.9, 1.3)
            : 1;

    /// <summary>« Opacité de la page » (PC only: the window lets the desktop show through): null = the section's own
    /// (Base.xaml, Rd.PageOpacity). Cards and fields follow, a little more opaque (RedesignTheme.Create).</summary>
    public static double? PageOpacity(string scope, bool dark) =>
        Resolve(scope, ModeOf(dark)).TryGetValue("pageOpacity", out var s) &&
        double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)
            ? Math.Clamp(v, MinPageOpacity, 1)
            : null;

    public const double MinPageOpacity = 0.4;
    public const double OriginPageOpacity = 0.88;

    private static Color? Origin(ResourceDictionary tokens, string key) => tokens.Contains(key) && tokens[key] is SolidColorBrush b ? b.Color : null;

    private static SolidColorBrush Brush(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    /// <summary>Puts the user's colours (and the tones derived from them, SPEC §4) into a section's colour
    /// <paramref name="tokens"/>, and its fonts / shapes into <paramref name="dictionary"/>.</summary>
    public static void Apply(string scope, bool dark, ResourceDictionary tokens, ResourceDictionary dictionary)
    {
        var v = Resolve(scope, ModeOf(dark));
        if (v.Count == 0) return;
        Color? Get(string key) => v.TryGetValue(key, out var s) ? LookColors.Parse(s) : null;
        Color? pageSet = Get("page"), inkSet = Get("ink"), accentSet = Get("accent"), cardSet = Get("card");
        var page = pageSet ?? Origin(tokens, "Rd.Page") ?? LookColors.White;
        var ink = inkSet ?? Origin(tokens, "Rd.Ink") ?? LookColors.NearBlack;
        var accent = accentSet ?? Origin(tokens, "Rd.Accent") ?? ink;
        void Set(string key, Color c) => tokens[key] = Brush(c);

        if (pageSet is not null)
        {
            Set("Rd.Page", page);
            Set("Rd.PageAlt", LookColors.Mix(page, ink, 0.05));
        }
        if (inkSet is not null || pageSet is not null)
        {
            var soft = LookColors.Mix(ink, page, 0.15);
            Set("Rd.Ink", ink);
            Set("Rd.InkSoft", soft);
            Set("Rd.InkMuted", LookColors.TowardPage(ink, page, 5.5));
            Set("Rd.InkFaint", LookColors.TowardPage(ink, page, 4.6));
            Set("Rd.TintInk", soft);
        }
        if (accentSet is not null || pageSet is not null)
        {
            Set("Rd.Accent", accent);
            Set("Rd.OnAccent", LookColors.OnAccent(accent));
            Set("Rd.AccentText", LookColors.AccentText(accent, page, ink));
            Set("Rd.Tint", LookColors.Mix(page, accent, 0.14));
            Set("Rd.TintStrong", LookColors.Mix(page, accent, 0.24));
            Set("Rd.ChipSelectedBg", accent);
        }
        if (cardSet is { } card)
        {
            Set("Rd.Surface", card);
            Set("Rd.Field", card);
            Set("Rd.FieldLine", LookColors.Mix(card, ink, 0.18));
        }

        if (v.TryGetValue("titleFont", out var font) && Fonts.FirstOrDefault(f => f.Key == font) is { Family: not null } chosen)
            dictionary["Rd.Font.Display"] = new FontFamily(chosen.Family);
        if (v.TryGetValue("buttonShape", out var shape))
        {
            double? radius = shape switch { "pill" => 22, "round" => 10, "square" => 3, _ => null };
            if (radius is { } r) dictionary["Rd.Radius.Pill"] = new CornerRadius(r);
        }
        if (v.TryGetValue("cardRadius", out var cr) && int.TryParse(cr, NumberStyles.Integer, CultureInfo.InvariantCulture, out var corners))
            dictionary["Rd.Radius.Card"] = new CornerRadius(Math.Clamp(corners, 0, 24));
    }
}
