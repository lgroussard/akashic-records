package com.akashicrecords.data

import androidx.room.ColumnInfo
import androidx.room.Entity
import androidx.room.PrimaryKey
import androidx.room.TypeConverter
import java.time.LocalDate
import java.time.LocalDateTime

// Column names mirror the desktop schema (SchemaInitializer) exactly, so the same
// akashic.db opens unchanged. Dates are ISO strings (as the desktop stores TEXT);
// enum-backed columns are plain Int (ordinal). Booleans are native (Room -> INTEGER).

// ---- Collections ----
@Entity(tableName = "Artwork")
data class Artwork(
    @PrimaryKey(autoGenerate = true) val Id: Int = 0,
    val Title: String,
    val Category: Int,
    val Tier: Int,
    val CreatedAt: String,
    val CoverImagePath: String?,
    val WatchPriority: Int,
    // « Corbeille Akashic » (schema v13): when it was deleted, null while in use. Every list leaves such rows out (data/AkashicBin).
    val DeletedAt: String? = null,
)

@Entity(tableName = "EvaluationAxis")
data class EvaluationAxis(
    @PrimaryKey(autoGenerate = true) val Id: Int = 0,
    val Name: String,
)

@Entity(tableName = "ArtworkEvaluation")
data class ArtworkEvaluation(
    @PrimaryKey(autoGenerate = true) val Id: Int = 0,
    val ArtworkId: Int,
    val AxisId: Int,
    val Score: Int,
)

// An observation belongs to any item (schema v7): OwnerKind is one of Artwork, JournalEntry, Poem, Recipe, Photo,
// RefImage, MusicTrack (the PC's SearchResultKind names) and OwnerId that item's id. ArtworkId stays NOT NULL, as on
// the PC, and is 0 when the owner is not an artwork. The phone only creates artwork observations (Collections fiche,
// book highlights); the other kinds arrive from the PC and are shown read-only.
@Entity(tableName = "Observation")
data class Observation(
    @PrimaryKey(autoGenerate = true) val Id: Int = 0,
    val ArtworkId: Int,
    val Subject: String,
    val Content: String,
    val CreatedAt: String,
    @ColumnInfo(defaultValue = "Artwork") val OwnerKind: String = "Artwork",
    @ColumnInfo(defaultValue = "0") val OwnerId: Int = 0,
    // « Corbeille Akashic » (schema v22): when it was deleted, null while in use. Every list leaves such rows out (data/AkashicBin).
    val DeletedAt: String? = null,
) {
    companion object {
        // Every place the phone writes one goes through here, so owner and ArtworkId never disagree.
        fun ofArtwork(artworkId: Int, subject: String, content: String, createdAt: String) =
            Observation(ArtworkId = artworkId, Subject = subject, Content = content, CreatedAt = createdAt, OwnerKind = "Artwork", OwnerId = artworkId)
    }
}

// ---- Journaux ----
@Entity(tableName = "JournalEntry")
data class JournalEntry(
    @PrimaryKey(autoGenerate = true) val Id: Int = 0,
    val Title: String,
    val Text: String,
    val EntryDate: String,
    val Tags: String,
    // « Corbeille Akashic » (schema v13): when it was deleted, null while in use. Every list leaves such rows out (data/AkashicBin).
    val DeletedAt: String? = null,
)

@Entity(tableName = "JournalPhoto")
data class JournalPhoto(
    @PrimaryKey(autoGenerate = true) val Id: Int = 0,
    val EntryId: Int,
    val ImagePath: String,
    // « Corbeille Akashic » (schema v22): the photo waits in the bin, its file kept until the purge (data/AkashicBin).
    val DeletedAt: String? = null,
)

@Entity(tableName = "Recipe")
data class Recipe(
    @PrimaryKey(autoGenerate = true) val Id: Int = 0,
    val Title: String,
    val Category: String,
    val Ingredients: String,
    val Instructions: String,
    val Notes: String,
    val Tags: String,
    val CoverImagePath: String?,
    val CreatedAt: String,
    // Portions (one person, one meal) the recipe gives as written; 0 = not said (schema v8). The shopping
    // list scales the ingredients from it.
    @ColumnInfo(defaultValue = "0") val Servings: Int = 0,
    // « Corbeille Akashic » (schema v13): when it was deleted, null while in use. Every list leaves such rows out (data/AkashicBin).
    val DeletedAt: String? = null,
    // Another version of the same dish (schema v26, journaux/RecipeVersions): the id of the first one, null on that one;
    // and what this version is called (« Vegan »), empty when not said.
    val VersionOfId: Int? = null,
    @ColumnInfo(defaultValue = "") val VersionName: String = "",
)

@Entity(tableName = "Recueil")
data class Recueil(
    @PrimaryKey(autoGenerate = true) val Id: Int = 0,
    val Title: String,
    val CreatedAt: String,
    val Summary: String,
    // « Corbeille Akashic » (schema v13): when it was deleted, null while in use. Every list leaves such rows out (data/AkashicBin).
    val DeletedAt: String? = null,
)

@Entity(tableName = "Poem")
data class Poem(
    @PrimaryKey(autoGenerate = true) val Id: Int = 0,
    val RecueilId: Int?,
    val Title: String,
    val Text: String,
    val Tags: String,
    val ImagePath: String?,
    val CreatedAt: String,
    val TextAlignment: String,
    val Margin: Double,
    val FontSize: Double,
    val FontFamily: String,
    val Bold: Boolean,
    val Italic: Boolean,
    val RichContent: String,
    val EditorWidth: Double,
    // Phone-only formatting (schema v2), separate from the PC columns above so one poem can be
    // laid out differently on each. Null = not set on the phone yet: the PC value is used.
    // MobileRichContent is reserved for per-word formatting on the phone (the PC equivalent is
    // RichContent, a XAML FlowDocument); unused for now.
    val MobileTextAlignment: String? = null,
    val MobileFontSize: Double? = null,
    val MobileBold: Boolean? = null,
    val MobileItalic: Boolean? = null,
    val MobileRichContent: String? = null,
    // « Corbeille Akashic » (schema v13): when it was deleted, null while in use. Every list leaves such rows out (data/AkashicBin).
    val DeletedAt: String? = null,
)

// ---- Canvas / artistic projects ----
@Entity(tableName = "ArtisticProject")
data class ArtisticProject(
    @PrimaryKey(autoGenerate = true) val Id: Int = 0,
    val Title: String,
    val CreatedAt: String,
    // « Corbeille Akashic » (schema v22): when it was deleted, null while in use; its canvas and Fil come back with it.
    val DeletedAt: String? = null,
)

@Entity(tableName = "Reference")
data class Reference(
    @PrimaryKey(autoGenerate = true) val Id: Int = 0,
    val ObservationId: Int,
    val ProjectId: Int,
)

@Entity(tableName = "CanvasElement")
data class CanvasElement(
    @PrimaryKey(autoGenerate = true) val Id: Int = 0,
    val ProjectId: Int,
    val Type: Int,
    val X: Double,
    val Y: Double,
    val TextContent: String?,
    val ImagePath: String?,
    val ObservationId: Int?,
    val Width: Double?,
    val Height: Double?,
)

@Entity(tableName = "CanvasConnector")
data class CanvasConnector(
    @PrimaryKey(autoGenerate = true) val Id: Int = 0,
    val ProjectId: Int,
    val FromElementId: Int,
    val ToElementId: Int,
)

// ---- Organisation ----
@Entity(tableName = "PersonalProject")
data class PersonalProject(
    @PrimaryKey(autoGenerate = true) val Id: Int = 0,
    val Title: String,
    val Description: String,
    val Status: Int,
    val Deadline: String?,
    val CreatedAt: String,
    // « Corbeille Akashic » (schema v13): when it was deleted, null while in use. Every list leaves such rows out (data/AkashicBin).
    val DeletedAt: String? = null,
)

@Entity(tableName = "ProjectTask")
data class ProjectTask(
    @PrimaryKey(autoGenerate = true) val Id: Int = 0,
    val ProjectId: Int,
    val Text: String,
    val IsDone: Boolean,
    val SortOrder: Int,
    // « Corbeille Akashic » (schema v13): when it was deleted, null while in use. Every list leaves such rows out (data/AkashicBin).
    val DeletedAt: String? = null,
    // Schema v27: a stage of the project (« étape »), a line of the same list that holds others (organisation/ProjectStages.kt);
    // the stage a task belongs to (null = none, or the first one); the day it was ticked.
    @androidx.room.ColumnInfo(defaultValue = "0") val IsStage: Boolean = false,
    val StageId: Int? = null,
    val DoneAt: String? = null,
)

@Entity(tableName = "Transition")
data class Transition(
    @PrimaryKey(autoGenerate = true) val Id: Int = 0,
    val Title: String,
    val Description: String,
    val CurrentState: String,
    val DesiredState: String,
    val Notes: String,
    val Resources: String,
    val ReminderText: String,
    val ShowOnDesktop: Boolean,
    val CreatedAt: String,
    // « Corbeille Akashic » (schema v13): when it was deleted, null while in use. Every list leaves such rows out (data/AkashicBin).
    val DeletedAt: String? = null,
)

@Entity(tableName = "TransitionStep")
data class TransitionStep(
    @PrimaryKey(autoGenerate = true) val Id: Int = 0,
    val TransitionId: Int,
    val Text: String,
    val IsDone: Boolean,
    val SortOrder: Int,
    // « Corbeille Akashic » (schema v13): when it was deleted, null while in use. Every list leaves such rows out (data/AkashicBin).
    val DeletedAt: String? = null,
    // Schema v21: when the step was added / marked done (desktop "O" shape, see nowIso). Null = unknown (older steps,
    // older devices); DoneAt is also null while the step is not done.
    val CreatedAt: String? = null,
    val DoneAt: String? = null,
    // Schema v27 (organisation/Paliers.kt): a fact ticked once it happened, otherwise a habit; the last answer to « Tu dois
    // encore y penser ? », its day, since when it is the same and how many times in a row; the card: the day it was last
    // shown, whether it waits for an answer, how many went unanswered.
    @androidx.room.ColumnInfo(defaultValue = "0") val IsFact: Boolean = false,
    val Effort: Int? = null,
    val EffortAt: String? = null,
    val EffortSince: String? = null,
    @androidx.room.ColumnInfo(defaultValue = "0") val EffortCount: Int = 0,
    val AskedAt: String? = null,
    @androidx.room.ColumnInfo(defaultValue = "0") val AskOpen: Boolean = false,
    @androidx.room.ColumnInfo(defaultValue = "0") val AskMisses: Int = 0,
)

// ---- Archives (photos) ----
@Entity(tableName = "PhotoAlbum")
data class PhotoAlbum(
    @PrimaryKey(autoGenerate = true) val Id: Int = 0,
    val Name: String,
    val CreatedAt: String,
    // « Corbeille Akashic » (schema v15): when it went to the bin with its photos, null while in use (data/AkashicBin).
    val DeletedAt: String? = null,
    // « Ranger l'album » (schema v15): when it was put away (out of the chips and of « Toutes », kept), null in view.
    val HiddenAt: String? = null,
)

@Entity(tableName = "Photo")
data class Photo(
    @PrimaryKey(autoGenerate = true) val Id: Int = 0,
    val ImagePath: String,
    val Title: String,
    val Description: String,
    val TakenDate: String?,
    val Tags: String,
    val IsFavorite: Boolean,
    val AlbumId: Int?,
    val ImportedAt: String,
    // The picture this one came from (a version kept apart, a ×4 copy), or null (schema v12). Deleting that picture
    // empties the link (archives.deletePhoto), never deletes this one.
    val VersionOfId: Int? = null,
    // « Corbeille Akashic » (schema v13): when it was deleted, null while in use. Every list leaves such rows out (data/AkashicBin).
    val DeletedAt: String? = null,
)

// ---- Music ----
// Every song heard, PC and phone (synced): what the suggestions learn from (music/MusicPicker). Skipped = left before 30 s.
@Entity(tableName = "MusicListen")
data class MusicListen(
    @PrimaryKey(autoGenerate = true) val Id: Int = 0,
    val Artist: String,
    val Title: String,
    val PlayedAt: String,
    val Skipped: Int,
)

// Artists never suggested again (« Ne plus proposer cet artiste »), synced with the desktop: one list for every device.
@Entity(tableName = "MusicArtistBlock")
data class MusicArtistBlock(
    @PrimaryKey(autoGenerate = true) val Id: Int = 0,
    val Artist: String,
    val BlockedAt: String,
)

@Entity(tableName = "MusicTrack")
data class MusicTrack(
    @PrimaryKey(autoGenerate = true) val Id: Int = 0,
    val FilePath: String,
    val Title: String,
    val Artist: String,
    val DurationSeconds: Double?,
    val CoverImagePath: String?,
    val Album: String,
    val AddedAt: String,
)

@Entity(tableName = "Mood")
data class Mood(
    @PrimaryKey(autoGenerate = true) val Id: Int = 0,
    val Name: String,
)

@Entity(tableName = "TrackMood")
data class TrackMood(
    @PrimaryKey(autoGenerate = true) val Id: Int = 0,
    val TrackId: Int,
    val MoodId: Int,
)

// Playlists were never built into a screen and were removed (2026-12-09). The two tables stay: sync still lists them
// (older apps and the server know them), and they are empty.
@Entity(tableName = "Playlist")
data class Playlist(
    @PrimaryKey(autoGenerate = true) val Id: Int = 0,
    val Name: String,
    val CreatedAt: String,
)

@Entity(tableName = "PlaylistTrack")
data class PlaylistTrack(
    @PrimaryKey(autoGenerate = true) val Id: Int = 0,
    val PlaylistId: Int,
    val TrackId: Int,
    val SortOrder: Int,
)

// ---- Downloader ----
@Entity(tableName = "DownloadItem")
data class DownloadItem(
    @PrimaryKey(autoGenerate = true) val Id: Int = 0,
    val Url: String,
    val Title: String,
    val Status: Int,
    val AddedAt: String,
    val FolderId: Int?,
)

@Entity(tableName = "DownloadFolder")
data class DownloadFolder(
    @PrimaryKey(autoGenerate = true) val Id: Int = 0,
    val Name: String,
    val Subfolder: String?,
    val SortOrder: Int,
)

// ---- Watchlist / Budget / Calendar ----
@Entity(tableName = "WatchlistItem")
data class WatchlistItem(
    @PrimaryKey(autoGenerate = true) val Id: Int = 0,
    val Title: String,
    val Category: Int,
    val Priority: Int,
    val CoverImagePath: String?,
    val AddedAt: String,
    // « Corbeille Akashic » (schema v13): when it was deleted, null while in use. Every list leaves such rows out (data/AkashicBin).
    val DeletedAt: String? = null,
)

@Entity(tableName = "BudgetCategory")
data class BudgetCategory(
    @PrimaryKey(autoGenerate = true) val Id: Int = 0,
    val Name: String,
    val Color: String,
    val MonthlyCap: String?,
    val SortOrder: Int,
)

@Entity(tableName = "BudgetTransaction")
data class BudgetTransaction(
    @PrimaryKey(autoGenerate = true) val Id: Int = 0,
    val Date: String,
    val Label: String,
    val Amount: String,
    val CategoryId: Int?,
    val Source: String,
    val ExternalId: String?,
    val ImportedAt: String,
)

@Entity(tableName = "BudgetRule")
data class BudgetRule(
    @PrimaryKey(autoGenerate = true) val Id: Int = 0,
    val Keyword: String,
    val CategoryId: Int,
)

@Entity(tableName = "BudgetPlan")
data class BudgetPlan(
    @PrimaryKey(autoGenerate = true) val Id: Int = 0,
    val Name: String,
    val Notes: String,
    val CreatedAt: String,
)

@Entity(tableName = "BudgetPlanLine")
data class BudgetPlanLine(
    @PrimaryKey(autoGenerate = true) val Id: Int = 0,
    val PlanId: Int,
    val CategoryId: Int,
    val MonthlyAmount: String,
)

@Entity(tableName = "Birthday")
data class Birthday(
    @PrimaryKey(autoGenerate = true) val Id: Int = 0,
    val Name: String,
    val Month: Int,
    val Day: Int,
    val BirthYear: Int?,
    val Notes: String,
    // « Corbeille Akashic » (schema v13): when it was deleted, null while in use. Every list leaves such rows out (data/AkashicBin).
    val DeletedAt: String? = null,
)

@Entity(tableName = "CalendarEvent")
data class CalendarEvent(
    @PrimaryKey(autoGenerate = true) val Id: Int = 0,
    val Title: String,
    val Kind: Int,
    val Date: String,
    val EndDate: String?,
    val StartHour: Int?,
    val StartMinute: Int?,
    val RecurringYearly: Boolean,
    val Location: String,
    val Notes: String,
    val CreatedAt: String,
    // « Corbeille Akashic » (schema v13): when it was deleted, null while in use. Every list leaves such rows out (data/AkashicBin).
    val DeletedAt: String? = null,
)

@Entity(tableName = "CalendarEventLink")
data class CalendarEventLink(
    @PrimaryKey(autoGenerate = true) val Id: Int = 0,
    val OwnerType: String,
    val OwnerId: Int,
    val Kind: String,
    val Section: String,
    val Title: String,
    val PrimaryId: Int,
    val SecondaryId: Int?,
    val Category: Int?,
)

// ---- Converters ----
class Converters {
    @TypeConverter
    fun fromString(value: String?): LocalDateTime? =
        value?.let { LocalDateTime.parse(it) }

    @TypeConverter
    fun toString(value: LocalDateTime?): String? = value?.toString()
}
