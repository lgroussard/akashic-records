package com.akashicrecords.search

import android.database.Cursor
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.data.Modules
import java.time.LocalDate
import java.time.format.DateTimeFormatter
import java.util.Locale

/**
 * The phone's global search: the same items as the PC's (GlobalSearchService) that this phone shows, read straight
 * from the database (not what is in the Corbeille), ranked by [SearchCore]. Budget is left out (no Budget screen on
 * the phone). [kind] and [id] are what MainActivity.openItem takes to open the item in its section; [observation] is
 * the observation a hit was found in (its item is [kind]/[id]), to open the item on it.
 */
data class SearchHit(
    val kind: String, val section: String, val title: String, val snippet: String, val id: Int, val category: Int? = null,
    val date: String? = null, val observation: Int? = null,
)

object PhoneSearch {
    private val french = DateTimeFormatter.ofPattern("d MMMM yyyy", Locale.FRENCH)

    /** The module key (data/Modules.kt) a hit belongs to: a hit from a module switched off on this phone is left out. */
    fun moduleOf(kind: String, category: Int?): String = when (kind) {
        "Artwork", "Observation" -> category?.let { Modules.COLLECTION_KEYS.getOrNull(it) }?.let { "Collections.$it" } ?: "Collections"
        "WatchlistItem" -> "Collections.Watchlist"
        "WishItem" -> "Collections." + when (category) { 1 -> "ToPlay"; 2 -> "ToBuy"; else -> "ToRead" }
        "Inspiration" -> "Art.Inspirations"
        "Poem" -> "Art.Poetry"
        "ArtisticProject" -> "Art.Artistic"
        "RefImage" -> "Art.References"
        "JournalEntry" -> "Journaux.Personal"
        "Recipe" -> "Journaux.Recipes"
        "QuickNote" -> "Journaux.Notes"
        "CalendarEvent", "Birthday", "Contact" -> "Calendrier"
        "Photo" -> "Archives.Photos"
        "PersonalProject" -> "Organisation.Projets"
        "Transition" -> "Organisation.Transitions"
        "MusicTrack", "MusicAlbum" -> "Musique"
        else -> kind
    }

    /** Off the main thread. [disabled] = the modules switched off on this phone (ConfigStore.disabledModules). */
    fun search(db: AkashicDatabase, query: String, disabled: Set<String> = emptySet(), max: Int = 60): List<SearchHit> {
        val q = SearchCore.fold(query.trim())
        if (q.isEmpty()) return emptyList()
        val sql = db.openHelper.readableDatabase
        val live = HashMap<String, String>() // table -> "WHERE DeletedAt IS NULL" when it has the column
        fun alive(table: String) = live.getOrPut(table) {
            val has = sql.query("PRAGMA table_info($table)").use { c -> generateSequence { if (c.moveToNext()) c.getString(1) else null }.any { it == "DeletedAt" } }
            if (has) "DeletedAt IS NULL" else "1"
        }
        fun each(query: String, row: (Cursor) -> Unit) = runCatching { sql.query(query).use { c -> while (c.moveToNext()) row(c) } }
        fun Cursor.s(i: Int): String = if (isNull(i)) "" else getString(i)

        val scored = ArrayList<Triple<Int, String, SearchHit>>()
        fun add(rank: Int?, hit: () -> SearchHit) {
            if (rank != null) hit().let { if (Modules.isEnabled(disabled, moduleOf(it.kind, it.category))) scored += Triple(rank, it.title, it) }
        }

        // Collections: artworks, « À voir », observations (a hit opens the item they are about).
        each("SELECT Id, Title, Category FROM Artwork WHERE ${alive("Artwork")}") { c ->
            add(SearchCore.rank(q, c.s(1))) { SearchHit("Artwork", "Collections", c.s(1), SearchCore.snippet(q, c.s(1)), c.getInt(0), c.getInt(2)) }
        }
        each("SELECT Id, Title FROM WatchlistItem WHERE ${alive("WatchlistItem")}") { c ->
            add(SearchCore.rank(q, c.s(1))) { SearchHit("WatchlistItem", "Collections", c.s(1), SearchCore.snippet(q, c.s(1)), c.getInt(0)) }
        }
        // The other « Envies » (À lire, À jouer, À acheter): category = the list's place in WishLists.ALL, for its tab.
        each("SELECT Id, Title, Note, List, Kind FROM WishItem WHERE ${alive("WishItem")}") { c ->
            add(SearchCore.rank(q, c.s(1), c.s(2))) {
                SearchHit("WishItem", "Collections", c.s(1), "${com.akashicrecords.data.WishLists.label(c.s(3))} · ${com.akashicrecords.data.WishLists.kindLabel(c.s(4))}",
                    c.getInt(0), com.akashicrecords.data.WishLists.ALL.indexOf(c.s(3)).coerceAtLeast(0))
            }
        }
        // The day of a journal entry's observation, so the hit opens that day. Not when its owner is in the bin (the hit
        // would open an empty day, and restoring the observation alone is refused).
        val ownerAlive = listOf("Artwork", "JournalEntry", "Poem", "Recipe", "Photo", "RefImage", "MusicTrack")
            .filter { alive(it) != "1" }
            .joinToString("") { " AND NOT (o.OwnerKind = '$it' AND o.OwnerId IN (SELECT Id FROM $it WHERE DeletedAt IS NOT NULL))" }
        each("SELECT o.Subject, o.Content, o.OwnerKind, o.OwnerId, a.Category, o.Id, " +
            "(SELECT substr(j.EntryDate, 1, 10) FROM JournalEntry j WHERE o.OwnerKind = 'JournalEntry' AND j.Id = o.OwnerId) " +
            "FROM Observation o LEFT JOIN Artwork a ON a.Id = o.ArtworkId WHERE ${alive("Observation").let { if (it == "1") it else "o.$it" }}$ownerAlive") { c ->
            val subject = c.s(0).ifBlank { "(observation)" }
            add(SearchCore.rank(q, c.s(0), c.s(1))) {
                SearchHit(c.s(2).ifBlank { "Artwork" }, sectionOf(c.s(2)), subject, SearchCore.snippet(q, c.s(0), c.s(1)), c.getInt(3),
                    if (c.isNull(4)) null else c.getInt(4), date = c.s(6).ifEmpty { null }, observation = c.getInt(5))
            }
        }

        // Art › Inspirations: quotes, memories, ideas…
        each("SELECT Id, Title, Body, Author, Tags FROM Inspiration WHERE ${alive("Inspiration")}") { c ->
            val title = c.s(1).ifBlank { SearchCore.noteTitle(c.s(2)) }
            add(SearchCore.rank(q, c.s(1), c.s(2), c.s(3), c.s(4))) {
                SearchHit("Inspiration", "Art", title, SearchCore.snippet(q, c.s(1), c.s(2), c.s(3), c.s(4)), c.getInt(0))
            }
        }
        // Art: references, artistic projects and the notes on their canvas, poems.
        each("SELECT Id, Title, Author, Note FROM RefImage WHERE ${alive("RefImage")}") { c ->
            add(SearchCore.rank(q, c.s(1), c.s(2), c.s(3))) {
                SearchHit("RefImage", "Art", c.s(1).ifBlank { "(image sans titre)" }, SearchCore.snippet(q, c.s(1), c.s(2), c.s(3)), c.getInt(0))
            }
        }
        each("SELECT Id, Title FROM ArtisticProject WHERE ${alive("ArtisticProject")}") { c ->
            add(SearchCore.rank(q, c.s(1))) { SearchHit("ArtisticProject", "Art", c.s(1), SearchCore.snippet(q, c.s(1)), c.getInt(0)) }
        }
        each("SELECT e.TextContent, p.Id, p.Title FROM CanvasElement e JOIN ArtisticProject p ON p.Id = e.ProjectId WHERE e.Type = 0 AND trim(ifnull(e.TextContent, '')) <> ''" +
            alive("ArtisticProject").let { if (it == "1") "" else " AND p.$it" }) { c -> // not the notes of a binned project
            val title = SearchCore.noteTitle(c.s(0))
            add(SearchCore.rank(q, title, c.s(0))) { SearchHit("ArtisticProject", "Art", title, "Note du canevas · ${c.s(2)}", c.getInt(1)) }
        }
        each("SELECT Id, Title, Text, Tags FROM Poem WHERE ${alive("Poem")}") { c ->
            add(SearchCore.rank(q, c.s(1), c.s(2), c.s(3))) { SearchHit("Poem", "Art", c.s(1), SearchCore.snippet(q, c.s(1), c.s(2), c.s(3)), c.getInt(0)) }
        }

        // Journaux: pages, recipes, quick notes.
        each("SELECT Id, Title, Text, Tags, EntryDate FROM JournalEntry WHERE ${alive("JournalEntry")}") { c ->
            val title = c.s(1).ifBlank { runCatching { LocalDate.parse(c.s(4).take(10)).format(french) }.getOrDefault(c.s(4)) }
            add(SearchCore.rank(q, c.s(1), c.s(2), c.s(3))) {
                SearchHit("JournalEntry", "Journaux", title, SearchCore.snippet(q, c.s(1), c.s(2), c.s(3)), c.getInt(0), date = c.s(4).take(10))
            }
        }
        each("SELECT Id, Title, Ingredients, Instructions, Notes, Tags, Category FROM Recipe WHERE ${alive("Recipe")}") { c ->
            val f = (2..6).map { c.s(it) }.toTypedArray()
            add(SearchCore.rank(q, c.s(1), *f)) { SearchHit("Recipe", "Journaux", c.s(1), SearchCore.snippet(q, c.s(1), *f), c.getInt(0)) }
        }
        each("SELECT Id, Text FROM QuickNote WHERE ${alive("QuickNote")}") { c ->
            val title = SearchCore.noteTitle(c.s(1))
            add(SearchCore.rank(q, title, c.s(1))) { SearchHit("QuickNote", "Journaux", title.ifEmpty { "(note vide)" }, SearchCore.snippet(q, title, c.s(1)), c.getInt(0)) }
        }

        // Calendrier.
        each("SELECT Id, Title, Location, Notes, Date FROM CalendarEvent WHERE ${alive("CalendarEvent")}") { c ->
            add(SearchCore.rank(q, c.s(1), c.s(2), c.s(3))) {
                SearchHit("CalendarEvent", "Calendrier", c.s(1), SearchCore.snippet(q, c.s(1), c.s(2), c.s(3)), c.getInt(0), date = c.s(4).take(10))
            }
        }
        each("SELECT Id, Name, Notes FROM Birthday WHERE ${alive("Birthday")}") { c ->
            add(SearchCore.rank(q, c.s(1), c.s(2))) {
                SearchHit("Birthday", "Calendrier", "Anniversaire de ${c.s(1)}", SearchCore.snippet(q, c.s(1), c.s(2)), c.getInt(0))
            }
        }
        each("SELECT Id, Name, Address, Phone, Email, Notes FROM Contact WHERE ${alive("Contact")}") { c ->
            val f = (2..5).map { c.s(it) }.toTypedArray()
            add(SearchCore.rank(q, c.s(1), *f)) { SearchHit("Contact", "Calendrier", c.s(1), SearchCore.snippet(q, c.s(1), *f), c.getInt(0)) }
        }

        // Archives.
        each("SELECT Id, Title, Description, Tags FROM Photo WHERE ${alive("Photo")}") { c ->
            add(SearchCore.rank(q, c.s(1), c.s(2), c.s(3))) {
                SearchHit("Photo", "Archives", c.s(1).ifBlank { "(photo sans titre)" }, SearchCore.snippet(q, c.s(1), c.s(2), c.s(3)), c.getInt(0))
            }
        }

        // Organisation: projects and their tasks, transitions.
        each("SELECT Id, Title, Description FROM PersonalProject WHERE ${alive("PersonalProject")}") { c ->
            add(SearchCore.rank(q, c.s(1), c.s(2))) { SearchHit("PersonalProject", "Organisation", c.s(1), SearchCore.snippet(q, c.s(1), c.s(2)), c.getInt(0)) }
        }
        each("SELECT t.Text, p.Id, p.Title FROM ProjectTask t JOIN PersonalProject p ON p.Id = t.ProjectId WHERE t.DeletedAt IS NULL AND p.DeletedAt IS NULL") { c ->
            add(SearchCore.rank(q, c.s(0))) { SearchHit("PersonalProject", "Organisation", c.s(0), "Tâche · ${c.s(2)}", c.getInt(1)) }
        }
        each("SELECT Id, Title, Description, CurrentState, DesiredState, Notes, Resources, ReminderText FROM Transition WHERE ${alive("Transition")}") { c ->
            val f = (2..7).map { c.s(it) }.toTypedArray()
            add(SearchCore.rank(q, c.s(1), *f)) { SearchHit("Transition", "Organisation", c.s(1), SearchCore.snippet(q, c.s(1), *f), c.getInt(0)) }
        }

        // Musique: songs, and albums once each by name (a hit opens the first song; the artist shown when single).
        val albums = LinkedHashMap<String, Triple<Int, String, String>>() // folded name -> (first id, name, artist)
        val counts = HashMap<String, Int>()
        val artists = HashMap<String, MutableSet<String>>()
        each("SELECT Id, Title, Artist, Album FROM MusicTrack ORDER BY Id") { c ->
            val title = if (c.s(2).isNotEmpty()) "${c.s(1)} — ${c.s(2)}" else c.s(1)
            add(SearchCore.rank(q, c.s(1), c.s(2))) { SearchHit("MusicTrack", "Musique", title, SearchCore.snippet(q, c.s(1), c.s(2)), c.getInt(0)) }
            val album = c.s(3).trim()
            if (album.isNotEmpty()) {
                val key = SearchCore.fold(album)
                albums.getOrPut(key) { Triple(c.getInt(0), album, c.s(2)) }
                counts[key] = (counts[key] ?: 0) + 1
                artists.getOrPut(key) { HashSet() } += SearchCore.fold(c.s(2).trim())
            }
        }
        for ((key, a) in albums) {
            val n = counts[key] ?: 1
            val single = (artists[key]?.size ?: 1) == 1 && a.third.isNotEmpty()
            add(SearchCore.rank(q, a.second)) {
                SearchHit("MusicAlbum", "Musique", if (single) "${a.second} — ${a.third}" else a.second,
                    "Album · $n morceau${if (n > 1) "x" else ""}", a.first)
            }
        }

        return SearchCore.order(scored, max)
    }

    private fun sectionOf(ownerKind: String) = when (ownerKind) {
        "Poem", "RefImage" -> "Art"
        "JournalEntry", "Recipe" -> "Journaux"
        "Photo" -> "Archives"
        "MusicTrack" -> "Musique"
        else -> "Collections"
    }
}
