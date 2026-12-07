using System.Text.Json;

namespace AkashicRecords.Sync;

/// <summary>
/// This device's link to the hub, kept in its own small file (not in the database: the database is
/// copied to the phone and to backups, and the token must not travel with it).
/// </summary>
public sealed class SyncSettings
{
    public string HubUrl { get; set; } = "";
    public string DeviceId { get; set; } = "";
    public string DeviceName { get; set; } = "";
    public string Token { get; set; } = "";
    /// <summary>The paired devices' names by device id, as the hub last gave them (to say who wrote a version).</summary>
    public Dictionary<string, string> KnownDevices { get; set; } = new();

    public bool IsPaired => HubUrl.Length > 0 && Token.Length > 0;

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static SyncSettings Load(string path)
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<SyncSettings>(File.ReadAllText(path), Json) ?? new() : new();
        }
        catch (JsonException)
        {
            return new(); // unreadable file = not paired; pairing again rewrites it
        }
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllText(path, JsonSerializer.Serialize(this, Json));
    }

    /// <summary>
    /// Pairs this device with a hub: checks the address, exchanges the one-time code for a token
    /// and returns the settings to save. The device id is created once and kept for life.
    /// </summary>
    public static async Task<SyncSettings> PairAsync(SyncSettings current, string hubUrl, string code, string deviceName, CancellationToken ct = default)
    {
        hubUrl = NormalizeUrl(hubUrl);

        using var hub = new HubClient(hubUrl);
        await hub.HealthAsync(ct); // a clear "unreachable" before spending the code
        var deviceId = current.DeviceId.Length > 0 ? current.DeviceId : Guid.NewGuid().ToString();
        var paired = await hub.PairAsync(code, deviceId, deviceName, ct);
        return new SyncSettings { HubUrl = hubUrl, DeviceId = paired.DeviceId, DeviceName = deviceName, Token = paired.Token };
    }

    /// <summary>« 192.168.1.200:5199 » → « http://192.168.1.200:5199 » (no trailing slash).</summary>
    public static string NormalizeUrl(string hubUrl)
    {
        hubUrl = hubUrl.Trim().TrimEnd('/');
        if (!hubUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !hubUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            hubUrl = "http://" + hubUrl;
        return hubUrl;
    }

    /// <summary>
    /// « Changer d'adresse »: the same hub reached another way (home Wi-Fi ↔ Tailscale). No new code: the token is
    /// kept and checked there; a hub that does not know it, or is behind this device ([localCursor]), is refused,
    /// since that is another server (pairing again with a code is the way then). Returns the settings to save.
    /// </summary>
    public static async Task<SyncSettings> ChangeAddressAsync(SyncSettings current, string hubUrl, long localCursor, CancellationToken ct = default)
    {
        hubUrl = NormalizeUrl(hubUrl);
        using var hub = new HubClient(hubUrl, current.Token);
        var head = (await hub.HealthAsync(ct)).HeadSeq; // unreachable → a clear error, nothing changed
        try { await hub.DeviceNamesAsync(ct); }
        catch (HubException e) when (e.Status == System.Net.HttpStatusCode.Unauthorized)
        {
            throw new HubException("ce serveur ne reconnaît pas cet appareil. Si c'est un autre serveur, relie-toi avec un code.");
        }
        if (head < localCursor)
            throw new HubException("ce serveur est en retard sur cet appareil : ce n'est sans doute pas le même. Relie-toi avec un code.");
        return new SyncSettings
        {
            HubUrl = hubUrl, DeviceId = current.DeviceId, DeviceName = current.DeviceName, Token = current.Token,
            KnownDevices = current.KnownDevices,
        };
    }
}
