namespace AkashicRecords.Sync;

/// <summary>
/// The columns holding the path of a file of the app folder: one list for the PC (AkashicCatalog.FileColumns, what
/// FileSync sends and fetches) and the hub (HubStore.FileColumns, what its clean-up keeps), compiled into both (the hub
/// links this file). A column missing here would let the hub remove files still in use, after the grace period. The
/// phone keeps the same list in android/.../sync/AkashicCatalog.kt; the Sync smoke test (part 0) checks it, and that
/// every file-like column of the PC's schema is on it. No dependency here: the hub compiles this file alone.
/// </summary>
internal static class FileColumnList
{
    public static readonly IReadOnlyList<(string Table, string Column)> All =
    [
        ("Recipe", "CoverImagePath"), ("Artwork", "CoverImagePath"), ("WatchlistItem", "CoverImagePath"), ("WishItem", "CoverImagePath"),
        ("Poem", "ImagePath"), ("JournalPhoto", "ImagePath"), ("Photo", "ImagePath"), ("CanvasElement", "ImagePath"),
        ("RefImage", "ImagePath"), ("Book", "FilePath"), ("Book", "CoverPath"), ("Ticket", "FilePath"),
        ("MusicTrack", "FilePath"), ("MusicTrack", "CoverImagePath"),
        ("LadderTool", "IconPath"), ("LadderShot", "ImagePath"), ("SketchSession", "SheetPath"),
    ];
}
