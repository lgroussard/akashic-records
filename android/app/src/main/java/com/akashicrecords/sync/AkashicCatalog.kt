package com.akashicrecords.sync

/**
 * What Akashic synchronises: every table, in an order where a table comes after the ones it points at (a poem
 * after its collection). Same list as the desktop's src/AkashicRecords.Sync/AkashicCatalog.cs: change both
 * together. See that file for the reasoning (references, match keys, what is left out and why).
 */
object AkashicCatalog {
    private fun t(
        name: String,
        match: List<String> = emptyList(),
        refs: Map<String, String> = emptyMap(),
        kindRefs: List<KindRef> = emptyList(),
        matchColumn: String? = null,
        matchPrefix: Int = Int.MAX_VALUE,
        decimals: List<String> = emptyList(),
        required: List<String> = emptyList(),
        joinLinked: Boolean = true,
    ) = SyncTable(
        name, name, matchColumn = matchColumn, matchPrefix = matchPrefix, matchColumns = match, refs = refs, kindRefs = kindRefs,
        decimalTextColumns = decimals, requiredRefs = required, joinLinked = joinLinked,
    )

    /** The columns holding the path of a file of the app folder (see FileSync). */
    val fileColumns: List<Pair<String, String>> = listOf(
        "Recipe" to "CoverImagePath", "Artwork" to "CoverImagePath", "WatchlistItem" to "CoverImagePath",
        "Poem" to "ImagePath", "JournalPhoto" to "ImagePath", "Photo" to "ImagePath", "CanvasElement" to "ImagePath",
        "RefImage" to "ImagePath", "Book" to "FilePath", "Book" to "CoverPath", "Ticket" to "FilePath", "WishItem" to "CoverImagePath",
        // Same as the PC and the hub. A track's audio (music/...) is never sent from this list: publish() skips music
        // paths and sends only the phone's own music folder, under its own rules; its cover goes like any picture.
        "MusicTrack" to "FilePath", "MusicTrack" to "CoverImagePath",
        "LadderTool" to "IconPath", "LadderShot" to "ImagePath", "SketchSession" to "SheetPath",
    )

    private val created = listOf("CreatedAt")

    val tables: List<SyncTable> = listOf(
        // ---- Journaux
        t("JournalEntry", matchColumn = "EntryDate", matchPrefix = 10), // one entry per day
        t("Recipe", created, refs = mapOf("VersionOfId" to "Recipe")), // the first version of the same dish
        t("Recueil", created),
        // Text and RichContent are the same poem (plain and formatted): merged as one. MobileRichContent is reserved
        // (per-word formatting on the phone), created on both sides and unused for now.
        SyncTable("Poem", "Poem", matchColumns = created, refs = mapOf("RecueilId" to "Recueil"), fieldGroups = listOf(listOf("Text", "RichContent"))),
        t("JournalPhoto", listOf("EntryId", "ImagePath"), refs = mapOf("EntryId" to "JournalEntry"), required = listOf("EntryId")),

        // ---- Collections
        t("Artwork", created),
        t("EvaluationAxis", listOf("Name")),
        t("ArtworkEvaluation", listOf("ArtworkId", "AxisId"), refs = mapOf("ArtworkId" to "Artwork", "AxisId" to "EvaluationAxis"), required = listOf("ArtworkId", "AxisId")),
        t("WatchlistItem", listOf("AddedAt")),
        // « Envies » À lire / À jouer / À acheter (one table, List names the list) and Art › Inspirations (data/Wishes.kt).
        t("WishItem", created),
        t("Inspiration", created),

        // ---- Archives
        t("PhotoAlbum", created),
        // VersionOfId: the picture a photo came from (a version kept apart, a ×4 copy). Optional: when that picture goes
        // the link goes empty, the photo stays (same as the desktop).
        t("Photo", listOf("ImagePath"), refs = mapOf("AlbumId" to "PhotoAlbum", "VersionOfId" to "Photo")),

        // ---- Lecture, references (written on the phone)
        t("Book", listOf("AddedAt"), refs = mapOf("ArtworkId" to "Artwork")),
        t("RefBoard", created),
        t("RefImage", listOf("ImagePath"), refs = mapOf("BoardId" to "RefBoard")),
        // « Séance de croquis »: a session, and each picture it showed.
        t("SketchSession", created),
        t("SketchShot", listOf("SessionId", "Position"), refs = mapOf("SessionId" to "SketchSession", "ImageId" to "RefImage"), required = listOf("SessionId", "ImageId")),

        // ---- Observations: owned by an artwork, a poem, a journal entry... (OwnerKind names the table)
        t("Observation", created, refs = mapOf("ArtworkId" to "Artwork"), kindRefs = listOf(KindRef("OwnerId", "OwnerKind"))),
        t("BookHighlight", created, refs = mapOf("BookId" to "Book", "ObservationId" to "Observation"), required = listOf("BookId")),

        // ---- Organisation
        t("ArtisticProject", created),
        t("CanvasElement", refs = mapOf("ProjectId" to "ArtisticProject", "ObservationId" to "Observation"), required = listOf("ProjectId")),
        t(
            "CanvasConnector", listOf("FromElementId", "ToElementId"),
            refs = mapOf("ProjectId" to "ArtisticProject", "FromElementId" to "CanvasElement", "ToElementId" to "CanvasElement"),
            required = listOf("ProjectId", "FromElementId", "ToElementId"),
        ),
        t("Reference", listOf("ObservationId", "ProjectId"), refs = mapOf("ObservationId" to "Observation", "ProjectId" to "ArtisticProject"), required = listOf("ObservationId", "ProjectId")),
        t("PersonalProject", created),
        t("ProjectTask", listOf("ProjectId", "Text"), refs = mapOf("ProjectId" to "PersonalProject", "StageId" to "ProjectTask"), required = listOf("ProjectId"), joinLinked = false),
        t("Transition", created),
        t("TransitionStep", listOf("TransitionId", "Text"), refs = mapOf("TransitionId" to "Transition"), required = listOf("TransitionId"), joinLinked = false),
        t("Mood", listOf("Name")),

        // ---- Musique (the catalogue; the audio files follow each device's own choice)
        t("MusicTrack", listOf("FilePath")),
        t("TrackMood", listOf("TrackId", "MoodId"), refs = mapOf("TrackId" to "MusicTrack", "MoodId" to "Mood"), required = listOf("TrackId", "MoodId")),
        t("Playlist", created),
        t("PlaylistTrack", listOf("PlaylistId", "TrackId"), refs = mapOf("PlaylistId" to "Playlist", "TrackId" to "MusicTrack"), required = listOf("PlaylistId", "TrackId")),
        // Every song heard (suggestions, music/MusicPicker); no link to MusicTrack: a streamed suggestion has no row.
        t("MusicListen", listOf("PlayedAt", "Title")),
        t("BlindTestGame", listOf("PlayedAt")),
        t("MusicArtistBlock", listOf("Artist")),

        // ---- Calendrier
        t("Birthday", listOf("Name")),
        t("Contact", listOf("CreatedAt")), // not the name: two friends can share one
        t("CalendarEvent", created),
        t(
            "CalendarEventLink", listOf("OwnerType", "OwnerId", "Kind", "PrimaryId"),
            kindRefs = listOf(
                KindRef("OwnerId", "OwnerType", mapOf("Event" to "CalendarEvent", "Birthday" to "Birthday")),
                // The linked item. For an observation the link stores its owner's id, and the observation's own id beside it.
                KindRef(
                    "PrimaryId", "Kind",
                    mapOf(
                        "Artwork" to "Artwork", "JournalEntry" to "JournalEntry", "Poem" to "Poem", "Recipe" to "Recipe",
                        "Photo" to "Photo", "Recueil" to "Recueil", "Observation" to "Artwork",
                        // The other kinds of the search (SearchResultKind names, as the PC stores them).
                        "ArtisticProject" to "ArtisticProject", "PersonalProject" to "PersonalProject", "Transition" to "Transition",
                        "MusicTrack" to "MusicTrack", "BudgetTransaction" to "BudgetTransaction", "RefImage" to "RefImage",
                    ),
                ),
                KindRef("SecondaryId", "Kind", mapOf("Observation" to "Observation")),
            ),
            // A link without its event or birthday is deleted, never sent with an empty owner (same as the PC).
            required = listOf("OwnerId"),
        ),
        t("Ticket", created, refs = mapOf("EventId" to "CalendarEvent")),

        // ---- Budget
        t("BudgetCategory", listOf("Name"), decimals = listOf("MonthlyCap")),
        t("BudgetPlan", created),
        t("BudgetPlanLine", listOf("PlanId", "CategoryId"), refs = mapOf("PlanId" to "BudgetPlan", "CategoryId" to "BudgetCategory"), decimals = listOf("MonthlyAmount")),
        t("BudgetRule", listOf("Keyword"), refs = mapOf("CategoryId" to "BudgetCategory")),
        t("BudgetTransaction", listOf("ExternalId"), refs = mapOf("CategoryId" to "BudgetCategory"), decimals = listOf("Amount")), // the bank line own id

        // ---- Written on the phone
        t("CrosswordGame", created),
        t("ShoppingItem", created),
        t("QuickNote", created),
        t("CookLog", created, refs = mapOf("RecipeId" to "Recipe"), required = listOf("RecipeId")), // cooking mode, « C'est prêt ! »
        t("LookTweak", listOf("Scope", "Mode", "Key")), // « Personnalisation » of the Nouveau look, one value per scope/mode/key
        // Learning games (data/Learn.kt): the words, and one review card per game and item. Same as the desktop.
        t("LearnWord", created),
        t("LearnCard", listOf("Game", "ItemKey")),
        t("Style", created), // profile slot, managed on the PC
        // Ladder (profile slot only, empty elsewhere): the game (its economy is one JSON value, State), the stages of its
        // subject, its tools, the pictures of each round. Files under media\ladder\.
        t("LadderGame", created),
        t("LadderStage", listOf("GameId", "Round", "Position"), refs = mapOf("GameId" to "LadderGame"), required = listOf("GameId")),
        t("LadderTool", listOf("GameId", "Tier", "Position"), refs = mapOf("GameId" to "LadderGame"), required = listOf("GameId")),
        t("LadderShot", listOf("GameId", "Round", "Stage"), refs = mapOf("GameId" to "LadderGame"), required = listOf("GameId")),
        t("LadderPreset", created), // a game's settings kept under a name

        // ---- The sync's own notices (conflicts, items kept by edit-beats-delete), so every device lists them (SyncNotices)
        t("SyncNotice"),
    )

    /**
     * What to call each table's items in French, for the sync conflicts shown in the settings. Every table above has
     * one (AkashicCatalogTest checks it). Same names as the desktop's AkashicCatalog.FrenchNames.
     */
    val frenchNames: Map<String, String> = mapOf(
        "JournalEntry" to "Journal", "Recipe" to "Recette", "Recueil" to "Recueil", "Poem" to "Poème",
        "JournalPhoto" to "Photo du journal", "Artwork" to "Œuvre", "EvaluationAxis" to "Critère d'évaluation",
        "ArtworkEvaluation" to "Évaluation d'œuvre", "WatchlistItem" to "À voir", "PhotoAlbum" to "Album photo",
        "Photo" to "Photo", "Book" to "Livre", "RefBoard" to "Planche de références", "RefImage" to "Image de référence",
        "Observation" to "Observation", "BookHighlight" to "Passage surligné", "ArtisticProject" to "Projet artistique",
        "CanvasElement" to "Élément de toile", "CanvasConnector" to "Lien de toile", "Reference" to "Référence",
        "PersonalProject" to "Projet personnel", "ProjectTask" to "Tâche de projet", "Transition" to "Transition",
        "TransitionStep" to "Étape de transition", "Mood" to "Humeur", "MusicTrack" to "Morceau",
        "TrackMood" to "Humeur d'un morceau", "MusicListen" to "Écoute", "BlindTestGame" to "Partie de blind test", "MusicArtistBlock" to "Artiste bloqué", "Playlist" to "Playlist", "PlaylistTrack" to "Morceau de playlist",
        "Birthday" to "Anniversaire", "Contact" to "Adresse", "CalendarEvent" to "Événement", "CalendarEventLink" to "Lien d'événement",
        "Ticket" to "Billet", "BudgetCategory" to "Catégorie de budget", "BudgetPlan" to "Budget prévu",
        "BudgetPlanLine" to "Ligne de budget", "BudgetRule" to "Règle de budget", "BudgetTransaction" to "Opération bancaire",
        "CrosswordGame" to "Mots croisés", "ShoppingItem" to "Article de courses", "QuickNote" to "Note rapide", "CookLog" to "Fois en cuisine", "LookTweak" to "Personnalisation",
        "Style" to "Style", "LadderGame" to "Partie", "LadderStage" to "Étape", "LadderTool" to "Outil", "LadderShot" to "Image de partie",
        "LadderPreset" to "Partie enregistrée",
        "SyncNotice" to "Avis de synchro",
        "LearnWord" to "Mot", "LearnCard" to "Carte de révision", "WishItem" to "Envie", "Inspiration" to "Inspiration",
        "SketchSession" to "Séance de croquis", "SketchShot" to "Image de séance",
    )

    /** The French name of [entityType]'s items (the type itself if unknown). */
    fun frenchName(entityType: String): String = frenchNames[entityType] ?: entityType
}
