using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AkashicRecords.App.Sync;
using AkashicRecords.Sync;

namespace AkashicRecords.App.Views;

// « Fichiers supprimés » of the Serveur window: the files deleted in the apps that the hub still keeps before removing
// them for good (the hub's BlobCleaner / DeletedFiles). Small previews to go through them, a click shows one large
// (zoom, arrows to step), and « Récupérer » puts pictures back in the Archives, album « Récupérées »: a picture with
// no row has no place in Akashic. Nothing is deleted from here.
public sealed class DeletedFilesWindow : Window
{
    private const double Tile = 150;
    private readonly HubClient _hub;
    private List<HubDeletedFile> _all = new();
    private readonly HashSet<string> _selected = new(StringComparer.Ordinal);
    private bool _imagesOnly = true;
    private int _index = -1; // the file shown large; -1: the previews
    private string? _error;

    private readonly Grid _root = new();
    private readonly TextBlock _summary = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12 };
    private readonly Button _recoverSelected;
    private readonly ZoomableImage _image = new() { Margin = new Thickness(16) };
    private readonly TextBlock _caption = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 12, 0), TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 520 };

    private static readonly Dictionary<string, BitmapImage?> Thumbs = new(StringComparer.Ordinal);
    private static readonly SemaphoreSlim Fetching = new(4);
    private static readonly string Cache = Path.Combine(Path.GetTempPath(), "akashic-deleted");

    public DeletedFilesWindow()
    {
        var s = SyncService.Instance.Settings;
        _hub = new HubClient(s.HubUrl, s.Token);
        Title = "Fichiers supprimés";
        Background = Brush("AppBgBrush");
        Foreground = Brush("TextBrush");
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Width = SystemParameters.WorkArea.Width * 0.8;
        Height = SystemParameters.WorkArea.Height * 0.85;
        _summary.Foreground = Brush("TextMutedBrush");
        _caption.Foreground = Brush("TextBrush");
        _recoverSelected = MakeButton("Récupérer la sélection", async () => await RecoverAsync(_selected.ToList()), primary: true);
        Content = _root;
        PreviewKeyDown += (_, e) =>
        {
            if (_index >= 0)
            {
                switch (e.Key)
                {
                    case Key.Left: Step(-1); e.Handled = true; break;
                    case Key.Right: Step(1); e.Handled = true; break;
                    case Key.Escape: ShowGrid(); e.Handled = true; break;
                }
            }
            else if (e.Key == Key.Escape) { Close(); e.Handled = true; }
        };
        Closed += (_, _) => _hub.Dispose();
        Loaded += async (_, _) => await LoadAsync();
        ShowGrid();
    }

    private List<HubDeletedFile> Shown => _all.Where(f => !_imagesOnly || f.Kind == "image").ToList();

    private async Task LoadAsync()
    {
        _error = null;
        try { _all = await _hub.DeletedFilesAsync(); }
        catch (Exception e) { _error = "Serveur injoignable ou pas à jour : " + e.Message; }
        _selected.IntersectWith(_all.Select(f => f.Hash));
        if (_index >= 0) ShowLarge(Math.Min(_index, Shown.Count - 1)); else ShowGrid();
    }

    // ------------------------------------------------------------------ the previews

    private void ShowGrid()
    {
        _index = -1;
        _image.Source = null;
        _root.Children.Clear();
        _root.RowDefinitions.Clear();
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var shown = Shown;
        var head = new StackPanel { Margin = new Thickness(20, 16, 20, 10) };
        head.Children.Add(new TextBlock { Text = "Fichiers supprimés sur le serveur", FontSize = 18, FontWeight = FontWeights.SemiBold });
        var images = _all.Count(f => f.Kind == "image");
        _summary.Text = _error ?? (_all.Count == 0
            ? "Aucun fichier supprimé en attente."
            : $"{_all.Count} fichiers ({ServerWindow.Size(_all.Sum(f => f.Size))}), dont {images} images. Chacun est effacé pour de bon à la date indiquée. "
              + "Une image récupérée redevient une photo des Archives, dans l'album « Récupérées » (sur tous les appareils, à la prochaine synchro).");
        head.Children.Add(_summary);

        var bar = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        var filter = new CheckBox { Content = "Images seulement", IsChecked = _imagesOnly, Foreground = Brush("TextBrush"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };
        filter.Click += (_, _) => { _imagesOnly = filter.IsChecked == true; ShowGrid(); };
        bar.Children.Add(filter);
        var recoverable = shown.Where(f => f.Kind == "image").ToList();
        var all = MakeButton(_selected.Count > 0 && recoverable.All(f => _selected.Contains(f.Hash)) ? "Tout désélectionner" : "Tout sélectionner", () =>
        {
            if (recoverable.All(f => _selected.Contains(f.Hash))) _selected.Clear();
            else _selected.UnionWith(recoverable.Select(f => f.Hash));
            ShowGrid();
        });
        all.IsEnabled = recoverable.Count > 0;
        bar.Children.Add(all);
        bar.Children.Add(new Border { Width = 8 });
        _recoverSelected.Content = _selected.Count > 0 ? $"Récupérer la sélection ({_selected.Count}) dans Archives" : "Récupérer la sélection dans Archives";
        _recoverSelected.IsEnabled = _selected.Count > 0;
        bar.Children.Add(_recoverSelected);
        bar.Children.Add(new Border { Width = 8 });
        bar.Children.Add(MakeButton("↻ Actualiser", async () => await LoadAsync()));
        head.Children.Add(bar);
        _root.Children.Add(head);

        var wrap = new WrapPanel { Margin = new Thickness(14, 0, 14, 14) };
        for (var i = 0; i < shown.Count; i++) wrap.Children.Add(TileOf(shown[i], i));
        if (shown.Count == 0 && _all.Count > 0)
            wrap.Children.Add(new TextBlock { Text = "Aucune image : décoche « Images seulement » pour voir les autres fichiers.", Foreground = Brush("TextMutedBrush"), Margin = new Thickness(6) });
        var scroll = new ScrollViewer { Content = wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Grid.SetRow(scroll, 1);
        _root.Children.Add(scroll);
    }

    private FrameworkElement TileOf(HubDeletedFile f, int index)
    {
        var panel = new StackPanel { Width = Tile, Margin = new Thickness(6) };
        var box = new Border
        {
            Width = Tile, Height = Tile, CornerRadius = new CornerRadius(6), ClipToBounds = true, Cursor = Cursors.Hand,
            Background = Brush("SurfaceFaintBrush"), BorderThickness = new Thickness(2),
            BorderBrush = _selected.Contains(f.Hash) ? Brush("AccentBrush") : Brushes.Transparent,
            ToolTip = (f.Path ?? f.Name) + "\nUn clic pour la voir en grand",
        };
        box.Child = new TextBlock { Text = f.Kind switch { "image" => "🖼", "music" => "🎵", "book" => "📖", "video" => "🎬", "document" => "📄", _ => "🧩" },
            FontSize = 30, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Foreground = Brush("TextMutedBrush") };
        box.MouseLeftButtonUp += (_, _) => ShowLarge(index);
        if (f.Kind is "image" or "unknown") _ = LoadThumbAsync(f.Hash, box);
        panel.Children.Add(box);

        var line = new DockPanel { Margin = new Thickness(0, 4, 0, 0) };
        if (f.Kind == "image")
        {
            var check = new CheckBox { IsChecked = _selected.Contains(f.Hash), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0), ToolTip = "Sélectionner pour la récupérer" };
            check.Click += (_, _) =>
            {
                if (check.IsChecked == true) _selected.Add(f.Hash); else _selected.Remove(f.Hash);
                box.BorderBrush = check.IsChecked == true ? Brush("AccentBrush") : Brushes.Transparent;
                _recoverSelected.Content = _selected.Count > 0 ? $"Récupérer la sélection ({_selected.Count}) dans Archives" : "Récupérer la sélection dans Archives";
                _recoverSelected.IsEnabled = _selected.Count > 0;
            };
            line.Children.Add(check);
        }
        line.Children.Add(new TextBlock { Text = f.Name, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
        panel.Children.Add(line);
        panel.Children.Add(new TextBlock { Text = $"{ServerWindow.Size(f.Size)} · effacé le {Day(f.GoesAt)}", FontSize = 11, Foreground = Brush("TextMutedBrush") });
        return panel;
    }

    private async Task LoadThumbAsync(string hash, Border box)
    {
        var image = await ThumbAsync(hash);
        if (image is not null) box.Child = new Image { Source = image, Stretch = Stretch.UniformToFill };
    }

    private async Task<BitmapImage?> ThumbAsync(string hash)
    {
        if (Thumbs.TryGetValue(hash, out var known)) return known;
        await Fetching.WaitAsync();
        try
        {
            if (Thumbs.TryGetValue(hash, out known)) return known;
            var bytes = await _hub.ThumbAsync(hash);
            var image = bytes is null ? null : Decode(new MemoryStream(bytes), 300);
            Thumbs[hash] = image;
            return image;
        }
        catch (Exception) { return null; } // out of reach: tried again next time
        finally { Fetching.Release(); }
    }

    // ------------------------------------------------------------------ one file, large

    private void ShowLarge(int index)
    {
        var shown = Shown;
        if (index < 0 || index >= shown.Count) { ShowGrid(); return; }
        _index = index;
        var f = shown[index];
        _root.Children.Clear();
        _root.RowDefinitions.Clear();
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.Children.Add(_image);

        var bar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 14) };
        var previous = MakeButton("‹  Précédente", () => Step(-1));
        previous.IsEnabled = index > 0;
        var next = MakeButton("Suivante  ›", () => Step(1));
        next.IsEnabled = index < shown.Count - 1;
        bar.Children.Add(MakeButton("‹ Vignettes", ShowGrid));
        bar.Children.Add(new Border { Width = 16 });
        bar.Children.Add(previous);
        bar.Children.Add(new TextBlock { Text = $"{index + 1} / {shown.Count}", Foreground = Brush("TextMutedBrush"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 12, 0) });
        bar.Children.Add(next);
        _caption.Text = $"{f.Name}  ·  {ServerWindow.Size(f.Size)}  ·  effacé le {Day(f.GoesAt)}";
        _caption.ToolTip = f.Path;
        bar.Children.Add(_caption);
        if (f.Kind == "image") bar.Children.Add(MakeButton("Récupérer dans Archives", async () => await RecoverAsync(new List<string> { f.Hash }), primary: true));
        Grid.SetRow(bar, 1);
        _root.Children.Add(bar);

        _image.Source = Thumbs.GetValueOrDefault(f.Hash);
        _ = LoadLargeAsync(f, index);
    }

    // The preview at once, then the original (fetched once into a temporary folder) when this PC can read it.
    private async Task LoadLargeAsync(HubDeletedFile f, int index)
    {
        var thumb = await ThumbAsync(f.Hash);
        if (_index != index) return;
        if (_image.Source is null) _image.Source = thumb;
        if (f.Kind != "image") return;
        try
        {
            var file = Path.Combine(Cache, f.Hash);
            if (!File.Exists(file) && !await _hub.DownloadFileAsync(f.Hash, file)) return;
            var full = await Task.Run(() => { using var s = File.OpenRead(file); return Decode(s, 0); });
            if (_index == index && full is not null) _image.ReplaceSource(full);
        }
        catch (Exception) { } // HEIC without the codec, hub out of reach…: the preview stays
    }

    private void Step(int by)
    {
        var target = _index + by;
        if (target >= 0 && target < Shown.Count) ShowLarge(target);
    }

    // ------------------------------------------------------------------ taking back

    private async Task RecoverAsync(List<string> hashes)
    {
        if (hashes.Count == 0) return;
        string message;
        try
        {
            var done = await _hub.RecoverDeletedAsync(hashes);
            message = done.Recovered == 0 ? "Rien n'a été récupéré."
                : done.Recovered == 1 ? $"La photo est de retour dans Archives › {done.Album}."
                : $"{done.Recovered} photos sont de retour dans Archives › {done.Album}.";
            if (done.Recovered > 0) message += " Elles arrivent sur chaque appareil à sa prochaine synchro.";
            if (done.Skipped.Count > 0) message += "\n\nPas récupérés :\n" + string.Join("\n", done.Skipped.Take(10)) + (done.Skipped.Count > 10 ? "\n…" : "");
            _selected.ExceptWith(hashes);
            _ = SyncService.Instance.RunAsync();
        }
        catch (Exception e)
        {
            message = "Échec : " + e.Message;
        }
        MessageBox.Show(this, message, "Récupérer");
        await LoadAsync();
    }

    // ------------------------------------------------------------------ helpers

    private static BitmapImage? Decode(Stream stream, int width)
    {
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            if (width > 0) bmp.DecodePixelWidth = width;
            bmp.StreamSource = stream;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch (Exception) { return null; }
    }

    private static string Day(string iso) => DateTimeOffset.TryParse(iso, out var d) ? d.ToLocalTime().ToString("dd/MM") : "?";

    private static Brush Brush(string key) => (Brush)Application.Current.FindResource(key);

    private static Button MakeButton(string text, Action onClick, bool primary = false)
    {
        var button = new Button
        {
            Content = text,
            Padding = new Thickness(14, 6, 14, 6),
            Cursor = Cursors.Hand,
            Style = Application.Current.TryFindResource(primary ? "PrimaryButtonStyle" : "SecondaryButtonStyle") as Style,
        };
        button.Click += (_, _) => onClick();
        return button;
    }
}
