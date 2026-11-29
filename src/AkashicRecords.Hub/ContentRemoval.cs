namespace AkashicRecords.Hub;

/// <summary>
/// Immediate removal of content, without the clean-up delay (BlobCleaner.cs waits 30 days):
///   POST /media/purge  {"items": [{"entity": "Photo", "sync_id": "…", "hash": "…"}, …]}
/// Each item names a row (entity + sync_id), a stored content (hash), or both. Under <see cref="BlobCleaner.Gate"/>:
///   1. the row is deleted, with the rows the apps delete along with it (a journal entry's photos and observations,
///      an item's observations and their project references, calendar links to it), as deletions every device receives;
///   2. the file listings (MediaFile) of those rows' files — the file itself and every ".edit-" version of it — and
///      those whose hash is given are deleted too, unless a live row still uses them;
///   3. the stored contents of those listings, and the given hashes, are deleted from the disk (with their preview)
///      when no live listing and no shared-computing job still needs them; their clean-up marks go.
/// Idempotent: a row already deleted, a content already gone, is skipped.
/// </summary>
public static class ContentRemoval
{
    public const int MaxItems = 1000;

    public sealed record Item(string? Entity, string? SyncId, string? Hash);
    public sealed record Request(List<Item>? Items);
    public sealed record Result(int Rows, int Files, int Blobs, long Bytes);

    /// <summary>What the apps delete along with a row: (type, field naming the owner, [field, value] that must also match).</summary>
    private static readonly Dictionary<string, (string Type, string Field, (string Field, string Value)? Also)[]> Dependents = new()
    {
        ["JournalEntry"] =
        [
            ("JournalPhoto", "EntryId", null),
            ("Observation", "OwnerId", ("OwnerKind", "JournalEntry")),
            ("CalendarEventLink", "PrimaryId", ("Kind", "JournalEntry")),
        ],
        ["Photo"] =
        [
            ("Observation", "OwnerId", ("OwnerKind", "Photo")),
            ("CalendarEventLink", "PrimaryId", ("Kind", "Photo")),
        ],
        ["Observation"] = [("Reference", "ObservationId", null)],
    };

    public static void Map(WebApplication app, HubStore store, ComputeStore compute, BlobStore blobs, HubOptions options)
    {
        app.MapPost("/media/purge", (Request? req) =>
        {
            if (req?.Items is not { Count: > 0 } items) return Results.BadRequest(new { error = "items: at least one" });
            if (items.Count > MaxItems) return Results.BadRequest(new { error = $"at most {MaxItems} items" });
            for (var i = 0; i < items.Count; i++)
            {
                var it = items[i];
                if (it is null) return Results.BadRequest(new { error = $"items[{i}]: null" });
                if ((it.Entity is null) != (it.SyncId is null)) return Results.BadRequest(new { error = $"items[{i}]: entity and sync_id go together" });
                if (it.Entity is null && it.Hash is null) return Results.BadRequest(new { error = $"items[{i}]: a row or a hash" });
                if (it.Entity is not null && string.IsNullOrWhiteSpace(it.SyncId))
                    return Results.BadRequest(new { error = $"items[{i}]: sync_id required" });
                if (it.Hash is not null && !BlobStore.IsHash(it.Hash.ToLowerInvariant()))
                    return Results.BadRequest(new { error = $"items[{i}]: hash must be 64 hex characters (SHA-256)" });
            }
            return Results.Ok(Run(store, compute, blobs, options, items));
        });
    }

    public static Result Run(HubStore store, ComputeStore compute, BlobStore blobs, HubOptions options, IReadOnlyList<Item> items)
    {
        lock (BlobCleaner.Gate)
        {
            // ---- 1. The rows, and what goes with them.
            var rows = new List<(string Type, string Id)>();
            var seen = new HashSet<(string, string)>();
            var queue = new Queue<(string Type, string Id)>();
            // A type this hub does not hold has nothing here to remove: skipped, so a request kept by a device never
            // stays refused for good.
            foreach (var it in items)
                if (it.Entity is not null && it.SyncId is not null && options.AcceptsEntityType(it.Entity)) queue.Enqueue((it.Entity, it.SyncId));
            while (queue.Count > 0)
            {
                var row = queue.Dequeue();
                if (!seen.Add(row)) continue;
                rows.Add(row);
                if (!Dependents.TryGetValue(row.Type, out var deps)) continue;
                foreach (var (type, field, also) in deps)
                {
                    var match = also is { } a ? new[] { (field, row.Id), a } : new[] { (field, row.Id) };
                    foreach (var id in store.LiveIdsWhere(type, match)) queue.Enqueue((type, id));
                }
            }

            // Their files, read before the rows go.
            var fileKeys = new HashSet<string>(StringComparer.Ordinal);
            var fileRoots = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (type, id) in rows)
            {
                if (store.Current(type, id) is not { } payload) continue;
                foreach (var (fileType, column) in HubStore.FileColumns)
                {
                    if (fileType != type || !payload.TryGetProperty(column, out var v) || v.ValueKind != System.Text.Json.JsonValueKind.String) continue;
                    var path = v.GetString();
                    if (string.IsNullOrEmpty(path)) continue;
                    var key = HubStore.PathKey(path);
                    fileKeys.Add(key);
                    fileRoots.Add(BlobCleaner.RootOf(key));
                }
            }

            var deleted = Delete(store, rows.Where(r => store.Current(r.Type, r.Id) is not null).ToList());

            // ---- 2. The listings of those files, and of the given contents, that nothing uses any more.
            var hashes = items.Where(i => i.Hash is not null).Select(i => i.Hash!.ToLowerInvariant()).ToHashSet(StringComparer.Ordinal);
            var (_, inUse) = BlobCleaner.InUseCheck(store);
            var listings = store.MediaFileRows().Where(r =>
            {
                var key = HubStore.PathKey(r.Path);
                return hashes.Contains(r.Hash) || fileKeys.Contains(key) || fileRoots.Contains(BlobCleaner.RootOf(key));
            }).Where(r => !inUse(r)).ToList();
            var files = Delete(store, listings.Select(r => ("MediaFile", r.EntityId)).ToList());
            foreach (var r in listings) { hashes.Add(r.Hash); BlobCleaner.ForgetFile(options, r.EntityId); }

            // ---- 3. The stored contents nothing needs any more.
            var needed = store.MediaFileRows().Select(r => r.Hash).ToHashSet(StringComparer.Ordinal);
            needed.UnionWith(compute.ReferencedHashes());
            int blobCount = 0;
            long bytes = 0;
            foreach (var hash in hashes)
            {
                if (needed.Contains(hash)) continue;
                var file = blobs.PathOf(hash);
                try
                {
                    if (File.Exists(file))
                    {
                        var size = new FileInfo(file).Length;
                        File.Delete(file);
                        blobCount++;
                        bytes += size;
                    }
                    var thumb = Path.Combine(options.DataDir, "thumbs", hash[..2], hash + ".jpg");
                    if (File.Exists(thumb)) File.Delete(thumb);
                    PlayableVideos.Forget(options, hash);
                    BlobCleaner.ForgetBlob(options, hash);
                }
                catch (IOException) { } // left to the daily clean-up
            }
            return new Result(deleted, files, blobCount, bytes);
        }
    }

    /// <summary>Deletions pushed as the hub itself, on the current revision; returns how many were accepted.</summary>
    private static int Delete(HubStore store, List<(string Type, string Id)> rows)
    {
        var accepted = 0;
        foreach (var batch in rows.Chunk(500))
        {
            for (var attempt = 0; attempt < 3; attempt++)
            {
                var live = batch.Where(r => store.Current(r.Type, r.Id) is not null).ToList();
                if (live.Count == 0) break;
                var result = store.Push(HubStore.HubDevice, live.Select(r =>
                    new Mutation(Guid.NewGuid().ToString(), r.Type, r.Id, store.Rev(r.Type, r.Id), null, true)).ToList());
                accepted += result.Results.Count(r => r.Status == MutationStatus.Accepted);
                if (result.Results.All(r => r.Status != MutationStatus.Conflict)) break; // a device wrote meanwhile: again on its revision
            }
        }
        return accepted;
    }
}
