package com.akashicrecords.widgets

import android.content.ComponentName
import android.content.Context
import android.content.pm.PackageManager

// Every Akashic widget, so each can be switched on/off in Réglages → Widgets. Switching one off
// disables its receiver: it disappears from the launcher's widget picker (and an already placed
// copy stops loading). Default: all on.
object WidgetCatalog {
    // [module]: the module key (data/Modules.kt) it shows; switched off on this phone, the widget is too (ModuleLinks).
    data class Entry(val label: String, val description: String, val receiver: Class<*>, val module: String)

    val all = listOf(
        Entry("Agenda", "Programme du jour et prochains anniversaires", AgendaWidgetReceiver::class.java, "Calendrier"),
        Entry("Journal", "La page du jour du journal personnel", JournalWidgetReceiver::class.java, "Journaux.Personal"),
        Entry("Poésie", "Un poème du jour, présenté comme une page", PoemWidgetReceiver::class.java, "Art.Poetry"),
        Entry("Recettes", "Le plat de la semaine, à cuisiner d'un geste", RecipeWidgetReceiver::class.java, "Journaux.Recipes"),
        Entry("Courses", "La liste de courses, à cocher d'un geste", ShoppingWidgetReceiver::class.java, "Journaux.Recipes"),
        Entry("Notes", "Les dernières notes, et une nouvelle en un geste", NotesWidgetReceiver::class.java, "Journaux.Notes"),
        Entry("Musique", "Lecture en cours, suivant, téléchargement", MusicWidgetReceiver::class.java, "Musique"),
        Entry("Collections", "Un film « À voir » pour ce soir", WatchlistWidgetReceiver::class.java, "Collections.Watchlist"),
        Entry("Organisation", "Projets actifs et rappels", OrganisationWidgetReceiver::class.java, "Organisation"),
        Entry("Archives", "Une photo souvenir du jour", PhotoWidgetReceiver::class.java, "Archives.Photos"),
        Entry("Mots croisés", "La grille en cours, à reprendre d'un geste", CrosswordWidgetReceiver::class.java, "Jeux.Crosswords"),
        Entry("Billet", "Les billets du jour, chacun à ouvrir d'un geste", TicketWidgetReceiver::class.java, "Calendrier"),
        // Its games each follow their own switch (Jeux.Mots, .Cuisine, .Observations, .Vers): off together, the section is off.
        Entry("Défi", "Une question de tes jeux d'apprentissage, à répondre d'un geste", DefiWidgetReceiver::class.java, "Jeux"),
    )

    fun isEnabled(context: Context, e: Entry): Boolean =
        context.packageManager.getComponentEnabledSetting(ComponentName(context, e.receiver)) !=
            PackageManager.COMPONENT_ENABLED_STATE_DISABLED

    fun setEnabled(context: Context, e: Entry, enabled: Boolean) {
        context.packageManager.setComponentEnabledSetting(
            ComponentName(context, e.receiver),
            if (enabled) PackageManager.COMPONENT_ENABLED_STATE_ENABLED else PackageManager.COMPONENT_ENABLED_STATE_DISABLED,
            PackageManager.DONT_KILL_APP,
        )
    }
}
