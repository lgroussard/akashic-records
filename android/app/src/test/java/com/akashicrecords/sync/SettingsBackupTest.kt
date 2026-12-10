package com.akashicrecords.sync

import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

// « Reprendre les réglages » leaves per-book reading state out: book ids differ on a reinstalled phone.
class SettingsBackupTest {
    @Test
    fun perBookReadingStateStaysOut() {
        assertFalse(SettingsBackup.keeps("akashic_config", "reading_bookmarks_12"))
        assertFalse(SettingsBackup.keeps("akashic_config", "reading_tier_asked"))
        assertFalse(SettingsBackup.keeps("akashic_config", "LectureOpenBook"))
        assertTrue(SettingsBackup.keeps("akashic_config", "reading_volume_keys"))
        assertTrue(SettingsBackup.keeps("akashic_config", "DisabledModules"))
        assertTrue(SettingsBackup.keeps("akashic_reminders", "lead_birthday"))
        assertFalse(SettingsBackup.keeps("other_file", "x"))
    }
}
