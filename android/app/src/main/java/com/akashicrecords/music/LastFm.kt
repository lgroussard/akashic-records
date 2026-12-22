package com.akashicrecords.music

import org.json.JSONArray
import org.json.JSONObject
import java.net.HttpURLConnection
import java.net.URL
import java.net.URLEncoder

/**
 * Similar songs from Last.fm (free key, Musique › Réglages): track.getSimilar is built from what Last.fm listeners
 * play one after another, the closest first; too few, and the similar artists' most played songs fill in. No clip or
 * page: the chain fetches the full song from YouTube by « title artist ». Best-effort, call off the main thread.
 * Same as the desktop's LastFmSimilar.cs.
 */
object LastFm {
    private const val API = "https://ws.audioscrobbler.com/2.0/?format=json&autocorrect=1"

    fun similar(apiKey: String, title: String, artist: String?, limit: Int): List<SimilarTrack> {
        val result = ArrayList<SimilarTrack>()
        if (apiKey.isBlank() || title.isBlank()) return result
        val seen = HashSet<String>()
        fun add(t: String, a: String) {
            if (t.isBlank() || a.isBlank() || result.size >= limit) return
            if (seen.add("${a.trim().lowercase()}|${t.trim().lowercase()}")) result += SimilarTrack(t.trim(), a.trim(), null, null)
        }
        try {
            if (!artist.isNullOrBlank()) {
                get(apiKey, "method=track.getsimilar&artist=${enc(artist)}&track=${enc(title)}&limit=$limit")
                    ?.optJSONObject("similartracks")?.optJSONArray("track")?.forEach { add(it.optString("name"), artistName(it)) }
            }
            if (result.size < limit / 2 && !artist.isNullOrBlank()) {
                val artists = get(apiKey, "method=artist.getsimilar&artist=${enc(artist)}&limit=8")
                    ?.optJSONObject("similarartists")?.optJSONArray("artist")
                if (artists != null) for (i in 0 until minOf(8, artists.length())) {
                    if (result.size >= limit) break
                    val name = artists.optJSONObject(i)?.optString("name").orEmpty()
                    if (name.isBlank()) continue
                    get(apiKey, "method=artist.gettoptracks&artist=${enc(name)}&limit=3")
                        ?.optJSONObject("toptracks")?.optJSONArray("track")?.forEach { add(it.optString("name"), name) }
                }
            }
        } catch (e: Exception) {
            // Network, bad JSON: what was gathered.
        }
        return result
    }

    private fun get(apiKey: String, query: String): JSONObject? {
        val conn = URL("$API&$query&api_key=${enc(apiKey)}").openConnection() as HttpURLConnection
        return try {
            conn.connectTimeout = 10_000
            conn.readTimeout = 10_000
            conn.setRequestProperty("User-Agent", "AkashicRecords/1.0")
            if (conn.responseCode != 200) return null
            JSONObject(conn.inputStream.bufferedReader().readText()).takeIf { !it.has("error") }
        } finally {
            conn.disconnect()
        }
    }

    private fun artistName(t: JSONObject): String =
        t.optJSONObject("artist")?.optString("name") ?: t.optString("artist")

    private inline fun JSONArray.forEach(f: (JSONObject) -> Unit) {
        for (i in 0 until length()) optJSONObject(i)?.let(f)
    }

    private fun enc(s: String) = URLEncoder.encode(s.trim(), "UTF-8")
}
