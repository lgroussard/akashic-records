package com.akashicrecords.search

import java.text.Normalizer

/**
 * The rules of the global search, the same as the PC's (src/AkashicRecords.Domain/SearchCore.cs and TextFold.cs):
 * case- and accent-insensitive, ranked title exact > title start > title contains > another field contains, then by
 * title (folded) for a stable order; a one-line snippet of ~80 characters around the match. Both pass
 * tests/search-core.tsv.
 */
object SearchCore {
    const val SNIPPET_LENGTH = 80

    /** Lowercase, accents off (é → e), œ/æ/ß spelled out; anything else kept (digits, punctuation, emoji). */
    fun fold(text: String?): String = foldWithMap(text).first

    /** [fold], with the index in [text] of each folded character (to find a match back in the original). */
    fun foldWithMap(text: String?): Pair<String, IntArray> {
        val s = text.orEmpty()
        val sb = StringBuilder(s.length)
        val map = ArrayList<Int>(s.length)
        for (i in s.indices) {
            val ch = s[i]
            if (ch.code < 128) { sb.append(ch.lowercaseChar()); map += i; continue }
            if (ch.isSurrogate()) { sb.append(ch); map += i; continue }
            val lower = Character.toLowerCase(ch)
            val spelled = when (lower) { 'œ' -> "oe"; 'æ' -> "ae"; 'ß' -> "ss"; else -> null }
            if (spelled != null) { spelled.forEach { sb.append(it); map += i }; continue }
            for (c in Normalizer.normalize(lower.toString(), Normalizer.Form.NFD)) {
                if (Character.getType(c) == Character.NON_SPACING_MARK.toInt()) continue
                sb.append(c); map += i
            }
        }
        return sb.toString() to map.toIntArray()
    }

    private fun indexOf(text: String, query: String): Int {
        val q = fold(query)
        if (q.isEmpty()) return -1
        val (folded, map) = foldWithMap(text)
        val at = folded.indexOf(q)
        return if (at < 0) -1 else map[at]
    }

    /** 0 = title exact, 1 = title start, 2 = title contains, 3 = another field contains; null = no match. [query] is folded. */
    fun rank(query: String, title: String?, vararg body: String?): Int? {
        if (query.isEmpty()) return null
        val t = fold(title)
        if (t.isNotEmpty()) {
            if (t == query) return 0
            if (t.startsWith(query)) return 1
            if (t.contains(query)) return 2
        }
        if (body.any { !it.isNullOrEmpty() && fold(it).contains(query) }) return 3
        return null
    }

    /** The matched field (the title first), on one line, cut around the match. */
    fun snippet(query: String, title: String?, vararg body: String?): String {
        val t = title.orEmpty()
        if (t.isNotEmpty() && fold(t).contains(query)) return clip(t, query)
        body.firstOrNull { !it.isNullOrEmpty() && fold(it).contains(query) }?.let { return clip(it, query) }
        return clip(t, query)
    }

    fun clip(text: String, query: String): String {
        val normalized = text.replace('\r', ' ').replace('\n', ' ').trim()
        if (normalized.length <= SNIPPET_LENGTH) return normalized
        val at = indexOf(normalized, query)
        if (at < 0) return normalized.substring(0, SNIPPET_LENGTH) + "…"
        var start = maxOf(0, at - (SNIPPET_LENGTH - query.length) / 2)
        start = minOf(start, normalized.length - SNIPPET_LENGTH)
        if (start > 0) {
            val space = normalized.indexOf(' ', start)
            if (space in 0 until at) start = space + 1
        }
        val end = minOf(normalized.length, start + SNIPPET_LENGTH)
        val excerpt = normalized.substring(start, end).trim()
        return (if (start > 0) "…" else "") + excerpt + (if (end < normalized.length) "…" else "")
    }

    /** Best first: by rank, then by title (folded, then as written), capped. */
    fun <T> order(scored: List<Triple<Int, String, T>>, max: Int): List<T> =
        scored.sortedWith(compareBy<Triple<Int, String, T>>({ it.first }, { fold(it.second) }, { it.second }))
            .take(max).map { it.third }

    /** A quick note's name: its first non-empty line, without a checklist's « [ ] » / « [x] » mark. */
    fun noteTitle(text: String): String {
        var first = text.split('\n').map { it.trim() }.firstOrNull { it.isNotEmpty() }.orEmpty()
        if (first.startsWith("[ ]") || first.startsWith("[x]", ignoreCase = true)) first = first.substring(3).trimStart()
        return first
    }
}
