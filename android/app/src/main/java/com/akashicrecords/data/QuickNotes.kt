package com.akashicrecords.data

import androidx.room.Dao
import androidx.room.Delete
import androidx.room.Entity
import androidx.room.Insert
import androidx.room.PrimaryKey
import androidx.room.Query
import androidx.room.Update

// ---- Notes rapides (Quotidien › Notes, phone and PC; same table in the desktop SchemaInitializer) ----
//
// Free text, or a checklist whose lines are "[ ] item" / "[x] item". The first line is the title in lists.
// Pinned notes come first, then the latest changed.
@Entity(tableName = "QuickNote")
data class QuickNote(
    @PrimaryKey(autoGenerate = true) val Id: Int = 0,
    val Text: String,
    val IsChecklist: Boolean,
    val IsPinned: Boolean,
    val CreatedAt: String,
    val UpdatedAt: String,
    // « Corbeille Akashic » (schema v13): when it was deleted, null while in use. Every list leaves such rows out (data/AkashicBin).
    val DeletedAt: String? = null,
)

@Dao
interface QuickNoteDao {
    @Insert
    suspend fun add(n: QuickNote): Long

    @Update
    suspend fun update(n: QuickNote)

    @Delete
    suspend fun delete(n: QuickNote)

    @Query("SELECT * FROM QuickNote WHERE DeletedAt IS NULL ORDER BY IsPinned DESC, UpdatedAt DESC, Id DESC")
    suspend fun getAll(): List<QuickNote>

    @Query("SELECT * FROM QuickNote WHERE Id = :id AND DeletedAt IS NULL")
    suspend fun getById(id: Int): QuickNote?
}

/** The lines of a checklist note, as (done, text). */
fun QuickNote.items(): List<Pair<Boolean, String>> =
    Text.split('\n').map { it.trimEnd('\r') }.filter { it.isNotEmpty() }.map { line ->
        val t = line.trimStart()
        when {
            t.startsWith("[x]", ignoreCase = true) -> true to t.substring(3).trimStart()
            t.startsWith("[ ]") -> false to t.substring(3).trimStart()
            else -> false to t
        }
    }

/** Nothing written in it: no text, or a list whose lines are all blank (« [ ] » alone). Pinned is still something. */
fun QuickNote.isEmptyNote(): Boolean = !IsPinned && items().all { it.second.isBlank() }

/** A checklist written back from its lines. */
fun checklistText(items: List<Pair<Boolean, String>>): String = items.joinToString("\n") { (done, text) -> (if (done) "[x] " else "[ ] ") + text }

/** What a note shows in a list: its title and a short line under it. */
fun QuickNote.preview(): Pair<String, String> {
    if (IsChecklist) {
        val its = items()
        val title = its.firstOrNull()?.second?.ifBlank { null } ?: "Liste vide"
        val done = its.count { it.first }
        val rest = its.drop(1).take(3).joinToString(" · ") { it.second }
        return title to ("$done/${its.size} faits" + if (rest.isNotEmpty()) " · $rest" else "")
    }
    val lines = Text.split('\n').map { it.trim() }.filter { it.isNotEmpty() }
    return (lines.firstOrNull() ?: "Note vide") to lines.drop(1).take(3).joinToString(" · ")
}
