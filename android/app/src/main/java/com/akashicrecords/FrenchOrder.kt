package com.akashicrecords

import java.text.Collator
import java.text.Normalizer
import java.util.Locale

// French alphabetical order for lists of titles and names, as the desktop's fr-FR culture compare (ignoring case):
// « Éclair » sits with the e's, not after z as a plain lowercase() sort puts it. Accents still break ties.
val frenchOrder: Comparator<String> = Collator.getInstance(Locale.FRENCH).apply { strength = Collator.SECONDARY }
    .let { collator -> Comparator { a, b -> collator.compare(a, b) } }

// The list sorted by [key] in French alphabetical order.
inline fun <T> Iterable<T>.sortedByFrench(crossinline key: (T) -> String): List<T> = sortedWith { a, b -> frenchOrder.compare(key(a), key(b)) }

private val MARKS = Regex("\\p{Mn}+")

// How the searches compare text: lowercase, without accents, « œ » as « oe » and « æ » as « ae » (« creme » finds
// « Crème », « oeuf » finds « Œuf »). Not for the styles' names: data/Styles.kt keeps the PC's own fold.
fun searchFold(s: String): String =
    Normalizer.normalize(s.lowercase(Locale.FRENCH).replace("œ", "oe").replace("æ", "ae"), Normalizer.Form.NFD).replace(MARKS, "")

// [query] found in this text, whatever the case and the accents (see [searchFold]).
fun String.containsFolded(query: String): Boolean = searchFold(this).contains(searchFold(query))
