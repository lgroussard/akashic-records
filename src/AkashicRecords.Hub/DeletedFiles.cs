using System.Text.Json;

namespace AkashicRecords.Hub;

/// <summary>
/// The files deleted in the apps that the hub still keeps (waiting out the clean-up's delay, see BlobCleaner.cs), to look
/// through and take back:
///   GET  /server/deleted          → each waiting file: what it was, its size, when it goes for good;
///   POST /server/deleted/recover  → {"hashes": [...]}: each picture becomes a photo of the Archives again, in the album
///                                   "Récupérées" (a picture with no row has no place in Akashic; the Archives are
///                                   where a loose photo belongs). Done by the hub, once for every device.
/// Only pictures can be taken back; the other files (old edit versions are pictures too) are listed for information.
/// </summary>
public static class DeletedFiles
{
    public const string AlbumName = "Récupérées";

    /// <summary>Since/GoesAt: when the clean-up first found it unused, and when it goes; null while the daily pass has
    /// not seen it yet.</summary>
    public sealed record Item(string Hash, string Name, string? Path, string Kind, long Size, string? Since, string? GoesAt);
    public sealed record RecoverRequest(List<string>? Hashes);
    public sealed record RecoverResult(int Recovered, List<string> Skipped, string Album);

    public static void Map(WebApplication app, HubStore store, ComputeStore compute, BlobStore blobs, HubOptions options)
    {
        app.MapGet("/server/deleted", () => Results.Ok(List(store, compute, options)));
        app.MapPost("/server/deleted/recover", (RecoverRequest req) =>
            req.Hashes is not { Count: > 0 } ? Results.BadRequest(new { error = "hashes: at least one" })
                : Results.Ok(Recover(store, compute, blobs, options, req.Hashes)));
    }

    public static List<Item> List(HubStore store, ComputeStore compute, HubOptions options)
    {
        string PathOf(string h) => System.IO.Path.Combine(options.BlobDir, h[..2], h);
        var (fileMarks, blobMarks, grace) = BlobCleaner.Pending(options);
        var rows = store.MediaFileRows();
        var (_, inUse) = BlobCleaner.InUseCheck(store);
        // Content a live row still uses (the same picture under another name too), or shared computing, is not loose.
        var kept = rows.Where(inUse).Select(r => r.Hash).ToHashSet(StringComparer.Ordinal);
        kept.UnionWith(compute.ReferencedHashes());

        var items = new Dictionary<string, Item>(StringComparer.Ordinal);
        void Add(string hash, string? path, string? name, DateTime? since)
        {
            if (kept.Contains(hash) || !File.Exists(PathOf(hash))) return;
            var file = new FileInfo(PathOf(hash));
            var kind = path is not null ? DiskIndex.KindOf(path) : PictureExtension(file.FullName) is not null ? "image" : "unknown";
            var item = new Item(hash, name ?? (path is null ? "Fichier sans fiche" : System.IO.Path.GetFileName(path.Replace('\\', '/'))),
                path?.Replace('\\', '/'), kind, file.Length, since?.ToString("O"), since is { } s ? (s + grace).ToString("O") : null);
            // The same content listed twice: the earliest mark is when it goes.
            if (!items.TryGetValue(hash, out var had) || (item.Since is not null && (had.Since is null || string.CompareOrdinal(item.Since, had.Since) < 0)))
                items[hash] = item;
        }

        // Listed files nothing uses any more (deleted in the apps), seen by the clean-up or not yet.
        foreach (var r in rows.Where(r => !inUse(r)))
            Add(r.Hash, r.Path, null, fileMarks.TryGetValue(r.EntityId, out var since) ? since : null);
        // Files on the disk that no listing names (sent but never put anywhere, results of shared computing gone…).
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var j in compute.Jobs(1000))
        {
            names.TryAdd(j.InputHash, j.InputName);
            if (j.ResultHash is { } rh) names.TryAdd(rh, j.ResultName ?? "Résultat de " + j.InputName);
        }
        var listed = rows.Select(r => r.Hash).ToHashSet(StringComparer.Ordinal);
        foreach (var (hash, _) in DiskIndex.BlobFilesOn(options.BlobDir))
            if (!listed.Contains(hash) && !items.ContainsKey(hash))
                Add(hash, null, names.GetValueOrDefault(hash), blobMarks.TryGetValue(hash, out var since) ? since : null);
        // The ones going soonest first, then those the clean-up has not seen yet.
        return items.Values.OrderBy(i => i.GoesAt is null).ThenBy(i => i.GoesAt, StringComparer.Ordinal)
            .ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static RecoverResult Recover(HubStore store, ComputeStore compute, BlobStore blobs, HubOptions options, List<string> hashes)
    {
        lock (BlobCleaner.Gate) // not while a clean-up pass is deciding what to delete
        {
            var waiting = List(store, compute, options).ToDictionary(i => i.Hash, StringComparer.Ordinal);
            var skipped = new List<string>();
            var mutations = new List<Mutation>();
            var now = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss.fffffff");
            var album = store.FindLive("PhotoAlbum", "Name", AlbumName);
            var taken = new List<string>();
            foreach (var raw in hashes.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var hash = raw.ToLowerInvariant();
                if (!waiting.TryGetValue(hash, out var item)) { skipped.Add($"{hash[..Math.Min(12, hash.Length)]} : n'est plus en attente"); continue; }
                var ext = PictureExtension(blobs.PathOf(hash));
                if (ext is null) { skipped.Add($"{item.Name} : pas une image"); continue; }
                if (album is null)
                {
                    album = Guid.NewGuid().ToString();
                    mutations.Add(new Mutation(Guid.NewGuid().ToString(), "PhotoAlbum", album, 0,
                        JsonSerializer.SerializeToElement(new Dictionary<string, object?> { ["Name"] = AlbumName, ["CreatedAt"] = now }), false));
                }
                // Where the Archives keep their photos, under a name of its own.
                var path = $"media\\archive\\{Guid.NewGuid():N}{ext}";
                var title = item.Path is null ? "Photo récupérée"
                    : System.IO.Path.GetFileNameWithoutExtension(ComputeAttach.RootName(item.Name));
                // The file first, the row after: a device that sees the row can fetch the file at once.
                mutations.Add(new Mutation(Guid.NewGuid().ToString(), "MediaFile", Guid.NewGuid().ToString(), 0,
                    JsonSerializer.SerializeToElement(new Dictionary<string, object?> { ["Path"] = path.Replace('\\', '/'), ["Hash"] = hash, ["Size"] = item.Size }), false));
                mutations.Add(new Mutation(Guid.NewGuid().ToString(), "Photo", Guid.NewGuid().ToString(), 0,
                    JsonSerializer.SerializeToElement(new Dictionary<string, object?>
                    {
                        ["ImagePath"] = path,
                        ["Title"] = title,
                        ["Description"] = "",
                        ["TakenDate"] = null,
                        ["Tags"] = "",
                        ["IsFavorite"] = 0,
                        ["AlbumId"] = album,
                        ["ImportedAt"] = now,
                    }), false));
                taken.Add(hash);
            }
            if (mutations.Count > 0)
            {
                var result = store.Push(HubStore.HubDevice, mutations);
                if (result.Results.Any(r => r.Status == MutationStatus.Conflict)) throw new InvalidOperationException("Le catalogue a refusé les photos.");
                foreach (var h in taken) BlobCleaner.ForgetBlob(options, h);
            }
            return new RecoverResult(taken.Count, skipped, AlbumName);
        }
    }

    /// <summary>The extension of a picture, read from the file's first bytes (a blob has no name); null when it is not one.</summary>
    public static string? PictureExtension(string file)
    {
        var head = new byte[16];
        int n;
        try { using var s = File.OpenRead(file); n = s.Read(head, 0, head.Length); }
        catch (IOException) { return null; }
        if (n < 12) return null;
        if (head[0] == 0xFF && head[1] == 0xD8 && head[2] == 0xFF) return ".jpg";
        if (head[0] == 0x89 && head[1] == 'P' && head[2] == 'N' && head[3] == 'G') return ".png";
        if (head[0] == 'G' && head[1] == 'I' && head[2] == 'F') return ".gif";
        if (head[0] == 'R' && head[1] == 'I' && head[2] == 'F' && head[3] == 'F' && head[8] == 'W' && head[9] == 'E' && head[10] == 'B' && head[11] == 'P') return ".webp";
        if (head[0] == 'B' && head[1] == 'M') return ".bmp";
        if ((head[0] == 'I' && head[1] == 'I' && head[2] == 42) || (head[0] == 'M' && head[1] == 'M' && head[3] == 42)) return ".tif";
        if (head[4] == 'f' && head[5] == 't' && head[6] == 'y' && head[7] == 'p')
        {
            var brand = System.Text.Encoding.ASCII.GetString(head, 8, 4);
            if (brand is "heic" or "heix" or "heim" or "heis" or "mif1" or "msf1") return ".heic";
            if (brand is "avif" or "avis") return ".avif";
        }
        return null;
    }
}
