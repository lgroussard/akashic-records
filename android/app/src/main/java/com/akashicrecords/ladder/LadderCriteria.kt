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
    fun join(subject: String, criteria: List<Pair<String, String>>, person: String = ""): String =
        subject.trim() + (if (person.isBlank()) "" else "\n" + PERSON_MARK + oneLine(person)) + criteria.map { oneLine(it.first) to oneLine(it.second) }.filter { it.first.isNotEmpty() && it.second.isNotEmpty() }.take(MAX)
            .joinToString("") { "\n" + BULLET + it.first + ARROW + it.second }

    /** The subject's own sentence, and the criteria written after it. */
    fun split(text: String): Pair<String, List<Pair<String, String>>> {
        val subject = mutableListOf<String>()
        val criteria = mutableListOf<Pair<String, String>>()
        for (raw in text.split('\n')) {
            val line = raw.trim()
            if (line.startsWith(PERSON_MARK)) continue // see person
            val at = line.indexOf(ARROW)
            if (line.startsWith(BULLET) && at > BULLET.length) criteria.add(line.substring(BULLET.length, at).trim() to line.substring(at + ARROW.length).trim())
            else subject.add(line)
        }
        return subject.joinToString("\n").trim() to criteria
    }

    /** The same on one line, for a list: « sujet · de → à ». */
    fun line(text: String): String {
        val (subject, criteria) = split(text)
        val person = person(text)
        return subject + (if (person.isNotEmpty()) " · $person" else "") + criteria.joinToString("") { " · " + it.first + ARROW + it.second }
    }

    // « La personne » (as on the PC): what the player wants the subject to look like, the same at every floor. Nothing is
    // ever invented: without it, no picture says a word about a face or a body (a style may decide alone).

    private const val PERSON_MARK = BULLET + "La personne : "

    /** The traits offered ready-made, at most one of each kind, all off at first; kept as plain words. */
    val PERSON_KINDS: List<Pair<String, List<String>>> = listOf(
        "Âge" to listOf("25 ans", "35 ans", "45 ans", "55 ans", "65 ans"),
        "Couleur des cheveux" to listOf("cheveux noirs", "cheveux bruns", "cheveux roux", "cheveux blonds", "cheveux gris"),
        "Coiffure" to listOf("cheveux courts", "coupe au carré", "cheveux longs et lisses", "cheveux longs et ondulés", "cheveux bouclés", "cheveux crépus", "longue tresse", "chignon"),
        "Visage" to listOf("visage ovale", "visage rond", "visage carré", "visage anguleux"),
        "Yeux" to listOf("yeux marron", "yeux noirs", "yeux verts", "yeux bleus"),
        "Peau" to listOf("peau claire", "peau claire à taches de rousseur", "peau mate", "peau brune", "peau noire"),
        "Taille" to listOf("petite taille", "taille moyenne", "grande taille"),
        "Silhouette" to listOf("silhouette mince", "silhouette athlétique", "silhouette ronde", "silhouette carrée"),
    )

    /** The person written in a subject's text; "" when the player left it empty. */
    fun person(text: String): String =
        text.split('\n').map { it.trim() }.firstOrNull { it.startsWith(PERSON_MARK) }?.substring(PERSON_MARK.length)?.trim() ?: ""

    /** The person as one text: the traits turned on ("" = off, in [PERSON_KINDS]' order), then the player's own words. */
    fun personOf(traits: List<String>, own: String): String = (traits + oneLine(own)).filter { it.isNotEmpty() }.joinToString(", ")

    /** Back from [personOf]: the trait turned on in each kind ("" = none) and the rest, the player's own words. */
    fun personParts(person: String): Pair<List<String>, String> {
        val traits = MutableList(PERSON_KINDS.size) { "" }
        val own = mutableListOf<String>()
        for (part in person.split(',').map { it.trim() }.filter { it.isNotEmpty() }) {
            val kind = PERSON_KINDS.indexOfFirst { part in it.second }
            if (kind >= 0 && traits[kind].isEmpty()) traits[kind] = part else own.add(part)
        }
        return traits to own.joinToString(", ")
    }

    /** The words that may name a style: the subject's sentence and the person. */
    fun named(text: String): String = (split(text).first + " " + person(text)).trim()

    private fun oneLine(s: String): String = s.replace('\r', ' ').replace('\n', ' ').replace('→', '-').trim()
}
