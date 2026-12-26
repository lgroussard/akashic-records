package com.akashicrecords.music

import java.text.Normalizer

/** One listen: what sounded, when (epoch ms), and whether it was skipped (left before [MusicPicker.SKIP_SECONDS]). */
data class Listen(val artist: String, val title: String, val playedAtMs: Long, val skipped: Boolean)

/** What the listens say about a title and an artist (desktop MusicListenStats). */
class ListenStats(listens: Iterable<Listen> = emptyList()) {
    data class TrackStats(val skips: Int = 0, val heard: Int = 0, val lastMs: Long = 0)
    data class ArtistStats(val skips: Int = 0, val plays: Int = 0)

    private val tracks = HashMap<String, TrackStats>()
    private val artists = HashMap<String, ArtistStats>()

    init { listens.forEach(::add) }

    @Synchronized
    fun add(l: Listen) {
        val key = MusicPicker.trackKey(l.artist, l.title)
        val t = tracks[key] ?: TrackStats()
        tracks[key] = TrackStats(t.skips + if (l.skipped) 1 else 0, t.heard + if (l.skipped) 0 else 1, maxOf(t.lastMs, l.playedAtMs))
        val a = MusicPicker.artistKey(l.artist)
        if (a.isEmpty()) return
        val s = artists[a] ?: ArtistStats()
        artists[a] = ArtistStats(s.skips + if (l.skipped) 1 else 0, s.plays + 1)
    }

    @Synchronized fun track(artist: String, title: String) = tracks[MusicPicker.trackKey(artist, title)] ?: TrackStats()
    @Synchronized fun artist(artist: String) = artists[MusicPicker.artistKey(artist)] ?: ArtistStats()
}

/**
 * Picks the next suggestion of the chain from a pool ranked by relevance. Same rules as the desktop
 * (src/AkashicRecords.Domain/MusicPicker.cs, read it for the reasoning):
 *   * never a song heard in this run, nor one heard in the last 24 h;
 *   * the run's starting artist comes back after [seedArtistGap] other songs (« Fidélité à l'artiste »), never twice in a row;
 *   * any other artist waits [ARTIST_GAP] songs;
 *   * skipped songs far down, mostly-skipped artists a little down, songs heard through or in the library up.
 * When nothing passes, the artist rules give way first, then the 24 h one.
 */
object MusicPicker {
    const val SKIP_SECONDS = 30.0
    /** « Fidélité à l'artiste » (0-10): 0 = never back, 10 = every other song, 7 (default) = after 4 others. */
    const val DEFAULT_FIDELITY = 7
    fun seedArtistGap(fidelity: Int): Int = if (fidelity <= 0) Int.MAX_VALUE else 11 - minOf(10, fidelity)

    /** The setting in words, as on the desktop (SettingsView.FidelityLabel). */
    fun fidelityLabel(fidelity: Int): String = when (val gap = seedArtistGap(fidelity)) {
        Int.MAX_VALUE -> "Jamais"
        1 -> "Un titre sur deux"
        else -> "Un titre sur ${gap + 1}"
    }
    const val ARTIST_GAP = 3
    const val RECENTLY_HEARD_MS = 24L * 3600 * 1000

    class Context(
        val seedArtist: String,
        /** Artists of the songs played in this run, oldest first. */
        val runArtists: List<String>,
        val heardInRun: (artist: String, title: String) -> Boolean,
        val inLibrary: (artist: String, title: String) -> Boolean,
        val stats: ListenStats,
        val nowMs: Long,
        val fidelity: Int = DEFAULT_FIDELITY,
    )

    /** Index in [pool] (artist to title) of the song to play next, or -1. */
    fun pick(pool: List<Pair<String, String>>, ctx: Context): Int {
        var best = best(pool, ctx, artistRules = true, recentRule = true)
        if (best < 0) best = best(pool, ctx, artistRules = false, recentRule = true)
        if (best < 0) best = best(pool, ctx, artistRules = false, recentRule = false)
        return best
    }

    private fun best(pool: List<Pair<String, String>>, ctx: Context, artistRules: Boolean, recentRule: Boolean): Int {
        val seed = artistKey(ctx.seedArtist)
        val run = ctx.runArtists.map(::artistKey)
        val sinceSeed = if (seed.isEmpty()) Int.MAX_VALUE else songsSince(run, seed)
        var best = -1
        var bestScore = 0.0
        for ((i, p) in pool.withIndex()) {
            val (artist, title) = p
            if (ctx.heardInRun(artist, title)) continue
            val track = ctx.stats.track(artist, title)
            if (recentRule && track.lastMs != 0L && ctx.nowMs - track.lastMs < RECENTLY_HEARD_MS) continue
            val a = artistKey(artist)
            val isSeed = seed.isNotEmpty() && a == seed
            if (artistRules && a.isNotEmpty()) {
                if (if (isSeed) sinceSeed < seedArtistGap(ctx.fidelity) else songsSince(run, a) < ARTIST_GAP) continue
            }
            var score = 1.0 - i.toDouble() / maxOf(1, pool.size)
            if (track.skips > track.heard) score *= 0.15 else if (track.heard > 0) score *= 1.3
            val stats = ctx.stats.artist(artist)
            if (stats.plays >= 3 && stats.skips * 2 > stats.plays) score *= 0.5
            if (ctx.inLibrary(artist, title)) score *= 1.15
            if (isSeed && artistRules) score *= 1.6
            if (best < 0 || score > bestScore) { best = i; bestScore = score }
        }
        return best
    }

    private fun songsSince(run: List<String>, artist: String): Int {
        for (i in run.indices.reversed()) if (run[i] == artist) return run.size - 1 - i
        return Int.MAX_VALUE
    }

    /** The main artist, for comparing: lower case, no accents, « The » and featured acts dropped. */
    fun artistKey(artist: String?): String {
        var a = fold(artist)
        for (cut in listOf(" feat. ", " feat ", " ft. ", " ft ", " featuring ", ", ", " & ", " x ", " et ", " / ")) {
            val at = a.indexOf(cut)
            if (at > 0) a = a.substring(0, at)
        }
        if (a.startsWith("the ")) a = a.substring(4)
        return a.trim()
    }

    fun trackKey(artist: String?, title: String?) = artistKey(artist) + "|" + fold(title)

    internal fun fold(s: String?): String {
        if (s.isNullOrBlank()) return ""
        return Normalizer.normalize(s.trim().lowercase(), Normalizer.Form.NFD).replace(Regex("\\p{Mn}+"), "")
    }
}
