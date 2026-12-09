package com.akashicrecords.data

import androidx.room.Dao
import androidx.room.Entity
import androidx.room.Insert
import androidx.room.PrimaryKey
import androidx.room.Query
import androidx.room.Update

// ---- Collections' « Envies » and Art › Inspirations (schema v23). Same two tables in the desktop SchemaInitializer
// (WishItem, Inspiration), synced (AkashicCatalog, matched by CreatedAt), both in the « Corbeille Akashic ».

/**
 * One line of « À lire », « À jouer » or « À acheter » (List: [WishLists.READ], [WishLists.PLAY], [WishLists.BUY]).
 * Kind: a code of [WishLists.kinds]. Priority 1–3 (3 = « absolument »). « Lu ✓ » / « Joué ✓ » files it in the ranked
 * lists and removes the row (the Artwork keeps the cover); « Acheté ✓ » removes it or moves it to « À lire ».
 */
@Entity(tableName = "WishItem")
data class WishItem(
    @PrimaryKey(autoGenerate = true) val Id: Int = 0,
    val List: String,
    val Title: String,
    val Kind: String,
    val Priority: Int = 2,
    val CoverImagePath: String? = null,
    val Note: String = "",
    val CreatedAt: String,
    val UpdatedAt: String,
    val DeletedAt: String? = null,
)

/** A card of Art › Inspirations: a quote, a memory, an idea… Body kept exactly as typed. Kind: a code of [Inspirations.KINDS]. */
@Entity(tableName = "Inspiration")
data class Inspiration(
    @PrimaryKey(autoGenerate = true) val Id: Int = 0,
    val Kind: String,
    val Title: String = "",
    val Body: String = "",
    val Author: String? = null,
    val Tags: String = "",
    val CreatedAt: String,
    val UpdatedAt: String,
    val DeletedAt: String? = null,
)

@Dao
interface WishItemDao {
    @Insert
    suspend fun add(w: WishItem): Long

    @Update
    suspend fun update(w: WishItem)

    @Query("SELECT * FROM WishItem WHERE DeletedAt IS NULL")
    suspend fun getAll(): List<WishItem>

    /** One list, most wanted first (then alphabetical, like the PC). */
    @Query("SELECT * FROM WishItem WHERE List = :list AND DeletedAt IS NULL ORDER BY Priority DESC, Title COLLATE NOCASE")
    suspend fun byList(list: String): List<WishItem>

    @Query("SELECT * FROM WishItem WHERE Id = :id AND DeletedAt IS NULL")
    suspend fun getById(id: Int): WishItem?

    /** Filed in Collections: the row goes for good (not the bin), like « Vu ✓ » on « À voir ». */
    @Query("DELETE FROM WishItem WHERE Id = :id")
    suspend fun remove(id: Int)
}

@Dao
interface InspirationDao {
    @Insert
    suspend fun add(i: Inspiration): Long

    @Update
    suspend fun update(i: Inspiration)

    /** Newest first. */
    @Query("SELECT * FROM Inspiration WHERE DeletedAt IS NULL ORDER BY CreatedAt DESC")
    suspend fun getAll(): List<Inspiration>

    @Query("SELECT * FROM Inspiration WHERE Id = :id AND DeletedAt IS NULL")
    suspend fun getById(id: Int): Inspiration?
}

/** The rules of the three « Envies » lists — the same as the desktop's WishLists (tests/collections-rules.tsv). */
object WishLists {
    const val READ = "Lire"
    const val PLAY = "Jouer"
    const val BUY = "Acheter"
    val ALL = listOf(READ, PLAY, BUY)

    const val LIVRE = "Livre"
    const val MANGA = "Manga"
    const val BD = "BD"
    const val JEU_VIDEO = "JeuVideo"
    const val JEU_SOCIETE = "JeuSociete"
    const val ARTBOOK = "Artbook"
    const val JEU = "Jeu"
    const val OBJET = "Objet"
    const val AUTRE = "Autre"

    fun kinds(list: String): List<String> = when (list) {
        READ -> listOf(LIVRE, MANGA, BD)
        PLAY -> listOf(JEU_VIDEO, JEU_SOCIETE)
        else -> listOf(LIVRE, MANGA, BD, ARTBOOK, JEU, OBJET, AUTRE)
    }

    fun kindLabel(kind: String) = when (kind) {
        LIVRE -> "Livre"; MANGA -> "Manga"; BD -> "BD"; JEU_VIDEO -> "Jeu vidéo"; JEU_SOCIETE -> "Jeu de société"
        ARTBOOK -> "Artbook"; JEU -> "Jeu"; OBJET -> "Objet"; else -> "Autre"
    }

    fun label(list: String) = when (list) { READ -> "À lire"; PLAY -> "À jouer"; else -> "À acheter" }

    fun priorityLabel(list: String, p: Int): String {
        val verb = when (list) { READ -> "lire"; PLAY -> "jouer"; else -> "acheter" }
        return when {
            p >= 3 -> "À $verb absolument"
            p <= 1 -> "À $verb un jour"
            list == BUY -> "Envie d'acheter"
            else -> "Envie de $verb"
        }
    }

    fun doneLabel(list: String) = when (list) { READ -> "Lu ✓"; PLAY -> "Joué ✓"; else -> "Acheté ✓" }

    fun pickKicker(list: String) = when (list) { READ -> "À lire"; PLAY -> "À jouer"; else -> "Envie du moment" }

    /** The ranked list « Lu ✓ » / « Joué ✓ » files it in (Artwork.Category: 2 Anime/manga, 3 Livres, 4 Jeux vidéo);
     *  null for « À acheter ». Board games go to Jeux vidéo too (the brief: there is no board-game list). */
    fun doneCategory(list: String, kind: String): Int? = when (list) {
        READ -> if (kind == MANGA) 2 else 3
        PLAY -> 4
        else -> null
    }

    /** « Acheté ✓ » on a book, a manga or a BD offers to move it to « À lire ». */
    fun offersToRead(list: String, kind: String) = list == BUY && kind in setOf(LIVRE, MANGA, BD)

    /** The list whose pick a ranked tab's hero shows (Livres → À lire, Jeux vidéo → À jouer), by Artwork.Category. */
    fun forArtworkCategory(category: Int): String? = when (category) { 3 -> READ; 4 -> PLAY; else -> null }

    /** Same rule as the films: [com.akashicrecords.collections.TonightPick] on CreatedAt, Title, Priority. */
    fun pick(items: List<WishItem>, day: java.time.LocalDate, shift: Int): WishItem? =
        com.akashicrecords.collections.TonightPick.pick(items, { it.CreatedAt }, { it.Title }, { it.Priority }, day.toEpochDay(), shift)
}

/** The kinds of Art › Inspirations — the same codes and labels as the desktop's Inspirations. */
object Inspirations {
    const val QUOTE = "Citation"
    const val MEMORY = "Souvenir"
    const val IDEA = "Idee"
    const val POEM_SOURCE = "SourcePoeme"
    const val EXPRESSION = "Expression"
    const val ARTISTS = "Artistes"
    const val ACTIVITIES = "Activites"
    const val REMINDER = "Rappel"
    val KINDS = listOf(QUOTE, MEMORY, IDEA, POEM_SOURCE, EXPRESSION, ARTISTS, ACTIVITIES, REMINDER)

    fun label(kind: String) = when (kind) {
        QUOTE -> "Citation"; MEMORY -> "Souvenir"; IDEA -> "Idée"; POEM_SOURCE -> "Source de poème"; EXPRESSION -> "Mon expression"
        ARTISTS -> "Artistes à découvrir"; ACTIVITIES -> "Activités"; else -> "Rappel"
    }

    fun pluralLabel(kind: String) = when (kind) {
        QUOTE -> "Citations"; MEMORY -> "Souvenirs"; IDEA -> "Idées"; POEM_SOURCE -> "Sources de poèmes"; EXPRESSION -> "Mon expression"
        ARTISTS -> "Artistes à découvrir"; ACTIVITIES -> "Activités"; else -> "Rappels"
    }

    fun tagList(tags: String): List<String> = tags.split(',').map { it.trim() }.filter { it.isNotEmpty() }.distinctBy { it.lowercase() }

    /** Every word of [query] appears somewhere (accents and case ignored, SearchCore.fold like the PC's TextFold); an empty query matches all. */
    fun matches(query: String, title: String, body: String, author: String?, tags: String): Boolean {
        val words = com.akashicrecords.search.SearchCore.fold(query).split(' ').filter { it.isNotEmpty() }
        if (words.isEmpty()) return true
        val hay = com.akashicrecords.search.SearchCore.fold("$title\n$body\n${author.orEmpty()}\n$tags")
        return words.all { hay.contains(it) }
    }
}
