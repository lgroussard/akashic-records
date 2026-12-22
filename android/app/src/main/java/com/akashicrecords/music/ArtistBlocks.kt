package com.akashicrecords.music

import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.setValue
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.data.MusicArtistBlock
import java.time.OffsetDateTime
import java.time.format.DateTimeFormatter

/**
 * Artists never suggested again (table MusicArtistBlock, synced with the desktop's MusicArtistBlockRepository):
 * « Ne plus proposer cet artiste » on a Similaires row, undone in the « Enchaîner les suggestions » dialog. Kept here
 * as MusicPicker.artistKey for the chain and the lists; [version] changes with it, so the screens redraw.
 */
object ArtistBlocks {
    @Volatile private var keys: Set<String> = emptySet()
    @Volatile var names: List<String> = emptyList()
        private set
    var version by mutableIntStateOf(0)
        private set

    fun isBlocked(artist: String?): Boolean = keys.isNotEmpty() && MusicPicker.artistKey(artist) in keys

    /** Reads the table again (another device may have changed it through the sync). Call off the main thread. */
    suspend fun load(db: AkashicDatabase) {
        val all = runCatching { db.musicArtistBlockDao().getAll() }.getOrDefault(emptyList()).map { it.Artist }
        names = all
        keys = all.map(MusicPicker::artistKey).filter { it.isNotEmpty() }.toSet()
        version++
    }

    suspend fun block(db: AkashicDatabase, artist: String) {
        val a = artist.trim()
        if (a.isEmpty()) return
        if (names.none { it.equals(a, ignoreCase = true) }) {
            val at = OffsetDateTime.now().format(DateTimeFormatter.ofPattern("yyyy-MM-dd'T'HH:mm:ss.SSSXXX"))
            db.musicArtistBlockDao().add(MusicArtistBlock(Artist = a, BlockedAt = at))
        }
        load(db)
    }

    suspend fun unblock(db: AkashicDatabase, artist: String) {
        db.musicArtistBlockDao().remove(artist.trim())
        load(db)
    }
}
