using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AkashicRecords.Infrastructure.Web;

// One recommended track for the "similar tracks" list.
// PageUrl   = the Apple Music page (what yt-dlp resolves to a full file).
// PreviewUrl= iTunes 30 s clip, for a quick listen of a non-local title.
// Album     = the iTunes album name, when known (search hits: it names the download folder).
// Artwork   = small iTunes cover URL (search results only).
public sealed record SimilarTrack(
    string Title, string Artist, string? PageUrl = null, string? PreviewUrl = null, string? Album = null,
    string? Artwork = null);

// "Similar tracks" lookup, no API key and no account needed (works on a virgin machine).
// Category-first, like the real Spotify algo:
//   * iTunes / Apple Music Search  -> the seed + its album neighbours (30 s preview + page URL).
//   * MusicBrainz                  -> the seed's CATEGORY (genre name), then recordings of that
//     category: first the same artist's other releases, then other artists of the same genre
//     (same sound, different acts). Each pair is enriched back through iTunes for page/preview.
//
// Everything is best-effort: any miss simply returns what was gathered so far (possibly empty),
// so the player never blocks on a flaky/slow source.
public sealed class MusicRecommendationService
{
    private const int MaxResults = 10;
    // Full-length cap for the list: beyond this the "song" is a compilation/set,
    // not the single the feature is meant to propose.
    private const int MaxDurationMillis = 15 * 60 * 1000;

    private static readonly HttpClient Http = CreateClient();
    private static readonly object LogLock = new();

    private static HttpClient CreateClient() =>
        new(new HttpClientHandler { AllowAutoRedirect = true })
        {
            Timeout = TimeSpan.FromSeconds(15)
        };

    // MusicBrainz answers 403 without an explicit User-Agent; iTunes tolerates one anyway.
    static MusicRecommendationService()
    {
        Http.DefaultRequestHeaders.UserAgent.ParseAdd("AkashicRecords/1.0 (similar-tracks lookup)");
    }

    private static void Log(string reason)
    {
        if (Configuration.AppPaths.InSlot) return; // a profile slot leaves no log outside its folder
        try
        {
            var folder = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "AkashicRecords");
            Directory.CreateDirectory(folder);
            lock (LogLock)
            {
                File.AppendAllText(Path.Combine(folder, "music-recommend.log"),
                    $"{DateTime.Now:O} {reason}\n");
            }
        }
        catch
        {
            // Logging must never throw.
        }
    }

    // Combined list of neighbours for a title (artist helps disambiguate). Best-effort.
    // Lists already built, per seed: a title heard again (or the panel refreshed) costs no request. Shared by every
    // instance (the player creates its own service).
    private static readonly Dictionary<string, IReadOnlyList<SimilarTrack>> SimilarCache = new();

    public async Task<IReadOnlyList<SimilarTrack>> GetSimilarAsync(
        string title, string? artist, int limit = MaxResults, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(title)) return Array.Empty<SimilarTrack>();
        // A downloaded song is named after its YouTube video ("Daft Punk - Get Lucky (Official Audio) ft. Pharrell…", artist =
        // the channel): searched as is, iTunes and MusicBrainz matched other songs, so its suggestions drifted away from it.
        // The seed is brought back to the plain title + artist a suggestion carries (SeedOf).
        (title, artist) = SeedOf(title, artist);
        var key = $"{title.ToLowerInvariant()}|{artist?.ToLowerInvariant()}|{limit}";
        lock (SimilarCache)
            if (SimilarCache.TryGetValue(key, out var cached)) return cached;
        // A list cut short by the iTunes limit is not kept, so the next try can complete it.
        var refusalsBefore = ItunesGate.RefusalCount;
        var list = await GetSimilarUncachedAsync(title, artist, limit, ct);
        if (list.Count > 0 && ItunesGate.RefusalCount == refusalsBefore)
            lock (SimilarCache)
            {
                if (SimilarCache.Count >= 60) SimilarCache.Remove(SimilarCache.Keys.First());
                SimilarCache[key] = list;
            }
        return list;
    }

    private async Task<IReadOnlyList<SimilarTrack>> GetSimilarUncachedAsync(
        string title, string? artist, int limit, CancellationToken ct)
    {
        if (!System.Net.NetworkInformation.NetworkInterface.GetIsNetworkAvailable())
            return Array.Empty<SimilarTrack>();

        var clean = title;
        var query = string.IsNullOrWhiteSpace(artist) ? clean : $"{clean} {artist.Trim()}";
        var result = new List<SimilarTrack>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            // --- iTunes: seed + a couple of album neighbours (rich: preview + page) --------
            var hits = await ItunesSearchAsync(query, 3, ct);
            string? itunesGenre = null;
            if (hits.Count > 0)
            {
                var seed = hits[0];
                itunesGenre = seed.Genre;
                Add(result, seen, seed.Title, seed.Artist, seed.Page, seed.Preview, seed.DurationMillis);
                var album = seed.CollectionId is { } cid
                    ? await ItunesLookupAlbumAsync(cid, Math.Max(1, limit / 2 - 1), ct)
                    : [];
                // Close artists (ListenBrainz: what its listeners play together), one song each, alternating with the
                // album's: without them a run stayed on the starting artist (MusicBrainz, the other source of other
                // artists, is often too busy to answer).
                var others = await SimilarArtistSongsAsync(artist ?? seed.Artist, limit - 1 - album.Count, ct);
                for (var i = 0; i < Math.Max(album.Count, others.Count); i++)
                {
                    if (i < album.Count) Add(result, seen, album[i].Item1, album[i].Item2, album[i].Item3, album[i].Item4, album[i].Item5);
                    if (i < others.Count) Add(result, seen, others[i].Title, others[i].Artist, others[i].Page, others[i].Preview, others[i].DurationMillis);
                }
            }

            // --- Category-based neighbours: MusicBrainz genre first, iTunes as fallback ----
            // (MusicBrainz recordings often carry no genre at all; iTunes always answers.)
            // Fielded query when the artist is known: a loose one often landed on a namesake recording (another genre).
            var mbQuery = string.IsNullOrWhiteSpace(artist) ? clean : $"recording:\"{MbEscape(clean)}\" AND artist:\"{MbEscape(artist)}\"";
            var mbGenre = await MusicBrainzGenreAsync(mbQuery, ct)
                ?? (mbQuery != query ? await MusicBrainzGenreAsync(query, ct) : null);
            var genre = mbGenre ?? itunesGenre;
            if (!string.IsNullOrWhiteSpace(genre))
            {
                // Same artist, other releases sharing the category...
                if (!string.IsNullOrWhiteSpace(artist) && result.Count < limit)
                {
                    foreach (var t in await MusicBrainzSearchAsync(
                        $"genre:\"{genre}\" AND artist:\"{artist!.Trim()}\"", limit - result.Count, ct))
                        await AddEnrichedAsync(result, seen, t.Item1, t.Item2, ct);
                }
                // ...then other artists of the category: same sound, different acts. Not with the iTunes genre alone:
                // it is as broad as "Pop", and any pop recording came up (Thomas Fersen -> chart hits).
                if (mbGenre is not null && result.Count < limit)
                {
                    foreach (var t in await MusicBrainzSearchAsync(
                        $"genre:\"{genre}\"", limit - result.Count + 2, ct))
                    {
                        if (result.Count >= limit) break;
                        await AddEnrichedAsync(result, seen, t.Item1, t.Item2, ct);
                    }
                }
            }

            // No more "fill with an iTunes search for the genre name": it searched the word as text ("Pop" -> NAYEON
            // "POP!" and the charts), nothing alike. A shorter list is better than unrelated songs.
            return result;
        }
        catch (OperationCanceledException)
        {
            return result;
        }
        catch (HttpRequestException ex)
        {
            Log($"network: {ex.GetType().Name}: {ex.Message}");
            return result;
        }
        catch (Exception ex)
        {
            Log($"{ex.GetType().Name}: {ex.Message}");
            return result;
        }
    }

    // Adds a title once (dedup by normalized title), up to the limit. Rows without a 30 s
    // clip are dropped (nothing to hear on ▶), as are entries longer than 15 minutes
    // (compilation sets, not single tracks).
    private static void Add(
        List<SimilarTrack> list, HashSet<string> seen,
        string title, string artist, string? page, string? preview, int? durationMillis = null)
    {
        if (list.Count >= MaxResults) return;
        if (string.IsNullOrWhiteSpace(title)) return;
        if (string.IsNullOrWhiteSpace(preview)) return;
        if (durationMillis is > MaxDurationMillis) return;
        if (!seen.Add(Normalized(title))) return;
        list.Add(new SimilarTrack(title, artist ?? string.Empty, page, preview));
    }

    // Up to `cap` iTunes search hits (title/artist/page/preview + album id). Several hits with
    // the same title but different artists give the cross-artist diversity of the real algo.
    private static async Task<List<(string Title, string Artist, string? Page, string? Preview, int? CollectionId, string? Genre, int? DurationMillis)>>
        ItunesSearchAsync(string query, int cap, CancellationToken ct)
    {
        var list = new List<(string Title, string Artist, string? Page, string? Preview, int? CollectionId, string? Genre, int? DurationMillis)>();
        var url = "https://itunes.apple.com/search?term=" + Uri.EscapeDataString(query) +
                  "&entity=song&limit=" + cap;
        var json = await GetStringAsync(url, ct);
        if (json is null) return list;

        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("results", out var results) ||
            results.ValueKind != JsonValueKind.Array)
            return list;

        foreach (var r in results.EnumerateArray())
        {
            var name = Str(r, "trackName");
            if (string.IsNullOrWhiteSpace(name)) continue;
            list.Add((name!, Str(r, "artistName") ?? string.Empty, Str(r, "trackViewUrl"),
                      Str(r, "previewUrl"), Int(r, "collectionId"), Str(r, "primaryGenreName"),
                      Int(r, "trackTimeMillis")));
            if (list.Count >= cap) break;
        }
        return list;
    }

    // All songs of one album (collection), for the album-neighbour block.
    private static async Task<List<(string, string, string?, string?, int?)>> ItunesLookupAlbumAsync(
        int collectionId, int limit, CancellationToken ct)
    {
        var list = new List<(string, string, string?, string?, int?)>();
        var url = "https://itunes.apple.com/lookup?id=" + collectionId + "&entity=song&limit=" + limit;
        var json = await GetStringAsync(url, ct);
        if (json is null) return list;

        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("results", out var results) ||
            results.ValueKind != JsonValueKind.Array)
            return list;

        foreach (var r in results.EnumerateArray())
        {
            var name = Str(r, "trackName");
            if (string.IsNullOrWhiteSpace(name)) continue;
            list.Add((name!, Str(r, "artistName") ?? string.Empty, Str(r, "trackViewUrl"), Str(r, "previewUrl"),
                      Int(r, "trackTimeMillis")));
            if (list.Count >= limit) break;
        }
        return list;
    }

    // ListenBrainz similar artists (no key; built from its listeners' sessions). The labs endpoint wants the algorithm
    // named; this one is the default of its own page.
    private const string ListenBrainzSimilar =
        "https://labs.api.listenbrainz.org/similar-artists/json?algorithm=session_based_days_7500_session_300_contribution_5_threshold_10_limit_100_filter_True_skip_30&artist_mbids=";

    // Artist name -> its MusicBrainz state: ListenBrainz needs the id. A found id is kept for good
    // (data/musicbrainz-artists.tsv: name, id, MusicBrainz name), so MusicBrainz is asked once per artist, ever.
    // A busy or failed answer is kept only for the session, so a later song tries again.
    private static readonly Dictionary<string, ArtistLink> ArtistMbids = new(StringComparer.OrdinalIgnoreCase);
    private static bool _idsLoaded;

    private static string IdsFile => Path.Combine(AkashicRecords.Infrastructure.Configuration.AppPaths.Base, "data", "musicbrainz-artists.tsv");

    // Under lock (ArtistMbids).
    private static void LoadIds()
    {
        if (_idsLoaded) return;
        _idsLoaded = true;
        try
        {
            if (!File.Exists(IdsFile)) return;
            foreach (var line in File.ReadAllLines(IdsFile))
            {
                var p = line.Split('\t');
                if (p.Length >= 2 && p[0].Length > 0 && p[1].Length > 0)
                    ArtistMbids[p[0]] = new ArtistLink(LinkState.Found, p[1], p.Length > 2 && p[2].Length > 0 ? p[2] : null);
            }
        }
        catch (IOException) { }
    }

    // Under lock (ArtistMbids).
    private static void SaveIds()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(IdsFile)!);
            File.WriteAllLines(IdsFile, ArtistMbids
                .Where(e => e.Value.State == LinkState.Found && e.Value.Id is not null)
                .Select(e => $"{e.Key}\t{e.Value.Id}\t{e.Value.Name}"));
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>Where an artist stands on MusicBrainz (shown under « Similaires », with « Chercher » to look again).</summary>
    public enum LinkState { NotTried, Found, NotFound, NoAnswer }
    public sealed record ArtistLink(LinkState State, string? Id = null, string? Name = null);

    public static ArtistLink GetArtistLink(string artist)
    {
        lock (ArtistMbids)
        {
            LoadIds();
            return ArtistMbids.TryGetValue(artist.Trim(), out var link) ? link : new ArtistLink(LinkState.NotTried);
        }
    }

    /// <summary>The artist's MusicBrainz id. forced (« Chercher »): asked again even if known, three rounds, the best
    /// match taken even when MusicBrainz is unsure (its name is shown, so a wrong one can be seen), and the lists built
    /// without it dropped. Same as the phone's Recommendations.findArtist.</summary>
    public static async Task<ArtistLink> FindArtistAsync(string artist, bool forced = false, CancellationToken ct = default)
    {
        artist = artist.Trim();
        if (!forced)
            lock (ArtistMbids)
            {
                LoadIds();
                if (ArtistMbids.TryGetValue(artist, out var known) && known.State is LinkState.Found or LinkState.NotFound) return known;
            }
        string? json = null;
        for (var round = 0; round < (forced ? 3 : 1) && json is null; round++)
            json = await GetStringAsync(
                "https://musicbrainz.org/ws/2/artist?query=" + Uri.EscapeDataString($"artist:\"{MbEscape(artist)}\"") + "&limit=1&fmt=json", ct);
        var link = new ArtistLink(LinkState.NoAnswer);
        if (json is not null)
        {
            link = new ArtistLink(LinkState.NotFound);
            try
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("artists", out var artists) && artists.ValueKind == JsonValueKind.Array
                    && artists.GetArrayLength() > 0 && Int(artists[0], "score") >= (forced ? 50 : 90))
                    link = new ArtistLink(LinkState.Found, Str(artists[0], "id"), Str(artists[0], "name"));
            }
            catch (JsonException) { }
        }
        lock (ArtistMbids)
        {
            LoadIds();
            // A kept id is not lost to a busy answer from « Chercher » (a found one replaces it).
            if (link.State == LinkState.Found || !(ArtistMbids.TryGetValue(artist, out var had) && had.State == LinkState.Found))
                ArtistMbids[artist] = link;
            if (link.State == LinkState.Found) SaveIds();
        }
        if (forced)
            lock (SimilarCache)
                foreach (var k in SimilarCache.Keys.Where(k => k.Contains(artist, StringComparison.OrdinalIgnoreCase)).ToList())
                    SimilarCache.Remove(k);
        return link;
    }

    private static async Task<string?> ArtistMbidAsync(string artist, CancellationToken ct) =>
        (await FindArtistAsync(artist, false, ct)).Id;

    // One song (iTunes' most popular with a clip) of each of the artists closest to `artist`, closest first.
    private static async Task<List<(string Title, string Artist, string? Page, string? Preview, int? DurationMillis)>>
        SimilarArtistSongsAsync(string artist, int cap, CancellationToken ct)
    {
        var songs = new List<(string Title, string Artist, string? Page, string? Preview, int? DurationMillis)>();
        if (string.IsNullOrWhiteSpace(artist) || cap <= 0) return songs;
        try
        {
            var mbid = await ArtistMbidAsync(artist.Trim(), ct);
            if (mbid is null) return songs;
            var json = await GetStringAsync(ListenBrainzSimilar + mbid, ct);
            if (json is null) return songs;
            var names = new List<string>();
            using (var doc = JsonDocument.Parse(json))
            {
                if (doc.RootElement.ValueKind != JsonValueKind.Array) return songs;
                foreach (var a in doc.RootElement.EnumerateArray())
                    if (Str(a, "name") is { } name && names.Count < cap) names.Add(name);
            }
            foreach (var name in names)
            {
                var key = AkashicRecords.Domain.MusicPicker.ArtistKey(name);
                var hit = (await ItunesSearchAsync(name, 5, ct))
                    .FirstOrDefault(h => h.Preview is not null && AkashicRecords.Domain.MusicPicker.ArtistKey(h.Artist) == key);
                if (hit.Title is not null) songs.Add((hit.Title, hit.Artist, hit.Page, hit.Preview, hit.DurationMillis));
            }
        }
        catch (JsonException) { }
        return songs;
    }

    // Seed recording -> its category name (MusicBrainz genre), from the release carrying it.
    private static async Task<string?> MusicBrainzGenreAsync(string query, CancellationToken ct)
    {
        var searchJson = await GetStringAsync(
            "https://musicbrainz.org/ws/2/recording?query=" + Uri.EscapeDataString(query) + "&fmt=json", ct);
        if (searchJson is null) return null;

        // A single recording may carry no genre; the top few hits cover the gaps cheaply.
        var ids = new List<string>();
        using (var doc = JsonDocument.Parse(searchJson))
        {
            if (doc.RootElement.TryGetProperty("recordings", out var recs) &&
                recs.ValueKind == JsonValueKind.Array)
            {
                foreach (var rec in recs.EnumerateArray())
                {
                    var id = Str(rec, "id");
                    if (!string.IsNullOrWhiteSpace(id)) ids.Add(id!);
                    if (ids.Count >= 3) break;
                }
            }
        }
        if (ids.Count == 0) return null;

        // The genre comes from the release: any of the top hits may be the one carrying it.
        foreach (var recordingId in ids)
        {
            var detail = await GetStringAsync(
                "https://musicbrainz.org/ws/2/recording/" + recordingId + "?inc=releases+genres&fmt=json", ct);
            if (detail is null) continue;

            using var full = JsonDocument.Parse(detail);
            if (TryFirstGenre(full.RootElement, out var name)) return name;
            if (full.RootElement.TryGetProperty("releases", out var rels) && rels.ValueKind == JsonValueKind.Array)
            {
                foreach (var rel in rels.EnumerateArray())
                    if (TryFirstGenre(rel, out name)) return name;
            }
        }
        return null;
    }

    // Up to `cap` recordings for a MusicBrainz field query ("genre:X AND artist:Y").
    private static async Task<List<(string, string)>> MusicBrainzSearchAsync(
        string query, int cap, CancellationToken ct)
    {
        var list = new List<(string, string)>();
        if (cap <= 0) return list;

        var json = await GetStringAsync(
            "https://musicbrainz.org/ws/2/recording?query=" + Uri.EscapeDataString(query) +
            "&limit=" + cap + "&fmt=json", ct);
        if (json is null) return list;

        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("recordings", out var recs) ||
            recs.ValueKind != JsonValueKind.Array)
            return list;

        foreach (var rec in recs.EnumerateArray())
        {
            var title = Str(rec, "title");
            if (string.IsNullOrWhiteSpace(title)) continue;
            string artist = string.Empty;
            if (rec.TryGetProperty("artist-credit", out var ac) && ac.ValueKind == JsonValueKind.Array)
            {
                foreach (var a in ac.EnumerateArray())
                {
                    if (a.TryGetProperty("name", out var nm) && !string.IsNullOrWhiteSpace(nm.GetString()))
                    {
                        artist = nm.GetString()!;
                        break;
                    }
                }
            }
            list.Add((title!, artist));
            if (list.Count >= cap) break;
        }
        return list;
    }

    // Adds a (title, artist) pair after resolving page/preview through iTunes.
    private static async Task AddEnrichedAsync(
        List<SimilarTrack> list, HashSet<string> seen, string title, string? artist, CancellationToken ct)
    {
        string? page = null, preview = null;
        int? durationMillis = null;
        // Past the background budget the title is kept without a clip (the full track still comes from yt-dlp): one
        // iTunes request per suggestion is what used to eat the whole minute and lock the search out.
        if (!ItunesGate.BackgroundAvailable)
        {
            Add(list, seen, title, artist ?? string.Empty, null, null, null);
            return;
        }
        var hit = await ItunesSearchAsync(
            string.IsNullOrWhiteSpace(artist) ? title : $"{title} {artist}", 1, ct);
        if (hit.Count > 0)
        {
            page = hit[0].Page;
            preview = hit[0].Preview;
            durationMillis = hit[0].DurationMillis;
        }
        Add(list, seen, title, artist ?? string.Empty, page, preview, durationMillis);
    }

    private static bool TryFirstGenre(JsonElement element, out string name)
    {
        name = string.Empty;
        if (!element.TryGetProperty("genres", out var genres) || genres.ValueKind != JsonValueKind.Array)
            return false;
        foreach (var g in genres.EnumerateArray())
        {
            var n = Str(g, "name");
            if (!string.IsNullOrWhiteSpace(n))
            {
                name = n!;
                return true;
            }
        }
        return false;
    }

    // One-shot connectivity test: exercises the real chain (iTunes album + MB extras).
    // Returns "ok" | "no-result" | "error: ...".
    public async Task<string> TestAsync(CancellationToken ct = default)
    {
        if (!System.Net.NetworkInformation.NetworkInterface.GetIsNetworkAvailable())
            return "error: réseau indisponible";
        try
        {
            var recos = await GetSimilarAsync("In Uppercase", null, 3, ct);
            return recos.Count > 0 ? "ok" : "no-result";
        }
        catch (Exception ex)
        {
            return $"error: {ex.GetType().Name}: {ex.Message}";
        }
    }

    private static readonly SemaphoreSlim MusicBrainzGate = new(1, 1);
    private static DateTime _musicBrainzLast = DateTime.MinValue;

    // Waits until 1.1 s went by since the previous MusicBrainz request (all callers share the slot).
    private static async Task MusicBrainzPace(CancellationToken ct)
    {
        await MusicBrainzGate.WaitAsync(ct);
        try
        {
            var wait = _musicBrainzLast.AddMilliseconds(1100) - DateTime.UtcNow;
            if (wait > TimeSpan.Zero) await Task.Delay(wait, ct);
            _musicBrainzLast = DateTime.UtcNow;
        }
        finally { MusicBrainzGate.Release(); }
    }

    // iTunes requests go through ItunesGate (gated = false when the caller already took its slot, see OnlineMusicSearch).
    internal static async Task<string?> GetStringAsync(string url, CancellationToken ct, bool gated = true)
    {
        // MusicBrainz allows one request a second and answers 503 "busy" past it: paced, and retried twice.
        if (url.StartsWith("https://musicbrainz.org/", StringComparison.Ordinal))
        {
            for (var attempt = 0; ; attempt++)
            {
                await MusicBrainzPace(ct);
                try
                {
                    using var mb = await Http.GetAsync(url, ct);
                    if ((int)mb.StatusCode == 503 && attempt < 2) continue;
                    if (!mb.IsSuccessStatusCode) { Log($"HTTP {(int)mb.StatusCode} for {url}"); return null; }
                    return await mb.Content.ReadAsStringAsync(ct);
                }
                catch (HttpRequestException ex)
                {
                    Log($"network: {ex.GetType().Name}: {ex.Message}");
                    return null;
                }
            }
        }
        var itunes = ItunesGate.IsItunes(url);
        if (itunes && gated && !ItunesGate.TryAcquire(search: false)) return null;
        try
        {
            using var response = await Http.GetAsync(url, ct);
            if (itunes && (int)response.StatusCode is 403 or 429) ItunesGate.Refused();
            if (!response.IsSuccessStatusCode)
            {
                Log($"HTTP {(int)response.StatusCode} for {url}");
                return null;
            }
            return await response.Content.ReadAsStringAsync(ct);
        }
        catch (HttpRequestException ex)
        {
            Log($"network: {ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }

    private static string? Str(JsonElement el, string prop) =>
        el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static int? Int(JsonElement el, string prop) =>
        el.TryGetProperty(prop, out var v) && v.TryGetInt32(out var n) ? n : null;

    private static string Normalized(string s) => s.Trim().ToLowerInvariant();

    // yt-dlp filenames look like "Title [youtubeId]": drop the trailing bracket id so the
    // search term matches what the music APIs index. A leading track number ("01. ", "5.", "07 - ") is dropped too.
    private static string CleanTitle(string raw)
    {
        var t = raw.Trim();
        t = Regex.Replace(t, @"\s*\[[A-Za-z0-9_-]{11}\]\s*$", ""); // the YouTube id
        var bracket = t.IndexOf('[');
        if (bracket > 0 && !t[bracket..].Contains(']')) t = t[..bracket].Trim();
        t = Regex.Replace(t, @"^\d{1,2}\s*(\.|-|–)\s*", "").Trim();
        return t;
    }

    private static string MbEscape(string s) => s.Replace("\\", "").Replace("\"", "");

    // Words that only describe the video, not the song: "(Official Audio)", "[HD]", "| Lyrics"…
    private static readonly Regex Noise = new(
        @"\b(official|officiel|audio|video|vidéo|clip|lyrics?|paroles|hd|hq|4k|remaster(ed)?|visuali[sz]er|mv|explicit)\b",
        RegexOptions.IgnoreCase);

    // (title, artist) of a song as the music APIs know it, from a library file name / tags or a suggestion (already
    // clean: left as is). Steps: video noise in brackets dropped, "ft./feat." credits dropped, "Artist - Title" split
    // (the artist side found by the known artist, else YouTube's usual order), channel suffixes ("VEVO", " - Topic")
    // dropped from the artist. Same as the phone's Recommendations.seed.
    public static (string Title, string Artist) SeedOf(string rawTitle, string? rawArtist)
    {
        var t = CleanTitle(rawTitle);
        // A web slug ("mika-ring-ring", "vianney-je-men-vais-clip-officiel"): words back.
        if (!t.Contains(' ') && t.Count(c => c == '-' || c == '_') >= 2) t = t.Replace('-', ' ').Replace('_', ' ').TrimEnd('.');
        // Bracketed parts that are only video noise; other brackets ("(Remix)", "(Live)") stay.
        t = Regex.Replace(t, @"[\(\[]([^\)\]]*)[\)\]]", m => Noise.IsMatch(m.Groups[1].Value) ? " " : m.Value);
        // The same noise left bare at the end: "… Lyrics", "… Extreme HD", "… clip officiel".
        t = Regex.Replace(t, @"(\s+" + Noise + @")+\s*$", "", RegexOptions.IgnoreCase);
        var pipe = t.IndexOf(" | ", StringComparison.Ordinal);
        if (pipe > 0) t = t[..pipe];
        var slashes = t.IndexOf(" // ", StringComparison.Ordinal);
        if (slashes > 0) t = t[..slashes];
        t = Regex.Replace(t, @"\s+(ft\.?|feat\.?|featuring)\s+.*$", "", RegexOptions.IgnoreCase);
        t = Regex.Replace(t, @"\s+", " ").Trim().Trim('-', '–', '—', ' ');

        var artist = (rawArtist ?? "").Trim();
        artist = Regex.Replace(artist, @"(?i)\s*(vevo|official|- topic)$", "").Trim();
        // A channel name squeezed together ("DaftPunk" from "DaftPunkVEVO"): spaces back between the words.
        if (!artist.Contains(' ')) artist = Regex.Replace(artist, @"(?<=\p{Ll})(?=\p{Lu})", " ");
        // "Artist - Title" (also "Artist - Title - Album"): keep the title side.
        var parts = Regex.Split(t, @"\s+[-–—]\s+").Select(p => p.Trim()).Where(p => p.Length > 0).ToList();
        if (parts.Count >= 2)
        {
            static string Fold(string s) => new(s.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
            static bool Same(string a, string b)
            {
                var x = Fold(a);
                var y = Fold(b);
                return x.Length > 0 && y.Length > 0 && (x.Contains(y) || y.Contains(x));
            }
            if (artist.Length == 0 || Same(parts[0], artist)) { artist = parts[0]; t = parts[1]; }
            else if (Same(parts[1], artist)) t = parts[0];
            // A channel name that is not the artist: YouTube's usual order wins.
            else { artist = parts[0]; t = parts[1]; }
        }
        return (t.Length > 0 ? t : CleanTitle(rawTitle), artist);
    }
}
