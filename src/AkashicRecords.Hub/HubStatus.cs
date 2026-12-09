using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

namespace AkashicRecords.Hub;

/// <summary>
/// `AkashicRecords.Hub status`: the hub's health on one screen, for whoever is at the mini-PC (GUIDE-REPRISE.md §5, §8).
/// Whether the service answers (and which version), this program's version, the data folder's size and the free disk,
/// the last good copy to the external disk, the bookings mailbox's last problem, yt-dlp's version, the paired devices
/// and when each was last seen. Reads only; run it with the service's rights (sudo -u akashic).
/// Exit code: 0 all good, 1 something needs a look (service silent, backup too old).
/// </summary>
public static class HubStatus
{
    public static async Task<int> RunAsync(HubOptions options, TextWriter output)
    {
        var worry = false;
        void Line(string label, string text) => output.WriteLine($"{label,-12} : {text}");
        void More(string text) => output.WriteLine($"{"",-12}   {text}");

        output.WriteLine($"Akashic hub - etat au {DateTime.Now:yyyy-MM-dd HH:mm}");

        // The running service, from its /health (open, no token needed).
        var url = HealthUrl(options);
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            using var doc = JsonDocument.Parse(await http.GetStringAsync(url));
            var r = doc.RootElement;
            var version = r.TryGetProperty("version", out var v) ? v.GetString() : "?";
            var head = r.TryGetProperty("head_seq", out var h) ? h.GetInt64() : 0;
            Line("Service", $"en service, version {version}, head_seq {head} ({url})");
        }
        catch (Exception e)
        {
            worry = true;
            Line("Service", $"NE REPOND PAS sur {url} ({e.GetType().Name}). Voir : systemctl status akashic-hub ; journalctl -u akashic-hub -n 50");
        }
        Line("Programme", $"version {HubApp.Version} ({AppContext.BaseDirectory.TrimEnd('/', '\\')})");

        // Room: the data folder and the disk it is on.
        var (bytes, files) = ServerStatus.Walk(options.DataDir);
        Line("Donnees", $"{options.DataDir} : {Size(bytes)} ({files} fichiers)");
        if (ServerStatus.DiskOf(options.DataDir) is { } disk)
        {
            Line("Disque", $"{Size(disk.Free)} libres sur {Size(disk.Total)} ({disk.Path})");
            if (disk.Free < disk.Total / 10) { worry = true; More("ATTENTION : moins de 10 % de place libre."); }
        }
        else Line("Disque", "taille inconnue");

        // The nightly copy to the external disk (backup.sh -> backup-status.json).
        var b = ServerStatus.ReadBackup(options);
        // The server disk's own health (DiskHealth.cs -> disk-health.json, read as root once a day).
        if (b.HealthState is null) More("sante du disque : jamais relevee (sudo systemctl start akashic-disk-health.service)");
        else
        {
            var hw = DateTimeOffset.TryParse(b.HealthAt, out var h) ? When(h) : "?";
            More($"sante du disque {hw} : {b.HealthSummary}");
            if (b.HealthState != "ok") { worry = true; More("ATTENTION : " + (b.HealthMessage ?? "sante du disque illisible")); }
        }
        Line("Sauvegarde", b.LastOkAt is { } ok && DateTimeOffset.TryParse(ok, out var okAt)
            ? $"derniere bonne copie {When(okAt)}"
            : "aucune bonne copie connue");
        if (b.At is { } at && DateTimeOffset.TryParse(at, out var atAt))
            More($"dernier passage {When(atAt)} : {StateText(b.State)}" + (string.IsNullOrEmpty(b.Message) ? "" : $" ({b.Message})"));
        else if (b.State == "unknown") More("backup-status.json absent : sauvegarde jamais lancee (sudo bash setup-backup.sh)");
        if (b.Alert)
        {
            worry = true;
            More(b.Days is { } d
                ? $"ATTENTION : pas de sauvegarde depuis {d} jours (disque debranche ?). systemctl status akashic-backup.service"
                : "ATTENTION : aucune sauvegarde n'a jamais reussi (disque debranche ?).");
        }
        // The monthly check of that disk (backup-check.sh -> backup-check.json).
        if (b.CheckState is null) More("verification du disque : jamais faite (sudo systemctl start akashic-backup-check.service)");
        else
        {
            var when = DateTimeOffset.TryParse(b.CheckAt, out var c) ? When(c) : "?";
            More($"verification du disque {when} : {b.CheckState}" + (string.IsNullOrEmpty(b.CheckMessage) ? "" : $" ({b.CheckMessage})"));
            if (b.CheckState is "problems" or "failed")
            {
                worry = true;
                More("ATTENTION : la verification du disque de sauvegarde a trouve un probleme. sudo cat " + Path.Combine(options.DataDir, "backup-check.txt"));
            }
        }

        // The bookings mailbox (MailWorker): set or not, its last problem.
        var mailSet = File.Exists(MailWorker.SettingsPath(options));
        var mailState = Path.Combine(options.DataDir, "mail-state.json");
        string? lastCheck = null, lastProblem = null;
        try
        {
            if (File.Exists(mailState))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(mailState));
                if (doc.RootElement.TryGetProperty("LastCheck", out var c) && c.ValueKind == JsonValueKind.String) lastCheck = c.GetString();
                if (doc.RootElement.TryGetProperty("LastProblem", out var p) && p.ValueKind == JsonValueKind.String) lastProblem = p.GetString();
            }
        }
        catch (Exception e) { lastProblem = "mail-state.json illisible : " + e.Message; }
        if (!mailSet) Line("Boite mail", "non configuree (AkashicRecords.Hub mail)");
        else
        {
            Line("Boite mail", (lastCheck is null ? "pas encore lue" : $"lue le {lastCheck.Replace('T', ' ')}")
                               + (string.IsNullOrEmpty(lastProblem) ? ", aucun probleme" : ""));
            if (!string.IsNullOrEmpty(lastProblem)) More($"DernierProbleme (LastProblem) : {lastProblem}");
        }

        // yt-dlp: the configured one, or the hub's own copy (fetched at the first download).
        var tool = options.YtDlp.Length > 0 ? options.YtDlp
            : Path.Combine(options.ToolDir, OperatingSystem.IsWindows() ? "yt-dlp.exe" : "yt-dlp");
        if (!options.Downloads) Line("yt-dlp", "telechargements desactives (Downloads = false)");
        else if (!File.Exists(tool)) Line("yt-dlp", $"absent ({tool}) : recupere au premier telechargement");
        else Line("yt-dlp", (ToolVersion(tool) is { } tv ? $"version {tv}" : "ne demarre pas") + $" ({tool})");

        // Paired devices, with their last contact and last change.
        var store = new HubStore(options.DatabasePath); // same SQLite file as the running server
        {
            var devices = store.DeviceActivities();
            var active = devices.Where(d => !d.Revoked).ToList();
            Line("Appareils", $"{active.Count} relies" + (devices.Count > active.Count ? $", {devices.Count - active.Count} revoque(s)" : ""));
            foreach (var d in active)
            {
                var name = d.DeviceId == HubStore.HubDevice ? "(le hub lui-meme)" : d.Name;
                var seen = d.DeviceId == HubStore.HubDevice ? "" : d.LastSeenAt is { } s && DateTimeOffset.TryParse(s, out var sAt) ? $"vu {When(sAt)}" : "jamais vu";
                var change = d.LastChangeAt is { } c && DateTimeOffset.TryParse(c, out var cAt) ? $"derniere modif {When(cAt)}" : "aucune modif";
                More($"{name,-24} {string.Join(", ", new[] { seen, change }.Where(x => x.Length > 0))}  [{d.DeviceId}]");
            }
        }

        output.WriteLine(worry ? "=> A regarder : voir les lignes ATTENTION / NE REPOND PAS ci-dessus." : "=> Tout va bien.");
        return worry ? 1 : 0;
    }

    /// <summary>Where the service answers on this machine: its address, "all interfaces" read as the loopback.</summary>
    internal static string HealthUrl(HubOptions options) =>
        options.EffectiveUrl.Replace("://0.0.0.0", "://127.0.0.1").Replace("://[::]", "://[::1]").Replace("://*", "://127.0.0.1").TrimEnd('/') + "/health";

    private static string? ToolVersion(string tool)
    {
        try
        {
            var psi = new ProcessStartInfo(tool) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
            psi.ArgumentList.Add("--version");
            using var p = Process.Start(psi);
            if (p is null) return null;
            var output = p.StandardOutput.ReadToEndAsync();
            if (!p.WaitForExit(15_000)) { try { p.Kill(true); } catch { } return null; }
            return p.ExitCode == 0 ? output.Result.Trim() : null;
        }
        catch (Exception) { return null; }
    }

    private static string StateText(string state) => state switch
    {
        "ok" => "reussi",
        "late" => "reussi, mais il y a plus d'un jour et demi",
        "absent" => "disque de sauvegarde non branche",
        "failed" => "ECHEC",
        _ => "inconnu",
    };

    private static string When(DateTimeOffset t)
    {
        var age = DateTimeOffset.Now - t;
        var ago = age.TotalMinutes < 1 ? "a l'instant"
            : age.TotalHours < 1 ? $"il y a {(int)age.TotalMinutes} min"
            : age.TotalDays < 1 ? $"il y a {(int)age.TotalHours} h"
            : $"il y a {(int)age.TotalDays} j";
        return $"le {t.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)} ({ago})";
    }

    internal static string Size(long bytes) => bytes switch
    {
        >= 1L << 40 => (bytes / (double)(1L << 40)).ToString("0.0", CultureInfo.InvariantCulture) + " To",
        >= 1L << 30 => (bytes / (double)(1L << 30)).ToString("0.0", CultureInfo.InvariantCulture) + " Go",
        >= 1L << 20 => (bytes >> 20) + " Mo",
        _ => (bytes >> 10) + " Ko",
    };
}
