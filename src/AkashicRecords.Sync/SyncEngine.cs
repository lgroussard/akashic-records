using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace AkashicRecords.Sync;

/// <summary>One synchronised table. `LocalOnlyColumns` never leave the device (file paths, for
/// instance, mean nothing on another machine) and are kept as they are when a row is updated.</summary>
public sealed record SyncTable(string EntityType, string Table, params string[] LocalOnlyColumns)
{
    /// <summary>
    /// A column that says "this is the same thing" even when two devices each created their own row
    /// (a journal entry's day). When an entity arrives for the first time and a local row not yet
    /// linked has the same value there (its first `MatchPrefix` characters), the two are joined and
    /// merged field by field instead of becoming two rows for the same day.
    /// </summary>
    public string? MatchColumn { get; init; }
    public int MatchPrefix { get; init; } = int.MaxValue;

    /// <summary>Same idea with several columns that must all be equal (a link row is "the same thing"
    /// when it joins the same two items). Used when `MatchColumn` is not set.</summary>
    public string[] MatchColumns { get; init; } = [];

    /// <summary>
    /// Columns holding the row id of another synchronised item: column -> that item's entity type.
    /// Row ids differ from one device to the next, so on the wire such a column carries the target's
    /// sync id and each device translates it back to its own row id.
    /// </summary>
    public IReadOnlyDictionary<string, string> Refs { get; init; } = new Dictionary<string, string>();

    /// <summary>References whose target type depends on another column of the same row
    /// (Observation.OwnerId means an Artwork, a Poem... according to OwnerKind).</summary>
    public IReadOnlyList<KindRef> KindRefs { get; init; } = [];

    /// <summary>Text columns holding a decimal number (budget amounts). They are always written with a
    /// point; an older row written "-9,12" by a French machine is rewritten before comparing, or the
    /// same amount would look different on two devices.</summary>
    public string[] DecimalTextColumns { get; init; } = [];

    /// <summary>Columns that are one value for a merge (a poem's Text and its RichContent, the same poem in two forms):
    /// whichever side wins takes all of them, never a mix of two versions.</summary>
    public IReadOnlyList<string[]> FieldGroups { get; init; } = [];

    /// <summary>References the row cannot live without (the PC's `NOT NULL REFERENCES ... ON DELETE CASCADE`: a task
    /// without its project). When the target is gone the row is treated as deleted, on both ends: a device does not
    /// send it with an empty link, and a device that receives it with an empty link (an older version did send 0)
    /// deletes it instead of storing a link the PC's database refuses.</summary>
    public string[] RequiredRefs { get; init; } = [];

    /// <summary>Whether an entity arriving for the first time joins a row already linked here under another entity when their
    /// match columns agree (the same thing created on two devices at once). False where one device can legitimately hold
    /// two such rows: two tasks with the same text in one project stay two. Same flag in the phone's SyncTable.</summary>
    public bool JoinLinked { get; init; } = true;

    internal IReadOnlyList<string> AllMatchColumns => MatchColumn is not null ? [MatchColumn] : MatchColumns;

    /// <summary>The entity type `column` points at for this row, or null when it is not a reference
    /// (or its kind is unknown: the value then travels as it is).</summary>
    internal string? TargetOf(string column, IReadOnlyDictionary<string, object?> row)
    {
        if (Refs.TryGetValue(column, out var fixedTarget)) return fixedTarget;
        foreach (var k in KindRefs)
        {
            if (k.IdColumn != column) continue;
            var kind = row.TryGetValue(k.KindColumn, out var v) ? v as string : null;
            if (kind is null) return null;
            if (k.Kinds is not null) return k.Kinds.TryGetValue(kind, out var mapped) ? mapped : null;
            return kind; // the kind is the entity type itself
        }
        return null;
    }
}

/// <summary>`IdColumn` holds a row id whose table is named by `KindColumn`. `Kinds` maps the kind's
/// values to entity types; null = the value is the entity type.</summary>
public sealed record KindRef(string IdColumn, string KindColumn, IReadOnlyDictionary<string, string>? Kinds = null);

public sealed class SyncReport
{
    public int Pulled, Inserted, Updated, Deleted, Adopted, Pushed, PushedDeletes;
    /// <summary>Tracks another device deleted (« Supprimer partout »): their FilePath, for the app to delete its own copy
    /// of the file (else the PC's scan would list it again).</summary>
    public List<string> RemovedMusic { get; } = [];
    /// <summary>Entities changed on both sides since the last sync (merged field by field).</summary>
    public int Conflicts;
    /// <summary>Fields where both sides wrote something different: this device's text was kept,
    /// the other one was saved in `sync_conflict` for the user to read.</summary>
    public int SetAside;
    /// <summary>Rows waiting for an item they point at that has not arrived yet (applied as soon as it does).</summary>
    public int Waiting;
    /// <summary>Rows received that this database refused (kept in `sync_failed`, tried again at each pull) instead of
    /// stopping the whole pull on them.</summary>
    public int Failed;
    public List<string> Failures { get; } = new();
    /// <summary>Items deleted on one side and edited on the other, kept by edit-beats-delete (for a one-line notice).</summary>
    public List<SyncRevived> Revived { get; } = new();
    /// <summary>Nothing was sent: <see cref="SyncEngine.ConfirmPush"/> said to wait (a device back after a long time).</summary>
    public bool PushHeld;
    /// <summary>The hub was put back from a backup (its journal id changed): this device started over with it.</summary>
    public bool HubRestored;
    public long Cursor;
    public bool NothingToDo => Inserted + Updated + Deleted + Adopted + Pushed + PushedDeletes == 0;
    public override string ToString() =>
        $"recu {Pulled} (ajouts {Inserted}, modifs {Updated}, suppressions {Deleted}, reconnus {Adopted}) ; " +
        $"envoye {Pushed} (dont suppressions {PushedDeletes}) ; conflits {Conflicts} (versions mises de cote {SetAside}) ; curseur {Cursor}" +
        (Failed > 0 ? $" ; lignes refusees par la base {Failed}" : "") +
        (HubRestored ? " ; serveur remis depuis une sauvegarde : tout renvoye" : "");
}

/// <summary>An item deleted on one device and edited on another: the edit won, the item stays (`DeletedHere`: it was
/// deleted on this device and comes back; otherwise the delete came from `Device`).</summary>
public sealed record SyncRevived(string EntityType, string SyncId, string Label, bool DeletedHere, string Device);

/// <summary>A version that lost a field-level conflict, kept so nothing is lost silently.</summary>
public sealed record SyncConflict(long Id, string EntityType, long? LocalId, string Label, string Field, string? KeptValue, string? LostValue, string LostDevice, string CreatedAt);

/// <summary>Raised instead of doing something that looks like a mistake (see MaxDeleteShare).</summary>
public sealed class SyncSafetyException(string message, int brakeDeletes = 0) : Exception(message)
{
    /// <summary>The delete brake stopped the run (see MaxDeleteShare): this many deletions wait. 0 = another safety stop.
    /// The way out, when they are wanted: « C'était voulu : envoyer ces suppressions » (SyncEngine.AllowMassDelete, once).</summary>
    public int BrakeDeletes { get; } = brakeDeletes;
}

/// <summary>
/// Keeps the tables listed in `tables` of one local SQLite database in step with the hub.
///
/// The existing tables are not altered and the app's repositories are not involved: the engine
/// compares each row with what it last synchronised (a hash kept in `sync_map`) and derives what
/// to send. A row is the durable truth, the "outbox" is recomputed at every run, so a crash or a
/// cut connection loses nothing and resending is harmless (the mutation id is derived from the
/// content).
///
/// Conflict policy, when a row changed here AND on the hub since the last sync:
///  - merged field by field against the last synchronised version (kept in `sync_map.synced_values`):
///    a field only one side touched takes that side's value;
///  - a field both sides changed keeps this device's value, and the other one is written to
///    `sync_conflict` so the user can read it and take it back: nothing is lost silently;
///  - an edit beats a delete, whichever side did which.
/// The Kotlin engine (android/.../sync/SyncEngine.kt) follows the same rules: change both together.
/// </summary>
public sealed class SyncEngine
{
    private const int PullPage = 500;
    private const int PushBatch = 200;

    private readonly string _connectionString;
    private readonly IRowTransport _hub;
    private readonly IReadOnlyList<SyncTable> _tables;

    /// <summary>Safety brake: a run that would delete more than this share of a table's synchronised
    /// rows on the hub (and more than `MinDeletesForBrake`) stops instead. A database swapped under
    /// the engine looks exactly like "the user deleted everything".</summary>
    public double MaxDeleteShare { get; set; } = 0.90;
    public int MinDeletesForBrake { get; set; } = 50; // a small store (a new profile) emptying most of its rows is ordinary use

    /// <summary>The user said the deletions the brake stopped are wanted (« C'était voulu ») : this run sends them. Set for one run.</summary>
    public bool AllowMassDelete { get; set; }

    /// <summary>Receive only: nothing is sent to the hub (for checks on a copy of a real database).</summary>
    public bool PullOnly { get; set; }

    /// <summary>Asked once, after the first pull and before anything is sent: false = send nothing this run
    /// (<see cref="SyncReport.PushHeld"/>). `report.Conflicts` then counts this device's changes that met changes made
    /// elsewhere meanwhile. Null = always send.</summary>
    public Func<SyncReport, bool>? ConfirmPush { get; set; }

    /// <summary>The clock edits are dated with (UTC; the smoke test sets it).</summary>
    public Func<DateTime> UtcNow { get; set; } = () => DateTime.UtcNow;

    /// <summary>
    /// The key a row carries on the wire, beside its columns, for when this device's version was last edited (UTC,
    /// ISO 8601). The receiving side compares it with its own: on a field both changed, the latest edit wins. Not a
    /// column: every version (older ones included) reads only the columns it knows and ignores it. Same key on the phone.
    /// </summary>
    public const string EditedAtKey = "_editedAt";

    private static string Iso(DateTime utc) => DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);

    private static DateTime? ParseUtc(string? s) =>
        s is not null && DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var at) ? at : null;

    /// <summary>The edit time a received row carries, null when it has none (an older app, the hub's own rows).</summary>
    private static DateTime? EditedAtOf(JsonElement? payload) =>
        payload is { ValueKind: JsonValueKind.Object } p && p.TryGetProperty(EditedAtKey, out var v) && v.ValueKind == JsonValueKind.String ? ParseUtc(v.GetString()) : null;

    /// <summary>
    /// Dates this device's edits: a linked row whose content differs from what was last synchronised, and from what
    /// was last seen here, was edited since: `edited_at` = now. Run at the start of each sync and by PendingCount
    /// (which the apps call every 30 s while the hub cannot be reached), so an edit made offline is dated when it was
    /// made, within that delay, not when the hub comes back.
    /// </summary>
    private static void StampEdits(SqliteConnection db, List<TableInfo> tables, DateTime utcNow)
    {
        var now = Iso(utcNow);
        using var tx = db.BeginTransaction();
        foreach (var t in tables)
        {
            var known = new Dictionary<long, (string SyncId, long Rev, string? Synced, string? Seen, string? Values)>();
            using (var cmd = Cmd(db, tx, "SELECT local_id, sync_id, rev, synced_hash, seen_hash, synced_values FROM sync_map WHERE entity_type = $t AND alias = 0 AND deleted = 0 AND local_id IS NOT NULL", ("$t", t.Def.EntityType)))
            using (var r = cmd.ExecuteReader())
                while (r.Read()) known[r.GetInt64(0)] = (r.GetString(1), r.GetInt64(2), r.IsDBNull(3) ? null : r.GetString(3), r.IsDBNull(4) ? null : r.GetString(4), r.IsDBNull(5) ? null : r.GetString(5));
            var toFill = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var (id, values) in t.ReadAll(db, tx).ToList())
            {
                if (!known.TryGetValue(id, out var m)) continue;
                var json = TableInfo.Canonical(values);
                var hash = Sha(json);
                if (hash == m.Synced) continue;
                // A column this row was never synchronised with (added by an update of the app), still empty here: not an
                // edit. When it is the only difference the row is written down as in step again, and the column is filled
                // from the hub below (FillNewColumnsAsync) instead of its emptiness being sent over the other side's value.
                if (m.Synced is not null && m.Values is not null)
                {
                    var ancestor = t.Project(Parse(m.Values));
                    var added = values.Keys.Where(k => !ancestor.ContainsKey(k)).ToList();
                    var emptyAdded = added.Where(k => IsEmpty(values[k])).ToList();
                    toFill.UnionWith(emptyAdded);
                    if (added.Count > 0 && emptyAdded.Count == added.Count && ancestor.All(kv => Equals(values.GetValueOrDefault(kv.Key), kv.Value)))
                    {
                        MapEntry.Upsert(db, tx, t.Def.EntityType, m.SyncId, id, m.Rev, json, false);
                        continue;
                    }
                }
                if (hash == m.Seen) continue;
                Exec(db, tx, "UPDATE sync_map SET edited_at = $at, seen_hash = $h WHERE entity_type = $t AND sync_id = $s",
                    ("$at", now), ("$h", hash), ("$t", t.Def.EntityType), ("$s", m.SyncId));
            }
            if (toFill.Count > 0) AddToFill(db, tx, t.Def.EntityType, toFill);
        }
        tx.Commit();
    }

    // ---- Columns added by an update of the app (TransitionStep.DoneAt, 2026-12-09). A device that gets the column after
    // another one has filled it must not take its own emptiness for an edit (StampEdits), and must then get the values
    // from the hub: those rows are older than its revision of them, so the journal will not bring them again.
    // `sync_state.fill:<type>` lists the columns waiting for that (the per-table "caught up" marker of new columns).

    private const string FillKey = "fill:";

    private static void AddToFill(SqliteConnection db, SqliteTransaction tx, string type, IEnumerable<string> columns)
    {
        using var cmd = Cmd(db, tx, "SELECT value FROM sync_state WHERE key = $k", ("$k", FillKey + type));
        var set = new SortedSet<string>((cmd.ExecuteScalar() as string ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries), StringComparer.Ordinal);
        var before = set.Count;
        set.UnionWith(columns);
        if (set.Count == before) return;
        Exec(db, tx, "INSERT INTO sync_state(key, value) VALUES ($k, $v) ON CONFLICT(key) DO UPDATE SET value = excluded.value",
            ("$k", FillKey + type), ("$v", string.Join(",", set)));
    }

    /// <summary>Fills the columns listed in `fill:<type>` from the hub's current state, where they are empty here (the row
    /// was in step, or edited here in other columns: the hub's value is then sent back with the edit). Then forgets them.</summary>
    private async Task FillNewColumnsAsync(SqliteConnection db, List<TableInfo> tables, SyncReport report, CancellationToken ct)
    {
        foreach (var t in tables)
        {
            string? listed;
            using (var cmd = Cmd(db, null, "SELECT value FROM sync_state WHERE key = $k", ("$k", FillKey + t.Def.EntityType)))
                listed = cmd.ExecuteScalar() as string;
            if (listed is null) continue;
            var columns = listed.Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
            // The hub's latest version of each entity: its listing, or the journal through a transport without one.
            var latest = new Dictionary<string, (long Rev, string Device, JsonElement Payload)>(StringComparer.Ordinal);
            var listedAll = true;
            for (string? after = null; ;)
            {
                var page = await _hub.SnapshotAsync(t.Def.EntityType, after, PullPage, ct);
                if (page is null) { listedAll = false; break; }
                foreach (var e in page.Entities.Where(e => e.EntityType == t.Def.EntityType && !e.Deleted && e.Payload is not null))
                    latest[e.EntityId] = (e.Rev, e.LastDevice, e.Payload!.Value);
                if (!page.HasMore || page.NextAfterId is null) break;
                after = page.NextAfterId;
            }
            if (!listedAll)
            {
                latest.Clear();
                var stop = GetCursor(db);
                for (long since = 0; since < stop;)
                {
                    var page = await _hub.PullAsync(since, PullPage, ct);
                    foreach (var row in page.Rows.Where(r => r.EntityType == t.Def.EntityType))
                        if (row.Deleted || row.Payload is null) latest.Remove(row.EntityId);
                        else latest[row.EntityId] = (row.Rev, row.DeviceId, row.Payload.Value);
                    if (!page.HasMore || page.NextCursor <= since) break;
                    since = page.NextCursor;
                }
            }
            using (var tx = db.BeginTransaction())
            {
                foreach (var (syncId, e) in latest)
                    Guarded(db, tx, t.Def.EntityType, syncId, e.Rev, e.Payload.GetRawText(), e.Device, report,
                        () => FillRow(db, tx, t, syncId, e.Payload, columns, report));
                Exec(db, tx, "DELETE FROM sync_state WHERE key = $k", ("$k", FillKey + t.Def.EntityType));
                tx.Commit();
            }
        }
    }

    private static void FillRow(SqliteConnection db, SqliteTransaction tx, TableInfo t, string syncId, JsonElement payload, HashSet<string> columns, SyncReport report)
    {
        var map = MapEntry.BySyncId(db, tx, t.Def.EntityType, syncId);
        if (map is null || map.Deleted || map.LocalId is not { } id) return;
        var local = t.ReadRow(db, tx, id);
        if (local is null) return;
        var theirs = FromWire(db, tx, t, t.Project(payload), out _);
        if (theirs is null) return; // points at something not here yet: the column stays as it is
        var take = new SortedDictionary<string, object?>(StringComparer.Ordinal);
        foreach (var c in columns)
            if (local.TryGetValue(c, out var ours) && IsEmpty(ours) && theirs.TryGetValue(c, out var v) && !IsEmpty(v)) take[c] = v;
        if (take.Count == 0) return;
        var clean = Sha(TableInfo.Canonical(local)) == map.SyncedHash;
        t.Update(db, tx, id, take);
        // In step before: still in step (what the hub holds). Edited here: the edit goes with the hub's value.
        if (clean) MapEntry.Upsert(db, tx, t.Def.EntityType, syncId, id, map.Rev, t.JsonOfRow(db, tx, id), false);
        report.Updated++;
    }

    public SyncEngine(string dbPath, IRowTransport hub, IReadOnlyList<SyncTable> tables)
    {
        _connectionString = SyncDatabase.ConnectionString(dbPath);
        _hub = hub;
        _tables = tables;
    }

    public async Task<SyncReport> RunAsync(CancellationToken ct = default)
    {
        var report = new SyncReport();
        using var db = SyncDatabase.Open(_connectionString);
        EnsureSchema(db);
        var tables = _tables.Select(t => TableInfo.Load(db, t)).Where(t => t is not null).Select(t => t!).ToList();
        foreach (var t in tables) { t.All = tables; t.NormalizeDecimalText(db); }
        foreach (var t in tables) BackfillAncestors(db, t);
        foreach (var t in tables) RepairTextRefs(db, t);
        StampEdits(db, tables, UtcNow());

        // A database that has read nothing yet gets every type's rows from the journal itself.
        if (GetCursor(db) == 0) SetCaughtUp(db, tables);
        await PullAsync(db, tables, report, ct);
        await CatchUpAsync(db, tables, report, ct);
        await FillNewColumnsAsync(db, tables, report, ct);
        if (!PullOnly && ConfirmPush is { } confirm && !confirm(report)) report.PushHeld = true;
        for (var round = 0; round < 4 && !PullOnly && !report.PushHeld; round++)
        {
            _scanLinked = _scanDeleted = 0;
            var pending = tables.SelectMany(t => Scan(db, t)).ToList();
            CheckDeleteBrake();
            if (pending.Count == 0) break;
            var conflicts = await PushAsync(db, pending, report, ct);
            await PullAsync(db, tables, report, ct);
            if (conflicts == 0) break; // otherwise: rebased on the hub's revision, send again
        }
        report.Cursor = GetCursor(db);
        using (var failed = Cmd(db, null, "SELECT COUNT(*) FROM sync_failed"))
            report.Failed = (int)(long)failed.ExecuteScalar()!; // rows still refused after this run (see Guarded)
        return report;
    }

    // ------------------------------------------------------------------ schema & state

    private static void EnsureSchema(SqliteConnection db)
    {
        Exec(db, null, """
            CREATE TABLE IF NOT EXISTS sync_map(
                entity_type TEXT    NOT NULL,
                sync_id     TEXT    NOT NULL,   -- the entity's id on the hub, same on every device
                local_id    INTEGER,            -- this database's row id; NULL once deleted
                rev         INTEGER NOT NULL,   -- hub revision this device last saw
                synced_hash TEXT,               -- hash of the row as last synchronised; NULL = never sent
                deleted     INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY(entity_type, sync_id)
            );
            CREATE INDEX IF NOT EXISTS sync_map_local ON sync_map(entity_type, local_id);
            CREATE TABLE IF NOT EXISTS sync_state(key TEXT PRIMARY KEY, value TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS sync_deferred(
                id          INTEGER PRIMARY KEY AUTOINCREMENT,
                entity_type TEXT NOT NULL,
                sync_id     TEXT NOT NULL,
                rev         INTEGER NOT NULL,
                payload     TEXT NOT NULL,      -- as received: it points at an item not here yet
                device      TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS sync_conflict(
                id          INTEGER PRIMARY KEY AUTOINCREMENT,
                entity_type TEXT NOT NULL,
                sync_id     TEXT NOT NULL,
                local_id    INTEGER,
                label       TEXT NOT NULL,      -- the row's title at the time, to recognise it
                field       TEXT NOT NULL,
                kept_value  TEXT,               -- what this device kept
                lost_value  TEXT,               -- what the other device had written
                lost_device TEXT NOT NULL,
                created_at  TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS sync_failed(
                id          INTEGER PRIMARY KEY AUTOINCREMENT,
                entity_type TEXT NOT NULL,
                sync_id     TEXT NOT NULL,
                rev         INTEGER NOT NULL,
                payload     TEXT,               -- as received; NULL = a delete
                device      TEXT NOT NULL,
                error       TEXT NOT NULL,      -- what the database said
                created_at  TEXT NOT NULL
            );
            """);
        // The row as last synchronised (canonical JSON): the common ancestor of a field-by-field merge.
        using var cmd = Cmd(db, null, "SELECT COUNT(*) FROM pragma_table_info('sync_map') WHERE name = 'synced_values'");
        if ((long)cmd.ExecuteScalar()! == 0) Exec(db, null, "ALTER TABLE sync_map ADD COLUMN synced_values TEXT");
        // An alias: a second hub entity for a row already linked here (two devices each created "the same" row
        // before they knew of each other, e.g. the same music file). Changes to it are applied to that row;
        // this device only ever sends under the row's own (non-alias) entity.
        using var hasAlias = Cmd(db, null, "SELECT COUNT(*) FROM pragma_table_info('sync_map') WHERE name = 'alias'");
        if ((long)hasAlias.ExecuteScalar()! == 0) Exec(db, null, "ALTER TABLE sync_map ADD COLUMN alias INTEGER NOT NULL DEFAULT 0");
        // The row id an entity last had here, kept after a delete (see MapEntry.LastLocalId).
        using var hasLast = Cmd(db, null, "SELECT COUNT(*) FROM pragma_table_info('sync_map') WHERE name = 'last_local_id'");
        if ((long)hasLast.ExecuteScalar()! == 0) Exec(db, null, "ALTER TABLE sync_map ADD COLUMN last_local_id INTEGER");
        // When this device's version of a row was last edited (UTC, ISO 8601) and the row's hash then (see StampEdits).
        using var hasEdited = Cmd(db, null, "SELECT COUNT(*) FROM pragma_table_info('sync_map') WHERE name = 'edited_at'");
        if ((long)hasEdited.ExecuteScalar()! == 0) { Exec(db, null, "ALTER TABLE sync_map ADD COLUMN edited_at TEXT"); Exec(db, null, "ALTER TABLE sync_map ADD COLUMN seen_hash TEXT"); }
        // The device whose version was kept when this device's own was set aside (the card names it).
        using var hasKept = Cmd(db, null, "SELECT COUNT(*) FROM pragma_table_info('sync_conflict') WHERE name = 'kept_device'");
        if ((long)hasKept.ExecuteScalar()! == 0) Exec(db, null, "ALTER TABLE sync_conflict ADD COLUMN kept_device TEXT");
    }

    /// <summary>
    /// The synchronised content of a database as it would travel: one line per row, references
    /// written as sync ids, sorted. Two databases that hold the same data give the same list whatever
    /// their row ids - once each has synchronised (before that, nothing has a sync id and references
    /// read as empty). For checks and rehearsals; changes no data (creates the bookkeeping tables).
    /// </summary>
    public static List<string> WireDump(string dbPath, IReadOnlyList<SyncTable> tables)
    {
        using var db = SyncDatabase.Open(SyncDatabase.ConnectionString(dbPath));
        EnsureSchema(db);
        var infos = tables.Select(d => TableInfo.Load(db, d)).Where(t => t is not null).Select(t => t!).ToList();
        var lines = new List<string>();
        using var tx = db.BeginTransaction();
        foreach (var t in infos)
            foreach (var (_, values) in t.ReadAll(db, tx).ToList())
                lines.Add($"{t.Def.EntityType}|{ToWire(db, tx, t, values)}");
        lines.Sort(StringComparer.Ordinal);
        return lines;
    }

    /// <summary>Where this database stopped reading the hub's journal (0 = never read).</summary>
    public static long LocalCursor(string dbPath)
    {
        using var db = SyncDatabase.Open(SyncDatabase.ConnectionString(dbPath));
        EnsureSchema(db);
        return GetCursor(db);
    }

    /// <summary>
    /// Starts the exchange over with the hub as it is now (a new or reset hub, or one restored from an old backup):
    /// the journal is read again from the start and every row of this database is sent again, on top of whatever
    /// the hub holds (merged field by field where it changed there too). Sync ids are kept, so a hub that still
    /// knows a row recognises it instead of getting a copy. Nothing is deleted, here or on the hub. Same as the phone.
    /// </summary>
    public static void ResetForHub(string dbPath, IReadOnlyList<SyncTable>? tables = null)
    {
        using var db = SyncDatabase.Open(SyncDatabase.ConnectionString(dbPath));
        EnsureSchema(db);
        using var tx = db.BeginTransaction();
        if (tables is not null) ForgetPendingDeletes(db, tx, tables);
        // What the hub holds up to where this device had read is not newer than this device's rows: sent on top, as before.
        ResetState(db, tx, GetCursor(db, tx));
        tx.Commit();
    }

    /// <summary>
    /// « Réinitialiser » by hand (`tables` given): rows gone from this database since the last sync are not sent as
    /// deletions any more (what the delete brake stopped stays stopped); they come back from the hub instead, as rows
    /// this database never had. Without this a device stopped by the brake stayed stopped after a reset.
    /// </summary>
    private static void ForgetPendingDeletes(SqliteConnection db, SqliteTransaction tx, IReadOnlyList<SyncTable> tables)
    {
        foreach (var t in tables)
        {
            using (var exists = Cmd(db, tx, "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = $n", ("$n", t.Table)))
                if ((long)exists.ExecuteScalar()! == 0) continue;
            Exec(db, tx, $"DELETE FROM sync_map WHERE entity_type = $t AND deleted = 0 AND local_id IS NOT NULL AND local_id NOT IN (SELECT rowid FROM \"{t.Table}\")",
                ("$t", t.EntityType));
        }
    }

    /// <summary>
    /// Starts over with the hub (see ResetForHub). `floor`: the journal rows at or below it are older than this device's
    /// rows (a restored backup's, or what this device had already read): they only give their revision, and this device's
    /// version goes on top of them (StaleAfterReset); a row this device deleted since is deleted there again. The rows
    /// above it were written after the restore by another device: every revision is forgotten (rev = 0) so they are
    /// merged against the last synchronised version, the newer edit winning, instead of being skipped and overwritten
    /// by this device's older copy (MergeAfterReset). Same as the phone.
    /// </summary>
    private static void ResetState(SqliteConnection db, SqliteTransaction tx, long floor)
    {
        // "Not sent as it is": the next scan sends every live row again. synced_values stays: the ancestor of the merge.
        Exec(db, tx, "UPDATE sync_map SET synced_hash = NULL WHERE deleted = 0 AND local_id IS NOT NULL");
        Exec(db, tx, "UPDATE sync_map SET rev = 0");
        Exec(db, tx, "DELETE FROM sync_state WHERE key IN ('cursor', $k)", ("$k", CaughtUpKey));
        Exec(db, tx, "INSERT INTO sync_state(key, value) VALUES ($k, $v) ON CONFLICT(key) DO UPDATE SET value = excluded.value",
            ("$k", RestoreFloorKey), ("$v", floor.ToString(CultureInfo.InvariantCulture)));
        Exec(db, tx, "DELETE FROM sync_deferred");
        // Rows refused under the old journal: the journal read again brings them back (and their revisions mean nothing now).
        Exec(db, tx, "DELETE FROM sync_failed");
    }

    private const string RestoreFloorKey = "restore_floor";
    /// <summary>synced_hash of a row deleted here that the restored hub still holds: its delete is sent again (Scan).</summary>
    private const string ResendDelete = "resend-delete";

    private static long? GetRestoreFloor(SqliteConnection db, SqliteTransaction? tx)
    {
        using var cmd = Cmd(db, tx, "SELECT value FROM sync_state WHERE key = $k", ("$k", RestoreFloorKey));
        return cmd.ExecuteScalar() is string s ? long.Parse(s, CultureInfo.InvariantCulture) : null;
    }

    /// <summary>
    /// A journal row read again after a reset, at or below the floor (see ResetState): older than this device's version.
    /// Its revision is taken (this device's version then goes on top of it), nothing else; a row deleted here and alive
    /// there gets its delete sent again. False when the row is to be applied as usual.
    /// </summary>
    private static bool StaleAfterReset(SqliteConnection db, SqliteTransaction tx, HubLogRow row, long? floor)
    {
        if (floor is not { } f || row.Seq <= 0 || row.Seq > f) return false;
        var map = MapEntry.BySyncId(db, tx, row.EntityType, row.EntityId);
        if (map is null) return false; // never known here: applied as usual
        if (row.Rev <= map.Rev) return true;
        if (map.Deleted)
            Exec(db, tx, "UPDATE sync_map SET rev = $r, synced_hash = $h WHERE entity_type = $t AND sync_id = $s",
                ("$r", row.Rev), ("$h", row.Deleted || row.Payload is null ? null : ResendDelete), ("$t", row.EntityType), ("$s", row.EntityId));
        else
            Exec(db, tx, "UPDATE sync_map SET rev = $r WHERE entity_type = $t AND sync_id = $s", ("$r", row.Rev), ("$t", row.EntityType), ("$s", row.EntityId));
        return true;
    }

    // ---- The hub's journal id (HubStore.Journal.cs). A hub put back from a backup hands out again sequence numbers
    // this device has already read past; its journal id is new. Seen changed: start over with it (ResetState), at
    // once, without asking: nothing is deleted anywhere, everything here is sent again and merged with what the hub
    // holds. A hub that sends no id (older than this) keeps only the head_seq check below.

    private const string JournalKey = "journal_id";

    /// <summary>True when this device started over (the hub's journal is not the one it last synchronised with).</summary>
    private static bool FollowJournal(SqliteConnection db, HubPullResponse page)
    {
        var journalId = page.JournalId;
        if (string.IsNullOrEmpty(journalId)) return false;
        using var tx = db.BeginTransaction();
        using var cmd = Cmd(db, tx, "SELECT value FROM sync_state WHERE key = $k", ("$k", JournalKey));
        var known = cmd.ExecuteScalar() as string;
        var restart = known is not null && known != journalId;
        // The backup's rows that this device had read are older than its own (see ResetState). Where the backup ends is
        // told by the hub; an older hub does not say: its head now (rows another device sent meanwhile then count as old).
        if (restart) ResetState(db, tx, Math.Min(GetCursor(db, tx), page.JournalBase ?? page.HeadSeq));
        if (known != journalId)
            Exec(db, tx, "INSERT INTO sync_state(key, value) VALUES ($k, $v) ON CONFLICT(key) DO UPDATE SET value = excluded.value",
                ("$k", JournalKey), ("$v", journalId));
        tx.Commit();
        return restart;
    }

    /// <summary>The versions set aside by field-level conflicts, newest first.</summary>
    public static List<SyncConflict> Conflicts(string dbPath)
    {
        using var db = SyncDatabase.Open(SyncDatabase.ConnectionString(dbPath));
        var list = new List<SyncConflict>();
        using var exists = Cmd(db, null, "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'sync_conflict'");
        if ((long)exists.ExecuteScalar()! == 0) return list;
        using var cmd = Cmd(db, null, "SELECT id, entity_type, local_id, label, field, kept_value, lost_value, lost_device, created_at FROM sync_conflict WHERE field <> '' ORDER BY id DESC");
        using var r = cmd.ExecuteReader();
        while (r.Read())
            list.Add(new SyncConflict(r.GetInt64(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetInt64(2), r.GetString(3), r.GetString(4),
                r.IsDBNull(5) ? null : r.GetString(5), r.IsDBNull(6) ? null : r.GetString(6), r.GetString(7), r.GetString(8)));
        return list;
    }

    /// <summary>Forgets one set-aside version (the user has read it, or taken it back by hand).</summary>
    public static void DismissConflict(string dbPath, long id)
    {
        using var db = SyncDatabase.Open(SyncDatabase.ConnectionString(dbPath));
        Exec(db, null, "DELETE FROM sync_conflict WHERE id = $id", ("$id", id));
    }

    /// <summary>
    /// How many changes of this database the next run would send (rows added, changed or deleted since they were last
    /// synchronised), counted the way the scan sees them. For the sync line (« 3 changements
    /// à envoyer ») when the hub cannot be reached. 0 for a database that never synchronised. The only thing it writes:
    /// the time of the edits it finds (StampEdits), so that an edit made offline keeps its own time.
    /// </summary>
    public static int PendingCount(string dbPath, IReadOnlyList<SyncTable> tables, DateTime? utcNow = null)
    {
        using var db = SyncDatabase.Open(SyncDatabase.ConnectionString(dbPath));
        using (var exists = Cmd(db, null, "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'sync_map'"))
            if ((long)exists.ExecuteScalar()! == 0) return 0;
        EnsureSchema(db);
        var infos = tables.Select(t => TableInfo.Load(db, t)).Where(t => t is not null).Select(t => t!).ToList();
        foreach (var t in infos) t.All = infos;
        var count = 0;
        StampEdits(db, infos, utcNow ?? DateTime.UtcNow);
        using var tx = db.BeginTransaction();
        foreach (var t in infos)
        {
            var byLocal = new Dictionary<long, MapEntry>();
            foreach (var m in MapEntry.All(db, tx, t.Def.EntityType))
                if (m.LocalId is { } local && !m.Deleted) byLocal[local] = m;
            var seen = new HashSet<long>();
            foreach (var (id, values) in t.ReadAll(db, tx))
            {
                seen.Add(id);
                if (!byLocal.TryGetValue(id, out var map) || map.SyncedHash != Sha(TableInfo.Canonical(values))) count++;
            }
            count += byLocal.Keys.Count(k => !seen.Contains(k));
        }
        tx.Rollback();
        return count;
    }

    private static long GetCursor(SqliteConnection db, SqliteTransaction? tx = null)
    {
        using var cmd = Cmd(db, tx, "SELECT value FROM sync_state WHERE key = 'cursor'");
        return cmd.ExecuteScalar() is string s ? long.Parse(s, CultureInfo.InvariantCulture) : 0;
    }

    private static void SetCursor(SqliteConnection db, SqliteTransaction tx, long cursor) =>
        Exec(db, tx, "INSERT INTO sync_state(key, value) VALUES ('cursor', $v) ON CONFLICT(key) DO UPDATE SET value = excluded.value",
            ("$v", cursor.ToString(CultureInfo.InvariantCulture)));

    // ------------------------------------------------------------------ pull

    private async Task PullAsync(SqliteConnection db, List<TableInfo> tables, SyncReport report, CancellationToken ct)
    {
        while (true)
        {
            var cursor = GetCursor(db);
            var page = await _hub.PullAsync(cursor, PullPage, ct);
            if (FollowJournal(db, page))
            {
                report.HubRestored = true;
                SetCaughtUp(db, tables); // read from the start of the journal: every type comes with it
                continue;
            }
            if (page.HeadSeq < cursor)
                throw new SyncSafetyException(
                    $"Le serveur est en retard sur cet appareil (serveur : {page.HeadSeq}, ici : {cursor}). " +
                    "Ce n'est pas le même serveur, ou il a été réinitialisé. Rien n'a été modifié. " +
                    "Si c'est voulu : « Réinitialiser la synchro » dans les réglages de synchro.");

            using (var tx = db.BeginTransaction())
            {
                var floor = GetRestoreFloor(db, tx);
                foreach (var row in page.Rows)
                {
                    var table = tables.FirstOrDefault(t => t.Def.EntityType == row.EntityType);
                    if (table is null) continue; // a type this device does not synchronise
                    report.Pulled++;
                    if (StaleAfterReset(db, tx, row, floor)) continue;
                    ApplyGuarded(db, tx, table, row, report);
                }
                RetryDeferred(db, tx, tables, report);
                SetCursor(db, tx, page.NextCursor);
                if (floor is { } f && page.NextCursor >= f) Exec(db, tx, "DELETE FROM sync_state WHERE key = $k", ("$k", RestoreFloorKey));
                tx.Commit();
            }
            if (!page.HasMore) break;
        }
    }

    // ---- Types this database did not synchronise until now.
    //
    // The pull skips rows of a type the running version does not list (or whose table is not in this database
    // yet) and moves its cursor past them: when a later version adds that type, those rows would never arrive
    // (2026-11-25 MusicTrack, 2026-11-30 QuickNote). `sync_state.caught_up` lists the types this database was
    // last synchronised with; a type that is not in it gets its existing rows fetched once from the hub's current
    // state and applied like any incoming row (what this device already has is recognised, not duplicated).

    private const string CaughtUpKey = "caught_up";

    /// <summary>The types recorded as caught up; null = never recorded (a database synchronised by an engine
    /// older than this list: any of its types may have been skipped).</summary>
    private static HashSet<string>? GetCaughtUp(SqliteConnection db)
    {
        using var cmd = Cmd(db, null, "SELECT value FROM sync_state WHERE key = $k", ("$k", CaughtUpKey));
        return cmd.ExecuteScalar() is string s ? s.Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal) : null;
    }

    private static void SetCaughtUp(SqliteConnection db, List<TableInfo> tables) =>
        Exec(db, null, "INSERT INTO sync_state(key, value) VALUES ($k, $v) ON CONFLICT(key) DO UPDATE SET value = excluded.value",
            ("$k", CaughtUpKey), ("$v", string.Join(",", tables.Select(t => t.Def.EntityType).Order(StringComparer.Ordinal))));

    private async Task CatchUpAsync(SqliteConnection db, List<TableInfo> tables, SyncReport report, CancellationToken ct)
    {
        var done = GetCaughtUp(db);
        var missing = tables.Where(t => done is null || !done.Contains(t.Def.EntityType)).ToList();
        var replay = new List<TableInfo>();
        foreach (var t in missing)
        {
            for (string? after = null; ;)
            {
                var page = await _hub.SnapshotAsync(t.Def.EntityType, after, PullPage, ct);
                if (page is null) { replay.Add(t); break; } // no listing on this transport: the journal, below
                using (var tx = db.BeginTransaction())
                {
                    foreach (var e in page.Entities.Where(e => e.EntityType == t.Def.EntityType))
                    {
                        report.Pulled++;
                        ApplyGuarded(db, tx, t, new HubLogRow(0, e.EntityType, e.EntityId, e.Rev, e.LastDevice, e.Deleted ? null : e.Payload, e.Deleted), report);
                    }
                    RetryDeferred(db, tx, tables, report);
                    tx.Commit();
                }
                if (!page.HasMore || page.NextAfterId is null) break;
                after = page.NextAfterId;
            }
        }
        if (replay.Count > 0)
        {
            // The whole journal again, keeping only those types (what this device already has is skipped by revision).
            var stop = GetCursor(db);
            for (long since = 0; since < stop;)
            {
                var page = await _hub.PullAsync(since, PullPage, ct);
                using (var tx = db.BeginTransaction())
                {
                    foreach (var row in page.Rows)
                    {
                        var t = replay.FirstOrDefault(x => x.Def.EntityType == row.EntityType);
                        if (t is null) continue;
                        report.Pulled++;
                        ApplyGuarded(db, tx, t, row, report);
                    }
                    RetryDeferred(db, tx, tables, report);
                    tx.Commit();
                }
                if (!page.HasMore || page.NextCursor <= since) break;
                since = page.NextCursor;
            }
        }
        if (done is null || !done.SetEquals(tables.Select(t => t.Def.EntityType))) SetCaughtUp(db, tables);
    }

    private static void Apply(SqliteConnection db, SqliteTransaction tx, TableInfo t, HubLogRow row, SyncReport report)
    {
        if (row.Deleted || row.Payload is null) { ApplyRemote(db, tx, t, row.EntityId, row.Rev, null, row.DeviceId, report); return; }
        var payload = FromWire(db, tx, t, t.Project(row.Payload.Value), out var orphan);
        if (orphan)
        {
            // A link it cannot live without points at nothing (its parent was deleted): it is deleted too.
            ApplyRemote(db, tx, t, row.EntityId, row.Rev, null, row.DeviceId, report);
            return;
        }
        if (payload is null)
        {
            // It points at an item that has not arrived yet: kept as received, applied once it has.
            Exec(db, tx, "INSERT INTO sync_deferred(entity_type, sync_id, rev, payload, device) VALUES ($t, $s, $r, $p, $d)",
                ("$t", row.EntityType), ("$s", row.EntityId), ("$r", row.Rev), ("$p", row.Payload.Value.GetRawText()), ("$d", row.DeviceId));
            return;
        }
        ApplyRemote(db, tx, t, row.EntityId, row.Rev, payload, row.DeviceId, report, EditedAtOf(row.Payload));
    }

    /// <summary>
    /// Applies one received row so that a row this database refuses (a constraint the hub does not know about) cannot
    /// stop the whole pull: its changes are undone, it is written down in `sync_failed` and the pull goes on. It is
    /// tried again at each pull (RetryFailed) until it goes in or a newer revision replaces it.
    /// `failedId`: the `sync_failed` row being retried (its error is updated instead of a new row being added).
    /// </summary>
    private static bool Guarded(SqliteConnection db, SqliteTransaction tx, string type, string syncId, long rev, string? payload, string device,
        SyncReport report, Action apply, long? failedId = null)
    {
        tx.Save("sync_row");
        try
        {
            apply();
            tx.Release("sync_row");
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            tx.Rollback("sync_row");
            tx.Release("sync_row");
            if (failedId is { } id)
                Exec(db, tx, "UPDATE sync_failed SET error = $e WHERE id = $id", ("$e", ex.Message), ("$id", id));
            else
                Exec(db, tx, """
                    INSERT INTO sync_failed(entity_type, sync_id, rev, payload, device, error, created_at)
                    VALUES ($t, $s, $r, $p, $d, $e, $at)
                    """, ("$t", type), ("$s", syncId), ("$r", rev), ("$p", payload), ("$d", device), ("$e", ex.Message),
                    ("$at", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")));
            if (failedId is null) report.Failures.Add($"{type} {syncId} : {ex.Message}");
            System.Diagnostics.Trace.WriteLine($"[sync] ligne refusee {type} {syncId} rev {rev} : {ex.Message}");
            return false;
        }
    }

    private static void ApplyGuarded(SqliteConnection db, SqliteTransaction tx, TableInfo t, HubLogRow row, SyncReport report) =>
        Guarded(db, tx, row.EntityType, row.EntityId, row.Rev, row.Deleted ? null : row.Payload?.GetRawText(), row.DeviceId, report,
            () => Apply(db, tx, t, row, report));

    /// <summary>Rows set aside because they pointed at something unknown: tried again now that more has arrived.</summary>
    private static void RetryDeferred(SqliteConnection db, SqliteTransaction tx, List<TableInfo> tables, SyncReport report)
    {
        for (var progress = true; progress;)
        {
            progress = false;
            var waiting = new List<(long Id, string Type, string SyncId, long Rev, string Payload, string Device)>();
            using (var cmd = Cmd(db, tx, "SELECT id, entity_type, sync_id, rev, payload, device FROM sync_deferred ORDER BY id"))
            using (var r = cmd.ExecuteReader())
                while (r.Read()) waiting.Add((r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetInt64(3), r.GetString(4), r.GetString(5)));
            foreach (var w in waiting)
            {
                var t = tables.FirstOrDefault(x => x.Def.EntityType == w.Type);
                var known = MapEntry.BySyncId(db, tx, w.Type, w.SyncId);
                var obsolete = t is null || (known is not null && known.Rev >= w.Rev);
                var orphan = false;
                var payload = obsolete ? null : FromWire(db, tx, t!, t!.Project(Parse(w.Payload)), out orphan);
                if (!obsolete && payload is null && !orphan) continue; // still waiting
                if (!obsolete)
                    Guarded(db, tx, w.Type, w.SyncId, w.Rev, w.Payload, w.Device, report,
                        () => ApplyRemote(db, tx, t!, w.SyncId, w.Rev, orphan ? null : payload, w.Device, report, EditedAtOf(Parse(w.Payload))));
                Exec(db, tx, "DELETE FROM sync_deferred WHERE id = $id", ("$id", w.Id));
                progress = true;
            }
        }
        RetryFailed(db, tx, tables, report);
        using var count = Cmd(db, tx, "SELECT COUNT(*) FROM sync_deferred");
        report.Waiting = (int)(long)count.ExecuteScalar()!;
    }

    /// <summary>Rows this database refused earlier (see Guarded): tried again, dropped once a newer revision is here.</summary>
    private static void RetryFailed(SqliteConnection db, SqliteTransaction tx, List<TableInfo> tables, SyncReport report)
    {
        var failed = new List<(long Id, string Type, string SyncId, long Rev, string? Payload, string Device)>();
        using (var cmd = Cmd(db, tx, "SELECT id, entity_type, sync_id, rev, payload, device FROM sync_failed ORDER BY id"))
        using (var r = cmd.ExecuteReader())
            while (r.Read()) failed.Add((r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetInt64(3), r.IsDBNull(4) ? null : r.GetString(4), r.GetString(5)));
        foreach (var f in failed)
        {
            var t = tables.FirstOrDefault(x => x.Def.EntityType == f.Type);
            var known = MapEntry.BySyncId(db, tx, f.Type, f.SyncId);
            var obsolete = t is null || (known is not null && known.Rev >= f.Rev);
            var row = new HubLogRow(0, f.Type, f.SyncId, f.Rev, f.Device, f.Payload is null ? null : Parse(f.Payload), f.Payload is null);
            if (obsolete || Guarded(db, tx, f.Type, f.SyncId, f.Rev, f.Payload, f.Device, report, () => Apply(db, tx, t!, row, report), f.Id))
                Exec(db, tx, "DELETE FROM sync_failed WHERE id = $id", ("$id", f.Id));
        }
    }

    // ---- References: row ids are local, so on the wire a reference carries the target's sync id.

    /// <summary>A row as it goes to the hub: each reference replaced by its target's sync id (null when
    /// the target does not exist here).</summary>
    private static string ToWire(SqliteConnection db, SqliteTransaction tx, TableInfo t, SortedDictionary<string, object?> values) =>
        TableInfo.Canonical(ToWireValues(db, tx, t, values));

    private static SortedDictionary<string, object?> ToWireValues(SqliteConnection db, SqliteTransaction tx, TableInfo t, SortedDictionary<string, object?> values)
    {
        var wire = new SortedDictionary<string, object?>(values, StringComparer.Ordinal);
        foreach (var (column, value) in values)
        {
            if (value is not long id || id == 0)
            {
                // A NULL in a column that cannot be empty elsewhere (CalendarEventLink.OwnerId on a migrated PC): 0.
                if (value is null && t.Def.TargetOf(column, values) is not null && t.IsRequired(column)) wire[column] = 0L;
                continue;
            }
            var target = t.Def.TargetOf(column, values);
            if (target is null) continue;
            using var cmd = Cmd(db, tx, "SELECT sync_id FROM sync_map WHERE entity_type = $t AND local_id = $l AND deleted = 0 AND alias = 0", ("$t", target), ("$l", id));
            // A link to something that does not exist here says the same as no link: null, or 0 where
            // the column cannot be empty (what the receiving side would store for null anyway). A required
            // link (SyncTable.RequiredRefs) never travels that way: the scan deletes such a row instead.
            object? syncId = cmd.ExecuteScalar() as string;
            wire[column] = syncId ?? (t.IsRequired(column) ? 0L : null);
        }
        return wire;
    }

    /// <summary>What the scan does with a row whose required links (SyncTable.RequiredRefs) are looked at.</summary>
    private enum Links { Fine, Orphan, Hold }

    /// <summary>Orphan: a required link is empty or its target row is gone from this database (deleted here, or
    /// deleted elsewhere and applied here without the cascade): the row goes too. Hold: the target is here but has no
    /// sync id yet (its table is not synchronised by this version): not sent this time, rather than with an empty link.</summary>
    private static Links CheckRequired(SqliteConnection db, SqliteTransaction tx, TableInfo t,
        SortedDictionary<string, object?> values, SortedDictionary<string, object?> wire)
    {
        var result = Links.Fine;
        foreach (var column in t.Def.RequiredRefs)
        {
            if (!values.TryGetValue(column, out var v)) continue;
            if (v is null or 0L) return Links.Orphan;
            if (wire[column] is string) continue;
            var target = t.Def.TargetOf(column, values);
            if (target is null) continue;
            if (v is not long id || !RowExists(db, tx, target, id)) return Links.Orphan;
            result = Links.Hold;
        }
        return result;
    }

    /// <summary>True when `table` holds the row `id` (or when this database has no such table: nothing to say).</summary>
    private static bool RowExists(SqliteConnection db, SqliteTransaction tx, string table, long id)
    {
        using var exists = Cmd(db, tx, "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = $n", ("$n", table));
        if ((long)exists.ExecuteScalar()! == 0) return true;
        using var cmd = Cmd(db, tx, $"SELECT COUNT(*) FROM \"{table}\" WHERE rowid = $id", ("$id", id));
        return (long)cmd.ExecuteScalar()! > 0;
    }

    /// <summary>A row as received, with each reference turned back into this database's row id.
    /// Null when one of them points at an item that is not here (yet). `orphan`: a required link
    /// (SyncTable.RequiredRefs) is empty or points at something deleted here: the row is to be deleted.</summary>
    private static SortedDictionary<string, object?>? FromWire(SqliteConnection db, SqliteTransaction tx, TableInfo t, SortedDictionary<string, object?> wire, out bool orphan)
    {
        orphan = false;
        var values = new SortedDictionary<string, object?>(wire, StringComparer.Ordinal);
        foreach (var (column, value) in wire)
        {
            var target = t.Def.TargetOf(column, wire);
            if (target is null || value is not string syncId) continue;
            using var cmd = Cmd(db, tx, "SELECT local_id FROM sync_map WHERE entity_type = $t AND sync_id = $s", ("$t", target), ("$s", syncId));
            using var r = cmd.ExecuteReader();
            if (!r.Read())
            {
                // Never heard of it: wait for it. (A required link sent empty is no reason to wait: see below.)
                if (t.Def.RequiredRefs.Contains(column) || !t.Def.RequiredRefs.Any(c => wire.TryGetValue(c, out var rv) && rv is null or 0L)) return null;
                continue;
            }
            values[column] = r.IsDBNull(0) ? null : r.GetInt64(0); // known but deleted: the link is empty
        }
        foreach (var column in t.Def.RequiredRefs)
        {
            if (!values.TryGetValue(column, out var v)) continue;
            // Empty, or a target whose sync entry is still live but whose row this database no longer has.
            if (v is null or 0L || (v is long id && t.Def.TargetOf(column, values) is { } target && !RowExists(db, tx, target, id)))
                orphan = true;
        }
        return values;
    }

    /// <summary>
    /// An item kept by edit-beats-delete. Written down in `sync_conflict` (field '': SyncNotices.Publish makes it a
    /// « revived » notice) in the same transaction as the row itself, so the notice is not lost when the run fails after
    /// this pull; also in the report, for the run's summary.
    /// </summary>
    private static void Revived(SqliteConnection db, SqliteTransaction tx, SyncReport report, SyncRevived r, long? localId)
    {
        report.Revived.Add(r);
        Exec(db, tx, """
            INSERT INTO sync_conflict(entity_type, sync_id, local_id, label, field, kept_value, lost_value, lost_device, created_at, kept_device)
            VALUES ($t, $s, $l, $label, '', NULL, NULL, $lost, $at, $kept)
            """, ("$t", r.EntityType), ("$s", r.SyncId), ("$l", localId), ("$label", r.Label),
            ("$lost", r.DeletedHere ? "cet appareil" : r.Device), ("$at", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")),
            ("$kept", r.DeletedHere ? r.Device : null));
    }

    /// <summary>Brings one entity's state on the hub (`payload` null = deleted there) into this database.</summary>
    private static void ApplyRemote(SqliteConnection db, SqliteTransaction tx, TableInfo t, string syncId, long rev,
        SortedDictionary<string, object?>? payload, string device, SyncReport report, DateTime? theirsAt = null)
    {
        var type = t.Def.EntityType;
        var map = MapEntry.BySyncId(db, tx, type, syncId);

        if (map is null)
        {
            if (payload is null) { MapEntry.Upsert(db, tx, type, syncId, null, rev, null, true); return; }

            // First contact with this entity. If an identical row is already here and not yet linked
            // (both devices started from the same data), recognise it instead of creating a twin.
            var twin = t.FindUnmappedTwin(db, tx, payload);
            if (twin is not null)
            {
                MapEntry.Upsert(db, tx, type, syncId, twin, rev, t.JsonOfRow(db, tx, twin.Value), false);
                report.Adopted++;
                return;
            }

            var sameThing = t.FindUnmappedByKey(db, tx, payload);
            if (sameThing is null && t.Def.JoinLinked && t.FindByKey(db, tx, payload, mapped: true) is { } linked)
            {
                // Already linked here under another entity: this one becomes an alias of that row, merged
                // below with no common ancestor (instead of a twin row the table may not even accept).
                MapEntry.Upsert(db, tx, type, syncId, linked, 0, null, false);
                Exec(db, tx, "UPDATE sync_map SET alias = 1 WHERE entity_type = $t AND sync_id = $s", ("$t", type), ("$s", syncId));
                map = new MapEntry(syncId, linked, 0, null, null, false);
                report.Adopted++;
            }
            else if (sameThing is null)
            {
                var id = t.Insert(db, tx, payload);
                MapEntry.Upsert(db, tx, type, syncId, id, rev, t.JsonOfRow(db, tx, id), false);
                report.Inserted++;
                return;
            }
            else
            {
                // The same thing written on both devices (two entries for one day): joined into one row
                // and merged below, with no common ancestor.
                map = new MapEntry(syncId, sameThing, 0, null, null, false);
                report.Adopted++;
            }
        }
        else if (rev <= map.Rev)
        {
            return; // already known (our own push coming back, or a replay)
        }

        var local = map.LocalId is null ? null : t.ReadRow(db, tx, map.LocalId.Value);
        var localJson = local is null ? null : TableInfo.Canonical(local);
        var locallyChanged = !map.Deleted && (local is null || Sha(localJson!) != map.SyncedHash);

        if (!locallyChanged)
        {
            // Only the hub moved: take its version.
            if (payload is null)
            {
                if (local is not null)
                {
                    if (t.Def.Table == "MusicTrack" && local.TryGetValue("FilePath", out var fp) && fp is string path) report.RemovedMusic.Add(path);
                    DeleteLocal(db, tx, t, map.LocalId!.Value);
                    report.Deleted++;
                }
                MapEntry.Upsert(db, tx, type, syncId, null, rev, null, true);
            }
            else if (local is null)
            {
                var id = t.Insert(db, tx, payload, map.LocalId ?? map.LastLocalId); // deleted here earlier, alive again on the hub
                MapEntry.Upsert(db, tx, type, syncId, id, rev, t.JsonOfRow(db, tx, id), false);
                report.Inserted++;
            }
            else
            {
                t.Update(db, tx, map.LocalId!.Value, payload);
                MapEntry.Upsert(db, tx, type, syncId, map.LocalId, rev, t.JsonOfRow(db, tx, map.LocalId.Value), false);
                report.Updated++;
            }
            return;
        }

        // ---- Both sides changed since the last sync.

        if (payload is null)
        {
            if (local is null) { MapEntry.Upsert(db, tx, type, syncId, null, rev, null, true); return; } // deleted on both sides
            // Deleted there, edited here: the edit wins. "Never sent" at the hub's revision, so the
            // scan pushes our row back on top of the delete.
            MapEntry.Upsert(db, tx, type, syncId, map.LocalId, rev, null, false);
            report.Conflicts++;
            Revived(db, tx, report, new SyncRevived(type, syncId, t.LabelOf(local), false, device), map.LocalId);
            return;
        }
        if (local is null)
        {
            // Deleted here, edited there: the edit wins, the row comes back.
            var id = t.Insert(db, tx, payload, map.LocalId ?? map.LastLocalId);
            MapEntry.Upsert(db, tx, type, syncId, id, rev, t.JsonOfRow(db, tx, id), false);
            report.Inserted++;
            report.Conflicts++;
            Revived(db, tx, report, new SyncRevived(type, syncId, t.LabelOf(payload), true, device), id);
            return;
        }
        if (payload.All(kv => Equals(local[kv.Key], kv.Value)))
        {
            // Both sides hold the same thing (typically our own push whose answer got lost).
            MapEntry.Upsert(db, tx, type, syncId, map.LocalId, rev, localJson, false);
            return;
        }

        // Field by field, against the version both sides started from.
        var ancestor = map.SyncedValues is null ? null : t.Project(Parse(map.SyncedValues));
        // Each side's edit time (UTC): the latest edit wins a field both changed (see Merge).
        var oursAt = ParseUtc(map.EditedAt);
        var (take, setAside) = Merge(local, payload, ancestor, t.Def.AllMatchColumns, t.Def.FieldGroups, oursAt, theirsAt);
        // Not synchronised since a reset (ResetState forgot the hash, kept the ancestor): see MergeAfterReset.
        if (map.SyncedHash is null && ancestor is not null)
            (take, setAside) = MergeAfterReset(take, setAside, local, payload, ancestor, t.Def.FieldGroups, oursAt, theirsAt);
        foreach (var c in setAside)
        {
            Exec(db, tx, """
                INSERT INTO sync_conflict(entity_type, sync_id, local_id, label, field, kept_value, lost_value, lost_device, created_at, kept_device)
                VALUES ($t, $s, $l, $label, $f, $kept, $lost, $dev, $at, $keptDev)
                """, ("$t", type), ("$s", syncId), ("$l", map.LocalId), ("$label", t.LabelOf(local)), ("$f", c.Field),
                ("$kept", Text(c.Kept)), ("$lost", Text(c.Lost)), ("$dev", c.LostIsOurs ? "cet appareil" : device), ("$at", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")),
                ("$keptDev", c.LostIsOurs ? device : null));
            report.SetAside++;
        }
        if (take.Count > 0) { t.Update(db, tx, map.LocalId!.Value, take); report.Updated++; }

        // What the hub holds, seen through this table's columns: the new common ancestor. Our row
        // differs from it wherever we kept our own value, so the scan pushes the merged result.
        var theirRow = new SortedDictionary<string, object?>(local, StringComparer.Ordinal);
        foreach (var (field, theirs) in payload) theirRow[field] = theirs;
        MapEntry.Upsert(db, tx, type, syncId, map.LocalId, rev, TableInfo.Canonical(theirRow), false);
        // The merged row is not a new edit of the user: it keeps the latest edit time of the two versions (so the
        // stamp does not date it « now »), and travels with it.
        if (t.JsonOfRow(db, tx, map.LocalId!.Value) is { } merged)
        {
            var at = oursAt is null ? theirsAt : theirsAt is null || oursAt >= theirsAt ? oursAt : theirsAt;
            Exec(db, tx, "UPDATE sync_map SET seen_hash = $h, edited_at = $at WHERE entity_type = $t AND sync_id = $s",
                ("$h", Sha(merged)), ("$at", at is null ? null : Iso(at.Value)), ("$t", type), ("$s", syncId));
        }
        report.Conflicts++;
    }

    /// <summary>
    /// Deletes a row because the hub says it was deleted. The database's own foreign keys may change other synchronised
    /// rows with it, and those changes are not edits of the user here:
    ///  - ON DELETE SET NULL (a poem whose collection goes): a row that was in step stays in step - its new content is
    ///    written down as synchronised, so that when its own delete (or update) arrives it is not "edited here" and
    ///    kept by edit-beats-delete;
    ///  - ON DELETE CASCADE (a task whose project goes): a row edited here and not sent yet is gone with its parent; what
    ///    the user had written is set aside in `sync_conflict` instead of disappearing silently.
    /// </summary>
    private static void DeleteLocal(SqliteConnection db, SqliteTransaction tx, TableInfo t, long id)
    {
        var children = new List<(TableInfo Table, long Id, MapEntry Map, string Json)>();
        using (var fk = Cmd(db, tx, """
            SELECT m.name, f."from" FROM sqlite_master m, pragma_foreign_key_list(m.name) f
            WHERE m.type = 'table' AND f."table" = $t COLLATE NOCASE
            """, ("$t", t.Def.Table)))
        using (var r = fk.ExecuteReader())
        {
            var links = new List<(string Table, string Column)>();
            while (r.Read()) links.Add((r.GetString(0), r.GetString(1)));
            r.Close();
            foreach (var (childTable, column) in links)
            {
                var ct = t.All.FirstOrDefault(x => string.Equals(x.Def.Table, childTable, StringComparison.OrdinalIgnoreCase));
                if (ct is null) continue;
                var ids = new List<long>();
                using (var q = Cmd(db, tx, $"SELECT rowid FROM \"{childTable}\" WHERE \"{column}\" = $id", ("$id", id)))
                using (var rr = q.ExecuteReader())
                    while (rr.Read()) ids.Add(rr.GetInt64(0));
                foreach (var childId in ids)
                    if (MapEntry.ByLocal(db, tx, ct.Def.EntityType, childId) is { } map && ct.JsonOfRow(db, tx, childId) is { } json)
                        children.Add((ct, childId, map, json));
            }
        }
        t.Delete(db, tx, id);
        foreach (var (ct, childId, map, before) in children)
        {
            var clean = map.SyncedHash == Sha(before);
            var after = ct.JsonOfRow(db, tx, childId);
            if (after is null)
            {
                if (!clean) RecordLost(db, tx, ct, map.SyncId, childId, ct.Project(Parse(before)), map.SyncedValues);
            }
            else if (clean && after != before)
            {
                MapEntry.Upsert(db, tx, ct.Def.EntityType, map.SyncId, childId, map.Rev, after, false);
            }
        }
    }

    /// <summary>A row of this device that goes with its parent before its changes were sent: each field it changed
    /// (every text it holds, when there is no synchronised version to compare with) is set aside for the user.</summary>
    private static void RecordLost(SqliteConnection db, SqliteTransaction tx, TableInfo t, string syncId, long localId,
        SortedDictionary<string, object?> row, string? syncedValues)
    {
        var ancestor = syncedValues is null ? null : t.Project(Parse(syncedValues));
        foreach (var (field, value) in row)
        {
            if (t.Def.TargetOf(field, row) is not null) continue; // a link: means nothing to the reader
            var changed = ancestor is null
                ? value is string s && s.Length > 0
                : !ancestor.TryGetValue(field, out var old) || !Equals(old, value);
            if (!changed) continue;
            Exec(db, tx, """
                INSERT INTO sync_conflict(entity_type, sync_id, local_id, label, field, kept_value, lost_value, lost_device, created_at)
                VALUES ($t, $s, $l, $label, $f, NULL, $lost, 'cet appareil', $at)
                """, ("$t", t.Def.EntityType), ("$s", syncId), ("$l", localId), ("$label", t.LabelOf(row)), ("$f", field),
                ("$lost", Text(value)), ("$at", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")));
        }
    }

    /// <summary>One field both sides changed differently: `Kept` is what the row holds after the merge, `Lost` is set
    /// aside for the user; `LostIsOurs`: the text set aside is the one this device had.</summary>
    internal sealed record SetAsideField(string Field, object? Kept, object? Lost, bool LostIsOurs = false);

    /// <summary>
    /// Field-by-field merge of a row changed on both sides (the phone's SyncValues.merge follows the same rules):
    ///  - `ancestor` is the version both started from (null when unknown);
    ///  - a field only they changed is taken (`Take` = what to write into the local row), one only we changed is kept;
    ///  - with no ancestor, something beats nothing, and the `matchColumns` the rows were joined on follow theirs;
    ///  - a timestamp (a column named ...At) is never a conflict: the older creation time (CreatedAt, AddedAt,
    ///    ImportedAt), the newer of any other (UpdatedAt...), the same pick on every device;
    ///  - the fields of one `group` (a poem's Text and RichContent) move together: whichever side wins takes them all;
    ///  - a field both changed differently keeps ours (with an ancestor) or the longer text (without one), and the
    ///    other version is reported in `SetAside`.
    /// </summary>
    internal static (SortedDictionary<string, object?> Take, List<SetAsideField> SetAside) Merge(
        IReadOnlyDictionary<string, object?> local, IReadOnlyDictionary<string, object?> payload, IReadOnlyDictionary<string, object?>? ancestor,
        IReadOnlyCollection<string> matchColumns, IReadOnlyList<string[]> groups, DateTime? oursAt = null, DateTime? theirsAt = null)
    {
        // Both sides edited the same field since the version they started from: the latest edit wins (by when it was
        // edited on its device, UTC). Unknown on either side (an older app) or the same time: ours, as before.
        var theirsNewer = oursAt is { } oa && theirsAt is { } ta && ta > oa;
        var take = new SortedDictionary<string, object?>(StringComparer.Ordinal);
        var aside = new List<SetAsideField>();
        var whole = groups.Where(g => g.All(f => payload.ContainsKey(f) && local.ContainsKey(f))).ToList();
        var grouped = whole.SelectMany(g => g).ToHashSet(StringComparer.Ordinal);
        foreach (var (field, theirs) in payload)
        {
            if (grouped.Contains(field)) continue;
            var ours = local.TryGetValue(field, out var o) ? o : null;
            if (Equals(ours, theirs)) continue;
            object? common = null;
            var known = ancestor is not null && ancestor.TryGetValue(field, out common);
            if (known && Equals(ours, common)) take[field] = theirs;       // only they changed it
            else if (known && Equals(theirs, common)) { }                  // only we changed it
            else if (!known && matchColumns.Contains(field)) take[field] = theirs; // joined on it: same day, another hour — not a conflict
            else if (IsTimestamp(field)) { if (!Equals(PickTimestamp(field, ours, theirs), ours)) take[field] = theirs; }
            else if (!known && IsEmpty(ours)) take[field] = theirs;        // no ancestor: something beats nothing
            else if (!known && IsEmpty(theirs)) { }
            else if (known && theirsNewer) { take[field] = theirs; aside.Add(new SetAsideField(field, theirs, ours, true)); } // both: their edit is the latest
            else
            {
                // Both wrote something different: one stays, the other is set aside for the user.
                // With a common ancestor, ours stays (we are the one syncing last). Without one (two
                // devices linking rows they each already had), nobody knows which is newer: the
                // longer text stays - the fuller version of a journal day - whichever side holds it.
                var theirsWins = !known && theirs is string theirText && ours is string ourText && theirText.Length > ourText.Length;
                if (theirsWins) take[field] = theirs;
                aside.Add(theirsWins ? new SetAsideField(field, theirs, ours, true) : new SetAsideField(field, ours, theirs));
            }
        }
        foreach (var g in whole)
        {
            var differs = g.Where(f => !Equals(local[f], payload[f])).ToList();
            if (differs.Count == 0) continue;
            var known = ancestor is not null && g.All(ancestor.ContainsKey);
            var oursChanged = known && g.Any(f => !Equals(local[f], ancestor![f]));
            var theirsChanged = known && g.Any(f => !Equals(payload[f], ancestor![f]));
            var first = differs[0];
            bool theirsWin;
            if (known && !oursChanged) theirsWin = true;           // only they touched the group
            else if (known && !theirsChanged) theirsWin = false;   // only we did
            else if (known) { theirsWin = theirsNewer; aside.Add(theirsNewer ? Aside(g, payload, local, true) : Aside(g, local, payload, false)); }
            else if (IsEmpty(local[first])) theirsWin = true;
            else if (IsEmpty(payload[first])) theirsWin = false;
            else
            {
                theirsWin = payload[first] is string theirText && local[first] is string ourText && theirText.Length > ourText.Length;
                aside.Add(theirsWin ? Aside(g, payload, local, true) : Aside(g, local, payload, false));
            }
            if (theirsWin) foreach (var f in g) take[f] = payload[f];
        }
        KeepEditOutOfBin(local, payload, ancestor, take);
        return (take, aside);

        // A group set aside whole (each side packed, see SyncNotices.Pack), under its first field: « Utiliser
        // celle-ci » can then put back the poem with its formatting, not only its plain text.
        static SetAsideField Aside(string[] g, IReadOnlyDictionary<string, object?> kept, IReadOnlyDictionary<string, object?> lost, bool lostIsOurs) =>
            new(g[0], SyncNotices.Pack(g, f => kept[f]), SyncNotices.Pack(g, f => lost[f]), lostIsOurs);
    }

    /// <summary>
    /// The merge of a row not synchronised since a reset (a hub put back from a backup): a field the hub's version
    /// changed and this device did not is not necessarily newer here. After a restore each device sends all its rows
    /// again, and the other device's copy may be the older one (it never received this device's last edit). So the
    /// edit times decide (each side's last edit of the row, see Merge): theirs newer, or only theirs known: taken, as
    /// usual; ours newer, or only ours known: ours stays and theirs is set aside; neither known: theirs is taken and
    /// ours is set aside. Nothing is replaced silently unless it is known to be older. Same as the phone's.
    /// </summary>
    internal static (SortedDictionary<string, object?> Take, List<SetAsideField> SetAside) MergeAfterReset(
        SortedDictionary<string, object?> merged, List<SetAsideField> mergedAside,
        IReadOnlyDictionary<string, object?> local, IReadOnlyDictionary<string, object?> payload, IReadOnlyDictionary<string, object?> ancestor,
        IReadOnlyList<string[]> groups, DateTime? oursAt, DateTime? theirsAt)
    {
        bool? theirsWin = oursAt is { } oa && theirsAt is { } ta ? ta > oa : theirsAt is not null ? true : oursAt is not null ? false : null;
        if (theirsWin == true) return (merged, mergedAside);
        var take = new SortedDictionary<string, object?>(merged, StringComparer.Ordinal);
        var aside = new List<SetAsideField>(mergedAside);
        object? Ours(string f) => local.TryGetValue(f, out var v) ? v : null;
        // Taken only because the hub's version changed it: what Merge took from payload where ours is the ancestor.
        bool OnlyTheirs(string f) => payload.TryGetValue(f, out var th) && merged.TryGetValue(f, out var tk) && Equals(tk, th)
            && ancestor.TryGetValue(f, out var common) && Equals(Ours(f), common);
        var whole = groups.Where(g => g.All(f => payload.ContainsKey(f) && local.ContainsKey(f))).ToList();
        var grouped = whole.SelectMany(g => g).ToHashSet(StringComparer.Ordinal);
        foreach (var f in merged.Keys)
        {
            if (grouped.Contains(f) || IsTimestamp(f) || !OnlyTheirs(f)) continue;
            // (an empty version set aside would only be noise)
            if (theirsWin == false) { take.Remove(f); if (!IsEmpty(payload[f])) aside.Add(new SetAsideField(f, Ours(f), payload[f])); }
            else if (!IsEmpty(Ours(f))) aside.Add(new SetAsideField(f, payload[f], Ours(f), true));
        }
        foreach (var g in whole)
        {
            if (!g.All(OnlyTheirs)) continue;
            var packedOurs = SyncNotices.Pack(g, f => Ours(f));
            var packedTheirs = SyncNotices.Pack(g, f => payload[f]);
            if (theirsWin == false) { foreach (var f in g) take.Remove(f); aside.Add(new SetAsideField(g[0], packedOurs, packedTheirs)); }
            else aside.Add(new SetAsideField(g[0], packedTheirs, packedOurs, true));
        }
        return (take, aside);
    }

    /// <summary>The column that puts a row in the Akashic bin (« Corbeille Akashic »): the time it was deleted, NULL
    /// while it is in use. A row in the bin stays a row like any other (its children and files untouched) until it is
    /// removed for good 30 days later; restoring empties it again. Same name in the phone's SyncValues.</summary>
    public const string BinColumn = "DeletedAt";

    /// <summary>
    /// An edit beats the bin, as an edit beats a delete: when one side put the row in the bin and the other changed
    /// something else in it since the version both started from, the row stays out of the bin (with both sides'
    /// changes). Without the common version nothing is decided here (the timestamp rule of the merge applies).
    /// </summary>
    private static void KeepEditOutOfBin(IReadOnlyDictionary<string, object?> local, IReadOnlyDictionary<string, object?> payload,
        IReadOnlyDictionary<string, object?>? ancestor, SortedDictionary<string, object?> take)
    {
        if (ancestor is null || !ancestor.TryGetValue(BinColumn, out var before) || !IsEmpty(before)) return;
        if (!local.TryGetValue(BinColumn, out var ours) || !payload.TryGetValue(BinColumn, out var theirs)) return;
        var oursBinned = !IsEmpty(ours);
        var theirsBinned = !IsEmpty(theirs);
        if (oursBinned == theirsBinned) return;
        static bool Edited(IReadOnlyDictionary<string, object?> side, IReadOnlyDictionary<string, object?> ancestor) =>
            side.Any(kv => kv.Key != BinColumn && ancestor.TryGetValue(kv.Key, out var old) && !Equals(old, kv.Value));
        if (oursBinned && Edited(payload, ancestor)) take[BinColumn] = null;   // they edited it: out of our bin
        else if (theirsBinned && Edited(local, ancestor)) take.Remove(BinColumn); // we edited it: their bin is not taken
    }

    /// <summary>A column holding a time stamp (CreatedAt, AddedAt, UpdatedAt, LastReadAt...).</summary>
    internal static bool IsTimestamp(string field) => field.Length > 2 && field.EndsWith("At", StringComparison.Ordinal);

    /// <summary>Which of two time stamps a merge keeps: the older for a creation time, the newer for any other. They are
    /// compared on their date and time as written ("yyyy-MM-ddTHH:mm:ss", whatever the offset or the fraction), then on
    /// the whole text, so every device picks the same one. An empty one loses.</summary>
    internal static object? PickTimestamp(string field, object? ours, object? theirs)
    {
        if (IsEmpty(ours)) return theirs;
        if (IsEmpty(theirs)) return ours;
        static string Key(string s) => (s.Length > 10 && s[10] == ' ' ? s[..10] + "T" + s[11..] : s) is var k && k.Length > 19 ? k[..19] : k;
        var a = Text(ours)!;
        var b = Text(theirs)!;
        var order = string.CompareOrdinal(Key(a), Key(b));
        if (order == 0) order = string.CompareOrdinal(a, b);
        var creation = field is "CreatedAt" or "AddedAt" or "ImportedAt";
        return (order <= 0) == creation ? ours : theirs;
    }

    private static bool IsEmpty(object? v) => v is null or "" or 0L or 0.0;

    private static string? Text(object? v) => v is null ? null : Convert.ToString(v, CultureInfo.InvariantCulture);

    /// <summary>
    /// A reference column holding a sync id as text instead of a row id: what an older version stored when another
    /// device sent a link of a kind it did not translate yet (calendar links to a project, a track... before
    /// 2026-12-03). Turned back into this database's row id when the target is known here; a row that was in step
    /// stays in step (its text was what the hub holds, now written the way this version reads it).
    /// </summary>
    private static void RepairTextRefs(SqliteConnection db, TableInfo t)
    {
        var columns = t.IntegerRefColumns();
        if (columns.Count == 0) return;
        using var tx = db.BeginTransaction();
        foreach (var column in columns)
        {
            foreach (var (id, values) in t.ReadWhere(db, tx, $"typeof(\"{column}\") = 'text'").ToList())
            {
                if (values[column] is not string syncId || t.Def.TargetOf(column, values) is not { } target) continue;
                using var find = Cmd(db, tx, "SELECT local_id FROM sync_map WHERE entity_type = $t AND sync_id = $s AND deleted = 0 AND local_id IS NOT NULL",
                    ("$t", target), ("$s", syncId));
                if (find.ExecuteScalar() is not long localId) continue;
                var map = MapEntry.ByLocal(db, tx, t.Def.EntityType, id);
                var clean = map is not null && map.SyncedHash == Sha(TableInfo.Canonical(values));
                t.Update(db, tx, id, new SortedDictionary<string, object?>(StringComparer.Ordinal) { [column] = localId });
                if (clean) MapEntry.Upsert(db, tx, t.Def.EntityType, map!.SyncId, id, map.Rev, t.JsonOfRow(db, tx, id), false);
            }
        }
        tx.Commit();
    }

    /// <summary>Rows linked before `synced_values` existed only have a hash. While such a row is
    /// untouched, its content IS the last synchronised version: write it down as the ancestor.</summary>
    private static void BackfillAncestors(SqliteConnection db, TableInfo t)
    {
        using var tx = db.BeginTransaction();
        foreach (var map in MapEntry.All(db, tx, t.Def.EntityType).Where(m => m is { SyncedValues: null, SyncedHash: not null, LocalId: not null, Deleted: false }))
        {
            var json = t.JsonOfRow(db, tx, map.LocalId!.Value);
            if (json is not null && Sha(json) == map.SyncedHash)
                MapEntry.Upsert(db, tx, t.Def.EntityType, map.SyncId, map.LocalId, map.Rev, json, false);
        }
        tx.Commit();
    }

    // ------------------------------------------------------------------ scan & push

    private sealed record Pending(TableInfo Table, string SyncId, long? LocalId, long BaseRev, string? Hash, string? PayloadJson, string? WireJson = null, bool CheckOnly = false, string? EditedAt = null)
    {
        public bool IsDelete => PayloadJson is null;
        // Derived from the content: sending the same change twice is the same mutation for the hub.
        public string MutationId => Sha($"{Table.Def.EntityType}|{SyncId}|{BaseRev}|{Hash ?? "deleted"}");
    }

    private int _scanLinked, _scanDeleted;

    /// <summary>The brake, on the whole database: a database swapped under the engine loses nearly every row of
    /// every table at once. Emptying one table (the shopping list, a cleared collection) is ordinary use and goes
    /// through; it used to stop every sync of the device, its other changes included.</summary>
    private void CheckDeleteBrake()
    {
        if (!AllowMassDelete && _scanDeleted > MinDeletesForBrake && _scanDeleted > _scanLinked * MaxDeleteShare)
            throw new SyncSafetyException(
                $"{_scanDeleted} lignes sur {_scanLinked} ont disparu de cette base depuis la derniere synchro. " +
                "Cela ressemble a une base remplacee plutot qu'a des suppressions voulues : rien n'a ete envoye au hub.", _scanDeleted);
    }

    private List<Pending> Scan(SqliteConnection db, TableInfo t)
    {
        var pending = new List<Pending>();
        using var tx = db.BeginTransaction();
        MapEntry.PromoteAliases(db, tx, t.Def.EntityType);
        var maps = MapEntry.All(db, tx, t.Def.EntityType);
        var byLocal = maps.Where(m => m.LocalId is not null && !m.Deleted).ToDictionary(m => m.LocalId!.Value);
        var seen = new HashSet<long>();

        foreach (var (id, values) in t.ReadAll(db, tx))
        {
            seen.Add(id);
            var json = TableInfo.Canonical(values);
            var hash = Sha(json);
            if (!byLocal.TryGetValue(id, out var map))
            {
                // New here. The id is stored before anything is sent, so a retry reuses it.
                var syncId = Guid.NewGuid().ToString();
                MapEntry.Upsert(db, tx, t.Def.EntityType, syncId, id, 0, null, false);
                pending.Add(new Pending(t, syncId, id, 0, hash, json, EditedAt: Iso(UtcNow())));
            }
            else if (map.SyncedHash != hash)
            {
                pending.Add(new Pending(t, map.SyncId, id, map.Rev, hash, json, EditedAt: map.EditedAt));
            }
            else if (t.Def.RequiredRefs.Length > 0)
            {
                // Unchanged, but its required link may point at a row deleted since (an orphan is deleted, see below).
                pending.Add(new Pending(t, map.SyncId, id, map.Rev, hash, json, CheckOnly: true));
            }
        }

        var deletes = byLocal.Values.Where(m => !seen.Contains(m.LocalId!.Value)).ToList();
        // Counted for the brake, which looks at the whole database (see CheckDeleteBrake).
        _scanLinked += byLocal.Count;
        _scanDeleted += deletes.Count;
        // Now that every new row of this table has its sync id, write the rows as they travel. A row whose
        // required link points at nothing (SyncTable.RequiredRefs) is not sent with an empty link: it is deleted.
        var ready = new List<Pending>();
        foreach (var p in pending)
        {
            var values = t.Project(Parse(p.PayloadJson!));
            var wire = ToWireValues(db, tx, t, values);
            switch (CheckRequired(db, tx, t, values, wire))
            {
                case Links.Fine:
                    if (!p.CheckOnly)
                    {
                        // With the time of this device's edit, for a field another device changed too (see Merge).
                        if (p.EditedAt is not null) wire[EditedAtKey] = p.EditedAt;
                        // A column this row was never synchronised with and that is empty here says nothing: left out,
                        // so the hub keeps the value another device gave it (HubStore.Push carries missing keys over).
                        if (p.BaseRev > 0 && MapEntry.BySyncId(db, tx, t.Def.EntityType, p.SyncId)?.SyncedValues is { } synced)
                        {
                            var ancestor = t.Project(Parse(synced));
                            foreach (var k in values.Keys.Where(k => !ancestor.ContainsKey(k) && IsEmpty(values[k])).ToList()) wire.Remove(k);
                        }
                        ready.Add(p with { WireJson = TableInfo.Canonical(wire) });
                    }
                    break;
                case Links.Orphan:
                    // Changed here and not sent yet: what the user wrote is set aside rather than lost silently.
                    if (!p.CheckOnly) RecordLost(db, tx, t, p.SyncId, p.LocalId!.Value, values, MapEntry.BySyncId(db, tx, t.Def.EntityType, p.SyncId)?.SyncedValues);
                    t.Delete(db, tx, p.LocalId!.Value);
                    if (p.BaseRev > 0) ready.Add(new Pending(t, p.SyncId, null, p.BaseRev, null, null)); // the hub has it: delete it there
                    else MapEntry.Upsert(db, tx, t.Def.EntityType, p.SyncId, null, 0, null, true);      // never sent: nothing to tell
                    break;
                case Links.Hold:
                    break; // sent once its target has a sync id
            }
        }
        pending = ready;
        pending.AddRange(deletes.Select(m => new Pending(t, m.SyncId, null, m.Rev, null, null)));
        // The row's other entities on the hub go with it: a device can know the row under one of those only. Not counted
        // by the brake, which counts rows.
        if (deletes.Count > 0)
        {
            var gone = deletes.Select(m => m.LocalId!.Value).ToHashSet();
            pending.AddRange(MapEntry.LiveAliases(db, tx, t.Def.EntityType).Where(m => gone.Contains(m.LocalId!.Value))
                .Select(m => new Pending(t, m.SyncId, null, m.Rev, null, null)));
        }
        // Deleted here after the backup a restored hub was put back from: deleted there again (StaleAfterReset). Not
        // counted by the brake: these deletions already went through it once.
        pending.AddRange(maps.Where(m => m.Deleted && m.SyncedHash == ResendDelete).Select(m => new Pending(t, m.SyncId, null, m.Rev, null, null)));

        tx.Commit();
        return pending;
    }

    private async Task<int> PushAsync(SqliteConnection db, List<Pending> pending, SyncReport report, CancellationToken ct)
    {
        var conflicts = 0;
        foreach (var batch in pending.Chunk(PushBatch))
        {
            var mutations = batch.Select(p => new HubMutation(
                p.MutationId, p.Table.Def.EntityType, p.SyncId, p.BaseRev,
                p.WireJson is null ? null : Parse(p.WireJson), p.IsDelete)).ToList();
            var response = await _hub.PushAsync(mutations, ct);

            using var tx = db.BeginTransaction();
            foreach (var (p, res) in batch.Zip(response.Results))
            {
                var type = p.Table.Def.EntityType;
                if (res.Status is "accepted" or "duplicate")
                {
                    MapEntry.Upsert(db, tx, type, p.SyncId, p.IsDelete ? null : p.LocalId, res.Rev, p.PayloadJson, p.IsDelete);
                    report.Pushed++;
                    if (p.IsDelete) report.PushedDeletes++;
                }
                else
                {
                    // The hub moved since we last looked: merge with what it holds now (same rules
                    // as a pull); the next round sends the result on top of its revision.
                    var map = MapEntry.BySyncId(db, tx, type, p.SyncId)!;
                    if (map.Deleted && res.Current is null)
                        MapEntry.Upsert(db, tx, type, p.SyncId, null, 0, null, true); // a delete sent again, of something the hub never had
                    else if (res.Current is null || res.Current.Rev <= map.Rev)
                        MapEntry.Upsert(db, tx, type, p.SyncId, map.LocalId, res.Rev, null, false); // unknown to this hub: send as it is
                    else
                    {
                        var gone = res.Current.Deleted || res.Current.Payload is null;
                        var orphan = false;
                        var theirs = gone ? null : FromWire(db, tx, p.Table, p.Table.Project(res.Current.Payload!.Value), out orphan);
                        if (orphan) { gone = true; theirs = null; } // their version lost a link it cannot live without: a delete
                        if (!gone && theirs is null)
                            MapEntry.Upsert(db, tx, type, p.SyncId, map.LocalId, res.Current.Rev, null, false); // points at something unknown here: ours goes on top
                        else
                            Guarded(db, tx, type, p.SyncId, res.Current.Rev, gone ? null : res.Current.Payload!.Value.GetRawText(), res.Current.LastDevice, report,
                                () => ApplyRemote(db, tx, p.Table, p.SyncId, res.Current.Rev, theirs, res.Current.LastDevice, report, gone ? null : EditedAtOf(res.Current.Payload)));
                    }
                    conflicts++;
                }
            }
            tx.Commit();
        }
        return conflicts;
    }

    // ------------------------------------------------------------------ sync_map rows

    /// <summary>`LastLocalId`: the row id this entity last had here, kept after a delete. When an edit made elsewhere
    /// brings the row back, it gets that id again, so what pointed at it here (a calendar link, a task) points at it
    /// again instead of at nothing.</summary>
    private sealed record MapEntry(string SyncId, long? LocalId, long Rev, string? SyncedHash, string? SyncedValues, bool Deleted, long? LastLocalId = null, string? EditedAt = null)
    {
        private const string Columns = "sync_id, local_id, rev, synced_hash, synced_values, deleted, last_local_id, edited_at";

        public static MapEntry? BySyncId(SqliteConnection db, SqliteTransaction tx, string type, string syncId)
        {
            using var cmd = Cmd(db, tx, $"SELECT {Columns} FROM sync_map WHERE entity_type = $t AND sync_id = $s", ("$t", type), ("$s", syncId));
            using var r = cmd.ExecuteReader();
            return r.Read() ? Read(r) : null;
        }

        /// <summary>The live, non-alias entity linked to row `localId` here.</summary>
        public static MapEntry? ByLocal(SqliteConnection db, SqliteTransaction tx, string type, long localId)
        {
            using var cmd = Cmd(db, tx, $"SELECT {Columns} FROM sync_map WHERE entity_type = $t AND local_id = $l AND deleted = 0 AND alias = 0", ("$t", type), ("$l", localId));
            using var r = cmd.ExecuteReader();
            return r.Read() ? Read(r) : null;
        }

        public static List<MapEntry> All(SqliteConnection db, SqliteTransaction tx, string type)
        {
            using var cmd = Cmd(db, tx, $"SELECT {Columns} FROM sync_map WHERE entity_type = $t AND alias = 0", ("$t", type));
            using var r = cmd.ExecuteReader();
            var list = new List<MapEntry>();
            while (r.Read()) list.Add(Read(r));
            return list;
        }

        /// <summary>The live aliases: second hub entities of rows linked here under another one.</summary>
        public static List<MapEntry> LiveAliases(SqliteConnection db, SqliteTransaction tx, string type)
        {
            using var cmd = Cmd(db, tx, $"SELECT {Columns} FROM sync_map WHERE entity_type = $t AND alias = 1 AND deleted = 0 AND local_id IS NOT NULL", ("$t", type));
            using var r = cmd.ExecuteReader();
            var list = new List<MapEntry>();
            while (r.Read()) list.Add(Read(r));
            return list;
        }

        /// <summary>An alias whose row has no live entity of its own any more becomes that entity (one per row). The row
        /// came back through it (deleted here, edited elsewhere): it is sent under it, not as a third one. Or the row is
        /// gone (deleted by a version that left its aliases alive on the hub): the scan then sends the delete.</summary>
        public static void PromoteAliases(SqliteConnection db, SqliteTransaction tx, string type) =>
            Exec(db, tx, """
                UPDATE sync_map SET alias = 0 WHERE entity_type = $t AND sync_id IN (
                    SELECT MIN(sync_id) FROM sync_map WHERE entity_type = $t AND alias = 1 AND deleted = 0 AND local_id IS NOT NULL
                        AND local_id NOT IN (SELECT local_id FROM sync_map WHERE entity_type = $t AND alias = 0 AND deleted = 0 AND local_id IS NOT NULL)
                    GROUP BY local_id)
                """, ("$t", type));

        /// <summary>`values`: the row as synchronised (canonical JSON), or null for "never sent" /
        /// deleted. The hash the scan compares with is derived from it.</summary>
        public static void Upsert(SqliteConnection db, SqliteTransaction tx, string type, string syncId, long? localId, long rev, string? values, bool deleted) =>
            Exec(db, tx, """
                INSERT INTO sync_map(entity_type, sync_id, local_id, rev, synced_hash, synced_values, deleted, last_local_id) VALUES ($t, $s, $l, $r, $h, $v, $d, $l)
                ON CONFLICT(entity_type, sync_id) DO UPDATE SET
                    local_id = excluded.local_id, rev = excluded.rev, synced_hash = excluded.synced_hash,
                    synced_values = excluded.synced_values, deleted = excluded.deleted,
                    last_local_id = COALESCE(excluded.local_id, sync_map.last_local_id, sync_map.local_id)
                """, ("$t", type), ("$s", syncId), ("$l", localId), ("$r", rev), ("$h", values is null ? null : Sha(values)), ("$v", values), ("$d", deleted ? 1 : 0));

        private static MapEntry Read(SqliteDataReader r) => new(
            r.GetString(0), r.IsDBNull(1) ? null : r.GetInt64(1), r.GetInt64(2), r.IsDBNull(3) ? null : r.GetString(3),
            r.IsDBNull(4) ? null : r.GetString(4), r.GetInt64(5) != 0, r.IsDBNull(6) ? null : r.GetInt64(6), r.IsDBNull(7) ? null : r.GetString(7));
    }

    // ------------------------------------------------------------------ one local table

    private sealed class TableInfo
    {
        private sealed record Column(string Name, string Type, bool NotNull, bool HasDefault);

        public required SyncTable Def { get; init; }
        /// <summary>Every table of this run (to follow what a delete changes in other tables).</summary>
        public List<TableInfo> All { get; set; } = new();
        private string _pk = "Id";
        private List<Column> _columns = new(); // synchronised columns, sorted by name

        /// <summary>Reads the table's real columns: the engine follows the schema it finds.</summary>
        public static TableInfo? Load(SqliteConnection db, SyncTable def)
        {
            var info = new TableInfo { Def = def };
            using var cmd = Cmd(db, null, $"PRAGMA table_info(\"{def.Table}\")");
            using var r = cmd.ExecuteReader();
            var found = false;
            while (r.Read())
            {
                found = true;
                var name = r.GetString(1);
                if (r.GetInt64(5) != 0) { info._pk = name; continue; }
                if (def.LocalOnlyColumns.Contains(name, StringComparer.OrdinalIgnoreCase)) continue;
                info._columns.Add(new Column(name, r.GetString(2).ToUpperInvariant(), r.GetInt64(3) != 0, !r.IsDBNull(4)));
            }
            info._columns = info._columns.OrderBy(c => c.Name, StringComparer.Ordinal).ToList();
            return found ? info : null; // table absent from this database: nothing to synchronise
        }

        private static bool IsReal(Column c) => c.Type.Contains("REAL") || c.Type.Contains("FLOA") || c.Type.Contains("DOUB");

        public bool IsRequired(string column) => _columns.FirstOrDefault(c => c.Name == column) is { NotNull: true };

        /// <summary>See SyncTable.DecimalTextColumns.</summary>
        public void NormalizeDecimalText(SqliteConnection db)
        {
            foreach (var column in Def.DecimalTextColumns.Where(name => _columns.Any(c => c.Name == name)))
                Exec(db, null, $"UPDATE \"{Def.Table}\" SET \"{column}\" = REPLACE(\"{column}\", ',', '.') WHERE \"{column}\" LIKE '%,%'");
        }

        private string ColumnList =>string.Join(", ", _columns.Select(c => $"\"{c.Name}\""));

        public IEnumerable<(long Id, SortedDictionary<string, object?> Values)> ReadAll(SqliteConnection db, SqliteTransaction tx)
        {
            using var cmd = Cmd(db, tx, $"SELECT \"{_pk}\", {ColumnList} FROM \"{Def.Table}\"");
            using var r = cmd.ExecuteReader();
            while (r.Read()) yield return (r.GetInt64(0), ReadValues(r));
        }

        /// <summary>The integer columns that hold a reference (fixed or by kind).</summary>
        public List<string> IntegerRefColumns() => _columns
            .Where(c => c.Type.Contains("INT") && (Def.Refs.ContainsKey(c.Name) || Def.KindRefs.Any(k => k.IdColumn == c.Name)))
            .Select(c => c.Name).ToList();

        public IEnumerable<(long Id, SortedDictionary<string, object?> Values)> ReadWhere(SqliteConnection db, SqliteTransaction tx, string condition)
        {
            using var cmd = Cmd(db, tx, $"SELECT \"{_pk}\", {ColumnList} FROM \"{Def.Table}\" WHERE {condition}");
            using var r = cmd.ExecuteReader();
            while (r.Read()) yield return (r.GetInt64(0), ReadValues(r));
        }

        public SortedDictionary<string, object?>? ReadRow(SqliteConnection db, SqliteTransaction tx, long id)
        {
            using var cmd = Cmd(db, tx, $"SELECT \"{_pk}\", {ColumnList} FROM \"{Def.Table}\" WHERE \"{_pk}\" = $id", ("$id", id));
            using var r = cmd.ExecuteReader();
            return r.Read() ? ReadValues(r) : null;
        }

        /// <summary>The row's content as canonical JSON, or null when the row is gone.</summary>
        public string? JsonOfRow(SqliteConnection db, SqliteTransaction tx, long id) =>
            ReadRow(db, tx, id) is { } row ? Canonical(row) : null;

        /// <summary>What to call the row when showing a conflict to the user.</summary>
        public string LabelOf(SortedDictionary<string, object?> row) =>
            new[] { "Title", "Name", "EntryDate", "Date" }
                .Select(c => row.TryGetValue(c, out var v) ? Convert.ToString(v, CultureInfo.InvariantCulture) : null)
                .FirstOrDefault(s => !string.IsNullOrWhiteSpace(s)) ?? Def.EntityType;

        /// <summary>A local row not yet linked that is "the same thing" by the table's match column
        /// (see SyncTable.MatchColumn). Null when the table has none or nothing matches.</summary>
        public long? FindUnmappedByKey(SqliteConnection db, SqliteTransaction tx, SortedDictionary<string, object?> payload) =>
            FindByKey(db, tx, payload, mapped: false);

        /// <summary>Same lookup among the rows already linked (`mapped`: to a live, non-alias entity) or not linked.</summary>
        public long? FindByKey(SqliteConnection db, SqliteTransaction tx, SortedDictionary<string, object?> payload, bool mapped)
        {
            var keys = Def.AllMatchColumns;
            if (keys.Count == 0 || keys.Any(k => _columns.All(c => c.Name != k))) return null;
            // Every key column must be carried and say something: an empty key identifies nothing.
            if (keys.Any(k => !payload.TryGetValue(k, out var v) || v is null or "")) return null;

            object? Key(object? v) => v is string s && s.Length > Def.MatchPrefix ? s[..Def.MatchPrefix] : v;
            long? best = null;
            var bestScore = -1;
            var (filter, args) = KeyFilter(payload)!.Value;
            using var cmd = Cmd(db, tx,
                $"SELECT \"{_pk}\", {ColumnList} FROM \"{Def.Table}\" " +
                (mapped
                    ? $"WHERE \"{_pk}\" IN (SELECT local_id FROM sync_map WHERE entity_type = $t AND local_id IS NOT NULL AND deleted = 0 AND alias = 0)"
                    : $"WHERE \"{_pk}\" NOT IN (SELECT local_id FROM sync_map WHERE entity_type = $t AND local_id IS NOT NULL)") +
                $"{filter} ORDER BY \"{_pk}\"",
                [("$t", Def.EntityType), .. args]);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var local = ReadValues(r);
                if (!keys.All(k => Equals(Key(local[k]), Key(payload[k])))) continue;
                if (!SameContent(local, payload)) continue;
                // A linked row in the bin is not joined by a live newcomer (nor a live row by a binned one): a new entry for a
                // day whose entry is in the bin would vanish into it. Same rule in the phone engine.
                if (mapped && local.TryGetValue(BinColumn, out var ourBin) && IsEmpty(ourBin) != IsEmpty(payload.GetValueOrDefault(BinColumn))) continue;
                // Several candidates (rows created in one batch share a timestamp): the closest one.
                var score = payload.Count(kv => Equals(local[kv.Key], kv.Value));
                if (score > bestScore) { best = r.GetInt64(0); bestScore = score; }
            }
            return best;
        }

        // Joined on a creation time alone, two different things made in the same second on two devices would become
        // one: their title / name / text must agree too (both empty counts as agreeing). Same rule in the phone engine.
        private static readonly string[] ContentColumns = ["Title", "Name", "Text"];

        private bool SameContent(SortedDictionary<string, object?> local, SortedDictionary<string, object?> payload)
        {
            if (!Def.AllMatchColumns.Any(k => k is "CreatedAt" or "AddedAt")) return true;
            static string Norm(object? v) => (Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture) ?? "").Replace("\r\n", "\n").Trim();
            return ContentColumns.All(c => !local.ContainsKey(c) || !payload.ContainsKey(c) || Norm(local[c]) == Norm(payload[c]));
        }

        private SortedDictionary<string, object?> ReadValues(SqliteDataReader r)
        {
            var values = new SortedDictionary<string, object?>(StringComparer.Ordinal);
            for (var i = 0; i < _columns.Count; i++)
            {
                var v = r.GetValue(i + 1);
                values[_columns[i].Name] = v switch
                {
                    DBNull => null,
                    long or double or string => v,
                    byte[] => throw new NotSupportedException($"{Def.Table}.{_columns[i].Name} : colonne binaire non synchronisable."),
                    _ => Convert.ToString(v, CultureInfo.InvariantCulture),
                };
            }
            return values;
        }

        /// <summary>The part of a hub payload this database has columns for. A field this version
        /// does not know is ignored; a column the payload does not carry is left alone.</summary>
        public SortedDictionary<string, object?> Project(JsonElement payload)
        {
            var values = new SortedDictionary<string, object?>(StringComparer.Ordinal);
            if (payload.ValueKind != JsonValueKind.Object) return values;
            foreach (var c in _columns)
            {
                if (!payload.TryGetProperty(c.Name, out var e)) continue;
                values[c.Name] = e.ValueKind switch
                {
                    JsonValueKind.Null or JsonValueKind.Undefined => null,
                    JsonValueKind.String => e.GetString(),
                    // Same type as SQLite gives back for this column, or 19 and 19.0 would look different.
                    // (The casts matter: without them C# widens the whole expression to double.)
                    JsonValueKind.Number => IsReal(c) ? e.GetDouble() : e.TryGetInt64(out var l) ? (object)l : e.GetDouble(),
                    JsonValueKind.True => 1L,
                    JsonValueKind.False => 0L,
                    _ => e.GetRawText(),
                };
            }
            return values;
        }

        /// <summary>True when the local row holds exactly what the payload says, for every field the payload carries.</summary>
        public bool RowMatches(SqliteConnection db, SqliteTransaction tx, long id, SortedDictionary<string, object?> payload)
        {
            if (payload.Count == 0) return false;
            using var cmd = Cmd(db, tx, $"SELECT \"{_pk}\", {ColumnList} FROM \"{Def.Table}\" WHERE \"{_pk}\" = $id", ("$id", id));
            using var r = cmd.ExecuteReader();
            if (!r.Read()) return false;
            var local = ReadValues(r);
            return payload.All(kv => Equals(local[kv.Key], kv.Value));
        }

        /// <summary>
        /// The match columns as an SQL condition (" AND col = $k0 ..."), when the payload carries a value
        /// for each. Looking a row up this way instead of reading every unlinked row is what keeps the
        /// first link of a few thousand tracks from taking minutes; an identical row always has the same
        /// key, so nothing is missed. Null when the table has no key or the payload's key is empty.
        /// </summary>
        private (string Sql, (string Name, object? Value)[] Args)? KeyFilter(SortedDictionary<string, object?> payload)
        {
            var keys = Def.AllMatchColumns;
            if (keys.Count == 0 || keys.Any(k => _columns.All(c => c.Name != k))) return null;
            if (keys.Any(k => !payload.TryGetValue(k, out var v) || v is null or "")) return null;
            var sql = new StringBuilder();
            var args = new List<(string, object?)>();
            for (var i = 0; i < keys.Count; i++)
            {
                var value = payload[keys[i]];
                if (Def.MatchPrefix != int.MaxValue && value is string s)
                {
                    sql.Append($" AND substr(\"{keys[i]}\", 1, {Def.MatchPrefix}) = $k{i}");
                    args.Add(($"$k{i}", s.Length > Def.MatchPrefix ? s[..Def.MatchPrefix] : s));
                }
                else
                {
                    sql.Append($" AND \"{keys[i]}\" = $k{i}");
                    args.Add(($"$k{i}", value));
                }
            }
            return (sql.ToString(), args.ToArray());
        }

        public long? FindUnmappedTwin(SqliteConnection db, SqliteTransaction tx, SortedDictionary<string, object?> payload)
        {
            if (payload.Count == 0) return null;
            var filter = KeyFilter(payload);
            using var cmd = Cmd(db, tx,
                $"SELECT \"{_pk}\", {ColumnList} FROM \"{Def.Table}\" " +
                $"WHERE \"{_pk}\" NOT IN (SELECT local_id FROM sync_map WHERE entity_type = $t AND local_id IS NOT NULL){filter?.Sql}",
                [("$t", Def.EntityType), .. filter?.Args ?? []]);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var local = ReadValues(r);
                if (payload.All(kv => Equals(local[kv.Key], kv.Value))) return r.GetInt64(0);
            }
            return null;
        }

        /// <summary>`preferredId`: the id the row had here before it was deleted (see MapEntry.LastLocalId), taken
        /// again when free, so what pointed at it points at it again.</summary>
        public long Insert(SqliteConnection db, SqliteTransaction tx, SortedDictionary<string, object?> payload, long? preferredId = null)
        {
            var values = new SortedDictionary<string, object?>(payload, StringComparer.Ordinal);
            // A required column the sender does not have: an empty value rather than a failed insert.
            foreach (var c in _columns.Where(c => c.NotNull && !c.HasDefault && !values.ContainsKey(c.Name)))
                values[c.Name] = c.Type.Contains("INT") || c.Type.Contains("REAL") ? 0L : "";
            foreach (var c in _columns.Where(c => c.NotNull && values.TryGetValue(c.Name, out var v) && v is null))
                values[c.Name] = c.Type.Contains("INT") || c.Type.Contains("REAL") ? 0L : "";
            if (preferredId is { } wanted && wanted > 0 && ReadRow(db, tx, wanted) is null) values[_pk] = wanted;

            var names = values.Keys.ToList();
            var sql = names.Count == 0
                ? $"INSERT INTO \"{Def.Table}\" DEFAULT VALUES; SELECT last_insert_rowid();"
                : $"INSERT INTO \"{Def.Table}\" ({string.Join(", ", names.Select(n => $"\"{n}\""))}) VALUES ({string.Join(", ", names.Select((_, i) => $"$p{i}"))}); SELECT last_insert_rowid();";
            using var cmd = Cmd(db, tx, sql, names.Select((n, i) => ($"$p{i}", values[n])).ToArray());
            return (long)cmd.ExecuteScalar()!;
        }

        public void Update(SqliteConnection db, SqliteTransaction tx, long id, SortedDictionary<string, object?> payload)
        {
            if (payload.Count == 0) return;
            // Same as Insert: a null sent for a column that cannot be empty becomes an empty value, not a failed update.
            payload = new SortedDictionary<string, object?>(payload, StringComparer.Ordinal);
            foreach (var c in _columns.Where(c => c.NotNull && payload.TryGetValue(c.Name, out var v) && v is null))
                payload[c.Name] = c.Type.Contains("INT") || c.Type.Contains("REAL") ? 0L : "";
            var names = payload.Keys.ToList();
            var args = names.Select((n, i) => ($"$p{i}", payload[n])).Append(("$id", (object?)id)).ToArray();
            Exec(db, tx, $"UPDATE \"{Def.Table}\" SET {string.Join(", ", names.Select((n, i) => $"\"{n}\" = $p{i}"))} WHERE \"{_pk}\" = $id", args);
        }

        public void Delete(SqliteConnection db, SqliteTransaction tx, long id) =>
            Exec(db, tx, $"DELETE FROM \"{Def.Table}\" WHERE \"{_pk}\" = $id", ("$id", id));

        /// <summary>One canonical JSON text per row content: keys sorted, numbers invariant.</summary>
        public static string Canonical(SortedDictionary<string, object?> values)
        {
            using var stream = new MemoryStream();
            using (var w = new Utf8JsonWriter(stream))
            {
                w.WriteStartObject();
                foreach (var (k, v) in values)
                {
                    switch (v)
                    {
                        case null: w.WriteNull(k); break;
                        case long l: w.WriteNumber(k, l); break;
                        case double d: w.WriteNumber(k, d); break;
                        default: w.WriteString(k, Convert.ToString(v, CultureInfo.InvariantCulture)); break;
                    }
                }
                w.WriteEndObject();
            }
            return Encoding.UTF8.GetString(stream.ToArray());
        }
    }

    // ------------------------------------------------------------------ helpers

    private static SqliteCommand Cmd(SqliteConnection db, SqliteTransaction? tx, string sql, params (string Name, object? Value)[] args)
    {
        var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return cmd;
    }

    private static void Exec(SqliteConnection db, SqliteTransaction? tx, string sql, params (string Name, object? Value)[] args)
    {
        using var cmd = Cmd(db, tx, sql, args);
        cmd.ExecuteNonQuery();
    }

    private static string Sha(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    private static JsonElement Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }
}
