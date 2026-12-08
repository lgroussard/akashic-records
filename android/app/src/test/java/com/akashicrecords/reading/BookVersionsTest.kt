package com.akashicrecords.reading

import org.json.JSONArray
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

// Which files of an Internet Archive item are offered (Catalog.versionsOf), in what order, and which one is ticked.
class BookVersionsTest {
    private fun file(name: String, size: Long, source: String = "derivative", format: String = "") =
        JSONObject().put("name", name).put("size", size.toString()).put("source", source).put("format", format)

    @Test fun scannedBookOffersScanThenText() {
        // La Pensée sauvage (Plon, 1962): a scan, with the archive's own epub, encrypted epub and technical files.
        val n = "Claude Levi-Strauss - La Pensee sauvage-Plon (1962)"
        val files = JSONArray()
            .put(file("$n.epub", 557_989, format = "EPUB"))
            .put(file("$n.pdf", 15_058_817, format = "Text PDF"))
            .put(file("$n" + "_lcp.epub", 583_023, format = "LCP Encrypted EPUB"))
            .put(file("$n" + "_jp2.zip", 334_168_768, format = "Single Page Processed JP2 ZIP"))
            .put(file("$n" + "_djvu.txt", 786_061, format = "DjVuTXT"))
            .put(file("${n}_original.pdf", 0, source = "original").put("private", "true"))
        val v = Catalog.versionsOf("pensee", files)
        assertEquals(listOf("Scan des pages", "Texte seul"), v.map { it.label })
        assertEquals(listOf(true, false), v.map { it.recommended })
        assertEquals("15 Mo", v[0].sizeText)
        assertEquals("0,6 Mo", v[1].sizeText)
        assertTrue(v[0].url, v[0].url.endsWith("Plon%20%281962%29.pdf"))
        assertTrue(v[1].url.endsWith(".epub") && !v[1].url.contains("_lcp"))
    }

    @Test fun uploadedEpubComesFirst() {
        val files = JSONArray()
            .put(file("livre.epub", 2_400_000, source = "original"))
            .put(file("livre.pdf", 9_000_000))
            .put(file("livre_text.pdf", 4_000_000))
        val v = Catalog.versionsOf("x", files)
        assertEquals(listOf("Livre numérique", "Scan des pages"), v.map { it.label })
        assertTrue(v[0].recommended)
        assertTrue(v[1].url.endsWith("livre_text.pdf")) // the lightest PDF only
        assertEquals("2,4 Mo", v[0].sizeText)
    }

    @Test fun nothingReadable() {
        assertEquals(0, Catalog.versionsOf("x", JSONArray().put(file("a_djvu.txt", 10)).put(file("a.mp3", 10))).size)
        assertEquals("82 Ko", BookVersion("a", "epub", 82_000, "u", "").sizeText)
    }
}
