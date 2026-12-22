package com.akashicrecords.music

/**
 * The title and artist a track is stored under, from a downloaded file's name. Same rules as the desktop's
 * AkashicRecords.Domain/MusicTitles.cs (see there); the cases both must pass are in tests/music-titles.tsv.
 * Patterns carry (?U) so \s, \b and \d mean what they mean in .NET. On Android the flag is refused (ICU: a
 * PatternSyntaxException that closed the music tab, 2026-12-22) and not needed: ICU's \s, \b and \d are Unicode already.
 */
object MusicTitles {
    // Declared first: the patterns below are built with it when the object loads.
    private val U: String = if (System.getProperty("java.vm.vendor").orEmpty().contains("Android", ignoreCase = true)) "" else "(?U)"


    /**
     * @param raw the file name without its extension
     * @param artistHint an artist the file came with (tags): may be the channel, not the artist
     * @param album the folder (the apps' album): often named after the artist
     * @param knownArtists artists already in the library
     * @param hintIsArtist the hint is the artist for sure, not maybe a channel
     */
    fun tidy(
        raw: String,
        artistHint: String? = null,
        album: String? = null,
        knownArtists: Collection<String> = emptyList(),
        hintIsArtist: Boolean = false,
    ): Pair<String, String> {
        var t = withoutId(raw)
        t = Regex("$U^(([a-z0-9]+\\.(com|cc|net|io|org|to))|hd|hq)\\s*[-–]\\s*", RegexOption.IGNORE_CASE).replace(t, "")
        if (!t.contains(' ') && t.count { it == '-' || it == '_' } >= 2) {
            t = t.replace('_', ' ').replace('-', ' ')
            t = Regex("$U(\\s+(?=\\S*\\d)[A-Za-z0-9]{8,})+\\s*$").replace(t, "")
            t = capital(t.trim())
        }
        t = Regex("$U^\\d{1,3}\\s*[.\\-_–)]\\s*(?=\\S)").replace(t, "")
        t = Regex("$U[(\\[]([^)\\]]*)[)\\]]").replace(t) { m -> if (isNoise(m.groupValues[1])) " " else m.value }
        t = Regex("$U((\\s*(\\+|--|-|–|\\||//)\\s*|\\s+)($TRAILING_WORDS))+\\s*$", RegexOption.IGNORE_CASE).replace(t, "")
        t = squeeze(t)

        val hint = artistFromChannel(artistHint)
        val parts = t.split(Regex("$U\\s+[-–—]\\s+")).map { it.trim() }.filter { it.isNotEmpty() }
        var title = t
        var artist = ""
        if (parts.size >= 2) {
            var at = -1
            var spelled = ""
            for (candidate in candidates(hint, album, knownArtists)) {
                at = parts.indexOfFirst { same(it, candidate) }
                if (at >= 0) { spelled = candidate; break }
            }
            if (at < 0 && parts.size == 2 && !hintIsArtist && parts.none { NOT_AN_ARTIST.containsMatchIn(it) } &&
                !parts[0].contains('(')
            ) at = 0
            if (at >= 0) {
                artist = better(parts[at], spelled)
                title = parts.filterIndexed { i, _ -> i != at }.joinToString(" - ")
            }
        } else {
            for (candidate in candidates(hint, album, emptyList()).filter { it.length >= 4 }) {
                val e = Regex.escape(candidate)
                val m = Regex("$U^$e\\s*[-–:]?\\s+|^$e\\s*[-–:]\\s*", RegexOption.IGNORE_CASE).find(t)
                if (m == null || m.value.length >= t.length) continue
                artist = better(t.substring(0, candidate.length), candidate)
                title = capital(t.substring(m.value.length))
                break
            }
        }
        if (artist.isEmpty() && hint.isNotEmpty() && (hintIsArtist || isArtistChannel(artistHint))) {
            artist = hint
            title = t
        }
        title = calm(squeeze(title))
        artist = calm(squeeze(artist))
        return (title.ifEmpty { withoutId(raw) }) to artist
    }

    /** The file name without yt-dlp's « [videoid] ». */
    fun withoutId(raw: String): String = Regex("$U\\s*\\[[A-Za-z0-9_-]{11}]\\s*$").replace(raw.trim(), "").trim()

    private const val NOISE_WORDS =
        "official\\s+(music\\s+|lyrics?\\s+)?(video|audio|clip|visuali[sz]er)|clip\\s+officiel|vid[ée]o\\s*clip\\s+officiel|" +
            "videoclip\\s+oficial|vid[ée]o\\s+officielle|(video|vid[ée]o|clip|audio)\\s+(oficial|officiel|official)|audio\\s+officiel|music\\s+video|lyrics?\\s+video|audio\\s+only|" +
            "with\\s+lyrics|lyrics?|paroles|hd|hq|4k"

    private const val TRAILING_WORDS =
        "official\\s+(music\\s+|lyrics?\\s+)?(video|audio|clip)|clip\\s+officiel|music\\s+video|lyrics?\\s+video|" +
            "audio\\s+only|with\\s+lyrics|lyrics?|hd|hq|4k"

    private val NOISE = Regex(
        "$U^\\s*($NOISE_WORDS|official|officiel|audio|video|vidéo|clip|mv|visuali[sz]er|explicit)\\s*$",
        RegexOption.IGNORE_CASE,
    )
    private val NOISE_OFFICIAL = Regex("$U^\\s*(official|officiel|oficial)\\b.*\\b(video|vidéo|audio|clip)\\b", RegexOption.IGNORE_CASE)

    private fun isNoise(inside: String) = NOISE.matches(inside) || NOISE_OFFICIAL.containsMatchIn(inside)

    private val NOT_AN_ARTIST = Regex(
        "$U\\b(ost|soundtrack|bande\\s+originale|opening|ending|theme|amv|piano|tutorial|cover|full\\s+album)\\b",
        RegexOption.IGNORE_CASE,
    )

    private fun isArtistChannel(name: String?) = name != null && Regex("$U(?i)(vevo|\\s-\\s*topic)\\s*$").containsMatchIn(name)

    private fun artistFromChannel(name: String?): String {
        var a = (name ?: "").trim()
        if (a == "<unknown>") return ""
        a = Regex("$U(?i)\\s*(vevo|\\s-\\s*topic)$").replace(a, "").trim()
        if (!a.contains(' ')) a = Regex("$U(?<=\\p{Ll})(?=\\p{Lu})").replace(a, " ")
        return a
    }

    private fun candidates(hint: String, album: String?, known: Collection<String>): List<String> =
        listOf(hint, album ?: "").filter { it.trim().isNotEmpty() && !NOT_AN_ARTIST.containsMatchIn(it) } + known

    private fun better(part: String, candidate: String): String {
        fun capitals(s: String) = s.split(' ').count { it.isNotEmpty() && it[0].isUpperCase() }
        val s = if (capitals(candidate) > capitals(part)) candidate.trim() else part
        val words = s.split(' ').count { w -> w.any { it.isLetter() } }
        return if (capitals(s) * 2 > words) s else s.split(' ').joinToString(" ") { capital(it) }
    }

    private fun fold(s: String) = s.lowercase().filter { it.isLetterOrDigit() }

    private fun same(part: String, candidate: String): Boolean {
        val y = fold(candidate)
        return y.length >= 2 && fold(part) == y
    }

    private fun squeeze(s: String) = Regex("$U\\s+").replace(s, " ").trim().trim('-', '–', '—', '|', ' ')

    private fun capital(s: String) = if (s.isEmpty()) s else s[0].uppercaseChar() + s.substring(1)

    private fun calm(s: String): String {
        val words = s.split(' ')
        val letters = words.filter { w -> w.any { it.isLetter() } }
        if (letters.size < 2 || letters.any { w -> w.any { it.isLowerCase() } }) return s
        return words.joinToString(" ") { w -> if (w.length <= 1) w else w[0] + w.substring(1).lowercase() }
    }
}
