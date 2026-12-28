using System.IO;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using AkashicRecords.Domain;
using AkashicRecords.Infrastructure.Storage;
using AkashicRecords.Sync;

namespace AkashicRecords.App.Sync;

/// <summary>
/// This computer's part in the "blind" work (AkashicRecords.Sync.ComputeBox): AI edits and ×4 asked by a device from
/// a keyed data root (a profile slot), done here whatever this app has open, without ever holding that data root's
/// keys. While Akashic runs and is paired:
///  - it keeps one RSA key pair in Windows' key storage (CNG, this Windows user, not exportable) and leaves its
///    public key in the box (the offer), with whether ComfyUI is ready here;
///  - every few seconds it looks in the box for jobs locked with that key, does each one in memory (ComfyUI without
///    a job folder, the upscaler from bytes), leaves the result locked with the job's own one-time key, then deletes
///    the job. Nothing is written to disk, logged or kept: the picture, the result and the keys are wiped after use.
/// Also pictures made from a sentence ("generate") and edits that use the data root's styles: a job carries
/// the name and key of each style's box copy (StyleCopies); the copy is opened into ComfyUI's loras folder for that
/// run only (deleted afterwards and swept at each run, as in a profile slot).
/// A job this computer cannot open (locked for another computer) is left alone.
/// </summary>
public sealed partial class BlindCompute
{
    public static BlindCompute Instance { get; } = new();

    private const string KeyName = "Akashic Records compute box";
    private static readonly TimeSpan Every = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan OfferAge = TimeSpan.FromMinutes(10);

    private readonly HashSet<string> _skipped = new(StringComparer.Ordinal);
    private bool _started;
    private DateTime _offeredAt = DateTime.MinValue;
    private bool? _offeredEdits;
    private RSA? _key;

    /// <summary>Starts the background loop (once). Called with the sync, never in screenshot mode.</summary>
    public void Start()
    {
        if (_started) return;
        _started = true;
        _ = Task.Run(LoopAsync);
    }

    private async Task LoopAsync()
    {
        while (true)
        {
            var more = false;
            try { more = await PassAsync(); }
            catch (Exception) { /* hub away, ComfyUI down: the next pass tries again */ }
            if (!more) await Task.Delay(Every);
        }
    }

    /// <summary>This computer's key pair, made the first time (in Windows' key storage, never exported).</summary>
    private RSA Key()
    {
        if (_key is not null) return _key;
        CngKey cng;
        if (CngKey.Exists(KeyName)) cng = CngKey.Open(KeyName);
        else
        {
            var p = new CngKeyCreationParameters
            {
                ExportPolicy = CngExportPolicies.None,
                KeyUsage = CngKeyUsages.Decryption,
                KeyCreationOptions = CngKeyCreationOptions.None,
            };
            p.Parameters.Add(new CngProperty("Length", BitConverter.GetBytes(3072), CngPropertyOptions.None));
            cng = CngKey.Create(CngAlgorithm.Rsa, KeyName, p);
        }
        return _key = new RSACng(cng);
    }

    /// <summary>One look at the box: every job, then one piece of a whole game. True when that game has more to make.</summary>
    private async Task<bool> PassAsync()
    {
        var settings = SyncService.Instance.Settings;
        if (!settings.IsPaired) return false;
        var key = Key();
        using var box = new CacheClient(settings.HubUrl, settings.Token, ComputeBox.Keys,
            settings.DeviceName.Length > 0 ? settings.DeviceName : Environment.MachineName);

        // The offer: this computer's public key, and whether it can do AI edits right now.
        var edits = ComfyUi.Instance.Available;
        if (DateTime.UtcNow - _offeredAt > OfferAge || _offeredEdits != edits)
        {
            await box.PutAsync(ComputeBox.OfferName, ComputeBox.Offer(key.ExportSubjectPublicKeyInfo(), Environment.MachineName, edits), ComputeBox.OfferLabel);
            _offeredAt = DateTime.UtcNow;
            _offeredEdits = edits;
        }

        var games = new List<SeriesJob>();
        try
        {
            await JobsAsync(box, key, edits, games);
            return games.Count > 0 && await SeriesAsync(box, games);
        }
        finally { foreach (var g in games) CryptographicOperations.ZeroMemory(g.Key); }
    }

    // The jobs done at once, in the order of the box; those of a whole game are only gathered (with a copy of their key).
    private async Task JobsAsync(CacheClient box, RSA key, bool edits, List<SeriesJob> games)
    {
        foreach (var o in await box.ListAsync())
        {
            if (o.Label != ComputeBox.JobLabel || !ComputeBox.IsName(o.Name) || _skipped.Contains(o.Name + o.Hash)) continue;
            var bytes = await box.GetAsync(o.Name);
            if (bytes is null) continue;
            if (ComputeBox.OpenJob(key, o.Name, bytes) is not { } opened)
            {
                _skipped.Add(o.Name + o.Hash); // another computer's, or damaged
                continue;
            }
            var (plain, jobKey) = opened;
            try
            {
                var (json, picture) = ComputeBox.Unpack(plain);
                var kind = (string?)json["kind"] ?? "";
                if (kind is "edit" or "restore" or "generate" or "ask" or "see" or "read" && !edits) continue; // waits for ComfyUI (or another computer)
                if (kind == "game")
                {
                    if (edits) games.Add(new SeriesJob(o.Name, json, jobKey.ToArray()));
                    continue;
                }
                if (kind is "generate" or "ask" or "see" or "read" && StyleTrainer.Busy) continue; // the graphics card trains a style: later
                byte[] result;
                try
                {
                    var (head, data) = await DoAsync(kind, json, picture, box);
                    result = ComputeBox.Pack(head, data);
                    CryptographicOperations.ZeroMemory(data);
                }
                catch (Exception ex) when (ex is not HubException)
                {
                    result = ComputeBox.Pack(new JsonObject { ["error"] = ex.Message }, ReadOnlySpan<byte>.Empty);
                }
                finally { CryptographicOperations.ZeroMemory(picture); }
                // Screenshots withdrawn on the phone while they were read: nobody would fetch (and delete) the result.
                if (kind != "read" || await box.HeadAsync(o.Name) is not null)
                    await box.PutAsync(ComputeBox.ResultName(o.Name), ComputeBox.SealResult(jobKey, o.Name, result), ComputeBox.ResultLabel);
                CryptographicOperations.ZeroMemory(result);
                await box.DeleteAsync(o.Name);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(plain);
                CryptographicOperations.ZeroMemory(jobKey);
            }
        }
    }

    /// <summary>The work itself, in memory: the result's head and its bytes (a JPEG, or for "generate" the JPEGs one
    /// after the other, their sizes in the head).</summary>
    private static async Task<(JsonObject Head, byte[] Data)> DoAsync(string kind, JsonObject json, byte[] picture, CacheClient box)
    {
        static byte[]? Png(JsonNode? n) => n is null || (string?)n is not { Length: > 0 } s ? null : Convert.FromBase64String(s);
        var keys = new List<byte[]>();
        try
        {
            if (kind is "edit" or "restore")
            {
                var versions = await ComfyUi.Instance.RunAsync(new ComfyUi.EditInput(
                    kind, picture, (string?)json["prompt"], Png(json["mask"]), (string?)json["mask_text"],
                    (bool?)json["erase"] ?? false, 1, (string?)json["engine"] ?? "kontext", Png(json["hide"]), (bool?)json["keep_colors"] ?? false,
                    Styles(json["styles"], box, keys)), null);
                try { return (new JsonObject { ["error"] = null }, await Task.Run(() => SlotCompute.Jpeg(versions[0]))); }
                finally { foreach (var v in versions) CryptographicOperations.ZeroMemory(v); }
            }
            if (kind == "generate")
            {
                var prompt = (string?)json["prompt"];
                if (string.IsNullOrWhiteSpace(prompt)) throw new InvalidOperationException("Écris ce que l'image doit montrer.");
                static int Side(JsonNode? n, int fallback) => (int?)n is int v && v is >= 256 and <= 2048 ? v / 32 * 32 : fallback;
                var pictures = await ComfyUi.Instance.GenerateAsync(prompt, Side(json["width"], 896), Side(json["height"], 1152),
                    Math.Clamp((int?)json["tries"] ?? 1, 1, 4), Styles(json["styles"], box, keys));
                try
                {
                    var jpegs = new List<byte[]>();
                    foreach (var png in pictures) jpegs.Add(await Task.Run(() => SlotCompute.Jpeg(png)));
                    var data = new byte[jpegs.Sum(j => j.Length)];
                    var at = 0;
                    foreach (var j in jpegs)
                    {
                        j.CopyTo(data, at);
                        at += j.Length;
                        CryptographicOperations.ZeroMemory(j);
                    }
                    return (new JsonObject { ["error"] = null, ["sizes"] = new JsonArray(jpegs.Select(j => (JsonNode)j.Length).ToArray()) }, data);
                }
                finally { foreach (var p in pictures) CryptographicOperations.ZeroMemory(p); }
            }
            if (kind == "ask")
            {
                // A text answer (the Ladder of a keyed data root asks for its stages and tools this way).
                var question = (string?)json["prompt"];
                if (string.IsNullOrWhiteSpace(question)) throw new InvalidOperationException("Question vide.");
                var text = await ComfyUi.Instance.AskAsync(question, Math.Clamp((int?)json["max_length"] ?? 1500, 16, 4096));
                return (new JsonObject { ["error"] = null, ["text"] = text }, Array.Empty<byte>());
            }
            if (kind == "see")
            {
                // A text answer about the picture (the roguelike of a keyed data root asks for its weak points this way).
                var question = (string?)json["prompt"];
                if (string.IsNullOrWhiteSpace(question)) throw new InvalidOperationException("Question vide.");
                var text = await ComfyUi.Instance.SeeAsync(picture, question, Math.Clamp((int?)json["max_length"] ?? 400, 16, 4096));
                return (new JsonObject { ["error"] = null, ["text"] = text }, Array.Empty<byte>());
            }
            if (kind == "read")
            {
                // Screenshots of a recipe or of words (« Lire des captures » on the phone): the text, and a recipe's fields;
                // the data is the photograph of the dish, if one shows it.
                var what = (string?)json["what"] ?? "";
                var sizes = json["sizes"] as JsonArray ?? throw new InvalidOperationException("Captures manquantes.");
                var pictures = new List<byte[]>();
                try
                {
                    var at = 0;
                    foreach (var n in sizes)
                    {
                        var size = (int?)n ?? -1;
                        if (size <= 0 || at + size > picture.Length) throw new InvalidOperationException("Captures illisibles.");
                        pictures.Add(picture[at..(at + size)]);
                        at += size;
                    }
                    var (text, photo) = await ScreenshotReader.ReadAsync(what, pictures);
                    var head = new JsonObject { ["error"] = null, ["text"] = text };
                    if (what == ScreenshotReading.Recipe)
                    {
                        var r = RecipePaste.Parse(text);
                        head["title"] = r.Title;
                        head["ingredients"] = r.Ingredients;
                        head["instructions"] = r.Instructions;
                        head["notes"] = r.Notes;
                    }
                    return (head, photo ?? Array.Empty<byte>());
                }
                finally { foreach (var p in pictures) CryptographicOperations.ZeroMemory(p); }
            }
            if (kind == "upscale")
            {
                var png = await ComputeService.Instance.UpscaleInMemoryAsync(picture);
                try { return (new JsonObject { ["error"] = null }, await Task.Run(() => SlotCompute.Jpeg(png))); }
                finally { CryptographicOperations.ZeroMemory(png); }
            }
            throw new InvalidOperationException("Demande inconnue.");
        }
        finally { foreach (var k in keys) CryptographicOperations.ZeroMemory(k); }
    }

    /// <summary>
    /// The styles handed with a job (StyleCopies): each one's copy is fetched from the box when ComfyUI needs it and
    /// opened with the key the job carries. Never null (an empty list: no style, and none read from a data root open
    /// here). The keys are added to `keys`, wiped by the caller.
    /// </summary>
    private static List<ComfyUi.GivenStyle> Styles(JsonNode? node, CacheClient box, List<byte[]> keys)
    {
        var styles = new List<ComfyUi.GivenStyle>();
        if (node is not JsonArray list) return styles;
        foreach (var item in list.OfType<JsonObject>())
        {
            var name = (string?)item["box"];
            var key = (string?)item["key"] is { Length: > 0 } k ? Convert.FromBase64String(k) : Array.Empty<byte>();
            if (!ComputeBox.IsName(name) || key.Length != 32) throw new InvalidOperationException("Style mal décrit dans la demande.");
            keys.Add(key);
            var strength = Math.Clamp((double?)item["strength"] ?? 1.0, 0.0, 2.0);
            styles.Add(new ComfyUi.GivenStyle(async target =>
            {
                var bytes = await box.GetAsync(name!)
                    ?? throw new InvalidOperationException("Un style n'est plus sur le serveur : ouvre le profil sur ce PC pour le remettre.");
                await using var plain = SlotFile.OpenRead(new MemoryStream(bytes, writable: false), key);
                await plain.CopyToAsync(target, 1 << 20);
            }, strength));
        }
        return styles;
    }
}
