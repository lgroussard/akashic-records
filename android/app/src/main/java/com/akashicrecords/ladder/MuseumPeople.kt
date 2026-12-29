package com.akashicrecords.ladder

import org.json.JSONArray
import org.json.JSONException
import org.json.JSONObject
import java.text.Normalizer

/** A picture of the collection as the museum's people see it: who is in it ([MuseumPeople.keyOf] → the name as written) and the
 *  words of its title. */
class Portrait(val picture: CollectedPicture, val who: Map<String, String>, val title: String)

/**
 * The characters who step out of their frames (docs/base/RULES.md): who a picture shows, which room's theme its title shares a
 * word with, what they say. The desktop's MuseumPeople.cs line for line: change both.
 */
object MuseumPeople {
    const val THEME_WORDS = 4
    const val LINE_LENGTH = 160
    const val ABOUT_LENGTH = 400
    const val ANSWER_LENGTH = 700

    // Words of a title or a theme that say nothing.
    private val SMALL = hashSetOf(
        "les", "des", "une", "aux", "sur", "sou", "dan", "par", "pour", "avec", "san", "son", "ses", "sa", "mes", "tes", "nos", "vos", "leur", "que", "qui", "est", "elle", "ell", "ils",
        "the", "and", "for", "with", "vers", "ver", "chez", "entre", "tout", "toute", "tou", "plu", "pas", "cette", "cet", "ces", "ce", "son", "mon", "ton", "der", "di", "se", "ne", "le", "la", "de", "du", "un",
    )
    private val SPACES = Regex("[ \\n\\r\\t]+")
    private val OF = Regex("^(.+?) (?:from |de la |de l['’]|du |des |de |d['’])(.+)$")

    private fun plain(text: String, keep: (Char) -> Boolean): List<String> =
        Normalizer.normalize(text, Normalizer.Form.NFD).filter { Character.getType(it) != Character.NON_SPACING_MARK.toInt() }
            .map { it.lowercaseChar() }.map { if (keep(it)) it else ' ' }.joinToString("").split(' ').filter { it.isNotEmpty() }

    /** The words that count: small letters, no accents, no plural, three letters at least. */
    fun words(text: String): List<String> =
        plain(text.replace("œ", "oe").replace("Œ", "oe")) { it in 'a'..'z' || it in '0'..'9' }.filter { it.length > 2 && it !in SMALL }
            .map { if (it.length > 3 && it.last() in "sx") it.dropLast(1) else it }.filter { it !in SMALL }.distinct()

    /** A theme as it is kept: its first words, one space between them; "" when none of them counts. */
    fun theme(text: String): String =
        text.split(' ', ',', ';', '\n', '\r', '\t').filter { it.isNotEmpty() && words(it).isNotEmpty() }.take(THEME_WORDS).joinToString(" ").let { if (it.length > 60) it.take(60).trim() else it }

    fun shares(title: String, theme: String): Boolean = words(theme).let { wanted -> wanted.isNotEmpty() && words(title).any { it in wanted } }

    /** « Tracer d'Overwatch », « Tracer from Overwatch » and « tracer » are the same one. */
    fun keyOf(name: String): String = plain(OF.find(name.trim())?.groupValues?.get(1) ?: name) { it.isLetterOrDigit() }.joinToString(" ")

    /** Who the pictures of a game show, from its text ([LadderCriteria]): key → name as written. */
    fun whoIn(subject: String): Map<String, String> {
        val who = LinkedHashMap<String, String>()
        for (name in LadderCriteria.people(subject).map { LadderCriteria.characterOf(it) }) keyOf(name).let { if (it.isNotEmpty() && it !in who) who[it] = name }
        return who
    }

    /** The game's text once the player said who is in its pictures: the first person described gets the name, or a new one. */
    fun withCharacter(subject: String, name: String): String {
        val (sentence, criteria) = LadderCriteria.split(subject)
        val people = LadderCriteria.people(subject).ifEmpty { listOf("") }.toMutableList()
        val (traits, own) = LadderCriteria.personParts(people[0])
        people[0] = LadderCriteria.personOf(traits, own, name)
        return LadderCriteria.withPlace(LadderCriteria.join(sentence, criteria, people), LadderCriteria.placeOf(subject))
    }

    // ------------------------------------------------------------------ what they say

    // By rank, D to S: {0} is the theme of the room. Written for this game; said as they are until the AI gives them the character's voice.
    private val LINES = listOf(
        listOf(
            "Ah, te voilà ! Je sors à peine du cadre, j'ai encore des fourmis dans les jambes.",
            "« {0} », c'est donc le nom de la salle ? Laisse-moi deux minutes pour m'y faire.",
            "Celui-là, c'est mon tout premier portrait ici. On voit que je ne savais pas où mettre les mains.",
            "Chut, le gardien dort. J'ai compté ses ronflements : quarante-deux.",
            "Tu tombes bien, quelqu'un a laissé la fenêtre ouverte et mon cadre penche.",
            "J'ai croisé une visiteuse tout à l'heure. Elle a cru que je faisais partie du mobilier.",
        ),
        listOf(
            "Regarde ce portrait-là : je suis presque de profil. C'est mon bon côté, enfin l'un des deux.",
            "J'ai fait le tour de la salle « {0} ». Il y a exactement onze pas d'un mur à l'autre.",
            "Tu as remarqué ? J'ai changé de pose pendant que tu regardais ailleurs.",
            "On m'a demandé un autographe ce matin. J'ai signé sur le mur, ne le dis à personne.",
            "J'échangerais bien ma place avec le tableau d'en face, il a la meilleure lumière.",
            "Le vernis me gratte un peu, mais ne le répète pas à la personne qui m'a encadré.",
        ),
        listOf(
            "Là, on commence à parler. Celui-ci, les visiteurs s'arrêtent devant, je les ai chronométrés.",
            "« {0} », ça me va plutôt bien, non ? Réponds oui, j'ai déjà choisi mon mur.",
            "Un visiteur m'a fait un signe hier. J'ai répondu. Il en parle encore.",
            "Si tu achètes la salle d'à côté, je veux être près de la porte. Je m'ennuie vite.",
            "J'ai essayé d'entrer dans le tableau voisin. On m'a dit de frapper avant.",
            "Tu reviens souvent ici. Je commence à reconnaître tes pas dans le couloir.",
        ),
        listOf(
            "Celui-ci, je l'ai gardé pour les grands jours. Aujourd'hui, ça compte.",
            "Toute la salle « {0} » tourne autour de ce portrait. Je ne dis pas ça pour me vanter. Enfin, si.",
            "Un collectionneur voulait m'acheter. Je lui ai tiré la langue dès qu'il a tourné le dos.",
            "Reste encore un peu, la nuit les autres portraits ne parlent que du temps qu'il fait.",
            "Je t'ai gardé la meilleure place, juste là, sur le banc. Il grince, mais on s'y fait.",
            "Si les voleurs reviennent, je crie. J'ai répété, ça résonne jusque dans la réserve.",
        ),
        listOf(
            "Voilà, c'est mon plus beau. Tu l'as cherché longtemps, je t'ai vu tourner en rond.",
            "Maintenant tu m'as vraiment vu sous tous les angles. À toi : c'est quoi, ton meilleur profil ?",
            "Quand on éteint dans la salle « {0} », c'est celui-ci qui brille encore un peu. J'ai vérifié.",
            "Ce portrait-là, promets-moi de ne jamais le vendre. Même très cher. Bon, demande-moi d'abord.",
            "Je pourrais aller dans n'importe quelle salle du musée. Je suis ici, et ce n'est pas un hasard.",
            "On devrait nous peindre ensemble, un jour. Tu tiendrais le cadre et moi la pose.",
        ),
    )

    /** The five lines (D to S) someone starts with in a room. */
    fun firstLines(theme: String, seed: Long): List<String> = ChessBoard.Luck(seed).let { luck -> LINES.map { it[luck.below(it.size)].replace("{0}", theme) } }

    fun line(text: String): String {
        val line = text.split(SPACES).filter { it.isNotEmpty() }.joinToString(" ").trim('«', '»', '"', '“', '”', ' ', '\u00A0')
        return if (line.length > LINE_LENGTH) line.take(LINE_LENGTH).trimEnd() + "…" else line
    }

    fun about(text: String): String = text.split(SPACES).filter { it.isNotEmpty() }.joinToString(" ").let { if (it.length > ABOUT_LENGTH) it.take(ABOUT_LENGTH).trimEnd() else it }

    /** Asks for the five lines in the character's own voice: the ideas are given, only the voice is the AI's. */
    fun linesQuestion(name: String, about: String, theme: String, ideas: List<String>): String =
        "Tu es dialoguiste de jeu vidéo. Un personnage est sorti de ses portraits et se promène dans le musée du joueur, dans la salle « " + theme + " ».\n" +
            "Personnage : " + name + ", adulte." + (if (about.isNotBlank()) "\nCe qu'on sait de lui ou d'elle : " + about.trim() else "") + "\n" +
            "Réécris chacune des cinq répliques avec sa voix, en français parlé, 22 mots au plus. Garde l'idée et son détail concret ; change la façon de le dire, et ajoute un détail propre à ce personnage " +
            "dans deux répliques au plus. Le personnage parle toujours au joueur, qu'il tutoie. Pas de devise, pas d'explication de ses sentiments, aucun geste entre parenthèses.\n" +
            ideas.mapIndexed { i, idea -> "${i + 1}. $idea" }.joinToString("\n") +
            "\nRéponds seulement avec le JSON, dans le même ordre : {\"lines\":[\"…\",\"…\",\"…\",\"…\",\"…\"]}"

    /** The five lines of an answer, or null. */
    fun parseLines(answer: String): List<String>? {
        val from = answer.indexOf('{')
        val to = answer.lastIndexOf('}')
        if (from < 0 || to <= from) return null
        return try {
            val list: JSONArray = JSONObject(answer.substring(from, to + 1)).optJSONArray("lines") ?: return null
            (0 until list.length()).map { (list.get(it) as? String)?.let(::line).orEmpty() }.takeIf { l -> l.size == 5 && l.all { it.isNotEmpty() } }
        } catch (e: JSONException) {
            null
        }
    }
}
