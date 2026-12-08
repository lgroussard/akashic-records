package com.akashicrecords.reading

/**
 * Books scanned and converted automatically (the Internet Archive's epubs): one file per printed page ("page_12.html"),
 * each a single paragraph of OCR text that starts with the page's running header and number ("LA SCIENCE DU CONCRET 43",
 * "42 LA PENSÉE SAUVAGE"), ends with its footnotes glued on ("… signification *. … * En poursuivant …"), and cuts words
 * across pages ("con" | "tingence"). Shown as they are, such a book is 400 one-page chapters with the headers in the text.
 *
 * [build] rejoins them: headers and page numbers dropped, a word cut at a page end joined back when the whole word occurs
 * elsewhere in the book, footnotes set apart after the sentence they belong to, and the pages grouped into the book's own
 * chapters (the running header of the right-hand pages names them). Nothing is guessed beyond that: the OCR text stays
 * as it is. Pure text work, tested in ScanBookTest.
 */
object ScanBook {
    class Part(val title: String, val html: String)

    private val pageFile = Regex("""(^|/)page_\d+\.x?html?$""", RegexOption.IGNORE_CASE)

    fun isPageFile(path: String) = pageFile.containsMatchIn(path)

    /** True when the reading order is mostly page_N files: a page-per-file scan conversion. */
    fun looksScanned(chapters: List<String>): Boolean {
        val pages = chapters.count(::isPageFile)
        return pages >= 20 && pages >= chapters.size * 0.8
    }

    /** Plain text of a page file: tags dropped, entities decoded, whitespace collapsed. */
    fun textOf(html: String): String {
        val body = Regex("<body[^>]*>(.*)</body>", setOf(RegexOption.DOT_MATCHES_ALL, RegexOption.IGNORE_CASE)).find(html)?.groupValues?.get(1) ?: html
        return decode(body.replace(Regex("<[^>]+>"), " ")).replace(Regex("\\s+"), " ").trim()
    }

    /** The book's chapters, from the text of its pages in reading order. Empty when there is nothing to read. */
    fun build(pageTexts: List<String>): List<Part> {
        val pages = pageTexts.map { t -> t.split(' ').filter { it.isNotEmpty() } }.filter { it.isNotEmpty() && it.joinToString("").length >= 3 }
        if (pages.isEmpty()) return emptyList()

        val bookHeader = learnBookHeader(pages)
        val known = pages.mapNotNull { t -> rightHeader(t, null)?.second?.let(::key) }.groupingBy { it }.eachCount().filterValues { it >= 2 }.keys
        val read = pages.map { stripHeader(it, bookHeader, known) }
        val split = read.map { splitNote(it.tokens.joinToString(" ")) }
        val mains = split.map { it.first }.toMutableList()
        val notes = split.map { it.second }
        joinCutWords(mains)

        // Chapters: the right-hand pages' running header, when it names at least two pages (an OCR slip names one).
        val counts = read.mapNotNull { it.title?.let(::key) }.groupingBy { it }.eachCount()
        val starts = ArrayList<Pair<Int, String>>() // first page index, title
        var currentKey = ""
        for ((i, r) in read.withIndex()) {
            val title = r.title ?: continue
            val k = key(title)
            if ((counts[k] ?: 0) < 2 || k == currentKey) continue
            currentKey = k
            // A chapter's opening page carries no running header (and a left-hand page may sit between it and the first
            // right-hand header): from there on, the pages belong to this chapter.
            var j = i - 1
            while (j >= 0 && i - j <= 2 && read[j].hadHeader && read[j].title == null) j--
            val previous = starts.lastOrNull()?.first ?: -1
            val first = if (j > previous && j >= 0 && !read[j].hadHeader) j else i
            starts += first to pretty(title)
        }
        val ranges = if (starts.isEmpty()) {
            mains.indices.chunked(20).map { c -> c.first()..c.last() to "Pages ${c.first() + 1} à ${c.last() + 1}" }
        } else {
            val list = ArrayList<Pair<IntRange, String>>()
            if (starts[0].first > 0) list += (0 until starts[0].first) to "Début"
            for ((n, s) in starts.withIndex()) list += (s.first until (starts.getOrNull(n + 1)?.first ?: mains.size)) to s.second
            list
        }
        return ranges.filter { !it.first.isEmpty() }.map { (range, title) -> Part(title, render(title, range.map { mains[it] to notes[it] })) }
    }

    // ---- headers

    private class Read(val tokens: List<String>, val title: String?, val hadHeader: Boolean)

    // A page number as printed (« 43 », « 334. »), and as the OCR sometimes reads it (« II » for 11, « IO7 »).
    private fun isNumber(t: String) = Regex("""^\d{1,4}[.,]?$""").matches(t)
    private fun looksLikeNumber(t: String) = isNumber(t) || Regex("""^[\dIlOoSZ]{1,4}[.,]?$""").matches(t)
    private fun noLower(t: String) = t.none(Char::isLowerCase)
    private fun hasLetter(t: String) = t.any(Char::isLetter)
    private fun key(s: String) = s.filter(Char::isLetter).uppercase()

    // The left-hand pages' header (the book's title), learnt as the most frequent run of capitals after a page number.
    private fun learnBookHeader(pages: List<List<String>>): List<String> {
        val runs = pages.mapNotNull { tokens ->
            if (!isNumber(tokens[0])) return@mapNotNull null
            val run = tokens.drop(1).dropWhile { it == "|" }.takeWhile { noLower(it) && hasLetter(it) }.take(6)
            run.takeIf { it.isNotEmpty() }?.joinToString(" ")
        }
        val best = runs.groupingBy { it }.eachCount().maxByOrNull { it.value } ?: return emptyList()
        return if (best.value >= 3) best.key.split(' ') else emptyList()
    }

    // Right-hand page: the chapter's title in capitals, then the number. `known`: titles read with a clean number, which
    // alone may be followed by an OCR-damaged one (else « CHAPITRE II » opening a chapter would read as a header).
    private fun rightHeader(tokens: List<String>, known: Set<String>?): Pair<Int, String>? {
        for (k in 1..minOf(8, tokens.size - 1)) {
            val clean = isNumber(tokens[k])
            if (!clean && (known == null || !looksLikeNumber(tokens[k]))) continue
            val head = tokens.subList(0, k)
            if (!head.all(::noLower) || !head.any(::hasLetter)) return null
            val title = head.filter { it != "|" }.joinToString(" ")
            if (key(title).length < 3) return null
            if (!clean && key(title) !in known!!) continue
            return k to title
        }
        return null
    }

    private fun stripHeader(tokens: List<String>, bookHeader: List<String>, known: Set<String>): Read {
        // Left-hand page: the book's title within its first tokens, after the number or what the OCR made of it.
        if (bookHeader.isNotEmpty()) {
            val want = bookHeader.map(::key)
            for (s in 0..minOf(3, tokens.size - bookHeader.size)) {
                val run = tokens.subList(s, s + bookHeader.size)
                if (run.map(::key) != want || !run.all(::noLower)) continue
                if (tokens.subList(0, s).any { it.length > 4 }) break
                return Read(tokens.drop(s + bookHeader.size), null, true)
            }
        }
        rightHeader(tokens, known)?.let { (k, title) -> return Read(tokens.drop(k + 1), title, true) }
        return Read(tokens, null, false)
    }

    private fun pretty(title: String): String {
        val lower = title.lowercase()
        return lower.replaceFirstChar { it.uppercase() }
    }

    // ---- footnotes: the first « * » followed by a capital, after a call (« … mot *. ») earlier on the page.

    private val noteStart = Regex("""\*\s*(?=\p{Lu})""")

    private fun splitNote(text: String): Pair<String, String> {
        val call = text.indexOf('*')
        if (call < 0) return text to ""
        val start = noteStart.find(text, call + 1)?.range?.first ?: return text to ""
        return text.substring(0, start).trim() to text.substring(start).trim()
    }

    // ---- words cut across pages

    private val letters = Regex("""^[\p{L}]+$""")

    private fun core(t: String) = t.trim { !it.isLetter() }.lowercase()

    private fun joinCutWords(mains: MutableList<String>) {
        val words = mains.flatMap { it.split(' ') }.map(::core).filter { it.length >= 4 }.toHashSet()
        for (i in 1 until mains.size) {
            val prev = mains[i - 1]
            val cur = mains[i]
            if (prev.isEmpty() || cur.isEmpty()) continue
            val last = prev.substringAfterLast(' ')
            val first = cur.substringBefore(' ')
            if (!first.first().isLowerCase()) continue
            val joined = when {
                last.endsWith('-') && last.length > 1 && letters.matches(last.dropLast(1)) -> last.dropLast(1) + first
                letters.matches(last) && core(last + first) in words -> last + first
                else -> continue
            }
            mains[i - 1] = (prev.dropLast(last.length) + joined).trim()
            mains[i] = cur.drop(first.length).trim()
        }
    }

    // ---- html

    private val sentenceEnd = Regex("""[.!?»…:)]$""")

    private fun render(title: String, pages: List<Pair<String, String>>): String {
        val sb = StringBuilder()
        sb.append("<!DOCTYPE html><html lang=\"fr\"><head><meta charset=\"utf-8\"/><title>").append(escape(title)).append("</title>")
        sb.append("<style>p{text-indent:1.2em;margin:0 0 .5em}aside.scan-note{font-size:.82em;opacity:.75;margin:.2em 0 .9em;padding-left:.7em;border-left:2px solid currentColor}</style>")
        sb.append("</head><body>")
        val paragraph = StringBuilder()
        val waiting = ArrayList<String>()
        fun close() {
            if (paragraph.isNotEmpty()) sb.append("<p>").append(escape(paragraph.toString())).append("</p>")
            paragraph.clear()
            for (n in waiting) sb.append("<aside class=\"scan-note\">").append(escape(n)).append("</aside>")
            waiting.clear()
        }
        for ((index, page) in pages.withIndex()) {
            var (main, note) = page
            // The chapter's own heading on its opening page (« CHAPITRE PREMIER LA SCIENCE DU CONCRET »): a title.
            if (index == 0 && main.startsWith("CHAPITRE ")) {
                val words = main.split(' ')
                val heading = words.takeWhile(::noLower).take(14)
                if (heading.size in 2 until words.size) {
                    sb.append("<h2>").append(escape(heading.joinToString(" "))).append("</h2>")
                    main = words.drop(heading.size).joinToString(" ")
                }
            }
            if (main.isNotEmpty()) {
                if (paragraph.isNotEmpty()) paragraph.append(' ')
                paragraph.append(main)
            }
            if (note.isNotEmpty()) waiting += note
            // A page that ends on a full stop closes its paragraph (the scan lost the real ones); its notes follow.
            if (paragraph.isNotEmpty() && sentenceEnd.containsMatchIn(paragraph)) close()
        }
        close()
        return sb.append("</body></html>").toString()
    }

    private fun escape(s: String) = s.replace("&", "&amp;").replace("<", "&lt;").replace(">", "&gt;")

    private fun decode(s: String): String = s
        .replace(Regex("&#(\\d+);")) { m -> m.groupValues[1].toIntOrNull()?.let { String(Character.toChars(it)) } ?: m.value }
        .replace(Regex("&#x([0-9a-fA-F]+);")) { m -> m.groupValues[1].toIntOrNull(16)?.let { String(Character.toChars(it)) } ?: m.value }
        .replace("&nbsp;", " ").replace("&lt;", "<").replace("&gt;", ">").replace("&quot;", "\"").replace("&apos;", "'").replace("&amp;", "&")
}
