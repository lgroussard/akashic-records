package com.akashicrecords.data

import androidx.room.Dao
import androidx.room.Entity
import androidx.room.Insert
import androidx.room.PrimaryKey
import androidx.room.Query

// ---- « Blind test » (Musique): the finished games ----
// Same table on the PC (SchemaInitializer, BlindTestRepository), synced: a record beaten on one is the record on both.
@Entity(tableName = "BlindTestGame")
data class BlindTestResult(
    @PrimaryKey(autoGenerate = true) val Id: Int = 0,
    val PlayedAt: String,
    /** What the songs were drawn from (music/BlindTest.kt: LIBRARY, artistSource, moodSource). */
    val Source: String,
    val Hard: Boolean,
    val Songs: Int,
    val Score: Int,
)

@Dao
interface BlindTestDao {
    @Insert
    suspend fun add(e: BlindTestResult): Long

    /** The best score for the same choice, the same mode and as many songs; null: never played. */
    @Query("SELECT MAX(Score) FROM BlindTestGame WHERE Source = :source AND Hard = :hard AND Songs = :songs")
    suspend fun record(source: String, hard: Boolean, songs: Int): Int?
}
