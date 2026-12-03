package com.akashicrecords.sync

import android.Manifest
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.os.Build
import androidx.core.app.NotificationCompat
import androidx.core.app.NotificationManagerCompat
import androidx.core.content.ContextCompat
import com.akashicrecords.MainActivity
import com.akashicrecords.R
import java.time.Duration
import java.time.Instant
import java.time.LocalDate
import java.time.ZonedDateTime
import java.time.format.DateTimeFormatter
import org.json.JSONObject

// The hub's nightly copy to the external disk (GUIDE-REPRISE.md §7, risk 15: an unplugged disk warned nobody).
// « Dernière sauvegarde : hier à 03:12 » on the Serveur screen; past [LIMIT] without a good copy (or never one) a
// warning line there and a notification once a day. Same rule and words as the PC (AkashicRecords.Sync/BackupAlert.cs).
// The line and the warning come from last_ok_at, so a hub that only has GET /server still gets them; the daily check
// reads GET /server/backup and stays quiet on a hub from before that route.
object BackupAlert {
    val LIMIT: Duration = Duration.ofDays(2)
    private const val CHANNEL = "server"
    private const val PREFS = "akashic_backup_alert"
    private const val KEY_DAY = "checkedDay"
    private const val NOTIFICATION_ID = 4200

    fun lastOk(b: JSONObject): Instant? = b.str("last_ok_at")?.let { s ->
        runCatching { Instant.parse(s) }.getOrNull() ?: runCatching { java.time.OffsetDateTime.parse(s).toInstant() }.getOrNull()
    }

    /** « Dernière sauvegarde : hier à 03:12 », « … : jamais ». */
    fun lastLine(b: JSONObject, now: ZonedDateTime = ZonedDateTime.now()): String =
        "Dernière sauvegarde : " + (lastOk(b)?.let { whenAt(it, now) } ?: "jamais")

    /** The warning, or null while the last good copy is recent enough. */
    fun warning(b: JSONObject, now: Instant = Instant.now()): String? {
        val hint = if (b.optString("state") == "failed") "(la copie échoue : voir l'écran Serveur)" else "(disque débranché ?)"
        val t = lastOk(b) ?: return "La sauvegarde du serveur n'a encore jamais eu lieu $hint"
        val age = Duration.between(t, now)
        if (age <= LIMIT) return null
        return "La sauvegarde du serveur n'a pas eu lieu depuis ${age.toDays()} jours $hint"
    }

    /** "à l'instant", "il y a 5 min", "aujourd'hui à 03:12", "hier à 03:12", "le 24/11 à 03:30". */
    fun whenAt(t: Instant, now: ZonedDateTime): String {
        val ago = Duration.between(t, now.toInstant())
        val local = t.atZone(now.zone)
        val hm = DateTimeFormatter.ofPattern("HH:mm").format(local)
        val today: LocalDate = now.toLocalDate()
        return when {
            ago.toMinutes() < 1 -> "à l'instant"
            ago.toMinutes() < 60 -> "il y a ${ago.toMinutes()} min"
            local.toLocalDate() == today -> "aujourd'hui à $hm"
            local.toLocalDate() == today.minusDays(1) -> "hier à $hm"
            else -> "le ${DateTimeFormatter.ofPattern("dd/MM").format(local)} à $hm"
        }
    }

    /**
     * Once a day, after a sync run reached the hub (SyncService.run): asks GET /server/backup and notifies when the
     * last good copy is too old. A hub without the route (404) counts as checked, quietly; an unreachable one is
     * tried again at the next run. Never from a profile slot (the sync does not run there).
     */
    fun checkDaily(context: Context, url: String, token: String) {
        val prefs = context.getSharedPreferences(PREFS, Context.MODE_PRIVATE)
        val today = LocalDate.now().toString()
        if (prefs.getString(KEY_DAY, null) == today) return
        val b = try {
            HubClient(url, token).serverBackup()
        } catch (e: Exception) {
            return // out of reach: the next run tries again
        }
        prefs.edit().putString(KEY_DAY, today).apply()
        val text = b?.let { warning(it) } ?: return
        notify(context, text)
    }

    private fun notify(context: Context, text: String) {
        if (Build.VERSION.SDK_INT >= 33 &&
            ContextCompat.checkSelfPermission(context, Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED
        ) return
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
            context.getSystemService(NotificationManager::class.java).createNotificationChannel(
                NotificationChannel(CHANNEL, "Serveur", NotificationManager.IMPORTANCE_DEFAULT).apply {
                    description = "Sauvegarde du serveur en retard (disque débranché…)"
                },
            )
        }
        val open = PendingIntent.getActivity(
            context, NOTIFICATION_ID,
            Intent(context, MainActivity::class.java).apply {
                flags = Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_SINGLE_TOP
                putExtra(com.akashicrecords.calendar.Reminders.EXTRA_SECTION, com.akashicrecords.Launch.SERVER)
            },
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE,
        )
        val n = NotificationCompat.Builder(context, CHANNEL)
            .setSmallIcon(R.drawable.ic_server)
            .setContentTitle("Sauvegarde du serveur")
            .setContentText(text)
            .setStyle(NotificationCompat.BigTextStyle().bigText(text))
            .setContentIntent(open)
            .setAutoCancel(true)
            .build()
        NotificationManagerCompat.from(context).notify(NOTIFICATION_ID, n)
    }
}
