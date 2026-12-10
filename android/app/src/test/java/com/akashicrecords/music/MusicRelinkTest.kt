package com.akashicrecords.music

import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

class MusicRelinkTest {
    private fun file(path: String, size: Long = 0, duration: Double? = null) = MusicRelink.Candidate(path, size, duration)
    private fun row(id: Int, path: String, size: Long = 0, duration: Double? = null) = MusicRelink.Candidate(path, size, duration, id)

    @Test
    fun movedFileKeepsItsRow() {
        val pairs = MusicRelink.pairs(
            listOf(file("music\\Rock\\alone.mp3", 4_000, 161.0)),
            listOf(row(7, "music\\Inbox\\alone.mp3", 4_000, 160.2)),
        )
        assertEquals(mapOf(7 to "music\\Rock\\alone.mp3"), pairs)
    }

    @Test
    fun differentSizeOrDurationIsAnotherFile() {
        assertTrue(MusicRelink.pairs(listOf(file("music\\A\\x.mp3", 4_000)), listOf(row(1, "music\\B\\x.mp3", 5_000))).isEmpty())
        assertTrue(MusicRelink.pairs(listOf(file("music\\A\\x.mp3", 0, 200.0)), listOf(row(1, "music\\B\\x.mp3", 0, 160.0))).isEmpty())
    }

    @Test
    fun ambiguousNamesAreLeftAlone() {
        val pairs = MusicRelink.pairs(
            listOf(file("music\\A\\intro.mp3"), file("music\\B\\intro.mp3")),
            listOf(row(1, "music\\C\\intro.mp3")),
        )
        assertTrue(pairs.isEmpty())
        assertTrue(MusicRelink.pairs(listOf(file("music\\A\\intro.mp3")), listOf(row(1, "music\\C\\intro.mp3"), row(2, "music\\D\\intro.mp3"))).isEmpty())
    }
}
