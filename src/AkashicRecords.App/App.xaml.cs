using System.Configuration;
using System.Data;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AkashicRecords.Domain;
using AkashicRecords.Infrastructure.Configuration;

namespace AkashicRecords.App;

/// <summary>
/// Interaction logic for App.xaml
/// </summary>
public partial class App : Application
{
    public App()
    {
        // The WPF MediaPlayer gates https media behind a zone check (default off): internet
        // URLs fail with "Only site-of-origin pack URIs are supported". iTunes preview clips
        // are https, so restore the legacy allow-all behavior for this app.
        AppContext.SetSwitch("Switch.System.Windows.Net.DoNotApplyZoneCheckForDefaultCredentials", true);

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;
        AltTabHider.RegisterForAllWindows();
    }

    // Headless capture: `--screenshot <Section>[:<SubTab>] <outputPath>` opens the given view,
    // renders it to a PNG and exits. Lets an automated visual check see the real UI without
    // driving mouse clicks. Example: --screenshot Journaux:Personal D:\shot.png
    protected override void OnStartup(StartupEventArgs e)
    {
        // The data root first: nothing below may read or write data before it is chosen (see AppPaths).
        var restarted = ProfileSlotSession.IsRestart(e.Args);
        if (ProfileSlotSession.ReadHandoff(e.Args) is { } slot) ProfileSlotSession.Enter(slot);

        WindowKeeper.Register(); // small windows never stranded in full screen or off screen
        var idx = Array.IndexOf(e.Args, "--screenshot");
        if (idx >= 0 && idx + 2 <= e.Args.Length - 1)
        {
            // Skip base.OnStartup so StartupUri (the normal window) is never navigated to.
            Headless = true;
            // `--style classic|new` forces « Style de l'app » for this capture only (config.json untouched).
            var styleIdx = Array.IndexOf(e.Args, "--style");
            if (styleIdx >= 0 && styleIdx + 1 < e.Args.Length)
                StyleOverride = e.Args[styleIdx + 1].Equals("classic", StringComparison.OrdinalIgnoreCase) ? AppConfig.ClassicAppStyle : "Nouveau";
            // `--theme light|dark` forces « Thème » the same way.
            var themeIdx = Array.IndexOf(e.Args, "--theme");
            if (themeIdx >= 0 && themeIdx + 1 < e.Args.Length)
                ThemeOverride = e.Args[themeIdx + 1].Equals("dark", StringComparison.OrdinalIgnoreCase) ? AppConfig.DarkAppTheme : AppConfig.LightAppTheme;
            // `--sync-demo ok|offline|stopped|pending|files|held|toread|yesterday` puts the header's sync line in one of its
            // states for this capture (no hub is contacted).
            var demoIdx = Array.IndexOf(e.Args, "--sync-demo");
            if (demoIdx >= 0 && demoIdx + 1 < e.Args.Length) Sync.SyncService.Instance.Demo(e.Args[demoIdx + 1]);
            RunScreenshot(e.Args[idx + 1], e.Args[idx + 2]);
            return;
        }

        // Headless Ladder check: `--ladder-check <outDir> [speed]` (see App.LadderCheck.cs).
        var ladderIdx = Array.IndexOf(e.Args, "--ladder-check");
        if (ladderIdx >= 0 && ladderIdx + 1 <= e.Args.Length - 1)
        {
            Headless = true;
            StyleOverride = "Nouveau";
            ThemeOverride = AppConfig.LightAppTheme;
            var speed = ladderIdx + 2 < e.Args.Length && double.TryParse(e.Args[ladderIdx + 2], System.Globalization.CultureInfo.InvariantCulture, out var s) ? s : 20;
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            RunLadderCheck(e.Args[ladderIdx + 1], speed);
            return;
        }

        // Headless weak points check: `--weakspots-check <outDir>` (see App.WeakSpotCheck.cs).
        var weakIdx = Array.IndexOf(e.Args, "--weakspots-check");
        if (weakIdx >= 0 && weakIdx + 1 < e.Args.Length)
        {
            Headless = true;
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            RunWeakSpotCheck(e.Args[weakIdx + 1]);
            return;
        }

        // Headless sync: `--sync-once <reportPath>` runs one synchronisation with the hub this computer
        // is paired with, writes what happened to the given file and exits. For scripts and checks;
        // like the captures above it runs beside the normal app.
        var syncIdx = Array.IndexOf(e.Args, "--sync-once");
        if (syncIdx >= 0 && syncIdx + 1 <= e.Args.Length - 1)
        {
            var sync = Sync.SyncService.Instance;
            // Off the dispatcher thread: nothing here pumps messages for an awaited continuation.
            var report = Task.Run(() => sync.RunAsync()).GetAwaiter().GetResult();
            File.WriteAllText(e.Args[syncIdx + 1],
                !sync.Settings.IsPaired ? "non appaire" : sync.LastError is not null ? "ERREUR: " + sync.LastError : "OK: " + report);
            Shutdown(sync.LastError is null && sync.Settings.IsPaired ? 0 : 1);
            return;
        }

        // Headless computing: `--compute-once <reportPath>` asks the hub for one job (see ComputeService),
        // does it if one comes, writes what happened and exits. Runs beside the normal app, like the above.
        var computeIdx = Array.IndexOf(e.Args, "--compute-once");
        if (computeIdx >= 0 && computeIdx + 1 <= e.Args.Length - 1)
        {
            var result = Task.Run(() => Sync.ComputeService.Instance.RunOnceAsync()).GetAwaiter().GetResult();
            File.WriteAllText(e.Args[computeIdx + 1], result);
            Shutdown(result.StartsWith("OK") ? 0 : 1);
            return;
        }

        // Headless « Lire des captures »: `--read-screenshots <recipe|words> <reportPath> <picture>...` reads the pictures
        // with Qwen3-VL (ScreenshotReader), writes the text (and, for a recipe, RecipePaste's fields; the dish's photograph
        // in <reportPath>.jpg) and exits.
        var readIdx = Array.IndexOf(e.Args, "--read-screenshots");
        if (readIdx >= 0 && readIdx + 3 <= e.Args.Length - 1)
        {
            var kind = e.Args[readIdx + 1];
            var files = e.Args.Skip(readIdx + 3).ToList();
            string report;
            try
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                var (text, photo) = Task.Run(() => Sync.ScreenshotReader.ReadAsync(kind, files.Select(File.ReadAllBytes).ToList())).GetAwaiter().GetResult();
                report = $"OK ({watch.Elapsed.TotalSeconds:0} s)\n{text}";
                if (photo is not null) File.WriteAllBytes(e.Args[readIdx + 2] + ".jpg", photo);
                if (kind == ScreenshotReading.Recipe)
                {
                    var r = RecipePaste.Parse(text);
                    report += $"\n\n--- titre\n{r.Title}\n--- ingrédients\n{r.Ingredients}\n--- étapes\n{r.Instructions}\n--- notes\n{r.Notes}";
                }
            }
            catch (Exception ex) { report = "ERREUR: " + ex; }
            File.WriteAllText(e.Args[readIdx + 2], report);
            Shutdown(report.StartsWith("OK") ? 0 : 1);
            return;
        }

        // One running app per Windows session. A second one (« Start with Windows » plus a launch by
        // hand) could not register the global hotkey, ended up with no tray icon — so no way to quit
        // it — and wrote the same config.json and database. It simply leaves; headless captures above
        // are not concerned and still run beside the app.
        // A restart (other data root) waits for the previous process to be gone.
        bool isFirst;
        if (restarted)
        {
            _singleInstance = new Mutex(initiallyOwned: false, SingleInstanceName);
            isFirst = ProfileSlotSession.WaitForMutex(_singleInstance);
        }
        else
        {
            _singleInstance = new Mutex(initiallyOwned: true, SingleInstanceName, out isFirst);
        }
        if (!isFirst)
        {
            Shutdown();
            return;
        }

        // « Reprendre les réglages de… » chose another PC's settings: put over config.json before anything reads it.
        if (!AkashicRecords.Infrastructure.Configuration.AppPaths.InSlot) AkashicRecords.App.Sync.SettingsBackup.TakePending();
        // The previous process has let go of the slot's files: its store may be asked about now (see CheckStore).
        ProfileSlotSession.CheckStore();
        // Style trainings left behind: one finished while Akashic was closed becomes a style (said by the card),
        // one cut short is deleted, one still running is left alone (see StyleTrainer).
        Views.TrainingIndicator.Attach();
        _ = Task.Run(AkashicRecords.App.Sync.ComfyUi.SweepAtStart);
        _ = Task.Run(AkashicRecords.App.Sync.StyleTrainer.SweepLeftovers);

        base.OnStartup(e);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        // « Détruire » left files it could not delete while they were open (see SlotSpace.DestroyAsync).
        if (ProfileSlotSession.WipeOnExit is { } slotId) AkashicRecords.Infrastructure.Storage.SlotSpace.WipeLocal(slotId);
        base.OnExit(e);
    }

    /// <summary>True for a capture run: background work that talks to the outside (the sync) stays off.</summary>
    public static bool Headless { get; private set; }

    /// <summary>A capture's forced « Style de l'app » (--style), or null to follow the config.</summary>
    public static string? StyleOverride { get; private set; }

    /// <summary>A capture's forced « Thème » (--theme), or null to follow the config.</summary>
    public static string? ThemeOverride { get; private set; }

    private const string SingleInstanceName = @"Local\AkashicRecords.App.SingleInstance";

    // Held for the life of the process (a collected Mutex would release the name).
    private static Mutex? _singleInstance;

    private void RunScreenshot(string target, string outputPath)
    {
        var parts = target.Split(':', 2);
        var section = parts[0];
        var subTab = parts.Length > 1 ? parts[1] : null;

        // The game's setup screen, in a throw-away slot (see App.LadderCheck.cs).
        if (section.Equals("LadderSetup", StringComparison.OrdinalIgnoreCase)) { CaptureLadderSetup(outputPath); return; }
        if (section.Equals("Conquest", StringComparison.OrdinalIgnoreCase)) { CaptureConquest(outputPath); return; }
        if (section.Equals("Chess", StringComparison.OrdinalIgnoreCase)) { CaptureChess(outputPath); return; }
        if (section.Equals("Auction", StringComparison.OrdinalIgnoreCase)) { CaptureAuction(outputPath); return; }

        // The settings window is a top-level Window, not a section hosted inside MainWindow, so it
        // renders itself and is captured whole (the generic path below only renders MainWindow.Content).
        if (section.Equals("Settings", StringComparison.OrdinalIgnoreCase))
        {
            var settings = new Views.SettingsView(new ConfigService().Load(), new ConfigService());
            settings.WindowStartupLocation = WindowStartupLocation.Manual;
            settings.Left = 0;
            settings.Top = 0;
            // Sized to its card, or the capture frames the top-left of a much larger empty window.
            settings.SizeToContent = SizeToContent.WidthAndHeight;
            settings.Show();
            // `Settings:Sync` scrolls to the synchronisation block, which is below the fold.
            if (string.Equals(subTab, "Sync", StringComparison.OrdinalIgnoreCase)) settings.ScrollToSyncForScreenshot();
            // `Settings:Style` shows « Style de l'app » and « Thème ».
            if (string.Equals(subTab, "Style", StringComparison.OrdinalIgnoreCase)) settings.ScrollToStyleForScreenshot();
            // `Settings:Keys` shows the TMDB / Pinterest keys and their « Enregistré ».
            if (string.Equals(subTab, "Keys", StringComparison.OrdinalIgnoreCase)) settings.ShowKeysForScreenshot();
            // `Settings:Bin` shows the « Corbeille Akashic » block.
            if (string.Equals(subTab, "Bin", StringComparison.OrdinalIgnoreCase)) settings.ScrollToBinForScreenshot();
            var settingsSettle = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
            settingsSettle.Tick += (_, _) =>
            {
                settingsSettle.Stop();
                try { CaptureElement((FrameworkElement)settings.Content, outputPath); }
                catch (Exception ex) { LogCrash(ex); }
                finally { Shutdown(); }
            };
            settingsSettle.Start();
            return;
        }

        // The « Corbeille Akashic » window (top-level), with what the database holds in the bin.
        if (section.Equals("CorbeilleAkashic", StringComparison.OrdinalIgnoreCase))
        {
            var bin = new Views.AkashicBinWindow { WindowStartupLocation = WindowStartupLocation.Manual, Left = 0, Top = 0 };
            bin.Show();
            var binSettle = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
            binSettle.Tick += (_, _) =>
            {
                binSettle.Stop();
                try { CaptureElement((FrameworkElement)bin.Content, outputPath); }
                catch (Exception ex) { LogCrash(ex); }
                finally { bin.Close(); Shutdown(); }
            };
            binSettle.Start();
            return;
        }

        // A tool window (top-level): `Window:Upscale|Server|HubDownloads|Recycle|Downloader`.
        if (section.Equals("Window", StringComparison.OrdinalIgnoreCase))
        {
            Window tool = subTab switch
            {
                "Upscale" => new UpscaleWindow(),
                "Server" => new ServerWindow(),
                "HubDownloads" => new HubDownloadsWindow(),
                "Recycle" => new Views.RecycleBinWindow(),
                _ => new DownloaderWindow(new ConfigService().Load(), new ConfigService()),
            };
            tool.WindowStartupLocation = WindowStartupLocation.Manual;
            tool.Left = 0;
            tool.Top = 0;
            tool.Show();
            var toolSettle = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
            toolSettle.Tick += (_, _) =>
            {
                toolSettle.Stop();
                try { CaptureElement((FrameworkElement)tool.Content, outputPath); }
                catch (Exception ex) { LogCrash(ex); }
                finally { tool.Close(); Shutdown(); }
            };
            toolSettle.Start();
            return;
        }

        // The shared observations panel, pointed at one item: `Observations:<OwnerKind>:<Id>`
        // (e.g. Observations:Poem:7). Its dialog is modal, so the panel is rendered in a plain window.
        if (section.Equals("Observations", StringComparison.OrdinalIgnoreCase))
        {
            var owner = (subTab ?? string.Empty).Split(':', 2);
            var panel = new Views.ObservationsPanel { Width = 440, Margin = new Thickness(20) };
            panel.SetOwner(owner[0], owner.Length > 1 && int.TryParse(owner[1], out var ownerId) ? ownerId : 0);
            var host = new Window
            {
                WindowStartupLocation = WindowStartupLocation.Manual, Left = 0, Top = 0,
                SizeToContent = SizeToContent.WidthAndHeight, WindowStyle = WindowStyle.None,
                Background = (System.Windows.Media.Brush)FindResource("AppBgBrush"), Content = panel,
            };
            host.Show();
            var panelSettle = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
            panelSettle.Tick += (_, _) =>
            {
                panelSettle.Stop();
                try { CaptureElement(panel, outputPath); }
                catch (Exception ex) { LogCrash(ex); }
                finally { host.Close(); Shutdown(); }
            };
            panelSettle.Start();
            return;
        }

        // « Carnet »: the address book, a window of its own in the calendar's look. « Carnet:Form »: its empty form.
        if (section.Equals("Carnet", StringComparison.OrdinalIgnoreCase))
        {
            var styler = new Themes.SectionStyler(new System.Windows.Controls.Border(), Themes.RedesignTheme.Section.Calendrier, new ConfigService().Load());
            styler.Apply();
            var book = new Views.ContactsWindow(styler) { WindowStartupLocation = WindowStartupLocation.Manual, Left = 0, Top = 0 };
            book.Show();
            if (subTab == "Form") book.ShowFormForCapture();
            var bookSettle = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
            bookSettle.Tick += (_, _) =>
            {
                bookSettle.Stop();
                try { CaptureElement((FrameworkElement)book.Content, outputPath); }
                catch (Exception ex) { LogCrash(ex); }
                finally { book.Close(); Shutdown(); }
            };
            bookSettle.Start();
            return;
        }

        // The music player is also a standalone top-level window (not hosted in MainWindow).
        if (section.Equals("Music", StringComparison.OrdinalIgnoreCase) ||
            section.Equals("Musique", StringComparison.OrdinalIgnoreCase))
        {
            var player = new MusicPlayerWindow
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = 0,
                Top = 0
            };
            player.Show();
            // « Musique:Blind », « :BlindRound », « :BlindAnswer », « :BlindEnd »: a page of « Blind test » (nothing is written).
            if (subTab?.StartsWith("Blind") == true)
            {
                var game = player.OpenBlindTestForCapture(subTab["Blind".Length..]);
                var gameSettle = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
                gameSettle.Tick += (_, _) =>
                {
                    gameSettle.Stop();
                    try { CaptureElement((FrameworkElement)game.Content, outputPath); }
                    catch (Exception ex) { LogCrash(ex); }
                    finally { game.Close(); player.Close(); Shutdown(); }
                };
                gameSettle.Start();
                return;
            }
            // Open the expand panel so the library rows (and the ∞ chain buttons) are visible; « Musique:Pill » keeps it
            // closed (the compact bar, a pill in the Nouveau style).
            if (subTab != "Pill")
            {
                player.ExpandForCapture();
                // « Musique:Moods » / « Musique:Library »: that part of the open player (Nouveau shows one at a time).
                if (subTab is "Moods" or "Library") player.ShowTabForCapture(subTab);
                if (Themes.RedesignTheme.IsNew(new ConfigService().Load()) is false) player.Height = 560;
            }
            var playerSettle = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1200) };
            playerSettle.Tick += (_, _) =>
            {
                playerSettle.Stop();
                try { CaptureElement((FrameworkElement)player.Content, outputPath); }
                catch (Exception ex) { LogCrash(ex); }
                finally { player.Close(); Shutdown(); }
            };
            playerSettle.Start();
            return;
        }

        // The desktop widgets with fixed sample content, so the looks compare from one capture to the next (--style
        // classic|new forces « Style des widgets » too): `Widget:Film`, `Widget:Recipes`, `Widget:Reminders`, `Widget:Toast`.
        // Pictures: the first photos of media\archive, when there are any.
        if (section.Equals("Widget", StringComparison.OrdinalIgnoreCase))
        {
            var config = new ConfigService().Load();
            var archive = AppPaths.Folder(Path.Combine("media", "archive"));
            var photos = Directory.Exists(archive) ? Directory.GetFiles(archive, "*.jpg").OrderBy(p => p).ToArray() : [];
            string? Photo(int i) => photos.Length > i ? photos[i] : null;
            Window widgetWindow;
            switch (subTab)
            {
                case "Film":
                    var film = new FilmOfTheDayWidget(config);
                    film.ShowPicks(new AkashicRecords.Domain.WatchlistItem { Title = "Caramel", Priority = AkashicRecords.Domain.WatchPriority.NeedToWatch }, Photo(0),
                        new AkashicRecords.Domain.WatchlistItem { Title = "Persepolis", Priority = AkashicRecords.Domain.WatchPriority.WantToWatch }, Photo(1));
                    widgetWindow = film;
                    break;
                case "Recipes":
                    var recipes = new RecipeOfTheWeekWidget(config);
                    recipes.ShowPicks(new (AkashicRecords.Domain.Recipe, string?)[]
                    {
                        (new AkashicRecords.Domain.Recipe { Id = 1, Title = "Moujaddara", Category = "Libanais" }, Photo(2)),
                        (new AkashicRecords.Domain.Recipe { Id = 2, Title = "Fattouche aux herbes", Category = "Salades" }, Photo(3)),
                        (new AkashicRecords.Domain.Recipe { Id = 3, Title = "Houmous au tahini", Category = "Libanais" }, null),
                    });
                    widgetWindow = recipes;
                    break;
                case "Reminders":
                    var reminders = new DesktopReminderWidget(config);
                    reminders.SetReminders(new (string, string)[]
                    {
                        ("Relancer la mairie", "Demander où en est le dossier du balcon."),
                        ("Rendre les livres", "Médiathèque, avant samedi."),
                        ("Arroser les semis", ""),
                    });
                    widgetWindow = reminders;
                    break;
                case "Palier":
                case "PalierSuivant":
                    var palier = new PalierCard(config);
                    if (subTab == "Palier") palier.ShowQuestion("Vegan", "Au travail");
                    else palier.ShowOffer("Vegan", "Au travail", "On passe à « Au restaurant » ?", "Oui", "Pas encore");
                    widgetWindow = palier;
                    break;
                default: // Toast
                    var toast = new CalendarToast(config);
                    toast.SetItems("Aujourd'hui", new CalendarToast.ToastLine[]
                    {
                        new(System.Windows.Media.Color.FromRgb(0x5B, 0x8C, 0xFF), "09:00", "Banque", "Rendez-vous au guichet", "a"),
                        new(System.Windows.Media.Color.FromRgb(0xE0, 0x4F, 0x9A), "12:30", "Déjeuner avec Léa", "Chez Tom", "b"),
                        new(System.Windows.Media.Color.FromRgb(0xE0, 0x7A, 0x47), "19:00", "Cours de cuisine", "Atelier libanais", "c"),
                        new(System.Windows.Media.Color.FromRgb(0xD9, 0xA2, 0x1B), "", "Anniversaire de Léa", "", "d"),
                    });
                    widgetWindow = toast;
                    break;
            }
            widgetWindow.WindowStartupLocation = WindowStartupLocation.Manual;
            widgetWindow.Left = 0;
            widgetWindow.Top = 0;
            widgetWindow.Show();
            var widgetCaptureSettle = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
            widgetCaptureSettle.Tick += (_, _) =>
            {
                widgetCaptureSettle.Stop();
                try { CaptureElement((FrameworkElement)widgetWindow.Content, outputPath); }
                catch (Exception ex) { LogCrash(ex); }
                finally { Shutdown(); }
            };
            widgetCaptureSettle.Start();
            return;
        }

        // Floating save pill, standalone window; sub-tab picks the state (None/Saving/Saved).
        if (section.Equals("SaveWidget", StringComparison.OrdinalIgnoreCase))
        {
            var widget = new MusicSaveWidget(new ConfigService().Load()) { Left = 0, Top = 0 };
            var state = Enum.TryParse<TrackSaveState>(subTab, true, out var s) ? s : TrackSaveState.None;
            widget.Render(state);
            widget.Show();
            var widgetSettle = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
            widgetSettle.Tick += (_, _) =>
            {
                widgetSettle.Stop();
                try { CaptureElement((FrameworkElement)widget.Content, outputPath); }
                catch (Exception ex) { LogCrash(ex); }
                finally { widget.ForceClose(); Shutdown(); }
            };
            widgetSettle.Start();
            return;
        }

        // The hub's backup warning card (MainWindow.BackupWatch): from the paired hub when it has something to say,
        // else the 3-day example.
        if (section.Equals("BackupToast", StringComparison.OrdinalIgnoreCase))
        {
            string? warning = null;
            var s = Sync.SyncService.Instance.Settings;
            if (s.IsPaired)
            {
                try
                {
                    using var hub = new AkashicRecords.Sync.HubClient(s.HubUrl, s.Token);
                    // Off the UI thread: waiting on it here would deadlock the dispatcher.
                    if (Task.Run(() => hub.ServerBackupAsync()).GetAwaiter().GetResult() is { } b) warning = AkashicRecords.Sync.BackupAlert.Warning(b) ?? AkashicRecords.Sync.BackupAlert.CheckWarning(b);
                }
                catch (Exception) { }
            }
            var card = new CalendarToast(new ConfigService().Load()) { WindowStartupLocation = WindowStartupLocation.Manual, Left = 0, Top = 0 };
            card.SetItems("Serveur", AkashicRecords.App.MainWindow.BackupToastLines(warning ?? "La sauvegarde du serveur n'a pas eu lieu depuis 3 jours (disque débranché ?)"));
            card.Show();
            var cardSettle = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
            cardSettle.Tick += (_, _) =>
            {
                cardSettle.Stop();
                try { CaptureElement((FrameworkElement)card.Content, outputPath); }
                catch (Exception ex) { LogCrash(ex); }
                finally { card.ForceClose(); Shutdown(); }
            };
            cardSettle.Start();
            return;
        }

        // Same reasoning for the calendar toast: standalone window, fed with the real agenda so the
        // capture shows what the user would actually see today.
        if (section.Equals("CalendarToast", StringComparison.OrdinalIgnoreCase))
        {
            var service = new AkashicRecords.Infrastructure.Persistence.CalendarService(
                new AkashicRecords.Infrastructure.Persistence.SqliteConnectionFactory());
            var todays = service.GetRange(DateTime.Today, DateTime.Today);
            var toast = new CalendarToast(new ConfigService().Load())
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = 0,
                Top = 0,
            };
            toast.SetItems("Aujourd'hui", todays.Select(i => new CalendarToast.ToastLine(
                Views.CalendarView.ColorFor(i), i.TimeText, i.Title, i.Subtitle, i.NotificationKey)).ToList());
            toast.Show();
            var toastSettle = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
            toastSettle.Tick += (_, _) =>
            {
                toastSettle.Stop();
                try { CaptureElement((FrameworkElement)toast.Content, outputPath); }
                catch (Exception ex) { LogCrash(ex); }
                finally { toast.ForceClose(); Shutdown(); }
            };
            toastSettle.Start();
            return;
        }

        // The hub's download board (needs this copy paired with a hub: config\sync.json).
        if (section == "Telechargements")
        {
            var board = new HubDownloadsWindow { Left = 0, Top = 0 };
            board.Show();
            var boardSettle = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(3000) };
            boardSettle.Tick += (_, _) =>
            {
                boardSettle.Stop();
                try { CaptureElement((FrameworkElement)board.Content, outputPath); }
                catch (Exception ex) { LogCrash(ex); }
                finally { board.ForceClose(); Shutdown(); }
            };
            boardSettle.Start();
            return;
        }

        // The hub's state (needs this copy paired with a hub).
        if (section == "Serveur")
        {
            var server = new ServerWindow { WindowStartupLocation = WindowStartupLocation.Manual, Left = 0, Top = 0 };
            server.Show();
            // "pc" or "pc:|C:|Users": this PC's disks; else a folder of the mini-PC.
            if (subTab is "pc" || subTab?.StartsWith("pc:") == true) _ = server.ShowLocalAsync(true, subTab.Length > 3 ? subTab[3..].Replace('|', '/') : null);
            else if (subTab is not null) _ = server.BrowseAsync(subTab.Replace('|', '/'));
            var serverSettle = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(4000) };
            serverSettle.Tick += (_, _) =>
            {
                if (LocalDisk.Measuring) return; // this PC being measured: wait for the result
                serverSettle.Stop();
                try { CaptureElement((FrameworkElement)server.Content, outputPath); }
                catch (Exception ex) { LogCrash(ex); }
                finally { server.ForceClose(); Shutdown(); }
            };
            serverSettle.Start();
            return;
        }

        // The picture editor on a file, its AI part shown: `Editeur:<image file>`.
        if (section == "Editeur")
        {
            using var picture = Views.ImageEditing.DecodeOriented(subTab ?? "") ?? throw new ArgumentException("image illisible : " + subTab);
            var editor = new Views.ImageEditWindow(picture.Copy(), subTab!, aiAvailable: true)
            {
                WindowStartupLocation = WindowStartupLocation.Manual, Left = 0, Top = 0, Width = 1400, Height = 950,
            };
            editor.Show();
            var editorSettle = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
            editorSettle.Tick += (_, _) =>
            {
                editorSettle.Stop();
                try { CaptureElement((FrameworkElement)editor.Content, outputPath); }
                catch (Exception ex) { LogCrash(ex); }
                finally { editor.Close(); Shutdown(); }
            };
            editorSettle.Start();
            return;
        }

        // The editor of an Archives photo, its « Versions » with « Garder comme photo à part »: `EditeurPhoto:<stored path>`.
        // `Albums`: the album chooser of « Déplacer vers… ».
        if (section is "EditeurPhoto" or "Albums")
        {
            Window shown;
            if (section == "Albums") shown = Views.AlbumPickerWindow.ForScreenshot("Déplacer vers…", "Dans quel album ranger ces 3 photos ?");
            else
            {
                using var photo = Views.ImageEditing.DecodeOriented(Infrastructure.Persistence.MediaStorage.ResolveFullPath(subTab ?? ""))
                                  ?? throw new ArgumentException("image illisible : " + subTab);
                shown = new Views.ImageEditWindow(photo.Copy(), subTab!, aiAvailable: false, canKeepApart: true) { Width = 1400, Height = 950 };
            }
            shown.WindowStartupLocation = WindowStartupLocation.Manual;
            shown.Left = 0;
            shown.Top = 0;
            shown.Show();
            var shownSettle = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
            shownSettle.Tick += (_, _) =>
            {
                shownSettle.Stop();
                try { CaptureElement((FrameworkElement)shown.Content, outputPath); }
                catch (Exception ex) { LogCrash(ex); }
                finally { shown.Close(); Shutdown(); }
            };
            shownSettle.Start();
            return;
        }

        // The image upscaler (needs this copy paired with a hub: config\sync.json).
        if (section == "Agrandir")
        {
            var upscale = new UpscaleWindow { WindowStartupLocation = WindowStartupLocation.Manual, Left = 0, Top = 0 };
            upscale.Show();
            var upscaleSettle = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(4000) };
            upscaleSettle.Tick += (_, _) =>
            {
                upscaleSettle.Stop();
                try { CaptureElement((FrameworkElement)upscale.Content, outputPath); }
                catch (Exception ex) { LogCrash(ex); }
                finally { upscale.ForceClose(); Shutdown(); }
            };
            upscaleSettle.Start();
            return;
        }

        // The Windows Recycle Bin window (read only here): its list, or « Corbeille:Viewer » its first item large.
        if (section == "Corbeille")
        {
            var bin = new Views.RecycleBinWindow { WindowStartupLocation = WindowStartupLocation.Manual, Left = 0, Top = 0 };
            bin.Show();
            var binSettle = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(subTab == "Viewer" ? 2500 : 4000) };
            var opened = false;
            binSettle.Tick += (_, _) =>
            {
                if (subTab == "Viewer" && !opened) { opened = true; bin.OpenFirstForScreenshot(); return; }
                binSettle.Stop();
                try { CaptureElement((FrameworkElement)bin.Content, outputPath); }
                catch (Exception ex) { LogCrash(ex); }
                finally { bin.Close(); Shutdown(); }
            };
            binSettle.Start();
            return;
        }

        // The shared code-built dialog (Views.ThemedDialog), shown without its modal loop: `Prompt:Text` (a name to type,
        // Archives' tokens) or `Prompt:Budget` (« Nouvelle opération », Budget's tokens).
        if (section == "Prompt")
        {
            var config = new ConfigService().Load();
            var budget = subTab == "Budget";
            var theme = Themes.RedesignTheme.IsNew(config)
                ? Themes.RedesignTheme.Create(budget ? Themes.RedesignTheme.Section.Budget : Themes.RedesignTheme.Section.Photos, Themes.RedesignTheme.IsDark(config))
                : null;
            var dialog = budget
                ? Views.ThemedDialog.Build(null, theme, "Nouvelle opération", Views.BudgetView.NewOperationForm().Form, "Ajouter")
                : Views.ThemedDialog.BuildTextPrompt(null, theme, "Nouvel album", "Nom de l'album", "Vacances", out _);
            dialog.WindowStartupLocation = WindowStartupLocation.Manual;
            dialog.Left = 0;
            dialog.Top = 0;
            dialog.Show();
            var dialogSettle = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
            dialogSettle.Tick += (_, _) =>
            {
                dialogSettle.Stop();
                try { CaptureElement(dialog, outputPath); }
                catch (Exception ex) { LogCrash(ex); }
                finally { dialog.Close(); Shutdown(); }
            };
            dialogSettle.Start();
            return;
        }

        // `LookIcons:<app|emoji>`: « Personnalisation »'s icon picker (SPEC §7.2) for « Quotidien », a cooking icon chosen.
        if (section == "LookIcons")
        {
            var picker = new Views.LookIconPicker("Icône de la section", "Quotidien", subTab == "emoji" ? "emoji:🍋" : "app:cuisine", "Quotidien")
            {
                WindowStartupLocation = WindowStartupLocation.Manual, Left = 0, Top = 0,
            };
            picker.Show();
            var pickerSettle = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
            pickerSettle.Tick += (_, _) =>
            {
                pickerSettle.Stop();
                try { CaptureElement((FrameworkElement)picker.Content, outputPath); }
                catch (Exception ex) { LogCrash(ex); }
                finally { picker.Close(); Shutdown(); }
            };
            pickerSettle.Start();
            return;
        }

        var window = new MainWindow(screenshotMode: true)
        {
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = 0,
            Top = 0
        };
        window.Show();
        // `LookEdit:<Section>[:<Tab>]`: edit mode open on that section, with a sample change (olive main colour, Fraunces
        // titles) so the live preview shows.
        if (section == "LookEdit")
        {
            var look = (subTab ?? "Recettes").Split(':');
            window.OpenLookEditorForScreenshot(look[0], look.Length > 1 ? look[1] : null);
        }
        else window.OpenSectionForScreenshot(section, subTab);

        // Give layout + repository loads time to settle before rendering, then capture and exit.
        var settle = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
        FrameworkElement? searchCard = null;
        settle.Tick += (_, _) =>
        {
            // `Search:<query>`: the global search's results popup (its own visual tree), one more tick to lay out.
            if (section == "Search" && searchCard is null)
            {
                searchCard = window.SearchPopupForScreenshot(subTab ?? "a");
                return;
            }
            // `Archives:AlbumDelete`: the delete question is open (captured from outside); the window after it.
            if (Views.ArchivesView.ScreenshotHold) return;
            settle.Stop();
            // `Archives:AlbumMenu`: the album menu (a popup of its own when right-clicked) drawn under its row.
            if (Views.ArchivesView.ScreenshotMenu is { } menu && Views.ArchivesView.ScreenshotMenuAnchor is { } anchor && window.Content is FrameworkElement page)
            {
                try { CaptureWithOverlay(page, menu, anchor.TranslatePoint(new Point(90, anchor.ActualHeight - 4), page), outputPath); }
                catch (Exception ex) { LogCrash(ex); }
                finally { Shutdown(); }
                return;
            }
            if (searchCard is not null)
            {
                try { CaptureElement(searchCard, outputPath); }
                catch (Exception ex) { LogCrash(ex); }
                finally { Shutdown(); }
                return;
            }
            try
            {
                // The calendar link picker renders in a detached popup visual (its own PopupRoot),
                // not inside the window's content tree — RenderTargetBitmap on the window would miss
                // it. The popup only opens once the view's Loaded has run, so resolve it here, after
                // the settle delay, not synchronously after OpenSectionForScreenshot.
                var target = section == "Calendrier" && subTab == "Picker"
                    ? window.CalendarPickerElementForScreenshot() ?? (FrameworkElement)window.Content
                    : section == "Calendrier" && subTab == "Hover"
                        ? window.CalendarPreviewCardForScreenshot() ?? (FrameworkElement)window.Content
                        : Views.SketchPanel.LiveForScreenshot?.Content as FrameworkElement ?? (FrameworkElement)window.Content;
                CaptureElement(target, outputPath);
            }
            catch (Exception ex)
            {
                LogCrash(ex);
            }
            finally
            {
                Shutdown();
            }
        };
        settle.Start();
    }

    // The page, with a popup's content (a context menu, laid out on its own here) drawn at `at` over it.
    private static void CaptureWithOverlay(FrameworkElement page, FrameworkElement overlay, Point at, string outputPath)
    {
        int W(double v) => (int)Math.Ceiling(v);
        var pageShot = new RenderTargetBitmap(W(page.ActualWidth), W(page.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        pageShot.Render(page);
        overlay.ApplyTemplate();
        overlay.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        overlay.Arrange(new Rect(overlay.DesiredSize));
        overlay.UpdateLayout();
        var overlayShot = new RenderTargetBitmap(Math.Max(1, W(overlay.ActualWidth)), Math.Max(1, W(overlay.ActualHeight)), 96, 96, PixelFormats.Pbgra32);
        overlayShot.Render(overlay);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawImage(pageShot, new Rect(0, 0, pageShot.Width, pageShot.Height));
            dc.DrawImage(overlayShot, new Rect(at.X, at.Y, overlayShot.Width, overlayShot.Height));
        }
        var final = new RenderTargetBitmap(pageShot.PixelWidth, pageShot.PixelHeight, 96, 96, PixelFormats.Pbgra32);
        final.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(final));
        var dir = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        using var stream = File.Create(outputPath);
        encoder.Save(stream);
    }

    private static void CaptureElement(FrameworkElement element, string outputPath)
    {
        var width = (int)Math.Ceiling(element.ActualWidth);
        var height = (int)Math.Ceiling(element.ActualHeight);
        if (width <= 0 || height <= 0) { width = 1920; height = 1080; }

        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(element);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));

        var dir = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        using var stream = File.Create(outputPath);
        encoder.Save(stream);
    }

    private static void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        LogCrash(e.Exception);
        e.Handled = true;
    }

    private static void OnUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        LogCrash(e.ExceptionObject as Exception ?? new Exception(e.ExceptionObject.ToString()));
    }

    private static void LogCrash(Exception exception)
    {
        if (AppPaths.InSlot) return; // a profile slot leaves no log outside its folder
        var folder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "AkashicRecords");
        try
        {
            Directory.CreateDirectory(folder);
            var log = Path.Combine(folder, "crash.log");
            // Capped: past 1 MB the log becomes crash.old.log (the one before is replaced), so a crash loop cannot
            // fill the disk. Every copy of the app (bin\, a restore kit, a worktree) writes here: each entry says
            // which folder and which build it came from.
            if (File.Exists(log) && new FileInfo(log).Length > CrashLogMaxBytes)
                File.Move(log, Path.Combine(folder, "crash.old.log"), overwrite: true);
            File.AppendAllText(log, $"{DateTime.Now:O}  {AppContext.BaseDirectory}  build {BuildTag()}\n{exception}\n\n");
        }
        catch (IOException) { } // never crash while logging a crash
        catch (UnauthorizedAccessException) { }
    }

    private const long CrashLogMaxBytes = 1024 * 1024;

    // "1.0.0+<commit>" written by the SDK at build time: the short commit is enough to find the code.
    private static string BuildTag()
    {
        var version = typeof(App).Assembly
            .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion ?? "?";
        var plus = version.IndexOf('+');
        return plus >= 0 && version.Length > plus + 8 ? version[(plus + 1)..(plus + 9)] : version;
    }
}


