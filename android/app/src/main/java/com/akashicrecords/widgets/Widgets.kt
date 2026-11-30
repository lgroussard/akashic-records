package com.akashicrecords.widgets

import android.content.Context
import android.content.Intent
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.produceState
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.datastore.preferences.core.Preferences
import androidx.datastore.preferences.core.intPreferencesKey
import androidx.datastore.preferences.core.longPreferencesKey
import androidx.datastore.preferences.core.stringPreferencesKey
import androidx.glance.GlanceId
import androidx.glance.GlanceModifier
import androidx.glance.action.ActionParameters
import androidx.glance.appwidget.GlanceAppWidget
import androidx.glance.appwidget.GlanceAppWidgetManager
import androidx.glance.appwidget.action.ActionCallback
import androidx.glance.appwidget.cornerRadius
import androidx.glance.appwidget.provideContent
import androidx.glance.appwidget.updateAll
import com.akashicrecords.data.ConfigStore
import androidx.glance.appwidget.state.getAppWidgetState
import androidx.glance.appwidget.state.updateAppWidgetState
import androidx.glance.background
import androidx.glance.currentState
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.compositionLocalOf
import androidx.compose.ui.unit.Dp
import androidx.glance.layout.Box
import androidx.glance.layout.Row
import androidx.glance.layout.fillMaxHeight
import androidx.glance.layout.width
import androidx.glance.layout.Column
import androidx.glance.layout.ColumnScope
import androidx.glance.layout.fillMaxSize
import androidx.glance.layout.padding
import androidx.glance.state.GlanceStateDefinition
import androidx.glance.state.PreferencesGlanceStateDefinition
import androidx.glance.text.FontWeight
import androidx.glance.text.Text
import androidx.glance.text.TextStyle
import androidx.glance.unit.ColorProvider
import com.akashicrecords.Launch
import com.akashicrecords.MainActivity
import com.akashicrecords.calendar.Reminders
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import java.time.LocalDate

// Home-screen widgets: put them on the first page of the launcher and a swipe to that page shows
// Akashic (Android does not let apps take over the left-most "feed" page itself). Same dark
// palette as the app; each widget opens the matching section.
internal object W {
    /** The current widget's material (see [Material]): its background and inks. */
    val bg: ColorProvider @Composable get() = ColorProvider(LocalMaterial.current.bg ?: Color.Transparent)
    /** Inner tiles, rules and tracks (a step off the background). */
    val tile: ColorProvider @Composable get() = ColorProvider(LocalMaterial.current.tile)
    val text: ColorProvider @Composable get() = ColorProvider(LocalMaterial.current.text)
    val muted: ColorProvider @Composable get() = ColorProvider(LocalMaterial.current.muted)
    val faint: ColorProvider @Composable get() = ColorProvider(LocalMaterial.current.faint)
    val accent: ColorProvider @Composable get() = ColorProvider(LocalMaterial.current.accent)

    fun open(context: Context, section: String, tab: String? = null) =
        Intent(context, MainActivity::class.java).apply {
            action = Intent.ACTION_VIEW
            flags = Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_SINGLE_TOP
            putExtra(Reminders.EXTRA_SECTION, section)
            if (tab != null) putExtra(Launch.EXTRA_TAB, tab)
        }
}

// Per-widget state (Glance preferences): a refresh tick, and the ↻ count of the day.
internal val TICK = longPreferencesKey("tick")
internal val SHIFT = intPreferencesKey("shift")
internal val SHIFT_DAY = stringPreferencesKey("shiftDay")

private fun shiftOf(prefs: Preferences?): Int =
    if (prefs?.get(SHIFT_DAY) == LocalDate.now().toString()) prefs[SHIFT] ?: 0 else 0

// Base of every Akashic widget. Data is (re)loaded inside the composition, keyed on the widget
// state: a state change (↻, a refresh, the player) re-renders with fresh data. Loading it once
// before provideContent — the first version — left widgets frozen while their session lived.
abstract class AkashicWidget<D> : GlanceAppWidget() {
    override val stateDefinition: GlanceStateDefinition<*> = PreferencesGlanceStateDefinition

    abstract suspend fun load(context: Context, shift: Int): D

    @Composable
    abstract fun Content(context: Context, data: D)

    /** The same data in the « Classique » look (Réglages → Style des widgets): the widgets as they first were. */
    @Composable
    abstract fun Classic(context: Context, data: D)

    override suspend fun provideGlance(context: Context, id: GlanceId) {
        val prefs = runCatching { getAppWidgetState(context, PreferencesGlanceStateDefinition, id) }.getOrNull()
        val initial = withContext(Dispatchers.IO) { load(context, shiftOf(prefs)) }
        provideContent {
            val tick = currentState(TICK) ?: 0L
            val shift = shiftOf(currentState<Preferences>())
            val data by produceState(initial, tick, shift) {
                value = withContext(Dispatchers.IO) { load(context, shift) }
            }
            // Read on every render (a style change bumps TICK, see Widgets.restyleAll), not kept from the first one.
            if (classicLook(context)) InMaterial(Material.CLASSIC) { Classic(context, data) } else Content(context, data)
        }
    }
}

/** Réglages → Style des widgets is « Classique » on this phone. */
internal fun classicLook(context: Context): Boolean = ConfigStore.widgetStyle(context) == ConfigStore.WIDGET_STYLE_CLASSIC

/**
 * What a widget is made of, so each one is an object of its own on the home screen rather than one more dark card:
 * its background ([bg] null: none, the text sits on the wallpaper), its inks and its corners.
 */
internal data class Material(
    val bg: Color?, val text: Color, val muted: Color, val faint: Color, val accent: Color, val tile: Color, val radius: Dp,
    /** A transparent margin around the object: the launcher's rounded clip (One UI clips every widget) then falls on
     *  nothing, and paper keeps its square corners. 9dp clears a ~30dp launcher radius (r × (1 − 1/√2)). */
    val inset: Dp = 0.dp,
) {
    // Readability: every ink is at least ~4.5:1 on its own background, "faint" included (it carries real text).
    companion object {
        /** The app's dark card (Billets, and what has no material of its own). */
        val DARK = Material(Color(0xF216162A), Color(0xFFECECF4), Color(0xFFA0A0BD), Color(0xFF8A8AA6), Color(0xFF5B8CFF), Color(0xFF23233D), 20.dp)
        /** Agenda: smoked glass over the wallpaper, white type (readable on any wallpaper, light and busy included). */
        val WALLPAPER = Material(Color(0xA6000000), Color.White, Color(0xF2FFFFFF), Color(0xD9FFFFFF), Color.White, Color(0x33FFFFFF), 24.dp)
        /** Journal: a cream page, ink-blue serif, blue rules, a red margin. */
        val PAPER = Material(Color(0xFFF5EEE0), Color(0xFF2B2B3A), Color(0xFF3A3F5A), Color(0xFF6A6A7C), Color(0xFFD96B6B), Color(0x8C9CB8D8), 6.dp, inset = 9.dp)
        /** Notes: yellow sticky notes on the wallpaper. */
        val STICKY = Material(null, Color(0xFF3A3310), Color(0xFF4A4218), Color(0xFF6A5E28), Color(0xFFFFD54F), Color(0xFFFFE26E), 2.dp, inset = 9.dp)
        /** Courses: a till receipt, typewriter ink. */
        val RECEIPT = Material(Color(0xFFFCFCF8), Color(0xFF1E1E1E), Color(0xFF555555), Color(0xFF8A8A8A), Color(0xFF1E1E1E), Color(0xFFE5E5E0), 0.dp, inset = 9.dp)
        /** Photo: a polaroid. */
        val POLAROID = Material(Color(0xFFFAFAF7), Color(0xFF2E2E3C), Color(0xFF5A5A6A), Color(0xFF7A7A88), Color(0xFF3A3A4A), Color(0xFFE8E8E2), 4.dp, inset = 9.dp)
        /** Mots croisés: newsprint, black ink. */
        val NEWSPRINT = Material(Color(0xFFF7F5EF), Color(0xFF1A1A1A), Color(0xFF4A4A4A), Color(0xFF6A6A6A), Color(0xFF1A1A1A), Color(0xFFDDDDD5), 2.dp, inset = 9.dp)
        /** Poème: a black page, white serif. */
        val INK = Material(Color(0xFF0E0E0E), Color.White, Color(0xFFDDDDDD), Color(0xFFA0A0A0), Color.White, Color(0xFF2A2A2A), 0.dp, inset = 9.dp)
        /** Musique: a black pill. */
        val PILL = Material(Color(0xEE121212), Color.White, Color(0xFFBDBDBD), Color(0xFF8A8A8A), Color.White, Color(0xFF2A2A2A), 999.dp)
        /** À voir: the dark of a cinema, a red marquee. */
        val CINEMA = Material(Color(0xFF0B0B0B), Color.White, Color(0xFFC8C8C8), Color(0xFF999999), Color(0xFFFF5A5F), Color(0xFF1E1E1E), 8.dp)
        /** Organisation: a light grey board, slate ink. */
        val BOARD = Material(Color(0xFFECEFF1), Color(0xFF263238), Color(0xFF455A64), Color(0xFF607D8B), Color(0xFF37474F), Color(0xFFCFD8DC), 16.dp)
        /** Recette: the dish's photo, framed in near black. */
        val PLATE = Material(Color(0xFF141414), Color.White, Color(0xFFCCCCCC), Color(0xFF888888), Color.White, Color(0xFF2A2A2A), 14.dp)
        /** « Classique »: the original dark card shared by every widget, its inks as they were. */
        val CLASSIC = Material(Color(0xF216162A), Color(0xFFECECF4), Color(0xFFA0A0BD), Color(0xFF6F6F8C), Color(0xFF5B8CFF), Color(0xFF23233D), 20.dp)
    }
}

internal val LocalMaterial = compositionLocalOf { Material.DARK }

/**
 * The frame of a widget, in its [material]: background and corners (none for a material without background).
 * [padded] false: the content goes edge to edge (a photo).
 */
@Composable
internal fun WidgetCard(
    material: Material = Material.DARK, modifier: GlanceModifier = GlanceModifier, padded: Boolean = true,
    content: @Composable ColumnScope.() -> Unit,
) {
    CompositionLocalProvider(LocalMaterial provides material) {
        val frame = if (material.bg != null) GlanceModifier.fillMaxSize().background(W.bg).cornerRadius(material.radius) else GlanceModifier.fillMaxSize()
        InsetBox(material) {
            Box(frame.then(modifier)) {
                Column(GlanceModifier.fillMaxSize().then(if (padded) GlanceModifier.padding(horizontal = 14.dp, vertical = 12.dp) else GlanceModifier), content = content)
            }
        }
    }
}

/** The transparent margin of [material] (see [Material.inset]) around [content]. */
@Composable
internal fun InsetBox(material: Material, content: @Composable () -> Unit) {
    if (material.inset > 0.dp) Box(GlanceModifier.fillMaxSize().padding(material.inset)) { content() } else content()
}

/** Runs [content] in [material] (widgets that draw their own frame). */
@Composable
internal fun InMaterial(material: Material, content: @Composable () -> Unit) = CompositionLocalProvider(LocalMaterial provides material, content = content)

/** « Classique »: the original card, the same for every widget. */
@Composable
internal fun ClassicCard(modifier: GlanceModifier = GlanceModifier, content: @Composable ColumnScope.() -> Unit) =
    WidgetCard(Material.CLASSIC, modifier, content = content)

/** « Classique »: the original title, in the accent colour. */
@Composable
internal fun ClassicHeader(text: String, modifier: GlanceModifier = GlanceModifier) {
    Text(text, style = TextStyle(color = W.accent, fontSize = 12.sp, fontWeight = FontWeight.Bold), modifier = modifier)
}

/** A small, quiet label (what the widget is), not a coloured title. */
@Composable
internal fun WidgetHeader(text: String, modifier: GlanceModifier = GlanceModifier) {
    Text(text.uppercase(), style = TextStyle(color = W.muted, fontSize = 11.sp, fontWeight = FontWeight.Bold), modifier = modifier)
}

// Day-stable pick, shifted by the ↻ count; heavier items come up more often.
internal fun <T> pickOfDay(items: List<T>, shift: Int, weight: (T) -> Int = { 1 }): T? {
    if (items.isEmpty()) return null
    val pool = items.flatMap { item -> List(weight(item).coerceAtLeast(1)) { item } }
    // Distinct picks while shifting: step through the pool, skipping repeats of the same item.
    val start = Math.floorMod(LocalDate.now().toEpochDay().toInt() * 31, pool.size)
    val order = (pool.indices).map { pool[(start + it) % pool.size] }.distinct()
    return order[Math.floorMod(shift, order.size)]
}

// Re-renders widgets with fresh data (after edits, on leaving the app, from the reminder worker,
// from the player).
object Widgets {
    private suspend fun <W : GlanceAppWidget> bump(context: Context, cls: Class<W>, widget: W) {
        runCatching {
            GlanceAppWidgetManager(context).getGlanceIds(cls).forEach { id ->
                updateAppWidgetState(context, id) { it[TICK] = System.nanoTime() }
                widget.update(context, id)
            }
        }
    }

    suspend fun refreshMusic(context: Context) = bump(context, MusicWidget::class.java, MusicWidget())

    suspend fun refreshShopping(context: Context) = bump(context, ShoppingWidget::class.java, ShoppingWidget())

    suspend fun refreshNotes(context: Context) = bump(context, NotesWidget::class.java, NotesWidget())

    // The next-ticket widget (its alarm, a ticket added / changed / synced). No widget placed: no alarm left behind.
    suspend fun refreshTicket(context: Context) {
        if (!NextTicket.hasWidget(context)) { NextTicket.arm(context, null); return }
        bump(context, TicketWidget::class.java, TicketWidget())
    }

    // Réglages → Style des widgets changed: every placed widget redrawn now, in the new look (TICK bumped so a widget
    // whose session is still running renders again, then updateAll on each).
    suspend fun restyleAll(context: Context) {
        val all: List<Pair<Class<out GlanceAppWidget>, GlanceAppWidget>> = listOf(
            AgendaWidget::class.java to AgendaWidget(), JournalWidget::class.java to JournalWidget(),
            MusicWidget::class.java to MusicWidget(), PoemWidget::class.java to PoemWidget(),
            RecipeWidget::class.java to RecipeWidget(), ShoppingWidget::class.java to ShoppingWidget(),
            NotesWidget::class.java to NotesWidget(), WatchlistWidget::class.java to WatchlistWidget(),
            OrganisationWidget::class.java to OrganisationWidget(), PhotoWidget::class.java to PhotoWidget(),
            CrosswordWidget::class.java to CrosswordWidget(), TicketWidget::class.java to TicketWidget(),
        )
        all.forEach { (cls, widget) ->
            runCatching {
                GlanceAppWidgetManager(context).getGlanceIds(cls).forEach { id ->
                    updateAppWidgetState(context, id) { it[TICK] = System.nanoTime() }
                }
                widget.updateAll(context)
            }
        }
    }

    suspend fun refreshAll(context: Context) {
        bump(context, AgendaWidget::class.java, AgendaWidget())
        bump(context, JournalWidget::class.java, JournalWidget())
        refreshMusic(context)
        bump(context, PoemWidget::class.java, PoemWidget())
        bump(context, RecipeWidget::class.java, RecipeWidget())
        refreshShopping(context)
        refreshNotes(context)
        bump(context, WatchlistWidget::class.java, WatchlistWidget())
        bump(context, OrganisationWidget::class.java, OrganisationWidget())
        bump(context, PhotoWidget::class.java, PhotoWidget())
        bump(context, CrosswordWidget::class.java, CrosswordWidget())
        refreshTicket(context)
    }
}

internal val WIDGET_KEY = ActionParameters.Key<String>("widget")

// ↻ on a "du jour" widget: next item for today, on that widget only.
class ShuffleAction : ActionCallback {
    override suspend fun onAction(context: Context, glanceId: GlanceId, parameters: ActionParameters) {
        updateAppWidgetState(context, glanceId) { prefs ->
            val today = LocalDate.now().toString()
            val current = if (prefs[SHIFT_DAY] == today) prefs[SHIFT] ?: 0 else 0
            prefs[SHIFT] = current + 1
            prefs[SHIFT_DAY] = today
        }
        when (parameters[WIDGET_KEY]) {
            "poem" -> PoemWidget().update(context, glanceId)
            "recipe" -> RecipeWidget().update(context, glanceId)
            "watch" -> WatchlistWidget().update(context, glanceId)
            "photo" -> PhotoWidget().update(context, glanceId)
        }
    }
}
