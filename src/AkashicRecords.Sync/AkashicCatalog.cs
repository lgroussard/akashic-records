namespace AkashicRecords.Sync;

/// <summary>
/// What Akashic synchronises: every table, in an order where a table comes after the ones it points
/// at (a poem after its collection), with for each one:
///  - the columns that are row ids of other items (`Refs`, `KindRefs`): translated on the wire;
///  - what makes two rows "the same thing" when two devices each already had it (`Match…`): the
///    creation timestamp where there is one - it is written once and never edited, and the phone was
///    seeded from the PC's rows, so a copy edited on one side still carries it;
///  - nothing else: file paths ("media\recipes\x.jpg") have the same form on the PC and the phone and
///    travel as they are; the files themselves are a separate matter.
/// The phone has the same list in android/.../sync/AkashicCatalog.kt: change both together.
///
/// Music: the rows (tracks, moods, playlists) are a catalogue shared by every device; a track is
/// identified by its path under the music folder, the same on the PC and the phone. Whether a
/// track's FILE is on a device is that device's own choice (see FileSync).
///
/// Not here on purpose: DownloadItem / DownloadFolder (each device's own download queue),
/// SchemaFlag (internal).
/// </summary>
public static class AkashicCatalog
{
    /// <summary>The columns holding the path of a file of the app folder (see FileSync): one list with the hub (FileColumns.cs).</summary>
    public static IReadOnlyList<(string Table, string Column)> FileColumns => FileColumnList.All;

    /// <summary>Everything the engine synchronises: the tables below, plus the index of their files.</summary>
    public static IReadOnlyList<SyncTable> AllTables => [.. Tables, FileSync.IndexTable];

    private static Dictionary<string, string> R(params (string Column, string Target)[] refs) => refs.ToDictionary(r => r.Column, r => r.Target);

    public static readonly IReadOnlyList<SyncTable> Tables =
    [
        // ---- Journaux
        new("JournalEntry", "JournalEntry") { MatchColumn = "EntryDate", MatchPrefix = 10 }, // one entry per day
        // VersionOfId: the first version of the same dish. Optional, as Photo's below.
        new("Recipe", "Recipe") { Refs = R(("VersionOfId", "Recipe")), MatchColumns = ["CreatedAt"] },
        new("Recueil", "Recueil") { MatchColumns = ["CreatedAt"] },
        // Text and RichContent are the same poem (plain and formatted): merged as one. MobileRichContent is reserved
        // (per-word formatting on the phone), created on both sides and unused for now.
        new("Poem", "Poem") { Refs = R(("RecueilId", "Recueil")), MatchColumns = ["CreatedAt"], FieldGroups = [["Text", "RichContent"]] },
        new("JournalPhoto", "JournalPhoto") { Refs = R(("EntryId", "JournalEntry")), RequiredRefs = ["EntryId"], MatchColumns = ["EntryId", "ImagePath"] },

        // ---- Collections
        new("Artwork", "Artwork") { MatchColumns = ["CreatedAt"] },
        new("EvaluationAxis", "EvaluationAxis") { MatchColumns = ["Name"] },
        new("ArtworkEvaluation", "ArtworkEvaluation") { Refs = R(("ArtworkId", "Artwork"), ("AxisId", "EvaluationAxis")), RequiredRefs = ["ArtworkId", "AxisId"], MatchColumns = ["ArtworkId", "AxisId"] },
        new("WatchlistItem", "WatchlistItem") { MatchColumns = ["AddedAt"] },
        // « Envies » À lire / À jouer / À acheter (one table, List names the list) and Art › Inspirations.
        new("WishItem", "WishItem") { MatchColumns = ["CreatedAt"] },
        new("Inspiration", "Inspiration") { MatchColumns = ["CreatedAt"] },

        // ---- Archives
        new("PhotoAlbum", "PhotoAlbum") { MatchColumns = ["CreatedAt"] },
        // VersionOfId: the picture a photo came from (a version kept apart, a ×4 copy). Optional: when that picture goes the
        // link goes empty (ON DELETE SET NULL on the PC), the photo stays.
        new("Photo", "Photo") { Refs = R(("AlbumId", "PhotoAlbum"), ("VersionOfId", "Photo")), MatchColumns = ["ImagePath"] },

        // ---- Lecture, references (written on the phone)
        new("Book", "Book") { Refs = R(("ArtworkId", "Artwork")), MatchColumns = ["AddedAt"] },
        new("RefBoard", "RefBoard") { MatchColumns = ["CreatedAt"] },
        new("RefImage", "RefImage") { Refs = R(("BoardId", "RefBoard")), MatchColumns = ["ImagePath"] },
        // « Séance de croquis »: a session, and each picture it showed.
        new("SketchSession", "SketchSession") { MatchColumns = ["CreatedAt"] },
        new("SketchShot", "SketchShot") { Refs = R(("SessionId", "SketchSession"), ("ImageId", "RefImage")), RequiredRefs = ["SessionId", "ImageId"], MatchColumns = ["SessionId", "Position"] },

        // ---- Observations: owned by an artwork, a poem, a journal entry... (OwnerKind names the table)
        new("Observation", "Observation")
        {
            Refs = R(("ArtworkId", "Artwork")),
            KindRefs = [new KindRef("OwnerId", "OwnerKind")],
            MatchColumns = ["CreatedAt"],
        },
        new("BookHighlight", "BookHighlight") { Refs = R(("BookId", "Book"), ("ObservationId", "Observation")), RequiredRefs = ["BookId"], MatchColumns = ["CreatedAt"] },

        // ---- Organisation
        new("ArtisticProject", "ArtisticProject") { MatchColumns = ["CreatedAt"] },
        new("CanvasElement", "CanvasElement") { Refs = R(("ProjectId", "ArtisticProject"), ("ObservationId", "Observation")), RequiredRefs = ["ProjectId"] },
        new("CanvasConnector", "CanvasConnector") { Refs = R(("ProjectId", "ArtisticProject"), ("FromElementId", "CanvasElement"), ("ToElementId", "CanvasElement")), RequiredRefs = ["ProjectId", "FromElementId", "ToElementId"], MatchColumns = ["FromElementId", "ToElementId"] },
        new("Reference", "Reference") { Refs = R(("ObservationId", "Observation"), ("ProjectId", "ArtisticProject")), RequiredRefs = ["ObservationId", "ProjectId"], MatchColumns = ["ObservationId", "ProjectId"] },
        new("PersonalProject", "PersonalProject") { MatchColumns = ["CreatedAt"] },
        new("ProjectTask", "ProjectTask") { Refs = R(("ProjectId", "PersonalProject"), ("StageId", "ProjectTask")), RequiredRefs = ["ProjectId"], MatchColumns = ["ProjectId", "Text"], JoinLinked = false },
        new("Transition", "Transition") { MatchColumns = ["CreatedAt"] },
        new("TransitionStep", "TransitionStep") { Refs = R(("TransitionId", "Transition")), RequiredRefs = ["TransitionId"], MatchColumns = ["TransitionId", "Text"], JoinLinked = false },
        new("Mood", "Mood") { MatchColumns = ["Name"] },

        // ---- Musique (the catalogue; the audio files follow each device's own choice)
        new("MusicTrack", "MusicTrack") { MatchColumns = ["FilePath"] },
        new("TrackMood", "TrackMood") { Refs = R(("TrackId", "MusicTrack"), ("MoodId", "Mood")), RequiredRefs = ["TrackId", "MoodId"], MatchColumns = ["TrackId", "MoodId"] },
        new("Playlist", "Playlist") { MatchColumns = ["CreatedAt"] },
        new("PlaylistTrack", "PlaylistTrack") { Refs = R(("PlaylistId", "Playlist"), ("TrackId", "MusicTrack")), RequiredRefs = ["PlaylistId", "TrackId"], MatchColumns = ["PlaylistId", "TrackId"] },
        // Every song heard (suggestions, MusicPicker); no link to MusicTrack: a streamed suggestion has no row.
        new("MusicListen", "MusicListen") { MatchColumns = ["PlayedAt", "Title"] },
        new("BlindTestGame", "BlindTestGame") { MatchColumns = ["PlayedAt"] },
        new("MusicArtistBlock", "MusicArtistBlock") { MatchColumns = ["Artist"] },

        // ---- Calendrier
        new("Birthday", "Birthday") { MatchColumns = ["Name"] },
        new("Contact", "Contact") { MatchColumns = ["CreatedAt"] }, // not the name: two friends can share one
        new("CalendarEvent", "CalendarEvent") { MatchColumns = ["CreatedAt"] },
        new("CalendarEventLink", "CalendarEventLink")
        {
            KindRefs =
            [
                new KindRef("OwnerId", "OwnerType", new Dictionary<string, string> { ["Event"] = "CalendarEvent", ["Birthday"] = "Birthday" }),
                // The linked item. For an observation the link stores its owner's id, and the
                // observation's own id beside it.
                new KindRef("PrimaryId", "Kind", new Dictionary<string, string>
                {
                    ["Artwork"] = "Artwork", ["JournalEntry"] = "JournalEntry", ["Poem"] = "Poem", ["Recipe"] = "Recipe",
                    ["Photo"] = "Photo", ["Recueil"] = "Recueil", ["Observation"] = "Artwork",
                    // The other kinds of the search (SearchResultKind names, stored by CalendarView as Kind.ToString()).
                    ["ArtisticProject"] = "ArtisticProject", ["PersonalProject"] = "PersonalProject", ["Transition"] = "Transition",
                    ["MusicTrack"] = "MusicTrack", ["BudgetTransaction"] = "BudgetTransaction", ["RefImage"] = "RefImage",
                }),
                new KindRef("SecondaryId", "Kind", new Dictionary<string, string> { ["Observation"] = "Observation" }),
            ],
            // A link without its event or birthday is deleted, never sent with an empty owner (on a PC migrated from the
            // EventId shape OwnerId may even be NULL-able, and an older phone refuses a NULL there).
            RequiredRefs = ["OwnerId"],
            MatchColumns = ["OwnerType", "OwnerId", "Kind", "PrimaryId"],
        },
        new("Ticket", "Ticket") { Refs = R(("EventId", "CalendarEvent")), MatchColumns = ["CreatedAt"] },

        // ---- Budget
        new("BudgetCategory", "BudgetCategory") { MatchColumns = ["Name"], DecimalTextColumns = ["MonthlyCap"] },
        new("BudgetPlan", "BudgetPlan") { MatchColumns = ["CreatedAt"] },
        new("BudgetPlanLine", "BudgetPlanLine") { Refs = R(("PlanId", "BudgetPlan"), ("CategoryId", "BudgetCategory")), MatchColumns = ["PlanId", "CategoryId"], DecimalTextColumns = ["MonthlyAmount"] },
        new("BudgetRule", "BudgetRule") { Refs = R(("CategoryId", "BudgetCategory")), MatchColumns = ["Keyword"] },
        new("BudgetTransaction", "BudgetTransaction") { Refs = R(("CategoryId", "BudgetCategory")), MatchColumns = ["ExternalId"], DecimalTextColumns = ["Amount"] }, // the bank line's own id

        // ---- Written on the phone
        new("CrosswordGame", "CrosswordGame") { MatchColumns = ["CreatedAt"] },
        new("ShoppingItem", "ShoppingItem") { MatchColumns = ["CreatedAt"] },
        new("QuickNote", "QuickNote") { MatchColumns = ["CreatedAt"] },
        new("CookLog", "CookLog") { Refs = R(("RecipeId", "Recipe")), RequiredRefs = ["RecipeId"], MatchColumns = ["CreatedAt"] }, // cooking mode, « C'est prêt ! »
        new("LookTweak", "LookTweak") { MatchColumns = ["Scope", "Mode", "Key"] }, // « Personnalisation » (edit mode)
        // Learning games: the words (in the Akashic bin as « Mot ») and one review card per game and item (ItemKey is the
        // same on every device: never a row id). Latest edit wins.
        new("LearnWord", "LearnWord") { MatchColumns = ["CreatedAt"] },
        new("LearnCard", "LearnCard") { MatchColumns = ["Game", "ItemKey"] },

        // ---- Profile slot only (empty elsewhere): the styles of the Qwen image engine; their files are media\styles\...
        new("Style", "Style") { MatchColumns = ["CreatedAt"] },
        // Ladder: the game (its economy is one JSON value, State), the stages of its subject, its tools, the pictures of
        // each round. Files under media\ladder\.
        new("LadderGame", "LadderGame") { MatchColumns = ["CreatedAt"] },
        new("LadderStage", "LadderStage") { Refs = R(("GameId", "LadderGame")), RequiredRefs = ["GameId"], MatchColumns = ["GameId", "Round", "Position"] },
        new("LadderTool", "LadderTool") { Refs = R(("GameId", "LadderGame")), RequiredRefs = ["GameId"], MatchColumns = ["GameId", "Tier", "Position"] },
        new("LadderShot", "LadderShot") { Refs = R(("GameId", "LadderGame")), RequiredRefs = ["GameId"], MatchColumns = ["GameId", "Round", "Stage"] },
        new("LadderPreset", "LadderPreset") { MatchColumns = ["CreatedAt"] }, // a game's settings kept under a name

        // ---- The sync's own notices (conflicts, items kept by edit-beats-delete), so every device lists them (SyncNotices).
        new("SyncNotice", "SyncNotice"),
    ];

    /// <summary>
    /// What to call each table's items in French, for the sync conflicts shown in the settings. Same names as the
    /// phone's AkashicCatalog.frenchNames.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> FrenchNames = new Dictionary<string, string>
    {
        ["JournalEntry"] = "Journal", ["Recipe"] = "Recette", ["Recueil"] = "Recueil", ["Poem"] = "Poème",
        ["JournalPhoto"] = "Photo du journal", ["Artwork"] = "Œuvre", ["EvaluationAxis"] = "Critère d'évaluation",
        ["ArtworkEvaluation"] = "Évaluation d'œuvre", ["WatchlistItem"] = "À voir", ["PhotoAlbum"] = "Album photo",
        ["Photo"] = "Photo", ["Book"] = "Livre", ["RefBoard"] = "Planche de références", ["RefImage"] = "Image de référence",
        ["Observation"] = "Observation", ["BookHighlight"] = "Passage surligné", ["ArtisticProject"] = "Projet artistique",
        ["CanvasElement"] = "Élément de toile", ["CanvasConnector"] = "Lien de toile", ["Reference"] = "Référence",
        ["PersonalProject"] = "Projet personnel", ["ProjectTask"] = "Tâche de projet", ["Transition"] = "Transition",
        ["TransitionStep"] = "Étape de transition", ["Mood"] = "Humeur", ["MusicTrack"] = "Morceau",
        ["TrackMood"] = "Humeur d'un morceau", ["MusicListen"] = "Écoute", ["BlindTestGame"] = "Partie de blind test", ["MusicArtistBlock"] = "Artiste bloqué", ["Playlist"] = "Playlist", ["PlaylistTrack"] = "Morceau de playlist",
        ["Birthday"] = "Anniversaire", ["Contact"] = "Adresse", ["CalendarEvent"] = "Événement", ["CalendarEventLink"] = "Lien d'événement",
        ["Ticket"] = "Billet", ["BudgetCategory"] = "Catégorie de budget", ["BudgetPlan"] = "Budget prévu",
        ["BudgetPlanLine"] = "Ligne de budget", ["BudgetRule"] = "Règle de budget", ["BudgetTransaction"] = "Opération bancaire",
        ["CrosswordGame"] = "Mots croisés", ["ShoppingItem"] = "Article de courses", ["QuickNote"] = "Note rapide", ["CookLog"] = "Fois en cuisine", ["LookTweak"] = "Personnalisation",
        ["Style"] = "Style", ["LadderGame"] = "Partie", ["LadderStage"] = "Étape", ["LadderTool"] = "Outil", ["LadderShot"] = "Image de partie",
        ["LadderPreset"] = "Partie enregistrée", ["SyncNotice"] = "Avis de synchro", ["LearnWord"] = "Mot", ["LearnCard"] = "Carte de révision",
        ["WishItem"] = "Envie", ["Inspiration"] = "Inspiration",
        ["SketchSession"] = "Séance de croquis", ["SketchShot"] = "Image de séance",
    };

    /// <summary>The French name of <paramref name="entityType"/>'s items (the type itself if unknown).</summary>
    public static string FrenchName(string entityType) => FrenchNames.TryGetValue(entityType, out var name) ? name : entityType;
}
