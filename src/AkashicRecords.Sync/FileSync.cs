using System.Diagnostics;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace AkashicRecords.Sync;

public sealed class FileSyncReport
{
    public int Uploaded, Downloaded;
    /// <summary>Listed files not here that the hub could not give at this run (asked for and answered « not found »).</summary>
    public int Missing;
    /// <summary>Listed files wanted here that the hub does not hold (its copy never came or was removed): not counted
    /// as « à recevoir », not asked for at each run, said in the settings (« N fichiers manquent sur le serveur »).</summary>
    public int MissingOnHub;
    /// <summary>Files of this device sent again because the hub had lost them.</summary>
    public int Resent;
    /// <summary>Files here still to send: the run stopped at its time budget and goes on at the next one.</summary>
    public int ToSend;
    /// <summary>Files to fetch left for the next run, for the same reason.</summary>
    public int ToFetch;
    /// <summary>Of those, music tracks (for « Musique : 12 fichiers à envoyer »).</summary>
    public int ToSendMusic, ToFetchMusic;
    /// <summary>Files that could not be sent (a file locked by another program, a time out, a refusal of the hub) or
    /// received (a refusal, a content different from its fingerprint) at this run. The others still moved, and so did
    /// the rows; these are tried again at the next run. Same as the phone's FileSyncReport.failed.</summary>
    public int FailedUploads, FailedDownloads;
    /// <summary>The last of those, « chemin : raison », for the status line.</summary>
    public string? LastFailure;

    /// <summary>« 1 fichier non envoyé : … » for the status text, null when every file moved.</summary>
    public string? FailedLine
    {
        get
        {
            if (FailedUploads + FailedDownloads == 0) return null;
            static string Part(int n, string what) => n == 1 ? $"1 fichier non {what}" : $"{n} fichiers non {what}s";
            var parts = new List<string>();
            if (FailedUploads > 0) parts.Add(Part(FailedUploads, "envoyé"));
            if (FailedDownloads > 0) parts.Add(Part(FailedDownloads, "reçu"));
            var head = string.Join(", ", parts);
            if (LastFailure is null) return head + " (nouvel essai à la prochaine synchro).";
            return (FailedUploads + FailedDownloads == 1 ? $"{head} : {LastFailure}" : $"{head}, dont {LastFailure}") + " (nouvel essai à la prochaine synchro).";
        }
    }

    /// <summary>Notes one file that did not move (see FailedUploads).</summary>
    public void Fail(bool upload, string path, Exception ex)
    {
        if (upload) FailedUploads++; else FailedDownloads++;
        LastFailure = $"{path} ({FileSync.Reason(ex)})";
    }

    public override string ToString() =>
        $"fichiers : {Uploaded} envoye(s) (dont {Resent} renvoye(s)), {Downloaded} recu(s), {MissingOnHub} manquant(s) sur le hub, reste {ToSend} a envoyer et {ToFetch} a recevoir";

    /// <summary>« 3 fichiers manquent sur le serveur » for the settings, null when none.</summary>
    public string? MissingLine => MissingOnHub switch
    {
        0 => null,
        1 => "1 fichier manque sur le serveur : il reviendra si un autre appareil l'a encore.",
        var n => $"{n} fichiers manquent sur le serveur : ils reviendront si un autre appareil les a encore.",
    };
}

/// <summary>Which music files a device wants.</summary>
public enum MusicPolicy
{
    /// <summary>Every track of the catalogue, except those removed from this device by hand (the PC).</summary>
    All,
    /// <summary>Only the tracks explicitly kept on this device (the phone).</summary>
    Chosen,
}

/// <summary>
/// The files the rows point at (covers, photos, tickets, books, music). The database stores them as
/// paths relative to the app folder, in the same form on the PC and the phone ("media\covers\x.jpg",
/// "books\x.epub", "references/x.jpg", "music\Album\x.mp3"), so a file is identified by its path:
///
///  - `sync_file` lists, for each referenced path, the SHA-256 and size of its content. It is an
///    ordinary synchronised table (entity type "MediaFile"), so the list itself travels through the
///    row engine like any other data;
///  - before the rows are synchronised, every referenced file present here and not listed yet is
///    hashed, its content sent to the hub (once: the hub stores a content under its hash), and
///    listed;
///  - after, the listed files missing here are fetched from the hub.
///
/// Music is the one kind of file a device may choose not to hold (`sync_keep`, MusicPolicy): the
/// catalogue of tracks is everywhere, the audio only where it is wanted. A track whose file was here
/// and has been removed by hand is remembered as "not kept here" instead of being fetched again.
///
/// A library is gigabytes: each call works for a limited time and picks up where it stopped at the
/// next one, small files first, so the rows keep synchronising while the music goes up.
/// A file is never deleted and never overwritten by this: a path is created once and its content
/// does not change.
/// The phone does the same in android/.../sync/FileSync.kt.
/// </summary>
public sealed class FileSync
{
    /// <summary>The index of files, synchronised with the rest (add it to the engine's tables).</summary>
    public static readonly SyncTable IndexTable = new("MediaFile", "sync_file") { MatchColumns = ["Path"] };

    /// <summary>Only these top folders of the app folder hold synchronised files.</summary>
    private static readonly string[] Roots = ["media/", "books/", "references/", "music/"];

    private readonly string _connectionString;
    private readonly string _baseDir;
    private readonly HubClient _hub;
    private readonly IReadOnlyList<(string Table, string Column)> _columns;

    public MusicPolicy Music { get; init; } = MusicPolicy.All;

    /// <summary>How long one call may work before leaving the rest for the next one.</summary>
    public TimeSpan Budget { get; init; } = TimeSpan.FromSeconds(25);

    public FileSync(string dbPath, string baseDir, HubClient hub, IEnumerable<(string Table, string Column)> fileColumns)
    {
        _connectionString = SyncDatabase.ConnectionString(dbPath);
        _baseDir = baseDir;
        _hub = hub;
        _columns = fileColumns.ToList();
    }

    /// <summary>Creates `sync_file` and this device's own tables. Call before the row engine loads its tables.</summary>
    public static void EnsureSchema(string dbPath)
    {
        using var db = SyncDatabase.Open(SyncDatabase.ConnectionString(dbPath));
        Exec(db, """
            CREATE TABLE IF NOT EXISTS sync_file(
                Id   INTEGER PRIMARY KEY AUTOINCREMENT,
                Path TEXT    NOT NULL UNIQUE,   -- relative to the app folder, with forward slashes
                Hash TEXT    NOT NULL,          -- SHA-256 of the content
                Size INTEGER NOT NULL
            );
            CREATE TABLE IF NOT EXISTS sync_file_local(      -- this device only: what was hashed and sent, or fetched
                path     TEXT PRIMARY KEY,
                size     INTEGER NOT NULL,
                modified INTEGER NOT NULL,
                hash     TEXT NOT NULL,
                uploaded INTEGER NOT NULL DEFAULT 0
            );
            CREATE TABLE IF NOT EXISTS sync_keep(            -- this device only: music wanted here (1) or not (0)
                path TEXT PRIMARY KEY,
                keep INTEGER NOT NULL
            );
            CREATE TABLE IF NOT EXISTS sync_file_missing(    -- this device only: listed files the hub said it does not hold
                path       TEXT PRIMARY KEY,
                hash       TEXT NOT NULL,
                checked_at INTEGER NOT NULL                 -- when the hub last said so (Unix seconds, UTC)
            );
            CREATE TABLE IF NOT EXISTS sync_state(key TEXT PRIMARY KEY, value TEXT NOT NULL);
            """);
    }

    /// <summary>How often a file the hub does not hold is asked for again by download, when the hub is too old to say
    /// which contents it holds (POST /media/missing); and how often a device checks that the hub still holds what it sent.</summary>
    public static readonly TimeSpan MissingRetry = TimeSpan.FromDays(1);

    /// <summary>The clock of the two checks above (the smoke test moves it forward).</summary>
    public Func<DateTime> UtcNow { get; init; } = () => DateTime.UtcNow;

    /// <summary>How long a file that could not be fetched waits at the back of the queue (see FetchOrder).</summary>
    public static readonly TimeSpan FailedRetry = TimeSpan.FromMinutes(10);

    /// <summary>Files of this run that failed to come in (database|path → until when they wait at the back). In memory:
    /// a restart gives every file its normal place again.</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTime> FailedUntil = new(StringComparer.Ordinal);

    /// <summary>
    /// The order files are fetched in: pictures and books before music, and a file that failed lately (a time out, a
    /// folder that cannot be written) after everything else, until `failedUntil` says it may take its place again. A
    /// file that fails every time (slowly, eating the time budget) then no longer holds back the ones after it. Same as
    /// the phone's FileSync.fetchOrder.
    /// </summary>
    public static List<string> FetchOrder(IEnumerable<string> paths, IReadOnlyDictionary<string, DateTime> failedUntil, DateTime now) =>
        paths.Select((p, i) => (p, i))
            .OrderBy(x => failedUntil.TryGetValue(x.p, out var until) && until > now ? 1 : 0)
            .ThenBy(x => failedUntil.TryGetValue(x.p, out var until) && until > now ? until : DateTime.MinValue)
            .ThenBy(x => IsMusic(x.p))
            .ThenBy(x => x.i)
            .Select(x => x.p).ToList();

    /// <summary>How many listed files the hub does not hold, as last seen here (for the settings, between runs).</summary>
    public static int MissingOnHubCount(string dbPath)
    {
        try
        {
            using var db = SyncDatabase.Open(SyncDatabase.ConnectionString(dbPath));
            using var cmd = db.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM sync_file_missing m JOIN sync_file f ON f.Path = m.path AND lower(f.Hash) = m.hash";
            return Convert.ToInt32(cmd.ExecuteScalar());
        }
        catch (SqliteException) { return 0; }
    }

    private static string? State(SqliteConnection db, string key)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT value FROM sync_state WHERE key = $k";
        cmd.Parameters.AddWithValue("$k", key);
        return cmd.ExecuteScalar() as string;
    }

    private static void SetState(SqliteConnection db, string key, string value) =>
        Exec(db, "INSERT INTO sync_state(key, value) VALUES ($k, $v) ON CONFLICT(key) DO UPDATE SET value = excluded.value", ("$k", key), ("$v", value));

    /// <summary>
    /// Once a day, the files this device sent (or received) are checked against the hub, in one question: a content
    /// the hub no longer holds (its device never finished sending it, the server lost it) is marked « not sent » here,
    /// so this run sends it again. Nothing happens with a hub too old to answer.
    /// </summary>
    private async Task<HashSet<string>> AuditSentAsync(SqliteConnection db, CancellationToken ct)
    {
        var now = UtcNow();
        var lost = new HashSet<string>(StringComparer.Ordinal);
        if (long.TryParse(State(db, "files_audit_at"), out var last) && now - DateTimeOffset.FromUnixTimeSeconds(last).UtcDateTime < MissingRetry) return lost;
        var hashes = new HashSet<string>(StringComparer.Ordinal);
        using (var cmd = db.CreateCommand())
        {
            cmd.CommandText = "SELECT DISTINCT hash FROM sync_file_local WHERE uploaded = 1";
            using var r = cmd.ExecuteReader();
            while (r.Read()) hashes.Add(r.GetString(0).ToLowerInvariant());
        }
        if (hashes.Count > 0 && await _hub.MissingFilesAsync(hashes, ct) is { Count: > 0 } gone)
            foreach (var h in gone)
            {
                lost.Add(h);
                Exec(db, "UPDATE sync_file_local SET uploaded = 0 WHERE lower(hash) = $h", ("$h", h));
            }
        SetState(db, "files_audit_at", Unix(now).ToString(System.Globalization.CultureInfo.InvariantCulture));
        return lost;
    }

    private static long Unix(DateTime utc) => new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToUnixTimeSeconds();

    /// <summary>"media\covers\x.jpg" -> "media/covers/x.jpg"; null for anything that is not a plain
    /// path under one of the synchronised folders.</summary>
    public static string? Normalize(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        var clean = path.Replace('\\', '/').TrimStart('/');
        if (clean.Split('/').Any(part => part is "" or "." or "..")) return null;
        return Roots.Any(r => clean.StartsWith(r, StringComparison.OrdinalIgnoreCase)) ? clean : null;
    }

    public static bool IsMusic(string normalized) => normalized.StartsWith("music/", StringComparison.OrdinalIgnoreCase);

    private string FullPath(string normalized) => Path.Combine(_baseDir, normalized.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>Marks a track as wanted on this device or not (the choice a device makes for its music).</summary>
    public static void SetKeep(string dbPath, string path, bool keep)
    {
        if (Normalize(path) is not { } normalized) return;
        using var db = SyncDatabase.Open(SyncDatabase.ConnectionString(dbPath));
        Exec(db, "INSERT INTO sync_keep(path, keep) VALUES ($p, $k) ON CONFLICT(path) DO UPDATE SET keep = excluded.keep", ("$p", normalized), ("$k", keep ? 1 : 0));
    }

    /// <summary>Hashes, sends and lists the referenced files that are here. Run BEFORE the row engine.</summary>
    public async Task PublishAsync(FileSyncReport report, CancellationToken ct = default)
    {
        using var db = SyncDatabase.Open(_connectionString);
        var clock = Stopwatch.StartNew();
        var resend = await AuditSentAsync(db, ct);

        // Everything already done is skipped by one query; the rest, small things before the music.
        // Paths listed are compared without case: the phone may list "music/celeste/x.mp3" for the PC's
        // "music\Celeste\x.mp3" (Windows does not tell them apart), and a second listing would be a twin.
        var listed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var cmd = db.CreateCommand())
        {
            cmd.CommandText = "SELECT Path FROM sync_file";
            using var r = cmd.ExecuteReader();
            while (r.Read()) listed.Add(Normalize(r.GetString(0)) ?? r.GetString(0));
        }
        var done = new HashSet<string>(StringComparer.Ordinal);
        using (var cmd = db.CreateCommand())
        {
            cmd.CommandText = "SELECT path FROM sync_file_local WHERE uploaded = 1";
            using var r = cmd.ExecuteReader();
            while (r.Read()) if (listed.Contains(r.GetString(0))) done.Add(r.GetString(0));
        }
        var todo = ReferencedPaths(db).Where(p => !done.Contains(p)).OrderBy(IsMusic).ThenBy(p => p, StringComparer.Ordinal).ToList();

        var handled = 0;
        for (var i = 0; i < todo.Count; i++)
        {
            var path = todo[i];
            var file = new FileInfo(FullPath(path));
            if (!file.Exists) continue;
            // At least one file per call, whatever the budget: a run always moves forward.
            if (handled++ > 0 && clock.Elapsed > Budget)
            {
                var left = todo.Skip(i).Where(p => File.Exists(FullPath(p))).ToList();
                report.ToSend = left.Count;
                report.ToSendMusic = left.Count(IsMusic);
                return;
            }

            try
            {
                var (hash, uploaded) = Cached(db, path, file);
                if (hash is null)
                {
                    hash = await HashAsync(file.FullName, ct);
                    Exec(db, "INSERT OR REPLACE INTO sync_file_local(path, size, modified, hash, uploaded) VALUES ($p, $s, $m, $h, 0)",
                        ("$p", path), ("$s", file.Length), ("$m", file.LastWriteTimeUtc.Ticks), ("$h", hash));
                    uploaded = false;
                }
                if (!uploaded)
                {
                    // The content first, the listing after: a device that sees the listing can fetch at once.
                    if (!await _hub.HasFileAsync(hash, ct))
                    {
                        await _hub.UploadFileAsync(file.FullName, hash, ct);
                        report.Uploaded++;
                        if (resend.Contains(hash.ToLowerInvariant())) report.Resent++;
                    }
                    Exec(db, "UPDATE sync_file_local SET uploaded = 1 WHERE path = $p", ("$p", path));
                }
                // Listed once. A path whose listing says another content keeps the listing: a clash means
                // the same file re-encoded somewhere, not a new one.
                if (listed.Add(path)) // not when another device already listed it under another case
                    Exec(db, "INSERT OR IGNORE INTO sync_file(Path, Hash, Size) VALUES ($p, $h, $s)", ("$p", path), ("$h", hash), ("$s", file.Length));
            }
            catch (Exception ex) when (!Fatal(ex, ct))
            {
                // One file that cannot go (locked by another program, too slow, refused) does not stop the others nor
                // the rows: it is tried again at the next run. A hub that no longer answers at all: the rest waits too.
                report.Fail(upload: true, path, ex);
                System.Diagnostics.Trace.WriteLine($"[sync] fichier non envoye {path} : {ex.Message}");
                if (ex is HubException { Offline: true } && !await StillThereAsync(ct)) return;
            }
        }
    }

    /// <summary>What stops a whole file pass instead of one file: cancelled by the caller, or this device no longer paired.</summary>
    private static bool Fatal(Exception ex, CancellationToken ct) =>
        ct.IsCancellationRequested || ex is HubException { Status: System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Gone };

    /// <summary>After a file timed out: does the hub still answer? (A large file over a slow link, not a hub gone away.)</summary>
    private async Task<bool> StillThereAsync(CancellationToken ct)
    {
        try { await _hub.HealthAsync(ct); return true; }
        catch (HubException) { return false; }
    }

    /// <summary>A failure in a few plain words for the status line.</summary>
    public static string Reason(Exception ex) => ex switch
    {
        IOException => "fichier utilisé par un autre programme ou illisible",
        UnauthorizedAccessException => "accès refusé",
        HubException { Offline: true } => "le serveur n'a pas répondu à temps",
        HubException { Status: { } s } => $"refusé par le serveur ({(int)s})",
        HubException h => h.Message,
        OperationCanceledException => "délai dépassé",
        _ => ex.Message,
    };

    /// <summary>Fetches the listed files that are missing here and wanted here. Run AFTER the row engine.</summary>
    public async Task FetchAsync(FileSyncReport report, CancellationToken ct = default)
    {
        using var db = SyncDatabase.Open(_connectionString);
        var clock = Stopwatch.StartNew();

        var listed = new List<(string Path, string Hash, bool WasHere, long? Keep)>();
        using (var cmd = db.CreateCommand())
        {
            cmd.CommandText = """
                SELECT f.Path, f.Hash, l.path IS NOT NULL, k.keep
                FROM sync_file f
                LEFT JOIN sync_file_local l ON l.path = f.Path
                LEFT JOIN sync_keep k ON k.path = f.Path
                ORDER BY f.Path
                """;
            using var r = cmd.ExecuteReader();
            while (r.Read()) listed.Add((r.GetString(0), r.GetString(1), r.GetInt64(2) != 0, r.IsDBNull(3) ? null : r.GetInt64(3)));
        }

        // Only files a row here still points to (rows in the bin included: a restore needs its file). A file whose
        // row was purged for good stays listed on the hub but is not fetched back.
        var referenced = ReferencedPaths(db).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var wanted = new List<(string Path, string Hash, string Target)>();
        foreach (var (raw, hash, wasHere, keep) in listed)
        {
            var path = Normalize(raw);
            if (path is null || hash.Length != 64 || !hash.All(Uri.IsHexDigit)) continue; // not something to write to disk
            if (!IsMusic(path) && !referenced.Contains(path)) continue;
            var target = FullPath(path);
            if (File.Exists(target)) continue;
            if (IsMusic(path))
            {
                if (keep == 0) continue;
                if (wasHere && keep != 1)
                {
                    // It was here and is gone: removed from this device on purpose. Remembered, not undone
                    // (unless it is explicitly asked for again: keep = 1).
                    Exec(db, "INSERT INTO sync_keep(path, keep) VALUES ($p, 0) ON CONFLICT(path) DO UPDATE SET keep = 0", ("$p", path));
                    continue;
                }
                if (Music == MusicPolicy.Chosen && keep != 1) continue;
            }
            wanted.Add((path, hash.ToLowerInvariant(), target));
        }

        // Files the hub does not hold (a device listed them and never sent the content, or the server lost it): not
        // counted as « à recevoir » and not asked for at each run, which would keep the count up forever. The hub is
        // asked in one question which of the wanted contents it lacks; an older hub that cannot answer gets each one
        // asked for again once a day. A listing whose content changes is a new file: asked for at once.
        var now = UtcNow();
        var marks = new Dictionary<string, (string Hash, long At)>(StringComparer.Ordinal);
        using (var cmd = db.CreateCommand())
        {
            cmd.CommandText = "SELECT path, hash, checked_at FROM sync_file_missing";
            using var r = cmd.ExecuteReader();
            while (r.Read()) marks[r.GetString(0)] = (r.GetString(1), r.GetInt64(2));
        }
        // Marks of files no longer wanted (or whose listing changed) go.
        var stillMarked = wanted.Where(w => marks.TryGetValue(w.Path, out var m) && m.Hash == w.Hash).Select(w => w.Path).ToHashSet(StringComparer.Ordinal);
        foreach (var gone in marks.Keys.Where(p => !stillMarked.Contains(p)).ToList())
        {
            Exec(db, "DELETE FROM sync_file_missing WHERE path = $p", ("$p", gone));
            marks.Remove(gone);
        }
        void Mark(string path, string hash) => Exec(db,
            "INSERT INTO sync_file_missing(path, hash, checked_at) VALUES ($p, $h, $t) ON CONFLICT(path) DO UPDATE SET hash = excluded.hash, checked_at = excluded.checked_at",
            ("$p", path), ("$h", hash), ("$t", Unix(now)));
        var lacking = wanted.Count == 0 ? [] : await _hub.MissingFilesAsync(wanted.Select(w => w.Hash).Distinct().ToList(), ct);
        var asked = new List<(string Path, string Hash, string Target)>();
        foreach (var w in wanted)
        {
            var marked = marks.TryGetValue(w.Path, out var m) && m.Hash == w.Hash;
            if (lacking is not null ? lacking.Contains(w.Hash)
                : marked && now - DateTimeOffset.FromUnixTimeSeconds(m.At).UtcDateTime < MissingRetry)
            {
                if (!marked) Mark(w.Path, w.Hash);
                report.MissingOnHub++;
                continue;
            }
            asked.Add(w);
        }

        // A file that failed lately goes after the others (FetchOrder): one that fails slowly every time no longer eats
        // the time budget of the ones after it.
        string Key(string p) => _connectionString + "|" + p;
        var failedUntil = new Dictionary<string, DateTime>(StringComparer.Ordinal);
        var byPath = asked.GroupBy(w => w.Path, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        foreach (var p in byPath.Keys) if (FailedUntil.TryGetValue(Key(p), out var until)) failedUntil[p] = until;
        var order = FetchOrder(byPath.Keys, failedUntil, now).Select(p => byPath[p]).ToList();
        for (var i = 0; i < order.Count; i++)
        {
            if (i > 0 && clock.Elapsed > Budget) { report.ToFetch = order.Count - i; report.ToFetchMusic = order.Skip(i).Count(w => IsMusic(w.Path)); return; }
            var (path, hash, target) = order[i];
            try
            {
                if (await _hub.DownloadFileAsync(hash, target, ct))
                {
                    var file = new FileInfo(target);
                    Exec(db, "INSERT OR REPLACE INTO sync_file_local(path, size, modified, hash, uploaded) VALUES ($p, $s, $m, $h, 1)",
                        ("$p", path), ("$s", file.Length), ("$m", file.LastWriteTimeUtc.Ticks), ("$h", hash));
                    Exec(db, "DELETE FROM sync_file_missing WHERE path = $p", ("$p", path));
                    report.Downloaded++;
                    FailedUntil.TryRemove(Key(path), out _);
                }
                else
                {
                    // Not on the hub: said in the settings, asked for again later (see above).
                    Mark(path, hash);
                    report.Missing++;
                    report.MissingOnHub++;
                }
            }
            catch (Exception ex) when (!Fatal(ex, ct))
            {
                // A refusal, a time out, a content different from its fingerprint, a folder that cannot be written: this
                // file waits for the next run, after the others (FetchOrder), and the others go on.
                FailedUntil[Key(path)] = UtcNow() + FailedRetry;
                report.Fail(upload: false, path, ex);
                System.Diagnostics.Trace.WriteLine($"[sync] fichier non recu {path} : {ex.Message}");
                if (ex is HubException { Offline: true } && !await StillThereAsync(ct)) return;
            }
        }
    }

    private List<string> ReferencedPaths(SqliteConnection db)
    {
        var paths = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var (table, column) in _columns)
        {
            using var exists = db.CreateCommand();
            exists.CommandText = "SELECT COUNT(*) FROM pragma_table_info($t) WHERE name = $c";
            exists.Parameters.AddWithValue("$t", table);
            exists.Parameters.AddWithValue("$c", column);
            if ((long)exists.ExecuteScalar()! == 0) continue;

            using var cmd = db.CreateCommand();
            cmd.CommandText = $"SELECT DISTINCT \"{column}\" FROM \"{table}\" WHERE \"{column}\" IS NOT NULL AND \"{column}\" <> ''";
            using var r = cmd.ExecuteReader();
            while (r.Read())
                if (Normalize(r.GetString(0)) is { } p) paths.Add(p);
        }
        return paths.ToList();
    }

    private static (string? Hash, bool Uploaded) Cached(SqliteConnection db, string path, FileInfo file)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT hash, uploaded FROM sync_file_local WHERE path = $p AND size = $s AND modified = $m";
        cmd.Parameters.AddWithValue("$p", path);
        cmd.Parameters.AddWithValue("$s", file.Length);
        cmd.Parameters.AddWithValue("$m", file.LastWriteTimeUtc.Ticks);
        using var r = cmd.ExecuteReader();
        return r.Read() ? (r.GetString(0), r.GetInt64(1) != 0) : (null, false);
    }

    private static async Task<string> HashAsync(string fullPath, CancellationToken ct)
    {
        await using var stream = File.OpenRead(fullPath);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, ct)).ToLowerInvariant();
    }

    private static void Exec(SqliteConnection db, string sql, params (string Name, object Value)[] args)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value);
        cmd.ExecuteNonQuery();
    }
}
