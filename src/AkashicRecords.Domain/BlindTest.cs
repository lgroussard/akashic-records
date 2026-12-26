namespace AkashicRecords.Domain;

// Musique › « Blind test »: ten songs of the library to recognise from their first seconds. Same rules on the phone
// (music/BlindTest.kt): change both.

/// <summary>A song that may be asked or answered. <paramref name="Id"/>: its row in the library.</summary>
public sealed record BlindSong(int Id, string Title, string Artist, double? Seconds = null)
{
    /// <summary>Two files of the same song are the same answer.</summary>
    public string Key { get; } = MusicPicker.TrackKey(Artist, Title);
    public string ArtistKey { get; } = MusicPicker.ArtistKey(Artist);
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

    /// <summary>Where the excerpt starts, in seconds: at the beginning, or « Mode difficile » in the middle.</summary>
    public static double StartAt(double seconds, bool hard) => hard ? Math.Max(0, Math.Min(seconds / 2, seconds - Steps[^1])) : 0;

    /// <summary>
    /// The titles offered for what is typed (accents and capitals do not count): titles beginning with it, then titles
    /// with a word beginning with it, then titles holding it, then artists. Each song once.
    /// </summary>
    public static List<BlindSong> Suggest(IEnumerable<BlindSong> songs, string typed, int max, Func<BlindSong, bool>? skip = null)
    {
        var q = MusicPicker.Fold(typed);
        if (q.Length == 0) return [];
        int Rank(BlindSong s)
        {
            var title = MusicPicker.Fold(s.Title);
            if (title.StartsWith(q, StringComparison.Ordinal)) return 0;
            for (var at = title.IndexOf(q, StringComparison.Ordinal); at >= 0; at = title.IndexOf(q, at + 1, StringComparison.Ordinal))
                if (!char.IsLetterOrDigit(title[at - 1])) return 1;
            if (title.Contains(q, StringComparison.Ordinal)) return 2;
            return MusicPicker.Fold(s.Artist).Contains(q, StringComparison.Ordinal) ? 3 : 4;
        }
        return songs.Select(s => (Song: s, Rank: Rank(s))).Where(x => x.Rank < 4 && skip?.Invoke(x.Song) != true)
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
        if (guess?.Key == Song.Key)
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
