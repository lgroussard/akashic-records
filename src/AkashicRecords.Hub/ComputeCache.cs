using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Data.Sqlite;

namespace AkashicRecords.Hub;

/// <summary>
/// Keyed cache stores: opaque objects and opaque rows the apps keep here for a keyed data root, one store per id,
/// in DataDir/compute/models/.cache/&lt;id&gt;/ (apart from the blob store: the clean-up, the catalogue view of the disk
/// and the deleted files never look there). The hub never reads what it keeps: every object is encrypted by the
/// device and named by a keyed hash, every row is an encrypted envelope under a keyed hash; it only keeps them,
/// orders the rows (seq, rev) and refuses a stale base revision, exactly as /sync/push does for the catalogue.
///
/// Layout of one store:
///   i            SQLite: meta (the verifier), objects (name, size, sha256, label), log and entries (rows)
///   hh/&lt;62 hex&gt;  one object per file, named by its 64-hex name
///   t/           uploads in progress
///
/// Every call needs a device token (as any route) AND the store's proof: headers X-Cache-Id (32 hex) and
/// X-Cache-Key (64 hex). The hub keeps only SHA-256 of the proof, set by the first write to a new store;
/// a later call with another proof is refused (403) and changes nothing.
///   PUT    /compute/cache/objects/{name}?hash=   body = the object; optional X-Cache-Label (base64, opaque)
///   GET    /compute/cache/objects/{name}         Range supported
///   HEAD   /compute/cache/objects/{name}         Content-Length, ETag = "sha256"
///   DELETE /compute/cache/objects/{name}
///   GET    /compute/cache/objects?after=&amp;limit=  [{name, size, hash, label}] by name
///   POST   /compute/cache/rows/push              {mutations: [{m, k, base, blob, del}]}
///   GET    /compute/cache/rows/pull?since=&amp;limit=
///   DELETE /compute/cache                        the whole store: objects, rows, folder; {deleted}
///
/// After DELETE /compute/cache, a small mark stays in DataDir/compute/models/.cache/g/&lt;id&gt; (SHA-256 of the proof,
/// nothing else): every later call with that id and proof gets 410, writes included, so that a device still holding a
/// copy of the store learns it is gone (and drops its copy) instead of quietly filling it again. The routes never
/// clear the mark: the same keys never open a store again.
/// </summary>
public sealed class ComputeCache
{
    public const string IdHeader = "X-Cache-Id";
    public const string KeyHeader = "X-Cache-Key";
    public const string LabelHeader = "X-Cache-Label";
    public const int MaxLabelBytes = 4096;
    public const int MaxRowBytes = 4 * 1024 * 1024;

    private readonly string _root;
    private readonly ConcurrentDictionary<string, object> _locks = new();

    public ComputeCache(HubOptions options)
    {
        _root = Path.Combine(options.ComputeDir, "models", ".cache");
    }

    public string Root => _root;

    public static bool IsId(string? s) => s is { Length: 32 } && s.All(IsLowerHex);
    public static bool IsKey(string? s) => s is { Length: 64 } && s.All(IsLowerHex);
    private static bool IsLowerHex(char ch) => ch is (>= '0' and <= '9') or (>= 'a' and <= 'f');

    public string Folder(string id) => Path.Combine(_root, id);
    private string DbPath(string id) => Path.Combine(Folder(id), "i");
    public string ObjectPath(string id, string name) => Path.Combine(Folder(id), name[..2], name[2..]);
    private object Lock(string id) => _locks.GetOrAdd(id, _ => new object());

    public bool Exists(string id) => File.Exists(DbPath(id));

    // The marks of removed stores (see DELETE /compute/cache). "g" is not 32 hex: never a store's folder.
    private string MarkPath(string id) => Path.Combine(_root, "g", id);
    public bool Removed(string id) => File.Exists(MarkPath(id));

    private SqliteConnection Open(string id)
    {
        var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = DbPath(id) }.ToString());
        c.Open();
        return c;
    }

    private static string Hash(string proof) => Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(proof))).ToLowerInvariant();

    public enum Access { Ok, Missing, Refused, Gone }

    /// <summary>Checks the proof of a store. `create`: a missing store is created with this proof as its verifier.
    /// A removed store answers Gone to its own proof (Refused to any other) and is never created again.</summary>
    public Access Check(string id, string proof, bool create)
    {
        if (Removed(id)) return SameProof(File.ReadAllText(MarkPath(id)).Trim(), proof) ? Access.Gone : Access.Refused;
        if (!Exists(id))
        {
            if (!create) return Access.Missing;
            lock (Lock(id))
            {
                if (!Exists(id))
                {
                    Directory.CreateDirectory(Folder(id));
                    using var c = Open(id);
                    Exec(c, null, """
                        PRAGMA journal_mode = WAL;
                        CREATE TABLE IF NOT EXISTS meta(k TEXT PRIMARY KEY, v TEXT NOT NULL);
                        CREATE TABLE IF NOT EXISTS objects(name TEXT PRIMARY KEY, size INTEGER NOT NULL, hash TEXT NOT NULL, label TEXT);
                        CREATE TABLE IF NOT EXISTS log(
                            seq INTEGER PRIMARY KEY AUTOINCREMENT, k TEXT NOT NULL, rev INTEGER NOT NULL,
                            blob TEXT NOT NULL, del INTEGER NOT NULL, m TEXT NOT NULL UNIQUE);
                        CREATE TABLE IF NOT EXISTS entries(k TEXT PRIMARY KEY, rev INTEGER NOT NULL, blob TEXT NOT NULL, del INTEGER NOT NULL);
                        """);
                    Exec(c, null, "INSERT OR IGNORE INTO meta(k, v) VALUES ('v', $v)", ("$v", Hash(proof)));
                    return Access.Ok;
                }
            }
        }
        using var db = Open(id);
        using var cmd = Cmd(db, null, "SELECT v FROM meta WHERE k = 'v'");
        var stored = cmd.ExecuteScalar() as string;
        if (stored is null) return Access.Refused;
        return SameProof(stored, proof) ? Access.Ok : Access.Refused;
    }

    private static bool SameProof(string storedHash, string proof) =>
        CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(storedHash), Encoding.ASCII.GetBytes(Hash(proof)));

    /// <summary>A call that reached a store removed meanwhile (after its check passed).</summary>
    public sealed class GoneException : Exception { }

    /// <summary>
    /// Removes a whole store: every object, the rows, uploads in progress, the folder; and leaves its mark (see the
    /// class summary). The caller has checked the proof, or the store is missing: the mark is set all the same, so that
    /// a device still holding a copy never brings it back. True when there was a store to remove.
    /// </summary>
    public bool RemoveStore(string id, string proof)
    {
        lock (Lock(id))
        {
            var existed = Exists(id);
            Directory.CreateDirectory(Path.GetDirectoryName(MarkPath(id))!);
            // The mark first: from here on no call gets in, even if removing the files below is cut short.
            File.WriteAllText(MarkPath(id), Hash(proof));
            var folder = Folder(id);
            if (!Directory.Exists(folder)) return existed;
            // Pooled connections keep "i" (and its -wal, -shm) open: let them go before the files.
            using (var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = DbPath(id) }.ToString()))
                SqliteConnection.ClearPool(c);
            for (var attempt = 0; ; attempt++)
            {
                try { Directory.Delete(folder, recursive: true); break; }
                catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && attempt < 10)
                {
                    // A read still streaming an object holds it open for a moment.
                    Thread.Sleep(200);
                }
            }
            return existed;
        }
    }

    // ------------------------------------------------------------------ objects

    public sealed record ObjectInfo(string Name, long Size, string Hash, string? Label);
    public sealed record ObjectPage(List<ObjectInfo> Objects, bool HasMore, string? Next);

    public sealed class TooLargeException : Exception { }
    public sealed class MismatchException(string actual) : Exception { public string Actual { get; } = actual; }

    public async Task<ObjectInfo> PutAsync(string id, string name, Stream body, string? expectedHash, string? label, long maxBytes, CancellationToken ct)
    {
        var tmpDir = Path.Combine(Folder(id), "t");
        lock (Lock(id))
        {
            if (!Exists(id)) throw new GoneException();
            Directory.CreateDirectory(tmpDir);
        }
        var tmp = Path.Combine(tmpDir, Guid.NewGuid().ToString("N"));
        try
        {
            long size = 0;
            string hash;
            using (var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                await using (var file = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
                {
                    var buffer = new byte[81920];
                    int n;
                    while ((n = await body.ReadAsync(buffer, ct)) > 0)
                    {
                        size += n;
                        if (size > maxBytes) throw new TooLargeException();
                        sha.AppendData(buffer, 0, n);
                        await file.WriteAsync(buffer.AsMemory(0, n), ct);
                    }
                    await file.FlushAsync(ct);
                }
                hash = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
            }
            if (expectedHash is not null && expectedHash != hash) throw new MismatchException(hash);

            var final = ObjectPath(id, name);
            lock (Lock(id))
            {
                if (!Exists(id)) throw new GoneException();
                Directory.CreateDirectory(Path.GetDirectoryName(final)!);
                File.Move(tmp, final, overwrite: true);
                using var c = Open(id);
                Exec(c, null, """
                    INSERT INTO objects(name, size, hash, label) VALUES ($n, $s, $h, $l)
                    ON CONFLICT(name) DO UPDATE SET size = excluded.size, hash = excluded.hash, label = excluded.label
                    """, ("$n", name), ("$s", size), ("$h", hash), ("$l", label));
            }
            return new ObjectInfo(name, size, hash, label);
        }
        finally
        {
            try { File.Delete(tmp); } catch (IOException) { }
        }
    }

    public ObjectInfo? Get(string id, string name)
    {
        using var c = Open(id);
        using var cmd = Cmd(c, null, "SELECT name, size, hash, label FROM objects WHERE name = $n", ("$n", name));
        using var r = cmd.ExecuteReader();
        if (!r.Read() || !File.Exists(ObjectPath(id, name))) return null;
        return new ObjectInfo(r.GetString(0), r.GetInt64(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetString(3));
    }

    public bool Delete(string id, string name)
    {
        lock (Lock(id))
        {
            if (!Exists(id)) throw new GoneException();
            var path = ObjectPath(id, name);
            var existed = File.Exists(path);
            if (existed) File.Delete(path);
            using var c = Open(id);
            using var cmd = Cmd(c, null, "DELETE FROM objects WHERE name = $n", ("$n", name));
            return cmd.ExecuteNonQuery() > 0 || existed;
        }
    }

    public ObjectPage List(string id, string? after, int limit)
    {
        using var c = Open(id);
        using var cmd = Cmd(c, null, "SELECT name, size, hash, label FROM objects WHERE name > $a ORDER BY name LIMIT $n",
            ("$a", after ?? ""), ("$n", limit + 1));
        using var r = cmd.ExecuteReader();
        var list = new List<ObjectInfo>();
        while (r.Read()) list.Add(new ObjectInfo(r.GetString(0), r.GetInt64(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetString(3)));
        var more = list.Count > limit;
        if (more) list.RemoveAt(list.Count - 1);
        return new ObjectPage(list, more, more ? list[^1].Name : null);
    }

    // ------------------------------------------------------------------ rows

    /// <summary>`M` the mutation's keyed id, `K` the row's keyed id, `Blob` the sealed envelope (kept for deletions too).</summary>
    public sealed record RowMutation(string M, string K, long Base, string Blob, bool Del);
    public sealed record RowPush(List<RowMutation>? Mutations);
    public sealed record RowState(long Rev, string Blob, bool Del);
    public sealed record RowResult(string M, string Status, long Rev, long? Seq, RowState? Current);
    public sealed record RowPushResponse(List<RowResult> Results, long HeadSeq);
    public sealed record RowLog(long Seq, string K, long Rev, string Blob, bool Del);
    public sealed record RowPullResponse(List<RowLog> Rows, long NextCursor, bool HasMore, long HeadSeq);

    public RowPushResponse Push(string id, IReadOnlyList<RowMutation> mutations)
    {
        lock (Lock(id))
        {
            if (!Exists(id)) throw new GoneException();
            using var c = Open(id);
            using var tx = c.BeginTransaction();
            var results = new List<RowResult>(mutations.Count);
            foreach (var m in mutations)
            {
                using (var dup = Cmd(c, tx, "SELECT seq, rev FROM log WHERE m = $m", ("$m", m.M)))
                using (var r = dup.ExecuteReader())
                {
                    if (r.Read())
                    {
                        results.Add(new RowResult(m.M, MutationStatus.Duplicate, r.GetInt64(1), r.GetInt64(0), null));
                        continue;
                    }
                }
                RowState? current = null;
                using (var cur = Cmd(c, tx, "SELECT rev, blob, del FROM entries WHERE k = $k", ("$k", m.K)))
                using (var r = cur.ExecuteReader())
                    if (r.Read()) current = new RowState(r.GetInt64(0), r.GetString(1), r.GetInt64(2) != 0);
                var currentRev = current?.Rev ?? 0;
                if (m.Base != currentRev)
                {
                    results.Add(new RowResult(m.M, MutationStatus.Conflict, currentRev, null, current));
                    continue;
                }
                var rev = currentRev + 1;
                long seq;
                using (var ins = Cmd(c, tx, "INSERT INTO log(k, rev, blob, del, m) VALUES ($k, $r, $b, $d, $m); SELECT last_insert_rowid();",
                           ("$k", m.K), ("$r", rev), ("$b", m.Blob), ("$d", m.Del ? 1 : 0), ("$m", m.M)))
                    seq = (long)ins.ExecuteScalar()!;
                Exec(c, tx, """
                    INSERT INTO entries(k, rev, blob, del) VALUES ($k, $r, $b, $d)
                    ON CONFLICT(k) DO UPDATE SET rev = excluded.rev, blob = excluded.blob, del = excluded.del
                    """, ("$k", m.K), ("$r", rev), ("$b", m.Blob), ("$d", m.Del ? 1 : 0));
                results.Add(new RowResult(m.M, MutationStatus.Accepted, rev, seq, null));
            }
            var head = Head(c, tx);
            tx.Commit();
            return new RowPushResponse(results, head);
        }
    }

    public RowPullResponse Pull(string id, long since, int limit)
    {
        if (!Exists(id)) return new RowPullResponse(new(), since, false, 0);
        using var c = Open(id);
        using var tx = c.BeginTransaction(deferred: true);
        var rows = new List<RowLog>();
        using (var cmd = Cmd(c, tx, "SELECT seq, k, rev, blob, del FROM log WHERE seq > $s ORDER BY seq LIMIT $n", ("$s", since), ("$n", limit + 1)))
        using (var r = cmd.ExecuteReader())
            while (r.Read()) rows.Add(new RowLog(r.GetInt64(0), r.GetString(1), r.GetInt64(2), r.GetString(3), r.GetInt64(4) != 0));
        var more = rows.Count > limit;
        if (more) rows.RemoveAt(rows.Count - 1);
        return new RowPullResponse(rows, rows.Count > 0 ? rows[^1].Seq : since, more, Head(c, tx));
    }

    private static long Head(SqliteConnection c, SqliteTransaction? tx)
    {
        using var cmd = Cmd(c, tx, "SELECT COALESCE(MAX(seq), 0) FROM log");
        return (long)cmd.ExecuteScalar()!;
    }

    private static SqliteCommand Cmd(SqliteConnection c, SqliteTransaction? tx, string sql, params (string Name, object? Value)[] ps)
    {
        var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        foreach (var (n, v) in ps) cmd.Parameters.AddWithValue(n, v ?? DBNull.Value);
        return cmd;
    }

    private static void Exec(SqliteConnection c, SqliteTransaction? tx, string sql, params (string Name, object? Value)[] ps)
    {
        using var cmd = Cmd(c, tx, sql, ps);
        cmd.ExecuteNonQuery();
    }

    // ------------------------------------------------------------------ routes

    public static void Map(WebApplication app, ComputeCache cache, HubOptions options)
    {
        // A store removed with DELETE /compute/cache: the device drops its own copy when it gets this.
        static IResult Gone() => Results.Json(new { error = "gone" }, statusCode: StatusCodes.Status410Gone);

        // The store named by the headers, checked against its proof. Null with the answer to give otherwise.
        (string? Id, IResult? Error) Store(HttpContext ctx, bool create)
        {
            var id = ctx.Request.Headers[IdHeader].ToString();
            var proof = ctx.Request.Headers[KeyHeader].ToString();
            if (!IsId(id) || !IsKey(proof)) return (null, Results.BadRequest(new { error = "cache id and key required" }));
            return cache.Check(id, proof, create) switch
            {
                Access.Ok => (id, null),
                Access.Missing => (null, Results.NotFound(new { error = "unknown" })),
                Access.Gone => (null, Gone()),
                _ => (null, Results.Json(new { error = "refused" }, statusCode: StatusCodes.Status403Forbidden)),
            };
        }

        app.MapPut("/compute/cache/objects/{name}", async (string name, HttpContext ctx) =>
        {
            if (!BlobStore.IsHash(name)) return Results.BadRequest(new { error = "name must be 64 hex characters" });
            var (id, error) = Store(ctx, create: true);
            if (id is null) return error!;
            var max = options.MaxBlobBytes;
            if (ctx.Request.ContentLength > max) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            var limit = ctx.Features.Get<IHttpMaxRequestBodySizeFeature>();
            if (limit is { IsReadOnly: false }) limit.MaxRequestBodySize = max;
            string? expected = ctx.Request.Query["hash"];
            if (string.IsNullOrEmpty(expected)) expected = null;
            else if (!BlobStore.IsHash(expected)) return Results.BadRequest(new { error = "hash must be 64 hex characters" });
            var label = ctx.Request.Headers[LabelHeader].ToString();
            if (label.Length > MaxLabelBytes) return Results.BadRequest(new { error = "label too long" });
            try
            {
                var saved = await cache.PutAsync(id, name, ctx.Request.Body, expected, label.Length == 0 ? null : label, max, ctx.RequestAborted);
                return Results.Ok(new { saved.Name, saved.Size, saved.Hash });
            }
            catch (TooLargeException) { return Results.StatusCode(StatusCodes.Status413PayloadTooLarge); }
            catch (MismatchException ex) { return Results.BadRequest(new { error = "hash_mismatch", actual = ex.Actual }); }
            catch (GoneException) { return Gone(); }
        });

        app.MapMethods("/compute/cache/objects/{name}", new[] { "GET", "HEAD" }, (string name, HttpContext ctx) =>
        {
            if (!BlobStore.IsHash(name)) return Results.BadRequest(new { error = "name must be 64 hex characters" });
            var (id, error) = Store(ctx, create: false);
            if (id is null) return error!;
            var info = cache.Get(id, name);
            if (info is null) return Results.NotFound(new { error = "unknown" });
            ctx.Response.Headers.CacheControl = "no-store";
            return Results.File(cache.ObjectPath(id, name), "application/octet-stream", enableRangeProcessing: true,
                entityTag: new Microsoft.Net.Http.Headers.EntityTagHeaderValue($"\"{info.Hash}\""));
        });

        app.MapDelete("/compute/cache/objects/{name}", (string name, HttpContext ctx) =>
        {
            if (!BlobStore.IsHash(name)) return Results.BadRequest(new { error = "name must be 64 hex characters" });
            var (id, error) = Store(ctx, create: false);
            if (id is null) return error is IStatusCodeHttpResult { StatusCode: 404 } ? Results.Ok(new { deleted = false }) : error!;
            try { return Results.Ok(new { deleted = cache.Delete(id, name) }); }
            catch (GoneException) { return Gone(); }
        });

        app.MapGet("/compute/cache/objects", (string? after, int? limit, HttpContext ctx) =>
        {
            var (id, error) = Store(ctx, create: false);
            if (id is null) return error is IStatusCodeHttpResult { StatusCode: 404 } ? Results.Ok(new ObjectPage(new(), false, null)) : error!;
            return Results.Ok(cache.List(id, after, Math.Clamp(limit ?? 500, 1, 1000)));
        });

        app.MapPost("/compute/cache/rows/push", (RowPush? req, HttpContext ctx) =>
        {
            if (req?.Mutations is not { } list) return Results.BadRequest(new { error = "mutations required" });
            if (list.Count > HubApp.MaxBatch) return Results.BadRequest(new { error = $"at most {HubApp.MaxBatch} mutations per batch" });
            for (var i = 0; i < list.Count; i++)
            {
                var m = list[i];
                if (m is null || !IsKey(m.M) || !IsKey(m.K) || m.Base < 0 || string.IsNullOrEmpty(m.Blob) || m.Blob.Length > MaxRowBytes)
                    return Results.BadRequest(new { error = $"mutations[{i}]: invalid" });
            }
            var (id, error) = Store(ctx, create: true);
            if (id is null) return error!;
            try { return Results.Ok(cache.Push(id, list)); }
            catch (GoneException) { return Gone(); }
        });

        // The whole store goes (a device's « Détruire »). Its proof is checked as for any call; a store already removed
        // with this proof answers as a success (the device may be retrying after a lost answer), a missing one gets its
        // mark too (a copy may still sit on another device).
        app.MapDelete("/compute/cache", (HttpContext ctx) =>
        {
            var id = ctx.Request.Headers[IdHeader].ToString();
            var proof = ctx.Request.Headers[KeyHeader].ToString();
            if (!IsId(id) || !IsKey(proof)) return Results.BadRequest(new { error = "cache id and key required" });
            return cache.Check(id, proof, create: false) switch
            {
                Access.Ok => Results.Ok(new { deleted = cache.RemoveStore(id, proof) }),
                Access.Missing => Results.Ok(new { deleted = cache.RemoveStore(id, proof) }),
                Access.Gone => Results.Ok(new { deleted = true }),
                _ => Results.Json(new { error = "refused" }, statusCode: StatusCodes.Status403Forbidden),
            };
        });

        app.MapGet("/compute/cache/rows/pull", (long? since, int? limit, HttpContext ctx) =>
        {
            var s = since ?? 0;
            if (s < 0) return Results.BadRequest(new { error = "since must be >= 0" });
            var (id, error) = Store(ctx, create: false);
            if (id is null) return error is IStatusCodeHttpResult { StatusCode: 404 } ? Results.Ok(new RowPullResponse(new(), s, false, 0)) : error!;
            return Results.Ok(cache.Pull(id, s, Math.Clamp(limit ?? HubApp.DefaultPullLimit, 1, HubApp.MaxPullLimit)));
        });
    }
}
