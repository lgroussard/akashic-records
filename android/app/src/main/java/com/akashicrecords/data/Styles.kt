package com.akashicrecords.data

import androidx.room.Dao
import androidx.room.Entity
import androidx.room.PrimaryKey
import androidx.room.Query
import java.text.Normalizer

// ---- Styles (profile slot only; same table in the desktop SchemaInitializer) ----
//
// Add-on weight files for the Qwen engine, managed on the PC. A style is called by its [Name] in an edit prompt; the
// PC then puts [Trigger] in place of the name, adds [Words] and loads the files of [Layers] (one per line
// "relativePath\tstrength\tlabel"). The phone only lists them and sends the jobs that use one to the PC opened on
// the profile; it never opens the files.
@Entity(tableName = "Style")
data class Style(
    @PrimaryKey(autoGenerate = true) val Id: Int = 0,
    val Name: String,
    val Trigger: String,
    val Words: String,
    val Layers: String,
    val CreatedAt: String,
    val UpdatedAt: String,
)

@Dao
interface StyleDao {
    @Query("SELECT * FROM Style ORDER BY Name COLLATE NOCASE, Id")
    suspend fun getAll(): List<Style>
}

/** How many files the style loads (non-empty lines of [Style.Layers]). */
fun Style.layerCount(): Int = Layers.split('\n').count { it.isNotBlank() }

/** Lowercase, without accents: what names are compared on (same as the PC). */
private fun fold(s: String): String =
    Normalizer.normalize(s, Normalizer.Form.NFD).replace(Regex("\\p{Mn}+"), "").lowercase()

/**
 * The styles called in [prompt]: their name appears as a whole word, whatever the case and the accents ("Alyssa"
 * matches "alyssa à la plage" and "ALYSSA," but not "Alyssandra").
 */
fun matchingStyles(prompt: String, styles: List<Style>): List<Style> {
    if (prompt.isBlank()) return emptyList()
    val text = fold(prompt)
    return styles.filter { style ->
        val name = fold(style.Name.trim())
        name.isNotEmpty() && Regex("(?<![\\p{L}\\p{N}_])" + Regex.escape(name) + "(?![\\p{L}\\p{N}_])").containsMatchIn(text)
    }
}
