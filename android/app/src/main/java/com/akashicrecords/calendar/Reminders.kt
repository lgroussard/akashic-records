package com.akashicrecords.calendar

import android.Manifest
import android.app.AlarmManager
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.os.Build
import androidx.core.app.NotificationCompat
import androidx.core.app.NotificationManagerCompat
import androidx.core.content.ContextCompat
import androidx.work.CoroutineWorker
import androidx.work.ExistingPeriodicWorkPolicy
import androidx.work.ExistingWorkPolicy
import androidx.work.OneTimeWorkRequestBuilder
import androidx.work.PeriodicWorkRequestBuilder
import androidx.work.WorkManager
import androidx.work.WorkerParameters
import com.akashicrecords.MainActivity
import com.akashicrecords.R
import com.akashicrecords.data.AkashicDatabase
import java.time.LocalDate
import java.time.LocalDateTime
import java.time.LocalTime
import java.time.ZoneId
import java.util.concurrent.TimeUnit
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock

// Phone version of the desktop calendar toasts (MainWindow.CheckCalendarReminders):
//   * a morning summary of today's agenda, once a day (from 08:00);
//   * a reminder per item at its lead time (per kind, desktop defaults), birthdays on the day at
//     09:00 as a heads-up notification; a timed event announced days ahead once more an hour
//     before it starts; a ticket with a time an hour before it leaves, as a heads-up too.
// Runs in WorkManager every 15 minutes (so a reminder can be a few minutes late), right after an
// edit, and on an alarm armed for the next reminder (the phone asleep delays the periodic work by
// hours). Notified occurrences are remembered so each one pings once.
object Reminders {
    private const val CHANNEL_AGENDA = "agenda"
    private const val CHANNEL_BIRTHDAYS = "birthdays"
    private const val CHANNEL_DEPARTURES = "departures"
    private const val PREFS = "akashic_reminders"
    private const val KEY_NOTIFIED = "notified"
    private const val KEY_SUMMARY_DAY = "summaryDay"
    private const val KEY_SUMMARY_AT = "summaryAt"
    private const val SUMMARY_HOUR = 8
    private const val KEY_SNOOZED = "snoozed"

    // The two buttons of a reminder notification, handled by ReminderAlarmReceiver.
    const val ACTION_SNOOZE = "com.akashicrecords.reminder.SNOOZE"
    const val ACTION_SEEN = "com.akashicrecords.reminder.SEEN"
    const val EXTRA_PING = "akashic.ping"

    const val EXTRA_SECTION = "akashic.section"
    const val EXTRA_DATE = "akashic.date"

    fun schedule(context: Context) {
        ensureChannels(context)
        WorkManager.getInstance(context).enqueueUniquePeriodicWork(
            "akashic-reminders",
            ExistingPeriodicWorkPolicy.KEEP,
            PeriodicWorkRequestBuilder<ReminderWorker>(15, TimeUnit.MINUTES).build(),
        )
    }

    // After an add/edit: a reminder due now fires without waiting for the next period.
    fun checkNow(context: Context) {
        WorkManager.getInstance(context).enqueueUniqueWork(
            "akashic-reminders-now",
            ExistingWorkPolicy.REPLACE,
            OneTimeWorkRequestBuilder<ReminderWorker>().build(),
        )
    }

    private fun ensureChannels(context: Context) {
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.O) return
        val nm = context.getSystemService(NotificationManager::class.java)
        nm.createNotificationChannel(
            NotificationChannel(CHANNEL_AGENDA, "Calendrier", NotificationManager.IMPORTANCE_DEFAULT).apply {
                description = "Programme du jour et rappels d'événements"
            },
        )
        nm.createNotificationChannel(
            // HIGH: shown as a pop-up over whatever is on screen.
            NotificationChannel(CHANNEL_BIRTHDAYS, "Anniversaires", NotificationManager.IMPORTANCE_HIGH).apply {
                description = "Le jour d'un anniversaire"
            },
        )
        nm.createNotificationChannel(
            NotificationChannel(CHANNEL_DEPARTURES, "Départs (billets)", NotificationManager.IMPORTANCE_HIGH).apply {
                description = "Une heure avant l'heure d'un billet"
            },
        )
    }

    // The worker and the alarm can land together: one check at a time, or both would notify.
    private val checking = Mutex()

    suspend fun check(context: Context) = checking.withLock {
        ensureChannels(context)
        val db = AkashicDatabase.default(context) // default-mode data even when the process is in a profile slot
        val prefs = context.getSharedPreferences(PREFS, Context.MODE_PRIVATE)
        val notified = prefs.getStringSet(KEY_NOTIFIED, emptySet())!!.toMutableSet()
        val now = LocalDateTime.now()
        val today = now.toLocalDate()

        // Morning summary, once per day.
        var summaryAt = prefs.getString(KEY_SUMMARY_AT, null)?.let { runCatching { LocalDateTime.parse(it) }.getOrNull() }
        if (prefs.getString(KEY_SUMMARY_DAY, null) != today.toString() && now.toLocalTime() >= LocalTime.of(SUMMARY_HOUR, 0)) {
            val todays = Agenda.range(db, today, today)
            prefs.edit().putString(KEY_SUMMARY_DAY, today.toString()).putString(KEY_SUMMARY_AT, now.toString()).apply()
            summaryAt = now
            if (todays.isNotEmpty()) notifySummary(context, todays)
        }

        val leads = ReminderLeads.load(context) // « Rappels », this phone's lead per kind
        val items = Agenda.range(db, today, today.plusDays(35))
        for (item in items) for ((n, at) in item.reminderTimes(leads).withIndex()) {
            val key = item.notifiedKey(at)
            // notificationKey: what was stored before the reminder time became part of the key.
            if (key in notified || (n == 0 && item.notificationKey in notified)) continue
            if (at > now) continue
            // Covered by today's summary if it was already due when the summary went out.
            val coveredBySummary = item.date == today && summaryAt != null && summaryAt.toLocalDate() == today && at <= summaryAt
            notified += key
            if (coveredBySummary && item.source != AgendaSource.Birthday) continue
            // Long past (phone off for hours): mark quietly, it is not a reminder any more —
            // except a birthday, which still pops up for as long as it is that day.
            val birthdayToday = item.source == AgendaSource.Birthday && item.date == today
            if (at < now.minusHours(3) && !birthdayToday) continue
            // A ticket whose hour has passed (phone off until then): nothing left to catch.
            if (item.source == AgendaSource.Ticket && at.plusMinutes(leads.ticket.coerceAtLeast(0).toLong()) < now) continue
            notifyItem(context, item)
        }

        // Keys older than two days are dropped so the set cannot grow forever.
        val cutoff = today.minusDays(2)
        notified.removeAll { k -> runCatching { LocalDate.parse(k.substringAfterLast(':')) < cutoff }.getOrDefault(true) }
        prefs.edit().putStringSet(KEY_NOTIFIED, notified).apply()

        // « Plus tard (1 h) »: the snoozed ones whose hour has come are shown again, as they were.
        // One whose item was deleted or moved to another day meanwhile is dropped.
        val (due, waiting) = ReminderPing.splitDue(prefs.getStringSet(KEY_SNOOZED, emptySet())!!, now)
        for (ping in stillThere(due) { day -> Agenda.range(db, day, day).map { it.notificationKey.hashCode() }.toSet() }) post(context, ping.copy(dueAt = null))
        prefs.edit().putStringSet(KEY_SNOOZED, waiting.map { it.encode() }.toSet()).apply()

        armAlarm(context, ReminderPing.nextWake(nextReminderAt(items, now, leads), waiting))
    }

    /** The snoozed pings whose item is still in the agenda on their day ([keysOn]: the ids of a day's items, as
     * [notifyItem] gives them); one deleted (in the bin) or moved to another day since is left out. */
    internal suspend fun stillThere(due: List<ReminderPing>, keysOn: suspend (LocalDate) -> Set<Int>): List<ReminderPing> {
        val byDay = mutableMapOf<LocalDate, Set<Int>>()
        return due.filter { p -> p.id in byDay.getOrPut(p.date) { keysOn(p.date) } }
    }

    /** « Plus tard (1 h) » on a notification: it goes away and comes back in an hour. */
    suspend fun snooze(context: Context, ping: ReminderPing) {
        NotificationManagerCompat.from(context).cancel(ping.id)
        checking.withLock {
            val prefs = context.getSharedPreferences(PREFS, Context.MODE_PRIVATE)
            val saved = prefs.getStringSet(KEY_SNOOZED, emptySet())!!
                .filter { ReminderPing.decode(it)?.id != ping.id }.toMutableSet()
            saved += ping.copy(dueAt = LocalDateTime.now().plusMinutes(ReminderPing.SNOOZE_MINUTES)).encode()
            prefs.edit().putStringSet(KEY_SNOOZED, saved).apply()
        }
        check(context) // re-arms the alarm for it
    }

    // The periodic work is put off for hours while the phone sleeps (Doze): the next reminder also
    // gets an alarm that goes through it. Exact (the app holds USE_EXACT_ALARM, SCHEDULE_EXACT_ALARM
    // before Android 13) so a reminder is on time; if the phone refuses exact alarms, an inexact one
    // (a few minutes late at worst). Every check re-arms it, so it follows the notifications and the
    // edits; nothing left to remind: no alarm.
    private fun armAlarm(context: Context, at: LocalDateTime?) {
        val alarms = context.getSystemService(AlarmManager::class.java)
        val intent = PendingIntent.getBroadcast(
            context, 0, Intent(context, ReminderAlarmReceiver::class.java),
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE,
        )
        if (at == null) { alarms.cancel(intent); return }
        val ms = at.atZone(ZoneId.systemDefault()).toInstant().toEpochMilli()
        runCatching {
            if (Build.VERSION.SDK_INT < 31 || alarms.canScheduleExactAlarms()) alarms.setExactAndAllowWhileIdle(AlarmManager.RTC_WAKEUP, ms, intent)
            else alarms.setAndAllowWhileIdle(AlarmManager.RTC_WAKEUP, ms, intent)
        }.onFailure { alarms.setAndAllowWhileIdle(AlarmManager.RTC_WAKEUP, ms, intent) }
    }

    private fun canNotify(context: Context) =
        Build.VERSION.SDK_INT < 33 ||
            ContextCompat.checkSelfPermission(context, Manifest.permission.POST_NOTIFICATIONS) == PackageManager.PERMISSION_GRANTED

    private fun openCalendar(context: Context, date: LocalDate, requestCode: Int, section: String = "Calendrier"): PendingIntent {
        val intent = Intent(context, MainActivity::class.java).apply {
            flags = Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_SINGLE_TOP
            putExtra(EXTRA_SECTION, section)
            putExtra(EXTRA_DATE, date.toString())
        }
        return PendingIntent.getActivity(context, requestCode, intent, PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE)
    }

    private fun line(item: AgendaItem) =
        listOf(item.timeText, (if (item.source == AgendaSource.Ticket) "🎫 " else "") + item.title, item.subtitle).filter { it.isNotBlank() }.joinToString(" · ")

    private fun notifySummary(context: Context, items: List<AgendaItem>) {
        if (!canNotify(context)) return
        val style = NotificationCompat.InboxStyle()
        items.take(6).forEach { style.addLine(line(it)) }
        if (items.size > 6) style.setSummaryText("+${items.size - 6}")
        val n = NotificationCompat.Builder(context, CHANNEL_AGENDA)
            .setSmallIcon(R.drawable.ic_calendar)
            .setContentTitle("Aujourd'hui")
            .setContentText(items.joinToString(", ") { it.title })
            .setStyle(style)
            .setContentIntent(openCalendar(context, items.first().date, 0))
            .setAutoCancel(true)
            .build()
        NotificationManagerCompat.from(context).notify(1000, n)
    }

    private fun notifyItem(context: Context, item: AgendaItem) {
        val birthday = item.source == AgendaSource.Birthday
        val ticket = item.source == AgendaSource.Ticket
        val whenText = when (item.date) {
            LocalDate.now() -> if (item.timeText.isNotEmpty()) "Aujourd'hui à ${item.timeText}" else "Aujourd'hui"
            LocalDate.now().plusDays(1) -> "Demain" + if (item.timeText.isNotEmpty()) " à ${item.timeText}" else ""
            else -> "Le ${item.date.dayOfMonth}/${item.date.monthValue}" + if (item.timeText.isNotEmpty()) " à ${item.timeText}" else ""
        }
        val text = listOf(whenText, item.subtitle).filter { it.isNotBlank() }.joinToString(" · ")
        post(
            context,
            ReminderPing(
                id = item.notificationKey.hashCode(),
                kind = if (birthday) ReminderPing.Kind.Birthday else if (ticket) ReminderPing.Kind.Ticket else ReminderPing.Kind.Event,
                title = item.title,
                text = text,
                date = item.date,
                // A ticket's reminder opens the tickets of the day, ready to show.
                section = if (ticket) com.akashicrecords.Launch.TICKETS else "Calendrier",
            ),
        )
    }

    // A reminder notification, with « Plus tard (1 h) » and « Vu ».
    private fun post(context: Context, ping: ReminderPing) {
        if (!canNotify(context)) return
        val birthday = ping.kind == ReminderPing.Kind.Birthday
        val ticket = ping.kind == ReminderPing.Kind.Ticket
        val n = NotificationCompat.Builder(context, if (birthday) CHANNEL_BIRTHDAYS else if (ticket) CHANNEL_DEPARTURES else CHANNEL_AGENDA)
            .setSmallIcon(if (birthday) R.drawable.ic_cake else R.drawable.ic_calendar)
            .setContentTitle(if (birthday) "🎂 ${ping.title}" else if (ticket) "🎫 ${ping.title}" else ping.title)
            .setContentText(ping.text)
            .setPriority(if (birthday || ticket) NotificationCompat.PRIORITY_HIGH else NotificationCompat.PRIORITY_DEFAULT)
            .setCategory(if (birthday || ticket) NotificationCompat.CATEGORY_REMINDER else NotificationCompat.CATEGORY_EVENT)
            .setContentIntent(openCalendar(context, ping.date, ping.id, ping.section))
            .addAction(0, "Plus tard (1 h)", action(context, ACTION_SNOOZE, ping))
            .addAction(0, "Vu", action(context, ACTION_SEEN, ping))
            .setAutoCancel(true)
            .build()
        NotificationManagerCompat.from(context).notify(ping.id, n)
    }

    private fun action(context: Context, action: String, ping: ReminderPing): PendingIntent =
        PendingIntent.getBroadcast(
            context, ping.id,
            Intent(context, ReminderAlarmReceiver::class.java).setAction(action).putExtra(EXTRA_PING, ping.encode()),
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE,
        )
}

class ReminderWorker(context: Context, params: WorkerParameters) : CoroutineWorker(context, params) {
    override suspend fun doWork(): Result {
        Reminders.check(applicationContext)
        // Same cadence keeps the home-screen widgets current (agenda of the day, journal page).
        com.akashicrecords.widgets.Widgets.refreshAll(applicationContext)
        return Result.success()
    }
}

// The alarm of the next reminder (Reminders.armAlarm), and the phone restarting, which drops it:
// both run the check, which notifies what is due and arms the following one. Also the notification's
// buttons: « Vu » just puts it away, « Plus tard (1 h) » brings it back in an hour.
class ReminderAlarmReceiver : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent) {
        val ping = intent.getStringExtra(Reminders.EXTRA_PING)?.let(ReminderPing::decode)
        if (intent.action == Reminders.ACTION_SEEN) {
            ping?.let { NotificationManagerCompat.from(context).cancel(it.id) }
            return
        }
        val pending = goAsync()
        CoroutineScope(Dispatchers.IO).launch {
            try {
                if (intent.action == Reminders.ACTION_SNOOZE && ping != null) Reminders.snooze(context.applicationContext, ping)
                else Reminders.check(context.applicationContext)
            } finally {
                pending.finish()
            }
        }
    }
}
