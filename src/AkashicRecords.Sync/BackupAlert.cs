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
