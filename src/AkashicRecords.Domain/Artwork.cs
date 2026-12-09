namespace AkashicRecords.Domain;

public enum ArtworkCategory
{
    Film,
    FilmAnimation,
    Anime,
    Livre,
    VideoGame,
    // Appended last on purpose: Category persists as its int, so existing rows keep their meaning.
    TvSeries
}

// Personal "how much do I want to keep this in mind" ranking - not an objective quality score.
public enum Tier
{
    S,
    A,
    B,
    C,
    D
}

// Priority of a title in « À voir » (WatchlistItem.Priority) - the day's pick (TonightPick) prefers
// higher buckets (Need > Want > Should). None is unused. (Artwork.WatchPriority, an older place for it, is gone; its
// column stays in the table, always 0.)
public enum WatchPriority
{
    None = 0,
    ShouldWatchSomeday = 1,
    WantToWatch = 2,
    NeedToWatch = 3
}

public sealed class Artwork
{
    public int Id { get; set; }
    public required string Title { get; set; }
    public ArtworkCategory Category { get; set; }
    public Tier Tier { get; set; }
    public DateTime CreatedAt { get; set; }
    // Path (relative to the exe folder) to a cover image shown on the tier list instead of the title text.
    public string? CoverImagePath { get; set; }
}
