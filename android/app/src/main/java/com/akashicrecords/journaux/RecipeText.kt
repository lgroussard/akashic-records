package com.akashicrecords.journaux

import java.text.Normalizer
import kotlin.math.abs
import kotlin.math.roundToLong

// Reads the free text of a recipe for the redesigned page and cooking mode: preparation steps (one per line),
// a timer mentioned in a step, ingredient lines split into amount + name (scaled to the chosen portions) and
// the ingredients a step talks about. No Android here, so it runs in a plain unit test. Nothing is written
// back: the recipe keeps its text exactly as typed.
internal object RecipeText {

    data class Ingredient(val amount: String, val name: String, val heading: Boolean = false) {
        val label: String get() = listOf(amount, name).filter { it.isNotBlank() }.joinToString(" ")
    }

    // "1.", "2)", "Étape 3 :", "-", "•" in front of a step.
    private val NUMBERING = Regex("""^\s*(?:(?:étape\s*)?\d{1,2}\s*[.):](?!\d)|[-•*–])\s*""", RegexOption.IGNORE_CASE)

    /** The preparation, one step per non-empty line, without the numbering typed in front. */
    fun steps(instructions: String): List<String> =
        instructions.lines().map { it.replace(NUMBERING, "").trim() }.filter { it.isNotEmpty() }

    private val TIMER = Regex(
        """(\d+)\s*(?:(?:à|-|–)\s*\d+\s*)?(minutes?|min|mn|heures?|h)(?![a-zà-ÿ])(?:\s*(\d{1,2})(?!\d))?""",
        RegexOption.IGNORE_CASE,
    )

    /** The first duration a step mentions, in minutes ("3 min", "10 à 12 minutes" → 10, "1 h 30" → 90). */
    fun timerMinutes(step: String): Int? {
        val m = TIMER.find(step) ?: return null
        val n = m.groupValues[1].toIntOrNull() ?: return null
        val minutes = if (m.groupValues[2].lowercase().startsWith("h")) n * 60 + (m.groupValues[3].toIntOrNull() ?: 0) else n
        return minutes.takeIf { it in 1..24 * 60 }
    }

    fun formatMinutes(minutes: Int): String =
        if (minutes < 60) "$minutes min" else "${minutes / 60} h" + if (minutes % 60 > 0) " %02d".format(minutes % 60) else ""

    private val SERVINGS = Regex("""^pour\s+\d+""", RegexOption.IGNORE_CASE)
    private const val NUM = """\d+(?:[.,]\d+)?(?:\s*/\s*\d+)?|[½¼¾]"""
    private val AMOUNT = Regex(
        """^($NUM)(\s*(?:à|-|–)\s*(?:$NUM))?\s*""" +
            """(kg|g|mg|ml|cl|dl|l|c\.?\s*à\s*(?:soupe|café|s\.?|c\.?)|cuillères?\s+à\s+(?:soupe|café)|""" +
            """pincées?|gousses?|tranches?|bottes?|brins?|verres?|sachets?|boîtes?|tasses?)?(?=\s|$)\s*""",
        RegexOption.IGNORE_CASE,
    )
    private val OF = Regex("""^(?:de\s+|d['’]\s*)""", RegexOption.IGNORE_CASE)

    /**
     * The ingredient lines, amount apart, scaled by [factor] (1 = as written, the text left untouched). The
     * « Pour 4 personnes » line is left out (the page shows the portions itself); a line ending with ":" is a
     * heading.
     */
    fun ingredients(text: String, factor: Double = 1.0): List<Ingredient> =
        text.lines().map { it.trim().trimStart('-', '•', '*').trim() }
            .filter { it.isNotEmpty() && !SERVINGS.containsMatchIn(it) }
            .map { line ->
                if (line.endsWith(":")) return@map Ingredient("", line.trimEnd(':').trim(), heading = true)
                val m = AMOUNT.find(line) ?: return@map Ingredient("", line)
                val name = line.substring(m.range.last + 1).trim().replace(OF, "")
                if (name.isEmpty()) return@map Ingredient("", line)
                val range = m.groupValues[2].takeIf { it.isNotBlank() }?.let { r ->
                    val n = Regex(NUM).find(r)
                    if (n == null) r.trim() else r.replaceRange(n.range, scale(n.value, factor)).trim()
                }
                val amount = listOfNotNull(scale(m.groupValues[1], factor), range, m.groupValues[3].takeIf { it.isNotBlank() })
                    .joinToString(" ")
                Ingredient(amount, name)
            }

    /**
     * The written lines behind [ingredients], one for one and in the same order (headings included), so a choice made
     * on the parsed list (« Ajouter le reste aux courses ») can go back to the recipe's own words.
     */
    fun sourceLines(text: String): List<String> =
        text.lines().map { it.trim().trimStart('-', '•', '*').trim() }
            .filter { it.isNotEmpty() && !SERVINGS.containsMatchIn(it) }

    /** The time the steps say, added up (only the steps that name a duration); null when none does. */
    fun totalMinutes(steps: List<String>): Int? = steps.mapNotNull { timerMinutes(it) }.sum().takeIf { it > 0 }

    /**
     * A short name for the timer of a step: the first ingredient it talks about (« Riz » for « 150 g riz long »), or
     * « Étape 3 » when it names none.
     */
    fun timerName(step: String, stepNumber: Int, items: List<Ingredient>): String {
        // The ingredient the step names first, wherever it sits in the list.
        val stepWords = words(step)
        val first = mentionedIn(step, items)
            .minByOrNull { i -> words(i.name.substringBefore('(').substringBefore(',')).mapNotNull { w -> stepWords.indexOf(w).takeIf { it >= 0 } }.minOrNull() ?: Int.MAX_VALUE }
            ?.name?.substringBefore('(')?.substringBefore(',')?.trim()
            ?.split(Regex("""\s+"""))?.firstOrNull { words(it).isNotEmpty() }
        return first?.replaceFirstChar { it.uppercase() } ?: "Étape $stepNumber"
    }

    /** The ingredients whose name a step uses ("Mixer les pois chiches…" → « 400 g pois chiches »). */
    fun mentionedIn(step: String, items: List<Ingredient>): List<Ingredient> {
        val words = words(step).toSet()
        return items.filter { i -> !i.heading && words(i.name.substringBefore('(').substringBefore(',')).any { it in words } }
    }

    private val STOP = setOf(
        "des", "les", "une", "aux", "par", "sur", "pour", "avec", "bien", "cuit", "cuite", "frai", "fraiche",
        "gro", "grosse", "petit", "petite", "moulu", "moulue", "hache", "hachee", "entier", "entiere", "environ",
    )

    // Lower case, no accents, a final "s" dropped: "Pois chiches" and "pois chiche" meet.
    private fun words(text: String): List<String> =
        Normalizer.normalize(text.lowercase(), Normalizer.Form.NFD).replace(Regex("""\p{Mn}+"""), "")
            .split(Regex("""[^a-z]+""")).map { it.removeSuffix("s") }.filter { it.length >= 3 && it !in STOP }

    private fun scale(written: String, factor: Double): String {
        if (factor == 1.0) return written
        val v = when (written.trim()) {
            "½" -> 0.5
            "¼" -> 0.25
            "¾" -> 0.75
            else -> written.replace(',', '.').split('/').map { it.trim().toDoubleOrNull() ?: return written }
                .let { if (it.size == 2 && it[1] != 0.0) it[0] / it[1] else it[0] }
        } * factor
        val r = when {
            v >= 50 -> (v / 5).roundToLong() * 5.0
            v >= 10 -> v.roundToLong().toDouble()
            else -> ((v * 2).roundToLong() / 2.0).coerceAtLeast(0.5)
        }
        return if (abs(r - r.roundToLong()) < 0.005) r.roundToLong().toString() else r.toString().replace('.', ',')
    }
}
