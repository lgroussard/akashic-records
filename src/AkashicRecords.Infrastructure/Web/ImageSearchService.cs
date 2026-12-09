using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Text;
using System.Text.Json;

namespace AkashicRecords.Infrastructure.Web;

// Kind of work being looked up, so the search can be steered to the right article
// (e.g. the *film* "Akira", not the person, and not the concept).
public enum ImageSearchKind
{
    Generic,
    Film,
    AnimatedFilm,
    Anime,
    TvSeries,
    Book,
    VideoGame
}

// Best-effort "find a cover image for this title" lookup, used when a work is added to Collections
// or « À voir » and by the fiche's « Chercher en ligne ».
//
// The phone runs the same chain (android/.../collections/CoverSearch.kt) minus the keyed sources
// (TMDB, Pinterest): keep the two in step. Per kind, the sources tried in order:
//  - Film:          TMDB (key) → Wikipedia
//  - AnimatedFilm:  TMDB (key) → Wikipedia → AniList (anime films)
//  - TvSeries:      TMDB (key) → TVmaze → Wikipedia
//  - Anime:         AniList (anime) → TMDB (key) → AniList (manga) → MangaDex → Wikipedia
//  - Book:          Open Library → Wikipedia
//  - VideoGame:     Steam → Wikipedia
//  - Generic:       Wikipedia
//  A title naming "manga"/"manhwa"… goes to MangaDex then AniList (manga) first, whatever the kind;
//  Pinterest (own token) is the very last resort on the PC.
//
// Titles are typed in French, in English, in romaji, with typos: every candidate is compared with
// CoverTitleMatch (accents, case, punctuation and leading articles ignored, small typos tolerated,
// subtitles and the user's own extra words allowed), and a source only answers when one of its
// results actually matches — better no cover than a confidently-wrong one. French Wikipedia has no
// posters or covers (no fair use), so a French article leads to its English counterpart's image.
public sealed class ImageSearchService
{
    private static readonly HttpClient Http = CreateClient();

    private static readonly object LogLock = new();

    // Set to false by tools that run lookups outside the app (no line in the user's log).
    public static bool LogEnabled { get; set; } = true;

    // Diagnostics hook: every request's status and URL (tools only; never set by the app).
    public static Action<string>? Trace { get; set; }

    // One line per failed lookup in cover-search.log next to the app's crash.log, so a silent
    // "no cover" can be explained.
    private static void LogFailure(string title, string reason)
    {
        if (!LogEnabled || Configuration.AppPaths.InSlot) return; // a profile slot leaves no log outside its folder
        try
        {
            var folder = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "AkashicRecords");
            Directory.CreateDirectory(folder);
            lock (LogLock)
            {
                File.AppendAllText(Path.Combine(folder, "cover-search.log"),
                    $"{DateTime.Now:O} [{title}] {reason}\n");
            }
        }
        catch
        {
            // Logging must never throw.
        }
    }

    // Optional TMDB API key (v3, free): the best film/series posters, French poster first.
    private readonly string? _tmdbApiKey;

    // Optional Pinterest developer token (v5), the last resort when nothing else matched.
    private readonly string? _pinterestToken;

    public ImageSearchService(string? tmdbApiKey = null, string? pinterestToken = null)
    {
        _tmdbApiKey = string.IsNullOrWhiteSpace(tmdbApiKey) ? null : tmdbApiKey.Trim();
        _pinterestToken = string.IsNullOrWhiteSpace(pinterestToken) ? null : pinterestToken.Trim();
    }

    private static HttpClient CreateClient()
    {
        var client = new HttpClient(new HttpClientHandler
        {
            AllowAutoRedirect = true,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
        })
        {
            Timeout = TimeSpan.FromSeconds(15)
        };
        // Wikimedia asks API clients for a descriptive User-Agent; nothing personal in it.
        client.DefaultRequestHeaders.Add("User-Agent", "AkashicRecords/1.0");
        return client;
    }

    // Returns the raw bytes + file extension of a cover image for the title, or null when offline or
    // nothing matched. Never throws. A transient error (429, 5xx, timeout, dropped connection) is
    // retried per request; "nothing found" is not retried and is logged once.
    public async Task<(byte[] Data, string Extension)?> TryFindImageAsync(
        string title, ImageSearchKind kind = ImageSearchKind.Generic, CancellationToken ct = default)
    {
        title = title?.Trim() ?? "";
        if (title.Length == 0 || !NetworkInterface.GetIsNetworkAvailable()) return null;

        var errors = new List<string>();
        try
        {
            var result = await FindAsync(title, kind, errors, ct);
            if (result is not null) return result;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception ex)
        {
            LogFailure(title, $"{ex.GetType().Name}: {ex.Message}");
            return null;
        }

        LogFailure(title, errors.Count == 0
            ? $"no matching cover found ({kind})"
            : $"no matching cover found ({kind}); network errors: {string.Join(", ", errors.Distinct())}");
        return null;
    }

    // The image URL a lookup settles on, without downloading it (tests, diagnostics).
    public async Task<string?> FindImageUrlAsync(string title, ImageSearchKind kind, CancellationToken ct = default)
    {
        var errors = new List<string>();
        foreach (var (name, source) in Sources(title.Trim(), kind))
        {
            var url = await Guard(name, errors, () => source(ct));
            if (url is not null) return url;
        }
        return null;
    }

    private async Task<(byte[] Data, string Extension)?> FindAsync(
        string title, ImageSearchKind kind, List<string> errors, CancellationToken ct)
    {
        foreach (var (name, source) in Sources(title, kind))
        {
            var url = await Guard(name, errors, () => source(ct));
            if (url is null) continue;

            var image = await Guard(name + " image", errors, () => DownloadImageAsync(url, ct));
            if (image is not null) return image;
        }
        return null;
    }

    // Runs one source; a network failure only skips it (noted for the log line).
    private static async Task<T> Guard<T>(string name, List<string> errors, Func<Task<T>> run)
    {
        try
        {
            return await run();
        }
        catch (HttpRequestException)
        {
            errors.Add(name);
            return default!;
        }
        catch (JsonException)
        {
            return default!;
        }
        catch (InvalidOperationException)
        {
            // Unexpected JSON shape.
            return default!;
        }
        catch (KeyNotFoundException)
        {
            return default!;
        }
    }

    private async Task<(byte[] Data, string Extension)?> DownloadImageAsync(string url, CancellationToken ct)
    {
        var fetched = await GetBytesAsync(url, ct);
        if (fetched is not { } f) return null;
        var (data, contentType) = f;
        if (contentType is null || !contentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase)) return null;
        if (data.Length <= 1000) return null; // placeholders (Open Library's 43-byte GIF)

        var extension = contentType.ToLowerInvariant() switch
        {
            "image/png" => ".png",
            "image/gif" => ".gif",
            "image/bmp" => ".bmp",
            "image/webp" => ".webp",
            _ => ".jpg"
        };
        return (data, extension);
    }

    // The ordered sources for a kind (see the class comment).
    private IEnumerable<(string Name, Func<CancellationToken, Task<string?>> Find)> Sources(string title, ImageSearchKind kind)
    {
        // "1", "?" : nothing a source could match with confidence.
        if (CoverTitleMatch.Normalize(title).Replace(" ", "").Length < 2) yield break;

        if (CoverTitleMatch.HasMangaHint(title))
        {
            var bare = CoverTitleMatch.StripMangaHint(title);
            yield return ("MangaDex", ct => MangaDexImageUrlAsync(bare, ct));
            yield return ("AniList", ct => AniListImageUrlAsync(bare, "MANGA", ct));
        }

        switch (kind)
        {
            case ImageSearchKind.Film:
                if (_tmdbApiKey is not null) yield return ("TMDB", ct => TryFindTmdbImageUrlAsync(title, kind, ct));
                yield return ("Wikipedia", ct => WikipediaImageUrlAsync(title, kind, ct));
                break;
            case ImageSearchKind.AnimatedFilm:
                if (_tmdbApiKey is not null) yield return ("TMDB", ct => TryFindTmdbImageUrlAsync(title, kind, ct));
                yield return ("Wikipedia", ct => WikipediaImageUrlAsync(title, kind, ct));
                yield return ("AniList", ct => AniListImageUrlAsync(title, "ANIME", ct));
                break;
            case ImageSearchKind.TvSeries:
                if (_tmdbApiKey is not null) yield return ("TMDB", ct => TryFindTmdbImageUrlAsync(title, kind, ct));
                yield return ("TVmaze", ct => TvMazeImageUrlAsync(title, ct));
                yield return ("Wikipedia", ct => WikipediaImageUrlAsync(title, kind, ct));
                break;
            case ImageSearchKind.Anime:
                yield return ("AniList", ct => AniListImageUrlAsync(title, "ANIME", ct));
                if (_tmdbApiKey is not null) yield return ("TMDB", ct => TryFindTmdbImageUrlAsync(title, kind, ct));
                yield return ("AniList manga", ct => AniListImageUrlAsync(title, "MANGA", ct));
                yield return ("MangaDex", ct => MangaDexImageUrlAsync(title, ct));
                yield return ("Wikipedia", ct => WikipediaImageUrlAsync(title, kind, ct));
                break;
            case ImageSearchKind.Book:
                yield return ("Open Library", ct => OpenLibraryImageUrlAsync(title, ct));
                yield return ("Wikipedia", ct => WikipediaImageUrlAsync(title, kind, ct));
                break;
            case ImageSearchKind.VideoGame:
                yield return ("Steam", ct => SteamImageUrlAsync(title, ct));
                yield return ("Wikipedia", ct => WikipediaImageUrlAsync(title, kind, ct));
                break;
            default:
                yield return ("Wikipedia", ct => WikipediaImageUrlAsync(title, kind, ct));
                break;
        }

        if (_pinterestToken is not null)
            yield return ("Pinterest", ct => PinterestImageUrlAsync(title, ct));
    }

    // Verifies that a media key actually yields a downloadable cover: the API-specific source (no
    // fallback) finds it, then the bytes are really fetched. Returns "ok" | "no-result" | "error: ...".
    public async Task<string> TestImageLookupAsync(string title, ImageSearchKind kind)
    {
        if (!NetworkInterface.GetIsNetworkAvailable()) return "error: réseau indisponible";

        var usesTmdb = kind is ImageSearchKind.Film or ImageSearchKind.AnimatedFilm or ImageSearchKind.Anime
            or ImageSearchKind.TvSeries;
        if (usesTmdb && _tmdbApiKey is null) return "error: aucune clé TMDB configurée";

        try
        {
            var ct = default(CancellationToken);
            var imageUrl = kind switch
            {
                _ when usesTmdb => await TryFindTmdbImageUrlAsync(title, kind, ct),
                ImageSearchKind.VideoGame => await SteamImageUrlAsync(title, ct),
                _ => await FindImageUrlAsync(title, kind, ct)
            };
            if (imageUrl is null) return "no-result";
            return await DownloadImageAsync(imageUrl, ct) is null ? "no-result" : "ok";
        }
        catch (Exception ex)
        {
            return $"error: {ex.GetType().Name}: {ex.Message}";
        }
    }

    // ---- HTTP ---------------------------------------------------------------------------------

    // GET (or POST a JSON body) with up to 3 tries on transient failures (429, 5xx, timeout, dropped
    // connection), honouring a short Retry-After. Returns null on a definitive miss (404…), throws
    // HttpRequestException when the transient failure persists.
    private static async Task<string?> GetStringAsync(string url, CancellationToken ct, string? jsonBody = null)
    {
        var bytes = await SendAsync(url, ct, jsonBody);
        return bytes is { } b ? Encoding.UTF8.GetString(b.Data) : null;
    }

    private static Task<(byte[] Data, string? ContentType)?> GetBytesAsync(string url, CancellationToken ct)
        => SendAsync(url, ct, null);

    // Wikimedia throttles anonymous clients to about one request every couple of seconds (more and it
    // answers 429 for a while): its requests are spaced, across every lookup of the app.
    private static readonly SemaphoreSlim WikimediaGate = new(1, 1);
    private static DateTime _wikimediaNext = DateTime.MinValue;
    private static readonly TimeSpan WikimediaSpacing = TimeSpan.FromSeconds(2);

    private static bool IsWikimedia(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) &&
        (u.Host.EndsWith(".wikipedia.org", StringComparison.OrdinalIgnoreCase) ||
         u.Host.EndsWith(".wikimedia.org", StringComparison.OrdinalIgnoreCase));

    // After a 429 every Wikimedia request of the app waits (the throttle refills slowly).
    private static void WikimediaBackOff(TimeSpan? retryAfter)
    {
        var pause = retryAfter is { } r && r > TimeSpan.FromSeconds(5) ? r : TimeSpan.FromSeconds(5);
        lock (WikimediaGate) _wikimediaNext = DateTime.UtcNow + pause;
    }

    private static async Task WikimediaPaceAsync(CancellationToken ct)
    {
        await WikimediaGate.WaitAsync(ct);
        try
        {
            var wait = _wikimediaNext - DateTime.UtcNow;
            if (wait > TimeSpan.Zero) await Task.Delay(wait, ct);
            _wikimediaNext = DateTime.UtcNow + WikimediaSpacing;
        }
        finally
        {
            WikimediaGate.Release();
        }
    }

    private static async Task<(byte[] Data, string? ContentType)?> SendAsync(string url, CancellationToken ct, string? jsonBody)
    {
        const int maxAttempts = 3;
        var wikimedia = IsWikimedia(url);
        string lastError = "";
        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            TimeSpan? wait = null;
            try
            {
                using var request = new HttpRequestMessage(jsonBody is null ? HttpMethod.Get : HttpMethod.Post, url);
                if (jsonBody is not null)
                {
                    request.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");
                    request.Headers.Add("Accept", "application/json");
                }
                if (wikimedia) await WikimediaPaceAsync(ct);
                using var response = await Http.SendAsync(request, ct);
                var code = (int)response.StatusCode;
                Trace?.Invoke($"{code} {url}");
                if (code == 429 || code >= 500)
                {
                    lastError = $"HTTP {code}";
                    wait = response.Headers.RetryAfter?.Delta;
                    if (wikimedia) WikimediaBackOff(wait);
                }
                else if (!response.IsSuccessStatusCode)
                {
                    return null;
                }
                else
                {
                    var data = await response.Content.ReadAsByteArrayAsync(ct);
                    return (data, response.Content.Headers.ContentType?.MediaType);
                }
            }
            catch (HttpRequestException ex)
            {
                lastError = ex.Message;
            }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested)
            {
                lastError = "timeout";
            }

            if (attempt < maxAttempts)
            {
                var delay = wait is { } w && w > TimeSpan.Zero && w <= TimeSpan.FromSeconds(5)
                    ? w
                    : TimeSpan.FromMilliseconds(700 * attempt);
                await Task.Delay(delay, ct);
            }
        }
        throw new HttpRequestException(lastError);
    }

    private static async Task<JsonDocument?> GetJsonAsync(string url, CancellationToken ct, string? jsonBody = null)
    {
        var text = await GetStringAsync(url, ct, jsonBody);
        return text is null ? null : JsonDocument.Parse(text);
    }

    private static string? Str(JsonElement e, string name)
        => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString()
            : null;

    // ---- TMDB ---------------------------------------------------------------------------------

    // TMDB poster: the movie search for films, the TV search for series and anime. Searched in
    // French first (French title and poster), then in English; a result counts when its localized
    // or original title matches.
    private async Task<string?> TryFindTmdbImageUrlAsync(string title, ImageSearchKind kind, CancellationToken ct)
    {
        if (_tmdbApiKey is null) return null;
        var tv = kind is ImageSearchKind.Anime or ImageSearchKind.TvSeries;
        foreach (var language in new[] { "fr-FR", "en-US" })
        {
            var poster = await TmdbSearchAsync(title, tv ? "tv" : "movie", language, ct);
            if (poster is not null) return poster;
        }
        return null;
    }

    private async Task<string?> TmdbSearchAsync(string query, string searchType, string language, CancellationToken ct)
    {
        var url = $"https://api.themoviedb.org/3/search/{searchType}" +
                  $"?api_key={Uri.EscapeDataString(_tmdbApiKey!)}" +
                  $"&query={Uri.EscapeDataString(query)}&language={language}&page=1&include_adult=false";
        using var doc = await GetJsonAsync(url, ct);
        if (doc is null || !doc.RootElement.TryGetProperty("results", out var results)) return null;

        var (titleKey, originalKey) = searchType == "tv" ? ("name", "original_name") : ("title", "original_title");
        var candidates = new List<(string Poster, string[] Names)>();
        foreach (var r in results.EnumerateArray().Take(10))
        {
            var poster = Str(r, "poster_path");
            if (string.IsNullOrWhiteSpace(poster)) continue;
            candidates.Add(("https://image.tmdb.org/t/p/w500" + poster,
                new[] { Str(r, titleKey) ?? "", Str(r, originalKey) ?? "" }));
        }
        return CoverTitleMatch.Best(query, candidates, c => c.Names)?.Poster;
    }

    // ---- Synopsis (Film du jour's flyout) -----------------------------------------------------

    /// <summary>A short synopsis of a film, in French when there is one: TMDB's overview (with the key), else the French
    /// Wikipedia summary of « Titre (film) » / « Titre » when that page is about a film. Null offline or when nothing
    /// matched. Never throws.</summary>
    public async Task<string?> TryFindSynopsisAsync(string title, bool animated, CancellationToken ct = default)
    {
        title = title?.Trim() ?? "";
        if (title.Length == 0 || !NetworkInterface.GetIsNetworkAvailable()) return null;
        try
        {
            if (_tmdbApiKey is not null)
                foreach (var language in new[] { "fr-FR", "en-US" })
                {
                    var url = "https://api.themoviedb.org/3/search/movie" +
                              $"?api_key={Uri.EscapeDataString(_tmdbApiKey)}" +
                              $"&query={Uri.EscapeDataString(title)}&language={language}&page=1&include_adult=false";
                    using var doc = await GetJsonAsync(url, ct);
                    if (doc is null || !doc.RootElement.TryGetProperty("results", out var results)) continue;
                    var candidates = results.EnumerateArray().Take(10)
                        .Select(r => (Overview: Str(r, "overview"), Names: new[] { Str(r, "title") ?? "", Str(r, "original_title") ?? "" }))
                        .Where(c => !string.IsNullOrWhiteSpace(c.Overview)).ToList();
                    if (CoverTitleMatch.Best(title, candidates, c => c.Names) is { } best) return best.Overview!.Trim();
                }
            foreach (var page in new[] { $"{title} ({(animated ? "film d'animation" : "film")})", $"{title} (film)", title })
            {
                using var doc = await GetJsonAsync("https://fr.wikipedia.org/api/rest_v1/page/summary/" + Uri.EscapeDataString(page.Replace(' ', '_')), ct);
                if (doc is null) continue;
                var root = doc.RootElement;
                if (Str(root, "type") != "standard") continue;
                var description = Str(root, "description") ?? "";
                var extract = Str(root, "extract");
                if (string.IsNullOrWhiteSpace(extract)) continue;
                if (page == title && !description.Contains("film", StringComparison.OrdinalIgnoreCase)) continue;
                return extract.Trim();
            }
        }
        catch
        {
            // best effort
        }
        return null;
    }

    // ---- AniList ------------------------------------------------------------------------------

    // AniList (GraphQL, no key): anime and manga with their romaji, English, native titles and the
    // synonyms people use (French titles included: « Les Carnets de l'Apothicaire »).
    private static async Task<string?> AniListImageUrlAsync(string title, string type, CancellationToken ct)
    {
        const string query = "query($s:String,$t:MediaType){Page(perPage:8){media(search:$s,type:$t,sort:SEARCH_MATCH)" +
                             "{title{romaji english native} synonyms coverImage{extraLarge large}}}}";
        var body = JsonSerializer.Serialize(new { query, variables = new { s = title, t = type } });
        using var doc = await GetJsonAsync("https://graphql.anilist.co", ct, body);
        if (doc is null) return null;
        if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object ||
            !data.TryGetProperty("Page", out var page) || !page.TryGetProperty("media", out var media))
            return null;

        var candidates = new List<(string Image, string[] Names)>();
        foreach (var m in media.EnumerateArray())
        {
            if (!m.TryGetProperty("coverImage", out var cover)) continue;
            var image = Str(cover, "extraLarge") ?? Str(cover, "large");
            if (string.IsNullOrWhiteSpace(image)) continue;
            var names = new List<string>();
            if (m.TryGetProperty("title", out var t))
                names.AddRange(new[] { Str(t, "romaji"), Str(t, "english"), Str(t, "native") }.OfType<string>());
            if (m.TryGetProperty("synonyms", out var syn) && syn.ValueKind == JsonValueKind.Array)
                names.AddRange(syn.EnumerateArray().Select(s => s.ValueKind == JsonValueKind.String ? s.GetString() : null).OfType<string>());
            candidates.Add((image!, names.ToArray()));
        }
        return CoverTitleMatch.Best(title, candidates, c => c.Names)?.Image;
    }

    // ---- TVmaze -------------------------------------------------------------------------------

    private static async Task<string?> TvMazeImageUrlAsync(string title, CancellationToken ct)
    {
        using var doc = await GetJsonAsync("https://api.tvmaze.com/search/shows?q=" + Uri.EscapeDataString(title), ct);
        if (doc is null || doc.RootElement.ValueKind != JsonValueKind.Array) return null;

        var candidates = new List<(string Image, string[] Names)>();
        foreach (var hit in doc.RootElement.EnumerateArray())
        {
            if (!hit.TryGetProperty("show", out var show)) continue;
            if (!show.TryGetProperty("image", out var image) || image.ValueKind != JsonValueKind.Object) continue;
            var url = Str(image, "original") ?? Str(image, "medium");
            if (string.IsNullOrWhiteSpace(url)) continue;
            candidates.Add((url!, new[] { Str(show, "name") ?? "" }));
        }
        return CoverTitleMatch.Best(title, candidates, c => c.Names)?.Image;
    }

    // ---- Open Library -------------------------------------------------------------------------

    // Open Library (no key): editions in every language, French ones included. The first matching
    // edition whose cover really exists (?default=false answers 404 when there is none).
    private static async Task<string?> OpenLibraryImageUrlAsync(string title, CancellationToken ct)
    {
        var url = "https://openlibrary.org/search.json?q=" + Uri.EscapeDataString(title) +
                  "&limit=10&fields=title,subtitle,cover_i";
        using var doc = await GetJsonAsync(url, ct);
        if (doc is null || !doc.RootElement.TryGetProperty("docs", out var docs)) return null;

        var candidates = new List<(int Cover, string[] Names)>();
        foreach (var d in docs.EnumerateArray())
        {
            if (!d.TryGetProperty("cover_i", out var c) || c.ValueKind != JsonValueKind.Number || c.GetInt64() <= 0) continue;
            var name = Str(d, "title") ?? "";
            var sub = Str(d, "subtitle");
            candidates.Add(((int)c.GetInt64(), sub is null ? new[] { name } : new[] { name, $"{name}: {sub}" }));
        }

        foreach (var hit in CoverTitleMatch.Ranked(title, candidates, c => c.Names).Take(3))
        {
            var coverUrl = $"https://covers.openlibrary.org/b/id/{hit.Cover}-L.jpg?default=false";
            if (await IsRealCoverAsync(coverUrl, ct)) return coverUrl;
        }
        return null;
    }

    // True when the URL serves a real image (not a placeholder, not an error page).
    private static async Task<bool> IsRealCoverAsync(string url, CancellationToken ct)
    {
        var fetched = await GetBytesAsync(url, ct);
        return fetched is { } f && f.ContentType?.StartsWith("image/", StringComparison.OrdinalIgnoreCase) == true &&
               f.Data.Length > 1000;
    }

    // ---- Steam --------------------------------------------------------------------------------

    // Steam's public store search (no key): the vertical library capsule of the matching game. A
    // game's own exact name wins over a near one, and soundtracks/DLC/demos never stand in for the
    // game. The capsule must be built from the app id (search thumbnails carry a hash folder).
    private static async Task<string?> SteamImageUrlAsync(string title, CancellationToken ct)
    {
        var url = "https://store.steampowered.com/api/storesearch/?term=" +
                  Uri.EscapeDataString(title) + "&l=english&cc=US";
        using var doc = await GetJsonAsync(url, ct);
        if (doc is null || !doc.RootElement.TryGetProperty("items", out var items)) return null;

        var queryKey = CoverTitleMatch.Normalize(title);
        var candidates = new List<(int Id, string[] Names)>();
        foreach (var item in items.EnumerateArray())
        {
            var name = Str(item, "name");
            if (name is null || !item.TryGetProperty("id", out var idEl) || idEl.ValueKind != JsonValueKind.Number) continue;
            var key = CoverTitleMatch.Normalize(name);
            if (CoverTitleMatch.SideProductWords.Any(w => (" " + key + " ").Contains(" " + w + " ") &&
                                                          !(" " + queryKey + " ").Contains(" " + w + " ")))
                continue;
            candidates.Add((idEl.GetInt32(), new[] { name }));
        }

        // "Raji" must not take "Raji: Kaliyuga" (another game): a bare main title is not enough here.
        foreach (var hit in CoverTitleMatch.Ranked(title, candidates, c => c.Names, CoverTitleMatch.MinScoreStrict).Take(3))
        {
            var coverUrl = $"https://shared.akamai.steamstatic.com/store_item_assets/steam/apps/{hit.Id}/library_600x900.jpg";
            if (await IsRealCoverAsync(coverUrl, ct)) return coverUrl;
        }
        return null;
    }

    // ---- MangaDex -----------------------------------------------------------------------------

    private static async Task<string?> MangaDexImageUrlAsync(string title, CancellationToken ct)
    {
        var url = "https://api.mangadex.org/manga?title=" + Uri.EscapeDataString(title) + "&limit=20&includes[]=cover_art";
        using var doc = await GetJsonAsync(url, ct);
        if (doc is null || !doc.RootElement.TryGetProperty("data", out var data)) return null;

        var candidates = new List<(string Url, string[] Names)>();
        foreach (var e in data.EnumerateArray())
        {
            var id = Str(e, "id");
            if (id is null || !e.TryGetProperty("attributes", out var attrs)) continue;

            string? fileName = null;
            if (e.TryGetProperty("relationships", out var rels))
            {
                foreach (var rel in rels.EnumerateArray())
                {
                    if (Str(rel, "type") != "cover_art" || !rel.TryGetProperty("attributes", out var ra)) continue;
                    fileName = Str(ra, "fileName");
                    break;
                }
            }
            if (fileName is null) continue;

            var names = new List<string>();
            if (attrs.TryGetProperty("title", out var tm) && tm.ValueKind == JsonValueKind.Object)
                names.AddRange(tm.EnumerateObject().Select(p => p.Value.GetString()).OfType<string>());
            if (attrs.TryGetProperty("altTitles", out var alts) && alts.ValueKind == JsonValueKind.Array)
                foreach (var alt in alts.EnumerateArray())
                    if (alt.ValueKind == JsonValueKind.Object)
                        names.AddRange(alt.EnumerateObject().Select(p => p.Value.GetString()).OfType<string>());
            candidates.Add(($"https://uploads.mangadex.org/covers/{id}/{fileName}.512.jpg", names.ToArray()));
        }

        var hit = CoverTitleMatch.Best(title, candidates, c => c.Names);
        if (hit is null) return null;
        return await IsRealCoverAsync(hit.Value.Url, ct) ? hit.Value.Url : null;
    }

    // ---- Pinterest (PC only, own token) -------------------------------------------------------

    private async Task<string?> PinterestImageUrlAsync(string title, CancellationToken ct)
    {
        var pins = await new PinterestSearchService(_pinterestToken).SearchAsync(title, 5, ct);
        var candidates = pins.Where(p => !string.IsNullOrWhiteSpace(p.ImageUrl))
            .Select(p => (Url: p.ImageUrl!, Names: new[] { p.Title })).ToList();
        return CoverTitleMatch.Best(title, candidates, c => c.Names)?.Url;
    }

    // ---- Wikipedia ----------------------------------------------------------------------------

    private static readonly string[] Languages = { "fr", "en" };

    // Search French then English Wikipedia for the title (then for the engine's own spelling
    // suggestion when nothing matched), keep results whose title or redirect matches, and take the
    // lead image — of the English article for a French one, since French Wikipedia carries no
    // posters or covers. An exact title wins at once, the one whose "(…)" names this kind of work
    // first ("Dune (roman)" for a book, "Dune (film, 2021)" for a film); near matches (a typo away,
    // a subtitle…) are only used once no edition had the exact title ("Jardin des mots" must not
    // settle on « Le Jardin des morts »). Wikimedia throttles anonymous clients hard, so a lookup
    // stays at a handful of requests: one search per edition, images asked in batches.
    private static async Task<string?> WikipediaImageUrlAsync(string title, ImageSearchKind kind, CancellationToken ct)
    {
        var near = new List<(int Score, string Lang, string Article)>();
        foreach (var lang in Languages)
        {
            var (articles, suggestion) = await WikipediaSearchAsync(lang, title, title, kind, ct);
            if (articles.Count == 0 && suggestion is not null &&
                !string.Equals(suggestion, title, StringComparison.OrdinalIgnoreCase))
                (articles, _) = await WikipediaSearchAsync(lang, suggestion, title, kind, ct);

            var exact = articles.Where(a => a.Score == CoverTitleMatch.ExactScore).Select(a => a.Article).ToList();
            if (exact.Count > 0)
            {
                var image = await WikipediaImagesAsync(lang, exact, ct);
                if (image is not null) return image;
            }
            near.AddRange(articles.Where(a => a.Score < CoverTitleMatch.ExactScore).Select(a => (a.Score, lang, a.Article)));
        }

        foreach (var group in near.OrderByDescending(n => n.Score).Take(3).GroupBy(n => n.Lang))
        {
            var image = await WikipediaImagesAsync(group.Key, group.Select(n => n.Article).ToList(), ct);
            if (image is not null) return image;
        }
        return null;
    }

    // The matching article titles of one search with their score (best first, at most 3), plus the
    // engine's spelling suggestion. Disambiguation-like and non-work articles are left out.
    private static async Task<(List<(string Article, int Score)> Articles, string? Suggestion)> WikipediaSearchAsync(
        string lang, string query, string title, ImageSearchKind kind, CancellationToken ct)
    {
        var url = $"https://{lang}.wikipedia.org/w/api.php?action=query&format=json&list=search&srlimit=10" +
                  "&srnamespace=0&srprop=redirecttitle%7Csnippet&srinfo=suggestion&srsearch=" + Uri.EscapeDataString(query);
        using var doc = await GetJsonAsync(url, ct);
        if (doc is null || !doc.RootElement.TryGetProperty("query", out var q)) return (new(), null);

        string? suggestion = null;
        if (q.TryGetProperty("searchinfo", out var info)) suggestion = Str(info, "suggestion");

        var candidates = new List<(string Article, int Score, int KindRank, int Index)>();
        if (q.TryGetProperty("search", out var hits))
        {
            var index = 0;
            foreach (var hit in hits.EnumerateArray())
            {
                index++;
                var article = Str(hit, "title");
                if (article is null || CoverTitleMatch.IsJunkArticle(article) || !CoverTitleMatch.QualifierFits(article)) continue;
                var score = CoverTitleMatch.Score(title, article);
                if (Str(hit, "redirecttitle") is { } redirect) score = Math.Max(score, CoverTitleMatch.Score(title, redirect));
                // Another title of the work, named in its description ("Klaus, parfois intitulé La Légende de Klaus").
                if (score < 2 && CoverTitleMatch.NamedIn(title, Str(hit, "snippet") ?? "", article)) score = 2;
                if (score < CoverTitleMatch.MinScore) continue;
                // The article must be about this kind of work: its "(…)" says so, or its description
                // ("… est un film d'animation") — « Contrevent » the shutter is not the novel.
                if (CoverTitleMatch.KindRank(article, kind) != 0 &&
                    !CoverTitleMatch.MentionsKind(Str(hit, "snippet") ?? "", kind)) continue;
                candidates.Add((article, score, CoverTitleMatch.KindRank(article, kind), index));
            }
        }
        return (candidates.OrderByDescending(c => c.Score).ThenBy(c => c.KindRank).ThenBy(c => c.Index)
            .Take(3).Select(c => (c.Article, c.Score)).ToList(), suggestion);
    }

    // The image for the first of these articles that has one: the English article's lead image
    // first (posters, covers), else the article's own.
    private static async Task<string?> WikipediaImagesAsync(string lang, List<string> articles, CancellationToken ct)
    {
        var pages = await WikipediaPagesAsync(lang, articles, ct);
        var english = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        if (lang != "en")
        {
            var enTitles = articles.Select(a => pages.GetValueOrDefault(a).English).OfType<string>().Distinct().ToList();
            if (enTitles.Count > 0)
                foreach (var (enTitle, page) in await WikipediaPagesAsync("en", enTitles, ct))
                    english[enTitle] = page.Image;
        }
        foreach (var article in articles)
        {
            var page = pages.GetValueOrDefault(article);
            if (page.English is { } en && english.GetValueOrDefault(en) is { } enImage) return enImage;
            if (page.Image is not null) return page.Image;
        }
        return null;
    }

    // Lead image and English counterpart of each article, keyed by the title asked for.
    private static async Task<Dictionary<string, (string? Image, string? English)>> WikipediaPagesAsync(
        string lang, List<string> titles, CancellationToken ct)
    {
        var result = new Dictionary<string, (string? Image, string? English)>(StringComparer.OrdinalIgnoreCase);
        var url = $"https://{lang}.wikipedia.org/w/api.php?action=query&format=json&redirects=1" +
                  "&prop=pageimages%7Clanglinks&piprop=thumbnail&pithumbsize=600&pilicense=any&pilimit=max" +
                  "&lllang=en&lllimit=max&titles=" + Uri.EscapeDataString(string.Join("|", titles));
        using var doc = await GetJsonAsync(url, ct);
        if (doc is null || !doc.RootElement.TryGetProperty("query", out var q) ||
            !q.TryGetProperty("pages", out var pages))
            return result;

        // Asked title → the page's title, through normalization and redirects.
        var renamed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var list in new[] { "normalized", "redirects" })
            if (q.TryGetProperty(list, out var maps))
                foreach (var m in maps.EnumerateArray())
                    if (Str(m, "from") is { } from && Str(m, "to") is { } to) renamed[from] = to;

        var byTitle = new Dictionary<string, (string? Image, string? English)>(StringComparer.OrdinalIgnoreCase);
        foreach (var page in pages.EnumerateObject())
        {
            var pageTitle = Str(page.Value, "title");
            if (pageTitle is null) continue;
            string? image = null, english = null;
            if (page.Value.TryGetProperty("thumbnail", out var thumb)) image = Str(thumb, "source");
            if (page.Value.TryGetProperty("langlinks", out var links))
                foreach (var link in links.EnumerateArray())
                    english ??= Str(link, "*");
            byTitle[pageTitle] = (image, english);
        }

        foreach (var asked in titles)
        {
            var t = asked;
            for (var hop = 0; hop < 3 && renamed.TryGetValue(t, out var next); hop++) t = next;
            if (byTitle.TryGetValue(t, out var page)) result[asked] = page;
        }
        return result;
    }
}

// Tolerant title comparison shared by every cover source. The phone has the same rules
// (android/.../collections/CoverSearch.kt): keep the two in step.
public static class CoverTitleMatch
{
    // Scores: 5 exact, 4 a small typo, 3 the candidate's subtitle is the query ("Silksong" for
    // "Hollow Knight: Silksong") or the query is the candidate plus the user's extra words
    // ("Kaguya ghibli"), 2 every query word is in a not-much-longer candidate ("Iron blooded orphans"
    // in "Mobile Suit Gundam Iron Blooded Orphans"), 1 the candidate's main title is the query
    // ("Tokyo Ghoul" for "Tokyo Ghoul:re"). 0 = no match.
    public const int ExactScore = 5;
    public const int MinScore = 1;
    public const int MinScoreStrict = 2;

    public static int Score(string query, string candidate)
    {
        var q = Key(query);
        var c = Key(StripQualifier(candidate));
        if (q.Length == 0 || c.Length == 0) return 0;

        var qc = q.Replace(" ", "");
        var cc = c.Replace(" ", "");
        if (qc == cc) return 5;
        // Typos never touch numbers: "Brooklyn 99" is not "Brooklyn".
        var tol = new string(qc.Where(char.IsDigit).ToArray()) == new string(cc.Where(char.IsDigit).ToArray())
            ? Tolerance(qc.Length)
            : 0;
        if (tol > 0 && Levenshtein(qc, cc) <= tol) return 4;

        // Subtitle / main title of a "Main: Subtitle" or "Main - Subtitle" candidate.
        var (main, sub) = SplitSubtitle(StripQualifier(candidate));
        if (sub is not null)
        {
            var subKey = Key(sub).Replace(" ", "");
            if (subKey.Length >= 6 && (subKey == qc || tol > 0 && Levenshtein(subKey, qc) <= tol))
                return 3;
        }

        // The query is the candidate plus extra words ("Princess Kaguya Ghibli", "Klaus movie").
        var qTokens = q.Split(' ');
        var cTokens = c.Split(' ');
        var extra = qTokens.Length - cTokens.Length;
        if (extra > 0 && extra <= (cTokens.Length >= 3 ? 2 : 1) && cc.Length >= 5 &&
            qTokens.Take(cTokens.Length).SequenceEqual(cTokens) &&
            (cTokens.Length >= 2 || qTokens.Skip(cTokens.Length).All(IsNoiseWord)))
            return 3;

        // Every query word is in the candidate, and the query is at least half of it.
        if (qTokens.Length >= 2 && qTokens.Length * 2 >= cTokens.Length &&
            qTokens.All(t => cTokens.Contains(t)))
            return 2;

        if (sub is not null)
        {
            var mainKey = Key(main).Replace(" ", "");
            if (mainKey.Length >= 4 && (mainKey == qc || tol > 0 && Levenshtein(mainKey, qc) <= tol))
                return 1;
        }
        return 0;
    }

    // The best-scoring candidate (first on ties, i.e. the source's own ranking), or null.
    public static T? Best<T>(string query, IEnumerable<T> candidates, Func<T, IEnumerable<string>> names, int minScore = MinScore)
        where T : struct
    {
        foreach (var hit in Ranked(query, candidates, names, minScore)) return hit;
        return null;
    }

    // The matching candidates, best score first (stable: the source's order breaks ties).
    public static IEnumerable<T> Ranked<T>(string query, IEnumerable<T> candidates, Func<T, IEnumerable<string>> names, int minScore = MinScore)
        => candidates
            .Select((c, i) => (c, i, s: names(c).Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => Score(query, n)).DefaultIfEmpty(0).Max()))
            .Where(x => x.s >= minScore)
            .OrderByDescending(x => x.s).ThenBy(x => x.i)
            .Select(x => x.c);

    // Words people add to a one-word title to say what it is ("Klaus movie", "Kaguya ghibli",
    // "Constance jeu"): only these may follow a one-word candidate — "Farhenheit 451" is not "Farhenheit".
    private static bool IsNoiseWord(string token) =>
        NoiseWords.Contains(token) || (token.Length == 4 && token.All(char.IsDigit) && token[0] is '1' or '2');

    private static readonly HashSet<string> NoiseWords = new()
    {
        "film", "movie", "anime", "manga", "ghibli", "disney", "pixar", "roman", "novel", "livre", "book", "bd",
        "jeu", "game", "serie", "series", "tv", "tome", "vol", "saison", "season", "animation", "oav", "ova"
    };

    // Typos allowed for a (space-less) key of this length.
    private static int Tolerance(int length) => length switch
    {
        < 5 => 0,
        < 9 => 1,
        < 16 => 2,
        _ => 3
    };

    // Lowercase, no accents, ligatures spelled out, punctuation as spaces, single spaces.
    public static string Normalize(string value)
    {
        var decomposed = value.Trim().ToLowerInvariant()
            .Replace("œ", "oe").Replace("æ", "ae").Replace("ß", "ss")
            .Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        foreach (var ch in decomposed)
        {
            var cat = CharUnicodeInfo.GetUnicodeCategory(ch);
            if (cat == UnicodeCategory.NonSpacingMark) continue;
            sb.Append(char.IsLetterOrDigit(ch) ? ch : ' ');
        }
        return string.Join(' ', sb.ToString().Normalize(NormalizationForm.FormC)
            .Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    // Normalized, minus one leading article ("The Garden of Words" = "Garden of Words",
    // "L'Étranger" = "Étranger").
    public static string Key(string value)
    {
        var n = Normalize(value);
        foreach (var article in Articles)
        {
            if (n.Length > article.Length + 1 && n.StartsWith(article + " ", StringComparison.Ordinal))
                return n[(article.Length + 1)..];
        }
        return n;
    }

    // After Normalize, "l'étranger" is "l etranger": elided articles are single letters.
    private static readonly string[] Articles =
    {
        "the", "a", "an", "le", "la", "les", "l", "un", "une", "des", "der", "die", "das", "el", "los", "las", "il", "lo", "gli"
    };

    public static string StripQualifier(string title)
    {
        var paren = title.IndexOf(" (", StringComparison.Ordinal);
        return paren > 0 ? title[..paren] : title;
    }

    private static (string Main, string? Sub) SplitSubtitle(string title)
    {
        foreach (var sep in new[] { ":", " - ", " – ", " — " })
        {
            var i = title.IndexOf(sep, StringComparison.Ordinal);
            if (i > 0 && i + sep.Length < title.Length)
                return (title[..i], title[(i + sep.Length)..]);
        }
        return (title, null);
    }

    public static int Levenshtein(string a, string b)
    {
        if (a.Length == 0) return b.Length;
        if (b.Length == 0) return a.Length;
        var prev = new int[b.Length + 1];
        var cur = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++) prev[j] = j;
        for (var i = 1; i <= a.Length; i++)
        {
            cur[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                cur[j] = Math.Min(Math.Min(cur[j - 1] + 1, prev[j] + 1), prev[j - 1] + cost);
            }
            (prev, cur) = (cur, prev);
        }
        return prev[b.Length];
    }

    // Wikipedia articles that can match a title but are never the work itself.
    private static readonly string[] JunkMarkers =
    {
        "list of", "liste des", "liste de", "music of", "musique de", "discography", "discographie",
        "soundtrack", "bande originale", "(disambiguation)", "(homonymie)", "filmographie", "filmography",
        "personnages de", "characters"
    };

    public static bool IsJunkArticle(string articleTitle)
    {
        var lower = articleTitle.ToLowerInvariant();
        return JunkMarkers.Any(m => lower.Contains(m, StringComparison.Ordinal));
    }

    // A "(…)" qualifier is accepted only when it names a work (or a year): "Akira (film)",
    // "Dune (roman)", "Klaus (film, 2019)" — not "Django (prénom)" or "Nana (chanteuse)".
    public static bool QualifierFits(string articleTitle)
    {
        var open = articleTitle.IndexOf(" (", StringComparison.Ordinal);
        if (open < 0) return true;
        var qualifier = Normalize(articleTitle[(open + 2)..]);
        if (qualifier.Split(' ').Any(t => t.Length == 4 && t.All(char.IsDigit))) return true;
        return WorkWords.Any(w => (" " + qualifier + " ").Contains(" " + w + " ", StringComparison.Ordinal));
    }

    private static readonly string[] WorkWords =
    {
        "film", "films", "movie", "animation", "anime", "manga", "serie", "series", "tv", "televisee", "televise",
        "television", "roman", "novel", "novella", "livre", "book", "jeu", "game", "video", "bande", "dessinee",
        "comics", "comic", "nouvelle", "conte", "saga", "franchise", "light", "webtoon", "manhwa", "oav", "ova",
        "miniserie", "miniseries", "feuilleton", "essai", "recueil", "poeme", "tableau", "painting", "oeuvre",
        "album", "cycle"
    };

    // 0 when the article's "(…)" names this kind of work ("Dune (roman)" for a book), 1 with no
    // qualifier (or a bare year), 2 when it names another kind ("Dune (film)" for a book).
    public static int KindRank(string articleTitle, ImageSearchKind kind)
    {
        var open = articleTitle.IndexOf(" (", StringComparison.Ordinal);
        if (open < 0) return 1;
        var words = Normalize(articleTitle[(open + 2)..]).Split(' ');
        var wanted = kind switch
        {
            ImageSearchKind.Film => new[] { "film", "movie" },
            ImageSearchKind.AnimatedFilm => new[] { "film", "movie", "animation", "anime" },
            ImageSearchKind.Anime => new[] { "anime", "manga", "serie", "series", "tv", "oav", "ova" },
            ImageSearchKind.TvSeries => new[] { "serie", "series", "tv", "televisee", "television", "miniserie", "miniseries", "feuilleton" },
            ImageSearchKind.Book => new[] { "roman", "novel", "novella", "livre", "book", "nouvelle", "conte", "recueil", "essai", "bande", "comics", "cycle", "saga" },
            ImageSearchKind.VideoGame => new[] { "jeu", "game" },
            _ => Array.Empty<string>()
        };
        if (words.Any(w => wanted.Contains(w))) return 0;
        return words.All(w => w.Length == 4 && w.All(char.IsDigit)) ? 1 : 2;
    }

    // True when a description quotes the whole title (at least two words) and the article shares a
    // word with it: « Klaus (film) » for "La Légende de Klaus", "parfois intitulé La Légende de Klaus".
    public static bool NamedIn(string title, string description, string articleTitle)
    {
        var q = Normalize(title);
        if (q.Split(' ').Length < 2 || q.Length < 8) return false;
        var text = " " + Normalize(System.Text.RegularExpressions.Regex.Replace(description, "<[^>]*>", " ")) + " ";
        if (!text.Contains(" " + q + " ", StringComparison.Ordinal)) return false;
        var articleWords = Key(StripQualifier(articleTitle)).Split(' ');
        return Key(title).Split(' ').Any(w => w.Length >= 3 && articleWords.Contains(w));
    }

    // True when a description (a search snippet) names this kind of work: "film d'animation",
    // "novel", "jeu vidéo"… Generic accepts anything.
    public static bool MentionsKind(string text, ImageSearchKind kind)
    {
        if (kind == ImageSearchKind.Generic) return true;
        var plain = System.Text.RegularExpressions.Regex.Replace(text, "<[^>]*>", " ");
        var words = Normalize(plain).Split(' ');
        var wanted = kind switch
        {
            ImageSearchKind.Film => new[] { "film", "films", "movie" },
            ImageSearchKind.AnimatedFilm => new[] { "animation", "animated", "anime" },
            ImageSearchKind.Anime => new[] { "anime", "manga", "animation", "animated" },
            ImageSearchKind.TvSeries => new[] { "serie", "series", "television", "televisee", "sitcom", "show" },
            ImageSearchKind.Book => new[] { "roman", "novel", "novels", "livre", "book", "books", "nouvelle", "recueil", "novella", "ecrivain", "writer", "auteur", "author", "saga", "cycle", "tome", "comics", "manga" },
            ImageSearchKind.VideoGame => new[] { "jeu", "game" },
            _ => Array.Empty<string>()
        };
        return words.Any(w => wanted.Contains(w));
    }

    // Words that mark a store item as not being the game itself (unless the user typed them).
    public static readonly string[] SideProductWords =
    {
        "soundtrack", "ost", "dlc", "demo", "artbook", "season pass", "expansion", "bundle", "prologue", "playtest"
    };

    private static readonly string[] MangaHints = { "manga", "manhwa", "manhua", "만화", "漫画", "웹툰", "webtoon" };

    public static bool HasMangaHint(string title)
    {
        var lower = " " + Normalize(title) + " ";
        return MangaHints.Any(h => lower.Contains(" " + h + " ", StringComparison.Ordinal) ||
                                   (h.Length <= 2 && title.Contains(h, StringComparison.Ordinal)));
    }

    // "Rainbow manga" → "Rainbow": the hint is the user's, never part of the title.
    public static string StripMangaHint(string title)
    {
        var words = title.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(w => !MangaHints.Contains(Normalize(w)));
        var result = string.Join(' ', words).Trim();
        return result.Length == 0 ? title : result;
    }
}
