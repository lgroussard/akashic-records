package com.akashicrecords.music

import java.net.URI
import java.net.URLDecoder

// A pasted link that also names a playlist (« watch?v=…&list=… »): the hub downloads every track of a link that
// names a list, so the app asks first (a video opened from a YouTube mix carries the mix in its link). A mix is a
// list YouTube makes up by itself (id starting with « RD »). Same rules as the desktop's PlaylistLinks.cs; the cases
// both must pass are in tests/playlist-links.tsv.
object PlaylistLinks {
    enum class Kind { None, Playlist, Mix }

    // Query parameters that only say where the video sits in its list: they go with the list.
    private val listParams = setOf("list", "index", "start_radio", "pp")

    fun kindOf(url: String): Kind {
        val list = param(url, "list")
        return when {
            list.isNullOrEmpty() -> Kind.None
            list.startsWith("RD") -> Kind.Mix
            else -> Kind.Playlist
        }
    }

    /** True when the link also points at one video (a choice exists), false for a bare playlist link. */
    fun hasVideo(url: String): Boolean {
        val uri = try { URI(url) } catch (_: Exception) { return false }
        if (!param(url, "v").isNullOrEmpty()) return true
        val host = uri.host?.lowercase() ?: return false
        val path = (uri.rawPath ?: "").trim('/')
        return (host == "youtu.be" && path.isNotEmpty()) || path.startsWith("shorts/", ignoreCase = true)
    }

    /** The same link without its list: only the video is downloaded. */
    fun videoOnly(url: String): String {
        val q = url.indexOf('?')
        if (q < 0) return url
        val hash = url.indexOf('#', q)
        val query = if (hash < 0) url.substring(q + 1) else url.substring(q + 1, hash)
        val rest = query.split('&').filter { it.isNotEmpty() && it.substringBefore('=').lowercase() !in listParams }.joinToString("&")
        return url.substring(0, q) + if (rest.isNotEmpty()) "?$rest" else ""
    }

    private fun param(url: String, name: String): String? {
        val q = url.indexOf('?')
        if (q < 0) return null
        for (part in url.substring(q + 1).substringBefore('#').split('&')) {
            val eq = part.indexOf('=')
            if (eq > 0 && part.substring(0, eq).equals(name, ignoreCase = true)) return URLDecoder.decode(part.substring(eq + 1), "UTF-8")
        }
        return null
    }
}
