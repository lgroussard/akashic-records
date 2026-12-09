using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using AkashicRecords.Domain;
using AkashicRecords.Infrastructure.Persistence;

namespace AkashicRecords.App.Views;

// The Archives' photo grid, added 2026-12-09:
//  - import off the UI thread with a progress line (duplicate check, hashing, copy), from « Importer » or from files
//    dragged in from the Explorer (into the open album);
//  - picking: Ctrl+click, Shift+click (a range, in the order shown), Ctrl+A (all shown), Échap (none); the bar then
//    offers ★, « Changer la date… », « Supprimer » (to the bin, « Annuler » after) besides « Déplacer vers… »;
//  - search over the title, tags, description, album name and the date (« 2021 », « juillet », « 14 juillet »);
//  - the viewer in true full screen (F / F11 / ⛶; Échap leaves it).
public partial class ArchivesView
{
    private readonly Dictionary<int, Button> _tiles = new();
    private int? _selectAnchor;
    private bool _importing;

    private void SetUpArchivesExtras()
    {
        if (_extrasReady) return;
        _extrasReady = true;
        GridScrollViewer.AllowDrop = true;
        GridScrollViewer.DragOver += (_, e) =>
        {
            // Files from the Explorer (the photos' own drag onto an album is another format).
            e.Effects = !_importing && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        };
        GridScrollViewer.Drop += async (_, e) =>
        {
            if (_importing || e.Data.GetData(DataFormats.FileDrop) is not string[] dropped) return;
            e.Handled = true;
            var files = ImportableFiles(dropped);
            if (files.Count == 0)
            {
                ShowImportStatus("Rien à importer : ni photo ni vidéo dans ce qui a été déposé.", clearAfter: true);
                return;
            }
            await ImportFilesAsync(files);
        };
        PreviewKeyDown += ArchivesGrid_OnPreviewKeyDown;
    }

    private bool _extrasReady;

    // Files and the pictures/videos directly inside dropped folders, with the extensions the import dialog takes.
    private static List<string> ImportableFiles(IEnumerable<string> dropped)
    {
        var kinds = new HashSet<string>([".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp", .. MediaKinds.VideoExtensions], StringComparer.OrdinalIgnoreCase);
        var files = new List<string>();
        foreach (var path in dropped)
        {
            if (Directory.Exists(path))
                files.AddRange(Directory.EnumerateFiles(path).Where(f => kinds.Contains(Path.GetExtension(f))).OrderBy(f => f, StringComparer.OrdinalIgnoreCase));
            else if (File.Exists(path) && kinds.Contains(Path.GetExtension(path))) files.Add(path);
        }
        return files;
    }

    // ------------------------------------------------------------------ import

    // Each file: its fingerprint (already in the Archives? skipped), its taken date, the copy, the row. All of it on a
    // worker thread; the line above the grid says where it is. One unreadable file is skipped and named at the end.
    private async Task ImportFilesAsync(IReadOnlyList<string> files)
    {
        if (_importing || files.Count == 0) return;
        _importing = true;
        ImportPhotosButton.IsEnabled = false;
        var failed = new List<string>();
        var already = new List<string>();
        var added = 0;
        var albumId = _albumFilterId;
        try
        {
            ShowImportStatus("Import : recherche des doublons…");
            var duplicates = await Task.Run(() => new ArchiveDuplicates(new SqliteConnectionFactory()));
            for (var i = 0; i < files.Count; i++)
            {
                var fileName = files[i];
                ShowImportStatus($"Import : {i + 1} / {files.Count} · {Path.GetFileName(fileName)}");
                try
                {
                    var hash = await Task.Run(() => ArchiveDuplicates.HashOf(fileName));
                    if (duplicates.Contains(hash))
                    {
                        already.Add(Path.GetFileName(fileName));
                        continue;
                    }
                    var taken = await PhotoTakenDate.ReadAsync(fileName);
                    await Task.Run(() =>
                    {
                        var relativePath = _mediaStorage.ImportArchivePhoto(fileName);
                        _photoRepo.Add(new Photo { ImagePath = relativePath, AlbumId = albumId, TakenDate = taken, ImportedAt = DateTime.Now });
                    });
                    duplicates.Add(hash);
                    added++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    failed.Add(Path.GetFileName(fileName));
                }
            }
        }
        finally
        {
            _importing = false;
            ImportPhotosButton.IsEnabled = true;
        }

        var parts = new List<string> { added == 1 ? "1 photo importée" : $"{added} photos importées" };
        if (already.Count > 0)
            parts.Add(already.Count == 1 ? $"« {already[0]} » déjà dans les Archives" : $"{already.Count} déjà dans les Archives (pas importées une deuxième fois)");
        if (failed.Count > 0) parts.Add($"{failed.Count} illisible(s) : {string.Join(", ", failed.Take(5))}{(failed.Count > 5 ? "…" : "")}");
        ShowImportStatus(string.Join(" · ", parts) + ".", clearAfter: failed.Count == 0);
        RefreshGrid();
        BuildAlbumList();
    }

    private System.Windows.Threading.DispatcherTimer? _importStatusTimer;

    private void ShowImportStatus(string text, bool clearAfter = false)
    {
        ImportStatusText.Text = text;
        ImportStatusText.Visibility = Visibility.Visible;
        _importStatusTimer?.Stop();
        if (!clearAfter) return;
        _importStatusTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
        _importStatusTimer.Tick += (_, _) => { _importStatusTimer?.Stop(); ImportStatusText.Visibility = Visibility.Collapsed; };
        _importStatusTimer.Start();
    }

    // ------------------------------------------------------------------ search

    private Func<Photo, bool> MatchesSearch(string query)
    {
        var compare = CultureInfo.GetCultureInfo("fr-FR").CompareInfo;
        const CompareOptions loose = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace;
        bool Has(string? text) => !string.IsNullOrEmpty(text) && compare.IndexOf(text, query, loose) >= 0;
        var albums = _albumRepo.GetAll().ToDictionary(a => a.Id, a => a.Name);
        var fr = CultureInfo.GetCultureInfo("fr-FR");
        return p => Has(p.Title) || Has(p.Tags) || Has(p.Description)
                    || (p.AlbumId is int a && albums.TryGetValue(a, out var name) && Has(name))
                    || Has(PhotoDay(p).ToString("d MMMM yyyy", fr)) || Has(PhotoDay(p).ToString("dd/MM/yyyy", fr));
    }

    // ------------------------------------------------------------------ picking

    // The order the grid shows: by month then day in Nouveau (RenderPhotoGroups), the list's order in Classique.
    private List<Photo> DisplayOrder() => _styler.IsNew
        ? _filteredPhotos.GroupBy(p => new DateTime(PhotoDay(p).Year, PhotoDay(p).Month, 1)).OrderByDescending(g => g.Key)
            .SelectMany(g => g.OrderByDescending(PhotoDay)).ToList()
        : _filteredPhotos;

    private void SelectRange(int fromId, int toId)
    {
        var order = DisplayOrder();
        var a = order.FindIndex(p => p.Id == fromId);
        var b = order.FindIndex(p => p.Id == toId);
        if (a < 0 || b < 0) return;
        foreach (var photo in order.Skip(Math.Min(a, b)).Take(Math.Abs(a - b) + 1)) _selected.Add(photo.Id);
        RefreshSelectionMarks();
    }

    private void RefreshSelectionMarks()
    {
        foreach (var (id, tile) in _tiles) ShowSelected(tile, id);
        UpdateSelectionBar();
    }

    private void ArchivesGrid_OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (ViewerOverlay.Visibility == Visibility.Visible || PhotosRoot.Visibility != Visibility.Visible || e.OriginalSource is TextBoxBase) return;
        if (e.Key == Key.A && Keyboard.Modifiers == ModifierKeys.Control)
        {
            foreach (var photo in _filteredPhotos) _selected.Add(photo.Id);
            RefreshSelectionMarks();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && _selected.Count > 0)
        {
            _selected.Clear();
            _selectAnchor = null;
            RefreshSelectionMarks();
            e.Handled = true;
        }
    }

    private void FavoriteSelectionButton_OnClick(object sender, RoutedEventArgs e)
    {
        var picked = _filteredPhotos.Where(p => _selected.Contains(p.Id)).ToList();
        if (picked.Count == 0) return;
        // All favourites already: « ★ » takes them out; otherwise it makes them all favourites.
        var makeFavorite = !picked.All(p => p.IsFavorite);
        _photoRepo.SetFavorite(picked.Select(p => p.Id).ToList(), makeFavorite);
        RefreshGrid();
    }

    private void DateSelectionButton_OnClick(object sender, RoutedEventArgs e)
    {
        var picked = _filteredPhotos.Where(p => _selected.Contains(p.Id)).ToList();
        if (picked.Count == 0) return;
        var picker = new DatePicker { SelectedDate = picked[0].TakenDate?.Date ?? PhotoDay(picked[0]), Margin = new Thickness(0, 6, 0, 0) };
        picker.SetResourceReference(StyleProperty, "DarkDatePickerStyle");
        var body = new StackPanel();
        body.Children.Add(ThemedDialog.Label(picked.Count == 1 ? "Date de prise de vue de cette photo" : $"Date de prise de vue de ces {picked.Count} photos"));
        body.Children.Add(picker);
        if (!ThemedDialog.Show(this, _styler.Applied, "Changer la date", body, "Changer", picker,
                () => picker.SelectedDate is null ? "Choisis une date." : null)) return;
        var day = picker.SelectedDate!.Value.Date;
        // The time of day each photo had is kept (only the day changes).
        foreach (var group in picked.GroupBy(p => p.TakenDate?.TimeOfDay ?? TimeSpan.Zero))
            _photoRepo.SetTakenDate(group.Select(p => p.Id).ToList(), day + group.Key);
        RefreshGrid();
    }

    private void DeleteSelectionButton_OnClick(object sender, RoutedEventArgs e)
    {
        var ids = _filteredPhotos.Where(p => _selected.Contains(p.Id)).Select(p => p.Id).ToList();
        if (ids.Count == 0) return;
        ConfirmDelete.ToBinMany("Photo", ids);
        _selected.Clear();
        _selectAnchor = null;
        BuildAlbumList();
        RefreshGrid();
    }

    // A photo of the hub's « Agrandies » album is already a ×4 result (the hub refuses it): no « Agrandir ×4 ».
    private bool InUpscaledAlbum(Photo photo) =>
        photo.AlbumId is int a && _albumRepo.GetAll().Any(x => x.Id == a && x.Name == "Agrandies");

    // ------------------------------------------------------------------ full screen

    private Window? _fullScreen;

    private void FullScreenButton_OnClick(object sender, RoutedEventArgs e) => ToggleFullScreen();

    private void ToggleFullScreen()
    {
        if (_fullScreen is null) EnterFullScreen();
        else ExitFullScreen();
    }

    // The viewer's picture side (photo or video, its buttons) moves into a borderless window over the whole screen the
    // app is on, and back when it closes: the same controls, so everything keeps working (arrows, slideshow, zoom).
    private void EnterFullScreen()
    {
        if (ViewerOverlay.Visibility != Visibility.Visible || Window.GetWindow(this) is not { } owner) return;
        ViewerOverlay.Children.Remove(ViewerStage);
        var window = new Window
        {
            Owner = owner, Content = ViewerStage, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
            Background = Brushes.Black, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual,
            Title = "Archives", Width = 400, Height = 300,
            // Starts on the app's screen, then fills it (taskbar included).
            Left = owner.Left + Math.Max(0, owner.ActualWidth / 2 - 200), Top = owner.Top + Math.Max(0, owner.ActualHeight / 2 - 150),
        };
        window.SourceInitialized += (_, _) => window.WindowState = WindowState.Maximized;
        window.PreviewKeyDown += ViewerOverlay_OnPreviewKeyDown;
        window.Closed += (_, _) => RestoreStage();
        _fullScreen = window;
        FullScreenButton.ToolTip = "Quitter le plein écran (F, F11 ou Échap)";
        window.Show();
        window.Activate();
        ViewerStage.Focusable = true;
        ViewerStage.Focus();
    }

    private void ExitFullScreen() => _fullScreen?.Close();

    private void RestoreStage()
    {
        if (_fullScreen is { } window) window.Content = null;
        _fullScreen = null;
        if (ViewerStage.Parent is null) ViewerOverlay.Children.Insert(0, ViewerStage);
        FullScreenButton.ToolTip = "Plein écran (F ou F11 ; Échap pour sortir)";
        if (ViewerOverlay.Visibility == Visibility.Visible) ViewerOverlay.Focus();
    }
}
