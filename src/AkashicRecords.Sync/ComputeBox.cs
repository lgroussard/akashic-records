using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace AkashicRecords.Sync;

/// <summary>
/// Work on a picture done by a computer that never sees the data root it comes from ("blind" work): a device in a
/// keyed data root leaves a picture and what to do with it, locked for one computer, in a box every paired device
/// can reach; that computer (the PC with ComfyUI) does it in memory, whatever data root it has open itself, and
/// leaves the result locked with the request's own one-time key. Only the device that asked can open the result,
/// and it files it in its data root itself. The computer keeps nothing; the hub only sees opaque objects.
/// </summary>
/// <remarks>
/// Wire (identical on the phone, slot/ComputeBox.kt):
/// <code>
/// box keys   = CacheKeys(SHA-256(UTF-8 "akashic compute box v1"))  a keyed store of the hub (ComputeCache) every
///                                                                 paired device can open: it only holds locked bytes
/// offer      name = keys.Keyed("offer"), label "offer"
///            UTF-8 JSON {"v":1,"key": base64 SubjectPublicKeyInfo (RSA 3072),"device","edits": bool,"at"}
/// job        name = 64 random lowercase hex, label "job"
///            "AKB1" | u16 BE n | RSA-OAEP-SHA256 (MGF1 SHA-256) of K (32 bytes), n bytes | nonce 12 |
///            AES-256-GCM(K, nonce, plain, aad = UTF-8 "akashic-job\n" + name) | tag 16
/// result     name = keys.Keyed("result\n" + job name), label "result"
///            "AKR1" | nonce 12 | AES-256-GCM(K, nonce, plain, aad = UTF-8 "akashic-result\n" + job name) | tag 16
/// plain      u32 BE n | UTF-8 JSON, n bytes | data
///            job JSON    {"kind": "edit"|"restore"|"upscale","prompt","mask_text","erase","engine","mask","hide","keep_colors",
///                        "styles"} (mask / hide: base64 PNG, white = on, or null; styles: see StyleCopies); data = the picture
///                        or {"kind": "generate","prompt","width","height","tries","styles"}; data empty
///            result JSON {"error": null | message}; data = the result, JPEG
///                        (generate: {"error","sizes": [n, ...]}; data = the pictures one after the other, JPEG, n bytes each)
/// offer      also "styles": true and "generate": true from the computers that take those jobs
///            and "ask": true from the computers that answer {"kind": "ask","prompt","max_length"}; data empty;
///            result {"error": null | message,"text": the answer}; data empty
///            and "see": true from the computers that answer {"kind": "see","prompt","max_length"} about the picture in data
///            (the roguelike's weak points); result as for "ask"
///            and "read": true from the computers that read screenshots ({"kind": "read","what": "recipe" | "words","sizes": [n, ...]},
///            data = the pictures one after the other, n bytes each); result {"error","text"} (+ "title","ingredients",
///            "instructions","notes" for a recipe); data empty
///            and "game": true from the computers that make a whole game from one job ({"kind": "game", ...}, GameSeries): the
///            result is its progress, written again after each piece, and each picture is an object of its own, sealed the same
///            way for job name + "\n" + id (name = keys.Keyed("result\n" + job name + "\n" + id)); the job goes with the last one
/// </code>
/// The computer writes the result, then deletes the job; a job it cannot open (locked for another computer) stays.
/// </remarks>
public static class ComputeBox
{
    public const string OfferLabel = "offer";
    public const string JobLabel = "job";
    public const string ResultLabel = "result";

    private static readonly byte[] JobMagic = "AKB1"u8.ToArray();
    private static readonly byte[] ResultMagic = "AKR1"u8.ToArray();

    public static readonly CacheKeys Keys = CacheKeys.FromMaster(SHA256.HashData("akashic compute box v1"u8));

    public static string OfferName => Keys.Keyed("offer");
    public static string ResultName(string jobName) => Keys.Keyed("result\n" + jobName);

    /// <summary>A piece of a whole game (a "game" job makes several results): locked like a result, for the job name + "\n" + id.</summary>
    public static string PieceName(string jobName, string id) => ResultName(jobName + "\n" + id);

    public static bool IsName(string? s) => s is { Length: 64 } && s.All(c => c is (>= '0' and <= '9') or (>= 'a' and <= 'f'));

    public static string NewJobName() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();

    // ---------------------------------------------------------------- framing

    public static byte[] Pack(JsonObject json, ReadOnlySpan<byte> data)
    {
        var head = Encoding.UTF8.GetBytes(json.ToJsonString());
        var plain = new byte[4 + head.Length + data.Length];
        BinaryPrimitives.WriteUInt32BigEndian(plain, (uint)head.Length);
        head.CopyTo(plain, 4);
        data.CopyTo(plain.AsSpan(4 + head.Length));
        return plain;
    }

    public static (JsonObject Json, byte[] Data) Unpack(byte[] plain)
    {
        if (plain.Length < 4) throw new CryptographicException("short");
        var n = (int)BinaryPrimitives.ReadUInt32BigEndian(plain);
        if (n < 0 || 4 + n > plain.Length) throw new CryptographicException("bad length");
        var json = JsonNode.Parse(Encoding.UTF8.GetString(plain, 4, n)) as JsonObject ?? throw new CryptographicException("bad json");
        return (json, plain[(4 + n)..]);
    }

    // ---------------------------------------------------------------- jobs

    /// <summary>A job locked for the computer whose public key is `spki`. Returns the bytes and the one-time key.</summary>
    public static (byte[] Bytes, byte[] Key) SealJob(byte[] spki, string name, byte[] plain)
    {
        using var rsa = RSA.Create();
        rsa.ImportSubjectPublicKeyInfo(spki, out _);
        var key = RandomNumberGenerator.GetBytes(32);
        var wrapped = rsa.Encrypt(key, RSAEncryptionPadding.OaepSHA256);
        var nonce = RandomNumberGenerator.GetBytes(12);
        var cipher = new byte[plain.Length];
        var tag = new byte[16];
        using (var gcm = new AesGcm(key, 16)) gcm.Encrypt(nonce, plain, cipher, tag, Encoding.UTF8.GetBytes("akashic-job\n" + name));
        var bytes = new byte[4 + 2 + wrapped.Length + 12 + cipher.Length + 16];
        JobMagic.CopyTo(bytes, 0);
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(4), (ushort)wrapped.Length);
        wrapped.CopyTo(bytes, 6);
        nonce.CopyTo(bytes, 6 + wrapped.Length);
        cipher.CopyTo(bytes, 6 + wrapped.Length + 12);
        tag.CopyTo(bytes, 6 + wrapped.Length + 12 + cipher.Length);
        return (bytes, key);
    }

    /// <summary>The job's plain bytes and one-time key, or null when it is not locked for this private key (or damaged).</summary>
    public static (byte[] Plain, byte[] Key)? OpenJob(RSA privateKey, string name, byte[] bytes)
    {
        try
        {
            if (bytes.Length < 6 || !bytes.AsSpan(0, 4).SequenceEqual(JobMagic)) return null;
            int n = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(4));
            if (bytes.Length < 6 + n + 12 + 16) return null;
            var key = privateKey.Decrypt(bytes.AsSpan(6, n).ToArray(), RSAEncryptionPadding.OaepSHA256);
            if (key.Length != 32) return null;
            var at = 6 + n;
            var nonce = bytes.AsSpan(at, 12);
            var cipher = bytes.AsSpan(at + 12, bytes.Length - at - 12 - 16);
            var tag = bytes.AsSpan(bytes.Length - 16);
            var plain = new byte[cipher.Length];
            using (var gcm = new AesGcm(key, 16)) gcm.Decrypt(nonce, cipher, tag, plain, Encoding.UTF8.GetBytes("akashic-job\n" + name));
            return (plain, key);
        }
        catch (CryptographicException) { return null; }
    }

    // ---------------------------------------------------------------- results

    public static byte[] SealResult(byte[] key, string jobName, byte[] plain)
    {
        var nonce = RandomNumberGenerator.GetBytes(12);
        var cipher = new byte[plain.Length];
        var tag = new byte[16];
        using (var gcm = new AesGcm(key, 16)) gcm.Encrypt(nonce, plain, cipher, tag, Encoding.UTF8.GetBytes("akashic-result\n" + jobName));
        var bytes = new byte[4 + 12 + cipher.Length + 16];
        ResultMagic.CopyTo(bytes, 0);
        nonce.CopyTo(bytes, 4);
        cipher.CopyTo(bytes, 16);
        tag.CopyTo(bytes, 16 + cipher.Length);
        return bytes;
    }

    public static byte[]? OpenResult(byte[] key, string jobName, byte[] bytes)
    {
        try
        {
            if (bytes.Length < 4 + 12 + 16 || !bytes.AsSpan(0, 4).SequenceEqual(ResultMagic)) return null;
            var plain = new byte[bytes.Length - 32];
            using var gcm = new AesGcm(key, 16);
            gcm.Decrypt(bytes.AsSpan(4, 12), bytes.AsSpan(16, plain.Length), bytes.AsSpan(bytes.Length - 16), plain, Encoding.UTF8.GetBytes("akashic-result\n" + jobName));
            return plain;
        }
        catch (CryptographicException) { return null; }
    }

    // ---------------------------------------------------------------- what a data root left in the box

    /// <summary>
    /// The box objects a keyed data root's store points to: the style copies (StyleCopies records, "style/") and the
    /// jobs it sent (records "wait/", "jobs/" with aad "job\n" + name, and the game's "ladder/" with aad
    /// "ladder\n" + name, each with "box_name"), each job with its result's name. Records it cannot open are skipped.
    /// </summary>
    public static async Task<List<string>> LeftoversAsync(CacheClient store, CancellationToken ct = default)
    {
        var names = new List<string>();
        foreach (var o in await store.ListAsync(ct))
        {
            var label = o.Label ?? "";
            var aad = label.StartsWith("wait/", StringComparison.Ordinal) || label.StartsWith(SealedJobs.LabelPrefix, StringComparison.Ordinal) ? "job\n"
                : label.StartsWith("ladder/", StringComparison.Ordinal) ? "ladder\n"
                : StyleCopies.IsLabel(label) ? "style" : null;
            if (aad is null) continue;
            var bytes = await store.GetAsync(o.Name, ct);
            if (bytes is null) continue;
            if (aad == "style")
            {
                if (StyleCopies.Open(store.Keys, o.Name, bytes) is { } copy) { CryptographicOperations.ZeroMemory(copy.Key); names.Add(copy.Box); }
                continue;
            }
            byte[] plain;
            try { plain = store.Keys.Open(Encoding.UTF8.GetString(bytes), aad + o.Name); }
            catch (CryptographicException) { continue; }
            try
            {
                if (JsonNode.Parse(plain) is JsonObject json && json["box_name"] is JsonValue v && v.TryGetValue<string>(out var box) && IsName(box))
                {
                    names.AddRange([box, ResultName(box)]);
                    if (json["pieces"] is JsonArray pieces) names.AddRange(pieces.Select(p => PieceName(box, (string?)p ?? "")));
                }
            }
            catch (System.Text.Json.JsonException) { }
            finally { CryptographicOperations.ZeroMemory(plain); }
        }
        return names.Distinct(StringComparer.Ordinal).ToList();
    }

    /// <summary>Deletes those box objects (one already gone is fine). Throws HubException when the hub cannot be reached.</summary>
    public static async Task<int> RemoveLeftoversAsync(CacheClient store, CacheClient box, CancellationToken ct = default)
    {
        var removed = 0;
        foreach (var name in await LeftoversAsync(store, ct))
        {
            try { await box.DeleteAsync(name, ct); removed++; }
            catch (HubException ex) when (ex.Status == System.Net.HttpStatusCode.NotFound) { }
        }
        return removed;
    }

    // ---------------------------------------------------------------- offer

    public static byte[] Offer(byte[] spki, string device, bool edits) => Encoding.UTF8.GetBytes(new JsonObject
    {
        ["v"] = 1,
        ["key"] = Convert.ToBase64String(spki),
        ["device"] = device,
        ["edits"] = edits,
        // This computer takes "styles" in an edit job and "generate" jobs (StyleCopies): a device sends those to the
        // box only when the offer says so, else they wait for a computer opened on its data root.
        ["styles"] = true,
        ["generate"] = true,
        // And "ask" jobs: a text answer from the language model ({"kind":"ask","prompt","max_length"} → {"error","text"}).
        ["ask"] = true,
        // And "see" jobs: a text answer about a picture ({"kind":"see","prompt","max_length"}, data = the picture → {"error","text"}).
        ["see"] = true,
        // And "read" jobs: screenshots of a recipe or of words read as text (« Lire des captures »).
        ["read"] = true,
        // And "game" jobs: everything a game needs, made one piece after the other, the phone closed or not.
        ["game"] = true,
        ["at"] = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"),
    }.ToJsonString());
}
