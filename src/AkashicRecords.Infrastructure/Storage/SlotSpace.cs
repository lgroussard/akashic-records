using System.Security.Cryptography;
using AkashicRecords.Infrastructure.Configuration;
using AkashicRecords.Infrastructure.Persistence;
using AkashicRecords.Sync;
using Microsoft.Data.Sqlite;

namespace AkashicRecords.Infrastructure.Storage;

/// <summary>
/// What a profile slot holds and where (« Espace »), and the ways to make it smaller or to end it:
///  - <see cref="Measure"/>: files per kind, on the hub (slot_object) or still waiting on this disk, the slot folder's
///    size, the memory cache of SlotObjects;
///  - <see cref="Items"/> / <see cref="DeleteItems"/>: photos, videos and journal entries removed for good, rows and
///    files (the hub's copies go at the next pass, which the caller runs at once; the other device then drops the rows);
///  - <see cref="DestroyAsync"/>: the whole slot, the hub's store first (DELETE /compute/cache), then this folder;
///  - <see cref="CheckStoreAsync"/>: at entry, a store removed from another device makes this copy go too.
/// Once the hub has said the store is gone, the slot remembers it (slot_meta): it keeps working on this device only,
/// its files staying on disk, and is never wiped again for that reason.
/// Only in a slot: outside one every call does nothing.
/// </summary>
public static class SlotSpace
{
    public enum Kind { Photos, Videos, JournalPictures, Books, Other }

    public sealed record KindUsage(Kind Kind, int OnHub, long HubBytes, int Waiting, long WaitingBytes);

    public sealed record Usage(IReadOnlyList<KindUsage> Kinds, long FolderBytes, long DatabaseBytes, int MemoryObjects, long MemoryBytes);

    /// <summary>One thing that can be removed: a photo or video (Photo row), or a journal entry with its pictures.</summary>
    public sealed record Item(Kind Kind, int Id, string Label, string Date, long Bytes, int Files);

    private const string MetaDdl = "CREATE TABLE IF NOT EXISTS slot_meta (k TEXT PRIMARY KEY, v TEXT NOT NULL)";

    /// <summary>The kind of a stored file, from the folder the app puts it in.</summary>
    public static Kind KindOf(string relative)
    {
        var p = relative.Replace('\\', '/').TrimStart('/').ToLowerInvariant();
        if (p.StartsWith("media/archive/", StringComparison.Ordinal)) return MediaKinds.IsVideo(p) ? Kind.Videos : Kind.Photos;
        if (p.StartsWith("media/photos/", StringComparison.Ordinal)) return Kind.JournalPictures;
        if (p.StartsWith("books/", StringComparison.Ordinal)) return Kind.Books;
        return Kind.Other;
    }

    // ------------------------------------------------------------------ measuring

    public static Usage Measure()
    {
        if (AppPaths.Slot is not { } slot) return new Usage([], 0, 0, 0, 0);
        var hub = new Dictionary<Kind, (int N, long Bytes)>();
        var waiting = new Dictionary<Kind, (int N, long Bytes)>();
        var listed = new HashSet<string>(StringComparer.Ordinal);
        using (var c = Open())
        {
            using (var cmd = c.CreateCommand())
            {
                cmd.CommandText = "SELECT name, path, size FROM slot_object";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    listed.Add(r.GetString(0));
                    var k = KindOf(r.GetString(1));
                    var (n, b) = hub.GetValueOrDefault(k);
                    hub[k] = (n + 1, b + r.GetInt64(2));
                }
            }
            using (var cmd = c.CreateCommand())
            {
                cmd.CommandText = "SELECT path FROM file_index";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    var relative = r.GetString(0);
                    if (!SlotObjects.IsHubOnly(relative)) continue;
                    var info = new FileInfo(AppPaths.File(relative));
                    if (!info.Exists) continue;
                    // A copy left on disk of what the hub already holds is not « waiting »: « Vider le cache » takes it.
                    if (SlotObjects.NameOf(info.FullName) is { } name && listed.Contains(name)) continue;
                    var k = KindOf(relative);
                    var (n, b) = waiting.GetValueOrDefault(k);
                    waiting[k] = (n + 1, b + info.Length);
                }
            }
        }
        var kinds = Enum.GetValues<Kind>().Select(k =>
        {
            var (hn, hb) = hub.GetValueOrDefault(k);
            var (wn, wb) = waiting.GetValueOrDefault(k);
            return new KindUsage(k, hn, hb, wn, wb);
        }).ToList();
        var folder = new DirectoryInfo(AppPaths.SlotFolder(slot.SlotId));
        long folderBytes = 0, dbBytes = 0;
        if (folder.Exists)
        {
            foreach (var f in folder.EnumerateFiles("*", SearchOption.AllDirectories))
            {
                long length;
                try { length = f.Length; } catch (IOException) { continue; }
                folderBytes += length;
                if (f.DirectoryName == folder.FullName) dbBytes += length; // "d" and its journal files: the rest is in hh\ folders
            }
        }
        var (objects, memory) = SlotObjects.MemoryUse;
        return new Usage(kinds, folderBytes, dbBytes, objects, memory);
    }

    /// <summary>The photos, videos and journal entries of the slot, newest first, with the size of their files.</summary>
    public static List<Item> Items()
    {
        var items = new List<Item>();
        if (!AppPaths.InSlot) return items;
        using var c = Open();
        var sizes = new Dictionary<string, long>(StringComparer.Ordinal);
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "SELECT path, size FROM slot_object";
            using var r = cmd.ExecuteReader();
            while (r.Read()) sizes[Key(r.GetString(0))] = r.GetInt64(1);
        }
        long SizeOf(string? relative)
        {
            if (string.IsNullOrEmpty(relative)) return 0;
            if (sizes.TryGetValue(Key(relative), out var s)) return s;
            var local = new FileInfo(AppPaths.File(relative));
            return local.Exists ? local.Length : 0;
        }
        if (HasTable(c, "Photo"))
        {
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT Id, ImagePath, Title, COALESCE(TakenDate, ImportedAt) FROM Photo ORDER BY COALESCE(TakenDate, ImportedAt) DESC";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var path = r.IsDBNull(1) ? "" : r.GetString(1);
                var title = r.IsDBNull(2) ? "" : r.GetString(2).Trim();
                var date = r.IsDBNull(3) ? "" : r.GetString(3);
                items.Add(new Item(MediaKinds.IsVideo(path) ? Kind.Videos : Kind.Photos, r.GetInt32(0),
                    title.Length > 0 ? title : Path.GetFileName(path), Day(date), SizeOf(path), 1));
            }
        }
        if (HasTable(c, "JournalEntry"))
        {
            var pictures = new Dictionary<int, List<string>>();
            if (HasTable(c, "JournalPhoto"))
            {
                using var cmd = c.CreateCommand();
                cmd.CommandText = "SELECT EntryId, ImagePath FROM JournalPhoto";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    if (!pictures.TryGetValue(r.GetInt32(0), out var list)) pictures[r.GetInt32(0)] = list = new();
                    if (!r.IsDBNull(1)) list.Add(r.GetString(1));
                }
            }
            using (var cmd = c.CreateCommand())
            {
                cmd.CommandText = "SELECT Id, EntryDate, Title, Text FROM JournalEntry ORDER BY EntryDate DESC";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    var id = r.GetInt32(0);
                    var title = r.IsDBNull(2) ? "" : r.GetString(2).Trim();
                    if (title.Length == 0 && !r.IsDBNull(3)) title = FirstLine(r.GetString(3));
                    var files = pictures.GetValueOrDefault(id) ?? [];
                    items.Add(new Item(Kind.JournalPictures, id, title, Day(r.IsDBNull(1) ? "" : r.GetString(1)), files.Sum(SizeOf), files.Count));
                }
            }
        }
        return items;
    }

    /// <summary>
    /// Removes items for good: their rows (with their observations and calendar links) and their files, here and,
    /// at the next pass, on the hub. The sync then tells the other device. Returns how many went.
    /// </summary>
    public static int DeleteItems(IEnumerable<Item> items)
    {
        if (!AppPaths.InSlot) return 0;
        var files = new List<string>();
        var count = 0;
        using (var c = Open())
        using (var tx = c.BeginTransaction())
        {
            foreach (var item in items)
            {
                if (item.Kind is Kind.Photos or Kind.Videos)
                {
                    if (Scalar(c, tx, "SELECT ImagePath FROM Photo WHERE Id = $id", item.Id) is not string path) continue;
                    files.Add(path);
                    Exec(c, tx, "DELETE FROM Photo WHERE Id = $id", item.Id);
                    DropOwned(c, tx, Domain.Observation.PhotoOwner, item.Id);
                }
                else if (item.Kind == Kind.JournalPictures)
                {
                    if (Scalar(c, tx, "SELECT Id FROM JournalEntry WHERE Id = $id", item.Id) is null) continue;
                    if (HasTable(c, "JournalPhoto", tx))
                    {
                        using (var cmd = c.CreateCommand())
                        {
                            cmd.Transaction = tx;
                            cmd.CommandText = "SELECT ImagePath FROM JournalPhoto WHERE EntryId = $id";
                            cmd.Parameters.AddWithValue("$id", item.Id);
                            using var r = cmd.ExecuteReader();
                            while (r.Read()) if (!r.IsDBNull(0)) files.Add(r.GetString(0));
                        }
                        Exec(c, tx, "DELETE FROM JournalPhoto WHERE EntryId = $id", item.Id);
                    }
                    Exec(c, tx, "DELETE FROM JournalEntry WHERE Id = $id", item.Id);
                    DropOwned(c, tx, Domain.Observation.JournalEntryOwner, item.Id);
                }
                else continue;
                count++;
            }
            tx.Commit();
        }
        // The rows first: a file that cannot go now is only a leftover, never a row pointing at nothing.
        // Every version of each picture goes with it (the original, the earlier edits), when no row names it any more.
        HashSet<string> referenced;
        using (var c = Open()) referenced = ReferencedKeys(c);
        foreach (var path in UnusedVersions(files, MediaStorage.ListStored, referenced))
        {
            try { MediaStorage.DeleteFile(path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException) { }
        }
        return count;
    }

    private const string EditMark = ".edit-";

    /// <summary>
    /// The files to remove after rows were removed: each of `paths` and every version of its root (the original
    /// `root`, its edits `root.edit-*`, as listed by `listStored(folder, namePrefix)`, which returns folder + name),
    /// minus those a row still names (`referenced`, keys of <see cref="PathKey"/>). Same rule on the phone (SlotSpace.kt).
    /// </summary>
    public static List<string> UnusedVersions(IEnumerable<string> paths, Func<string, string, IEnumerable<string>> listStored, ISet<string> referenced)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        void Add(string p)
        {
            var k = PathKey(p);
            if (!referenced.Contains(k) && seen.Add(k)) result.Add(p);
        }
        foreach (var path in paths)
        {
            if (string.IsNullOrEmpty(path)) continue;
            Add(path);
            var cut = Math.Max(path.LastIndexOf('/'), path.LastIndexOf('\\')) + 1;
            var dir = path[..cut];
            var name = path[cut..];
            var at = name.IndexOf(EditMark, StringComparison.OrdinalIgnoreCase);
            var root = at >= 0 ? name[..at] : name;
            if (root.Length == 0) continue;
            foreach (var stored in listStored(dir, root))
            {
                if (stored.Length <= dir.Length) continue;
                var n = stored[dir.Length..];
                if (n.Equals(root, StringComparison.OrdinalIgnoreCase) || n.StartsWith(root + EditMark, StringComparison.OrdinalIgnoreCase)) Add(stored);
            }
        }
        return result;
    }

    /// <summary>A path as compared between rows and stored files: forward slashes, no leading one, lower case.</summary>
    public static string PathKey(string path) => path.Replace('\\', '/').TrimStart('/').ToLowerInvariant();

    // Every path a row of the slot still names (rows in the bin included: they come back with their files).
    private static HashSet<string> ReferencedKeys(SqliteConnection c)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (table, column) in AkashicCatalog.FileColumns)
        {
            if (!HasTable(c, table)) continue;
            try
            {
                using var cmd = c.CreateCommand();
                cmd.CommandText = $"SELECT \"{column}\" FROM \"{table}\" WHERE \"{column}\" IS NOT NULL AND \"{column}\" <> ''";
                using var r = cmd.ExecuteReader();
                while (r.Read()) keys.Add(PathKey(r.GetString(0)));
            }
            catch (SqliteException) { /* a column this layout lacks */ }
        }
        return keys;
    }

    // Observations (and their references) and calendar links of a removed item, as the views do when one is deleted.
    private static void DropOwned(SqliteConnection c, SqliteTransaction tx, string kind, int id)
    {
        if (HasTable(c, "Observation", tx))
        {
            if (HasTable(c, "Reference", tx))
                Exec(c, tx, "DELETE FROM Reference WHERE ObservationId IN (SELECT Id FROM Observation WHERE OwnerKind = $k AND OwnerId = $id)", id, kind);
            Exec(c, tx, "DELETE FROM Observation WHERE OwnerKind = $k AND OwnerId = $id", id, kind);
        }
        if (HasTable(c, "CalendarEventLink", tx))
            Exec(c, tx, "DELETE FROM CalendarEventLink WHERE Kind = $k AND PrimaryId = $id", id, kind);
    }

    /// <summary>« Vider le cache »: the memory cache, and the copies left on disk of files the hub already holds.</summary>
    public static (int Files, long Bytes) ClearCache()
    {
        SlotObjects.ClearMemory();
        return SlotObjects.RemoveLeftovers();
    }

    // ------------------------------------------------------------------ the store gone

    /// <summary>True once the hub said this slot's store was removed: the slot then stays on this device only.</summary>
    public static bool HubGone
    {
        get
        {
            if (!AppPaths.InSlot || !AppPaths.SlotExists(AppPaths.Slot!)) return false;
            using var c = Open();
            return Scalar(c, null, "SELECT v FROM slot_meta WHERE k = 'hub'", 0) as string == "gone";
        }
    }

    private static void MarkHubGone()
    {
        using var c = Open();
        Exec(c, null, "INSERT OR REPLACE INTO slot_meta(k, v) VALUES ('hub', 'gone')", 0);
    }

    /// <summary>
    /// At entry, before anything of the slot is open: asks the hub whether the store is still there. Removed (from
    /// the other device's « Détruire »): this copy goes, the slot starts empty and remembers it (<see cref="HubGone"/>).
    /// True when that happened. Unreachable, or already known: nothing happens.
    /// </summary>
    public static async Task<bool> CheckStoreAsync(CacheClient client, CancellationToken ct = default)
    {
        if (AppPaths.Slot is not { } slot || HubGone) return false;
        if (!await client.IsRemovedAsync(ct)) return false;
        SlotObjects.ClearMemory();
        WipeLocal(slot.SlotId);
        Directory.CreateDirectory(AppPaths.SlotFolder(slot.SlotId));
        MarkHubGone();
        return true;
    }

    // ------------------------------------------------------------------ destroying

    /// <summary>
    /// « Détruire »: the hub's store goes first (refused with a HubException when the hub cannot be reached or is not
    /// set up: nothing is touched then), then this slot's folder, database included. False when some local file could
    /// not be deleted yet (still open): the caller tries again with <see cref="WipeLocal"/> on the way out.
    /// With `box` (the compute box), what the store points to there goes before the store: its style copies and the
    /// jobs and results of its requests (ComputeBox.RemoveLeftoversAsync), which could otherwise still be listed.
    /// </summary>
    public static async Task<bool> DestroyAsync(CacheClient? client, CacheClient? box = null, CancellationToken ct = default)
    {
        if (AppPaths.Slot is not { } slot) return false;
        if (!HubGone)
        {
            if (client is null) throw new HubException("Aucun hub relié : rien n'a été effacé.");
            if (box is not null) await ComputeBox.RemoveLeftoversAsync(client, box, ct);
            await client.RemoveStoreAsync(ct);
        }
        SlotObjects.Configure(null);
        SlotObjects.ClearMemory();
        return WipeLocal(slot.SlotId);
    }

    /// <summary>Deletes a slot's folder (database, its journal files, waiting files). True when nothing is left.</summary>
    public static bool WipeLocal(string slotId)
    {
        var folder = AppPaths.SlotFolder(slotId);
        SqliteConnection.ClearAllPools();
        for (var attempt = 0; ; attempt++)
        {
            if (!Directory.Exists(folder)) return true;
            try
            {
                // Overwritten first where possible: a deleted file's blocks would otherwise stay as they were.
                foreach (var f in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)) Scrub(f);
                Directory.Delete(folder, recursive: true);
                return true;
            }
            catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && attempt < 8)
            {
                Thread.Sleep(150);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }
    }

    // Small files only (the database, previews, pictures waiting): random bytes over them before the delete.
    private static void Scrub(string path)
    {
        var info = new FileInfo(path);
        if (info.Length is 0 or > 64L * 1024 * 1024) return;
        using var f = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.None);
        var block = new byte[64 * 1024];
        for (long done = 0; done < info.Length; done += block.Length)
        {
            RandomNumberGenerator.Fill(block);
            f.Write(block, 0, (int)Math.Min(block.Length, info.Length - done));
        }
        f.Flush(flushToDisk: true);
    }

    // ------------------------------------------------------------------ plumbing

    private static SqliteConnection Open()
    {
        var c = new SqliteConnectionFactory().CreateOpenConnection();
        using var cmd = c.CreateCommand();
        cmd.CommandText = MetaDdl + ";" + """
            CREATE TABLE IF NOT EXISTS slot_object (name TEXT PRIMARY KEY, path TEXT NOT NULL, size INTEGER NOT NULL, hash TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS file_index (key TEXT PRIMARY KEY, path TEXT NOT NULL);
            """;
        cmd.ExecuteNonQuery();
        return c;
    }

    private static string Key(string relative) => relative.Replace('\\', '/').TrimStart('/').ToLowerInvariant();

    private static string Day(string date) => date.Length >= 10 ? date[..10] : date;

    private static string FirstLine(string text)
    {
        var line = text.TrimStart().Split('\n', 2)[0].Trim();
        return line.Length > 60 ? line[..60] + "…" : line;
    }

    private static bool HasTable(SqliteConnection c, string table, SqliteTransaction? tx = null) =>
        Scalar(c, tx, "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = $k", 0, table) is long n && n > 0;

    private static object? Scalar(SqliteConnection c, SqliteTransaction? tx, string sql, int id, string? k = null)
    {
        using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        if (sql.Contains("$id")) cmd.Parameters.AddWithValue("$id", id);
        if (k is not null) cmd.Parameters.AddWithValue("$k", k);
        var v = cmd.ExecuteScalar();
        return v is DBNull ? null : v;
    }

    private static void Exec(SqliteConnection c, SqliteTransaction? tx, string sql, int id, string? k = null)
    {
        using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        if (sql.Contains("$id")) cmd.Parameters.AddWithValue("$id", id);
        if (k is not null) cmd.Parameters.AddWithValue("$k", k);
        cmd.ExecuteNonQuery();
    }
}
