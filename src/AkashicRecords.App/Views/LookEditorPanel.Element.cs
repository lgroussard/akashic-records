using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AkashicRecords.App.Themes;
using static AkashicRecords.App.Views.EditorPalette;

namespace AkashicRecords.App.Views;

// « Cet élément » (docs/look-tweaks/SPEC.md §7.3): one button, title, tab or chip set on its own, the list of elements
// changed in the section, and the section icons.
public sealed partial class LookEditorPanel
{
    /// <summary>The navigation entries that can take an icon (both devices; « Where » says when only one shows it).</summary>
    private static readonly (string Tag, string Name, string Where)[] NavSections =
    {
        ("Journaux", "Quotidien", ""), ("Organisation", "Organisation", ""), ("Art", "Art", ""), ("Collections", "Collections", ""),
        ("Archives", "Archives", ""), ("Calendrier", "Calendrier", ""), ("Budget", "Budget", "PC"), ("Musique", "Musique", "téléphone"),
        ("Lecture", "Lecture", "téléphone"),
    };

    private Dictionary<(string Kind, string Fold), (string Label, Dictionary<string, string> Props)> ElementRows =>
        LookElements.Group(LookTweaks.ElementValues(_section.ToString(), Mode));

    /// <summary>The label as already stored for this element (another device may have written it with other capitals),
    /// else as seen here, and its values.</summary>
    private (string Label, Dictionary<string, string> Props) ElementOf(string kind, string label) =>
        ElementRows.TryGetValue((kind, LookElements.Fold(label)), out var e) ? e : (label, new Dictionary<string, string>());

    private void SetElement(string kind, string label, string prop, string? value, bool colour = false)
    {
        var written = ElementOf(kind, label).Label;
        LookTweaks.SetDraft(colour ? Mode : "", LookElements.Key(kind, written, prop), value);
        Rebuild();
    }

    private void BuildElement()
    {
        if (_element is not { } el)
        {
            BuildNoElement();
            return;
        }
        var (kind, label) = el;
        _body.Children.Add(new TextBlock
        {
            Text = $"{LookElements.KindName(kind)} « {label} »", FontSize = 16, FontWeight = FontWeights.Bold, TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(18, 0, 18, 8),
        });
        var (one, all) = kind switch
        {
            LookElements.Button => ("Ce bouton seulement", "Tous les boutons principaux"),
            LookElements.Title => ("Ce titre seulement", "Tous les titres"),
            LookElements.Tab => ("Cet onglet seulement", "Tous les onglets"),
            _ => ("Cette pastille seulement", "Toutes les pastilles"),
        };
        _body.Children.Add(Segment(one, all, _elementAll, v => { _elementAll = v; Rebuild(); }));
        if (_elementAll)
        {
            BuildElementAll(kind);
            return;
        }
        _body.Children.Add(Note("Le PC et le téléphone règlent le même élément quand il porte le même nom."));
        var props = ElementOf(kind, label).Props;
        var page = ColorOf("page");
        if (kind == LookElements.Title)
        {
            _body.Children.Add(Group("Écriture"));
            var originFont = OriginFontKey();
            Current.TryGetValue("titleFont", out var sectionFont);
            props.TryGetValue("font", out var own);
            FontChoices(label, own ?? sectionFont ?? originFont, originFont, pick => SetElement(kind, label, "font", pick == (sectionFont ?? originFont) ? null : pick));
            var colour = props.TryGetValue("color", out var cs) && LookColors.Parse(cs) is { } tc ? tc : ColorOf("ink");
            SwatchRow("Couleur", props.ContainsKey("color") ? "changée" : "comme l'encre de la section", colour, props.ContainsKey("color"),
                c =>
                {
                    if (LookColors.Contrast(c, page) < 4.5) { Refuse("Pas assez lisible sur ce fond : choisis une couleur plus foncée ou plus claire."); return; }
                    SetElement(kind, label, "color", LookColors.Hex(c), colour: true);
                },
                () => SetElement(kind, label, "color", null, colour: true));
            _body.Children.Add(Group("Taille"));
            var size = props.TryGetValue("size", out var ss) && double.TryParse(ss, NumberStyles.Float, CultureInfo.InvariantCulture, out var f) ? f : 1;
            _body.Children.Add(SliderRow(LookElements.MinSize, LookElements.MaxSize, size, 0.05, v => $"{v * 100:0} %",
                v => SetElement(kind, label, "size", Math.Abs(v - 1) < 0.001 ? null : Math.Round(v, 2).ToString(CultureInfo.InvariantCulture))));
        }
        else
        {
            var sectionColour = kind == LookElements.Tab ? ColorOf("ink") : ColorOf("accent");
            var colour = props.TryGetValue("bg", out var bs) && LookColors.Parse(bs) is { } bc ? bc : sectionColour;
            var (title, sub) = kind == LookElements.Tab ? ("Couleur quand il est choisi", "le texte de l'onglet") : ("Fond", "le texte se choisit tout seul pour rester lisible");
            SwatchRow(title, props.ContainsKey("bg") ? sub + " · changée" : sub, colour, props.ContainsKey("bg"),
                c =>
                {
                    if (kind != LookElements.Tab && LookColors.Contrast(LookColors.OnAccent(c), c) < 4.5)
                    {
                        Refuse("Pas assez lisible : le texte ne ressortirait pas sur ce fond. Choisis une couleur plus foncée ou plus claire.");
                        return;
                    }
                    SetElement(kind, label, "bg", LookColors.Hex(c), colour: true);
                },
                () => SetElement(kind, label, "bg", null, colour: true));
            if (kind != LookElements.Tab)
            {
                _body.Children.Add(Group("Forme"));
                Current.TryGetValue("buttonShape", out var sectionShape);
                props.TryGetValue("shape", out var shape);
                ShapeChoices(shape ?? sectionShape ?? "pill", pick => SetElement(kind, label, "shape", pick == (sectionShape ?? "pill") ? null : pick));
            }
            if (kind == LookElements.Button)
            {
                props.TryGetValue("icon", out var icon);
                IconRow("Icône", icon is null ? "d'origine" : "changée", icon, () =>
                {
                    var picker = new LookIconPicker("Icône du bouton", label, icon, label) { Owner = Window.GetWindow(this) };
                    if (picker.ShowDialog() != true) return;
                    SetElement(kind, label, "icon", picker.Reset ? null : picker.Value);
                });
            }
        }
        BuildChangedList();
    }

    /// <summary>« Tous les … »: the section's own keys (§3), as in the other tabs.</summary>
    private void BuildElementAll(string kind)
    {
        _body.Children.Add(Note(_wholeApp ? "Pour toute l'app (voir « Appliquer à » en bas)." : $"Pour toute la section {SectionName}."));
        if (kind == LookElements.Title)
        {
            _body.Children.Add(Group("Écriture des titres"));
            var origin = OriginFontKey();
            Current.TryGetValue("titleFont", out var chosen);
            FontChoices(_section == RedesignTheme.Section.Recettes ? "Recettes" : SectionName, chosen ?? origin, origin, pick => SetValue("titleFont", pick == origin ? null : pick));
            return;
        }
        ColourRow("accent", "Couleur principale", "boutons, puce choisie");
        _body.Children.Add(Group("Forme des boutons et des puces"));
        Current.TryGetValue("buttonShape", out var shape);
        ShapeChoices(shape ?? "pill", pick => SetValue("buttonShape", pick == "pill" ? null : pick));
    }

    private void BuildNoElement()
    {
        _body.Children.Add(Note("Clique un bouton, un titre, un onglet ou une pastille de la page : il se règle ici, tout seul."));
        BuildChangedList();
        _body.Children.Add(Group("Icônes des sections"));
        _body.Children.Add(Small("Dans la barre du téléphone et l'en-tête du PC. Gardées tout de suite, pour tous les appareils.", 18));
        foreach (var (tag, name, where) in NavSections)
        {
            var icon = LookTweaks.NavIcon(tag);
            IconRow(name, where.Length > 0 ? $"{(icon is null ? "aucune" : "choisie")} · {where} seulement" : icon is null ? "aucune" : "choisie", icon, () =>
            {
                var picker = new LookIconPicker("Icône de la section", name, icon, name) { Owner = Window.GetWindow(this) };
                if (picker.ShowDialog() != true) return;
                LookTweaks.SaveNow(LookTweaks.AllScope, "", LookElements.NavIconKey(tag), picker.Reset ? null : picker.Value);
                Rebuild();
            });
        }
    }

    /// <summary>« Changés dans cette section »: each element with rows, a click selects it, ↺ takes its look away.</summary>
    private void BuildChangedList()
    {
        var rows = ElementRows;
        if (rows.Count == 0) return;
        _body.Children.Add(Group("Changés dans cette section"));
        foreach (var ((kind, _), (label, _)) in rows.OrderBy(r => r.Value.Label, StringComparer.CurrentCultureIgnoreCase))
        {
            var line = new DockPanel { Margin = new Thickness(18, 3, 18, 3) };
            var back = new TextBlock { Text = "↺", FontSize = 17, Foreground = new SolidColorBrush(PurpleInk), Cursor = Cursors.Hand, ToolTip = "Revenir à l'origine pour cet élément" };
            back.MouseLeftButtonUp += (_, _) => ResetElement(kind, label);
            DockPanel.SetDock(back, Dock.Right);
            line.Children.Add(back);
            var name = new TextBlock
            {
                Text = $"{LookElements.KindName(kind)} « {label} »", FontSize = 13.5, Cursor = Cursors.Hand, TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
            };
            name.MouseLeftButtonUp += (_, _) => SelectElement(kind, label);
            line.Children.Add(name);
            _body.Children.Add(line);
        }
    }

    /// <summary>Every row of one element (both themes) goes back to the origin, in the draft.</summary>
    private void ResetElement(string kind, string label)
    {
        var fold = LookElements.Fold(label);
        bool Mine(string key) => LookElements.Parse(key) is { } p && p.Kind == kind && LookElements.Fold(p.Label) == fold;
        var keys = LookTweaks.Stored.Where(t => t.Scope == _section.ToString() && Mine(t.Key)).Select(t => (t.Mode, t.Key))
            .Concat(LookTweaks.Draft.Where(d => d.Value is not null && Mine(d.Key.Key)).Select(d => d.Key)).Distinct().ToList();
        foreach (var (mode, key) in keys) LookTweaks.SetDraft(mode, key, null);
        Rebuild();
    }

    // ---- parts

    private string OriginFontKey()
    {
        var origin = RedesignTheme.OriginDisplayFont(_section);
        return LookTweaks.Fonts.FirstOrDefault(f => origin.Contains("#" + f.Name, StringComparison.OrdinalIgnoreCase)).Key ?? "Inter";
    }

    private void FontChoices(string sample, string chosen, string origin, Action<string> pick)
    {
        foreach (var (key, name, family) in LookTweaks.Fonts)
        {
            var on = chosen == key;
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(new TextBlock
            {
                Text = sample, FontFamily = new FontFamily(family), FontSize = key is "Caveat" or "Cormorant" ? 24 : 19, VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            var note = new TextBlock { Text = on ? "✓" : key == origin ? "origine" : name, FontSize = 12, Foreground = new SolidColorBrush(on ? Purple : Muted), VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(note, 1);
            row.Children.Add(note);
            var card = Choice(row, on);
            card.Padding = new Thickness(14, 6, 14, 6);
            var k = key;
            card.MouseLeftButtonUp += (_, _) => pick(k);
            _body.Children.Add(card);
        }
    }

    private void ShapeChoices(string chosen, Action<string> pick)
    {
        var accent = new SolidColorBrush(ColorOf("accent"));
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(18, 4, 18, 0) };
        foreach (var (key, label, radius) in new[] { ("pill", "Pilule", 15.0), ("round", "Arrondie", 8.0), ("square", "Carrée", 2.0) })
        {
            var on = chosen == key;
            var cell = new StackPanel { Margin = new Thickness(0, 0, 14, 0), Cursor = Cursors.Hand };
            cell.Children.Add(new Border
            {
                Width = 80, Height = 30, CornerRadius = new CornerRadius(radius), Background = accent,
                BorderBrush = new SolidColorBrush(on ? Purple : Colors.Transparent), BorderThickness = new Thickness(on ? 2.5 : 0),
            });
            cell.Children.Add(new TextBlock { Text = label, FontSize = 12.5, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 0), Foreground = new SolidColorBrush(on ? PurpleInk : Muted) });
            var k = key;
            cell.MouseLeftButtonUp += (_, _) => pick(k);
            row.Children.Add(cell);
        }
        _body.Children.Add(row);
    }

    private void SwatchRow(string label, string sub, Color colour, bool set, Action<Color> pick, Action reset)
    {
        var row = new Grid { Margin = new Thickness(18, 8, 18, 0) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var swatch = new Border
        {
            Width = 34, Height = 34, CornerRadius = new CornerRadius(10), Background = new SolidColorBrush(colour), Cursor = Cursors.Hand,
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x30, 0, 0, 0)), BorderThickness = new Thickness(1), ToolTip = "Choisir une couleur",
        };
        swatch.MouseLeftButtonUp += (_, _) => PickColour(swatch, colour, c => { _refusal.Visibility = Visibility.Collapsed; pick(c); });
        row.Children.Add(swatch);
        var text = new StackPanel { Margin = new Thickness(12, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = label, FontSize = 14 });
        text.Children.Add(new TextBlock { Text = sub, FontSize = 12, Foreground = new SolidColorBrush(Muted), TextWrapping = TextWrapping.Wrap });
        Grid.SetColumn(text, 1);
        row.Children.Add(text);
        if (set)
        {
            var back = new TextBlock { Text = "↺", FontSize = 18, Foreground = new SolidColorBrush(PurpleInk), Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center, ToolTip = "Revenir à l'origine" };
            back.MouseLeftButtonUp += (_, _) => reset();
            Grid.SetColumn(back, 2);
            row.Children.Add(back);
        }
        _body.Children.Add(row);
    }

    private void IconRow(string label, string sub, string? icon, Action change)
    {
        var row = new Grid { Margin = new Thickness(18, 8, 18, 0) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var box = new Border
        {
            Width = 34, Height = 34, CornerRadius = new CornerRadius(10), Background = new SolidColorBrush(PurpleSoft),
            Child = LookIcons.Build(icon, new SolidColorBrush(PurpleInk), 20) is { } g ? Centre(g) : new TextBlock { Text = "—", Foreground = new SolidColorBrush(Muted), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        row.Children.Add(box);
        var text = new StackPanel { Margin = new Thickness(12, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = label, FontSize = 14 });
        text.Children.Add(new TextBlock { Text = sub, FontSize = 12, Foreground = new SolidColorBrush(Muted) });
        Grid.SetColumn(text, 1);
        row.Children.Add(text);
        var link = new TextBlock { Text = "Changer…", FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(PurpleInk), Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center };
        link.MouseLeftButtonUp += (_, _) => change();
        Grid.SetColumn(link, 2);
        row.Children.Add(link);
        _body.Children.Add(row);

        static FrameworkElement Centre(FrameworkElement e)
        {
            e.HorizontalAlignment = HorizontalAlignment.Center;
            e.VerticalAlignment = VerticalAlignment.Center;
            return e;
        }
    }

    private FrameworkElement Segment(string left, string right, bool rightOn, Action<bool> pick)
    {
        var grid = new Grid { Margin = new Thickness(18, 0, 18, 8) };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        var frame = new Border { CornerRadius = new CornerRadius(10), Background = new SolidColorBrush(Color.FromRgb(0xF1, 0xEE, 0xFA)), Padding = new Thickness(3), Child = grid, Margin = new Thickness(18, 0, 18, 8) };
        grid.Margin = new Thickness(0);
        foreach (var (text, isRight) in new[] { (left, false), (right, true) })
        {
            var on = isRight == rightOn;
            var cell = new Border
            {
                CornerRadius = new CornerRadius(8), Padding = new Thickness(6, 7, 6, 7), Cursor = Cursors.Hand,
                Background = on ? Brushes.White : Brushes.Transparent,
                Child = new TextBlock
                {
                    Text = text, FontSize = 12.5, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center,
                    FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal, Foreground = new SolidColorBrush(on ? Ink : Muted),
                },
            };
            if (on) cell.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 4, ShadowDepth = 1, Opacity = 0.15 };
            var r = isRight;
            cell.MouseLeftButtonUp += (_, _) => { if (r != rightOn) pick(r); };
            Grid.SetColumn(cell, isRight ? 1 : 0);
            grid.Children.Add(cell);
        }
        return frame;
    }

    private static Border Note(string text) => new()
    {
        Margin = new Thickness(18, 0, 18, 8), Padding = new Thickness(12, 9, 12, 9), CornerRadius = new CornerRadius(10),
        Background = new SolidColorBrush(Wash),
        Child = new TextBlock { Text = text, FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(DeepInk) },
    };

    private void Refuse(string why)
    {
        _refusal.Text = why;
        _refusal.Visibility = Visibility.Visible;
    }
}
