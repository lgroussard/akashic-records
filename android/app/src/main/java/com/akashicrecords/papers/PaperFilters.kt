package com.akashicrecords.papers

import com.akashicrecords.search.SearchCore
import java.time.LocalDate

/** The Documents list's search box and its expiry reminder (both looks). Pure: unit-tested. */
object PaperFilters {
    /** True when every word of [query] is in the title, the category or the note (case and accents ignored). */
    fun matches(d: PaperDoc, query: String): Boolean {
        val words = SearchCore.fold(query).split(' ').filter { it.isNotBlank() }
        if (words.isEmpty()) return true
        val text = SearchCore.fold(d.title + " " + d.category + " " + d.note)
        return words.all { it in text }
    }

    private fun dateOf(d: PaperDoc): LocalDate? = d.expires?.let { runCatching { LocalDate.parse(it) }.getOrNull() }

    /**
     * A neutral line about expiry dates: « 2 documents arrivent à échéance dans les 3 mois », plus the ones already past
     * (« 1 document a expiré »); null when there is nothing to say.
     */
    fun reminder(docs: List<PaperDoc>, today: LocalDate = LocalDate.now(), months: Long = 3): String? {
        val dated = docs.filter { !it.deleted }.mapNotNull { dateOf(it) }
        val soon = dated.count { !it.isBefore(today) && !it.isAfter(today.plusMonths(months)) }
        val past = dated.count { it.isBefore(today) }
        val parts = listOfNotNull(
            when (soon) { 0 -> null; 1 -> "1 document arrive à échéance dans les $months mois"; else -> "$soon documents arrivent à échéance dans les $months mois" },
            when (past) { 0 -> null; 1 -> "1 document a expiré"; else -> "$past documents ont expiré" },
        )
        return parts.takeIf { it.isNotEmpty() }?.joinToString(" · ")
    }
}
