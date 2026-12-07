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
    public static readonly string[] ArtTabs = { "Poetry", "Artistic", "References" };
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
        var mine = art ? new[] { PoetryJournalTab, ArtisticJournalTab, ReferencesJournalTab } : new[] { PersonalJournalTab, RecipesJournalTab, NotesJournalTab };
        var others = art ? new[] { PersonalJournalTab, RecipesJournalTab, NotesJournalTab } : new[] { PoetryJournalTab, ArtisticJournalTab, ReferencesJournalTab };
        // This section's last tab; before the split there was only JournauxActiveTab.
        var saved = art ? config.ArtActiveTab : config.QuotidienActiveTab;
        if (saved is null && IsArtTab(config.JournauxActiveTab) == art) saved = config.JournauxActiveTab;
        config.JournauxActiveTab = ModuleTabs.Apply(config, "Journaux", saved, art ? "Poetry" : "Personal", mine);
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
        foreach (var t in new[] { PersonalJournalTab, RecipesJournalTab, NotesJournalTab, PoetryJournalTab, ArtisticJournalTab, ReferencesJournalTab })
        {
            t.IsChecked = t == tab;
        }

        PersonalJournalRoot.Visibility = type == "Personal" ? Visibility.Visible : Visibility.Collapsed;
        RecipesRoot.Visibility = type == "Recipes" ? Visibility.Visible : Visibility.Collapsed;
        NotesRoot.Visibility = type == "Notes" ? Visibility.Visible : Visibility.Collapsed;
        PoetryRoot.Visibility = type == "Poetry" ? Visibility.Visible : Visibility.Collapsed;
        ArtisticJournalRoot.Visibility = type == "Artistic" ? Visibility.Visible : Visibility.Collapsed;
        ReferencesRoot.Visibility = type == "References" ? Visibility.Visible : Visibility.Collapsed;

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
            _ => null,
        };
        _styler.Apply();

        // Journal: the calendar keeps its own height in Nouveau, so the month's count sits right under it.
        CalendarRow.Height = isNew ? GridLength.Auto : new GridLength(1, GridUnitType.Star);
        CalendarFillerRow.Height = isNew ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
        RecolorCalendarDayTitles();
        NotesPane.ApplyStyle(isNew);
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

        foreach (var tab in new[] { PersonalJournalTab, RecipesJournalTab, NotesJournalTab, PoetryJournalTab, ArtisticJournalTab, ReferencesJournalTab })
        {
            tab.IsChecked = tab == clicked;
        }

        SwitchJournalTab(clicked, type);

        if (type == "Recipes") RefreshRecipesList();
        if (type == "Poetry") RefreshPoetry();
        if (type == "References") ReferencesPane.Refresh();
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

    // Re-syncs the toolbar picker with the repository. The board itself never hides: arriving on the
    // artistic tab lands straight on the canvas, with the newest project open when none is current.
    private void RefreshProjectsList()
    {
        var projects = _projectRepository.GetAll();
        ArtisticProject? toSelect = null;
        if (_currentProject is not null)
        {
            foreach (var p in projects) if (p.Id == _currentProject.Id) toSelect = p;
        }
        else if (projects.Count > 0)
        {
            toSelect = projects[projects.Count - 1]; // newest: GetAll orders CreatedAt-ascending
        }
        _suppressProjectEvent = true;
        ProjectPicker.ItemsSource = projects;
        ProjectPicker.SelectedItem = toSelect;
        _suppressProjectEvent = false;
        if (toSelect is not null && _currentProject?.Id != toSelect.Id) OpenProject(toSelect);
        UpdateArtToolbar();
    }

    // The board's tools only with a project open (there is nothing to add to otherwise): without one, a line
    // says how to start instead. Undo / redo, on the right, belong to the board (hidden on the Fil).
    private void UpdateArtToolbar()
    {
        var hasProject = _currentProject is not null;
        CanvasToolsPanel.Visibility = hasProject && !_filMode ? Visibility.Visible : Visibility.Collapsed;
        CanvasHistoryPanel.Visibility = hasProject && !_filMode ? Visibility.Visible : Visibility.Collapsed;
        FilAddButton.Visibility = hasProject && _filMode ? Visibility.Visible : Visibility.Collapsed;
        NoProjectHint.Visibility = hasProject ? Visibility.Collapsed : Visibility.Visible;
    }

    private void NewProjectButton_OnClick(object sender, RoutedEventArgs e)
    {
        var title = NewProjectTitleInput.Text.Trim();
        if (title.Length == 0) return;

        _projectRepository.Add(new ArtisticProject { Title = title, CreatedAt = DateTime.Now });
        NewProjectTitleInput.Clear();
        _currentProject = null; // make RefreshProjectsList land on the newest — the one just created
        RefreshProjectsList();
    }

    private void ProjectPicker_OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressProjectEvent) return;
        if (ProjectPicker.SelectedItem is ArtisticProject project && _currentProject?.Id != project.Id)
            OpenProject(project);
    }

    private void OpenProject(ArtisticProject project)
    {
        _currentProject = project;
        _suppressProjectEvent = true;
        ProjectPicker.SelectedItem = project;
        _suppressProjectEvent = false;
        SaveActiveItem();
        _undoStack.Clear();
        _redoStack.Clear();
        _elementVisuals.Clear();
        _connectorVisuals.Clear();
        _isConnectMode = false;
        _pendingConnectFromId = null;
        DrawArrowButton.Content = "Tracer une flèche";
        _artBoardLookNew = IsArtBoardNew;

        ElementCanvas.Children.Clear();

        foreach (var element in _canvasRepository.GetByProject(project.Id))
        {
            var visual = CreateVisual(element);
            _elementVisuals[element.Id] = visual;
            ElementCanvas.Children.Add(visual);
        }

        foreach (var connector in _connectorRepository.GetByProject(project.Id))
        {
            AddConnectorVisual(connector);
        }

        if (_filMode) RefreshFil();
        UpdateArtToolbar();
        CanvasRoot.Focus();
    }

    // Escape cancels an in-flight arrow (the board has no "back to list" anymore); Ctrl+Z/Ctrl+Y drive
    // undo/redo unless focus is in a text note, where the native textbox undo should apply instead.
    private void CanvasRoot_OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            if (_isConnectMode)
            {
                DrawArrowButton_OnClick(sender, e);
                e.Handled = true;
            }
            return;
        }

        if (Keyboard.FocusedElement is TextBox) return;

        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && e.Key == Key.Z)
        {
            Undo();
            e.Handled = true;
        }
        else if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && e.Key == Key.Y)
        {
            Redo();
            e.Handled = true;
        }
    }

    private void UndoButton_OnClick(object sender, RoutedEventArgs e) => Undo();
    private void RedoButton_OnClick(object sender, RoutedEventArgs e) => Redo();

    private void Undo()
    {
        if (_undoStack.Count == 0) return;
        var command = _undoStack.Pop();
        command.Undo();
        _redoStack.Push(command);
    }

    private void Redo()
    {
        if (_redoStack.Count == 0) return;
        var command = _redoStack.Pop();
        command.Do();
        _undoStack.Push(command);
    }

    private void Execute(ICanvasCommand command)
    {
        command.Do();
        _undoStack.Push(command);
        _redoStack.Clear();
    }

    private void AddTextNoteButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_currentProject is null) return;
        AddElement(new CanvasElement
        {
            ProjectId = _currentProject.Id,
            Type = CanvasElementType.TextNote,
            X = 100,
            Y = 100,
            TextContent = "Nouvelle note",
            Width = DefaultTextWidth,
            Height = DefaultTextHeight
        });
    }

    private void AddImageButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_currentProject is null) return;

        var dialog = new OpenFileDialog { Filter = "Image files|*.png;*.jpg;*.jpeg;*.bmp;*.gif" };
        if (dialog.ShowDialog() != true) return;

        var relativePath = _mediaStorage.ImportArtwork(dialog.FileName);
        AddElement(new CanvasElement
        {
            ProjectId = _currentProject.Id,
            Type = CanvasElementType.Image,
            X = 100,
            Y = 100,
            ImagePath = relativePath,
            Width = DefaultImageWidth,
            Height = DefaultImageHeight
        });
    }

    private void AddReferenceButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_currentProject is null) return;

        // Observations on any kind of item. From the Fil, the ones the project already holds are left out.
        var all = _observationRepository.GetAllWithOwner();
        if (_filMode)
        {
            var linked = _referenceRepository.GetByProject(_currentProject.Id).Select(r => r.ObservationId).ToHashSet();
            all = all.Where(o => !linked.Contains(o.ObservationId)).ToList();
        }
        ObservationPickerList.ItemsSource = all;
        ReferencePickerOverlay.Visibility = Visibility.Visible;
        ReferencePickerOverlay.Focus();
    }

    private void ReferencePickerOverlay_OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            ReferencePickerOverlay.Visibility = Visibility.Collapsed;
            e.Handled = true;
        }
    }

    private void ObservationPickerList_OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ObservationPickerList.SelectedItem is not ObservationRepository.ObservationSummary summary || _currentProject is null) return;

        ReferencePickerOverlay.Visibility = Visibility.Collapsed;
        ObservationPickerList.SelectedItem = null;

        // From the Fil the observation is only linked to the project; no box is put on the board.
        if (_filMode)
        {
            _referenceRepository.Link(summary.ObservationId, _currentProject.Id);
            RefreshFil();
            return;
        }

        AddElement(new CanvasElement
        {
            ProjectId = _currentProject.Id,
            Type = CanvasElementType.ObservationReference,
            X = 100,
            Y = 100,
            ObservationId = summary.ObservationId,
            Width = DefaultReferenceWidth,
            Height = DefaultReferenceHeight
        });
    }

    // Toggles "connect mode": the next two element clicks draw a schematic arrow between them.
    private void DrawArrowButton_OnClick(object sender, RoutedEventArgs e)
    {
        _isConnectMode = !_isConnectMode;
        if (_pendingConnectFromId is int previousId && _elementVisuals.TryGetValue(previousId, out var previousVisual) && previousVisual is Border previousBorder)
        {
            previousBorder.BorderBrush = NormalBorderBrush;
        }
        _pendingConnectFromId = null;
        DrawArrowButton.Content = _isConnectMode ? "Annuler la flèche" : "Tracer une flèche";
    }

    private void HandleConnectClick(int elementId, Border border)
    {
        if (_pendingConnectFromId is null)
        {
            _pendingConnectFromId = elementId;
            border.BorderBrush = PendingConnectBrush;
        }
        else if (_pendingConnectFromId == elementId)
        {
            border.BorderBrush = NormalBorderBrush;
            _pendingConnectFromId = null;
        }
        else
        {
            var fromId = _pendingConnectFromId.Value;
            if (_elementVisuals.TryGetValue(fromId, out var fromVisual) && fromVisual is Border fromBorder)
            {
                fromBorder.BorderBrush = NormalBorderBrush;
            }
            AddConnector(fromId, elementId);
            _pendingConnectFromId = null;
            _isConnectMode = false;
            DrawArrowButton.Content = "Tracer une flèche";
        }
    }

    private void AddElement(CanvasElement element)
    {
        FrameworkElement? visual = null;
        // Putting an observation on the board links it to the project (it then shows in the Fil). The
        // link is only this command's to undo when the command created it: an observation already in
        // the Fil keeps its link.
        var createdLink = false;

        Execute(new CanvasCommand(
            doAction: () =>
            {
                // A redo puts back the same row (same Id) and the same visual: the commands stacked after
                // this one (move, resize, delete, arrows) hold that Id and that visual.
                if (visual is null) element.Id = _canvasRepository.Add(element);
                else _canvasRepository.Restore(element);
                if (element.Type == CanvasElementType.ObservationReference && element.ObservationId is int obsId)
                {
                    createdLink = !_referenceRepository.Exists(obsId, element.ProjectId);
                    _referenceRepository.Link(obsId, element.ProjectId);
                }
                visual ??= CreateVisual(element);
                _elementVisuals[element.Id] = visual;
                ElementCanvas.Children.Add(visual);
            },
            undoAction: () =>
            {
                ElementCanvas.Children.Remove(visual);
                _elementVisuals.Remove(element.Id);
                _canvasRepository.Delete(element.Id);
                if (createdLink && element.ObservationId is int obsId) _referenceRepository.Unlink(obsId, element.ProjectId);
            }));
    }

    // Removing an observation's box only takes it off the board: the project keeps referencing the
    // observation, which stays in the Fil (unlink it there).
    private void DeleteElement(CanvasElement element, FrameworkElement visual)
    {
        // Arrows attached to this element can't dangle - they're removed together with it and restored together on undo.
        var affectedConnectors = _connectorRepository.GetByProject(element.ProjectId)
            .Where(c => c.FromElementId == element.Id || c.ToElementId == element.Id)
            .ToList();

        Execute(new CanvasCommand(
            doAction: () =>
            {
                foreach (var connector in affectedConnectors) RemoveConnectorVisual(connector.Id);
                ElementCanvas.Children.Remove(visual);
                _elementVisuals.Remove(element.Id);
                _canvasRepository.Delete(element.Id);
            },
            undoAction: () =>
            {
                _canvasRepository.Restore(element);
                _elementVisuals[element.Id] = visual;
                ElementCanvas.Children.Add(visual);
                foreach (var connector in affectedConnectors)
                {
                    _connectorRepository.Restore(connector);
                    AddConnectorVisual(connector);
                }
            }));
    }

    private void MoveElement(CanvasElement element, FrameworkElement visual, double oldX, double oldY, double newX, double newY)
    {
        Execute(new CanvasCommand(
            doAction: () =>
            {
                Canvas.SetLeft(visual, newX);
                Canvas.SetTop(visual, newY);
                _canvasRepository.UpdatePosition(element.Id, newX, newY);
                element.X = newX;
                element.Y = newY;
                UpdateConnectorsFor(element.Id);
            },
            undoAction: () =>
            {
                Canvas.SetLeft(visual, oldX);
                Canvas.SetTop(visual, oldY);
                _canvasRepository.UpdatePosition(element.Id, oldX, oldY);
                element.X = oldX;
                element.Y = oldY;
                UpdateConnectorsFor(element.Id);
            }));
    }

    private void ResizeElement(CanvasElement element, FrameworkElement visual, double oldWidth, double oldHeight, double newWidth, double newHeight)
    {
        Execute(new CanvasCommand(
            doAction: () =>
            {
                visual.Width = newWidth;
                visual.Height = newHeight;
                _canvasRepository.UpdateSize(element.Id, newWidth, newHeight);
                element.Width = newWidth;
                element.Height = newHeight;
                UpdateConnectorsFor(element.Id);
            },
            undoAction: () =>
            {
                visual.Width = oldWidth;
                visual.Height = oldHeight;
                _canvasRepository.UpdateSize(element.Id, oldWidth, oldHeight);
                element.Width = oldWidth;
                element.Height = oldHeight;
                UpdateConnectorsFor(element.Id);
            }));
    }

    private void EditText(CanvasElement element, TextBox textBox, string oldText, string newText)
    {
        Execute(new CanvasCommand(
            doAction: () =>
            {
                textBox.Text = newText;
                _canvasRepository.UpdateText(element.Id, newText);
                element.TextContent = newText;
            },
            undoAction: () =>
            {
                textBox.Text = oldText;
                _canvasRepository.UpdateText(element.Id, oldText);
                element.TextContent = oldText;
            }));
    }

    private void AddConnector(int fromElementId, int toElementId)
    {
        if (_currentProject is null) return;

        var connector = new CanvasConnector { ProjectId = _currentProject.Id, FromElementId = fromElementId, ToElementId = toElementId };
        var added = false;

        Execute(new CanvasCommand(
            doAction: () =>
            {
                // Same Id on a redo, for the same reason as in AddElement.
                if (!added) connector.Id = _connectorRepository.Add(connector);
                else _connectorRepository.Restore(connector);
                added = true;
                AddConnectorVisual(connector);
            },
            undoAction: () => RemoveConnectorVisual(connector.Id)));
    }

    private void AddConnectorVisual(CanvasConnector connector)
    {
        var connectorBrush = (Brush)Application.Current.FindResource("Accent2Brush");
        var line = new Line { Stroke = connectorBrush, StrokeThickness = 2 };
        var arrowHead = new Polygon { Fill = connectorBrush };
        if (IsArtBoardNew) ApplyArtThread(line, arrowHead);

        void DeleteThisConnector()
        {
            Execute(new CanvasCommand(
                doAction: () => RemoveConnectorVisual(connector.Id),
                undoAction: () =>
                {
                    _connectorRepository.Restore(connector);
                    AddConnectorVisual(connector);
                }));
        }

        line.MouseLeftButtonDown += (_, e) => { e.Handled = true; DeleteThisConnector(); };
        arrowHead.MouseLeftButtonDown += (_, e) => { e.Handled = true; DeleteThisConnector(); };

        Panel.SetZIndex(line, 0);
        Panel.SetZIndex(arrowHead, 0);
        ElementCanvas.Children.Add(line);
        ElementCanvas.Children.Add(arrowHead);
        _connectorVisuals[connector.Id] = new ConnectorVisual(line, arrowHead, connector.FromElementId, connector.ToElementId);
        UpdateConnectorVisual(connector.Id);
    }

    private void RemoveConnectorVisual(int connectorId)
    {
        if (_connectorVisuals.TryGetValue(connectorId, out var visual))
        {
            ElementCanvas.Children.Remove(visual.Line);
            ElementCanvas.Children.Remove(visual.ArrowHead);
            _connectorVisuals.Remove(connectorId);
        }
        _connectorRepository.Delete(connectorId);
    }

    private void UpdateConnectorsFor(int elementId)
    {
        foreach (var connectorId in _connectorVisuals
                     .Where(kv => kv.Value.FromElementId == elementId || kv.Value.ToElementId == elementId)
                     .Select(kv => kv.Key)
                     .ToList())
        {
            UpdateConnectorVisual(connectorId);
        }
    }

    private void UpdateConnectorVisual(int connectorId)
    {
        if (!_connectorVisuals.TryGetValue(connectorId, out var visual)) return;
        if (!_elementVisuals.TryGetValue(visual.FromElementId, out var fromElement)) return;
        if (!_elementVisuals.TryGetValue(visual.ToElementId, out var toElement)) return;

        var fromRect = GetBounds(fromElement);
        var toRect = GetBounds(toElement);
        var fromCenter = GetCenter(fromRect);
        var toCenter = GetCenter(toRect);

        // Clip to each box's edge so the arrow touches the border instead of crossing through the middle.
        var from = ClipToRectEdge(fromRect, fromCenter, toCenter);
        var to = ClipToRectEdge(toRect, toCenter, fromCenter);

        visual.Line.X1 = from.X;
        visual.Line.Y1 = from.Y;
        visual.Line.X2 = to.X;
        visual.Line.Y2 = to.Y;

        var angle = Math.Atan2(to.Y - from.Y, to.X - from.X);
        const double arrowLength = 12, arrowWidth = 7;
        var baseCenter = new Point(to.X - arrowLength * Math.Cos(angle), to.Y - arrowLength * Math.Sin(angle));
        var left = new Point(baseCenter.X - arrowWidth * Math.Sin(angle), baseCenter.Y + arrowWidth * Math.Cos(angle));
        var right = new Point(baseCenter.X + arrowWidth * Math.Sin(angle), baseCenter.Y - arrowWidth * Math.Cos(angle));

        visual.ArrowHead.Points = new PointCollection { to, left, right };
    }

    // Uses the explicitly-set Width/Height (not ActualWidth/ActualHeight) so this is correct even
    // before WPF has run a layout pass on a freshly-created element (e.g. right after opening a project).
    private static Rect GetBounds(FrameworkElement element) =>
        new(Canvas.GetLeft(element), Canvas.GetTop(element), element.Width, element.Height);

    private static Point GetCenter(Rect rect) => new(rect.X + rect.Width / 2, rect.Y + rect.Height / 2);

    // Finds where the line from `center` towards `target` crosses the edge of `rect` (axis-aligned box centered on `center`).
    private static Point ClipToRectEdge(Rect rect, Point center, Point target)
    {
        var dx = target.X - center.X;
        var dy = target.Y - center.Y;
        if (dx == 0 && dy == 0) return center;

        var halfWidth = rect.Width / 2;
        var halfHeight = rect.Height / 2;
        var scaleX = dx != 0 ? halfWidth / Math.Abs(dx) : double.PositiveInfinity;
        var scaleY = dy != 0 ? halfHeight / Math.Abs(dy) : double.PositiveInfinity;
        var scale = Math.Min(scaleX, scaleY);

        return new Point(center.X + dx * scale, center.Y + dy * scale);
    }

    private FrameworkElement CreateVisual(CanvasElement element)
    {
        FrameworkElement content = element.Type switch
        {
            CanvasElementType.TextNote => CreateTextNoteContent(element),
            CanvasElementType.Image => CreateImageContent(element),
            CanvasElementType.ObservationReference => CreateReferenceContent(element),
            _ => new Emoji.Wpf.TextBlock { Text = "?" }
        };
        // Reserve space so long text/images don't render underneath the delete button or resize handle.
        content.Margin = new Thickness(0, 0, 16, 12);

        var deleteButton = new Button
        {
            Content = "✕",
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Foreground = (Brush)Application.Current.FindResource("TextMutedBrush"),
            Cursor = Cursors.Hand,
            Padding = new Thickness(2),
            VerticalAlignment = VerticalAlignment.Top,
            HorizontalAlignment = HorizontalAlignment.Right
        };

        var resizeHandle = new Rectangle
        {
            Width = 10,
            Height = 10,
            Fill = (Brush)Application.Current.FindResource("TextMutedBrush"),
            Cursor = Cursors.SizeNWSE,
            Tag = "ResizeHandle",
            VerticalAlignment = VerticalAlignment.Bottom,
            HorizontalAlignment = HorizontalAlignment.Right
        };

        var grid = new Grid();
        grid.Children.Add(content);
        grid.Children.Add(deleteButton);
        grid.Children.Add(resizeHandle);

        var border = new Border
        {
            Background = (Brush)Application.Current.FindResource("Surface3Brush"),
            BorderBrush = NormalBorderBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(8),
            Width = element.Width ?? DefaultTextWidth,
            Height = element.Height ?? DefaultTextHeight,
            Child = grid,
            Cursor = Cursors.SizeAll
        };
        Panel.SetZIndex(border, 1);
        border.Tag = element; // read by OpenCanvasImageLarge, to step through the board's pictures

        Canvas.SetLeft(border, element.X);
        Canvas.SetTop(border, element.Y);

        Point? dragStart = null;
        double dragStartLeft = 0, dragStartTop = 0;

        border.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (_isConnectMode)
            {
                e.Handled = true;
                HandleConnectClick(element.Id, border);
                return;
            }

            if (ShouldSkipDrag(e.OriginalSource as DependencyObject)) return;

            // Double-click on a picture: shown large (zoom, ←/→ through the board's pictures). The first click of
            // the pair was an ordinary press-release without a move, so nothing was moved; this one starts no drag.
            if (e.ClickCount == 2 && element.Type == CanvasElementType.Image && !string.IsNullOrEmpty(element.ImagePath))
            {
                e.Handled = true;
                dragStart = null;
                if (border.IsMouseCaptured) border.ReleaseMouseCapture();
                OpenCanvasImageLarge(element);
                return;
            }

            dragStart = e.GetPosition(ElementCanvas);
            dragStartLeft = Canvas.GetLeft(border);
            dragStartTop = Canvas.GetTop(border);
            border.CaptureMouse();
            e.Handled = true;
        };
        border.MouseMove += (_, e) =>
        {
            if (dragStart is null || e.LeftButton != MouseButtonState.Pressed) return;
            var pos = e.GetPosition(ElementCanvas);
            Canvas.SetLeft(border, dragStartLeft + (pos.X - dragStart.Value.X));
            Canvas.SetTop(border, dragStartTop + (pos.Y - dragStart.Value.Y));
            UpdateConnectorsFor(element.Id);
        };
        border.MouseLeftButtonUp += (_, _) =>
        {
            if (dragStart is null) return;
            border.ReleaseMouseCapture();
            dragStart = null;

            var finalLeft = Canvas.GetLeft(border);
            var finalTop = Canvas.GetTop(border);
            if (Math.Abs(finalLeft - dragStartLeft) > 0.5 || Math.Abs(finalTop - dragStartTop) > 0.5)
            {
                MoveElement(element, border, dragStartLeft, dragStartTop, finalLeft, finalTop);
            }
        };

        deleteButton.Click += (_, e) =>
        {
            e.Handled = true;
            DeleteElement(element, border);
        };

        // Right-click on a picture: edit it in place (or undo the edit), or have the hub upscale it; the ×4 version
        // lands on this canvas, next to it.
        if (element.Type == CanvasElementType.Image && !string.IsNullOrEmpty(element.ImagePath))
        {
            var menu = new ContextMenu();
            var editItem = new MenuItem { Header = ImageEditing.EditLabel };
            editItem.Click += (_, _) => ShowEditedImage(element, border, content, ImageEditing.Edit(this, "CanvasElement", element.Id));
            menu.Items.Add(editItem);
            var undoItem = new MenuItem { Header = ImageEditing.UndoLabel };
            undoItem.Click += (_, _) => ShowEditedImage(element, border, content, ImageEditing.Undo(this, "CanvasElement", element.Id));
            menu.Items.Add(undoItem);
            var revertItem = new MenuItem { Header = ImageEditing.RevertLabel };
            revertItem.Click += (_, _) => ShowEditedImage(element, border, content, ImageEditing.Revert(this, "CanvasElement", element.Id));
            menu.Items.Add(revertItem);
            var finalItem = new MenuItem { Header = ImageEditing.FinalLabel };
            finalItem.Click += (_, _) => ShowEditedImage(element, border, content, ImageEditing.MakeFinal(this, "CanvasElement", element.Id));
            menu.Items.Add(finalItem);
            // The path changes with each edit: whether there is an original to go back to is decided on opening.
            menu.Opened += (_, _) => finalItem.Visibility = revertItem.Visibility =
                ImageEditing.IsEdited(element.ImagePath) ? Visibility.Visible : Visibility.Collapsed;
            if (UpscaleAction.Available)
            {
                var upscaleItem = new MenuItem { Header = UpscaleAction.Label };
                upscaleItem.Click += async (_, _) => await UpscaleAction.RequestAsync(upscaleItem, "CanvasElement", element.Id);
                menu.Items.Add(upscaleItem);
            }
            border.ContextMenu = menu;
        }

        Point? resizeStart = null;
        double resizeStartWidth = 0, resizeStartHeight = 0;

        resizeHandle.PreviewMouseLeftButtonDown += (_, e) =>
        {
            resizeStart = e.GetPosition(ElementCanvas);
            resizeStartWidth = border.Width;
            resizeStartHeight = border.Height;
            resizeHandle.CaptureMouse();
            e.Handled = true;
        };
        resizeHandle.PreviewMouseMove += (_, e) =>
        {
            if (resizeStart is null || e.LeftButton != MouseButtonState.Pressed) return;
            var pos = e.GetPosition(ElementCanvas);
            border.Width = Math.Max(MinElementWidth, resizeStartWidth + (pos.X - resizeStart.Value.X));
            border.Height = Math.Max(MinElementHeight, resizeStartHeight + (pos.Y - resizeStart.Value.Y));
            UpdateConnectorsFor(element.Id);
            e.Handled = true;
        };
        resizeHandle.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (resizeStart is null) return;
            resizeHandle.ReleaseMouseCapture();
            resizeStart = null;
            if (Math.Abs(border.Width - resizeStartWidth) > 0.5 || Math.Abs(border.Height - resizeStartHeight) > 0.5)
            {
                ResizeElement(element, border, resizeStartWidth, resizeStartHeight, border.Width, border.Height);
            }
            e.Handled = true;
        };

        if (IsArtBoardNew) ApplyArtLook(element, border);
        return border;
    }

    private FrameworkElement CreateTextNoteContent(CanvasElement element)
    {
        var textBox = new TextBox
        {
            Text = element.TextContent ?? string.Empty,
            TextWrapping = TextWrapping.Wrap,
            AcceptsReturn = true,
            Background = Brushes.Transparent,
            Foreground = Brushes.White,
            BorderThickness = new Thickness(0)
        };

        var originalText = textBox.Text;
        textBox.GotFocus += (_, _) => originalText = textBox.Text;
        textBox.LostFocus += (_, _) =>
        {
            if (textBox.Text != originalText)
            {
                EditText(element, textBox, originalText, textBox.Text);
                originalText = textBox.Text;
            }
        };

        return textBox;
    }

    private FrameworkElement CreateImageContent(CanvasElement element)
    {
        return new Image
        {
            Source = LoadImage(MediaStorage.ResolveFullPath(element.ImagePath!)),
            Stretch = Stretch.Uniform
        };
    }

    // The board's pictures in reading order (top to bottom, then left to right), opened large on this one, with
    // « Modifier » / « Revenir à l'original » / « Agrandir ×4 » as for journal photos. Edits made there show here after.
    private void OpenCanvasImageLarge(CanvasElement clicked)
    {
        var images = _elementVisuals.Values.OfType<Border>()
            .Where(b => b.Tag is CanvasElement { Type: CanvasElementType.Image, ImagePath.Length: > 0 })
            .OrderBy(Canvas.GetTop).ThenBy(Canvas.GetLeft)
            .ToList();
        var index = images.FindIndex(b => ((CanvasElement)b.Tag).Id == clicked.Id);
        if (index < 0) return;

        var elements = images.Select(b => (CanvasElement)b.Tag).ToList();
        var viewer = new PhotoViewerWindow(
            elements.Select(el => MediaStorage.ResolveFullPath(el.ImagePath!)).ToList(), index,
            "CanvasElement", elements.Select(el => (long)el.Id).ToList()) { Owner = Window.GetWindow(this) };
        viewer.ShowDialog();
        if (!viewer.ImagesChanged) return;

        for (var i = 0; i < images.Count; i++)
        {
            var element = elements[i];
            if (_canvasRepository.GetById(element.Id) is not { } fresh || fresh.ImagePath == element.ImagePath || fresh.ImagePath is null) continue;
            var content = images[i].Child is Grid { Children.Count: > 0 } grid ? (FrameworkElement)grid.Children[0] : null;
            if (content is null) continue;
            var height = fresh.Height is double h && h != element.Height ? h : (double?)null;
            ShowEditedImage(element, images[i], content, new ImageEditOutcome(fresh.ImagePath, 0, 0, height));
        }
    }

    // After « Modifier » / « Revenir à l'original »: the element shows its new file (and, after an edit, takes the
    // new picture's shape at the same width), without rebuilding the board.
    private void ShowEditedImage(CanvasElement element, Border border, FrameworkElement content, ImageEditOutcome? outcome)
    {
        if (outcome is null) return;
        element.ImagePath = outcome.ImagePath;
        if (content is Image image) image.Source = LoadImage(MediaStorage.ResolveFullPath(outcome.ImagePath));
        if (outcome.CanvasHeight is double height)
        {
            element.Height = height;
            border.Height = Math.Max(MinElementHeight, height);
        }
        UpdateConnectorsFor(element.Id);
    }

    private FrameworkElement CreateReferenceContent(CanvasElement element)
    {
        // The owner can be any kind of item (a work, a poem, a journal day…), so the title comes from the summary.
        var observation = element.ObservationId is int obsId ? _observationRepository.GetSummary(obsId) : null;

        // Shown directly on the canvas (no popup) - resize the element to read more of the observation.
        var header = observation?.Label ?? "(observation supprimée)";
        var body = observation?.Content ?? string.Empty;

        var panel = new StackPanel();
        panel.Children.Add(new Emoji.Wpf.TextBlock
        {
            Text = header,
            Foreground = Brushes.White,
            FontWeight = FontWeights.Bold,
            FontStyle = FontStyles.Italic,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 4)
        });
        if (body.Length > 0)
        {
            panel.Children.Add(new Emoji.Wpf.TextBlock
            {
                Text = body,
                Foreground = (Brush)Application.Current.FindResource("TextBrush"),
                TextWrapping = TextWrapping.Wrap
            });
        }

        return panel;
    }

    // --- Journal personnel ---
    // A calendar (chips mark days with an entry) + a "book" page showing one entry at a time,
    // in chronological order. Opens on today so writing a new entry is immediate.

    private DateTime _currentPageDate = DateTime.Today;

    private void RefreshCalendarChips()
    {
        EntryDateBackgroundConverter.DatesWithEntries = _journalEntryRepository.GetAll()
            .Select(entry => entry.EntryDate.Date)
            .ToHashSet();

        // WPF doesn't re-run the day-button Background binding on its own when the underlying set
        // changes - reassigning the style forces every day cell to rebuild and re-evaluate it. Re-attached as a
        // resource reference, so the « Style de l'app » dictionaries keep driving it.
        EntryCalendar.CalendarDayButtonStyle = null;
        EntryCalendar.SetResourceReference(System.Windows.Controls.Calendar.CalendarDayButtonStyleProperty, "EntryDayButtonStyle");
        UpdateMonthStats();
    }

    // Nouveau: « 18 pages écrites ce mois · série de 6 jours » under the calendar (hidden in Classique).
    private void UpdateMonthStats()
    {
        var shown = EntryCalendar.DisplayDate;
        var dates = EntryDateBackgroundConverter.DatesWithEntries;
        var pages = dates.Count(d => d.Year == shown.Year && d.Month == shown.Month);
        var day = DateTime.Today;
        if (!dates.Contains(day)) day = day.AddDays(-1);
        var streak = 0;
        while (dates.Contains(day)) { streak++; day = day.AddDays(-1); }

        var text = pages == 0 ? "Aucune page ce mois-ci" : $"{pages} page{(pages > 1 ? "s" : "")} écrite{(pages > 1 ? "s" : "")} ce mois";
        if (streak >= 2) text += $" · série de {streak} jours";
        JournalMonthStats.Text = text;
    }

    // Nouveau: the page written on this day a year earlier, if any, at the foot of the left page.
    private DateTime? _memoryDate;

    private void UpdateJournalMemory(IEnumerable<JournalEntry> entries)
    {
        var yearAgo = _currentPageDate.AddYears(-1);
        var memory = entries.Where(entry => entry.EntryDate.Date == yearAgo && entry.Text.Trim().Length > 0)
            .OrderByDescending(entry => entry.Text.Length)
            .FirstOrDefault();
        _memoryDate = memory?.EntryDate.Date;
        JournalMemoryBox.Visibility = memory is null ? Visibility.Collapsed : Visibility.Visible;
        if (memory is null) return;
        var excerpt = memory.Text.Trim().Replace('\n', ' ');
        if (excerpt.Length > 140) excerpt = excerpt[..140].TrimEnd() + "…";
        JournalMemoryText.Text = $"Il y a un an : « {excerpt} »";
    }

    private void JournalMemoryBox_OnMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_memoryDate is { } date) NavigateToDate(date);
    }

    private void NavigateToDate(DateTime date)
    {
        _currentPageDate = date.Date;
        // The phone can hold several entries for one day (an empty one left beside the written one): the page shows
        // the one with the most text, the latest on a tie, so an empty row never hides the day's writing.
        var entries = _journalEntryRepository.GetAll();
        _selectedEntry = entries
            .Where(entry => entry.EntryDate.Date == _currentPageDate)
            .OrderByDescending(entry => entry.Text.Length)
            .ThenByDescending(entry => entry.Id)
            .FirstOrDefault();
        SaveActiveItem();

        PageDateText.Text = _currentPageDate.ToString("dddd d MMMM yyyy", CultureInfo.CurrentCulture);
        var heroDate = _currentPageDate.ToString(_currentPageDate.Year == DateTime.Today.Year ? "dddd d MMMM" : "dddd d MMMM yyyy", CultureInfo.CurrentCulture);
        PageDateHero.Text = char.ToUpperInvariant(heroDate[0]) + heroDate[1..];
        UpdateJournalMemory(entries);
        EntryTitleInput.Text = _selectedEntry?.Title ?? string.Empty;
        EntryTextInput.Text = _selectedEntry?.Text ?? string.Empty;
        EntryTagsInput.Text = string.Empty; // the field adds tags; the chips show them
        RefreshObservationButtons();
        UpdateDeleteEntryButton();
        RenderEntryTags();
        RefreshEntryPhotos();

        if (EntryCalendar.SelectedDate != _currentPageDate) EntryCalendar.SelectedDate = _currentPageDate;
        if (EntryCalendar.DisplayDate.Year != _currentPageDate.Year || EntryCalendar.DisplayDate.Month != _currentPageDate.Month)
        {
            EntryCalendar.DisplayDate = _currentPageDate;
        }
    }

    // Keeps the month label above the calendar in sync with the calendar's visible month.
    private void UpdateMonthHeader()
    {
        var month = EntryCalendar.DisplayDate.ToString("MMMM yyyy", CultureInfo.CurrentCulture);
        MonthHeader.Text = char.ToUpperInvariant(month[0]) + month.Substring(1);
        var monthName = EntryCalendar.DisplayDate.ToString("MMMM", CultureInfo.CurrentCulture);
        MonthHeaderNewMonth.Text = char.ToUpperInvariant(monthName[0]) + monthName[1..];
        MonthHeaderNewYear.Text = EntryCalendar.DisplayDate.Year.ToString(CultureInfo.InvariantCulture);
        UpdateMonthStats();
    }

    // The default Calendar template renders its own month/year header + prev/next arrows, and
    // wraps the day grid in a white PART_CalendarItemContainer Border. The app draws its own
    // header above the grid, so we collapse the native ones. We hook PART_CalendarItem.Loaded
    // (which fires after the CalendarItem's own template is applied) to reach the header.
    private void HideNativeCalendarHeader()
    {
        EntryCalendar.Loaded += (_, _) =>
        {
            try
            {
                EntryCalendar.ApplyTemplate();
                var calendarItem = FindChildByName(EntryCalendar, "PART_CalendarItem") as CalendarItem;
                if (calendarItem is null) return;
                calendarItem.ApplyTemplate();

                // The CalendarItem's root Grid's first child is the white Border that wraps the
                // header + day grid. Clear its background so the day grid sits on the card.
                var rootGrid = FindChildByName(calendarItem, "PART_Root") as Grid;
                if (rootGrid is not null && VisualTreeHelper.GetChild(rootGrid, 0) is Border whiteBorder)
                {
                    whiteBorder.Background = Brushes.Transparent;
                    whiteBorder.BorderBrush = Brushes.Transparent;
                    whiteBorder.BorderThickness = new Thickness(0);
                }

                // The CalendarItem and the Calendar root carry a solid white background that shows
                // as the outer frame around the chips. Clear them, plus any nested white Border,
                // so the day grid sits transparently on the card.
                calendarItem.Background = Brushes.Transparent;
                EntryCalendar.Background = Brushes.Transparent;
                ClearWhiteBorders(EntryCalendar, new System.Text.StringBuilder());

                // Hide the native month/year header button and the prev/next arrows inside the grid
                // (the app draws its own month navigation above the grid).
                foreach (var native in new[] { "PART_HeaderButton", "PART_PreviousButton", "PART_NextButton" })
                {
                    var el = FindChildByName(calendarItem, native) as FrameworkElement;
                    if (el is not null) el.Visibility = Visibility.Collapsed;
                }
                RecolorCalendarDayTitles();
            }
            catch (Exception ex)
            {
                if (!AkashicRecords.Infrastructure.Configuration.AppPaths.InSlot) // no log outside a profile slot's folder
                System.IO.File.WriteAllText(
                    System.IO.Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                        "AkashicRecords", "calendar-error.log"),
                    ex.ToString());
            }
        };
    }

    private static void ClearWhiteBorders(DependencyObject root, System.Text.StringBuilder log)
    {
        if (root is Border b)
        {
            var bg = b.Background as SolidColorBrush;
            var bb = b.BorderBrush as SolidColorBrush;
            var isWhite = (bg != null && bg.Color.R > 240 && bg.Color.G > 240 && bg.Color.B > 240)
                       || (bb != null && bb.Color.R > 240 && bb.Color.G > 240 && bb.Color.B > 240);
            if (isWhite)
            {
                log.AppendLine($"clearing white bg={(bg != null ? $"#{bg.Color.R:X2}{bg.Color.G:X2}{bg.Color.B:X2}" : "null")} bb={(bb != null ? $"#{bb.Color.R:X2}{bb.Color.G:X2}{bb.Color.B:X2}" : "null")} name={b.Name}");
                b.Background = Brushes.Transparent;
                b.BorderBrush = Brushes.Transparent;
                b.BorderThickness = new Thickness(0);
            }
        }
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            ClearWhiteBorders(VisualTreeHelper.GetChild(root, i), log);
    }

    private static FrameworkElement? FindChildByName(DependencyObject root, string name)
    {
        foreach (var child in Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(root))
                     .Select(i => VisualTreeHelper.GetChild(root, i)))
        {
            if (child is FrameworkElement el && el.Name == name) return el;
            var found = FindChildByName(child, name);
            if (found is not null) return found;
        }
        return null;
    }

    private void PreviousMonthButton_OnClick(object sender, RoutedEventArgs e)
    {
        EntryCalendar.DisplayDate = EntryCalendar.DisplayDate.AddMonths(-1);
        UpdateMonthHeader();
    }

    private void NextMonthButton_OnClick(object sender, RoutedEventArgs e)
    {
        EntryCalendar.DisplayDate = EntryCalendar.DisplayDate.AddMonths(1);
        UpdateMonthHeader();
    }

    // Renders the entry's tags as chips (a click removes one). The text box below only adds tags (comma-separated),
    // so the tags are shown once: chips under the text in Classique, beside the date in Nouveau.
    private void RenderEntryTags()
    {
        EntryTagsPanel.Children.Clear();
        EntryHeaderTagsPanel.Children.Clear();

        var tags = string.IsNullOrWhiteSpace(_selectedEntry?.Tags)
            ? Array.Empty<string>()
            : _selectedEntry!.Tags.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        // Two sets of the same chips: under the text (Classique) and beside the date (Nouveau); the style shows one.
        // Resource references, so they take the colours of whichever style is on.
        foreach (var panel in new Panel[] { EntryTagsPanel, EntryHeaderTagsPanel })
        {
            foreach (var tag in tags)
            {
                var chip = new Button
                {
                    Content = tag,
                    Cursor = Cursors.Hand,
                    Margin = panel == EntryTagsPanel ? new Thickness(0, 0, 6, 6) : new Thickness(8, 0, 0, 0),
                    ToolTip = "Retirer ce tag"
                };
                chip.SetResourceReference(StyleProperty, "ChipButtonStyle");
                chip.SetResourceReference(BackgroundProperty, "Surface3Brush");
                chip.SetResourceReference(ForegroundProperty, "TextBrush");
                chip.Click += (_, _) => RemoveTag(tag);
                panel.Children.Add(chip);
            }
        }

        UpdateEntryTagsInputPlaceholder();
    }

    private void UpdateEntryTagsInputPlaceholder()
    {
        // WPF TextBox has no native PlaceholderText, so we toggle an overlay TextBlock.
        EntryTagsPlaceholder.Visibility = EntryTagsInput.Text.Length > 0
            ? Visibility.Collapsed
            : Visibility.Visible;
    }

    private void RemoveTag(string tag)
    {
        if (_selectedEntry is null) return;

        var tags = (_selectedEntry.Tags ?? string.Empty)
            .Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(t => !string.Equals(t, tag, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        _selectedEntry.Tags = string.Join(", ", tags);
        _journalEntryRepository.Update(_selectedEntry.Id, _selectedEntry.Title, _selectedEntry.Text, _selectedEntry.EntryDate, _selectedEntry.Tags);
        RenderEntryTags();
    }

    // The tag editor is a plain TextBox; we just refresh the chips + placeholder live as the user
    // types. The real save happens on lost focus (see EntryTagsInput_OnLostFocus).
    private void EntryTagsInput_OnTextChanged(object sender, TextChangedEventArgs e)
    {
        UpdateEntryTagsInputPlaceholder();
    }

    private void EntryCalendar_OnSelectedDatesChanged(object sender, SelectionChangedEventArgs e)
    {
        if (EntryCalendar.SelectedDate is { } date && date.Date != _currentPageDate)
        {
            NavigateToDate(date);
        }
    }

    private void PreviousEntryButton_OnClick(object sender, RoutedEventArgs e)
    {
        var previous = _journalEntryRepository.GetAll()
            .Where(entry => entry.EntryDate.Date < _currentPageDate)
            .OrderByDescending(entry => entry.EntryDate)
            .FirstOrDefault();
        if (previous is not null) NavigateToDate(previous.EntryDate);
    }

    private void NextEntryButton_OnClick(object sender, RoutedEventArgs e)
    {
        var next = _journalEntryRepository.GetAll()
            .Where(entry => entry.EntryDate.Date > _currentPageDate)
            .OrderBy(entry => entry.EntryDate)
            .FirstOrDefault();
        if (next is not null) NavigateToDate(next.EntryDate);
    }

    // The page for "today" (or any browsed date) has no db row until the user actually writes
    // something - avoids littering the journal with empty entries for dates merely browsed past.
    private JournalEntry EnsureSelectedEntryExists()
    {
        if (_selectedEntry is not null) return _selectedEntry;

        var entry = new JournalEntry { Title = string.Empty, EntryDate = _currentPageDate };
        entry.Id = _journalEntryRepository.Add(entry);
        _selectedEntry = entry;
        UpdateDeleteEntryButton();
        RefreshCalendarChips();
        return entry;
    }

    // « Supprimer cette entrée » only where there is an entry: a day merely browsed has no row, and the
    // button did nothing there.
    private void UpdateDeleteEntryButton() =>
        DeleteEntryButton.Visibility = _selectedEntry is null ? Visibility.Collapsed : Visibility.Visible;

    // What is typed on the journal page and not saved yet (the focused field has had no LostFocus).
    // A day with nothing typed still gets no row.
    private void FlushEntryEdits()
    {
        var title = EntryTitleInput.Text.Trim();
        var text = EntryTextInput.Text;
        var typedTags = EntryTagsInput.Text.Trim();
        var tags = typedTags.Length == 0 ? _selectedEntry?.Tags ?? string.Empty : MergedTags(typedTags);

        if (_selectedEntry is null)
        {
            if (title.Length == 0 && text.Length == 0 && tags.Length == 0) return;
        }
        else if ((_selectedEntry.Title ?? string.Empty) == title && (_selectedEntry.Text ?? string.Empty) == text
                 && (_selectedEntry.Tags ?? string.Empty) == tags)
        {
            return;
        }

        var entry = EnsureSelectedEntryExists();
        entry.Title = title;
        entry.Text = text;
        entry.Tags = tags;
        _journalEntryRepository.Update(entry.Id, entry.Title, entry.Text, entry.EntryDate, entry.Tags);
    }

    private void EntryTitleInput_OnLostFocus(object sender, RoutedEventArgs e)
    {
        var title = EntryTitleInput.Text.Trim();
        if (_selectedEntry is null && title.Length == 0) return;

        var entry = EnsureSelectedEntryExists();
        entry.Title = title;
        _journalEntryRepository.Update(entry.Id, entry.Title, entry.Text, entry.EntryDate, entry.Tags);
    }

    private void EntryTextInput_OnLostFocus(object sender, RoutedEventArgs e)
    {
        if (_selectedEntry is null && EntryTextInput.Text.Length == 0) return;

        var entry = EnsureSelectedEntryExists();
        entry.Text = EntryTextInput.Text;
        _journalEntryRepository.Update(entry.Id, entry.Title, entry.Text, entry.EntryDate, entry.Tags);
    }

    private void EntryTagsInput_OnLostFocus(object sender, RoutedEventArgs e)
    {
        var typed = EntryTagsInput.Text.Trim();
        if (typed.Length == 0) return;

        var entry = EnsureSelectedEntryExists();
        entry.Tags = MergedTags(typed);
        _journalEntryRepository.Update(entry.Id, entry.Title, entry.Text, entry.EntryDate, entry.Tags);
        EntryTagsInput.Text = string.Empty;
        RenderEntryTags();
    }

    // The entry's tags plus the ones typed (comma-separated), each once.
    private string MergedTags(string typed)
    {
        var split = new[] { ',' };
        var all = (_selectedEntry?.Tags ?? string.Empty).Split(split, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Concat(typed.Split(split, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Distinct(StringComparer.OrdinalIgnoreCase);
        return string.Join(", ", all);
    }

    private void RefreshEntryPhotos()
    {
        EntryPhotosPanel.Children.Clear();
        EntryPhotosSummary.Text = string.Empty;
        if (_selectedEntry is null) return;

        var photos = _journalPhotoRepository.GetByEntry(_selectedEntry.Id);
        EntryPhotosSummary.Text = photos.Count switch { 0 => string.Empty, 1 => "1 photo", var n => $"{n} photos" };
        foreach (var photo in photos)
        {
            var image = new Image
            {
                Source = LoadImage(MediaStorage.ResolveFullPath(photo.ImagePath)),
                Height = 90,
                Stretch = Stretch.Uniform,
                Margin = new Thickness(0, 0, 6, 6),
                Cursor = Cursors.Hand,
                ToolTip = "Ouvrir en grand"
            };
            // A click opens the photo large, with the entry's other photos to step through and a "save as".
            image.MouseLeftButtonUp += (_, _) =>
            {
                var paths = photos.Select(p => MediaStorage.ResolveFullPath(p.ImagePath)).ToList();
                var ids = photos.Select(p => (long)p.Id).ToList();
                var viewer = new PhotoViewerWindow(paths, photos.ToList().IndexOf(photo), "JournalPhoto", ids) { Owner = Window.GetWindow(this) };
                viewer.ShowDialog();
                if (viewer.ImagesChanged) RefreshEntryPhotos();
            };

            // Right-click: edit (or undo the edit), or upscale, without opening it.
            var menu = new ContextMenu();
            var editItem = new MenuItem { Header = ImageEditing.EditLabel };
            editItem.Click += (_, _) => { if (ImageEditing.Edit(this, "JournalPhoto", photo.Id) is not null) RefreshEntryPhotos(); };
            menu.Items.Add(editItem);
            if (ImageEditing.IsEdited(photo.ImagePath))
            {
                if (ImageEditing.HasPreviousStep(photo.ImagePath))
                {
                    var undoItem = new MenuItem { Header = ImageEditing.UndoLabel };
                    undoItem.Click += (_, _) => { if (ImageEditing.Undo(this, "JournalPhoto", photo.Id) is not null) RefreshEntryPhotos(); };
                    menu.Items.Add(undoItem);
                }
                var revertItem = new MenuItem { Header = ImageEditing.RevertLabel };
                revertItem.Click += (_, _) => { if (ImageEditing.Revert(this, "JournalPhoto", photo.Id) is not null) RefreshEntryPhotos(); };
                menu.Items.Add(revertItem);
                var finalItem = new MenuItem { Header = ImageEditing.FinalLabel };
                finalItem.Click += (_, _) => { if (ImageEditing.MakeFinal(this, "JournalPhoto", photo.Id) is not null) RefreshEntryPhotos(); };
                menu.Items.Add(finalItem);
            }
            if (UpscaleAction.Available)
            {
                var upscaleItem = new MenuItem { Header = UpscaleAction.Label };
                upscaleItem.Click += async (_, _) => await UpscaleAction.RequestAsync(image, "JournalPhoto", photo.Id);
                menu.Items.Add(upscaleItem);
            }
            FollowSectionTheme(menu);
            image.ContextMenu = menu;

            var deleteButton = new Button
            {
                Content = "✕",
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Foreground = (Brush)Application.Current.FindResource("TextMutedBrush"),
                Cursor = Cursors.Hand,
                VerticalAlignment = VerticalAlignment.Top,
                HorizontalAlignment = HorizontalAlignment.Right
            };
            deleteButton.Click += (_, e) =>
            {
                e.Handled = true;
                if (!ConfirmDelete.Ask("Supprimer cette photo du journal ?")) return;
                _journalPhotoRepository.Delete(photo.Id);
                MediaStorage.DeleteFile(photo.ImagePath);
                RefreshEntryPhotos();
            };

            var grid = new Grid();
            grid.Children.Add(image);
            if (MediaKinds.IsVideo(photo.ImagePath))
            {
                // No editing or upscaling for a video: only the play mark over its poster.
                image.ContextMenu = null;
                image.ToolTip = "Lire la vidéo";
                var badge = VideoPosters.Badge(30);
                badge.Margin = new Thickness(0, 0, 6, 6);
                grid.Children.Add(badge);
            }
            grid.Children.Add(deleteButton);
            // A frame with no look in Classique; a print laid on the page, tilted one way or the other, in Nouveau.
            var frame = new Border { Child = grid };
            frame.SetResourceReference(StyleProperty, EntryPhotosPanel.Children.Count % 2 == 0 ? "JournalPhotoFrameStyleA" : "JournalPhotoFrameStyleB");
            EntryPhotosPanel.Children.Add(frame);
        }
    }

    private void AddEntryPhotoButton_OnClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = MediaKinds.PicturesAndVideosFilter };
        if (dialog.ShowDialog() != true) return;

        var entry = EnsureSelectedEntryExists();
        var relativePath = _mediaStorage.ImportJournalPhoto(dialog.FileName);
        _journalPhotoRepository.Add(new JournalPhoto { EntryId = entry.Id, ImagePath = relativePath });
        RefreshEntryPhotos();
    }

    // In a profile slot only: entries of the default root brought here (SlotIntakeWindow).
    private void IntakeEntriesButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (SlotIntakeWindow.Show(this, SlotIntakeWindow.Kind.Entries) == 0) return;
        RefreshCalendarChips();
        NavigateToDate(_currentPageDate);
    }

    private void DeleteEntryButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_selectedEntry is null) return;
        // To the bin with its photos and observations (they stay attached to it, and come back with it).
        if (!ConfirmDelete.ToBin($"Supprimer l'entrée du {_currentPageDate:d MMMM yyyy}, avec ses photos et ses observations ?",
                "JournalEntry", _selectedEntry.Id)) return;

        RefreshCalendarChips();
        NavigateToDate(_currentPageDate);
    }

    // --- Journal de recettes ---
    // A sidebar (search + category chips + title list) and a single recipe "page", like a real
    // recipe book you flip through rather than a flat card grid.

    private List<Recipe> GetFilteredRecipes()
    {
        var recipes = _recipeRepository.GetAll();
        var search = RecipeSearchInput.Text.Trim();

        return recipes.Where(recipe =>
            (_selectedRecipeCategoryFilter is null || string.Equals(recipe.Category.Trim(), _selectedRecipeCategoryFilter, StringComparison.OrdinalIgnoreCase)) &&
            (search.Length == 0 ||
             TextFold.Contains(recipe.Title, search) ||
             TextFold.Contains(recipe.Tags, search) ||
             TextFold.Contains(recipe.Ingredients, search))).ToList();
    }

    private void RefreshRecipesList()
    {
        var allRecipes = _recipeRepository.GetAll();

        // Trimmed and grouped without regard to case (the first spelling met is shown), as on the phone.
        var categories = allRecipes
            .Select(recipe => recipe.Category.Trim())
            .Where(category => category.Length > 0)
            .DistinctBy(category => category, StringComparer.OrdinalIgnoreCase)
            .OrderBy(category => category, FrenchOrder.Comparer)
            .ToList();

        RecipeCategoryFilterPanel.Children.Clear();

        // "Toutes" chip (always first, always selected by default) - matches the mockup. In the Nouveau style it is
        // lit only while no category is chosen, like the others.
        var allChip = new Button { Content = "Toutes" };
        allChip.SetResourceReference(StyleProperty,
            !IsNewStyle || _selectedRecipeCategoryFilter is null ? "RecipeFilterChipSelectedStyle" : "RecipeFilterChipStyle");
        allChip.Click += (_, _) =>
        {
            _selectedRecipeCategoryFilter = null;
            RefreshRecipesList();
        };
        RecipeCategoryFilterPanel.Children.Add(allChip);

        foreach (var category in categories)
        {
            var chip = new Button { Content = category };
            chip.SetResourceReference(StyleProperty,
                string.Equals(category, _selectedRecipeCategoryFilter, StringComparison.OrdinalIgnoreCase) ? "RecipeFilterChipSelectedStyle" : "RecipeFilterChipStyle");
            chip.Click += (_, _) =>
            {
                _selectedRecipeCategoryFilter = string.Equals(_selectedRecipeCategoryFilter, category, StringComparison.OrdinalIgnoreCase) ? null : category;
                RefreshRecipesList();
            };
            RecipeCategoryFilterPanel.Children.Add(chip);
        }

        var filtered = GetFilteredRecipes();
        RecipeTitleList.ItemsSource = filtered;

        if (_selectedRecipe is not null && filtered.Any(recipe => recipe.Id == _selectedRecipe.Id))
        {
            RecipeTitleList.SelectedItem = filtered.First(recipe => recipe.Id == _selectedRecipe.Id);
        }
        else if (filtered.Count > 0)
        {
            OpenRecipePage(filtered[0]);
        }
        else
        {
            OpenRecipePage(null);
        }
    }

    private void RecipeSearchInput_OnTextChanged(object sender, TextChangedEventArgs e) => RefreshRecipesList();

    // A sync just wrote recipes coming from another device (see SyncService). Reload the list and the
    // open page from the database. While a recipe field has the keyboard, nothing is touched: what is
    // being typed must not be replaced under the cursor, and leaving the field saves and reloads anyway.
    public void OnSyncedDataChanged()
    {
        // The page was saved just before the sync (OnBeforeSync), so the database holds everything typed:
        // reloading shows the merged result and loses nothing. The caret stays where it was.
        var focused = Keyboard.FocusedElement as TextBox;
        var caret = focused?.CaretIndex ?? 0;
        try
        {
            if (_activeTab == "Personal")
            {
                NavigateToDate(_currentPageDate);
                RefreshCalendarChips();
            }
            else if (_activeTab == "Recipes")
            {
                ReloadRecipesAfterSync();
            }
            else if (_activeTab == "Poetry" && PoemFieldFocused())
            {
                RefreshPoemFieldsAfterSync();
            }
            else if (focused is null && Keyboard.FocusedElement is not System.Windows.Controls.Primitives.TextBoxBase)
            {
                // Poetry, artistic archive: no "save what is typed" hook there, so they reload only when
                // no text field has the keyboard.
                if (_activeTab == "Poetry") RefreshPoetry();
                else if (_activeTab == "Artistic") RefreshProjectsList();
                else if (_activeTab == "References") ReferencesPane.Refresh();
            }
        }
        finally
        {
            if (focused is not null) focused.CaretIndex = Math.Min(caret, focused.Text.Length);
        }
    }

    // A sync is about to run: what is typed on the open page and not saved yet (the focused field has had no
    // LostFocus) goes to the database first. The engine then sees it as this computer's change and merges it
    // with what the other devices wrote, instead of the page later saving an outdated copy over theirs.
    public void OnBeforeSync()
    {
        _poemSyncSnapshot.Clear();
        if (_activeTab == "Personal") FlushEntryEdits();
        else if (_activeTab == "Recipes" && _selectedRecipe is not null) SaveRecipeFields();
        else if (_activeTab == "Poetry" && _selectedPoem is not null && PoemFieldFocused())
        {
            // Saved only while a poem field has the keyboard: otherwise the page already holds what is saved.
            FlushPoemEdits();
            _poemSyncSnapshot.Take(PoemTitleInput, PoemTagsInput);
            _poemSavedText = _selectedPoem.Text;
        }
    }

    private readonly SyncedFormSnapshot _poemSyncSnapshot = new();
    private string? _poemSavedText;

    private bool PoemFieldFocused() =>
        PoemTitleInput.IsKeyboardFocusWithin || PoemTagsInput.IsKeyboardFocusWithin || PoemTextInput.IsKeyboardFocusWithin;

    // A sync while a poem field has the keyboard (see ISyncedForm): the poem's title and tags take the merged values
    // (the field being typed in only when the sync changed it); its words are reloaded only when the cursor is not
    // in them and the sync changed them. Leaving a field then saves on top of the fresh poem, not the old one.
    private void RefreshPoemFieldsAfterSync()
    {
        if (_selectedPoem is null || _poemRepository.GetById(_selectedPoem.Id) is not { } fresh) return;
        _poemSyncSnapshot.Put(PoemTitleInput, fresh.Title);
        _poemSyncSnapshot.Put(PoemTagsInput, fresh.Tags);
        var reloadText = !PoemTextInput.IsKeyboardFocusWithin && _poemSavedText is not null && fresh.Text != _poemSavedText;
        if (!reloadText)
        {
            // The words on screen stay the ones being worked on.
            fresh.Text = _selectedPoem.Text;
            fresh.RichContent = _selectedPoem.RichContent;
        }
        _selectedPoem = fresh;
        if (reloadText)
        {
            LoadPoemContent(fresh);
            ApplyPoemFormatting(fresh);
        }
        _poemSyncSnapshot.Clear();
        _poemSavedText = null;
    }

    private void ReloadRecipesAfterSync()
    {
        var openId = _selectedRecipe?.Id;
        _selectedRecipe = null; // so the refresh below reopens the page with the fresh content
        RefreshRecipesList();
        if (openId is not null && RecipeTitleList.Items.OfType<Recipe>().FirstOrDefault(r => r.Id == openId) is { } same)
        {
            RecipeTitleList.SelectedItem = same;
            OpenRecipePage(same);
        }
    }

    private void RecipeTitleList_OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (RecipeTitleList.SelectedItem is Recipe recipe) OpenRecipePage(recipe);
    }

    // Creates a recipe straight into the on-page editor (no separate popup window), the way the
    // recipe book should feel: click -> a blank "Nouvelle recette" page opens in the detail card and
    // the title is focused so you can start typing. Added to the db immediately so it can be flipped
    // away to and returned to; edits persist in place via RecipeField_OnLostFocus.
    private void NewRecipeButton_OnClick(object sender, RoutedEventArgs e)
    {
        // Drop any active search/category filter first so the freshly added recipe is guaranteed
        // to be present in the list the selection branch below looks in.
        RecipeSearchInput.Text = string.Empty;
        _selectedRecipeCategoryFilter = null;

        var recipe = new Recipe { Title = "Nouvelle recette", CreatedAt = DateTime.Now };
        recipe.Id = _recipeRepository.Add(recipe);

        // Set the selection BEFORE refreshing: RefreshRecipesList re-fetches fresh instances from
        // the db (so reference equality won't hold) and matches by Id to (re)open this recipe as the
        // current page via OpenRecipePage.
        _selectedRecipe = recipe;
        RefreshRecipesList();
        _recipeEditing = true; // Nouveau: a new recipe opens on its form, not on an empty cookbook page
        UpdateRecipeMode();

        // Land the caret in the title, pre-selected, so typing replaces the "Nouvelle recette" seed.
        RecipeTitleInput.Focus();
        RecipeTitleInput.SelectAll();
    }

    private void OpenRecipePage(Recipe? recipe)
    {
        // Another recipe opens on its page; the same one (the list reloads it after every field edit) keeps its form.
        if (recipe?.Id != _selectedRecipe?.Id) _recipeEditing = false;
        _selectedRecipe = recipe;
        SaveActiveItem();

        RecipePageTitleText.Text = recipe?.Title ?? "Aucune recette";
        RefreshObservationButtons();
        RecipeTitleInput.Text = recipe?.Title ?? string.Empty;
        RecipeIngredientsInput.Text = recipe?.Ingredients ?? string.Empty;
        RecipeInstructionsInput.Text = recipe?.Instructions ?? string.Empty;
        RecipeNotesInput.Text = recipe?.Notes ?? string.Empty;
        RecipeTagsInput.Text = recipe?.Tags ?? string.Empty;
        RecipeCategoryInput.Text = recipe?.Category ?? string.Empty;
        RecipeServingsInput.Text = recipe is { Servings: > 0 } ? recipe.Servings.ToString() : string.Empty;
        RefreshRecipeCoverImage();

        var isEnabled = recipe is not null;
        foreach (var input in new Control[]
                 {
                     RecipeTitleInput, RecipeCategoryInput, RecipeIngredientsInput,
                     RecipeInstructionsInput, RecipeNotesInput, RecipeTagsInput, RecipeServingsInput, DeleteRecipeButton
                 })
        {
            input.IsEnabled = isEnabled;
        }

        RenderRecipeReadPage(recipe);
        UpdateRecipeMode();
    }

    // --- Recettes, Nouveau style: the cookbook page in front of the form ---

    // True while the form is open behind « Modifier » (Nouveau only; Classique always shows the form).
    private bool _recipeEditing;

    private void UpdateRecipeMode()
    {
        var reading = IsNewStyle && !_recipeEditing;
        RecipeReadPage.Visibility = reading ? Visibility.Visible : Visibility.Collapsed;
        RecipePageCard.Visibility = reading ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>Headless capture (App --screenshot Journaux:Recipes:Edit): the form, as « Modifier » opens it.</summary>
    public void ShowRecipeFormForScreenshot()
    {
        _recipeEditing = true;
        UpdateRecipeMode();
    }

    /// <summary>Capture `Journaux:Recipes:Scaled`: a recipe that says its portions, the stepper two people up.</summary>
    public void ShowScaledRecipeForScreenshot()
    {
        void Apply()
        {
            var all = _recipeRepository.GetAll();
            _selectedRecipe = all.FirstOrDefault(r => r.Servings == 0 && RecipeReadModel.ServingsOf(r) is not null)
                              ?? all.FirstOrDefault(r => RecipeReadModel.ServingsOf(r) is not null);
            RefreshRecipesList();
            StepRecipePeople(+2);
        }
        if (IsLoaded) Apply();
        else Loaded += (_, _) => Dispatcher.BeginInvoke(Apply, System.Windows.Threading.DispatcherPriority.Background);
    }

    private void RecipeEditButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_selectedRecipe is null) return;
        _recipeEditing = true;
        UpdateRecipeMode();
        RecipeTitleInput.Focus();
    }

    private void RecipeDoneButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_selectedRecipe is not null) SaveRecipeFields();
        _recipeEditing = false;
        RefreshRecipesList(); // reopens the page from the database, read page included
        UpdateRecipeMode();
    }

    // The portions the read page shows the ingredients for (the − N pers. + stepper), and the recipe they were
    // set for. Display only: never saved, the recipe keeps its text and its « Portions ».
    private int _recipePeople;
    private (int? Id, int? Servings) _recipePeopleFor;

    private void RenderRecipeIngredients(Recipe? recipe)
    {
        var servings = RecipeReadModel.ServingsOf(recipe);
        var factor = servings is { } b && _recipePeople > 0 ? (double)_recipePeople / b : 1.0;
        var ingredients = RecipeReadModel.Ingredients(recipe?.Ingredients, factor);
        RecipeIngredientList.ItemsSource = ingredients;
        RecipeIngredientsEmpty.Visibility = recipe is not null && ingredients.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        RecipeServingsText.Text = servings is not null ? $"{_recipePeople} pers." : string.Empty;
        RecipePeopleMinus.IsEnabled = _recipePeople > 1;
        RecipePeoplePlus.IsEnabled = _recipePeople < 99;
        RecipePeopleMinus.Opacity = RecipePeopleMinus.IsEnabled ? 1 : 0.4;
        RecipePeoplePlus.Opacity = RecipePeoplePlus.IsEnabled ? 1 : 0.4;
    }

    private void RecipePeopleMinus_OnClick(object sender, RoutedEventArgs e) => StepRecipePeople(-1);
    private void RecipePeoplePlus_OnClick(object sender, RoutedEventArgs e) => StepRecipePeople(+1);

    private void StepRecipePeople(int delta)
    {
        _recipePeople = Math.Clamp(_recipePeople + delta, 1, 99);
        RenderRecipeIngredients(_selectedRecipe);
    }

    private void RenderRecipeReadPage(Recipe? recipe)
    {
        RecipeHeroTitle.Text = recipe is null ? "Aucune recette" : recipe.Title.Length > 0 ? recipe.Title : "Sans titre";
        var kicker = new List<string>();
        if (recipe is not null) kicker.Add(recipe.Category.Length > 0 ? recipe.Category : "Sans catégorie");
        // The portions as the phone says them, « pers. », from the field or a « Pour 6 … » line.
        var servings = RecipeReadModel.ServingsOf(recipe);
        if (servings is { } baseServings) kicker.Add($"{baseServings} pers.");
        RecipeHeroKicker.Text = string.Join("  ·  ", kicker).ToUpper(CultureInfo.CurrentCulture);

        // Another recipe (or its portions changed): the stepper starts again on what the recipe gives.
        if (_recipePeopleFor != (recipe?.Id, servings))
        {
            _recipePeopleFor = (recipe?.Id, servings);
            _recipePeople = servings ?? 0;
        }
        RecipeServingsPill.Visibility = servings is not null ? Visibility.Visible : Visibility.Collapsed;
        RenderRecipeIngredients(recipe);

        var steps = RecipeReadModel.Steps(recipe?.Instructions);
        RecipeStepList.ItemsSource = steps;
        RecipeStepsEmpty.Visibility = recipe is not null && steps.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        var notes = recipe?.Notes.Trim() ?? string.Empty;
        RecipeReadNotesPanel.Visibility = notes.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        RecipeReadNotesText.Text = notes;

        RecipeReadTagsPanel.Children.Clear();
        foreach (var tag in (recipe?.Tags ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var label = new TextBlock { Text = tag };
            label.SetResourceReference(TextBlock.FontFamilyProperty, "Rd.Font.Sans");
            label.SetResourceReference(TextBlock.FontSizeProperty, "Rd.Chip.FontSize");
            label.SetResourceReference(TextBlock.ForegroundProperty, "Rd.TintInk");
            var pill = new Border { Child = label, Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(0, 0, 6, 6) };
            pill.SetResourceReference(Border.BackgroundProperty, "Rd.Tint");
            pill.SetResourceReference(Border.CornerRadiusProperty, "Rd.Radius.Pill");
            RecipeReadTagsPanel.Children.Add(pill);
        }

        RecipeEditButton.IsEnabled = recipe is not null;
    }

    private void RecipeCategoryInput_OnClick(object sender, RoutedEventArgs e)
    {
        if (_selectedRecipe is null) return;

        var current = _selectedRecipe.Category.Trim();
        var input = new Window
        {
            Title = "Catégorie",
            Width = 340,
            Height = 160,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize,
            Background = (Brush)FindResource("Surface1Brush")
        };

        var textBox = new TextBox
        {
            Text = current,
            Style = (Style)FindResource("DarkTextBoxStyle"),
            Margin = new Thickness(8)
        };
        var okButton = new Button
        {
            Content = "Enregistrer",
            Style = (Style)FindResource("PrimaryButtonStyle"),
            Width = 90,
            Margin = new Thickness(8, 8, 8, 0)
        };
        okButton.Click += (_, _) =>
        {
            _selectedRecipe.Category = textBox.Text.Trim();
            RecipeCategoryInput.Text = _selectedRecipe.Category;
            RecipeField_OnLostFocus(null, null);
            input.Close();
        };
        var cancelButton = new Button
        {
            Content = "Annuler",
            Style = (Style)FindResource("SecondaryButtonStyle"),
            Width = 90,
            Margin = new Thickness(8, 8, 8, 0)
        };
        cancelButton.Click += (_, _) => input.Close();

        var stack = new StackPanel { Margin = new Thickness(8) };
        stack.Children.Add(new Emoji.Wpf.TextBlock { Text = "Catégorie", Foreground = (Brush)FindResource("TextBrush"), Margin = new Thickness(0, 0, 0, 4) });
        stack.Children.Add(textBox);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        buttons.Children.Add(okButton);
        buttons.Children.Add(cancelButton);
        stack.Children.Add(buttons);

        input.Content = stack;
        input.ShowDialog();
    }

    private void PreviousRecipeButton_OnClick(object sender, RoutedEventArgs e)
    {
        var filtered = GetFilteredRecipes();
        var index = _selectedRecipe is null ? -1 : filtered.FindIndex(r => r.Id == _selectedRecipe.Id);
        if (index > 0) RecipeTitleList.SelectedItem = filtered[index - 1];
    }

    private void NextRecipeButton_OnClick(object sender, RoutedEventArgs e)
    {
        var filtered = GetFilteredRecipes();
        var index = _selectedRecipe is null ? -1 : filtered.FindIndex(r => r.Id == _selectedRecipe.Id);
        if (index >= 0 && index < filtered.Count - 1) RecipeTitleList.SelectedItem = filtered[index + 1];
    }

    private void RecipeField_OnLostFocus(object sender, RoutedEventArgs e)
    {
        if (_selectedRecipe is null) return;

        // A title another recipe already carries: asked once, when the title is left. « Non » puts the old title back.
        var title = RecipeTitleInput.Text.Trim();
        if (ReferenceEquals(sender, RecipeTitleInput) && !ConfirmDuplicate.SameName(title, _selectedRecipe.Title)
            && !ConfirmDuplicate.Allows(_recipeRepository.GetAll().Where(r => r.Id != _selectedRecipe.Id).Select(r => r.Title), title,
                $"Une recette « {title} » existe déjà. La garder sous ce titre quand même ?"))
        {
            RecipeTitleInput.Text = _selectedRecipe.Title;
        }

        SaveRecipeFields();
        RefreshRecipesList();
    }

    // Writes the recipe page's fields to the open recipe. Also called when the section goes away, where
    // the list must not be rebuilt.
    private void SaveRecipeFields()
    {
        if (_selectedRecipe is null) return;

        _selectedRecipe.Title = RecipeTitleInput.Text.Trim();
        _selectedRecipe.Category = RecipeCategoryInput.Text.Trim();
        _selectedRecipe.Ingredients = RecipeIngredientsInput.Text;
        _selectedRecipe.Instructions = RecipeInstructionsInput.Text;
        _selectedRecipe.Notes = RecipeNotesInput.Text;
        _selectedRecipe.Tags = RecipeTagsInput.Text.Trim();
        RecipePageTitleText.Text = _selectedRecipe.Title;

        _recipeRepository.Update(_selectedRecipe.Id, _selectedRecipe.Title, _selectedRecipe.Category,
            _selectedRecipe.Ingredients, _selectedRecipe.Instructions, _selectedRecipe.Notes, _selectedRecipe.Tags);

        // Anything that is not a positive whole number means "not said" and empties the box.
        var servings = int.TryParse(RecipeServingsInput.Text.Trim(), out var parsed) && parsed > 0 ? parsed : 0;
        if (servings != _selectedRecipe.Servings)
        {
            _selectedRecipe.Servings = servings;
            _recipeRepository.UpdateServings(_selectedRecipe.Id, servings);
        }
        RecipeServingsInput.Text = servings > 0 ? servings.ToString() : string.Empty;
    }

    // The cover large, to zoom into.
    private void RecipeCoverImage_OnMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_selectedRecipe?.CoverImagePath is not { } path) return;
        PhotoViewerWindow.OpenSingle(this, MediaStorage.ResolveFullPath(path));
    }

    private void PoemImage_OnMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_selectedPoem?.ImagePath is not { } path) return;
        PhotoViewerWindow.OpenSingle(this, MediaStorage.ResolveFullPath(path));
    }

    private void RefreshRecipeCoverImage()
    {
        if (_selectedRecipe?.CoverImagePath is { } path)
        {
            RecipeCoverImage.Source = LoadImage(MediaStorage.ResolveFullPath(path));
            RecipeCoverImage.Visibility = Visibility.Visible;
            RemoveRecipeCoverButton.Visibility = Visibility.Visible;
            RecipeHeroImage.Source = RecipeCoverImage.Source; // Nouveau: the same photo, large
            RecipeHeroImage.Visibility = Visibility.Visible;
        }
        else
        {
            RecipeHeroImage.Source = null;
            RecipeHeroImage.Visibility = Visibility.Collapsed;
            RecipeCoverImage.Visibility = Visibility.Collapsed;
            RemoveRecipeCoverButton.Visibility = Visibility.Collapsed;
        }
    }

    private void SetRecipeCoverButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_selectedRecipe is null) return;

        var dialog = new OpenFileDialog { Filter = "Image files|*.png;*.jpg;*.jpeg;*.bmp;*.gif" };
        if (dialog.ShowDialog() != true) return;

        var relativePath = _mediaStorage.ImportRecipePhoto(dialog.FileName);
        _recipeRepository.UpdateCoverImage(_selectedRecipe.Id, relativePath);
        _selectedRecipe.CoverImagePath = relativePath;
        RefreshRecipeCoverImage();
    }

    private void RemoveRecipeCoverButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_selectedRecipe?.CoverImagePath is not { } path) return;

        _recipeRepository.UpdateCoverImage(_selectedRecipe.Id, null);
        _selectedRecipe.CoverImagePath = null;
        MediaStorage.DeleteFile(path);
        RefreshRecipeCoverImage();
    }

    private void DeleteRecipeButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_selectedRecipe is null) return;
        if (!ConfirmDelete.ToBin($"Supprimer la recette « {_selectedRecipe.Title} » ?", "Recipe", _selectedRecipe.Id)) return;

        _selectedRecipe = null;
        RefreshRecipesList();
    }

    // --- Recueil de poésie ---
    // A notebook, not a canvas: a sidebar (search + recueil filter + poem titles) and a single
    // poem "page" at a time, styled like verse rather than a plain form field.

    // A selectable row in the recueil filter list: either "All", "No recueil", or a real Recueil.
    private enum RecueilFilterKind { All, NoRecueil, Recueil }

    private sealed record RecueilFilterItem(string Title, Recueil? Recueil, RecueilFilterKind Kind);

    // The currently selected filter row (null while nothing meaningful is selected).
    private RecueilFilterItem? _selectedRecueilFilterItem;

    // The recueil whose cover asked for the inline rename bar; null while the bar is hidden.
    private int? _shelfManagedRecueilId;

    // Which of the three poetry panes is showing: the bookshelf (covers), an open book
    // (a recueil's poems), or the poem editor. The recueil currently open as a "book".
    private enum PoetryPane { Bookshelf, Book, Editor }
    private Recueil? _openRecueil;

    // A palette of gradient pairs for book spines, assigned deterministically by recueil id so a
    // given recueil always keeps the same colour. Each pair is (top, bottom) so the spine reads
    // darker at the head and lighter toward the foot, like the reference covers.
    private static readonly (string Top, string Bottom)[] CoverGradients =
    {
        ("#2E3E6B", "#5B8CFF"), // blue        - Amour
        ("#1E3A5F", "#2BD4EE"), // teal        - First poems
        ("#3E2B5C", "#8B5CF6"), // purple      - Nature
        ("#261C3F", "#5B3C8C"), // deep violet - Po sur
        ("#3A2B52", "#7B5AA6"), // mauve
        ("#5E2233", "#FF5B8C"), // rose
        ("#2B3A5E", "#5BA0FF"), // sky
        ("#1E4A3F", "#10B981"), // green
        ("#5E3A1E", "#F59E0B"), // amber
        ("#4A1E5E", "#F97316"), // orange
    };

    // A translucent brush for the "+ Nouveau recueil" card body; the dashed frame is drawn by
    // the DashedBorder control layered on top.
    private static readonly Brush DashedCardBackground = new SolidColorBrush(Color.FromRgb(0x1C, 0x1C, 0x34));

    // A tiled diagonal-line pattern used for the "Sans recueil" cover, so it reads as the
    // catch-all hatch rather than a real spine colour.
    private static readonly DrawingBrush HatchedPatternBrush = CreateHatchedPattern();

    private static DrawingBrush CreateHatchedPattern()
    {
        // Single-direction thin diagonals ("/"), tiling edge-to-edge like the mockup's catch-all
        // hatch, rather than a crosshatch grid. An absolute 12x12 Viewbox keeps each tile true-sized
        // so a lone line can't stretch into a giant wedge across the whole cover.
        var geometry = new GeometryGroup();
        geometry.Children.Add(new LineGeometry(new Point(0, 12), new Point(12, 0)));
        var drawing = new GeometryDrawing(
            null,
            new Pen(new SolidColorBrush(Color.FromRgb(0x6A, 0x6A, 0x99)), 1),
            geometry);
        // Tile a small 12x12 cell as an absolute pattern. Without an explicit Viewbox + absolute
        // mapping (defaulting to a single stretched tile) the lone diagonal blows up into one giant
        // wedge over the whole cover, which is exactly the bug this guards against.
        return new DrawingBrush(drawing)
        {
            TileMode = TileMode.Tile,
            Stretch = System.Windows.Media.Stretch.None,
            Viewbox = new Rect(0, 0, 12, 12),
            Viewport = new Rect(0, 0, 12, 12),
            ViewboxUnits = BrushMappingMode.Absolute,
            ViewportUnits = BrushMappingMode.Absolute,
        };
    }

    // View-model for a cover on the bookshelf. IsNewCard marks the "+ Nouveau recueil" card (routes the
    // click to the inline create panel); it is otherwise drawn exactly like a hatched cover, as poe3 does.
    // IsUnclassified italicises the title on the "Sans classement" catch-all cover, like the mockup's "Sans recueil".
    // NouveauLook: the « Encre de nuit » notebook (Poesie.xaml) — darker hinge, elastic band and gold rule, every title in
    // italic, and the action card as a dashed empty place without a hinge.
    private sealed record RecueilCoverItem(Recueil? Recueil, string Title, string PoemCountText, Brush CoverBrush, bool IsNewCard, bool IsUnclassified,
        bool NouveauLook = false)
    {
        // Every card carries the flush spine strip, including the hatch cards — poe3 draws them all alike.
        public System.Windows.Visibility SpineVisibility => NouveauLook && IsNewCard ? Visibility.Collapsed : Visibility.Visible;
        public Brush SpineBrush => NouveauLook ? SpineFor(CoverBrush) : ClassicSpineBrush;
        public System.Windows.FontStyle TitleFontStyle => IsUnclassified || NouveauLook ? FontStyles.Italic : FontStyles.Normal;
        public System.Windows.Visibility NotebookVisibility => NouveauLook && !IsNewCard ? Visibility.Visible : Visibility.Collapsed;
        public System.Windows.Visibility NewCardDashVisibility => NouveauLook && IsNewCard ? Visibility.Visible : Visibility.Collapsed;

        // Both per-cover chips (rename, delete) share one container and the same guard: the catch-all
        // must always be there to receive unassigned poems, and the "+ Nouveau recueil" card is an action, not a row.
        public System.Windows.Visibility ManageButtonVisibility =>
            IsNewCard || IsUnclassified ? Visibility.Collapsed : Visibility.Visible;
    }

    // View-model for a poem row inside the open-book sidebar. RecueilName is the anthology the
    // poem belongs to, shown as a muted subtitle ("Recueil : Amour") under the bold serif title,
    // exactly as poe8-book.png renders each row of the left list panel.
    // A mutable class, not a record: typing the title on the page renames the row beside it as one types,
    // and an immutable record has no way to signal that. Only Title moves, the rest of the row is fixed.
    private sealed class PoemCardItem : INotifyPropertyChanged
    {
        private string _title;
        private bool _isSelected;

        public PoemCardItem(Poem poem, string title, string recueilName, string preview)
        {
            Poem = poem;
            _title = title;
            RecueilName = recueilName;
            Preview = preview;
        }

        /// <summary>Nouveau: « 28 nov. · Loire », written by hand under the title.</summary>
        public string HandMeta => PoemHandMeta(Poem, RecueilName);

        /// <summary>The poem open on the page (Nouveau: the row's gold rule).</summary>
        public bool IsSelected
        {
            get => _isSelected;
            set
            {
                if (_isSelected == value) return;
                _isSelected = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
            }
        }

        public Poem Poem { get; }
        public string RecueilName { get; }
        public string Preview { get; }

        public string Title
        {
            get => _title;
            set
            {
                if (_title == value) return;
                _title = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Title)));
            }
        }

        // Bound by PoemRowTemplate — avoids StringFormat brace-escaping pitfalls in markup bindings.
        public string RecueilLabel => $"Recueil : {RecueilName}";

        public event PropertyChangedEventHandler? PropertyChanged;
    }

    private List<Poem> GetFilteredPoems()
    {
        var search = PoemSearchInput.Text.Trim();
        IEnumerable<Poem> poems = _poemRepository.GetAll();

        // "Recueil" narrows to that anthology; "No recueil" shows only standalone poems;
        // "All" leaves every poem (assigned and unassigned) in the list.
        switch (_selectedRecueilFilterItem?.Kind)
        {
            case RecueilFilterKind.Recueil:
                poems = poems.Where(p => p.RecueilId == _selectedRecueilFilterItem!.Recueil?.Id);
                break;
            case RecueilFilterKind.NoRecueil:
                poems = poems.Where(p => p.RecueilId is null);
                break;
        }

        poems = poems.Where(poem =>
            search.Length == 0 ||
            TextFold.Contains(poem.Title, search) ||
            TextFold.Contains(poem.Tags, search) ||
            TextFold.Contains(poem.Text, search));
        return poems.ToList();
    }

    // The recueil id a selected poem should belong to, or null when the filter is "All"/"No recueil".
    private int? GetSelectedRecueilId() => _selectedRecueilFilterItem?.Recueil?.Id;

    private void RefreshPoetry()
    {
        EnsureUnclassifiedRecueil();
        RefreshRecueilFilterList();
        RefreshBookshelf();

        // If a poem was selected (e.g. restored or deep-linked), open straight to its editor.
        // The book must be opened first: the card list is fed by OpenRecueilBook/ShowStandalonePoems,
        // and the restore path used to jump to the page alone — leaving the spread's left column
        // bound to nothing, so a reopened session showed an empty book beside the poem.
        if (_selectedPoem is not null)
        {
            // Re-read after EnsureUnclassifiedRecueil may have just adopted this poem out of NULL, so the
            // fresh RecueilId — not the stale NULL the deep-link arrived with — decides which book opens.
            if (_poemRepository.GetById(_selectedPoem.Id) is { } fresh) _selectedPoem = fresh;

            _openRecueil = _selectedPoem.RecueilId is { } rid
                ? _recueilRepository.GetAll().FirstOrDefault(r => r.Id == rid)
                : null;
            if (_openRecueil is not null) OpenRecueilBook(_openRecueil);
            else ShowStandalonePoems();
            OpenPoemPage(_selectedPoem);
        }
        // A book (or the standalone list) left open without a page: back on this tab, show it again
        // rather than the shelf. Leaving a book for the shelf clears these fields first.
        else if (_openRecueil is not null
                 && _recueilRepository.GetAll().FirstOrDefault(r => r.Id == _openRecueil.Id) is { } openBook)
        {
            OpenRecueilBook(openBook);
        }
        else if (_poetryStandaloneActive)
        {
            OpenRecueilBook(GetUnclassifiedRecueil()); // the old « Sans recueil » list: its poems live in the catch-all
        }
        else
        {
            ShowPoetryPane(PoetryPane.Bookshelf);
        }
    }

    // The always-present "Sans classement" recueil that catches unclassified poems.
    private const string UnclassifiedTitle = "Sans classement";

    // The catch-all used to be named "Pas classé". A stored row still carrying that legacy title is
    // renamed in place, so the single catch-all is migrated instead of duplicated by the create below.
    // Idempotent: once renamed, the lookup above already finds it and the update never runs again.
    private const string LegacyUnclassifiedTitle = "Pas classé";

    // The catch-all is the OLDEST recueil carrying the reserved title. A second one (made before the title
    // was reserved, or brought by a sync from another device) is then an ordinary recueil: the user can
    // rename or delete it, and it never steals the catch-all's role because GetAll's order changed.
    private static Recueil? UnclassifiedIn(IEnumerable<Recueil> recueils) =>
        recueils.Where(r => r.Title == UnclassifiedTitle).MinBy(r => r.Id);

    private bool IsUnclassified(Recueil recueil) => UnclassifiedIn(_recueilRepository.GetAll())?.Id == recueil.Id;

    // The catch-all's title (and its old one) cannot be given to another recueil: a second "Sans classement"
    // reads as the catch-all while being an ordinary book. Compared without case or accents.
    private static bool IsReservedRecueilTitle(string title) =>
        TextFold.Fold(title.Trim()) == TextFold.Fold(UnclassifiedTitle) || TextFold.Fold(title.Trim()) == TextFold.Fold(LegacyUnclassifiedTitle);

    // Why a reserved title was refused. Callers put the input back first: the box takes the focus, and a
    // rename applied on LostFocus must not see the refused title a second time.
    private static void ShowReservedRecueilTitleMessage()
    {
        MessageBox.Show($"« {UnclassifiedTitle} » est réservé au recueil qui accueille les poèmes non classés. Choisis un autre nom.",
            "Nom réservé", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private Recueil EnsureUnclassifiedRecueil()
    {
        var all = _recueilRepository.GetAll();
        var existing = UnclassifiedIn(all);
        if (existing is null)
        {
            var legacy = all.FirstOrDefault(r => r.Title == LegacyUnclassifiedTitle);
            if (legacy is not null)
            {
                _recueilRepository.Update(legacy.Id, UnclassifiedTitle);
                existing = _recueilRepository.GetAll().First(r => r.Id == legacy.Id);
            }
            else
            {
                var id = _recueilRepository.Add(new Recueil { Title = UnclassifiedTitle, CreatedAt = DateTime.Now });
                existing = _recueilRepository.GetAll().First(r => r.Id == id);
            }
        }

        // An unfiled poem is meant to live in this catch-all, not float free of every book. Adopting any
        // legacy NULL row here is what sends a deep-linked orphan to "Sans classement" rather than a stray
        // standalone page. Idempotent — once adopted, no row still carries NULL and this is a no-op.
        _poemRepository.AssignUnassignedToRecueil(existing.Id);
        return existing;
    }

    private Recueil GetUnclassifiedRecueil() =>
        UnclassifiedIn(_recueilRepository.GetAll()) ?? EnsureUnclassifiedRecueil();

    private static Brush CoverBrushFor(int id)
    {
        var (top, bottom) = CoverGradients[Math.Abs(id) % CoverGradients.Length];
        var gradient = new LinearGradientBrush();
        gradient.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(top), 0));
        gradient.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(bottom), 1));
        return gradient;
    }

    // Switches which of the poetry panes is visible. poe8 shows the poem list AND the poem page at once,
    // so opening a poem keeps the book (and therefore its list) on screen — the page simply sits in the
    // stage's right-hand column beside it. Only the shelf replaces the whole spread.
    private void ShowPoetryPane(PoetryPane pane)
    {
        PoetryBookshelf.Visibility = pane == PoetryPane.Bookshelf ? Visibility.Visible : Visibility.Collapsed;
        PoetryBook.Visibility = pane == PoetryPane.Bookshelf ? Visibility.Collapsed : Visibility.Visible;
        PoemEditor.Visibility = pane == PoetryPane.Editor ? Visibility.Visible : Visibility.Collapsed;
        // The book with no page open: say what to do rather than leave the right-hand side blank.
        PoemPickHint.Visibility = pane == PoetryPane.Book ? Visibility.Visible : Visibility.Collapsed;
        PoemPickHint.Text = PoemCardList.Items.Count == 0
            ? "Pas encore de poème ici.\nÉcris le premier avec « + Nouveau poème »."
            : "Choisis un poème";
        ClosePoetryMenu();
        SyncPoetryList();
    }

    // The ⋯ button on the book header folds the recueil-management fly-out open or shut. This dialect ships
    // no Menu/ContextMenu control, so it is hand-built: a scrim plus a card, declared last in the poetry
    // region so it paints over the spread. The same button closes it, and so does any change of pane.
    private void SetPoetryMenuOpen(bool open)
    {
        PoetryMenuScrim.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        PoetryMenuButton.IsChecked = open;
    }

    private void ClosePoetryMenu() => SetPoetryMenuOpen(false);

    // Click fires after the toggle has flipped its own state, so the new state is read back from the button.
    private void PoetryMenuButton_OnToggle(object sender, RoutedEventArgs e)
        => SetPoetryMenuOpen(PoetryMenuButton.IsChecked == true);

    // Escape inside the notebook steps back through what is open — the fly-out, then the rename bar,
    // then the pane layer. For the pane steps the key is deliberately NOT marked handled, so the same
    // press keeps bubbling to the window's own handler, which collapses the whole section: one Escape
    // from a poem page closes the window at once, with the "last viewed item" pointer left on the pane
    // below. The ⋯ fly-out and the rename bar stay one-step-only (handled), since they sit on top of a
    // pane that is itself still one press away.
    private void PoetryRoot_OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;

        if (PoetryMenuScrim.Visibility == Visibility.Visible)
        {
            ClosePoetryMenu();
            e.Handled = true;
            return;
        }

        if (ShelfManageBar.Visibility == Visibility.Visible)
        {
            CancelShelfManage();
            e.Handled = true;
            return;
        }

        if (PoemEditor.Visibility == Visibility.Visible)
        {
            var toBook = _openRecueil is not null;
            // Leave no draft behind: the page's fields are read while the tree is still intact.
            FlushPoemEdits();
            // Pointer first, while the page is still the live one: the payload then carries
            // "Poetry:Poem:<id>", so reopening Journaux lands straight back on this poem's page
            // (RestoreActiveItem's Poem case reopens the book AND the page), not on the bare book.
            SaveActiveItem();
            _configService.Save(_config);
            ShowPoetryPane(toBook ? PoetryPane.Book : PoetryPane.Bookshelf);
            _selectedPoem = null;
            if (!toBook) _poetryStandaloneActive = false;
            // e.Handled left false on purpose: the window's Escape handler runs on this same press
            // and closes the section (one press = page → book/shelf → window shut).
            return;
        }

        if (_openRecueil is not null)
        {
            ShowPoetryPane(PoetryPane.Bookshelf);
            _openRecueil = null;
            _selectedPoem = null;
            _poetryStandaloneActive = false;
            SaveActiveItem();
            _configService.Save(_config);
        }
    }

    // Tab in the verse box indents a line rather than throwing the caret away. This TextBox has no
    // AcceptsTab member (same absent property as PlaceholderText — MC3072), so the key is taken on the
    // tunnel, before the focus manager can move the caret out of the poem.
    private void PoemTextInput_OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Tab) return;

        e.Handled = true;
        var insertAt = PoemTextInput.CaretPosition?.GetInsertionPosition(LogicalDirection.Forward);
        if (insertAt is null) return;
        var inserted = new TextRange(insertAt, insertAt) { Text = "\t" };
        PoemTextInput.CaretPosition = inserted.End;
    }

    // The verse TextBox only hit-tests over the text it already holds — its height follows the glyphs, so
    // the empty lower half of the page was inert and the caret could only be placed by striking an existing
    // letter. A click on the card that does not rise from a real control (Button/ComboBox/another field all
    // derive from Control and keep their own click) now focuses the verse and parks the caret at its end,
    // making the whole card the typing zone.
    private void PoemEditorCard_OnClick(object sender, MouseButtonEventArgs e)
    {
        if (_selectedPoem is null) return;

        // Walk up from the hit element only as far as the card itself: the view's root is a UserControl,
        // which is a Control, so an unbounded walk would bail at the top and never route the click.
        var cardRoot = sender as DependencyObject;
        for (var s = e.OriginalSource as DependencyObject; s is not null && !ReferenceEquals(s, cardRoot); s = VisualTreeHelper.GetParent(s))
        {
            if (s is Control) return;
        }

        PoemTextInput.Focus();
        PoemTextInput.CaretPosition = PoemTextInput.Document.ContentEnd;
    }

    // Builds the horizontal shelf of recueil covers.
    private void RefreshBookshelf()
    {
        var allPoems = _poemRepository.GetAll();
        var recueils = _recueilRepository.GetAll();
        var unclassifiedId = UnclassifiedIn(recueils)?.Id;

        // GetAl sorts by title, which would leave the catch-all standing among the real recueils. It is
        // pulled out of that order and pinned at the head of the row: the overflow shelf reads first, then
        // the user's own books, then the create card.
        RecueilCoverItem? unclassifiedCover = null;
        var nouveau = _styler.Applied is not null;
        var covers = new List<RecueilCoverItem>();
        foreach (var r in recueils)
        {
            var count = allPoems.Count(p => p.RecueilId == r.Id);
            var isUnclassified = r.Id == unclassifiedId;
            var countLabel = count == 0 ? "Vide" : count == 1 ? "1 poème" : $"{count} poèmes";
            var cover = new RecueilCoverItem(
                r, r.Title, countLabel,
                isUnclassified ? ShelfHatchBrush : ShelfCoverBrushFor(r.Id),
                IsNewCard: false, isUnclassified, nouveau);

            if (isUnclassified) unclassifiedCover = cover;
            else covers.Add(cover);
        }

        if (unclassifiedCover is not null) covers.Insert(0, unclassifiedCover);

        // The "+ Nouveau recueil" card sits last: poe3 draws it with the same hatch as the catch-all
        // cover and no dashed frame — the centred label alone marks it.
        covers.Add(nouveau
            ? new RecueilCoverItem(null, "+ nouveau carnet", "", Brushes.Transparent, IsNewCard: true, IsUnclassified: false, NouveauLook: true)
            : new RecueilCoverItem(null, "+ Nouveau recueil", "", ShelfHatchBrush, IsNewCard: true, IsUnclassified: false));

        // No shelf-wide count label: poe3 lets each cover carry its own state ("Vide", "3 poèmes") and
        // the header stays spare, so there is no count element to write to.
        RecueilCoverList.ItemsSource = covers;
    }

    // Opens a recueil as a "book": shows its summary and all its poems as cards.
    private void OpenRecueilBook(Recueil recueil)
    {
        _openRecueil = recueil;
        BookTitle.Text = recueil.Title;
        BookRenameInput.Text = recueil.Title;
        BookSummaryInput.Text = recueil.Summary;

        var poems = _poemRepository.GetAll().Where(p => p.RecueilId == recueil.Id).ToList();
        var isCatchAll = IsUnclassified(recueil);
        BookDeleteButton.IsEnabled = !isCatchAll;
        BookRenameInput.IsEnabled = !isCatchAll;

        PoemCardList.ItemsSource = poems.Select(p => new PoemCardItem(
            p,
            p.Title,
            recueil.Title,
            p.Text.Length > 160 ? p.Text[..160].Trim() + "…" : p.Text)).ToList();

        _poetryStandaloneActive = false;
        ShowPoetryPane(PoetryPane.Book);
        // Remember the book so a round-trip to another section returns here, not to the shelf.
        SaveActiveItem();
        OpenFirstPoemOf(poems);
    }

    // True when a click was raised by a Button anywhere under the hit element, walking up the visual
    // tree (a direct type test on OriginalSource is not enough: the source is often a template part).
    private static bool OriginatesFromButton(DependencyObject? source)
    {
        while (source is not null)
        {
            if (source is ButtonBase) return true;
            source = VisualTreeHelper.GetParent(source);
        }
        return false;
    }

    // Opens a recueil card. The ✕ chip on a cover raises its own Click; should that click also bubble to
    // this handler, the book of the recueil being deleted would fling open underneath, so button-originated
    // clicks are filtered out here rather than timed — a timestamp guard would lapse while the confirmation
    // dialog blocks the thread.
    private void RecueilCover_OnClick(object sender, MouseButtonEventArgs e)
    {
        if (OriginatesFromButton(e.OriginalSource as DependencyObject)) return;

        if (sender is not FrameworkElement { DataContext: RecueilCoverItem item }) return;

        // The "+ Nouveau recueil" card is the shelf's own create affordance: it drops the caret into the
        // field beside the title, where the name is typed, instead of hiding the form behind the fly-out.
        if (item.IsNewCard)
        {
            ShelfNewRecueilInput.Focus();
            return;
        }

        if (item.Recueil is { } recueil) OpenRecueilBook(recueil);
    }

    private void PoemCard_OnClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: PoemCardItem { Poem: { } poem } }) OpenPoemPage(poem);
    }

    // Landing back on the shelf is an explicit "leave the book/page" gesture: the pointer must be rewritten
    // to the shelf and persisted, otherwise the next round-trip through RestoreActiveItem would replay the
    // book or editor that was open when the user navigated away.
    private void GoBackToShelf()
    {
        _selectedPoem = null;
        _openRecueil = null;
        _poetryStandaloneActive = false;
        SaveActiveItem();
        _configService.Save(_config);
        RefreshBookshelf();
        ShowPoetryPane(PoetryPane.Bookshelf);
    }

    private void RecueilBookshelfButton_OnClick(object sender, RoutedEventArgs e) => GoBackToShelf();

    private void BookshelfBackButton_OnClick(object sender, RoutedEventArgs e) => GoBackToShelf();

    private void PoemEditorBackButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_openRecueil is not null) OpenRecueilBook(_openRecueil);
        else GoBackToShelf();
    }

    // Horizontal shelf: let the mouse wheel scroll sideways.
    private void BookshelfScrollViewer_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is ScrollViewer viewer)
        {
            viewer.ScrollToHorizontalOffset(viewer.HorizontalOffset - e.Delta);
            e.Handled = true;
        }
    }

    private void BookRenameButton_OnClick(object sender, RoutedEventArgs e) => ApplyBookRename();
    private void BookRenameInput_OnLostFocus(object sender, RoutedEventArgs e) => ApplyBookRename();

    private void ApplyBookRename()
    {
        if (_openRecueil is null || IsUnclassified(_openRecueil)) return;

        var title = BookRenameInput.Text.Trim();
        if (title.Length == 0 || title == _openRecueil.Title)
        {
            BookRenameInput.Text = _openRecueil.Title;
            return;
        }
        if (IsReservedRecueilTitle(title))
        {
            BookRenameInput.Text = _openRecueil.Title;
            ShowReservedRecueilTitleMessage();
            return;
        }

        _recueilRepository.Update(_openRecueil.Id, title);
        _openRecueil.Title = title;
        BookTitle.Text = title;
        RefreshRecueilFilterList();
    }

    private void BookDeleteButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_openRecueil is null || IsUnclassified(_openRecueil)) return;

        var poemsInRecueil = _poemRepository.GetAll().Where(p => p.RecueilId == _openRecueil.Id).ToList();
        var message = poemsInRecueil.Count == 0
            ? $"Supprimer le recueil « {_openRecueil.Title} » ?"
            : $"Supprimer le recueil « {_openRecueil.Title} » ? Ses {poemsInRecueil.Count} poème(s) restent visibles dans « {UnclassifiedTitle} » en attendant, et le retrouvent si tu le restaures.";

        // To the bin. Its poems keep pointing at it and show in the catch-all meanwhile (PoemRepository.GetAll).
        if (!ConfirmDelete.ToBin(message, "Recueil", _openRecueil.Id)) return;
        EnsureUnclassifiedRecueil();

        _openRecueil = null;
        RefreshRecueilFilterList();
        RefreshBookshelf();
        ShowPoetryPane(PoetryPane.Bookshelf);
    }

    // Deletes the recueil behind a shelf cover, from the ✕ chip on that cover. Same contract as the
    // fly-out's delete for the open book: poems are kept and unassigned, never destroyed with the shelf.
    // The catch-all and the "+ Nouveau recueil" card never surface this chip, so only user-created
    // recueils can ever reach this handler.
    private void DeleteRecueilCover_OnClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: RecueilCoverItem { Recueil: { } recueil } }) return;
        if (IsUnclassified(recueil)) return;

        var poemsInRecueil = _poemRepository.GetAll().Where(p => p.RecueilId == recueil.Id).ToList();
        var message = poemsInRecueil.Count == 0
            ? $"Supprimer le recueil « {recueil.Title} » ?"
            : $"Supprimer le recueil « {recueil.Title} » ? Ses {poemsInRecueil.Count} poème(s) restent visibles dans « {UnclassifiedTitle} » en attendant, et le retrouvent si tu le restaures.";

        if (!ConfirmDelete.ToBin(message, "Recueil", recueil.Id)) return;
        EnsureUnclassifiedRecueil();

        // A deleted recueil can no longer be the open book, nor a selected filter row.
        if (_openRecueil?.Id == recueil.Id) _openRecueil = null;
        RefreshRecueilFilterList();
        RefreshBookshelf();
        ShowPoetryPane(PoetryPane.Bookshelf);
    }

    private void BookSummaryInput_OnLostFocus(object sender, RoutedEventArgs e)
    {
        if (_openRecueil is null) return;

        var summary = BookSummaryInput.Text.Trim();
        if (summary == _openRecueil.Summary) return;

        _recueilRepository.UpdateSummary(_openRecueil.Id, summary);
        _openRecueil.Summary = summary;
    }

    private void RefreshRecueilFilterList()
    {
        var recueils = _recueilRepository.GetAll();
        // No « Sans recueil » row any more: an unassigned poem is adopted by the « Sans classement » catch-all
        // (EnsureUnclassifiedRecueil) the moment Poésie opens, so that list was always empty. The catch-all is
        // listed with the other recueils.
        var items = new List<RecueilFilterItem>
        {
            new("Tout", null, RecueilFilterKind.All),
        };
        items.AddRange(recueils.Select(r => new RecueilFilterItem(r.Title, r, RecueilFilterKind.Recueil)));
        RecueilFilterList.ItemsSource = items;

        // Preserve the current selection if it still exists.
        if (_selectedRecueilFilterItem is not null)
        {
            var stillThere = items.FirstOrDefault(i =>
                i.Kind == _selectedRecueilFilterItem.Kind &&
                i.Recueil?.Id == _selectedRecueilFilterItem.Recueil?.Id);
            if (stillThere is not null) RecueilFilterList.SelectedItem = stillThere;
        }

        // The recueil picker on the page needs a "none" option in addition to the actual recueils.
        // Reassigning the list drops the current selection and raises SelectionChanged — suppressed
        // so the programmatic clear is not read as a user edit (see _suppressRecueilPickerEvent).
        var withNone = new List<Recueil?> { null };
        withNone.AddRange(recueils);
        _suppressRecueilPickerEvent = true;
        PoemRecueilPicker.ItemsSource = withNone;
        _suppressRecueilPickerEvent = false;
    }

    private void RecueilFilterList_OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (RecueilFilterList.SelectedItem is not RecueilFilterItem item) return;

        // Remember the selection so the search box can narrow it down afterwards.
        _selectedRecueilFilterItem = item;

        switch (item.Kind)
        {
            case RecueilFilterKind.Recueil when item.Recueil is { } recueil:
                OpenRecueilBook(recueil);
                break;
            case RecueilFilterKind.NoRecueil:
                // "Sans recueil": show only the standalone poems (RecueilId is null).
                ShowStandalonePoems();
                break;
            default:
                // "Tout" just takes the user back to the shelf.
                RefreshBookshelf();
                ShowPoetryPane(PoetryPane.Bookshelf);
                break;
        }

    }

    // Shows every poem that has no recueil assigned, in the book pane.
    private void ShowStandalonePoems()
    {
        var poems = GetFilteredPoems();
        PoemCardList.ItemsSource = poems.Select(p => new PoemCardItem(
            p, p.Title, "Sans recueil", p.Text.Length > 160 ? p.Text[..160].Trim() + "…" : p.Text)).ToList();
        BookTitle.Text = "Sans recueil";
        BookRenameInput.IsEnabled = false;
        BookDeleteButton.IsEnabled = false;
        BookSummaryInput.Text = string.Empty;
        _openRecueil = null;
        _poetryStandaloneActive = true;
        ShowPoetryPane(PoetryPane.Book);
        // The standalone view is a destination too: persist it so returning reopens it, not the shelf.
        SaveActiveItem();
        OpenFirstPoemOf(poems);
    }

    // A book opened with no page beside it read as a blank screen: its first poem opens with it (or the poem
    // already open, when it is in this book — a restored page). An empty book shows the hint instead (ShowPoetryPane).
    private void OpenFirstPoemOf(IReadOnlyList<Poem> poems)
    {
        if (PoemRecueilPicker.ItemsSource is null) return; // poetry not filled yet: the page could not be shown
        var pick = poems.FirstOrDefault(p => p.Id == _selectedPoem?.Id) ?? poems.FirstOrDefault();
        if (pick is not null) OpenPoemPage(pick);
    }

    private void PoemSearchInput_OnTextChanged(object sender, TextChangedEventArgs e)
    {
        var search = PoemSearchInput.Text.Trim();

        // Keep the search filter in sync with the current sidebar selection.
        _selectedRecueilFilterItem ??= RecueilFilterList.SelectedItem as RecueilFilterItem;

        // While searching, the shelf is replaced by the matching poems from across the
        // current filter (recueil, "Sans recueil", or everything).
        var matches = GetFilteredPoems();
        PoemCardList.ItemsSource = matches.Select(p => new PoemCardItem(
            p, p.Title, p.RecueilId is { } rid
                ? _recueilRepository.GetAll().FirstOrDefault(r => r.Id == rid)?.Title ?? "Sans recueil"
                : "Sans recueil",
            p.Text.Length > 160 ? p.Text[..160].Trim() + "…" : p.Text)).ToList();
        BookTitle.Text = search.Length == 0 ? CurrentBookTitle() : $"Recherche : « {search} »";
        BookRenameInput.IsEnabled = false;
        BookDeleteButton.IsEnabled = false;
        BookSummaryInput.Text = string.Empty;
        _openRecueil = null;
        ShowPoetryPane(PoetryPane.Book);
    }

    // Title shown at the top of the book pane for the current filter.
    private string CurrentBookTitle() => _selectedRecueilFilterItem switch
    {
        RecueilFilterItem { Kind: RecueilFilterKind.Recueil, Recueil: { } recueil } => recueil.Title,
        RecueilFilterItem { Kind: RecueilFilterKind.NoRecueil } => "Sans recueil",
        _ => "Tout"
    };

    // The shelf's inline create. Comitting refreshes the covers at once, so the new book appears the
    // moment it exists: the fly-out form left the complaint that a created recueil showed nowhere,
    // because the only shelf that could show it had to be reopened first.
    private void NewRecueilButton_OnClick(object sender, RoutedEventArgs e) => CreateRecueilFromShelf();

    private void ShelfNewRecueilInput_OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;

        e.Handled = true;
        CreateRecueilFromShelf();
    }

    private void CreateRecueilFromShelf()
    {
        var title = ShelfNewRecueilInput.Text.Trim();
        if (title.Length == 0) return;
        if (IsReservedRecueilTitle(title))
        {
            ShowReservedRecueilTitleMessage();
            ShelfNewRecueilInput.Focus();
            ShelfNewRecueilInput.SelectAll();
            return;
        }
        if (!ConfirmDuplicate.Allows(_recueilRepository.GetAll().Select(r => r.Title), title,
                $"Un recueil « {title} » existe déjà. Le créer quand même ?")) return;

        _recueilRepository.Add(new Recueil { Title = title, CreatedAt = DateTime.Now });
        ShelfNewRecueilInput.Clear();
        ShelfNewRecueilInput.Focus();

        RefreshBookshelf();
        RefreshRecueilFilterList();
    }

    // The ✎ chip on a cover opens the rename bar prefilled with that cover's own title. Renaming is an
    // action on a book, so it belongs on the book's cover — no longer coupled to the create control, and
    // no longer reachable only after opening some other book and walking back out.
    private void RenameRecueilCover_OnClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: RecueilCoverItem { Recueil: { } recueil } }) return;

        _shelfManagedRecueilId = recueil.Id;
        ShelfManageBar.Visibility = Visibility.Visible;
        ShelfRenameInput.Text = recueil.Title;
        ShelfRenameInput.Focus();
        ShelfRenameInput.SelectAll();
    }

    private void ShelfRenameButton_OnClick(object sender, RoutedEventArgs e) => ApplyShelfRename();

    private void ShelfRenameInput_OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter:
                e.Handled = true;
                ApplyShelfRename();
                break;
            case Key.Escape:
                e.Handled = true;
                CancelShelfManage();
                break;
        }
    }

    private void ShelfManageCancel_OnClick(object sender, RoutedEventArgs e) => CancelShelfManage();

    private void CancelShelfManage()
    {
        _shelfManagedRecueilId = null;
        ShelfManageBar.Visibility = Visibility.Collapsed;
    }

    private void ApplyShelfRename()
    {
        if (_shelfManagedRecueilId is not { } id) return;

        var title = ShelfRenameInput.Text.Trim();
        if (title.Length == 0) return;
        if (IsReservedRecueilTitle(title))
        {
            ShowReservedRecueilTitleMessage();
            ShelfRenameInput.Focus();
            ShelfRenameInput.SelectAll();
            return;
        }
        if (!ConfirmDuplicate.Allows(_recueilRepository.GetAll().Where(r => r.Id != id).Select(r => r.Title), title,
                $"Un recueil « {title} » existe déjà. Le renommer ainsi quand même ?")) return;

        _recueilRepository.Update(id, title);

        if (_openRecueil?.Id == id)
        {
            _openRecueil.Title = title;
            BookTitle.Text = title;
            BookRenameInput.Text = title;
        }

        CancelShelfManage();
        RefreshBookshelf();
        RefreshRecueilFilterList();
    }

    // No title field above the button: the poem is created straight away under a placeholder title and
    // opens for editing, where a title belongs. Asking for a name before the poem existed read as a
    // hurdle to clear, not as creation.
    private void NewPoemButton_OnClick(object sender, RoutedEventArgs e)
    {
        // A new poem lands in the open recueil, or in the always-present "Sans classement" one.
        var recueilId = _openRecueil?.Id ?? GetUnclassifiedRecueil().Id;
        var poem = new Poem { Title = "Nouveau poème", RecueilId = recueilId, CreatedAt = DateTime.Now };
        poem.Id = _poemRepository.Add(poem);

        _openRecueil = _recueilRepository.GetAll().First(r => r.Id == recueilId);
        AddPoemCardToList(poem, _openRecueil.Title);
        OpenPoemPage(poem);

        PoemTitleInput.Focus();
        PoemTitleInput.SelectAll();
    }

    // A created poem must stand in the list the moment it exists. The ItemsControl does not watch the List
    // it was handed, so adding to the bound list after the fact paints nothing — the list is rebuilt from
    // the repository (which already holds the new poem) and reassigned, the same way every other site does it.
    private void AddPoemCardToList(Poem poem, string recueilName)
    {
        var poems = _openRecueil is null
            ? _poemRepository.GetAll().ToList()
            : _poemRepository.GetAll().Where(p => p.RecueilId == _openRecueil.Id).ToList();

        PoemCardList.ItemsSource = poems.Select(p => new PoemCardItem(
            p, p.Title, recueilName,
            p.Text.Length > 160 ? p.Text[..160].Trim() + "…" : p.Text)).ToList();
    }

    // Typing the title on the page renames the row beside it as one types.
    private void PoemTitleInput_OnTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_selectedPoem is null) return;

        _selectedPoem.Title = PoemTitleInput.Text;
        if (PoemCardList.ItemsSource is not IEnumerable<PoemCardItem> cards) return;

        foreach (var card in cards)
        {
            if (card.Poem.Id != _selectedPoem.Id) continue;
            card.Title = PoemTitleInput.Text;
            break;
        }
    }

    private void OpenPoemPage(Poem? poem)
    {
        _selectedPoem = poem;
        SaveActiveItem();
        var recueils = (List<Recueil?>)PoemRecueilPicker.ItemsSource;

        _poemSelectionToFormat = null;
        RefreshObservationButtons();
        PoemTitleInput.Text = poem?.Title ?? string.Empty;
        LoadPoemContent(poem);
        PoemTagsInput.Text = poem?.Tags ?? string.Empty;
        _suppressRecueilPickerEvent = true;
        PoemRecueilPicker.SelectedItem = recueils.FirstOrDefault(r => r?.Id == poem?.RecueilId);
        _suppressRecueilPickerEvent = false;
        ApplyPoemFormatting(poem);
        RefreshPoemImage();
        UpdatePoemMeta(poem);
        UpdatePoemPaging();
        UpdatePoemMargin();
        SyncPoetryList();

        var isEnabled = poem is not null;
        foreach (var control in new Control[]
                 {
                     PoemTitleInput, PoemTextInput, PoemTagsInput, PoemRecueilPicker, DeletePoemButton,
                     PoemAlignLeftButton, PoemAlignCenterButton, PoemAlignRightButton, PoemAlignJustifyButton,
                     PoemFontFamilyCombo, PoemBoldButton, PoemItalicButton,
                     PoemFontSizeDecreaseButton, PoemFontSizeIncreaseButton
                 })
        {
            control.IsEnabled = isEnabled;
        }

        if (poem is not null) ShowPoetryPane(PoetryPane.Editor);
    }

    private void ApplyPoemFormatting(Poem? poem)
    {
        if (poem is null) return;

        var doc = PoemTextInput.Document;
        doc.TextAlignment = Enum.Parse<TextAlignment>(poem.TextAlignment);
        // "Marges" is a page/reading margin: it must breathe the verse away from the frame from the INSIDE, over a
        // 14/12 base padding, so it can never shrink the box itself. Driving the OUTER Margin instead scaled the
        // whole painted rectangle (and, the box now being full-bleed, looked like it did nothing to the text) —
        // that is exactly what took the control its baseline purpose. Padding is what a page margin acts on.
        PoemTextInput.Padding = new Thickness(14 + poem.Margin, 12, 14 + poem.Margin, 12);
        // The typing box is a centred reading column whose WIDTH the reader controls (base 300); the box
        // stretches to fill the card's height so no vertical band is ever wasted.
        PoemTextInput.Width = Math.Clamp(poem.EditorWidth, 220, 1400);
        PoemWidthText.Text = $"{poem.EditorWidth:F0}";
        doc.FontSize = poem.FontSize;
        // Nouveau: the verse breathes as on the board (line ≈ 1.45 × the size); Classique keeps the font's own spacing.
        if (_poetryArrangedNew == true) doc.LineHeight = Math.Round(poem.FontSize * 1.45);
        else doc.ClearValue(FlowDocument.LineHeightProperty);
        doc.FontFamily = new FontFamily(poem.FontFamily);
        doc.FontStyle = poem.Italic ? FontStyles.Italic : FontStyles.Normal;
        doc.FontWeight = poem.Bold ? FontWeights.Bold : FontWeights.Normal;

        foreach (var button in new[] { PoemAlignLeftButton, PoemAlignCenterButton, PoemAlignRightButton, PoemAlignJustifyButton })
        {
            button.IsChecked = (string)button.Tag == poem.TextAlignment;
        }

        PoemFontFamilyCombo.SelectedItem = PoemFontFamilyCombo.Items.Cast<string>().FirstOrDefault(f => f == poem.FontFamily);
        PoemBoldButton.IsChecked = poem.Bold;
        PoemItalicButton.IsChecked = poem.Italic;
        PoemFontSizeText.Text = $"{poem.FontSize:F0}";
        PoemMarginText.Text = $"{poem.Margin:F0}";
    }

    // ── Rich poem content ─────────────────────────────────────────────────────────
    // The database always carried both columns — RichContent (the XAML-serialized FlowDocument) and
    // Text (plain, what search and previews read). This editor is what finally feeds and consumes
    // them, which is what makes per-word styling possible at all: a plain TextBox can only ever style
    // the whole control, which is why B/I used to repaint the entire poem.

    // The span the reader had selected when focus left the editor — a toolbar click takes focus first
    // (LostFocus fires before Click), so the button handlers can still reach the intended words.
    private TextRange? _poemSelectionToFormat;

    private void LoadPoemContent(Poem? poem)
    {
        var doc = (poem?.RichContent is { Length: > 0 } xaml ? TryParsePoemDocument(xaml) : null)
                  ?? BuildPlainPoemDocument(poem?.Text ?? string.Empty);
        // The stored XAML froze the baselines it was saved with; dropping those local values lets
        // ApplyPoemFormatting re-apply them from the poem, while genuine partial overrides — the
        // explicit values sitting on the Runs — survive the round-trip untouched.
        doc.ClearValue(FlowDocument.FontFamilyProperty);
        doc.ClearValue(FlowDocument.FontSizeProperty);
        doc.ClearValue(FlowDocument.FontStyleProperty);
        doc.ClearValue(FlowDocument.FontWeightProperty);
        doc.ClearValue(FlowDocument.TextAlignmentProperty);
        doc.ClearValue(FlowDocument.LineHeightProperty); // Nouveau's verse spacing is a look, not part of the poem
        PoemTextInput.Document = doc;
    }

    private static FlowDocument? TryParsePoemDocument(string xaml)
    {
        try
        {
            return System.Windows.Markup.XamlReader.Parse(xaml) as FlowDocument;
        }
        catch (Exception)
        {
            return null; // a corrupt blob is never worth losing the readable plain Text over
        }
    }

    // Plain text in, one paragraph per verse-line out — the line breaks the reader typed stay exactly
    // where they left them.
    private static FlowDocument BuildPlainPoemDocument(string text)
    {
        var doc = new FlowDocument();
        foreach (var line in text.Replace("\r\n", "\n").Split('\n'))
            doc.Blocks.Add(new Paragraph(new Run(line)) { Margin = new Thickness(0) });
        if (doc.Blocks.Count == 0) doc.Blocks.Add(new Paragraph(new Run()) { Margin = new Thickness(0) });
        return doc;
    }

    // Pushes the on-screen document back into Text (plain, for search) and RichContent (XAML), persisting both.
    private void SyncPoemTextFromEditor()
    {
        if (_selectedPoem is null) return;

        var doc = PoemTextInput.Document;
        var plain = new TextRange(doc.ContentStart, doc.ContentEnd).Text
            .Replace("\r\n", "\n").TrimEnd('\n');

        string xaml;
        try
        {
            xaml = System.Windows.Markup.XamlWriter.Save(doc);
        }
        catch (Exception)
        {
            return; // a transient serialization failure keeps the last good RichContent rather than wiping it
        }

        _selectedPoem.Text = plain;
        _selectedPoem.RichContent = xaml;
        _poemRepository.UpdateRichContent(_selectedPoem.Id, plain, xaml);
    }

    // Consumes the span captured at the editor's LostFocus: valid for exactly one use, so a later click
    // with no selection falls back to the whole-poem baseline instead of restyling stale words.
    private bool TryConsumePoemSelection([NotNullWhen(true)] out TextRange? selection)
    {
        selection = _poemSelectionToFormat is { } pending
                    && ReferenceEquals(DocumentOf(pending), PoemTextInput.Document)
                    && !pending.IsEmpty
            ? pending
            : null;
        _poemSelectionToFormat = null;
        return selection is not null;
    }

    // The FlowDocument a span belongs to, walked up the logical tree — a stale span must never be
    // applied to a document that has since been swapped under it.
    private static FlowDocument? DocumentOf(TextRange range)
    {
        var node = range.Start.Parent as FrameworkContentElement;
        while (node is not null and not FlowDocument) node = node.Parent as FrameworkContentElement;
        return node as FlowDocument;
    }

    // Is the style already in effect (uniformly) across the selection — the toggle's basis. A mixed
    // selection reads as inactive, so the next click applies it.
    private static bool StyleActiveIn(TextRange selection, DependencyProperty property, object expected) =>
        Equals(selection.GetPropertyValue(property), expected);

    private void ApplyToPoemSelection(TextRange selection, DependencyProperty property, object value)
    {
        selection.ApplyPropertyValue(property, value);
        SyncPoemTextFromEditor();
        PoemTextInput.Focus();
    }

    // Drops a local value the runs no longer need — see the bold/italic toggle-off contract above.
    // ReadLocalValue, not GetValue: an inherited Normal (a run that never had the style) must be left
    // alone — only an EXPLICIT off-value, the one the toggle just stamped, is worth removing.
    private void StripRunValues(DependencyProperty property, object offValue)
    {
        foreach (var block in PoemTextInput.Document.Blocks)
            if (block is Paragraph paragraph)
                foreach (Inline inline in paragraph.Inlines)
                    if (inline is Run run && Equals(run.ReadLocalValue(property), offValue))
                        run.ClearValue(property);
    }

    private void PopulateFontFamilies()
    {
        var families = new[]
        {
            "Georgia", "Arial", "Times New Roman", "Calibri", "Verdana", "Trebuchet MS"
        };
        PoemFontFamilyCombo.ItemsSource = families;
    }

    private void PoemAlignButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_selectedPoem is null || sender is not ToggleButton { Tag: string alignment }) return;

        // Alignment is a whole-document baseline; a pending word-selection would otherwise survive the
        // click (focus stayed inside the toolbar) and get applied by a later B/I press.
        _poemSelectionToFormat = null;
        _selectedPoem.TextAlignment = alignment;
        ApplyPoemFormatting(_selectedPoem);
        _poemRepository.UpdateFormatting(_selectedPoem.Id, _selectedPoem.TextAlignment, _selectedPoem.Margin, _selectedPoem.FontSize, _selectedPoem.FontFamily, _selectedPoem.Bold, _selectedPoem.Italic);
    }

    // The step was too coarse to place a verse and the range too short to be of any use; the readout now
    // shows where the margin stands and "0" drops it back in one press.
    private void PoemMarginIncreaseButton_OnClick(object sender, RoutedEventArgs e) => AdjustPoemMargin(10);
    private void PoemMarginDecreaseButton_OnClick(object sender, RoutedEventArgs e) => AdjustPoemMargin(-10);
    private void PoemMarginResetButton_OnClick(object sender, RoutedEventArgs e) => SetPoemMargin(0);

    // The window width is the second, separate axis: base 900, widened/narrowed by ±40, floored so the
    // column never collapses to a sliver and capped so it stays inside the card.
    private const double DefaultEditorWidth = 900;
    private void PoemWidthIncreaseButton_OnClick(object sender, RoutedEventArgs e) => AdjustPoemWidth(40);
    private void PoemWidthDecreaseButton_OnClick(object sender, RoutedEventArgs e) => AdjustPoemWidth(-40);
    private void PoemWidthResetButton_OnClick(object sender, RoutedEventArgs e) => SetPoemWidth(DefaultEditorWidth);

    private void AdjustPoemMargin(double delta)
    {
        if (_selectedPoem is null) return;
        SetPoemMargin(_selectedPoem.Margin + delta);
    }

    private void AdjustPoemWidth(double delta)
    {
        if (_selectedPoem is null) return;
        SetPoemWidth(_selectedPoem.EditorWidth + delta);
    }

    private void SetPoemMargin(double margin)
    {
        if (_selectedPoem is null) return;

        _selectedPoem.Margin = Math.Clamp(margin, 0, 400);
        ApplyPoemFormatting(_selectedPoem);
        PersistEditorLayout();
    }

    private void SetPoemWidth(double width)
    {
        if (_selectedPoem is null) return;

        _selectedPoem.EditorWidth = Math.Clamp(width, 220, 1400);
        ApplyPoemFormatting(_selectedPoem);
        PersistEditorLayout();
    }

    // Both layout axes are stored together; nudging one rewrites the two layout columns and leaves the
    // font/alignment row untouched.
    private void PersistEditorLayout()
    {
        if (_selectedPoem is null) return;
        _poemRepository.UpdateLayout(_selectedPoem.Id, _selectedPoem.Margin, _selectedPoem.EditorWidth);
    }

    private void PoemFontSizeIncreaseButton_OnClick(object sender, RoutedEventArgs e) => AdjustPoemFontSize(1);
    private void PoemFontSizeDecreaseButton_OnClick(object sender, RoutedEventArgs e) => AdjustPoemFontSize(-1);

    private void AdjustPoemFontSize(double delta)
    {
        if (_selectedPoem is null) return;

        // With a selection, A± nudges those words from their own effective size; without, the whole-poem baseline.
        if (TryConsumePoemSelection(out var selection))
        {
            var from = selection.GetPropertyValue(TextElement.FontSizeProperty) is double size ? size : _selectedPoem.FontSize;
            ApplyToPoemSelection(selection, TextElement.FontSizeProperty, Math.Clamp(from + delta, 9, 72));
            return;
        }

        _selectedPoem.FontSize = Math.Clamp(_selectedPoem.FontSize + delta, 9, 72);
        ApplyPoemFormatting(_selectedPoem);
        _poemRepository.UpdateFormatting(_selectedPoem.Id, _selectedPoem.TextAlignment, _selectedPoem.Margin, _selectedPoem.FontSize, _selectedPoem.FontFamily, _selectedPoem.Bold, _selectedPoem.Italic);
    }

    private void PoemFontFamilyCombo_OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_selectedPoem is null || PoemFontFamilyCombo.SelectedItem is not string family) return;

        // A live selection takes the family on those words only; the baseline is untouched.
        if (TryConsumePoemSelection(out var selection))
        {
            ApplyToPoemSelection(selection, TextElement.FontFamilyProperty, new FontFamily(family));
            return;
        }

        _selectedPoem.FontFamily = family;
        ApplyPoemFormatting(_selectedPoem);
        _poemRepository.UpdateFormatting(_selectedPoem.Id, _selectedPoem.TextAlignment, _selectedPoem.Margin, _selectedPoem.FontSize, _selectedPoem.FontFamily, _selectedPoem.Bold, _selectedPoem.Italic);
    }

    private void PoemBoldButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_selectedPoem is null || sender is not ToggleButton button) return;

        // Words selected → B toggles those words (Run-level override) and leaves the whole-poem
        // baseline alone; nothing selected → B stays the whole-poem toggle it always was.
        if (TryConsumePoemSelection(out var selection))
        {
            var wasBold = StyleActiveIn(selection, TextElement.FontWeightProperty, FontWeights.Bold);
            selection.ApplyPropertyValue(TextElement.FontWeightProperty,
                wasBold ? FontWeights.Normal : FontWeights.Bold);
            // Un-bolding while the baseline is plain: the explicit Normal the toggle just stamped is pure
            // shadowing — it would freeze those words against a later whole-poem B. Drop it, so they
            // inherit again. While the baseline IS bold, the explicit Normal must stay: it is the only
            // thing keeping those words light amid the bold.
            if (wasBold && !_selectedPoem.Bold) StripRunValues(TextElement.FontWeightProperty, FontWeights.Normal);
            SyncPoemTextFromEditor();
            PoemTextInput.Focus();
            button.IsChecked = !wasBold;
            return;
        }

        _selectedPoem.Bold = button.IsChecked ?? false;
        ApplyPoemFormatting(_selectedPoem);
        _poemRepository.UpdateFormatting(_selectedPoem.Id, _selectedPoem.TextAlignment, _selectedPoem.Margin, _selectedPoem.FontSize, _selectedPoem.FontFamily, _selectedPoem.Bold, _selectedPoem.Italic);
    }

    private void PoemItalicButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_selectedPoem is null || sender is not ToggleButton button) return;

        if (TryConsumePoemSelection(out var selection))
        {
            var wasItalic = StyleActiveIn(selection, TextElement.FontStyleProperty, FontStyles.Italic);
            selection.ApplyPropertyValue(TextElement.FontStyleProperty,
                wasItalic ? FontStyles.Normal : FontStyles.Italic);
            // Same contract as the bold toggle: an explicit off-value only survives while the baseline is on.
            if (wasItalic && !_selectedPoem.Italic) StripRunValues(TextElement.FontStyleProperty, FontStyles.Normal);
            SyncPoemTextFromEditor();
            PoemTextInput.Focus();
            button.IsChecked = !wasItalic;
            return;
        }

        _selectedPoem.Italic = button.IsChecked ?? false;
        ApplyPoemFormatting(_selectedPoem);
        _poemRepository.UpdateFormatting(_selectedPoem.Id, _selectedPoem.TextAlignment, _selectedPoem.Margin, _selectedPoem.FontSize, _selectedPoem.FontFamily, _selectedPoem.Bold, _selectedPoem.Italic);
    }

    private void PreviousPoemButton_OnClick(object sender, RoutedEventArgs e)
    {
        var poems = PoemsInCurrentBook();
        var index = _selectedPoem is null ? -1 : poems.FindIndex(p => p.Id == _selectedPoem.Id);
        if (index > 0) OpenPoemPage(poems[index - 1]);
    }

    private void NextPoemButton_OnClick(object sender, RoutedEventArgs e)
    {
        var poems = PoemsInCurrentBook();
        var index = _selectedPoem is null ? -1 : poems.FindIndex(p => p.Id == _selectedPoem.Id);
        if (index >= 0 && index < poems.Count - 1) OpenPoemPage(poems[index + 1]);
    }

    // The poems that make up the recueil the editor was opened from, for prev/next paging.
    private List<Poem> PoemsInCurrentBook()
    {
        var all = _poemRepository.GetAll();
        return _openRecueil is null
            ? all.ToList()
            : all.Where(p => p.RecueilId == _openRecueil.Id).ToList();
    }

    private void PoemField_OnLostFocus(object sender, RoutedEventArgs e)
    {
        if (_selectedPoem is null) return;

        // Capture the live selection before anything can move it: a toolbar click lands its LostFocus
        // here first, and the B/I/A±/police handlers consume exactly this span. The span survives only
        // while focus goes straight to one of those toolbar controls — leaving for any other control is
        // an abandoned selection, and a later toolbar click must then restyle the baseline, not stale words.
        if (ReferenceEquals(sender, PoemTextInput))
        {
            if (PoemTextInput.Selection is { IsEmpty: false } selection && FocusLeftEditorForFormattingTools())
                _poemSelectionToFormat = selection;
            else _poemSelectionToFormat = null;
        }

        FlushPoemEdits();
    }

    // The single write path for the page's three fields, shared by LostFocus, the Escape step-back and
    // the view's Unloaded. Called whenever the editor is still live; idempotent, so double calls are cheap.
    private void FlushPoemEdits()
    {
        if (_selectedPoem is null) return;

        _selectedPoem.Title = PoemTitleInput.Text.Trim();
        _selectedPoem.Tags = PoemTagsInput.Text.Trim();
        SyncPoemTextFromEditor();

        _poemRepository.Update(_selectedPoem.Id, _selectedPoem.RecueilId, _selectedPoem.Title, _selectedPoem.Text, _selectedPoem.Tags);
    }

    // True when focus moved somewhere the reader would consider "still working on these words": the
    // editor itself (a button that never took focus leaves it there) or any control inside the formatting
    // toolbar. Focus leaving for a title/tags/recueil field, a search box or an alignment button is an
    // abandoned selection, and the next toolbar click must then restyle the baseline, not stale words.
    // The focus can land on a template part, so the walk climbs to the toolbar rather than comparing directly.
    private bool FocusLeftEditorForFormattingTools()
    {
        var window = Window.GetWindow(this);
        if (window is null) return true;
        return FocusManager.GetFocusedElement(window) is not DependencyObject focused
               || focused == PoemTextInput
               || IsWithinFormattingToolbar(focused);
    }

    private bool IsWithinFormattingToolbar(DependencyObject element)
    {
        for (var el = element; el is not null; el = ParentOf(el))
        {
            if (el is FrameworkElement { Name: "PoemFormattingToolbar" }) return true;
        }
        return false;
    }

    private static DependencyObject? ParentOf(DependencyObject element) =>
        element is Visual or System.Windows.Media.Media3D.Visual3D
            ? VisualTreeHelper.GetParent(element)
            : LogicalTreeHelper.GetParent(element);

    private void PoemRecueilPicker_OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressRecueilPickerEvent) return;
        if (_selectedPoem is null || !PoemRecueilPicker.IsEnabled) return;

        var recueilId = (PoemRecueilPicker.SelectedItem as Recueil)?.Id;
        if (recueilId == _selectedPoem.RecueilId) return;

        _selectedPoem.RecueilId = recueilId;
        _poemRepository.Update(_selectedPoem.Id, _selectedPoem.RecueilId, _selectedPoem.Title, _selectedPoem.Text, _selectedPoem.Tags);
    }

    private void RefreshPoemImage()
    {
        if (_selectedPoem?.ImagePath is { } path)
        {
            PoemImage.Source = LoadImage(MediaStorage.ResolveFullPath(path));
            // Nouveau: the image is taped in the margin instead (it opens large the same way).
            PoemImage.Visibility = _poetryArrangedNew == true ? Visibility.Collapsed : Visibility.Visible;
            PoemPhoto.Source = PoemImage.Source;
            PoemPhotoFrame.Visibility = PoemImage.Source is not null ? Visibility.Visible : Visibility.Collapsed;
            RemovePoemImageButton.Visibility = Visibility.Visible;
        }
        else
        {
            PoemImage.Visibility = Visibility.Collapsed;
            PoemPhoto.Source = null;
            PoemPhotoFrame.Visibility = Visibility.Collapsed;
            RemovePoemImageButton.Visibility = Visibility.Collapsed;
        }
    }

    private void SetPoemImageButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_selectedPoem is null) return;

        var dialog = new OpenFileDialog { Filter = "Image files|*.png;*.jpg;*.jpeg;*.bmp;*.gif" };
        if (dialog.ShowDialog() != true) return;

        var relativePath = _mediaStorage.ImportPoemImage(dialog.FileName);
        _poemRepository.UpdateImage(_selectedPoem.Id, relativePath);
        _selectedPoem.ImagePath = relativePath;
        RefreshPoemImage();
    }

    private void RemovePoemImageButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_selectedPoem?.ImagePath is not { } path) return;

        _poemRepository.UpdateImage(_selectedPoem.Id, null);
        _selectedPoem.ImagePath = null;
        MediaStorage.DeleteFile(path);
        RefreshPoemImage();
    }

    private void DeletePoemButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_selectedPoem is null) return;
        if (!ConfirmDelete.ToBin($"Supprimer le poème « {_selectedPoem.Title} » ?", "Poem", _selectedPoem.Id)) return;

        _selectedPoem = null;
        if (_openRecueil is not null) OpenRecueilBook(_openRecueil);
        else { RefreshBookshelf(); ShowPoetryPane(PoetryPane.Bookshelf); }
    }
}
