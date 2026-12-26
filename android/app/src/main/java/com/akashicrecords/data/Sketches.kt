package com.akashicrecords.data

import androidx.room.Dao
import androidx.room.Entity
import androidx.room.Insert
import androidx.room.PrimaryKey
import androidx.room.Query

// ---- « Séance de croquis » (Références): a session, and each picture it showed ----
// Same two tables on the PC (SchemaInitializer, SketchRepository), synced (sync/AkashicCatalog).
@Entity(tableName = "SketchSession")
data class SketchSession(
    @PrimaryKey(autoGenerate = true) val Id: Int = 0,
    val CreatedAt: String,
    val Seconds: Int,
    /** The titles of the boards drawn from, as shown (« Poses, Plantes »): kept as text, a board may go. */
    val Boards: String,
    /** The photo of the sheet (media\sketches\…), when one was added. */
    val SheetPath: String? = null,
    val DeletedAt: String? = null, // « Corbeille Akashic »
)

@Entity(tableName = "SketchShot")
data class SketchShot(
    @PrimaryKey(autoGenerate = true) val Id: Int = 0,
    val SessionId: Int,
    val ImageId: Int,
    val Position: Int,
    val SeenAt: String,
)

data class SeenImage(val ImageId: Int, val SeenAt: String)

@Dao
interface SketchDao {
    @Insert
    suspend fun start(s: SketchSession): Long

    /** A picture came on screen: written at once, so a session cut short still counts what was seen. */
    @Insert
    suspend fun seen(s: SketchShot): Long

    /** When each picture was last shown in a session. */
    @Query("SELECT ImageId, MAX(SeenAt) AS SeenAt FROM SketchShot GROUP BY ImageId")
    suspend fun lastSeen(): List<SeenImage>

    @Query("SELECT * FROM SketchSession WHERE DeletedAt IS NULL ORDER BY CreatedAt DESC, Id DESC")
    suspend fun getAll(): List<SketchSession>

    @Query("SELECT * FROM SketchSession WHERE Id = :id AND DeletedAt IS NULL")
    suspend fun getById(id: Int): SketchSession?

    /** The pictures of a session still in use, in the order shown. */
    @Query("SELECT i.* FROM SketchShot s JOIN RefImage i ON i.Id = s.ImageId WHERE s.SessionId = :sessionId AND i.DeletedAt IS NULL ORDER BY s.Position, s.Id")
    suspend fun imagesOf(sessionId: Int): List<RefImage>

    @Query("UPDATE SketchSession SET SheetPath = :path WHERE Id = :id")
    suspend fun setSheet(id: Int, path: String?)
}
