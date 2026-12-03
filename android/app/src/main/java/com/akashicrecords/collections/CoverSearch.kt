package com.akashicrecords.collections

import android.content.Context
import com.akashicrecords.media.MediaFiles
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.delay
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext
import org.json.JSONArray
import org.json.JSONObject
import java.io.IOException
import java.net.HttpURLConnection
import java.net.URL
import java.net.URLEncoder
import java.text.Normalizer
import java.util.UUID

// Best-effort "find a cover for this title", when a work is added (once its title is typed) and from the fiche's
// « Chercher en ligne ». The same chain and the same title rules as the desktop's ImageSearchService
// (src/AkashicRecords.Infrastructure/Web/ImageSearchService.cs), minus its keyed sources (TMDB, Pinterest): keep the
// two in step. Per category, the sources tried in order:
//  - Film:          Wikipedia
//  - Film d'animation: Wikipedia → AniList (anime films)
//  - Série:         TVmaze → Wikipedia
//  - Anime/manga:   AniList (anime) → AniList (manga) → MangaDex → Wikipedia
//  - Livre:         Open Library → Wikipedia
//  - Jeu vidéo:     Steam → Wikipedia
// A title naming "manga"/"manhwa"… goes to MangaDex then AniList (manga) first. A source answers only when one of its
// results matches the title (CoverTitleMatch): better no cover than a wrong one. Offline or on any network failure the
// lookup simply finds nothing.
object CoverSearch {
    enum class Kind { Generic, Film, AnimatedFilm, Anime, TvSeries, Book, VideoGame }

    /** The Collections category ordinals (same as the desktop's ArtworkCategory). */
    fun kindOf(category: Int): Kind = when (category) {
        0 -> Kind.Film
        1 -> Kind.AnimatedFilm
        2 -> Kind.Anime
        3 -> Kind.Book
        4 -> Kind.VideoGame
        5 -> Kind.TvSeries
        else -> Kind.Generic
    }

    private const val UA = "AkashicRecords/1.0"

    /**
     * Finds a cover for [title] and stores it under media\covers (in the profile slot when one is open); returns the
     * relative path for the database, or null when nothing matched (or offline).
     */
    suspend fun findAndStore(context: Context, title: String, category: Int): String? = withContext(Dispatchers.IO) {
        val image = runCatching { find(title.trim(), kindOf(category)) }.getOrNull() ?: return@withContext null
        runCatching {
            val relative = "media\\covers\\" + UUID.randomUUID().toString().replace("-", "") + image.second
            MediaFiles.store(context, relative) { it.write(image.first) }
            relative
        }.getOrNull()
    }

    /** The image bytes and extension (".jpg"…) of the first source that matches, or null. */
    suspend fun find(title: String, kind: Kind): Pair<ByteArray, String>? {
        if (title.isBlank()) return null
        for (source in sources(title, kind)) {
            val url = try { source() } catch (e: CancellationException) { throw e } catch (e: Exception) { null } ?: continue
            val image = try { download(url) } catch (e: CancellationException) { throw e } catch (e: Exception) { null }
            if (image != null) return image
        }
        return null
    }

    private fun sources(title: String, kind: Kind): List<suspend () -> String?> {
        val list = mutableListOf<suspend () -> String?>()
        // "1", "?" : nothing a source could match with confidence.
        if (CoverTitleMatch.normalize(title).replace(" ", "").length < 2) return list
        if (CoverTitleMatch.hasMangaHint(title)) {
            val bare = CoverTitleMatch.stripMangaHint(title)
            list += { mangaDex(bare) }
            list += { aniList(bare, "MANGA") }
        }
        when (kind) {
            Kind.Film -> list += { wikipedia(title, kind) }
            Kind.AnimatedFilm -> { list += { wikipedia(title, kind) }; list += { aniList(title, "ANIME") } }
            Kind.TvSeries -> { list += { tvMaze(title) }; list += { wikipedia(title, kind) } }
            Kind.Anime -> {
                list += { aniList(title, "ANIME") }
                list += { aniList(title, "MANGA") }
                list += { mangaDex(title) }
                list += { wikipedia(title, kind) }
            }
            Kind.Book -> { list += { openLibrary(title) }; list += { wikipedia(title, kind) } }
            Kind.VideoGame -> { list += { steam(title) }; list += { wikipedia(title, kind) } }
            Kind.Generic -> list += { wikipedia(title, kind) }
        }
        return list
    }

    // ---- HTTP -----------------------------------------------------------------------------------------------------

    private class Response(val bytes: ByteArray, val contentType: String?)

    // GET (or POST a JSON body) with up to 3 tries on transient failures (429, 5xx, timeout, dropped connection).
    // Null on a definitive miss (404…); IOException when the transient failure persists.
    // Wikimedia throttles anonymous clients to about one request every couple of seconds (more and it answers 429 for a
    // while): its requests are spaced, across every lookup.
    private val wikimediaGate = Mutex()
    @Volatile private var wikimediaNext = 0L
    private const val WIKIMEDIA_SPACING_MS = 2000L

    private fun isWikimedia(url: String) = runCatching { URL(url).host.lowercase() }.getOrNull()
        ?.let { it.endsWith(".wikipedia.org") || it.endsWith(".wikimedia.org") } == true

    private suspend fun wikimediaPace() = wikimediaGate.withLock {
        val wait = wikimediaNext - System.currentTimeMillis()
        if (wait > 0) delay(wait)
        wikimediaNext = System.currentTimeMillis() + WIKIMEDIA_SPACING_MS
    }

    private suspend fun send(url: String, jsonBody: String? = null): Response? {
        var last: IOException? = null
        val wikimedia = isWikimedia(url)
        for (attempt in 1..3) {
            var retryAfterMs = 0L
            if (wikimedia) wikimediaPace()
            try {
                val c = URL(url).openConnection() as HttpURLConnection
                try {
                    c.connectTimeout = 10_000
                    c.readTimeout = 15_000
                    c.setRequestProperty("User-Agent", UA)
                    if (jsonBody != null) {
                        c.requestMethod = "POST"
                        c.doOutput = true
                        c.setRequestProperty("Content-Type", "application/json")
                        c.setRequestProperty("Accept", "application/json")
                        c.outputStream.use { it.write(jsonBody.toByteArray()) }
                    }
                    val code = c.responseCode
                    if (code == 429 || code >= 500) {
                        last = IOException("HTTP $code")
                        retryAfterMs = (c.getHeaderField("Retry-After")?.toLongOrNull() ?: 0L) * 1000
                        if (wikimedia) wikimediaNext = System.currentTimeMillis() + maxOf(retryAfterMs, 5000L) // the throttle refills slowly
                    } else if (code !in 200..299) {
                        return null
                    } else {
                        return Response(c.inputStream.use { it.readBytes() }, c.contentType?.substringBefore(';')?.trim())
                    }
                } finally {
                    c.disconnect()
                }
            } catch (e: IOException) {
                last = e
            }
            if (attempt < 3) delay(if (retryAfterMs in 1..5000) retryAfterMs else 700L * attempt)
        }
        throw last ?: IOException("network")
    }

    private suspend fun json(url: String, body: String? = null): String? = send(url, body)?.bytes?.decodeToString()

    private suspend fun download(url: String): Pair<ByteArray, String>? {
        val r = send(url) ?: return null
        val type = r.contentType?.lowercase() ?: return null
        if (!type.startsWith("image/") || r.bytes.size <= 1000) return null // placeholders (Open Library's 43-byte GIF)
        val ext = when (type) {
            "image/png" -> ".png"
            "image/gif" -> ".gif"
            "image/bmp" -> ".bmp"
            "image/webp" -> ".webp"
            else -> ".jpg"
        }
        return r.bytes to ext
    }

    private suspend fun isRealCover(url: String): Boolean {
        val r = send(url) ?: return false
        return r.contentType?.lowercase()?.startsWith("image/") == true && r.bytes.size > 1000
    }

    private fun enc(s: String) = URLEncoder.encode(s, "UTF-8")
    private fun JSONObject.str(name: String): String? = if (has(name) && !isNull(name)) optString(name).takeIf { it.isNotEmpty() } else null
    private fun JSONArray.objects(): List<JSONObject> = (0 until length()).mapNotNull { optJSONObject(it) }
    private fun JSONArray.strings(): List<String> = (0 until length()).mapNotNull { if (isNull(it)) null else optString(it).takeIf { s -> s.isNotEmpty() } }

    // ---- AniList --------------------------------------------------------------------------------------------------

    private suspend fun aniList(title: String, type: String): String? {
        val query = "query(\$s:String,\$t:MediaType){Page(perPage:8){media(search:\$s,type:\$t,sort:SEARCH_MATCH)" +
            "{title{romaji english native} synonyms coverImage{extraLarge large}}}}"
        val body = JSONObject().put("query", query).put("variables", JSONObject().put("s", title).put("t", type)).toString()
        val root = JSONObject(json("https://graphql.anilist.co", body) ?: return null)
        val media = root.optJSONObject("data")?.optJSONObject("Page")?.optJSONArray("media") ?: return null
        val candidates = media.objects().mapNotNull { m ->
            val cover = m.optJSONObject("coverImage") ?: return@mapNotNull null
            val image = cover.str("extraLarge") ?: cover.str("large") ?: return@mapNotNull null
            val t = m.optJSONObject("title")
            val names = listOfNotNull(t?.str("romaji"), t?.str("english"), t?.str("native")) + (m.optJSONArray("synonyms")?.strings() ?: emptyList())
            image to names
        }
        return CoverTitleMatch.best(title, candidates) { it.second }?.first
    }

    // ---- TVmaze ---------------------------------------------------------------------------------------------------

    private suspend fun tvMaze(title: String): String? {
        val hits = JSONArray(json("https://api.tvmaze.com/search/shows?q=" + enc(title)) ?: return null)
        val candidates = hits.objects().mapNotNull { h ->
            val show = h.optJSONObject("show") ?: return@mapNotNull null
            val image = show.optJSONObject("image") ?: return@mapNotNull null
            val url = image.str("original") ?: image.str("medium") ?: return@mapNotNull null
            url to listOf(show.str("name") ?: "")
        }
        return CoverTitleMatch.best(title, candidates) { it.second }?.first
    }

    // ---- Open Library ---------------------------------------------------------------------------------------------

    private suspend fun openLibrary(title: String): String? {
        val root = JSONObject(json("https://openlibrary.org/search.json?q=" + enc(title) + "&limit=10&fields=title,subtitle,cover_i") ?: return null)
        val docs = root.optJSONArray("docs") ?: return null
        val candidates = docs.objects().mapNotNull { d ->
            val cover = d.optLong("cover_i", 0L).takeIf { it > 0 } ?: return@mapNotNull null
            val name = d.str("title") ?: ""
            val sub = d.str("subtitle")
            cover to (if (sub == null) listOf(name) else listOf(name, "$name: $sub"))
        }
        for (hit in CoverTitleMatch.ranked(title, candidates) { it.second }.take(3)) {
            val url = "https://covers.openlibrary.org/b/id/${hit.first}-L.jpg?default=false"
            if (isRealCover(url)) return url
        }
        return null
    }

    // ---- Steam ----------------------------------------------------------------------------------------------------

    private suspend fun steam(title: String): String? {
        val root = JSONObject(json("https://store.steampowered.com/api/storesearch/?term=" + enc(title) + "&l=english&cc=US") ?: return null)
        val items = root.optJSONArray("items") ?: return null
        val queryKey = " " + CoverTitleMatch.normalize(title) + " "
        val candidates = items.objects().mapNotNull { item ->
            val name = item.str("name") ?: return@mapNotNull null
            if (!item.has("id")) return@mapNotNull null
            val key = " " + CoverTitleMatch.normalize(name) + " "
            if (CoverTitleMatch.SIDE_PRODUCT_WORDS.any { key.contains(" $it ") && !queryKey.contains(" $it ") }) return@mapNotNull null
            item.optInt("id") to listOf(name)
        }
        for (hit in CoverTitleMatch.ranked(title, candidates, CoverTitleMatch.MIN_SCORE_STRICT) { it.second }.take(3)) {
            val url = "https://shared.akamai.steamstatic.com/store_item_assets/steam/apps/${hit.first}/library_600x900.jpg"
            if (isRealCover(url)) return url
        }
        return null
    }

    // ---- MangaDex -------------------------------------------------------------------------------------------------

    private suspend fun mangaDex(title: String): String? {
        val root = JSONObject(json("https://api.mangadex.org/manga?title=" + enc(title) + "&limit=20&includes%5B%5D=cover_art") ?: return null)
        val data = root.optJSONArray("data") ?: return null
        val candidates = data.objects().mapNotNull { e ->
            val id = e.str("id") ?: return@mapNotNull null
            val attrs = e.optJSONObject("attributes") ?: return@mapNotNull null
            val fileName = e.optJSONArray("relationships")?.objects()
                ?.firstOrNull { it.str("type") == "cover_art" }?.optJSONObject("attributes")?.str("fileName") ?: return@mapNotNull null
            val names = mutableListOf<String>()
            attrs.optJSONObject("title")?.let { t -> t.keys().forEach { k -> t.str(k)?.let(names::add) } }
            attrs.optJSONArray("altTitles")?.objects()?.forEach { a -> a.keys().forEach { k -> a.str(k)?.let(names::add) } }
            "https://uploads.mangadex.org/covers/$id/$fileName.512.jpg" to names
        }
        val hit = CoverTitleMatch.best(title, candidates) { it.second } ?: return null
        return if (isRealCover(hit.first)) hit.first else null
    }

    // ---- Wikipedia ------------------------------------------------------------------------------------------------

    private val LANGUAGES = listOf("fr", "en")

    // French then English Wikipedia for the title (then the engine's spelling suggestion when nothing matched); results
    // whose title or redirect matches; the English article's lead image first (French Wikipedia has no posters or
    // covers). An exact title wins at once, the one whose "(…)" names this kind of work first; near matches only once
    // no edition had the exact title ("Jardin des mots" must not settle on « Le Jardin des morts »). Wikimedia throttles
    // anonymous clients hard: one search per edition, images asked in batches.
    private suspend fun wikipedia(title: String, kind: Kind): String? {
        val near = mutableListOf<Triple<Int, String, String>>() // score, lang, article
        for (lang in LANGUAGES) {
            var (articles, suggestion) = wikiSearch(lang, title, title, kind)
            if (articles.isEmpty() && suggestion != null && !suggestion.equals(title, ignoreCase = true)) {
                articles = wikiSearch(lang, suggestion, title, kind).first
            }
            val exact = articles.filter { it.second == CoverTitleMatch.EXACT_SCORE }.map { it.first }
            if (exact.isNotEmpty()) wikiImages(lang, exact)?.let { return it }
            articles.filter { it.second < CoverTitleMatch.EXACT_SCORE }.forEach { near += Triple(it.second, lang, it.first) }
        }
        for ((lang, group) in near.sortedByDescending { it.first }.take(3).groupBy { it.second }) {
            wikiImages(lang, group.map { it.third })?.let { return it }
        }
        return null
    }

    private suspend fun wikiSearch(lang: String, query: String, title: String, kind: Kind): Pair<List<Pair<String, Int>>, String?> {
        val root = JSONObject(
            json("https://$lang.wikipedia.org/w/api.php?action=query&format=json&list=search&srlimit=10&srnamespace=0" +
                "&srprop=redirecttitle%7Csnippet&srinfo=suggestion&srsearch=" + enc(query)) ?: return emptyList<Pair<String, Int>>() to null,
        )
        val q = root.optJSONObject("query") ?: return emptyList<Pair<String, Int>>() to null
        val suggestion = q.optJSONObject("searchinfo")?.str("suggestion")
        data class Candidate(val article: String, val score: Int, val kindRank: Int, val index: Int)
        val candidates = (q.optJSONArray("search")?.objects() ?: emptyList()).mapIndexedNotNull { i, h ->
            val article = h.str("title") ?: return@mapIndexedNotNull null
            if (CoverTitleMatch.isJunkArticle(article) || !CoverTitleMatch.qualifierFits(article)) return@mapIndexedNotNull null
            var score = CoverTitleMatch.score(title, article)
            h.str("redirecttitle")?.let { score = maxOf(score, CoverTitleMatch.score(title, it)) }
            // Another title of the work, named in its description ("Klaus, parfois intitulé La Légende de Klaus").
            if (score < 2 && CoverTitleMatch.namedIn(title, h.str("snippet") ?: "", article)) score = 2
            val kindRank = CoverTitleMatch.kindRank(article, kind)
            when {
                score < CoverTitleMatch.MIN_SCORE -> null
                // The article must be about this kind of work: its "(…)" says so, or its description — « Contrevent » the
                // shutter is not the novel.
                kindRank != 0 && !CoverTitleMatch.mentionsKind(h.str("snippet") ?: "", kind) -> null
                else -> Candidate(article, score, kindRank, i)
            }
        }
        return candidates.sortedWith(compareByDescending<Candidate> { it.score }.thenBy { it.kindRank }.thenBy { it.index })
            .take(3).map { it.article to it.score } to suggestion
    }

    private suspend fun wikiImages(lang: String, articles: List<String>): String? {
        val pages = wikiPages(lang, articles)
        val english = HashMap<String, String?>()
        if (lang != "en") {
            val enTitles = articles.mapNotNull { pages[it.lowercase()]?.second }.distinct()
            if (enTitles.isNotEmpty()) wikiPages("en", enTitles).forEach { (t, p) -> english[t] = p.first }
        }
        for (article in articles) {
            val page = pages[article.lowercase()] ?: continue
            page.second?.let { en -> english[en.lowercase()]?.let { return it } }
            page.first?.let { return it }
        }
        return null
    }

    /** Lead image and English counterpart of each article, keyed by the lowercased title asked for. */
    private suspend fun wikiPages(lang: String, titles: List<String>): Map<String, Pair<String?, String?>> {
        val root = JSONObject(
            json("https://$lang.wikipedia.org/w/api.php?action=query&format=json&redirects=1" +
                "&prop=pageimages%7Clanglinks&piprop=thumbnail&pithumbsize=600&pilicense=any&pilimit=max" +
                "&lllang=en&lllimit=max&titles=" + enc(titles.joinToString("|"))) ?: return emptyMap(),
        )
        val q = root.optJSONObject("query") ?: return emptyMap()
        val pages = q.optJSONObject("pages") ?: return emptyMap()
        val renamed = HashMap<String, String>()
        for (list in listOf("normalized", "redirects")) {
            q.optJSONArray(list)?.objects()?.forEach { m ->
                val from = m.str("from"); val to = m.str("to")
                if (from != null && to != null) renamed[from.lowercase()] = to
            }
        }
        val byTitle = HashMap<String, Pair<String?, String?>>()
        for (k in pages.keys()) {
            val p = pages.optJSONObject(k) ?: continue
            val pageTitle = p.str("title") ?: continue
            val image = p.optJSONObject("thumbnail")?.str("source")
            val en = p.optJSONArray("langlinks")?.objects()?.firstNotNullOfOrNull { it.str("*") }
            byTitle[pageTitle.lowercase()] = image to en
        }
        val result = HashMap<String, Pair<String?, String?>>()
        for (asked in titles) {
            var t = asked
            var hop = 0
            while (hop < 3) { t = renamed[t.lowercase()] ?: break; hop++ }
            byTitle[t.lowercase()]?.let { result[asked.lowercase()] = it }
        }
        return result
    }
}

// Tolerant title comparison shared by every cover source — the same rules as the desktop's CoverTitleMatch
// (ImageSearchService.cs): keep the two in step.
internal object CoverTitleMatch {
    // 5 exact, 4 a small typo, 3 the candidate's subtitle is the query ("Silksong") or the query is the candidate plus
    // the user's extra words ("Kaguya ghibli"), 2 every query word is in a not-much-longer candidate, 1 the candidate's
    // main title is the query ("Tokyo Ghoul" for "Tokyo Ghoul:re"). 0 = no match.
    const val EXACT_SCORE = 5
    const val MIN_SCORE = 1
    const val MIN_SCORE_STRICT = 2

    fun score(query: String, candidate: String): Int {
        val q = key(query)
        val c = key(stripQualifier(candidate))
        if (q.isEmpty() || c.isEmpty()) return 0
        val qc = q.replace(" ", "")
        val cc = c.replace(" ", "")
        if (qc == cc) return 5
        val tol = if (qc.filter(Char::isDigit) == cc.filter(Char::isDigit)) tolerance(qc.length) else 0 // "Brooklyn 99" is not "Brooklyn"
        if (tol > 0 && levenshtein(qc, cc) <= tol) return 4

        val (main, sub) = splitSubtitle(stripQualifier(candidate))
        if (sub != null) {
            val subKey = key(sub).replace(" ", "")
            if (subKey.length >= 6 && (subKey == qc || tol > 0 && levenshtein(subKey, qc) <= tol)) return 3
        }

        val qTokens = q.split(' ')
        val cTokens = c.split(' ')
        val extra = qTokens.size - cTokens.size
        if (extra > 0 && extra <= (if (cTokens.size >= 3) 2 else 1) && cc.length >= 5 && qTokens.take(cTokens.size) == cTokens &&
            (cTokens.size >= 2 || qTokens.drop(cTokens.size).all(::isNoiseWord))
        ) return 3

        if (qTokens.size >= 2 && qTokens.size * 2 >= cTokens.size && qTokens.all { it in cTokens }) return 2

        if (sub != null) {
            val mainKey = key(main).replace(" ", "")
            if (mainKey.length >= 4 && (mainKey == qc || tol > 0 && levenshtein(mainKey, qc) <= tol)) return 1
        }
        return 0
    }

    fun <T> ranked(query: String, candidates: List<T>, minScore: Int = MIN_SCORE, names: (T) -> List<String>): List<T> =
        candidates.mapIndexed { i, c -> Triple(c, i, names(c).filter { it.isNotBlank() }.maxOfOrNull { score(query, it) } ?: 0) }
            .filter { it.third >= minScore }
            .sortedWith(compareByDescending<Triple<T, Int, Int>> { it.third }.thenBy { it.second })
            .map { it.first }

    fun <T> best(query: String, candidates: List<T>, names: (T) -> List<String>): T? = ranked(query, candidates, MIN_SCORE, names).firstOrNull()

    // Words people add to a one-word title to say what it is ("Klaus movie", "Kaguya ghibli", "Constance jeu"): only these
    // may follow a one-word candidate — "Farhenheit 451" is not "Farhenheit".
    private fun isNoiseWord(token: String) = token in NOISE_WORDS || (token.length == 4 && token.all(Char::isDigit) && token[0] in "12")

    private val NOISE_WORDS = setOf(
        "film", "movie", "anime", "manga", "ghibli", "disney", "pixar", "roman", "novel", "livre", "book", "bd",
        "jeu", "game", "serie", "series", "tv", "tome", "vol", "saison", "season", "animation", "oav", "ova",
    )

    private fun tolerance(length: Int) = when {
        length < 5 -> 0
        length < 9 -> 1
        length < 16 -> 2
        else -> 3
    }

    private val MARKS = Regex("\\p{Mn}+")

    fun normalize(value: String): String {
        val decomposed = Normalizer.normalize(
            value.trim().lowercase().replace("œ", "oe").replace("æ", "ae").replace("ß", "ss"), Normalizer.Form.NFD,
        ).replace(MARKS, "")
        val sb = StringBuilder(decomposed.length)
        for (ch in decomposed) sb.append(if (Character.isLetterOrDigit(ch)) ch else ' ')
        return Normalizer.normalize(sb.toString(), Normalizer.Form.NFC).split(' ').filter { it.isNotEmpty() }.joinToString(" ")
    }

    private val ARTICLES = listOf("the", "a", "an", "le", "la", "les", "l", "un", "une", "des", "der", "die", "das", "el", "los", "las", "il", "lo", "gli")

    fun key(value: String): String {
        val n = normalize(value)
        for (a in ARTICLES) if (n.length > a.length + 1 && n.startsWith("$a ")) return n.substring(a.length + 1)
        return n
    }

    fun stripQualifier(title: String): String {
        val i = title.indexOf(" (")
        return if (i > 0) title.substring(0, i) else title
    }

    private fun splitSubtitle(title: String): Pair<String, String?> {
        for (sep in listOf(":", " - ", " – ", " — ")) {
            val i = title.indexOf(sep)
            if (i > 0 && i + sep.length < title.length) return title.substring(0, i) to title.substring(i + sep.length)
        }
        return title to null
    }

    fun levenshtein(a: String, b: String): Int {
        if (a.isEmpty()) return b.length
        if (b.isEmpty()) return a.length
        var prev = IntArray(b.length + 1) { it }
        var cur = IntArray(b.length + 1)
        for (i in 1..a.length) {
            cur[0] = i
            for (j in 1..b.length) {
                val cost = if (a[i - 1] == b[j - 1]) 0 else 1
                cur[j] = minOf(cur[j - 1] + 1, prev[j] + 1, prev[j - 1] + cost)
            }
            val t = prev; prev = cur; cur = t
        }
        return prev[b.length]
    }

    private val JUNK_MARKERS = listOf(
        "list of", "liste des", "liste de", "music of", "musique de", "discography", "discographie",
        "soundtrack", "bande originale", "(disambiguation)", "(homonymie)", "filmographie", "filmography",
        "personnages de", "characters",
    )

    fun isJunkArticle(article: String): Boolean = article.lowercase().let { l -> JUNK_MARKERS.any { l.contains(it) } }

    private val WORK_WORDS = listOf(
        "film", "films", "movie", "animation", "anime", "manga", "serie", "series", "tv", "televisee", "televise",
        "television", "roman", "novel", "novella", "livre", "book", "jeu", "game", "video", "bande", "dessinee",
        "comics", "comic", "nouvelle", "conte", "saga", "franchise", "light", "webtoon", "manhwa", "oav", "ova",
        "miniserie", "miniseries", "feuilleton", "essai", "recueil", "poeme", "tableau", "painting", "oeuvre",
        "album", "cycle",
    )

    fun qualifierFits(article: String): Boolean {
        val open = article.indexOf(" (")
        if (open < 0) return true
        val qualifier = normalize(article.substring(open + 2))
        if (qualifier.split(' ').any { it.length == 4 && it.all(Char::isDigit) }) return true
        return WORK_WORDS.any { " $qualifier ".contains(" $it ") }
    }

    // 0 when the article's "(…)" names this kind of work ("Dune (roman)" for a book), 1 with no qualifier (or a bare
    // year), 2 when it names another kind.
    fun kindRank(article: String, kind: CoverSearch.Kind): Int {
        val open = article.indexOf(" (")
        if (open < 0) return 1
        val words = normalize(article.substring(open + 2)).split(' ')
        val wanted = when (kind) {
            CoverSearch.Kind.Film -> listOf("film", "movie")
            CoverSearch.Kind.AnimatedFilm -> listOf("film", "movie", "animation", "anime")
            CoverSearch.Kind.Anime -> listOf("anime", "manga", "serie", "series", "tv", "oav", "ova")
            CoverSearch.Kind.TvSeries -> listOf("serie", "series", "tv", "televisee", "television", "miniserie", "miniseries", "feuilleton")
            CoverSearch.Kind.Book -> listOf("roman", "novel", "novella", "livre", "book", "nouvelle", "conte", "recueil", "essai", "bande", "comics", "cycle", "saga")
            CoverSearch.Kind.VideoGame -> listOf("jeu", "game")
            CoverSearch.Kind.Generic -> emptyList()
        }
        if (words.any { it in wanted }) return 0
        return if (words.all { it.length == 4 && it.all(Char::isDigit) }) 1 else 2
    }

    // True when a description quotes the whole title (at least two words) and the article shares a word with it:
    // « Klaus (film) » for "La Légende de Klaus".
    fun namedIn(title: String, description: String, article: String): Boolean {
        val q = normalize(title)
        if (q.split(' ').size < 2 || q.length < 8) return false
        val text = " " + normalize(description.replace(Regex("<[^>]*>"), " ")) + " "
        if (!text.contains(" $q ")) return false
        val articleWords = key(stripQualifier(article)).split(' ')
        return key(title).split(' ').any { it.length >= 3 && it in articleWords }
    }

    // True when a description (a search snippet) names this kind of work: "film d'animation", "novel", "jeu vidéo"…
    fun mentionsKind(text: String, kind: CoverSearch.Kind): Boolean {
        if (kind == CoverSearch.Kind.Generic) return true
        val words = normalize(text.replace(Regex("<[^>]*>"), " ")).split(' ')
        val wanted = when (kind) {
            CoverSearch.Kind.Film -> listOf("film", "films", "movie")
            CoverSearch.Kind.AnimatedFilm -> listOf("animation", "animated", "anime")
            CoverSearch.Kind.Anime -> listOf("anime", "manga", "animation", "animated")
            CoverSearch.Kind.TvSeries -> listOf("serie", "series", "television", "televisee", "sitcom", "show")
            CoverSearch.Kind.Book -> listOf("roman", "novel", "novels", "livre", "book", "books", "nouvelle", "recueil", "novella", "ecrivain", "writer", "auteur", "author", "saga", "cycle", "tome", "comics", "manga")
            CoverSearch.Kind.VideoGame -> listOf("jeu", "game")
            CoverSearch.Kind.Generic -> emptyList()
        }
        return words.any { it in wanted }
    }

    val SIDE_PRODUCT_WORDS = listOf("soundtrack", "ost", "dlc", "demo", "artbook", "season pass", "expansion", "bundle", "prologue", "playtest")

    private val MANGA_HINTS = listOf("manga", "manhwa", "manhua", "만화", "漫画", "웹툰", "webtoon")

    fun hasMangaHint(title: String): Boolean {
        val lower = " " + normalize(title) + " "
        return MANGA_HINTS.any { h -> lower.contains(" $h ") || (h.length <= 2 && title.contains(h)) }
    }

    fun stripMangaHint(title: String): String {
        val result = title.split(' ').filter { it.isNotEmpty() && normalize(it) !in MANGA_HINTS }.joinToString(" ").trim()
        return result.ifEmpty { title }
    }
}
