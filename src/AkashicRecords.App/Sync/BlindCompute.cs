using System.Security.Cryptography;
using System.Text.Json.Nodes;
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
/// A job this computer cannot open (locked for another computer) is left alone.
/// </summary>
public sealed class BlindCompute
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
            try { await PassAsync(); }
            catch (Exception) { /* hub away, ComfyUI down: the next pass tries again */ }
            await Task.Delay(Every);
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

    private async Task PassAsync()
    {
        var settings = SyncService.Instance.Settings;
        if (!settings.IsPaired) return;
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
                if (kind is "edit" or "restore" && !edits) continue; // waits for ComfyUI (or another computer)
                byte[] result;
                try
                {
                    var jpeg = await DoAsync(kind, json, picture);
                    result = ComputeBox.Pack(new JsonObject { ["error"] = null }, jpeg);
                    CryptographicOperations.ZeroMemory(jpeg);
                }
                catch (Exception ex) when (ex is not HubException)
                {
                    result = ComputeBox.Pack(new JsonObject { ["error"] = ex.Message }, ReadOnlySpan<byte>.Empty);
                }
                finally { CryptographicOperations.ZeroMemory(picture); }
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

    /// <summary>The work itself, in memory: the result as a JPEG.</summary>
    private static async Task<byte[]> DoAsync(string kind, JsonObject json, byte[] picture)
    {
        static byte[]? Png(JsonNode? n) => n is null || (string?)n is not { Length: > 0 } s ? null : Convert.FromBase64String(s);
        if (kind is "edit" or "restore")
        {
            var versions = await ComfyUi.Instance.RunAsync(new ComfyUi.EditInput(
                kind, picture, (string?)json["prompt"], Png(json["mask"]), (string?)json["mask_text"],
                (bool?)json["erase"] ?? false, 1, (string?)json["engine"] ?? "kontext", Png(json["hide"]), (bool?)json["keep_colors"] ?? false), null);
            try { return await Task.Run(() => SlotCompute.Jpeg(versions[0])); }
            finally { foreach (var v in versions) CryptographicOperations.ZeroMemory(v); }
        }
        if (kind == "upscale")
        {
            var png = await ComputeService.Instance.UpscaleInMemoryAsync(picture);
            try { return await Task.Run(() => SlotCompute.Jpeg(png)); }
            finally { CryptographicOperations.ZeroMemory(png); }
        }
        throw new InvalidOperationException("Demande inconnue.");
    }
}
