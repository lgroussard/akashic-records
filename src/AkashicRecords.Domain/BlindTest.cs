using System.Text.RegularExpressions;

namespace AkashicRecords.Domain;

// Musique › « Blind test »: ten songs of the library to recognise from their first seconds. Same rules on the phone
// (music/BlindTest.kt): change both.

/// <summary>A song that may be asked or answered. <paramref name="Id"/>: its row in the library.</summary>
public sealed record BlindSong(int Id, string Title, string Artist, double? Seconds = null)
{
    public string ArtistKey { get; } = MusicPicker.ArtistKey(Artist);
    public BlindTitle Name { get; } = BlindTitle.Of(Title, Artist);
    /// <summary>Two files of the same song (live, remaster, clip…) are asked and offered once.</summary>
    public string Key => ArtistKey + "|" + Name.Main;
    /// <summary>A right answer: the same title, whoever sings it and whatever the version.</summary>
    public bool SameTitle(BlindSong other) => Name.Matches(other.Name);
}

/// <summary>A title as it is compared: no capitals, accents, punctuation, brackets, guests nor « Remastered 2011 ».</summary>
/// <param name="Main">The title without its artist nor its version.</param>
/// <param name="Parts">What stands between the dashes: « Artist - Title - Album » is also « Title ».</param>
public sealed partial record BlindTitle(string Main, IReadOnlyList<string> Parts)
{
    // Said about a file, not part of the name.
    private static readonly HashSet<string> Extra = ["official", "officiel", "officielle", "video", "audio", "lyrics", "lyric", "paroles", "hd", "hq", "amv", "720p", "1080p"];
    private static readonly HashSet<string> Version = [.. Extra, "remaster", "remastered", "live", "version", "edit", "mix", "remix", "clip", "acoustic", "acoustique", "mono", "stereo",
        "explicit", "bonus", "track", "instrumental", "visualizer", "visualiser", "karaoke", "demo", "ost", "original", "studio", "single", "album", "extended", "radio", "music", "only", "nightcore"];

    [GeneratedRegex(@"[(\[{（【][^)\]}）】]*([)\]}）】]|$)")] private static partial Regex Brackets();
    [GeneratedRegex(@"\s+[-–—|｜]+\s+")] private static partial Regex Dashes();
    [GeneratedRegex(@"\s(feat|ft|featuring)[.\s].*$")] private static partial Regex Guests();

    public static BlindTitle Of(string title, string artist)
    {
        var by = MusicPicker.ArtistKey(artist);
        var raw = Dashes().Split(Brackets().Replace(MusicPicker.Fold(title), " ")).Where(p => Words(p).Length > 0).ToList();
        if (raw.Count > 1 && raw.Where(p => by.Length == 0 || MusicPicker.ArtistKey(p) != by).ToList() is { Count: > 0 } others) raw = others;
        var parts = raw.Select(Clean).ToList();
        if (parts.Count == 0) return new(Words(MusicPicker.Fold(title)), []);
        var main = parts.Where((p, i) => i == 0 || !p.Split(' ').Any(Version.Contains) || !p.Split(' ').All(w => Version.Contains(w) || w.All(char.IsDigit)));
        return new(string.Join(' ', main), parts);
    }

    public bool Matches(BlindTitle other) => Main.Length > 0 && (Main == other.Main || other.Parts.Contains(Main) || Parts.Contains(other.Main));

    private static string Clean(string part)
    {
        var words = Words(Guests().Replace(part, "")).Split(' ').ToList();
        while (words.Count > 1 && Extra.Contains(words[^1])) words.RemoveAt(words.Count - 1);
        return string.Join(' ', words);
    }

    /// <summary>The words of a folded text, punctuation apart (a text without any word: as it is).</summary>
    internal static string Words(string folded)
    {
        var words = string.Join(' ', new string(folded.Select(c => char.IsLetterOrDigit(c) ? c : ' ').ToArray()).Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return words.Length > 0 ? words : folded.Trim();
    }
}

/// <summary>A finished game (table BlindTestGame, synchronised). <see cref="Source"/>: see <see cref="BlindTest"/>.</summary>
public sealed record BlindTestResult(DateTime PlayedAt, string Source, bool Hard, int Songs, int Score);

public static class BlindTest
{
    public const int SongsPerGame = 10;
    /// <summary>An artist with fewer songs than this makes no game.</summary>
    public const int MinArtistSongs = 4;
    /// <summary>Seconds heard at each step, and what the title is worth there (the artist alone: half).</summary>
    public static readonly int[] Steps = [1, 2, 4, 8, 15];
    public static readonly int[] Points = [10, 8, 6, 4, 2];

    /// <summary>What a game was drawn from, as written in the results (a mood by its name: its number differs per device).</summary>
    public const string Library = "";
    public static string ArtistSource(string artist) => "artist:" + MusicPicker.ArtistKey(artist);
    public static string MoodSource(string mood) => "mood:" + mood;

    /// <summary>The songs that can be asked: with a title, long enough for the last excerpt, each song once.</summary>
    public static List<BlindSong> Pool(IEnumerable<BlindSong> songs) => songs
        .Where(s => !string.IsNullOrWhiteSpace(s.Title) && s.Seconds is not (> 0 and < 20))
        .DistinctBy(s => s.Key).ToList();

    /// <summary>The whole pool in a random order, those <paramref name="first"/> says yes to ahead: the game takes the
    /// first ten, the others stand in for a song that cannot be played.</summary>
    public static List<BlindSong> Draw(IEnumerable<BlindSong> pool, Random random, Func<BlindSong, bool>? first = null) => pool
        .Select(s => (Song: s, Chance: random.NextDouble()))
        .OrderBy(x => first is null || first(x.Song) ? 0 : 1).ThenBy(x => x.Chance).Select(x => x.Song).ToList();

    /// <summary>Where the excerpt starts, in seconds: once the song is under way (between a quarter and half of it), or
    /// « Mode difficile » anywhere. <paramref name="spot"/>: the chance, from 0 to 1.</summary>
    public static double StartAt(double seconds, bool hard, double spot)
    {
        var last = Math.Max(0, seconds - Steps[^1]);
        return hard ? last * spot : Math.Min(last, seconds * (0.25 + 0.25 * spot));
    }

    /// <summary>
    /// The titles offered for what is typed (accents, capitals and punctuation do not count): titles beginning with it, then
    /// titles with a word beginning with it, then titles holding it, then artists, then title and artist together. Each song once.
    /// </summary>
    public static List<BlindSong> Suggest(IEnumerable<BlindSong> songs, string typed, int max, Func<BlindSong, bool>? skip = null)
    {
        var q = BlindTitle.Words(MusicPicker.Fold(typed));
        if (q.Length == 0) return [];
        var joined = q.Replace(" ", ""); // « dont stop » finds « Don't Stop »
        var words = q.Split(' ');
        int Rank(BlindSong s)
        {
            var title = BlindTitle.Words(MusicPicker.Fold(s.Title));
            var closed = title.Replace(" ", "");
            if (closed.StartsWith(joined, StringComparison.Ordinal)) return 0;
            if (title.Contains(" " + q, StringComparison.Ordinal)) return 1;
            if (closed.Contains(joined, StringComparison.Ordinal)) return 2;
            var artist = BlindTitle.Words(MusicPicker.Fold(s.Artist));
            if (artist.Contains(q, StringComparison.Ordinal)) return 3;
            var both = $" {title} {artist}";
            return words.All(w => both.Contains(" " + w, StringComparison.Ordinal)) ? 4 : 5;
        }
        return songs.Select(s => (Song: s, Rank: Rank(s))).Where(x => x.Rank < 5 && skip?.Invoke(x.Song) != true)
            .OrderBy(x => x.Rank).ThenBy(x => MusicPicker.Fold(x.Song.Title), StringComparer.Ordinal).Select(x => x.Song)
            .DistinctBy(s => s.Key).Take(max).ToList();
    }

    /// <summary>The best score for the same choice, the same mode and as many songs; null: never played.</summary>
    public static int? Record(IEnumerable<BlindTestResult> results, string source, bool hard, int songs) =>
        results.Where(r => r.Source == source && r.Hard == hard && r.Songs == songs).Select(r => (int?)r.Score).Max();

    /// <summary>The artists a game can be made of (enough songs in the pool), the most present first; <paramref name="typed"/>
    /// keeps those holding it.</summary>
    public static List<(string Name, int Songs)> Artists(IEnumerable<BlindSong> pool, string typed, int max)
    {
        var q = MusicPicker.Fold(typed);
        return pool.Where(s => s.ArtistKey.Length > 0).GroupBy(s => s.ArtistKey)
            .Where(g => g.Count() >= MinArtistSongs && g.Key.Contains(q, StringComparison.Ordinal))
            .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).Take(max)
            // The spelling without guests (« Léna Orval », not « Léna Orval feat. … »).
            .Select(g => (g.Select(s => s.Artist.Trim()).MinBy(a => a.Length)!, g.Count())).ToList();
    }

    /// <summary>The line under the choices.</summary>
    public static string PoolText(int songs) =>
        songs == 0 ? "Aucun morceau à faire deviner ici."
        : songs < SongsPerGame ? $"{SongsText(songs)} : la partie en aura {songs}."
        : $"{SongsText(songs)} : la partie en tire {SongsPerGame} au hasard.";

    public static string PointsText(int points) => points is 0 or 1 ? $"{points} point" : $"{points} points";
    public static string SongsText(int songs) => songs == 1 ? "1 morceau" : $"{songs} morceaux";
}

/// <summary>One answer: null song = « Passer ».</summary>
public sealed record BlindGuess(int Step, BlindSong? Song, bool GoodArtist);

/// <summary>One song of a game.</summary>
public sealed class BlindRound(BlindSong song, bool artistCounts)
{
    private readonly List<BlindGuess> _guesses = [];
    private int _half;

    public BlindSong Song { get; } = song;
    /// <summary>Where in the song its excerpts are taken (see <see cref="BlindTest.StartAt"/>): the same for the five.</summary>
    public double Spot { get; } = Random.Shared.NextDouble();
    public IReadOnlyList<BlindGuess> Guesses => _guesses;
    /// <summary>The excerpt being heard (index in <see cref="BlindTest.Steps"/>).</summary>
    public int Step { get; private set; }
    /// <summary>The step the title was found at.</summary>
    public int? FoundAt { get; private set; }
    public bool Done { get; private set; }
    /// <summary>Kept once the song is over: the title's points, or half of those of the moment the artist was given.</summary>
    public int Points => !Done ? 0 : Math.Max(_half, FoundAt is { } at ? BlindTest.Points[at] : 0);
    public bool ArtistFound => _half > 0;

    public void Pass() => Answer(null);

    public void Answer(BlindSong? guess)
    {
        if (Done) return;
        if (guess?.SameTitle(Song) == true)
        {
            FoundAt = Step;
            Done = true;
            return;
        }
        var artist = artistCounts && guess is not null && guess.ArtistKey.Length > 0 && guess.ArtistKey == Song.ArtistKey;
        if (artist && _half == 0) _half = BlindTest.Points[Step] / 2;
        _guesses.Add(new BlindGuess(Step, guess, artist));
        if (Step == BlindTest.Steps.Length - 1) Done = true;
        else Step++;
    }

    /// <summary>« Trouvé en 4 s : 6 points ».</summary>
    public string ResultText =>
        FoundAt is { } at && BlindTest.Points[at] >= _half ? $"Trouvé en {BlindTest.Steps[at]} s : {BlindTest.PointsText(Points)}"
        : _half > 0 ? $"Bon artiste : {BlindTest.PointsText(Points)}"
        : "Pas trouvé";

    /// <summary>The same in the list of the end: « 4 s », « bon artiste », « pas trouvé ».</summary>
    public string ShortText => FoundAt is { } at && BlindTest.Points[at] >= _half ? $"{BlindTest.Steps[at]} s" : _half > 0 ? "bon artiste" : "pas trouvé";
}

/// <summary>A game: the songs of <paramref name="drawn"/> (see <see cref="BlindTest.Draw"/>), one after the other.</summary>
public sealed class BlindTestGame
{
    private readonly bool _artistCounts;
    private readonly Queue<BlindSong> _reserve;
    private readonly List<BlindRound> _rounds;

    /// <param name="drawn">The songs, in order.</param>
    /// <param name="artistCounts">False when every song is by the same artist: naming them is no answer.</param>
    public BlindTestGame(IReadOnlyList<BlindSong> drawn, bool artistCounts)
    {
        _artistCounts = artistCounts;
        _rounds = drawn.Take(BlindTest.SongsPerGame).Select(s => new BlindRound(s, artistCounts)).ToList();
        _reserve = new(drawn.Skip(BlindTest.SongsPerGame));
    }

    public IReadOnlyList<BlindRound> Rounds => _rounds;
    public int Index { get; private set; }
    public BlindRound? Current => Index < _rounds.Count ? _rounds[Index] : null;
    public bool Over => Index >= _rounds.Count;
    public int Score => _rounds.Sum(r => r.Points);
    public int MaxScore => _rounds.Count * BlindTest.Points[0];
    /// <summary>The songs answered: all of them at the end, fewer when stopped.</summary>
    public IEnumerable<BlindRound> Played => _rounds.Where(r => r.Done);

    public void Next()
    {
        if (Current is { Done: true }) Index++;
    }

    /// <summary>The song cannot be played: another takes its place, or the game has one song fewer.</summary>
    public void Replace()
    {
        if (Current is not { Done: false }) return;
        if (_reserve.TryDequeue(out var other)) _rounds[Index] = new BlindRound(other, _artistCounts);
        else _rounds.RemoveAt(Index);
    }
}
