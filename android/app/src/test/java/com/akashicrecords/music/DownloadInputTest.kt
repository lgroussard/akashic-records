package com.akashicrecords.music

import org.junit.Assert.assertEquals
import org.junit.Test

// The ⤓ box and « Partager → Télécharger la musique »: several links at once, a search, the shared video's title.
class DownloadInputTest {

    @Test
    fun severalLinksOnePerLineOrGluedOrSpacedEachBecomeOneRequest() {
        val a = "https://youtu.be/aaaaaaaaaaa"
        val b = "https://www.youtube.com/watch?v=bbbbbbbbbbb&si=x"
        assertEquals(listOf(a, b), DownloadInput.requests("$a\n$b\n").map { it.query })
        assertEquals(listOf(a, b), DownloadInput.requests("$a$b").map { it.query })
        assertEquals(listOf(a, b), DownloadInput.requests("  $a ,  $b  $a").map { it.query })
    }

    @Test
    fun textWithoutALinkIsASearch() {
        val r = DownloadInput.requests("  Fairuz \"Kifak Inta\" ")
        assertEquals(1, r.size)
        assertEquals("ytsearch1:Fairuz Kifak Inta", r[0].query)
        assertEquals("Fairuz \"Kifak Inta\"", r[0].label)
        assertEquals(0, DownloadInput.requests("   ").size)
    }

    @Test
    fun aSharedLinkIsLabelledWithTheVideoTitleWhenGiven() {
        val link = "https://youtu.be/aaaaaaaaaaa"
        assertEquals(listOf(link), DownloadInput.links("Regarde ça ! $link"))
        assertEquals("Kifak Inta", DownloadInput.shareLabel("Watch \"Kifak Inta\" on YouTube", link))
        assertEquals("Kifak Inta", DownloadInput.shareLabel("Kifak Inta", link))
        assertEquals(link, DownloadInput.shareLabel(null, link))
        assertEquals(link, DownloadInput.shareLabel(link, link))
    }
}
