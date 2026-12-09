using System.Net;
using AkashicRecords.Hub;
using AkashicRecords.Sync;
using Microsoft.AspNetCore.Builder;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace AkashicRecords.Sync.SmokeTest;

/// <summary>A throw-away hub plus the devices created against it.</summary>
public sealed class Lab : IAsyncDisposable
{
    public static readonly SyncTable[] Tables =
    {
        // Same title = the same recipe, when two devices each already had it in slightly different versions.
        new("Recipe", "Recipe", "CoverImagePath") { MatchColumn = "Title" },
        // One entry per day: two devices that each wrote "today" hold the same entry.
        new("JournalEntry", "JournalEntry") { MatchColumn = "EntryDate", MatchPrefix = 10 },
        // A table whose rows point at a file, and the index of those files.
        new("Photo", "Photo") { MatchColumns = ["ImagePath"] },
        FileSync.IndexTable,
    };

    private WebApplication? _app;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "akashic-sync-smoke-" + Guid.NewGuid().ToString("N"));
    private readonly List<Device> _devices = new();

    public Uri Address { get; private set; } = null!;
    private HubStore Store => _app!.Services.GetRequiredService<HubStore>();

    public async Task StartAsync()
    {
        var options = _options = new HubOptions { DataDir = Path.Combine(_dir, "hub"), Url = "http://127.0.0.1:0", EntityTypes = new() { "*" } };
        _app = HubApp.Build(new[] { "--Logging:LogLevel:Default=Warning" }, options);
        await _app.StartAsync();
        Address = new Uri(_app.Urls.First());
    }

    public long HubRows() => Store.HeadSeq();

    private HubOptions? _options;

    /// <summary>The hub's database as the nightly backup copies it (SQLite's online backup, while the hub runs).</summary>
    public string BackupHub()
    {
        var copy = Path.Combine(_dir, $"backup-{Guid.NewGuid():N}.db");
        using var source = new SqliteConnection($"Data Source={Path.Combine(_options!.DataDir, "hub.db")}");
        using var target = new SqliteConnection($"Data Source={copy}");
        source.Open(); target.Open();
        source.BackupDatabase(target);
        return copy;
    }

    /// <summary>
    /// The hub put back from a backup, as restore.sh does: stopped, its database replaced (without -wal/-shm), the
    /// journal given a new id unless [newJournal] is false (a restore done by hand that forgot it), started again at
    /// the same address. The devices keep their databases and tokens, as when only the server was lost.
    /// </summary>
    public async Task RestoreHubAsync(string backup, bool newJournal = true)
    {
        await _app!.StopAsync();
        await _app.DisposeAsync();
        SqliteConnection.ClearAllPools();
        var db = Path.Combine(_options!.DataDir, "hub.db");
        foreach (var f in new[] { db + "-wal", db + "-shm" }) File.Delete(f);
        File.Copy(backup, db, overwrite: true);
        if (newJournal) HubStore.NewJournal(db);
        _options.Url = Address.ToString().TrimEnd('/');
        _app = HubApp.Build(new[] { "--Logging:LogLevel:Default=Warning" }, _options);
        await _app.StartAsync();
    }

    /// <summary>Removes a content from the hub's store, as a lost or never-finished upload leaves it.</summary>
    public void LoseBlob(string hash) => File.Delete(_app!.Services.GetRequiredService<BlobStore>().PathOf(hash));

    public bool HubHas(string hash) => _app!.Services.GetRequiredService<BlobStore>().Exists(hash);

    /// <summary>Rows written by the hub itself (as its own jobs do: ComputeAttach, MailWorker).</summary>
    public PushResponse PushAsHub(IReadOnlyList<Mutation> mutations) => Store.Push(HubStore.HubDevice, mutations);

    /// <summary>A device with its own database, paired with the hub through the real flow.</summary>
    public async Task<Device> Device(string name, bool withoutServings = false, string? existingDb = null, bool chosenMusic = false, int budgetMs = 25_000)
    {
        Directory.CreateDirectory(_dir);
        var db = Path.Combine(_dir, $"{name}-{Guid.NewGuid():N}.db");
        if (existingDb is not null)
        {
            SqliteConnection.ClearAllPools();
            File.Copy(existingDb, db);
        }
        using var anonymous = new HubClient(Address.ToString());
        var paired = await anonymous.PairAsync(Store.CreatePairCode(10), name, name);
        var device = new Device(name, db, Address.ToString(), paired.Token, create: existingDb is null, withoutServings, chosenMusic, budgetMs);
        _devices.Add(device);
        return device;
    }

    /// <summary>The token of a newly paired device (for clients other than the sync engine).</summary>
    public async Task<string> TokenAsync(string name)
    {
        using var anonymous = new HubClient(Address.ToString());
        return (await anonymous.PairAsync(Store.CreatePairCode(10), name, name)).Token;
    }

    /// <summary>PC and phone holding the same recipes and already in sync.</summary>
    public async Task<(Device Pc, Device Phone)> SeededPair(params string[] titles)
    {
        var id = Guid.NewGuid().ToString("N")[..6];
        var pc = await Device("pc-" + id);
        var phone = await Device("phone-" + id);
        foreach (var t in titles) { pc.Add(t); phone.Add(t); }
        await pc.Sync();
        await phone.Sync();
        return (pc, phone);
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var d in _devices) d.Dispose();
        if (_app is not null) { await _app.StopAsync(); await _app.DisposeAsync(); }
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }
}

public sealed record RecipeRow(string Title, string Notes, long Servings, string? Cover);

/// <summary>One replica: a SQLite file with the app's Recipe table, and the sync engine on it.</summary>
public sealed class Device : IDisposable
{
    private readonly string _cs;
    private readonly HubClient _hub;
    private SyncEngine _engine;
    private readonly FlakyHandler _handler = new();
    private bool _hasServings;

    public string Name { get; }

    /// <summary>The engine of the next Sync (to set ConfirmPush, PullOnly...).</summary>
    public SyncEngine Engine => _engine;

    /// <summary>This device's clock for dating its edits (null: now).</summary>
    public DateTime? Clock;
    private IReadOnlyList<SyncTable> _tables = Lab.Tables;

    /// <summary>What the app does every 30 s while the hub is away: counts the changes to send, dating the new edits.</summary>
    public int Stamp() => SyncEngine.PendingCount(DbPath, _tables, Clock);

    /// <summary>This device's hub link (device names...).</summary>
    public HubClient Hub => _hub;
    public string DbPath { get; }

    public Device(string name, string dbPath, string hubUrl, string token, bool create, bool withoutServings, bool chosenMusic = false, int budgetMs = 25_000)
    {
        Name = name;
        DbPath = dbPath;
        _hasServings = !withoutServings;
        _cs = new SqliteConnectionStringBuilder { DataSource = dbPath }.ToString();
        if (create)
        {
            // The app's own table (SchemaInitializer), plus the columns it adds afterwards.
            Exec("""
                CREATE TABLE Recipe (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Title TEXT NOT NULL,
                    Category TEXT NOT NULL DEFAULT '',
                    Ingredients TEXT NOT NULL,
                    Instructions TEXT NOT NULL,
                    Notes TEXT NOT NULL,
                    Tags TEXT NOT NULL,
                    CoverImagePath TEXT,
                    CreatedAt TEXT NOT NULL
                );
                """);
            if (_hasServings) Exec("ALTER TABLE Recipe ADD COLUMN Servings INTEGER NOT NULL DEFAULT 0");
            Exec("""
                CREATE TABLE JournalEntry (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Title TEXT NOT NULL,
                    Text TEXT NOT NULL,
                    EntryDate TEXT NOT NULL,
                    Tags TEXT NOT NULL
                );
                """);
        }
        if (create) Exec("CREATE TABLE Photo (Id INTEGER PRIMARY KEY AUTOINCREMENT, ImagePath TEXT NOT NULL, Title TEXT NOT NULL)");
        BaseDir = dbPath + ".files";
        Directory.CreateDirectory(BaseDir);
        FileSync.EnsureSchema(dbPath);
        _hub = new HubClient(hubUrl, token, _handler);
        _engine = new SyncEngine(dbPath, _hub, Lab.Tables) { UtcNow = () => Clock ?? DateTime.UtcNow };
        _files = new FileSync(dbPath, BaseDir, _hub, new[] { ("Photo", "ImagePath") })
        {
            Music = chosenMusic ? MusicPolicy.Chosen : MusicPolicy.All,
            Budget = TimeSpan.FromMilliseconds(budgetMs),
            UtcNow = () => FilesClock ?? DateTime.UtcNow,
        };
    }

    /// <summary>What the app does at each cycle: send the files, synchronise the rows, fetch the files.</summary>
    public async Task<SyncReport> Sync()
    {
        LastFiles = new FileSyncReport();
        await _files.PublishAsync(LastFiles);
        var report = await _engine.RunAsync();
        await _files.FetchAsync(LastFiles);
        return report;
    }

    /// <summary>Another version of the app: its own list of synchronised types. `journalOnly`: through a
    /// transport that cannot list the hub's current state (as a profile slot's store).</summary>
    public void UseCatalogue(IReadOnlyList<SyncTable> tables, bool journalOnly = false)
    {
        _engine = new SyncEngine(DbPath, journalOnly ? new JournalOnly(_hub) : _hub, tables) { UtcNow = () => Clock ?? DateTime.UtcNow }; _tables = tables; }

    private sealed class JournalOnly(IRowTransport inner) : IRowTransport
    {
        public Task<HubPushResponse> PushAsync(IReadOnlyList<HubMutation> mutations, CancellationToken ct = default) => inner.PushAsync(mutations, ct);
        public Task<HubPullResponse> PullAsync(long since, int limit, CancellationToken ct = default) => inner.PullAsync(since, limit, ct);
    }

    /// <summary>This device gets the update that adds the Servings column (empty, as the app's migration leaves it).</summary>
    public void UpgradeServings()
    {
        Exec("ALTER TABLE Recipe ADD COLUMN Servings INTEGER NOT NULL DEFAULT 0");
        _hasServings = true;
    }

    /// <summary>As an engine older than the list of caught-up types left the database.</summary>
    public void ForgetCaughtUp() => Exec("DELETE FROM sync_state WHERE key = 'caught_up'");

    /// <summary>Runs statements on this device's database (tables of a test, edits as the app would make them).</summary>
    public void Sql(string sql) => Exec(sql);
    public long Long(string sql) => Convert.ToInt64(Scalar(sql) ?? 0L);
    public string? Text(string sql) => Scalar(sql) as string;

    public void DeleteDay(string day) => Exec("DELETE FROM JournalEntry WHERE substr(EntryDate, 1, 10) = $d", ("$d", day));
    public long DayCount() => (long)Scalar("SELECT COUNT(*) FROM JournalEntry")!;

    public string BaseDir { get; }
    public FileSyncReport LastFiles { get; private set; } = new();
    private readonly FileSync _files;

    /// <summary>A photo as the app adds one: the file in the app folder, its path in the row.</summary>
    public void AddPhoto(string relativePath, byte[] content, string title = "photo")
    {
        var full = Path.Combine(BaseDir, relativePath.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllBytes(full, content);
        AddPhotoRow(relativePath, title);
    }

    public void AddPhotoRow(string relativePath, string title = "photo") =>
        Exec("INSERT INTO Photo (ImagePath, Title) VALUES ($p, $t)", ("$p", relativePath), ("$t", title));

    public byte[]? FileBytes(string relativePath)
    {
        var full = Path.Combine(BaseDir, relativePath.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar));
        return File.Exists(full) ? File.ReadAllBytes(full) : null;
    }

    /// <summary>The device's own choice for a track: keep its file here, or not.</summary>
    public void Keep(string relativePath, bool keep) => FileSync.SetKeep(DbPath, relativePath, keep);

    public void RemoveFileByHand(string relativePath) =>
        File.Delete(Path.Combine(BaseDir, relativePath.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar)));

    public long PhotoRows() => (long)Scalar("SELECT COUNT(*) FROM Photo")!;

    public void DropNextPushAnswer() => _handler.DropNextPushAnswer = true;

    /// <summary>This device talks to the hub as if it were older than POST /media/missing.</summary>
    public bool OldHub { get => _handler.OldHub; set => _handler.OldHub = value; }

    /// <summary>The clock of this device's file checks (null: now).</summary>
    public DateTime? FilesClock;

    public void Add(string title, long servings = 0)
    {
        Exec("INSERT INTO Recipe (Title, Category, Ingredients, Instructions, Notes, Tags, CreatedAt) VALUES ($t, 'Plat', 'ingredients de ' || $t, 'etapes', '', 'test', '2026-11-25T12:00:00.0000000')", ("$t", title));
        if (_hasServings && servings != 0) Exec("UPDATE Recipe SET Servings = $s WHERE Title = $t", ("$s", servings), ("$t", title));
    }

    /// <summary>As if this device had read the hub up to [seq] while not yet synchronising this table.</summary>
    public void SkipTo(long seq) => Exec("INSERT INTO sync_state(key, value) VALUES ('cursor', $v) ON CONFLICT(key) DO UPDATE SET value = excluded.value", ("$v", seq.ToString()));

    public void Edit(string title, string notes) => Exec("UPDATE Recipe SET Notes = $n WHERE Title = $t", ("$n", notes), ("$t", title));

    /// <summary>Sets one column of a recipe (column name comes from the test itself).</summary>
    public void Set(string title, string column, string value) => Exec($"UPDATE Recipe SET {column} = $v WHERE Title = $t", ("$v", value), ("$t", title));
    public string? Field(string title, string column) => Query($"SELECT {column} FROM Recipe WHERE Title = $t", r => r.IsDBNull(0) ? null : r.GetString(0), ("$t", title)).FirstOrDefault();

    // The journal: one entry per day. `time` differs between devices, as it does for real.
    public void WriteDay(string day, string text, string title = "", string time = "T00:00:00.0000000") =>
        Exec("INSERT INTO JournalEntry (Title, Text, EntryDate, Tags) VALUES ($ti, $tx, $d, '')", ("$ti", title), ("$tx", text), ("$d", day + time));
    public void RewriteDay(string day, string text) => Exec("UPDATE JournalEntry SET Text = $tx WHERE substr(EntryDate, 1, 10) = $d", ("$tx", text), ("$d", day));
    public List<string> Day(string day) => Query("SELECT Text FROM JournalEntry WHERE substr(EntryDate, 1, 10) = $d ORDER BY Id", r => r.GetString(0), ("$d", day));

    /// <summary>Versions set aside by field-level conflicts on this device.</summary>
    public List<SyncConflict> SetAside() => SyncEngine.Conflicts(DbPath);

    /// <summary>Puts the sync bookkeeping back to what the first version of the engine wrote (no ancestor kept).</summary>
    public void ForgetLinks() => Exec("DELETE FROM sync_map");
    public void ForgetAncestors() => Exec("UPDATE sync_map SET synced_values = NULL");
    public void SetCover(string title, string path) => Exec("UPDATE Recipe SET CoverImagePath = $p WHERE Title = $t", ("$p", path), ("$t", title));
    public void DeleteByTitle(string title) => Exec("DELETE FROM Recipe WHERE Title = $t", ("$t", title));

    public long Count() => (long)Scalar("SELECT COUNT(*) FROM Recipe")!;
    public List<string> Titles() => Query("SELECT Title FROM Recipe ORDER BY Title", r => r.GetString(0));

    public RecipeRow? Get(string title) => Query(
        $"SELECT Title, Notes, {(_hasServings ? "Servings" : "0")}, CoverImagePath FROM Recipe WHERE Title = $t",
        r => new RecipeRow(r.GetString(0), r.GetString(1), r.GetInt64(2), r.IsDBNull(3) ? null : r.GetString(3)), ("$t", title)).FirstOrDefault();

    /// <summary>The synchronised content of the table, without ids or local-only columns.</summary>
    public string Dump() => string.Join("\n", Query(
        $"SELECT Title || '|' || Category || '|' || Ingredients || '|' || Instructions || '|' || Notes || '|' || Tags || '|' || CreatedAt || '|' || {(_hasServings ? "Servings" : "0")} FROM Recipe ORDER BY 1",
        r => r.GetString(0)));

    private void Exec(string sql, params (string, object)[] args)
    {
        using var c = Open();
        using var cmd = Command(c, sql, args);
        cmd.ExecuteNonQuery();
    }

    private object? Scalar(string sql)
    {
        using var c = Open();
        using var cmd = Command(c, sql);
        return cmd.ExecuteScalar();
    }

    private List<T> Query<T>(string sql, Func<SqliteDataReader, T> read, params (string, object)[] args)
    {
        using var c = Open();
        using var cmd = Command(c, sql, args);
        using var r = cmd.ExecuteReader();
        var list = new List<T>();
        while (r.Read()) list.Add(read(r));
        return list;
    }

    private SqliteConnection Open()
    {
        var c = new SqliteConnection(_cs);
        c.Open();
        return c;
    }

    private static SqliteCommand Command(SqliteConnection c, string sql, params (string Name, object Value)[] args)
    {
        var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (n, v) in args) cmd.Parameters.AddWithValue(n, v);
        return cmd;
    }

    public void Dispose() => _hub.Dispose();

    /// <summary>Lets a test lose one answer on the way back, after the hub has done its work.</summary>
    private sealed class FlakyHandler : HttpClientHandler
    {
        public bool DropNextPushAnswer;
        /// <summary>As a hub older than POST /media/missing.</summary>
        public bool OldHub;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (OldHub && request.RequestUri!.AbsolutePath.EndsWith("/media/missing"))
                return new HttpResponseMessage(HttpStatusCode.MethodNotAllowed);
            var response = await base.SendAsync(request, ct);
            if (DropNextPushAnswer && request.RequestUri!.AbsolutePath.EndsWith("/sync/push"))
            {
                DropNextPushAnswer = false;
                response.Dispose();
                throw new HttpRequestException("connexion coupee (simulee)");
            }
            return response;
        }
    }
}
