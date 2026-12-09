namespace AkashicRecords.Domain;

/// <summary>
/// The « Envies » lists of Collections besides « À voir »: À lire, À jouer, À acheter. One synced table (WishItem), each
/// row in one list; its stable key for the sync is CreatedAt (never the row id). List and Kind are stored as the codes
/// below (text), the same on the phone (data/Wishes.kt, collections/Wishes.kt). Priority: 1 « un jour », 2 « envie de »,
/// 3 « absolument » (as WatchPriority). Shared cases: tests/collections-rules.tsv (« wishdone », « wishtoread », « wishpick »).
/// </summary>
public sealed class WishItem
{
    public int Id { get; set; }
    public required string List { get; set; }
    public required string Title { get; set; }
    public required string Kind { get; set; }
    public int Priority { get; set; } = 2;
    public string? CoverImagePath { get; set; }
    public string Note { get; set; } = string.Empty;
    public string CreatedAt { get; set; } = string.Empty;
    public string UpdatedAt { get; set; } = string.Empty;
}

public static class WishLists
{
    public const string Read = "Lire", Play = "Jouer", Buy = "Acheter";

    public static readonly IReadOnlyList<string> All = [Read, Play, Buy];

    // Kinds (code, label).
    public const string Livre = "Livre", Manga = "Manga", Bd = "BD", JeuVideo = "JeuVideo", JeuSociete = "JeuSociete",
        Artbook = "Artbook", Jeu = "Jeu", Objet = "Objet", Autre = "Autre";

    public static IReadOnlyList<string> Kinds(string list) => list switch
    {
        Read => [Livre, Manga, Bd],
        Play => [JeuVideo, JeuSociete],
        _ => [Livre, Manga, Bd, Artbook, Jeu, Objet, Autre],
    };

    public static string KindLabel(string kind) => kind switch
    {
        Livre => "Livre", Manga => "Manga", Bd => "BD", JeuVideo => "Jeu vidéo", JeuSociete => "Jeu de société",
        Artbook => "Artbook", Jeu => "Jeu", Objet => "Objet", Autre => "Autre",
        _ => kind,
    };

    /// <summary>« À lire », « À jouer », « À acheter ».</summary>
    public static string Label(string list) => list switch { Read => "À lire", Play => "À jouer", _ => "À acheter" };

    /// <summary>The verb of the priorities: « Envie de lire », « À lire absolument »…</summary>
    private static string Verb(string list) => list switch { Read => "lire", Play => "jouer", _ => "acheter" };

    public static string PriorityLabel(string list, int priority) => priority switch
    {
        >= 3 => $"À {Verb(list)} absolument",
        <= 1 => $"À {Verb(list)} un jour",
        _ => list == Buy ? "Envie d'acheter" : $"Envie de {Verb(list)}",
    };

    /// <summary>« Lu ✓ », « Joué ✓ », « Acheté ✓ ».</summary>
    public static string DoneLabel(string list) => list switch { Read => "Lu ✓", Play => "Joué ✓", _ => "Acheté ✓" };

    /// <summary>The hero's kicker for this list's pick: « À lire », « À jouer », « Envie du moment ».</summary>
    public static string PickKicker(string list) => list switch { Read => "À lire", Play => "À jouer", _ => "Envie du moment" };

    /// <summary>The ranked list « Lu ✓ » / « Joué ✓ » files the item in (a manga in Anime/manga, every other read in
    /// Livres, every game in Jeux vidéo); null for « Acheté ✓ », which files nothing.</summary>
    public static ArtworkCategory? DoneCategory(string list, string kind) => list switch
    {
        Read => kind == Manga ? ArtworkCategory.Anime : ArtworkCategory.Livre,
        Play => ArtworkCategory.VideoGame,
        _ => null,
    };

    /// <summary>« Acheté ✓ » on a book, a manga or a BD offers to put it in « À lire ».</summary>
    public static bool OffersToRead(string list, string kind) => list == Buy && kind is Livre or Manga or Bd;

    /// <summary>The list whose pick a ranked list's « Nouveau » header shows: Livres → À lire, Jeux vidéo → À jouer.</summary>
    public static string? ForArtworkCategory(ArtworkCategory category) => category switch
    {
        ArtworkCategory.Livre => Read,
        ArtworkCategory.VideoGame => Play,
        _ => null,
    };

    /// <summary>The day's pick of a list: TonightPick's rule (CreatedAt, Title, Priority), the same on the phone.</summary>
    public static WishItem? Pick(IEnumerable<WishItem> items, DateOnly day, int shift = 0) =>
        TonightPick.Pick(items, w => w.CreatedAt, w => w.Title, w => w.Priority, day.DayNumber - new DateOnly(1970, 1, 1).DayNumber, shift);
}
