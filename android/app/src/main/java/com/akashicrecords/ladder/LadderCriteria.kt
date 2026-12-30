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
    fun join(subject: String, criteria: List<Pair<String, String>>, people: List<String> = emptyList()): String =
        subject.trim() + people.map { oneLine(it) }.filter { it.isNotEmpty() }.take(MAX_PEOPLE).joinToString("") { "\n" + PERSON_MARK + it } + criteria.map { oneLine(it.first) to oneLine(it.second) }.filter { it.first.isNotEmpty() && it.second.isNotEmpty() }.take(MAX)
            .joinToString("") { "\n" + BULLET + it.first + ARROW + it.second }

    /** The subject's own sentence, and the criteria written after it. */
    fun split(text: String): Pair<String, List<Pair<String, String>>> {
        val subject = mutableListOf<String>()
        val criteria = mutableListOf<Pair<String, String>>()
        for (raw in text.split('\n')) {
            val line = raw.trim()
            if (line.startsWith(PERSON_MARK) || line.startsWith(PLACE_MARK) || line.startsWith(FIXED_MARK)) continue // see people, placeOf, fixedOf
            val at = line.indexOf(ARROW)
            if (line.startsWith(BULLET) && at > BULLET.length) criteria.add(line.substring(BULLET.length, at).trim() to line.substring(at + ARROW.length).trim())
            else subject.add(line)
        }
        return subject.joinToString("\n").trim() to criteria
    }

    /** The same on one line, for a list: « sujet · de → à ». */
    fun line(text: String): String {
        val (subject, criteria) = split(text)
        return subject + placeOf(text).let { if (it.isEmpty()) "" else " · lieu : $it" } + fixedOf(text).let { if (it.isEmpty()) "" else " · ne change pas : $it" } + people(text).joinToString("") { " · $it" } + criteria.joinToString("") { " · " + it.first + ARROW + it.second }
    }

    // « Le lieu » (as on the PC): where every picture happens, kept as one more line; without it the AI finds a place for each picture.

    private const val PLACE_MARK = BULLET + "Le lieu : "

    /** The place written in a subject's text, "" without one. */
    fun placeOf(text: String): String = marked(text, PLACE_MARK)

    /** The same text with this place ("" = none), whatever it had before. */
    fun withPlace(text: String, place: String): String = withMarked(text, PLACE_MARK, place)

    // « Ce qui ne change pas » (as on the PC): what keeps the same look in every picture (the trunk of a tree that grows leafier), one more line too.

    private const val FIXED_MARK = BULLET + "Ce qui ne change pas : "

    /** What never changes, as written in a subject's text, "" without any. */
    fun fixedOf(text: String): String = marked(text, FIXED_MARK)

    /** The same text with this never changing ("" = nothing), whatever it had before. */
    fun withFixed(text: String, kept: String): String = withMarked(text, FIXED_MARK, kept)

    /** The same text with the place and what never changes of another one: said again when its lines are written anew. */
    fun withSame(text: String, from: String): String = withFixed(withPlace(text, placeOf(from)), fixedOf(from))

    private fun marked(text: String, mark: String): String =
        text.split('\n').map { it.trim() }.filter { it.startsWith(mark) }.map { it.substring(mark.length).trim() }.firstOrNull { it.isNotEmpty() } ?: ""

    private fun withMarked(text: String, mark: String, said: String): String {
        val rest = text.split('\n').filter { !it.trim().startsWith(mark) }.joinToString("\n")
        val one = oneLine(said)
        return if (one.isEmpty()) rest else rest + "\n" + mark + one
    }

    // « La personne » (as on the PC): what the player wants the subject to look like, the same at every floor. Nothing is
    // ever invented: without it, no picture says a word about a face or a body (a style may decide alone).

    const val MAX_PEOPLE = 3
    private const val PERSON_MARK = BULLET + "La personne : "

    /** The traits offered ready-made, at most one of each kind, all off at first; kept as plain words. */
    val PERSON_KINDS: List<Pair<String, List<String>>> = listOf(
        "Genre" to listOf("une femme", "un homme", "une personne androgyne"),
        "Âge" to listOf("25 ans", "35 ans", "45 ans", "55 ans", "65 ans"),
        "Origine" to listOf("origine européenne", "origine méditerranéenne", "origine africaine", "origine nord-africaine", "origine moyen-orientale", "origine indienne", "origine est-asiatique", "origine latino-américaine"),
        "Couleur des cheveux" to listOf("cheveux noirs", "cheveux bruns", "cheveux roux", "cheveux blonds", "cheveux gris"),
        "Coiffure" to listOf("cheveux courts", "coupe au carré", "cheveux longs et lisses", "cheveux longs et ondulés", "cheveux bouclés", "cheveux crépus", "longue tresse", "chignon"),
        "Visage" to listOf("visage ovale", "visage rond", "visage carré", "visage anguleux"),
        "Yeux" to listOf("yeux marron", "yeux noirs", "yeux verts", "yeux bleus"),
        "Peau" to listOf("peau claire", "peau claire à taches de rousseur", "peau mate", "peau brune", "peau noire"),
        "Taille" to listOf("petite taille", "taille moyenne", "grande taille"),
        "Silhouette" to listOf("silhouette mince", "silhouette athlétique", "silhouette ronde", "silhouette carrée"),
    )

    /** The people written in a subject's text (none to [MAX_PEOPLE]), one line each. */
    fun people(text: String): List<String> =
        text.split('\n').map { it.trim() }.filter { it.startsWith(PERSON_MARK) }.map { grown(it.substring(PERSON_MARK.length)) }.filter { it.isNotEmpty() }.take(MAX_PEOPLE)

    /** Everyone in the pictures is an adult: an age under 18 is left out (as on the PC, Grown). */
    private val MINOR = Regex("(?<![0-9])(0?[0-9]|1[0-7])\\s*ans(?![a-z])")
    private fun grown(person: String): String =
        person.split(',').map { it.trim() }.filter { it.isNotEmpty() && !MINOR.containsMatchIn(it) }.joinToString(", ")

    /** A known character or person, said to be one by the player (« Tracer d'Overwatch »): first in the person's text. */
    private const val CHARACTER_MARK = "personnage : "

    /** The person as one text: the known character they are ("" = none), the traits turned on ("" = off, in [PERSON_KINDS]'
     *  order), then the player's own words. */
    fun personOf(traits: List<String>, own: String, character: String = ""): String {
        val name = oneLine(character).split(',', ' ').filter { it.isNotEmpty() }.joinToString(" ")
        return (listOf(if (name.isEmpty()) "" else CHARACTER_MARK + name) + traits + oneLine(own)).filter { it.isNotEmpty() }.joinToString(", ")
    }

    /** The known character a person's text names, "" when it is only a description. */
    fun characterOf(person: String): String {
        val first = person.substringBefore(',').trim()
        return if (first.startsWith(CHARACTER_MARK)) first.substring(CHARACTER_MARK.length).trim() else ""
    }

    /** Back from [personOf]: the trait turned on in each kind ("" = none) and the rest, the player's own words (the
     *  character apart: [characterOf]). */
    fun personParts(person: String): Pair<List<String>, String> {
        val traits = MutableList(PERSON_KINDS.size) { "" }
        val own = mutableListOf<String>()
        for (part in person.split(',').map { it.trim() }.filter { it.isNotEmpty() }.drop(if (characterOf(person).isEmpty()) 0 else 1)) {
            val kind = PERSON_KINDS.indexOfFirst { part in it.second }
            if (kind >= 0 && traits[kind].isEmpty()) traits[kind] = part else own.add(part)
        }
        return traits to own.joinToString(", ")
    }

    /** The words that may name a style: the subject's sentence and the people. */
    fun named(text: String): String = (listOf(split(text).first) + people(text)).joinToString(" ")

    private fun oneLine(s: String): String = s.replace('\r', ' ').replace('\n', ' ').replace('→', '-').trim()
}
