package com.akashicrecords.journaux

import com.akashicrecords.search.SearchCore

/**
 * The personal journal's own search and tags, the same as the PC's (AkashicRecords.Domain/JournalSearch.cs): an
 * entry's Tags column is comma-separated free text; tags compare without case or accents (SearchCore.fold); the
 * search is the global one's (SearchCore.rank) over title, text and tags. Both pass tests/journal-search.tsv.
 */
object JournalSearch {
    /** The tags of one Tags column: trimmed, empty ones dropped, each once (the first spelling kept). */
    fun parseTags(tags: String?): List<String> {
        val seen = HashSet<String>()
        return (tags ?: "").split(',').map { it.trim() }.filter { it.isNotEmpty() && seen.add(SearchCore.fold(it)) }
    }

    /** The tags in use across entries (their Tags columns, in the order given): each once, the first spelling met
     *  shown, the most used first, then by folded name. */
    fun tagsInUse(tagColumns: Iterable<String?>): List<String> {
        val spelling = LinkedHashMap<String, String>()
        val count = HashMap<String, Int>()
        for (column in tagColumns) for (tag in parseTags(column)) {
            val key = SearchCore.fold(tag)
            spelling.putIfAbsent(key, tag)
            count[key] = (count[key] ?: 0) + 1
        }
        return count.entries.sortedWith(compareByDescending<Map.Entry<String, Int>> { it.value }.thenBy { it.key })
            .map { spelling.getValue(it.key) }
    }

    /** Whether an entry carries [tag] (no case, no accents). */
    fun hasTag(tags: String?, tag: String): Boolean {
        val key = SearchCore.fold(tag.trim())
        return parseTags(tags).any { SearchCore.fold(it) == key }
    }

    /** Whether an entry is kept by the search [query] (as typed; empty = any) and the chosen [tag] (null or empty = any). */
    fun matches(query: String?, tag: String?, title: String?, text: String?, tags: String?): Boolean {
        if (!tag.isNullOrBlank() && !hasTag(tags, tag)) return false
        val q = SearchCore.fold(query?.trim())
        return q.isEmpty() || SearchCore.rank(q, title, text, tags) != null
    }

    /** Tags in use offered while typing a Tags field: those holding the tag being typed (after the last comma), the
     *  ones starting with it first, never one already in the field nor the exact word typed; at most [max]. Nothing
     *  while no letter of a new tag is typed. Same as the PC (JournalSearch.SuggestTags). */
    fun suggestTags(field: String?, inUse: List<String>, max: Int = 5): List<String> {
        val text = field ?: ""
        val cut = text.lastIndexOf(',')
        val typed = SearchCore.fold(text.substring(cut + 1).trim())
        if (typed.isEmpty()) return emptyList()
        val already = parseTags(if (cut < 0) null else text.substring(0, cut)).map { SearchCore.fold(it) }.toSet()
        val candidates = inUse.filter { val k = SearchCore.fold(it); k != typed && k !in already && k.contains(typed) }
        val (starting, others) = candidates.partition { SearchCore.fold(it).startsWith(typed) }
        return (starting + others).take(max)
    }

    /** The Tags field once [tag] is picked: it replaces the tag being typed, followed by « , ». */
    fun completeTag(field: String?, tag: String): String {
        val text = field ?: ""
        val cut = text.lastIndexOf(',')
        val before = if (cut < 0) "" else text.substring(0, cut).trimEnd()
        return (if (before.isEmpty()) "" else "$before, ") + tag + ", "
    }
}
