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

    /// <summary>The last sync without an error, kept in the database's `sync_state` (so it survives a restart, and a
    /// profile slot keeps its own inside the slot).</summary>
    public DateTime? LastSuccess
    {
        get { LoadPersisted(); return _lastSuccess; }
        private set => _lastSuccess = value;
    }
    private DateTime? _lastSuccess;

    public string? LastError { get; private set; }
    public SyncReport? LastReport { get; private set; }
    public FileSyncReport? LastFiles { get; private set; }

    /// <summary>The last error was « the hub cannot be reached » (away from home, hub off): said « Hors ligne », calmly.</summary>
    public bool Offline { get; private set; }

    /// <summary>Changes of this computer not sent yet, counted after a run that could not send (0 otherwise).</summary>
    public int PendingChanges { get; private set; }

    /// <summary>Notices and refused rows to read in the sync settings (counted after each run, each action).</summary>
    public int ToRead { get; private set; }

    /// <summary>Sending waits for the user's word: this computer had not synchronised for <c>Days</c> days and
    /// <c>Changes</c> of its changes met changes made elsewhere meanwhile (see <see cref="SendAnyway"/>). Null = no hold.</summary>
    public (int Days, int Changes)? PushHold
    {
        get { LoadPersisted(); return _pushHold; }
        private set => _pushHold = value;
    }
    private (int Days, int Changes)? _pushHold;

    /// <summary>A computer back after this long asks before sending changes that meet changes made elsewhere.</summary>
    private static readonly TimeSpan LongAway = TimeSpan.FromDays(7);
    private bool _sendAnyway;
    /// <summary>« C'était voulu : envoyer ces suppressions »: the next run sends the deletions the brake stopped (once).</summary>
    private bool _allowDeletes;

    /// <summary>The delete brake stopped the last run: this many deletions wait for the user's word (0 = none).</summary>
    public int BrakeDeletes { get; private set; }
    private bool _persistedLoaded;
    private bool _namesFetched;

    private void LoadPersisted()
    {
        if (_persistedLoaded || !Settings.IsPaired) return;
        _persistedLoaded = true;
        try
        {
            _lastSuccess = SyncNotices.LastSuccess(_dbPath);
            if (SyncNotices.GetState(_dbPath, "push_hold") is { } hold && hold.Split('|') is [var d, var c]
                && int.TryParse(d, out var days) && int.TryParse(c, out var changes))
                _pushHold = (days, changes);
            ToRead = CountToRead();
        }
        catch (Exception ex) { System.Diagnostics.Trace.WriteLine($"[sync] état non relu : {ex.Message}"); }
    }

    private int CountToRead()
    {
        try { return SyncNotices.List(_dbPath).Count + SyncNotices.Failures(_dbPath).Count; }
        catch (Exception) { return 0; }
    }

    /// <summary>This device as the notices name it: its hub device id, or in a slot the label its store carries.</summary>
    public string OwnDevice => AppPaths.InSlot ? SlotLabel : Settings.DeviceId;
    private string SlotLabel => Settings.DeviceName.Length > 0 ? Settings.DeviceName : Environment.MachineName;

    /// <summary>A device id (or a slot's device label) as a name for the reader.</summary>
    public string NameOf(string device) => SyncNotices.DeviceName(device, OwnDevice, "ce PC", Settings.KnownDevices);

    /// <summary>
    /// The small line of the header bar, or null when this computer is not paired (nothing shown). `Attention`: something
    /// waits for the user (a click opens the sync settings).
    /// </summary>
    public (string Text, bool Attention, string Tip)? Line
    {
        get
        {
            if (!Settings.IsPaired) return null;
            if (AppPaths.InSlot && (_slotHub is null || _slotHubGone)) return null;
            var last = LastSuccess;
            var tip = last is { } at ? $"Dernière synchro réussie : {SyncNotices.Relative(at, DateTime.Now)}." : "Pas encore synchronisé.";
            if (LastError is not null)
                return Offline
                    ? ("Hors ligne" + (PendingChanges > 0 ? $" · {Changes(PendingChanges)} à envoyer" : ""), false, tip + " Le serveur ne répond pas ; la synchro reprendra seule.")
                    : ("Synchro arrêtée — voir", true, tip);
            if (PushHold is not null) return ("Envoi en attente — voir", true, tip);
            if (LastFiles is { } f && FilesLine(f) is { } files) return Reading(files, tip);
            if (PendingChanges > 0) return Reading($"{Changes(PendingChanges)} à envoyer", tip);
            if (last is null) return ("Pas encore synchronisé", false, tip);
            var text = "Synchro " + SyncNotices.Relative(last.Value, DateTime.Now);
            return ToRead > 0 ? ($"{text} · {ToRead} à relire", true, tip) : (text, false, tip);
        }
    }

    /// <summary>A line with the notices still to read added (« … · 2 à relire »), which then asks for attention.</summary>
    private (string, bool, string) Reading(string text, string tip) => ToRead > 0 ? ($"{text} · {ToRead} à relire", true, tip) : (text, false, tip);

    private static string Changes(int n) => n == 1 ? "1 changement" : $"{n} changements";

    /// <summary>« Musique : 12 fichiers à envoyer » while a batch of files is moving (it goes on run after run).</summary>
    public static string? FilesLine(FileSyncReport f)
    {
        static string Files(int n) => n == 1 ? "1 fichier" : $"{n} fichiers";
        if (f.ToSend > 0) return f.ToSendMusic == f.ToSend ? $"Musique : {Files(f.ToSend)} à envoyer" : $"Fichiers : {f.ToSend} à envoyer";
        if (f.ToFetch > 0) return f.ToFetchMusic == f.ToFetch ? $"Musique : {Files(f.ToFetch)} à recevoir" : $"Fichiers : {f.ToFetch} à recevoir";
        return null;
    }

    /// <summary>Headless captures only (--sync-demo): puts the line in one of its states, without a hub.</summary>
    public void Demo(string state)
    {
        Settings = new SyncSettings
        {
            HubUrl = "http://127.0.0.1:5302", Token = "demo", DeviceId = "demo-pc", DeviceName = "PC",
            KnownDevices = new() { ["demo-pc"] = "PC", ["demo-phone"] = "Téléphone" },
        };
        _persistedLoaded = true;
        LastSuccess = DateTime.Now.AddMinutes(-2);
        switch (state)
        {
            case "offline": LastError = "Hub injoignable : délai dépassé."; Offline = true; PendingChanges = 3; break;
            case "stopped": LastError = "Le serveur est en retard sur cet appareil."; break;
            case "pending": PendingChanges = 3; break;
            case "files": LastFiles = new FileSyncReport { ToSend = 12, ToSendMusic = 12 }; break;
            case "missing": LastFiles = new FileSyncReport { MissingOnHub = 3 }; break;
            case "held": PushHold = (12, 5); break;
            case "toread": ToRead = 2; break;
            case "yesterday": LastSuccess = DateTime.Today.AddDays(-1).AddHours(14).AddMinutes(3); break;
        }
        StateChanged?.Invoke();
    }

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
            var since = LastSuccess is { } ok ? $" Dernière synchro réussie : {SyncNotices.Relative(ok, DateTime.Now)}." : "";
            if (LastError is not null && Offline) return $"{head} Hors ligne : le serveur ne répond pas, la synchro reprendra seule.{since}" +
                (PendingChanges > 0 ? $" {Changes(PendingChanges)} attend(ent) d'être envoyé(s)." : "");
            if (LastError is not null) return $"{head} Dernier essai en échec : {LastError}{since}";
            // The card below says why and offers « Envoyer quand même ».
            if (PushHold is not null) return $"{head} Envoi en attente : rien n'est parti, voir ci-dessous.";
            if (LastSuccess is null) return $"{head} Pas encore synchronisé.";
            var what = LastReport is null || LastReport.NothingToDo
                ? "rien à échanger"
                : $"{LastReport.Pushed} envoyé(s), {LastReport.Inserted + LastReport.Updated + LastReport.Deleted} reçu(s)";
            if (LastFiles is { } f && f.Uploaded + f.Downloaded > 0) what += $" ; fichiers : {f.Uploaded} envoyé(s), {f.Downloaded} reçu(s)";
            // A music library goes up in slices, one per cycle: say how much is left rather than look stuck.
            if (LastFiles is { ToSend: > 0 } or { ToFetch: > 0 })
                what += $" ; en cours : encore {LastFiles.ToSend} fichier(s) à envoyer, {LastFiles.ToFetch} à recevoir";
            // Rows that point at an item not here yet (sync_deferred): applied as soon as it arrives.
            if (LastReport is { Waiting: > 0 } w)
                what += w.Waiting == 1 ? " ; 1 élément attend un autre élément (il suivra avec lui)" : $" ; {w.Waiting} éléments attendent un autre élément (ils suivront avec lui)";
            var note = ToRead == 0 ? "" : $" {ToRead} point(s) à relire ci-dessous.";
            // Files listed but missing on the hub: said once, plainly, never as a count « à recevoir » that cannot move.
            var missing = LastFiles?.MissingLine is { } m ? " " + m : "";
            // Files that could not move at this run (the rest did): « 1 fichier non envoyé : … ».
            var failed = LastFiles?.FailedLine is { } fl ? " " + char.ToUpperInvariant(fl[0]) + fl[1..] : "";
            return $"{head} Dernière synchro {SyncNotices.Relative(LastSuccess.Value, DateTime.Now)} ({LastSuccess:HH:mm}) : {what}.{note}{missing}{failed}";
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
        var allowDeletes = false; // « C'était voulu » as this pass took it (see the catch below)
        try
        {
            try { BeforeSync?.Invoke(); } catch { /* a view that cannot save must not stop the sync */ }
            var settings = Settings;
            var files = new FileSyncReport();
            var since = LastSuccess;
            var held = PushHold;
            var sendAnyway = _sendAnyway;
            allowDeletes = _allowDeletes;
            (int, int)? newHold = null;
            Dictionary<string, string>? fetchedNames = null;
            var appConfig = new ConfigService().Load();
            report = await Task.Run(async () =>
            {
                using var hub = new HubClient(settings.HubUrl, settings.Token);
                // The files the rows point at: sent before the rows, fetched after (see FileSync).
                FileSync.EnsureSchema(_dbPath);
                // This computer holds the whole music library: every track of the catalogue is wanted here.
                var fileSync = new FileSync(_dbPath, AppPaths.Root, hub, AkashicCatalog.FileColumns) { Music = MusicPolicy.All };
                // Sending waits while the user has not answered « Envoyer quand même » (PushHold): rows still arrive.
                // The files never stop the rows: a file that cannot move is counted (FileSync), anything else that goes
                // wrong with them is noted and the rows still go (they then say whether the hub is there).
                if (held is null || sendAnyway) await FilesApart(() => fileSync.PublishAsync(files), files, upload: true);
                var engine = new SyncEngine(_dbPath, hub, Tables) { PullOnly = held is not null && !sendAnyway, AllowMassDelete = allowDeletes };
                // Back after a long time: changes of this computer that met changes made elsewhere are not sent before
                // the user has looked (the merge is done here; only the sending waits).
                if (!sendAnyway && since is { } last && DateTime.Now - last > LongAway)
                    engine.ConfirmPush = r =>
                    {
                        if (r.Conflicts == 0) return true;
                        newHold = ((int)(DateTime.Now - last).TotalDays, r.Conflicts);
                        return false;
                    };
                var rows = await engine.RunAsync();
                // Tracks deleted everywhere from another device: this computer's copy goes too (to the recycle bin).
                if (rows.RemovedMusic.Count > 0)
                {
                    var removal = new AkashicRecords.Infrastructure.Persistence.MusicRemoval(new AkashicRecords.Infrastructure.Persistence.SqliteConnectionFactory());
                    foreach (var path in rows.RemovedMusic) removal.RemoveFile(path);
                }
                await FilesApart(() => fileSync.FetchAsync(files), files, upload: false);
                if (!rows.PushHeld && !engine.PullOnly)
                {
                    // What the engine set aside or kept becomes a notice every device lists; sent at once.
                    if (SyncNotices.Publish(_dbPath, settings.DeviceId, rows.Revived) > 0) await new SyncEngine(_dbPath, hub, Tables).RunAsync();
                    SyncNotices.SetLastSuccess(_dbPath, DateTime.Now);
                    if (held is not null) SyncNotices.SetState(_dbPath, "push_hold", null);
                }
                else if (newHold is { } h)
                {
                    SyncNotices.Publish(_dbPath, settings.DeviceId, rows.Revived);
                    SyncNotices.SetState(_dbPath, "push_hold", $"{h.Item1}|{h.Item2}");
                }
                // This computer's own settings, kept by the hub for a reinstall (SettingsBackup): sent when they changed.
                await SendSettingsAsync(hub, appConfig);
                if (!_namesFetched)
                {
                    try { fetchedNames = await hub.DeviceNamesAsync(); _namesFetched = true; }
                    catch (HubException) { /* names are a nicety: « un autre appareil » until next time */ }
                }
                return rows;
            });
            LastFiles = files;
            LastReport = report;
            LastError = null;
            Offline = false;
            BrakeDeletes = 0;
            if (allowDeletes) _allowDeletes = false;
            if (newHold is { } nh) PushHold = nh;
            else if (!report.PushHeld && (held is null || sendAnyway))
            {
                PushHold = null;
                _sendAnyway = false;
                LastSuccess = DateTime.Now;
            }
            // Only the names go into the settings as they are now: the copy this run started with may be stale (address
            // changed or pairing dropped meanwhile) and must not be written back over them.
            if (fetchedNames is not null && !AppPaths.InSlot && Settings.IsPaired)
            {
                Settings.KnownDevices = fetchedNames;
                Settings.Save(_settingsPath);
            }
        }
        catch (Exception ex) when (ex is HubException or SyncSafetyException)
        {
            LastError = ex.Message;
            Offline = ex is HubException { Offline: true };
            BrakeDeletes = ex is SyncSafetyException { BrakeDeletes: > 0 } brake ? brake.BrakeDeletes : 0;
            // Only the permission this pass used: « C'était voulu » pressed while it was going holds for the next one.
            if (allowDeletes) _allowDeletes = false;
        }
        catch (Exception ex)
        {
            LastError = $"{ex.GetType().Name} : {ex.Message}";
            Offline = false;
        }
        finally
        {
            _gate.Release();
        }
        await RecountAsync(report);

        // Download requests made while the hub could not be reached: it can now.
        if (report is not null) _ = HubDownloadQueue.SendQueuedAsync();
        StateChanged?.Invoke();
        if (report is not null && report.Inserted + report.Updated + report.Deleted + (LastFiles?.Downloaded ?? 0) > 0) DataChanged?.Invoke(report);
        return report;
    }

    /// <summary>A file pass whose failure (the hub's list of contents not answered, a database busy…) is noted in `files`
    /// instead of stopping the run: the rows still synchronise and the last success is still written. Only a device no
    /// longer paired stops everything.</summary>
    private static async Task FilesApart(Func<Task> pass, FileSyncReport files, bool upload)
    {
        try { await pass(); }
        catch (Exception ex) when (ex is not HubException { Status: System.Net.HttpStatusCode.Unauthorized } and not OperationCanceledException { CancellationToken.IsCancellationRequested: true })
        {
            System.Diagnostics.Trace.WriteLine($"[sync] fichiers ({(upload ? "envoi" : "reception")}) : {ex}");
            files.LastFailure = FileSync.Reason(ex);
            if (upload) files.FailedUploads = Math.Max(files.FailedUploads, 1); else files.FailedDownloads = Math.Max(files.FailedDownloads, 1);
        }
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
        // « C'était voulu : envoyer ces suppressions » (the profile's own block): this pass sends what the brake stopped, once.
        var allowDeletes = _allowDeletes;
        try
        {
            try { BeforeSync?.Invoke(); } catch { /* a view that cannot save must not stop the sync */ }
            report = await Task.Run(async () =>
            {
                var files = await SlotObjects.RunPassAsync();
                if (files.Error is not null) throw new HubException(files.Error, files.Gone ? System.Net.HttpStatusCode.Gone : null);
                var rows = await new SyncEngine(_dbPath, hub, AkashicCatalog.Tables) { AllowMassDelete = allowDeletes }.RunAsync();
                if (rows.Inserted + rows.Updated + rows.Deleted > 0) await SlotObjects.RunPassAsync();
                // Notices of the slot stay in the slot's own database and store (the device is named by its label there).
                if (SyncNotices.Publish(_dbPath, SlotLabel, rows.Revived) > 0) await new SyncEngine(_dbPath, hub, AkashicCatalog.Tables) { AllowMassDelete = allowDeletes }.RunAsync();
                SyncNotices.SetLastSuccess(_dbPath, DateTime.Now);
                return rows;
            });
            LastReport = report;
            LastSuccess = DateTime.Now;
            LastError = null;
            Offline = false;
            BrakeDeletes = 0;
            if (allowDeletes) _allowDeletes = false;
        }
        catch (Exception ex) when (ex is HubException or SyncSafetyException)
        {
            LastError = ex.Message;
            Offline = ex is HubException { Offline: true };
            gone = CacheClient.IsGone(ex);
            if (ex is SyncSafetyException brake)
            {
                BrakeDeletes = brake.BrakeDeletes;
                _allowDeletes = false;
            }
        }
        catch (Exception ex)
        {
            // Plain words on screen (shown in « Espace » and the sync line); the details go to the trace.
            System.Diagnostics.Trace.WriteLine($"[sync] passe du profil en échec : {ex}");
            LastError = "la synchro de ce profil s'est arrêtée sur une erreur inattendue ; elle réessaiera au prochain passage.";
            Offline = false;
        }
        finally
        {
            _gate.Release();
        }
        await RecountAsync(report);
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

    /// <summary>A pass in a few seconds instead of at the next timer tick (a deletion sent before the other device
    /// touches the row again).</summary>
    public void RunSoon() => _soon?.Change(TimeSpan.FromSeconds(3), Timeout.InfiniteTimeSpan);

    /// <summary>Versions that lost a field-level conflict (same field changed here and elsewhere): kept so the
    /// user can read them and copy back what matters.</summary>
    public List<SyncConflict> SetAside()
    {
        try { return File.Exists(_dbPath) ? SyncEngine.Conflicts(_dbPath) : new(); }
        catch (Microsoft.Data.Sqlite.SqliteException) { return new(); }
    }

    /// <summary>After a run: the changes not sent (when it could not send) and what there is to read.</summary>
    private async Task RecountAsync(SyncReport? report)
    {
        var needPending = report is null || report.PushHeld || PushHold is not null;
        var tables = AppPaths.InSlot ? AkashicCatalog.Tables : Tables;
        var (pending, toRead) = await Task.Run(() =>
        {
            var p = 0;
            if (needPending)
                try { p = File.Exists(_dbPath) ? SyncEngine.PendingCount(_dbPath, tables) : 0; }
                catch (Exception ex) { System.Diagnostics.Trace.WriteLine($"[sync] changements non comptés : {ex.Message}"); }
            return (p, CountToRead());
        });
        PendingChanges = pending;
        ToRead = toRead;
    }

    /// <summary>What the sync did that the user should know (conflicts, items kept), newest first.</summary>
    public List<SyncNotice> Notices()
    {
        try { return SyncNotices.List(_dbPath); }
        catch (Microsoft.Data.Sqlite.SqliteException) { return new(); }
    }

    /// <summary>Rows received that this database refused, with their plain-words description.</summary>
    public List<(SyncFailure Failure, string Text)> Failures()
    {
        try { return SyncNotices.Failures(_dbPath).Select(f => (f, SyncNotices.Describe(_dbPath, f))).ToList(); }
        catch (Microsoft.Data.Sqlite.SqliteException) { return new(); }
    }

    /// <summary>« Lu, effacer »: gone here, and on the other devices with the next run.</summary>
    public void DismissNotice(long id)
    {
        SyncNotices.Dismiss(_dbPath, id);
        ToRead = CountToRead();
        StateChanged?.Invoke();
    }

    /// <summary>« Utiliser celle-ci »: the version set aside goes into the item as an edit made here, sent at the next run.</summary>
    public bool UseNotice(SyncNotice notice)
    {
        var done = SyncNotices.Use(_dbPath, notice, OwnDevice);
        if (done)
        {
            NotifyLocalChange();
            _ = RunAsync();
        }
        StateChanged?.Invoke();
        return done;
    }

    /// <summary>« Ne pas appliquer »: a refused change is given up on this computer.</summary>
    public void DropFailure(long id)
    {
        SyncNotices.DropFailure(_dbPath, id);
        ToRead = CountToRead();
        StateChanged?.Invoke();
    }

    /// <summary>« Envoyer quand même » (see <see cref="PushHold"/>): the next run sends what waited.</summary>
    public Task<SyncReport?> SendAnyway()
    {
        _sendAnyway = true;
        return RunAsync();
    }

    /// <summary>« C'était voulu : envoyer ces suppressions » (see <see cref="BrakeDeletes"/>): the next run sends them, once.</summary>
    public Task<SyncReport?> SendDeletesAnyway()
    {
        _allowDeletes = true;
        return RunAsync();
    }

    /// <summary>« Nom de cet appareil »: kept here and given to the hub, so the other devices name this one by it.
    /// Returns a message when the hub could not be told (the name is kept here and sent with the next rename).</summary>
    public async Task<string?> RenameAsync(string name)
    {
        name = name.Trim();
        if (name.Length == 0 || AppPaths.InSlot || !Settings.IsPaired) return null;
        Settings.DeviceName = name;
        Settings.KnownDevices[Settings.DeviceId] = name;
        Settings.Save(_settingsPath);
        var settings = Settings;
        try
        {
            var told = await Task.Run(async () =>
            {
                using var hub = new HubClient(settings.HubUrl, settings.Token);
                return await hub.RenameDeviceAsync(name);
            });
            return told ? null : "Nom gardé ici ; ce serveur est trop ancien pour le connaître.";
        }
        catch (HubException ex) { return "Nom gardé ici ; le serveur n'a pas pu être prévenu : " + ex.Message; }
        finally { StateChanged?.Invoke(); }
    }

    // ---- This computer's settings on the hub (SettingsBackup; GUIDE-REPRISE risk 10). Never in a profile slot.

    private async Task SendSettingsAsync(HubClient hub, AppConfig config)
    {
        if (AppPaths.InSlot) return;
        try
        {
            var mine = SettingsBackup.Collect(config);
            var print = SettingsBackup.Fingerprint(mine);
            if (SyncNotices.GetState(_dbPath, "settings_sent") == print) return;
            if (await hub.SaveSettingsAsync(SettingsBackup.Kind, System.Text.Json.JsonSerializer.SerializeToElement(mine)))
                SyncNotices.SetState(_dbPath, "settings_sent", print);
        }
        catch (HubException) { /* sent at the next pass */ }
    }

    /// <summary>« Reprendre les réglages de… »: the other PCs whose settings the hub keeps, newest first. Empty when not
    /// paired, in a slot, or when the hub cannot say (too old, unreachable).</summary>
    public async Task<List<HubSavedSettings>> OtherSettingsAsync()
    {
        if (AppPaths.InSlot || !Settings.IsPaired) return new();
        if (Settings.Token == "demo") // headless captures (--sync-demo): two older PCs, no hub
            return new() { new("old-pc", "LOHAN-ANCIEN", SettingsBackup.Kind, DateTime.UtcNow.AddDays(-2).ToString("yyyy-MM-ddTHH:mm:ssZ"), true),
                           new("laptop", "Portable", SettingsBackup.Kind, "2026-10-14T18:20:00Z", false) };
        var settings = Settings;
        try
        {
            return await Task.Run(async () =>
            {
                using var hub = new HubClient(settings.HubUrl, settings.Token);
                return (await hub.SavedSettingsAsync(SettingsBackup.Kind)).Where(s => s.DeviceId != settings.DeviceId).ToList();
            });
        }
        catch (HubException) { return new(); }
    }

    /// <summary>Takes the settings saved by another PC (put over config.json at the next start, the place in each section aside).
    /// Returns a message when it could not; otherwise the caller restarts the app.</summary>
    public async Task<string?> TakeSettingsAsync(string deviceId)
    {
        if (AppPaths.InSlot || !Settings.IsPaired) return "Indisponible ici.";
        var settings = Settings;
        try
        {
            var saved = await Task.Run(async () =>
            {
                using var hub = new HubClient(settings.HubUrl, settings.Token);
                return await hub.SettingsOfAsync(deviceId);
            });
            if (saved is not { } json) return "Le serveur ne garde plus ces réglages.";
            SettingsBackup.SavePending(json); // put over config.json at the next start (the caller restarts)
            SyncNotices.SetState(_dbPath, "settings_sent", null); // they are this PC's now: sent at the next pass
            return null;
        }
        catch (HubException ex) { return "Réglages pas repris : " + ex.Message; }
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
        // The name chosen here (« Nom de cet appareil ») goes with the new pairing; the names of the other devices are kept
        // until they are asked for again.
        var name = current.DeviceName.Length > 0 ? current.DeviceName : Environment.MachineName;
        var paired = await Task.Run(() => SyncSettings.PairAsync(current, hubUrl, code, name));
        paired.KnownDevices = current.KnownDevices;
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
        _namesFetched = false; // the names as this hub has them, at the next pass
        Settings.Save(_settingsPath);
        LastError = null;
        LastSuccess = null;
        LastReport = null;
        StateChanged?.Invoke();
        await RunAsync();
    }

    /// <summary>« Changer d'adresse »: the same hub at another address (home ↔ Tailscale), no new code. Checked by
    /// <see cref="SyncSettings.ChangeAddressAsync"/>; nothing changes if it refuses. Then syncs once.</summary>
    public async Task ChangeAddressAsync(string hubUrl)
    {
        if (AppPaths.InSlot) throw new HubException("Indisponible ici.");
        // A pass under way ends first (it reads the address and moves the cursor); the one below then uses the new address.
        await _gate.WaitAsync();
        try
        {
            var current = Settings;
            var cursor = File.Exists(_dbPath) ? SyncEngine.LocalCursor(_dbPath) : 0;
            var moved = await Task.Run(() => SyncSettings.ChangeAddressAsync(current, hubUrl, cursor));
            Settings = moved;
            Settings.Save(_settingsPath);
        }
        finally { _gate.Release(); }
        LastError = null;
        StateChanged?.Invoke();
        await RunAsync();
    }

    /// <summary>« Réinitialiser la synchro »: the way out when the hub is behind this computer (a new or reset hub, or
    /// one restored from an old backup) and every pass refuses. The hub's journal is read again from the start and
    /// every row here is sent again, merged with what the hub holds. Nothing is deleted; rows gone from here since the last
    /// sync come back from the hub instead of being sent as deletions (the way out of the delete brake). Then syncs once.</summary>
    public async Task ResetSyncAsync()
    {
        if (AppPaths.InSlot || !Settings.IsPaired) return;
        await _gate.WaitAsync();
        try { await Task.Run(() => { if (File.Exists(_dbPath)) SyncEngine.ResetForHub(_dbPath, Tables); }); }
        finally { _gate.Release(); }
        LastError = null;
        BrakeDeletes = 0;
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
