package com.akashicrecords.music

// What the ⤓ box (and « Partager → Télécharger la musique ») turns into download requests: every link found, so
// several pasted at once (one per line, or glued together when the box ate the line breaks) each become one request;
// with no link at all, the text is a « titre artiste » search.
object DownloadInput {
    data class Request(val query: String, val label: String)

    private val link = Regex("""https?://.+?(?=https?://|\s|$)""")

    fun links(raw: String): List<String> =
        link.findAll(raw).map { it.value.trimEnd(',', ';', ')', '.') }.filter { it.length > 10 }.distinct().toList()

    fun requests(raw: String): List<Request> {
        val v = raw.trim()
        if (v.isEmpty()) return emptyList()
        val found = links(v)
        if (found.isEmpty()) return listOf(Request("ytsearch1:${v.replace("\"", "").replace('\n', ' ')}", v))
        return found.map { Request(it, it) }
    }

    /**
     * The label of a shared link: the video's title when the sharing app gives one (YouTube's subject is often
     * « Watch "Titre" on YouTube »: the quoted part), else the link itself.
     */
    fun shareLabel(subject: String?, link: String): String {
        val s = subject?.trim().orEmpty()
        if (s.isEmpty() || links(s).isNotEmpty()) return link
        val quoted = Regex("[\"“«]\\s*(.+?)\\s*[\"”»]").find(s)?.groupValues?.get(1)
        return quoted?.takeIf { it.isNotBlank() } ?: s
    }
}
