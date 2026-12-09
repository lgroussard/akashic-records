using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Documents;
using System.Windows.Media.Imaging;
using AkashicRecords.App.Themes;

namespace AkashicRecords.App.Views;

/// <summary>
/// « Personnalisation »: the edit-mode panel at the right of the main window (mockup EditMode-v1, docs/look-tweaks/SPEC.md
/// §6). Every change goes into <see cref="LookTweaks.Draft"/>, so the section on screen shows it at once; « Garder » writes
/// it, « Annuler » / Échap drops it. The panel has its own neutral purple look, the same in every section.
/// </summary>
public sealed partial class LookEditorPanel : Border
{
    private static readonly Color Purple = Color.FromRgb(0x6D, 0x4A, 0xFF);
    private static readonly Color PurpleInk = Color.FromRgb(0x4A, 0x2F, 0xD0);
    private static readonly Color PurpleSoft = Color.FromRgb(0xEF, 0xEA, 0xFF);
    private static readonly Color Ink = Color.FromRgb(0x1E, 0x18, 0x38);
    private static readonly Color Muted = Color.FromRgb(0x5F, 0x58, 0x80);
    private static readonly Color Line = Color.FromRgb(0xE6, 0xE1, 0xF7);
    private static readonly Color Warn = Color.FromRgb(0xB4, 0x23, 0x18);

    /// <summary>The sections offered, with their French names (the scope keys of SPEC §2).</summary>
    public static readonly (RedesignTheme.Section Section, string Name)[] Sections =
    {
        (RedesignTheme.Section.Recettes, "Journal de recettes"), (RedesignTheme.Section.Journal, "Journal personnel"),
        (RedesignTheme.Section.Notes, "Notes"), (RedesignTheme.Section.Poesie, "Poésie"),
        (RedesignTheme.Section.ArchiveArt, "Archive artistique"), (RedesignTheme.Section.References, "Références"),
        (RedesignTheme.Section.Organisation, "Organisation"), (RedesignTheme.Section.Calendrier, "Calendrier"),
        (RedesignTheme.Section.Collections, "Collections"), (RedesignTheme.Section.Photos, "Photos"),
        (RedesignTheme.Section.Documents, "Documents"), (RedesignTheme.Section.Budget, "Budget"),
        (RedesignTheme.Section.Musique, "Musique (lecteur)"),
    };

    private static readonly string[] SuggestedAccents = { "#C25621", "#5E6B2E", "#8A3B5A", "#2F5E7A", "#7A5A2E", "#3F3F8F" };

    private readonly bool _dark;
    private readonly Action<RedesignTheme.Section> _openSection;
    private RedesignTheme.Section _section;
    private string _tab = ElementTab;
    private bool _wholeApp;
    private readonly StackPanel _body = new();
    private readonly StackPanel _tabs = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(16, 6, 16, 10) };
    private readonly TextBlock _refusal = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12.5, Margin = new Thickness(18, 4, 18, 6), Visibility = Visibility.Collapsed };
    private readonly ComboBox _picker = new() { FontSize = 15, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 2, 0, 0) };
    private readonly RadioButton _scopeSection = new() { GroupName = "LookScope", FontSize = 14 };
    private readonly RadioButton _scopeAll = new() { GroupName = "LookScope", Content = "Toute l'app", FontSize = 14 };
    private readonly TextBlock _origin = new()
    {
        FontSize = 13, Foreground = new SolidColorBrush(Muted), Cursor = Cursors.Hand,
        HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 10, 0, 0), TextDecorations = TextDecorations.Underline,
    };
    private bool _building;

    /// <summary>Raised when edit mode ends (true = « Garder »).</summary>
    public event Action<bool>? Finished;

    public LookEditorPanel(RedesignTheme.Section section, bool dark, Action<RedesignTheme.Section> openSection)
    {
        _section = section;
        _dark = dark;
        _openSection = openSection;
        Width = 360;
        Background = Brushes.White;
        BorderBrush = new SolidColorBrush(Line);
        BorderThickness = new Thickness(1, 0, 0, 0);
        TextElement.SetForeground(this, new SolidColorBrush(Ink));
        TextElement.SetFontFamily(this, new FontFamily("pack://application:,,,/Fonts/#Inter, Segoe UI"));

        var root = new DockPanel { LastChildFill = true };
        var head = new StackPanel { Margin = new Thickness(18, 16, 18, 0) };
        head.Children.Add(Small("Tu personnalises"));
        foreach (var (_, name) in Sections) _picker.Items.Add(name);
        _picker.SelectionChanged += (_, _) =>
        {
            if (_building || _picker.SelectedIndex < 0) return;
            var target = Sections[_picker.SelectedIndex].Section;
            if (target == _section) return;
            if (!ConfirmLeave())
            {
                Select(_section);
                return;
            }
            SwitchTo(target);
            _openSection(target);
        };
        head.Children.Add(_picker);
        head.Children.Add(new TextBlock
        {
            Text = dark ? "Couleurs du thème sombre" : "Couleurs du thème clair", FontSize = 12, Foreground = new SolidColorBrush(Muted),
            Margin = new Thickness(0, 4, 0, 0),
        });
        DockPanel.SetDock(head, Dock.Top);
        root.Children.Add(head);
        DockPanel.SetDock(_tabs, Dock.Top);
        root.Children.Add(_tabs);
        DockPanel.SetDock(_refusal, Dock.Top);
        _refusal.Foreground = new SolidColorBrush(Warn);
        root.Children.Add(_refusal);

        var foot = new StackPanel { Margin = new Thickness(18, 12, 18, 14) };
        var footBorder = new Border { BorderBrush = new SolidColorBrush(Line), BorderThickness = new Thickness(0, 1, 0, 0), Child = foot };
        foot.Children.Add(Small("Appliquer à"));
        _scopeSection.Margin = new Thickness(0, 6, 0, 0);
        _scopeAll.Margin = new Thickness(0, 6, 0, 0);
        _scopeSection.Checked += (_, _) => { if (!_building) { _wholeApp = false; LookTweaks.MoveDraft(Scope); Rebuild(); } };
        _scopeAll.Checked += (_, _) => { if (!_building) { _wholeApp = true; LookTweaks.MoveDraft(Scope); Rebuild(); } };
        foot.Children.Add(_scopeSection);
        foot.Children.Add(_scopeAll);
        var buttons = new Grid { Margin = new Thickness(0, 12, 0, 0) };
        buttons.ColumnDefinitions.Add(new ColumnDefinition());
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        buttons.ColumnDefinitions.Add(new ColumnDefinition());
        var cancel = PanelButton("Annuler", false, () => Finish(false));
        var keep = PanelButton("Garder", true, () => Finish(true));
        Grid.SetColumn(keep, 2);
        buttons.Children.Add(cancel);
        buttons.Children.Add(keep);
        foot.Children.Add(buttons);
        _origin.MouseLeftButtonUp += (_, _) => ResetScope();
        foot.Children.Add(_origin);
        DockPanel.SetDock(footBorder, Dock.Bottom);
        root.Children.Add(footBorder);

        root.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _body });
        Child = root;
        SwitchTo(section);
    }

    private string Scope => _wholeApp ? LookTweaks.AllScope : _section.ToString();
    private string Mode => LookTweaks.ModeOf(_dark);
    private string SectionName => Sections.First(s => s.Section == _section).Name;

    private void Select(RedesignTheme.Section section)
    {
        _building = true;
        _picker.SelectedIndex = Array.FindIndex(Sections, s => s.Section == section);
        _building = false;
    }

    private void SwitchTo(RedesignTheme.Section section)
    {
        _section = section;
        _wholeApp = false;
        _element = null;
        Select(section);
        LookTweaks.StartDraft(Scope);
        Rebuild();
    }

    /// <summary>Before another section is shown: changes not kept yet are lost, so the user is asked first. False = stay.</summary>
    public bool ConfirmLeave() =>
        LookTweaks.Draft.Count == 0 ||
        MessageBox.Show("Les changements pas encore gardés de cette section seront perdus.", "Changer de section",
            MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK;

    /// <summary>Another section was opened from the header bar: the panel now personalises that one (as its picker would).</summary>
    public void Retarget(RedesignTheme.Section section)
    {
        if (section != _section) SwitchTo(section);
    }

    /// <summary>Edit mode: a click on the page opens the tab that controls what was clicked.</summary>
    public void OpenTab(string tab)
    {
        _tab = tab;
        if (tab != ElementTab) _element = null;
        Rebuild();
    }

    /// <summary>A button, title, tab or chip was clicked: « Cet élément » sets it (SPEC §7.3).</summary>
    public void SelectElement(string kind, string label)
    {
        _element = (kind, label);
        _elementAll = false;
        _tab = ElementTab;
        Rebuild();
    }

    private const string ElementTab = "Cet élément";
    private (string Kind, string Label)? _element;
    private bool _elementAll;

    private void Finish(bool keep)
    {
        if (keep) LookTweaks.SaveDraft(_wholeApp ? _section.ToString() : null);
        else LookTweaks.CancelDraft();
        Finished?.Invoke(keep);
    }

    private void ResetScope()
    {
        var what = _wholeApp ? "toute l'app" : SectionName;
        var also = _wholeApp ? " Les icônes des sections restent." : " Les éléments réglés seuls aussi.";
        if (MessageBox.Show($"Les couleurs, l'écriture, les formes et la taille de « {what} » reviennent à l'origine, ici et sur le téléphone.{also}",
                "Revenir à l'origine", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        LookTweaks.Clear(Scope);
        LookTweaks.StartDraft(Scope);
        Rebuild();
    }

    // ---- values

    private Dictionary<string, string> Current => LookTweaks.Resolve(_section.ToString(), Mode);

    private Color Origin(string token, Color fallback) =>
        RedesignTheme.OriginTokens(_section, _dark)[token] is SolidColorBrush b ? b.Color : fallback;

    private Color ColorOf(string key)
    {
        if (Current.TryGetValue(key, out var v) && LookColors.Parse(v) is { } c) return c;
        return key switch
        {
            "page" => Origin("Rd.Page", Colors.White),
            "ink" => Origin("Rd.Ink", LookColors.NearBlack),
            "accent" => Origin("Rd.Accent", Purple),
            _ => Origin("Rd.Surface", Colors.White),
        };
    }

    /// <summary>Sets one colour in the draft, unless the result would be hard to read (SPEC §4 refusal).</summary>
    private void SetColor(string key, Color? value)
    {
        var page = key == "page" && value is { } p ? p : ColorOf("page");
        var ink = key == "ink" && value is { } i ? i : ColorOf("ink");
        var accent = key == "accent" && value is { } a ? a : ColorOf("accent");
        if (value is null)
        {
            // Back to the origin for this key: check with the origin value.
            if (key == "page") page = Origin("Rd.Page", Colors.White);
            if (key == "ink") ink = Origin("Rd.Ink", LookColors.NearBlack);
            if (key == "accent") accent = Origin("Rd.Accent", Purple);
        }
        var why = key != "card" ? LookColors.Refusal(page, ink, accent)
            : value is { } card && LookColors.Contrast(ink, card) < 4.5 ? "Pas assez lisible : le texte ne ressortirait pas sur ces cartes." : null;
        if (why is not null)
        {
            _refusal.Text = why;
            _refusal.Visibility = Visibility.Visible;
            return;
        }
        _refusal.Visibility = Visibility.Collapsed;
        LookTweaks.SetDraft(Mode, key, value is { } v ? LookColors.Hex(v) : null);
        Rebuild();
    }

    private void SetValue(string key, string? value)
    {
        LookTweaks.SetDraft("", key, value);
        Rebuild();
    }

    // ---- building

    private void Rebuild()
    {
        _building = true;
        _scopeSection.Content = $"{SectionName} seulement";
        _scopeSection.IsChecked = !_wholeApp;
        _scopeAll.IsChecked = _wholeApp;
        _origin.Text = _wholeApp ? "Revenir à l'origine pour toute l'app" : "Revenir à l'origine pour cette section";
        _building = false;

        _tabs.Children.Clear();
        foreach (var tab in new[] { ElementTab, "Couleurs", "Écriture", "Formes", "Taille" })
        {
            var on = tab == _tab;
            // « Cet élément » with an element chosen: filled purple, as in the mockup.
            var strong = on && tab == ElementTab && _element is not null;
            var t = new Border
            {
                Background = strong ? new SolidColorBrush(Purple) : on ? new SolidColorBrush(PurpleSoft) : Brushes.Transparent, CornerRadius = new CornerRadius(8),
                Padding = new Thickness(8, 7, 8, 7), Margin = new Thickness(0, 0, 3, 0), Cursor = Cursors.Hand,
                Child = new TextBlock { Text = tab, FontSize = 13, FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal, Foreground = strong ? Brushes.White : new SolidColorBrush(on ? PurpleInk : Muted) },
            };
            var name = tab;
            t.MouseLeftButtonUp += (_, _) => OpenTab(name);
            _tabs.Children.Add(t);
        }

        _body.Children.Clear();
        switch (_tab)
        {
            case ElementTab: BuildElement(); break;
            case "Couleurs": BuildColours(); break;
            case "Écriture": BuildFonts(); break;
            case "Formes": BuildShapes(); break;
            default: BuildSize(); break;
        }
    }

    private void BuildColours()
    {
        _body.Children.Add(Group(_wholeApp ? "Couleurs de toute l'app" : "Couleurs de la section"));
        ColourRow("page", "Fond de page", null);
        ColourRow("accent", "Couleur principale", "boutons, puce choisie");
        var suggestions = new WrapPanel { Margin = new Thickness(18, 2, 18, 6) };
        var origin = Origin("Rd.Accent", Purple);
        foreach (var hex in new[] { LookColors.Hex(origin) }.Concat(SuggestedAccents.Where(h => h != LookColors.Hex(origin))).Take(6))
        {
            var c = LookColors.Parse(hex)!.Value;
            var dot = new Border
            {
                Width = 26, Height = 26, CornerRadius = new CornerRadius(13), Background = new SolidColorBrush(c), Margin = new Thickness(0, 0, 8, 0),
                Cursor = Cursors.Hand, ToolTip = hex == LookColors.Hex(origin) ? "Couleur d'origine" : hex,
                BorderBrush = new SolidColorBrush(Purple), BorderThickness = new Thickness(ColorOf("accent") == c ? 2.5 : 0),
            };
            dot.MouseLeftButtonUp += (_, _) => SetColor("accent", c == origin ? null : c);
            suggestions.Children.Add(dot);
        }
        _body.Children.Add(suggestions);
        ColourRow("ink", "Encre (texte)", "l'app refuse un contraste trop faible");
        ColourRow("card", "Cartes", "et champs de saisie");

        var photo = new Border
        {
            Margin = new Thickness(18, 12, 18, 8), Padding = new Thickness(12, 11, 12, 11), CornerRadius = new CornerRadius(10),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0xB7, 0xAC, 0xE6)), BorderThickness = new Thickness(1.5), Cursor = Cursors.Hand,
            Child = new TextBlock { Text = "Prendre les couleurs d'une photo…", FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(PurpleInk) },
        };
        photo.MouseLeftButtonUp += (_, _) => FromPhoto();
        _body.Children.Add(photo);
    }

    private void ColourRow(string key, string label, string? sub)
    {
        var set = Current.ContainsKey(key);
        var row = new Grid { Margin = new Thickness(18, 8, 18, 0) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var swatch = new Border
        {
            Width = 34, Height = 34, CornerRadius = new CornerRadius(10), Background = new SolidColorBrush(ColorOf(key)), Cursor = Cursors.Hand,
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x30, 0, 0, 0)), BorderThickness = new Thickness(1), ToolTip = "Choisir une couleur",
        };
        swatch.MouseLeftButtonUp += (_, _) => PickColour(swatch, ColorOf(key), c => SetColor(key, c));
        row.Children.Add(swatch);
        var text = new StackPanel { Margin = new Thickness(12, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = label, FontSize = 14 });
        var subText = set ? (sub is null ? "changée" : sub + " · changée") : (sub ?? "d'origine");
        text.Children.Add(new TextBlock { Text = subText, FontSize = 12, Foreground = new SolidColorBrush(Muted), TextWrapping = TextWrapping.Wrap });
        Grid.SetColumn(text, 1);
        row.Children.Add(text);
        if (set)
        {
            var back = new TextBlock { Text = "↺", FontSize = 18, Foreground = new SolidColorBrush(PurpleInk), Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center, ToolTip = "Revenir à l'origine" };
            back.MouseLeftButtonUp += (_, _) => SetColor(key, null);
            Grid.SetColumn(back, 2);
            row.Children.Add(back);
        }
        _body.Children.Add(row);
    }

    /// <summary>A small picker: a grid of tones and a « #RRGGBB » field.</summary>
    private void PickColour(FrameworkElement anchor, Color start, Action<Color> pick)
    {
        var popup = new Popup { PlacementTarget = anchor, Placement = PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = true };
        var grid = new WrapPanel { Width = 9 * 26 };
        double[] hues = { 0, 25, 45, 90, 150, 190, 215, 265, 320 };
        double[] lights = { 0.92, 0.8, 0.62, 0.45, 0.3, 0.16 };
        foreach (var l in lights)
            foreach (var h in hues)
                grid.Children.Add(Tone(FromHsl(h, l is > 0.85 or < 0.2 ? 0.35 : 0.55, l)));
        foreach (var g in new[] { 0xFF, 0xF2, 0xD9, 0xA6, 0x73, 0x4D, 0x33, 0x1F, 0x0D })
            grid.Children.Add(Tone(Color.FromRgb((byte)g, (byte)g, (byte)g)));
        var hex = new TextBox { Text = LookColors.Hex(start), FontSize = 14, Margin = new Thickness(0, 8, 8, 0), Width = 110 };
        var ok = PanelButton("OK", true, () =>
        {
            if (LookColors.Parse(hex.Text.Trim()) is { } c) { popup.IsOpen = false; pick(c); }
        });
        ok.Margin = new Thickness(0, 8, 0, 0);
        ok.Width = 70;
        var line = new StackPanel { Orientation = Orientation.Horizontal };
        line.Children.Add(hex);
        line.Children.Add(ok);
        var stack = new StackPanel();
        stack.Children.Add(grid);
        stack.Children.Add(line);
        popup.Child = new Border
        {
            Background = Brushes.White, BorderBrush = new SolidColorBrush(Line), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10),
            Padding = new Thickness(10), Child = stack,
        };
        popup.IsOpen = true;

        Border Tone(Color c)
        {
            var b = new Border { Width = 22, Height = 22, Margin = new Thickness(2), CornerRadius = new CornerRadius(5), Background = new SolidColorBrush(c), Cursor = Cursors.Hand, BorderBrush = new SolidColorBrush(Line), BorderThickness = new Thickness(1) };
            b.MouseLeftButtonUp += (_, _) => { popup.IsOpen = false; pick(c); };
            return b;
        }
    }

    private static Color FromHsl(double h, double s, double l)
    {
        double c = (1 - Math.Abs(2 * l - 1)) * s, x = c * (1 - Math.Abs(h / 60 % 2 - 1)), m = l - c / 2;
        var (r, g, b) = h switch { < 60 => (c, x, 0d), < 120 => (x, c, 0d), < 180 => (0d, c, x), < 240 => (0d, x, c), < 300 => (x, 0d, c), _ => (c, 0d, x) };
        return Color.FromRgb((byte)Math.Round((r + m) * 255), (byte)Math.Round((g + m) * 255), (byte)Math.Round((b + m) * 255));
    }

    private void FromPhoto()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "Images|*.jpg;*.jpeg;*.png;*.webp;*.bmp;*.gif" };
        ProfileDialogs.Quiet(dialog);
        if (dialog.ShowDialog() != true) return;
        byte[] pixels;
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.UriSource = new Uri(dialog.FileName);
            image.DecodePixelWidth = 64;
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.EndInit();
            var bgra = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
            pixels = new byte[bgra.PixelWidth * bgra.PixelHeight * 4];
            bgra.CopyPixels(pixels, bgra.PixelWidth * 4, 0);
        }
        catch
        {
            _refusal.Text = "Cette image n'a pas pu être lue.";
            _refusal.Visibility = Visibility.Visible;
            return;
        }
        var (page, ink, accent) = LookColors.FromPhoto(pixels, _dark);
        _refusal.Visibility = Visibility.Collapsed;
        LookTweaks.SetDraft(Mode, "page", LookColors.Hex(page));
        LookTweaks.SetDraft(Mode, "ink", LookColors.Hex(ink));
        LookTweaks.SetDraft(Mode, "accent", LookColors.Hex(accent));
        Rebuild();
    }

    private void BuildFonts()
    {
        _body.Children.Add(Group("Titres"));
        var origin = RedesignTheme.OriginDisplayFont(_section);
        Current.TryGetValue("titleFont", out var chosen);
        var title = _section == RedesignTheme.Section.Recettes ? "Recettes" : SectionName;
        foreach (var (key, name, family) in LookTweaks.Fonts)
        {
            var isOrigin = origin.Contains("#" + name, StringComparison.OrdinalIgnoreCase);
            var on = chosen == key || (chosen is null && isOrigin);
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(new TextBlock { Text = title, FontFamily = new FontFamily(family), FontSize = key is "Caveat" or "Cormorant" ? 26 : 21, VerticalAlignment = VerticalAlignment.Center });
            var note = new TextBlock { Text = on ? "✓" : isOrigin ? "origine" : name, FontSize = 12, Foreground = new SolidColorBrush(on ? Purple : Muted), VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(note, 1);
            row.Children.Add(note);
            var card = Choice(row, on);
            var pick = key;
            card.MouseLeftButtonUp += (_, _) => SetValue("titleFont", isOrigin ? null : pick);
            _body.Children.Add(card);
        }
        _body.Children.Add(Group("Texte"));
        _body.Children.Add(Small("La taille du texte se règle dans l'onglet Taille.", 18));
    }

    private void BuildShapes()
    {
        _body.Children.Add(Group("Boutons et puces"));
        Current.TryGetValue("buttonShape", out var shape);
        shape ??= "pill";
        var accent = new SolidColorBrush(ColorOf("accent"));
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(18, 4, 18, 0) };
        foreach (var (key, label, radius) in new[] { ("pill", "Pilule", 15.0), ("round", "Arrondis", 8.0), ("square", "Carrés", 2.0) })
        {
            var on = shape == key;
            var cell = new StackPanel { Margin = new Thickness(0, 0, 14, 0), Cursor = Cursors.Hand };
            cell.Children.Add(new Border
            {
                Width = 80, Height = 30, CornerRadius = new CornerRadius(radius), Background = accent,
                BorderBrush = new SolidColorBrush(on ? Purple : Colors.Transparent), BorderThickness = new Thickness(on ? 2.5 : 0),
            });
            cell.Children.Add(new TextBlock { Text = label, FontSize = 12.5, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 0), Foreground = new SolidColorBrush(on ? PurpleInk : Muted) });
            var pick = key;
            cell.MouseLeftButtonUp += (_, _) => SetValue("buttonShape", pick == "pill" ? null : pick);
            row.Children.Add(cell);
        }
        _body.Children.Add(row);

        _body.Children.Add(Group("Coins des cartes"));
        var corners = Current.TryGetValue("cardRadius", out var cr) && int.TryParse(cr, out var n) ? n : 14;
        _body.Children.Add(SliderRow(0, 24, corners, 1, v => $"{v:0} px", v => SetValue("cardRadius", Math.Abs(v - 14) < 0.5 ? null : ((int)Math.Round(v)).ToString(CultureInfo.InvariantCulture))));

        _body.Children.Add(Group("Opacité de la page"));
        _body.Children.Add(Small("Moins opaque : le bureau se voit derrière la page. Les cartes suivent, un peu plus opaques.", 18));
        var opacity = LookTweaks.PageOpacity(_section.ToString(), _dark) ?? LookTweaks.OriginPageOpacity;
        _body.Children.Add(SliderRow(LookTweaks.MinPageOpacity, 1, opacity, 0.02, v => $"{v * 100:0} %",
            v => SetValue("pageOpacity", Math.Abs(v - LookTweaks.OriginPageOpacity) < 0.005 ? null : Math.Round(v, 2).ToString(CultureInfo.InvariantCulture))));
    }

    private void BuildSize()
    {
        _body.Children.Add(Group("Taille du texte"));
        _body.Children.Add(Small("Toute la section un peu plus grande ou plus petite.", 18));
        var scale = LookTweaks.Scale(_section.ToString(), _dark);
        _body.Children.Add(SliderRow(0.9, 1.3, scale, 0.05, v => $"{v * 100:0} %",
            v => SetValue("textScale", Math.Abs(v - 1) < 0.001 ? null : Math.Round(v, 2).ToString(CultureInfo.InvariantCulture))));
    }

    // ---- small parts

    private FrameworkElement SliderRow(double min, double max, double value, double step, Func<double, string> label, Action<double> commit)
    {
        var grid = new Grid { Margin = new Thickness(18, 6, 18, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(64) });
        var slider = new Slider { Minimum = min, Maximum = max, Value = value, TickFrequency = step, IsSnapToTickEnabled = true, VerticalAlignment = VerticalAlignment.Center };
        var text = new TextBlock { Text = label(value), FontSize = 14, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        slider.ValueChanged += (_, e) => text.Text = label(e.NewValue);
        // Applied when the thumb is let go (a rebuild of the whole section at each tick would be slow).
        slider.PreviewMouseLeftButtonUp += (_, _) => commit(slider.Value);
        slider.KeyUp += (_, _) => commit(slider.Value);
        grid.Children.Add(slider);
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        return grid;
    }

    private Border Choice(UIElement content, bool on) => new()
    {
        Margin = new Thickness(18, 0, 18, 8), Padding = new Thickness(14, 9, 14, 9), CornerRadius = new CornerRadius(12), Cursor = Cursors.Hand,
        BorderBrush = new SolidColorBrush(on ? Purple : Line), BorderThickness = new Thickness(on ? 2 : 1),
        Background = on ? new SolidColorBrush(Color.FromRgb(0xF7, 0xF4, 0xFF)) : Brushes.White, Child = content,
    };

    private static TextBlock Group(string text) => new()
    {
        Text = text.ToUpperInvariant(), FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(Muted),
        Margin = new Thickness(18, 14, 18, 6),
    };

    private static TextBlock Small(string text, double left = 0) => new()
    {
        Text = text, FontSize = 12, Foreground = new SolidColorBrush(Muted), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(left, 0, left, 0),
    };

    private static Border PanelButton(string text, bool primary, Action onClick)
    {
        var b = new Border
        {
            CornerRadius = new CornerRadius(10), Padding = new Thickness(10), Cursor = Cursors.Hand,
            Background = primary ? new SolidColorBrush(Purple) : Brushes.White,
            BorderBrush = new SolidColorBrush(Line), BorderThickness = new Thickness(primary ? 0 : 1),
            Child = new TextBlock { Text = text, FontSize = 14, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, Foreground = primary ? Brushes.White : new SolidColorBrush(Muted) },
        };
        b.MouseLeftButtonUp += (_, _) => onClick();
        return b;
    }
}

/// <summary>Edit mode: the dashed outline around what is under the mouse (what a click would set).</summary>
public sealed class LookHoverAdorner : System.Windows.Documents.Adorner
{
    private static readonly Pen Dash = CreatePen(false);
    private static readonly Pen Solid = CreatePen(true);
    private readonly bool _selected;

    /// <param name="selected">The element « Cet élément » is setting: a solid outline (else the dashed hover one).</param>
    public LookHoverAdorner(UIElement target, bool selected = false) : base(target)
    {
        IsHitTestVisible = false;
        _selected = selected;
    }

    private static Pen CreatePen(bool solid)
    {
        var pen = solid
            ? new Pen(new SolidColorBrush(Color.FromRgb(0x6D, 0x4A, 0xFF)), 2)
            : new Pen(new SolidColorBrush(Color.FromArgb(0xC0, 0x6D, 0x4A, 0xFF)), 1.5) { DashStyle = new DashStyle(new double[] { 3, 2 }, 0) };
        pen.Freeze();
        return pen;
    }

    protected override void OnRender(DrawingContext dc)
    {
        var size = AdornedElement.RenderSize;
        var gap = _selected ? 5 : 4;
        dc.DrawRoundedRectangle(null, _selected ? Solid : Dash, new Rect(-gap, -gap, size.Width + 2 * gap, size.Height + 2 * gap), 7, 7);
    }

    /// <summary>The button, title, tab or chip <paramref name="source"/> is in (SPEC §7.1), or null.</summary>
    public static (FrameworkElement Element, string Kind, string Label)? FindElement(DependencyObject? source, DependencyObject stop)
    {
        for (var d = source; d is not null && d != stop; d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            if (d is FrameworkElement fe && LookElements.Identify(fe) is { } id) return (fe, id.Kind, id.Label);
        return null;
    }

    /// <summary>What a click on <paramref name="source"/> would set: the closest button (main colour), title (font) or
    /// card (shapes) above it, with the tab that controls it; null when nothing particular.</summary>
    public static (FrameworkElement Element, string Tab)? Classify(DependencyObject? source, DependencyObject stop)
    {
        for (var d = source; d is not null && d != stop; d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
        {
            switch (d)
            {
                case ButtonBase b:
                    return (b, "Couleurs");
                case TextBlock t when t.TryFindResource("Rd.Font.Display") is FontFamily display && t.FontFamily.Source == display.Source:
                    return (t, "Écriture");
                case Border { CornerRadius.TopLeft: > 4, Background: SolidColorBrush { Color.A: > 0 } } card when card.ActualHeight > 60:
                    return (card, "Formes");
            }
        }
        return null;
    }
}
