using System.IO;
using System.Windows.Threading;
using AkashicRecords.Infrastructure.Configuration;
using AkashicRecords.Infrastructure.Storage;
using AkashicRecords.Sync;

namespace AkashicRecords.App.Sync;

/// <summary>
/// The app's link to the sync hub (see MOBILITE-SYNC.md and AkashicRecords.Sync): holds the pairing,
/// runs the engine in the background at a steady pace, and tells the UI when rows arrived.
/// Not paired = does nothing at all, so the app behaves exactly as before.
/// </summary>
public sealed class SyncService
{
    public static SyncService Instance { get; } = new();

    // What is synchronised: every table of the catalog. File paths travel as they are (same relative form on
    // the PC and the phone); the files themselves are another matter.
    private static readonly IReadOnlyList<SyncTable> Tables = AkashicCatalog.AllTables;

    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);

    // In a profile slot too, the pairing is this computer's own (read only: the slot never pairs, it is not one more
    // device for the hub).
    private readonly string _settingsPath = Path.Combine(AppContext.BaseDirectory, "config", "sync.json");
    private readonly string _dbPath = AppPaths.DatabasePath;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private DispatcherTimer? _timer;
    private readonly CacheClient? _slotHub;

    private SyncService()
    {
        Settings = SyncSettings.Load(_settingsPath);
        if (AppPaths.Slot is { } slot)
        {
            // The slot's rows and files go to its own keyed store on the hub (SlotObjects, CacheClient); the catalogue
            // of the default root is not open in this process, so its sync waits for the next run on that root.
            SlotObjects.MakeThumbnail = picture => Views.ImageEditing.SmallPreview(picture);
            SlotObjects.MakeVideoPoster = full => Infrastructure.Persistence.VideoFrames.PosterOfStored(full, 320);
            if (Settings.IsPaired)
                _slotHub = new CacheClient(Settings.HubUrl, Settings.Token, slot.CacheKeys,
                    Settings.DeviceName.Length > 0 ? Settings.DeviceName : Environment.MachineName);
            // A store removed from the hub never opens again for these keys: the slot then lives on this disk only.
            _slotHubGone = SlotSpace.HubGone;
            SlotObjects.Configure(_slotHubGone ? null : _slotHub);
            // A new file waits on disk only until the next pass: one a few seconds after it was written.
            _soon = new Timer(_ => System.Windows.Application.Current?.Dispatcher.InvokeAsync(() => RunAsync()));
            SlotObjects.PendingAdded += () => _soon.Change(TimeSpan.FromSeconds(3), Timeout.InfiniteTimeSpan);
        }
    }

    private readonly Timer? _soon;
    private readonly bool _slotHubGone;
    private bool _halted;

    /// <summary>In a slot: its store's link (null when not paired), for « Détruire ».</summary>
    public CacheClient? SlotHub => _slotHub;

    /// <summary>In a slot: the hub removed its store (SlotSpace.HubGone); nothing is sent any more.</summary>
    public bool SlotHubGone => _slotHubGone;

    /// <summary>In a slot: the hub answered, during a pass, that the slot's store was removed (from another device).
    /// The main window restarts on the slot, whose entry then drops this copy (ProfileSlotSession.CheckStore).</summary>
    public event Action? SlotStoreGone;

    /// <summary>Stops every pass for good, waiting for the one running (before the slot's files are deleted).</summary>
    public async Task HaltAsync()
    {
        _halted = true;
        _timer?.Stop();
        _soon?.Change(Timeout.Infinite, Timeout.Infinite);
        await _gate.WaitAsync(); // held: no pass starts after this
    }

    /// <summary>After <see cref="HaltAsync"/>, when nothing was deleted after all (hub unreachable): passes go on.</summary>
    public void Resume()
    {
        if (!_halted) return;
        _halted = false;
        _gate.Release();
        _timer?.Start();
    }

    public SyncSettings Settings { get; private set; }
    public DateTime? LastSuccess { get; private set; }
    public string? LastError { get; private set; }
    public SyncReport? LastReport { get; private set; }
    public FileSyncReport? LastFiles { get; private set; }

    /// <summary>Pairing, a finished run or an error: the settings pane redraws its status line.</summary>
    public event Action? StateChanged;

    /// <summary>A sync is about to run (UI thread): open views save what is typed and not yet saved, so the
    /// engine merges it instead of the view later writing an outdated copy over what arrived.</summary>
    public event Action? BeforeSync;

    /// <summary>Rows were added, changed or removed here by a sync: open views should reload.</summary>
    public event Action<SyncReport>? DataChanged;

    /// <summary>One line for the settings pane.</summary>
    public string StatusText
    {
        get
        {
            if (!Settings.IsPaired) return "Non relié : cet ordinateur ne synchronise rien.";
            var head = $"Relié avec {Settings.HubUrl}.";
            if (LastError is not null) return $"{head} Dernier essai en échec : {LastError}";
            if (LastSuccess is null) return $"{head} Pas encore synchronisé.";
            var what = LastReport is null || LastReport.NothingToDo
                ? "rien à échanger"
                : $"{LastReport.Pushed} envoyé(s), {LastReport.Inserted + LastReport.Updated + LastReport.Deleted} reçu(s)";
            if (LastFiles is { } f && f.Uploaded + f.Downloaded > 0) what += $" ; fichiers : {f.Uploaded} envoyé(s), {f.Downloaded} reçu(s)";
            // A music library goes up in slices, one per cycle: say how much is left rather than look stuck.
            if (LastFiles is { ToSend: > 0 } or { ToFetch: > 0 })
                what += $" ; en cours : encore {LastFiles.ToSend} fichier(s) à envoyer, {LastFiles.ToFetch} à recevoir";
            var aside = SetAside().Count;
            var note = aside == 0 ? "" : $" {aside} version(s) mise(s) de côté à relire ci-dessous.";
            return $"{head} Dernière synchro à {LastSuccess:HH:mm:ss} : {what}.{note}";
        }
    }

    /// <summary>Starts the background pace. Called once the main window is up (never in screenshot mode).</summary>
    public void Start()
    {
        if (_timer is not null) return;
        _timer = new DispatcherTimer { Interval = Interval };
        _timer.Tick += async (_, _) => await RunAsync();
        _timer.Start();
        _ = RunAsync();
    }

    /// <summary>One sync now. Returns null when not paired or when a run is already going.</summary>
    public async Task<SyncReport?> RunAsync()
    {
        if (!Settings.IsPaired) return null;
        if (AppPaths.InSlot) return await RunSlotAsync();
        if (!await _gate.WaitAsync(0)) return null;
        SyncReport? report = null;
        try
        {
            try { BeforeSync?.Invoke(); } catch { /* a view that cannot save must not stop the sync */ }
            var settings = Settings;
            var files = new FileSyncReport();
            report = await Task.Run(async () =>
            {
                using var hub = new HubClient(settings.HubUrl, settings.Token);
                // The files the rows point at: sent before the rows, fetched after (see FileSync).
                FileSync.EnsureSchema(_dbPath);
                // This computer holds the whole music library: every track of the catalogue is wanted here.
                var fileSync = new FileSync(_dbPath, AppPaths.Root, hub, AkashicCatalog.FileColumns) { Music = MusicPolicy.All };
                await fileSync.PublishAsync(files);
                var rows = await new SyncEngine(_dbPath, hub, Tables).RunAsync();
                await fileSync.FetchAsync(files);
                return rows;
            });
            LastFiles = files;
            LastReport = report;
            LastSuccess = DateTime.Now;
            LastError = null;
        }
        catch (Exception ex) when (ex is HubException or SyncSafetyException)
        {
            LastError = ex.Message;
        }
        catch (Exception ex)
        {
            LastError = $"{ex.GetType().Name} : {ex.Message}";
        }
        finally
        {
            _gate.Release();
        }

        // Download requests made while the hub could not be reached: it can now.
        if (report is not null) _ = HubDownloadQueue.SendQueuedAsync();
        StateChanged?.Invoke();
        if (report is not null && report.Inserted + report.Updated + report.Deleted + (LastFiles?.Downloaded ?? 0) > 0) DataChanged?.Invoke(report);
        return report;
    }

    /// <summary>
    /// One pass in a profile slot: the files waiting on disk go to the slot's store on the hub (and leave this disk),
    /// deletions follow, then the rows (same engine, sealed by CacheClient), then the list of files again when rows
    /// arrived (files added elsewhere come before the rows that use them).
    /// </summary>
    private async Task<SyncReport?> RunSlotAsync()
    {
        if (_slotHub is not { } hub || _slotHubGone || _halted) return null;
        if (!await _gate.WaitAsync(0)) return null;
        SyncReport? report = null;
        var gone = false;
        try
        {
            try { BeforeSync?.Invoke(); } catch { /* a view that cannot save must not stop the sync */ }
            report = await Task.Run(async () =>
            {
                var files = await SlotObjects.RunPassAsync();
                if (files.Error is not null) throw new HubException(files.Error, files.Gone ? System.Net.HttpStatusCode.Gone : null);
                var rows = await new SyncEngine(_dbPath, hub, AkashicCatalog.Tables).RunAsync();
                if (rows.Inserted + rows.Updated + rows.Deleted > 0) await SlotObjects.RunPassAsync();
                return rows;
            });
            LastReport = report;
            LastSuccess = DateTime.Now;
            LastError = null;
        }
        catch (Exception ex) when (ex is HubException or SyncSafetyException)
        {
            LastError = ex.Message;
            gone = CacheClient.IsGone(ex);
        }
        catch (Exception ex)
        {
            LastError = ex.GetType().Name;
        }
        finally
        {
            _gate.Release();
        }
        StateChanged?.Invoke();
        if (gone)
        {
            if (_halted) return null; // this device's own « Détruire » is under way
            _halted = true; // once is enough: the restart follows
            SlotStoreGone?.Invoke();
            return null;
        }
        if (report is not null && report.Inserted + report.Updated + report.Deleted > 0) DataChanged?.Invoke(report);
        // Requests the phone left in the slot's store (AI edits, ×4): done here when this computer can.
        if (report is not null) _ = SlotCompute.Instance.PollAsync(hub);
        // The styles' box copies, for the requests sent to the computer working blind (StyleBoxCopies).
        if (report is not null) _ = StyleBoxCopies.EnsureAsync(hub);
        return report;
    }

    /// <summary>Rows changed here outside the views (a result put in place, items removed in « Espace »): open views reload, as
    /// after a sync. UI thread.</summary>
    public void NotifyLocalChange() => DataChanged?.Invoke(new SyncReport { Updated = 1 });

    /// <summary>Versions that lost a field-level conflict (same field changed here and elsewhere): kept so the
    /// user can read them and copy back what matters.</summary>
    public List<SyncConflict> SetAside()
    {
        try { return File.Exists(_dbPath) ? SyncEngine.Conflicts(_dbPath) : new(); }
        catch (Microsoft.Data.Sqlite.SqliteException) { return new(); }
    }

    public void Dismiss(long id)
    {
        SyncEngine.DismissConflict(_dbPath, id);
        StateChanged?.Invoke();
    }

    /// <summary>Pairs this computer with a hub (one-time code shown on the hub), then syncs once.
    /// Throws HubException with a message fit for the user when the hub or the code is wrong.</summary>
    public async Task PairAsync(string hubUrl, string code)
    {
        if (AppPaths.InSlot) throw new HubException("Indisponible ici.");
        var current = Settings;
        var paired = await Task.Run(() => SyncSettings.PairAsync(current, hubUrl, code, Environment.MachineName));
        // A hub behind where this computer stopped reading is a new or reset one (or restored from an old backup).
        // Pairing with it is the user's choice: the exchange starts over and everything here is sent to it. Left as
        // it was, every pass would refuse (« le serveur est en retard ») and nothing would ever go up. Same as the phone.
        await _gate.WaitAsync();
        try
        {
            await Task.Run(async () =>
            {
                using var hub = new HubClient(paired.HubUrl, paired.Token);
                var head = (await hub.HealthAsync()).HeadSeq;
                if (File.Exists(_dbPath) && head < SyncEngine.LocalCursor(_dbPath)) SyncEngine.ResetForHub(_dbPath);
            });
        }
        finally { _gate.Release(); }
        Settings = paired;
        Settings.Save(_settingsPath);
        LastError = null;
        LastSuccess = null;
        LastReport = null;
        StateChanged?.Invoke();
        await RunAsync();
    }

    /// <summary>« Réinitialiser la synchro »: the way out when the hub is behind this computer (a new or reset hub, or
    /// one restored from an old backup) and every pass refuses. The hub's journal is read again from the start and
    /// every row here is sent again, merged with what the hub holds. Nothing is deleted. Then syncs once.</summary>
    public async Task ResetSyncAsync()
    {
        if (AppPaths.InSlot || !Settings.IsPaired) return;
        await _gate.WaitAsync();
        try { await Task.Run(() => { if (File.Exists(_dbPath)) SyncEngine.ResetForHub(_dbPath); }); }
        finally { _gate.Release(); }
        LastError = null;
        StateChanged?.Invoke();
        await RunAsync();
    }

    /// <summary>Forgets the hub on this computer. Nothing is deleted, here or on the hub; the device
    /// id is kept so that pairing again resumes where it stopped.</summary>
    public void Unpair()
    {
        if (AppPaths.InSlot) return;
        Settings = new SyncSettings { DeviceId = Settings.DeviceId, DeviceName = Settings.DeviceName };
        Settings.Save(_settingsPath);
        LastError = null;
        LastSuccess = null;
        LastReport = null;
        StateChanged?.Invoke();
    }
}
