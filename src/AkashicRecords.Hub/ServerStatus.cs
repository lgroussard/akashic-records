using System.Text.Json;

namespace AkashicRecords.Hub;

/// <summary>
/// GET /server: everything the "Serveur" screen of the apps shows about the hub, in one answer.
///   - the disk the hub writes to (total, free) and what takes the room (catalogue by kind, previews, tools);
///   - the last copy to the external disk, as backup.sh reported it in DataDir/backup-status.json;
///   - the paired devices, when each was last seen and last sent a change;
///   - the hub's own work: music downloads and shared computing, by status.
/// Folder sizes are walked at most once a minute.
/// </summary>
public static class ServerStatus
{
    private static readonly DateTime Started = DateTime.UtcNow;
    private static (DateTime At, Dictionary<string, long> Sizes)? _sizes;
    private static readonly object Gate = new();

    public sealed record Disk(string Path, long Total, long Free);
    public sealed record StorageKind(string Kind, long Files, long Bytes);
    /// <summary>Days: whole days since the last good copy (null: never). Alert: no good copy for more than
    /// <see cref="BackupAlertAfter"/>, or never one (the apps warn, and notify once a day: BackupAlert in the clients).</summary>
    public sealed record Backup(string State, string? At, string? LastOkAt, string? Message, long? Bytes, long? Files, long? DiskTotal, long? DiskFree, long? Seconds,
        int? Days = null, bool Alert = false,
        string? CheckState = null, string? CheckAt = null, string? CheckMessage = null,
        string? HealthState = null, string? HealthAt = null, string? HealthMessage = null, string? HealthSummary = null);

    /// <summary>Beyond this without a good copy, the apps say so loudly (GUIDE-REPRISE.md §7, risk 15).</summary>
    public static readonly TimeSpan BackupAlertAfter = TimeSpan.FromDays(2);
    /// <summary>`Build`: when the device's app was built (UTC, as it sends it in HubStore.BuildHeader; null = an app older
    /// than that). `Older`: more than a day older than the newest build among the paired devices (« version plus ancienne »:
    /// that device may lack a column or a fix the others have).
    /// `Id`: the device id (for « Retirer », POST /devices/{id}/revoke). `Stale`: not seen for <see cref="StaleAfter"/>
    /// (a phone reinstalled or given away leaves its old pairing behind): it is not compared for « version plus
    /// ancienne », and the apps offer to remove it.</summary>
    public sealed record Device(string Name, string? LastSeenAt, string? LastChangeAt, long Changes, bool Revoked, bool Hub, string? Build = null, bool Older = false,
        string? Id = null, bool Stale = false);

    /// <summary>See Device.Stale.</summary>
    public static readonly TimeSpan StaleAfter = TimeSpan.FromDays(30);

    /// <summary>True when the device was never seen, or last seen more than <see cref="StaleAfter"/> before `now`.</summary>
    public static bool IsStale(string? lastSeenAt, DateTime now) =>
        !DateTime.TryParse(lastSeenAt, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var seen)
        || now - seen > StaleAfter;

    /// <summary>See Device.Older.</summary>
    public static bool OlderBuild(string? build, IEnumerable<string?> all)
    {
        static DateTime? Parse(string? s) => DateTime.TryParse(s, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var at) ? at : null;
        if (Parse(build) is not { } mine) return false;
        var newest = all.Select(Parse).Where(d => d is not null).Max();
        return newest is { } n && n - mine > TimeSpan.FromDays(1);
    }
    public sealed record Work(int Queued, int Running, int Failed, int Done);
    public sealed record Status(
        string Version, string Host, string StartedAt, Disk? Disk, List<StorageKind> Storage, long BlobBytes, long BlobFiles,
        Backup Backup, List<Device> Devices, Dictionary<string, long> Entities, Work Downloads, Work Compute,
        BlobCleaner.Report? Cleanup = null);

    public static void Map(WebApplication app, HubStore store, DownloadStore downloads, ComputeStore compute, HubOptions options, BlobStore blobs)
    {
        app.MapGet("/server", () => Results.Ok(Build(store, downloads, compute, options)));
        // Only the last copy to the external disk: cheap (no folder walked), for the apps' once-a-day check.
        app.MapGet("/server/backup", () => Results.Ok(ReadBackup(options)));
        // The disk folder by folder (DiskIndex.cs): measured apart, as root; the hub only reads it and asks again.
        app.MapGet("/server/disk", (string? path) => Results.Ok(DiskIndex.Browse(options, path, store, compute)));
        app.MapPost("/server/disk/refresh", () => { DiskIndex.RequestRefresh(options); return Results.Ok(DiskIndex.Browse(options, null, store, compute)); });
        // « Effacer maintenant »: the files deleted in the apps go now instead of after DeleteAfterDays — those the daily
        // pass already found unused at least an hour ago (BlobCleaner.Run), brakes kept.
        app.MapPost("/server/cleanup/now", () => Results.Ok(BlobCleaner.Run(options, store, compute, blobs, DateTime.UtcNow, TimeSpan.FromHours(1))));
    }

    public static Status Build(HubStore store, DownloadStore downloads, ComputeStore compute, HubOptions options)
    {
        var sizes = Sizes(options);
        var kinds = store.FilesByKind().Select(k => new StorageKind(k.Kind, k.Files, k.Bytes)).ToList();
        // The hub's own extras: previews, tools and models, results of computations not in the catalogue.
        var catalogued = kinds.Sum(k => k.Bytes);
        var extra = Math.Max(0, sizes["blobs"] - catalogued);
        if (extra > 0) kinds.Add(new StorageKind("hub_files", 0, extra));
        if (sizes["thumbs"] > 0) kinds.Add(new StorageKind("previews", 0, sizes["thumbs"]));
        var tools = sizes["compute"] + sizes["bin"];
        if (tools > 0) kinds.Add(new StorageKind("tools", 0, tools));

        var activities = store.DeviceActivities();
        var now = DateTime.UtcNow;
        bool Stale(HubStore.DeviceActivity d) => d.DeviceId != HubStore.HubDevice && IsStale(d.LastSeenAt ?? d.CreatedAt, now);
        // « Version plus ancienne » among the devices in use: one not seen for a month is neither compared nor flagged.
        var inUse = activities.Where(a => !a.Revoked && !Stale(a)).Select(a => a.Build).ToList();
        var devices = activities
            .Select(d => new Device(d.Name, d.LastSeenAt, d.LastChangeAt, d.Changes, d.Revoked, d.DeviceId == HubStore.HubDevice,
                d.Build, !Stale(d) && OlderBuild(d.Build, inUse), d.DeviceId, !d.Revoked && Stale(d)))
            .ToList();

        static Work Count(IEnumerable<string> statuses)
        {
            var l = statuses.ToList();
            return new Work(l.Count(s => s == "queued"), l.Count(s => s == "running"), l.Count(s => s == "failed"), l.Count(s => s == "done"));
        }

        return new Status(
            HubApp.Version, Environment.MachineName, Started.ToString("O"), DiskOf(options.DataDir), kinds,
            sizes["blobs"], sizes["blob_files"], ReadBackup(options), devices, store.EntityCounts(),
            Count(downloads.Jobs(200).Select(j => j.Status)), Count(compute.Jobs(200).Select(j => j.Status)), ReadCleanup(options));
    }

    /// <summary>The last clean-up pass (BlobCleaner.cs): what is waiting to be removed for good, and when.</summary>
    private static BlobCleaner.Report? ReadCleanup(HubOptions options)
    {
        var file = Path.Combine(options.DataDir, BlobCleaner.StatusFile);
        if (!File.Exists(file)) return null;
        try
        {
            return JsonSerializer.Deserialize<BlobCleaner.Report>(File.ReadAllText(file),
                new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower });
        }
        catch (Exception) { return null; }
    }

    internal static Disk? DiskOf(string path)
    {
        try
        {
            var d = new DriveInfo(Path.GetFullPath(path));
            // On Linux DriveInfo takes the path as the mount point: pick the deepest mount that holds it.
            if (!OperatingSystem.IsWindows())
            {
                var full = Path.GetFullPath(path);
                d = DriveInfo.GetDrives()
                    .Where(x => x.IsReady && (full == x.Name || full.StartsWith(x.Name.TrimEnd('/') + "/") || x.Name == "/"))
                    .OrderByDescending(x => x.Name.Length).FirstOrDefault() ?? d;
            }
            return d.IsReady ? new Disk(d.Name, d.TotalSize, d.AvailableFreeSpace) : null;
        }
        catch (Exception) { return null; }
    }

    private static Dictionary<string, long> Sizes(HubOptions options)
    {
        lock (Gate)
        {
            if (_sizes is { } s && DateTime.UtcNow - s.At < TimeSpan.FromMinutes(1)) return s.Sizes;
            var (blobBytes, blobFiles) = Walk(options.BlobDir);
            var map = new Dictionary<string, long>
            {
                ["blobs"] = blobBytes,
                ["blob_files"] = blobFiles,
                ["thumbs"] = Walk(Path.Combine(options.DataDir, "thumbs")).Bytes + Walk(Path.Combine(options.DataDir, "playable")).Bytes,
                ["compute"] = Walk(options.ComputeDir).Bytes,
                ["bin"] = Walk(options.ToolDir).Bytes,
            };
            _sizes = (DateTime.UtcNow, map);
            return map;
        }
    }

    internal static (long Bytes, long Files) Walk(string dir)
    {
        if (!Directory.Exists(dir)) return (0, 0);
        long bytes = 0, files = 0;
        try
        {
            foreach (var f in new DirectoryInfo(dir).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }))
            {
                bytes += f.Length;
                files++;
            }
        }
        catch (Exception) { }
        return (bytes, files);
    }

    /// <summary>backup.sh writes DataDir/backup-status.json at the end of every run (done, disk absent, failed).
    /// No file: the backup was never set up (or not run since it learnt to write it).</summary>
    public static Backup ReadBackup(HubOptions options) => WithHealth(options, WithCheck(options, ReadCopy(options)));

    private static Backup ReadCopy(HubOptions options)
    {
        var file = Path.Combine(options.DataDir, "backup-status.json");
        if (!File.Exists(file)) return new Backup("unknown", null, null, null, null, null, null, null, null, null, true);
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            var r = doc.RootElement;
            // backup.sh writes "" for a value it does not have (last_ok_at before the first good copy).
            string? S(string n) => r.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } t ? t : null;
            long? L(string n) => r.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt64() : null;
            var state = S("state") ?? "unknown";
            var at = S("at");
            var lastOk = S("last_ok_at") ?? (state == "ok" ? at : null);
            // A night missed is worth saying: the timer runs every night, a copy older than ~1.5 day means it did not.
            if (state == "ok" && DateTimeOffset.TryParse(at, out var when) && DateTimeOffset.UtcNow - when > TimeSpan.FromHours(36)) state = "late";
            int? days = null;
            var alert = true;
            if (DateTimeOffset.TryParse(lastOk, out var good))
            {
                var age = DateTimeOffset.UtcNow - good;
                days = (int)Math.Max(0, Math.Floor(age.TotalDays));
                alert = age > BackupAlertAfter;
            }
            return new Backup(state, at, lastOk, S("message"), L("bytes"), L("files"), L("disk_total"), L("disk_free"), L("seconds"), days, alert);
        }
        catch (Exception e)
        {
            return new Backup("unknown", null, null, e.Message, null, null, null, null, null, null, true);
        }
    }

    /// <summary>The monthly check of the backup disk (backup-check.sh -> DataDir/backup-check.json): the latest copy put
    /// back in a throw-away folder and compared with the live hub, every file read back. ok / problems / failed / absent
    /// (disk not plugged in that day). No file: the check never ran (or the server has the backup without it).</summary>
    private static Backup WithCheck(HubOptions options, Backup b)
    {
        var file = Path.Combine(options.DataDir, CheckFile);
        if (!File.Exists(file)) return b;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            var r = doc.RootElement;
            string? S(string n) => r.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } t ? t : null;
            return b with { CheckState = S("state") ?? "unknown", CheckAt = S("at"), CheckMessage = S("message") };
        }
        catch (Exception e)
        {
            return b with { CheckState = "failed", CheckMessage = "backup-check.json illisible : " + e.Message };
        }
    }

    public const string CheckFile = "backup-check.json";

    /// <summary>The server's own disk (DiskHealth.cs -> DataDir/disk-health.json, read as root once a day): ok /
    /// problems / unavailable, with the line the apps show. Carried with the backup's status so that the apps' daily
    /// check (GET /server/backup) sees it too. No file: never read (a server without the timer yet).</summary>
    private static Backup WithHealth(HubOptions options, Backup b)
    {
        var r = DiskHealth.Read(Path.Combine(options.DataDir, DiskHealth.FileName));
        return r is null ? b : b with { HealthState = r.State, HealthAt = r.At, HealthMessage = r.Message, HealthSummary = r.Summary() };
    }
}
