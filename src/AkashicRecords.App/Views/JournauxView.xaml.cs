using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using AkashicRecords.Domain;
using AkashicRecords.Infrastructure.Configuration;
using AkashicRecords.Infrastructure.Persistence;
using Microsoft.Win32;

namespace AkashicRecords.App.Views;

public partial class JournauxView : UserControl, ISearchNavigable, IRemembersViewState, Themes.IStyledSection
{
    private interface ICanvasCommand
    {
        void Do();
        void Undo();
    }

    private sealed class CanvasCommand : ICanvasCommand
    {
        private readonly Action _doAction;
        private readonly Action _undoAction;

        public CanvasCommand(Action doAction, Action undoAction)
        {
            _doAction = doAction;
            _undoAction = undoAction;
        }

        public void Do() => _doAction();
        public void Undo() => _undoAction();
    }

    private sealed record ConnectorVisual(Line Line, Polygon ArrowHead, int FromElementId, int ToElementId);

    private const double DefaultTextWidth = 200, DefaultTextHeight = 110;
    private const double DefaultImageWidth = 220, DefaultImageHeight = 160;
    private const double DefaultReferenceWidth = 180, DefaultReferenceHeight = 90;
    private const double MinElementWidth = 60, MinElementHeight = 40;

    private readonly ArtisticProjectRepository _projectRepository = new(new SqliteConnectionFactory());
    private readonly CanvasElementRepository _canvasRepository = new(new SqliteConnectionFactory());
    private readonly CanvasConnectorRepository _connectorRepository = new(new SqliteConnectionFactory());
    private readonly ObservationRepository _observationRepository = new(new SqliteConnectionFactory());
    private readonly ArtworkRepository _artworkRepository = new(new SqliteConnectionFactory());
    private readonly ReferenceRepository _referenceRepository = new(new SqliteConnectionFactory());
    private readonly JournalEntryRepository _journalEntryRepository = new(new SqliteConnectionFactory());
    private readonly JournalPhotoRepository _journalPhotoRepository = new(new SqliteConnectionFactory());
    private readonly RecipeRepository _recipeRepository = new(new SqliteConnectionFactory());
    private readonly RecueilRepository _recueilRepository = new(new SqliteConnectionFactory());
    private readonly PoemRepository _poemRepository = new(new SqliteConnectionFactory());
    private readonly MediaStorage _mediaStorage = new();
    private readonly AppConfig _config;

    private readonly Stack<ICanvasCommand> _undoStack = new();
    private readonly Stack<ICanvasCommand> _redoStack = new();

    private readonly Dictionary<int, FrameworkElement> _elementVisuals = new();
    private readonly Dictionary<int, ConnectorVisual> _connectorVisuals = new();

    private ArtisticProject? _currentProject;
    // Guards the picker while code (not the user) moves its selection, so OpenProject and the
    // SelectionChanged handler can't ping-pong.
    private bool _suppressProjectEvent;
    // Same guard for the poem page's recueil picker: reassigning ItemsSource clears the selection
    // and fires SelectionChanged while the old _selectedPoem is still in place, so the handler's
    // null-read must not be mistaken for a user edit and stamp RecueilId = null over the real one.
    private bool _suppressRecueilPickerEvent;
    private JournalEntry? _selectedEntry;
    private Recipe? _selectedRecipe;
    private string? _selectedRecipeCategoryFilter;
    private Poem? _selectedPoem;
    private bool _isConnectMode;
    private int? _pendingConnectFromId;

    private SearchResult? _pendingSearchResult;

    // The journaux sub-tab (Personal/Recipes/Poetry/Artistic) the user last had open, so
    // reopening Journaux returns them there instead of always defaulting to the personal diary.
    private string? _activeTab;

    // True while the sidebar is showing the standalone ("Sans recueil") list, so the persisted pointer can
    // distinguish that view from the bookshelf (both leave _selectedPoem/_openRecueil null).
    private bool _poetryStandaloneActive;

    // Owns the on-disk write of the "last viewed item" pointer, so returning to the shelf sticks across
    // sessions and not only within one run. The shared _config lives in MainWindow's memory otherwise, so
    // a reopen that never tripped a section-save would keep replaying the stale poem.
    private readonly ConfigService _configService = new();

    private static readonly SolidColorBrush ClassicElementBorderBrush = new(Color.FromArgb(0x55, 0x3B, 0x82, 0xF6));
    private static readonly SolidColorBrush PendingConnectBrush = Brushes.Gold;

    /// <summary>The tabs of the "Art" section; the others make up "Quotidien".</summary>
    public static readonly string[] ArtTabs = { "Poetry", "Artistic", "References", "Inspirations" };
    public static bool IsArtTab(string? tab) => tab is not null && ArtTabs.Contains(tab);

    private readonly bool _art;

    /// <param name="art">True for the "Art" section (poetry, artistic archive, references); false for "Quotidien"
    /// (personal journal, recipes). One view, two sections: Journaux was split so each keeps two or three tabs.</param>
    public JournauxView(AppConfig config, bool art = false)
    {
        InitializeComponent();
        if (AppPaths.InSlot) IntakeEntriesButton.Visibility = Visibility.Visible;
        _config = config;
        _styler = new Themes.SectionStyler(StyleRoot, null, config);
        _art = art;
        var mine = art ? new[] { PoetryJournalTab, ArtisticJournalTab, ReferencesJournalTab, InspirationsJournalTab } : new[] { PersonalJournalTab, RecipesJournalTab, NotesJournalTab };
        var others = art ? new[] { PersonalJournalTab, RecipesJournalTab, NotesJournalTab } : new[] { PoetryJournalTab, ArtisticJournalTab, ReferencesJournalTab, InspirationsJournalTab };
        // This section's last tab; before the split there was only JournauxActiveTab.
        var saved = art ? config.ArtActiveTab : config.QuotidienActiveTab;
        if (saved is null && IsArtTab(config.JournauxActiveTab) == art) saved = config.JournauxActiveTab;
        config.JournauxActiveTab = ModuleTabs.Apply(config, art ? "Art" : "Journaux", saved, art ? "Poetry" : "Personal", mine);
        if (IsArtTab(config.JournauxActiveTab) != art) config.JournauxActiveTab = art ? "Poetry" : "Personal";
        foreach (var t in others) t.Visibility = Visibility.Collapsed;
        _activeTab = config.JournauxActiveTab;
        PopulateFontFamilies();
        if (!string.IsNullOrEmpty(_activeTab))
        {
            var tab = _activeTab switch
            {
                "Personal" => PersonalJournalTab,
                "Recipes" => RecipesJournalTab,
                "Notes" => NotesJournalTab,
                "Poetry" => PoetryJournalTab,
                "Artistic" => ArtisticJournalTab,
                "References" => ReferencesJournalTab,
                "Inspirations" => InspirationsJournalTab,
                _ => null
            };
            if (tab is not null) SwitchJournalTab(tab, _activeTab);
        }
        ApplyStyleDictionary();

        Loaded += (_, _) =>
        {
            // Restore BEFORE the tab's first refresh: with nothing selected yet, RefreshRecipesList and
            // RefreshProjectsList open the first item and re-point the config at it, wiping the saved item.
            RestoreActiveItem();

            // Populate the content for whichever tab was restored, so the view isn't blank
            // until a re-layout triggers a refresh. Each refresh keeps the item restored above.
            if (!string.IsNullOrEmpty(_activeTab))
            {
                if (_activeTab == "Recipes") RefreshRecipesList();
                else if (_activeTab == "Poetry") RefreshPoetry();
                else if (_activeTab == "Artistic") RefreshProjectsList();
                else RefreshCalendarChips();
            }

            RefreshProjectsList();
            RefreshCalendarChips();
            UpdateMonthHeader();
            // Today, unless RestoreActiveItem brought back the diary page the user left open.
            NavigateToDate(_currentPageDate);

            // Last, so a requested book/editor capture overrides whatever RestoreActiveItem reopened.
            ApplyPendingPoetryPane();
        };
        Loaded += JournauxView_OnLoaded;
        Unloaded += JournauxView_OnUnloaded;
        Loaded += (_, _) => ApplyPendingSearchResult();
        SetupCanvasPanning();

        HideNativeCalendarHeader();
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
        switch (result.Kind)
        {
            case SearchResultKind.JournalEntry:
                SwitchJournalTab(PersonalJournalTab, "Personal");
                var entry = _journalEntryRepository.GetById(result.PrimaryId);
                if (entry is not null) NavigateToDate(entry.EntryDate);
                break;

            case SearchResultKind.Recipe:
                SwitchJournalTab(RecipesJournalTab, "Recipes");
                _selectedRecipeCategoryFilter = null;
                _recipeUntestedOnly = false;
                RecipeSearchInput.Text = string.Empty;
                _selectedRecipe = _recipeRepository.GetAll().FirstOrDefault(r => r.Id == result.PrimaryId);
                RefreshRecipesList();
                break;

            case SearchResultKind.Poem:
                SwitchJournalTab(PoetryJournalTab, "Poetry");
                PoemSearchInput.Text = string.Empty;
                _selectedPoem = _poemRepository.GetAll().FirstOrDefault(p => p.Id == result.PrimaryId);
                RefreshPoetry();
                break;

            case SearchResultKind.ArtisticProject:
                SwitchJournalTab(ArtisticJournalTab, "Artistic");
                var project = _projectRepository.GetById(result.PrimaryId);
                if (project is not null) OpenProject(project);
                break;

            case SearchResultKind.RefImage:
                SwitchJournalTab(ReferencesJournalTab, "References");
                ReferencesPane.OpenImage(result.PrimaryId);
                break;

            case SearchResultKind.Inspiration:
                SwitchJournalTab(InspirationsJournalTab, "Inspirations");
                InspirationsPane.OpenCard(result.PrimaryId);
                break;

            case SearchResultKind.QuickNote:
                SwitchJournalTab(NotesJournalTab, "Notes");
                NotesPane.OpenNote(result.PrimaryId);
                break;
        }
    }

    // Switches to a Journaux sub-tab through the real path, for headless capture (see App --screenshot).
    public void ShowTabForScreenshot(string tab)
    {
        var target = tab switch
        {
            "Recipes" => RecipesJournalTab,
            "Notes" => NotesJournalTab,
            "Poetry" => PoetryJournalTab,
            "Artistic" => ArtisticJournalTab,
            "References" => ReferencesJournalTab,
            "Inspirations" => InspirationsJournalTab,
            "Fil" => ArtisticJournalTab, // the artistic tab, on a project's Fil instead of its canvas
            _ => PersonalJournalTab
        };
        var fil = tab == "Fil";
        if (fil) tab = "Artistic";
        SwitchJournalTab(target, tab);

        if (tab == "Recipes") RefreshRecipesList();
        else if (tab == "Notes") NotesPane.Refresh();
        else if (tab == "Poetry") RefreshPoetry();
        else if (fil) { RefreshProjectsList(); SetFilMode(true); }
        else if (tab == "Artistic") RefreshProjectsList();
        else RefreshCalendarChips();
    }

    // Reaches the two poetry sub-panes the plain "Poetry" capture cannot (they are behind clicks on
    // the shelf): the opened book and the poem page. Stored because the view is not Loaded yet when
    // MainWindow routes the request; applied on Loaded, after RefreshPoetry/RestoreActiveItem have run.
    private string? _pendingPoetryPane;

    public void ShowPoetryPaneForScreenshot(string pane)
    {
        _pendingPoetryPane = pane;
        if (IsLoaded) ApplyPendingPoetryPane();
    }

    private void ApplyPendingPoetryPane()
    {
        if (_pendingPoetryPane is not { } pane) return;
        _pendingPoetryPane = null;

        if (pane.Equals("Menu", StringComparison.OrdinalIgnoreCase))
        {
            // The ⋯ fly-out holds the re-homed recueil management; open a book first so it renders in context.
            OpenFirstPoetryBookForScreenshot();
            SetPoetryMenuOpen(true);
            return;
        }

        if (pane.Equals("Editor", StringComparison.OrdinalIgnoreCase))
        {
            var poem = _poemRepository.GetAll().OrderByDescending(p => p.Id).FirstOrDefault();
            _selectedPoem = poem;
            _openRecueil = poem?.RecueilId is { } pid
                ? _recueilRepository.GetAll().FirstOrDefault(r => r.Id == pid)
                : null;
            if (_openRecueil is not null) OpenRecueilBook(_openRecueil);
            else ShowStandalonePoems();
            OpenPoemPage(poem);
            ShowPoetryPane(PoetryPane.Editor);
            return;
        }

        // « BookEmpty »: a recueil with no poem, to show the empty page's hint.
        if (pane.Equals("BookEmpty", StringComparison.OrdinalIgnoreCase))
        {
            var allPoems = _poemRepository.GetAll();
            var empty = _recueilRepository.GetAll().FirstOrDefault(r => allPoems.All(p => p.RecueilId != r.Id));
            if (empty is not null) { OpenRecueilBook(empty); return; }
        }

        // Opening a book opens its first poem too (OpenRecueilBook), as a click on the shelf does.
        OpenFirstPoetryBookForScreenshot();
    }

    // Opens the first recueil that holds poems (falling back to any recueil, then to the standalone list)
    // so a headless capture can render the book spread without any clicking.
    private void OpenFirstPoetryBookForScreenshot()
    {
        var recueils = _recueilRepository.GetAll();
        var allPoems = _poemRepository.GetAll();
        var target = recueils.FirstOrDefault(r => r.Id != UnclassifiedIn(recueils)?.Id && allPoems.Any(p => p.RecueilId == r.Id))
                     ?? recueils.FirstOrDefault(r => r.Id != UnclassifiedIn(recueils)?.Id)
                     ?? recueils.FirstOrDefault();
        if (target is not null) OpenRecueilBook(target);
        else ShowStandalonePoems();
    }

    // Mirrors JournalTypeTab_OnClick without needing the original event args, for deep-linking.
    private void SwitchJournalTab(ToggleButton tab, string type)
    {
        foreach (var t in new[] { PersonalJournalTab, RecipesJournalTab, NotesJournalTab, PoetryJournalTab, ArtisticJournalTab, ReferencesJournalTab, InspirationsJournalTab })
        {
            t.IsChecked = t == tab;
        }

        PersonalJournalRoot.Visibility = type == "Personal" ? Visibility.Visible : Visibility.Collapsed;
        RecipesRoot.Visibility = type == "Recipes" ? Visibility.Visible : Visibility.Collapsed;
        NotesRoot.Visibility = type == "Notes" ? Visibility.Visible : Visibility.Collapsed;
        PoetryRoot.Visibility = type == "Poetry" ? Visibility.Visible : Visibility.Collapsed;
        ArtisticJournalRoot.Visibility = type == "Artistic" ? Visibility.Visible : Visibility.Collapsed;
        ReferencesRoot.Visibility = type == "References" ? Visibility.Visible : Visibility.Collapsed;
        InspirationsRoot.Visibility = type == "Inspirations" ? Visibility.Visible : Visibility.Collapsed;

        _activeTab = type;
        _config.JournauxActiveTab = type;
        if (IsArtTab(type)) _config.ArtActiveTab = type; else _config.QuotidienActiveTab = type;
        ApplyStyleDictionary();
    }

    // --- « Style de l'app » (Nouveau / Classique) ---
    // Its redesigned tabs resolve their styles and brushes with DynamicResource. In the Nouveau
    // style the open tab's dictionary (RedesignTheme, through SectionStyler) is merged into StyleRoot and its keys win;
    // in Classique, or on a tab without a redesign, StyleRoot holds nothing and the app's classic resources apply.

    private bool IsNewStyle => Themes.RedesignTheme.IsNew(_config);

    // One styler, its section switched with the open tab (each tab has its own personality).
    private readonly Themes.SectionStyler _styler;

    /// <summary>Every redesigned tab paints its own translucent page in Nouveau (MainWindow drops its backdrop).</summary>
    public bool OwnsPage => _styler.Applied is not null;

    /// <summary>« Style de l'app » or « Thème » changed (Settings, or Windows' light/dark with « Comme le système »):
    /// restyles the open screen at once, nothing to reopen.</summary>
    public void ApplyAppStyle()
    {
        ApplyStyleDictionary();
        // The few parts built in code with a style-dependent shape.
        if (_activeTab == "Recipes") RefreshRecipesList();
        if (_activeTab == "Poetry") RefreshBookshelf();
        if (_activeTab == "References") ReferencesPane.Refresh();
        RenderEntryTags();
        RefreshEntryPhotos();
        RefreshCalendarChips();
    }

    private void ApplyStyleDictionary()
    {
        var isNew = IsNewStyle;
        // « Thème »: the section's light or dark colour set (README.md in Themes\Redesign).
        _styler.Section = _activeTab switch
        {
            "Recipes" => Themes.RedesignTheme.Section.Recettes,
            "Personal" => Themes.RedesignTheme.Section.Journal,
            "Notes" => Themes.RedesignTheme.Section.Notes,
            "Poetry" => Themes.RedesignTheme.Section.Poesie,
            "Artistic" => Themes.RedesignTheme.Section.ArchiveArt,
            "References" => Themes.RedesignTheme.Section.References,
            "Inspirations" => Themes.RedesignTheme.Section.ArchiveArt,
            _ => null,
        };
        _styler.Apply();

        // Journal: the calendar keeps its own height in Nouveau, so the month's count sits right under it.
        CalendarRow.Height = isNew ? GridLength.Auto : new GridLength(1, GridUnitType.Star);
        CalendarFillerRow.Height = isNew ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
        RecolorCalendarDayTitles();
        NotesPane.ApplyStyle(isNew);
        InspirationsPane.DialogTheme = _styler.Applied;
        InspirationsPane.ApplyStyle(isNew && _activeTab == "Inspirations");
        ArrangePoetry(isNew);
        SyncArtBoardLook(isNew);
        UpdateRecipeMode();
    }

    // A right-click menu is a popup and does not see StyleRoot's resources: it gets the open section's dictionary
    // (its implicit ContextMenu / MenuItem styles, in the current theme) each time it opens; none in Classique.
    private void FollowSectionTheme(ContextMenu menu) => _styler.Follow(menu);

    // The native calendar paints its weekday initials (L M M J V S D) in a fixed dark grey, unreadable on a dark page:
    // in Nouveau they take the section's muted ink, in Classique the app's muted text.
    private void RecolorCalendarDayTitles()
    {
        if (FindChildByName(EntryCalendar, "PART_MonthView") is not Grid monthView) return;
        foreach (var title in monthView.Children.OfType<FrameworkElement>().Where(cell => Grid.GetRow(cell) == 0))
        {
            var text = title as TextBlock ?? FindVisualChild<TextBlock>(title);
            if (text is null) continue;
            text.SetResourceReference(TextBlock.ForegroundProperty, _styler.Applied is not null ? "Rd.InkMuted" : "TextMutedBrush");
        }
    }

    private static T? FindVisualChild<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T found) return found;
            if (FindVisualChild<T>(child) is { } deeper) return deeper;
        }
        return null;
    }

    // Records the exact item the user is viewing so reopening Journaux returns them there,
    // not just to the right sub-tab. Serialized as "<tab>:<kind>:<id>" (id optional for Personal).
    private void SaveActiveItem()
    {
        if (_activeTab is null) return;

        var payload = _activeTab switch
        {
            "Personal" => $"Personal:Personal:{_currentPageDate:yyyy-MM-dd}",
            "Recipes" => _selectedRecipe is null ? null : $"Recipes:Recipe:{_selectedRecipe.Id}",
            "Poetry" => _selectedPoem is not null ? $"Poetry:Poem:{_selectedPoem.Id}"
                       : _openRecueil is not null ? $"Poetry:Recueil:{_openRecueil.Id}"
                       : _poetryStandaloneActive ? "Poetry:Standalone:"
                       : "Poetry:Shelf:",
            "Artistic" => _currentProject is null ? null : $"Artistic:{(_filMode ? "ProjectFil" : "Project")}:{_currentProject.Id}",
            _ => null
        };
        _config.JournauxActiveItem = payload;
    }

    public void CaptureViewState() => SaveActiveItem();

    // Reopens the exact item the user last viewed (after the tab), mirroring ApplySearchResult. The pointer
    // is replayed on every Loaded, which is now correct: it always tracks the real screen (see SaveActiveItem),
    // so returning from another section lands the user back on the very book/page they left, not the shelf.
    private void RestoreActiveItem()
    {
        if (string.IsNullOrEmpty(_config.JournauxActiveItem)) return;

        var parts = _config.JournauxActiveItem.Split(':', 3);
        if (parts.Length < 3) return;

        // The sub-tab is rewritten on every tab click, the item pointer only when an item changes: if they
        // disagree, the tab is the newer truth and the pointer belongs to a tab the user has since left.
        if (!string.IsNullOrEmpty(_config.JournauxActiveTab) && parts[0] != _config.JournauxActiveTab) return;

        var kind = parts[1];
        var id = parts[2].Length > 0 ? int.TryParse(parts[2], out var parsed) ? parsed : -1 : -1;

        switch (kind)
        {
            case "Personal":
                if (DateTime.TryParseExact(parts[2], "yyyy-MM-dd", CultureInfo.InvariantCulture,
                        DateTimeStyles.None, out var pageDate))
                {
                    _currentPageDate = pageDate;
                }
                NavigateToDate(_currentPageDate);
                break;
            case "Recipe":
                if (id >= 0)
                {
                    _selectedRecipe = _recipeRepository.GetById(id);
                    RefreshRecipesList();
                }
                break;
            case "Poem":
                if (id >= 0 && _poemRepository.GetById(id) is { } poem)
                {
                    _selectedPoem = poem;
                    LandOnPoetryTab();
                    RefreshPoetry();
                    ShowPoetryPane(PoetryPane.Editor);
                }
                break;
            case "Recueil":
                if (id > 0 && _recueilRepository.GetAll().FirstOrDefault(r => r.Id == id) is { } book)
                {
                    _selectedPoem = null;
                    LandOnPoetryTab();
                    RefreshRecueilFilterList();
                    OpenRecueilBook(book);
                }
                else
                {
                    RestorePoetryShelf();
                }
                break;
            case "Standalone":
                _selectedPoem = null;
                LandOnPoetryTab();
                RefreshRecueilFilterList();
                OpenRecueilBook(GetUnclassifiedRecueil()); // the old « Sans recueil » list: its poems live in the catch-all
                break;
            case "Project":
            case "ProjectFil":
                if (id >= 0)
                {
                    var project = _projectRepository.GetById(id);
                    if (project is not null)
                    {
                        SetFilMode(kind == "ProjectFil");
                        OpenProject(project);
                    }
                }
                break;
            default: // "Shelf"
                RestorePoetryShelf();
                break;
        }
    }

    // Ensures the poetry tab is the live one (pointer deep-links must not respect a stale JournauxActiveTab).
    private void LandOnPoetryTab()
    {
        _activeTab = "Poetry";
        _config.JournauxActiveTab = "Poetry";
        SwitchJournalTab(PoetryJournalTab, "Poetry");
    }

    // Restores the bookshelf itself: no book open, no page open, the shelf grid in front.
    private void RestorePoetryShelf()
    {
        _selectedPoem = null;
        _openRecueil = null;
        _poetryStandaloneActive = false;
        LandOnPoetryTab();
        RefreshRecueilFilterList();
        RefreshBookshelf();
        ShowPoetryPane(PoetryPane.Bookshelf);
    }

    private void JournalTypeTab_OnClick(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton clicked || clicked.Tag is not string type) return;

        foreach (var tab in new[] { PersonalJournalTab, RecipesJournalTab, NotesJournalTab, PoetryJournalTab, ArtisticJournalTab, ReferencesJournalTab, InspirationsJournalTab })
        {
            tab.IsChecked = tab == clicked;
        }

        SwitchJournalTab(clicked, type);

        if (type == "Recipes") RefreshRecipesList();
        if (type == "Poetry") RefreshPoetry();
        if (type == "References") ReferencesPane.Refresh();
        if (type == "Inspirations") InspirationsPane.Refresh();
        if (type == "Notes") NotesPane.Refresh();

        // Re-point at what the new tab shows, so the item of the tab just left can't drag the user back there.
        SaveActiveItem();
    }

    // Two-finger horizontal touchpad swipes arrive as the native WM_MOUSEHWHEEL message, which WPF's
    // MouseWheel event does not surface at all - needs a raw window message hook to catch it.
    private const int WM_MOUSEHWHEEL = 0x020E;

    private void JournauxView_OnLoaded(object sender, RoutedEventArgs e)
    {
        if (PresentationSource.FromVisual(this) is HwndSource hwndSource)
        {
            hwndSource.AddHook(HorizontalWheelHook);
        }
    }

    private void GoToTodayButton_OnClick(object sender, RoutedEventArgs e)
    {
        EntryCalendar.DisplayDate = DateTime.Today;
        EntryCalendar.SelectedDate = DateTime.Today;
    }

    private void JournauxView_OnUnloaded(object sender, RoutedEventArgs e)
    {
        // The section is being replaced (Escape, nav switch, deep-link) — this is the last moment the
        // old visual tree still holds the typed values, and no LostFocus is guaranteed to have fired
        // on the focused field. Flush before the tree goes away, or the edits die with this instance.
        FlushPoemEdits();
        FlushEntryEdits();
        SaveRecipeFields();
        DropFreshRecipeIfUntouched(refresh: false);

        if (PresentationSource.FromVisual(this) is HwndSource hwndSource)
        {
            hwndSource.RemoveHook(HorizontalWheelHook);
        }
    }

    private IntPtr HorizontalWheelHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != WM_MOUSEHWHEEL || CanvasRoot.Visibility != Visibility.Visible) return IntPtr.Zero;

        var delta = (short)((wParam.ToInt64() >> 16) & 0xFFFF);
        CanvasScrollViewer.ScrollToHorizontalOffset(CanvasScrollViewer.HorizontalOffset + delta);
        handled = true;
        return IntPtr.Zero;
    }

    // Click-and-drag on empty canvas background scrolls the view - a touchpad has no scrollbar to grab,
    // so this is the main way to pan. Shift+wheel also scrolls horizontally (common touchpad convention).
    private void SetupCanvasPanning()
    {
        Point? panStart = null;
        double panStartHOffset = 0, panStartVOffset = 0;

        ElementCanvas.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (e.OriginalSource != ElementCanvas) return; // a child element handles its own drag instead
            SelectConnector(null); // a click on the empty board lets go of a chosen arrow
            CanvasRoot.Focus();    // so Ctrl+V / Suppr reach the board, not the last note typed in

            panStart = e.GetPosition(CanvasScrollViewer);
            panStartHOffset = CanvasScrollViewer.HorizontalOffset;
            panStartVOffset = CanvasScrollViewer.VerticalOffset;
            ElementCanvas.CaptureMouse();
            ElementCanvas.Cursor = Cursors.ScrollAll;
        };
        ElementCanvas.PreviewMouseMove += (_, e) =>
        {
            if (panStart is null || e.LeftButton != MouseButtonState.Pressed) return;
            var pos = e.GetPosition(CanvasScrollViewer);
            CanvasScrollViewer.ScrollToHorizontalOffset(panStartHOffset - (pos.X - panStart.Value.X));
            CanvasScrollViewer.ScrollToVerticalOffset(panStartVOffset - (pos.Y - panStart.Value.Y));
        };
        ElementCanvas.PreviewMouseLeftButtonUp += (_, _) =>
        {
            if (panStart is null) return;
            ElementCanvas.ReleaseMouseCapture();
            ElementCanvas.Cursor = Cursors.Arrow;
            panStart = null;
        };
    }

    private void CanvasScrollViewer_OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            ZoomBoard(e.Delta > 0 ? 1.1 : 1 / 1.1, e.GetPosition(CanvasScrollViewer));
            e.Handled = true;
            return;
        }
        if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) return;

        CanvasScrollViewer.ScrollToHorizontalOffset(CanvasScrollViewer.HorizontalOffset - e.Delta);
        e.Handled = true;
    }

    // Loads fully into memory and releases the file handle immediately, so the image file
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

    // A click that started on a Button, a TextBox, or the resize handle should never start a
    // canvas drag - only a plain click on the border/background should move the whole element.
    private static bool ShouldSkipDrag(DependencyObject? source)
    {
        while (source is not null)
        {
            if (source is ButtonBase or TextBoxBase) return true;
            if (source is FrameworkElement { Tag: "ResizeHandle" }) return true;
            source = VisualTreeHelper.GetParent(source);
        }
        return false;
    }
}
