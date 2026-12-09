package com.akashicrecords

import android.content.Context
import android.content.Intent
import androidx.core.content.pm.ShortcutInfoCompat
import androidx.core.content.pm.ShortcutManagerCompat
import androidx.core.graphics.drawable.IconCompat
import com.akashicrecords.calendar.Reminders

// Colored home-screen icons that open one section directly (pinned shortcuts). The launcher asks
// for confirmation, then the icon sits on the home screen like an app.
// [module]: the module key (data/Modules.kt) it opens; switched off on this phone, the icon is greyed out
// (ModuleLinks) and not offered. null = always there. [item]: an item opened at once (Launch.EXTRA_ITEM).
object HomeIcons {
    data class Icon(
        val id: String, val label: String, val description: String, val iconRes: Int, val glyphRes: Int, val color: Long,
        val section: String, val tab: String?, val module: String? = null, val item: Int? = null,
    )

    val all = listOf(
        Icon("pin_journal", "Journal", "La page du jour du journal", R.drawable.pin_journal, R.drawable.g_white_journal, 0xFF4A78E0, "Journaux", "Personal", "Journaux.Personal"),
        Icon("pin_recipes", "Recettes", "Les recettes", R.drawable.pin_recipes, R.drawable.g_white_recipes, 0xFFD9774A, "Journaux", "Recipes", "Journaux.Recipes"),
        // The shopping list lives in Recettes (the « Courses » widget opens it the same way).
        Icon("pin_shopping", "Courses", "La liste de courses", R.drawable.pin_shopping, R.drawable.g_white_shopping, 0xFF4FA36A, "Journaux", "Recipes", "Journaux.Recipes",
            com.akashicrecords.journaux.OPEN_SHOPPING),
        Icon("pin_notes", "Notes", "Les notes rapides", R.drawable.pin_notes, R.drawable.g_white_notes, 0xFFD9A92E, "Journaux", "Notes", "Journaux.Notes"),
        Icon("pin_music", "Musique", "Ta bibliothèque musicale", R.drawable.pin_music, R.drawable.g_white_music, 0xFFF06CA8, "Musique", "Library", "Musique"),
        Icon("pin_poetry", "Poésie", "Le recueil de poésie", R.drawable.pin_poetry, R.drawable.g_white_poetry, 0xFF9B7BFF, "Art", "Poetry", "Art.Poetry"),
        // The Art section (in "Plus" by default): poetry, artistic archive, references.
        Icon("pin_art", "Art", "Poésie, archive artistique, références", R.drawable.pin_art, R.drawable.g_white_art, 0xFFE0607E, "Art", null, "Art"),
        Icon("pin_calendar", "Calendrier", "Le planning et les événements", R.drawable.pin_calendar, R.drawable.g_white_calendar, 0xFF34C77B, "Calendrier", null, "Calendrier"),
        Icon("pin_reading", "Lecture", "Reprendre le livre en cours", R.drawable.pin_reading, R.drawable.g_white_book, 0xFFE8A33D, "Lecture", null, "Lecture"),
        // Opens today's tickets (or the next ones) straight away, full screen.
        Icon("pin_tickets", "Billets", "Tes billets du jour", R.drawable.pin_tickets, R.drawable.g_white_ticket, 0xFF5B8DEF, Launch.TICKETS, null, "Calendrier"),
        // « Rechercher »: the search over everything on the phone, at once.
        Icon("pin_search", "Rechercher", "Chercher dans tout Akashic", R.drawable.pin_search, R.drawable.g_white_search, 0xFF7A6FD0, Launch.SEARCH, null),
        // « Agrandir »: pick photos of the phone, the PC or the server upscales them (needs the phone paired).
        Icon("pin_upscale", "Agrandir", "Agrandir des photos du téléphone", R.drawable.pin_upscale, R.drawable.g_white_upscale, 0xFFEF7B45, Launch.UPSCALE, null),
    ) +
        // One per game of the Jeux section, opening the game itself: label, colour and glyph come from games.GAMES.
        com.akashicrecords.games.GAMES.filter { it.homeIconId.isNotEmpty() }.map { g -> // a game without its own icon (Vers) has none
            Icon(g.homeIconId, g.label, g.description, g.pinRes, g.glyphRes, g.color, "Jeux", g.key, "Jeux.${g.key}")
        }

    fun supported(context: Context) = ShortcutManagerCompat.isRequestPinShortcutSupported(context)

    // False when the launcher does not support it.
    fun pin(context: Context, icon: Icon): Boolean {
        if (!supported(context)) return false
        return ShortcutManagerCompat.requestPinShortcut(context, info(context, icon), null)
    }

    fun info(context: Context, icon: Icon): ShortcutInfoCompat {
        val intent = Intent(context, MainActivity::class.java).apply {
            action = Intent.ACTION_VIEW
            putExtra(Reminders.EXTRA_SECTION, icon.section)
            icon.tab?.let { putExtra(Launch.EXTRA_TAB, it) }
            icon.item?.let { putExtra(Launch.EXTRA_ITEM, it) }
        }
        return ShortcutInfoCompat.Builder(context, icon.id)
            .setShortLabel(icon.label)
            .setLongLabel(icon.description)
            .setIcon(IconCompat.createWithResource(context, icon.iconRes))
            .setIntent(intent)
            .build()
    }
}
