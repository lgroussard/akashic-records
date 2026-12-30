namespace AkashicRecords.Infrastructure.Persistence;

// Creates all tables if they don't already exist - run once at startup. No migration
// framework yet; if the schema needs to change later, this will need a real migration step.
public sealed class SchemaInitializer
{
    private readonly SqliteConnectionFactory _connectionFactory;

    public SchemaInitializer(SqliteConnectionFactory connectionFactory)
    {
        _connectionFactory = connectionFactory;
    }

    public void EnsureCreated()
    {
        using var connection = _connectionFactory.CreateOpenConnection();
        using (var command = connection.CreateCommand())
        {
            command.CommandText =
                """
                CREATE TABLE IF NOT EXISTS Artwork (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Title TEXT NOT NULL,
                    Category INTEGER NOT NULL,
                    Tier INTEGER NOT NULL,
                    CreatedAt TEXT NOT NULL,
                    CoverImagePath TEXT,
                    WatchPriority INTEGER NOT NULL DEFAULT 0
                );

                CREATE TABLE IF NOT EXISTS EvaluationAxis (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Name TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS ArtworkEvaluation (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    ArtworkId INTEGER NOT NULL REFERENCES Artwork(Id) ON DELETE CASCADE,
                    AxisId INTEGER NOT NULL REFERENCES EvaluationAxis(Id) ON DELETE CASCADE,
                    Score INTEGER NOT NULL
                );

                -- Owned by any kind of item (OwnerKind + OwnerId), so no foreign key on the owner; see
                -- MigrateObservationOwner for databases created under the artwork-only shape.
                CREATE TABLE IF NOT EXISTS Observation (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    ArtworkId INTEGER NOT NULL DEFAULT 0,
                    Subject TEXT NOT NULL,
                    Content TEXT NOT NULL,
                    CreatedAt TEXT NOT NULL,
                    OwnerKind TEXT NOT NULL DEFAULT 'Artwork',
                    OwnerId INTEGER NOT NULL DEFAULT 0
                );

                CREATE TABLE IF NOT EXISTS ArtisticProject (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Title TEXT NOT NULL,
                    CreatedAt TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS Reference (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    ObservationId INTEGER NOT NULL REFERENCES Observation(Id) ON DELETE CASCADE,
                    ProjectId INTEGER NOT NULL REFERENCES ArtisticProject(Id) ON DELETE CASCADE
                );

                CREATE TABLE IF NOT EXISTS CanvasElement (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    ProjectId INTEGER NOT NULL REFERENCES ArtisticProject(Id) ON DELETE CASCADE,
                    Type INTEGER NOT NULL,
                    X REAL NOT NULL,
                    Y REAL NOT NULL,
                    TextContent TEXT,
                    ImagePath TEXT,
                    ObservationId INTEGER REFERENCES Observation(Id) ON DELETE CASCADE,
                    Width REAL,
                    Height REAL
                );

                CREATE TABLE IF NOT EXISTS CanvasConnector (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    ProjectId INTEGER NOT NULL REFERENCES ArtisticProject(Id) ON DELETE CASCADE,
                    FromElementId INTEGER NOT NULL REFERENCES CanvasElement(Id) ON DELETE CASCADE,
                    ToElementId INTEGER NOT NULL REFERENCES CanvasElement(Id) ON DELETE CASCADE
                );

                CREATE TABLE IF NOT EXISTS JournalEntry (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Title TEXT NOT NULL,
                    Text TEXT NOT NULL,
                    EntryDate TEXT NOT NULL,
                    Tags TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS JournalPhoto (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    EntryId INTEGER NOT NULL REFERENCES JournalEntry(Id) ON DELETE CASCADE,
                    ImagePath TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS Recipe (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Title TEXT NOT NULL,
                    Category TEXT NOT NULL DEFAULT '',
                    Ingredients TEXT NOT NULL,
                    Instructions TEXT NOT NULL,
                    Notes TEXT NOT NULL,
                    Tags TEXT NOT NULL,
                    CoverImagePath TEXT,
                    CreatedAt TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS Recueil (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Title TEXT NOT NULL,
                    CreatedAt TEXT NOT NULL,
                    Summary TEXT NOT NULL DEFAULT ''
                );

                CREATE TABLE IF NOT EXISTS Poem (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    RecueilId INTEGER REFERENCES Recueil(Id) ON DELETE SET NULL,
                    Title TEXT NOT NULL,
                    Text TEXT NOT NULL,
                    Tags TEXT NOT NULL,
                    ImagePath TEXT,
                    CreatedAt TEXT NOT NULL,
                    TextAlignment TEXT NOT NULL DEFAULT 'Left',
                    Margin REAL NOT NULL DEFAULT 0,
                    FontSize REAL NOT NULL DEFAULT 19,
                    FontFamily TEXT NOT NULL DEFAULT 'Georgia',
                    Bold INTEGER NOT NULL DEFAULT 0,
                    Italic INTEGER NOT NULL DEFAULT 1,
                    RichContent TEXT NOT NULL DEFAULT ''
                );

                CREATE TABLE IF NOT EXISTS PersonalProject (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Title TEXT NOT NULL,
                    Description TEXT NOT NULL DEFAULT '',
                    Status INTEGER NOT NULL,
                    Deadline TEXT,
                    CreatedAt TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS ProjectTask (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    ProjectId INTEGER NOT NULL REFERENCES PersonalProject(Id) ON DELETE CASCADE,
                    Text TEXT NOT NULL,
                    IsDone INTEGER NOT NULL DEFAULT 0,
                    SortOrder INTEGER NOT NULL DEFAULT 0
                );

                CREATE TABLE IF NOT EXISTS Transition (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Title TEXT NOT NULL,
                    Description TEXT NOT NULL DEFAULT '',
                    CurrentState TEXT NOT NULL DEFAULT '',
                    DesiredState TEXT NOT NULL DEFAULT '',
                    Notes TEXT NOT NULL DEFAULT '',
                    Resources TEXT NOT NULL DEFAULT '',
                    ReminderText TEXT NOT NULL DEFAULT '',
                    ShowOnDesktop INTEGER NOT NULL DEFAULT 0,
                    CreatedAt TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS TransitionStep (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    TransitionId INTEGER NOT NULL REFERENCES Transition(Id) ON DELETE CASCADE,
                    Text TEXT NOT NULL,
                    IsDone INTEGER NOT NULL DEFAULT 0,
                    SortOrder INTEGER NOT NULL DEFAULT 0,
                    CreatedAt TEXT,
                    DoneAt TEXT
                );

                CREATE TABLE IF NOT EXISTS PhotoAlbum (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Name TEXT NOT NULL,
                    CreatedAt TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS Photo (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    ImagePath TEXT NOT NULL,
                    Title TEXT NOT NULL DEFAULT '',
                    Description TEXT NOT NULL DEFAULT '',
                    TakenDate TEXT,
                    Tags TEXT NOT NULL DEFAULT '',
                    IsFavorite INTEGER NOT NULL DEFAULT 0,
                    AlbumId INTEGER REFERENCES PhotoAlbum(Id) ON DELETE SET NULL,
                    ImportedAt TEXT NOT NULL,
                    VersionOfId INTEGER REFERENCES Photo(Id) ON DELETE SET NULL
                );

                CREATE TABLE IF NOT EXISTS MusicTrack (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    FilePath TEXT NOT NULL UNIQUE,
                    Title TEXT NOT NULL DEFAULT '',
                    Artist TEXT NOT NULL DEFAULT '',
                    DurationSeconds REAL,
                    CoverImagePath TEXT,
                    AddedAt TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS Mood (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Name TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS TrackMood (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    TrackId INTEGER NOT NULL REFERENCES MusicTrack(Id) ON DELETE CASCADE,
                    MoodId INTEGER NOT NULL REFERENCES Mood(Id) ON DELETE CASCADE
                );

                -- Playlists: no screen ever used them (code removed 2026-12-09); the empty tables stay for sync.
                CREATE TABLE IF NOT EXISTS Playlist (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Name TEXT NOT NULL,
                    CreatedAt TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS PlaylistTrack (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    PlaylistId INTEGER NOT NULL REFERENCES Playlist(Id) ON DELETE CASCADE,
                    TrackId INTEGER NOT NULL REFERENCES MusicTrack(Id) ON DELETE CASCADE,
                    SortOrder INTEGER NOT NULL DEFAULT 0
                );

                -- Every song heard (PC and phone, synced): drives the suggestions (MusicPicker). Skipped = left before 30 s.
                CREATE TABLE IF NOT EXISTS MusicListen (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Artist TEXT NOT NULL,
                    Title TEXT NOT NULL,
                    PlayedAt TEXT NOT NULL,
                    Skipped INTEGER NOT NULL DEFAULT 0
                );

                -- Artists never suggested again (« Ne plus proposer cet artiste »), synced: PC and phone share the list.
                CREATE TABLE IF NOT EXISTS MusicArtistBlock (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Artist TEXT NOT NULL,
                    BlockedAt TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS DownloadItem (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Url TEXT NOT NULL,
                    Title TEXT NOT NULL DEFAULT '',
                    Status INTEGER NOT NULL DEFAULT 0,
                    AddedAt TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS DownloadFolder (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Name TEXT NOT NULL,
                    Subfolder TEXT,
                    SortOrder INTEGER NOT NULL DEFAULT 0
                );

                CREATE TABLE IF NOT EXISTS WatchlistItem (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Title TEXT NOT NULL,
                    Category INTEGER NOT NULL,
                    Priority INTEGER NOT NULL,
                    CoverImagePath TEXT,
                    AddedAt TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS BudgetCategory (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Name TEXT NOT NULL,
                    Color TEXT NOT NULL DEFAULT '#5B8CFF',
                    MonthlyCap TEXT,
                    SortOrder INTEGER NOT NULL DEFAULT 0
                );

                CREATE TABLE IF NOT EXISTS BudgetTransaction (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Date TEXT NOT NULL,
                    Label TEXT NOT NULL,
                    Amount TEXT NOT NULL,
                    CategoryId INTEGER,
                    Source TEXT NOT NULL DEFAULT 'manuel',
                    ExternalId TEXT,
                    ImportedAt TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS BudgetRule (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Keyword TEXT NOT NULL,
                    CategoryId INTEGER NOT NULL
                );

                CREATE TABLE IF NOT EXISTS BudgetPlan (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Name TEXT NOT NULL,
                    Notes TEXT NOT NULL DEFAULT '',
                    CreatedAt TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS BudgetPlanLine (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    PlanId INTEGER NOT NULL,
                    CategoryId INTEGER NOT NULL,
                    MonthlyAmount TEXT NOT NULL DEFAULT '0'
                );

                CREATE TABLE IF NOT EXISTS Birthday (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Name TEXT NOT NULL,
                    Month INTEGER NOT NULL,
                    Day INTEGER NOT NULL,
                    BirthYear INTEGER,
                    Notes TEXT NOT NULL DEFAULT ''
                );

                CREATE TABLE IF NOT EXISTS CalendarEvent (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Title TEXT NOT NULL,
                    Kind INTEGER NOT NULL,
                    Date TEXT NOT NULL,
                    EndDate TEXT,
                    StartHour INTEGER,
                    StartMinute INTEGER,
                    RecurringYearly INTEGER NOT NULL DEFAULT 0,
                    Location TEXT NOT NULL DEFAULT '',
                    Notes TEXT NOT NULL DEFAULT '',
                    CreatedAt TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS CalendarEventLink (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    OwnerType TEXT NOT NULL DEFAULT 'Event',
                    OwnerId INTEGER NOT NULL,
                    Kind TEXT NOT NULL,
                    Section TEXT NOT NULL,
                    Title TEXT NOT NULL,
                    PrimaryId INTEGER NOT NULL,
                    SecondaryId INTEGER,
                    Category INTEGER
                );

                -- Lecture module (phone only, Room v3): declared here too so both schemas stay identical for the
                -- phone import and the future sync. The PC has no screen for them.
                CREATE TABLE IF NOT EXISTS Book (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Title TEXT NOT NULL,
                    Author TEXT NOT NULL,
                    FilePath TEXT NOT NULL,
                    CoverPath TEXT,
                    AddedAt TEXT NOT NULL,
                    LastReadAt TEXT,
                    Locator TEXT,
                    Progress REAL NOT NULL,
                    ArtworkId INTEGER
                );

                CREATE TABLE IF NOT EXISTS BookHighlight (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    BookId INTEGER NOT NULL,
                    Chapter INTEGER NOT NULL,
                    Text TEXT NOT NULL,
                    Note TEXT NOT NULL,
                    Locator TEXT NOT NULL,
                    CreatedAt TEXT NOT NULL,
                    ObservationId INTEGER
                );

                -- Références (image boards), same tables as the phone (Room v4).
                CREATE TABLE IF NOT EXISTS RefBoard (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Title TEXT NOT NULL,
                    CreatedAt TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS RefImage (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    BoardId INTEGER,
                    ImagePath TEXT NOT NULL,
                    Title TEXT NOT NULL,
                    Author TEXT NOT NULL,
                    Source TEXT NOT NULL,
                    SourceUrl TEXT,
                    PageUrl TEXT,
                    Width INTEGER NOT NULL,
                    Height INTEGER NOT NULL,
                    Note TEXT NOT NULL,
                    CreatedAt TEXT NOT NULL
                );

                -- Mots croisés (phone only, Room v5): same table, no screen on the PC.
                CREATE TABLE IF NOT EXISTS CrosswordGame (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Title TEXT NOT NULL,
                    Source TEXT NOT NULL,
                    PuzzleJson TEXT NOT NULL,
                    Progress TEXT NOT NULL,
                    CreatedAt TEXT NOT NULL,
                    UpdatedAt TEXT NOT NULL,
                    CompletedAt TEXT
                );

                -- Billets (phone only, Room v6): tickets attached to a day / calendar event; no screen on the PC.
                CREATE TABLE IF NOT EXISTS Ticket (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Title TEXT NOT NULL,
                    FilePath TEXT NOT NULL,
                    MimeType TEXT NOT NULL,
                    Date TEXT NOT NULL,
                    EventId INTEGER,
                    EventTitle TEXT NOT NULL,
                    CreatedAt TEXT NOT NULL
                );

                -- Liste de courses (phone only, Room v8): the checklist built from the recipes; no screen on the PC.
                CREATE TABLE IF NOT EXISTS ShoppingItem (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Name TEXT NOT NULL,
                    Quantity REAL,
                    Unit TEXT NOT NULL,
                    IsDone INTEGER NOT NULL,
                    Source TEXT NOT NULL,
                    CreatedAt TEXT NOT NULL
                );

                -- Styles (profile slot only, empty elsewhere): add-on files of the Qwen image engine called by a name
                -- typed in the edit sentence. Layers = one file per line, "path\tstrength\tlabel" (see StyleRepository).
                CREATE TABLE IF NOT EXISTS Style (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Name TEXT NOT NULL,
                    Trigger TEXT NOT NULL,
                    Words TEXT NOT NULL,
                    Layers TEXT NOT NULL,
                    CreatedAt TEXT NOT NULL,
                    UpdatedAt TEXT NOT NULL
                );

                -- Ladder (profile slot only, empty elsewhere): see AkashicRecords.Domain.Ladder / LadderRepository.
                CREATE TABLE IF NOT EXISTS LadderGame (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Subject TEXT NOT NULL,
                    ToolTheme TEXT NOT NULL,
                    Currency TEXT NOT NULL,
                    State TEXT NOT NULL,
                    IsCurrent INTEGER NOT NULL,
                    CreatedAt TEXT NOT NULL,
                    UpdatedAt TEXT NOT NULL
                );
                CREATE TABLE IF NOT EXISTS LadderStage (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    GameId INTEGER NOT NULL REFERENCES LadderGame(Id) ON DELETE CASCADE,
                    Position INTEGER NOT NULL,
                    Name TEXT NOT NULL,
                    Picture TEXT NOT NULL
                );
                -- This computer's own note (not synchronised): the titles written again under the present rule (LadderPrompts.TitleRule).
                CREATE TABLE IF NOT EXISTS LadderTitled (
                    GameId INTEGER NOT NULL REFERENCES LadderGame(Id) ON DELETE CASCADE,
                    Round INTEGER NOT NULL,
                    Position INTEGER NOT NULL,
                    Rule INTEGER NOT NULL,
                    Tries INTEGER NOT NULL,
                    PRIMARY KEY (GameId, Round, Position)
                );
                CREATE TABLE IF NOT EXISTS LadderTool (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    GameId INTEGER NOT NULL REFERENCES LadderGame(Id) ON DELETE CASCADE,
                    Tier INTEGER NOT NULL,
                    Position INTEGER NOT NULL,
                    Name TEXT NOT NULL,
                    Icon TEXT NOT NULL,
                    IconPath TEXT NOT NULL
                );
                CREATE TABLE IF NOT EXISTS LadderPreset (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Name TEXT NOT NULL,
                    Subject TEXT NOT NULL,
                    ToolTheme TEXT NOT NULL,
                    Hint TEXT NOT NULL,
                    CreatedAt TEXT NOT NULL,
                    UpdatedAt TEXT NOT NULL
                );
                CREATE TABLE IF NOT EXISTS LadderShot (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    GameId INTEGER NOT NULL REFERENCES LadderGame(Id) ON DELETE CASCADE,
                    Round INTEGER NOT NULL,
                    Stage INTEGER NOT NULL,
                    ImagePath TEXT NOT NULL,
                    CreatedAt TEXT NOT NULL
                );

                -- The times a recipe was cooked (Room v19, phone cooking mode « C'est prêt ! »); synchronised, nothing on the PC reads it yet.
                CREATE TABLE IF NOT EXISTS CookLog (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    RecipeId INTEGER NOT NULL,
                    CookedAt TEXT NOT NULL,
                    Minutes INTEGER NOT NULL,
                    CreatedAt TEXT NOT NULL
                );

                -- « Personnalisation » (edit mode, docs/look-tweaks/SPEC.md): the user's changes to the Nouveau look, one
                -- value per scope / mode / key; synchronised so the PC and the phone share them.
                CREATE TABLE IF NOT EXISTS LookTweak (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Scope TEXT NOT NULL,
                    Mode TEXT NOT NULL,
                    Key TEXT NOT NULL,
                    Value TEXT NOT NULL,
                    CreatedAt TEXT NOT NULL,
                    UpdatedAt TEXT NOT NULL
                );

                -- Notes rapides (Room v10): free text or a checklist ("[ ] item" / "[x] item" lines), pinned first.
                CREATE TABLE IF NOT EXISTS QuickNote (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Text TEXT NOT NULL,
                    IsChecklist INTEGER NOT NULL,
                    IsPinned INTEGER NOT NULL,
                    CreatedAt TEXT NOT NULL,
                    UpdatedAt TEXT NOT NULL
                );
                """;
            command.ExecuteNonQuery();
        }

        // Room v13 (phone): what the sync did that both devices should hear about (conflicts, items kept by
        // edit-beats-delete); synchronised, see AkashicRecords.Sync.SyncNotices.
        using (var notices = connection.CreateCommand())
        {
            notices.CommandText = AkashicRecords.Sync.SyncNotices.CreateSql;
            notices.ExecuteNonQuery();
        }

        // Room v22 (phone): the learning games (LearnRepository). A word goes to the Akashic bin (« Mot »); a card is the
        // spaced-repetition state of one item in one game, one per Game + ItemKey. Same tables, synced (AkashicCatalog).
        using (var learn = connection.CreateCommand())
        {
            learn.CommandText = """
                CREATE TABLE IF NOT EXISTS LearnWord (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT NOT NULL,
                    Word TEXT NOT NULL,
                    Definition TEXT NOT NULL,
                    Example TEXT,
                    Source TEXT,
                    CreatedAt TEXT NOT NULL,
                    UpdatedAt TEXT NOT NULL,
                    DeletedAt TEXT
                );
                CREATE TABLE IF NOT EXISTS LearnCard (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT NOT NULL,
                    Game TEXT NOT NULL,
                    ItemKey TEXT NOT NULL,
                    Due TEXT,
                    IntervalDays REAL NOT NULL,
                    Ease REAL NOT NULL,
                    Reps INTEGER NOT NULL,
                    Lapses INTEGER NOT NULL,
                    LastSeen TEXT,
                    UpdatedAt TEXT NOT NULL
                );
                CREATE UNIQUE INDEX IF NOT EXISTS index_LearnCard_Game_ItemKey ON LearnCard (Game, ItemKey);
                """;
            learn.ExecuteNonQuery();
        }

        // Room v23 (phone): Collections' « Envies » lists À lire / À jouer / À acheter (WishItem, one row per wish, List
        // and Kind as text codes, see Domain/WishItem.cs) and Art › Inspirations (Inspiration). Both go to the Akashic bin
        // (created with the column), both synced with CreatedAt as their key (AkashicCatalog).
        using (var lists = connection.CreateCommand())
        {
            lists.CommandText = """
                CREATE TABLE IF NOT EXISTS WishItem (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT NOT NULL,
                    List TEXT NOT NULL,
                    Title TEXT NOT NULL,
                    Kind TEXT NOT NULL,
                    Priority INTEGER NOT NULL,
                    CoverImagePath TEXT,
                    Note TEXT NOT NULL,
                    CreatedAt TEXT NOT NULL,
                    UpdatedAt TEXT NOT NULL,
                    DeletedAt TEXT
                );
                CREATE TABLE IF NOT EXISTS Inspiration (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT NOT NULL,
                    Kind TEXT NOT NULL,
                    Title TEXT NOT NULL,
                    Body TEXT NOT NULL,
                    Author TEXT,
                    Tags TEXT NOT NULL,
                    CreatedAt TEXT NOT NULL,
                    UpdatedAt TEXT NOT NULL,
                    DeletedAt TEXT
                );
                """;
            lists.ExecuteNonQuery();
        }

        // Room v30 (phone): the address book (Calendrier › « Carnet »); to the Akashic bin when deleted, synced (AkashicCatalog).
        using (var contacts = connection.CreateCommand())
        {
            contacts.CommandText = """
                CREATE TABLE IF NOT EXISTS Contact (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT NOT NULL,
                    Name TEXT NOT NULL,
                    Address TEXT NOT NULL,
                    Phone TEXT NOT NULL,
                    Email TEXT NOT NULL,
                    Notes TEXT NOT NULL,
                    CreatedAt TEXT NOT NULL,
                    DeletedAt TEXT
                );
                """;
            contacts.ExecuteNonQuery();
        }

        // Room v29 (phone): « Blind test » (Musique): its finished games, synced (AkashicCatalog).
        using (var blind = connection.CreateCommand())
        {
            blind.CommandText = """
                CREATE TABLE IF NOT EXISTS BlindTestGame (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT NOT NULL,
                    PlayedAt TEXT NOT NULL,
                    Source TEXT NOT NULL,
                    Hard INTEGER NOT NULL,
                    Songs INTEGER NOT NULL,
                    Score INTEGER NOT NULL
                );
                """;
            blind.ExecuteNonQuery();
        }

        // Room v28 (phone): « Séance de croquis » (Références): a session, and each picture it showed. The session goes to
        // the Akashic bin; both synced (AkashicCatalog).
        using (var sketches = connection.CreateCommand())
        {
            sketches.CommandText = """
                CREATE TABLE IF NOT EXISTS SketchSession (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT NOT NULL,
                    CreatedAt TEXT NOT NULL,
                    Seconds INTEGER NOT NULL,
                    Boards TEXT NOT NULL,
                    SheetPath TEXT,
                    DeletedAt TEXT
                );
                CREATE TABLE IF NOT EXISTS SketchShot (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT NOT NULL,
                    SessionId INTEGER NOT NULL,
                    ImageId INTEGER NOT NULL,
                    Position INTEGER NOT NULL,
                    SeenAt TEXT NOT NULL
                );
                """;
            sketches.ExecuteNonQuery();
        }

        AddColumnIfMissing(connection, "Artwork", "CoverImagePath", "TEXT");
        AddColumnIfMissing(connection, "Artwork", "WatchPriority", "INTEGER NOT NULL DEFAULT 0");
        AddColumnIfMissing(connection, "MusicTrack", "Album", "TEXT NOT NULL DEFAULT ''");
        AddColumnIfMissing(connection, "CanvasElement", "Width", "REAL");
        AddColumnIfMissing(connection, "CanvasElement", "Height", "REAL");
        AddColumnIfMissing(connection, "LadderStage", "Round", "INTEGER NOT NULL DEFAULT 0");
        AddColumnIfMissing(connection, "LadderStage", "Enemies", "TEXT NOT NULL DEFAULT ''");
        AddColumnIfMissing(connection, "LadderShot", "Zones", "TEXT NOT NULL DEFAULT ''");
        AddColumnIfMissing(connection, "Recipe", "Category", "TEXT NOT NULL DEFAULT ''");
        AddColumnIfMissing(connection, "Recipe", "Servings", "INTEGER NOT NULL DEFAULT 0");
        // Room v26 (phone): versions of one dish (RecipeVersions).
        AddColumnIfMissing(connection, "Recipe", "VersionOfId", "INTEGER REFERENCES Recipe(Id) ON DELETE SET NULL");
        AddColumnIfMissing(connection, "Recipe", "VersionName", "TEXT NOT NULL DEFAULT ''");
        // Room v9 (phone): the time a ticket's transport leaves.
        AddColumnIfMissing(connection, "Ticket", "Hour", "INTEGER");
        AddColumnIfMissing(connection, "Ticket", "Minute", "INTEGER");
        AddColumnIfMissing(connection, "Recueil", "Summary", "TEXT NOT NULL DEFAULT ''");
        AddColumnIfMissing(connection, "Poem", "TextAlignment", "TEXT NOT NULL DEFAULT 'Left'");
        AddColumnIfMissing(connection, "Poem", "Margin", "REAL NOT NULL DEFAULT 0");
        AddColumnIfMissing(connection, "Poem", "FontSize", "REAL NOT NULL DEFAULT 19");
        AddColumnIfMissing(connection, "Poem", "FontFamily", "TEXT NOT NULL DEFAULT 'Georgia'");
        AddColumnIfMissing(connection, "Poem", "Bold", "INTEGER NOT NULL DEFAULT 0");
        AddColumnIfMissing(connection, "Poem", "Italic", "INTEGER NOT NULL DEFAULT 1");
        AddColumnIfMissing(connection, "Poem", "RichContent", "TEXT NOT NULL DEFAULT ''");
        AddColumnIfMissing(connection, "Poem", "EditorWidth", "REAL NOT NULL DEFAULT 900");
        // Phone-only poem formatting (Android schema v2), next to the PC columns above so one poem
        // can be laid out differently on each device. NULL = not set on the phone (it falls back to
        // the PC values). The desktop never reads or writes them; it only keeps them across imports.
        AddColumnIfMissing(connection, "Poem", "MobileTextAlignment", "TEXT");
        AddColumnIfMissing(connection, "Poem", "MobileFontSize", "REAL");
        AddColumnIfMissing(connection, "Poem", "MobileBold", "INTEGER");
        AddColumnIfMissing(connection, "Poem", "MobileItalic", "INTEGER");
        AddColumnIfMissing(connection, "Poem", "MobileRichContent", "TEXT");
        // Download items now sit in a placement zone (DownloadFolder.Id); null = the "Unfiled" bucket.
        AddColumnIfMissing(connection, "DownloadItem", "FolderId", "INTEGER");
        AddColumnIfMissing(connection, "CalendarEvent", "EndDate", "TEXT");
        // Room v12 (phone): the picture a photo came from (a version kept apart, a ×4 copy). Deleting that picture
        // leaves the link empty, never deletes this one.
        AddColumnIfMissing(connection, "Photo", "VersionOfId", "INTEGER REFERENCES Photo(Id) ON DELETE SET NULL");
        MigrateCalendarEventLinkOwner(connection);
        MigrateObservationOwner(connection);
        // Room v13 (phone): « Corbeille Akashic ». A deleted item keeps its row, with the time it was deleted here, for
        // 30 days (AkashicBin); NULL = in use. Every normal read leaves such rows out.
        foreach (var table in AkashicBin.Tables)
            AddColumnIfMissing(connection, $"\"{table}\"", AkashicBin.Column, "TEXT");
        // Room v15 (phone): « Ranger l'album ». When an album was put away (out of the list and of « Tout », kept);
        // NULL = in view. (Its `DeletedAt` comes with the loop above: albums go to the bin since v15 too.)
        AddColumnIfMissing(connection, "PhotoAlbum", "HiddenAt", "TEXT");
        // Room v21 (phone): when a transition step was added and when it was marked done (cleared when unmarked).
        // NULL = unknown (older steps, older devices); DoneAt is also NULL while the step is not done.
        AddColumnIfMissing(connection, "TransitionStep", "CreatedAt", "TEXT");
        AddColumnIfMissing(connection, "TransitionStep", "DoneAt", "TEXT");

        // Organisation (phone Room v27): a project cut into stages, a transition's levels and their question (Domain/Paliers).
        AddColumnIfMissing(connection, "ProjectTask", "IsStage", "INTEGER NOT NULL DEFAULT 0");
        AddColumnIfMissing(connection, "ProjectTask", "StageId", "INTEGER REFERENCES ProjectTask(Id) ON DELETE SET NULL");
        AddColumnIfMissing(connection, "ProjectTask", "DoneAt", "TEXT");
        AddColumnIfMissing(connection, "TransitionStep", "IsFact", "INTEGER NOT NULL DEFAULT 0");
        AddColumnIfMissing(connection, "TransitionStep", "Effort", "INTEGER");
        AddColumnIfMissing(connection, "TransitionStep", "EffortAt", "TEXT");
        AddColumnIfMissing(connection, "TransitionStep", "EffortSince", "TEXT");
        AddColumnIfMissing(connection, "TransitionStep", "EffortCount", "INTEGER NOT NULL DEFAULT 0");
        AddColumnIfMissing(connection, "TransitionStep", "AskedAt", "TEXT");
        AddColumnIfMissing(connection, "TransitionStep", "AskOpen", "INTEGER NOT NULL DEFAULT 0");
        AddColumnIfMissing(connection, "TransitionStep", "AskMisses", "INTEGER NOT NULL DEFAULT 0");

        // Budget amounts written by a French Windows carry a comma ("-45,90"): rewritten with a point, the
        // one form MoneyText writes. Harmless to run again (no row matches once done).
        foreach (var (table, column) in new[]
                 {
                     ("BudgetTransaction", "Amount"), ("BudgetCategory", "MonthlyCap"), ("BudgetPlanLine", "MonthlyAmount"),
                 })
        {
            using var fix = connection.CreateCommand();
            fix.CommandText = $"UPDATE {table} SET {column} = REPLACE({column}, ',', '.') WHERE {column} LIKE '%,%';";
            fix.ExecuteNonQuery();
        }

        // The typing-window width opened at a 300 base before settling at 900. Rows seeded under that first
        // default carry 300, and ALTER's column default never rewrites existing rows — so they are lifted
        // once. A one-time flag guards it: a reader who later narrows a poem back to exactly 300 (base 900
        // minus 15 steps) is not reverted by it on the next launch.
        using (var ensure = connection.CreateCommand())
        {
            ensure.CommandText = "CREATE TABLE IF NOT EXISTS SchemaFlag (Key TEXT PRIMARY KEY, Value TEXT NOT NULL);";
            ensure.ExecuteNonQuery();
        }

        var bumped = false;
        using (var check = connection.CreateCommand())
        {
            check.CommandText = "SELECT 1 FROM SchemaFlag WHERE Key = 'poem_editor_width_900';";
            using var reader = check.ExecuteReader();
            bumped = reader.Read();
        }

        if (!bumped)
        {
            using var bump = connection.CreateCommand();
            bump.CommandText = "UPDATE Poem SET EditorWidth = 900 WHERE EditorWidth = 300;";
            bump.ExecuteNonQuery();

            using var mark = connection.CreateCommand();
            mark.CommandText = "INSERT OR REPLACE INTO SchemaFlag (Key, Value) VALUES ('poem_editor_width_900', '1');";
            mark.ExecuteNonQuery();
        }
    }

    // Links used to hang off events only (EventId). Birthdays gained linkable entries, and the two
    // id spaces overlap — so rows became OwnerType/OwnerId. Dbs built under the old shape get the
    // columns added in place, existing rows backfilled as Event links, then the dead column dropped
    // (SQLite >= 3.35). A db that never saw the old shape skips this entirely.
    private static void MigrateCalendarEventLinkOwner(Microsoft.Data.Sqlite.SqliteConnection connection)
    {
        if (HasColumn(connection, "CalendarEventLink", "OwnerType")) return;

        using var addType = connection.CreateCommand();
        addType.CommandText = "ALTER TABLE CalendarEventLink ADD COLUMN OwnerType TEXT NOT NULL DEFAULT 'Event';";
        addType.ExecuteNonQuery();

        using var addId = connection.CreateCommand();
        addId.CommandText = "ALTER TABLE CalendarEventLink ADD COLUMN OwnerId INTEGER;";
        addId.ExecuteNonQuery();

        using var backfill = connection.CreateCommand();
        backfill.CommandText = "UPDATE CalendarEventLink SET OwnerId = EventId WHERE OwnerId IS NULL;";
        backfill.ExecuteNonQuery();

        using var drop = connection.CreateCommand();
        drop.CommandText = "ALTER TABLE CalendarEventLink DROP COLUMN EventId;";
        drop.ExecuteNonQuery();
    }

    // An observation used to belong to an artwork only (ArtworkId NOT NULL REFERENCES Artwork). It can now
    // belong to any item: OwnerKind is a SearchResultKind name (Artwork, JournalEntry, Poem, Recipe, Photo,
    // RefImage, MusicTrack) and OwnerId that item's id; ArtworkId stays for the Collections queries and is
    // 0 for any other owner. Microsoft.Data.Sqlite enforces foreign keys, so the old REFERENCES clause
    // rejects that 0 and the table has to be rebuilt without it — SQLite cannot drop a constraint in
    // place. Foreign keys are switched off around the rebuild: with them on, DROP TABLE deletes the rows
    // first and would cascade into Reference and CanvasElement. Existing rows are artwork observations
    // and keep their ids. Same columns on the phone (Room v7).
    private static void MigrateObservationOwner(Microsoft.Data.Sqlite.SqliteConnection connection)
    {
        if (HasColumn(connection, "Observation", "OwnerKind")) return;

        void Run(string sql)
        {
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.ExecuteNonQuery();
        }

        Run("PRAGMA foreign_keys = OFF;");
        try
        {
            using var transaction = connection.BeginTransaction();
            Run("""
                CREATE TABLE Observation_new (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    ArtworkId INTEGER NOT NULL DEFAULT 0,
                    Subject TEXT NOT NULL,
                    Content TEXT NOT NULL,
                    CreatedAt TEXT NOT NULL,
                    OwnerKind TEXT NOT NULL DEFAULT 'Artwork',
                    OwnerId INTEGER NOT NULL DEFAULT 0
                );
                INSERT INTO Observation_new (Id, ArtworkId, Subject, Content, CreatedAt, OwnerKind, OwnerId)
                    SELECT Id, ArtworkId, Subject, Content, CreatedAt, 'Artwork', ArtworkId FROM Observation;
                DROP TABLE Observation;
                ALTER TABLE Observation_new RENAME TO Observation;
                """);
            transaction.Commit();
        }
        finally
        {
            Run("PRAGMA foreign_keys = ON;");
        }
    }

    // No migration framework yet - for a db created before a column existed, add it in place.
    private static void AddColumnIfMissing(Microsoft.Data.Sqlite.SqliteConnection connection, string table, string column, string sqlType)
    {
        if (HasColumn(connection, table, column)) return;

        using var alterCommand = connection.CreateCommand();
        alterCommand.CommandText = $"ALTER TABLE {table} ADD COLUMN {column} {sqlType};";
        alterCommand.ExecuteNonQuery();
    }

    private static bool HasColumn(Microsoft.Data.Sqlite.SqliteConnection connection, string table, string column)
    {
        using var checkCommand = connection.CreateCommand();
        checkCommand.CommandText = $"PRAGMA table_info({table});";
        using var reader = checkCommand.ExecuteReader();
        while (reader.Read())
        {
            if (string.Equals(reader.GetString(1), column, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }
}
