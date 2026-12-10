package com.akashicrecords.music

import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class StreamExpiryTest {
    private val now = 1_800_000_000_000L

    @Test
    fun youtubeStreamExpires() {
        val url = "https://rr3---sn-abc.googlevideo.com/videoplayback?expire=1800000030&ei=x&itag=140"
        assertTrue(StreamExpiry.isStream(url))
        assertTrue(StreamExpiry.expired(url, now)) // 30 s left: too little
        assertFalse(StreamExpiry.expired(url.replace("1800000030", "1800003600"), now))
    }

    @Test
    fun clipsAndFilesNeverExpire() {
        assertFalse(StreamExpiry.expired("https://audio-ssl.itunes.apple.com/itunes-assets/x/mzaf_1.plus.aac.p.m4a", now))
        assertFalse(StreamExpiry.expired("file:///data/cache/stream/a.m4a?expire=1", now))
        assertFalse(StreamExpiry.expired("content://media/external/audio/media/12", now))
    }
}
