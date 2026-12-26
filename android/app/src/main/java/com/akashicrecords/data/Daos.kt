package com.akashicrecords.data

import androidx.room.Dao
import androidx.room.Delete
import androidx.room.Insert
import androidx.room.Query
import androidx.room.Update
import androidx.room.withTransaction

// One DAO per entity. Idiom mirrors the desktop repos: Add returns the new rowid
// (call-sites must back-fill entity.Id themselves — see repo notes), reads are
// ordered, deletes by id. Child rows are removed manually (PRAGMA foreign_keys
// is NOT enabled on desktop either).

@Dao
interface ArtworkDao {
    @Insert
    suspend fun add(e: Artwork): Long

    @Update
    suspend fun update(e: Artwork)

    @Query("DELETE FROM Artwork WHERE Id = :id")
    suspend fun deleteById(id: Int)

    @Query("SELECT * FROM Artwork WHERE DeletedAt IS NULL ORDER BY Title")
    suspend fun getAll(): List<Artwork>

    @Query("SELECT * FROM Artwork WHERE Id = :id AND DeletedAt IS NULL")
    suspend fun getById(id: Int): Artwork?
}

@Dao
interface EvaluationAxisDao {
    @Insert
    suspend fun add(e: EvaluationAxis): Long

    @Query("DELETE FROM EvaluationAxis WHERE Id = :id")
    suspend fun deleteById(id: Int)

    @Query("SELECT * FROM EvaluationAxis ORDER BY Name")
    suspend fun getAll(): List<EvaluationAxis>

    // « Renommer l'axe » (the fiche's Évaluations; a name already taken is refused before this).
    @Query("UPDATE EvaluationAxis SET Name = :name WHERE Id = :id")
    suspend fun rename(id: Int, name: String)
}

@Dao
interface ArtworkEvaluationDao {
    @Insert
    suspend fun add(e: ArtworkEvaluation): Long

    @Query("DELETE FROM ArtworkEvaluation WHERE Id = :id")
    suspend fun deleteById(id: Int)

    @Query("UPDATE ArtworkEvaluation SET Score = :score WHERE Id = :id")
    suspend fun setScore(id: Int, score: Int)

    @Query("SELECT * FROM ArtworkEvaluation WHERE ArtworkId = :artworkId")
    suspend fun forArtwork(artworkId: Int): List<ArtworkEvaluation>

    // The axes already used by a work of that category (offered first on a fiche, as on the PC: AxisOrder).
    @Query("SELECT DISTINCT e.AxisId FROM ArtworkEvaluation e JOIN Artwork a ON a.Id = e.ArtworkId WHERE a.Category = :category AND a.DeletedAt IS NULL")
    suspend fun axesUsedIn(category: Int): List<Int>

    @Query("SELECT COUNT(*) FROM ArtworkEvaluation WHERE AxisId = :axisId")
    suspend fun countForAxis(axisId: Int): Int

    // « Supprimer l'axe »: its scores first, each row removed (then the axis).
    @Query("DELETE FROM ArtworkEvaluation WHERE AxisId = :axisId")
    suspend fun deleteForAxis(axisId: Int)
}

@Dao
interface ObservationDao {
    @Insert
    suspend fun add(e: Observation): Long

    @Update
    suspend fun update(e: Observation)

    // Only the row: to remove an observation use [deleteObservation], which takes what points at it along.
    @Query("DELETE FROM Observation WHERE Id = :id")
    suspend fun deleteById(id: Int)

    @Query("DELETE FROM Reference WHERE ObservationId = :id")
    suspend fun deleteReferencesTo(id: Int)

    @Query(
        "DELETE FROM CanvasConnector WHERE FromElementId IN (SELECT Id FROM CanvasElement WHERE ObservationId = :id) " +
            "OR ToElementId IN (SELECT Id FROM CanvasElement WHERE ObservationId = :id)",
    )
    suspend fun deleteCanvasConnectorsTo(id: Int)

    @Query("DELETE FROM CanvasElement WHERE ObservationId = :id")
    suspend fun deleteCanvasElementsTo(id: Int)

    @Query("UPDATE BookHighlight SET ObservationId = NULL WHERE ObservationId = :id")
    suspend fun unlinkHighlightsFrom(id: Int)

    @Query("SELECT * FROM Observation WHERE ArtworkId = :artworkId AND DeletedAt IS NULL ORDER BY CreatedAt")
    suspend fun forArtwork(artworkId: Int): List<Observation>

    @Query("SELECT * FROM Observation WHERE Id = :id AND DeletedAt IS NULL")
    suspend fun getById(id: Int): Observation?

    @Query("SELECT * FROM Observation WHERE OwnerKind = :kind AND OwnerId = :id AND DeletedAt IS NULL ORDER BY CreatedAt")
    suspend fun forOwner(kind: String, id: Int): List<Observation>

    // Without those whose item is in the Akashic bin (they come back with it).
    @Query(
        "SELECT * FROM Observation WHERE DeletedAt IS NULL AND NOT (" +
            "(OwnerKind = 'Artwork' AND OwnerId IN (SELECT Id FROM Artwork WHERE DeletedAt IS NOT NULL)) OR " +
            "(OwnerKind = 'JournalEntry' AND OwnerId IN (SELECT Id FROM JournalEntry WHERE DeletedAt IS NOT NULL)) OR " +
            "(OwnerKind = 'Poem' AND OwnerId IN (SELECT Id FROM Poem WHERE DeletedAt IS NOT NULL)) OR " +
            "(OwnerKind = 'Recipe' AND OwnerId IN (SELECT Id FROM Recipe WHERE DeletedAt IS NOT NULL)) OR " +
            "(OwnerKind = 'Photo' AND OwnerId IN (SELECT Id FROM Photo WHERE DeletedAt IS NOT NULL)) OR " +
            "(OwnerKind = 'RefImage' AND OwnerId IN (SELECT Id FROM RefImage WHERE DeletedAt IS NOT NULL))) " +
            "ORDER BY CreatedAt DESC, Id DESC",
    )
    suspend fun getAll(): List<Observation>
}

/**
 * Puts an observation in the « Corbeille Akashic » (schema v22), as the desktop's ObservationRepository.Delete: every
 * list leaves it out, its project links and canvas boxes stay and come back with it. After 30 days AkashicBin.purge
 * removes it with its links, its boxes and their arrows, and a book highlight that mirrored it stays in the book
 * without its observation (BookHighlight.ObservationId is optional for the sync too).
 */
suspend fun AkashicDatabase.deleteObservation(id: Int) = AkashicBin.put(this, "Observation", id)

@Dao
interface JournalEntryDao {
    @Insert
    suspend fun add(e: JournalEntry): Long

    @Update
    suspend fun update(e: JournalEntry)

    @Query("DELETE FROM JournalEntry WHERE Id = :id")
    suspend fun deleteById(id: Int)

    @Query("SELECT * FROM JournalEntry WHERE DeletedAt IS NULL ORDER BY EntryDate")
    suspend fun getAll(): List<JournalEntry>

    @Query("SELECT * FROM JournalEntry WHERE Id = :id AND DeletedAt IS NULL")
    suspend fun getById(id: Int): JournalEntry?
}

@Dao
interface JournalPhotoDao {
    @Insert
    suspend fun add(e: JournalPhoto): Long

    @Query("DELETE FROM JournalPhoto WHERE Id = :id")
    suspend fun deleteById(id: Int)

    @Query("SELECT * FROM JournalPhoto WHERE EntryId = :entryId AND DeletedAt IS NULL")
    suspend fun forEntry(entryId: Int): List<JournalPhoto>

    // A picture edited or put back to its original (media/ImageEdits).
    @Query("UPDATE JournalPhoto SET ImagePath = :path WHERE Id = :id")
    suspend fun setImagePath(id: Int, path: String)
}

@Dao
interface RecipeDao {
    @Insert
    suspend fun add(e: Recipe): Long

    @Update
    suspend fun update(e: Recipe)

    @Query("DELETE FROM Recipe WHERE Id = :id")
    suspend fun deleteById(id: Int)

    @Query("SELECT * FROM Recipe WHERE DeletedAt IS NULL ORDER BY Title")
    suspend fun getAll(): List<Recipe>

    @Query("SELECT * FROM Recipe WHERE Id = :id AND DeletedAt IS NULL")
    suspend fun getById(id: Int): Recipe?
}

@Dao
interface RecueilDao {
    @Insert
    suspend fun add(e: Recueil): Long

    @Update
    suspend fun update(e: Recueil)

    @Query("DELETE FROM Recueil WHERE Id = :id")
    suspend fun deleteById(id: Int)

    @Query("SELECT * FROM Recueil WHERE DeletedAt IS NULL ORDER BY Title")
    suspend fun getAll(): List<Recueil>
}

@Dao
interface PoemDao {
    @Insert
    suspend fun add(e: Poem): Long

    @Update
    suspend fun update(e: Poem)

    @Query("DELETE FROM Poem WHERE Id = :id")
    suspend fun deleteById(id: Int)

    @Query("SELECT * FROM Poem WHERE DeletedAt IS NULL ORDER BY Title")
    suspend fun getAll(): List<Poem>

    @Query("SELECT * FROM Poem WHERE Id = :id AND DeletedAt IS NULL")
    suspend fun getById(id: Int): Poem?

    @Query("SELECT * FROM Poem WHERE RecueilId = :recueilId AND DeletedAt IS NULL ORDER BY Title")
    suspend fun forRecueil(recueilId: Int): List<Poem>
}

@Dao
interface ArtisticProjectDao {
    @Insert
    suspend fun add(e: ArtisticProject): Long

    @Update
    suspend fun update(e: ArtisticProject)

    @Query("DELETE FROM ArtisticProject WHERE Id = :id")
    suspend fun deleteById(id: Int)

    @Query("SELECT * FROM ArtisticProject WHERE DeletedAt IS NULL ORDER BY Title")
    suspend fun getAll(): List<ArtisticProject>

    @Query("SELECT * FROM ArtisticProject WHERE Id = :id AND DeletedAt IS NULL")
    suspend fun getById(id: Int): ArtisticProject?
}

@Dao
interface ReferenceDao {
    @Insert
    suspend fun add(e: Reference): Long

    @Query("DELETE FROM Reference WHERE Id = :id")
    suspend fun deleteById(id: Int)

    @Query("SELECT * FROM Reference WHERE ProjectId = :projectId")
    suspend fun forProject(projectId: Int): List<Reference>

    @Query("SELECT * FROM Reference WHERE ObservationId = :observationId")
    suspend fun forObservation(observationId: Int): List<Reference>
}

@Dao
interface CanvasElementDao {
    @Insert
    suspend fun add(e: CanvasElement): Long

    @Update
    suspend fun update(e: CanvasElement)

    @Query("DELETE FROM CanvasElement WHERE Id = :id")
    suspend fun deleteById(id: Int)

    // One change, one set of fields (as the PC's CanvasElementRepository.UpdatePosition…): what a sync brought in
    // on the element's other fields stays.
    @Query("UPDATE CanvasElement SET X = :x, Y = :y WHERE Id = :id")
    suspend fun updatePosition(id: Int, x: Double, y: Double)

    @Query("UPDATE CanvasElement SET Width = :width, Height = :height WHERE Id = :id")
    suspend fun updateSize(id: Int, width: Double?, height: Double?)

    @Query("UPDATE CanvasElement SET TextContent = :text WHERE Id = :id")
    suspend fun updateText(id: Int, text: String?)

    @Query("SELECT * FROM CanvasElement WHERE ProjectId = :projectId")
    suspend fun forProject(projectId: Int): List<CanvasElement>

    @Query("SELECT * FROM CanvasElement WHERE Id = :id")
    suspend fun getById(id: Int): CanvasElement?
}

@Dao
interface CanvasConnectorDao {
    @Insert
    suspend fun add(e: CanvasConnector): Long

    @Update
    suspend fun update(e: CanvasConnector)

    @Query("DELETE FROM CanvasConnector WHERE Id = :id")
    suspend fun deleteById(id: Int)

    @Query("SELECT * FROM CanvasConnector WHERE ProjectId = :projectId")
    suspend fun forProject(projectId: Int): List<CanvasConnector>
}

@Dao
interface PersonalProjectDao {
    @Insert
    suspend fun add(e: PersonalProject): Long

    @Update
    suspend fun update(e: PersonalProject)

    @Query("DELETE FROM PersonalProject WHERE Id = :id")
    suspend fun deleteById(id: Int)

    @Query("SELECT * FROM PersonalProject WHERE DeletedAt IS NULL ORDER BY CreatedAt")
    suspend fun getAll(): List<PersonalProject>

    @Query("SELECT * FROM PersonalProject WHERE Id = :id AND DeletedAt IS NULL")
    suspend fun getById(id: Int): PersonalProject?
}

@Dao
interface ProjectTaskDao {
    @Insert
    suspend fun add(e: ProjectTask): Long

    @Update
    suspend fun update(e: ProjectTask)

    @Query("DELETE FROM ProjectTask WHERE Id = :id")
    suspend fun deleteById(id: Int)

    // Every line of the project, its stages included (ProjectStages tells them apart).
    @Query("SELECT * FROM ProjectTask WHERE ProjectId = :projectId AND DeletedAt IS NULL ORDER BY SortOrder")
    suspend fun forProject(projectId: Int): List<ProjectTask>
}

@Dao
interface TransitionDao {
    @Insert
    suspend fun add(e: Transition): Long

    @Update
    suspend fun update(e: Transition)

    @Query("DELETE FROM Transition WHERE Id = :id")
    suspend fun deleteById(id: Int)

    // As the desktop: those shown on the desktop first, then by title (the screens refine it to French order).
    @Query("SELECT * FROM Transition WHERE DeletedAt IS NULL ORDER BY ShowOnDesktop DESC, Title")
    suspend fun getAll(): List<Transition>

    @Query("SELECT * FROM Transition WHERE Id = :id AND DeletedAt IS NULL")
    suspend fun getById(id: Int): Transition?
}

@Dao
interface TransitionStepDao {
    @Insert
    suspend fun add(e: TransitionStep): Long

    @Update
    suspend fun update(e: TransitionStep)

    @Query("DELETE FROM TransitionStep WHERE Id = :id")
    suspend fun deleteById(id: Int)

    @Query("SELECT * FROM TransitionStep WHERE TransitionId = :transitionId AND DeletedAt IS NULL ORDER BY SortOrder")
    suspend fun forTransition(transitionId: Int): List<TransitionStep>

    // The user answered or moved a level: the cards may come again (Paliers.SILENT_AFTER).
    @Query("UPDATE TransitionStep SET AskMisses = 0, AskOpen = 0 WHERE AskMisses <> 0 OR AskOpen <> 0")
    suspend fun clearMisses()
}

@Dao
interface PhotoAlbumDao {
    @Insert
    suspend fun add(e: PhotoAlbum): Long

    @Update
    suspend fun update(e: PhotoAlbum)

    @Query("DELETE FROM PhotoAlbum WHERE Id = :id")
    suspend fun deleteById(id: Int)

    // An album in the bin is left out; a put-away one (HiddenAt) is listed: the screens put it under « Albums rangés ».
    @Query("SELECT * FROM PhotoAlbum WHERE DeletedAt IS NULL ORDER BY CreatedAt")
    suspend fun getAll(): List<PhotoAlbum>

    /** « Ranger l'album » ([at] = now) / « Ressortir » (null). */
    @Query("UPDATE PhotoAlbum SET HiddenAt = :at WHERE Id = :id")
    suspend fun setHidden(id: Int, at: String?)
}

@Dao
interface PhotoDao {
    @Insert
    suspend fun add(e: Photo): Long

    @Update
    suspend fun update(e: Photo)

    @Query("DELETE FROM Photo WHERE Id = :id")
    suspend fun deleteById(id: Int)

    // The photos that came from [id] keep living: their link goes empty (the desktop's ON DELETE SET NULL). Called
    // with deleteById in one transaction: archives.deletePhoto.
    @Query("UPDATE Photo SET VersionOfId = NULL WHERE VersionOfId = :id")
    suspend fun clearVersionOf(id: Int)

    // « Album » / « Déplacer vers… »: into an album, or out of any (null).
    @Query("UPDATE Photo SET AlbumId = :albumId WHERE Id IN (:ids)")
    suspend fun setAlbum(ids: List<Int>, albumId: Int?)

    // A picture edited or put back to its original (media/ImageEdits).
    @Query("UPDATE Photo SET ImagePath = :path WHERE Id = :id")
    suspend fun setImagePath(id: Int, path: String)

    @Query("SELECT * FROM Photo WHERE DeletedAt IS NULL ORDER BY ImportedAt")
    suspend fun getAll(): List<Photo>

    @Query("SELECT * FROM Photo WHERE Id = :id AND DeletedAt IS NULL")
    suspend fun getById(id: Int): Photo?
}

@Dao
interface MusicListenDao {
    @Insert
    suspend fun add(e: MusicListen): Long

    @Query("SELECT * FROM MusicListen")
    suspend fun getAll(): List<MusicListen>
}

@Dao
interface MusicArtistBlockDao {
    @Insert
    suspend fun add(e: MusicArtistBlock): Long

    @Query("SELECT * FROM MusicArtistBlock ORDER BY Id")
    suspend fun getAll(): List<MusicArtistBlock>

    @Query("DELETE FROM MusicArtistBlock WHERE Artist = :artist COLLATE NOCASE")
    suspend fun remove(artist: String)
}

@Dao
interface MusicTrackDao {
    @Insert
    suspend fun add(e: MusicTrack): Long

    @Update
    suspend fun update(e: MusicTrack)

    @Query("DELETE FROM MusicTrack WHERE Id = :id")
    suspend fun deleteById(id: Int)

    @Query("SELECT * FROM MusicTrack ORDER BY Album, Title")
    suspend fun getAll(): List<MusicTrack>

    @Query("SELECT * FROM MusicTrack WHERE Id = :id")
    suspend fun getById(id: Int): MusicTrack?

    @Query("UPDATE MusicTrack SET Title = :title, Artist = :artist WHERE Id = :id")
    suspend fun updateMetadata(id: Int, title: String, artist: String)

    @Query("UPDATE MusicTrack SET Album = :album WHERE Id = :id")
    suspend fun updateAlbum(id: Int, album: String)

    @Query("UPDATE MusicTrack SET DurationSeconds = :seconds WHERE Id = :id")
    suspend fun updateDuration(id: Int, seconds: Double)
}

@Dao
interface MoodDao {
    @Insert
    suspend fun add(e: Mood): Long

    @Query("DELETE FROM Mood WHERE Id = :id")
    suspend fun deleteById(id: Int)

    // Desktop MoodRepository.Delete removes the TrackMood links first (no FK cascade).
    @Query("DELETE FROM TrackMood WHERE MoodId = :id")
    suspend fun deleteLinksForMood(id: Int)

    @Query("SELECT * FROM Mood ORDER BY Name")
    suspend fun getAll(): List<Mood>
}

@Dao
interface TrackMoodDao {
    @Insert
    suspend fun add(e: TrackMood): Long

    @Query("DELETE FROM TrackMood WHERE Id = :id")
    suspend fun deleteById(id: Int)

    @Query("SELECT * FROM TrackMood WHERE TrackId = :trackId")
    suspend fun forTrack(trackId: Int): List<TrackMood>

    @Query("SELECT TrackId FROM TrackMood WHERE MoodId = :moodId")
    suspend fun trackIdsForMood(moodId: Int): List<Int>

    @Query("DELETE FROM TrackMood WHERE TrackId = :trackId AND MoodId = :moodId")
    suspend fun unlink(trackId: Int, moodId: Int)

    // Same idempotent insert as desktop TrackMoodRepository.Add.
    @Query("INSERT INTO TrackMood (TrackId, MoodId) SELECT :trackId, :moodId WHERE NOT EXISTS (SELECT 1 FROM TrackMood WHERE TrackId = :trackId AND MoodId = :moodId)")
    suspend fun link(trackId: Int, moodId: Int)
}

@Dao
interface DownloadItemDao {
    @Insert
    suspend fun add(e: DownloadItem): Long

    @Update
    suspend fun update(e: DownloadItem)

    @Query("DELETE FROM DownloadItem WHERE Id = :id")
    suspend fun deleteById(id: Int)

    @Query("SELECT * FROM DownloadItem ORDER BY AddedAt")
    suspend fun getAll(): List<DownloadItem>

    // Still waiting (Status 0 = Downloader.QUEUED): a done or failed request does not block asking again.
    @Query("SELECT COUNT(*) FROM DownloadItem WHERE Url = :url AND Status = 0")
    suspend fun countQueuedByUrl(url: String): Int
}

@Dao
interface DownloadFolderDao {
    @Insert
    suspend fun add(e: DownloadFolder): Long

    @Update
    suspend fun update(e: DownloadFolder)

    @Query("DELETE FROM DownloadFolder WHERE Id = :id")
    suspend fun deleteById(id: Int)

    @Query("SELECT * FROM DownloadFolder ORDER BY SortOrder")
    suspend fun getAll(): List<DownloadFolder>
}

@Dao
interface WatchlistItemDao {
    @Insert
    suspend fun add(e: WatchlistItem): Long

    @Update
    suspend fun update(e: WatchlistItem)

    @Query("DELETE FROM WatchlistItem WHERE Id = :id")
    suspend fun deleteById(id: Int)

    @Query("SELECT * FROM WatchlistItem WHERE DeletedAt IS NULL ORDER BY AddedAt")
    suspend fun getAll(): List<WatchlistItem>
}

@Dao
interface BudgetCategoryDao {
    @Insert
    suspend fun add(e: BudgetCategory): Long

    @Update
    suspend fun update(e: BudgetCategory)

    @Query("DELETE FROM BudgetCategory WHERE Id = :id")
    suspend fun deleteById(id: Int)

    @Query("SELECT * FROM BudgetCategory ORDER BY SortOrder")
    suspend fun getAll(): List<BudgetCategory>
}

@Dao
interface BudgetTransactionDao {
    @Insert
    suspend fun add(e: BudgetTransaction): Long

    @Update
    suspend fun update(e: BudgetTransaction)

    @Query("DELETE FROM BudgetTransaction WHERE Id = :id")
    suspend fun deleteById(id: Int)

    @Query("SELECT * FROM BudgetTransaction ORDER BY Date")
    suspend fun getAll(): List<BudgetTransaction>
}

@Dao
interface BudgetRuleDao {
    @Insert
    suspend fun add(e: BudgetRule): Long

    @Update
    suspend fun update(e: BudgetRule)

    @Query("DELETE FROM BudgetRule WHERE Id = :id")
    suspend fun deleteById(id: Int)

    @Query("SELECT * FROM BudgetRule")
    suspend fun getAll(): List<BudgetRule>
}

@Dao
interface BudgetPlanDao {
    @Insert
    suspend fun add(e: BudgetPlan): Long

    @Update
    suspend fun update(e: BudgetPlan)

    @Query("DELETE FROM BudgetPlan WHERE Id = :id")
    suspend fun deleteById(id: Int)

    @Query("SELECT * FROM BudgetPlan ORDER BY CreatedAt")
    suspend fun getAll(): List<BudgetPlan>
}

@Dao
interface BudgetPlanLineDao {
    @Insert
    suspend fun add(e: BudgetPlanLine): Long

    @Update
    suspend fun update(e: BudgetPlanLine)

    @Query("DELETE FROM BudgetPlanLine WHERE Id = :id")
    suspend fun deleteById(id: Int)

    @Query("SELECT * FROM BudgetPlanLine WHERE PlanId = :planId")
    suspend fun forPlan(planId: Int): List<BudgetPlanLine>
}

@Dao
interface BirthdayDao {
    @Insert
    suspend fun add(e: Birthday): Long

    @Update
    suspend fun update(e: Birthday)

    @Query("DELETE FROM Birthday WHERE Id = :id")
    suspend fun deleteById(id: Int)

    @Query("SELECT * FROM Birthday WHERE DeletedAt IS NULL ORDER BY Month, Day")
    suspend fun getAll(): List<Birthday>
}

@Dao
interface CalendarEventDao {
    @Insert
    suspend fun add(e: CalendarEvent): Long

    @Update
    suspend fun update(e: CalendarEvent)

    @Query("DELETE FROM CalendarEvent WHERE Id = :id")
    suspend fun deleteById(id: Int)

    @Query("SELECT * FROM CalendarEvent WHERE DeletedAt IS NULL ORDER BY Date")
    suspend fun getAll(): List<CalendarEvent>
}

@Dao
interface CalendarEventLinkDao {
    @Insert
    suspend fun add(e: CalendarEventLink): Long

    @Update
    suspend fun update(e: CalendarEventLink)

    @Query("DELETE FROM CalendarEventLink WHERE Id = :id")
    suspend fun deleteById(id: Int)

    @Query("SELECT * FROM CalendarEventLink WHERE OwnerType = :ownerType AND OwnerId = :ownerId")
    suspend fun forOwner(ownerType: String, ownerId: Int): List<CalendarEventLink>

    @Query("SELECT * FROM CalendarEventLink")
    suspend fun getAll(): List<CalendarEventLink>
}
