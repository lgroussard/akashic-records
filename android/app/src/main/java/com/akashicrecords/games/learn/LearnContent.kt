package com.akashicrecords.games.learn

import kotlin.random.Random

// ---- The games' content and their questions (pure: unit-tested in LearnContentTest) ----

/** A built-in cooking term (assets/learn/cuisine.tsv). [key] = its LearnCard ItemKey, never changed. */
data class CookingTerm(val key: String, val term: String, val definition: String, val category: String)

object CookingTerms {
    const val FILE = "learn/cuisine.tsv"
    val CATEGORIES = listOf(
        "technique", "ustensile", "ingrédient", "plat", "boisson", "cuisine du monde", "gastronomie",
        "plat libanais", "cuisine végétale",
    )

    /** The rows of the file: comments (#) and blank lines skipped; a row needs its four fields. */
    fun parse(lines: Sequence<String>): List<CookingTerm> = lines
        .filter { it.isNotBlank() && !it.startsWith("#") }
        .mapNotNull { line ->
            val f = line.split('\t')
            if (f.size < 4) null else CookingTerm(f[0].trim(), f[1].trim(), f[2].trim(), f[3].trim())
        }.toList()

    /** The user's recipes that use [term] (title, ingredients or instructions; accent-folded, whole words). */
    fun <R> inRecipes(term: CookingTerm, recipes: List<R>, text: (R) -> String): List<R> =
        recipes.filter { Fold.containsWord(text(it), term.term) }
}

/** A user recipe as the cooking game sees it. */
data class RecipeRef(val id: Int, val title: String, val text: String)

/** An observation of a work, as « Mes observations » sees it. */
data class ObservationItem(val key: String, val text: String, val workId: Int, val workTitle: String, val category: Int, val cover: String?, val date: String)

/** A work that can be offered as a choice. */
data class WorkRef(val id: Int, val title: String, val category: Int, val cover: String?)

/** A word of « Mots » ([key] = its CreatedAt). */
data class WordItem(val key: String, val word: String, val definition: String, val example: String?)

object LearnQuestions {
    /** The three ways to ask a word, in turn (by its number of right answers so far). */
    enum class WordKind { MEANING, WORD, RECALL }

    fun wordKind(reps: Int, wordsAvailable: Int): WordKind =
        if (wordsAvailable < 3) WordKind.RECALL else WordKind.values()[Math.floorMod(reps, 3)]

    fun word(w: WordItem, all: List<WordItem>, kind: WordKind, random: Random = Random.Default): LearnQuestion {
        val others = all.filter { it.key != w.key }
        return when (kind) {
            WordKind.MEANING -> {
                val decoys = Decoys.pick(w.definition, others.map { it.definition }, 2, random)
                LearnQuestion(LearnGame.MOTS, w.key, "Que veut dire « ${w.word} » ?", choices = (decoys + w.definition).shuffled(random),
                    answer = w.definition, reveal = reveal(w))
            }
            WordKind.WORD -> {
                val decoys = Decoys.pick(w.word, others.map { it.word }, 2, random)
                LearnQuestion(LearnGame.MOTS, w.key, "Quel mot pour :", body = w.definition, choices = (decoys + w.word).shuffled(random),
                    answer = w.word, reveal = reveal(w))
            }
            WordKind.RECALL -> LearnQuestion(LearnGame.MOTS, w.key, "« ${w.word} »", body = "Tu te souviens de ce qu'il veut dire ?",
                answer = w.definition, reveal = reveal(w))
        }.let { q -> if (q.choices.size < 2 && kind != WordKind.RECALL) word(w, all, WordKind.RECALL, random) else q }
    }

    private fun reveal(w: WordItem) = "${w.word} : ${w.definition}" + (w.example?.takeIf { it.isNotBlank() }?.let { "\nEx. : $it" } ?: "")

    /**
     * A cooking question: term → definition or definition → term (alternating with the reps), the decoys from the
     * same category first. [recipe]: the user's recipe that uses the term, shown with the answer.
     */
    fun cooking(t: CookingTerm, all: List<CookingTerm>, reps: Int, recipe: RecipeRef?, random: Random = Random.Default): LearnQuestion {
        val others = all.filter { it.key != t.key }
        val sameFirst = others.filter { it.category == t.category }.shuffled(random) + others.filter { it.category != t.category }.shuffled(random)
        val reveal = "${t.term} (${t.category}) : ${t.definition}"
        return if (Math.floorMod(reps, 2) == 0) {
            val decoys = Decoys.pick(t.definition, sameFirst.take(12).map { it.definition }, 2, random)
            LearnQuestion(LearnGame.CUISINE, t.key, "Que veut dire « ${t.term} » ?", choices = (decoys + t.definition).shuffled(random),
                answer = t.definition, reveal = reveal, linkTitle = recipe?.title, linkId = recipe?.id)
        } else {
            val decoys = Decoys.pick(t.term, sameFirst.take(12).map { it.term }, 2, random)
            LearnQuestion(LearnGame.CUISINE, t.key, "Quel terme pour :", body = t.definition, choices = (decoys + t.term).shuffled(random),
                answer = t.term, reveal = reveal, linkTitle = recipe?.title, linkId = recipe?.id)
        }
    }

    /** The observation's text with the work's title hidden (it would give the answer away). */
    fun maskTitle(text: String, title: String): String {
        // Folded letter by letter, so positions in the folded text are positions in the original.
        fun f(s: String) = String(CharArray(s.length) { i -> java.text.Normalizer.normalize(s[i].toString(), java.text.Normalizer.Form.NFD)[0].lowercaseChar() })
        val t = f(title.trim())
        if (t.length < 3) return text
        val folded = f(text)
        val out = StringBuilder()
        var from = 0
        var i = folded.indexOf(t)
        while (i >= 0) {
            out.append(text, from, i).append("…")
            from = i + t.length
            i = folded.indexOf(t, from)
        }
        return out.append(text, from, text.length).toString()
    }

    /** « De quelle œuvre parlais-tu ? »: the work and two others, of the same category when there are. */
    fun observation(o: ObservationItem, works: List<WorkRef>, random: Random = Random.Default): LearnQuestion? {
        val answer = WorkRef(o.workId, o.workTitle, o.category, o.cover)
        val decoys = Decoys.pickGrouped(answer, works.filter { it.id != o.workId }, 2, { it.title }, { it.category }, random)
        if (decoys.isEmpty()) return null
        val choices = (decoys + answer).shuffled(random)
        return LearnQuestion(
            LearnGame.OBSERVATIONS, o.key, "De quelle œuvre parlais-tu ?", body = maskTitle(o.text, o.workTitle),
            choices = choices.map { it.title }, answer = o.workTitle,
            reveal = "${o.workTitle} · ${o.date}", choiceImages = choices.map { it.cover },
        )
    }

    /** An observation is worth asking: long enough to recognise something in it. */
    const val MIN_OBSERVATION_CHARS = 40
}

/**
 * « Mot du dictionnaire »: uncommon but real words of the crossword's Wiktionnaire list, with a clean definition
 * (the same rules as the crossword's clues: no clue that refers elsewhere or carries codes, never one that contains
 * the word), and not among the everyday words of the hand-written list.
 */
object DictionaryCards {
    private val refersElsewhere = Regex("#|\\d{3,}|\\b(ces|cette|celui-ci|celle-ci|ceux-ci|cet|de ce|à ce|ce dernier|cette dernière|idem|voir)\\b", RegexOption.IGNORE_CASE)
    private val formOf = Regex("^(pluriel|féminin|masculin|participe|variante|forme|ancienne orthographe|relatif à|qui concerne)\\b", RegexOption.IGNORE_CASE)

    /** [word]: the list's key (capitals, no accents); [common]: the keys of the everyday list. */
    fun isGood(word: String, clue: String, common: Set<String>): Boolean {
        if (word.length < 6 || word in common) return false
        val c = clue.trim()
        if (c.length < 15 || c.length > 90) return false
        if (refersElsewhere.containsMatchIn(c) || formOf.containsMatchIn(c)) return false
        return !Fold.of(c).replace(" ", "").contains(Fold.of(word))
    }

    /** A few candidates at random among the good ones, leaving out [skip] (passed or kept before, folded words). */
    fun pick(words: Map<String, String>, common: Set<String>, skip: Set<String>, count: Int, random: Random = Random.Default): List<Pair<String, String>> =
        words.entries.asSequence().filter { (w, c) -> Fold.of(w) !in skip && isGood(w, c, common) }.map { it.key to it.value }
            .toList().shuffled(random).take(count)
}
