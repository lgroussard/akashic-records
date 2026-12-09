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

    // The server's own disk (hub smoke test scenario 16d, same words on the PC).
    @Test fun health() {
        assertNull(BackupAlert.healthLine(JSONObject().put("state", "ok"), now))
        assertNull(BackupAlert.healthWarning(JSONObject().put("state", "ok"), now.toInstant()))
        fun h(state: String, hoursAgo: Long, message: String? = null) = JSONObject().put("state", "ok").put("health_state", state)
            .put("health_at", now.minusHours(hoursAgo).toInstant().toString()).put("health_summary", "GMK 256GB : 3 % d'usure, 41 °C")
            .put("health_message", message ?: JSONObject.NULL)
        assertEquals("Santé : GMK 256GB : 3 % d'usure, 41 °C (relevé aujourd'hui à 05:00)", BackupAlert.healthLine(h("ok", 5), now))
        assertNull(BackupAlert.healthWarning(h("ok", 5), now.toInstant()))
        assertEquals(
            "Le disque du serveur montre un problème : secteurs remplacés : 8 (contre 0 au relevé précédent)",
            BackupAlert.healthWarning(h("problems", 5, "secteurs remplacés : 8 (contre 0 au relevé précédent)"), now.toInstant()),
        )
        assertEquals("La santé du disque du serveur n'a pas été relevée depuis 4 jours", BackupAlert.healthWarning(h("ok", 96), now.toInstant()))
        assertEquals("La santé du disque du serveur n'a pas pu être lue (smartctl absent)", BackupAlert.healthWarning(h("unavailable", 1, "smartctl absent"), now.toInstant()))
    }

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

    // The monthly check of the disk (hub backup-check.sh), same words as the PC (hub smoke test, scenario 16c).
    private fun check(state: String, d: Int, m: Int = 11, message: String = "") = at(2026, 12, 2, 3, 12)
        .put("check_state", state).put("check_message", message)
        .put("check_at", ZonedDateTime.of(2026, m, d, 5, 31, 0, 0, paris).toInstant().toString())

    @Test fun monthlyCheck() {
        assertNull(BackupAlert.checkLine(at(2026, 12, 2, 3, 12), now))
        assertNull(BackupAlert.checkWarning(at(2026, 12, 2, 3, 12), now.toInstant()))
        assertEquals("Vérification du disque : le 01/12 à 05:31, tout est complet et se relit", BackupAlert.checkLine(check("ok", 1, 12), now))
        assertNull(BackupAlert.checkWarning(check("ok", 1, 12), now.toInstant()))
        assertEquals(
            "La vérification du disque de sauvegarde a trouvé un problème : 2 fichier(s) du catalogue illisible(s)",
            BackupAlert.checkWarning(check("problems", 1, 12, "2 fichier(s) du catalogue illisible(s)"), now.toInstant()),
        )
        assertEquals("Le disque de sauvegarde n'a pas été vérifié depuis 42 jours", BackupAlert.checkWarning(check("ok", 22, 10), now.toInstant()))
        assertEquals(
            "La vérification du disque de sauvegarde a échoué (voir l'écran Serveur)",
            BackupAlert.checkWarning(check("failed", 1, 12), now.toInstant()),
        )
    }
}
