using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AkashicRecords.Infrastructure.Configuration;
using AkashicRecords.Infrastructure.Storage;
using AkashicRecords.Sync;

namespace AkashicRecords.App.Views;

/// <summary>
/// « Importer… » in a profile slot (Archives, Journaux): picks photos or journal entries of the default data root and
/// moves them here (SlotIntake). Pictures are decoded from memory only; nothing is written outside the slot except the
/// deletions.
/// </summary>
public sealed class SlotIntakeWindow : Window
{
    public enum Kind { Photos, Entries }

    private readonly SlotIntake _intake = new();
    private readonly Kind _kind;
    private readonly HashSet<int> _selected = new();
    private readonly TextBlock _status = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
    private readonly Button _confirm;
    private readonly Button _cancel;
    private readonly Button _selectAll;
    private readonly ListBox _albums = new() { Width = 220, Margin = new Thickness(0, 0, 12, 0) };
    private readonly WrapPanel _tiles = new();
    private readonly StackPanel _rows = new();
    private List<SlotIntake.PhotoChoice> _photos = new();
    private List<SlotIntake.EntryChoice> _entries = new();
    private List<int> _shownIds = new();
    private readonly Dictionary<int, CheckBox> _boxes = new();
    private int _loadGeneration;

    /// <summary>How many items were moved (0 when cancelled).</summary>
    public int Moved { get; private set; }

    /// <summary>Opens the picker; returns how many items were moved in.</summary>
    public static int Show(DependencyObject host, Kind kind)
    {
        if (!AppPaths.InSlot) return 0;
        var window = new SlotIntakeWindow(kind) { Owner = host as Window ?? Window.GetWindow(host) };
        if (!window._intake.Available)
        {
            MessageBox.Show("Rien à importer.", "Importer", MessageBoxButton.OK, MessageBoxImage.Information);
            return 0;
        }
        window.ShowDialog();
        return window.Moved;
    }

    /// <summary>The hub of the default root's pairing (its own settings file, read as it is), to send removal requests;
    /// null when not paired. The sync itself stays off.</summary>
    internal static SlotIntake.PurgeSender? NormalHub()
    {
        var settings = SyncSettings.Load(Path.Combine(AppPaths.Base, "config", "sync.json"));
        if (!settings.IsPaired) return null;
        return async (items, ct) =>
        {
            using var hub = new HubClient(settings.HubUrl, settings.Token);
            await hub.PurgeAsync(items.Select(i => (i.Entity, i.SyncId, i.Hash)).ToList(), ct);
        };
    }

    /// <summary>At slot start: removal requests left pending are sent again (silently).</summary>
    internal static async Task RetryPendingAsync()
    {
        try { await SlotIntake.RetryPendingAsync(NormalHub()); }
        catch (Exception) { } // tried again next time
    }

    private SlotIntakeWindow(Kind kind)
    {
        _kind = kind;
        Title = "Importer";
        Width = 980;
        Height = 680;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Background = Brush("AppBgBrush");
        _status.Foreground = Brush("TextMutedBrush");

        _confirm = new Button { Content = "Importer", Style = (Style)Application.Current.FindResource("PrimaryPillButtonStyle"), IsEnabled = false };
        _cancel = new Button { Content = "Annuler", Style = (Style)Application.Current.FindResource("SecondaryPillButtonStyle"), Margin = new Thickness(0, 0, 8, 0) };
        _selectAll = new Button { Content = "Tout sélectionner", Style = (Style)Application.Current.FindResource("SecondaryPillButtonStyle"), Margin = new Thickness(0, 0, 8, 0) };
        _confirm.Click += async (_, _) => await ConfirmAsync();
        _cancel.Click += (_, _) => Close();
        _selectAll.Click += (_, _) => ToggleAllShown();

        var heading = new TextBlock
        {
            Text = kind == Kind.Photos ? "Choisir des photos" : "Choisir des entrées",
            FontSize = 18, FontWeight = FontWeights.SemiBold, Foreground = Brush("TextBrush"), Margin = new Thickness(0, 0, 0, 12),
        };
        var bottom = new DockPanel { Margin = new Thickness(0, 12, 0, 0), LastChildFill = false };
        DockPanel.SetDock(_selectAll, Dock.Left);
        DockPanel.SetDock(_status, Dock.Left);
        DockPanel.SetDock(_confirm, Dock.Right);
        DockPanel.SetDock(_cancel, Dock.Right);
        bottom.Children.Add(_selectAll);
        bottom.Children.Add(_status);
        bottom.Children.Add(_confirm);
        bottom.Children.Add(_cancel);

        FrameworkElement body;
        if (kind == Kind.Photos)
        {
            _albums.Background = Brushes.Transparent;
            _albums.Foreground = Brush("TextBrush");
            _albums.BorderThickness = new Thickness(0);
            _albums.SelectionChanged += (_, _) => ShowPhotos();
            var grid = new DockPanel();
            DockPanel.SetDock(_albums, Dock.Left);
            grid.Children.Add(_albums);
            grid.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _tiles });
            body = grid;
        }
        else
        {
            body = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _rows };
        }

        var root = new DockPanel { Margin = new Thickness(20) };
        DockPanel.SetDock(heading, Dock.Top);
        DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(heading);
        root.Children.Add(bottom);
        root.Children.Add(body);
        Content = root;

        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape && _cancel.IsEnabled) { e.Handled = true; Close(); } };
        Loaded += (_, _) => Load();
    }

    private static Brush Brush(string key) => (Brush)Application.Current.FindResource(key);

    private void Load()
    {
        if (_kind == Kind.Photos)
        {
            _photos = _intake.Photos();
            var albums = _intake.Albums();
            _albums.Items.Add(new ListBoxItem { Content = $"Toutes · {_photos.Count}", Tag = (int?)null });
            var loose = _photos.Count(p => p.AlbumId is null || albums.All(a => a.Id != p.AlbumId));
            if (loose > 0) _albums.Items.Add(new ListBoxItem { Content = $"Sans album · {loose}", Tag = -1 });
            foreach (var a in albums)
                _albums.Items.Add(new ListBoxItem { Content = $"{a.Name} · {_photos.Count(p => p.AlbumId == a.Id)}", Tag = (int?)a.Id });
            _albums.SelectedIndex = 0;
        }
        else
        {
            _entries = _intake.Entries();
            foreach (var e in _entries) _rows.Children.Add(EntryRow(e));
            _shownIds = _entries.Select(e => e.Id).ToList();
            if (_entries.Count == 0) _rows.Children.Add(new TextBlock { Text = "Aucune entrée.", Foreground = Brush("TextMutedBrush") });
        }
        UpdateStatus();
    }

    // ---- Photos

    private void ShowPhotos()
    {
        var generation = ++_loadGeneration;
        _tiles.Children.Clear();
        _boxes.Clear();
        var tag = (_albums.SelectedItem as ListBoxItem)?.Tag;
        var albumIds = _albums.Items.OfType<ListBoxItem>().Select(i => i.Tag).OfType<int>().Where(i => i > 0).ToHashSet();
        var shown = tag switch
        {
            null => _photos,
            -1 => _photos.Where(p => p.AlbumId is null || !albumIds.Contains(p.AlbumId.Value)).ToList(),
            int id => _photos.Where(p => p.AlbumId == id).ToList(),
            _ => _photos,
        };
        _shownIds = shown.Select(p => p.Id).ToList();
        foreach (var p in shown) _tiles.Children.Add(PhotoTile(p, generation));
        UpdateStatus();
    }

    private FrameworkElement PhotoTile(SlotIntake.PhotoChoice photo, int generation)
    {
        var image = new Image { Width = 150, Height = 120, Stretch = Stretch.UniformToFill };
        var box = new CheckBox
        {
            IsChecked = _selected.Contains(photo.Id), Foreground = Brush("TextBrush"), Margin = new Thickness(0, 4, 0, 0),
            Content = new TextBlock { Text = TileLabel(photo), TextTrimming = TextTrimming.CharacterEllipsis, Width = 126 },
        };
        box.Checked += (_, _) => { _selected.Add(photo.Id); UpdateStatus(); };
        box.Unchecked += (_, _) => { _selected.Remove(photo.Id); UpdateStatus(); };
        _boxes[photo.Id] = box;
        var picture = new Grid { Children = { image } };
        if (AkashicRecords.Infrastructure.Persistence.MediaKinds.IsVideo(photo.ImagePath)) picture.Children.Add(VideoPosters.Badge(30));
        var frame = new Border { Width = 150, Height = 120, Background = new SolidColorBrush(Color.FromRgb(0x2A, 0x2A, 0x45)), Child = picture, ClipToBounds = true };
        frame.MouseLeftButtonUp += (_, _) => box.IsChecked = box.IsChecked != true;
        _ = LoadThumbAsync(image, photo.ImagePath, generation);
        return new StackPanel { Width = 150, Margin = new Thickness(0, 0, 10, 12), Children = { frame, box } };
    }

    private static string TileLabel(SlotIntake.PhotoChoice p)
    {
        if (!string.IsNullOrWhiteSpace(p.Title)) return p.Title;
        var date = p.TakenDate ?? p.ImportedAt;
        return DateTime.TryParse(date, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var d) ? d.ToString("d MMM yyyy", CultureInfo.CurrentCulture) : "Photo";
    }

    // Decoded from bytes in memory (never a file of this run), on a worker thread.
    private async Task LoadThumbAsync(Image target, string path, int generation)
    {
        var bitmap = await Task.Run(() =>
        {
            if (generation != _loadGeneration) return null;
            // A video: its poster frame (ffmpeg reads the default root's file itself), never the whole file in memory.
            var bytes = AkashicRecords.Infrastructure.Persistence.MediaKinds.IsVideo(path)
                ? _intake.NormalFullPath(path) is { } video ? AkashicRecords.Infrastructure.Persistence.VideoFrames.Poster(video, null, 300) : null
                : _intake.ReadNormalFile(path);
            if (bytes is null) return null;
            try
            {
                var b = new BitmapImage();
                b.BeginInit();
                b.CacheOption = BitmapCacheOption.OnLoad;
                b.DecodePixelWidth = 300;
                b.StreamSource = new MemoryStream(bytes, writable: false);
                b.EndInit();
                b.Freeze();
                return b;
            }
            catch (Exception ex) when (ex is NotSupportedException or FileFormatException or IOException or ArgumentException or InvalidOperationException or System.Runtime.InteropServices.COMException)
            {
                return null;
            }
        });
        if (bitmap is not null && generation == _loadGeneration) target.Source = bitmap;
    }

    // ---- Entries

    private FrameworkElement EntryRow(SlotIntake.EntryChoice e)
    {
        var date = DateTime.TryParse(e.EntryDate, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var d)
            ? d.ToString("dddd d MMMM yyyy", CultureInfo.CurrentCulture) : e.EntryDate;
        var what = !string.IsNullOrWhiteSpace(e.Title) ? e.Title : e.FirstLine.Length > 0 ? e.FirstLine : "(vide)";
        if (what.Length > 90) what = what[..90] + "…";
        var box = new CheckBox
        {
            Foreground = Brush("TextBrush"), Margin = new Thickness(0, 0, 0, 8),
            Content = new TextBlock
            {
                Text = $"{date} — {what}" + (e.Photos > 0 ? $"  ({e.Photos} photo{(e.Photos > 1 ? "s" : "")})" : ""),
                TextTrimming = TextTrimming.CharacterEllipsis,
            },
        };
        box.Checked += (_, _) => { _selected.Add(e.Id); UpdateStatus(); };
        box.Unchecked += (_, _) => { _selected.Remove(e.Id); UpdateStatus(); };
        _boxes[e.Id] = box;
        return box;
    }

    // ---- Common

    private void ToggleAllShown()
    {
        var all = _shownIds.Count > 0 && _shownIds.All(_selected.Contains);
        foreach (var id in _shownIds)
        {
            if (all) _selected.Remove(id); else _selected.Add(id);
            if (_boxes.TryGetValue(id, out var box)) box.IsChecked = !all;
        }
        UpdateStatus();
    }

    private void UpdateStatus()
    {
        var noun = _kind == Kind.Photos ? "photo" : "entrée";
        _status.Text = _selected.Count == 0 ? "" : $"{_selected.Count} {noun}{(_selected.Count > 1 ? "s" : "")} sélectionnée{(_selected.Count > 1 ? "s" : "")}";
        _confirm.IsEnabled = _selected.Count > 0;
        _selectAll.Content = _shownIds.Count > 0 && _shownIds.All(_selected.Contains) ? "Tout désélectionner" : "Tout sélectionner";
    }

    private async Task ConfirmAsync()
    {
        var noun = _kind == Kind.Photos ? "photo(s)" : "entrée(s)";
        if (MessageBox.Show(this, $"Déplacer {_selected.Count} {noun} ici ? Elles ne resteront pas à leur place actuelle.", "Importer",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        _confirm.IsEnabled = _cancel.IsEnabled = _selectAll.IsEnabled = false;
        _status.Text = "Import en cours…";
        _loadGeneration++;
        SlotIntake.Outcome outcome;
        var hub = NormalHub();
        try
        {
            var ids = _selected.ToList();
            outcome = _kind == Kind.Photos
                ? await Task.Run(() => _intake.MovePhotosAsync(ids, hub))
                : await Task.Run(() => _intake.MoveEntriesAsync(ids, hub));
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "L'import s'est arrêté : " + ex.Message, "Importer", MessageBoxButton.OK, MessageBoxImage.Warning);
            _cancel.IsEnabled = true;
            return;
        }
        Moved = outcome.Moved;
        var message = $"{outcome.Moved} {noun} importée(s).";
        if (outcome.Failed.Count > 0) message += $"\n\nNon importées ({outcome.Failed.Count}) :\n" + string.Join("\n", outcome.Failed.Take(10));
        if (!outcome.HubDone && hub is not null) message += "\n\nLe serveur n'a pas répondu : la fin de l'opération se fera à la prochaine ouverture.";
        MessageBox.Show(this, message, "Importer", MessageBoxButton.OK, outcome.Failed.Count > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);
        Close();
    }
}
