using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AkashicRecords.Sync;

/// <summary>Where the sync engine sends and fetches rows: the hub's catalogue (HubClient) or a keyed cache store (CacheClient).</summary>
public interface IRowTransport
{
    Task<HubPushResponse> PushAsync(IReadOnlyList<HubMutation> mutations, CancellationToken ct = default);
    Task<HubPullResponse> PullAsync(long since, int limit, CancellationToken ct = default);

    /// <summary>One page of the current state of one entity type (deleted ones included), for a device that starts
    /// synchronising a type after its cursor went past that type's rows. Null = this transport cannot list it: the
    /// engine replays the journal instead.</summary>
    Task<HubSnapshotPage?> SnapshotAsync(string entityType, string? afterId, int limit, CancellationToken ct = default) =>
        Task.FromResult<HubSnapshotPage?>(null);
}

/// <summary>
/// The keys of a keyed cache store on the hub, expanded from a profile slot's master key (ProfileSlotKey) with
/// HKDF-Expand-SHA256 (RFC 5869 step 2, master used as the PRK, 32-byte outputs), new infos only:
/// <code>
/// storeId = lowercase hex of HKDF(master, "store")[0..16]   (32 characters; the store's name on the hub)
/// proof   = lowercase hex of HKDF(master, "auth")           (64 characters; the hub keeps SHA-256 of it)
/// rowKey  = HKDF(master, "rows")                            AES-256-GCM key of row envelopes and object labels
/// rowId   = HKDF(master, "rowid")                           HMAC-SHA256 key of row and mutation ids
/// </code>
/// The phone (slot/SlotCache.kt) derives the same bytes.
/// </summary>
public sealed class CacheKeys
{
    private CacheKeys(string storeId, string proof, byte[] rowKey, byte[] rowIdKey)
    {
        StoreId = storeId;
        Proof = proof;
        RowKey = rowKey;
        RowIdKey = rowIdKey;
    }

    public string StoreId { get; }
    public string Proof { get; }
    public byte[] RowKey { get; }
    public byte[] RowIdKey { get; }

    public static CacheKeys FromMaster(byte[] master)
    {
        if (master.Length != 32) throw new ArgumentException("bad key length", nameof(master));
        byte[] Expand(string info) => HKDF.Expand(HashAlgorithmName.SHA256, master, 32, Encoding.UTF8.GetBytes(info));
        var store = Expand("store");
        var auth = Expand("auth");
        var keys = new CacheKeys(Convert.ToHexString(store, 0, 16).ToLowerInvariant(), Convert.ToHexString(auth).ToLowerInvariant(), Expand("rows"), Expand("rowid"));
        CryptographicOperations.ZeroMemory(store);
        CryptographicOperations.ZeroMemory(auth);
        return keys;
    }

    /// <summary>64 lowercase hex: HMAC-SHA256(rowId, UTF-8(text)).</summary>
    public string Keyed(string text) => Convert.ToHexString(HMACSHA256.HashData(RowIdKey, Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    /// <summary>The id of a row on the hub: Keyed(entityType + "\n" + syncId).</summary>
    public string RowId(string entityType, string syncId) => Keyed(entityType + "\n" + syncId);

    /// <summary>base64(nonce 12 || AES-256-GCM(rowKey, nonce, plain, aad) || tag 16).</summary>
    public string Seal(byte[] plain, string aad)
    {
        var output = new byte[12 + plain.Length + 16];
        RandomNumberGenerator.Fill(output.AsSpan(0, 12));
        using var aes = new AesGcm(RowKey, 16);
        aes.Encrypt(output.AsSpan(0, 12), plain, output.AsSpan(12, plain.Length), output.AsSpan(12 + plain.Length), Encoding.UTF8.GetBytes(aad));
        return Convert.ToBase64String(output);
    }

    /// <summary>The plain bytes of <see cref="Seal"/>; throws CryptographicException when they were not sealed with these keys.</summary>
    public byte[] Open(string sealedText, string aad)
    {
        byte[] data;
        try { data = Convert.FromBase64String(sealedText); }
        catch (FormatException) { throw new CryptographicException("not sealed"); }
        if (data.Length < 28) throw new CryptographicException("not sealed");
        var plain = new byte[data.Length - 28];
        using var aes = new AesGcm(RowKey, 16);
        aes.Decrypt(data.AsSpan(0, 12), data.AsSpan(12, plain.Length), data.AsSpan(12 + plain.Length), plain, Encoding.UTF8.GetBytes(aad));
        return plain;
    }

    /// <summary>An object's label (the path it stands for), sealed with the object's name as AAD.</summary>
    public string SealLabel(string name, string label) => Seal(Encoding.UTF8.GetBytes(label), "label\n" + name);

    public string? OpenLabel(string name, string? sealedLabel)
    {
        if (string.IsNullOrEmpty(sealedLabel)) return null;
        try { return Encoding.UTF8.GetString(Open(sealedLabel, "label\n" + name)); }
        catch (CryptographicException) { return null; }
    }
}

public sealed record CacheObject(string Name, long Size, string Hash, string? Label);

/// <summary>
/// A keyed cache store on the hub (the hub's ComputeCache.cs), with the device's usual token: opaque objects
/// (encrypted by the caller before they get here), and rows for the sync engine, sealed here.
///
/// Rows: each mutation of the engine goes as { m = Keyed("m\n" + mutationId), k = RowId(type, syncId), base,
/// blob = Seal(envelope, aad = k), del }, the envelope being the UTF-8 JSON {"t": type, "s": syncId, "p": payload
/// or null, "d": device label}. A deletion keeps its envelope (p = null) so that the other devices learn which row
/// went. The hub orders and refuses stale revisions as for the catalogue; merging stays in the engine (field by
/// field against the last synchronised version), on the devices.
/// </summary>
public sealed class CacheClient : IRowTransport, IDisposable
{
    private static readonly JsonSerializerOptions Wire = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true,
    };

    private readonly HttpClient _http;
    private readonly CacheKeys _keys;
    private readonly string _device;

    public CacheClient(string hubUrl, string token, CacheKeys keys, string deviceLabel, HttpMessageHandler? handler = null)
    {
        _keys = keys;
        _device = deviceLabel;
        _http = handler is null ? new HttpClient() : new HttpClient(handler);
        _http.BaseAddress = new Uri(hubUrl.TrimEnd('/') + "/");
        _http.Timeout = TimeSpan.FromMinutes(5);
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        _http.DefaultRequestHeaders.Add("X-Cache-Id", keys.StoreId);
        _http.DefaultRequestHeaders.Add("X-Cache-Key", keys.Proof);
        // Large objects (videos): no overall timeout here, each call sets its own from the size.
        _long = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        _long.BaseAddress = _http.BaseAddress;
        _long.Timeout = Timeout.InfiniteTimeSpan;
        _long.DefaultRequestHeaders.Authorization = _http.DefaultRequestHeaders.Authorization;
        _long.DefaultRequestHeaders.Add("X-Cache-Id", keys.StoreId);
        _long.DefaultRequestHeaders.Add("X-Cache-Key", keys.Proof);
    }

    private readonly HttpClient _long;

    public CacheKeys Keys => _keys;

    // ---------------------------------------------------------------- objects

    public static string Sha256(ReadOnlySpan<byte> bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    /// <summary>Stores `bytes` under `name` (64 hex), with an optional label (sealed here). Returns what the hub holds.</summary>
    public async Task<CacheObject> PutAsync(string name, byte[] bytes, string? label, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, $"compute/cache/objects/{name}?hash={Sha256(bytes)}")
        {
            Content = new ByteArrayContent(bytes),
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        if (label is not null) request.Headers.Add("X-Cache-Label", _keys.SealLabel(name, label));
        using var resp = await Send(() => _http.SendAsync(request, ct));
        await Ensure(resp, ct);
        var body = await resp.Content.ReadFromJsonAsync<CacheObject>(Wire, ct) ?? throw new HubException("Reponse vide du hub.");
        return body with { Label = label };
    }

    /// <summary>Stores `length` bytes read from `content` under `name`, streamed (a large file never sits whole in memory);
    /// `hash` is their SHA-256, computed by the caller beforehand. The time allowed grows with the size.</summary>
    public async Task<CacheObject> PutAsync(string name, Stream content, long length, string hash, string? label, CancellationToken ct = default)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TransferTime(length));
        using var request = new HttpRequestMessage(HttpMethod.Put, $"compute/cache/objects/{name}?hash={hash}")
        {
            Content = new StreamContent(content, 81920),
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        request.Content.Headers.ContentLength = length;
        if (label is not null) request.Headers.Add("X-Cache-Label", _keys.SealLabel(name, label));
        using var resp = await Send(() => _long.SendAsync(request, limit.Token));
        await Ensure(resp, ct);
        var body = await resp.Content.ReadFromJsonAsync<CacheObject>(Wire, ct) ?? throw new HubException("Reponse vide du hub.");
        return body with { Label = label };
    }

    /// <summary>`count` bytes of the object from `offset` (HTTP Range), or fewer at its end; null when the hub does not have it.</summary>
    public async Task<byte[]?> GetRangeAsync(string name, long offset, int count, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"compute/cache/objects/{name}");
        request.Headers.Range = new RangeHeaderValue(offset, offset + count - 1);
        using var resp = await Send(() => _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct));
        if (resp.StatusCode == HttpStatusCode.NotFound) return null;
        if (resp.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable) return [];
        await Ensure(resp, ct);
        await using var body = await resp.Content.ReadAsStreamAsync(ct);
        if (resp.StatusCode != HttpStatusCode.PartialContent)
        {
            // The whole object came back (no range support on the way): skip to the part asked for.
            var skip = new byte[81920];
            for (var left = offset; left > 0;)
            {
                var n = await body.ReadAsync(skip.AsMemory(0, (int)Math.Min(skip.Length, left)), ct);
                if (n == 0) return [];
                left -= n;
            }
        }
        var buffer = new byte[count];
        var read = await body.ReadAtLeastAsync(buffer, count, throwOnEndOfStream: false, ct);
        return read == count ? buffer : buffer[..read];
    }

    /// <summary>The time a transfer of `bytes` may take: a few minutes, plus one second per 512 KB.</summary>
    public static TimeSpan TransferTime(long bytes) => TimeSpan.FromMinutes(5) + TimeSpan.FromSeconds(bytes / (512 * 1024));

    /// <summary>Size and SHA-256 of what the hub holds under `name`, or null.</summary>
    public async Task<(long Size, string Hash)?> HeadAsync(string name, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Head, $"compute/cache/objects/{name}");
        using var resp = await Send(() => _http.SendAsync(request, ct));
        if (resp.StatusCode == HttpStatusCode.NotFound) return null;
        await Ensure(resp, ct);
        var tag = resp.Headers.ETag?.Tag.Trim('"');
        var size = resp.Content.Headers.ContentLength;
        return tag is null || size is null ? null : (size.Value, tag);
    }

    /// <summary>The object, whole, in memory, checked against the hash the hub gives; null when the hub does not have it.</summary>
    public async Task<byte[]?> GetAsync(string name, CancellationToken ct = default)
    {
        using var resp = await Send(() => _http.GetAsync($"compute/cache/objects/{name}", HttpCompletionOption.ResponseHeadersRead, ct));
        if (resp.StatusCode == HttpStatusCode.NotFound) return null;
        await Ensure(resp, ct);
        var bytes = await resp.Content.ReadAsByteArrayAsync(ct);
        var tag = resp.Headers.ETag?.Tag.Trim('"');
        if (tag is not null && tag != Sha256(bytes)) throw new HubException("Fichier recu different de son empreinte : ignore.");
        return bytes;
    }

    public async Task DeleteAsync(string name, CancellationToken ct = default)
    {
        using var resp = await Send(() => _http.DeleteAsync($"compute/cache/objects/{name}", ct));
        await Ensure(resp, ct);
    }

    /// <summary>Removes the whole store on the hub (objects, rows, its folder). After this the hub answers 410 to these
    /// keys, for good (<see cref="IsGone"/>). Throws HubException when the hub cannot be reached or refuses.</summary>
    public async Task RemoveStoreAsync(CancellationToken ct = default)
    {
        using var resp = await Send(() => _http.DeleteAsync("compute/cache", ct));
        await Ensure(resp, ct);
    }

    /// <summary>Asks the hub, within a few seconds, whether this store was removed. False for anything else: a store
    /// not created yet, a hub that cannot be reached (nothing is concluded then).</summary>
    public async Task<bool> IsRemovedAsync(CancellationToken ct = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(4));
        try
        {
            using var resp = await _http.GetAsync("compute/cache/objects?limit=1", cts.Token);
            return resp.StatusCode == HttpStatusCode.Gone;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { return false; }
    }

    /// <summary>True when the hub said this store was removed (from another device, or earlier from this one).</summary>
    public static bool IsGone(Exception ex) => ex is HubException { Status: HttpStatusCode.Gone };

    private sealed record ObjectPage(List<CacheObject> Objects, bool HasMore, string? Next);

    /// <summary>Every object of the store, labels opened (null when absent or not sealed with these keys).</summary>
    public async Task<List<CacheObject>> ListAsync(CancellationToken ct = default)
    {
        var all = new List<CacheObject>();
        string? after = null;
        while (true)
        {
            using var resp = await Send(() => _http.GetAsync("compute/cache/objects?limit=1000" + (after is null ? "" : "&after=" + after), ct));
            await Ensure(resp, ct);
            var page = await resp.Content.ReadFromJsonAsync<ObjectPage>(Wire, ct) ?? throw new HubException("Reponse vide du hub.");
            all.AddRange(page.Objects.Select(o => o with { Label = _keys.OpenLabel(o.Name, o.Label) }));
            if (!page.HasMore || page.Next is null) break;
            after = page.Next;
        }
        return all;
    }

    // ---------------------------------------------------------------- rows

    private sealed record RowMutation(string M, string K, long Base, string Blob, bool Del);
    private sealed record RowState(long Rev, string Blob, bool Del);
    private sealed record RowResult(string M, string Status, long Rev, long? Seq, RowState? Current);
    private sealed record RowPushResponse(List<RowResult> Results, long HeadSeq);
    private sealed record RowLog(long Seq, string K, long Rev, string Blob, bool Del);
    private sealed record RowPullResponse(List<RowLog> Rows, long NextCursor, bool HasMore, long HeadSeq);

    private sealed record Envelope(string Type, string SyncId, JsonElement? Payload, string Device);

    private string SealRow(string k, string type, string syncId, JsonElement? payload)
    {
        var json = new JsonObject
        {
            ["t"] = type,
            ["s"] = syncId,
            ["p"] = payload is { } p ? JsonNode.Parse(p.GetRawText()) : null,
            ["d"] = _device,
        };
        var plain = Encoding.UTF8.GetBytes(json.ToJsonString());
        try { return _keys.Seal(plain, k); }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    private Envelope OpenRow(string k, string blob)
    {
        byte[] plain;
        try { plain = _keys.Open(blob, k); }
        catch (CryptographicException) { throw new HubException("Ligne illisible recue du hub : ignoree."); }
        try
        {
            using var doc = JsonDocument.Parse(plain);
            var root = doc.RootElement;
            var payload = root.TryGetProperty("p", out var p) && p.ValueKind == JsonValueKind.Object ? p.Clone() : (JsonElement?)null;
            var type = root.GetProperty("t").GetString()!;
            var syncId = root.GetProperty("s").GetString()!;
            if (_keys.RowId(type, syncId) != k) throw new HubException("Ligne recue sous un autre nom : ignoree.");
            return new Envelope(type, syncId, payload, root.TryGetProperty("d", out var d) ? d.GetString() ?? "" : "");
        }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    public async Task<HubPushResponse> PushAsync(IReadOnlyList<HubMutation> mutations, CancellationToken ct = default)
    {
        var sealedList = mutations.Select(m =>
        {
            var k = _keys.RowId(m.EntityType, m.EntityId);
            return new RowMutation(_keys.Keyed("m\n" + m.MutationId), k, m.BaseRev, SealRow(k, m.EntityType, m.EntityId, m.Deleted ? null : m.Payload), m.Deleted);
        }).ToList();
        using var resp = await Send(() => _http.PostAsJsonAsync("compute/cache/rows/push", new { mutations = sealedList }, Wire, ct));
        await Ensure(resp, ct);
        var body = await resp.Content.ReadFromJsonAsync<RowPushResponse>(Wire, ct) ?? throw new HubException("Reponse vide du hub.");
        if (body.Results.Count != mutations.Count) throw new HubException("Reponse incomplete du hub.");
        var results = mutations.Zip(sealedList, body.Results).Select(x =>
        {
            var (m, s, r) = x;
            HubEntityState? current = null;
            if (r.Current is { } c)
            {
                var e = OpenRow(s.K, c.Blob);
                current = new HubEntityState(c.Rev, c.Del ? null : e.Payload, c.Del, e.Device);
            }
            return new HubMutationResult(m.MutationId, r.Status, r.Rev, r.Seq, current);
        }).ToList();
        return new HubPushResponse(results, body.HeadSeq);
    }

    public async Task<HubPullResponse> PullAsync(long since, int limit, CancellationToken ct = default)
    {
        using var resp = await Send(() => _http.GetAsync($"compute/cache/rows/pull?since={since}&limit={limit}", ct));
        await Ensure(resp, ct);
        var body = await resp.Content.ReadFromJsonAsync<RowPullResponse>(Wire, ct) ?? throw new HubException("Reponse vide du hub.");
        var rows = body.Rows.Select(r =>
        {
            var e = OpenRow(r.K, r.Blob);
            return new HubLogRow(r.Seq, e.Type, e.SyncId, r.Rev, e.Device, r.Del ? null : e.Payload, r.Del);
        }).ToList();
        return new HubPullResponse(rows, body.NextCursor, body.HasMore, body.HeadSeq);
    }

    // ---------------------------------------------------------------- plumbing

    private static async Task<HttpResponseMessage> Send(Func<Task<HttpResponseMessage>> call)
    {
        try { return await call(); }
        catch (HttpRequestException ex) { throw new HubException("Hub injoignable : " + ex.Message, offline: true); }
        catch (TaskCanceledException) { throw new HubException("Hub injoignable : delai depasse.", offline: true); }
    }

    private static Task Ensure(HttpResponseMessage resp, CancellationToken ct)
    {
        if (resp.StatusCode == HttpStatusCode.Unauthorized)
            throw new HubException("Le hub refuse ce jeton : appareil non appaire ou revoque.", resp.StatusCode);
        if (resp.StatusCode == HttpStatusCode.Gone)
            throw new HubException("Ce stockage n'existe plus sur le hub.", resp.StatusCode);
        if (!resp.IsSuccessStatusCode)
            throw new HubException($"Le hub a repondu {(int)resp.StatusCode}.", resp.StatusCode);
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        _long.Dispose();
        _http.Dispose();
    }
}
