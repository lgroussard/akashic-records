using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;

namespace AkashicRecords.App.Themes;

/// <summary>
/// « Personnalisation », part 2 (docs/look-tweaks/SPEC.md §7.1): one button, title, tab or chip with a look of its own.
/// An element is named by its kind and its label; its rows are « el|&lt;kind&gt;|&lt;label&gt;|&lt;prop&gt; » in the
/// section's scope. The values go on the element itself (resources of its own, or local values), remembered so they can be
/// taken off again when the rows change.
/// </summary>
public static class LookElements
{
    public const string Button = "button", Title = "title", Tab = "tab", Chip = "chip";
    public const int MaxLabel = 40;

    public static bool IsElementKey(string key) => key.StartsWith("el|", StringComparison.Ordinal);

    public static bool IsNavKey(string key) => key.StartsWith("nav|", StringComparison.Ordinal);

    public static string NavIconKey(string navSection) => $"nav|{navSection}|icon";

    public static string Key(string kind, string label, string prop) => $"el|{kind}|{label}|{prop}";

    /// <summary>The parts of an element key, null when it is not one.</summary>
    public static (string Kind, string Label, string Prop)? Parse(string key)
    {
        if (!IsElementKey(key)) return null;
        var parts = key.Split('|');
        return parts.Length == 4 && parts[2].Length > 0 ? (parts[1], parts[2], parts[3]) : null;
    }

    /// <summary>The label an element is named by (SPEC §7.1): leading symbols off, spaces collapsed, no « | », 40 at most;
    /// null when nothing is left.</summary>
    public static string? Label(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var s = text.Replace('|', ' ').Trim();
        var start = 0;
        while (start < s.Length && !char.IsLetterOrDigit(s, start)) start++;
        s = string.Join(' ', s[start..].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (s.Length > MaxLabel) s = s[..MaxLabel].TrimEnd();
        return s.Length == 0 ? null : s;
    }

    /// <summary>Lower case, accents off: two labels name the same element when these are equal.</summary>
    public static string Fold(string label)
    {
        var d = label.ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var b = new StringBuilder(d.Length);
        foreach (var c in d)
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) b.Append(c);
        return b.ToString().Normalize(NormalizationForm.FormC);
    }

    /// <summary>The French word for a kind (« Bouton », « Titre »…).</summary>
    public static string KindName(string kind) => kind switch
    {
        Button => "Bouton", Title => "Titre", Tab => "Onglet", _ => "Pastille",
    };

    /// <summary>The element rows of a section grouped by element: (kind, folded label) → (label as written, prop → value).</summary>
    public static Dictionary<(string Kind, string Fold), (string Label, Dictionary<string, string> Props)> Group(Dictionary<string, string> rows)
    {
        var result = new Dictionary<(string, string), (string, Dictionary<string, string>)>();
        foreach (var (key, value) in rows)
        {
            if (Parse(key) is not { } p) continue;
            var id = (p.Kind, Fold(p.Label));
            if (!result.TryGetValue(id, out var entry)) result[id] = entry = (p.Label, new Dictionary<string, string>());
            entry.Item2[p.Prop] = value;
        }
        return result;
    }

    // ---- finding elements on screen

    /// <summary>On an element once it was seen as one: its kind (a title keeps it after its font was changed).</summary>
    private static readonly DependencyProperty KindProperty =
        DependencyProperty.RegisterAttached("LookElementKind", typeof(string), typeof(LookElements), new PropertyMetadata(null));

    /// <summary>The element <paramref name="d"/> is (kind and label), or null when it is none of the four kinds.</summary>
    public static (string Kind, string Label)? Identify(DependencyObject d)
    {
        if (d is not FrameworkElement fe) return null;
        var kind = (string?)fe.GetValue(KindProperty) ?? KindOf(fe);
        if (kind is null) return null;
        var label = kind == Title ? Label((fe as TextBlock)?.Text) : Label(TextOf((fe as ContentControl)?.Content));
        if (label is null) return null;
        fe.SetValue(KindProperty, kind);
        return (kind, label);
    }

    private static string? KindOf(FrameworkElement fe)
    {
        switch (fe)
        {
            case ButtonBase b when b.Style is { } style:
                if (Has(style, b, "Rd.Chip")) return Chip;
                if (Has(style, b, "Rd.TabButton")) return Tab;
                if (Has(style, b, "Rd.PrimaryButton")) return Button; // the secondary and hero buttons are based on it
                return null;
            case TextBlock t when t.TryFindResource("Rd.Font.Display") is FontFamily display && t.FontFamily.Source == display.Source:
                return Title;
            default:
                return null;
        }
    }

    private static bool Has(Style style, FrameworkElement on, string key)
    {
        if (on.TryFindResource(key) is not Style target) return false;
        for (var s = style; s is not null; s = s.BasedOn)
            if (ReferenceEquals(s, target)) return true;
        return false;
    }

    private static string? TextOf(object? content) => content switch
    {
        string s => s,
        TextBlock t => t.Text,
        AccessText a => a.Text,
        Panel p => p.Children.OfType<TextBlock>().Select(t => t.Text).FirstOrDefault(x => !string.IsNullOrWhiteSpace(x)),
        _ => null,
    };

    // ---- applying

    private sealed class Applied
    {
        public readonly List<string> Keys = new();
        public readonly List<(DependencyProperty Property, object Local)> Props = new();
        public object? OriginalContent;
        public object? IconContent;
    }

    private static readonly ConditionalWeakTable<FrameworkElement, Applied> Done = new();

    /// <summary>Gives every element under <paramref name="root"/> the look of its rows (section <paramref name="section"/>;
    /// null = Classique: every own look taken off).</summary>
    public static void ApplyAll(DependencyObject root, string? section, bool dark)
    {
        var rows = section is null ? null : Group(LookTweaks.ElementValues(section, LookTweaks.ModeOf(dark)));
        Walk(root, rows);
    }

    private static void Walk(DependencyObject d, Dictionary<(string, string), (string, Dictionary<string, string>)>? rows)
    {
        if (d is FrameworkElement fe)
        {
            if (rows is not null && rows.Count > 0 && Identify(fe) is { } id && rows.TryGetValue((id.Kind, Fold(id.Label)), out var entry))
                Put(fe, id.Kind, id.Label, entry.Item2);
            else Restore(fe);
        }
        var count = VisualTreeHelper.GetChildrenCount(d);
        for (var i = 0; i < count; i++) Walk(VisualTreeHelper.GetChild(d, i), rows);
    }

    /// <summary>Runs <see cref="ApplyAll"/> once the screen has laid out what it just built.</summary>
    public static void Schedule(FrameworkElement root, string? section, bool dark)
    {
        if (section is not null) Dark = dark;
        if (section is not null && !LookTweaks.AnyElementRows && !HasDone(root)) return;
        root.Dispatcher.InvokeAsync(() => ApplyAll(root, section, dark), DispatcherPriority.Loaded);
    }

    private static bool _anyDone, _hooked;

    private static bool HasDone(FrameworkElement root) => _anyDone;

    /// <summary>Elements built later (a list scrolled, a tab opened) take their look when they are loaded.</summary>
    public static void HookLoaded()
    {
        if (_hooked) return;
        _hooked = true;
        EventManager.RegisterClassHandler(typeof(ButtonBase), FrameworkElement.LoadedEvent, new RoutedEventHandler(OnLoaded));
        EventManager.RegisterClassHandler(typeof(TextBlock), FrameworkElement.LoadedEvent, new RoutedEventHandler(OnLoaded));
    }

    /// <summary>Set by MainWindow: the theme in use (light / dark).</summary>
    public static bool Dark { get; set; }

    private static void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe || !LookTweaks.AnyElementRows) return;
        string? section = null;
        for (DependencyObject? d = fe; d is not null; d = VisualTreeHelper.GetParent(d))
            if (SectionStyler.GetLookScope(d) is { } scope) { section = scope; break; }
        if (section is null || Identify(fe) is not { } id) return;
        var rows = Group(LookTweaks.ElementValues(section, LookTweaks.ModeOf(Dark)));
        if (rows.TryGetValue((id.Kind, Fold(id.Label)), out var entry)) Put(fe, id.Kind, id.Label, entry.Item2);
        else Restore(fe);
    }

    private static void Restore(FrameworkElement fe)
    {
        if (!Done.TryGetValue(fe, out var applied)) return;
        Done.Remove(fe);
        foreach (var key in applied.Keys) fe.Resources.Remove(key);
        foreach (var (property, local) in applied.Props)
        {
            if (local == DependencyProperty.UnsetValue) fe.ClearValue(property);
            else if (local is BindingExpressionBase binding) BindingOperations.SetBinding(fe, property, binding.ParentBindingBase);
            // « {DynamicResource …} » in XAML: its expression can't be set again, the reference is made anew.
            else if (local is System.Windows.Expression && local.GetType().GetProperty("ResourceKey",
                         System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)?.GetValue(local) is { } resourceKey)
                fe.SetResourceReference(property, resourceKey);
            else if (local is System.Windows.Expression) fe.ClearValue(property);
            else fe.SetValue(property, local);
        }
        if (fe is ContentControl cc && applied.IconContent is not null && ReferenceEquals(cc.Content, applied.IconContent))
            cc.Content = applied.OriginalContent;
    }

    private static Color Token(FrameworkElement fe, string key, Color fallback) =>
        fe.TryFindResource(key) is SolidColorBrush b ? b.Color : fallback;

    private static SolidColorBrush Brush(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    private static void Put(FrameworkElement fe, string kind, string label, Dictionary<string, string> props)
    {
        Restore(fe);
        var applied = new Applied();
        void Res(string key, object value)
        {
            fe.Resources[key] = value;
            applied.Keys.Add(key);
        }
        void Prop(DependencyProperty property, object value)
        {
            applied.Props.Add((property, fe.ReadLocalValue(property)));
            fe.SetValue(property, value);
        }

        var page = Token(fe, "Rd.Page", LookColors.White);
        var ink = Token(fe, "Rd.Ink", LookColors.NearBlack);
        if (kind is Button or Chip or Tab)
        {
            if (props.TryGetValue("bg", out var bg) && LookColors.Parse(bg) is { } c)
            {
                if (kind == Tab) Res("Rd.Ink", Brush(LookColors.AccentText(c, page, ink)));
                else
                {
                    Res("Rd.Accent", Brush(c));
                    Res("Rd.OnAccent", Brush(LookColors.OnAccent(c)));
                    Res("Rd.ChipSelectedBg", Brush(c));
                    Res("Rd.Tint", Brush(LookColors.Mix(page, c, 0.14)));
                    Res("Rd.TintStrong", Brush(LookColors.Mix(page, c, 0.24)));
                    Res("Rd.TintInk", Brush(LookColors.AccentText(c, page, ink)));
                }
            }
            if (props.TryGetValue("shape", out var shape) && Radius(shape) is { } r) Res("Rd.Radius.Pill", new CornerRadius(r));
            if (kind == Button && fe is ContentControl cc && props.TryGetValue("icon", out var icon) && cc.Content is string or TextBlock)
            {
                if (LookIcons.Build(icon, null, 16) is { } glyph)
                {
                    glyph.Margin = new Thickness(0, 0, 8, 0);
                    glyph.VerticalAlignment = VerticalAlignment.Center;
                    var panel = new StackPanel { Orientation = Orientation.Horizontal };
                    panel.Children.Add(glyph);
                    panel.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
                    applied.OriginalContent = cc.Content;
                    applied.IconContent = panel;
                    cc.Content = panel;
                }
            }
        }
        else if (kind == Title && fe is TextBlock t)
        {
            if (props.TryGetValue("font", out var font) && LookTweaks.Fonts.FirstOrDefault(f => f.Key == font) is { Family: not null } chosen)
                Prop(TextBlock.FontFamilyProperty, new FontFamily(chosen.Family));
            if (props.TryGetValue("color", out var colour) && LookColors.Parse(colour) is { } tc)
                Prop(TextBlock.ForegroundProperty, Brush(tc));
            if (props.TryGetValue("size", out var size) && double.TryParse(size, NumberStyles.Float, CultureInfo.InvariantCulture, out var factor))
            {
                var baseSize = t.FontSize;
                Prop(TextBlock.FontSizeProperty, baseSize * Math.Clamp(factor, MinSize, MaxSize));
            }
        }
        if (applied.Keys.Count > 0 || applied.Props.Count > 0 || applied.IconContent is not null)
        {
            Done.AddOrUpdate(fe, applied);
            _anyDone = true;
        }
    }

    public const double MinSize = 0.8, MaxSize = 1.6;

    public static double? Radius(string shape) => shape switch { "pill" => 22, "round" => 10, "square" => 3, _ => null };
}
