package com.akashicrecords.data

import androidx.room.Dao
import androidx.room.Entity
import androidx.room.Insert
import androidx.room.OnConflictStrategy
import androidx.room.PrimaryKey
import androidx.room.Query
import androidx.room.Update

// ---- Liste de courses (phone only: the PC has the same table, declared in SchemaInitializer, but no screen) ----
//
// One line of the shopping checklist. A line read from a recipe keeps its amount apart from its name, so the
// same product coming from two recipes adds up: Quantity is in the base unit named by Unit ("g", "ml",
// "c. à s.", "c. à c.", or "" for things that are counted), and null when the recipe gives no amount
// ("Sel, poivre") or the line was typed by hand. Source lists the recipes the line comes from.
// Phone-owned: DesktopImport leaves the table alone.
@Entity(tableName = "ShoppingItem")
data class ShoppingItem(
    @PrimaryKey(autoGenerate = true) val Id: Int = 0,
    val Name: String,
    val Quantity: Double?,
    val Unit: String,
    val IsDone: Boolean,
    val Source: String,
    val CreatedAt: String,
)

@Dao
interface ShoppingItemDao {
    @Insert
    suspend fun add(i: ShoppingItem): Long

    @Update
    suspend fun update(i: ShoppingItem)

    @Query("SELECT * FROM ShoppingItem ORDER BY Id")
    suspend fun getAll(): List<ShoppingItem>

    // The « Courses » widget's « Retirer les cochés » (no « Annuler » there).
    @Query("DELETE FROM ShoppingItem WHERE IsDone = 1")
    suspend fun deleteDone()

    // The lines the list screen removes (the ones it shows), offered back by « Annuler » (no bin for this table: no
    // DeletedAt column on either side).
    @Query("DELETE FROM ShoppingItem WHERE Id IN (:ids)")
    suspend fun deleteIds(ids: List<Int>)

    // « Annuler »: the same rows again, same Id and CreatedAt (a line added meanwhile under one of those ids is kept).
    @Insert(onConflict = OnConflictStrategy.IGNORE)
    suspend fun restore(items: List<ShoppingItem>)
}
