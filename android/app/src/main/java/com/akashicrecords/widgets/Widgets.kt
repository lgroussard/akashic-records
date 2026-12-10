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
// Akashic (Android does not let apps take over the left-most "feed" page itself). « Nouveau » (Réglages → Style des
// widgets): each widget in its own section's look, light or dark after « Thème »; « Classique »: the original dark
// cards. Each widget opens the matching section.
internal object W {
    /** The current widget's material (see [Material]): its background and inks, as a day / night pair when the
     *  widget follows the system (« Thème » = Comme le système), so the launcher swaps them by itself. */
    val bg: ColorProvider @Composable get() = pick { it.bg ?: Color.Transparent }
    /** Inner tiles, rules and tracks (a step off the background). */
    val tile: ColorProvider @Composable get() = pick { it.tile }
    val text: ColorProvider @Composable get() = pick { it.text }
    val muted: ColorProvider @Composable get() = pick { it.muted }
    val faint: ColorProvider @Composable get() = pick { it.faint }
    val accent: ColorProvider @Composable get() = pick { it.accent }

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
            // Read on every render (a style or theme change bumps TICK, see Widgets.restyleAll), not kept from the first one.
            // Its module switched off on this phone (ModuleLinks): a short "off" card instead, the widget stays placed.
            if (WidgetCatalog.moduleOff(context, this@AkashicWidget.javaClass)) {
                ModuleOffCard(context, classicLook(context))
            } else if (classicLook(context)) {
                CompositionLocalProvider(LocalTheme provides WidgetTheme.FIXED_DARK) { InMaterial(Material.CLASSIC) { Classic(context, data) } }
            } else {
                CompositionLocalProvider(LocalTheme provides widgetTheme(context)) { Content(context, data) }
            }
        }
    }
}

/** A widget whose module is switched off on this phone: says so, in either look. */
@Composable
private fun ModuleOffCard(context: Context, classic: Boolean) {
    val body: @Composable ColumnScope.() -> Unit = {
        Text("Module désactivé", style = TextStyle(color = W.text, fontSize = 14.sp, fontWeight = FontWeight.Bold))
        Text("Réactivez-le dans Réglages → Modules.", style = TextStyle(color = W.muted, fontSize = 12.sp))
    }
    if (classic) {
        CompositionLocalProvider(LocalTheme provides WidgetTheme.FIXED_DARK) { ClassicCard(content = body) }
    } else {
        CompositionLocalProvider(LocalTheme provides widgetTheme(context)) { WidgetCard(Material.DARK, content = body) }
    }
}

/** Réglages → Style des widgets is « Classique » on this phone. */
internal fun classicLook(context: Context): Boolean = ConfigStore.widgetStyle(context) == ConfigStore.WIDGET_STYLE_CLASSIC

/**
 * How the « Nouveau » widgets pick light or dark, from « Thème » (ConfigStore.APP_THEME): fixed light, fixed dark, or
 * both at once ([SYSTEM]: every colour is a day / night pair the launcher resolves itself, so the widgets follow the
 * system dark mode without being redrawn — on Android 12+; below, the pair is resolved at each redraw).
 */
internal enum class WidgetTheme { FIXED_LIGHT, FIXED_DARK, SYSTEM }

internal fun widgetTheme(context: Context): WidgetTheme = when (ConfigStore.appTheme(context)) {
    ConfigStore.APP_THEME_LIGHT -> WidgetTheme.FIXED_LIGHT
    ConfigStore.APP_THEME_DARK -> WidgetTheme.FIXED_DARK
    else -> WidgetTheme.SYSTEM
}

/** Dark right now (for what cannot be a day / night pair: a bitmap drawn in several colours, the crossword grid). */
internal fun widgetIsDark(context: Context): Boolean = when (widgetTheme(context)) {
    WidgetTheme.FIXED_LIGHT -> false
    WidgetTheme.FIXED_DARK -> true
    WidgetTheme.SYSTEM -> (context.resources.configuration.uiMode and android.content.res.Configuration.UI_MODE_NIGHT_MASK) ==
        android.content.res.Configuration.UI_MODE_NIGHT_YES
}

internal val LocalTheme = compositionLocalOf { WidgetTheme.FIXED_DARK }

/** A colour of the current widget's section, [light] by day and [dark] by night (see [WidgetTheme]). */
@Composable
internal fun dn(light: Color, dark: Color): ColorProvider = when (LocalTheme.current) {
    WidgetTheme.FIXED_LIGHT -> ColorProvider(light)
    WidgetTheme.FIXED_DARK -> ColorProvider(dark)
    WidgetTheme.SYSTEM -> if (light == dark) ColorProvider(light) else androidx.glance.color.ColorProvider(day = light, night = dark)
}

/** Same as [dn], from ARGB longs (the section tokens are written that way). */
@Composable
internal fun dn(light: Long, dark: Long): ColorProvider = dn(Color(light), Color(dark))

/** A fixed colour, the same in both themes (sections designed dark: Archives, Collections, Musique). */
internal fun fixed(argb: Long): ColorProvider = ColorProvider(Color(argb))

@Composable
private inline fun pick(f: (Material) -> Color): ColorProvider {
    val day = LocalMaterial.current
    val night = LocalNightMaterial.current
    return if (night == null) ColorProvider(f(day)) else dn(f(day), f(night))
}

/**
 * What a widget is made of: its background ([bg] null: none, the content sits on the wallpaper), its inks and its
 * corners. « Nouveau »: one light and one dark set per section, from that section's tokens (the style/…Styles.kt files and the
 * approved board mockups-2/Widgets); [ProvideMaterial] picks them after « Thème ».
 */
internal data class Material(
    val bg: Color?, val text: Color, val muted: Color, val faint: Color, val accent: Color, val tile: Color, val radius: Dp,
    /** A transparent margin around the object: the launcher's rounded clip (One UI clips every widget) then falls on
     *  nothing. 9dp clears a ~30dp launcher radius (r × (1 − 1/√2)). */
    val inset: Dp = 0.dp,
) {
    // Readability: every ink is at least ~4.5:1 on its own background, "faint" included (it carries real text).
    companion object {
        /** The app's dark card (what has no material of its own). */
        val DARK = Material(Color(0xF216162A), Color(0xFFECECF4), Color(0xFFA0A0BD), Color(0xFF8A8AA6), Color(0xFF5B8CFF), Color(0xFF23233D), 20.dp)
        /** « Classique »: the original dark card shared by every widget, its inks as they were. */
        // faint #8A8AA8 (was #6F6F8C, 3.7:1): 5.3:1 on the card, as the app's Palette.TextFaint.
        val CLASSIC = Material(Color(0xF216162A), Color(0xFFECECF4), Color(0xFFA0A0BD), Color(0xFF8A8AA8), Color(0xFF5B8CFF), Color(0xFF23233D), 20.dp)

        private val R = 22.dp
        /** Calendrier: white card, navy ink, blue weekday; tile = an event's tint. */
        val AGENDA = Material(Color(0xFFFFFFFF), Color(0xFF14213D), Color(0xFF657595), Color(0xFF667490), Color(0xFF2F5FD0), Color(0xFFEEF3FF), R)
        val AGENDA_DARK = Material(Color(0xFF0E1422), Color(0xFFF3F6FF), Color(0xFF98A1B6), Color(0xFF7D879C), Color(0xFF8FB0FF), Color(0xFF1B2846), R)
        /** Journal: cream page, ink-blue Fraunces, blue rules (tile). */
        val JOURNAL = Material(Color(0xFFF7F1E4), Color(0xFF2B2B3A), Color(0xFF34344A), Color(0xFF6A6A7C), Color(0xFF2F5FD0), Color(0x5A7896BE), R)
        val JOURNAL_DARK = Material(Color(0xFF15151F), Color(0xFFF7F1E4), Color(0xFFEDE5D4), Color(0xFFA09AA8), Color(0xFF8FB0FF), Color(0x337896BE), R)
        /** Poésie « Encre de nuit »: pale vélin by day, blue-black paper by night, moon-white verse, gold ink. */
        val POETRY = Material(Color(0xFFFCFAF5), Color(0xFF1A2238), Color(0xFF2B3450), Color(0xFF6B6F86), Color(0xFF94641C), Color(0xFFEAE6DB), R)
        val POETRY_DARK = Material(Color(0xFF111829), Color(0xFFEDE7D7), Color(0xFFDCD5C4), Color(0xFF9C998F), Color(0xFFDDB86E), Color(0xFF1D2740), R)
        /** Recettes: warm paper, terracotta; tile = the ingredients chip. */
        val RECIPE = Material(Color(0xFFFBF6EF), Color(0xFF3B2416), Color(0xFF836C5A), Color(0xFF836C5A), Color(0xFFB4532A), Color(0xFFEADCCB), R)
        val RECIPE_DARK = Material(Color(0xFF1C1510), Color(0xFFFBF6EF), Color(0xFFA6A09A), Color(0xFFA6A09A), Color(0xFFF09868), Color(0xFF33281F), R)
        /** Courses « Marché »: white card under a slate band, tomato quantities; tile = the rules between lines. */
        val SHOPPING = Material(Color(0xFFFFFFFF), Color(0xFF1E2B22), Color(0xFF6E766A), Color(0xFF6F786B), Color(0xFFB5381F), Color(0xFFECE6D8), R)
        val SHOPPING_DARK = Material(Color(0xFF161E1C), Color(0xFFF4F1E8), Color(0xFF9EA39A), Color(0xFF82877E), Color(0xFFF07A5E), Color(0xFF222C2A), R)
        /** Notes: swatches straight on the wallpaper (no background of their own); accent = the glue strip. */
        val NOTES = Material(null, Color(0xFF3A3220), Color(0xFF5A4E30), Color(0xFF5A4E30), Color(0x0F000000), Color(0xFFFFF1A8), 6.dp, inset = 9.dp)
        val NOTES_DARK = Material(null, Color(0xFFFBF7EC), Color(0xFFEDE5CF), Color(0xFFEDE5CF), Color(0x0FFFFFFF), Color(0xFF3A3318), 6.dp, inset = 9.dp)
        /** Archives (designed dark, the same in both themes): a dark print, warm caption. */
        val PHOTO = Material(Color(0xFF151311), Color(0xFFF5E9DA), Color(0xFFA8977F), Color(0xFFA8977F), Color(0xFFF0A35E), Color(0xFF26221E), R)
        /** Mots croisés: newsprint white / ink black. */
        val CROSSWORD = Material(Color(0xFFFFFFFF), Color(0xFF111111), Color(0xFF555555), Color(0xFF767676), Color(0xFF1E4FB0), Color(0xFFE5E5E5), R)
        val CROSSWORD_DARK = Material(Color(0xFF121417), Color(0xFFF2F2F0), Color(0xFFA3A6AA), Color(0xFF8A8E93), Color(0xFF8FB0FF), Color(0xFF23262B), R)
        /** Collections (designed dark, the same in both themes): cinema black, red marquee. */
        val CINEMA = Material(Color(0xFF0A0A0A), Color.White, Color(0xFFC8C8C8), Color(0xFFA0A0A0), Color(0xFFF06A6E), Color(0xFF1E1E1E), R)
        /** Musique (designed dark, the same in both themes): a plum-night pill. */
        val MUSIC = Material(Color(0xFF1A0F17), Color.White, Color(0xFFE7C9DA), Color(0xFFB79AAB), Color.White, Color(0xFF3A1530), 999.dp)
        /** Organisation: sage board; tile = the progress track. */
        val ORGANISATION = Material(Color(0xFFF4F5F2), Color(0xFF1E2A22), Color(0xFF3A463E), Color(0xFF5F6A62), Color(0xFF2F6B4F), Color(0xFFE1E4DE), R)
        val ORGANISATION_DARK = Material(Color(0xFF111A14), Color(0xFFF4F5F2), Color(0xFFD6DCD5), Color(0xFF9FA8A0), Color(0xFF7FC29E), Color(0xFF1E2A22), R)
        /** Billets: cream ticket, coloured head (accent); tile = the perforation. */
        val TICKET = Material(Color(0xFFFFFDF7), Color(0xFF2A241A), Color(0xFF766B56), Color(0xFF7D725E), Color(0xFF0D8175), Color(0xFFD8CDB6), 18.dp)
        val TICKET_DARK = Material(Color(0xFF25211A), Color(0xFFFFFDF7), Color(0xFFA7A196), Color(0xFF8E887D), Color(0xFF109A8C), Color(0xFF3F382C), 18.dp)
    }
}

internal val LocalMaterial = compositionLocalOf { Material.DARK }

/** The night set of the current widget when its colours are day / night pairs ([WidgetTheme.SYSTEM]); null otherwise. */
internal val LocalNightMaterial = compositionLocalOf<Material?> { null }

/** Provides [light] / [dark] as the current material, resolved against « Thème » ([LocalTheme]). [dark] null: one set. */
@Composable
internal fun ProvideMaterial(light: Material, dark: Material?, content: @Composable () -> Unit) {
    val theme = LocalTheme.current
    val day = if (theme == WidgetTheme.FIXED_DARK && dark != null) dark else light
    val night = if (theme == WidgetTheme.SYSTEM) dark else null
    CompositionLocalProvider(LocalMaterial provides day, LocalNightMaterial provides night, content = content)
}

/**
 * The frame of a widget, in its [material] ([dark]: its night set): background and corners (none for a material
 * without background). [padded] false: the content goes edge to edge (a photo).
 */
@Composable
internal fun WidgetCard(
    material: Material = Material.DARK, modifier: GlanceModifier = GlanceModifier, padded: Boolean = true,
    dark: Material? = null,
    content: @Composable ColumnScope.() -> Unit,
) {
    ProvideMaterial(material, dark) {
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

/** Runs [content] in [material] (widgets that draw their own frame); [dark]: its night set. */
@Composable
internal fun InMaterial(material: Material, dark: Material? = null, content: @Composable () -> Unit) = ProvideMaterial(material, dark, content)

/** « Classique »: the original card, the same for every widget. */
@Composable
internal fun ClassicCard(modifier: GlanceModifier = GlanceModifier, content: @Composable ColumnScope.() -> Unit) =
    WidgetCard(Material.CLASSIC, modifier, content = content)

/** « Classique »: the original title, in the accent colour. */
@Composable
internal fun ClassicHeader(text: String, modifier: GlanceModifier = GlanceModifier) {
    Text(text, style = TextStyle(color = W.accent, fontSize = 12.sp, fontWeight = FontWeight.Bold), modifier = modifier)
}

/** A small label in capitals (what the widget is), in the section's accent (or [color]). */
@Composable
internal fun WidgetHeader(text: String, modifier: GlanceModifier = GlanceModifier, color: ColorProvider? = null) {
    Text(text.uppercase(), style = TextStyle(color = color ?: W.accent, fontSize = 12.sp, fontWeight = FontWeight.Bold), modifier = modifier, maxLines = 1)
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

    // « Défi » (after a tap in it: a choice, Voir, Suivant).
    suspend fun refreshDefi(context: Context) = bump(context, DefiWidget::class.java, DefiWidget())

    suspend fun refreshShopping(context: Context) = bump(context, ShoppingWidget::class.java, ShoppingWidget())

    suspend fun refreshNotes(context: Context) = bump(context, NotesWidget::class.java, NotesWidget())

    // « Plat de la semaine » (« Autres idées » in the recipes).
    suspend fun refreshRecipes(context: Context) = bump(context, RecipeWidget::class.java, RecipeWidget())

    // « À voir ce soir » (« Autre chose » in Collections, « À voir » changed in the app).
    suspend fun refreshWatchlist(context: Context) = bump(context, WatchlistWidget::class.java, WatchlistWidget())

    // The next-ticket widget (its alarm, a ticket added / changed / synced). No widget placed: no alarm left behind.
    suspend fun refreshTicket(context: Context) {
        if (!NextTicket.hasWidget(context)) { NextTicket.arm(context, null); return }
        bump(context, TicketWidget::class.java, TicketWidget())
    }

    // Réglages → Style des widgets or « Thème » changed: every placed widget redrawn now, in the new look (TICK bumped
    // so a widget whose session is still running renders again, then updateAll on each).
    suspend fun restyleAll(context: Context) {
        val all: List<Pair<Class<out GlanceAppWidget>, GlanceAppWidget>> = listOf(
            AgendaWidget::class.java to AgendaWidget(), JournalWidget::class.java to JournalWidget(),
            MusicWidget::class.java to MusicWidget(), PoemWidget::class.java to PoemWidget(),
            RecipeWidget::class.java to RecipeWidget(), ShoppingWidget::class.java to ShoppingWidget(),
            NotesWidget::class.java to NotesWidget(), WatchlistWidget::class.java to WatchlistWidget(),
            OrganisationWidget::class.java to OrganisationWidget(), PhotoWidget::class.java to PhotoWidget(),
            CrosswordWidget::class.java to CrosswordWidget(), TicketWidget::class.java to TicketWidget(),
            DefiWidget::class.java to DefiWidget(),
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
        refreshDefi(context)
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
            // One shift for the phone (FilmPickShift), shared with « Autre chose » in Collections: every film widget moves.
            "watch" -> { com.akashicrecords.collections.FilmPickShift.next(context); Widgets.refreshWatchlist(context) }
            "photo" -> PhotoWidget().update(context, glanceId)
        }
    }
}
