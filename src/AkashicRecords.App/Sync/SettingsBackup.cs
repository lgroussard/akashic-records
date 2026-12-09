using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AkashicRecords.Infrastructure.Configuration;

namespace AkashicRecords.App.Sync;

/// <summary>
/// This computer's settings (config.json) kept on the hub, so a reinstalled PC takes them back with « Reprendre les
/// réglages de… » (GUIDE-REPRISE risk 10). Per device: never merged into another device's settings, never sent from a
/// profile slot. Everything in config.json goes, keys included (the user's choice, 2026-12-09), except where the user
/// was in each section and the day-to-day state below: harmless to lose, and it changes all the time.
/// </summary>
public static class SettingsBackup
{
    public const string Kind = "pc";

    /// <summary>Left out: last place in each section, today's picks, what was already notified or shown.</summary>
    private static readonly HashSet<string> Skipped = new(StringComparer.Ordinal)
    {
        nameof(AppConfig.LastActiveSection), nameof(AppConfig.JournauxActiveTab), nameof(AppConfig.QuotidienActiveTab),
        nameof(AppConfig.ArtActiveTab), nameof(AppConfig.JournauxActiveItem), nameof(AppConfig.OrganisationActiveTab),
        nameof(AppConfig.OrganisationActiveProjectId), nameof(AppConfig.OrganisationActiveTransitionId),
        nameof(AppConfig.ArchivesActiveTab), nameof(AppConfig.ArchivesAlbumFilterId), nameof(AppConfig.ArchivesFavoritesOnly),
        nameof(AppConfig.ArchivesActivePhotoId), nameof(AppConfig.CollectionsActiveCategory), nameof(AppConfig.CollectionsActiveFilmId),
        nameof(AppConfig.BudgetActiveTab), nameof(AppConfig.BudgetActivePeriod), nameof(AppConfig.BudgetActivePlanId),
        nameof(AppConfig.FilmOfTheDayArtworkId), nameof(AppConfig.FilmOfTheDayFilmId), nameof(AppConfig.FilmOfTheDayAnimationId),
        nameof(AppConfig.FilmOfTheDayDate), nameof(AppConfig.RecipeOfTheWeekIds), nameof(AppConfig.RecipeOfTheWeekStart), nameof(AppConfig.RecipeWeekShift), nameof(AppConfig.MusicQueuePaths), nameof(AppConfig.MusicQueueIndex), nameof(AppConfig.MusicQueuePosition),
        nameof(AppConfig.CalendarDailyToastDate), nameof(AppConfig.ServerBackupCheckDate), nameof(AppConfig.ServerBackupCheckShown), nameof(AppConfig.ServerDiskHealthShown),
        nameof(AppConfig.CalendarNotifiedKeys),
        nameof(AppConfig.MusicQueueUnshuffledPaths),
    };

    /// <summary>What is sent: config.json without the skipped entries.</summary>
    public static JsonObject Collect(AppConfig config)
    {
        var all = JsonSerializer.SerializeToNode(config)!.AsObject();
        foreach (var key in Skipped) all.Remove(key);
        return all;
    }

    /// <summary>A short fingerprint of what would be sent, to send only after a change.</summary>
    public static string Fingerprint(JsonObject settings) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(settings.ToJsonString())))[..16];

    /// <summary>
    /// <paramref name="current"/> with the saved settings put over it: every saved entry this version knows, the skipped
    /// ones aside (so this PC keeps its own place in each section). Entries it does not know are ignored.
    /// </summary>
    public static AppConfig Apply(AppConfig current, JsonElement saved)
    {
        var merged = JsonSerializer.SerializeToNode(current)!.AsObject();
        if (saved.ValueKind != JsonValueKind.Object) return current;
        foreach (var p in saved.EnumerateObject())
            if (!Skipped.Contains(p.Name) && merged.ContainsKey(p.Name))
                merged[p.Name] = JsonNode.Parse(p.Value.GetRawText());
        return merged.Deserialize<AppConfig>() ?? current;
    }

    // Taken back settings wait in this file until the next start: the running app holds its settings in several places
    // and would write some back over them as it closes. App.OnStartup puts them over config.json first thing.
    private static string PendingPath => Path.Combine(AppContext.BaseDirectory, "config", "settings-to-take.json");

    public static void SavePending(JsonElement saved)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(PendingPath)!);
        File.WriteAllText(PendingPath, saved.GetRawText());
    }

    public static void TakePending()
    {
        try
        {
            if (!File.Exists(PendingPath)) return;
            using var doc = JsonDocument.Parse(File.ReadAllText(PendingPath));
            var config = new ConfigService();
            config.Save(Apply(config.Load(), doc.RootElement));
            File.Delete(PendingPath);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            try { File.Delete(PendingPath); } catch (IOException) { } // a broken file must not come back at every start
        }
    }
}
