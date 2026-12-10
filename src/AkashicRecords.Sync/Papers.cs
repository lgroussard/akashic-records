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
    /// <summary>In the documents' own bin since then (round-trip UTC), null when in use: still sealed, with its file, for
    /// <see cref="PapersStore.KeepDays"/> days, then a tombstone. An older device that does not know the field shows it
    /// as in use and, if it writes the index, takes it out of the bin: the safe way round.</summary>
    [JsonPropertyName("binned")] public string? Binned { get; init; }

    public bool IsPdf => Ext.Equals(".pdf", StringComparison.OrdinalIgnoreCase);
}

/// <summary>What the hub says about a phrase's documents: there, not there, or it could not tell (unreachable, or this
/// device no longer paired: 401, or the store removed: 410). Only <see cref="Absent"/> may lead to a new space.</summary>
public enum HubPresence { Exists, Absent, Unreachable, Unlinked }

public static class PapersHubText
{
    public const string Unreachable = "Serveur injoignable : réessaie dans un moment.";
    public const string Unlinked = "Cet appareil n'est plus relié au serveur : relie-le de nouveau dans Réglages → Synchronisation.";

    /// <summary>The line to show when the hub could not tell, null when it answered (exists or absent).</summary>
    public static string? Problem(HubPresence p) => p switch
    {
        HubPresence.Unreachable => Unreachable,
        HubPresence.Unlinked => Unlinked,
        _ => null,
    };

    /// <summary>A sync that failed on the hub: « plus relié » for 401/410, else « injoignable » (changes go later).</summary>
    public static string SyncFailed(Exception e) =>
        e is HubException { Status: System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Gone }
            ? "Cet appareil n'est plus relié au serveur : les documents restent ici. Relie-le de nouveau dans Réglages → Synchronisation."
            : "Serveur injoignable : les documents seront envoyés plus tard.";

    internal static HubPresence Of(Exception e) =>
        e is HubException { Status: System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Gone } ? HubPresence.Unlinked : HubPresence.Unreachable;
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

    /// <summary>How long a document waits in the documents' bin (the same 30 days as the Corbeille Akashic).</summary>
    public const int KeepDays = 30;

    /// <summary>The line under the question before a document goes to the bin (the phone shows the same one).</summary>
    public const string BinLine = "Direction la corbeille des documents, en bas de la liste : récupérable 30 jours, toujours chiffré.";

    /// <summary>What a folder dropped in brings: its PDFs and pictures (the « Ajouter… » picker's kinds).</summary>
    public static readonly string[] FolderKinds = [".pdf", ".jpg", ".jpeg", ".png", ".webp", ".heic", ".bmp", ".tif", ".tiff"];

    /// <summary>At most this many files from one drop: each one asks for its title.</summary>
    public const int MaxDropped = 50;

    /// <summary>
    /// What a drop from the Explorer adds: the files as given, and for a folder its PDFs and pictures, subfolders
    /// included, by path. <c>Why</c> says why nothing is added (null when there is something to add).
    /// </summary>
    public static (List<string> Files, string? Why) Dropped(IEnumerable<string> paths)
    {
        var files = new List<string>();
        var folders = 0;
        foreach (var p in paths)
        {
            if (File.Exists(p)) { files.Add(p); continue; }
            if (!Directory.Exists(p)) continue;
            folders++;
            var inside = Directory.EnumerateFiles(p, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true })
                .Where(f => FolderKinds.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
                .OrderBy(f => f, StringComparer.CurrentCultureIgnoreCase);
            files.AddRange(inside);
        }
        if (files.Count > MaxDropped)
            return (new(), $"{files.Count} fichiers : c'est beaucoup d'un coup (chacun demande son titre). Dépose-en au plus {MaxDropped} à la fois.");
        if (files.Count == 0)
            return (files, folders > 0 ? "Aucun PDF ni image dans ce dossier : rien n'a été ajouté." : "Rien à ajouter : ce ne sont pas des fichiers.");
        return (files, null);
    }

    /// <summary>The documents in use (neither deleted nor in the bin), by category then title.</summary>
    public IReadOnlyList<PaperDoc> Docs => _all.Where(d => !d.Deleted && d.Binned is null).OrderBy(d => d.Category).ThenBy(d => d.Title, StringComparer.CurrentCultureIgnoreCase).ToList();

    /// <summary>The documents in the bin, the latest first. Only shown inside the unlocked vault: their titles never
    /// leave it (the Corbeille Akashic does not list them).</summary>
    public IReadOnlyList<PaperDoc> Binned => _all.Where(d => !d.Deleted && d.Binned is not null).OrderByDescending(d => d.Binned, StringComparer.Ordinal).ToList();

    /// <summary>Whole days before a binned document goes for good (0 = at the next sync).</summary>
    public static int DaysLeft(PaperDoc d, DateTime utcNow) =>
        DateTime.TryParse(d.Binned, null, System.Globalization.DateTimeStyles.RoundtripKind, out var at)
            ? Math.Max(0, (int)Math.Ceiling((at.ToUniversalTime().AddDays(KeepDays) - utcNow).TotalDays))
            : 0;

    /// <summary>Whether the hub already holds documents for this phrase (setting up a second device with the same
    /// phrase). Not paired at all: <see cref="HubPresence.Absent"/> (nothing to find, the documents stay here).</summary>
    public async Task<HubPresence> ExistsOnHubAsync(CancellationToken ct = default)
    {
        if (_hub() is not { } hub) return HubPresence.Absent;
        try { return await hub.HeadAsync(IndexName, ct) is not null ? HubPresence.Exists : HubPresence.Absent; }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or HubException) { return PapersHubText.Of(e); }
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
            // The bin and the deletion are the current copy's (a sync may have brought them since the edit began): an
            // edit never takes a document out of the bin, nor brings a deleted one back.
            if (i < 0 || _all[i].Deleted) return;
            _all[i] = changed with { Updated = Now(), Binned = _all[i].Binned, Deleted = false };
            WriteLocalIndex();
        }
        finally { _gate.Release(); }
    }

    /// <summary>Puts a document in the documents' bin, on every device at the next sync. Nothing else changes: it stays
    /// sealed, here and on the hub, and <see cref="RestoreAsync"/> brings it back as it was.</summary>
    public Task DeleteAsync(string id) => ChangeAsync(id, d => d.Binned is null ? d with { Binned = Now(), Updated = Now() } : null);

    /// <summary>Takes a document out of the bin.</summary>
    public Task RestoreAsync(string id) => ChangeAsync(id, d => d.Binned is not null && !d.Deleted ? d with { Binned = null, Updated = Now() } : null);

    /// <summary>« Supprimer définitivement »: removes a document everywhere (a tombstone stays in the index; the file
    /// goes here now and from the hub at the next sync). Only for a document in the bin.</summary>
    public async Task PurgeAsync(string id)
    {
        await _gate.WaitAsync();
        try
        {
            var i = _all.FindIndex(d => d.Id == id);
            if (i < 0 || _all[i].Binned is null) return;
            Tombstone(i);
            WriteLocalIndex();
        }
        finally { _gate.Release(); }
    }

    private async Task ChangeAsync(string id, Func<PaperDoc, PaperDoc?> change)
    {
        await _gate.WaitAsync();
        try
        {
            var i = _all.FindIndex(d => d.Id == id);
            if (i < 0 || change(_all[i]) is not { } changed) return;
            _all[i] = changed;
            WriteLocalIndex();
        }
        finally { _gate.Release(); }
    }

    private void Tombstone(int i)
    {
        var doc = _all[i];
        _all[i] = doc with { Deleted = true, Binned = null, Updated = Now(), Title = "", Note = "", Size = 0 };
        var path = Path.Combine(_folder, FileName(doc.File));
        if (File.Exists(path)) File.Delete(path);
    }

    /// <summary>The documents that have waited <see cref="KeepDays"/> days in the bin become tombstones. Run after the
    /// merge with the hub (a restore made on another device has arrived by then), or at once when not paired. Under the gate.</summary>
    private bool PurgeExpired(DateTime utcNow)
    {
        var any = false;
        for (var i = 0; i < _all.Count; i++)
            if (!_all[i].Deleted && _all[i].Binned is not null && DaysLeft(_all[i], utcNow) == 0) { Tombstone(i); any = true; }
        return any;
    }

    /// <summary>For the tests: what <see cref="SyncAsync"/> does to the bin, at a chosen time.</summary>
    public async Task<bool> PurgeExpiredAsync(DateTime utcNow)
    {
        await _gate.WaitAsync();
        try { var any = PurgeExpired(utcNow); if (any) WriteLocalIndex(); return any; }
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
        if (_hub() is not { } hub)
        {
            // No one to hear a restore from: the bin's 30 days are counted here alone.
            await PurgeExpiredAsync(DateTime.UtcNow);
            return "Pas de serveur relié : les documents restent sur cet appareil.";
        }
        await _gate.WaitAsync(ct);
        try
        {
            byte[]? remoteBytes;
            try { remoteBytes = await hub.GetAsync(IndexName, ct); }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or HubException) { return PapersHubText.SyncFailed(e); }
            var remote = remoteBytes is null ? new List<PaperDoc>() : OpenIndex(remoteBytes);
            if (remote is null) return "L'index du serveur ne s'ouvre pas avec cette phrase.";

            var merged = _all.ToDictionary(d => d.Id);
            foreach (var r in remote)
                if (!merged.TryGetValue(r.Id, out var mine) || string.CompareOrdinal(r.Updated, mine.Updated) > 0) merged[r.Id] = r;
            // Merged first, so a document restored elsewhere is not purged here: then what waited 30 days in the bin goes.
            _all = merged.Values.ToList();
            PurgeExpired(DateTime.UtcNow);
            var all = _all;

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
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or HubException) { return PapersHubText.SyncFailed(e); }
        finally { _gate.Release(); }
    }

    private static bool SameDocs(List<PaperDoc> a, List<PaperDoc> b) =>
        a.Count == b.Count && a.All(x => b.Any(y => y.Id == x.Id && y.Updated == x.Updated && y.Deleted == x.Deleted && y.Binned == x.Binned));

    private sealed class IndexFile
    {
        [JsonPropertyName("v")] public int V { get; set; }
        [JsonPropertyName("docs")] public List<PaperDoc> Docs { get; set; } = new();
    }
}
