using System.Collections.Concurrent;
using System.Security.Cryptography;
using AkashicRecords.Infrastructure.Configuration;
using AkashicRecords.Infrastructure.Persistence;
using AkashicRecords.Sync;
using Microsoft.Data.Sqlite;

namespace AkashicRecords.Infrastructure.Storage;

/// <summary>
/// In a profile slot, the files of the catalogue (media, books, tickets) are kept on the hub only, in the slot's
/// keyed cache store (CacheClient, the hub's ComputeCache): this device keeps none of them on disk.
///  - An object is the file's SlotFile bytes (already encrypted with the slot's file key), named on the hub by its
///    keyed name (the 64 hex of its local keyed path), labelled with its relative path (sealed).
///  - A new file is written locally (keyed, encrypted) as before, only as a pending upload: <see cref="SendPendingAsync"/>
///    puts it on the hub, checks what the hub holds (size and SHA-256), then deletes the local copy. A picture also
///    gets a small preview, made here, stored as another object (relative path + "#thumb").
///  - A read of a file not on disk fetches it into memory (an LRU of encrypted bytes, decrypted when read).
///    When the hub cannot be reached, reads fail at once for a little while (callers show a placeholder).
///  - The slot database lists what the hub holds (slot_object), refreshed at every pass, and the deletions still to
///    send (slot_object_gone).
/// Outside a slot nothing here is used.
/// </summary>
public static class SlotObjects
{
    private const string Ddl = """
        CREATE TABLE IF NOT EXISTS slot_object (name TEXT PRIMARY KEY, path TEXT NOT NULL, size INTEGER NOT NULL, hash TEXT NOT NULL);
        CREATE TABLE IF NOT EXISTS slot_object_gone (name TEXT PRIMARY KEY);
        CREATE TABLE IF NOT EXISTS file_index (key TEXT PRIMARY KEY, path TEXT NOT NULL);
        """;

    public const string ThumbSuffix = "#thumb";
    private static readonly TimeSpan OfflinePause = TimeSpan.FromSeconds(20);

    private static CacheClient? _client;
    private static DateTime _offlineUntil;
    private static Dictionary<string, (string Path, long Size)>? _known;
    private static readonly object Gate = new();
    private static readonly SemaphoreSlim PassGate = new(1, 1);

    /// <summary>Picture (decrypted bytes) to a small JPEG preview, or null; set by the app (it holds the image library).</summary>
    public static Func<byte[], byte[]?>? MakeThumbnail { get; set; }

    /// <summary>Bytes of encrypted objects kept in memory.</summary>
    public static long MemoryBudget { get; set; } = 256L * 1024 * 1024;

    /// <summary>The hub link of this run (null: not paired, every hub-only file is unavailable).</summary>
    public static void Configure(CacheClient? client)
    {
        _client = client;
        _offlineUntil = default;
    }

    public static bool HubConfigured => _client is not null;

    /// <summary>A hub-only file was written here (it waits on disk to be sent): the app may run a pass soon.</summary>
    public static event Action? PendingAdded;

    internal static void NotePending(string relative)
    {
        if (AppPaths.InSlot && IsHubOnly(relative)) PendingAdded?.Invoke();
    }

    /// <summary>True when the last call to the hub failed a moment ago.</summary>
    public static bool Offline => _client is null || DateTime.UtcNow < _offlineUntil;

    /// <summary>The kinds of files kept on the hub only: the catalogue's (media\…, books\…, tickets\…), not the settings.</summary>
    public static bool IsHubOnly(string relative)
    {
        var p = relative.Replace('\\', '/').TrimStart('/').ToLowerInvariant();
        return p.StartsWith("media/", StringComparison.Ordinal) || p.StartsWith("books/", StringComparison.Ordinal) || p.StartsWith("tickets/", StringComparison.Ordinal)
            || p.StartsWith("references/", StringComparison.Ordinal);
    }

    /// <summary>The object name of a full path inside the slot folder (&lt;slot&gt;\hh\&lt;62 hex&gt;), else null.</summary>
    public static string? NameOf(string fullPath)
    {
        if (AppPaths.Slot is not { } slot) return null;
        var file = Path.GetFileName(fullPath);
        var dir = Path.GetDirectoryName(fullPath);
        if (file.Length != 62 || dir is null) return null;
        var hh = Path.GetFileName(dir);
        if (hh.Length != 2 || !string.Equals(Path.GetDirectoryName(dir), AppPaths.SlotFolder(slot.SlotId), StringComparison.OrdinalIgnoreCase)) return null;
        var name = (hh + file).ToLowerInvariant();
        return name.All(Uri.IsHexDigit) ? name : null;
    }

    public static string ThumbName(string relative) => AppPaths.KeyedName(AppPaths.Slot!.NameKey, relative + ThumbSuffix);

    // ------------------------------------------------------------------ what the hub holds

    private static SqliteConnection OpenDb()
    {
        var c = new SqliteConnectionFactory().CreateOpenConnection();
        using var cmd = c.CreateCommand();
        cmd.CommandText = Ddl;
        cmd.ExecuteNonQuery();
        return c;
    }

    private static Dictionary<string, (string Path, long Size)> Known()
    {
        lock (Gate)
        {
            if (_known is not null) return _known;
            var map = new Dictionary<string, (string, long)>(StringComparer.Ordinal);
            using var c = OpenDb();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT name, path, size FROM slot_object";
            using var r = cmd.ExecuteReader();
            while (r.Read()) map[r.GetString(0)] = (r.GetString(1), r.GetInt64(2));
            return _known = map;
        }
    }

    /// <summary>True when the file is on disk (pending upload) or on the hub.</summary>
    public static bool Exists(string fullPath)
    {
        if (File.Exists(fullPath)) return true;
        if (!AppPaths.InSlot || NameOf(fullPath) is not { } name) return false;
        lock (Gate) return Known().ContainsKey(name);
    }

    /// <summary>Size of the content of a hub-only file (plaintext), or -1 when unknown.</summary>
    public static long PlainLength(string fullPath)
    {
        if (NameOf(fullPath) is not { } name) return -1;
        long size;
        lock (Gate) { if (!Known().TryGetValue(name, out var k)) return -1; size = k.Size; }
        // SlotFile: header + plaintext + one tag per 64 KiB chunk.
        var chunks = (size - SlotFile.HeaderSize + SlotFile.DefaultChunkSize + SlotFile.TagSize - 1) / (SlotFile.DefaultChunkSize + SlotFile.TagSize);
        return Math.Max(0, size - SlotFile.HeaderSize - chunks * SlotFile.TagSize);
    }

    // ------------------------------------------------------------------ memory cache

    private static readonly LinkedList<(string Name, byte[] Bytes)> Lru = new();
    private static readonly Dictionary<string, LinkedListNode<(string Name, byte[] Bytes)>> LruIndex = new(StringComparer.Ordinal);
    private static long _lruBytes;

    private static byte[]? Cached(string name)
    {
        lock (Lru)
        {
            if (!LruIndex.TryGetValue(name, out var node)) return null;
            Lru.Remove(node);
            Lru.AddFirst(node);
            return node.Value.Bytes;
        }
    }

    private static void Remember(string name, byte[] bytes)
    {
        lock (Lru)
        {
            Forget(name);
            if (bytes.Length > MemoryBudget / 4) return;
            LruIndex[name] = Lru.AddFirst((name, bytes));
            _lruBytes += bytes.Length;
            while (_lruBytes > MemoryBudget && Lru.Last is { } last)
            {
                Lru.RemoveLast();
                LruIndex.Remove(last.Value.Name);
                _lruBytes -= last.Value.Bytes.Length;
            }
        }
    }

    private static void Forget(string name)
    {
        lock (Lru)
        {
            if (!LruIndex.Remove(name, out var node)) return;
            Lru.Remove(node);
            _lruBytes -= node.Value.Bytes.Length;
        }
    }

    /// <summary>Drops every object kept in memory (leaving the slot, tests).</summary>
    /// <summary>How many objects, and bytes, the memory cache holds now (« Espace »).</summary>
    public static (int Objects, long Bytes) MemoryUse
    {
        get { lock (Lru) return (LruIndex.Count, _lruBytes); }
    }

    public static void ClearMemory()
    {
        lock (Lru)
        {
            Lru.Clear();
            LruIndex.Clear();
            _lruBytes = 0;
        }
    }

    /// <summary>The encrypted bytes of an object: from memory, else from the hub (blocking; never on the calling thread's
    /// context). Null when the hub does not have it, cannot be reached, or is not configured.</summary>
    public static byte[]? Fetch(string name)
    {
        if (Cached(name) is { } hit) return hit;
        var client = _client;
        if (client is null || DateTime.UtcNow < _offlineUntil) return null;
        try
        {
            // Short: a view waits on this (away from home the hub is simply not there).
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var bytes = Task.Run(() => client.GetAsync(name, cts.Token)).GetAwaiter().GetResult();
            if (bytes is not null) Remember(name, bytes);
            return bytes;
        }
        catch (HubException)
        {
            _offlineUntil = DateTime.UtcNow + OfflinePause;
            return null;
        }
    }

    /// <summary>Objects at least this big (videos) are read by ranges, never fetched whole.</summary>
    public const long LargeObject = 16L * 1024 * 1024;

    /// <summary>Size of the hub's object for a full path (encrypted bytes), or -1 when not listed.</summary>
    private static long ObjectSize(string name)
    {
        lock (Gate) return Known().TryGetValue(name, out var k) ? k.Size : -1;
    }

    /// <summary>A read-only stream of a hub-only file's content: decrypted from memory, or for a large one (a video)
    /// fetched by ranges as it is read; null when unavailable.</summary>
    public static Stream? OpenRemote(string fullPath)
    {
        if (AppPaths.Slot is not { } slot || NameOf(fullPath) is not { } name) return null;
        if (ObjectSize(name) is var size and >= LargeObject && Cached(name) is null)
        {
            if (_client is not { } client || DateTime.UtcNow < _offlineUntil) return null;
            try { return SlotFile.OpenRead(HubRangeStream.Over(client, name, size), slot.FileKey); }
            catch (Exception ex) when (ex is IOException or HubException)
            {
                _offlineUntil = DateTime.UtcNow + OfflinePause;
                return null;
            }
        }
        var bytes = Fetch(name);
        return bytes is null ? null : SlotFile.OpenRead(new MemoryStream(bytes, writable: false), slot.FileKey);
    }

    /// <summary>The small preview of a picture (decrypted JPEG bytes), or null when it has none or it is unavailable.</summary>
    public static byte[]? ReadThumbnail(string fullPath)
    {
        if (AppPaths.Slot is not { } slot || NameOf(fullPath) is not { } name) return null;
        string path;
        lock (Gate) { if (!Known().TryGetValue(name, out var k)) return null; path = k.Path; }
        var bytes = Fetch(ThumbName(path));
        if (bytes is null) return null;
        try { return SlotFile.ReadAllBytes(new MemoryStream(bytes, writable: false), slot.FileKey); }
        catch (CryptographicException) { return null; }
    }

    /// <summary>Copies a stored file (same key: the encrypted bytes stay valid) to another full path, as a pending upload.</summary>
    public static void Copy(string fromFull, string toFull, bool overwrite = false)
    {
        if (File.Exists(fromFull)) { File.Copy(fromFull, toFull, overwrite); return; }
        if (!overwrite && Exists(toFull)) throw new IOException($"The file '{toFull}' already exists.");
        if (NameOf(fromFull) is { } big && ObjectSize(big) is var size and >= LargeObject && _client is { } client)
        {
            // Encrypted bytes copied range by range, never whole in memory.
            Directory.CreateDirectory(Path.GetDirectoryName(toFull)!);
            try
            {
                using var source = HubRangeStream.Over(client, big, size);
                using var target = new FileStream(toFull, FileMode.Create, FileAccess.Write);
                source.CopyTo(target, HubRangeStream.BlockSize);
            }
            catch (Exception ex) when (ex is IOException or HubException)
            {
                try { File.Delete(toFull); } catch (IOException) { }
                throw new FileNotFoundException("Fichier indisponible (hub injoignable).", fromFull);
            }
            return;
        }
        var bytes = NameOf(fromFull) is { } name ? Fetch(name) : null;
        if (bytes is null) throw new FileNotFoundException("Fichier indisponible (hub injoignable).", fromFull);
        Directory.CreateDirectory(Path.GetDirectoryName(toFull)!);
        File.WriteAllBytes(toFull, bytes);
    }

    /// <summary>A stored file goes: the local copy now, the hub's (and its preview) at the next pass.</summary>
    public static void Delete(string fullPath)
    {
        if (File.Exists(fullPath)) File.Delete(fullPath);
        if (!AppPaths.InSlot || NameOf(fullPath) is not { } name) return;
        string? path;
        lock (Gate)
        {
            path = Known().TryGetValue(name, out var k) ? k.Path : MediaStorage.StoredPathOf(fullPath);
            Known().Remove(name);
        }
        Forget(name);
        using var c = OpenDb();
        using var tx = c.BeginTransaction();
        Exec(c, tx, "DELETE FROM slot_object WHERE name = $n", ("$n", name));
        Exec(c, tx, "INSERT OR IGNORE INTO slot_object_gone(name) VALUES ($n)", ("$n", name));
        if (path is not null && path != fullPath)
        {
            var thumb = ThumbName(path);
            Forget(thumb);
            Exec(c, tx, "INSERT OR IGNORE INTO slot_object_gone(name) VALUES ($n)", ("$n", thumb));
        }
        tx.Commit();
    }

    // ------------------------------------------------------------------ the pass

    public sealed class PassReport
    {
        public int Sent, Removed, Listed, Pending;
        public string? Error;
        /// <summary>The hub said the store was removed (another device's « Détruire »).</summary>
        public bool Gone;
    }

    private static readonly HashSet<string> PictureExtensions = new(StringComparer.OrdinalIgnoreCase) { ".jpg", ".jpeg", ".png", ".webp", ".bmp", ".gif", ".tif", ".tiff", ".heic", ".heif" };

    /// <summary>Uploads the files waiting on disk (then deletes them there), sends the deletions, refreshes the list of
    /// what the hub holds. One pass at a time.</summary>
    public static async Task<PassReport> RunPassAsync(CancellationToken ct = default)
    {
        var report = new PassReport();
        if (_client is not { } client || AppPaths.Slot is null) return report;
        if (!await PassGate.WaitAsync(0, ct)) return report;
        try
        {
            await SendDeletionsAsync(client, report, ct);
            await SendPendingAsync(client, report, ct);
            await RefreshAsync(client, report, ct);
            _offlineUntil = default;
        }
        catch (HubException ex)
        {
            report.Error = ex.Message;
            report.Gone = CacheClient.IsGone(ex);
            _offlineUntil = DateTime.UtcNow + OfflinePause;
        }
        finally
        {
            PassGate.Release();
        }
        return report;
    }

    private static async Task SendDeletionsAsync(CacheClient client, PassReport report, CancellationToken ct)
    {
        var gone = new List<string>();
        using (var c = OpenDb())
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "SELECT name FROM slot_object_gone";
            using var r = cmd.ExecuteReader();
            while (r.Read()) gone.Add(r.GetString(0));
        }
        foreach (var name in gone)
        {
            if (File.Exists(LocalPathOfName(name))) continue; // written again since: it will be sent again
            await client.DeleteAsync(name, ct);
            using var c = OpenDb();
            Exec(c, null, "DELETE FROM slot_object_gone WHERE name = $n", ("$n", name));
            report.Removed++;
        }
    }

    /// <summary>
    /// The copies left on disk of files the hub already holds (a delete after upload that failed, a copy made while
    /// offline and sent since): checked against the hub's size and SHA-256, then deleted. Files still waiting are kept.
    /// </summary>
    public static (int Files, long Bytes) RemoveLeftovers()
    {
        if (AppPaths.Slot is null) return (0, 0);
        var held = new List<(string Name, long Size, string Hash)>();
        using (var c = OpenDb())
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "SELECT name, size, hash FROM slot_object";
            using var r = cmd.ExecuteReader();
            while (r.Read()) held.Add((r.GetString(0), r.GetInt64(1), r.GetString(2)));
        }
        var files = 0;
        long bytes = 0;
        foreach (var (name, size, hash) in held)
        {
            var local = new FileInfo(LocalPathOfName(name));
            if (!local.Exists || local.Length != size) continue;
            try
            {
                string actual;
                using (var f = local.OpenRead()) actual = Convert.ToHexString(SHA256.HashData(f)).ToLowerInvariant();
                if (actual != hash) continue; // changed here since: it goes to the hub again at the next pass
                local.Delete();
                files++;
                bytes += size;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return (files, bytes);
    }

    private static string LocalPathOfName(string name) => Path.Combine(AppPaths.SlotFolder(AppPaths.Slot!.SlotId), name[..2], name[2..]);

    /// <summary>How long a file must have been left alone before it counts as finished and is sent. A test that sets
    /// the age of its files by hand raises it, so a slow run does not send a file it means to be still in writing.</summary>
    public static TimeSpan SettleTime { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>The hub-only files waiting on disk (as listed in file_index): put, checked, then deleted here.</summary>
    public static async Task SendPendingAsync(CacheClient client, PassReport report, CancellationToken ct = default)
    {
        var slot = AppPaths.Slot!;
        var stored = new List<string>();
        using (var c = OpenDb())
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "SELECT path FROM file_index";
            using var r = cmd.ExecuteReader();
            while (r.Read()) stored.Add(r.GetString(0));
        }
        foreach (var relative in stored)
        {
            if (!IsHubOnly(relative)) continue;
            var full = AppPaths.File(relative);
            var info = new FileInfo(full);
            if (!info.Exists) continue;
            if (info.LastWriteTimeUtc > DateTime.UtcNow - SettleTime) { report.Pending++; continue; } // still being written
            var name = NameOf(full)!;
            if (!SlotFile.HasHeader(full)) continue; // not in the slot's format: not ours to send
            if (info.Length >= LargeObject)
            {
                await SendLargeAsync(client, slot, relative, full, name, info, ct);
                report.Sent++;
                continue;
            }
            var bytes = await File.ReadAllBytesAsync(full, ct);

            if (MakeThumbnail is { } make && PictureExtensions.Contains(Path.GetExtension(relative)))
            {
                byte[]? plain = null, jpeg = null;
                try
                {
                    plain = SlotFile.ReadAllBytes(new MemoryStream(bytes, writable: false), slot.FileKey);
                    jpeg = make(plain);
                }
                catch (Exception ex) when (ex is not OperationCanceledException) { jpeg = null; }
                finally { if (plain is not null) CryptographicOperations.ZeroMemory(plain); }
                if (jpeg is not null)
                {
                    var thumb = SlotFile.Encrypt(jpeg, slot.FileKey);
                    CryptographicOperations.ZeroMemory(jpeg);
                    var thumbName = ThumbName(relative);
                    await client.PutAsync(thumbName, thumb, relative + ThumbSuffix, ct);
                    Remember(thumbName, thumb);
                }
            }
            else if (MediaKinds.IsVideo(relative))
            {
                await SendPosterAsync(client, slot, relative, full, ct);
            }

            var hash = CacheClient.Sha256(bytes);
            await client.PutAsync(name, bytes, relative, ct);
            var held = await client.HeadAsync(name, ct);
            if (held is not { } h || h.Size != bytes.Length || h.Hash != hash)
                throw new HubException("Le hub ne garde pas ce qui lui a ete envoye : la copie locale reste.");

            using (var c = OpenDb())
            {
                using var tx = c.BeginTransaction();
                Exec(c, tx, "INSERT OR REPLACE INTO slot_object(name, path, size, hash) VALUES ($n, $p, $s, $h)", ("$n", name), ("$p", relative), ("$s", (long)bytes.Length), ("$h", hash));
                Exec(c, tx, "DELETE FROM slot_object_gone WHERE name = $n", ("$n", name));
                tx.Commit();
            }
            lock (Gate) Known()[name] = (relative, bytes.Length);
            Remember(name, bytes);
            // Unchanged since it was read: the hub holds exactly this, the local copy goes.
            if (File.GetLastWriteTimeUtc(full) == info.LastWriteTimeUtc) File.Delete(full);
            report.Sent++;
        }
    }

    /// <summary>A video's poster frame (decrypted JPEG), made from the stored file at a full path; set by the app (it
    /// holds the tool). Null when it cannot be made.</summary>
    public static Func<string, byte[]?>? MakeVideoPoster { get; set; }

    /// <summary>The preview object of a video: its poster frame, as for a picture's small preview.</summary>
    private static async Task SendPosterAsync(CacheClient client, ProfileSlotKey slot, string relative, string full, CancellationToken ct)
    {
        if (MakeVideoPoster is not { } make) return;
        byte[]? jpeg;
        try { jpeg = await Task.Run(() => make(full), ct); }
        catch (Exception ex) when (ex is not OperationCanceledException) { jpeg = null; }
        if (jpeg is null) return;
        var thumb = SlotFile.Encrypt(jpeg, slot.FileKey);
        CryptographicOperations.ZeroMemory(jpeg);
        var thumbName = ThumbName(relative);
        await client.PutAsync(thumbName, thumb, relative + ThumbSuffix, ct);
        Remember(thumbName, thumb);
    }

    /// <summary>A large pending file (a video): hashed then sent by streaming it from disk, checked, deleted here.</summary>
    private static async Task SendLargeAsync(CacheClient client, ProfileSlotKey slot, string relative, string full, string name, FileInfo info, CancellationToken ct)
    {
        if (MediaKinds.IsVideo(relative)) await SendPosterAsync(client, slot, relative, full, ct);
        string hash;
        await using (var f = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true))
            hash = Convert.ToHexString(await SHA256.HashDataAsync(f, ct)).ToLowerInvariant();
        await using (var f = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true))
            await client.PutAsync(name, f, info.Length, hash, relative, ct);
        var held = await client.HeadAsync(name, ct);
        if (held is not { } h || h.Size != info.Length || h.Hash != hash)
            throw new HubException("Le hub ne garde pas ce qui lui a ete envoye : la copie locale reste.");
        using (var c = OpenDb())
        {
            using var tx = c.BeginTransaction();
            Exec(c, tx, "INSERT OR REPLACE INTO slot_object(name, path, size, hash) VALUES ($n, $p, $s, $h)", ("$n", name), ("$p", relative), ("$s", info.Length), ("$h", hash));
            Exec(c, tx, "DELETE FROM slot_object_gone WHERE name = $n", ("$n", name));
            tx.Commit();
        }
        lock (Gate) Known()[name] = (relative, info.Length);
        if (File.GetLastWriteTimeUtc(full) == info.LastWriteTimeUtc) File.Delete(full);
    }

    /// <summary>The list of what the hub holds, into slot_object and file_index (files added on another device).</summary>
    private static async Task RefreshAsync(CacheClient client, PassReport report, CancellationToken ct)
    {
        var objects = await client.ListAsync(ct);
        report.Listed = objects.Count;
        // Previews, requests for work (SealedJobs) and style records (StyleCopies) are objects of the store too, not files of the catalogue.
        var main = objects.Where(o => o.Label is { } l && !l.EndsWith(ThumbSuffix, StringComparison.Ordinal) && !SealedJobs.IsJobLabel(l) && !StyleCopies.IsLabel(l)).ToList();
        HashSet<string> gone;
        using (var c = OpenDb())
        {
            gone = new HashSet<string>(StringComparer.Ordinal);
            using (var cmd = c.CreateCommand())
            {
                cmd.CommandText = "SELECT name FROM slot_object_gone";
                using var r = cmd.ExecuteReader();
                while (r.Read()) gone.Add(r.GetString(0));
            }
            using var tx = c.BeginTransaction();
            var onHub = new HashSet<string>(StringComparer.Ordinal);
            foreach (var o in main)
            {
                if (gone.Contains(o.Name)) continue;
                onHub.Add(o.Name);
                Exec(c, tx, "INSERT OR REPLACE INTO slot_object(name, path, size, hash) VALUES ($n, $p, $s, $h)", ("$n", o.Name), ("$p", o.Label!), ("$s", o.Size), ("$h", o.Hash));
                Exec(c, tx, "INSERT OR IGNORE INTO file_index(key, path) VALUES ($k, $p)", ("$k", o.Label!.Replace('\\', '/').TrimStart('/').ToLowerInvariant()), ("$p", o.Label!));
            }
            // Gone from the hub (deleted on another device): not listed here any more, unless waiting on disk.
            var known = new List<(string Name, string Path)>();
            using (var cmd = c.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "SELECT name, path FROM slot_object";
                using var r = cmd.ExecuteReader();
                while (r.Read()) known.Add((r.GetString(0), r.GetString(1)));
            }
            foreach (var (name, path) in known)
            {
                if (onHub.Contains(name) || File.Exists(LocalPathOfName(name))) continue;
                Exec(c, tx, "DELETE FROM slot_object WHERE name = $n", ("$n", name));
                Exec(c, tx, "DELETE FROM file_index WHERE key = $k", ("$k", path.Replace('\\', '/').TrimStart('/').ToLowerInvariant()));
                Forget(name);
            }
            tx.Commit();
        }
        lock (Gate) _known = null;
    }

    private static void Exec(SqliteConnection c, SqliteTransaction? tx, string sql, params (string Name, object Value)[] ps)
    {
        using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        foreach (var (n, v) in ps) cmd.Parameters.AddWithValue(n, v);
        cmd.ExecuteNonQuery();
    }
}
