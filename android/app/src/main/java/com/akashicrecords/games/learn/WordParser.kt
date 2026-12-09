package com.akashicrecords.games.learn

// ---- « Mots » → Importer: the rules that turn pasted text (Samsung Notes, a .txt) into words and definitions ----
//
// All the rules are here, and only here (unit-tested in WordParserTest, many formats). Tolerated:
//   mot : définition        mot - définition        mot — définition (or –)        mot = définition
//   mot<TAB>définition      « mot » alone on a line, its definition on the next line(s)
// Blank lines separate entries; bullets (•, -, *, ▪…) and numbering (1. 2) a) …) are trimmed; a line starting with
// « Ex : » / « Exemple : » is the entry's example; a line without separator that follows an entry continues its
// definition when it starts in lower case. Tab-separated lines: word, definition, optional example.
// Samsung Notes (the user's notes): only the « Mots: » section is read when there is one (to the next « Xxx: »
// header), one word per line, and lines without separator are read by their shape (see [WordParser.shape]):
//   « Grigner, plisser » · « Sempervirent adj. … » · « Hyalin/diaphane » · « Gokotta suédois » (à compléter) ·
//   « Beylisme. Il avait le beylisme… » (example, à compléter) · « Callipyge » alone (à compléter: the dictionary's
//   definition is offered) · « Hypnagogie état sommeil/eveil » (first word = word, à vérifier).
// Anything else (a sentence: « Ces eaux sont turbides ») is listed as « non reconnu » in the preview, never dropped.

enum class WordSeparator(val label: String, val shown: String) {
    TAB("Tabulation", "⇥"),
    COLON("Deux-points", ":"),
    DASH("Tiret", "-"),
    LONG_DASH("Tiret long", "—"),
    EQUALS("Égal", "="),
}

/** [check]: what the preview flags on it ([WordParser.CHECK_GUESS], [WordParser.CHECK_MISSING], [WordParser.CHECK_DICTIONARY]). */
data class ParsedWord(val word: String, val definition: String, val example: String? = null, val check: String? = null)

data class WordParse(
    val entries: List<ParsedWord>,
    /** Only the « Mots: » section of the text was read (a Samsung Notes note with several sections). */
    val section: Boolean = false,
    /** Lines (trimmed) that made no entry. */
    val unparsed: List<String>,
    /** Separators used as the first separator of several lines: the preview offers the choice. Empty = clear. */
    val ambiguous: List<WordSeparator>,
    /** The separator applied first ([parse]'s choice, or the most used one). */
    val separator: WordSeparator?,
)

object WordParser {
    /** A word (or short expression) is at most this long: a longer left side is a sentence, not a word. */
    const val MAX_WORD_CHARS = 40
    const val MAX_WORD_WORDS = 5

    private val bullet = Regex("^\\s*(?:[•·▪▫◦‣►▶➤✓✔☐☑\\-*+–—]\\s+|(?:\\d{1,3}|[a-zA-Z])[.)]\\s+|\\d{1,3}\\s*[-–—]\\s+)")
    private val example = Regex("^(?:ex(?:emple)?s?\\s*[.:]|e\\.g\\.)\\s*", RegexOption.IGNORE_CASE)

    /** Where [sep] splits [line]: (start, end) of the separator, or null. */
    internal fun find(line: String, sep: WordSeparator): IntRange? = when (sep) {
        WordSeparator.TAB -> line.indexOf('\t').takeIf { it > 0 }?.let { it..it }
        // « : » but never inside a time (10:30) or a URL (http://).
        WordSeparator.COLON -> Regex("(?<!\\d)\\s*:(?!//)(?!\\d)\\s*").find(line)?.range?.takeIf { it.first > 0 }
        // A hyphen with a space after it (« mot - déf », « mot- déf »): never the one inside « arc-en-ciel ».
        WordSeparator.DASH -> Regex("\\s*-\\s+|\\s+-\\s*").find(line)?.range?.takeIf { it.first > 0 }
        WordSeparator.LONG_DASH -> Regex("\\s*[—–]\\s*").find(line)?.range?.takeIf { it.first > 0 }
        WordSeparator.EQUALS -> Regex("\\s*=\\s*").find(line)?.range?.takeIf { it.first > 0 }
    }

    /** The separator that comes first in [line], among those that give a word-sized left side. */
    internal fun firstSeparator(line: String): WordSeparator? =
        WordSeparator.values().mapNotNull { s -> find(line, s)?.let { r -> s to r } }
            .filter { (_, r) -> isWord(line.substring(0, r.first)) }
            .minByOrNull { it.second.first }?.first

    fun cleanLine(raw: String): String = raw.replace(Regex("[\u00A0\u202F]"), " ").replace(bullet, "").trim()

    /** « mot », "mot", **mot** → mot; a trailing « , » or « . » goes. */
    fun cleanWord(s: String): String = s.trim()
        .trim('*', '_', '«', '»', '"', '“', '”', '\'', ' ', ' ', ' ')
        .trimEnd(',', '.', ';')
        .trim()

    fun cleanDefinition(s: String): String = s.trim().trim('*', '_').trim().replace(Regex("\\s+"), " ")

    fun isWord(s: String): Boolean {
        val w = cleanWord(s)
        if (w.isEmpty() || w.length > MAX_WORD_CHARS) return false
        if (w.split(' ').count { it.isNotBlank() } > MAX_WORD_WORDS) return false
        return w.any { it.isLetter() }
    }

    private fun split(line: String, sep: WordSeparator): ParsedWord? {
        val r = find(line, sep) ?: return null
        val word = line.substring(0, r.first)
        var def = line.substring(r.last + 1)
        var ex: String? = null
        // Tab-separated: word, definition, then an optional example.
        if (sep == WordSeparator.TAB && def.contains('\t')) {
            ex = cleanDefinition(def.substringAfter('\t').replace('\t', ' ')).ifEmpty { null }
            def = def.substringBefore('\t')
        }
        if (!isWord(word) || cleanDefinition(def).isEmpty()) return null
        return ParsedWord(cleanWord(word), cleanDefinition(def), ex)
    }

    // ---- Shapes of a line without a separator (Samsung Notes lists, written fast) ----

    const val CHECK_GUESS = "à vérifier"
    const val CHECK_MISSING = "à compléter"
    const val CHECK_DICTIONARY = "définition du dictionnaire"

    private const val W = "\\p{L}[\\p{L}'’-]*"
    private val pos = Regex("^($W)\\s+(adj|adv|n|nom|nm|nf|n\\.\\s?m|n\\.\\s?f|v|vb|vt|vi|v\\.\\s?t|v\\.\\s?i|loc|expr|prép|prep|interj)\\.?\\s+(.+)$", RegexOption.IGNORE_CASE)
    private val synonym = Regex("^($W)\\s*/\\s*(\\p{L}[\\p{L}'’ -]*)$")
    private val comma = Regex("^($W)\\s*,\\s*(.+)$")
    private val period = Regex("^($W)\\.\\s+(.+)$")
    private val languages = setOf("anglais", "allemand", "suédois", "norvégien", "danois", "finnois", "islandais", "néerlandais", "italien",
        "espagnol", "portugais", "latin", "grec", "arabe", "hébreu", "turc", "persan", "russe", "polonais", "japonais", "chinois", "coréen",
        "hindi", "sanskrit", "gallois", "irlandais", "écossais", "breton", "occitan", "basque", "catalan", "yiddish", "swahili")
    private val language = Regex("^($W)\\s+\\(?(\\p{L}+)\\)?$")
    private val single = Regex("^$W$")
    /** Words a sentence starts with, never a word to learn followed by its definition. */
    private val stopwords = setOf("le", "la", "les", "l", "un", "une", "des", "du", "de", "d", "ce", "ces", "cet", "cette", "mon", "ma", "mes",
        "ton", "ta", "tes", "son", "sa", "ses", "notre", "nos", "votre", "vos", "leur", "leurs", "je", "j", "tu", "il", "elle", "on", "nous",
        "vous", "ils", "elles", "et", "ou", "mais", "donc", "car", "si", "quand", "comme", "qui", "que", "qu", "dans", "en", "au", "aux",
        "sur", "sous", "avec", "pour", "par", "voici", "voilà", "c", "ça", "cela", "y", "à", "a", "est", "sont")
    /** A section header of a note (« Poèmes: », « ✒️ Poésie: »): a short label and a colon, nothing after. */
    private val header = Regex("^[^\\p{L}]*\\p{L}[\\p{L} '’-]{0,30}?\\s*:\\s*$")
    private val motsHeader = Regex("^[^\\p{L}]*mots\\s*:\\s*$", RegexOption.IGNORE_CASE)

    fun isHeader(line: String) = header.matches(line.trim())

    /** A line without separator, read by its shape; null = not understood (listed as « non reconnu »). */
    internal fun shape(line: String): ParsedWord? {
        val l = line.trim()
        pos.find(l)?.let { m ->
            val p = m.groupValues[2].lowercase().replace(" ", "")
            return ParsedWord(cleanWord(m.groupValues[1]), "($p.) " + cleanDefinition(m.groupValues[3]))
        }
        synonym.find(l)?.let { m -> return ParsedWord(cleanWord(m.groupValues[1]), cleanDefinition(m.groupValues[2])) }
        comma.find(l)?.let { m -> return ParsedWord(cleanWord(m.groupValues[1]), cleanDefinition(m.groupValues[2]).replaceFirstChar { it.uppercase() }) }
        period.find(l)?.let { m ->
            val w = cleanWord(m.groupValues[1])
            val rest = cleanDefinition(m.groupValues[2])
            // « Beylisme. Il avait le beylisme de… »: the rest uses the word, it is an example.
            return if (Fold.of(rest).contains(Fold.of(w))) ParsedWord(w, "", rest, CHECK_MISSING) else ParsedWord(w, rest)
        }
        language.find(l)?.let { m ->
            val lang = m.groupValues[2].lowercase()
            if (lang in languages) return ParsedWord(cleanWord(m.groupValues[1]), "($lang)", null, CHECK_MISSING)
        }
        if (single.matches(l)) return if (isHeader(l)) null else ParsedWord(cleanWord(l), "", null, CHECK_MISSING)
        // « Hypnagogie état sommeil/eveil »: the first word, the rest as its definition, to check.
        val words = l.split(Regex("\\s+"))
        val first = cleanWord(words[0])
        if (words.size in 2..14 && single.matches(first) && first.length >= 3 && Fold.of(first).trim('\'', '’') !in stopwords &&
            !Regex("^\\p{L}+['’]").containsMatchIn(first) && !l.endsWith('.') && WordSeparator.values().none { find(l, it) != null }
        ) return ParsedWord(first, cleanDefinition(l.substring(words[0].length)), null, CHECK_GUESS)
        return null
    }

    /** Only a definition in brackets (« (suédois) »), or nothing: the word cannot be asked yet. */
    fun needsDefinition(definition: String): Boolean = definition.replace(Regex("\\([^)]*\\)"), "").count { it.isLetter() } < 2

    /** The lines of the « Mots: » section (to the next header), or null when the text has none. */
    internal fun motsSection(lines: List<String>): List<String>? {
        val start = lines.indexOfFirst { motsHeader.matches(it.trim()) }
        if (start < 0) return null
        val rest = lines.drop(start + 1)
        val end = rest.indexOfFirst { it.isNotBlank() && isHeader(it) }
        return if (end < 0) rest else rest.take(end)
    }

    /** Splits a line with [chosen] first, else with the separator that comes first in it. */
    private fun splitLine(line: String, chosen: WordSeparator?): ParsedWord? {
        chosen?.let { s -> split(line, s)?.let { return it } }
        val first = firstSeparator(line) ?: return null
        return split(line, first)
    }

    /** The separators used first on lines, most used first. Two or more used on ≥ 2 lines each = ambiguous. */
    private fun survey(lines: List<String>): List<Pair<WordSeparator, Int>> =
        lines.mapNotNull { firstSeparator(it) }.groupingBy { it }.eachCount().entries
            .sortedByDescending { it.value }.map { it.key to it.value }

    fun parse(text: String, chosen: WordSeparator? = null): WordParse {
        val all = text.replace("\r\n", "\n").replace('\r', '\n').split('\n').map(::cleanLine)
        // A note with sections: only « Mots: » is read, one word per line (no definition on the lines below).
        val section = motsSection(all)
        val lines = section ?: all
        val counts = survey(lines.filter { it.isNotBlank() && !example.containsMatchIn(it) })
        val ambiguous = counts.filter { it.second >= 2 }.map { it.first }.takeIf { it.size >= 2 }.orEmpty()
        val sep = chosen ?: counts.firstOrNull()?.first

        // Blocks: runs of non-blank lines.
        val blocks = ArrayList<List<String>>()
        var current = ArrayList<String>()
        for (l in lines) {
            if (l.isBlank()) { if (current.isNotEmpty()) { blocks += current; current = ArrayList() } }
            else current += l.trim()
        }
        if (current.isNotEmpty()) blocks += current

        val entries = ArrayList<ParsedWord>()
        val unparsed = ArrayList<String>()
        for (block in blocks) {
            var last: ParsedWord? = null
            // The block began with « mot » alone: every line under it is its definition (a « : » in it included).
            var headed = false
            fun flush() { last?.let { entries += it }; last = null }
            block.forEachIndexed { i, line ->
                val ex = example.find(line)
                if (ex != null) {
                    val prev = last
                    val e = cleanDefinition(line.substring(ex.range.last + 1))
                    if (prev != null && e.isNotEmpty()) last = prev.copy(example = listOfNotNull(prev.example, e).joinToString(" "))
                    else unparsed += line
                    return@forEachIndexed
                }
                val split = if (headed) null else splitLine(line, sep)
                // A line under an entry continues its definition when it starts in lower case (or a note's list,
                // one word per line: never).
                val continues = last != null && section == null && (headed || !line.first().isUpperCase())
                when {
                    split != null -> { flush(); last = split }
                    // « mot » alone on the first line of a block, the definition below (not in a « Mots: » list).
                    section == null && i == 0 && block.size > 1 && isWord(line) && !line.trimEnd().endsWith('.') && !isHeader(line) &&
                        splitLine(block[1], sep) == null && !single.matches(block[1].trim()) -> {
                        flush(); last = ParsedWord(cleanWord(line), ""); headed = true
                    }
                    continues -> {
                        val prev = last!!
                        last = prev.copy(definition = cleanDefinition(listOf(prev.definition, line).filter { it.isNotBlank() }.joinToString(" ")))
                    }
                    else -> {
                        val s = shape(line)
                        if (s != null) { flush(); last = s } else unparsed += line
                    }
                }
            }
            flush()
        }
        // A word with nothing but brackets for a definition is kept, flagged « à compléter ».
        val ok = entries.map { e -> if (e.check == null && needsDefinition(e.definition)) e.copy(check = CHECK_MISSING) else e }
        return WordParse(ok, section != null, unparsed, ambiguous, sep)
    }

    /** Entries of the same word (folded) come together: the first kept, the other definitions added to it. */
    fun mergeDuplicates(entries: List<ParsedWord>): List<ParsedWord> {
        val byKey = LinkedHashMap<String, ParsedWord>()
        for (e in entries) {
            val k = Fold.of(e.word)
            val prev = byKey[k]
            byKey[k] = if (prev == null) e else merge(prev, e.definition, e.example)
        }
        return byKey.values.toList()
    }

    /** [into] with [definition] added (« ; ») when it says something new; same for the example. */
    fun merge(into: ParsedWord, definition: String, example: String?): ParsedWord {
        val d = if (Fold.of(into.definition).contains(Fold.of(definition))) into.definition else "${into.definition} ; $definition"
        val ex = when {
            example.isNullOrBlank() -> into.example
            into.example.isNullOrBlank() -> example
            Fold.of(into.example).contains(Fold.of(example)) -> into.example
            else -> "${into.example} ${example}"
        }
        return into.copy(definition = d, example = ex)
    }
}
