package com.akashicrecords.data

import android.content.Context
import androidx.room.Database
import androidx.room.Room
import androidx.room.RoomDatabase
import androidx.room.TypeConverters
import androidx.room.migration.Migration
import androidx.sqlite.db.SupportSQLiteDatabase

@Database(
    entities = [
        Artwork::class,
        EvaluationAxis::class,
        ArtworkEvaluation::class,
        Observation::class,
        JournalEntry::class,
        JournalPhoto::class,
        Recipe::class,
        Recueil::class,
        Poem::class,
        ArtisticProject::class,
        Reference::class,
        CanvasElement::class,
        CanvasConnector::class,
        PersonalProject::class,
        ProjectTask::class,
        Transition::class,
        TransitionStep::class,
        PhotoAlbum::class,
        Photo::class,
        MusicTrack::class,
        MusicListen::class,
        MusicArtistBlock::class,
        Mood::class,
        TrackMood::class,
        Playlist::class,
        PlaylistTrack::class,
        DownloadItem::class,
        DownloadFolder::class,
        WatchlistItem::class,
        BudgetCategory::class,
        BudgetTransaction::class,
        BudgetRule::class,
        BudgetPlan::class,
        BudgetPlanLine::class,
        Birthday::class,
        CalendarEvent::class,
        CalendarEventLink::class,
        Book::class,
        BookHighlight::class,
        RefBoard::class,
        RefImage::class,
        CrosswordGame::class,
        Ticket::class,
        ShoppingItem::class,
        QuickNote::class,
        Style::class,
        LadderGame::class,
        LadderStage::class,
        LadderTool::class,
        LadderShot::class,
        LadderPreset::class,
        SyncNoticeRow::class,
        CookLog::class,
        LookTweak::class,
        LearnWord::class,
        LearnCard::class,
        WishItem::class,
        Inspiration::class,
        SketchSession::class,
        SketchShot::class,
        BlindTestResult::class,
        Contact::class,
    ],
    version = 30,
    exportSchema = true,
)
@TypeConverters(Converters::class)
abstract class AkashicDatabase : RoomDatabase() {
    abstract fun artworkDao(): ArtworkDao
    abstract fun evaluationAxisDao(): EvaluationAxisDao
    abstract fun artworkEvaluationDao(): ArtworkEvaluationDao
    abstract fun observationDao(): ObservationDao
    abstract fun journalEntryDao(): JournalEntryDao
    abstract fun journalPhotoDao(): JournalPhotoDao
    abstract fun recipeDao(): RecipeDao
    abstract fun recueilDao(): RecueilDao
    abstract fun poemDao(): PoemDao
    abstract fun artisticProjectDao(): ArtisticProjectDao
    abstract fun referenceDao(): ReferenceDao
    abstract fun canvasElementDao(): CanvasElementDao
    abstract fun canvasConnectorDao(): CanvasConnectorDao
    abstract fun personalProjectDao(): PersonalProjectDao
    abstract fun projectTaskDao(): ProjectTaskDao
    abstract fun transitionDao(): TransitionDao
    abstract fun transitionStepDao(): TransitionStepDao
    abstract fun photoAlbumDao(): PhotoAlbumDao
    abstract fun photoDao(): PhotoDao
    abstract fun musicTrackDao(): MusicTrackDao
    abstract fun musicListenDao(): MusicListenDao
    abstract fun musicArtistBlockDao(): MusicArtistBlockDao
    abstract fun moodDao(): MoodDao
    abstract fun trackMoodDao(): TrackMoodDao
    abstract fun downloadItemDao(): DownloadItemDao
    abstract fun downloadFolderDao(): DownloadFolderDao
    abstract fun watchlistItemDao(): WatchlistItemDao
    abstract fun budgetCategoryDao(): BudgetCategoryDao
    abstract fun budgetTransactionDao(): BudgetTransactionDao
    abstract fun budgetRuleDao(): BudgetRuleDao
    abstract fun budgetPlanDao(): BudgetPlanDao
    abstract fun budgetPlanLineDao(): BudgetPlanLineDao
    abstract fun birthdayDao(): BirthdayDao
    abstract fun calendarEventDao(): CalendarEventDao
    abstract fun calendarEventLinkDao(): CalendarEventLinkDao
    abstract fun bookDao(): BookDao
    abstract fun bookHighlightDao(): BookHighlightDao
    abstract fun refBoardDao(): RefBoardDao
    abstract fun refImageDao(): RefImageDao
    abstract fun sketchDao(): SketchDao
    abstract fun blindTestDao(): BlindTestDao
    abstract fun contactDao(): ContactDao
    abstract fun crosswordGameDao(): CrosswordGameDao
    abstract fun ticketDao(): TicketDao
    abstract fun shoppingItemDao(): ShoppingItemDao
    abstract fun quickNoteDao(): QuickNoteDao
    abstract fun cookLogDao(): CookLogDao
    abstract fun lookTweakDao(): LookTweakDao
    abstract fun styleDao(): StyleDao
    abstract fun ladderDao(): LadderDao
    abstract fun learnWordDao(): LearnWordDao
    abstract fun learnCardDao(): LearnCardDao
    abstract fun wishItemDao(): WishItemDao
    abstract fun inspirationDao(): InspirationDao

    companion object {
        @Volatile
        private var instance: AkashicDatabase? = null

        @Volatile
        private var slotInstance: AkashicDatabase? = null

        /** The database of this process's data root: the default one, or the profile slot's (slot.ProfileSlot). */
        fun get(context: Context): AkashicDatabase =
            if (com.akashicrecords.slot.ProfileSlot.active) slot(context) else default(context)

        // A profile slot: SQLCipher 4 with its default settings and the raw 32-byte key, given as the "x'<64 hex>'"
        // key string so that no passphrase derivation is added on top: the same file the PC opens with
        // PRAGMA key = "x'<hex>'" (KeyedSqlite). Created fresh at the current version (no migration runs on it);
        // TRUNCATE journal, so the one file is the whole database between transactions.
        @Synchronized
        private fun slot(context: Context): AkashicDatabase {
            slotInstance?.let { return it }
            val key = checkNotNull(com.akashicrecords.slot.ProfileSlot.key())
            System.loadLibrary("sqlcipher")
            val file = com.akashicrecords.slot.ProfileSlot.databaseFile(context, key)
            file.parentFile?.mkdirs()
            val pass = "x'${key.dbKeyHex}'".toByteArray(Charsets.US_ASCII)
            return Room.databaseBuilder(context.applicationContext, AkashicDatabase::class.java, file.absolutePath)
                .openHelperFactory(net.zetetic.database.sqlcipher.SupportOpenHelperFactory(pass))
                .addMigrations(MIGRATION_1_2, MIGRATION_2_3, MIGRATION_3_4, MIGRATION_4_5, MIGRATION_5_6, MIGRATION_6_7, MIGRATION_7_8, MIGRATION_8_9, MIGRATION_9_10, MIGRATION_10_11, MIGRATION_11_12, MIGRATION_12_13, MIGRATION_13_14, MIGRATION_14_15, MIGRATION_15_16, MIGRATION_16_17, MIGRATION_17_18, MIGRATION_18_19, MIGRATION_19_20, MIGRATION_20_21, MIGRATION_21_22, MIGRATION_22_23, MIGRATION_23_24, MIGRATION_24_25, MIGRATION_25_26, MIGRATION_26_27, MIGRATION_27_28, MIGRATION_28_29, MIGRATION_29_30)
                .setJournalMode(JournalMode.TRUNCATE)
                .addCallback(object : Callback() {
                    override fun onOpen(db: SupportSQLiteDatabase) {
                        db.execSQL(com.akashicrecords.slot.ProfileSlot.INDEX_DDL)
                    }
                })
                .build().also { slotInstance = it }
        }

        /** Closes the profile slot's database (before its files are deleted: slot.SlotSpace); the next get() opens it anew. */
        @Synchronized
        fun closeSlot() {
            slotInstance?.close()
            slotInstance = null
        }

        /**
         * The default database whatever the data root. Only for what must keep showing default-mode data while the
         * process is in a profile slot: the home-screen widgets and the calendar reminders.
         * Built once under the lock: two threads opening it at the same moment (a widget and the app) would each build
         * their own Room instance on the same file, with two invalidation trackers that never hear of each other.
         */
        fun default(context: Context): AkashicDatabase = instance ?: buildDefault(context)

        @Synchronized
        private fun buildDefault(context: Context): AkashicDatabase =
            instance ?: Room.databaseBuilder(
                context.applicationContext,
                AkashicDatabase::class.java,
                "akashic.db",
            ).addMigrations(MIGRATION_1_2, MIGRATION_2_3, MIGRATION_3_4, MIGRATION_4_5, MIGRATION_5_6, MIGRATION_6_7, MIGRATION_7_8, MIGRATION_8_9, MIGRATION_9_10, MIGRATION_10_11, MIGRATION_11_12, MIGRATION_12_13, MIGRATION_13_14, MIGRATION_14_15, MIGRATION_15_16, MIGRATION_16_17, MIGRATION_17_18, MIGRATION_18_19, MIGRATION_19_20, MIGRATION_20_21, MIGRATION_21_22, MIGRATION_22_23, MIGRATION_23_24, MIGRATION_24_25, MIGRATION_25_26, MIGRATION_26_27, MIGRATION_27_28, MIGRATION_28_29, MIGRATION_29_30).build().also { instance = it }

        // v2: phone-only poem formatting next to the PC columns (the desktop schema has the same
        // columns, so imports and the future sync carry both layouts).
        val MIGRATION_1_2 = object : Migration(1, 2) {
            override fun migrate(db: SupportSQLiteDatabase) {
                db.execSQL("ALTER TABLE `Poem` ADD COLUMN `MobileTextAlignment` TEXT")
                db.execSQL("ALTER TABLE `Poem` ADD COLUMN `MobileFontSize` REAL")
                db.execSQL("ALTER TABLE `Poem` ADD COLUMN `MobileBold` INTEGER")
                db.execSQL("ALTER TABLE `Poem` ADD COLUMN `MobileItalic` INTEGER")
                db.execSQL("ALTER TABLE `Poem` ADD COLUMN `MobileRichContent` TEXT")
            }
        }

        // v3: the Lecture module (phone only). Same two tables in the desktop SchemaInitializer, so both schemas
        // stay identical for imports and the future sync.
        val MIGRATION_2_3 = object : Migration(2, 3) {
            override fun migrate(db: SupportSQLiteDatabase) {
                db.execSQL(
                    "CREATE TABLE IF NOT EXISTS `Book` (`Id` INTEGER PRIMARY KEY AUTOINCREMENT NOT NULL, " +
                        "`Title` TEXT NOT NULL, `Author` TEXT NOT NULL, `FilePath` TEXT NOT NULL, `CoverPath` TEXT, " +
                        "`AddedAt` TEXT NOT NULL, `LastReadAt` TEXT, `Locator` TEXT, `Progress` REAL NOT NULL, `ArtworkId` INTEGER)",
                )
                db.execSQL(
                    "CREATE TABLE IF NOT EXISTS `BookHighlight` (`Id` INTEGER PRIMARY KEY AUTOINCREMENT NOT NULL, " +
                        "`BookId` INTEGER NOT NULL, `Chapter` INTEGER NOT NULL, `Text` TEXT NOT NULL, `Note` TEXT NOT NULL, " +
                        "`Locator` TEXT NOT NULL, `CreatedAt` TEXT NOT NULL, `ObservationId` INTEGER)",
                )
            }
        }

        // v4: Références (image boards). Same two tables in the desktop SchemaInitializer.
        val MIGRATION_3_4 = object : Migration(3, 4) {
            override fun migrate(db: SupportSQLiteDatabase) {
                db.execSQL(
                    "CREATE TABLE IF NOT EXISTS `RefBoard` (`Id` INTEGER PRIMARY KEY AUTOINCREMENT NOT NULL, " +
                        "`Title` TEXT NOT NULL, `CreatedAt` TEXT NOT NULL)",
                )
                db.execSQL(
                    "CREATE TABLE IF NOT EXISTS `RefImage` (`Id` INTEGER PRIMARY KEY AUTOINCREMENT NOT NULL, " +
                        "`BoardId` INTEGER, `ImagePath` TEXT NOT NULL, `Title` TEXT NOT NULL, `Author` TEXT NOT NULL, " +
                        "`Source` TEXT NOT NULL, `SourceUrl` TEXT, `PageUrl` TEXT, `Width` INTEGER NOT NULL, " +
                        "`Height` INTEGER NOT NULL, `Note` TEXT NOT NULL, `CreatedAt` TEXT NOT NULL)",
                )
            }
        }

        // v5: Mots croisés (phone only). Same table in the desktop SchemaInitializer.
        val MIGRATION_4_5 = object : Migration(4, 5) {
            override fun migrate(db: SupportSQLiteDatabase) {
                db.execSQL(
                    "CREATE TABLE IF NOT EXISTS `CrosswordGame` (`Id` INTEGER PRIMARY KEY AUTOINCREMENT NOT NULL, " +
                        "`Title` TEXT NOT NULL, `Source` TEXT NOT NULL, `PuzzleJson` TEXT NOT NULL, `Progress` TEXT NOT NULL, " +
                        "`CreatedAt` TEXT NOT NULL, `UpdatedAt` TEXT NOT NULL, `CompletedAt` TEXT)",
                )
            }
        }

        // v6: Billets (phone only). Same table in the desktop SchemaInitializer.
        val MIGRATION_5_6 = object : Migration(5, 6) {
            override fun migrate(db: SupportSQLiteDatabase) {
                db.execSQL(
                    "CREATE TABLE IF NOT EXISTS `Ticket` (`Id` INTEGER PRIMARY KEY AUTOINCREMENT NOT NULL, " +
                        "`Title` TEXT NOT NULL, `FilePath` TEXT NOT NULL, `MimeType` TEXT NOT NULL, `Date` TEXT NOT NULL, " +
                        "`EventId` INTEGER, `EventTitle` TEXT NOT NULL, `CreatedAt` TEXT NOT NULL)",
                )
            }
        }

        // v7: an observation can belong to any item, not only an artwork. Same two columns and the same backfill in
        // the desktop SchemaInitializer; the rows from before are artwork observations.
        val MIGRATION_6_7 = object : Migration(6, 7) {
            override fun migrate(db: SupportSQLiteDatabase) {
                db.execSQL("ALTER TABLE `Observation` ADD COLUMN `OwnerKind` TEXT NOT NULL DEFAULT 'Artwork'")
                db.execSQL("ALTER TABLE `Observation` ADD COLUMN `OwnerId` INTEGER NOT NULL DEFAULT 0")
                db.execSQL("UPDATE `Observation` SET `OwnerId` = `ArtworkId` WHERE `OwnerKind` = 'Artwork' AND `OwnerId` = 0")
            }
        }

        // v8: the shopping list (phone only) and the portions a recipe gives, which the list scales from. Same
        // table and same column in the desktop SchemaInitializer.
        val MIGRATION_7_8 = object : Migration(7, 8) {
            override fun migrate(db: SupportSQLiteDatabase) {
                db.execSQL("ALTER TABLE `Recipe` ADD COLUMN `Servings` INTEGER NOT NULL DEFAULT 0")
                db.execSQL(
                    "CREATE TABLE IF NOT EXISTS `ShoppingItem` (`Id` INTEGER PRIMARY KEY AUTOINCREMENT NOT NULL, " +
                        "`Name` TEXT NOT NULL, `Quantity` REAL, `Unit` TEXT NOT NULL, `IsDone` INTEGER NOT NULL, " +
                        "`Source` TEXT NOT NULL, `CreatedAt` TEXT NOT NULL)",
                )
            }
        }

        // v9: the time a ticket's transport leaves. Same two columns in the desktop SchemaInitializer.
        val MIGRATION_8_9 = object : Migration(8, 9) {
            override fun migrate(db: SupportSQLiteDatabase) {
                db.execSQL("ALTER TABLE `Ticket` ADD COLUMN `Hour` INTEGER")
                db.execSQL("ALTER TABLE `Ticket` ADD COLUMN `Minute` INTEGER")
            }
        }

        // v10: quick notes (Quotidien › Notes). Same table in the desktop SchemaInitializer.
        val MIGRATION_9_10 = object : Migration(9, 10) {
            override fun migrate(db: SupportSQLiteDatabase) {
                db.execSQL(
                    "CREATE TABLE IF NOT EXISTS `QuickNote` (`Id` INTEGER PRIMARY KEY AUTOINCREMENT NOT NULL, `Text` TEXT NOT NULL, " +
                        "`IsChecklist` INTEGER NOT NULL, `IsPinned` INTEGER NOT NULL, `CreatedAt` TEXT NOT NULL, `UpdatedAt` TEXT NOT NULL)",
                )
            }
        }

        // v11: styles (profile slot, managed on the PC). Same table in the desktop SchemaInitializer.
        val MIGRATION_10_11 = object : Migration(10, 11) {
            override fun migrate(db: SupportSQLiteDatabase) {
                db.execSQL(
                    "CREATE TABLE IF NOT EXISTS `Style` (`Id` INTEGER PRIMARY KEY AUTOINCREMENT NOT NULL, `Name` TEXT NOT NULL, " +
                        "`Trigger` TEXT NOT NULL, `Words` TEXT NOT NULL, `Layers` TEXT NOT NULL, `CreatedAt` TEXT NOT NULL, `UpdatedAt` TEXT NOT NULL)",
                )
            }
        }

        // v12: the picture a photo came from (a version kept apart, a ×4 copy). Same column in the desktop
        // SchemaInitializer (there with ON DELETE SET NULL; here PhotoDao.delete empties the links itself).
        val MIGRATION_11_12 = object : Migration(11, 12) {
            override fun migrate(db: SupportSQLiteDatabase) {
                db.execSQL("ALTER TABLE `Photo` ADD COLUMN `VersionOfId` INTEGER")
            }
        }

        // v13: « Corbeille Akashic ». A deleted item keeps its row for 30 days with the time it was deleted (data/AkashicBin);
        // null = in use. Same column in the desktop SchemaInitializer (AkashicBin.Tables there).
        val MIGRATION_12_13 = object : Migration(12, 13) {
            override fun migrate(db: SupportSQLiteDatabase) {
                for (table in AkashicBin.V13_TABLES) db.execSQL("ALTER TABLE `$table` ADD COLUMN `DeletedAt` TEXT")
            }
        }

        // v14: the sync's notices (conflicts, items kept by edit-beats-delete), synchronised so every device lists them.
        // Same table in the desktop SchemaInitializer (there with DEFAULT '' on the text columns).
        val MIGRATION_13_14 = object : Migration(13, 14) {
            override fun migrate(db: SupportSQLiteDatabase) {
                db.execSQL(
                    "CREATE TABLE IF NOT EXISTS `SyncNotice` (`Id` INTEGER PRIMARY KEY AUTOINCREMENT NOT NULL, `Kind` TEXT NOT NULL, " +
                        "`EntityType` TEXT NOT NULL, `EntitySyncId` TEXT NOT NULL, `Label` TEXT NOT NULL, `Field` TEXT NOT NULL, " +
                        "`KeptValue` TEXT, `LostValue` TEXT, `KeptDevice` TEXT NOT NULL, `LostDevice` TEXT NOT NULL, `CreatedAt` TEXT NOT NULL)",
                )
            }
        }

        // v15: albums. `DeletedAt`: an album goes to the Corbeille Akashic with its photos (data/AkashicBin); `HiddenAt`:
        // « Ranger l'album » (out of the chips and of « Toutes », kept; null = in view). Same columns in the desktop
        // SchemaInitializer.
        val MIGRATION_14_15 = object : Migration(14, 15) {
            override fun migrate(db: SupportSQLiteDatabase) {
                db.execSQL("ALTER TABLE `PhotoAlbum` ADD COLUMN `DeletedAt` TEXT")
                db.execSQL("ALTER TABLE `PhotoAlbum` ADD COLUMN `HiddenAt` TEXT")
            }
        }

        // v16: the Ladder (profile slot only, empty elsewhere): a game, the stages of its subject, its tools, the pictures
        // of each round (data/Ladders.kt). Same tables in the desktop SchemaInitializer (there with REFERENCES LadderGame
        // ON DELETE CASCADE on GameId).
        val MIGRATION_15_16 = object : Migration(15, 16) {
            override fun migrate(db: SupportSQLiteDatabase) {
                db.execSQL(
                    "CREATE TABLE IF NOT EXISTS `LadderGame` (`Id` INTEGER PRIMARY KEY AUTOINCREMENT NOT NULL, `Subject` TEXT NOT NULL, " +
                        "`ToolTheme` TEXT NOT NULL, `Currency` TEXT NOT NULL, `State` TEXT NOT NULL, `IsCurrent` INTEGER NOT NULL, " +
                        "`CreatedAt` TEXT NOT NULL, `UpdatedAt` TEXT NOT NULL)",
                )
                db.execSQL(
                    "CREATE TABLE IF NOT EXISTS `LadderStage` (`Id` INTEGER PRIMARY KEY AUTOINCREMENT NOT NULL, `GameId` INTEGER NOT NULL, " +
                        "`Position` INTEGER NOT NULL, `Name` TEXT NOT NULL, `Picture` TEXT NOT NULL)",
                )
                db.execSQL(
                    "CREATE TABLE IF NOT EXISTS `LadderTool` (`Id` INTEGER PRIMARY KEY AUTOINCREMENT NOT NULL, `GameId` INTEGER NOT NULL, " +
                        "`Tier` INTEGER NOT NULL, `Position` INTEGER NOT NULL, `Name` TEXT NOT NULL, `Icon` TEXT NOT NULL, `IconPath` TEXT NOT NULL)",
                )
                db.execSQL(
                    "CREATE TABLE IF NOT EXISTS `LadderShot` (`Id` INTEGER PRIMARY KEY AUTOINCREMENT NOT NULL, `GameId` INTEGER NOT NULL, " +
                        "`Round` INTEGER NOT NULL, `Stage` INTEGER NOT NULL, `ImagePath` TEXT NOT NULL, `CreatedAt` TEXT NOT NULL)",
                )
            }
        }

        // v17: the roguelike (ladder.RogueRun): a game's stages per run (Round) with the floor's enemies (Enemies, JSON),
        // and each picture's weak points (Zones, JSON). Same columns in the desktop SchemaInitializer.
        val MIGRATION_16_17 = object : Migration(16, 17) {
            override fun migrate(db: SupportSQLiteDatabase) {
                db.execSQL("ALTER TABLE `LadderStage` ADD COLUMN `Round` INTEGER NOT NULL DEFAULT 0")
                db.execSQL("ALTER TABLE `LadderStage` ADD COLUMN `Enemies` TEXT NOT NULL DEFAULT ''")
                db.execSQL("ALTER TABLE `LadderShot` ADD COLUMN `Zones` TEXT NOT NULL DEFAULT ''")
            }
        }

        // v18: the roguelike's saved games (settings kept under a name). Same table in the desktop SchemaInitializer.
        val MIGRATION_17_18 = object : Migration(17, 18) {
            override fun migrate(db: SupportSQLiteDatabase) {
                db.execSQL(
                    "CREATE TABLE IF NOT EXISTS `LadderPreset` (`Id` INTEGER PRIMARY KEY AUTOINCREMENT NOT NULL, `Name` TEXT NOT NULL, " +
                        "`Subject` TEXT NOT NULL, `ToolTheme` TEXT NOT NULL, `Hint` TEXT NOT NULL, `CreatedAt` TEXT NOT NULL, `UpdatedAt` TEXT NOT NULL)",
                )
            }
        }

        // v19: the times a recipe was cooked (cooking mode, « C'est prêt ! »). Same table in the desktop SchemaInitializer.
        val MIGRATION_18_19 = object : Migration(18, 19) {
            override fun migrate(db: SupportSQLiteDatabase) {
                db.execSQL(
                    "CREATE TABLE IF NOT EXISTS `CookLog` (`Id` INTEGER PRIMARY KEY AUTOINCREMENT NOT NULL, `RecipeId` INTEGER NOT NULL, " +
                        "`CookedAt` TEXT NOT NULL, `Minutes` INTEGER NOT NULL, `CreatedAt` TEXT NOT NULL)",
                )
            }
        }

        // v20: « Personnalisation » of the Nouveau look (docs/look-tweaks/SPEC.md). Same table in the desktop SchemaInitializer.
        val MIGRATION_19_20 = object : Migration(19, 20) {
            override fun migrate(db: SupportSQLiteDatabase) {
                db.execSQL(
                    "CREATE TABLE IF NOT EXISTS `LookTweak` (`Id` INTEGER PRIMARY KEY AUTOINCREMENT NOT NULL, `Scope` TEXT NOT NULL, " +
                        "`Mode` TEXT NOT NULL, `Key` TEXT NOT NULL, `Value` TEXT NOT NULL, `CreatedAt` TEXT NOT NULL, `UpdatedAt` TEXT NOT NULL)",
                )
            }
        }

        // v21: when a transition step was added and when it was marked done (cleared when unmarked). NULL = unknown
        // (older steps, older devices). Same columns in the desktop SchemaInitializer, synced like every column.
        val MIGRATION_20_21 = object : Migration(20, 21) {
            override fun migrate(db: SupportSQLiteDatabase) {
                db.execSQL("ALTER TABLE `TransitionStep` ADD COLUMN `CreatedAt` TEXT")
                db.execSQL("ALTER TABLE `TransitionStep` ADD COLUMN `DoneAt` TEXT")
            }
        }

        // v22: more kinds go to the « Corbeille Akashic » instead of being deleted at once: observations, journal photos,
        // books and their highlights, tickets (data/AkashicBin.V22_TABLES). Same column in the desktop SchemaInitializer
        // (its loop over AkashicBin.Tables), synced like every column. Also the two tables of the learning games
        // (data/Learn.kt), same in the desktop SchemaInitializer, synced.
        val MIGRATION_21_22 = object : Migration(21, 22) {
            override fun migrate(db: SupportSQLiteDatabase) {
                for (table in AkashicBin.V22_TABLES) db.execSQL("ALTER TABLE `$table` ADD COLUMN `DeletedAt` TEXT")
                db.execSQL(
                    "CREATE TABLE IF NOT EXISTS `LearnWord` (`Id` INTEGER PRIMARY KEY AUTOINCREMENT NOT NULL, `Word` TEXT NOT NULL, " +
                        "`Definition` TEXT NOT NULL, `Example` TEXT, `Source` TEXT, `CreatedAt` TEXT NOT NULL, `UpdatedAt` TEXT NOT NULL, `DeletedAt` TEXT)",
                )
                db.execSQL(
                    "CREATE TABLE IF NOT EXISTS `LearnCard` (`Id` INTEGER PRIMARY KEY AUTOINCREMENT NOT NULL, `Game` TEXT NOT NULL, " +
                        "`ItemKey` TEXT NOT NULL, `Due` TEXT, `IntervalDays` REAL NOT NULL, `Ease` REAL NOT NULL, `Reps` INTEGER NOT NULL, " +
                        "`Lapses` INTEGER NOT NULL, `LastSeen` TEXT, `UpdatedAt` TEXT NOT NULL)",
                )
                db.execSQL("CREATE UNIQUE INDEX IF NOT EXISTS `index_LearnCard_Game_ItemKey` ON `LearnCard` (`Game`, `ItemKey`)")
            }
        }

        /** v23: Collections' « Envies » (À lire, À jouer, À acheter) and Art › Inspirations; same columns as the desktop. */
        val MIGRATION_22_23 = object : Migration(22, 23) {
            override fun migrate(db: SupportSQLiteDatabase) {
                db.execSQL(
                    "CREATE TABLE IF NOT EXISTS `WishItem` (`Id` INTEGER PRIMARY KEY AUTOINCREMENT NOT NULL, `List` TEXT NOT NULL, `Title` TEXT NOT NULL, " +
                        "`Kind` TEXT NOT NULL, `Priority` INTEGER NOT NULL, `CoverImagePath` TEXT, `Note` TEXT NOT NULL, `CreatedAt` TEXT NOT NULL, " +
                        "`UpdatedAt` TEXT NOT NULL, `DeletedAt` TEXT)",
                )
                db.execSQL(
                    "CREATE TABLE IF NOT EXISTS `Inspiration` (`Id` INTEGER PRIMARY KEY AUTOINCREMENT NOT NULL, `Kind` TEXT NOT NULL, `Title` TEXT NOT NULL, " +
                        "`Body` TEXT NOT NULL, `Author` TEXT, `Tags` TEXT NOT NULL, `CreatedAt` TEXT NOT NULL, `UpdatedAt` TEXT NOT NULL, `DeletedAt` TEXT)",
                )
            }
        }

        /** v24: every song heard (MusicListen), synced with the desktop's table of the same name; drives the suggestions. */
        val MIGRATION_23_24 = object : Migration(23, 24) {
            override fun migrate(db: SupportSQLiteDatabase) {
                db.execSQL(
                    "CREATE TABLE IF NOT EXISTS `MusicListen` (`Id` INTEGER PRIMARY KEY AUTOINCREMENT NOT NULL, `Artist` TEXT NOT NULL, " +
                        "`Title` TEXT NOT NULL, `PlayedAt` TEXT NOT NULL, `Skipped` INTEGER NOT NULL)",
                )
            }
        }

        /** v25: artists never suggested again (MusicArtistBlock), synced with the desktop's table of the same name. */
        val MIGRATION_24_25 = object : Migration(24, 25) {
            override fun migrate(db: SupportSQLiteDatabase) {
                db.execSQL(
                    "CREATE TABLE IF NOT EXISTS `MusicArtistBlock` (`Id` INTEGER PRIMARY KEY AUTOINCREMENT NOT NULL, `Artist` TEXT NOT NULL, " +
                        "`BlockedAt` TEXT NOT NULL)",
                )
            }
        }

        /** v26: versions of one dish (journaux/RecipeVersions); same columns as the desktop. */
        val MIGRATION_25_26 = object : Migration(25, 26) {
            override fun migrate(db: SupportSQLiteDatabase) {
                db.execSQL("ALTER TABLE `Recipe` ADD COLUMN `VersionOfId` INTEGER")
                db.execSQL("ALTER TABLE `Recipe` ADD COLUMN `VersionName` TEXT NOT NULL DEFAULT ''")
            }
        }

        // v27: Organisation. A project cut into stages, a transition's levels and their question. Same columns on the desktop.
        val MIGRATION_26_27 = object : Migration(26, 27) {
            override fun migrate(db: SupportSQLiteDatabase) {
                db.execSQL("ALTER TABLE `ProjectTask` ADD COLUMN `IsStage` INTEGER NOT NULL DEFAULT 0")
                db.execSQL("ALTER TABLE `ProjectTask` ADD COLUMN `StageId` INTEGER")
                db.execSQL("ALTER TABLE `ProjectTask` ADD COLUMN `DoneAt` TEXT")
                db.execSQL("ALTER TABLE `TransitionStep` ADD COLUMN `IsFact` INTEGER NOT NULL DEFAULT 0")
                db.execSQL("ALTER TABLE `TransitionStep` ADD COLUMN `Effort` INTEGER")
                db.execSQL("ALTER TABLE `TransitionStep` ADD COLUMN `EffortAt` TEXT")
                db.execSQL("ALTER TABLE `TransitionStep` ADD COLUMN `EffortSince` TEXT")
                db.execSQL("ALTER TABLE `TransitionStep` ADD COLUMN `EffortCount` INTEGER NOT NULL DEFAULT 0")
                db.execSQL("ALTER TABLE `TransitionStep` ADD COLUMN `AskedAt` TEXT")
                db.execSQL("ALTER TABLE `TransitionStep` ADD COLUMN `AskOpen` INTEGER NOT NULL DEFAULT 0")
                db.execSQL("ALTER TABLE `TransitionStep` ADD COLUMN `AskMisses` INTEGER NOT NULL DEFAULT 0")
            }
        }

        /** v30: « Carnet », the address book (data/Contacts.kt); same columns as the desktop. */
        val MIGRATION_29_30 = object : Migration(29, 30) {
            override fun migrate(db: SupportSQLiteDatabase) {
                db.execSQL(
                    "CREATE TABLE IF NOT EXISTS `Contact` (`Id` INTEGER PRIMARY KEY AUTOINCREMENT NOT NULL, `Name` TEXT NOT NULL, " +
                        "`Address` TEXT NOT NULL, `Phone` TEXT NOT NULL, `Email` TEXT NOT NULL, `Notes` TEXT NOT NULL, " +
                        "`CreatedAt` TEXT NOT NULL, `DeletedAt` TEXT)",
                )
            }
        }

        /** v29: « Blind test » (data/BlindTests.kt): its finished games, same columns as the desktop. */
        val MIGRATION_28_29 = object : Migration(28, 29) {
            override fun migrate(db: SupportSQLiteDatabase) {
                db.execSQL(
                    "CREATE TABLE IF NOT EXISTS `BlindTestGame` (`Id` INTEGER PRIMARY KEY AUTOINCREMENT NOT NULL, `PlayedAt` TEXT NOT NULL, " +
                        "`Source` TEXT NOT NULL, `Hard` INTEGER NOT NULL, `Songs` INTEGER NOT NULL, `Score` INTEGER NOT NULL)",
                )
            }
        }

        /** v28: « Séance de croquis » (data/Sketches.kt); two new tables, same columns as the desktop. */
        val MIGRATION_27_28 = object : Migration(27, 28) {
            override fun migrate(db: SupportSQLiteDatabase) {
                db.execSQL(
                    "CREATE TABLE IF NOT EXISTS `SketchSession` (`Id` INTEGER PRIMARY KEY AUTOINCREMENT NOT NULL, `CreatedAt` TEXT NOT NULL, " +
                        "`Seconds` INTEGER NOT NULL, `Boards` TEXT NOT NULL, `SheetPath` TEXT, `DeletedAt` TEXT)",
                )
                db.execSQL(
                    "CREATE TABLE IF NOT EXISTS `SketchShot` (`Id` INTEGER PRIMARY KEY AUTOINCREMENT NOT NULL, `SessionId` INTEGER NOT NULL, " +
                        "`ImageId` INTEGER NOT NULL, `Position` INTEGER NOT NULL, `SeenAt` TEXT NOT NULL)",
                )
            }
        }
    }
}
