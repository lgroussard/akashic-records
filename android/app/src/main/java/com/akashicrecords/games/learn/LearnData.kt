package com.akashicrecords.games.learn

import android.content.Context
import com.akashicrecords.crossword.WordList
import com.akashicrecords.crossword.normalizeLetters
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.data.ConfigStore
import com.akashicrecords.data.LearnCard
import com.akashicrecords.data.LearnWord
import com.akashicrecords.data.Modules
import com.akashicrecords.data.upsertLearnCard
import com.akashicrecords.games.vers.VersPoem
import com.akashicrecords.games.vers.VersRound
import com.akashicrecords.journaux.nowIso
import com.akashicrecords.slot.ProfileSlot
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import java.time.LocalDate
import java.time.format.DateTimeFormatter
import java.util.Locale
import kotlin.random.Random

/** The learning games of the Jeux section: module key (Jeux.<key>), LearnCard game. Phone only, never in a slot. */
enum class LearnGameInfo(val moduleKey: String, val game: String, val label: String) {
    MOTS("Mots", LearnGame.MOTS, "Mots"),
    CUISINE("Cuisine", LearnGame.CUISINE, "Cuisine"),
    OBSERVATIONS("Observations", LearnGame.OBSERVATIONS, "Mes observations"),
    VERS("Vers", LearnGame.VERS, "Vers manquant");

    companion object {
        fun of(game: String) = values().firstOrNull { it.game == game }
    }
}

/** Reading the games' content and cards from the database, writing answers back (the Android side of the engine). */
object LearnData {
    fun today(): LocalDate = LocalDate.now()

    /** The learning games switched on on this phone (none in a profile slot: Modules.SLOT_OFF). */
    fun enabledGames(context: Context): List<LearnGameInfo> {
        if (ProfileSlot.active) return emptyList()
        val disabled = ConfigStore(context).disabledModules()
        return LearnGameInfo.values().filter { Modules.isEnabled(disabled, "Jeux", it.moduleKey) }
    }

    suspend fun cards(db: AkashicDatabase, game: String): Map<String, LearnCard> = withContext(Dispatchers.IO) {
        db.learnCardDao().forGame(game).associateBy { it.ItemKey }
    }

    /** Records an answer on the item's card (made on its first answer) and returns the new state. */
    suspend fun answer(db: AkashicDatabase, game: String, key: String, right: Boolean): LearnCard = withContext(Dispatchers.IO) {
        val card = db.learnCardDao().get(game, key)
        db.upsertLearnCard(LearnScheduler.review(card, game, key, right, today(), nowIso()))
    }

    // ---- Content ----

    suspend fun words(db: AkashicDatabase): List<WordItem> = withContext(Dispatchers.IO) {
        // A word still « à compléter » (no definition yet) is not asked.
        db.learnWordDao().getAll().filter { !WordParser.needsDefinition(it.Definition) }.map { WordItem(it.CreatedAt, it.Word, it.Definition, it.Example) }
    }

    @Volatile private var cooking: List<CookingTerm>? = null
    fun cooking(context: Context): List<CookingTerm> = cooking ?: runCatching {
        context.assets.open(CookingTerms.FILE).bufferedReader().useLines { CookingTerms.parse(it) }
    }.getOrDefault(emptyList()).also { cooking = it }

    suspend fun recipes(db: AkashicDatabase): List<RecipeRef> = withContext(Dispatchers.IO) {
        db.recipeDao().getAll().map { RecipeRef(it.Id, it.Title, listOf(it.Title, it.Ingredients, it.Instructions).joinToString("\n")) }
    }

    private val shown = DateTimeFormatter.ofPattern("d MMMM yyyy", Locale.FRENCH)
    fun dateOf(iso: String): String = runCatching { LocalDate.parse(iso.take(10)).format(shown) }.getOrDefault(iso.take(10))

    /** Observations about works (never a journal's), long enough, whose work is in use; and every work (decoys). */
    suspend fun observations(db: AkashicDatabase): Pair<List<ObservationItem>, List<WorkRef>> = withContext(Dispatchers.IO) {
        val works = db.artworkDao().getAll()
        val byId = works.associateBy { it.Id }
        val items = works.flatMap { w -> db.observationDao().forOwner("Artwork", w.Id) }
            .filter { it.Content.trim().length >= LearnQuestions.MIN_OBSERVATION_CHARS }
            .mapNotNull { o ->
                val w = byId[o.OwnerId] ?: return@mapNotNull null
                ObservationItem(o.CreatedAt, o.Content.trim(), w.Id, w.Title, w.Category, w.CoverImagePath, dateOf(o.CreatedAt))
            }
            .distinctBy { it.key }
        items to works.map { WorkRef(it.Id, it.Title, it.Category, it.CoverImagePath) }
    }

    suspend fun poems(db: AkashicDatabase): List<VersPoem> = withContext(Dispatchers.IO) {
        db.poemDao().getAll().map { VersPoem(it.Id, it.Title, it.Text, it.CreatedAt) }
    }

    // ---- Words ----

    /** [n] CreatedAt stamps for words added at once, each different (a fast loop could repeat the clock). */
    fun stamps(n: Int): List<String> {
        val base = java.time.LocalDateTime.now()
        val f = DateTimeFormatter.ofPattern("yyyy-MM-dd'T'HH:mm:ss.SSSSSSS")
        return List(n) { base.plusNanos(it * 1000L).format(f) }
    }

    suspend fun addWord(db: AkashicDatabase, word: String, definition: String, example: String?, source: String?, createdAt: String = nowIso()): LearnWord =
        withContext(Dispatchers.IO) {
            val w = LearnWord(Word = word.trim(), Definition = definition.trim(), Example = example?.trim()?.ifBlank { null },
                Source = source?.trim()?.ifBlank { null }, CreatedAt = createdAt, UpdatedAt = nowIso())
            w.copy(Id = db.learnWordDao().add(w).toInt())
        }

    suspend fun saveWord(db: AkashicDatabase, w: LearnWord) = withContext(Dispatchers.IO) { db.learnWordDao().update(w.copy(UpdatedAt = nowIso())) }

    // ---- Dictionary (the crossword's word lists) ----

    @Volatile private var common: Set<String>? = null
    /** The keys of the hand-written everyday list (fr.tsv): the dictionary cards leave them out. */
    fun commonWords(context: Context): Set<String> = common ?: runCatching {
        context.assets.open("crossword/fr.tsv").bufferedReader().useLines { lines ->
            lines.filter { it.isNotBlank() && !it.startsWith("#") }.map { normalizeLetters(it.substringBefore('\t').trim()) }.toSet()
        }
    }.getOrDefault(emptySet()).also { common = it }

    /** The dictionary's definition of [word] (as read in a book): itself, else without a plural or feminine ending. */
    fun define(context: Context, word: String): String? {
        val list = WordList.load(context)
        val key = normalizeLetters(word.trim())
        val tries = listOfNotNull(key, key.removeSuffix("S").takeIf { key.endsWith("S") }, key.removeSuffix("X").takeIf { key.endsWith("X") },
            key.removeSuffix("ES").takeIf { key.endsWith("ES") }, key.removeSuffix("E").takeIf { key.endsWith("E") })
        return tries.firstNotNullOfOrNull { list[it] }
    }

    private fun prefs(context: Context) = context.applicationContext.getSharedPreferences("akashic_learn", Context.MODE_PRIVATE)
    fun skippedDictionary(context: Context): Set<String> = prefs(context).getStringSet("dictSkip", null)?.toSet() ?: emptySet()
    fun skipDictionary(context: Context, word: String) {
        prefs(context).edit().putStringSet("dictSkip", skippedDictionary(context) + Fold.of(word)).apply()
    }

    fun dictionaryCard(context: Context, have: List<WordItem>, random: Random = Random.Default): Pair<String, String>? {
        val skip = skippedDictionary(context) + have.map { Fold.of(it.word) }
        return DictionaryCards.pick(WordList.load(context), commonWords(context), skip, 1, random).firstOrNull()
    }

    /** Below this many words left for today, « Mots » offers dictionary words now and then. */
    const val LOW_WORDS = 20

    // ---- One question for a game (the screens and the « Défi » widget) ----

    /**
     * The next question of [game], or null when there is nothing to ask ([extra]: keep going past the day's work
     * when there is anything at all). [recent]: keys asked just before (not asked again at once).
     */
    suspend fun nextQuestion(
        context: Context, db: AkashicDatabase, game: String, recent: List<String> = emptyList(),
        random: Random = Random.Default,
    ): LearnQuestion? {
        val cards = cards(db, game)
        val today = today()
        val config = ConfigStore(context)
        val newPerDay = config.learnNewPerDay(game)
        val repeatCorrect = config.learnRepeatCorrect(game)
        return when (game) {
            LearnGame.MOTS -> {
                val words = words(db)
                val p = LearnPicker.next(words.map { it.key }, cards, today, recent, newPerDay, repeatCorrect, random) ?: return null
                val w = words.first { it.key == p.key }
                LearnQuestions.word(w, words, LearnQuestions.wordKind(cards[w.key]?.Reps ?: 0, words.size), random)
            }
            LearnGame.CUISINE -> {
                val terms = cooking(context)
                val p = LearnPicker.next(terms.map { it.key }, cards, today, recent, newPerDay, repeatCorrect, random) ?: return null
                val t = terms.first { it.key == p.key }
                val recipes = recipes(db)
                val r = CookingTerms.inRecipes(t, recipes) { it.text }.firstOrNull()
                LearnQuestions.cooking(t, terms, cards[t.key]?.Reps ?: 0, r, random)
            }
            LearnGame.OBSERVATIONS -> {
                val (items, works) = observations(db)
                val p = LearnPicker.next(items.map { it.key }, cards, today, recent, newPerDay, repeatCorrect, random) ?: return null
                LearnQuestions.observation(items.first { it.key == p.key }, works, random)
            }
            LearnGame.VERS -> {
                val poems = poems(db).filter { it.key.isNotBlank() }
                if (!VersRound.canPlay(poems)) return null
                val eligible = VersRound.eligible(poems)
                val p = LearnPicker.next(eligible.map { it.key }, cards, today, recent, newPerDay, repeatCorrect, random) ?: return null
                val poem = eligible.first { it.key == p.key }
                val q = VersRound(random).question(poem, poems)
                // The widget's form: the line before (or after) as a clue, the three lines to choose from.
                val before = q.lines.subList(0, q.hidden).lastOrNull { it.isNotBlank() }
                val after = q.lines.drop(q.hidden + 1).firstOrNull { it.isNotBlank() }
                val clue = before?.let { "${it.trim()}\n……" } ?: after?.let { "……\n${it.trim()}" } ?: "……"
                LearnQuestion(LearnGame.VERS, poem.key, "« ${poem.title.ifBlank { "Sans titre" }} » : quel vers manque ?", body = clue,
                    choices = q.choices, answer = q.answer, reveal = poem.title.ifBlank { "Sans titre" })
            }
            else -> null
        }
    }

    /** Has [game] anything to ask at all (enough content)? */
    suspend fun hasContent(context: Context, db: AkashicDatabase, game: String): Boolean = when (game) {
        LearnGame.MOTS -> words(db).isNotEmpty()
        LearnGame.CUISINE -> cooking(context).size >= 3
        LearnGame.OBSERVATIONS -> observations(db).let { (items, works) -> items.isNotEmpty() && works.size >= 2 }
        LearnGame.VERS -> VersRound.canPlay(poems(db))
        else -> false
    }

    // ---- « Vers manquant »: its old miss counts (phone prefs, by poem id) moved onto LearnCard once ----

    suspend fun migrateVers(context: Context, db: AkashicDatabase) = withContext(Dispatchers.IO) {
        val prefs = context.applicationContext.getSharedPreferences("akashic_vers", Context.MODE_PRIVATE)
        val raw = prefs.getString("Misses", null) ?: return@withContext
        val misses = VersRound.parseMisses(raw)
        val poems = db.poemDao().getAll().associateBy { it.Id }
        val now = nowIso()
        for ((id, n) in misses) {
            val key = poems[id]?.CreatedAt ?: continue
            if (db.learnCardDao().get(LearnGame.VERS, key) != null) continue
            // Missed before: due today, with its lapses, a little less easy.
            db.upsertLearnCard(LearnCard(Game = LearnGame.VERS, ItemKey = key, Due = LearnScheduler.day(today()), Lapses = n,
                Ease = (LearnScheduler.START_EASE - 0.2 * n).coerceAtLeast(LearnScheduler.MIN_EASE), UpdatedAt = now))
        }
        prefs.edit().remove("Misses").apply()
    }
}
