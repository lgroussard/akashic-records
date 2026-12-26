package com.akashicrecords.widgets

import android.content.Context
import android.graphics.Bitmap
import android.net.Uri
import androidx.compose.runtime.Composable
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.glance.GlanceModifier
import androidx.glance.Image
import androidx.glance.ImageProvider
import androidx.glance.action.actionParametersOf
import androidx.glance.action.clickable
import androidx.glance.appwidget.GlanceAppWidgetReceiver
import androidx.glance.appwidget.action.actionRunCallback
import androidx.glance.appwidget.action.actionStartActivity
import androidx.glance.appwidget.cornerRadius
import androidx.glance.appwidget.LinearProgressIndicator
import androidx.glance.background
import androidx.glance.layout.Alignment
import androidx.glance.layout.Box
import androidx.glance.layout.fillMaxHeight
import androidx.glance.layout.Column
import androidx.glance.layout.ContentScale
import androidx.glance.layout.Row
import androidx.glance.layout.Spacer
import androidx.glance.layout.fillMaxSize
import androidx.glance.layout.fillMaxWidth
import androidx.glance.layout.height
import androidx.glance.layout.padding
import androidx.glance.layout.size
import androidx.glance.layout.width
import androidx.glance.text.FontFamily
import androidx.glance.text.FontStyle
import androidx.glance.text.FontWeight
import androidx.glance.text.Text
import androidx.glance.text.TextAlign
import androidx.glance.text.TextStyle
import com.akashicrecords.Launch
import com.akashicrecords.collections.TonightPick
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.data.ConfigStore
import com.akashicrecords.data.Poem
import com.akashicrecords.data.Recipe
import com.akashicrecords.data.WatchlistItem
import com.akashicrecords.journaux.CookStats
import com.akashicrecords.journaux.OPEN_COOK
import com.akashicrecords.journaux.ShoppingParser
import com.akashicrecords.journaux.WeekDishes
import com.akashicrecords.journaux.WeekShift
import com.akashicrecords.journaux.look
import com.akashicrecords.media.MediaFiles

// One widget per section (on top of Agenda, Journal and Musique). Each can be switched on or off
// in Réglages → Widgets. "Du jour" widgets show the same item all day; ↻ moves to the next one.

@Composable
private fun HeaderRow(title: String, shuffleKey: String?, classic: Boolean = false) {
    Row(GlanceModifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
        if (classic) ClassicHeader(title, GlanceModifier.defaultWeight()) else WidgetHeader(title, GlanceModifier.defaultWeight())
        if (shuffleKey != null) ShuffleButton(shuffleKey, if (classic) W.text else W.muted)
    }
}

/** ↻: the next item of the day on this widget (48 dp to touch, the glyph centred in it). */
@Composable
private fun ShuffleButton(key: String, color: androidx.glance.unit.ColorProvider) {
    Box(
        GlanceModifier.size(48.dp).clickable(actionRunCallback<ShuffleAction>(actionParametersOf(WIDGET_KEY to key))),
        contentAlignment = Alignment.Center,
    ) { Text("↻", style = TextStyle(color = color, fontSize = 18.sp)) }
}

private fun openItem(context: Context, section: String, tab: String?, itemId: Int?) =
    W.open(context, section, tab).apply { if (itemId != null) putExtra(Launch.EXTRA_ITEM, itemId) }

private fun cover(context: Context, path: String?, side: Int): Bitmap? =
    path?.let { MediaFiles.resolveDefault(context, it) }?.let { MediaFiles.decode(it, side) }

// ---- Poésie: a poem as a page, with the phone's own formatting ----

data class PoemData(val poem: Poem?, val recueil: String?)

class PoemWidget : AkashicWidget<PoemData>() {
    override suspend fun load(context: Context, shift: Int): PoemData {
        val db = AkashicDatabase.default(context)
        val poem = pickOfDay(runCatching { db.poemDao().getAll() }.getOrDefault(emptyList()).filter { it.Text.isNotBlank() }, shift)
        val recueil = poem?.RecueilId?.let { id -> runCatching { db.recueilDao().getAll() }.getOrNull()?.firstOrNull { it.Id == id }?.Title }
        return PoemData(poem, recueil?.takeIf { it.isNotBlank() })
    }

    // Poésie « Encre de nuit »: blue-black paper at night, pale vélin by day. « POÈME DU JOUR » in gold, the title in
    // Fraunces italic (drawn with the bundled font: the mockup's Cormorant isn't bundled) over a short gold rule, the
    // recueil, then the verses in the system serif with the poem's own phone formatting (they must wrap and scale).
    @Composable
    override fun Content(context: Context, data: PoemData) {
        val poem = data.poem
        WidgetCard(Material.POETRY, GlanceModifier.clickable(actionStartActivity(openItem(context, "Journaux", "Poetry", poem?.Id))), dark = Material.POETRY_DARK) {
            HeaderRow("Poème du jour", if (poem != null) "poem" else null)
            if (poem == null) {
                Text("Aucun poème pour l'instant.", style = TextStyle(color = W.muted, fontSize = 13.sp))
                return@WidgetCard
            }
            Spacer(GlanceModifier.height(6.dp))
            DisplayTitle(context, poem.Title.ifBlank { "Sans titre" }, Face.FRAUNCES_ITALIC, 22f, W.text, maxWidthDp = 290, maxLines = 2)
            Box(GlanceModifier.width(56.dp).height(2.dp).background(W.accent)) {}
            if (data.recueil != null) Text(
                data.recueil, style = TextStyle(color = W.faint, fontSize = 12.sp, fontStyle = FontStyle.Italic, fontFamily = FontFamily.Serif),
                maxLines = 1, modifier = GlanceModifier.padding(top = 3.dp),
            )
            Spacer(GlanceModifier.height(8.dp))
            Verses(poem, W.muted)
        }
    }

    // « Classique »: the same page on the original dark card, the title in the accent colour.
    @Composable
    override fun Classic(context: Context, data: PoemData) {
        val poem = data.poem
        WidgetCard(Material.CLASSIC, GlanceModifier.clickable(actionStartActivity(openItem(context, "Journaux", "Poetry", poem?.Id)))) {
            HeaderRow("Poème du jour", if (poem != null) "poem" else null, classic = true)
            if (poem == null) {
                Text("Aucun poème pour l'instant.", style = TextStyle(color = W.muted, fontSize = 13.sp))
                return@WidgetCard
            }
            Text(
                poem.Title.ifBlank { "Sans titre" },
                style = TextStyle(color = W.text, fontSize = 16.sp, fontWeight = FontWeight.Bold, fontFamily = FontFamily.Serif, textAlign = TextAlign.Center),
                modifier = GlanceModifier.fillMaxWidth().padding(vertical = 4.dp),
                maxLines = 1,
            )
            Verses(poem, W.text)
        }
    }

    @Composable
    private fun Verses(poem: Poem, color: androidx.glance.unit.ColorProvider) {
        val look = poem.look()
        val align = when (look.align) { "Center" -> TextAlign.Center; "Right" -> TextAlign.End; else -> TextAlign.Start }
        Text(
            poem.Text.trim(),
            style = TextStyle(
                color = color,
                fontSize = (look.fontSize * 0.7).coerceIn(12.0, 18.0).sp,
                fontFamily = FontFamily.Serif,
                fontStyle = if (look.italic) FontStyle.Italic else FontStyle.Normal,
                fontWeight = if (look.bold) FontWeight.Bold else FontWeight.Normal,
                textAlign = align,
            ),
            modifier = GlanceModifier.fillMaxWidth(),
            maxLines = 14,
        )
    }
}

class PoemWidgetReceiver : GlanceAppWidgetReceiver() {
    override val glanceAppWidget = PoemWidget()
}

// ---- Recettes: « Plat de la semaine », the first of the week's dishes (journaux/WeekDishes, as « Cette semaine » in the
// app, « Autres idées » included); ↻ walks through them (the second dish, then the next pair). « Cuisiner » opens it
// straight in cooking mode. ----

data class RecipeData(val recipe: Recipe?, val photo: Bitmap?, val chips: String = "")

/** The dish the widget shows: the app's « Cette semaine » pair (its « Autres idées » too), [shift] steps of ↻ further. */
private suspend fun weekDish(context: Context, shift: Int): Recipe? {
    val db = AkashicDatabase.default(context)
    val recipes = com.akashicrecords.journaux.RecipeVersions.onePerDish(db.recipeDao().getAll())
    if (recipes.isEmpty()) return null
    val monday = WeekDishes.weekStart()
    val last = CookStats.lastBefore(runCatching { db.cookLogDao().getAll() }.getOrDefault(emptyList()), monday)
    val appShift = ConfigStore.weekDishesShiftDefault(context).let { (m, s) -> WeekShift.current(m, s, monday) }
    val (pairShift, index) = WeekShift.widgetStep(appShift, shift)
    val pair = WeekDishes.pick(recipes, { it.Title }, { it.Ingredients }, { it.Category }, { last[it.Id] }, monday, pairShift)
    return pair.getOrNull(index) ?: pair.firstOrNull()
}

// Each intent gets its own data so the launcher does not merge them into one (extras alone do not tell them apart).
private fun openRecipe(context: Context, id: Int?) =
    openItem(context, "Journaux", "Recipes", id).apply { data = Uri.parse("akashic://recipes/" + (id ?: 0)) }

private fun cookRecipe(context: Context, id: Int) =
    openItem(context, "Journaux", "Recipes", OPEN_COOK + id).apply { data = Uri.parse("akashic://recipes/cook/$id") }

class RecipeWidget : AkashicWidget<RecipeData>() {
    override suspend fun load(context: Context, shift: Int): RecipeData {
        val r = runCatching { weekDish(context, shift) }.getOrNull()
        // The first two ingredients, without their amounts (« Lentilles · Oignons »).
        val chips = r?.let { recipe ->
            runCatching { ShoppingParser.parse(recipe.Ingredients) }.getOrDefault(emptyList())
                .map { it.name.trim().replaceFirstChar { c -> c.uppercase() } }.filter { it.isNotEmpty() }.distinct().take(2).joinToString(" · ")
        } ?: ""
        return RecipeData(r, cover(context, r?.CoverImagePath, 360), chips)
    }

    // Recettes' look: warm paper (deep brown at night), the dish's photo down the left side, « PLAT DE LA SEMAINE » in
    // terracotta, the name in Young Serif (drawn with the bundled font, up to two lines), its category and portions,
    // and its first ingredients in a chip at the bottom, « Cuisiner » beside it.
    @Composable
    override fun Content(context: Context, data: RecipeData) {
        val r = data.recipe
        val photo = data.photo
        WidgetCard(Material.RECIPE, GlanceModifier.clickable(actionStartActivity(openRecipe(context, r?.Id))), padded = false, dark = Material.RECIPE_DARK) {
            if (r == null) {
                Column(GlanceModifier.fillMaxSize().padding(horizontal = 14.dp, vertical = 12.dp)) {
                    WidgetHeader("Plat de la semaine")
                    Text("Aucune recette pour l'instant.", style = TextStyle(color = W.muted, fontSize = 13.sp))
                }
                return@WidgetCard
            }
            Row(GlanceModifier.fillMaxSize()) {
                if (photo != null) {
                    Image(ImageProvider(photo), contentDescription = r.Title, contentScale = ContentScale.Crop, modifier = GlanceModifier.width(132.dp).fillMaxHeight())
                }
                Column(GlanceModifier.defaultWeight().fillMaxHeight().padding(start = 16.dp, end = 10.dp, top = 12.dp, bottom = 12.dp)) {
                    HeaderRow("Plat de la semaine", "recipe")
                    Spacer(GlanceModifier.height(4.dp))
                    DisplayTitle(context, r.Title, Face.YOUNG_SERIF, 22f, W.text, maxWidthDp = 210, maxLines = 2)
                    val meta = listOfNotNull(r.Category.takeIf { it.isNotBlank() }, r.Servings.takeIf { it > 0 }?.let { "$it parts" }).joinToString(" · ")
                    if (meta.isNotEmpty()) Text(meta, style = TextStyle(color = W.muted, fontSize = 12.sp), maxLines = 1, modifier = GlanceModifier.padding(top = 4.dp))
                    Spacer(GlanceModifier.defaultWeight())
                    Row(GlanceModifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                        if (data.chips.isNotEmpty()) Text(
                            data.chips, style = TextStyle(color = W.text, fontSize = 12.sp), maxLines = 1,
                            modifier = GlanceModifier.defaultWeight().cornerRadius(999.dp).background(W.tile).padding(horizontal = 10.dp, vertical = 4.dp),
                        ) else Spacer(GlanceModifier.defaultWeight())
                        if (r.Instructions.isNotBlank()) {
                            Spacer(GlanceModifier.width(6.dp))
                            Text(
                                "Cuisiner", style = TextStyle(color = W.accent, fontSize = 13.sp, fontWeight = FontWeight.Bold), maxLines = 1,
                                modifier = GlanceModifier.cornerRadius(999.dp).background(W.tile).padding(horizontal = 12.dp, vertical = 6.dp)
                                    .clickable(actionStartActivity(cookRecipe(context, r.Id))),
                            )
                        }
                    }
                }
            }
        }
    }

    // « Classique »: the dark card, a small photo beside the name, its category and ingredients.
    @Composable
    override fun Classic(context: Context, data: RecipeData) {
        val r = data.recipe
        ClassicCard(GlanceModifier.clickable(actionStartActivity(openRecipe(context, r?.Id)))) {
            HeaderRow("Plat de la semaine", if (r != null) "recipe" else null, classic = true)
            if (r == null) {
                Text("Aucune recette pour l'instant.", style = TextStyle(color = W.muted, fontSize = 13.sp))
                return@ClassicCard
            }
            Spacer(GlanceModifier.height(4.dp))
            Row(GlanceModifier.fillMaxWidth()) {
                if (data.photo != null) {
                    Image(ImageProvider(data.photo), contentDescription = null, contentScale = ContentScale.Crop, modifier = GlanceModifier.size(64.dp).cornerRadius(10.dp))
                    Spacer(GlanceModifier.width(10.dp))
                }
                Column(GlanceModifier.defaultWeight()) {
                    Text(r.Title, style = TextStyle(color = W.text, fontSize = 15.sp, fontWeight = FontWeight.Bold), maxLines = 2)
                    if (r.Category.isNotBlank()) Text(r.Category, style = TextStyle(color = W.muted, fontSize = 12.sp), maxLines = 1)
                    if (r.Ingredients.isNotBlank()) Text(r.Ingredients.trim(), style = TextStyle(color = W.faint, fontSize = 11.sp), maxLines = 3)
                }
            }
            if (r.Instructions.isNotBlank()) Text(
                "Cuisiner ›", style = TextStyle(color = W.accent, fontSize = 13.sp, fontWeight = FontWeight.Bold), maxLines = 1,
                modifier = GlanceModifier.padding(top = 6.dp).clickable(actionStartActivity(cookRecipe(context, r.Id))),
            )
        }
    }
}

class RecipeWidgetReceiver : GlanceAppWidgetReceiver() {
    override val glanceAppWidget = RecipeWidget()
}

// ---- Collections: like the desktop Film du jour, one film AND one animated film from "À voir",
// each picked in its own list, weighted by Priority (Need ×3, Want ×2, Should ×1): TonightPick, the same rule as the desktop, so both show
// the same films tonight. ↻ moves both, on this phone only. ----

data class WatchPick(val item: WatchlistItem, val cover: Bitmap?)
data class WatchData(val film: WatchPick?, val animation: WatchPick?)

class WatchlistWidget : AkashicWidget<WatchData>() {
    override suspend fun load(context: Context, shift: Int): WatchData {
        val items = runCatching { AkashicDatabase.default(context).watchlistItemDao().getAll() }.getOrDefault(emptyList())
        // The phone's shift of the day, shared with « Autre chose » in Collections (FilmPickShift), not this widget's own.
        val dayShift = com.akashicrecords.collections.FilmPickShift.get(context)
        fun pick(category: Int) = TonightPick.pick(items.filter { it.Category == category }, shift = dayShift)
            ?.let { WatchPick(it, cover(context, it.CoverImagePath, 240)) }
        return WatchData(pick(0), pick(1))
    }

    // Collections' cinema (designed dark, the same in both themes): « À VOIR CE SOIR » in marquee red, then the film and
    // the animated film side by side, each a poster with its kind and title beside it at the bottom.
    @Composable
    override fun Content(context: Context, data: WatchData) {
        WidgetCard(Material.CINEMA, GlanceModifier.clickable(actionStartActivity(W.open(context, "Collections", "Watchlist"))), padded = false) {
            Column(GlanceModifier.fillMaxSize().padding(horizontal = 16.dp, vertical = 12.dp)) {
                Row(GlanceModifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                    Text("À VOIR CE SOIR", style = TextStyle(color = W.accent, fontSize = 13.sp, fontWeight = FontWeight.Bold), modifier = GlanceModifier.defaultWeight(), maxLines = 1)
                    if (data.film != null || data.animation != null) ShuffleButton("watch", W.faint)
                }
                if (data.film == null && data.animation == null) {
                    Text("Liste « À voir » vide.", style = TextStyle(color = W.muted, fontSize = 13.sp))
                    return@Column
                }
                Spacer(GlanceModifier.height(8.dp))
                Row(GlanceModifier.fillMaxSize()) {
                    Poster(data.film, "Film", GlanceModifier.defaultWeight())
                    Spacer(GlanceModifier.width(12.dp))
                    Poster(data.animation, "Animation", GlanceModifier.defaultWeight())
                }
            }
        }
    }

    @Composable
    private fun Poster(p: WatchPick?, label: String, modifier: GlanceModifier) {
        Row(modifier.fillMaxHeight(), verticalAlignment = Alignment.Bottom) {
            Box(GlanceModifier.width(66.dp).fillMaxHeight().cornerRadius(6.dp).background(W.tile), contentAlignment = Alignment.Center) {
                if (p?.cover != null) Image(ImageProvider(p.cover), contentDescription = p.item.Title, contentScale = ContentScale.Crop, modifier = GlanceModifier.fillMaxSize().cornerRadius(6.dp))
                else Text("—", style = TextStyle(color = W.faint, fontSize = 14.sp))
            }
            Spacer(GlanceModifier.width(10.dp))
            Column(GlanceModifier.defaultWeight()) {
                Text(label.uppercase(), style = TextStyle(color = W.faint, fontSize = 12.sp, fontWeight = FontWeight.Bold), maxLines = 1)
                Text(p?.item?.Title ?: "—", style = TextStyle(color = W.text, fontSize = 14.sp, fontWeight = FontWeight.Bold), maxLines = 3)
            }
        }
    }

    // « Classique »: the dark card, Film and Animation side by side (Film first, as everywhere), a small cover beside each title.
    @Composable
    override fun Classic(context: Context, data: WatchData) {
        ClassicCard(GlanceModifier.clickable(actionStartActivity(W.open(context, "Collections", "Watchlist")))) {
            HeaderRow("À voir ce soir", if (data.film != null || data.animation != null) "watch" else null, classic = true)
            if (data.film == null && data.animation == null) {
                Text("Liste « À voir » vide.", style = TextStyle(color = W.muted, fontSize = 13.sp))
                return@ClassicCard
            }
            Spacer(GlanceModifier.height(4.dp))
            Row(GlanceModifier.fillMaxWidth()) {
                ClassicPick(data.film, "Film", GlanceModifier.defaultWeight())
                Spacer(GlanceModifier.width(10.dp))
                ClassicPick(data.animation, "Animation", GlanceModifier.defaultWeight())
            }
        }
    }

    @Composable
    private fun ClassicPick(p: WatchPick?, label: String, modifier: GlanceModifier) {
        Row(modifier, verticalAlignment = Alignment.Top) {
            if (p?.cover != null) {
                Image(ImageProvider(p.cover), contentDescription = null, contentScale = ContentScale.Crop, modifier = GlanceModifier.size(width = 44.dp, height = 64.dp).cornerRadius(6.dp))
                Spacer(GlanceModifier.width(6.dp))
            }
            Column {
                Text(label.uppercase(), style = TextStyle(color = W.faint, fontSize = 10.sp, fontWeight = FontWeight.Bold))
                Text(p?.item?.Title ?: "—", style = TextStyle(color = W.text, fontSize = 13.sp, fontWeight = FontWeight.Bold), maxLines = 3)
            }
        }
    }
}

class WatchlistWidgetReceiver : GlanceAppWidgetReceiver() {
    override val glanceAppWidget = WatchlistWidget()
}

// ---- Organisation: the transitions pinned to the desktop, then active projects (progress) ----

data class OrgProject(val title: String, val next: String?, val share: Float, val count: String)
data class OrgData(val reminders: List<String>, val projects: List<OrgProject>)

// The reminders pinned to the desktop in italics, then each active project with its next task and its progress bar.
class OrganisationWidget : AkashicWidget<OrgData>() {
    override suspend fun load(context: Context, shift: Int): OrgData = runCatching {
        val db = AkashicDatabase.default(context)
        val reminders = db.transitionDao().getAll().filter { it.ShowOnDesktop && it.ReminderText.isNotBlank() }.map { it.ReminderText }
        val projects = db.personalProjectDao().getAll().filter { it.Status == 0 }.map { p ->
            val lines = db.projectTaskDao().forProject(p.Id)
            val tasks = com.akashicrecords.organisation.ProjectStages.tasks(lines)
            OrgProject(p.Title, com.akashicrecords.organisation.ProjectStages.next(lines)?.Text, com.akashicrecords.organisation.projectShare(lines), if (tasks.isEmpty()) "" else "${tasks.count { it.IsDone }}/${tasks.size}")
        }
        OrgData(reminders, projects)
    }.getOrDefault(OrgData(emptyList(), emptyList()))

    // Organisation's sage: « Projets » in bold, the pinned reminders in italics, each active project with its count
    // and a green progress bar.
    @Composable
    override fun Content(context: Context, data: OrgData) {
        WidgetCard(Material.ORGANISATION, GlanceModifier.clickable(actionStartActivity(W.open(context, "Organisation"))), dark = Material.ORGANISATION_DARK) {
            Text("Projets", style = TextStyle(color = W.text, fontSize = 17.sp, fontWeight = FontWeight.Bold), maxLines = 1)
            Spacer(GlanceModifier.height(4.dp))
            if (data.reminders.isEmpty() && data.projects.isEmpty()) Text("Aucun projet actif.", style = TextStyle(color = W.muted, fontSize = 13.sp))
            data.reminders.take(2).forEach {
                Text(it, style = TextStyle(color = W.muted, fontSize = 12.sp, fontStyle = FontStyle.Italic), maxLines = 2)
                Spacer(GlanceModifier.height(3.dp))
            }
            data.projects.take(4).forEach { p ->
                Spacer(GlanceModifier.height(4.dp))
                Row(GlanceModifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                    Text(p.title, style = TextStyle(color = W.text, fontSize = 13.sp), maxLines = 1, modifier = GlanceModifier.defaultWeight())
                    if (p.count.isNotEmpty()) Text(p.count, style = TextStyle(color = W.faint, fontSize = 12.sp))
                }
                p.next?.let { Text(it, style = TextStyle(color = W.muted, fontSize = 12.sp), maxLines = 1) }
                Spacer(GlanceModifier.height(4.dp))
                LinearProgressIndicator(
                    progress = p.share,
                    modifier = GlanceModifier.fillMaxWidth().height(5.dp).cornerRadius(3.dp), color = W.accent, backgroundColor = W.tile,
                )
            }
        }
    }

    // « Classique »: the dark card, one line per reminder (•) then per project (with its tasks done / total).
    @Composable
    override fun Classic(context: Context, data: OrgData) {
        val lines = data.reminders.map { "• $it" } + data.projects.map { p -> listOfNotNull(p.title, p.next).joinToString(" : ") }
        ClassicCard(GlanceModifier.clickable(actionStartActivity(W.open(context, "Organisation")))) {
            HeaderRow("Organisation", null, classic = true)
            Spacer(GlanceModifier.height(4.dp))
            if (lines.isEmpty()) Text("Aucun projet actif.", style = TextStyle(color = W.muted, fontSize = 13.sp))
            lines.take(6).forEach { Text(it, style = TextStyle(color = W.text, fontSize = 13.sp), maxLines = 1) }
        }
    }
}

class OrganisationWidgetReceiver : GlanceAppWidgetReceiver() {
    override val glanceAppWidget = OrganisationWidget()
}

// ---- Archives: a photo of the day (favourites come up more often) ----

data class PhotoData(val title: String?, val bitmap: Bitmap?, val any: Boolean)

class PhotoWidget : AkashicWidget<PhotoData>() {
    override suspend fun load(context: Context, shift: Int): PhotoData {
        val photos = runCatching { AkashicDatabase.default(context).photoDao().getAll() }.getOrDefault(emptyList())
        val p = pickOfDay(photos, shift) { if (it.IsFavorite) 3 else 1 }
        // Not kept on the phone: the hub's preview (when it answers).
        val bitmap = p?.let { cover(context, it.ImagePath, 600) } ?: p?.let { photo ->
            runCatching {
                val hash = com.akashicrecords.archives.HubPhotos.load(AkashicDatabase.default(context)).hashes[com.akashicrecords.archives.HubPhotos.key(photo)]
                hash?.let { com.akashicrecords.archives.HubPhotos.thumb(context, it) }?.let { com.akashicrecords.media.MediaFiles.decode(it, 600) }
            }.getOrNull()
        }
        return PhotoData(p?.Title, bitmap, photos.isNotEmpty())
    }

    // Photos' darkroom (designed dark, the same in both themes): the photo across the top of a dark print, its caption
    // below in Fraunces italic (drawn with the bundled font), « Souvenir du jour » under it, ↻ in amber.
    @Composable
    override fun Content(context: Context, data: PhotoData) {
        WidgetCard(Material.PHOTO, GlanceModifier.clickable(actionStartActivity(W.open(context, "Archives"))), padded = false) {
            Box(GlanceModifier.fillMaxWidth().defaultWeight().background(W.tile), contentAlignment = Alignment.Center) {
                if (data.bitmap != null) Image(ImageProvider(data.bitmap), contentDescription = data.title, contentScale = ContentScale.Crop, modifier = GlanceModifier.fillMaxSize())
                else Text(if (!data.any) "Aucune photo pour l'instant." else "Photo absente du téléphone", style = TextStyle(color = W.muted, fontSize = 13.sp))
            }
            Row(GlanceModifier.fillMaxWidth().padding(start = 14.dp, end = 6.dp, top = 8.dp, bottom = 10.dp), verticalAlignment = Alignment.CenterVertically) {
                Column(GlanceModifier.defaultWeight()) {
                    val caption = data.title?.takeIf { it.isNotBlank() }
                    if (caption != null) DisplayTitle(context, caption, Face.FRAUNCES_ITALIC, 17f, W.text, maxWidthDp = 220)
                    Text("Souvenir du jour", style = TextStyle(color = W.muted, fontSize = 12.sp), maxLines = 1)
                }
                if (data.any) ShuffleButton("photo", W.accent)
            }
        }
    }

    // « Classique »: the dark card, the title, the photo below it with rounded corners.
    @Composable
    override fun Classic(context: Context, data: PhotoData) {
        ClassicCard(GlanceModifier.clickable(actionStartActivity(W.open(context, "Archives")))) {
            HeaderRow("Souvenir du jour", if (data.any) "photo" else null, classic = true)
            if (data.bitmap == null) {
                Text(if (!data.any) "Aucune photo pour l'instant." else data.title ?: "Photo absente du téléphone", style = TextStyle(color = W.muted, fontSize = 13.sp))
            } else {
                Spacer(GlanceModifier.height(4.dp))
                Image(ImageProvider(data.bitmap), contentDescription = data.title, contentScale = ContentScale.Crop, modifier = GlanceModifier.fillMaxSize().cornerRadius(12.dp))
            }
        }
    }
}

class PhotoWidgetReceiver : GlanceAppWidgetReceiver() {
    override val glanceAppWidget = PhotoWidget()
}
