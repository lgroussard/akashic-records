package com.akashicrecords

import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import androidx.core.content.pm.ShortcutInfoCompat
import androidx.core.content.pm.ShortcutManagerCompat
import androidx.core.graphics.drawable.IconCompat
import com.akashicrecords.calendar.Reminders
import com.akashicrecords.data.Modules
import com.akashicrecords.widgets.WidgetCatalog

/**
 * What lives outside the app follows the module switches of this phone (Réglages → Modules): a module switched off
 * also switches off its launcher shortcuts (long press on the app icon), its pinned home icons (greyed out by the
 * launcher, with a message) and its widgets (gone from the picker; placed copies stop loading). Switched back on, they
 * come back — a widget only if it was the module that switched it off, not the user in Réglages → Widgets.
 */
object ModuleLinks {
    /** A launcher shortcut (long press on the app icon). They used to be static (res/xml/shortcuts.xml), which can't be
     * switched off at run time. Android keeps a pinned copy of a removed static shortcut as "immutable": the app may
     * no longer publish, enable or disable anything under its id (the whole call is refused), so these use new ids
     * ([legacy] = the old static id, still disabled/enabled one by one for a pinned dynamic copy made in between). */
    data class Shortcut(val id: String, val short: Int, val long: Int, val iconRes: Int, val section: String, val tab: String?, val module: String?, val legacy: String? = null)

    val shortcuts = listOf(
        Shortcut("search", R.string.sc_search_short, R.string.sc_search_long, R.drawable.pin_search, Launch.SEARCH, null, null),
        Shortcut("sc_poetry", R.string.sc_poetry_short, R.string.sc_poetry_long, R.drawable.pin_poetry, "Art", "Poetry", "Art.Poetry", "poetry"),
        Shortcut("sc_calendar", R.string.sc_calendar_short, R.string.sc_calendar_long, R.drawable.pin_calendar, "Calendrier", null, "Calendrier", "calendar"),
        Shortcut("sc_music", R.string.sc_music_short, R.string.sc_music_long, R.drawable.pin_music, "Musique", "Library", "Musique", "music"),
        Shortcut("sc_downloads", R.string.sc_download_short, R.string.sc_download_long, R.drawable.pin_download, "Musique", "Downloads", "Musique", "downloads"),
        Shortcut("sc_reading", R.string.sc_reading_short, R.string.sc_reading_long, R.drawable.pin_reading, "Lecture", null, "Lecture", "reading"),
        Shortcut("sc_tickets", R.string.sc_tickets_short, R.string.sc_tickets_long, R.drawable.pin_tickets, Launch.TICKETS, null, "Calendrier", "tickets"),
    )

    /** Whether something tied to [module] (null = always there) is on with these modules off. */
    fun isOn(disabled: Set<String>, module: String?) = module == null || Modules.isEnabled(disabled, module)

    private const val PREFS = "module_links"
    private const val MODULE_OFF_WIDGETS = "moduleOffWidgets" // receivers this switched off (class names)
    private const val OFF_MESSAGE = "Module désactivé dans les réglages"

    /** Off the main thread, at start and after every module switch; never in a profile slot (its switches are its own). */
    fun apply(context: Context, disabled: Set<String>) {
        runCatching { applyShortcuts(context, disabled) }
        runCatching { applyWidgets(context, disabled) }
    }

    // Every call on its own (and one id at a time to switch off or on): an id Android refuses (an old pinned static
    // shortcut) costs only itself, never the long-press menu.
    private fun applyShortcuts(context: Context, disabled: Set<String>) {
        val (on, off) = shortcuts.partition { isOn(disabled, it.module) }
        val (iconsOn, iconsOff) = HomeIcons.all.partition { isOn(disabled, it.module) }
        val offIds = off.flatMap { listOfNotNull(it.id, it.legacy) } + iconsOff.map { it.id }
        for (id in offIds) runCatching { ShortcutManagerCompat.disableShortcuts(context, listOf(id), OFF_MESSAGE) }
        // Pinned copies switched off earlier come back (enabling one that is not pinned does nothing).
        val pinnedOff = runCatching {
            ShortcutManagerCompat.getShortcuts(context, ShortcutManagerCompat.FLAG_MATCH_PINNED).filter { !it.isEnabled }.map { it.id }.toSet()
        }.getOrDefault(emptySet())
        val back = on.flatMap { s -> listOfNotNull(s.id, s.legacy).filter { it in pinnedOff }.map { build(context, s, it) } } +
            iconsOn.filter { it.id in pinnedOff }.map { HomeIcons.info(context, it) }
        for (info in back) runCatching { ShortcutManagerCompat.enableShortcuts(context, listOf(info)) }
        val max = runCatching { ShortcutManagerCompat.getMaxShortcutCountPerActivity(context) }.getOrDefault(4).coerceAtLeast(1)
        runCatching { ShortcutManagerCompat.setDynamicShortcuts(context, on.take(max).map { build(context, it) }) }
    }

    private fun build(context: Context, s: Shortcut, id: String = s.id): ShortcutInfoCompat {
        val intent = Intent(context, MainActivity::class.java).apply {
            action = Intent.ACTION_VIEW
            putExtra(Reminders.EXTRA_SECTION, s.section)
            s.tab?.let { putExtra(Launch.EXTRA_TAB, it) }
        }
        return ShortcutInfoCompat.Builder(context, id)
            .setShortLabel(context.getString(s.short))
            .setLongLabel(context.getString(s.long))
            .setIcon(IconCompat.createWithResource(context, s.iconRes))
            .setRank(shortcuts.indexOf(s))
            .setIntent(intent)
            .build()
    }

    private fun applyWidgets(context: Context, disabled: Set<String>) {
        val prefs = context.getSharedPreferences(PREFS, Context.MODE_PRIVATE)
        val mine = prefs.getStringSet(MODULE_OFF_WIDGETS, null)?.toMutableSet() ?: mutableSetOf()
        val pm = context.packageManager
        for (e in WidgetCatalog.all) {
            val name = e.receiver.name
            val component = ComponentName(context, e.receiver)
            val enabled = pm.getComponentEnabledSetting(component) != PackageManager.COMPONENT_ENABLED_STATE_DISABLED
            if (!isOn(disabled, e.module)) {
                if (enabled) { WidgetCatalog.setEnabled(context, e, false); mine += name }
            } else if (name in mine) {
                WidgetCatalog.setEnabled(context, e, true)
                mine -= name
            }
        }
        prefs.edit().putStringSet(MODULE_OFF_WIDGETS, mine).apply()
    }
}
