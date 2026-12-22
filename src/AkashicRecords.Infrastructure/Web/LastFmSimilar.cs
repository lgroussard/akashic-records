using System.Net.Http;
using System.Text.Json;

namespace AkashicRecords.Infrastructure.Web;

/// <summary>
/// Similar songs from Last.fm (free API key, Réglages › Clés): track.getSimilar is built from what Last.fm listeners
/// play one after another, the closest first. When a song has too few, the similar artists' most played songs fill in
/// (artist.getSimilar + artist.getTopTracks). No preview or page: the player fetches the full song from YouTube by
/// « title artist ». Best-effort: any failure returns what was gathered (possibly nothing), and the caller falls back
/// to the iTunes/MusicBrainz chain. Same as the phone's music/LastFm.kt.
/// </summary>
public static class LastFmSimilar
{
    private const string Api = "https://ws.audioscrobbler.com/2.0/?format=json&autocorrect=1";
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };

    static LastFmSimilar() => Http.DefaultRequestHeaders.UserAgent.ParseAdd("AkashicRecords/1.0");

    public static async Task<IReadOnlyList<SimilarTrack>> GetAsync(string apiKey, string title, string? artist, int limit, CancellationToken ct = default)
    {
        var result = new List<SimilarTrack>();
        if (string.IsNullOrWhiteSpace(apiKey) || string.IsNullOrWhiteSpace(title)) return result;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string t, string a)
        {
            if (string.IsNullOrWhiteSpace(t) || string.IsNullOrWhiteSpace(a)) return;
            if (result.Count >= limit || !seen.Add(a.Trim() + "|" + t.Trim())) return;
            result.Add(new SimilarTrack(t.Trim(), a.Trim()));
        }
        try
        {
            if (!string.IsNullOrWhiteSpace(artist))
            {
                var json = await GetAsync(apiKey, $"method=track.getsimilar&artist={E(artist)}&track={E(title)}&limit={limit}", ct);
                if (json is { } doc && doc.RootElement.TryGetProperty("similartracks", out var st) && st.TryGetProperty("track", out var tracks) && tracks.ValueKind == JsonValueKind.Array)
                    foreach (var t in tracks.EnumerateArray()) Add(Str(t, "name"), ArtistName(t));
            }
            // Too few (a rare song, or no artist known): the similar artists' best known songs, a few each.
            if (result.Count < limit / 2 && !string.IsNullOrWhiteSpace(artist))
            {
                var json = await GetAsync(apiKey, $"method=artist.getsimilar&artist={E(artist)}&limit=8", ct);
                if (json is { } doc && doc.RootElement.TryGetProperty("similarartists", out var sa) && sa.TryGetProperty("artist", out var artists) && artists.ValueKind == JsonValueKind.Array)
                {
                    foreach (var a in artists.EnumerateArray().Take(8))
                    {
                        if (result.Count >= limit) break;
                        var name = Str(a, "name");
                        var top = await GetAsync(apiKey, $"method=artist.gettoptracks&artist={E(name)}&limit=3", ct);
                        if (top is { } tdoc && tdoc.RootElement.TryGetProperty("toptracks", out var tt) && tt.TryGetProperty("track", out var tops) && tops.ValueKind == JsonValueKind.Array)
                            foreach (var t in tops.EnumerateArray()) Add(Str(t, "name"), name);
                    }
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception) { /* network, bad JSON: what was gathered */ }
        return result;
    }

    /// <summary>"ok", "clé refusée" or the error, for the « Tester » button of the settings.</summary>
    public static async Task<string> TestAsync(string apiKey)
    {
        try
        {
            using var response = await Http.GetAsync($"{Api}&method=artist.getinfo&artist=Daft%20Punk&api_key={E(apiKey)}");
            var body = await response.Content.ReadAsStringAsync();
            if (response.IsSuccessStatusCode && body.Contains("\"artist\"")) return "ok";
            return body.Contains("\"error\":10") || body.Contains("\"error\":26") ? "clé refusée" : $"erreur {(int)response.StatusCode}";
        }
        catch (Exception ex) { return "erreur : " + ex.Message; }
    }

    private static async Task<JsonDocument?> GetAsync(string apiKey, string query, CancellationToken ct)
    {
        using var response = await Http.GetAsync($"{Api}&{query}&api_key={E(apiKey)}", ct);
        if (!response.IsSuccessStatusCode) return null;
        var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        return doc.RootElement.TryGetProperty("error", out _) ? null : doc;
    }

    private static string ArtistName(JsonElement t) =>
        t.TryGetProperty("artist", out var a) ? a.ValueKind == JsonValueKind.Object ? Str(a, "name") : a.GetString() ?? string.Empty : string.Empty;

    private static string Str(JsonElement e, string p) => e.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? string.Empty : string.Empty;
    private static string E(string s) => Uri.EscapeDataString(s.Trim());
}
