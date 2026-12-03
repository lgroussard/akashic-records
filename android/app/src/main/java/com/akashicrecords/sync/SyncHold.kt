package com.akashicrecords.sync

import com.akashicrecords.data.Artwork
import com.akashicrecords.data.PersonalProject
import com.akashicrecords.data.Poem
import com.akashicrecords.data.Recipe
import com.akashicrecords.data.Transition
import java.util.concurrent.ConcurrentHashMap

/**
 * Rows being written right now are not sent yet: a sync that starts while a recipe is half typed (the app sent to the
 * back, the periodic run) used to push the half-finished version, which then reached the PC. An editor's auto-save
 * marks its row ([touch]); the engine leaves a row edited in the last [QUIET_MS] out of the run (it stays as it is
 * here, neither sent nor taken for deleted), and SyncService asks for another run once the quiet time is over.
 */
object SyncHold {
    const val QUIET_MS = 20_000L

    private val touched = ConcurrentHashMap<String, Long>()

    private fun now() = System.nanoTime() / 1_000_000

    fun touch(entityType: String, id: Int) {
        touched["$entityType:$id"] = now()
    }

    /** Marks the row an auto-saved value is (the editors' entities); anything else is ignored. */
    fun touch(value: Any?) {
        when (value) {
            is Recipe -> touch("Recipe", value.Id)
            is Poem -> touch("Poem", value.Id)
            is Artwork -> touch("Artwork", value.Id)
            is PersonalProject -> touch("PersonalProject", value.Id)
            is Transition -> touch("Transition", value.Id)
        }
    }

    /** Edited here in the last [QUIET_MS]: not sent by this run. */
    fun held(entityType: String, id: Long): Boolean {
        val key = "$entityType:$id"
        val at = touched[key] ?: return false
        if (now() - at < QUIET_MS) return true
        touched.remove(key, at)
        return false
    }
}
