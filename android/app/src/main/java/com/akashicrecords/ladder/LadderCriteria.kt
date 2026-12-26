package com.akashicrecords.ladder

/**
 * What evolves over a run, besides the subject itself: criteria the player writes, each with a start and an end
 * (« pas de sourire → souriante »), kept inside the Subject text, one line each (as on the PC, LadderCriteria.cs).
 */
object LadderCriteria {
    const val MAX = 4
    private const val BULLET = "• "
    private const val ARROW = " → "

    /** The subject's sentence and its criteria, as one text. A row without both ends is left out. */
    fun join(subject: String, criteria: List<Pair<String, String>>): String =
        subject.trim() + criteria.map { oneLine(it.first) to oneLine(it.second) }.filter { it.first.isNotEmpty() && it.second.isNotEmpty() }.take(MAX)
            .joinToString("") { "\n" + BULLET + it.first + ARROW + it.second }

    /** The subject's own sentence, and the criteria written after it. */
    fun split(text: String): Pair<String, List<Pair<String, String>>> {
        val subject = mutableListOf<String>()
        val criteria = mutableListOf<Pair<String, String>>()
        for (raw in text.split('\n')) {
            val line = raw.trim()
            val at = line.indexOf(ARROW)
            if (line.startsWith(BULLET) && at > BULLET.length) criteria.add(line.substring(BULLET.length, at).trim() to line.substring(at + ARROW.length).trim())
            else subject.add(line)
        }
        return subject.joinToString("\n").trim() to criteria
    }

    /** The same on one line, for a list: « sujet · de → à ». */
    fun line(text: String): String {
        val (subject, criteria) = split(text)
        return subject + criteria.joinToString("") { " · " + it.first + ARROW + it.second }
    }

    private fun oneLine(s: String): String = s.replace('\r', ' ').replace('\n', ' ').replace('→', '-').trim()
}
