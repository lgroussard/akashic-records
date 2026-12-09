namespace AkashicRecords.Sync;

/// <summary>
/// The hub's nightly copy to the external disk, read by the apps (GUIDE-REPRISE.md §7, risk 15: an unplugged disk
/// warned nobody). « Dernière sauvegarde : hier à 03:12 » on the Serveur screen; past <see cref="Limit"/> without a
/// good copy (or never one) a warning line there and a notification once a day. Same rule and words as the phone
/// (android sync/BackupAlert.kt). Computed here from last_ok_at, so a hub that only has GET /server still gets the
/// line and the warning; the daily check reads GET /server/backup and stays quiet on a hub without it.
/// </summary>
public static class BackupAlert
{
    public static readonly TimeSpan Limit = TimeSpan.FromDays(2);

    public static DateTimeOffset? LastOk(HubBackupStatus b) =>
        b.LastOkAt is { Length: > 0 } s && DateTimeOffset.TryParse(s, out var t) ? t : null;

    /// <summary>« Dernière sauvegarde : hier à 03:12 », « … : jamais ».</summary>
    public static string LastLine(HubBackupStatus b, DateTime? now = null) =>
        "Dernière sauvegarde : " + (LastOk(b) is { } t ? When(t, now ?? DateTime.Now) : "jamais");

    /// <summary>The warning, or null while the last good copy is recent enough.</summary>
    public static string? Warning(HubBackupStatus b, DateTimeOffset? now = null)
    {
        var hint = b.State switch
        {
            "failed" => "(la copie échoue : voir l'écran Serveur)",
            _ => "(disque débranché ?)",
        };
        if (LastOk(b) is not { } t) return $"La sauvegarde du serveur n'a encore jamais eu lieu {hint}";
        var age = (now ?? DateTimeOffset.Now) - t;
        if (age <= Limit) return null;
        return $"La sauvegarde du serveur n'a pas eu lieu depuis {(int)Math.Floor(age.TotalDays)} jours {hint}";
    }

    /// <summary>The monthly check of the backup disk (the hub's backup-check.sh): beyond this without one, say so.</summary>
    public static readonly TimeSpan CheckLimit = TimeSpan.FromDays(40);

    /// <summary>« Vérification du disque : le 01/12 à 05:31, tout est complet », or null when the hub never ran it.</summary>
    public static string? CheckLine(HubBackupStatus b, DateTime? now = null)
    {
        if (b.CheckState is null) return null;
        var when = DateTimeOffset.TryParse(b.CheckAt, out var t) ? When(t, now ?? DateTime.Now) : "?";
        var what = b.CheckState switch
        {
            "ok" => "tout est complet et se relit",
            "absent" => "disque non branché ce jour-là",
            "problems" => "problème trouvé",
            _ => "la vérification a échoué",
        };
        return $"Vérification du disque : {when}, {what}";
    }

    /// <summary>What the monthly check found wrong, or null: a problem, a check that failed, or no check for
    /// <see cref="CheckLimit"/> (nothing while the hub never ran one: it may not have the check yet).</summary>
    public static string? CheckWarning(HubBackupStatus b, DateTimeOffset? now = null)
    {
        switch (b.CheckState)
        {
            case null: return null;
            case "problems": return "La vérification du disque de sauvegarde a trouvé un problème : " + (b.CheckMessage ?? "voir l'écran Serveur");
            case "ok" or "absent": break;
            default: return "La vérification du disque de sauvegarde a échoué (voir l'écran Serveur)";
        }
        if (!DateTimeOffset.TryParse(b.CheckAt, out var t)) return null;
        var age = (now ?? DateTimeOffset.Now) - t;
        return age > CheckLimit ? $"Le disque de sauvegarde n'a pas été vérifié depuis {(int)age.TotalDays} jours" : null;
    }

    // ---- The server's own disk (the hub's DiskHealth.cs, read as root once a day). Same rule and words as the phone.

    /// <summary>Beyond this without a reading of the server disk's health, say so (the daily timer stopped).</summary>
    public static readonly TimeSpan HealthLimit = TimeSpan.FromDays(3);

    /// <summary>« Santé : GMK 256GB : 3 % d'usure, 41 °C, … (relevé aujourd'hui à 04:47) », or null when the hub never
    /// read it (a server without the daily reading yet).</summary>
    public static string? HealthLine(HubBackupStatus b, DateTime? now = null)
    {
        if (b.HealthState is null) return null;
        var when = DateTimeOffset.TryParse(b.HealthAt, out var t) ? When(t, now ?? DateTime.Now) : "?";
        return $"Santé : {b.HealthSummary ?? "?"} (relevé {when})";
    }

    /// <summary>What is wrong with the server's own disk, or null: a problem found by the reading, a reading that
    /// could not be made, or none for <see cref="HealthLimit"/> (nothing while the hub never made one).</summary>
    public static string? HealthWarning(HubBackupStatus b, DateTimeOffset? now = null)
    {
        switch (b.HealthState)
        {
            case null: return null;
            case "problems": return "Le disque du serveur montre un problème : " + (b.HealthMessage ?? "voir l'écran Serveur");
            case "ok": break;
            default: return "La santé du disque du serveur n'a pas pu être lue" + (b.HealthMessage is { } m ? $" ({m})" : "");
        }
        if (!DateTimeOffset.TryParse(b.HealthAt, out var t)) return null;
        var age = (now ?? DateTimeOffset.Now) - t;
        return age > HealthLimit ? $"La santé du disque du serveur n'a pas été relevée depuis {(int)age.TotalDays} jours" : null;
    }

    /// <summary>"à l'instant", "il y a 5 min", "aujourd'hui à 03:12", "hier à 03:12", "le 24/11 à 03:30".</summary>
    public static string When(DateTimeOffset t, DateTime now)
    {
        var local = t.ToLocalTime().DateTime;
        var ago = now - local;
        if (ago < TimeSpan.FromMinutes(1)) return "à l'instant";
        if (ago < TimeSpan.FromHours(1)) return $"il y a {(int)ago.TotalMinutes} min";
        if (local.Date == now.Date) return $"aujourd'hui à {local:HH:mm}";
        if (local.Date == now.Date.AddDays(-1)) return $"hier à {local:HH:mm}";
        return $"le {local:dd/MM} à {local:HH:mm}";
    }
}
