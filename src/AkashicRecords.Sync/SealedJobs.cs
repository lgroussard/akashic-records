using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AkashicRecords.Sync;

/// <summary>
/// A request for work on a picture of a keyed store (an AI edit, a restore, an ×4 upscale), left in that store by one
/// device for a computer able to do it (the PC with ComfyUI), which reads it when it is opened on the same store.
/// The hub only keeps an opaque object: nothing in its name, its label or its bytes says what it is.
/// </summary>
/// <remarks>
/// Wire (identical on the phone, slot/SlotJobs.kt):
/// <code>
/// id      = 32 lowercase hex (random)
/// name    = Keyed("job\n" + id)                         the object's 64-hex name
/// label   = "jobs/" + id                                sealed like any label
/// bytes   = UTF-8 of Seal(UTF-8 JSON, aad = "job\n" + name)
/// JSON    = {"id","kind","table","sync_id","path","prompt","mask_text","erase","engine","mask","hide","added_at","device","error"}
///           kind = "edit" | "restore" | "upscale"; mask / hide = base64 PNG (white = on) or null
/// </code>
/// The computer doing it writes the result as a file and a row change of the store, then deletes the object; when it
/// cannot, it writes the object again with "error" set, and leaves it to the device that asked.
/// </remarks>
public static class SealedJobs
{
    public const string LabelPrefix = "jobs/";

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    public static bool IsJobLabel(string? label) => label is not null && label.StartsWith(LabelPrefix, StringComparison.Ordinal);

    public static string NewId() => Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();

    public static string NameOf(CacheKeys keys, string id) => keys.Keyed("job\n" + id);

    public static byte[] Seal(CacheKeys keys, SealedJob job)
    {
        var plain = JsonSerializer.SerializeToUtf8Bytes(job, Json);
        try { return Encoding.UTF8.GetBytes(keys.Seal(plain, "job\n" + NameOf(keys, job.Id))); }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    /// <summary>The job in `bytes` stored under `name`, or null when it was not sealed with these keys under this name.</summary>
    public static SealedJob? Open(CacheKeys keys, string name, byte[] bytes)
    {
        byte[] plain;
        try { plain = keys.Open(Encoding.UTF8.GetString(bytes), "job\n" + name); }
        catch (CryptographicException) { return null; }
        try
        {
            var job = JsonSerializer.Deserialize<SealedJob>(plain, Json);
            return job is not null && NameOf(keys, job.Id) == name ? job : null;
        }
        catch (JsonException) { return null; }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    public static Task PutAsync(CacheClient client, SealedJob job, CancellationToken ct = default) =>
        client.PutAsync(NameOf(client.Keys, job.Id), Seal(client.Keys, job), LabelPrefix + job.Id, ct);

    /// <summary>The objects of the store that are jobs (by their opened label), not yet read.</summary>
    public static List<CacheObject> Select(IEnumerable<CacheObject> objects) => objects.Where(o => IsJobLabel(o.Label)).ToList();

    /// <summary>Every job of the store, opened (the ones that cannot be opened are left out).</summary>
    public static async Task<List<(string Name, SealedJob Job)>> ListAsync(CacheClient client, CancellationToken ct = default)
    {
        var found = new List<(string, SealedJob)>();
        foreach (var o in Select(await client.ListAsync(ct)))
        {
            var bytes = await client.GetAsync(o.Name, ct);
            if (bytes is not null && Open(client.Keys, o.Name, bytes) is { } job) found.Add((o.Name, job));
        }
        return found;
    }
}

public sealed record SealedJob(
    string Id,
    string Kind,
    string Table,
    string SyncId,
    string? Path,
    string? Prompt = null,
    string? MaskText = null,
    bool Erase = false,
    string? Engine = null,
    string? Mask = null,
    string? Hide = null,
    string? AddedAt = null,
    string? Device = null,
    string? Error = null,
    string[]? Styles = null,
    int Width = 0, int Height = 0, int Tries = 1); // generate: the size and number of pictures (Table = "PhotoAlbum", SyncId the album's or "" for no album). Styles: the slot's styles a Qwen prompt calls (phone): done by a PC opened on the profile, never the box
