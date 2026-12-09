using System.Diagnostics;
using System.Text.Json;

namespace AkashicRecords.Hub;

/// <summary>
/// The health of the server's own disk, the one that holds the system and the hub's data (GUIDE-REPRISE.md §4.1).
/// The backup disk is checked every month (backup-check.sh), but nothing watched the internal SSD: smartd runs on
/// Ubuntu, but it reports to a root mailbox nobody reads. Reading a disk's SMART data needs root, and the hub runs
/// under a restricted account, so the reading is done apart, by this same program, as root:
///   AkashicRecords.Hub disk-health /var/lib/akashic-hub/disk-health.json
/// run once a day by akashic-disk-health.timer (and at boot). It finds the disk that holds "/", asks smartctl
/// (smartmontools, JSON output), compares with its previous reading, and writes the verdict; the hub only reads it
/// (ServerStatus.ReadBackup) and the apps show it on the Serveur screen and warn once per problem (BackupAlert).
/// Read-only: nothing on the disk is ever changed.
///
/// A problem: the disk declares itself failing; an NVMe critical warning; worn out (less than 10 % of its life left);
/// sectors waiting to be reallocated or unreadable; more reallocated sectors, uncorrectable errors or media errors
/// than at the previous reading; or too hot (70 °C or more).
/// </summary>
public static class DiskHealth
{
    public const string FileName = "disk-health.json";

    public sealed record Reading(
        string State, string At, string? Device, string? Model, bool? Passed, int? Temperature, long? PowerOnHours,
        int? LifeLeft, long? Reallocated, long? Pending, long? Uncorrectable, long? MediaErrors, List<string> Problems, string? Message,
        List<string>? Growth = null, string? GrewAt = null)
    {
        /// <summary>« GMK 256GB : 3 % d'usure, 41 °C, 1 522 h de marche, 0 secteur remplacé » — the line the apps show.</summary>
        public string Summary()
        {
            if (State == "unavailable") return Message ?? "santé du disque illisible";
            var parts = new List<string>();
            if (LifeLeft is { } life) parts.Add($"{100 - life} % d'usure");
            if (Temperature is { } t) parts.Add($"{t} °C");
            if (PowerOnHours is { } h) parts.Add(h.ToString("#,0", new System.Globalization.NumberFormatInfo { NumberGroupSeparator = " " }) + " h de marche");
            if (Reallocated is { } r) parts.Add(r <= 1 ? $"{r} secteur remplacé" : $"{r} secteurs remplacés");
            if (MediaErrors is { } m && m > 0) parts.Add($"{m} erreurs de lecture");
            var head = Model ?? Device ?? "disque";
            return parts.Count > 0 ? $"{head} : {string.Join(", ", parts)}" : head;
        }
    }

    // ------------------------------------------------------------------ reading (run as root)

    public static int Run(string output)
    {
        var previous = Read(output);
        Reading reading;
        try
        {
            var device = SystemDisk();
            if (device is null) reading = Unavailable("disque du système introuvable");
            else
            {
                var json = Smartctl(device, out var error);
                reading = json is null ? Unavailable(error ?? "smartctl ne répond pas (paquet smartmontools ?)") : Evaluate(json, previous, device);
            }
        }
        catch (Exception e)
        {
            reading = Unavailable(e.Message);
        }
        // A reading that failed keeps the last counters, so the next good one still compares with them.
        if (reading.State == "unavailable" && previous is not null)
            reading = reading with
            {
                Reallocated = previous.Reallocated, Uncorrectable = previous.Uncorrectable, MediaErrors = previous.MediaErrors,
                Growth = previous.Growth, GrewAt = previous.GrewAt,
            };
        Write(output, reading);
        Console.WriteLine($"{reading.State} : {reading.Summary()}{(reading.Problems.Count > 0 ? " — " + string.Join(" ; ", reading.Problems) : "")}");
        return 0;
    }

    private static Reading Unavailable(string why) =>
        new("unavailable", DateTime.UtcNow.ToString("O"), null, null, null, null, null, null, null, null, null, null, new(), why);

    /// <summary>The whole disk under "/": /dev/sda for /dev/sda2, /dev/nvme0n1 for /dev/nvme0n1p2 (lsblk knows).</summary>
    private static string? SystemDisk()
    {
        var source = Command("findmnt", "-no", "SOURCE", "/")?.Trim();
        if (string.IsNullOrEmpty(source) || !source.StartsWith("/dev/")) return null;
        var parent = Command("lsblk", "-no", "PKNAME", source)?.Trim().Split('\n')[0].Trim();
        return string.IsNullOrEmpty(parent) ? source : "/dev/" + parent;
    }

    private static JsonDocument? Smartctl(string device, out string? error)
    {
        error = null;
        // smartctl's exit code is a bit mask (some bits only say "the log has old errors"): the JSON is what counts.
        var text = Command("smartctl", "-j", "-H", "-i", "-A", device);
        if (string.IsNullOrWhiteSpace(text)) { error = "smartctl absent ou muet (sudo apt install smartmontools)"; return null; }
        var doc = JsonDocument.Parse(text);
        if (!doc.RootElement.TryGetProperty("smart_status", out _) && !doc.RootElement.TryGetProperty("ata_smart_attributes", out _)
            && !doc.RootElement.TryGetProperty("nvme_smart_health_information_log", out _))
        {
            error = "ce disque ne donne pas de santé SMART" + Messages(doc.RootElement);
            return null;
        }
        return doc;
    }

    private static string Messages(JsonElement root) =>
        root.TryGetProperty("smartctl", out var s) && s.TryGetProperty("messages", out var m) && m.ValueKind == JsonValueKind.Array && m.GetArrayLength() > 0
            ? " (" + string.Join(" ; ", m.EnumerateArray().Select(x => x.TryGetProperty("string", out var t) ? t.GetString() : null).Where(x => x is not null)) + ")"
            : "";

    private static string? Command(string file, params string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo(file) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi)!;
            var output = p.StandardOutput.ReadToEnd();
            p.WaitForExit(60_000);
            return output;
        }
        catch (Exception) { return null; }
    }

    // ------------------------------------------------------------------ the verdict (pure: tested by Hub.SmokeTest)

    /// <summary>smartctl's JSON (-j -H -i -A) and the previous reading -> this reading, with what is wrong.</summary>
    public static Reading Evaluate(JsonDocument smart, Reading? previous, string? device = null, DateTime? now = null)
    {
        var r = smart.RootElement;
        string? model = r.TryGetProperty("model_name", out var mn) ? mn.GetString()?.Trim() : null;
        bool? passed = r.TryGetProperty("smart_status", out var ss) && ss.TryGetProperty("passed", out var p) && p.ValueKind is JsonValueKind.True or JsonValueKind.False ? p.GetBoolean() : null;
        int? temp = r.TryGetProperty("temperature", out var te) && te.TryGetProperty("current", out var tc) && tc.TryGetInt32(out var t) ? t : null;
        long? hours = r.TryGetProperty("power_on_time", out var po) && po.TryGetProperty("hours", out var ph) && ph.TryGetInt64(out var h) ? h : null;
        int? life = null;
        long? reallocated = null, pending = null, uncorrectable = null, media = null;
        int? critical = null;

        // SATA: the attribute table. Raw values for the counters; the normalised value (100 = new) for the wear.
        if (r.TryGetProperty("ata_smart_attributes", out var ata) && ata.TryGetProperty("table", out var table))
        {
            foreach (var a in table.EnumerateArray())
            {
                var id = a.TryGetProperty("id", out var i) ? i.GetInt32() : 0;
                long? raw = a.TryGetProperty("raw", out var rw) && rw.TryGetProperty("value", out var rv) && rv.TryGetInt64(out var rl) ? rl : null;
                int? value = a.TryGetProperty("value", out var v) && v.TryGetInt32(out var vi) ? vi : null;
                switch (id)
                {
                    case 5: reallocated = raw; break;
                    case 197: pending = raw; break;
                    case 187 or 198: uncorrectable = (uncorrectable ?? 0) + (raw ?? 0); break;
                    // Remaining life, by maker: SSD_Life_Left, Media_Wearout_Indicator, Remaining_Lifetime_Perc,
                    // Percent_Lifetime_Remain, Wear_Leveling_Count. The lowest one is taken.
                    case 231 or 233 or 169 or 202 or 177:
                        if (value is > 0 and <= 100) life = Math.Min(life ?? 100, value.Value);
                        break;
                }
            }
        }
        // NVMe: the health log.
        if (r.TryGetProperty("nvme_smart_health_information_log", out var nv))
        {
            if (nv.TryGetProperty("percentage_used", out var pu) && pu.TryGetInt32(out var used)) life = Math.Max(0, 100 - used);
            if (nv.TryGetProperty("media_errors", out var me) && me.TryGetInt64(out var mev)) media = mev;
            if (nv.TryGetProperty("critical_warning", out var cw) && cw.TryGetInt32(out var cwv)) critical = cwv;
            if (temp is null && nv.TryGetProperty("temperature", out var nt) && nt.TryGetInt32(out var ntv)) temp = ntv;
            if (hours is null && nv.TryGetProperty("power_on_hours", out var nh) && nh.TryGetInt64(out var nhv)) hours = nhv;
        }

        var problems = new List<string>();
        if (passed == false) problems.Add("le disque se déclare en panne (SMART) : le remplacer");
        if (critical is > 0) problems.Add($"le disque signale un avertissement critique (code {critical})");
        if (life is < 10) problems.Add($"le disque est presque usé ({life} % de vie restante)");
        if (pending is > 0) problems.Add($"{pending} secteur(s) illisible(s) en attente");
        // A counter that grew stays a problem for GrowthKept (its reading may fall on a day no app asked), then the
        // new count is the normal one.
        var at = now ?? DateTime.UtcNow;
        var growth = new List<string>();
        bool Grew(long? n, long? before) => n is { } a && before is { } b && a > b;
        if (Grew(reallocated, previous?.Reallocated)) growth.Add($"secteurs remplacés : {reallocated} (contre {previous!.Reallocated} au relevé précédent)");
        if (Grew(uncorrectable, previous?.Uncorrectable)) growth.Add($"erreurs non corrigées : {uncorrectable} (contre {previous!.Uncorrectable})");
        if (Grew(media, previous?.MediaErrors)) growth.Add($"erreurs de lecture : {media} (contre {previous!.MediaErrors})");
        string? grewAt = null;
        if (growth.Count > 0) grewAt = at.ToString("O");
        else if (previous?.Growth is { Count: > 0 } kept && DateTime.TryParse(previous.GrewAt, null, System.Globalization.DateTimeStyles.RoundtripKind, out var since)
                 && at - since.ToUniversalTime() < GrowthKept)
        {
            growth = kept;
            grewAt = previous.GrewAt;
        }
        problems.AddRange(growth);
        if (temp is >= 70) problems.Add($"le disque chauffe : {temp} °C");

        return new Reading(problems.Count > 0 ? "problems" : "ok", at.ToString("O"), device, model, passed, temp, hours,
            life, reallocated, pending, uncorrectable, media, problems, problems.Count > 0 ? string.Join(" ; ", problems) : null,
            growth.Count > 0 ? growth : null, grewAt);
    }

    /// <summary>How long a counter that grew (sectors replaced, errors) stays a problem after the reading that saw it.</summary>
    public static readonly TimeSpan GrowthKept = TimeSpan.FromDays(7);

    // ------------------------------------------------------------------ the file

    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower, WriteIndented = true };

    public static Reading? Read(string file)
    {
        try { return File.Exists(file) ? JsonSerializer.Deserialize<Reading>(File.ReadAllText(file), Json) : null; }
        catch (Exception) { return null; }
    }

    private static void Write(string output, Reading reading)
    {
        var tmp = output + ".part";
        File.WriteAllText(tmp, JsonSerializer.Serialize(reading, Json));
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(tmp, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
        File.Move(tmp, output, overwrite: true);
    }
}
