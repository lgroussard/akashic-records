using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using AkashicRecords.App.Views;
using AkashicRecords.Infrastructure.Configuration;
using AkashicRecords.Infrastructure.Persistence;
using AkashicRecords.Infrastructure.WindowsIntegration;

namespace AkashicRecords.App;

/// <summary>
/// Interaction logic for MainWindow.xaml
/// </summary>
public partial class MainWindow : Window
{
    private const int HotkeyId = 9000;
    private const int WM_NCHITTEST = 0x0084;
    private const int HTTRANSPARENT = -1;

    private readonly ConfigService _configService = new();
    private readonly AppConfig _config;

    private GlobalHotkey? _hotkey;
    private TrayIcon? _trayIcon;
    private ScreenEdgeDock? _screenEdgeDock;
    private MusicPlayerWindow? _musicPlayer;
    private MusicSaveWidget? _saveWidget;
    private FilmOfTheDayWidget? _filmWidget;
    private DesktopReminderWidget? _reminderWidget;
    private DownloaderWindow? _downloaderWindow;
    private HubDownloadsWindow? _hubDownloads;
    private UpscaleWindow? _upscale;
    private ServerWindow? _server;
    private Views.SettingsView? _settingsView;
    private bool _isExiting;
    private string? _activeSection;
    private readonly bool _screenshotMode;

    private readonly ArtworkRepository _artworkRepository = new(new SqliteConnectionFactory());
    private readonly TransitionRepository _transitionRepository = new(new SqliteConnectionFactory());
    private readonly WatchlistItemRepository _watchlistRepository = new(new SqliteConnectionFactory());
    private readonly FilmOfTheDayService _filmOfTheDayService;
    private AkashicRecords.Domain.WatchlistItem? _todaysFilmPick;
    private AkashicRecords.Domain.WatchlistItem? _todaysAnimPick;
    private DispatcherTimer? _midnightTimer;
    private RecipeOfTheWeekWidget? _recipeWidget;
    private readonly RecipeOfTheWeekService _recipeOfTheWeekService = new(new RecipeRepository(new SqliteConnectionFactory()), new CookLogRepository(new SqliteConnectionFactory()));
    private IReadOnlyList<AkashicRecords.Domain.Recipe> _weekRecipes = Array.Empty<AkashicRecords.Domain.Recipe>();
    private CalendarToast? _calendarToast;
    private readonly CalendarService _calendarService = new(new SqliteConnectionFactory());
    // Lead-time reminder check. Only started when a future timed reminder actually exists
    // (§45: no idle timers); stopped when none remain until the next reschedule.
    private DispatcherTimer? _calendarTimer;
    private DateTime _lastCalendarCheck = DateTime.MinValue;

    private readonly GlobalSearchService _searchService = new(new SqliteConnectionFactory());
    private readonly DispatcherTimer _searchDebounce;
    private System.Windows.Media.Brush? _defaultHeaderBackground;
    private System.Windows.Media.Brush? _defaultHeaderBorderBrush;

    // Parameterless ctor: used by the XAML loader (StartupUri="MainWindow.xaml").
    public MainWindow()
    {
        InitializeComponent();

        _config = _configService.Load();
        _filmOfTheDayService = new FilmOfTheDayService(_watchlistRepository);
        new SchemaInitializer(new SqliteConnectionFactory()).EnsureCreated();
        // « Corbeille Akashic »: what has waited 30 days goes for good (also when the bin is opened). Paired: only after the
        // first successful sync of this run, so a restore made on another device meanwhile is here first (PurgeAllowed).
        PurgeBinWhenAllowed();
        FitToScreen();
        ApplyModuleVisibility();
        ApplySlotLook();
        // The sync line of the header bar follows every run, pairing and action of the sync settings.
        Sync.SyncService.Instance.StateChanged += () => Dispatcher.InvokeAsync(UpdateSyncLine);
        UpdateSyncLine();

        // One-shot debounce: started on each keystroke, stopped as soon as it fires so the app
        // never keeps a timer ticking while idle (§45).
        _searchDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _searchDebounce.Tick += SearchDebounce_OnTick;

        Loaded += (_, _) => SetupWindowsIntegration();

        // « Thème » = Comme le système: the open redesigned screen follows Windows switching between light and dark.
        Themes.RedesignTheme.WatchSystemTheme();
        Themes.RedesignTheme.SystemThemeChanged += () =>
        {
            if (SectionContent.Content is Themes.IStyledSection styled) styled.ApplyAppStyle();
            _musicPlayer?.ApplyAppStyle();
            ApplyWidgetStyle();
        };
        HookLookTweaks();
    }

    // Screenshot-mode ctor: opens the window headless (no tray/hotkey integration), so the
    // --screenshot path can render a section and exit without ambient widgets or the hotkey.
    public MainWindow(bool screenshotMode)
    {
        _screenshotMode = screenshotMode;
        InitializeComponent();
        HookLookTweaks();

        _config = _configService.Load();
        _filmOfTheDayService = new FilmOfTheDayService(_watchlistRepository);
        new SchemaInitializer(new SqliteConnectionFactory()).EnsureCreated();
        FitToScreen();
        ApplyModuleVisibility();
        ApplySlotLook();
        Sync.SyncService.Instance.StateChanged += () => Dispatcher.InvokeAsync(UpdateSyncLine);
        UpdateSyncLine();

        _searchDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _searchDebounce.Tick += SearchDebounce_OnTick;
    }

    // On a profile slot's data root: the tools that hand files to other programs or to the hub are left out, and a
    // small dot sits beside the settings button.
    private void ApplySlotLook()
    {
        if (!AppPaths.InSlot) return;
        ToolsButton.Visibility = Visibility.Collapsed;
        ToolsRecycleBin.Visibility = Visibility.Collapsed; // (inside the tools menu; said again: never in a slot)
        if (SettingsButton.Parent is System.Windows.Controls.Panel bar)
        {
            bar.Children.Insert(bar.Children.IndexOf(SettingsButton) + 1, new System.Windows.Shapes.Ellipse
            {
                Width = 4, Height = 4, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
                Fill = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(0x99, 0x7F, 0xB0, 0xFF)),
                IsHitTestVisible = false,
            });
        }
    }

    // The bin's 30-day purge, now when allowed, else once after the first sync of this run that succeeds (never while
    // offline: the items only wait longer). Off the UI thread: removing files can take a moment.
    private void PurgeBinWhenAllowed()
    {
        var sync = Sync.SyncService.Instance;
        var done = 0;
        void Purge()
        {
            if (Interlocked.Exchange(ref done, 1) == 1) return;
            Task.Run(() =>
            {
                try { new AkashicBin(new SqliteConnectionFactory()).PurgeExpired(); }
                catch (Exception ex) { System.Diagnostics.Trace.WriteLine("[bin] " + ex.Message); }
            });
        }
        if (AkashicBin.PurgeAllowed(sync.Settings.IsPaired, null, AkashicBin.SessionStart)) { Purge(); return; }
        Action? afterSync = null;
        afterSync = () =>
        {
            if (!AkashicBin.PurgeAllowed(sync.Settings.IsPaired, sync.LastSuccess, AkashicBin.SessionStart)) return;
            sync.StateChanged -= afterSync;
            Purge();
        };
        sync.StateChanged += afterSync;
    }

    private void FitToScreen()
    {
        // Use full screen bounds, not WorkArea — WorkArea excludes our own AppBar reservation.
        Left = 0;
        Top = 0;
        Width = SystemParameters.PrimaryScreenWidth;
        Height = SystemParameters.PrimaryScreenHeight;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        HwndSource.FromHwnd(hwnd)!.AddHook(HitTestHook);
        _screenEdgeDock = new ScreenEdgeDock(hwnd);
    }

    // Lets clicks pass through to whatever is behind the window, except over the
    // header (always interactive) or the open section's content area.
    private IntPtr HitTestHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != WM_NCHITTEST) return IntPtr.Zero;

        var screenPoint = new Point(unchecked((short)(long)lParam), unchecked((short)((long)lParam >> 16)));

        if (IsPointInside(HeaderBar, screenPoint) || (_activeSection is not null && IsPointInside(SectionBackdrop, screenPoint)))
        {
            return IntPtr.Zero;
        }

        handled = true;
        return new IntPtr(HTTRANSPARENT);
    }

    // Both corners through PointToScreen: the mouse position is in physical pixels, ActualWidth/Height
    // are not, and at a Windows scale other than 100 % a rectangle mixing the two stops short of the
    // element's right and bottom edges (search box, ♪, ⚙ became click-through).
    private static bool IsPointInside(FrameworkElement element, Point screenPoint)
    {
        var topLeft = element.PointToScreen(new Point(0, 0));
        var bottomRight = element.PointToScreen(new Point(element.ActualWidth, element.ActualHeight));
        return new Rect(topLeft, bottomRight).Contains(screenPoint);
    }

    private void SetupWindowsIntegration()
    {
        // The tray icon first: it holds Exit, the only way to quit, so nothing may fail before it exists.
        _trayIcon = new TrayIcon("Archives Akashiques", StartupManager.IsEnabled());
        _trayIcon.ToggleRequested += ToggleVisibility;
        _trayIcon.ExitRequested += ExitApplication;
        if (!AppPaths.InSlot)
        {
            _trayIcon.StartWithWindowsChanged += StartupManager.SetEnabled;
            _trayIcon.FilmWidgetToggled += OnFilmWidgetToggled;
            _trayIcon.RemindersToggled += OnRemindersToggled;
            _trayIcon.RecipeWidgetToggled += OnRecipeWidgetToggled;
        }
        else
        {
            // Profile slot: no desktop widgets, no startup entry; back to the default root after 5 idle minutes.
            ProfileSlotSession.StartIdleLock(() => RestartInto(null));
            _ = Views.SlotIntakeWindow.RetryPendingAsync(); // removal requests the hub did not get last time
        }

        // Ctrl+Alt+Space may belong to another program: the app then runs without its shortcut (the tray
        // icon still shows and hides it) instead of stopping here with no widgets and no notifications.
        try
        {
            _hotkey = new GlobalHotkey(HotkeyId, GlobalHotkey.ModControl | GlobalHotkey.ModAlt, GlobalHotkey.VkSpace);
            _hotkey.Pressed += ToggleVisibility;
        }
        catch (InvalidOperationException)
        {
            _hotkey = null;
        }

        InitializeAmbientWidgets();
        BootstrapCalendarNotifications();
        BootstrapBackupWatch();

        DockHeaderToScreenEdge();

        // A night asleep delays the midnight timer by as long as the PC slept, and a clock change moves
        // midnight: both redo what the timer does. Display changes re-fit the overlay to the screen.
        Microsoft.Win32.SystemEvents.PowerModeChanged += OnPowerModeChanged;
        Microsoft.Win32.SystemEvents.TimeChanged += OnSystemTimeChanged;
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;

        // Sync with the hub, when this computer is paired (settings pane). Rows that arrive from
        // another device are shown at once if their section is the one on screen.
        Sync.SyncService.Instance.BeforeSync += () =>
        {
            if (SectionContent.Content is JournauxView journaux) journaux.OnBeforeSync();
            else if (SectionContent.Content is Views.ISyncedForm form) form.OnBeforeSync();
        };
        Sync.SyncService.Instance.DataChanged += report =>
        {
            // A photo removed for good on another device: its file here goes too, once no row names it (default data only).
            if (report.Deleted > 0 && !AppPaths.InSlot) _ = Task.Run(() => UnusedMediaFiles.SweepArchive(new SqliteConnectionFactory()));
            // Not while edit mode is open (its draft would be rebuilt under the user's hands); read again when it closes.
            if (_lookEditor is null) Themes.LookTweaks.Reload();
            RefreshFilmWidgetIfPicksMoved(); // « À voir » changed by a sync or an « Annuler » (restore)
            OnPaliersChanged(); // answered on the phone: the card goes here too
            if (SectionContent.Content is JournauxView journaux)
            {
                journaux.OnSyncedDataChanged();
            }
            else if (SectionContent.Content is Views.ISyncedForm form && Keyboard.FocusedElement is System.Windows.Controls.Primitives.TextBoxBase)
            {
                // A save-on-blur form with a field being typed in: its fields take the merged values in place.
                form.OnSyncedDataChanged();
            }
            else if (SectionContent.Content is ArchivesView archives && Keyboard.FocusedElement is not System.Windows.Controls.Primitives.TextBoxBase)
            {
                // The Archives read their albums and grid again in place: a selection, the album shown and an open
                // viewer stay (a rebuild lost a 30-photo selection at every sync of the phone).
                archives.RefreshAfterSync();
            }
            else if (SectionContent.Content is not null && Keyboard.FocusedElement is not System.Windows.Controls.Primitives.TextBoxBase)
            {
                // The other sections have no "save what is typed" hook: they are simply rebuilt from the
                // database, unless a text field has the keyboard (nothing is replaced under the cursor;
                // the section shows the new data the next time it is opened).
                UpdateSectionContent();
            }
        };
        if (AppPaths.InSlot)
        {
            // Removed from the hub by the other device while open here: restarted on the slot, whose entry drops this copy.
            Sync.SyncService.Instance.SlotStoreGone += () => Dispatcher.InvokeAsync(() => RestartInto(AppPaths.Slot));
            if (ProfileSlotSession.StartedAfresh)
                Dispatcher.InvokeAsync(() => MessageBox.Show(this,
                    ProfileSlotSession.PassphraseUsedBefore
                        ? "Cette phrase a déjà servi à un profil détruit : le serveur ne la reprend plus. Ce profil reste sur cet ordinateur seulement, sans synchro ; pour un profil synchronisé, choisis une autre phrase."
                        : "Ce profil a été détruit sur le serveur : il repart vide ici, sur cet ordinateur seulement, sans synchro.",
                    "Profil", MessageBoxButton.OK, MessageBoxImage.Information), DispatcherPriority.ApplicationIdle);
        }
        if (!App.Headless)
        {
            Sync.SyncService.Instance.Start();
            Sync.ComputeService.Instance.Start();
            Sync.BlindCompute.Instance.Start();
        }
    }

    private void OnPowerModeChanged(object sender, Microsoft.Win32.PowerModeChangedEventArgs e)
    {
        if (e.Mode == Microsoft.Win32.PowerModes.Resume) Dispatcher.InvokeAsync(RefreshForNewDay);
    }

    // « Style des widgets » or « Thème » changed: every desktop widget and the calendar card restyle at once, open or hidden.
    private void ApplyWidgetStyle()
    {
        _filmWidget?.ApplyWidgetStyle();
        _recipeWidget?.ApplyWidgetStyle();
        _reminderWidget?.ApplyWidgetStyle();
        _palierCard?.ApplyWidgetStyle();
        _saveWidget?.ApplyWidgetStyle();
        _calendarToast?.ApplyWidgetStyle();
    }

    private void OnSystemTimeChanged(object? sender, EventArgs e) => Dispatcher.InvokeAsync(RefreshForNewDay);

    private void OnDisplaySettingsChanged(object? sender, EventArgs e) => Dispatcher.InvokeAsync(() =>
    {
        FitToScreen();
        if (IsVisible) DockHeaderToScreenEdge();
        foreach (var widget in new Window?[] { _filmWidget, _recipeWidget, _reminderWidget, _saveWidget })
        {
            if (widget is { IsLoaded: true }) (widget.Left, widget.Top) = OnScreen(widget.Left, widget.Top, widget);
        }
    });

    // SystemEvents are static: a handler left on them would keep this window alive after exit.
    private void UnhookSystemEvents()
    {
        Microsoft.Win32.SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        Microsoft.Win32.SystemEvents.TimeChanged -= OnSystemTimeChanged;
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
    }

    // A saved widget position, brought back onto the desktop when it no longer falls on a screen
    // (second monitor unplugged, resolution lowered): the widget would otherwise show nowhere.
    private static (double Left, double Top) OnScreen(double left, double top, Window window)
    {
        var width = window.ActualWidth > 0 ? window.ActualWidth : 200;
        var height = window.ActualHeight > 0 ? window.ActualHeight : 100;
        var minLeft = SystemParameters.VirtualScreenLeft;
        var minTop = SystemParameters.VirtualScreenTop;
        var maxLeft = minLeft + SystemParameters.VirtualScreenWidth - width;
        var maxTop = minTop + SystemParameters.VirtualScreenHeight - height;
        return (Math.Max(minLeft, Math.Min(left, maxLeft)), Math.Max(minTop, Math.Min(top, maxTop)));
    }

    // --- Ambient desktop widgets (§32-34, §45) -------------------------------
    // Computed on demand at startup / toggle only - no idle timers.

    private void InitializeAmbientWidgets()
    {
        ComputeTodaysFilms();
        var hasFilm = _todaysFilmPick is not null || _todaysAnimPick is not null;
        _trayIcon?.SetFilmChecked(_config.ShowFilmOfTheDay && hasFilm);
        if (_config.ShowFilmOfTheDay && hasFilm) ShowFilmWidget();
        ScheduleMidnightRefresh();
        FilmPicks.Changed += OnFilmPicksChanged;

        ComputeWeekRecipes();
        _trayIcon?.SetRecipeChecked(_config.ShowRecipeOfTheWeek && _weekRecipes.Count > 0);
        if (_config.ShowRecipeOfTheWeek) ShowRecipeWidget();

        var reminders = LoadReminderItems();
        _trayIcon?.SetRemindersChecked(_config.ShowDesktopReminders && reminders.Count > 0);
        if (_config.ShowDesktopReminders && reminders.Count > 0) ShowReminderWidget(reminders);
        ShowPalierCardIfDue();
    }

    // Resolves today's two picks (film + animated film): TonightPick's rule, the same as the phone, so nothing
    // is stored (the old FilmOfTheDay*Id settings are no longer read).
    private void ComputeTodaysFilms()
    {
        _todaysFilmPick = _filmOfTheDayService.PickForDay(AkashicRecords.Domain.WatchlistCategory.Film, shift: FilmPicks.Shift(_config));
        _todaysAnimPick = _filmOfTheDayService.PickForDay(AkashicRecords.Domain.WatchlistCategory.FilmAnimation, shift: FilmPicks.Shift(_config));
    }

    private static string? ResolveCover(AkashicRecords.Domain.WatchlistItem? item)
        => item?.CoverImagePath is { } path ? MediaStorage.ResolveFullPath(path) : null;

    // Fires just after the next midnight to refresh the pick while the app keeps running.
    private void ScheduleMidnightRefresh()
    {
        _midnightTimer ??= new DispatcherTimer();
        _midnightTimer.Stop();
        _midnightTimer.Tick -= MidnightTimer_OnTick;
        _midnightTimer.Tick += MidnightTimer_OnTick;
        var now = DateTime.Now;
        _midnightTimer.Interval = now.Date.AddDays(1).AddMinutes(1) - now;
        _midnightTimer.Start();
    }

    private void MidnightTimer_OnTick(object? sender, EventArgs e) => RefreshForNewDay();

    // Everything that follows the date: the film and recipe picks, and the calendar (the morning toast
    // and its 60 s timer, which is stopped while no reminder is ahead and would otherwise miss midnight).
    // Harmless when the day has not changed: each part compares with the date it last ran for.
    private void RefreshForNewDay()
    {
        _midnightTimer?.Stop();
        if (!_screenshotMode)
        {
            CheckCalendarReminders();
            RescheduleCalendarTimer();
        }
        ComputeTodaysFilms();
        _filmWidget?.ShowPicks(_todaysFilmPick, ResolveCover(_todaysFilmPick), _todaysAnimPick, ResolveCover(_todaysAnimPick));
        // A Monday midnight starts a new week of recipes; any other night keeps the same picks.
        ComputeWeekRecipes();
        if (_recipeWidget?.IsVisible == true) ShowRecipeWidget();
        ShowPalierCardIfDue();
        ScheduleMidnightRefresh();
    }

    // --- Plats de la semaine ---------------------------------------------------
    // Same shape as the film widget, over the recipe journal: the picks hold from Monday to Sunday.

    // Resolves this week's recipes and persists them when they change. Nothing is picked while the
    // recipe journal is switched off on this device.
    private void ComputeWeekRecipes()
    {
        if (!_config.IsEnabled("Journaux.Recipes"))
        {
            _weekRecipes = Array.Empty<AkashicRecords.Domain.Recipe>();
            return;
        }
        // A new week starts again from the pair the phone shows (shift 0).
        var weekStart = RecipeOfTheWeekService.WeekStart(DateTime.Today);
        if (_config.RecipeOfTheWeekStart?.Date != weekStart)
        {
            _config.RecipeOfTheWeekStart = weekStart;
            _config.RecipeWeekShift = 0;
            _configService.Save(_config);
        }
        _weekRecipes = _recipeOfTheWeekService.PickForWeek(_config.RecipeWeekShift);
    }

    private void ShowRecipeWidget()
    {
        if (AppPaths.InSlot) return; // nothing from a profile slot on the desktop
        if (_weekRecipes.Count == 0)
        {
            _recipeWidget?.Hide();
            return;
        }

        var picks = _weekRecipes
            .Select(r => (r, r.CoverImagePath is { } path ? MediaStorage.ResolveFullPath(path) : null))
            .ToList();

        if (_recipeWidget is null)
        {
            _recipeWidget = new RecipeOfTheWeekWidget(_config);
            _recipeWidget.HideRequested += OnRecipeWidgetHidden;
            _recipeWidget.RerollRequested += OnRecipeRerollRequested;
            _recipeWidget.RecipeClicked += OpenRecipeFromWidget;
            _recipeWidget.PositionChanged += (l, t) => { _config.RecipeWidgetLeft = l; _config.RecipeWidgetTop = t; };
            _recipeWidget.PositionCommitted += (l, t) => { _config.RecipeWidgetLeft = l; _config.RecipeWidgetTop = t; _configService.Save(_config); };
            _recipeWidget.Loaded += (_, _) => PositionRecipeWidget();
        }
        _recipeWidget.ShowPicks(picks);
        if (!_recipeWidget.IsVisible) _recipeWidget.Show();
    }

    private void PositionRecipeWidget()
    {
        if (_recipeWidget is null) return;
        if (_config.RecipeWidgetLeft is { } left && _config.RecipeWidgetTop is { } top)
        {
            (_recipeWidget.Left, _recipeWidget.Top) = OnScreen(left, top, _recipeWidget);
        }
        else
        {
            // Default bottom-left, raised above the music save pill; the right edge holds the other widgets.
            _recipeWidget.Left = 24;
            _recipeWidget.Top = SystemParameters.PrimaryScreenHeight - _recipeWidget.ActualHeight - 100;
        }
    }

    private void OnRecipeWidgetHidden()
    {
        _config.ShowRecipeOfTheWeek = false;
        _configService.Save(_config);
        _trayIcon?.SetRecipeChecked(false);
    }

    private void OnRecipeWidgetToggled(bool on)
    {
        _config.ShowRecipeOfTheWeek = on;
        _configService.Save(_config);

        if (on)
        {
            ComputeWeekRecipes();
            ShowRecipeWidget();
        }
        else
        {
            _recipeWidget?.Hide();
        }
    }

    private void OnRecipeRerollRequested()
    {
        // « Autres idées »: the next pair, on this PC only, until next Monday.
        ComputeWeekRecipes();
        _config.RecipeWeekShift++;
        _configService.Save(_config);
        ComputeWeekRecipes();
        ShowRecipeWidget();
    }

    // Opens the clicked recipe in the journal, bringing the main window back if it was hidden.
    private void OpenRecipeFromWidget(int recipeId)
    {
        if (!_config.IsEnabled("Journaux.Recipes")) return;
        if (!IsVisible) ToggleVisibility();
        Activate();
        NavigateToSearchResult(new SearchResult(SearchResultKind.Recipe, "Journaux", string.Empty, string.Empty, recipeId, null, null));
    }

    // « À voir » changed (a film added, seen, removed) or ↻ / « Autre chose » moved the day's shift: the widget follows.
    private void OnFilmPicksChanged()
    {
        ComputeTodaysFilms();
        if (_filmWidget is null) return;
        if (_todaysFilmPick is null && _todaysAnimPick is null)
        {
            _filmWidget.Hide();
            return;
        }
        if (_filmWidget.IsVisible)
            _filmWidget.ShowPicks(_todaysFilmPick, ResolveCover(_todaysFilmPick), _todaysAnimPick, ResolveCover(_todaysAnimPick));
        else if (_config.ShowFilmOfTheDay) ShowFilmWidget();
    }

    // Rows changed outside « À voir »'s own buttons (a sync, the bin's « Annuler »): the widget follows only when the day's
    // picks are no longer the ones it shows, so a sync that left them alone does not redraw it.
    private void RefreshFilmWidgetIfPicksMoved()
    {
        static (int?, string?, string?) Key(AkashicRecords.Domain.WatchlistItem? i) => (i?.Id, i?.Title, i?.CoverImagePath);
        var before = (Key(_todaysFilmPick), Key(_todaysAnimPick));
        ComputeTodaysFilms();
        if (before != (Key(_todaysFilmPick), Key(_todaysAnimPick))) OnFilmPicksChanged();
    }

    // The widget's « Ouvrir dans Collections »: the main window on « À voir ».
    private void OpenWatchlistFromWidget(AkashicRecords.Domain.WatchlistItem item)
    {
        if (!_config.IsEnabled("Collections")) return;
        if (!IsVisible) ToggleVisibility();
        Activate();
        NavigateToSearchResult(new SearchResult(SearchResultKind.WatchlistItem, "Collections", item.Title, string.Empty, item.Id, null, null));
    }

    // The widget's « Vu ✓ »: filed in Collections at that tier (as the « À voir » tab does), then the next pick shows.
    private void MarkWatchedFromWidget(AkashicRecords.Domain.WatchlistItem item, AkashicRecords.Domain.Tier tier)
    {
        _watchlistRepository.MoveToCollections(item, tier);
        FilmPicks.NotifyChanged();
    }

    private void ShowFilmWidget()
    {
        if (AppPaths.InSlot) return; // nothing from a profile slot on the desktop
        if (_todaysFilmPick is null && _todaysAnimPick is null) return;

        var filmCover = ResolveCover(_todaysFilmPick);
        var animCover = ResolveCover(_todaysAnimPick);

        if (_filmWidget is null)
        {
            _filmWidget = new FilmOfTheDayWidget(_config);
            _filmWidget.HideRequested += OnFilmWidgetHidden;
            _filmWidget.PositionChanged += (l, t) => { _config.FilmWidgetLeft = l; _config.FilmWidgetTop = t; };
            _filmWidget.PositionCommitted += (l, t) => { _config.FilmWidgetLeft = l; _config.FilmWidgetTop = t; _configService.Save(_config); };
            _filmWidget.Loaded += (_, _) => PositionFilmWidget();
            _filmWidget.RerollRequested += () => { FilmPicks.Next(_config); _configService.Save(_config); };
            _filmWidget.OpenRequested += OpenWatchlistFromWidget;
            _filmWidget.WatchedRequested += MarkWatchedFromWidget;
            _filmWidget.ShowPicks(_todaysFilmPick, filmCover, _todaysAnimPick, animCover);
            _filmWidget.Show();
        }
        else
        {
            _filmWidget.ShowPicks(_todaysFilmPick, filmCover, _todaysAnimPick, animCover);
            _filmWidget.Show();
            _filmWidget.Activate();
        }
    }

    private void PositionFilmWidget()
    {
        if (_filmWidget is null) return;
        if (_config.FilmWidgetLeft is { } left && _config.FilmWidgetTop is { } top)
        {
            (_filmWidget.Left, _filmWidget.Top) = OnScreen(left, top, _filmWidget);
        }
        else
        {
            // Default bottom-right, raised above where the music player docks so they don't overlap.
            _filmWidget.Left = SystemParameters.PrimaryScreenWidth - _filmWidget.ActualWidth - 24;
            _filmWidget.Top = SystemParameters.PrimaryScreenHeight - _filmWidget.ActualHeight - 220;
        }
    }

    private void OnFilmWidgetHidden()
    {
        _config.ShowFilmOfTheDay = false;
        _configService.Save(_config);
        _trayIcon?.SetFilmChecked(false);
    }

    private void OnFilmWidgetToggled(bool on)
    {
        _config.ShowFilmOfTheDay = on;
        _configService.Save(_config);

        if (on)
        {
            ComputeTodaysFilms();
            if (_todaysFilmPick is not null || _todaysAnimPick is not null) ShowFilmWidget();
        }
        else
        {
            _filmWidget?.Hide();
        }
    }

    private IReadOnlyList<(string Title, string Text)> LoadReminderItems() =>
        _transitionRepository.GetDesktopReminders()
            .Select(t => (t.Title, t.ReminderText))
            .ToList();

    private void ShowReminderWidget(IReadOnlyList<(string Title, string Text)> items)
    {
        if (AppPaths.InSlot) return; // nothing from a profile slot on the desktop
        if (_reminderWidget is null)
        {
            _reminderWidget = new DesktopReminderWidget(_config);
            _reminderWidget.HideRequested += OnReminderWidgetHidden;
            _reminderWidget.RefreshRequested += OnReminderRefreshRequested;
            _reminderWidget.PositionChanged += (l, t) => { _config.RemindersWidgetLeft = l; _config.RemindersWidgetTop = t; };
            _reminderWidget.PositionCommitted += (l, t) => { _config.RemindersWidgetLeft = l; _config.RemindersWidgetTop = t; _configService.Save(_config); };
            _reminderWidget.Loaded += (_, _) => PositionReminderWidget();
            _reminderWidget.SetReminders(items);
            _reminderWidget.Show();
        }
        else
        {
            _reminderWidget.SetReminders(items);
            _reminderWidget.Show();
            _reminderWidget.Activate();
        }
    }

    private void PositionReminderWidget()
    {
        if (_reminderWidget is null) return;
        if (_config.RemindersWidgetLeft is { } left && _config.RemindersWidgetTop is { } top)
        {
            (_reminderWidget.Left, _reminderWidget.Top) = OnScreen(left, top, _reminderWidget);
        }
        else
        {
            // Default top-right.
            _reminderWidget.Left = SystemParameters.PrimaryScreenWidth - _reminderWidget.ActualWidth - 24;
            _reminderWidget.Top = 60;
        }
    }

    private void OnReminderWidgetHidden()
    {
        _config.ShowDesktopReminders = false;
        _configService.Save(_config);
        _trayIcon?.SetRemindersChecked(false);
    }

    private void OnReminderRefreshRequested() => _reminderWidget?.SetReminders(LoadReminderItems());

    /// <summary>A transition's « Afficher sur le bureau » was just ticked or unticked (OrganisationView): the desktop note
    /// follows at once instead of at the next start. Ticking one shows the note again even if it was closed with ✕;
    /// the last one unticked hides it.</summary>
    public void OnTransitionDesktopChanged(bool shown)
    {
        var items = LoadReminderItems();
        if (shown && !_config.ShowDesktopReminders)
        {
            _config.ShowDesktopReminders = true;
            _configService.Save(_config);
        }
        _trayIcon?.SetRemindersChecked(_config.ShowDesktopReminders && items.Count > 0);
        if (items.Count == 0) _reminderWidget?.Hide();
        else if (_config.ShowDesktopReminders) ShowReminderWidget(items);
    }

    private void OnRemindersToggled(bool on)
    {
        _config.ShowDesktopReminders = on;
        _configService.Save(_config);

        if (on) ShowReminderWidget(LoadReminderItems());
        else _reminderWidget?.Hide();
    }

    // --- Calendrier notifications (§57) ---------------------------------------
    // Startup + midnight "toast du matin" (today's agenda) plus per-kind lead-time reminders,
    // all configurable from CalendarView's ⚙ panel. The 60s check timer only runs while a
    // future reminder actually exists (§45: no idle timers when nothing can fire).

    private void BootstrapCalendarNotifications()
    {
        if (AppPaths.InSlot) return; // nothing from a profile slot on the desktop
        if (_screenshotMode) return;
        CheckCalendarReminders();
        RescheduleCalendarTimer();
    }

    // Called by CalendarView whenever an item or a lead time changes: re-check immediately
    // (a brand-new event may already be due) and re-arm the timer for the new schedule.
    public void RescheduleCalendarNotifications()
    {
        if (_screenshotMode) return;
        CheckCalendarReminders();
        RescheduleCalendarTimer();
    }

    private void CalendarTimer_OnTick(object? sender, EventArgs e) => CheckCalendarReminders();

    private void CheckCalendarReminders()
    {
        if (AppPaths.InSlot) return; // nothing from a profile slot on the desktop
        if (!_config.CalendarNotificationsEnabled)
        {
            _calendarTimer?.Stop();
            return;
        }

        var now = DateTime.Now;
        var changed = false;

        // Morning toast: on first check of a new day (covers both startup and a midnight
        // rollover while the app keeps running), at most once per calendar day.
        if (now.Date != _lastCalendarCheck.Date)
        {
            _lastCalendarCheck = now;
            if (_config.CalendarDailyToastEnabled && _config.CalendarDailyToastDate?.Date != now.Date)
            {
                _config.CalendarDailyToastDate = now;
                changed = true;
                var todays = _calendarService.GetRange(now.Date, now.Date);
                if (todays.Count > 0) ShowCalendarToast("Aujourd'hui", todays, 0);
            }
        }

        var due = new List<AkashicRecords.Domain.AgendaItem>();
        foreach (var item in _calendarService.GetRange(now.Date, now.Date.AddDays(35)))
        foreach (var (when, n) in ReminderFireTimes(item).Select((w, i) => (w, i)))
        {
            var key = item.NotifiedKey(when);
            if (_config.CalendarNotifiedKeys.Contains(key)) continue;
            // NotificationKey: what was stored before the reminder time became part of the key. It stands for the
            // first reminder only (as on the phone), so an upgrade never re-announces what already went out.
            if (n == 0 && _config.CalendarNotifiedKeys.Contains(item.NotificationKey)) continue;
            if (when > now) continue;

            // Already surfaced by today's morning toast AND due before that toast showed: the
            // morning card covered it. A reminder whose lead moment is later in the day (e.g. the
            // 18h ping for a 20h sortie, after an 8h morning toast) still fires at its own time.
            if (_config.CalendarDailyToastEnabled && item.Date.Date == now.Date
                && _config.CalendarDailyToastDate is { } toastAt && toastAt.Date == now.Date
                && when <= toastAt) continue;

            // Long-past (app launched hours late): mark notified quietly — not a "reminder" anymore.
            if (when < now.AddHours(-3))
            {
                _config.CalendarNotifiedKeys.Add(key);
                changed = true;
                continue;
            }

            if (!due.Contains(item)) due.Add(item);
            _config.CalendarNotifiedKeys.Add(key);
            changed = true;
        }

        if (PruneNotifiedKeys()) changed = true;
        if (changed) _configService.Save(_config);

        if (due.Count > 0)
            ShowCalendarToast("Rappel", due.OrderBy(i => i.Date).ThenBy(i => i.Hour ?? -1).ToList(), 60);
    }

    // When a reminder should pop: lead minutes back from the item's reference moment — its clock
    // time when timed, 09:00 on the day otherwise. -1 lead (per kind) disables that kind.
    private DateTime? ReminderFireTime(AkashicRecords.Domain.AgendaItem item)
    {
        var lead = item.Source switch
        {
            AkashicRecords.Domain.AgendaSource.Birthday => _config.CalendarBirthdayLeadMinutes,
            AkashicRecords.Domain.AgendaSource.Deadline => _config.CalendarDeadlineLeadMinutes,
            AkashicRecords.Domain.AgendaSource.Event => item.EventKind switch
            {
                AkashicRecords.Domain.CalendarEventKind.Sortie => _config.CalendarLeadMinutesSortie,
                AkashicRecords.Domain.CalendarEventKind.Plan => _config.CalendarLeadMinutesPlan,
                AkashicRecords.Domain.CalendarEventKind.Voyage => _config.CalendarLeadMinutesVoyage,
                AkashicRecords.Domain.CalendarEventKind.Rendezvous => _config.CalendarLeadMinutesRendezvous,
                _ => _config.CalendarLeadMinutesAutre,
            },
            _ => -1,
        };
        if (lead < 0) return null;

        var reference = item.Hour is int h
            ? item.Date.Date.AddHours(h).AddMinutes(item.Minute ?? 0)
            : item.Date.Date.AddHours(9);
        return reference.AddMinutes(-lead);
    }

    // A timed event announced a day or more ahead (a trip, a week before) reminds once more this close to its hour.
    private const int NearLeadMinutes = 60;

    // Every moment an item reminds at (as the phone): ReminderFireTime, and for a timed event whose reminder comes a
    // day or more ahead, once more an hour before it starts — "Voyage, dans une semaine" says nothing on the day.
    private List<DateTime> ReminderFireTimes(AkashicRecords.Domain.AgendaItem item)
    {
        if (item.IsSpanContinuation) return []; // a multi-day event pings once, on its first day
        if (ReminderFireTime(item) is not { } first) return [];
        if (item.Source != AkashicRecords.Domain.AgendaSource.Event || item.Hour is not int h) return [first];
        var start = item.Date.Date.AddHours(h).AddMinutes(item.Minute ?? 0);
        return first <= start.AddDays(-1) ? [first, start.AddMinutes(-NearLeadMinutes)] : [first];
    }

    // Drop keys older than two days so the persisted list can't grow forever.
    private bool PruneNotifiedKeys()
    {
        var cutoff = DateTime.Today.AddDays(-2);
        return _config.CalendarNotifiedKeys.RemoveAll(key =>
        {
            var idx = key.LastIndexOf(':');
            return idx < 0
                   || !DateTime.TryParseExact(key[(idx + 1)..], "yyyy-MM-dd",
                       System.Globalization.CultureInfo.InvariantCulture,
                       System.Globalization.DateTimeStyles.None, out var date)
                   || date < cutoff;
        }) > 0;
    }

    private void RescheduleCalendarTimer()
    {
        if (AppPaths.InSlot) return; // nothing from a profile slot on the desktop
        if (!_config.CalendarNotificationsEnabled)
        {
            _calendarTimer?.Stop();
            return;
        }

        var now = DateTime.Now;
        var anyFuture = _calendarService.GetRange(now.Date, now.Date.AddDays(35))
            .Any(item => ReminderFireTimes(item)
                .Any(when => when > now && !_config.CalendarNotifiedKeys.Contains(item.NotifiedKey(when))));

        if (!anyFuture)
        {
            _calendarTimer?.Stop();
            return;
        }

        _calendarTimer ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(60) };
        _calendarTimer.Tick -= CalendarTimer_OnTick;
        _calendarTimer.Tick += CalendarTimer_OnTick;
        _calendarTimer.Start();
    }

    private void ShowCalendarToast(string header, IReadOnlyList<AkashicRecords.Domain.AgendaItem> items, int autoCloseSeconds)
    {
        _calendarToast ??= new CalendarToast(_config);
        _calendarToast.ItemClicked -= OnCalendarToastItemClicked;
        _calendarToast.ItemClicked += OnCalendarToastItemClicked;

        var lines = items.Select(i => new CalendarToast.ToastLine(
            CalendarView.ColorFor(i),
            i.TimeText,
            i.Title,
            i.Subtitle,
            i.NotificationKey)).ToList();

        _calendarToast.SetItems(header, lines, autoCloseSeconds);
        if (!_calendarToast.IsVisible) _calendarToast.Show();
        _calendarToast.UpdateLayout();
        // Bottom-right, raised above where the film widget docks so the two never overlap.
        _calendarToast.Left = SystemParameters.PrimaryScreenWidth - _calendarToast.ActualWidth - 24;
        _calendarToast.Top = SystemParameters.PrimaryScreenHeight - _calendarToast.ActualHeight - 360;
        // Not activated: a reminder that pops while the user types elsewhere must not take the keyboard.
    }

    // Clicking a toast row deep-links into the calendar section, bringing the main window back if hidden.
    private void OnCalendarToastItemClicked(string key)
    {
        if (!_config.IsEnabled("Calendrier")) return;
        if (!IsVisible) ToggleVisibility();
        Activate();
        OpenSection("Calendrier");
    }

    private System.Windows.Controls.Primitives.ToggleButton[] NavButtons =>
        new System.Windows.Controls.Primitives.ToggleButton[] { OrganisationNav, JournauxNav, ArtNav, CollectionsNav, ArchivesNav, BudgetNav, JeuxNav, CalendarNav };

    private System.Windows.Controls.Primitives.ToggleButton? NavButtonFor(string section) => section switch
    {
        "Organisation" => OrganisationNav,
        "Journaux" => JournauxNav,
        "Art" => ArtNav,
        "Collections" => CollectionsNav,
        "Archives" => ArchivesNav,
        "Budget" => BudgetNav,
        "Jeux" => JeuxNav,
        "Calendrier" => CalendarNav,
        _ => null
    };

    // Opens a section from code (search result, toast, widget): its header button is the only one left
    // checked, whichever section was open before.
    private bool OpenSection(string section)
    {
        if (NavButtonFor(section) is not { } nav) return false;
        if (_activeSection != section && !MayLeaveLookSection()) return false;
        foreach (var button in NavButtons) button.IsChecked = button == nav;
        if (_activeSection != section)
        {
            _activeSection = section;
            UpdateSectionContent();
            FollowLookSection();
        }
        return true;
    }

    // Reserves the header's strip of screen space so maximized/snapped windows leave it free.
    private void DockHeaderToScreenEdge()
    {
        var (left, top, right, bottom) = HeaderScreenBounds();
        _screenEdgeDock?.DockTop(left, top, right, bottom);
    }

    // Single source of truth for where the header actually renders on screen (physical
    // pixels via PointToScreen), shared by hit-testing and the appbar reservation so
    // the two can never drift apart.
    private (int Left, int Top, int Right, int Bottom) HeaderScreenBounds()
    {
        var topLeft = HeaderBar.PointToScreen(new Point(0, 0));
        var bottomRight = HeaderBar.PointToScreen(new Point(HeaderBar.ActualWidth, HeaderBar.ActualHeight));
        return ((int)Math.Round(topLeft.X), (int)Math.Round(topLeft.Y), (int)Math.Round(bottomRight.X), (int)Math.Round(bottomRight.Y));
    }

    private void ToggleVisibility()
    {
        if (IsVisible)
        {
            var (left, top, right, _) = HeaderScreenBounds();
            _screenEdgeDock?.ReleaseSpace(left, top, right);
            PersistSectionState();
            Hide();
        }
        else
        {
            Show();
            Activate();
            DockHeaderToScreenEdge();
            // Nothing open: the shortcut that brings the app back leaves the caret in the search box,
            // ready to type. With a section open, the focus stays where it was in it.
            if (_activeSection is null) SearchBox.Focus();
        }
    }

    // "Outils ▾": the tools that open in their own window, under the button.
    private void ToolsButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (ToolsButton.ContextMenu is not { } menu) return;
        menu.PlacementTarget = ToolsButton;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void ToolsDownloads_OnClick(object sender, RoutedEventArgs e) => ToggleDownloader();
    private void ToolsUpscale_OnClick(object sender, RoutedEventArgs e) => ShowUpscale();
    private void ToolsServer_OnClick(object sender, RoutedEventArgs e) { ShowServer(); _ = _server!.ShowLocalAsync(false); }
    private void ToolsDisks_OnClick(object sender, RoutedEventArgs e) { ShowServer(); _ = _server!.ShowLocalAsync(true); }
    private void ToolsRecycleBin_OnClick(object sender, RoutedEventArgs e) => Views.RecycleBinWindow.Open(this);

    // « Corbeille Akashic »: the deleted items, kept 30 days (also in a profile slot: its own bin).
    private void ToolsAkashicBin_OnClick(object sender, RoutedEventArgs e) => Views.AkashicBinWindow.Open(this);

    // Toggles the floating music player. It's a separate top-level window so it keeps
    // playing while the main window is hidden; created lazily on first click.
    private void MusicButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_musicPlayer is null)
        {
            _musicPlayer = CreateMusicPlayer();
            _musicPlayer.Show();
            return;
        }

        if (_musicPlayer.IsVisible)
        {
            _musicPlayer.Hide();
        }
        else
        {
            _musicPlayer.Show();
            _musicPlayer.Activate();
        }
    }

    // Positioned bottom-right of the primary screen once it has measured itself.
    private MusicPlayerWindow CreateMusicPlayer()
    {
        var player = new MusicPlayerWindow(_config);
        player.Loaded += (_, _) =>
        {
            player.Left = SystemParameters.PrimaryScreenWidth - player.ActualWidth - 24;
            player.Top = SystemParameters.PrimaryScreenHeight - player.ActualHeight - 24;
        };
        player.NowPlayingChanged += UpdateSaveWidget;
        player.DownloadQueued += () => _downloaderWindow?.Reload();
        return player;
    }

    // The floating save pill follows the player's current entry, whether the player is shown or not.
    private void UpdateSaveWidget()
    {
        if (AppPaths.InSlot) return; // nothing from a profile slot on the desktop
        var state = _musicPlayer?.SaveableState;
        if (!_config.ShowMusicSaveWidget || state is null)
        {
            _saveWidget?.Hide();
            return;
        }

        if (_saveWidget is null)
        {
            _saveWidget = new MusicSaveWidget(_config);
            _saveWidget.SaveRequested += () => _musicPlayer?.SaveCurrent();
            _saveWidget.PositionCommitted += (l, t) =>
            {
                _config.MusicSaveWidgetLeft = l;
                _config.MusicSaveWidgetTop = t;
                _configService.Save(_config);
            };
            _saveWidget.Loaded += (_, _) => PositionSaveWidget();
        }
        _saveWidget.Render(state.Value);
        if (!_saveWidget.IsVisible) _saveWidget.Show();
    }

    private void PositionSaveWidget()
    {
        if (_saveWidget is null) return;
        if (_config.MusicSaveWidgetLeft is { } left && _config.MusicSaveWidgetTop is { } top)
        {
            (_saveWidget.Left, _saveWidget.Top) = OnScreen(left, top, _saveWidget);
            return;
        }
        // Default: bottom-left corner of the primary screen.
        _saveWidget.Left = 24;
        _saveWidget.Top = SystemParameters.PrimaryScreenHeight - _saveWidget.ActualHeight - 24;
    }

    private static readonly System.Windows.Media.Brush SyncAttentionBrush = MakeFrozen(0xFF, 0xB0, 0x7F);

    private static System.Windows.Media.Brush MakeFrozen(byte r, byte g, byte b)
    {
        var brush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    // The header's sync line: hidden when not paired, muted when all is well, warm when something waits for the user.
    private void UpdateSyncLine()
    {
        if (Sync.SyncService.Instance.Line is not { } line)
        {
            SyncLine.Visibility = Visibility.Collapsed;
            return;
        }
        SyncLine.Visibility = Visibility.Visible;
        SyncLineText.Text = line.Text;
        SyncLineText.Foreground = line.Attention ? SyncAttentionBrush : (System.Windows.Media.Brush)FindResource("TextMutedBrush");
        SyncLine.ToolTip = line.Tip;
    }

    // A click on the sync line: the settings, at the synchronisation block (the profile's own block in a slot).
    private void SyncLine_OnClick(object sender, RoutedEventArgs e)
    {
        if (_settingsView is null || !_settingsView.IsVisible) SettingsButton_OnClick(sender, e);
        _settingsView?.Activate();
        _settingsView?.ShowSync();
    }

    // Toggles the settings window (created lazily). Separate top-level window so it survives
    // the main window hiding; closed only on real app exit.
    private void SettingsButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_settingsView is null)
        {
            _settingsView = new Views.SettingsView(_config, _configService);
            _settingsView.MusicSaveWidgetToggled += _ => UpdateSaveWidget();
            _settingsView.ModulesChanged += OnModulesChanged;
            _settingsView.AppStyleChanged += () =>
            {
                if (SectionContent.Content is Themes.IStyledSection styled) styled.ApplyAppStyle();
                _musicPlayer?.ApplyAppStyle();
                UpdateSectionBackdrop();
                ApplyNavIcons();
                ApplyWidgetStyle(); // « Thème » also colours the Nouveau widgets
            };
            _settingsView.WidgetStyleChanged += ApplyWidgetStyle;
            _settingsView.LookHeaderIconsChanged += ApplyNavIcons;
            _settingsView.LookEditRequested += () =>
            {
                _settingsView?.Hide();
                OpenLookEditor();
            };
            _settingsView.ProfileSlotRequested += RestartInto;
            _settingsView.RestartRequested += () => RestartInto(null);
            _settingsView.Show();
            return;
        }

        if (_settingsView.IsVisible)
        {
            _settingsView.Hide();
        }
        else
        {
            _settingsView.Show();
            _settingsView.Activate();
        }
    }

    // --- Modules switched on/off in the settings (see Modules.Catalog) -------------------------

    // Header entries follow the module settings: a section that is off (or whose sub-tabs are all off)
    // loses its button, so the header only lists what this device actually uses.
    private void ApplyModuleVisibility()
    {
        foreach (var (button, key) in new (FrameworkElement, string)[]
                 {
                     (OrganisationNav, "Organisation"), (JournauxNav, "Journaux"), (ArtNav, "Art"), (CollectionsNav, "Collections"),
                     (ArchivesNav, "Archives"), (BudgetNav, "Budget"), (CalendarNav, "Calendrier"), (MusicButton, "Musique"),
                 })
        {
            button.Visibility = _config.IsEnabled(key) ? Visibility.Visible : Visibility.Collapsed;
        }
        // The split of Journaux: each of its two buttons shows while one of its own tabs is on.
        JournauxNav.Visibility = _config.IsEnabled("Journaux", "Personal") || _config.IsEnabled("Journaux", "Recipes") || _config.IsEnabled("Journaux", "Notes") ? Visibility.Visible : Visibility.Collapsed;
        ArtNav.Visibility = Views.JournauxView.ArtTabs.Any(t => _config.IsEnabled("Art", t)) ? Visibility.Visible : Visibility.Collapsed;
        // « Jeux »: only in a profile slot, whatever the module switches say (the PC has no other game).
        JeuxNav.Visibility = AppPaths.InSlot ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnModulesChanged()
    {
        ApplyModuleVisibility();
        // The recipe widget follows the recipe journal: off with it, back with it.
        ComputeWeekRecipes();
        if (_config.ShowRecipeOfTheWeek) ShowRecipeWidget();
        if (_activeSection is null) return;

        if (_activeSection != "Jeux" && !_config.IsEnabled(_activeSection))
        {
            // The open section was just switched off: close it, as Escape would.
            foreach (var button in new[] { OrganisationNav, JournauxNav, ArtNav, CollectionsNav, ArchivesNav, BudgetNav, JeuxNav, CalendarNav })
            {
                button.IsChecked = false;
            }
            _activeSection = null;
        }

        // Rebuilt so its sub-tabs follow the new settings (each view hides its switched-off tabs on load).
        UpdateSectionContent();
    }

    // The module a search hit belongs to, so hits from switched-off modules never show up.
    private static string ModuleKeyFor(SearchResult result) => result.Kind switch
    {
        SearchResultKind.Artwork or SearchResultKind.Observation when result.Category is int category
            => $"Collections.{(AkashicRecords.Domain.ArtworkCategory)category}",
        SearchResultKind.Artwork or SearchResultKind.Observation => "Collections",
        SearchResultKind.ArtisticProject => "Art.Artistic",
        SearchResultKind.JournalEntry => "Journaux.Personal",
        SearchResultKind.Recipe => "Journaux.Recipes",
        SearchResultKind.Poem => "Art.Poetry",
        SearchResultKind.Photo => "Archives.Photos",
        SearchResultKind.PersonalProject => "Organisation.Projets",
        SearchResultKind.Transition => "Organisation.Transitions",
        SearchResultKind.MusicTrack => "Musique",
        SearchResultKind.BudgetTransaction => "Budget.Transactions",
        SearchResultKind.RefImage => "Art.References",
        SearchResultKind.QuickNote => "Journaux.Notes",
        SearchResultKind.WatchlistItem => "Collections.Watchlist",
        SearchResultKind.WishItem => "Collections." + (result.Category switch { 1 => "ToPlay", 2 => "ToBuy", _ => "ToRead" }),
        SearchResultKind.Inspiration => "Art.Inspirations",
        SearchResultKind.CalendarEvent or SearchResultKind.Birthday or SearchResultKind.Contact => "Calendrier",
        _ => result.Section,
    };

    // The hub's state (disk, backup, devices); created on first use, then hidden and shown again.
    private void ShowServer()
    {
        _server ??= new ServerWindow();
        _server.Show();
        if (_server.WindowState == WindowState.Minimized) _server.WindowState = WindowState.Normal;
        _server.Activate();
    }

    // The image upscaler (shared computing through the hub); created on first use, then hidden and shown again.
    private void ShowUpscale()
    {
        _upscale ??= new UpscaleWindow();
        _upscale.Show();
        if (_upscale.WindowState == WindowState.Minimized) _upscale.WindowState = WindowState.Normal;
        _upscale.Activate();
    }

    // Toggles the downloader queue window (queue-only utility; created lazily). Separate top-level
    // window so it survives the main window hiding; closed only on real app exit.
    private void ToggleDownloader()
    {
        // Paired with the hub: the board it keeps for every device (the hub downloads).
        if (AkashicRecords.App.Sync.SyncService.Instance.Settings.IsPaired)
        {
            if (_hubDownloads is null)
            {
                _hubDownloads = new HubDownloadsWindow();
                _hubDownloads.LibraryChanged += () => _musicPlayer?.ReloadLibrary();
                _hubDownloads.Loaded += (_, _) =>
                {
                    _hubDownloads.Left = Math.Max(0, SystemParameters.WorkArea.Right - _hubDownloads.ActualWidth - 24);
                    _hubDownloads.Top = 80;
                };
            }
            if (_hubDownloads.IsVisible) _hubDownloads.Hide();
            else { _hubDownloads.Show(); _hubDownloads.Activate(); }
            return;
        }

        if (_downloaderWindow is null)
        {
            _downloaderWindow = new DownloaderWindow(_config, _configService);
            _downloaderWindow.LibraryChanged += () => _musicPlayer?.ReloadLibrary();
            _downloaderWindow.Loaded += (_, _) =>
            {
                _downloaderWindow.Left = SystemParameters.PrimaryScreenWidth - _downloaderWindow.ActualWidth - 24;
                _downloaderWindow.Top = 80;
            };
            _downloaderWindow.Show();
            return;
        }

        if (_downloaderWindow.IsVisible)
        {
            _downloaderWindow.Hide();
        }
        else
        {
            _downloaderWindow.Show();
            _downloaderWindow.Activate();
        }
    }

    private void NavButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton clicked || clicked.Tag is not string sectionName) return;
        if (!MayLeaveLookSection())
        {
            clicked.IsChecked = _activeSection == sectionName;
            return;
        }
        foreach (var button in new[] { OrganisationNav, JournauxNav, ArtNav, CollectionsNav, ArchivesNav, BudgetNav, JeuxNav, CalendarNav })
        {
            if (button != clicked) button.IsChecked = false;
        }

        _activeSection = clicked.IsChecked == true ? sectionName : null;
        UpdateSectionContent();
        FollowLookSection();
    }

    // --- Global search (§48/§51) ---------------------------------------------

    private void SearchBox_OnTextChanged(object sender, TextChangedEventArgs e)
    {
        SearchPlaceholder.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

        _searchDebounce.Stop();
        if (SearchBox.Text.Trim().Length == 0)
        {
            CloseSearchPopup();
            return;
        }
        _searchDebounce.Start();
    }

    private void SearchDebounce_OnTick(object? sender, EventArgs e)
    {
        _searchDebounce.Stop();
        RunSearch();
    }

    private void RunSearch()
    {
        var query = SearchBox.Text.Trim();
        if (query.Length == 0)
        {
            CloseSearchPopup();
            return;
        }

        var results = _searchService.Search(query).Where(r => _config.IsEnabled(ModuleKeyFor(r))).ToList();
        SearchResultsList.ItemsSource = results;
        SearchResultsList.Visibility = results.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        NoResultsText.Visibility = results.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        SearchPopup.IsOpen = true;
    }

    private void CloseSearchPopup()
    {
        _searchDebounce.Stop();
        SearchPopup.IsOpen = false;
    }

    private void SearchBox_OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape when SearchPopup.IsOpen:
                CloseSearchPopup();
                e.Handled = true; // don't let Escape bubble up and close the open section
                break;
            case Key.Down when SearchPopup.IsOpen && SearchResultsList.Items.Count > 0:
                SearchResultsList.SelectedIndex = 0;
                (SearchResultsList.ItemContainerGenerator.ContainerFromIndex(0) as ListBoxItem)?.Focus();
                e.Handled = true;
                break;
            case Key.Enter when SearchPopup.IsOpen:
                var target = SearchResultsList.SelectedItem as SearchResult
                             ?? SearchResultsList.Items.OfType<SearchResult>().FirstOrDefault();
                if (target is not null) ActivateSearchResult(target);
                e.Handled = true;
                break;
        }
    }

    private void SearchResultsList_OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && SearchResultsList.SelectedItem is SearchResult result)
        {
            ActivateSearchResult(result);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            CloseSearchPopup();
            SearchBox.Focus();
            e.Handled = true;
        }
    }

    private void SearchResultsList_OnMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (SearchResultsList.SelectedItem is SearchResult result) ActivateSearchResult(result);
    }

    private void ActivateSearchResult(SearchResult result)
    {
        CloseSearchPopup();
        SearchBox.Text = string.Empty;
        NavigateToSearchResult(result);
    }

    // Maps a result's Section to the nav toggle + active section, (re)creates the view, and forwards
    // the deep-link to it. Music results just surface the floating player (and start the track).
    public void NavigateToSearchResult(SearchResult result)
    {
        if (result.Section == "Musique")
        {
            ShowMusicPlayerForTrack(result.PrimaryId);
            return;
        }

        // Poems, the artistic archive and references live in "Art" since Journaux was split.
        var section = result.Section == "Journaux" && result.Kind is SearchResultKind.Poem or SearchResultKind.ArtisticProject or SearchResultKind.RefImage or SearchResultKind.Inspiration ? "Art" : result.Section;
        if (!OpenSection(section)) return;

        // The freshly-created view isn't loaded yet: it stores the target and applies it on Loaded.
        if (SectionContent.Content is ISearchNavigable navigable)
        {
            navigable.NavigateToSearchResult(result);
        }
    }

    private void ShowMusicPlayerForTrack(int trackId)
    {
        if (_musicPlayer is null)
        {
            _musicPlayer = CreateMusicPlayer();
            _musicPlayer.Loaded += (_, _) => _musicPlayer.PlayTrackById(trackId);
            _musicPlayer.Show();
            return;
        }

        if (!_musicPlayer.IsVisible) _musicPlayer.Show();
        _musicPlayer.Activate();
        _musicPlayer.PlayTrackById(trackId);
    }

    // Closes whichever section is open (Organisation/Journaux/Collections/Archives), leaving just the header bar.
    // Bubbling KeyDown (not tunneling) so a section's own overlay/dialog gets first chance to handle Escape.
    private void MainWindow_OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _lookEditor is not null)
        {
            CloseLookEditor();
            e.Handled = true;
            return;
        }
        if (e.Key != Key.Escape || _activeSection is null) return;

        foreach (var button in new[] { OrganisationNav, JournauxNav, ArtNav, CollectionsNav, ArchivesNav, BudgetNav, JeuxNav, CalendarNav })
        {
            button.IsChecked = false;
        }

        _activeSection = null;
        // The snapshot was taken on the tunneling pass (MainWindow_OnEscapeSnapshot), before the section's
        // own Escape handler stepped back a level (e.g. poem page → book): capturing again now would
        // remember that intermediate screen instead of the one the user actually left.
        UpdateSectionContent(captureOutgoing: false);
        e.Handled = true;
    }

    // Tunneling pass of Escape: records the screen as the user sees it, before any section handler
    // reacts to the key. If a section handler swallows the key (closing an overlay), it re-points its
    // own state right after, so this snapshot never outlives the screen it describes.
    private void MainWindow_OnEscapeSnapshot(object sender, KeyEventArgs e)
    {
        if (HandleShortcut(e)) return;
        if (e.Key != Key.Escape || _activeSection is null || _screenshotMode) return;
        if (SectionContent.Content is IRemembersViewState view) view.CaptureViewState();
    }

    // Ctrl+K: the search box. Ctrl+1 … Ctrl+6: the sections, in the order of the header and counting
    // only those this device shows (a module switched off takes no number).
    private bool HandleShortcut(KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Control) return false;

        if (e.Key == Key.K)
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
            e.Handled = true;
            return true;
        }

        var number = e.Key is >= Key.D1 and <= Key.D6 ? e.Key - Key.D1
            : e.Key is >= Key.NumPad1 and <= Key.NumPad6 ? e.Key - Key.NumPad1
            : -1;
        if (number < 0) return false;

        var shown = NavButtons.Where(button => button.Visibility == Visibility.Visible).ToList();
        if (number >= shown.Count || shown[number].Tag is not string section) return false;
        OpenSection(section);
        e.Handled = true;
        return true;
    }

    // Common "reopen where I left off" rule (see IRemembersViewState): the outgoing view records the
    // sub-tab + item it is showing, then the config hits the disk, so the next visit (or the next launch)
    // lands on the same screen. Skipped for headless captures, which must never rewrite the user's config.
    private void PersistSectionState(bool captureOutgoing = true)
    {
        if (_screenshotMode) return;
        if (captureOutgoing && SectionContent.Content is IRemembersViewState view) view.CaptureViewState();
        _configService.Save(_config);
    }

    private void UpdateSectionContent(bool captureOutgoing = true)
    {
        PersistSectionState(captureOutgoing);

        SectionContent.Content = _activeSection switch
        {
            "Organisation" => new OrganisationView(_config),
            "Journaux" => new JournauxView(_config),
            "Art" => new JournauxView(_config, art: true),
            "Collections" => new CollectionsView(_config),
            "Archives" => new ArchivesView(_config),
            "Budget" => new BudgetView(_config),
            "Jeux" when AppPaths.InSlot => new LadderView(_config),
            "Calendrier" => new CalendarView(_config, RescheduleCalendarNotifications),
            _ => null
        };

        UpdateSectionBackdrop();
        if (SectionContent.Content is FrameworkElement content)
        {
            if (content.IsLoaded) ApplyHeaderLook();
            else content.Loaded += (_, _) =>
            {
                if (ReferenceEquals(SectionContent.Content, content)) ApplyHeaderLook();
            };
        }

        if (_activeSection is not null)
        {
            _config.LastActiveSection = _activeSection;
        }
    }

    // Only paint/block the backdrop when a section is actually open, and not under a redesigned screen that paints its
    // own translucent page (« Style de l'app » = Nouveau, see IStyledSection.OwnsPage).
    private void UpdateSectionBackdrop()
    {
        SectionBackdrop.Background = _activeSection is null || SectionContent.Content is Themes.IStyledSection { OwnsPage: true }
            ? System.Windows.Media.Brushes.Transparent
            : new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(0xEE, 0x1A, 0x1A, 0x2E));
        ApplyHeaderLook();
    }

    private void ApplyHeaderLook()
    {
        _defaultHeaderBackground ??= HeaderBar.Background;
        _defaultHeaderBorderBrush ??= HeaderBar.BorderBrush;

        var scope = Themes.SectionStyler.FindLookScope(SectionContent.Content as DependencyObject);
        if (!Themes.RedesignTheme.IsNew(_config) ||
            !Enum.TryParse<Themes.RedesignTheme.Section>(scope, out var section))
        {
            HeaderBar.Background = _defaultHeaderBackground;
            HeaderBar.BorderBrush = _defaultHeaderBorderBrush;
            return;
        }

        var tokens = Themes.RedesignTheme.Create(section, Themes.RedesignTheme.IsDark(_config));
        if (tokens["Rd.Accent"] is not System.Windows.Media.SolidColorBrush accent ||
            _defaultHeaderBackground is not System.Windows.Media.SolidColorBrush background ||
            _defaultHeaderBorderBrush is not System.Windows.Media.SolidColorBrush border)
            throw new InvalidOperationException("The redesigned header requires solid accent and default brushes.");

        // Keep the existing dark chrome for contrast; the active section contributes its accent, not page opacity.
        HeaderBar.Background = new System.Windows.Media.SolidColorBrush(BlendHeaderColor(background.Color, accent.Color, 0.16));
        HeaderBar.BorderBrush = new System.Windows.Media.SolidColorBrush(
            System.Windows.Media.Color.FromArgb(border.Color.A, accent.Color.R, accent.Color.G, accent.Color.B));
    }

    private static System.Windows.Media.Color BlendHeaderColor(
        System.Windows.Media.Color background,
        System.Windows.Media.Color accent,
        double amount)
    {
        static byte Mix(byte from, byte to, double amount) => (byte)Math.Round(from + (to - from) * amount);
        return System.Windows.Media.Color.FromArgb(
            background.A,
            Mix(background.R, accent.R, amount),
            Mix(background.G, accent.G, amount),
            Mix(background.B, accent.B, amount));
    }

    // Headless capture: opens the named section and, if a sub-tab is given, selects it so the
    // rendered view is the real one (see App --screenshot). Runs without the tray/hotkey integration.
    public void OpenSectionForScreenshot(string section, string? subTab)
    {
        // Poems, the artistic archive and references moved from Quotidien to « Art »: a « Journaux:Poetry… » target
        // opens them there, as the app does, instead of under the Quotidien tabs.
        if (section == "Journaux" && Views.JournauxView.IsArtTab(subTab?.Split(':')[0])) section = "Art";

        var nav = section switch
        {
            "Organisation" => OrganisationNav,
            "Journaux" => JournauxNav,
            "Art" => ArtNav,
            "Collections" => CollectionsNav,
            "Archives" => ArchivesNav,
            "Budget" => BudgetNav,
            "Jeux" => JeuxNav,
            "Calendrier" => CalendarNav,
            _ => null
        };
        if (nav is null) return;

        nav.IsChecked = true;
        _activeSection = section;

        // Tell the view it's being created for a headless capture so it doesn't reopen a
        // persisted fiche over the screenshot view (RestoreActiveItem runs on Loaded, before
        // ShowTabForScreenshot is called below).
        if (SectionContent.Content is CollectionsView collView)
        {
            collView.ScreenshotMode = true;
        }

        UpdateSectionContent();

        if (subTab is { } tab)
        {
            // Views that expose a sub-tab capture path use it directly. The view isn't Loaded yet,
            // so it stores the request and applies it on Loaded.
            switch (SectionContent.Content)
            {
                case OrganisationView org when tab is "Projets" or "Transitions":
                    org.ShowTabForScreenshot(tab);
                    break;
                case ArchivesView arch when tab is "Documents":
                    arch.ShowDocumentsForScreenshot();
                    break;
                case ArchivesView arch when tab is "Viewer" or "ViewerSaved" or "Select" or "AlbumMenu" or "AlbumsRanges" or "AlbumDelete":
                    arch.ShowPhotosForScreenshot(tab);
                    break;
                case JournauxView jour when tab is "Personal" or "Recipes" or "Notes" or "Poetry" or "Artistic" or "References" or "Inspirations":
                    jour.ShowTabForScreenshot(tab);
                    break;
                case CollectionsView coll when tab is "Film" or "FilmAnimation" or "TvSeries" or "Anime" or "Livre" or "VideoGame" or "Watchlist" or "ToRead" or "ToPlay" or "ToBuy":
                    coll.ShowTabForScreenshot(tab);
                    break;
                case BudgetView bud when tab is "Overview" or "Transactions" or "Plans" or "AutoFile":
                    bud.ShowTabForScreenshot(tab);
                    break;
                case CalendarView cal when tab is "Event" or "Settings" or "Edit" or "Picker" or "Hover" or "Month" or "Day":
                    cal.ShowPaneForScreenshot(tab);
                    break;
                case JournauxView jour when tab == "Artistic:Fil":
                    // The project's Fil, the other face of the board.
                    jour.ShowTabForScreenshot("Artistic");
                    jour.ShowFilForScreenshot();
                    break;
                case JournauxView jour when tab == "Notes:Open":
                    // The open note beside the board (Nouveau) / in the editor (Classique).
                    jour.ShowTabForScreenshot("Notes");
                    jour.NotesPane.OpenFirstForScreenshot();
                    break;
                case JournauxView jour when tab == "Recipes:Scaled":
                    // A recipe that gives its portions, the − N pers. + stepper moved up (quantities rescaled).
                    jour.ShowTabForScreenshot("Recipes");
                    jour.ShowScaledRecipeForScreenshot();
                    break;
                case JournauxView jour when tab == "Recipes:Edit":
                    // The recipe form behind « Modifier » (Nouveau style; Classique always shows it).
                    jour.ShowTabForScreenshot("Recipes");
                    jour.ShowRecipeFormForScreenshot();
                    break;
                case JournauxView jour when tab.StartsWith("References:Sketch"):
                    // « Séance de croquis »: `References:Sketch` (the choices), `:SketchPast`, `:SketchEnd` (the latest session),
                    // `:SketchLive` (its own window; nothing is written).
                    jour.ShowTabForScreenshot("References");
                    jour.ReferencesPane.ShowSketchForScreenshot(tab["References:Sketch".Length..]);
                    break;
                case JournauxView jour when tab.StartsWith("Poetry:"):
                    // Reaches the two poetry sub-panes the plain "Poetry" capture cannot: the opened
                    // book and the poem page (see JournauxView.ShowPoetryPaneForScreenshot).
                    jour.ShowTabForScreenshot("Poetry");
                    jour.ShowPoetryPaneForScreenshot(tab["Poetry:".Length..]);
                    break;
            }
        }
    }

    // Headless capture of the calendar link picker: the popup renders in a detached visual tree,
    // so App.RunScreenshot grabs this element instead of the window content (see App.xaml.cs).
    public FrameworkElement? CalendarPickerElementForScreenshot() =>
        SectionContent.Content is CalendarView cal ? cal.PickerElementForScreenshot() : null;

    // Headless capture of the global search: runs the query and returns the popup's card (its own visual tree).
    public FrameworkElement SearchPopupForScreenshot(string query)
    {
        SearchBox.Text = query;
        RunSearch();
        return (FrameworkElement)SearchPopup.Child;
    }

    // Same trick for the link hover-preview card (see CalendarView.PreviewCardForScreenshot).
    public FrameworkElement? CalendarPreviewCardForScreenshot() =>
        SectionContent.Content is CalendarView cal ? cal.PreviewCardForScreenshot() : null;

    // Another data root (a profile slot, or the default one when null): the next process starts, this one exits.
    private void RestartInto(AkashicRecords.Infrastructure.Storage.ProfileSlotKey? key)
    {
        if (_isExiting) return;
        try { ProfileSlotSession.Launch(key); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or System.IO.IOException or InvalidOperationException) { return; }
        ExitApplication();
    }

    private void ExitApplication()
    {
        _isExiting = true;
        PersistSectionState();
        UnhookSystemEvents();
        AkashicRecords.Infrastructure.Downloading.ExternalDownloader.KillRunning();
        _screenEdgeDock?.Remove();
        _hotkey?.Dispose();
        _trayIcon?.Dispose();
        if (_musicPlayer is not null)
        {
            _musicPlayer.ShutdownPlayer();
            _musicPlayer.ForceClose();
        }
        _saveWidget?.ForceClose();
        _filmWidget?.ForceClose();
        _reminderWidget?.ForceClose();
        _palierCard?.ForceClose();
        _recipeWidget?.ForceClose();
        _downloaderWindow?.ForceClose();
        _hubDownloads?.ForceClose();
        _upscale?.ForceClose();
        _server?.ForceClose();
        _settingsView?.ForceClose();
        _calendarToast?.ForceClose();
        _backupToast?.ForceClose();
        _backupTimer?.Stop();
        _midnightTimer?.Stop();
        _calendarTimer?.Stop();
        Application.Current.Shutdown();
    }

    private void MainWindow_OnClosing(object? sender, CancelEventArgs e)
    {
        // Closing the window (e.g. Alt+F4) hides it instead of exiting the process;
        // only the tray "Exit" menu actually terminates the app.
        if (_isExiting) return;
        e.Cancel = true;
        PersistSectionState();
        var (left, top, right, _) = HeaderScreenBounds();
        _screenEdgeDock?.ReleaseSpace(left, top, right);
        Hide();
    }
}
