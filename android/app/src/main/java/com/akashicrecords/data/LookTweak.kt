package com.akashicrecords.data

import androidx.room.Dao
import androidx.room.Entity
import androidx.room.Insert
import androidx.room.PrimaryKey
import androidx.room.Query
import androidx.room.Transaction
import androidx.room.Update
import kotlinx.coroutines.flow.Flow

// « Personnalisation » (schema v20, docs/look-tweaks/SPEC.md): one changed value of the Nouveau look per row — a colour,
// the title font, the button shape, the card corners, the text size — for one section (Scope = its name) or the whole app
// (Scope = "*"). Mode = "light" / "dark" for colours, "" for the rest. Synchronised (same table on the PC); a deleted row
// = that value back to its origin.
@Entity(tableName = "LookTweak")
data class LookTweak(
    @PrimaryKey(autoGenerate = true) val Id: Int = 0,
    val Scope: String,
    val Mode: String,
    val Key: String,
    val Value: String,
    val CreatedAt: String,
    val UpdatedAt: String,
)

@Dao
interface LookTweakDao {
    @Query("SELECT * FROM LookTweak ORDER BY Id")
    fun observeAll(): Flow<List<LookTweak>>

    @Query("SELECT * FROM LookTweak ORDER BY Id")
    suspend fun all(): List<LookTweak>

    @Query("SELECT * FROM LookTweak WHERE Scope = :scope AND Mode = :mode AND `Key` = :key LIMIT 1")
    suspend fun find(scope: String, mode: String, key: String): LookTweak?

    @Insert
    suspend fun insert(t: LookTweak): Long

    @Update
    suspend fun update(t: LookTweak)

    @Query("DELETE FROM LookTweak WHERE Scope = :scope AND Mode = :mode AND `Key` = :key")
    suspend fun delete(scope: String, mode: String, key: String)

    @Query("DELETE FROM LookTweak WHERE Scope = :scope")
    suspend fun deleteScope(scope: String)

    @Query("DELETE FROM LookTweak")
    suspend fun deleteAll()

    /** One value per scope/mode/key: the row is updated in place (same Id, so the sync sees a change, not a new row). */
    @Transaction
    suspend fun upsert(scope: String, mode: String, key: String, value: String) {
        val now = java.time.LocalDateTime.now().withNano(0).toString()
        val old = find(scope, mode, key)
        if (old == null) insert(LookTweak(Scope = scope, Mode = mode, Key = key, Value = value, CreatedAt = now, UpdatedAt = now))
        else if (old.Value != value) update(old.copy(Value = value, UpdatedAt = now))
    }
}
