using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AkashicRecords.Domain;
using AkashicRecords.Infrastructure.Configuration;
using AkashicRecords.Infrastructure.Persistence;
using AkashicRecords.Infrastructure.Web;
using Microsoft.Win32;

namespace AkashicRecords.App.Views;

public partial class CollectionsView : UserControl, ISearchNavigable, IRemembersViewState, Themes.IStyledSection
{
    private static readonly Tier[] TierOrder = { Tier.S, Tier.A, Tier.B, Tier.C, Tier.D };

    // Uniform card size for every tier item, so the list reads as a consistent grid.
    private const double ChipWidth = 118, CoverHeight = 96;

    // Display-only wrappers so list items can carry their db Id for the delete buttons.

    private readonly ArtworkRepository _artworkRepository = new(new SqliteConnectionFactory());
    private readonly EvaluationAxisRepository _axisRepository = new(new SqliteConnectionFactory());
    private readonly ArtworkEvaluationRepository _evaluationRepository = new(new SqliteConnectionFactory());
    private readonly ObservationRepository _observationRepository = new(new SqliteConnectionFactory());
    private readonly WatchlistItemRepository _watchlistRepository = new(new SqliteConnectionFactory());
    private readonly WishItemRepository _wishRepository = new(new SqliteConnectionFactory());
    private readonly ImageSearchService _imageSearchService;
    private readonly MediaStorage _mediaStorage = new();

    private static readonly Dictionary<ArtworkCategory, string> CategoryLabels = new()
    {
        [ArtworkCategory.Film] = "FILMS",
        [ArtworkCategory.FilmAnimation] = "FILMS D'ANIMATION",
        [ArtworkCategory.TvSeries] = "SÉRIES",
        [ArtworkCategory.Anime] = "ANIME/MANGA",
        [ArtworkCategory.Livre] = "LIVRES",
        [ArtworkCategory.VideoGame] = "JEUX VIDÉO"
    };

    // Subtitle shown under the section header, per category.
    private static readonly Dictionary<ArtworkCategory, string> CategorySubtitles = new()
    {
        [ArtworkCategory.Film] = "Tes œuvres classées par tier — clique sur une œuvre pour sa fiche.",
        [ArtworkCategory.FilmAnimation] = "Tes œuvres classées par tier — clique sur une œuvre pour sa fiche.",
        [ArtworkCategory.TvSeries] = "Tes séries classées par tier — clique sur une série pour sa fiche.",
        [ArtworkCategory.Anime] = "Tes œuvres classées par tier — clique sur une œuvre pour sa fiche.",
        [ArtworkCategory.Livre] = "Tes œuvres classées par tier — clique sur une œuvre pour sa fiche.",
        [ArtworkCategory.VideoGame] = "Tes jeux classés par tier — clique sur un jeu pour sa fiche."
    };

    private ArtworkCategory _selectedCategory = ArtworkCategory.Film;
    private Artwork? _selectedFilm;

    // Set by ShowTabForScreenshot so RestoreActiveItem (which runs on Loaded) doesn't reopen a
    // persisted fiche over the screenshot view (e.g. watchlist, or a category with no work).
    private bool _screenshotMode;

    // Public setter so MainWindow can flag screenshot mode before the view's Loaded fires.
    public bool ScreenshotMode
    {
        get => _screenshotMode;
        set => _screenshotMode = value;
    }

    // State for the "add work" modal, since the artwork doesn't exist yet while the modal is open.
    private Tier _pendingAddTier = Tier.B;
    private string? _pendingAddCoverPath;

    private readonly AppConfig _config;

    private SearchResult? _pendingSearchResult;

    // Two-finger horizontal touchpad swipes arrive as the native WM_MOUSEHWHEEL message, which WPF's
    // MouseWheel event never surfaces - needs a raw window-message hook to catch it.
    private const int WM_MOUSEHWHEEL = 0x020E;
    private HwndSource? _horizontalWheelSource;

    // Loads fully into memory and releases the file handle immediately, so the cover file
    // can be deleted/replaced afterwards without "file in use" errors.
    private static BitmapImage LoadImage(string fullPath)
    {
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        MediaImage.SetSource(bitmap, fullPath);
        bitmap.EndInit();
        bitmap.Freeze();
        return bitmap;
    }

    public CollectionsView(AppConfig config)
    {
        InitializeComponent();
        _config = config;
        _imageSearchService = new ImageSearchService(config.TmdbApiKey, config.PinterestToken);
        _styler = new Themes.SectionStyler(StyleRoot, Themes.RedesignTheme.Section.Collections, config,
            ("AppBgBrush", "Rd.Surface"), ("AccentGradientBrush", "Rd.Accent"), ("OverlayBrush", "Rd.Scrim"),
            ("TierSBrush", "Rd.Coll.TierS"), ("TierABrush", "Rd.Coll.TierA"), ("TierBBrush", "Rd.Coll.TierB"),
            ("TierCBrush", "Rd.Coll.TierC"), ("TierDBrush", "Rd.Coll.TierD"));
        _styler.Apply();
        Loaded += (_, _) =>
        {
            RestoreActiveItem();
            RefreshArtworks();
        };
        Loaded += (_, _) => ApplyPendingSearchResult();
        Loaded += (_, _) => HookHorizontalWheel();
        Unloaded += (_, _) => UnhookHorizontalWheel();
        // The desktop widget's « Vu ✓ » / ↻ show here at once (and this screen's changes reach the widget: FilmPicks).
        Loaded += (_, _) => FilmPicks.Changed += OnFilmPicksChanged;
        Unloaded += (_, _) => FilmPicks.Changed -= OnFilmPicksChanged;
    }

    // Records the exact category + fiche the user last viewed so reopening Collections
    // returns them to the same view, not just the default category.
    // The "À voir" tab isn't an ArtworkCategory, so it is stored under its own tag ("Watchlist").
    private void SaveActiveItem()
    {
        if (_screenshotMode) return;
        _config.CollectionsActiveCategory = WatchlistTab.IsChecked == true ? "Watchlist"
            : _wishList is { } list ? WishTag(list) : _selectedCategory.ToString();
        _config.CollectionsActiveFilmId = _selectedFilm?.Id;
    }

    public void CaptureViewState() => SaveActiveItem();

    // Reopens the exact category + fiche the user last viewed.
    private void RestoreActiveItem()
    {
        // Screenshot capture drives the view itself (ShowTabForScreenshot) — replaying the persisted
        // category here would re-check the old tab pill over the captured one (e.g. "À voir" shots).
        if (_screenshotMode) return;

        var savedCategory = _config.CollectionsActiveCategory;
        _config.CollectionsActiveCategory = ModuleTabs.Apply(_config, "Collections", savedCategory, "Film",
            AllTabs);
        // The fiche belonged to a category that is now hidden: don't reopen it over another one.
        if (_config.CollectionsActiveCategory != savedCategory) _config.CollectionsActiveFilmId = null;

        // « À voir » and the other « Envies »: the real tab path (closes any fiche, swaps the tier list for the list).
        if (AllTabs.FirstOrDefault(t => t.Tag as string == _config.CollectionsActiveCategory && !IsRankedTab(t)) is { } listTab)
        {
            CategoryTab_OnClick(listTab, new RoutedEventArgs());
            return;
        }

        if (!string.IsNullOrEmpty(_config.CollectionsActiveCategory) &&
            Enum.TryParse<ArtworkCategory>(_config.CollectionsActiveCategory, out var category))
        {
            _selectedCategory = category;
            ApplyCategoryHeader();
            foreach (var tab in AllTabs)
            {
                // WatchlistTab's tag ("Watchlist") isn't an ArtworkCategory, so match via TryParse.
                tab.IsChecked = Enum.TryParse<ArtworkCategory>((string)tab.Tag, out var tabCategory) && tabCategory == _selectedCategory;
            }
        }

        if (_config.CollectionsActiveFilmId is { } filmId)
        {
            var artwork = _artworkRepository.GetById(filmId);
            if (artwork is not null) OpenFiche(artwork);
        }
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
        // An "À voir" item: its tab (the id is a watchlist id, never an artwork's). An « Envie »: its list's tab
        // (Category = its list's place in WishLists.All).
        if (result.Kind == SearchResultKind.WatchlistItem)
        {
            ShowList(WatchlistTab);
            return;
        }
        if (result.Kind == SearchResultKind.WishItem)
        {
            ShowList(WishTab(WishLists.All[Math.Clamp(result.Category ?? 0, 0, WishLists.All.Count - 1)]));
            return;
        }

        if (result.Category is int categoryInt)
        {
            // Back from a list (e.g. « Vu ✓ »): the category's header, filter and « Ajouter » again.
            ShowRanked((ArtworkCategory)categoryInt);
            RefreshArtworks();
        }

        var artwork = _artworkRepository.GetById(result.PrimaryId);
        if (artwork is null) return;
        OpenFiche(artwork);

        // Observation hit: best-effort select/scroll its row within the opened fiche.
        if (result.Kind == SearchResultKind.Observation && result.SecondaryId is int observationId)
        {
            ObservationsPanel.Highlight(observationId);
        }
    }

    private readonly Dictionary<ArtworkCategory, string> _titleFilters = new();
    private bool _restoringFilter;

    private void TitleFilterInput_OnTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_restoringFilter) return;
        _titleFilters[_selectedCategory] = TitleFilterInput.Text;
        RefreshArtworks();
    }

    // Updates the section title and subtitle to match the currently selected category.
    private void ApplyCategoryHeader()
    {
        // Each category keeps its own title filter while the app runs.
        _restoringFilter = true;
        TitleFilterInput.Text = _titleFilters.GetValueOrDefault(_selectedCategory, string.Empty);
        _restoringFilter = false;
        CategoryHeaderText.Text = $"COLLECTIONS — {CategoryLabels[_selectedCategory]}";
        CategorySubText.Text = CategorySubtitles.TryGetValue(_selectedCategory, out var sub) ? sub : CategorySubtitles[ArtworkCategory.Film];
    }

    // Switches to a Collections category through the real path, for headless capture (see App --screenshot).
    // For a category, opens the first work so the fiche is visible, not just the tier list.
    public void ShowTabForScreenshot(string category)
    {
        _screenshotMode = true;

        if (AllTabs.FirstOrDefault(t => t.Tag as string == category && !IsRankedTab(t)) is { } listTab)
        {
            // ShowList already closes the fiche and hides the tier list.
            ShowList(listTab);
            return;
        }

        ShowRanked(Enum.Parse<ArtworkCategory>(category));
        RefreshArtworks();

        // Auto-open the first work so the fiche is visible, not just the tier list.
        var films = _artworkRepository.GetByCategory(_selectedCategory);
        if (films.Count > 0) OpenFiche(films[0]);
    }

    private ToggleButton[] AllTabs => [FilmsTab, FilmAnimationTab, SeriesTab, AnimesTab, LivresTab, VideoGameTab, WatchlistTab, ToReadTab, ToPlayTab, ToBuyTab];

    /// <summary>A ranked list's tab (its tag is an ArtworkCategory); the others are the « Envies » lists.</summary>
    private static bool IsRankedTab(ToggleButton tab) => tab.Tag is string tag && Enum.TryParse<ArtworkCategory>(tag, out _);

    // The « Envies » tabs' tags ↔ the lists (WishItem.List).
    private static string WishTag(string list) => list switch { WishLists.Read => "ToRead", WishLists.Play => "ToPlay", _ => "ToBuy" };

    private static string? WishListOf(string tag) => tag switch { "ToRead" => WishLists.Read, "ToPlay" => WishLists.Play, "ToBuy" => WishLists.Buy, _ => null };

    private ToggleButton WishTab(string list) => list switch { WishLists.Read => ToReadTab, WishLists.Play => ToPlayTab, _ => ToBuyTab };

    private void CategoryTab_OnClick(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton clicked || clicked.Tag is not string tag) return;

        if (!IsRankedTab(clicked))
        {
            ShowList(clicked);
            return;
        }

        CloseFiche();
        ShowRanked(Enum.Parse<ArtworkCategory>(tag));
        SaveActiveItem();
        RefreshArtworks();
    }

    /// <summary>A ranked list (tier shelves): its tab checked, its header, filter and « Ajouter une œuvre ».</summary>
    private void ShowRanked(ArtworkCategory category)
    {
        foreach (var tab in AllTabs) tab.IsChecked = tab.Tag as string == category.ToString();
        _wishList = null;
        ListRoot.Visibility = Visibility.Visible;
        WatchlistRoot.Visibility = Visibility.Collapsed;
        WishRoot.Visibility = Visibility.Collapsed;
        WatchlistHeader.Visibility = Visibility.Collapsed;
        TabsRow.Visibility = Visibility.Visible;
        AddWorkButton.Visibility = Visibility.Visible;
        TitleFilterInput.Visibility = Visibility.Visible;
        CategoryHeaderText.Visibility = Visibility.Visible;
        CategorySubText.Visibility = Visibility.Visible;
        _selectedCategory = category;
        ApplyCategoryHeader();
    }

    /// <summary>« À voir » or one of the other « Envies » lists in place of the tier shelves.</summary>
    private void ShowList(ToggleButton listTab)
    {
        foreach (var tab in AllTabs) tab.IsChecked = tab == listTab;
        // NB: CloseFiche() first — it forces ListRoot back to Visible, so the Collapsed below must come after it.
        CloseFiche();
        _wishList = WishListOf((string)listTab.Tag);
        ListRoot.Visibility = Visibility.Collapsed;
        WatchlistRoot.Visibility = _wishList is null ? Visibility.Visible : Visibility.Collapsed;
        WishRoot.Visibility = _wishList is null ? Visibility.Collapsed : Visibility.Visible;
        WatchlistHeader.Visibility = Visibility.Visible;
        // TabsRow STAYS visible: hiding it (the old behaviour) made the tabs vanish the moment the user clicked
        // "À voir", with no way back except guesswork.
        AddWorkButton.Visibility = Visibility.Collapsed; // each list has its own "Ajouter"
        TitleFilterInput.Visibility = Visibility.Collapsed;
        CategoryHeaderText.Visibility = Visibility.Collapsed;
        CategorySubText.Visibility = Visibility.Collapsed;
        if (_wishList is { } list)
        {
            WatchlistHeaderTitle.Text = WishLists.Label(list).ToUpperInvariant();
            WatchlistHeaderSub.Text = WishSubtitle(list);
            PrepareWishPickers(list);
            RefreshWishes();
        }
        else
        {
            WatchlistHeaderTitle.Text = "À VOIR";
            WatchlistHeaderSub.Text = "Films, séries et animes à découvrir — ajoute-les ici pour les retrouver plus tard.";
            RefreshWatchlist();
        }
        SaveActiveItem();
    }

    private void TierScroll_OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is ScrollViewer sv)
        {
            sv.ScrollToHorizontalOffset(sv.HorizontalOffset - e.Delta);
            e.Handled = true;
        }
    }

    private void HookHorizontalWheel()
    {
        if (_horizontalWheelSource is null && PresentationSource.FromVisual(this) is HwndSource source)
        {
            _horizontalWheelSource = source;
            _horizontalWheelSource.AddHook(HorizontalWheelHook);
        }
    }

    private void UnhookHorizontalWheel()
    {
        if (_horizontalWheelSource is not null)
        {
            _horizontalWheelSource.RemoveHook(HorizontalWheelHook);
            _horizontalWheelSource = null;
        }
    }

    // Routes a horizontal touchpad swipe to whichever tier ScrollViewer sits under the cursor.
    private IntPtr HorizontalWheelHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != WM_MOUSEHWHEEL || ListRoot.Visibility != Visibility.Visible) return IntPtr.Zero;

        var delta = (short)((wParam.ToInt64() >> 16) & 0xFFFF);
        var x = (short)(lParam.ToInt64() & 0xFFFF);
        var y = (short)((lParam.ToInt64() >> 16) & 0xFFFF);

        if (InputHitTest(PointFromScreen(new Point(x, y))) is DependencyObject hit &&
            FindAncestorScrollViewer(hit) is { } sv)
        {
            sv.ScrollToHorizontalOffset(sv.HorizontalOffset + delta);
            handled = true;
        }
        return IntPtr.Zero;
    }

    private static ScrollViewer? FindAncestorScrollViewer(DependencyObject? node)
    {
        while (node is not null and not ScrollViewer)
            node = VisualTreeHelper.GetParent(node);
        return node as ScrollViewer;
    }

    private void RefreshArtworks()
    {
        // The title filter of this category (TitleFilterInput): works whose title holds the typed words, accents and case ignored.
        var filter = TextFold.Fold(TitleFilterInput.Text.Trim());
        var films = _artworkRepository.GetByCategory(_selectedCategory)
            .Where(f => filter.Length == 0 || TextFold.Fold(f.Title).Contains(filter))
            .ToList();
        var observationCounts = _observationRepository.GetCountsByCategory(_selectedCategory);

        var tierItems = new Dictionary<Tier, StackPanel>
        {
            [Tier.S] = STierItems,
            [Tier.A] = ATierItems,
            [Tier.B] = BTierItems,
            [Tier.C] = CTierItems,
            [Tier.D] = DTierItems
        };

        foreach (var tier in TierOrder)
        {
            var panel = tierItems[tier];
            panel.Children.Clear();

            foreach (var film in films.Where(f => f.Tier == tier))
            {
                panel.Children.Add(CreateChip(film, observationCounts));
            }
        }
        if (_styler.IsNew) RenderShelves(films, observationCounts);
        RenderHero();
    }

    // A work card: cover on top (or a placeholder), title, then its observation count (no overall score: each axis keeps its own).
    private Button CreateChip(Artwork film, IReadOnlyDictionary<int, int> observationCounts)
    {
        var chip = new Button
        {
            Style = (Style)FindResource("WorkChipButtonStyle"),
            Padding = new Thickness(0)
        };

        var cover = new Border
        {
            Width = ChipWidth,
            Height = CoverHeight,
            CornerRadius = new CornerRadius(9, 9, 0, 0),
            ClipToBounds = true
        };
        // A cover whose file is not here (a synced work whose file hasn't arrived, a file removed) shows the placeholder.
        cover.Background = film.CoverImagePath is { } path && TryLoad(MediaStorage.ResolveFullPath(path)) is { } image
            ? new ImageBrush(image) { Stretch = Stretch.Uniform }
            : (Brush)FindResource("Surface3Brush");

        var title = new Emoji.Wpf.TextBlock
        {
            Text = film.Title,
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("TextBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        };

        // Cover + title + an observation-count row. The count uses
        // plain text ("N obs.") not an emoji, which renders as tofu in this app's font.
        var meta = new StackPanel { Margin = new Thickness(8, 7, 8, 9), HorizontalAlignment = HorizontalAlignment.Stretch };
        meta.Children.Add(title);

        var badges = new List<string>();
        if (observationCounts.TryGetValue(film.Id, out var obsCount) && obsCount > 0) badges.Add($"{obsCount} obs.");

        if (badges.Count > 0)
        {
            var badgesPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 5, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Center
            };
            foreach (var badge in badges)
            {
                badgesPanel.Children.Add(new Emoji.Wpf.TextBlock
                {
                    Text = badge,
                    FontSize = 10.5,
                    Foreground = (Brush)FindResource("TextMutedBrush"),
                    Margin = new Thickness(0, 0, 8, 0)
                }.SmallText());
            }
            meta.Children.Add(badgesPanel);
        }

        var content = new StackPanel { Width = ChipWidth };
        content.Children.Add(cover);
        content.Children.Add(meta);
        chip.Content = content;

        chip.Click += (_, _) => OpenFiche(film);
        chip.ContextMenu = BuildItemContextMenu(film);
        return chip;
    }

    // Right-click menu on a tier item: rename or delete that work.
    private ContextMenu BuildItemContextMenu(Artwork film)
    {
        var menu = new ContextMenu();

        // Its tier, without opening the fiche.
        var tierMenu = new MenuItem { Header = "Tier" };
        foreach (var tier in TierOrder)
        {
            var entry = new MenuItem { Header = tier == Tier.D ? "D (Nostalgie)" : tier.ToString(), IsCheckable = true, IsChecked = film.Tier == tier };
            entry.Click += (_, _) => SetTier(film, tier);
            tierMenu.Items.Add(entry);
        }
        menu.Items.Add(tierMenu);

        var rename = new MenuItem { Header = "Renommer" };
        rename.Click += (_, _) => RenameItem(film);
        menu.Items.Add(rename);

        var delete = new MenuItem { Header = "Supprimer" };
        delete.Click += (_, _) => DeleteItem(film);
        menu.Items.Add(delete);

        return menu;
    }

    private void SetTier(Artwork film, Tier tier)
    {
        if (film.Tier == tier) return;
        _artworkRepository.UpdateTier(film.Id, tier);
        film.Tier = tier;
        if (_selectedFilm?.Id == film.Id)
        {
            _selectedFilm.Tier = tier;
            ApplyTierPillSelection(FicheTierPillsPanel, tier);
        }
        RefreshArtworks();
    }

    private void RenameItem(Artwork film)
    {
        var newTitle = PromptForText("Renommer", $"Nouveau nom pour « {film.Title} » :", film.Title);
        if (newTitle is null) return;

        newTitle = newTitle.Trim();
        if (newTitle.Length == 0 || newTitle == film.Title) return;

        _artworkRepository.UpdateTitle(film.Id, newTitle);
        film.Title = newTitle;
        if (_selectedFilm?.Id == film.Id) FicheTitleText.Text = newTitle;
        RefreshArtworks();
    }

    private void DeleteItem(Artwork film)
    {
        // To the bin with its cover, evaluations and observations (they come back with it).
        if (!ConfirmDelete.ToBin($"Supprimer l'œuvre « {film.Title} » ?", "Artwork", film.Id)) return;

        if (_selectedFilm?.Id == film.Id) CloseFiche();
        RefreshArtworks();
    }

    // Small modal text prompt; returns null if cancelled.
    private string? PromptForText(string title, string label, string initial) =>
        ThemedDialog.AskText(this, _styler.Applied, title, label, initial);

    // --- Add work modal ---

    private void OpenAddModalButton_OnClick(object sender, RoutedEventArgs e) => OpenAddModal(null);

    private void OpenAddModal(Tier? presetTier)
    {
        _pendingAddTier = presetTier ?? Tier.B;
        _pendingAddCoverPath = null;
        AddTitleInput.Clear();
        AddCoverPathText.Text = "Aucune (recherche automatique)";
        ApplyTierPillSelection(AddTierPillsPanel, _pendingAddTier);

        AddOverlay.Visibility = Visibility.Visible;
        AddOverlay.Focus();
        AddTitleInput.Focus();
    }

    private void CloseAddModal() => AddOverlay.Visibility = Visibility.Collapsed;

    private void CloseAddModalButton_OnClick(object sender, RoutedEventArgs e) => CloseAddModal();
    private void CancelAddButton_OnClick(object sender, RoutedEventArgs e) => CloseAddModal();

    private void AddScrim_OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e) => CloseAddModal();

    // Escape closes only the add modal - it never bubbles to close the fiche/section behind it.
    private void AddOverlay_OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            CloseAddModal();
            e.Handled = true;
        }
    }

    private void AddTierPill_OnClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button clicked || clicked.Tag is not string tag) return;
        _pendingAddTier = Enum.Parse<Tier>(tag);
        ApplyTierPillSelection(AddTierPillsPanel, _pendingAddTier);
    }

    private void ChooseAddCoverButton_OnClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "Image files|*.png;*.jpg;*.jpeg;*.bmp;*.gif" };
        ProfileDialogs.Quiet(dialog);
        if (dialog.ShowDialog() != true) return;

        _pendingAddCoverPath = dialog.FileName;
        AddCoverPathText.Text = Path.GetFileName(dialog.FileName);
    }

    private async void ConfirmAddButton_OnClick(object sender, RoutedEventArgs e)
    {
        var title = AddTitleInput.Text.Trim();
        if (title.Length == 0) return;
        if (!ConfirmDuplicate.Allows(_artworkRepository.GetByCategory(_selectedCategory).Select(a => a.Title), title,
                $"Une œuvre « {title} » existe déjà. L'ajouter quand même ?")) return;

        var artwork = new Artwork { Title = title, Category = _selectedCategory, Tier = _pendingAddTier, CreatedAt = DateTime.Now };
        artwork.Id = _artworkRepository.Add(artwork);

        CloseAddModal();
        RefreshArtworks();

        if (_pendingAddCoverPath is { } coverPath)
        {
            var relativePath = _mediaStorage.ImportCover(coverPath);
            _artworkRepository.UpdateCoverImage(artwork.Id, relativePath);
            artwork.CoverImagePath = relativePath;
            RefreshArtworks();
        }
        else
        {
            await TryFetchCoverAsync(artwork);
        }
    }

    // Auto-fetches a cover for a freshly added item from the web (best effort, offline-safe).
    private async Task TryFetchCoverAsync(Artwork artwork)
    {
        var result = await _imageSearchService.TryFindImageAsync(artwork.Title, SearchKindFor(artwork.Category));
        if (result is null) return;

        // The item may have been deleted while the fetch was in flight, or given a cover meanwhile (picked by hand, or
        // arrived from the phone): that one stays.
        if (_artworkRepository.GetById(artwork.Id) is not { CoverImagePath: null }) return;

        var relativePath = _mediaStorage.ImportCoverFromBytes(result.Value.Data, result.Value.Extension);
        _artworkRepository.UpdateCoverImage(artwork.Id, relativePath);
        artwork.CoverImagePath = relativePath;

        RefreshArtworks();
        if (_selectedFilm?.Id == artwork.Id) RefreshCoverImage();
    }

    private static ImageSearchKind SearchKindFor(ArtworkCategory category) => category switch
    {
        ArtworkCategory.Film => ImageSearchKind.Film,
        ArtworkCategory.FilmAnimation => ImageSearchKind.AnimatedFilm,
        ArtworkCategory.TvSeries => ImageSearchKind.TvSeries,
        ArtworkCategory.Anime => ImageSearchKind.Anime,
        ArtworkCategory.Livre => ImageSearchKind.Book,
        ArtworkCategory.VideoGame => ImageSearchKind.VideoGame,
        _ => ImageSearchKind.Generic
    };

    // Highlights the selected tier pill by setting Background/Foreground directly (TierPillButtonStyle
    // forwards Button.Background via TemplateBinding, so this is safe/visible - see App.xaml).
    private void ApplyTierPillSelection(Panel panel, Tier selected)
    {
        var accent = (Brush)StyleRoot.FindResource("AccentGradientBrush");
        var surface2 = (Brush)StyleRoot.FindResource("Surface2Brush");
        var textMuted = (Brush)StyleRoot.FindResource("TextMutedBrush");

        foreach (var child in panel.Children)
        {
            if (child is not Button pill || pill.Tag is not string tag) continue;
            var isSelected = tag == selected.ToString();
            pill.Background = isSelected ? accent : surface2;
            pill.Foreground = isSelected ? Brushes.White : textMuted;
        }
    }

    private void OpenFiche(Artwork film)
    {
        _selectedFilm = film;
        SaveActiveItem();
        FicheTitleText.Text = film.Title;

        ApplyTierPillSelection(FicheTierPillsPanel, film.Tier);

        RefreshCoverImage();

        AxisPicker.ItemsSource = AxesForPicker();
        NewAxisNameInput.Clear();

        RefreshEvaluations();
        RefreshObservations();

        FicheOverlay.Visibility = Visibility.Visible;
        FicheOverlay.Focus();
    }

    private void CloseFiche()
    {
        _selectedFilm = null;
        FicheOverlay.Visibility = Visibility.Collapsed;
        // Show the tier list again when the fiche is closed.
        ListRoot.Visibility = Visibility.Visible;
        // Forget the fiche, or the next visit would reopen the one the user just closed.
        SaveActiveItem();
    }

    private void CloseFicheButton_OnClick(object sender, RoutedEventArgs e) => CloseFiche();

    private void FicheScrim_OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e) => CloseFiche();

    // Escape closes the currently open fiche - the only overlay/dialog this app has right now.
    private void FicheOverlay_OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            CloseFiche();
            e.Handled = true;
        }
    }

    private void FicheTierPill_OnClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button clicked || clicked.Tag is not string tag || _selectedFilm is null) return;

        var tier = Enum.Parse<Tier>(tag);
        ApplyTierPillSelection(FicheTierPillsPanel, tier);
        _artworkRepository.UpdateTier(_selectedFilm.Id, tier);
        _selectedFilm.Tier = tier;
        RefreshArtworks();
    }

    private void RefreshCoverImage()
    {
        if (_selectedFilm?.CoverImagePath is { } path && TryLoad(MediaStorage.ResolveFullPath(path)) is { } bitmap)
        {
            FicheCoverImage.Source = bitmap;
            FicheCoverImage.Visibility = Visibility.Visible;
            RemoveCoverButton.Visibility = Visibility.Visible;
            FicheCoverThumb.Background = new ImageBrush(bitmap) { Stretch = Stretch.UniformToFill };
        }
        else
        {
            FicheCoverImage.Visibility = Visibility.Collapsed;
            // A cover whose file is missing can still be removed or replaced.
            RemoveCoverButton.Visibility = _selectedFilm?.CoverImagePath is null ? Visibility.Collapsed : Visibility.Visible;
            FicheCoverThumb.Background = (Brush)FindResource("Surface3Brush");
        }
    }

    // The cover large, to zoom into.
    private void FicheCoverImage_OnMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_selectedFilm?.CoverImagePath is not { } path) return;
        PhotoViewerWindow.OpenSingle(this, MediaStorage.ResolveFullPath(path));
    }

    private void SetCoverImageButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_selectedFilm is null) return;

        var dialog = new OpenFileDialog { Filter = "Image files|*.png;*.jpg;*.jpeg;*.bmp;*.gif" };
        ProfileDialogs.Quiet(dialog);
        if (dialog.ShowDialog() != true) return;

        // The new file first; the old one is deleted only once the work points at the new one (a failed copy keeps it).
        string relativePath;
        try { relativePath = _mediaStorage.ImportCover(dialog.FileName); }
        catch (Exception ex)
        {
            MessageBox.Show($"Impossible de copier cette image : {ex.Message}", "Couverture", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var old = _selectedFilm.CoverImagePath;
        _artworkRepository.UpdateCoverImage(_selectedFilm.Id, relativePath);
        _selectedFilm.CoverImagePath = relativePath;
        if (old is not null && old != relativePath) MediaStorage.DeleteFile(old);

        RefreshCoverImage();
        RefreshArtworks();
    }

    // Re-runs the automatic cover lookup on demand (Steam/TMDB/MangaDex/Wikipedia chain) for the
    // open fiche, replacing the current cover — the escape hatch when the fetch at add-time found
    // nothing or a poor image (a title typed differently than the store's, a first lookup made
    // before the source knew the game, etc.).
    private async void FetchCoverWebButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_selectedFilm is not { } film) return;

        var button = (Button)sender;
        button.IsEnabled = false;
        button.Content = "Recherche…";
        try
        {
            var result = await _imageSearchService.TryFindImageAsync(film.Title, SearchKindFor(film.Category));
            if (result is null)
            {
                MessageBox.Show($"Aucune couverture trouv\u00E9e pour \u00AB {film.Title} \u00BB. V\u00E9rifiez l'orthographe du titre " +
                                "ou choisis une couverture manuellement.",
                    "Recherche en ligne", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            if (_selectedFilm?.Id != film.Id) return; // the fiche changed while the fetch was in flight

            // New file in place first; the old one goes once the work points at the new one.
            var old = film.CoverImagePath;
            var relativePath = _mediaStorage.ImportCoverFromBytes(result.Value.Data, result.Value.Extension);
            _artworkRepository.UpdateCoverImage(film.Id, relativePath);
            film.CoverImagePath = relativePath;
            if (old is not null && old != relativePath) MediaStorage.DeleteFile(old);

            RefreshCoverImage();
            RefreshArtworks();
        }
        finally
        {
            button.Content = "Chercher en ligne";
            button.IsEnabled = true;
        }
    }

    private void RemoveCoverImageButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_selectedFilm?.CoverImagePath is not { } path) return;

        _artworkRepository.UpdateCoverImage(_selectedFilm.Id, null);
        _selectedFilm.CoverImagePath = null;
        MediaStorage.DeleteFile(path);

        RefreshCoverImage();
        RefreshArtworks();
    }

    private void RefreshObservations()
    {
        if (_selectedFilm is null) return;
        ObservationsPanel.SetOwner(Observation.ArtworkOwner, _selectedFilm.Id);
    }

    // Keeps the "N obs." badge on the tier cards in step with the fiche.
    private void ObservationsPanel_OnChanged(object? sender, EventArgs e) => RefreshArtworks();

    // --- Watchlist ("À voir") ---

    private async void AddWatchlistButton_OnClick(object sender, RoutedEventArgs e)
    {
        var title = WatchlistTitleInput.Text.Trim();
        if (title.Length == 0) return;
        // Already in « À voir », or already seen (in the ranked list « Vu ✓ » would file it in): asked first.
        if (!ConfirmDuplicate.Allows(_watchlistRepository.GetAll().Select(w => w.Title), title,
                $"« {title} » est déjà dans la liste À voir. L'ajouter quand même ?")) return;
        if (!ConfirmDuplicate.Allows(
                _artworkRepository.GetByCategory(WatchlistItem.SeenCategory((WatchlistCategory)Math.Max(0, WatchlistCategoryPicker.SelectedIndex))).Select(a => a.Title),
                title, $"« {title} » est déjà dans tes Collections (vu). L'ajouter quand même à la liste À voir ?")) return;

        var category = (WatchlistCategory)Math.Max(0, WatchlistCategoryPicker.SelectedIndex); // Film, Film d'animation, Série, Anime
        var priority = WatchlistPriorityPicker.SelectedIndex switch
        {
            0 => WatchPriority.ShouldWatchSomeday,
            2 => WatchPriority.NeedToWatch,
            _ => WatchPriority.WantToWatch
        };

        var item = new WatchlistItem { Title = title, Category = category, Priority = priority, AddedAt = DateTime.Now };
        // Back-fill the generated id: Add returns it but does not write it onto the object, and the cover
        // fetch below keys on item.Id. Dropping the return (as here used to) left Id=0, so the web poster
        // was downloaded yet UpdateCover hit "WHERE Id = 0" — zero rows — leaving the row coverless with no
        // error and no log. Mirrors the artwork path (ConfirmAddButton_OnClick) which captures the id.
        item.Id = _watchlistRepository.Add(item);
        WatchlistTitleInput.Clear();
        WatchlistChanged();

        // Auto-fetch a cover for the freshly added item (best effort, offline-safe).
        await TryFetchWatchlistCoverAsync(item);
    }

    private static ImageSearchKind WatchSearchKind(WatchlistCategory category) => category switch
    {
        WatchlistCategory.FilmAnimation => ImageSearchKind.AnimatedFilm,
        WatchlistCategory.Series => ImageSearchKind.TvSeries,
        WatchlistCategory.Anime => ImageSearchKind.Anime,
        _ => ImageSearchKind.Film,
    };

    // Auto-fetches a cover for a watchlist item from the web (best effort, offline-safe).
    private async Task TryFetchWatchlistCoverAsync(WatchlistItem item)
    {
        var kind = WatchSearchKind(item.Category);
        var result = await _imageSearchService.TryFindImageAsync(item.Title, kind);
        if (result is null) return;

        // Where the poster goes now: the row, unless it got a poster meanwhile (picked by hand, or from the phone), which
        // stays; filed with « Vu ✓ » while the poster was looked up, the work it became (when it has no cover yet).
        var current = _watchlistRepository.GetAll().FirstOrDefault(w => w.Id == item.Id);
        if (current is { CoverImagePath: not null }) return;
        var work = current is null
            ? _artworkRepository.GetByCategory(WatchlistItem.SeenCategory(item.Category)).FirstOrDefault(a => a.Title == item.Title && a.CoverImagePath is null)
            : null;
        if (current is null && work is null) return;

        var relativePath = _mediaStorage.ImportCoverFromBytes(result.Value.Data, result.Value.Extension);
        if (work is not null)
        {
            _artworkRepository.UpdateCoverImage(work.Id, relativePath);
            RefreshArtworks();
            return;
        }
        _watchlistRepository.UpdateCover(item.Id, relativePath);
        item.CoverImagePath = relativePath;
        WatchlistChanged();
    }

    /// <summary>« Vu ✓ »: a menu of the tiers; the film then moves into Collections with its poster and its page opens,
    /// instead of being typed again there.</summary>
    private Button WatchedButton(WatchlistItem item, string style = "SecondaryButtonStyle")
    {
        var button = new Button
        {
            Content = "Vu ✓",
            Margin = new Thickness(0, 0, 6, 0),
            Style = (Style)StyleRoot.FindResource(style),
            ToolTip = "Je l'ai vu : le ranger dans Collections, avec son affiche",
        };
        var menu = new ContextMenu();
        menu.Items.Add(new MenuItem { Header = "Quel tier ?", IsEnabled = false });
        foreach (var tier in Enum.GetValues<Tier>())
        {
            var entry = new MenuItem { Header = $"Tier {tier}" };
            entry.Click += (_, _) =>
            {
                var moved = _watchlistRepository.MoveToCollections(item, tier);
                WatchlistChanged();
                // Already filed or removed on another device meanwhile: nothing added (no second work), the list caught up.
                if (moved is not { } id) return;
                var category = WatchlistItem.SeenCategory(item.Category);
                ApplySearchResult(new SearchResult(SearchResultKind.Artwork, "Collections", item.Title, string.Empty, id, null, (int)category));
            };
            menu.Items.Add(entry);
        }
        button.ContextMenu = menu;
        button.Click += (_, _) =>
        {
            menu.PlacementTarget = button;
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            menu.IsOpen = true;
        };
        return button;
    }

    private void RefreshWatchlist()
    {
        WatchlistPanel.Children.Clear();
        foreach (var item in _watchlistRepository.GetAll())
        {
            WatchlistPanel.Children.Add(BuildWatchlistRow(item));
        }
        RenderHero();
    }

    // « À voir » changed here: the list again, and the desktop widget (FilmPicks) follows at once.
    private void WatchlistChanged()
    {
        RefreshWatchlist();
        NotifyFilmPicks();
    }

    private bool _notifyingFilmPicks;

    private void NotifyFilmPicks()
    {
        _notifyingFilmPicks = true;
        try { FilmPicks.NotifyChanged(); }
        finally { _notifyingFilmPicks = false; }
    }

    // The widget changed « À voir » (« Vu ✓ ») or the day's shift (↻): « Ce soir » and the open list follow.
    private void OnFilmPicksChanged()
    {
        if (_notifyingFilmPicks || !IsLoaded) return;
        if (WatchlistRoot.Visibility == Visibility.Visible) RefreshWatchlist();
        else if (WishRoot.Visibility == Visibility.Visible) RefreshWishes();
        else RefreshArtworks();
    }

    // The poster of a title to watch, looked up online again (the add-time lookup found nothing or a poor one).
    private async Task SearchWatchlistCoverAsync(WatchlistItem item, Button button)
    {
        button.IsEnabled = false;
        var label = button.Content;
        button.Content = "Recherche…";
        try
        {
            var kind = WatchSearchKind(item.Category);
            var result = await _imageSearchService.TryFindImageAsync(item.Title, kind);
            if (result is null)
            {
                MessageBox.Show($"Aucune affiche trouvée pour « {item.Title} ». Vérifie l'orthographe du titre ou choisis une image.",
                    "Recherche en ligne", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            var old = item.CoverImagePath;
            var relative = _mediaStorage.ImportCoverFromBytes(result.Value.Data, result.Value.Extension);
            _watchlistRepository.UpdateCover(item.Id, relative);
            item.CoverImagePath = relative;
            if (old is not null && old != relative) MediaStorage.DeleteFile(old);
            WatchlistChanged();
        }
        finally
        {
            button.Content = label;
            button.IsEnabled = true;
        }
    }

    private FrameworkElement BuildWatchlistRow(WatchlistItem item)
    {
        var row = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });   // cover
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); // info
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });   // actions

        // Cover thumbnail on the left.
        var cover = new Border
        {
            Width = 56,
            Height = 80,
            CornerRadius = new CornerRadius(6, 6, 0, 0),
            Margin = new Thickness(0, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        if (item.CoverImagePath is { } coverPath)
        {
            try
            {
                cover.Background = new ImageBrush(LoadImage(MediaStorage.ResolveFullPath(coverPath)))
                {
                    Stretch = Stretch.UniformToFill
                };
            }
            catch
            {
                cover.Background = (Brush)StyleRoot.FindResource("Surface3Brush");
            }
        }
        else
        {
            cover.Background = (Brush)StyleRoot.FindResource("Surface3Brush");
        }
        Grid.SetColumn(cover, 0);
        row.Children.Add(cover);

        // Info in the middle.
        // Its title, then its kind as a small coloured label (Film, Film d'animation, Série, Anime).
        var info = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        info.Children.Add(new Emoji.Wpf.TextBlock { Text = item.Title, Foreground = (Brush)StyleRoot.FindResource("TextBrush"), FontSize = 13, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
        info.Children.Add(KindPills.Pill(WatchlistItem.Label(item.Category), "Watch" + item.Category));
        Grid.SetColumn(info, 1);
        row.Children.Add(info);

        // Actions on the right.
        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

        var priority = new ComboBox { Width = 150, Margin = new Thickness(0, 0, 6, 0), Style = (Style)StyleRoot.FindResource("DarkComboBoxStyle") };
        priority.Items.Add("À voir un jour");
        priority.Items.Add("Envie de voir");
        priority.Items.Add("À voir absolument");
        priority.SelectedIndex = item.Priority switch
        {
            WatchPriority.ShouldWatchSomeday => 0,
            WatchPriority.NeedToWatch => 2,
            _ => 1
        };
        priority.SelectionChanged += (_, _) =>
        {
            var p = priority.SelectedIndex switch
            {
                0 => WatchPriority.ShouldWatchSomeday,
                2 => WatchPriority.NeedToWatch,
                _ => WatchPriority.WantToWatch
            };
            _watchlistRepository.UpdatePriority(item.Id, p);
            RenderHero(); // « Ce soir » (Nouveau) picks by priority and shows it
            NotifyFilmPicks();
        };
        actions.Children.Add(priority);

        var coverButton = new Button
        {
            Content = item.CoverImagePath is null ? "Affiche…" : "Affiche ✓",
            Margin = new Thickness(0, 0, 6, 0),
            Style = (Style)StyleRoot.FindResource("SecondaryButtonStyle")
        };
        // « Affiche » : a file of the PC, or looked up online again (TMDB / Wikipédia, as at add time).
        var coverMenu = new ContextMenu();
        var fromFile = new MenuItem { Header = "Choisir une image…" };
        fromFile.Click += (_, _) =>
        {
            var dialog = new OpenFileDialog { Filter = "Image files|*.png;*.jpg;*.jpeg;*.bmp;*.gif" };
            ProfileDialogs.Quiet(dialog);
            if (dialog.ShowDialog() != true) return;
            var old = item.CoverImagePath;
            var relative = _mediaStorage.ImportCover(dialog.FileName);
            _watchlistRepository.UpdateCover(item.Id, relative);
            item.CoverImagePath = relative;
            if (old is not null && old != relative) MediaStorage.DeleteFile(old);
            coverButton.Content = "Affiche ✓";
            WatchlistChanged();
        };
        coverMenu.Items.Add(fromFile);
        var online = new MenuItem { Header = "Chercher en ligne" };
        online.Click += async (_, _) => await SearchWatchlistCoverAsync(item, coverButton);
        coverMenu.Items.Add(online);
        _styler.Follow(coverMenu);
        coverButton.ContextMenu = coverMenu;
        coverButton.Click += (_, _) =>
        {
            coverMenu.PlacementTarget = coverButton;
            coverMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            coverMenu.IsOpen = true;
        };
        actions.Children.Add(coverButton);

        actions.Children.Add(WatchedButton(item));

        var deleteButton = new Button { Content = "✕", Style = (Style)StyleRoot.FindResource("MiniButtonStyle") };
        deleteButton.Click += (_, _) =>
        {
            if (!ConfirmDelete.ToBin($"Retirer « {item.Title} » de la liste À voir ?", "WatchlistItem", item.Id)) return;
            WatchlistChanged();
        };
        actions.Children.Add(deleteButton);

        Grid.SetColumn(actions, 2);
        row.Children.Add(actions);
        return row;
    }
}
