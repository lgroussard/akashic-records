package com.akashicrecords.slot

import org.junit.Assert.assertEquals
import org.junit.Test

/** « Espace » → Supprimer: every version of a removed picture's root goes, unless a row still names it (same as the PC). */
class SlotSpaceVersionsTest {
    @Test
    fun versionsOfTheRootGoExceptThoseStillNamed() {
        val stored = listOf(
            "media\\archive\\a.jpg",
            "media\\archive\\a.jpg.edit-22222222.from-11111111.jpg",
            "media\\archive\\a.jpg.edit-33333333.jpg",
            "media\\archive\\a-x4.jpg",
        )
        val got = SlotSpace.unusedVersions(
            listOf("media\\archive\\a.jpg.edit-11111111.jpg"),
            { _, _ -> stored },
            setOf("media/archive/a.jpg.edit-33333333.jpg"),
        )
        assertEquals(
            listOf("media\\archive\\a.jpg.edit-11111111.jpg", "media\\archive\\a.jpg", "media\\archive\\a.jpg.edit-22222222.from-11111111.jpg"),
            got,
        )
    }

    @Test
    fun aFileStillNamedStays() {
        val got = SlotSpace.unusedVersions(listOf("media/photos/b.png"), { _, _ -> listOf("media/photos/b.png") }, setOf("media/photos/b.png"))
        assertEquals(emptyList<String>(), got)
    }
}
