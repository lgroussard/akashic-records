using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AkashicRecords.Domain;
using AkashicRecords.Infrastructure.Configuration;
using AkashicRecords.Infrastructure.Persistence;
using Microsoft.Win32;

namespace AkashicRecords.App.Views;

/// <summary>
/// « Styles », in a profile slot only (settings): each style is a name to type in the Qwen edit sentence, the words
/// sent in its place, words added after, and add-on files with their strengths (stored encrypted, media\styles\...,
/// synced through the hub like the other media). Used by ComfyUi.RunAsync (see StyleMatch).
/// </summary>
public sealed class StylesWindow : Window
{
    private readonly StyleRepository _repo = new(new SqliteConnectionFactory());
    private readonly MediaStorage _media = new();
    private readonly StackPanel _list = new();
    private readonly StackPanel _editor = new() { Margin = new Thickness(20, 0, 0, 0) };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0), FontSize = 12 };
    private List<ImageStyle> _styles = new();
    private ImageStyle? _open;
    private bool _busy;

    public static void Open(Window owner)
    {
        if (!AppPaths.InSlot) return;
        new StylesWindow { Owner = owner, Topmost = owner.Topmost }.ShowDialog();
    }

    private StylesWindow()
    {
        Title = "Styles";
        Width = 820;
        Height = 600;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Background = Brush("AppBgBrush");
        Foreground = Brush("TextBrush");
        _status.Foreground = Brush("TextMutedBrush");

        var add = new Button { Content = "Ajouter", Style = Pill("SecondaryPillButtonStyle"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 10, 0, 0) };
        add.Click += (_, _) => AddStyle();

        var left = new DockPanel { Width = 240 };
        var heading = new TextBlock { Text = "Styles", FontSize = 18, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) };
        var hint = new TextBlock
        {
            Text = "Tape le nom d'un style dans la phrase d'une modification Qwen : ses fichiers sont chargés pour cette image.",
            TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = Brush("TextMutedBrush"), Margin = new Thickness(0, 0, 0, 10),
        };
        DockPanel.SetDock(heading, Dock.Top);
        DockPanel.SetDock(hint, Dock.Top);
        DockPanel.SetDock(add, Dock.Bottom);
        left.Children.Add(heading);
        left.Children.Add(hint);
        left.Children.Add(add);
        left.Children.Add(new ScrollViewer { Content = _list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });

        var right = new ScrollViewer { Content = _editor, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var root = new DockPanel { Margin = new Thickness(20) };
        DockPanel.SetDock(left, Dock.Left);
        root.Children.Add(left);
        root.Children.Add(right);
        Content = root;

        Reload(null);
    }

    private void Reload(int? openId)
    {
        _styles = _repo.GetAll().ToList();
        _open = openId is { } id ? _styles.FirstOrDefault(s => s.Id == id) : _styles.FirstOrDefault();
        ShowList();
        ShowEditor();
    }

    private void ShowList()
    {
        _list.Children.Clear();
        foreach (var style in _styles)
        {
            var size = style.Layers.Count == 1 ? "1 fichier" : $"{style.Layers.Count} fichiers";
            var row = new Border
            {
                BorderBrush = Brush("AppBorderBrush"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 0, 0, 6), Cursor = System.Windows.Input.Cursors.Hand,
                Background = style == _open ? Brush("AccentSoftBrush") : Brushes.Transparent,
                Child = new StackPanel
                {
                    Children =
                    {
                        new TextBlock { Text = style.Name, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Brush("TextBrush") },
                        new TextBlock { Text = size, FontSize = 12, Foreground = Brush("TextMutedBrush") },
                    },
                },
            };
            var picked = style;
            row.MouseLeftButtonUp += (_, _) => { if (!_busy) { _open = picked; ShowList(); ShowEditor(); } };
            _list.Children.Add(row);
        }
        if (_styles.Count == 0)
            _list.Children.Add(new TextBlock { Text = "Aucun style pour l'instant.", FontSize = 12, Foreground = Brush("TextMutedBrush") });
    }

    private void ShowEditor()
    {
        _editor.Children.Clear();
        if (_open is not { } style) return;

        var name = Field(style.Name);
        var trigger = Field(style.Trigger);
        var words = Field(style.Words);
        words.TextWrapping = TextWrapping.Wrap;
        words.AcceptsReturn = false;
        _editor.Children.Add(Label("Nom à taper"));
        _editor.Children.Add(name);
        _editor.Children.Add(Label("Remplacé par"));
        _editor.Children.Add(trigger);
        _editor.Children.Add(Label("Mots ajoutés (facultatif)"));
        _editor.Children.Add(words);

        _editor.Children.Add(Label("Fichiers"));
        var strengths = new List<TextBox>();
        foreach (var layer in style.Layers)
        {
            var strength = new TextBox
            {
                Text = Math.Round(layer.Strength * 100).ToString(CultureInfo.InvariantCulture), Width = 56, Padding = new Thickness(6, 4, 6, 4),
                HorizontalContentAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
            };
            strengths.Add(strength);
            var remove = new Button { Content = "Retirer", Style = Pill("SecondaryPillButtonStyle"), Margin = new Thickness(8, 0, 0, 0) };
            var gone = layer;
            remove.Click += (_, _) => RemoveLayer(style, gone);
            var line = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            DockPanel.SetDock(remove, Dock.Right);
            var percent = new TextBlock { Text = " %", VerticalAlignment = VerticalAlignment.Center, Foreground = Brush("TextMutedBrush") };
            DockPanel.SetDock(percent, Dock.Right);
            DockPanel.SetDock(strength, Dock.Right);
            line.Children.Add(remove);
            line.Children.Add(percent);
            line.Children.Add(strength);
            line.Children.Add(new TextBlock { Text = layer.Label, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = Brush("TextBrush") });
            _editor.Children.Add(line);
        }
        if (style.Layers.Count == 0)
            _editor.Children.Add(new TextBlock { Text = "Aucun fichier : importe un fichier .safetensors.", FontSize = 12, Foreground = Brush("TextMutedBrush"), Margin = new Thickness(0, 0, 0, 6) });

        var import = new Button { Content = "Importer un fichier…", Style = Pill("SecondaryPillButtonStyle"), Margin = new Thickness(0, 0, 8, 0) };
        var save = new Button { Content = "Enregistrer", Style = Pill("PrimaryPillButtonStyle"), Margin = new Thickness(0, 0, 8, 0) };
        var delete = new Button { Content = "Supprimer le style…", Style = Pill("SecondaryPillButtonStyle") };
        save.Click += (_, _) => Save(style, name.Text, trigger.Text, words.Text, strengths);
        import.Click += async (_, _) => await ImportAsync(style, name.Text, trigger.Text, words.Text, strengths);
        delete.Click += (_, _) => DeleteStyle(style);
        _editor.Children.Add(new WrapPanel { Margin = new Thickness(0, 10, 0, 0), Children = { save, import, delete } });
        _editor.Children.Add(_status);
    }

    private void AddStyle()
    {
        if (_busy) return;
        var now = DateTime.UtcNow;
        var style = new ImageStyle { Name = "Nouveau style", CreatedAt = now, UpdatedAt = now };
        style.Id = _repo.Add(style);
        Changed();
        Reload(style.Id);
        _status.Text = "Choisis un nom, puis importe ses fichiers.";
    }

    // Reads the fields into the style; false (and says why) when they are not valid.
    private bool Take(ImageStyle style, string name, string trigger, string words, List<TextBox> strengths)
    {
        name = name.Trim();
        if (name.Length == 0 || !name.Any(char.IsLetterOrDigit)) { _status.Text = "Donne un nom au style."; return false; }
        if (_styles.Any(s => s.Id != style.Id && string.Equals(s.Name.Trim(), name, StringComparison.OrdinalIgnoreCase)))
        { _status.Text = "Un autre style porte déjà ce nom."; return false; }
        var layers = new List<StyleLayer>();
        for (var i = 0; i < style.Layers.Count; i++)
        {
            var text = i < strengths.Count ? strengths[i].Text.Trim().TrimEnd('%').Trim() : "100";
            if (!double.TryParse(text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var percent) || percent < 0 || percent > 200)
            { _status.Text = "Force d'un fichier : un nombre entre 0 et 200 (%)."; return false; }
            layers.Add(style.Layers[i] with { Strength = Math.Round(percent / 100, 3) });
        }
        style.Name = name;
        style.Trigger = trigger.Trim();
        style.Words = words.Trim();
        style.Layers = layers;
        style.UpdatedAt = DateTime.UtcNow;
        return true;
    }

    private void Save(ImageStyle style, string name, string trigger, string words, List<TextBox> strengths)
    {
        if (_busy || !Take(style, name, trigger, words, strengths)) return;
        _repo.Update(style);
        Changed();
        Reload(style.Id);
        _status.Text = "Enregistré.";
    }

    private async Task ImportAsync(ImageStyle style, string name, string trigger, string words, List<TextBox> strengths)
    {
        if (_busy || !Take(style, name, trigger, words, strengths)) return;
        var dialog = new OpenFileDialog { Filter = "Fichiers d'ajout (*.safetensors)|*.safetensors", Multiselect = true, Title = "Importer des fichiers" };
        ProfileDialogs.Quiet(dialog);
        if (dialog.ShowDialog(this) != true) return;
        _busy = true;
        _status.Text = "Import en cours (chiffrement)…";
        try
        {
            foreach (var file in dialog.FileNames)
            {
                var stored = await Task.Run(() => _media.ImportStyleFile(file));
                style.Layers.Add(new StyleLayer(stored, 1.0, Path.GetFileName(file)));
                style.UpdatedAt = DateTime.UtcNow;
                _repo.Update(style);
            }
            Changed();
            Reload(style.Id);
            _status.Text = "Importé. Le fichier d'origine est resté où il était : supprime-le toi-même si tu n'en veux plus en clair.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            _status.Text = "Import impossible : " + ex.Message;
        }
        finally { _busy = false; }
    }

    private void RemoveLayer(ImageStyle style, StyleLayer layer)
    {
        if (_busy) return;
        if (MessageBox.Show(this, $"Retirer « {layer.Label} » de ce style ? Le fichier est supprimé du profil.", "Styles",
                MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        style.Layers.Remove(layer);
        style.UpdatedAt = DateTime.UtcNow;
        _repo.Update(style);
        TryDelete(layer.Path);
        Changed();
        Reload(style.Id);
    }

    private void DeleteStyle(ImageStyle style)
    {
        if (_busy) return;
        if (MessageBox.Show(this, $"Supprimer le style « {style.Name} » et ses {style.Layers.Count} fichier(s) ? C'est définitif.", "Styles",
                MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK) return;
        foreach (var layer in style.Layers) TryDelete(layer.Path);
        _repo.Delete(style.Id);
        Changed();
        Reload(null);
    }

    private static void TryDelete(string path)
    {
        try { MediaStorage.DeleteFile(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private static void Changed() => Sync.SyncService.Instance.NotifyLocalChange();

    private TextBox Field(string text) => new() { Text = text, Padding = new Thickness(8, 6, 8, 6), Margin = new Thickness(0, 0, 0, 10) };

    private TextBlock Label(string text) => new() { Text = text, FontSize = 12, Foreground = Brush("TextMutedBrush"), Margin = new Thickness(0, 0, 0, 3) };

    private static Brush Brush(string key) => (Brush)Application.Current.FindResource(key);
    private static Style Pill(string key) => (Style)Application.Current.FindResource(key);
}
