using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AkashicRecords.Domain;
using AkashicRecords.Infrastructure.Configuration;
using AkashicRecords.Infrastructure.Persistence;
using Microsoft.Win32;

namespace AkashicRecords.App.Views;

public partial class ArchivesView : UserControl, ISearchNavigable, IRemembersViewState, Themes.IStyledSection, ISyncedForm
{
    // --- A sync while a viewer field has the keyboard (see ISyncedForm) ---

    private readonly SyncedFormSnapshot _syncSnapshot = new();

    public void OnBeforeSync()
    {
        _syncSnapshot.Clear();
        if (ViewerOverlay.Visibility != Visibility.Visible || SyncedFormSnapshot.Focused(ViewerOverlay) is null) return;
        if (SaveViewerFields()) FlashViewerSaved();
        _syncSnapshot.Take(ViewerTitleInput, ViewerDescriptionInput, ViewerTagsInput);
    }

    // The photo on screen takes the merged title, description, date and tags; the field being typed in keeps its
    // text unless the sync changed it. Leaving it then compares with the fresh values, not the old ones.
    public void OnSyncedDataChanged()
    {
        if (ViewerOverlay.Visibility != Visibility.Visible || CurrentPhoto is not { } photo) return;
        if (_photoRepo.GetById(photo.Id) is not { } fresh) return;
        photo.Title = fresh.Title;
        photo.Description = fresh.Description;
        photo.Tags = fresh.Tags;
        photo.TakenDate = fresh.TakenDate;
        _isRebuildingCombos = true;
        _syncSnapshot.Put(ViewerTitleInput, fresh.Title);
        _syncSnapshot.Put(ViewerDescriptionInput, fresh.Description);
        _syncSnapshot.Put(ViewerTagsInput, fresh.Tags);
        ViewerDatePicker.SelectedDate = fresh.TakenDate;
        _isRebuildingCombos = false;
        _syncSnapshot.Clear();
    }

    /// <summary>
    /// A sync (or an « Annuler ») brought data while the section is open and no field has the keyboard: the albums and
    /// the grid are read again in place, instead of the section being rebuilt. The selection, the album shown and an
    /// open viewer stay; a photo deleted elsewhere gives its place in the viewer to the next one.
    /// </summary>
    public void RefreshAfterSync()
    {
        var viewing = ViewerOverlay.Visibility == Visibility.Visible ? CurrentPhoto : null;
        if (_albumFilterId is int open && _albumRepo.GetAll().All(a => a.Id != open)) ShowAllPhotos(); // the album went to the bin
        BuildAlbumList();
        RefreshGrid();
        if (viewing is null) return;
        var index = _filteredPhotos.FindIndex(p => p.Id == viewing.Id);
        if (index < 0)
        {
            if (_filteredPhotos.Count == 0) CloseViewer();
            else ShowPhotoAt(Math.Min(_viewerIndex, _filteredPhotos.Count - 1));
            return;
        }
        var fresh = _filteredPhotos[index];
        // Edited elsewhere (another file): shown again. Otherwise the picture (or the video playing) is left alone.
        if (!string.Equals(fresh.ImagePath, viewing.ImagePath, StringComparison.OrdinalIgnoreCase)) { ShowPhotoAt(index); return; }
        _viewerIndex = index;
        ViewerCounterText.Text = $"{_viewerIndex + 1} / {_filteredPhotos.Count}";
        FillViewerFields(fresh);
    }

    private const double ThumbnailSize = 150;
    private const int ThumbnailDecodeWidth = 200;

    private readonly PhotoRepository _photoRepo = new(new SqliteConnectionFactory());
    private readonly PhotoAlbumRepository _albumRepo = new(new SqliteConnectionFactory());
    private readonly MediaStorage _mediaStorage = new();

    private readonly DispatcherTimer _slideshowTimer;

    // The set the viewer navigates over - always the currently shown (filtered) grid.
    private List<Photo> _filteredPhotos = new();
    private int _viewerIndex = -1;

    private bool _favoritesOnly;
    private int? _albumFilterId;
    private bool _isRebuildingCombos;

    private readonly AppConfig _config;

    private SearchResult? _pendingSearchResult;

    // Loads fully into memory and releases the file handle immediately, so the image file can be
    // deleted/replaced afterwards without "file in use" errors. decodePixelWidth > 0 downsamples
    // the decode (used for grid thumbnails) to keep memory low; 0 loads full resolution.
    // Null when the picture cannot be shown here: its file not arrived yet (pictures sync apart from the rows),
    // or a format Windows cannot read without an extension (HEIC/HEIF from a phone). One picture must never stop
    // the section from opening: the caller shows a placeholder instead.
    private static BitmapImage? LoadImage(string fullPath, int decodePixelWidth = 0)
    {
        try
        {
            if (!AkashicRecords.Infrastructure.Storage.DataFiles.Exists(fullPath)) return null;
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            if (decodePixelWidth > 0) bitmap.DecodePixelWidth = decodePixelWidth;
            MediaImage.SetSource(bitmap, fullPath);
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or System.Runtime.InteropServices.COMException or ArgumentException or InvalidOperationException or FileFormatException)
        {
            return null;
        }
    }

    // What a picture that cannot be shown leaves in its place.
    private static FrameworkElement Placeholder(Photo photo, double size) => new Border
    {
        Width = size, Height = size, Background = new SolidColorBrush(Color.FromRgb(0x2A, 0x2A, 0x45)),
        Child = new TextBlock
        {
            Text = AkashicRecords.Infrastructure.Storage.DataFiles.Exists(MediaStorage.ResolveFullPath(photo.ImagePath))
                ? "Format non lisible sur ce PC (" + Path.GetExtension(photo.ImagePath).TrimStart('.').ToUpperInvariant() + ")"
                : "Photo en cours d'arrivée",
            Foreground = new SolidColorBrush(Color.FromRgb(0x9A, 0x9A, 0xB5)), FontSize = 11, TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8),
        }.SmallText(),
    };

    public ArchivesView(AppConfig config)
    {
        InitializeComponent();
        _config = config;
        _styler = new Themes.SectionStyler(StyleRoot, Themes.RedesignTheme.Section.Photos, config, ("ArchTitleInk", "Rd.Ink"), ("ArchViewerPanel", "Rd.Surface"));
        if (AppPaths.InSlot) IntakePhotosButton.Visibility = GeneratePhotosButton.Visibility = Visibility.Visible;

        _slideshowTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(SlideshowSeconds(config.ArchivesSlideshowSeconds)) };
        // The slideshow waits while a field of the viewer is being typed in.
        _slideshowTimer.Tick += (_, _) => { if (Keyboard.FocusedElement is not TextBoxBase) StepPhoto(+1); };
        // A video plays to its end, then the slideshow goes on.
        ViewerVideo.Ended += () => { if (_slideshowOn && ViewerOverlay.Visibility == Visibility.Visible) Dispatcher.BeginInvoke(() => StepPhoto(+1)); };

        Loaded += (_, _) =>
        {
            RestoreActiveItem();
            ApplySectionStyle();
            ShowSlideshowSpeed();
            SetUpArchivesExtras();
            BuildAlbumList();
            RefreshGrid();
        };

        Loaded += (_, _) => ApplyPendingSearchResult();
        Loaded += async (_, _) => await FillMissingDatesOnceAsync(); // photos imported before the date was read (ArchivesView.Dates.cs)

        // Spec §45: no idle CPU. Stop the slideshow timer when the view leaves the visual tree.
        Unloaded += (_, _) =>
        {
            StopSlideshow();
            _slideshowTimer?.Stop();
            ExitFullScreen();
        };
    }

    // --- Global search deep-link (ISearchNavigable) ---

    public void NavigateToSearchResult(SearchResult result)
    {
        if (IsLoaded) ApplySearchResult(result);
        else _pendingSearchResult = result;
    }

    private void ApplyPendingSearchResult()
    {
        if (_pendingSearchResult is { } result)
        {
            _pendingSearchResult = null;
            ApplySearchResult(result);
        }
    }

    private void ApplySearchResult(SearchResult result)
    {
        // Photos tab.
        PhotosTab.IsChecked = true;
        DocumentsTab.IsChecked = false;
        PhotosRoot.Visibility = Visibility.Visible;
        DocumentsRoot.Visibility = Visibility.Collapsed;

        // Clear every filter so the target photo is guaranteed to be in the viewer's set.
        _favoritesOnly = false;
        FavoritesToggle.IsChecked = false;
        AllPhotosToggle.IsChecked = true;
        _albumFilterId = null;
        SearchInput.Text = string.Empty;
        BuildAlbumList();
        RefreshGrid();

        var photo = _filteredPhotos.FirstOrDefault(p => p.Id == result.PrimaryId);
        if (photo is not null) OpenViewer(photo);
    }

    private void SubTab_OnClick(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton clicked || clicked.Tag is not string tab) return;

        PhotosTab.IsChecked = clicked == PhotosTab;
        DocumentsTab.IsChecked = clicked == DocumentsTab;
        // The tab's colours first (Nouveau): Documents builds its screen as soon as it is shown. Leaving Documents, they
        // come after it is hidden: it locks first, and is not rebuilt open on its way out.
        var toDocuments = tab == "Documents";
        if (toDocuments) ApplySectionStyle();

        PhotosRoot.Visibility = tab == "Photos" ? Visibility.Visible : Visibility.Collapsed;
        DocumentsRoot.Visibility = tab == "Documents" ? Visibility.Visible : Visibility.Collapsed;
        // The photo filters and import belong to the photos.
        PhotoFilters.Visibility = ImportPhotosButton.Visibility = tab == "Documents" ? Visibility.Collapsed : Visibility.Visible;
        if (AppPaths.InSlot) GeneratePhotosButton.Visibility = PhotoFilters.Visibility;
        if (!toDocuments) ApplySectionStyle();
        UpdateSelectionBar();

        // Documents always reopen locked: Archives comes back on Photos rather than on a lock screen.
        _config.ArchivesActiveTab = tab == "Documents" ? "Photos" : tab;
    }

    // Records the exact photo the user is viewing plus the active filters, so reopening
    // Archives returns them to the same view, not just the right sub-tab.
    private void SaveActiveItem()
    {
        _config.ArchivesActiveTab = "Photos";
        _config.ArchivesAlbumFilterId = _albumFilterId;
        _config.ArchivesFavoritesOnly = _favoritesOnly;
        _config.ArchivesActivePhotoId = CurrentPhoto?.Id;
    }

    public void CaptureViewState() => SaveActiveItem();

    /// <summary>Headless capture: « Archives:Viewer » opens the viewer on the first photo that has other versions
    /// (« Autres versions »), « Archives:Select » picks the first three photos (the « Déplacer vers… » bar).</summary>
    public void ShowPhotosForScreenshot(string what) =>
        Loaded += (_, _) =>
        {
            _albumFilterId = null;
            _favoritesOnly = false;
            RefreshGrid();
            if (what.StartsWith("Album", StringComparison.Ordinal)) { AlbumsForScreenshot(what); return; }
            if (what == "Select")
            {
                foreach (var p in _filteredPhotos.Take(3)) _selected.Add(p.Id);
                RefreshGrid();
                return;
            }
            var all = _photoRepo.GetAll();
            var photo = _filteredPhotos.FirstOrDefault(p => p.VersionOfId is not null && PhotoRepository.Linked(all, p.Id).Count > 1)
                        ?? _filteredPhotos.FirstOrDefault(p => PhotoRepository.Linked(all, p.Id).Count > 0) ?? _filteredPhotos.FirstOrDefault();
            if (photo is not null) OpenViewer(photo);
            if (what == "ViewerSaved") FlashViewerSaved(); // the « ✓ Enregistré » a field shows once left
        };

    /// <summary>Headless capture (App --screenshot Archives:Documents): the Documents tab, as a click would open it.</summary>
    /// With AKASHIC_TEST_PAPERS_PHRASE set (a throw-away test folder only), opened with it, on its first document.
    public void ShowDocumentsForScreenshot() =>
        Loaded += async (_, _) =>
        {
            if (Environment.GetEnvironmentVariable("AKASHIC_TEST_PAPERS_PHRASE") is { Length: > 0 } phrase)
            {
                await Sync.PapersSession.UnlockWithPhraseAsync(phrase);
                DocumentsView.SelectFirstForScreenshot = true;
            }
            SubTab_OnClick(DocumentsTab, new RoutedEventArgs());
        };

    /// <summary>Headless capture (App --screenshot Archives:Viewer): the first photo of the grid in the viewer.</summary>
    public void OpenFirstPhotoForScreenshot() =>
        Loaded += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            if (_filteredPhotos.Count > 0) OpenViewer(_filteredPhotos[0]);
            else ViewerOverlay.Visibility = Visibility.Visible; // no photo: the empty viewer, for its panel
        },System.Windows.Threading.DispatcherPriority.Background);

    // Reopens the exact photo the user last viewed, restoring the sub-tab, filters, and viewer.
    private void RestoreActiveItem()
    {
        var savedTab = _config.ArchivesActiveTab;
        _config.ArchivesActiveTab = ModuleTabs.Apply(_config, "Archives", savedTab, "Photos", PhotosTab, DocumentsTab);
        // The photo viewer belongs to the Photos tab: not reopened if that tab was just swapped for another.
        if (_config.ArchivesActiveTab != savedTab) _config.ArchivesActivePhotoId = null;
        PhotosTab.IsChecked = true; // Documents always reopen locked: Archives comes back on Photos
        PhotosRoot.Visibility = PhotosTab.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;

        _favoritesOnly = _config.ArchivesFavoritesOnly;
        FavoritesToggle.IsChecked = _favoritesOnly;
        AllPhotosToggle.IsChecked = !_favoritesOnly;
        _albumFilterId = _config.ArchivesAlbumFilterId;

        // Restore the selected album row in the sidebar.
        foreach (UIElement child in AlbumList.Children)
        {
            if (child is not ToggleButton tb) continue;
            var tagId = tb.Tag as int?;
            bool matches = _albumFilterId is null
                ? tagId is null
                : tagId == _albumFilterId;
            if (matches)
            {
                tb.IsChecked = true;
                break;
            }
        }

        RefreshGrid();

        if (_config.ArchivesActivePhotoId is { } photoId)
        {
            var photo = _filteredPhotos.FirstOrDefault(p => p.Id == photoId);
            if (photo is not null) OpenViewer(photo);
        }
    }

    // --- Filtering / grid ---

    private List<Photo> GetFilteredPhotos()
    {
        IEnumerable<Photo> photos = _photoRepo.GetAll();

        if (_albumFilterId is int albumId)
        {
            photos = photos.Where(p => p.AlbumId == albumId);
        }
        else
        {
            // « Tout » and the favourites leave out the photos of the put-away albums (« Albums rangés »).
            var hidden = _albumRepo.GetAll().Where(a => a.IsHidden).Select(a => a.Id).ToHashSet();
            if (hidden.Count > 0) photos = photos.Where(p => p.AlbumId is not int a || !hidden.Contains(a));
        }
        if (_favoritesOnly)
        {
            photos = photos.Where(p => p.IsFavorite);
        }

        var query = SearchInput.Text.Trim();
        if (query.Length > 0) photos = photos.Where(MatchesSearch(query));

        return photos.ToList();
    }

    // Thumbnails are decoded in the background, four at a time, in grid order (a profile slot's files are unsealed on
    // read: decoding them all on the UI thread froze the view), and kept in memory for this session so changing album
    // or filter shows them at once. Nothing is written to disk.
    private static readonly Dictionary<string, BitmapImage> ThumbCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _thumbGate = new(4);
    private int _gridGeneration;

    // Photos picked with Ctrl+click: dragged together onto an album of the sidebar.
    private readonly HashSet<int> _selected = new();
    private const string DragFormat = "akashic-photo-ids";

    private void RefreshGrid()
    {
        _filteredPhotos = GetFilteredPhotos();
        _gridGeneration++;
        _selected.IntersectWith(_filteredPhotos.Select(p => p.Id));
        UpdateSelectionBar();

        _tiles.Clear();
        ThumbnailPanel.Children.Clear();
        if (_styler.IsNew) RenderPhotoGroups();
        else
        {
            foreach (var photo in _filteredPhotos)
            {
                ThumbnailPanel.Children.Add(CreateThumbnail(photo));
            }
        }

        // A blank white slab reads as a broken view; name the reason instead (empty album, no favorites,
        // or nothing imported yet).
        EmptyState.Visibility = _filteredPhotos.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyHintText.Text = _favoritesOnly
            ? "Aucun favori pour l'instant. Ouvre une photo et touche l'étoile pour la garder ici."
            : _albumFilterId is not null
                ? "Cet album est vide. Importe des photos ou change d'album."
                : "Importe tes souvenirs pour les retrouver ici.";
    }

    private Button CreateThumbnail(Photo photo, double size = ThumbnailSize)
    {
        var content = new Grid { Width = size, Height = size };
        var image = new Image { Stretch = Stretch.UniformToFill };
        content.Children.Add(image);
        var fullPath = MediaStorage.ResolveFullPath(photo.ImagePath);
        lock (ThumbCache)
        {
            if (ThumbCache.TryGetValue(fullPath, out var cached)) image.Source = cached;
        }
        if (image.Source is null) _ = LoadThumbAsync(photo, fullPath, image, content, _gridGeneration);
        if (MediaKinds.IsVideo(photo.ImagePath)) content.Children.Add(VideoPosters.Badge());

        // Favorite star, top-right.
        if (photo.IsFavorite)
        {
            content.Children.Add(new Emoji.Wpf.TextBlock
            {
                Text = "★",
                Foreground = Brushes.Gold,
                FontSize = 14,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 8, 8, 0)
            });
        }

        // Caption overlay at the bottom (only when there is a title).
        if (!string.IsNullOrEmpty(photo.Title))
        {
            content.Children.Add(new Emoji.Wpf.TextBlock
            {
                Text = photo.Title,
                Foreground = Brushes.White,
                FontSize = 11.5,
                FontWeight = FontWeights.Medium,
                TextWrapping = TextWrapping.Wrap,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Bottom,
                Padding = new Thickness(8, 0, 8, 8),
                Background = new LinearGradientBrush(
                    new GradientStopCollection
                    {
                        new GradientStop(Color.FromArgb(0, 0, 0, 0), 0),
                        new GradientStop(Color.FromArgb(0xBF, 0, 0, 0), 1)
                    },
                    90)
            }.SmallText());
        }

        var button = new Button
        {
            Content = content,
            Padding = new Thickness(0),
            Margin = new Thickness(0, 0, 12, 12),
            Background = new SolidColorBrush(Color.FromRgb(0x2A, 0x2A, 0x45)),
            BorderBrush = BorderStrong,
            BorderThickness = new Thickness(1),
            Cursor = Cursors.Hand,
            ToolTip = "Clic : ouvrir · Ctrl+clic : sélectionner · Maj+clic : sélectionner jusqu'ici · Ctrl+A : tout · glisser sur un album pour l'y ranger",
        };
        if (_styler.IsNew) StyleTile(button);
        ShowSelected(button, photo.Id);
        _tiles[photo.Id] = button;

        // Ctrl+click picks; a drag (of the picked ones, or of this one) goes onto an album of the sidebar.
        Point? pressedAt = null;
        var dragged = false;
        button.PreviewMouseLeftButtonDown += (_, e) => { pressedAt = e.GetPosition(button); dragged = false; };
        button.PreviewMouseMove += (_, e) =>
        {
            if (pressedAt is not { } start || e.LeftButton != MouseButtonState.Pressed) return;
            var d = e.GetPosition(button) - start;
            if (Math.Abs(d.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(d.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            pressedAt = null;
            dragged = true;
            var ids = _selected.Contains(photo.Id) ? _selected.ToArray() : new[] { photo.Id };
            DragDrop.DoDragDrop(button, new DataObject(DragFormat, ids), DragDropEffects.Move);
        };
        button.Click += (_, _) =>
        {
            pressedAt = null;
            if (dragged) { dragged = false; return; }
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) && _selectAnchor is int anchor)
            {
                SelectRange(anchor, photo.Id);
                return;
            }
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
            {
                if (!_selected.Remove(photo.Id)) _selected.Add(photo.Id);
                _selectAnchor = photo.Id;
                ShowSelected(button, photo.Id);
                UpdateSelectionBar();
                return;
            }
            OpenViewer(photo);
        };
        return button;
    }

    private void ShowSelected(Button button, int id)
    {
        var on = _selected.Contains(id);
        if (_styler.IsNew)
        {
            // Nouveau: tiles touch, no frame; a picked one takes the accent.
            if (on) button.SetResourceReference(BorderBrushProperty, "Rd.Accent");
            else button.BorderBrush = Brushes.Transparent;
            button.BorderThickness = new Thickness(on ? 3 : 0);
            return;
        }
        button.BorderBrush = on ? (Brush)FindResource("AccentBrush") : BorderStrong;
        button.BorderThickness = new Thickness(on ? 3 : 1);
    }

    private async Task LoadThumbAsync(Photo photo, string fullPath, Image image, Grid content, int generation)
    {
        await _thumbGate.WaitAsync();
        BitmapImage? source;
        try
        {
            if (generation != _gridGeneration) return; // the grid was rebuilt: this tile is gone
            source = await Task.Run(() => LoadImage(fullPath, ThumbnailDecodeWidth));
        }
        finally
        {
            _thumbGate.Release();
        }
        if (source is null)
        {
            var at = content.Children.IndexOf(image);
            if (at >= 0)
            {
                content.Children.RemoveAt(at);
                content.Children.Insert(at, Placeholder(photo, content.Width));
            }
            return;
        }
        lock (ThumbCache)
        {
            if (ThumbCache.Count > 800) ThumbCache.Clear();
            ThumbCache[fullPath] = source;
        }
        image.Source = source;
    }

    // An album row of the sidebar takes the photos dropped on it (« Tout » takes them out of their album).
    private void AcceptPhotoDrops(ToggleButton row, int? albumId)
    {
        row.AllowDrop = true;
        row.DragOver += (_, e) =>
        {
            e.Effects = e.Data.GetDataPresent(DragFormat) ? DragDropEffects.Move : DragDropEffects.None;
            e.Handled = true;
        };
        row.Drop += (_, e) =>
        {
            if (e.Data.GetData(DragFormat) is not int[] ids || ids.Length == 0) return;
            foreach (var id in ids) _photoRepo.SetAlbum(id, albumId);
            _selected.Clear();
            BuildAlbumList();
            RefreshGrid();
            e.Handled = true;
        };
    }

    // The bar above the grid while photos are picked: how many, « Déplacer vers… », « Tout désélectionner ».
    private void UpdateSelectionBar()
    {
        SelectionBar.Visibility = _selected.Count > 0 && PhotosRoot.Visibility == Visibility.Visible ? Visibility.Visible : Visibility.Collapsed;
        SelectionText.Text = _selected.Count == 1 ? "1 photo sélectionnée" : $"{_selected.Count} photos sélectionnées";
    }

    private void MoveSelectionButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_selected.Count == 0) return;
        var ids = _selected.ToList();
        var albums = _filteredPhotos.Where(p => _selected.Contains(p.Id)).Select(p => p.AlbumId).Distinct().ToList();
        var choice = AlbumPickerWindow.Pick(this, "Déplacer vers…",
            ids.Count == 1 ? "Dans quel album ranger cette photo ?" : $"Dans quel album ranger ces {ids.Count} photos ?",
            albums.Count == 1 ? albums[0] : _albumFilterId);
        if (choice is null) return;
        _photoRepo.SetAlbum(ids, choice.AlbumId);
        _selected.Clear();
        BuildAlbumList();
        RefreshGrid();
    }

    private void ClearSelectionButton_OnClick(object sender, RoutedEventArgs e)
    {
        _selected.Clear();
        RefreshGrid();
    }

    // Dark card outline. The old value (0x24,0xFF,0xFF) painted a near-white cyan frame on every
    // thumbnail; the intent (matching the card fill) is the dark slate tone below.
    private static readonly SolidColorBrush BorderStrong = new(Color.FromRgb(0x24, 0x2A, 0x45));

    // Small modal text prompt; returns null if cancelled.
    private string? PromptForText(string title, string label, string initial) =>
        ThemedDialog.AskText(this, _styler.Applied, title, label, initial);

    private void SearchInput_OnTextChanged(object sender, TextChangedEventArgs e)
    {
        SearchWatermark.Visibility = string.IsNullOrEmpty(SearchInput.Text)
            ? Visibility.Visible
            : Visibility.Collapsed;
        RefreshGrid();
    }

    private void FilterToggle_OnClick(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton clicked || clicked.Tag is not string tag) return;

        if (tag == "Favorites")
        {
            _favoritesOnly = clicked.IsChecked == true;
            _config.ArchivesFavoritesOnly = _favoritesOnly;
            FavoritesToggle.IsChecked = _favoritesOnly;
            AllPhotosToggle.IsChecked = !_favoritesOnly;
        }
        else
        {
            // "Toutes" — clearing the favorites filter.
            _favoritesOnly = false;
            _config.ArchivesFavoritesOnly = false;
            FavoritesToggle.IsChecked = false;
        }

        RefreshGrid();
    }

    // --- Albums sidebar ---

    private void BuildAlbumList()
    {
        AlbumList.Children.Clear();

        var albums = _albumRepo.GetAll().OrderBy(a => a.Name, FrenchOrder.Comparer).ToList();
        var allPhotos = _photoRepo.GetAll().ToList();
        // « Ranger l'album »: put-away albums leave the list (and their photos leave « Tout »), listed under the
        // collapsed row « Albums rangés (N) » at the bottom. The open one shows its row (the section opens for it).
        var hidden = albums.Where(a => a.IsHidden).ToList();
        var hiddenIds = hidden.Select(a => a.Id).ToHashSet();
        if (_albumFilterId is int open && hiddenIds.Contains(open)) _showHiddenAlbums = true;

        // "Tout" row (no album filter).
        var allRow = BuildAlbumRow("Tout", allPhotos.Count(p => p.AlbumId is not int a || !hiddenIds.Contains(a)), null);
        allRow.IsChecked = _albumFilterId is null && !_favoritesOnly;
        if (AppPaths.InSlot)
        {
            // Generating needs no album: from « Tout », the pictures kept go there with no album (none may exist yet).
            var generate = new MenuItem { Header = "Générer une image…" };
            generate.Click += (_, _) => { if (Window.GetWindow(this) is { } owner) GenerateImageWindow.Open(owner, null, null); };
            allRow.ContextMenu = new ContextMenu { Items = { generate } };
        }
        AlbumList.Children.Add(allRow);

        foreach (var album in albums.Where(a => !a.IsHidden)) AlbumList.Children.Add(AlbumRowWithMenu(album, allPhotos));

        if (hidden.Count == 0) return;
        AlbumList.Children.Add(BuildHiddenAlbumsHeader(hidden.Count));
        if (_showHiddenAlbums)
            foreach (var album in hidden) AlbumList.Children.Add(AlbumRowWithMenu(album, allPhotos));
    }

    private ToggleButton AlbumRowWithMenu(PhotoAlbum album, List<Photo> allPhotos)
    {
        var row = BuildAlbumRow(album.Name, allPhotos.Count(p => p.AlbumId == album.Id), album.Id);
        row.IsChecked = _albumFilterId == album.Id && !_favoritesOnly;
        if (album.IsHidden) row.Margin = new Thickness(12, 0, 0, 2); // under « Albums rangés »
        var menu = new ContextMenu();
        if (AppPaths.InSlot)
        {
            var albumId = album.Id;
            var item = new MenuItem { Header = "Importer un dossier…" };
            item.Click += (_, _) => ImportFolderIntoAlbum(albumId);
            var albumName = album.Name;
            var style = new MenuItem { Header = "Créer un style…" };
            style.Click += (_, _) => { if (Window.GetWindow(this) is { } owner) CreateStyleWindow.Open(owner, albumId, albumName); };
            var generate = new MenuItem { Header = "Générer une image…" };
            generate.Click += (_, _) => { if (Window.GetWindow(this) is { } owner) GenerateImageWindow.Open(owner, albumId, albumName); };
            menu.Items.Add(generate);
            menu.Items.Add(item);
            menu.Items.Add(style);
            menu.Items.Add(new Separator());
        }
        AddAlbumActions(menu, album);
        row.ContextMenu = menu;
        return row;
    }

    private static readonly LinearGradientBrush AlbumSwatchBrush = new(
        new GradientStopCollection
        {
            new GradientStop(Color.FromRgb(0x2A, 0x2A, 0x4A), 0),
            new GradientStop(Color.FromRgb(0x1A, 0x1A, 0x30), 1)
        });

    private ToggleButton BuildAlbumRow(string title, int count, int? albumId)
    {
        if (_styler.IsNew) return BuildFolderRow(title, count, albumId);
        var swatch = new Border
        {
            Width = 26,
            Height = 26,
            CornerRadius = new CornerRadius(6),
            Background = AlbumSwatchBrush,
            BorderBrush = (Brush)FindResource("AppBorderBrush"),
            BorderThickness = new Thickness(1)
        };

        var titleBlock = new Emoji.Wpf.TextBlock
        {
            Text = title,
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("TextBrush"),
            VerticalAlignment = VerticalAlignment.Center
        };

        var countBlock = new Emoji.Wpf.TextBlock
        {
            Text = count.ToString(),
            FontSize = 11,
            Foreground = (Brush)FindResource("TextMutedBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0)
        }.SmallText();

        var stack = new StackPanel { Orientation = Orientation.Horizontal };
        stack.Children.Add(swatch);
        stack.Children.Add(titleBlock);
        stack.Children.Add(countBlock);

        var row = new ToggleButton
        {
            Content = stack,
            Padding = new Thickness(10, 8, 10, 8),
            Margin = new Thickness(0, 0, 0, 2),
            Cursor = Cursors.Hand,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Tag = albumId,
            Style = AlbumRowStyle()
        };
        row.Click += (_, _) => SelectAlbumRow(row, albumId);
        AcceptPhotoDrops(row, albumId);
        return row;
    }

    private static readonly SolidColorBrush AlbumRowSelectedBg =
        new(Color.FromRgb(0x29, 0x5B, 0x8C));
    private static readonly SolidColorBrush AlbumRowHoverBg =
        new(Color.FromRgb(0x1E, 0x1E, 0x36));

    private static Style AlbumRowStyle()
    {
        var style = new Style(typeof(ToggleButton));
        style.Setters.Add(new Setter(BackgroundProperty, Brushes.Transparent));
        style.Setters.Add(new Setter(ForegroundProperty, (Brush)Application.Current.FindResource("TextBrush")));
        style.Setters.Add(new Setter(PaddingProperty, new Thickness(10, 8, 10, 8)));
        style.Setters.Add(new Setter(CursorProperty, Cursors.Hand));
        style.Setters.Add(new Setter(HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));

        var template = new ControlTemplate(typeof(ToggleButton));
        var border = new FrameworkElementFactory(typeof(Border), "Bg");
        border.SetValue(BackgroundProperty, new TemplateBindingExtension(BackgroundProperty));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        border.AppendChild(presenter);
        template.VisualTree = border;

        var selectedTrigger = new Trigger
        {
            Property = ToggleButton.IsCheckedProperty,
            Value = true,
            Setters =
            {
                new Setter(BackgroundProperty, AlbumRowSelectedBg),
                new Setter(ForegroundProperty, Brushes.White)
            }
        };
        var hoverTrigger = new Trigger
        {
            Property = ToggleButton.IsMouseOverProperty,
            Value = true,
            Setters =
            {
                new Setter(BackgroundProperty, AlbumRowHoverBg),
                new Setter(ForegroundProperty, Brushes.White)
            }
        };
        template.Triggers.Add(selectedTrigger);
        template.Triggers.Add(hoverTrigger);
        style.Setters.Add(new Setter(TemplateProperty, template));
        return style;
    }

    private void SelectAlbumRow(ToggleButton clicked, int? albumId)
    {
        // Uncheck every other row (they are not a radio group).
        foreach (UIElement child in AlbumList.Children)
        {
            if (child is ToggleButton tb && tb != clicked) tb.IsChecked = false;
        }

        _albumFilterId = albumId;
        _config.ArchivesAlbumFilterId = albumId;
        _favoritesOnly = false;
        _config.ArchivesFavoritesOnly = false;
        FavoritesToggle.IsChecked = false;
        AllPhotosToggle.IsChecked = true;

        RefreshGrid();
    }

    // --- New album ---

    private void NewAlbumButton_OnClick(object sender, RoutedEventArgs e)
    {
        var name = PromptForText("Nouvel album", "Nom de l'album", string.Empty);
        if (string.IsNullOrEmpty(name)) return;

        name = name.Trim();
        if (_albumRepo.GetAll().Any(a => string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            MessageBox.Show($"Un album « {name} » existe déjà.", "Nouvel album", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        _albumRepo.Add(new PhotoAlbum { Name = name, CreatedAt = DateTime.Now });
        BuildAlbumList();
        RefreshGrid();
    }

    // --- Import ---

    private async void ImportButton_OnClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Multiselect = true,
            Filter = MediaKinds.PicturesAndVideosFilter
        };
        ProfileDialogs.Quiet(dialog);
        if (dialog.ShowDialog() != true) return;
        await ImportFilesAsync(dialog.FileNames);
    }

    // « Générer… » (profile slot): for the open album, else with no album (the pictures kept go in « Tout »).
    private void GeneratePhotosButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is not { } owner) return;
        var album = _albumFilterId is int id && !_favoritesOnly ? _albumRepo.GetAll().FirstOrDefault(a => a.Id == id) : null;
        GenerateImageWindow.Open(owner, album?.Id, album?.Name);
    }

    // In a profile slot only: photos of the default root brought here (SlotIntakeWindow).
    private void IntakePhotosButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (SlotIntakeWindow.Show(this, SlotIntakeWindow.Kind.Photos) == 0) return;
        RefreshGrid();
        BuildAlbumList();
    }

    // --- Fullscreen viewer ---

    private void OpenViewer(Photo photo)
    {
        _viewerIndex = _filteredPhotos.FindIndex(p => p.Id == photo.Id);
        if (_viewerIndex < 0) return;

        ViewerOverlay.Visibility = Visibility.Visible;
        ShowPhotoAt(_viewerIndex);
        ViewerOverlay.Focus();
    }

    private void ShowPhotoAt(int index)
    {
        if (_filteredPhotos.Count == 0)
        {
            CloseViewer();
            return;
        }

        // Wrap around so the slideshow loops and arrow keys never dead-end.
        _viewerIndex = (index % _filteredPhotos.Count + _filteredPhotos.Count) % _filteredPhotos.Count;
        var photo = _filteredPhotos[_viewerIndex];

        SaveActiveItem();
        // A video plays in the picture's place; editing and upscaling are for pictures only.
        var isVideo = MediaKinds.IsVideo(photo.ImagePath);
        ViewerImage.Visibility = isVideo ? Visibility.Collapsed : Visibility.Visible;
        ViewerVideo.Visibility = isVideo ? Visibility.Visible : Visibility.Collapsed;
        if (isVideo)
        {
            ViewerImage.Source = null;
            ViewerVideo.Open(MediaStorage.ResolveFullPath(photo.ImagePath));
        }
        else
        {
            ViewerVideo.Close();
            _ = ShowViewerPictureAsync(photo);
        }
        ContinueSlideshow(isVideo);
        ViewerEditButton.Visibility = isVideo ? Visibility.Collapsed : Visibility.Visible;
        ViewerCounterText.Text = $"{_viewerIndex + 1} / {_filteredPhotos.Count}";
        ViewerObservationsButton.Content = ObservationsDialog.ButtonLabel(Observation.PhotoOwner, photo.Id);
        ViewerUpscaleButton.Visibility = UpscaleAction.Available && !isVideo && !UpscaleAction.IsUpscaled(photo.ImagePath) && !InUpscaledAlbum(photo) ? Visibility.Visible : Visibility.Collapsed;
        ViewerUpscaleStatus.Visibility = Visibility.Collapsed;
        ViewerRevertButton.Visibility = !isVideo && ImageEditing.IsEdited(photo.ImagePath) ? Visibility.Visible : Visibility.Collapsed;
        ViewerUndoButton.Visibility = !isVideo && ImageEditing.HasPreviousStep(photo.ImagePath) ? Visibility.Visible : Visibility.Collapsed;
        ViewerFinalButton.Visibility = ViewerRevertButton.Visibility;
        ShowLinkedVersions(photo);
        FillViewerFields(photo);
    }

    // The viewer's fields and album picker show this photo (nothing is saved).
    private void FillViewerFields(Photo photo)
    {
        _isRebuildingCombos = true;
        RebuildViewerAlbums(photo.AlbumId);
        ViewerTitleInput.Text = photo.Title;
        ViewerDescriptionInput.Text = photo.Description;
        ViewerDatePicker.SelectedDate = photo.TakenDate;
        ViewerTagsInput.Text = photo.Tags;
        ViewerFavoriteButton.Content = photo.IsFavorite ? "★" : "☆";
        ViewerAlbumCombo.SelectedIndex = ViewerAlbumCombo.Items.Cast<ComboBoxItem>().ToList()
            .FindIndex(i => (int?)i.Tag == photo.AlbumId);
        if (ViewerAlbumCombo.SelectedIndex < 0) ViewerAlbumCombo.SelectedIndex = 0;
        _isRebuildingCombos = false;
    }

    // The viewer's album picker was declared but never filled, so moving a photo between albums was
    // dead. Items hold ComboBoxItem (the selection handler and the index lookup both cast to it), so
    // they are built here instead of via ItemsSource, which would hand back the raw objects.
    // A put-away album (« Ranger l'album ») is not offered, unless the photo shown is already in it.
    private void RebuildViewerAlbums(int? current)
    {
        ViewerAlbumCombo.Items.Clear();
        ViewerAlbumCombo.Items.Add(new ComboBoxItem { Content = "Sans album", Tag = (int?)null });
        foreach (var album in _albumRepo.GetAll().Where(a => !a.IsHidden || a.Id == current).OrderBy(a => a.Name, FrenchOrder.Comparer))
        {
            ViewerAlbumCombo.Items.Add(new ComboBoxItem { Content = album.Name, Tag = (int?)album.Id });
        }
    }

    private static readonly System.Text.RegularExpressions.Regex UpscaledName =
        new(@"-x4(-\d+)?\.jpg$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    // « Autres versions (N) »: the photos linked to this one (PhotoRepository.GetLinked), as small pictures; a click
    // opens that one. Nothing when there are none.
    private void ShowLinkedVersions(Photo photo)
    {
        ViewerLinkedList.Children.Clear();
        IReadOnlyList<Photo> linked = MediaKinds.IsVideo(photo.ImagePath) ? [] : _photoRepo.GetLinked(photo.Id);
        ViewerLinkedPanel.Visibility = linked.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (linked.Count == 0) return;
        ViewerLinkedHeader.Text = $"AUTRES VERSIONS ({linked.Count})";
        var albums = _albumRepo.GetAll().ToDictionary(a => a.Id, a => a.Name);
        const double side = 64;
        foreach (var other in linked)
        {
            var image = new Image { Width = side, Height = side, Stretch = Stretch.UniformToFill };
            var full = MediaStorage.ResolveFullPath(other.ImagePath);
            lock (ThumbCache) { if (ThumbCache.TryGetValue(full, out var cached)) image.Source = cached; }
            if (image.Source is null)
                _ = Task.Run(() => LoadImage(full, ThumbnailDecodeWidth)).ContinueWith(t =>
                {
                    if (t.Result is { } source) image.Source = source;
                }, TaskScheduler.FromCurrentSynchronizationContext());
            var kind = other.Id == photo.VersionOfId ? "Origine" : UpscaledName.IsMatch(other.ImagePath) ? "×4" : "Version";
            var label = new TextBlock { Text = kind, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 2, 0, 0) };
            label.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
            var stack = new StackPanel();
            stack.Children.Add(new Border { Width = side, Height = side, ClipToBounds = true, Background = new SolidColorBrush(Color.FromRgb(0x1C, 0x1C, 0x34)), Child = image });
            stack.Children.Add(label);
            var where = other.AlbumId is int a && albums.TryGetValue(a, out var name) ? $"album « {name} »" : "sans album";
            var tile = new Button
            {
                Content = stack, Padding = new Thickness(2), Margin = new Thickness(0, 0, 6, 6), Background = Brushes.Transparent,
                BorderThickness = new Thickness(0), Cursor = Cursors.Hand,
                ToolTip = (other.Title.Length > 0 ? other.Title + " · " : "") + where + " · clic : l'ouvrir",
            };
            var target = other;
            tile.Click += (_, _) => OpenLinked(target);
            ViewerLinkedList.Children.Add(tile);
        }
    }

    // Opens a linked photo in the viewer. When the current filter hides it (another album, not a favourite, the
    // search), the grid goes back to every photo first.
    private void OpenLinked(Photo other)
    {
        SaveViewerFields();
        var index = _filteredPhotos.FindIndex(p => p.Id == other.Id);
        if (index < 0)
        {
            _albumFilterId = null;
            _config.ArchivesAlbumFilterId = null;
            _favoritesOnly = false;
            _config.ArchivesFavoritesOnly = false;
            FavoritesToggle.IsChecked = false;
            AllPhotosToggle.IsChecked = true;
            SearchInput.Text = string.Empty;
            BuildAlbumList();
            RefreshGrid();
            index = _filteredPhotos.FindIndex(p => p.Id == other.Id);
            if (index < 0) return;
        }
        ShowPhotoAt(index);
    }

    private Photo? CurrentPhoto =>
        _viewerIndex >= 0 && _viewerIndex < _filteredPhotos.Count ? _filteredPhotos[_viewerIndex] : null;

    private void CloseViewer()
    {
        ExitFullScreen();
        SaveViewerFields();
        StopSlideshow();
        ViewerOverlay.Visibility = Visibility.Collapsed;
        ViewerImage.Source = null;
        _viewerLoad++;
        _viewerPreload = null;
        ViewerVideo.Close();
        _viewerIndex = -1;
        // Forget the photo, or the next visit would reopen the one the user just closed.
        SaveActiveItem();

        if (_viewerFieldsSaved)
        {
            _viewerFieldsSaved = false;
            RefreshGrid();
        }
    }

    private void CloseViewerButton_OnClick(object sender, RoutedEventArgs e) => CloseViewer();

    private void PreviousButton_OnClick(object sender, RoutedEventArgs e) => StepPhoto(-1);
    private void NextButton_OnClick(object sender, RoutedEventArgs e) => StepPhoto(+1);

    // Moving to another photo keeps what was typed on this one: the fields are about to be overwritten.
    private void StepPhoto(int delta)
    {
        SaveViewerFields();
        ShowPhotoAt(_viewerIndex + delta);
    }

    // The viewer's text fields, written to the photo when they differ from it. The grid is rebuilt
    // once, when the viewer closes.
    private bool SaveViewerFields()
    {
        if (CurrentPhoto is not { } photo) return false;

        var title = ViewerTitleInput.Text.Trim();
        var description = ViewerDescriptionInput.Text.Trim();
        var tags = ViewerTagsInput.Text.Trim();
        var taken = ViewerDatePicker.SelectedDate;
        if ((photo.Title ?? string.Empty) == title && (photo.Description ?? string.Empty) == description
            && (photo.Tags ?? string.Empty) == tags && photo.TakenDate == taken) return false;

        photo.Title = title;
        photo.Description = description;
        photo.Tags = tags;
        photo.TakenDate = taken;
        _photoRepo.UpdateMetadata(photo.Id, photo.Title, photo.Description, photo.TakenDate, photo.Tags);
        _viewerFieldsSaved = true;
        return true;
    }

    // Leaving a field saves it (no « Enregistrer » to remember), with a brief « ✓ Enregistré ».
    private void ViewerField_OnLostFocus(object sender, RoutedEventArgs e)
    {
        if (SaveViewerFields()) FlashViewerSaved();
    }

    private void ViewerDatePicker_OnSelectedDateChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_isRebuildingCombos) return; // filled from the photo, not picked
        if (SaveViewerFields()) FlashViewerSaved();
    }

    private System.Windows.Threading.DispatcherTimer? _viewerSavedTimer;

    private void FlashViewerSaved()
    {
        ViewerSavedText.Visibility = Visibility.Visible;
        if (_viewerSavedTimer is null)
        {
            _viewerSavedTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            _viewerSavedTimer.Tick += (_, _) => { _viewerSavedTimer.Stop(); ViewerSavedText.Visibility = Visibility.Hidden; };
        }
        _viewerSavedTimer.Stop();
        _viewerSavedTimer.Start();
    }

    private bool _viewerFieldsSaved;

    // Escape closes the viewer; arrows navigate. Handled so Escape doesn't bubble up and close
    // the whole Archives section while the viewer is open.
    private void ViewerOverlay_OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        // In a text field the arrows move the caret and Delete erases a character.
        if (e.Key != Key.Escape && e.OriginalSource is TextBoxBase) return;

        switch (e.Key)
        {
            case Key.Escape when _fullScreen is not null:
                ExitFullScreen();
                e.Handled = true;
                break;
            case Key.F or Key.F11:
                ToggleFullScreen();
                e.Handled = true;
                break;
            case Key.Escape:
                CloseViewer();
                e.Handled = true;
                break;
            case Key.Left:
                StepPhoto(-1);
                e.Handled = true;
                break;
            case Key.Right:
                StepPhoto(+1);
                e.Handled = true;
                break;
            case Key.Delete:
                DeleteCurrentPhoto();
                e.Handled = true;
                break;
            case Key.Space when ViewerVideo.Visibility == Visibility.Visible:
                ViewerVideo.TogglePlay();
                e.Handled = true;
                break;
        }
    }

    // ---- Slideshow: a picture stays the chosen time (« 3 s » cycles 2 / 3 / 5 / 10 s); a video plays to its end. ----

    private bool _slideshowOn;
    private static readonly int[] SlideshowChoices = [2, 3, 5, 10];

    private static int SlideshowSeconds(int stored) => SlideshowChoices.Contains(stored) ? stored : 3;

    private void SlideshowButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_slideshowOn) StopSlideshow();
        else StartSlideshow();
    }

    private void SlideshowSpeedButton_OnClick(object sender, RoutedEventArgs e)
    {
        var now = SlideshowSeconds(_config.ArchivesSlideshowSeconds);
        var next = SlideshowChoices[(Array.IndexOf(SlideshowChoices, now) + 1) % SlideshowChoices.Length];
        _config.ArchivesSlideshowSeconds = next;
        _slideshowTimer.Interval = TimeSpan.FromSeconds(next);
        ShowSlideshowSpeed();
    }

    private void ShowSlideshowSpeed() => SlideshowSpeedButton.Content = $"{SlideshowSeconds(_config.ArchivesSlideshowSeconds)} s";

    private void StartSlideshow()
    {
        _slideshowOn = true;
        SlideshowButton.Content = "❚❚ Pause";
        ContinueSlideshow(ViewerVideo.Visibility == Visibility.Visible);
    }

    private void StopSlideshow()
    {
        _slideshowOn = false;
        _slideshowTimer.Stop();
        SlideshowButton.Content = "▶ Diaporama";
    }

    // Called for every photo shown: a picture restarts the countdown, a video that can play plays and the countdown waits.
    private void ContinueSlideshow(bool isVideo)
    {
        if (!_slideshowOn) return;
        _slideshowTimer.Stop();
        if (isVideo && ViewerVideo.HasMedia) ViewerVideo.Play();
        else _slideshowTimer.Start();
    }

    // ---- Viewer picture: the thumbnail at once, a quick 1800 px decode, then the full resolution under the same zoom
    // (as References); the next photo's quick decode is made ahead so stepping through feels instant. ----

    private int _viewerLoad;
    private (string Path, BitmapImage Image)? _viewerPreload;
    private const int ViewerFastWidth = 1800;

    private async Task ShowViewerPictureAsync(Photo photo)
    {
        var load = ++_viewerLoad;
        var path = MediaStorage.ResolveFullPath(photo.ImagePath);
        BitmapImage? fast = null;
        if (_viewerPreload is { } ahead && string.Equals(ahead.Path, path, StringComparison.OrdinalIgnoreCase)) fast = ahead.Image;
        if (fast is null)
        {
            BitmapImage? thumb;
            lock (ThumbCache) ThumbCache.TryGetValue(path, out thumb);
            ViewerImage.Source = thumb;
            fast = await Task.Run(() => LoadImage(path, ViewerFastWidth));
            if (load != _viewerLoad) return;
        }
        ViewerImage.Source = fast;
        if (fast is null) return;
        PreloadNextViewerPicture(load);
        var full = await Task.Run(() => LoadImage(path));
        if (load == _viewerLoad && full is not null && ViewerOverlay.Visibility == Visibility.Visible) ViewerImage.ReplaceSource(full);
    }

    private void PreloadNextViewerPicture(int load)
    {
        if (_filteredPhotos.Count < 2) return;
        var next = _filteredPhotos[(_viewerIndex + 1) % _filteredPhotos.Count];
        if (MediaKinds.IsVideo(next.ImagePath)) return;
        var path = MediaStorage.ResolveFullPath(next.ImagePath);
        if (_viewerPreload is { } ahead && string.Equals(ahead.Path, path, StringComparison.OrdinalIgnoreCase)) return;
        _ = Task.Run(() => LoadImage(path, ViewerFastWidth)).ContinueWith(t =>
        {
            if (load == _viewerLoad && t.Result is { } image) _viewerPreload = (path, image);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private void ViewerFavoriteButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (CurrentPhoto is not { } photo) return;

        photo.IsFavorite = !photo.IsFavorite;
        _photoRepo.SetFavorite(photo.Id, photo.IsFavorite);
        ViewerFavoriteButton.Content = photo.IsFavorite ? "★" : "☆";

        // A photo unfavorited while filtering to favorites should leave the current set.
        if (_favoritesOnly && !photo.IsFavorite)
        {
            RefreshGrid();
            ShowPhotoAt(_viewerIndex);
        }
    }

    private void ViewerAlbumCombo_OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isRebuildingCombos || CurrentPhoto is not { } photo) return;

        var albumId = (ViewerAlbumCombo.SelectedItem as ComboBoxItem)?.Tag as int?;
        photo.AlbumId = albumId;
        _photoRepo.SetAlbum(photo.Id, albumId);

        // Reassigning out of the currently filtered album drops it from the set.
        if (_albumFilterId is not null && _albumFilterId != albumId)
        {
            RefreshGrid();
            ShowPhotoAt(_viewerIndex);
        }
    }

    private void DeletePhotoButton_OnClick(object sender, RoutedEventArgs e) => DeleteCurrentPhoto();

    private async void ViewerUpscaleButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (CurrentPhoto is not { } photo) return;
        ViewerUpscaleStatus.Visibility = Visibility.Collapsed;
        await UpscaleAction.RequestAsync(ViewerUpscaleButton, "Photo", photo.Id, message =>
        {
            ViewerUpscaleStatus.Text = message;
            ViewerUpscaleStatus.Visibility = Visibility.Visible;
        });
    }

    private void ViewerEditButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (CurrentPhoto is not { } photo) return;
        SaveViewerFields(); // the viewer is about to be refilled from the row
        if (ImageEditing.Edit(this, "Photo", photo.Id) is null) return;
        ReloadAfterImageChange();
    }

    private void ViewerUndoButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (CurrentPhoto is not { } photo) return;
        SaveViewerFields();
        if (ImageEditing.Undo(this, "Photo", photo.Id) is null) return;
        ReloadAfterImageChange();
    }

    private void ViewerRevertButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (CurrentPhoto is not { } photo) return;
        SaveViewerFields();
        if (ImageEditing.Revert(this, "Photo", photo.Id) is null) return;
        ReloadAfterImageChange();
    }

    private void ViewerFinalButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (CurrentPhoto is not { } photo) return;
        SaveViewerFields();
        if (ImageEditing.MakeFinal(this, "Photo", photo.Id) is null) return;
        ReloadAfterImageChange();
    }

    // The row now points at another file: grid and viewer show it, on the same photo.
    private void ReloadAfterImageChange()
    {
        var id = CurrentPhoto?.Id;
        RefreshGrid();
        var index = _filteredPhotos.FindIndex(p => p.Id == id);
        ShowPhotoAt(index >= 0 ? index : _viewerIndex);
    }

    private void ViewerObservationsButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (CurrentPhoto is not { } photo) return;
        ObservationsDialog.Open(this, Observation.PhotoOwner, photo.Id, photo.Title.Length > 0 ? photo.Title : "(photo sans titre)");
        ViewerObservationsButton.Content = ObservationsDialog.ButtonLabel(Observation.PhotoOwner, photo.Id);
    }

    private void DeleteCurrentPhoto()
    {
        if (CurrentPhoto is not { } photo) return;

        // To the bin: the row stays (with its file, observations and links) until it is removed for good.
        if (!ConfirmDelete.ToBin("Supprimer cette photo ?", "Photo", photo.Id)) return;

        var deletedIndex = _viewerIndex;
        ViewerImage.Source = null;
        ViewerVideo.Close();

        RefreshGrid();

        if (_filteredPhotos.Count == 0) CloseViewer();
        else ShowPhotoAt(deletedIndex);
    }
}

