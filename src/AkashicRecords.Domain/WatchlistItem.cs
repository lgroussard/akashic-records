namespace AkashicRecords.Domain;

// Titles the user wants to watch (kept separate from the watched Collections tier lists): films, animated films, and
// since 2026-12 series and animes. Stored as its int (Film 0, FilmAnimation 1, Series 2, Anime 3), the same ordinals on
// the phone. The Film du jour widget only ever picks Film / FilmAnimation (FilmPicks, TonightPick.Kinds).
public enum WatchlistCategory
{
    Film,
    FilmAnimation,
    Series,
    Anime
}

public sealed class WatchlistItem
{
    public int Id { get; set; }
    public required string Title { get; set; }
    public WatchlistCategory Category { get; set; }
    // Reuses WatchPriority (Should/Want/Need) to weight the daily pick; None is unused here.
    public WatchPriority Priority { get; set; } = WatchPriority.WantToWatch;
    public string? CoverImagePath { get; set; }
    public DateTime AddedAt { get; set; }
    // AddedAt exactly as stored (and synced): the stable key « Ce soir » sorts by (TonightPick), the same on the phone.
    public string AddedAtText { get; set; } = string.Empty;

    /// <summary>The ranked list « Vu ✓ » files it in: Films, Films d'animation, Séries, Anime/manga. Same on the phone
    /// (collections/Watchlist.kt watchedCategory; tests/collections-rules.tsv « watchmove »).</summary>
    public static ArtworkCategory SeenCategory(WatchlistCategory category) => category switch
    {
        WatchlistCategory.FilmAnimation => ArtworkCategory.FilmAnimation,
        WatchlistCategory.Series => ArtworkCategory.TvSeries,
        WatchlistCategory.Anime => ArtworkCategory.Anime,
        _ => ArtworkCategory.Film,
    };

    public static string Label(WatchlistCategory category) => category switch
    {
        WatchlistCategory.FilmAnimation => "Film d'animation",
        WatchlistCategory.Series => "Série",
        WatchlistCategory.Anime => "Anime",
        _ => "Film",
    };

    /// <summary>The « À voir » kind that feeds the « Ce soir » of a ranked list (null: that list has none).</summary>
    public static WatchlistCategory? ForArtworkCategory(ArtworkCategory category) => category switch
    {
        ArtworkCategory.Film => WatchlistCategory.Film,
        ArtworkCategory.FilmAnimation => WatchlistCategory.FilmAnimation,
        ArtworkCategory.TvSeries => WatchlistCategory.Series,
        ArtworkCategory.Anime => WatchlistCategory.Anime,
        _ => null,
    };
}
