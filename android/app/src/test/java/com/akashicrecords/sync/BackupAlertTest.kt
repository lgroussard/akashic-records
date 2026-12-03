package com.akashicrecords.sync

import java.time.ZoneId
import java.time.ZonedDateTime
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test

// Same words and rule as the PC (AkashicRecords.Sync/BackupAlert.cs, checked in the hub smoke test, scenario 16b).
class BackupAlertTest {
    private val paris = ZoneId.of("Europe/Paris")
    private val now = ZonedDateTime.of(2026, 12, 3, 10, 0, 0, 0, paris)

    private fun at(y: Int, m: Int, d: Int, h: Int, min: Int, state: String = "ok") =
        JSONObject().put("state", state).put("last_ok_at", ZonedDateTime.of(y, m, d, h, min, 0, 0, paris).toInstant().toString())

    @Test fun lastLine() {
        assertEquals("Dernière sauvegarde : hier à 03:12", BackupAlert.lastLine(at(2026, 12, 2, 3, 12), now))
        assertEquals("Dernière sauvegarde : aujourd'hui à 03:31", BackupAlert.lastLine(at(2026, 12, 3, 3, 31), now))
        assertEquals("Dernière sauvegarde : le 24/11 à 03:30", BackupAlert.lastLine(at(2026, 11, 24, 3, 30), now))
        // backup.sh before its first good copy: an empty last_ok_at; an old hub: null.
        assertEquals("Dernière sauvegarde : jamais", BackupAlert.lastLine(JSONObject().put("state", "absent").put("last_ok_at", ""), now))
        assertEquals("Dernière sauvegarde : jamais", BackupAlert.lastLine(JSONObject().put("state", "unknown").put("last_ok_at", JSONObject.NULL), now))
    }

    @Test fun warning() {
        assertNull(BackupAlert.warning(at(2026, 12, 1, 11, 0), now.toInstant())) // 1 day 23 h: not yet
        assertEquals(
            "La sauvegarde du serveur n'a pas eu lieu depuis 3 jours (disque débranché ?)",
            BackupAlert.warning(at(2026, 11, 30, 3, 12, "absent"), now.toInstant()),
        )
        assertEquals(
            "La sauvegarde du serveur n'a pas eu lieu depuis 2 jours (la copie échoue : voir l'écran Serveur)",
            BackupAlert.warning(at(2026, 12, 1, 3, 0, "failed"), now.toInstant()),
        )
        assertEquals(
            "La sauvegarde du serveur n'a encore jamais eu lieu (disque débranché ?)",
            BackupAlert.warning(JSONObject().put("state", "unknown"), now.toInstant()),
        )
    }
}
