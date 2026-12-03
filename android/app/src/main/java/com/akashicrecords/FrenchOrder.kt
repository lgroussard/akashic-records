package com.akashicrecords

import java.text.Collator
import java.util.Locale

// French alphabetical order for lists of titles and names, as the desktop's fr-FR culture compare (ignoring case):
// « Éclair » sits with the e's, not after z as a plain lowercase() sort puts it. Accents still break ties.
val frenchOrder: Comparator<String> = Collator.getInstance(Locale.FRENCH).apply { strength = Collator.SECONDARY }
    .let { collator -> Comparator { a, b -> collator.compare(a, b) } }

// The list sorted by [key] in French alphabetical order.
inline fun <T> Iterable<T>.sortedByFrench(crossinline key: (T) -> String): List<T> = sortedWith { a, b -> frenchOrder.compare(key(a), key(b)) }
