package com.akashicrecords.journaux

import android.app.AlarmManager
import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.media.AudioAttributes
import android.media.RingtoneManager
import android.os.Build
import androidx.core.app.NotificationCompat
import androidx.core.app.NotificationManagerCompat
import com.akashicrecords.R
import com.akashicrecords.slot.ProfileSlot
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import org.json.JSONArray
import org.json.JSONObject

/** A running cooking timer: « Riz », ringing at [endAt] (epoch ms), [totalMs] long in all (for the pie). */
internal data class CookTimer(
    val id: Int,
    val label: String,
    val endAt: Long,
    val totalMs: Long,
    val title: String,
    val step: Int,
    val ringing: Boolean = false,
    // Started in the profile slot: its notifications stay « Minuteur » even when shown from the default space (after a restart).
    val slot: Boolean = false,
) {
    fun leftMs(now: Long): Long = (endAt - now).coerceAtLeast(0)
}

// The timers of cooking mode. Several at once, each in its own notification (a countdown that keeps going with the app
// closed or the phone locked), ringing on an alarm clock like the clock app's (exact, wakes the phone), with
// « Arrêter » / « + 2 min » on the ringing one. Kept in preferences, so a timer outlives the app being closed or
// killed; the screen reads [timers].
// In the profile slot nothing names the recipe outside the app: the notifications say « Minuteur » only.
internal object CookingTimers {
    private const val PREFS = "cooking-timers"
    private const val CHANNEL_RUNNING = "cooking-timers"
    private const val CHANNEL_RING = "cooking-ring"
    private const val NOTIFICATION_BASE = 7300

    const val ACTION_FIRE = "com.akashicrecords.cooking.FIRE"
    const val ACTION_STOP = "com.akashicrecords.cooking.STOP"
    const val ACTION_ADD = "com.akashicrecords.cooking.ADD"
    const val EXTRA_ID = "id"
    const val EXTRA_MINUTES = "minutes"

    private val state = MutableStateFlow<List<CookTimer>>(emptyList())
    val timers: StateFlow<List<CookTimer>> = state
    private var loaded = false

    fun load(context: Context) {
        if (loaded) return
        loaded = true
        val raw = context.getSharedPreferences(PREFS, Context.MODE_PRIVATE).getString("timers", null) ?: return
        state.value = runCatching {
            val a = JSONArray(raw)
            (0 until a.length()).map { i ->
                val o = a.getJSONObject(i)
                CookTimer(
                    o.getInt("id"), o.getString("label"), o.getLong("endAt"), o.getLong("totalMs"),
                    o.optString("title"), o.optInt("step"), o.optBoolean("ringing"), o.optBoolean("slot"),
                )
            }
        }.getOrDefault(emptyList())
    }

    fun start(context: Context, label: String, minutes: Int, title: String, step: Int): CookTimer {
        load(context)
        val ms = minutes * 60_000L
        val t = CookTimer((state.value.maxOfOrNull { it.id } ?: 0) + 1, label, System.currentTimeMillis() + ms, ms, title, step, slot = ProfileSlot.active)
        save(context, state.value + t)
        arm(context, t)
        showRunning(context, t)
        return t
    }

    fun stop(context: Context, id: Int) {
        load(context)
        disarm(context, id)
        NotificationManagerCompat.from(context).cancel(NOTIFICATION_BASE + id)
        save(context, state.value.filter { it.id != id })
    }

    /** More time: on a running timer it adds up, on a ringing one it starts again from now. */
    fun addMinutes(context: Context, id: Int, minutes: Int) {
        load(context)
        val t = state.value.firstOrNull { it.id == id } ?: return
        val now = System.currentTimeMillis()
        val ms = minutes * 60_000L
        val next = if (t.ringing || t.endAt <= now) t.copy(endAt = now + ms, totalMs = ms, ringing = false)
        else t.copy(endAt = t.endAt + ms, totalMs = t.totalMs + ms)
        save(context, state.value.map { if (it.id == id) next else it })
        arm(context, next)
        showRunning(context, next)
    }

    /** The alarm went off (or the screen saw the time run out first). */
    fun fire(context: Context, id: Int) {
        load(context)
        val t = state.value.firstOrNull { it.id == id } ?: return
        if (t.ringing) return
        val ringing = t.copy(ringing = true)
        save(context, state.value.map { if (it.id == id) ringing else it })
        showRinging(context, ringing)
    }

    /** The phone restarted (its alarms and notifications are gone): a timer still running is armed again with its
     * countdown, one that ran out while the phone was off rings now. One that had already rung stays « terminé ». */
    fun rearm(context: Context) {
        load(context)
        val now = System.currentTimeMillis()
        for (t in state.value) when {
            t.ringing -> {}
            t.endAt > now -> { arm(context, t); showRunning(context, t) }
            else -> fire(context, t.id)
        }
    }

    /** False when the phone blocks the app's notifications: the screen then beeps itself. */
    fun notificationsOn(context: Context): Boolean = NotificationManagerCompat.from(context).areNotificationsEnabled()

    private fun save(context: Context, list: List<CookTimer>) {
        state.value = list
        val a = JSONArray()
        for (t in list) a.put(
            JSONObject().put("id", t.id).put("label", t.label).put("endAt", t.endAt).put("totalMs", t.totalMs)
                .put("title", t.title).put("step", t.step).put("ringing", t.ringing).put("slot", t.slot),
        )
        context.getSharedPreferences(PREFS, Context.MODE_PRIVATE).edit().putString("timers", a.toString()).apply()
    }

    // ---- Alarm

    private fun action(context: Context, action: String, id: Int, minutes: Int = 0, code: Int): PendingIntent =
        PendingIntent.getBroadcast(
            context, NOTIFICATION_BASE * 10 + id * 10 + code,
            Intent(context, CookTimerReceiver::class.java).setAction(action).putExtra(EXTRA_ID, id).putExtra(EXTRA_MINUTES, minutes),
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE,
        )

    private fun openApp(context: Context): PendingIntent? =
        context.packageManager.getLaunchIntentForPackage(context.packageName)
            ?.addFlags(Intent.FLAG_ACTIVITY_SINGLE_TOP or Intent.FLAG_ACTIVITY_REORDER_TO_FRONT)
            ?.let { PendingIntent.getActivity(context, NOTIFICATION_BASE, it, PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE) }

    // An alarm clock (exact even asleep, like the clock app) when Android lets the app; else as close as it allows.
    private fun arm(context: Context, t: CookTimer) {
        val alarms = context.getSystemService(AlarmManager::class.java)
        val fire = action(context, ACTION_FIRE, t.id, code = 0)
        runCatching {
            if (Build.VERSION.SDK_INT < 31 || alarms.canScheduleExactAlarms()) {
                alarms.setAlarmClock(AlarmManager.AlarmClockInfo(t.endAt, openApp(context)), fire)
            } else {
                alarms.setAndAllowWhileIdle(AlarmManager.RTC_WAKEUP, t.endAt, fire)
            }
        }.onFailure { alarms.setAndAllowWhileIdle(AlarmManager.RTC_WAKEUP, t.endAt, fire) }
    }

    private fun disarm(context: Context, id: Int) =
        context.getSystemService(AlarmManager::class.java).cancel(action(context, ACTION_FIRE, id, code = 0))

    // ---- Notifications

    private fun ensureChannels(context: Context) {
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.O) return
        val nm = context.getSystemService(NotificationManager::class.java)
        nm.createNotificationChannel(
            NotificationChannel(CHANNEL_RUNNING, "Minuteurs en cours", NotificationManager.IMPORTANCE_LOW).apply {
                description = "Le temps qui reste, en cuisine"
                setShowBadge(false)
            },
        )
        nm.createNotificationChannel(
            NotificationChannel(CHANNEL_RING, "Minuteur terminé", NotificationManager.IMPORTANCE_HIGH).apply {
                description = "Sonne quand un minuteur arrive à zéro"
                setSound(
                    RingtoneManager.getDefaultUri(RingtoneManager.TYPE_ALARM) ?: RingtoneManager.getDefaultUri(RingtoneManager.TYPE_NOTIFICATION),
                    AudioAttributes.Builder().setUsage(AudioAttributes.USAGE_ALARM).setContentType(AudioAttributes.CONTENT_TYPE_SONIFICATION).build(),
                )
                enableVibration(true)
                lockscreenVisibility = Notification.VISIBILITY_PUBLIC
            },
        )
    }

    private fun label(t: CookTimer) = if (ProfileSlot.active || t.slot) "Minuteur" else t.label
    private fun subtitle(t: CookTimer) = if (ProfileSlot.active || t.slot || t.title.isBlank()) null else "${t.title} · étape ${t.step + 1}"

    private fun showRunning(context: Context, t: CookTimer) {
        if (!notificationsOn(context)) return
        ensureChannels(context)
        val n = NotificationCompat.Builder(context, CHANNEL_RUNNING)
            .setSmallIcon(R.drawable.ic_timer)
            .setContentTitle(label(t))
            .setContentText(listOfNotNull("sonne à " + java.text.SimpleDateFormat("HH:mm", java.util.Locale.FRENCH).format(java.util.Date(t.endAt)), subtitle(t)).joinToString(" · "))
            .setWhen(t.endAt).setShowWhen(true).setUsesChronometer(true).setChronometerCountDown(true)
            .setOngoing(true).setOnlyAlertOnce(true).setSilent(true)
            .setCategory(NotificationCompat.CATEGORY_STOPWATCH)
            .setVisibility(NotificationCompat.VISIBILITY_PUBLIC)
            .setContentIntent(openApp(context))
            .addAction(0, "Arrêter", action(context, ACTION_STOP, t.id, code = 1))
            .addAction(0, "+ 1 min", action(context, ACTION_ADD, t.id, 1, code = 2))
            .build()
        runCatching { NotificationManagerCompat.from(context).notify(NOTIFICATION_BASE + t.id, n) }
    }

    private fun showRinging(context: Context, t: CookTimer) {
        if (!notificationsOn(context)) return
        ensureChannels(context)
        val stop = action(context, ACTION_STOP, t.id, code = 3)
        val n = NotificationCompat.Builder(context, CHANNEL_RING)
            .setSmallIcon(R.drawable.ic_timer)
            .setContentTitle("${label(t)} · c'est l'heure")
            .setContentText(subtitle(t))
            .setPriority(NotificationCompat.PRIORITY_MAX)
            .setCategory(NotificationCompat.CATEGORY_ALARM)
            .setVisibility(NotificationCompat.VISIBILITY_PUBLIC)
            .setContentIntent(openApp(context))
            .setDeleteIntent(stop) // swiped away: stopped
            .setTimeoutAfter(10 * 60_000L) // rings at most ten minutes; the timer stays « terminé » in the app
            .addAction(0, "Arrêter", stop)
            .addAction(0, "+ 2 min", action(context, ACTION_ADD, t.id, 2, code = 4))
            .build()
            .apply { flags = flags or Notification.FLAG_INSISTENT } // the sound repeats until answered
        runCatching { NotificationManagerCompat.from(context).notify(NOTIFICATION_BASE + t.id, n) }
    }
}

/** The alarm of a timer and the buttons of its notification. */
class CookTimerReceiver : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent) {
        val id = intent.getIntExtra(CookingTimers.EXTRA_ID, -1).takeIf { it >= 0 } ?: return
        when (intent.action) {
            CookingTimers.ACTION_FIRE -> CookingTimers.fire(context, id)
            CookingTimers.ACTION_STOP -> CookingTimers.stop(context, id)
            CookingTimers.ACTION_ADD -> CookingTimers.addMinutes(context, id, intent.getIntExtra(CookingTimers.EXTRA_MINUTES, 1))
        }
    }
}

/** After a restart of the phone: the timers armed again (CookingTimers.rearm). Apart from [CookTimerReceiver], which
 * stays closed to other apps (this one has to be open for the system's BOOT_COMPLETED). */
class CookTimerBootReceiver : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent) {
        if (intent.action != Intent.ACTION_BOOT_COMPLETED) return
        CookingTimers.rearm(context.applicationContext)
    }
}
