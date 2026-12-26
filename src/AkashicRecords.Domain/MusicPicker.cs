using System.Globalization;
using System.Text;

namespace AkashicRecords.Domain;

/// <summary>One listen: what sounded, when, and whether it was skipped (left before <see cref="MusicPicker.SkipSeconds"/>).</summary>
public sealed record MusicListen(string Artist, string Title, DateTime PlayedAt, bool Skipped);

/// <summary>
/// What the listens say about a title and an artist: how often it was skipped or heard through, and when last.
/// Built from the MusicListen rows (both devices, synced) and kept up to date by the player as songs end.
/// </summary>
public sealed class MusicListenStats
{
    private readonly Dictionary<string, (int Skips, int Heard, DateTime Last)> _tracks = new();
    private readonly Dictionary<string, (int Skips, int Plays)> _artists = new();

    public MusicListenStats(IEnumerable<MusicListen>? listens = null)
    {
        if (listens is null) return;
        foreach (var l in listens) Add(l);
    }

    public void Add(MusicListen listen)
    {
        var key = MusicPicker.TrackKey(listen.Artist, listen.Title);
        _tracks.TryGetValue(key, out var t);
        _tracks[key] = (t.Skips + (listen.Skipped ? 1 : 0), t.Heard + (listen.Skipped ? 0 : 1), listen.PlayedAt > t.Last ? listen.PlayedAt : t.Last);
        var artist = MusicPicker.ArtistKey(listen.Artist);
        if (artist.Length == 0) return;
        _artists.TryGetValue(artist, out var a);
        _artists[artist] = (a.Skips + (listen.Skipped ? 1 : 0), a.Plays + 1);
    }

    public (int Skips, int Heard, DateTime Last) Track(string artist, string title) =>
        _tracks.TryGetValue(MusicPicker.TrackKey(artist, title), out var t) ? t : default;

    public (int Skips, int Plays) Artist(string artist) =>
        _artists.TryGetValue(MusicPicker.ArtistKey(artist), out var a) ? a : default;
}

/// <summary>
/// Picks the next suggestion of the chain (« Enchaîner ») from a pool of candidates ranked by relevance
/// (the iTunes/MusicBrainz order). Rules, same on the phone (music/MusicPicker.kt):
///   * never a song already heard in this run, nor one heard in the last 24 h;
///   * the artist the run started from comes back now and then: once enough other songs went by since its last
///     one (<see cref="SeedArtistGap"/>, set by « Fidélité à l'artiste »), never twice in a row;
///   * any other artist waits <see cref="ArtistGap"/> songs before coming back;
///   * the listens weigh in: a song skipped more often than heard is pushed far down, an artist mostly skipped is
///     pushed down a little, a song heard through or in the library is brought up.
/// When the rules leave nothing, the artist rules give way first, then the 24 h one (never the « this run » one).
/// </summary>
public static class MusicPicker
{
    /// <summary>A song left before this many seconds counts as skipped.</summary>
    public const double SkipSeconds = 30;
    /// <summary>« Fidélité à l'artiste » (Réglages, 0-10): how often the starting artist comes back. 0 = never (only when nothing
    /// else is left), 10 = every other song; 7 (default) = after 4 other songs, about one song in five.</summary>
    public const int DefaultFidelity = 7;
    public static int SeedArtistGap(int fidelity) => fidelity <= 0 ? int.MaxValue : 11 - Math.Min(10, fidelity);
    public const int ArtistGap = 3;
    public static readonly TimeSpan RecentlyHeard = TimeSpan.FromHours(24);

    public sealed record Context(
        string SeedArtist,
        // Artists of the songs played in this run, oldest first.
        IReadOnlyList<string> RunArtists,
        Func<string, string, bool> HeardInRun,
        Func<string, string, bool> InLibrary,
        MusicListenStats Stats,
        DateTime Now,
        int Fidelity = DefaultFidelity);

    /// <summary>Index in <paramref name="pool"/> of the song to play next, or -1 when none can.</summary>
    public static int Pick(IReadOnlyList<(string Artist, string Title)> pool, Context ctx)
    {
        var best = Best(pool, ctx, artistRules: true, recentRule: true);
        if (best < 0) best = Best(pool, ctx, artistRules: false, recentRule: true);
        if (best < 0) best = Best(pool, ctx, artistRules: false, recentRule: false);
        return best;
    }

    private static int Best(IReadOnlyList<(string Artist, string Title)> pool, Context ctx, bool artistRules, bool recentRule)
    {
        var seed = ArtistKey(ctx.SeedArtist);
        var run = ctx.RunArtists.Select(ArtistKey).ToList();
        var sinceSeed = seed.Length == 0 ? int.MaxValue : SongsSince(run, seed);
        int best = -1;
        double bestScore = 0;
        for (var i = 0; i < pool.Count; i++)
        {
            var (artist, title) = pool[i];
            if (ctx.HeardInRun(artist, title)) continue;
            var track = ctx.Stats.Track(artist, title);
            if (recentRule && track.Last != default && ctx.Now - track.Last < RecentlyHeard) continue;

            var a = ArtistKey(artist);
            var isSeed = seed.Length > 0 && a == seed;
            if (artistRules && a.Length > 0)
            {
                if (isSeed ? sinceSeed < SeedArtistGap(ctx.Fidelity) : SongsSince(run, a) < ArtistGap) continue;
            }

            // Relevance from the pool's order (first = closest).
            var score = 1.0 - (double)i / Math.Max(1, pool.Count);
            if (track.Skips > track.Heard) score *= 0.15;
            else if (track.Heard > 0) score *= 1.3;
            var stats = ctx.Stats.Artist(artist);
            if (stats.Plays >= 3 && stats.Skips * 2 > stats.Plays) score *= 0.5;
            if (ctx.InLibrary(artist, title)) score *= 1.15;
            // Its turn has come: the seed artist is played now rather than pushed back again.
            if (isSeed && artistRules) score *= 1.6;

            if (best < 0 || score > bestScore) { best = i; bestScore = score; }
        }
        return best;
    }

    // Songs since the last one by this artist (int.MaxValue when none in the run).
    private static int SongsSince(List<string> run, string artist)
    {
        for (var i = run.Count - 1; i >= 0; i--)
            if (run[i] == artist) return run.Count - 1 - i;
        return int.MaxValue;
    }

    /// <summary>The main artist, for comparing: lower case, no accents, « The » and featured acts dropped.</summary>
    public static string ArtistKey(string? artist)
    {
        var a = Fold(artist);
        foreach (var cut in new[] { " feat. ", " feat ", " ft. ", " ft ", " featuring ", ", ", " & ", " x ", " et ", " / " })
        {
            var at = a.IndexOf(cut, StringComparison.Ordinal);
            if (at > 0) a = a[..at];
        }
        if (a.StartsWith("the ", StringComparison.Ordinal)) a = a[4..];
        return a.Trim();
    }

    public static string TrackKey(string? artist, string? title) => ArtistKey(artist) + "|" + Fold(title);

    internal static string Fold(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return string.Empty;
        var d = s.Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(d.Length);
        foreach (var c in d)
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) sb.Append(c);
        return sb.ToString().Normalize(NormalizationForm.FormC);
    }
}
