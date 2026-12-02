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

/** The files of the style: stored relative path and strength (lines "relativePath\tstrength\tlabel"). */
fun Style.layerFiles(): List<Pair<String, Double>> = Layers.split('\n').mapNotNull { line ->
    val parts = line.split('\t')
    val path = parts[0].trim() // as the PC reads it (StyleRepository.ParseLayers)
    if (parts.size < 2 || path.isEmpty()) null else path to (parts[1].trim().toDoubleOrNull() ?: 1.0)
}

/** Lowercase without accents, one character for one character (same as the PC's StyleMatch.Fold): positions found
 *  in the folded text are positions in the sentence. */
private fun foldEach(s: String): String {
    val chars = CharArray(s.length)
    for (i in s.indices) {
        val d = Normalizer.normalize(s[i].toString(), Normalizer.Form.NFD)
        val c = d.firstOrNull { Character.getType(it) != Character.NON_SPACING_MARK.toInt() }
        chars[i] = (c ?: s[i]).lowercaseChar()
    }
    return String(chars)
}

// A whole-word occurrence of [word] in [text] from [start], or -1 (as the PC's StyleMatch.Find).
private fun findWord(text: String, word: String, start: Int): Int {
    var at = text.indexOf(word, minOf(start, text.length))
    while (at >= 0) {
        val before = at == 0 || !text[at - 1].isLetterOrDigit()
        val after = at + word.length >= text.length || !text[at + word.length].isLetterOrDigit()
        if (before && after) return at
        at = if (at + 1 < text.length) text.indexOf(word, at + 1) else -1
    }
    return -1
}

/**
 * The sentence as the PC sends it to the engine (same as its StyleMatch.Rewrite): each called style's name replaced
 * by its trigger, and the styles' words added at the end. Used for the requests the phone sends to the box.
 */
fun rewriteWithStyles(prompt: String, called: List<Style>): String {
    var text = prompt
    for (style in called) {
        val name = foldEach(style.Name.trim())
        if (name.isEmpty()) continue
        var at = findWord(foldEach(text), name, 0)
        while (at >= 0) {
            text = text.substring(0, at) + style.Trigger + text.substring(at + name.length)
            at = findWord(foldEach(text), name, at + style.Trigger.length)
        }
    }
    val words = called.map { it.Words.trim() }.filter { it.isNotEmpty() }
    return if (words.isEmpty()) text else text.trimEnd().trimEnd(',', '.') + ", " + words.joinToString(", ")
}
