package com.akashicrecords.widgets

import android.content.ComponentName
import android.content.Context
import android.content.pm.PackageManager
import com.akashicrecords.data.Modules

// Every Akashic widget, so each can be switched on/off in Réglages → Widgets. Switching one off
// disables its receiver: it disappears from the launcher's widget picker (and an already placed
// copy stops loading). Default: all on. Only the user's own switch does that: a module switched off keeps the
// receiver on (disabling it makes the launcher delete the placed copies) and its widgets show « Module désactivé ».
object WidgetCatalog {
    // [module]: the module key (data/Modules.kt) it shows; switched off on this phone, the widget shows an "off" card.
    // [widget]: its GlanceAppWidget class (what AkashicWidget looks itself up with).
    data class Entry(val label: String, val description: String, val receiver: Class<*>, val module: String, val widget: Class<*>)

    val all = listOf(
        Entry("Agenda", "Programme du jour et prochains anniversaires", AgendaWidgetReceiver::class.java, "Calendrier", AgendaWidget::class.java),
        Entry("Journal", "La page du jour du journal personnel", JournalWidgetReceiver::class.java, "Journaux.Personal", JournalWidget::class.java),
        Entry("Poésie", "Un poème du jour, présenté comme une page", PoemWidgetReceiver::class.java, "Art.Poetry", PoemWidget::class.java),
        Entry("Recettes", "Le plat de la semaine, à cuisiner d'un geste", RecipeWidgetReceiver::class.java, "Journaux.Recipes", RecipeWidget::class.java),
        Entry("Courses", "La liste de courses, à cocher d'un geste", ShoppingWidgetReceiver::class.java, "Journaux.Recipes", ShoppingWidget::class.java),
        Entry("Notes", "Les dernières notes, et une nouvelle en un geste", NotesWidgetReceiver::class.java, "Journaux.Notes", NotesWidget::class.java),
        Entry("Musique", "Lecture en cours, suivant, téléchargement", MusicWidgetReceiver::class.java, "Musique", MusicWidget::class.java),
        Entry("Collections", "Un film « À voir » pour ce soir", WatchlistWidgetReceiver::class.java, "Collections.Watchlist", WatchlistWidget::class.java),
        Entry("Organisation", "Projets actifs et rappels", OrganisationWidgetReceiver::class.java, "Organisation", OrganisationWidget::class.java),
        Entry("Archives", "Une photo souvenir du jour", PhotoWidgetReceiver::class.java, "Archives.Photos", PhotoWidget::class.java),
        Entry("Mots croisés", "La grille en cours, à reprendre d'un geste", CrosswordWidgetReceiver::class.java, "Jeux.Crosswords", CrosswordWidget::class.java),
        Entry("Billet", "Les billets du jour, chacun à ouvrir d'un geste", TicketWidgetReceiver::class.java, "Calendrier", TicketWidget::class.java),
        // Its games each follow their own switch (Jeux.Mots, .Cuisine, .Observations, .Vers): off together, the section is off.
        Entry("Défi", "Une question de tes jeux d'apprentissage, à répondre d'un geste", DefiWidgetReceiver::class.java, "Jeux", DefiWidget::class.java),
    )

    fun isEnabled(context: Context, e: Entry): Boolean =
        context.packageManager.getComponentEnabledSetting(ComponentName(context, e.receiver)) !=
            PackageManager.COMPONENT_ENABLED_STATE_DISABLED

    /** Réglages → Widgets only (never a module switch: see the top). */
    fun setEnabled(context: Context, e: Entry, enabled: Boolean) {
        context.packageManager.setComponentEnabledSetting(
            ComponentName(context, e.receiver),
            if (enabled) PackageManager.COMPONENT_ENABLED_STATE_ENABLED else PackageManager.COMPONENT_ENABLED_STATE_DISABLED,
            PackageManager.DONT_KILL_APP,
        )
    }

    // The phone's module switches as the widgets see them: written by ModuleLinks (main data only, never from a
    // profile slot, whose switches are its own), read by every widget at each render.
    private const val PREFS = "module_links"
    private const val OFF_MODULES = "widgetOffModules"

    /** Whether the widget of class [widget] belongs to a module that is off in [disabled]. */
    fun moduleOff(disabled: Set<String>, widget: Class<*>): Boolean =
        all.firstOrNull { it.widget == widget }?.let { !Modules.isEnabled(disabled, it.module) } ?: false

    fun moduleOff(context: Context, widget: Class<*>): Boolean =
        moduleOff(context.getSharedPreferences(PREFS, Context.MODE_PRIVATE).getStringSet(OFF_MODULES, null) ?: emptySet(), widget)

    /** Stores the switches; true when the widgets' on/off picture changed (they then need a redraw). */
    fun saveModules(context: Context, disabled: Set<String>): Boolean {
        val prefs = context.getSharedPreferences(PREFS, Context.MODE_PRIVATE)
        val before = prefs.getStringSet(OFF_MODULES, null) ?: emptySet()
        if (before == disabled) return false
        prefs.edit().putStringSet(OFF_MODULES, disabled.toSet()).apply()
        return all.any { moduleOff(before, it.widget) != moduleOff(disabled, it.widget) }
    }
}
