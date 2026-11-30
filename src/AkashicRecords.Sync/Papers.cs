using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AkashicRecords.Sync;

/// <summary>
/// « Documents » (Archives › Documents, PC and phone): official papers kept sealed on every disk and on the hub, never
/// in the database, the backups or the data export. One phrase per person, typed once per device:
/// <code>
/// master = PBKDF2-HMAC-SHA256(UTF-8(phrase), UTF-8("akashic.papers.v1"), 600 000, 32)
/// keys   = CacheKeys.FromMaster(master)          (its own keyed store on the hub, see CacheClient)
/// index  = object Keyed("index"), bytes = UTF-8(keys.Seal(UTF-8(json), "papers\nindex"))
/// file   = object Keyed("file\n" + fileId), bytes = UTF-8(keys.Seal(content, "papers\nfile\n" + fileId))
/// json   = {"v":1,"docs":[PaperDoc…]}            (deleted documents stay as tombstones so every device learns it)
/// </code>
/// This device keeps the same sealed objects in its own folder (outside data\, media\ and config\), so documents open
/// offline. The phone (papers/Papers.kt) reads and writes the same bytes.
/// </summary>
public static class PapersKey
{
    public const int Iterations = 600_000;

    /// <summary>Slow on purpose (600 000 rounds): never on the UI thread.</summary>
    public static byte[] Derive(string phrase) =>
        Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(phrase), Encoding.UTF8.GetBytes("akashic.papers.v1"), Iterations, HashAlgorithmName.SHA256, 32);
}

/// <summary>One document. Dates are ISO (yyyy-MM-dd for Expires, round-trip for Added/Updated, UTC).</summary>
public sealed record PaperDoc
{
    [JsonPropertyName("id")] public required string Id { get; init; }
    [JsonPropertyName("title")] public string Title { get; init; } = "";
    [JsonPropertyName("category")] public string Category { get; init; } = "";
    [JsonPropertyName("note")] public string Note { get; init; } = "";
    [JsonPropertyName("expires")] public string? Expires { get; init; }
    [JsonPropertyName("file")] public string File { get; init; } = "";
    [JsonPropertyName("ext")] public string Ext { get; init; } = "";
    [JsonPropertyName("size")] public long Size { get; init; }
    [JsonPropertyName("added")] public string Added { get; init; } = "";
    [JsonPropertyName("updated")] public string Updated { get; init; } = "";
    [JsonPropertyName("deleted")] public bool Deleted { get; init; }

    public bool IsPdf => Ext.Equals(".pdf", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// The documents of one phrase on this device: the local sealed folder, and the hub's store when paired. Every change
/// is written here first, then sent; <see cref="SyncAsync"/> merges both ways (the latest Updated wins per document).
/// Hub problems never lose a change: what could not be sent goes at the next sync.
/// </summary>
public sealed class PapersStore
{
    public static readonly string[] Categories = ["Identité", "Santé", "Logement", "Travail", "Banque et impôts", "Véhicule", "Études", "Autre"];

    private static readonly JsonSerializerOptions Json = new() { DefaultIgnoreCondition = JsonIgnoreCondition.Never };
    private readonly string _folder;
    private readonly CacheKeys _keys;
    private readonly Func<CacheClient?> _hub;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private List<PaperDoc> _all = new();

    public PapersStore(string folder, CacheKeys keys, Func<CacheClient?> hub)
    {
        _folder = folder;
        _keys = keys;
        _hub = hub;
        Directory.CreateDirectory(folder);
        _all = ReadLocalIndex() ?? new();
    }

    /// <summary>The documents (not deleted), by category then title.</summary>
    public IReadOnlyList<PaperDoc> Docs => _all.Where(d => !d.Deleted).OrderBy(d => d.Category).ThenBy(d => d.Title, StringComparer.CurrentCultureIgnoreCase).ToList();

    /// <summary>True when the hub already holds documents for this phrase (setting up a second device with the same phrase).</summary>
    public async Task<bool> ExistsOnHubAsync(CancellationToken ct = default)
    {
        if (_hub() is not { } hub) return false;
        try { return await hub.HeadAsync(IndexName, ct) is not null; }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or HubException) { return false; }
    }

    private string IndexName => _keys.Keyed("index");
    private string IndexPath => Path.Combine(_folder, IndexName);
    private string FileName(string fileId) => _keys.Keyed("file\n" + fileId);
    private static string Now() => DateTime.UtcNow.ToString("O");
    private static string NewId() => Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();

    private byte[] SealIndex(List<PaperDoc> docs) =>
        Encoding.UTF8.GetBytes(_keys.Seal(JsonSerializer.SerializeToUtf8Bytes(new IndexFile { V = 1, Docs = docs }, Json), "papers\nindex"));

    private List<PaperDoc>? OpenIndex(byte[] bytes)
    {
        try
        {
            var plain = _keys.Open(Encoding.UTF8.GetString(bytes), "papers\nindex");
            return JsonSerializer.Deserialize<IndexFile>(plain, Json)?.Docs ?? new();
        }
        catch (Exception e) when (e is CryptographicException or JsonException) { return null; }
    }

    private List<PaperDoc>? ReadLocalIndex() => File.Exists(IndexPath) ? OpenIndex(File.ReadAllBytes(IndexPath)) : new();

    private void WriteLocalIndex()
    {
        var temp = IndexPath + ".tmp";
        File.WriteAllBytes(temp, SealIndex(_all));
        File.Move(temp, IndexPath, overwrite: true);
    }

    /// <summary>Adds a document (its content sealed at once). Sent to the hub right away when it can be.</summary>
    public async Task<PaperDoc> AddAsync(byte[] content, string title, string category, string ext, string? expires, string note)
    {
        await _gate.WaitAsync();
        try
        {
            var fileId = NewId();
            var now = Now();
            var doc = new PaperDoc
            {
                Id = NewId(), Title = title, Category = category, Note = note, Expires = expires, File = fileId, Ext = ext.ToLowerInvariant(),
                Size = content.Length, Added = now, Updated = now,
            };
            await File.WriteAllBytesAsync(Path.Combine(_folder, FileName(fileId)), Encoding.UTF8.GetBytes(_keys.Seal(content, "papers\nfile\n" + fileId)));
            _all.Add(doc);
            WriteLocalIndex();
            return doc;
        }
        finally { _gate.Release(); }
    }

    /// <summary>Changes a document's title, category, expiry or note.</summary>
    public async Task UpdateAsync(PaperDoc changed)
    {
        await _gate.WaitAsync();
        try
        {
            var i = _all.FindIndex(d => d.Id == changed.Id);
            if (i < 0) return;
            _all[i] = changed with { Updated = Now() };
            WriteLocalIndex();
        }
        finally { _gate.Release(); }
    }

    /// <summary>Removes a document everywhere (a tombstone stays in the index; the file goes here and on the hub).</summary>
    public async Task DeleteAsync(string id)
    {
        await _gate.WaitAsync();
        try
        {
            var i = _all.FindIndex(d => d.Id == id);
            if (i < 0) return;
            var doc = _all[i];
            _all[i] = doc with { Deleted = true, Updated = Now(), Title = "", Note = "", Size = 0 };
            WriteLocalIndex();
            var path = Path.Combine(_folder, FileName(doc.File));
            if (File.Exists(path)) File.Delete(path);
        }
        finally { _gate.Release(); }
    }

    /// <summary>A document's content: from this device, else fetched from the hub (and kept here sealed). Null when unavailable.</summary>
    public async Task<byte[]?> ReadAsync(PaperDoc doc)
    {
        var name = FileName(doc.File);
        var path = Path.Combine(_folder, name);
        byte[]? sealedBytes = File.Exists(path) ? await File.ReadAllBytesAsync(path) : null;
        if (sealedBytes is null && _hub() is { } hub)
        {
            try { sealedBytes = await hub.GetAsync(name); }
            catch (Exception) { sealedBytes = null; }
            if (sealedBytes is not null) await File.WriteAllBytesAsync(path, sealedBytes);
        }
        if (sealedBytes is null) return null;
        try { return _keys.Open(Encoding.UTF8.GetString(sealedBytes), "papers\nfile\n" + doc.File); }
        catch (CryptographicException) { return null; }
    }

    /// <summary>
    /// Merges with the hub (latest Updated per document wins), sends the files the hub lacks, removes the files of
    /// deleted documents, writes the merged index on both sides. Returns null when done, else why not (offline…).
    /// </summary>
    public async Task<string?> SyncAsync(CancellationToken ct = default)
    {
        if (_hub() is not { } hub) return "Pas de serveur relié : les documents restent sur cet appareil.";
        await _gate.WaitAsync(ct);
        try
        {
            byte[]? remoteBytes;
            try { remoteBytes = await hub.GetAsync(IndexName, ct); }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or HubException) { return "Serveur injoignable : les documents seront envoyés plus tard."; }
            var remote = remoteBytes is null ? new List<PaperDoc>() : OpenIndex(remoteBytes);
            if (remote is null) return "L'index du serveur ne s'ouvre pas avec cette phrase.";

            var merged = _all.ToDictionary(d => d.Id);
            foreach (var r in remote)
                if (!merged.TryGetValue(r.Id, out var mine) || string.CompareOrdinal(r.Updated, mine.Updated) > 0) merged[r.Id] = r;
            var all = merged.Values.ToList();

            var objects = (await hub.ListAsync(ct)).Select(o => o.Name).ToHashSet();
            foreach (var d in all)
            {
                var name = FileName(d.File);
                var path = Path.Combine(_folder, name);
                if (d.Deleted)
                {
                    if (File.Exists(path)) File.Delete(path);
                    if (objects.Contains(name)) await hub.DeleteAsync(name, ct);
                    continue;
                }
                if (!objects.Contains(name) && File.Exists(path)) await hub.PutAsync(name, await File.ReadAllBytesAsync(path, ct), null, ct);
            }
            _all = all;
            WriteLocalIndex();
            if (remoteBytes is null || !SameDocs(remote, all)) await hub.PutAsync(IndexName, SealIndex(all), null, ct);
            return null;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or HubException) { return "Serveur injoignable : les documents seront envoyés plus tard."; }
        finally { _gate.Release(); }
    }

    private static bool SameDocs(List<PaperDoc> a, List<PaperDoc> b) =>
        a.Count == b.Count && a.All(x => b.Any(y => y.Id == x.Id && y.Updated == x.Updated && y.Deleted == x.Deleted));

    private sealed class IndexFile
    {
        [JsonPropertyName("v")] public int V { get; set; }
        [JsonPropertyName("docs")] public List<PaperDoc> Docs { get; set; } = new();
    }
}
