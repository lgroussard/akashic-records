package com.akashicrecords.data

import androidx.room.Dao
import androidx.room.Entity
import androidx.room.Insert
import androidx.room.PrimaryKey
import androidx.room.Query

// The times a recipe was cooked (schema v19): written when the cooking mode reaches « C'est prêt ! », so the page can say
// « 3ᵉ fois · la dernière : 14 nov. ». Synchronised (the PC has the same table, SchemaInitializer); the note left at the
// end is an Observation of the recipe, not part of this row.
@Entity(tableName = "CookLog")
data class CookLog(
    @PrimaryKey(autoGenerate = true) val Id: Int = 0,
    val RecipeId: Int,
    /** When the cooking ended (local ISO date-time). */
    val CookedAt: String,
    /** How long it took, from « C'est parti » to « C'est prêt ! », in minutes. */
    val Minutes: Int,
    val CreatedAt: String,
)

@Dao
interface CookLogDao {
    @Insert
    suspend fun add(c: CookLog): Long

    @Query("SELECT * FROM CookLog WHERE RecipeId = :recipeId ORDER BY CookedAt DESC")
    suspend fun forRecipe(recipeId: Int): List<CookLog>

    /** Every time any recipe was cooked, in one read: the list's « Cuisinée 3× · 14 nov. » and « Cette semaine ». */
    @Query("SELECT * FROM CookLog")
    suspend fun getAll(): List<CookLog>
}
