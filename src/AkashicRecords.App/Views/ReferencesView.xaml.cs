using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AkashicRecords.Domain;
using AkashicRecords.Infrastructure.Persistence;
using AkashicRecords.Infrastructure.Web;

namespace AkashicRecords.App.Views;

// Journaux → Références (PC). Same model as the phone: boards (« À trier » = not filed), search on two free
// sources, and — the PC's « Partager → Akashic » — drag-and-drop or Ctrl+V of an image, an image file or a link.
// Boards and images sync between devices like every other row (RefBoard, RefImage). In the viewer: ‹ › (or the arrow
// keys) step through the images shown, « Titre et auteur… » edits them; the box after the boards filters the one shown.
public partial class ReferencesView : UserControl
{
    private const int All = -1;
    private const int Unsorted = -2;
    private const double TargetColumnWidth = 240;

    private readonly RefBoardRepository _boardRepository = new(new SqliteConnectionFactory());
    private readonly RefImageRepository _imageRepository = new(new SqliteConnectionFactory());
    private readonly ObservationRepository _observationRepository = new(new SqliteConnectionFactory());

    private IReadOnlyList<RefBoard> _boards = Array.Empty<RefBoard>();
    private IReadOnlyList<RefImage> _images = Array.Empty<RefImage>();
    private int _filter = All;

    // Search mode (null query = boards).
    private string? _query;
    private int _page = 1;
    private readonly List<ReferenceHit> _hits = new();
    private readonly HashSet<string> _enabledSources = new(ReferenceImageSearch.Sources);
    private readonly HashSet<string> _savedUrls = new();
    private CancellationTokenSource? _searchCts;

    // Inline board naming: null = closed, 0 = new board, else the board being renamed.
    private int? _naming;

    // What the viewer shows: a saved image or a search hit.
    private RefImage? _viewing;
    private ReferenceHit? _previewing;
    private bool _fillingViewer;
    private IReadOnlyList<RefImage> _shownSaved = Array.Empty<RefImage>();
    private readonly TextBox _boardFilter = new() { Width = 170, Margin = new Thickness(10, 0, 0, 4), ToolTip = "Filtrer les images affichées (titre, auteur, source)" };

    // Thumbnails of web images, fetched with our own client (a descriptive User-Agent, which Wikimedia requires).
    private static readonly Dictionary<string, BitmapSource> RemoteCache = new();
    private static readonly SemaphoreSlim RemoteGate = new(6);

    public ReferencesView()
    {
        InitializeComponent();
        foreach (var source in ReferenceImageSearch.Sources)
        {
            var toggle = new ToggleButton
            {
                Content = source, IsChecked = true, Margin = new Thickness(4, 0, 0, 0),
            };
            // Resolved live, so the section's Nouveau dictionary restyles it once the view is in the tree.
            toggle.SetResourceReference(StyleProperty, "MiniToggleButtonStyle");
            toggle.Click += (_, _) =>
            {
                if (toggle.IsChecked == true) _enabledSources.Add(source); else _enabledSources.Remove(source);
                if (_query is not null) StartSearch(_query);
            };
            SourcesPanel.Children.Add(toggle);
        }
        // The in-box hint, shown while the field is empty (TextBox has no placeholder).
        SearchInput.TextChanged += (_, _) => SearchHint.Visibility = SearchInput.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        _boardFilter.SetResourceReference(StyleProperty, "DarkTextBoxStyle");
        TextHint.SetText(_boardFilter, "Filtrer ce tableau");
        _boardFilter.TextChanged += (_, _) => { if (_query is null) ShowSaved(); };
        Sketch.Closed += () => ShowSketch(false);
        Sketch.ImageOpened += OpenImage;
        Loaded += (_, _) => Refresh();
    }

    /// <summary>One of the « Séance de croquis » pages, for a headless capture (see App --screenshot).</summary>
    public void ShowSketchForScreenshot(string page) => Loaded += (_, _) =>
    {
        ShowSketch(true);
        Sketch.ShowForScreenshot(page);
    };

    // « Séance de croquis » (SketchPanel) takes the place of the boards while open.
    private void ShowSketch(bool on)
    {
        Sketch.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        BoardsPage.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        if (on) Sketch.Open(_filter);
        else { Refresh(); Focus(); }
    }

    // ---- Boards ----

    public void Refresh()
    {
        _boards = _boardRepository.GetAll();
        _images = _imageRepository.GetAll();
        if (_filter >= 0 && _boards.All(b => b.Id != _filter)) _filter = All;
        BuildBoardsBar();
        if (_query is null) ShowSaved();
        if (Sketch.Visibility == Visibility.Visible) Sketch.Refresh();
    }

    private void BuildBoardsBar()
    {
        BoardsBar.Children.Clear();
        BoardsBar.Visibility = _query is null ? Visibility.Visible : Visibility.Collapsed;
        AddChip($"Tout · {_images.Count}", _filter == All, () => _filter = All);
        AddChip($"À trier · {_images.Count(i => i.BoardId is null)}", _filter == Unsorted, () => _filter = Unsorted);
        foreach (var b in _boards)
        {
            var id = b.Id;
            AddChip($"{b.Title} · {_images.Count(i => i.BoardId == id)}", _filter == id, () => _filter = id);
        }

        // The filter box (title, author, source) of the board shown; kept across rebuilds.
        if (_boardFilter.Parent is Panel old) old.Children.Remove(_boardFilter);
        BoardsBar.Children.Add(_boardFilter);
        if (_naming is not null)
        {
            var input = new TextBox
            {
                Width = 180, Margin = new Thickness(4, 0, 0, 4), Style = (Style)FindResource("DarkTextBoxStyle"),
                Text = _naming > 0 ? _boards.FirstOrDefault(b => b.Id == _naming)?.Title ?? "" : "",
            };
            TextHint.SetText(input, "Nom du tableau");
            input.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter) CommitName(input.Text);
                else if (e.Key == Key.Escape) { _naming = null; BuildBoardsBar(); }
            };
            BoardsBar.Children.Add(input);
            AddAction("OK", () => CommitName(input.Text));
            Dispatcher.BeginInvoke(() => { input.Focus(); input.SelectAll(); }, System.Windows.Threading.DispatcherPriority.Input);
        }
        else
        {
            AddAction("+ Tableau", () => { _naming = 0; BuildBoardsBar(); });
            if (_images.Count > 0) AddAction("Séance de croquis", () => ShowSketch(true));
            if (_filter >= 0)
            {
                AddAction("Renommer", () => { _naming = _filter; BuildBoardsBar(); });
                AddAction("Supprimer le tableau", DeleteCurrentBoard);
            }
        }
    }

    private void AddChip(string text, bool selected, Action select)
    {
        var chip = new Button
        {
            Content = text, Margin = new Thickness(0, 0, 6, 4), Style = (Style)FindResource("ChipButtonStyle"),
        };
        // Nouveau (References.xaml) has its own selected chip; Classique tints the plain one, as before.
        if (selected && TryFindResource("Rd.Ref.ChipSelected") is Style selectedStyle) chip.Style = selectedStyle;
        else if (selected) chip.Background = (Brush)FindResource("AccentSoftBrush");
        chip.Click += (_, _) => { select(); BuildBoardsBar(); ShowSaved(); };
        BoardsBar.Children.Add(chip);
    }

    private void AddAction(string text, Action action)
    {
        var button = new Button { Content = text, Margin = new Thickness(4, 0, 0, 4), Style = (Style)FindResource("SecondaryButtonStyle") };
        button.Click += (_, _) => action();
        BoardsBar.Children.Add(button);
    }

    private void CommitName(string name)
    {
        name = name.Trim();
        if (name.Length > 0)
        {
            if (_naming == 0) _filter = _boardRepository.Add(name);
            else if (_naming is int id) _boardRepository.Rename(id, name);
        }
        _naming = null;
        Refresh();
    }

    private void DeleteCurrentBoard()
    {
        var board = _boards.FirstOrDefault(b => b.Id == _filter);
        if (board is null) return;
        var ok = MessageBox.Show($"Supprimer le tableau « {board.Title} » ? Ses images vont dans À trier.", "Références",
            MessageBoxButton.OKCancel, MessageBoxImage.Question);
        if (ok != MessageBoxResult.OK) return;
        _boardRepository.Delete(board.Id);
        _filter = Unsorted;
        Refresh();
    }

    private void ShowSaved()
    {
        MoreButton.Visibility = Visibility.Collapsed;
        var shown = _filter switch
        {
            All => _images,
            Unsorted => _images.Where(i => i.BoardId is null).ToList(),
            _ => _images.Where(i => i.BoardId == _filter).ToList(),
        };
        var words = _boardFilter.Text.Trim();
        if (words.Length > 0)
            shown = shown.Where(i => i.Title.Contains(words, StringComparison.OrdinalIgnoreCase) || i.Author.Contains(words, StringComparison.OrdinalIgnoreCase)
                                     || i.Source.Contains(words, StringComparison.OrdinalIgnoreCase)).ToList();
        _shownSaved = shown;
        SetStatus(_images.Count == 0
            ? "Aucune image pour l'instant. Cherche-en ci-dessus, ou glisse ici une image, un fichier ou un lien " +
              "(depuis le navigateur, Pinterest…), ou colle-la avec Ctrl+V."
            : shown.Count == 0 ? (words.Length > 0 ? "Aucune image ne correspond au filtre." : "Rien dans ce tableau.") : null);
        Layout(shown.Select(img => new Tile(
            img.Width, img.Height,
            () => LoadLocalAsync(img.ImagePath),
            () => OpenSaved(img))).ToList());
    }

    // ---- Masonry layout ----

    private sealed record Tile(int Width, int Height, Func<Task<BitmapSource?>> Load, Action Open);

    private List<Tile> _tiles = new();

    private void Layout(List<Tile> tiles)
    {
        _tiles = tiles;
        var width = Math.Max(200, GridScroll.ActualWidth - 20);
        var count = Math.Max(2, (int)(width / TargetColumnWidth));
        var columnWidth = width / count;
        Columns.Children.Clear();
        Columns.ColumnDefinitions.Clear();
        var stacks = new StackPanel[count];
        var heights = new double[count];
        for (var c = 0; c < count; c++)
        {
            Columns.ColumnDefinitions.Add(new ColumnDefinition());
            stacks[c] = new StackPanel { Margin = new Thickness(3, 0, 3, 0) };
            Grid.SetColumn(stacks[c], c);
            Columns.Children.Add(stacks[c]);
        }

        foreach (var tile in tiles)
        {
            var ratio = tile.Width > 0 && tile.Height > 0 ? Math.Clamp((double)tile.Height / tile.Width, 0.4, 2.5) : 1.0;
            var height = (columnWidth - 6) * ratio;
            var shortest = Array.IndexOf(heights, heights.Min());
            var image = new Image { Stretch = Stretch.UniformToFill };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
            var border = new Border
            {
                Height = height, CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 0, 0, 6),
                Background = TryFindResource("Rd.Ref.Placeholder") as Brush ?? (Brush)FindResource("Surface2Brush"), ClipToBounds = true, Cursor = Cursors.Hand,
                Child = image,
            };
            border.Clip = new RectangleGeometry(new Rect(0, 0, columnWidth - 6, height), 8, 8);
            border.MouseLeftButtonUp += (_, _) => tile.Open();
            stacks[shortest].Children.Add(border);
            heights[shortest] += height + 6;
            _ = FillAsync(image, border, tile, columnWidth - 6);
        }
    }

    private static async Task FillAsync(Image image, Border border, Tile tile, double width)
    {
        var bitmap = await tile.Load();
        if (bitmap is null) return;
        image.Source = bitmap;
        // The source gave no size: the tile takes the picture's own shape once it is known.
        if (tile.Width <= 0 || tile.Height <= 0)
        {
            var height = width * Math.Clamp(bitmap.PixelHeight / (double)Math.Max(1, bitmap.PixelWidth), 0.4, 2.5);
            border.Height = height;
            border.Clip = new RectangleGeometry(new Rect(0, 0, width, height), 8, 8);
        }
    }

    private double _lastLayoutWidth;

    private void GridScroll_OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (Math.Abs(e.NewSize.Width - _lastLayoutWidth) < 40) return;
        _lastLayoutWidth = e.NewSize.Width;
        Layout(_tiles);
    }

    private void GridScroll_OnScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        // Near the bottom of the results: the next page comes by itself.
        if (_query is not null && MoreButton.Visibility == Visibility.Visible && e.VerticalOffset > 0 &&
            e.VerticalOffset + e.ViewportHeight > e.ExtentHeight - 300)
            LoadMore();
    }

    // ---- Search ----

    // « Chercher » (Nouveau): the same as Entrée in the field.
    private void SearchButton_OnClick(object sender, RoutedEventArgs e)
    {
        var q = SearchInput.Text.Trim();
        if (q.Length == 0) { BackToBoards(); return; }
        StartSearch(q);
    }

    private void SearchInput_OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        var q = SearchInput.Text.Trim();
        if (q.Length == 0) { BackToBoards(); return; }
        StartSearch(q);
    }

    private void StartSearch(string query)
    {
        _query = query;
        _page = 1;
        _hits.Clear();
        BackToBoardsButton.Visibility = Visibility.Visible;
        BoardsBar.Visibility = Visibility.Collapsed;
        Layout(new List<Tile>());
        _ = RunSearchAsync();
    }

    private bool _searching;

    private void LoadMore()
    {
        if (_searching) return;
        _page++;
        _ = RunSearchAsync();
    }

    private void MoreButton_OnClick(object sender, RoutedEventArgs e) => LoadMore();

    private async Task RunSearchAsync()
    {
        _searchCts?.Cancel();
        var cts = _searchCts = new CancellationTokenSource();
        var query = _query!;
        var page = _page;
        if (_enabledSources.Count == 0) { SetStatus("Choisis au moins une source."); return; }
        _searching = true;
        MoreButton.Visibility = Visibility.Collapsed;
        SetStatus(_hits.Count == 0 ? "Recherche…" : null);
        var sources = ReferenceImageSearch.Sources.Where(_enabledSources.Contains).ToList();
        var tasks = sources
            .Select(async s => (Source: s, Hits: await ReferenceImageSearch.SearchAsync(s, query, page, cts.Token)))
            .ToList();
        var lists = new List<IReadOnlyList<ReferenceHit>>();
        var failed = new List<string>();
        foreach (var t in tasks)
        {
            try { lists.Add((await t).Hits); }
            catch (OperationCanceledException) when (cts.IsCancellationRequested) { _searching = false; return; }
            catch (Exception) { failed.Add(sources[tasks.IndexOf(t)]); }
        }
        if (cts.IsCancellationRequested || query != _query) { _searching = false; return; }

        // Interleaved, so the first screen shows every source.
        var merged = new List<ReferenceHit>();
        for (var i = 0; i < (lists.Count == 0 ? 0 : lists.Max(l => l.Count)); i++)
            foreach (var l in lists) if (i < l.Count) merged.Add(l[i]);
        var known = _hits.Select(h => h.FullUrl).ToHashSet();
        _hits.AddRange(merged.Where(h => known.Add(h.FullUrl)));

        var status = new List<string>();
        if (failed.Count > 0) status.Add("Pas de réponse de : " + string.Join(", ", failed));
        if (_hits.Count == 0) status.Add($"Aucune image trouvée pour « {query} ».");
        SetStatus(status.Count > 0 ? string.Join(" ", status) : null);
        MoreButton.Visibility = merged.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        Layout(_hits.Select(h => new Tile(h.Width, h.Height, () => LoadRemoteAsync(h.ThumbUrl), () => OpenHit(h))).ToList());
        _searching = false;
    }

    private void BackToBoardsButton_OnClick(object sender, RoutedEventArgs e) => BackToBoards();

    private void BackToBoards()
    {
        _searchCts?.Cancel();
        _query = null;
        _hits.Clear();
        BackToBoardsButton.Visibility = Visibility.Collapsed;
        Refresh();
    }

    // ---- Viewer ----

    private void OpenSaved(RefImage img)
    {
        _viewing = img;
        _previewing = null;
        ViewerTitle.Text = img.Title;
        ViewerMeta.Text = string.Join(" · ", new[] { img.Author, img.Source }.Where(s => !string.IsNullOrWhiteSpace(s)));
        ViewerSaveButton.Visibility = Visibility.Collapsed;
        ViewerDeleteButton.Visibility = Visibility.Visible;
        ViewerObservationsButton.Visibility = Visibility.Visible;
        ViewerObservationsButton.Content = ObservationsDialog.ButtonLabel(Observation.RefImageOwner, img.Id);
        ViewerUpscaleButton.Visibility = UpscaleAction.Available && !UpscaleAction.IsUpscaled(img.ImagePath) ? Visibility.Visible : Visibility.Collapsed;
        ViewerRenameButton.Visibility = Visibility.Visible;
        ViewerPreviousButton.Visibility = ViewerNextButton.Visibility = _shownSaved.Count > 1 && _shownSaved.Any(i => i.Id == img.Id) ? Visibility.Visible : Visibility.Collapsed;
        ViewerEditButton.Visibility = Visibility.Visible;
        ViewerRevertButton.Visibility = ImageEditing.IsEdited(img.ImagePath) ? Visibility.Visible : Visibility.Collapsed;
        ViewerUndoButton.Visibility = ImageEditing.HasPreviousStep(img.ImagePath) ? Visibility.Visible : Visibility.Collapsed;
        ViewerFinalButton.Visibility = ViewerRevertButton.Visibility;
        ViewerStatus.Visibility = Visibility.Collapsed;
        ViewerSourceButton.Visibility = (img.PageUrl ?? img.SourceUrl) is null ? Visibility.Collapsed : Visibility.Visible;
        FillBoardCombo(img.BoardId);
        ViewerImage.Source = null;
        Viewer.Visibility = Visibility.Visible;
        _ = ShowSavedAsync(img);
    }

    // A quick 1800 px decode first, then the full resolution swapped in under the same zoom, so zooming in stays sharp.
    private async Task ShowSavedAsync(RefImage img)
    {
        var path = MediaStorage.ResolveFullPath(img.ImagePath);
        var fast = await Task.Run(() => DecodeFile(path, 1800));
        if (_viewing != img) return;
        ViewerImage.Source = fast;
        if (fast is null) return;
        var full = await Task.Run(() => DecodeFile(path, 0));
        if (_viewing == img && full is not null && Viewer.Visibility == Visibility.Visible) ViewerImage.ReplaceSource(full);
    }

    // A search hit opens on its thumbnail; the full picture is fetched behind it for zooming in.
    private async Task ShowHitFullAsync(ReferenceHit hit)
    {
        try
        {
            var (bytes, _) = await ReferenceImageSearch.DownloadAsync(hit.FullUrl);
            var full = await Task.Run(() =>
            {
                var b = new BitmapImage();
                b.BeginInit();
                b.CacheOption = BitmapCacheOption.OnLoad;
                if (hit.Width > 6000) b.DecodePixelWidth = 6000; // museum masters can be huge: plenty to zoom into
                b.StreamSource = new MemoryStream(bytes);
                b.EndInit();
                b.Freeze();
                return (BitmapSource)b;
            });
            if (_previewing == hit && Viewer.Visibility == Visibility.Visible) ViewerImage.ReplaceSource(full);
        }
        catch
        {
            // The thumbnail stays.
        }
    }

    private void OpenHit(ReferenceHit hit)
    {
        _viewing = null;
        _previewing = hit;
        ViewerTitle.Text = hit.Title;
        ViewerMeta.Text = string.Join(" · ", new[] { hit.Author, hit.Source }.Where(s => !string.IsNullOrWhiteSpace(s)));
        var saved = _savedUrls.Contains(hit.FullUrl);
        ViewerSaveButton.Visibility = Visibility.Visible;
        ViewerSaveButton.IsEnabled = !saved;
        ViewerSaveButton.Content = saved ? "✓ Enregistrée" : "Enregistrer";
        ViewerDeleteButton.Visibility = Visibility.Collapsed;
        ViewerObservationsButton.Visibility = Visibility.Collapsed; // a search hit is not saved yet
        ViewerUpscaleButton.Visibility = Visibility.Collapsed;
        ViewerEditButton.Visibility = Visibility.Collapsed;
        ViewerRenameButton.Visibility = ViewerPreviousButton.Visibility = ViewerNextButton.Visibility = Visibility.Collapsed;
        ViewerRevertButton.Visibility = Visibility.Collapsed;
        ViewerFinalButton.Visibility = Visibility.Collapsed;
        ViewerStatus.Visibility = Visibility.Collapsed;
        ViewerSourceButton.Visibility = hit.PageUrl is null ? Visibility.Collapsed : Visibility.Visible;
        FillBoardCombo(_filter >= 0 ? _filter : null);
        ViewerImage.Source = RemoteCache.TryGetValue(hit.ThumbUrl, out var thumb) ? thumb : null;
        Viewer.Visibility = Visibility.Visible;
        _ = ShowHitFullAsync(hit);
    }

    private void FillBoardCombo(int? selected)
    {
        _fillingViewer = true;
        ViewerBoard.Items.Clear();
        ViewerBoard.Items.Add(new ComboBoxItem { Content = "À trier", Tag = null });
        foreach (var b in _boards) ViewerBoard.Items.Add(new ComboBoxItem { Content = b.Title, Tag = b.Id });
        ViewerBoard.SelectedItem = ViewerBoard.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (int?)i.Tag == selected) ?? ViewerBoard.Items[0];
        _fillingViewer = false;
    }

    private int? SelectedBoard => (ViewerBoard.SelectedItem as ComboBoxItem)?.Tag as int?;

    private void ViewerBoard_OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_fillingViewer || _viewing is null) return;
        _imageRepository.Move(_viewing.Id, SelectedBoard);
        _viewing.BoardId = SelectedBoard;
        _images = _imageRepository.GetAll();
        BuildBoardsBar();
    }

    private async void ViewerSave_OnClick(object sender, RoutedEventArgs e)
    {
        if (_previewing is not { } hit) return;
        ViewerSaveButton.IsEnabled = false;
        ViewerSaveButton.Content = "…";
        try
        {
            await SaveFromUrlAsync(hit.FullUrl, hit.ThumbUrl, hit.PageUrl, hit.Title, hit.Author, hit.Source, SelectedBoard);
            _savedUrls.Add(hit.FullUrl);
            ViewerSaveButton.Content = "✓ Enregistrée";
            Viewer.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            ViewerSaveButton.IsEnabled = true;
            ViewerSaveButton.Content = "Enregistrer";
            MessageBox.Show("Échec : " + ex.Message, "Références", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void ViewerSource_OnClick(object sender, RoutedEventArgs e)
    {
        var url = _viewing is not null ? _viewing.PageUrl ?? _viewing.SourceUrl : _previewing?.PageUrl;
        if (url is null) return;
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { /* no browser */ }
    }

    private void ViewerDelete_OnClick(object sender, RoutedEventArgs e)
    {
        if (_viewing is not { } img) return;
        if (!ConfirmDelete.ToBin("Supprimer cette image ?", "RefImage", img.Id)) return;
        Viewer.Visibility = Visibility.Collapsed;
        _viewing = null;
        Refresh();
    }

    private void ViewerObservations_OnClick(object sender, RoutedEventArgs e)
    {
        if (_viewing is not { } img) return;
        ObservationsDialog.Open(this, Observation.RefImageOwner, img.Id, img.Title.Length > 0 ? img.Title : "(image sans titre)");
        ViewerObservationsButton.Content = ObservationsDialog.ButtonLabel(Observation.RefImageOwner, img.Id);
    }

    private async void ViewerUpscale_OnClick(object sender, RoutedEventArgs e)
    {
        if (_viewing is not { } img) return;
        ViewerStatus.Visibility = Visibility.Collapsed;
        await UpscaleAction.RequestAsync(ViewerUpscaleButton, "RefImage", img.Id, message =>
        {
            if (_viewing != img) { SetStatus(message); return; } // the viewer moved on: said under the boards
            ViewerStatus.Text = message;
            ViewerStatus.Visibility = Visibility.Visible;
        });
    }

    private void ViewerEdit_OnClick(object sender, RoutedEventArgs e)
    {
        if (_viewing is not { } img) return;
        ReopenAfterImageChange(img, ImageEditing.Edit(this, "RefImage", img.Id));
    }

    private void ViewerUndo_OnClick(object sender, RoutedEventArgs e)
    {
        if (_viewing is not { } img) return;
        ReopenAfterImageChange(img, ImageEditing.Undo(this, "RefImage", img.Id));
    }

    private void ViewerRevert_OnClick(object sender, RoutedEventArgs e)
    {
        if (_viewing is not { } img) return;
        ReopenAfterImageChange(img, ImageEditing.Revert(this, "RefImage", img.Id));
    }

    private void ViewerFinal_OnClick(object sender, RoutedEventArgs e)
    {
        if (_viewing is not { } img) return;
        ReopenAfterImageChange(img, ImageEditing.MakeFinal(this, "RefImage", img.Id));
    }

    // The row now points at another file (and has its size): boards and viewer show it.
    private void ReopenAfterImageChange(RefImage img, ImageEditOutcome? outcome)
    {
        if (outcome is null) return;
        Refresh();
        if (_images.FirstOrDefault(i => i.Id == img.Id) is { } updated) OpenSaved(updated);
    }

    // ‹ / › : the previous or next image of those shown (board and filter), looping.
    private void ViewerPrevious_OnClick(object sender, RoutedEventArgs e) => StepSaved(-1);
    private void ViewerNext_OnClick(object sender, RoutedEventArgs e) => StepSaved(1);

    private void StepSaved(int delta)
    {
        if (_viewing is null || _shownSaved.Count < 2) return;
        var at = _shownSaved.ToList().FindIndex(i => i.Id == _viewing.Id);
        if (at < 0) return;
        OpenSaved(_shownSaved[((at + delta) % _shownSaved.Count + _shownSaved.Count) % _shownSaved.Count]);
    }

    private void ViewerRename_OnClick(object sender, RoutedEventArgs e)
    {
        if (_viewing is not { } img) return;
        var title = ThemedDialog.Field(img.Title);
        var author = ThemedDialog.Field(img.Author);
        var body = new StackPanel();
        body.Children.Add(ThemedDialog.Label("Titre"));
        body.Children.Add(title);
        body.Children.Add(ThemedDialog.Label("Auteur", 10));
        body.Children.Add(author);
        if (!ThemedDialog.Show(this, null, "Titre et auteur", body, "Enregistrer", title)) return;
        _imageRepository.SetTitleAuthor(img.Id, title.Text.Trim(), author.Text.Trim());
        Refresh();
        if (_images.FirstOrDefault(i => i.Id == img.Id) is { } updated) OpenSaved(updated);
    }

    // Opens a saved image in the viewer by id (a global-search hit, or a card of a project's Fil).
    public void OpenImage(int imageId)
    {
        if (_query is not null) BackToBoards();
        _images = _imageRepository.GetAll();
        _boards = _boardRepository.GetAll();
        if (_images.FirstOrDefault(i => i.Id == imageId) is { } img) OpenSaved(img);
    }

    private void ViewerClose_OnClick(object sender, RoutedEventArgs e) => Viewer.Visibility = Visibility.Collapsed;

    private void Viewer_OnBackgroundClick(object sender, MouseButtonEventArgs e) => Viewer.Visibility = Visibility.Collapsed;

    private void ViewerCard_OnMouseDown(object sender, MouseButtonEventArgs e) => e.Handled = true; // clicks on the card stay

    // ---- Drop / paste: the PC's « Partager → Akashic » ----

    private void Root_OnDragOver(object sender, DragEventArgs e)
    {
        var ok = e.Data.GetDataPresent(DataFormats.FileDrop) || e.Data.GetDataPresent(DataFormats.UnicodeText) ||
                 e.Data.GetDataPresent(DataFormats.Text) || e.Data.GetDataPresent(DataFormats.Bitmap);
        e.Effects = ok ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void Root_OnDrop(object sender, DragEventArgs e) => await ImportAsync(e.Data);

    private async void Root_OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && Viewer.Visibility == Visibility.Visible) { Viewer.Visibility = Visibility.Collapsed; e.Handled = true; return; }
        if (e.Key is Key.Left or Key.Right && Viewer.Visibility == Visibility.Visible && _viewing is not null && e.OriginalSource is not TextBox)
        {
            StepSaved(e.Key == Key.Left ? -1 : 1);
            e.Handled = true;
            return;
        }
        if (Sketch.Visibility == Visibility.Visible)
        {
            if (e.Key == Key.Escape) { Sketch.Back(); e.Handled = true; }
            return; // Ctrl+V would file a picture in a board out of sight
        }
        if (e.Key != Key.V || Keyboard.Modifiers != ModifierKeys.Control || e.OriginalSource is TextBox) return;
        e.Handled = true;
        await ImportAsync(Clipboard.GetDataObject());
    }

    private async Task ImportAsync(IDataObject? data)
    {
        if (data is null) return;
        var board = _filter >= 0 ? _filter : (int?)null; // into the open board, else À trier
        try
        {
            if (data.GetDataPresent(DataFormats.FileDrop) && data.GetData(DataFormats.FileDrop) is string[] files)
            {
                var added = 0;
                foreach (var file in files.Where(IsImageFile))
                {
                    var bytes = await File.ReadAllBytesAsync(file);
                    Store(bytes, Path.GetExtension(file), null, null, Path.GetFileNameWithoutExtension(file), "", "Fichier", board);
                    added++;
                }
                SetStatus(added == 0 ? "Aucune image dans ce dépôt." : $"{added} image(s) ajoutée(s).");
            }
            else if ((data.GetData(DataFormats.UnicodeText) ?? data.GetData(DataFormats.Text)) is string text &&
                     ExtractLink(text) is { } link)
            {
                SetStatus("Recherche de l'image sur la page…");
                var found = await ReferenceImageSearch.ResolveLinkAsync(link);
                if (found is null) { SetStatus("Pas d'image trouvée sur cette page : glisse plutôt l'image elle-même."); return; }
                await SaveFromUrlAsync(found.ImageUrl, null, found.PageUrl, found.Title, "", "Lien", board);
                SetStatus("Image ajoutée.");
            }
            else if (data.GetDataPresent(DataFormats.Bitmap) && data.GetData(DataFormats.Bitmap) is BitmapSource bitmap)
            {
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using var stream = new MemoryStream();
                encoder.Save(stream);
                Store(stream.ToArray(), ".png", null, null, "", "", "Presse-papiers", board);
                SetStatus("Image ajoutée.");
            }
            else return;
            Refresh();
        }
        catch (Exception ex)
        {
            SetStatus("Échec : " + ex.Message);
        }
    }

    private static bool IsImageFile(string path) =>
        new[] { ".jpg", ".jpeg", ".png", ".gif", ".webp", ".bmp" }.Contains(Path.GetExtension(path).ToLowerInvariant());

    private static string? ExtractLink(string text)
    {
        var m = System.Text.RegularExpressions.Regex.Match(text, "https?://\\S+");
        return m.Success ? m.Value.TrimEnd('.', ',', ')', '"') : null;
    }

    // ---- Saving ----

    private async Task SaveFromUrlAsync(string url, string? fallback, string? pageUrl, string title, string author, string source, int? board)
    {
        (byte[] Bytes, string Extension) file;
        try { file = await ReferenceImageSearch.DownloadAsync(url); }
        catch when (fallback is not null) { file = await ReferenceImageSearch.DownloadAsync(fallback); }
        Store(file.Bytes, file.Extension, url, pageUrl, title, author, source, board);
        Refresh();
    }

    private void Store(byte[] bytes, string extension, string? sourceUrl, string? pageUrl, string title, string author, string source, int? board)
    {
        int width, height;
        using (var stream = new MemoryStream(bytes))
        {
            var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
            width = frame.PixelWidth;
            height = frame.PixelHeight;
        }
        var name = $"{Guid.NewGuid():N}{(string.IsNullOrEmpty(extension) ? ".jpg" : extension.ToLowerInvariant())}";
        if (AkashicRecords.Infrastructure.Configuration.AppPaths.InSlot)
        {
            MediaStorage.WriteBytes(Path.Combine("media", "references", name), bytes);
        }
        else
        {
            var folder = Path.Combine(AppContext.BaseDirectory, "media", "references");
            Directory.CreateDirectory(folder);
            File.WriteAllBytes(Path.Combine(folder, name), bytes);
        }
        _imageRepository.Add(new RefImage
        {
            BoardId = board, ImagePath = Path.Combine("media", "references", name), Title = title.Trim(), Author = author.Trim(),
            Source = source, SourceUrl = sourceUrl, PageUrl = pageUrl, Width = width, Height = height, CreatedAt = DateTime.Now,
        });
    }

    // ---- Images ----

    private static Task<BitmapSource?> LoadLocalAsync(string relativePath) =>
        Task.Run(() => DecodeFile(MediaStorage.ResolveFullPath(relativePath), 480));

    internal static BitmapSource? DecodeFile(string path, int width)
    {
        try
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.DecodePixelWidth = width;
            MediaImage.SetSource(bitmap, path);
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch
        {
            return null;
        }
    }

    private static async Task<BitmapSource?> LoadRemoteAsync(string url)
    {
        lock (RemoteCache) if (RemoteCache.TryGetValue(url, out var cached)) return cached;
        await RemoteGate.WaitAsync();
        try
        {
            var (bytes, _) = await ReferenceImageSearch.DownloadAsync(url);
            var bitmap = await Task.Run(() =>
            {
                var b = new BitmapImage();
                b.BeginInit();
                b.CacheOption = BitmapCacheOption.OnLoad;
                b.DecodePixelWidth = 480;
                b.StreamSource = new MemoryStream(bytes);
                b.EndInit();
                b.Freeze();
                return (BitmapSource)b;
            });
            lock (RemoteCache) RemoteCache[url] = bitmap;
            return bitmap;
        }
        catch
        {
            return null;
        }
        finally
        {
            RemoteGate.Release();
        }
    }

    private void SetStatus(string? text)
    {
        StatusText.Text = text ?? "";
        StatusText.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
    }
}
