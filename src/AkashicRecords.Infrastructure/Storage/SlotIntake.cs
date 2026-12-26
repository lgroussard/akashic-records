using System.Security.Cryptography;
using AkashicRecords.Infrastructure.Configuration;
using AkashicRecords.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;

namespace AkashicRecords.Infrastructure.Storage;

/// <summary>
/// Intake: carries Archives photos and journal entries from the default data root into the profile slot this process
/// runs on. Only usable in a slot. The default database is opened as a plain file (the SQLCipher engine of the slot
/// process opens a database without a key as plain SQLite); the default media are plain files under the exe folder.
///
/// Per item, in this order:
///   1. the picture(s) are written into the slot (keyed name, SlotFile content) and read back to check them, then the
///      row is inserted in the slot database with its owned rows (an entry's photos, observations; its album found or
///      created by name). Edit versions are not carried: only the picture the row currently shows;
///   2. the item is deleted from the default database (its row, the rows the app deletes with it, calendar links to
///      it, its file listing in sync_file / sync_file_local, and the remembered synced values of those rows) and its
///      files are deleted, the edit versions of its picture included;
///   3. the hub is asked to remove the same rows and contents everywhere at once (POST /media/purge). Unreachable:
///      the request is kept in the slot database (intake_pending: entity, sync id, hash, nothing else) and sent again
///      at the next intake or slot start.
/// Plain bytes only ever stay in memory; nothing is written under the default root except the deletions.
/// </summary>
public sealed class SlotIntake
{
    public sealed record PurgeItem(string? Entity, string? SyncId, string? Hash);

    /// <summary>Sends one removal request to the hub; throws when it could not be delivered.</summary>
    public delegate Task PurgeSender(IReadOnlyList<PurgeItem> items, CancellationToken ct);

    public sealed record AlbumChoice(int Id, string Name);
    public sealed record PhotoChoice(int Id, int? AlbumId, string Title, string ImagePath, string? TakenDate, string ImportedAt);
    public sealed record EntryChoice(int Id, string EntryDate, string Title, string FirstLine, int Photos);
    public sealed record Outcome(int Moved, IReadOnlyList<string> Failed, bool HubDone, int HubPending);

    /// <summary>The columns of the default layout holding a file path (same list as the sync catalogue's).</summary>
    private static readonly (string Table, string Column)[] FileColumns =
    [
        ("Recipe", "CoverImagePath"), ("Artwork", "CoverImagePath"), ("WatchlistItem", "CoverImagePath"), ("WishItem", "CoverImagePath"),
        ("Poem", "ImagePath"), ("JournalPhoto", "ImagePath"), ("Photo", "ImagePath"), ("CanvasElement", "ImagePath"),
        ("RefImage", "ImagePath"), ("Book", "FilePath"), ("Book", "CoverPath"), ("Ticket", "FilePath"),
        ("MusicTrack", "FilePath"), ("MusicTrack", "CoverImagePath"), ("SketchSession", "SheetPath"),
    ];

    private const string EditMarker = ".edit-";
    private const string PendingDdl = "CREATE TABLE IF NOT EXISTS intake_pending (id INTEGER PRIMARY KEY AUTOINCREMENT, entity TEXT, sync_id TEXT, hash TEXT);";

    private readonly string _normalRoot;

    /// <param name="normalRoot">The default data root (the exe folder); another folder only for tests.</param>
    public SlotIntake(string? normalRoot = null)
    {
        if (!AppPaths.InSlot) throw new InvalidOperationException("intake only runs in a profile slot");
        _normalRoot = normalRoot ?? AppPaths.Base;
    }

    public string NormalDatabase => Path.Combine(_normalRoot, "data", "akashic.db");

    public bool Available => File.Exists(NormalDatabase);

    private SqliteConnection OpenNormal()
    {
        var c = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = NormalDatabase, Mode = SqliteOpenMode.ReadWrite, Pooling = false,
        }.ToString());
        c.Open();
        // What is deleted is overwritten, not left in free pages of the file.
        Exec(c, null, "PRAGMA secure_delete = ON;");
        return c;
    }

    /// <summary>A database in WAL mode keeps the pages before the deletions in its -wal file until a checkpoint.</summary>
    private static void Checkpoint(SqliteConnection c)
    {
        try { Exec(c, null, "PRAGMA wal_checkpoint(TRUNCATE);"); }
        catch (SqliteException) { } // busy: the next checkpoint of the app does it
    }

    // ------------------------------------------------------------------ what can be picked

    public List<AlbumChoice> Albums()
    {
        using var c = OpenNormal();
        if (!HasTable(c, "PhotoAlbum")) return [];
        var list = new List<AlbumChoice>();
        using var r = Query(c, null, "SELECT Id, Name FROM PhotoAlbum" + Live(c, "PhotoAlbum") + " ORDER BY Name COLLATE NOCASE");
        while (r.Read()) list.Add(new AlbumChoice(r.GetInt32(0), r.GetString(1)));
        return list;
    }

    public List<PhotoChoice> Photos()
    {
        using var c = OpenNormal();
        if (!HasTable(c, "Photo")) return [];
        var list = new List<PhotoChoice>();
        using var r = Query(c, null, $"SELECT Id, AlbumId, Title, ImagePath, TakenDate, ImportedAt FROM Photo{Live(c, "Photo")} ORDER BY COALESCE(TakenDate, ImportedAt) DESC");
        while (r.Read())
            list.Add(new PhotoChoice(r.GetInt32(0), r.IsDBNull(1) ? null : r.GetInt32(1), r.IsDBNull(2) ? "" : r.GetString(2), r.GetString(3),
                r.IsDBNull(4) ? null : r.GetString(4), r.IsDBNull(5) ? "" : r.GetString(5)));
        return list;
    }

    public List<EntryChoice> Entries()
    {
        using var c = OpenNormal();
        if (!HasTable(c, "JournalEntry")) return [];
        var list = new List<EntryChoice>();
        using var r = Query(c, null, $"""
            SELECT e.Id, e.EntryDate, e.Title, e.Text, (SELECT COUNT(*) FROM JournalPhoto p WHERE p.EntryId = e.Id)
            FROM JournalEntry e{Live(c, "JournalEntry")} ORDER BY e.EntryDate DESC, e.Id DESC
            """);
        while (r.Read())
        {
            var text = r.IsDBNull(3) ? "" : r.GetString(3);
            var first = text.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? "";
            list.Add(new EntryChoice(r.GetInt32(0), r.GetString(1), r.IsDBNull(2) ? "" : r.GetString(2), first, r.GetInt32(4)));
        }
        return list;
    }

    /// <summary>The plain bytes of a file of the default root (relative path as stored), in memory; null when absent.</summary>
    public byte[]? ReadNormalFile(string relative)
    {
        if (NormalFile(relative) is not { } full || !File.Exists(full)) return null;
        try { return File.ReadAllBytes(full); }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    /// <summary>The full path of an existing file of the default root (relative path as stored), else null.</summary>
    public string? NormalFullPath(string relative) => NormalFile(relative) is { } full && File.Exists(full) ? full : null;

    private string? NormalFile(string relative)
    {
        if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative)) return null;
        var parts = relative.Split('\\', '/');
        if (parts.Any(p => p is "" or "." or "..")) return null;
        return Path.Combine([_normalRoot, .. parts]);
    }

    // ------------------------------------------------------------------ moves

    public Task<Outcome> MovePhotosAsync(IReadOnlyCollection<int> ids, PurgeSender? send, CancellationToken ct = default) =>
        MoveAsync(ids, send, ct, MovePhoto);

    public Task<Outcome> MoveEntriesAsync(IReadOnlyCollection<int> ids, PurgeSender? send, CancellationToken ct = default) =>
        MoveAsync(ids, send, ct, MoveEntry);

    private delegate string? MoveOne(SqliteConnection normal, SqliteConnection slot, int id, List<PurgeItem> purge);

    private async Task<Outcome> MoveAsync(IReadOnlyCollection<int> ids, PurgeSender? send, CancellationToken ct, MoveOne move)
    {
        var failed = new List<string>();
        var purge = new List<PurgeItem>();
        var moved = 0;
        using (var normal = OpenNormal())
        using (var slot = new SqliteConnectionFactory().CreateOpenConnection())
        {
            foreach (var id in ids.Distinct())
            {
                ct.ThrowIfCancellationRequested();
                var problem = move(normal, slot, id, purge);
                if (problem is null) moved++;
                else if (problem.Length > 0) failed.Add(problem);
            }
            if (moved > 0) Checkpoint(normal);
        }
        var (done, pending) = await SendPendingAsync(purge, send, ct);
        return new Outcome(moved, failed, done, pending);
    }

    /// <summary>One photo; null when moved, "" when there is no such photo, else what went wrong.</summary>
    private string? MovePhoto(SqliteConnection normal, SqliteConnection slot, int id, List<PurgeItem> purge)
    {
        var row = ReadRow(normal, null, "Photo", id);
        if (row is null) return "";
        var path = row["ImagePath"] as string ?? "";
        var label = Label(row["Title"] as string, path);
        if (NormalFullPath(path) is not { } source) return label + " : fichier absent";
        string? stored = null;
        try
        {
            stored = CarryFile(source, path, "archive");
            if (stored is null) return label + " : copie illisible";
            using (var tx = slot.BeginTransaction())
            {
                row["ImagePath"] = stored;
                row["AlbumId"] = row["AlbumId"] is long albumId ? SlotAlbum(normal, slot, tx, albumId) : null;
                // The picture it came from is a row of the default root: its id means nothing in the slot.
                if (row.ContainsKey("VersionOfId")) row["VersionOfId"] = null;
                var newId = Insert(slot, tx, "Photo", row);
                CopyObservations(normal, slot, tx, "Photo", id, newId);
                tx.Commit();
            }
        }
        catch (Exception e) when (e is SqliteException or IOException or UnauthorizedAccessException)
        {
            if (stored is not null) TryDeleteStored(stored);
            return label + " : " + e.Message;
        }

        // Copied and checked: now gone from the default root.
        using (var tx = normal.BeginTransaction())
        {
            purge.AddRange(PurgeItemsOf(normal, tx, "Photo", id, [path]));
            DeleteOwned(normal, tx, "Photo", id);
            ForgetFiles(normal, tx, [path]);
            Exec(normal, tx, "DELETE FROM Photo WHERE Id = $id", ("$id", id));
            tx.Commit();
        }
        DeleteNormalFiles(normal, [path]);
        return null;
    }

    /// <summary>One journal entry with its photos and observations.</summary>
    private string? MoveEntry(SqliteConnection normal, SqliteConnection slot, int id, List<PurgeItem> purge)
    {
        var row = ReadRow(normal, null, "JournalEntry", id);
        if (row is null) return "";
        var label = Label(row["Title"] as string, row["EntryDate"] as string ?? "");
        var photos = ReadRows(normal, null, "SELECT * FROM JournalPhoto WHERE EntryId = $id", ("$id", id));
        var paths = photos.Select(p => p["ImagePath"] as string ?? "").ToList();
        var stored = new List<string>();
        var carried = new List<(Dictionary<string, object?> Row, string Path)>();
        try
        {
            foreach (var (photo, path) in photos.Zip(paths))
            {
                if (NormalFullPath(path) is not { } source) return label + " : une photo est absente (" + Path.GetFileName(path) + ")";
                var s = CarryFile(source, path, "photos");
                if (s is null) return label + " : copie illisible";
                stored.Add(s);
                carried.Add((photo, s));
            }
            using var tx = slot.BeginTransaction();
            var newId = Insert(slot, tx, "JournalEntry", row);
            foreach (var (photo, s) in carried)
            {
                photo["EntryId"] = (long)newId;
                photo["ImagePath"] = s;
                Insert(slot, tx, "JournalPhoto", photo);
            }
            CopyObservations(normal, slot, tx, "JournalEntry", id, newId);
            tx.Commit();
            stored.Clear(); // kept
        }
        catch (Exception e) when (e is SqliteException or IOException or UnauthorizedAccessException)
        {
            return label + " : " + e.Message;
        }
        finally
        {
            foreach (var s in stored) TryDeleteStored(s); // not carried: nothing left half-done in the slot
        }

        using (var tx = normal.BeginTransaction())
        {
            purge.AddRange(PurgeItemsOf(normal, tx, "JournalEntry", id, []));
            foreach (var (photo, path) in photos.Zip(paths))
            {
                var photoId = Convert.ToInt32(photo["Id"]);
                purge.AddRange(PurgeItemsOf(normal, tx, "JournalPhoto", photoId, [path]));
                Exec(normal, tx, "DELETE FROM JournalPhoto WHERE Id = $id", ("$id", photoId));
            }
            DeleteOwned(normal, tx, "JournalEntry", id);
            ForgetFiles(normal, tx, paths);
            Exec(normal, tx, "DELETE FROM JournalEntry WHERE Id = $id", ("$id", id));
            tx.Commit();
        }
        DeleteNormalFiles(normal, paths);
        return null;
    }

    private static string Label(string? title, string fallback) => string.IsNullOrWhiteSpace(title) ? Path.GetFileName(fallback) : title.Trim();

    /// <summary>Writes the picture or video into the slot under a new name (same kind of folder, same extension),
    /// streamed (a video is never whole in memory), and reads it back; returns its relative path, or null when the
    /// stored copy does not read back identical (SHA-256 of both).</summary>
    private static string? CarryFile(string sourceFull, string normalPath, string folder)
    {
        var ext = Path.GetExtension(normalPath);
        if (ext.Length > 10 || ext.Any(ch => !char.IsLetterOrDigit(ch) && ch != '.')) ext = ".jpg";
        var relative = Path.Combine("media", folder, Guid.NewGuid().ToString("N") + ext.ToLowerInvariant());
        var full = MediaStorage.ResolveFullPath(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        byte[] expected;
        using (var source = File.OpenRead(sourceFull)) expected = SHA256.HashData(source);
        DataFiles.CopyIn(sourceFull, full);
        MediaStorage.NoteStored(relative);
        byte[]? back;
        try { using var stored = DataFiles.OpenRead(full); back = SHA256.HashData(stored); }
        catch (CryptographicException) { back = null; }
        if (back is not null && CryptographicOperations.FixedTimeEquals(back, expected)) return relative;
        TryDeleteStored(relative);
        return null;
    }

    private static void TryDeleteStored(string relative)
    {
        try { MediaStorage.DeleteFile(relative); } catch (Exception e) when (e is IOException or SqliteException or UnauthorizedAccessException) { }
    }

    /// <summary>The slot's album of that name, created when missing.</summary>
    private static long? SlotAlbum(SqliteConnection normal, SqliteConnection slot, SqliteTransaction tx, long normalAlbumId)
    {
        var album = ReadRow(normal, null, "PhotoAlbum", normalAlbumId);
        if (album?["Name"] is not string name) return null;
        using (var find = Command(slot, tx, "SELECT Id FROM PhotoAlbum WHERE Name = $n ORDER BY Id LIMIT 1", ("$n", name)))
            if (find.ExecuteScalar() is long existing) return existing;
        album.Remove("HiddenAt"); album.Remove("DeletedAt"); // a new album of the slot, in view
        return Insert(slot, tx, "PhotoAlbum", album);
    }

    private static void CopyObservations(SqliteConnection normal, SqliteConnection slot, SqliteTransaction tx, string kind, long oldId, long newId)
    {
        if (!HasTable(normal, "Observation")) return;
        foreach (var obs in ReadRows(normal, null, "SELECT * FROM Observation WHERE OwnerKind = $k AND OwnerId = $id", ("$k", kind), ("$id", oldId)))
        {
            obs["OwnerId"] = newId;
            Insert(slot, tx, "Observation", obs);
        }
    }

    // ------------------------------------------------------------------ the default database

    /// <summary>What the hub needs to remove this row everywhere: its sync id, those of the rows the app deletes with
    /// it, and the hashes of its files (and their edit versions) as listed or sent from here.</summary>
    private static List<PurgeItem> PurgeItemsOf(SqliteConnection db, SqliteTransaction tx, string table, long id, IReadOnlyList<string> paths)
    {
        var items = new List<PurgeItem>();
        var hasMap = HasTable(db, "sync_map", tx);
        // Each row about to be deleted: its hub ids, and its remembered values cleared.
        void Synced(string type, long localId)
        {
            if (!hasMap) return;
            using (var r = Query(db, tx, "SELECT sync_id FROM sync_map WHERE entity_type = $t AND local_id = $l AND deleted = 0", ("$t", type), ("$l", localId)))
                while (r.Read()) items.Add(new PurgeItem(type, r.GetString(0), null));
            ClearSynced(db, tx, type, localId);
        }

        var hashes = FileHashes(db, tx, paths);
        Synced(table, id);
        foreach (var obs in OwnedObservationIds(db, tx, table, id))
        {
            Synced("Observation", obs);
            if (HasTable(db, "Reference", tx))
                foreach (var refId in Ids(db, tx, "SELECT Id FROM Reference WHERE ObservationId = $id", ("$id", obs))) Synced("Reference", refId);
        }
        if (HasTable(db, "CalendarEventLink", tx))
            foreach (var link in Ids(db, tx, "SELECT Id FROM CalendarEventLink WHERE Kind = $k AND PrimaryId = $id", ("$k", table), ("$id", id))) Synced("CalendarEventLink", link);
        items.AddRange(hashes.Select(h => new PurgeItem(null, null, h)));
        return items;
    }

    private static List<long> OwnedObservationIds(SqliteConnection db, SqliteTransaction tx, string kind, long id) =>
        HasTable(db, "Observation", tx) ? Ids(db, tx, "SELECT Id FROM Observation WHERE OwnerKind = $k AND OwnerId = $id", ("$k", kind), ("$id", id)) : [];

    /// <summary>As the app's own delete: the observations of the item and their project references; plus the calendar
    /// links to it (they carry its title).</summary>
    private static void DeleteOwned(SqliteConnection db, SqliteTransaction tx, string kind, long id)
    {
        var observations = OwnedObservationIds(db, tx, kind, id);
        if (HasTable(db, "Reference", tx))
            foreach (var obs in observations) Exec(db, tx, "DELETE FROM Reference WHERE ObservationId = $id", ("$id", obs));
        if (observations.Count > 0) Exec(db, tx, "DELETE FROM Observation WHERE OwnerKind = $k AND OwnerId = $id", ("$k", kind), ("$id", id));
        if (HasTable(db, "CalendarEventLink", tx)) Exec(db, tx, "DELETE FROM CalendarEventLink WHERE Kind = $k AND PrimaryId = $id", ("$k", kind), ("$id", id));
    }

    /// <summary>The file listings of these pictures and their edit versions go; so do the values remembered for the
    /// rows being deleted (sync_map keeps only what the engine needs to send the deletion: ids and revision).</summary>
    private static void ForgetFiles(SqliteConnection db, SqliteTransaction tx, IReadOnlyList<string> paths)
    {
        foreach (var key in paths.Select(Key).Where(k => k.Length > 0))
        {
            var root = RootOf(key);
            if (HasTable(db, "sync_file", tx))
            {
                foreach (var fileId in Ids(db, tx, "SELECT Id FROM sync_file WHERE lower(replace(Path, '\\', '/')) = $k OR lower(replace(Path, '\\', '/')) = $r OR lower(replace(Path, '\\', '/')) LIKE $e ESCAPE '!'",
                             ("$k", key), ("$r", root), ("$e", Like(root) + ".edit-%")))
                {
                    ClearSynced(db, tx, "MediaFile", fileId);
                    Exec(db, tx, "DELETE FROM sync_file WHERE Id = $id", ("$id", fileId));
                }
            }
            if (HasTable(db, "sync_file_local", tx))
                Exec(db, tx, "DELETE FROM sync_file_local WHERE lower(replace(path, '\\', '/')) = $k OR lower(replace(path, '\\', '/')) = $r OR lower(replace(path, '\\', '/')) LIKE $e ESCAPE '!'",
                    ("$k", key), ("$r", root), ("$e", Like(root) + ".edit-%"));
            if (HasTable(db, "sync_keep", tx))
                Exec(db, tx, "DELETE FROM sync_keep WHERE lower(replace(path, '\\', '/')) = $k", ("$k", key));
        }
    }

    /// <summary>A row about to be deleted: the engine keeps its ids and revision (to send or receive the deletion) but no
    /// longer its values; a field conflict set aside for it goes.</summary>
    private static void ClearSynced(SqliteConnection db, SqliteTransaction tx, string type, long localId)
    {
        if (!HasTable(db, "sync_map", tx)) return;
        Exec(db, tx, "UPDATE sync_map SET synced_values = NULL WHERE entity_type = $t AND local_id = $l", ("$t", type), ("$l", localId));
        if (HasTable(db, "sync_conflict", tx)) Exec(db, tx, "DELETE FROM sync_conflict WHERE entity_type = $t AND local_id = $l", ("$t", type), ("$l", localId));
    }

    private static List<string> FileHashes(SqliteConnection db, SqliteTransaction tx, IReadOnlyList<string> paths)
    {
        var hashes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var key in paths.Select(Key).Where(k => k.Length > 0))
        {
            var root = RootOf(key);
            foreach (var (table, column, extra) in new[] { ("sync_file", "Path", ""), ("sync_file_local", "path", " AND uploaded = 1") })
            {
                if (!HasTable(db, table, tx)) continue;
                using var r = Query(db, tx, $"SELECT {(table == "sync_file" ? "Hash" : "hash")} FROM {table} WHERE (lower(replace({column}, '\\', '/')) = $k OR lower(replace({column}, '\\', '/')) = $r OR lower(replace({column}, '\\', '/')) LIKE $e ESCAPE '!'){extra}",
                    ("$k", key), ("$r", root), ("$e", Like(root) + ".edit-%"));
                while (r.Read())
                    if (!r.IsDBNull(0) && r.GetString(0).ToLowerInvariant() is { Length: 64 } h && h.All(Uri.IsHexDigit)) hashes.Add(h);
            }
        }
        return hashes.ToList();
    }

    /// <summary>The picture and every version of it (its original, its ".edit-" files) in its folder of the default root,
    /// unless another row of the default database still uses that file.</summary>
    private void DeleteNormalFiles(SqliteConnection db, IReadOnlyList<string> paths)
    {
        var referenced = ReferencedKeys(db);
        foreach (var path in paths)
        {
            if (NormalFile(path) is not { } full) continue;
            var folder = Path.GetDirectoryName(full);
            var key = Key(path);
            var rootName = RootOf(Path.GetFileName(full));
            var prefix = key[..(key.LastIndexOf('/') + 1)];
            var candidates = new List<string> { full };
            if (folder is not null && Directory.Exists(folder))
                candidates.AddRange(Directory.EnumerateFiles(folder).Where(f =>
                {
                    var name = Path.GetFileName(f);
                    return name.Equals(rootName, StringComparison.OrdinalIgnoreCase) || name.StartsWith(rootName + EditMarker, StringComparison.OrdinalIgnoreCase);
                }));
            foreach (var file in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (referenced.Contains(prefix + Path.GetFileName(file).ToLowerInvariant())) continue;
                // The PC's poster of a video (cache\posters) is keyed by the file's path, length and date: found
                // before the file goes, then wiped with it (both spellings of the path the app may have used).
                if (MediaKinds.IsVideo(Path.GetFileName(file)))
                    foreach (var asUsed in new[] { file, file.Equals(full, StringComparison.OrdinalIgnoreCase) ? Path.Combine(_normalRoot, path) : file }.Distinct(StringComparer.OrdinalIgnoreCase))
                        if (VideoFrames.PosterCacheFile(_normalRoot, asUsed) is { } poster) Wipe.File(poster);
                try { if (File.Exists(file)) File.Delete(file); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    private static HashSet<string> ReferencedKeys(SqliteConnection db)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (table, column) in FileColumns)
        {
            if (!HasTable(db, table) || !HasColumn(db, table, column)) continue;
            using var r = Query(db, null, $"SELECT \"{column}\" FROM \"{table}\" WHERE \"{column}\" IS NOT NULL");
            while (r.Read()) if (r.GetValue(0) is string p && p.Length > 0) set.Add(Key(p));
        }
        return set;
    }

    /// <summary>"Media\Archive\X.jpg" → "media/archive/x.jpg".</summary>
    private static string Key(string path) => path.Replace('\\', '/').Trim('/').ToLowerInvariant();

    /// <summary>"…/x.jpg.edit-1a2b3c4d.from-….jpg" → "…/x.jpg" (the original's key).</summary>
    internal static string RootOf(string key)
    {
        var at = key.IndexOf(EditMarker, StringComparison.Ordinal);
        return at < 0 ? key : key[..at];
    }

    private static string Like(string s) => s.Replace("!", "!!").Replace("%", "!%").Replace("_", "!_");

    // ------------------------------------------------------------------ the hub

    /// <summary>Sends this request together with any still pending in the slot; what could not be sent stays pending.</summary>
    private static async Task<(bool Done, int Pending)> SendPendingAsync(List<PurgeItem> fresh, PurgeSender? send, CancellationToken ct)
    {
        using var slot = new SqliteConnectionFactory().CreateOpenConnection();
        Exec(slot, null, PendingDdl);
        if (fresh.Count > 0)
        {
            using var tx = slot.BeginTransaction();
            foreach (var it in fresh.Distinct())
                Exec(slot, tx, "INSERT INTO intake_pending (entity, sync_id, hash) VALUES ($e, $s, $h)", ("$e", it.Entity), ("$s", it.SyncId), ("$h", it.Hash));
            tx.Commit();
        }
        var pending = new List<(long Id, PurgeItem Item)>();
        using (var r = Query(slot, null, "SELECT id, entity, sync_id, hash FROM intake_pending ORDER BY id"))
            while (r.Read())
                pending.Add((r.GetInt64(0), new PurgeItem(r.IsDBNull(1) ? null : r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2), r.IsDBNull(3) ? null : r.GetString(3))));
        if (pending.Count == 0) return (true, 0);
        if (send is null) return (false, pending.Count);
        var sent = 0;
        foreach (var batch in pending.Chunk(500))
        {
            try { await send(batch.Select(p => p.Item).ToList(), ct); }
            catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested) { break; }
            using var tx = slot.BeginTransaction();
            foreach (var (id, _) in batch) Exec(slot, tx, "DELETE FROM intake_pending WHERE id = $id", ("$id", id));
            tx.Commit();
            sent += batch.Length;
        }
        return (sent == pending.Count, pending.Count - sent);
    }

    /// <summary>At slot start: sends the removal requests left pending (hub unreachable last time). Returns how many remain.</summary>
    public static async Task<int> RetryPendingAsync(PurgeSender? send, CancellationToken ct = default)
    {
        if (!AppPaths.InSlot) return 0;
        var (_, pending) = await SendPendingAsync([], send, ct);
        return pending;
    }

    // ------------------------------------------------------------------ rows

    private static Dictionary<string, object?>? ReadRow(SqliteConnection db, SqliteTransaction? tx, string table, long id) =>
        HasTable(db, table, tx) ? ReadRows(db, tx, $"SELECT * FROM \"{table}\" WHERE Id = $id", ("$id", id)).FirstOrDefault() : null;

    private static List<Dictionary<string, object?>> ReadRows(SqliteConnection db, SqliteTransaction? tx, string sql, params (string, object?)[] args)
    {
        var rows = new List<Dictionary<string, object?>>();
        using var r = Query(db, tx, sql, args);
        while (r.Read())
        {
            var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < r.FieldCount; i++) row[r.GetName(i)] = r.IsDBNull(i) ? null : r.GetValue(i);
            rows.Add(row);
        }
        return rows;
    }

    /// <summary>Inserts the row's values for the columns the slot table has (its own id excepted); returns the new id.</summary>
    private static long Insert(SqliteConnection db, SqliteTransaction tx, string table, Dictionary<string, object?> row)
    {
        var columns = Columns(db, tx, table).Where(c => !c.Equals("Id", StringComparison.OrdinalIgnoreCase) && row.ContainsKey(c)).ToList();
        using var cmd = Command(db, tx, $"INSERT INTO \"{table}\" ({string.Join(", ", columns.Select(c => $"\"{c}\""))}) VALUES ({string.Join(", ", columns.Select((_, i) => "$p" + i))}); SELECT last_insert_rowid();");
        for (var i = 0; i < columns.Count; i++) cmd.Parameters.AddWithValue("$p" + i, row[columns[i]] ?? DBNull.Value);
        return (long)cmd.ExecuteScalar()!;
    }

    private static List<string> Columns(SqliteConnection db, SqliteTransaction? tx, string table)
    {
        var list = new List<string>();
        using var r = Query(db, tx, $"SELECT name FROM pragma_table_info('{table}')");
        while (r.Read()) list.Add(r.GetString(0));
        return list;
    }

    private static bool HasColumn(SqliteConnection db, string table, string column) =>
        Columns(db, null, table).Contains(column, StringComparer.OrdinalIgnoreCase);

    /// <summary>" WHERE DeletedAt IS NULL" where the table has the Akashic bin's column: what is in the bin is not offered.</summary>
    private static string Live(SqliteConnection db, string table)
    {
        using var cmd = Command(db, null, $"SELECT COUNT(*) FROM pragma_table_info('{table}') WHERE name = 'DeletedAt'");
        return (long)cmd.ExecuteScalar()! > 0 ? " WHERE DeletedAt IS NULL" : "";
    }

    private static bool HasTable(SqliteConnection db, string table, SqliteTransaction? tx = null)
    {
        using var cmd = Command(db, tx, "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = $n", ("$n", table));
        return (long)cmd.ExecuteScalar()! > 0;
    }

    private static List<long> Ids(SqliteConnection db, SqliteTransaction? tx, string sql, params (string, object?)[] args)
    {
        var ids = new List<long>();
        using var r = Query(db, tx, sql, args);
        while (r.Read()) ids.Add(r.GetInt64(0));
        return ids;
    }

    private static SqliteCommand Command(SqliteConnection db, SqliteTransaction? tx, string sql, params (string Name, object? Value)[] args)
    {
        var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return cmd;
    }

    private static SqliteDataReader Query(SqliteConnection db, SqliteTransaction? tx, string sql, params (string, object?)[] args)
    {
        var cmd = Command(db, tx, sql, args);
        return cmd.ExecuteReader(System.Data.CommandBehavior.Default);
    }

    private static void Exec(SqliteConnection db, SqliteTransaction? tx, string sql, params (string, object?)[] args)
    {
        using var cmd = Command(db, tx, sql, args);
        cmd.ExecuteNonQuery();
    }
}
