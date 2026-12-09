using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using AkashicRecords.App.Themes;

namespace AkashicRecords.App.Views;

/// <summary>
/// « Personnalisation »: choosing an icon for a section or a button (docs/look-tweaks/SPEC.md §7.2–7.3, mockup
/// Personnalisation-v2): the app's icons, an emoji, or the user's own picture; a preview in the PC header and the phone
/// bar. <see cref="Value"/> once kept; <see cref="Reset"/> = back to the origin icon.
/// </summary>
public sealed class LookIconPicker : Window
{
    private static readonly Color Purple = Color.FromRgb(0x6D, 0x4A, 0xFF);
    private static readonly Color PurpleInk = Color.FromRgb(0x4A, 0x2F, 0xD0);
    private static readonly Color PurpleSoft = Color.FromRgb(0xEF, 0xEA, 0xFF);
    private static readonly Color Ink = Color.FromRgb(0x1E, 0x18, 0x38);
    private static readonly Color Muted = Color.FromRgb(0x5F, 0x58, 0x80);
    private static readonly Color Line = Color.FromRgb(0xE6, 0xE1, 0xF7);

    private static readonly string[] Emoji = { "🍋", "🌿", "🍲", "📖", "🎵", "📷", "❤️", "⭐", "🏠", "☕", "🎨", "📅", "💶", "🗂️", "🎬", "✨" };

    private readonly string _label;
    private string _tab;
    private string? _choice;
    private readonly StackPanel _tabs = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(16, 8, 16, 6) };
    private readonly StackPanel _body = new() { Margin = new Thickness(20, 4, 20, 8) };
    private readonly StackPanel _preview = new();
    private readonly TextBlock _error = new() { Foreground = new SolidColorBrush(Color.FromRgb(0xB4, 0x23, 0x18)), FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 6, 0, 0) };

    public string? Value { get; private set; }
    public bool Reset { get; private set; }

    public LookIconPicker(string kicker, string title, string? current, string previewLabel)
    {
        _label = previewLabel;
        _choice = current;
        _tab = current?.StartsWith("emoji:", StringComparison.Ordinal) == true ? "emoji" : current?.StartsWith("img:", StringComparison.Ordinal) == true ? "img" : "app";
        Title = "Icône";
        Width = 580;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Background = Brushes.White;
        TextElement.SetForeground(this, new SolidColorBrush(Ink));
        TextElement.SetFontFamily(this, new FontFamily("pack://application:,,,/Fonts/#Inter, Segoe UI"));
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };

        var root = new StackPanel();
        var head = new StackPanel { Margin = new Thickness(20, 16, 20, 0) };
        head.Children.Add(new TextBlock { Text = kicker, FontSize = 12, Foreground = new SolidColorBrush(Muted) });
        head.Children.Add(new TextBlock { Text = title, FontSize = 19, FontWeight = FontWeights.Bold });
        root.Children.Add(head);
        root.Children.Add(_tabs);
        root.Children.Add(_body);

        var previewBox = new Border { Margin = new Thickness(20, 4, 20, 12), Padding = new Thickness(12), CornerRadius = new CornerRadius(12), Background = new SolidColorBrush(Color.FromRgb(0xF7, 0xF4, 0xFF)), Child = _preview };
        root.Children.Add(previewBox);

        var buttons = new Grid { Margin = new Thickness(20, 0, 20, 6) };
        buttons.ColumnDefinitions.Add(new ColumnDefinition());
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        buttons.ColumnDefinitions.Add(new ColumnDefinition());
        var cancel = Pill("Annuler", false, Close);
        var keep = Pill("Garder", true, () =>
        {
            if (_choice is null) { Close(); return; }
            Value = _choice;
            DialogResult = true;
        });
        Grid.SetColumn(keep, 2);
        buttons.Children.Add(cancel);
        buttons.Children.Add(keep);
        root.Children.Add(buttons);
        var origin = new TextBlock
        {
            Text = "Revenir à l'icône d'origine", FontSize = 13, Foreground = new SolidColorBrush(Muted), Cursor = Cursors.Hand,
            HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 16), TextDecorations = TextDecorations.Underline,
        };
        origin.MouseLeftButtonUp += (_, _) =>
        {
            Reset = true;
            DialogResult = true;
        };
        root.Children.Add(origin);
        Content = root;
        Rebuild();
    }

    private void Rebuild()
    {
        _tabs.Children.Clear();
        foreach (var (key, text) in new[] { ("app", "Icônes de l'app"), ("emoji", "Emoji"), ("img", "Ma propre image") })
        {
            var on = key == _tab;
            var t = new Border
            {
                Background = on ? new SolidColorBrush(PurpleSoft) : Brushes.Transparent, CornerRadius = new CornerRadius(8),
                Padding = new Thickness(11, 7, 11, 7), Margin = new Thickness(0, 0, 4, 0), Cursor = Cursors.Hand,
                Child = new TextBlock { Text = text, FontSize = 13.5, FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal, Foreground = new SolidColorBrush(on ? PurpleInk : Muted) },
            };
            var k = key;
            t.MouseLeftButtonUp += (_, _) => { _tab = k; _error.Visibility = Visibility.Collapsed; Rebuild(); };
            _tabs.Children.Add(t);
        }

        _body.Children.Clear();
        switch (_tab)
        {
            case "app":
                var grid = new UniformGrid8();
                foreach (var (name, label, _) in LookIcons.All)
                    grid.Children.Add(Cell(LookIcons.Build("app:" + name, new SolidColorBrush(Color.FromRgb(0x3B, 0x2F, 0x7A)), 24)!, "app:" + name, label));
                _body.Children.Add(grid);
                break;
            case "emoji":
                var emoji = new UniformGrid8();
                foreach (var e in Emoji) emoji.Children.Add(Cell(LookIcons.Build("emoji:" + e, null, 26)!, "emoji:" + e, e));
                _body.Children.Add(emoji);
                var own = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
                var field = new TextBox { FontSize = 15, Width = 140, Padding = new Thickness(6, 4, 6, 4), MaxLength = 16, VerticalContentAlignment = VerticalAlignment.Center };
                if (_choice?.StartsWith("emoji:", StringComparison.Ordinal) == true && !Emoji.Contains(_choice[6..])) field.Text = _choice[6..];
                var use = Pill("Utiliser", false, () =>
                {
                    var text = field.Text.Trim();
                    if (text.Length == 0) return;
                    _choice = "emoji:" + text;
                    Rebuild();
                });
                use.Width = 100;
                use.Margin = new Thickness(8, 0, 0, 0);
                DockPanel.SetDock(use, Dock.Right);
                own.Children.Add(new TextBlock { Text = "Ou colle un emoji (Windows + . pour la liste) :", FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0), Foreground = new SolidColorBrush(Muted) });
                var line = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
                line.Children.Add(field);
                line.Children.Add(use);
                own.Children.Add(line);
                _body.Children.Add(own);
                break;
            default:
                var row = new StackPanel { Orientation = Orientation.Horizontal };
                var current = _choice?.StartsWith("img:", StringComparison.Ordinal) == true ? LookIcons.Build(_choice, null, 52) : null;
                row.Children.Add(current ?? new Border { Width = 52, Height = 52, CornerRadius = new CornerRadius(12), Background = new SolidColorBrush(PurpleSoft) });
                var pick = new Border
                {
                    Margin = new Thickness(12, 0, 0, 0), Padding = new Thickness(12, 14, 12, 14), CornerRadius = new CornerRadius(10), Cursor = Cursors.Hand, Width = 440,
                    BorderBrush = new SolidColorBrush(Color.FromRgb(0xB7, 0xAC, 0xE6)), BorderThickness = new Thickness(1.5),
                    Child = new TextBlock { Text = "Ma propre image… (PNG ou JPEG, recadrée en carré)", FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(PurpleInk) },
                };
                pick.MouseLeftButtonUp += (_, _) => PickImage();
                row.Children.Add(pick);
                _body.Children.Add(row);
                _body.Children.Add(new TextBlock
                {
                    Text = "Gardée en couleurs. Elle suit sur le téléphone et dans la sauvegarde avec le reste de la personnalisation.",
                    FontSize = 12, Foreground = new SolidColorBrush(Muted), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0),
                });
                break;
        }
        _body.Children.Add(_error);
        BuildPreview();
    }

    private void PickImage()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "Images|*.png;*.jpg;*.jpeg;*.bmp;*.gif" };
        ProfileDialogs.Quiet(dialog);
        if (dialog.ShowDialog(this) != true) return;
        var value = LookIcons.FromFile(dialog.FileName);
        if (value is null)
        {
            _error.Text = "Cette image n'a pas pu être lue.";
            _error.Visibility = Visibility.Visible;
            return;
        }
        _error.Visibility = Visibility.Collapsed;
        _choice = value;
        Rebuild();
    }

    private Border Cell(FrameworkElement content, string value, string tip)
    {
        content.HorizontalAlignment = HorizontalAlignment.Center;
        content.VerticalAlignment = VerticalAlignment.Center;
        var on = value == _choice;
        var cell = new Border
        {
            Height = 52, Margin = new Thickness(4), CornerRadius = new CornerRadius(12), Cursor = Cursors.Hand, ToolTip = tip,
            Background = new SolidColorBrush(on ? PurpleSoft : Color.FromRgb(0xF4, 0xF2, 0xFA)),
            BorderBrush = new SolidColorBrush(on ? Purple : Colors.Transparent), BorderThickness = new Thickness(2), Child = content,
        };
        cell.MouseLeftButtonUp += (_, _) => { _choice = value; Rebuild(); };
        return cell;
    }

    /// <summary>The PC header (dark) and the phone bar (light) with the chosen icon.</summary>
    private void BuildPreview()
    {
        _preview.Children.Clear();
        _preview.Children.Add(new TextBlock { Text = "Aperçu : en-tête du PC et barre du téléphone", FontSize = 12, Foreground = new SolidColorBrush(Muted), Margin = new Thickness(0, 0, 0, 8) });
        var header = new StackPanel { Orientation = Orientation.Horizontal };
        var headerIcon = LookIcons.Build(_choice, Brushes.White, 15);
        var pill = new StackPanel { Orientation = Orientation.Horizontal };
        if (headerIcon is not null)
        {
            headerIcon.Margin = new Thickness(0, 0, 6, 0);
            headerIcon.VerticalAlignment = VerticalAlignment.Center;
            pill.Children.Add(headerIcon);
        }
        pill.Children.Add(new TextBlock { Text = _label, Foreground = Brushes.White, FontSize = 13, VerticalAlignment = VerticalAlignment.Center });
        header.Children.Add(new TextBlock { Text = "Akashic", Foreground = Brushes.White, FontWeight = FontWeights.Bold, FontSize = 13, Margin = new Thickness(0, 0, 18, 0), VerticalAlignment = VerticalAlignment.Center });
        header.Children.Add(new Border { Background = new SolidColorBrush(Color.FromRgb(0x2C, 0x2C, 0x48)), CornerRadius = new CornerRadius(7), Padding = new Thickness(10, 4, 10, 4), Child = pill });
        _preview.Children.Add(new Border { Background = new SolidColorBrush(Color.FromRgb(0x1C, 0x1C, 0x2E)), CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 8, 12, 8), Child = header });

        var bar = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        var barIcon = LookIcons.Build(_choice, new SolidColorBrush(Color.FromRgb(0x2E, 0x2F, 0x1C)), 22) ?? new Border { Width = 22, Height = 22, CornerRadius = new CornerRadius(6), Background = new SolidColorBrush(Color.FromRgb(0xD9, 0xD7, 0xC3)) };
        barIcon.HorizontalAlignment = HorizontalAlignment.Center;
        bar.Children.Add(barIcon);
        bar.Children.Add(new TextBlock { Text = _label, FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(Color.FromRgb(0x2E, 0x2F, 0x1C)), Margin = new Thickness(0, 3, 0, 0), HorizontalAlignment = HorizontalAlignment.Center });
        _preview.Children.Add(new Border { Background = new SolidColorBrush(Color.FromRgb(0xF6, 0xF4, 0xEA)), CornerRadius = new CornerRadius(10), Padding = new Thickness(0, 8, 0, 8), Margin = new Thickness(0, 10, 0, 0), Child = bar });
    }

    private static Border Pill(string text, bool primary, Action onClick)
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

    /// <summary>Eight cells a row.</summary>
    private sealed class UniformGrid8 : System.Windows.Controls.Primitives.UniformGrid
    {
        public UniformGrid8() => Columns = 8;
    }
}
