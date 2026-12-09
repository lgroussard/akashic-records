using System.Text.RegularExpressions;

namespace AkashicRecords.Domain;

/// <summary>
/// The title and artist a track is stored under, from a downloaded file's name. A file is named after the YouTube
/// video (« Dasha - Austin (Official Music Video) [FyjnbSsZ2tc] »), so the library showed the video's name and no
/// artist. Here: the video id, track numbers and video-only words (« (Official Video) », « (Lyrics) », « +lyrics »)
/// go; « Artist - Title » is split when the artist can be told; shouted titles and web slugs are written normally.
///
/// Gentle on purpose: what is not clearly noise stays (« (Remix) », « (Live) », « feat. … », « (Main Theme) »), and
/// a title that cannot be split is left whole. Used where a track is added (the server's downloads, the PC's and the
/// phone's scans) and once over the library. The phone has the same rules (music/MusicTitles.kt); the cases both
/// must pass are in tests/music-titles.tsv. The hub links this file (it references no other project).
/// </summary>
#if AKASHIC_HUB
internal // linked into the hub: kept to itself, a test that references both would see two otherwise
#else
public
#endif
static class MusicTitles
{
    /// <param name="raw">The file name without its extension.</param>
    /// <param name="artistHint">An artist the file came with (tags, yt-dlp): may be the channel, not the artist.</param>
    /// <param name="album">The folder (the apps' album): often named after the artist.</param>
    /// <param name="knownArtists">Artists already in the library.</param>
    /// <param name="hintIsArtist">The hint is the artist for sure (yt-dlp's « artist » field), not maybe a channel.</param>
    public static (string Title, string Artist) Tidy(string raw, string? artistHint = null, string? album = null,
        IEnumerable<string>? knownArtists = null, bool hintIsArtist = false)
    {
        var t = WithoutId(raw);
        // A converter site's stamp (« y2mate.com - … ») or a quality tag ahead (« HD - … »).
        t = Regex.Replace(t, @"^(([a-z0-9]+\.(com|cc|net|io|org|to))|hd|hq)\s*[-–]\s*", "", RegexOptions.IgnoreCase);
        // A web slug (« knockin-on-heavens-door », « parov_stelar_chambermaid_swing »): words back.
        if (!t.Contains(' ') && t.Count(c => c is '-' or '_') >= 2)
        {
            t = t.Replace('_', ' ').Replace('-', ' ');
            // A trailing code (« … 1359254286697432066 », « … 7fvg6XIByoK »): letters and digits mixed, or digits only.
            t = Regex.Replace(t, @"(\s+(?=\S*\d)[A-Za-z0-9]{8,})+\s*$", "");
            t = Capital(t.Trim());
        }
        t = Regex.Replace(t, @"^\d{1,3}\s*[.\-_–)]\s*(?=\S)", "");                 // « 12. », « 6.», « 15_ », « 07 - »
        t = Regex.Replace(t, @"[\(\[]([^\)\]]*)[\)\]]", m => IsNoise(m.Groups[1].Value) ? " " : m.Value);
        // The same words left bare at the end (« … +lyrics », « … -- Lyrics », « … HD »), cut at a word's edge.
        t = Regex.Replace(t, @"((\s*(\+|--|-|–|\||//)\s*|\s+)(" + TrailingWords + @"))+\s*$", "", RegexOptions.IgnoreCase);
        t = Squeeze(t);

        var hint = ArtistFromChannel(artistHint);
        var parts = Regex.Split(t, @"\s+[-–—]\s+").Select(p => p.Trim()).Where(p => p.Length > 0).ToList();
        string title = t, artist = "";
        if (parts.Count >= 2)
        {
            // Which part is the artist: the one the file came with, the folder, an artist already in the library.
            var at = -1;
            var spelled = "";
            foreach (var candidate in Candidates(hint, album, knownArtists))
            {
                at = parts.FindIndex(p => Same(p, candidate));
                if (at >= 0) { spelled = candidate; break; }
            }
            // Else YouTube's usual « Artist - Title », when there are just two parts and neither reads as a
            // soundtrack or a work (« Genshin Impact OST - … », « Enter Pharloom - Hollow Knight Silksong OST »).
            if (at < 0 && parts.Count == 2 && !hintIsArtist && !parts.Any(NotAnArtist.IsMatch) && !parts[0].Contains('(')) at = 0;
            if (at >= 0)
            {
                artist = Better(parts[at], spelled);
                title = string.Join(" - ", parts.Where((_, i) => i != at));
            }
        }
        else
        {
            // The artist glued ahead without « - » (« Thousand Foot Krutch-Rawk Fist », « Beth crowley gone »): only
            // with the file's own artist or folder, a library-wide name would cut too many titles.
            foreach (var candidate in Candidates(hint, album, null).Where(c => c.Length >= 4))
            {
                var m = Regex.Match(t, @"^" + Regex.Escape(candidate) + @"\s*[-–:]?\s+|^" + Regex.Escape(candidate) + @"\s*[-–:]\s*",
                    RegexOptions.IgnoreCase);
                if (!m.Success || m.Length >= t.Length) continue;
                artist = Better(t[..candidate.Length], candidate);
                title = Capital(t[m.Length..]);
                break;
            }
        }
        // A hint that is the real artist (a « - Topic » channel, tags) even though the title does not name it.
        if (artist.Length == 0 && hint.Length > 0 && (hintIsArtist || IsArtistChannel(artistHint))) { artist = hint; title = t; }
        title = Calm(Squeeze(title));
        artist = Calm(Squeeze(artist));
        return (title.Length > 0 ? title : WithoutId(raw), artist);
    }

    /// <summary>
    /// The whole library at once (the one-off pass over tracks added before this existed): the tracks whose title or
    /// artist would change, with their new ones. Two rounds: the first finds the artists the library names at least
    /// twice, the second uses them to tell « Title - Artist » apart. An artist already set is never emptied.
    /// </summary>
    public static IReadOnlyList<(int Id, string Title, string Artist)> TidyLibrary(
        IReadOnlyCollection<(int Id, string Title, string Artist, string Album)> tracks)
    {
        var known = tracks.Select(t => Tidy(t.Title, t.Artist, t.Album).Artist).Concat(tracks.Select(t => t.Artist))
            .Where(a => a.Length > 0).GroupBy(a => a.ToLowerInvariant()).Where(g => g.Count() >= 2).Select(g => g.First()).ToList();
        var changes = new List<(int, string, string)>();
        foreach (var t in tracks)
        {
            var (title, artist) = Tidy(t.Title, t.Artist, t.Album, known);
            if (artist.Length == 0) artist = t.Artist;
            if (title != t.Title || artist != t.Artist) changes.Add((t.Id, title, artist));
        }
        return changes;
    }

    /// <summary>The file name without yt-dlp's « [videoid] ».</summary>
    public static string WithoutId(string raw) => Regex.Replace(raw.Trim(), @"\s*\[[A-Za-z0-9_-]{11}\]\s*$", "").Trim();

    // Words that only describe the video, not the song.
    private const string NoiseWords =
        @"official\s+(music\s+|lyrics?\s+)?(video|audio|clip|visuali[sz]er)|clip\s+officiel|vid[ée]o\s*clip\s+officiel|" +
        @"videoclip\s+oficial|vid[ée]o\s+officielle|(video|vid[ée]o|clip|audio)\s+(oficial|officiel|official)|audio\s+officiel|music\s+video|lyrics?\s+video|audio\s+only|" +
        @"with\s+lyrics|lyrics?|paroles|hd|hq|4k";

    // Those that may stand bare at the end. Not « paroles » (« Paroles, paroles »), not « audio » or « video ».
    private const string TrailingWords =
        @"official\s+(music\s+|lyrics?\s+)?(video|audio|clip)|clip\s+officiel|music\s+video|lyrics?\s+video|" +
        @"audio\s+only|with\s+lyrics|lyrics?|hd|hq|4k";

    private static readonly Regex Noise = new(@"^\s*(" + NoiseWords + @"|official|officiel|audio|video|vidéo|clip|mv|visuali[sz]er|explicit)\s*$",
        RegexOptions.IgnoreCase);

    private static bool IsNoise(string inside) =>
        Noise.IsMatch(inside) || Regex.IsMatch(inside, @"^\s*(official|officiel|oficial)\b.*\b(video|vidéo|audio|clip)\b", RegexOptions.IgnoreCase);

    private static readonly Regex NotAnArtist = new(
        @"\b(ost|soundtrack|bande\s+originale|opening|ending|theme|amv|piano|tutorial|cover|full\s+album)\b",
        RegexOptions.IgnoreCase);

    // A channel name standing for the artist: « Arctic Monkeys - Topic », « ArcticMonkeysVEVO ».
    private static bool IsArtistChannel(string? name) => name is not null && Regex.IsMatch(name, @"(?i)(vevo|\s-\s*topic)\s*$");

    private static string ArtistFromChannel(string? name)
    {
        var a = (name ?? "").Trim();
        if (a is "<unknown>") return "";
        a = Regex.Replace(a, @"(?i)\s*(vevo|\s-\s*topic)$", "").Trim();
        if (!a.Contains(' ')) a = Regex.Replace(a, @"(?<=\p{Ll})(?=\p{Lu})", " ");   // « ArcticMonkeys » → words
        return a;
    }

    // Where the artist may come from, best first. A folder named after a genre (« amv », « piano ») is not one.
    private static IEnumerable<string> Candidates(string hint, string? album, IEnumerable<string>? known) =>
        new[] { hint, album ?? "" }.Where(c => c.Trim().Length > 0 && !NotAnArtist.IsMatch(c)).Concat(known ?? []);

    // The nicer spelling of the same name: « Terumasa Hino » over « terumasa hino »; all lowercase gets capitals.
    private static string Better(string part, string candidate)
    {
        static int Capitals(string s) => s.Split(' ').Count(w => w.Length > 0 && char.IsUpper(w[0]));
        var s = Capitals(candidate) > Capitals(part) ? candidate.Trim() : part;
        // Hardly any capitals (« beth crowley », « Beth crowley »): each word gets one. « Greta van Fleet » stays.
        var words = s.Split(' ').Count(w => w.Any(char.IsLetter));
        return Capitals(s) * 2 > words ? s : string.Join(' ', s.Split(' ').Select(Capital));
    }

    private static string Fold(string s) => new(s.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

    private static bool Same(string part, string candidate)
    {
        var x = Fold(part);
        var y = Fold(candidate);
        return y.Length >= 2 && x == y;
    }

    private static string Squeeze(string s) => Regex.Replace(s, @"\s+", " ").Trim().Trim('-', '–', '—', '|', ' ');

    private static string Capital(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    // « TONES AND I » → « Tones And I »: only words in capitals of a part with two words or more.
    private static string Calm(string s)
    {
        var words = s.Split(' ');
        var letters = words.Where(w => w.Any(char.IsLetter)).ToList();
        if (letters.Count < 2 || letters.Any(w => w.Any(char.IsLower))) return s;
        return string.Join(' ', words.Select(w => w.Length <= 1 ? w : w[0] + w[1..].ToLowerInvariant()));
    }
}
