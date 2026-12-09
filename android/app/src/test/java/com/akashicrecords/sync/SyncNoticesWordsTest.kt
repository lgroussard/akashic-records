package com.akashicrecords.sync

import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

// « Carte de révision … supprimée », as on the PC (SyncNotices.IsFeminine).
class SyncNoticesWordsTest {
    @Test
    fun feminineNames() {
        assertTrue(SyncNotices.isFeminine("LearnCard"))
        assertTrue(SyncNotices.isFeminine("WishItem"))
        assertFalse(SyncNotices.isFeminine("LearnWord"))
    }
}
