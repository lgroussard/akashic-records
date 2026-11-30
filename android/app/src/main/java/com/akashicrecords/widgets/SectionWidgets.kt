package com.akashicrecords.widgets

import android.content.Context
import android.graphics.Bitmap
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
import androidx.compose.ui.graphics.Color
import androidx.glance.appwidget.LinearProgressIndicator
import androidx.glance.background
import androidx.glance.layout.Alignment
import androidx.glance.layout.Box
import androidx.glance.layout.fillMaxHeight
import androidx.glance.unit.ColorProvider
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
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.data.Poem
import com.akashicrecords.data.Recipe
import com.akashicrecords.data.WatchlistItem
import com.akashicrecords.journaux.look
import com.akashicrecords.media.MediaFiles

// One widget per section (on top of Agenda, Journal and Musique). Each can be switched on or off
// in Réglages → Widgets. "Du jour" widgets show the same item all day; ↻ moves to the next one.

@Composable
private fun HeaderRow(title: String, shuffleKey: String?, classic: Boolean = false) {
    Row(GlanceModifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
        if (classic) ClassicHeader(title, GlanceModifier.defaultWeight()) else WidgetHeader(title, GlanceModifier.defaultWeight())
        if (shuffleKey != null) {
            Text(
                "↻",
                style = TextStyle(color = W.text, fontSize = 18.sp),
                modifier = GlanceModifier.padding(horizontal = 8.dp).clickable(actionRunCallback<ShuffleAction>(actionParametersOf(WIDGET_KEY to shuffleKey))),
            )
        }
    }
}

private fun openItem(context: Context, section: String, tab: String?, itemId: Int?) =
    W.open(context, section, tab).apply { if (itemId != null) putExtra(Launch.EXTRA_ITEM, itemId) }

private fun cover(context: Context, path: String?, side: Int): Bitmap? =
    path?.let { MediaFiles.resolveDefault(context, it) }?.let { MediaFiles.decode(it, side) }

// ---- Poésie: a poem as a page, with the phone's own formatting ----

class PoemWidget : AkashicWidget<Poem?>() {
    override suspend fun load(context: Context, shift: Int): Poem? =
        pickOfDay(runCatching { AkashicDatabase.default(context).poemDao().getAll() }.getOrDefault(emptyList()).filter { it.Text.isNotBlank() }, shift)

    @Composable
    override fun Content(context: Context, data: Poem?) = Page(context, data, classic = false)

    // « Classique »: the same page on the original dark card, the title in the accent colour.
    @Composable
    override fun Classic(context: Context, data: Poem?) = Page(context, data, classic = true)

    @Composable
    private fun Page(context: Context, data: Poem?, classic: Boolean) {
        WidgetCard(if (classic) Material.CLASSIC else Material.INK, GlanceModifier.clickable(actionStartActivity(openItem(context, "Journaux", "Poetry", data?.Id)))) {
            HeaderRow("Poème du jour", if (data != null) "poem" else null, classic)
            if (data == null) {
                Text("Aucun poème pour l'instant.", style = TextStyle(color = W.muted, fontSize = 13.sp))
                return@WidgetCard
            }
            val look = data.look()
            val align = when (look.align) { "Center" -> TextAlign.Center; "Right" -> TextAlign.End; else -> TextAlign.Start }
            Text(
                data.Title.ifBlank { "Sans titre" },
                style = TextStyle(color = W.text, fontSize = 16.sp, fontWeight = FontWeight.Bold, fontFamily = FontFamily.Serif, textAlign = TextAlign.Center),
                modifier = GlanceModifier.fillMaxWidth().padding(vertical = 4.dp),
                maxLines = 1,
            )
            Text(
                data.Text.trim(),
                style = TextStyle(
                    color = W.text,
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
}

class PoemWidgetReceiver : GlanceAppWidgetReceiver() {
    override val glanceAppWidget = PoemWidget()
}

// ---- Recettes: recipe of the day ----

data class RecipeData(val recipe: Recipe?, val photo: Bitmap?)

class RecipeWidget : AkashicWidget<RecipeData>() {
    override suspend fun load(context: Context, shift: Int): RecipeData {
        val r = pickOfDay(runCatching { AkashicDatabase.default(context).recipeDao().getAll() }.getOrDefault(emptyList()), shift)
        return RecipeData(r, cover(context, r?.CoverImagePath, 360))
    }

    // The dish's photo across the whole widget, the name over its bottom edge (no photo: the name large, the
    // ingredients under it).
    @Composable
    override fun Content(context: Context, data: RecipeData) {
        val r = data.recipe
        val photo = data.photo
        WidgetCard(Material.PLATE, GlanceModifier.clickable(actionStartActivity(openItem(context, "Journaux", "Recipes", r?.Id))), padded = photo == null || r == null) {
            if (r == null) {
                WidgetHeader("Recette du jour")
                Text("Aucune recette pour l'instant.", style = TextStyle(color = W.muted, fontSize = 13.sp))
                return@WidgetCard
            }
            if (photo == null) {
                HeaderRow("Recette du jour", "recipe")
                Spacer(GlanceModifier.height(4.dp))
                Text(r.Title, style = TextStyle(color = W.text, fontSize = 18.sp, fontWeight = FontWeight.Bold, fontFamily = FontFamily.Serif), maxLines = 2)
                if (r.Ingredients.isNotBlank()) Text(r.Ingredients.trim(), style = TextStyle(color = W.muted, fontSize = 12.sp), maxLines = 5)
                return@WidgetCard
            }
            Box(GlanceModifier.fillMaxSize(), contentAlignment = Alignment.BottomStart) {
                Image(ImageProvider(photo), contentDescription = r.Title, contentScale = ContentScale.Crop, modifier = GlanceModifier.fillMaxSize().cornerRadius(20.dp))
                Row(
                    GlanceModifier.fillMaxWidth().background(ColorProvider(Color(0xB3000000))).padding(horizontal = 14.dp, vertical = 10.dp),
                    verticalAlignment = Alignment.CenterVertically,
                ) {
                    Column(GlanceModifier.defaultWeight()) {
                        Text(r.Title, style = TextStyle(color = W.text, fontSize = 16.sp, fontWeight = FontWeight.Bold, fontFamily = FontFamily.Serif), maxLines = 1)
                        if (r.Category.isNotBlank()) Text(r.Category, style = TextStyle(color = W.muted, fontSize = 11.sp), maxLines = 1)
                    }
                    Text(
                        "↻", style = TextStyle(color = W.text, fontSize = 16.sp),
                        modifier = GlanceModifier.padding(start = 8.dp).clickable(actionRunCallback<ShuffleAction>(actionParametersOf(WIDGET_KEY to "recipe"))),
                    )
                }
            }
        }
    }

    // « Classique »: the dark card, a small photo beside the name, its category and ingredients.
    @Composable
    override fun Classic(context: Context, data: RecipeData) {
        val r = data.recipe
        ClassicCard(GlanceModifier.clickable(actionStartActivity(openItem(context, "Journaux", "Recipes", r?.Id)))) {
            HeaderRow("Recette du jour", if (r != null) "recipe" else null, classic = true)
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
        }
    }
}

class RecipeWidgetReceiver : GlanceAppWidgetReceiver() {
    override val glanceAppWidget = RecipeWidget()
}

// ---- Collections: like the desktop Film du jour, one film AND one animated film from "À voir",
// each picked in its own list (Need ×3, Want ×2, Should ×1). ↻ moves both. ----

data class WatchPick(val item: WatchlistItem, val cover: Bitmap?)
data class WatchData(val film: WatchPick?, val animation: WatchPick?)

class WatchlistWidget : AkashicWidget<WatchData>() {
    override suspend fun load(context: Context, shift: Int): WatchData {
        val items = runCatching { AkashicDatabase.default(context).watchlistItemDao().getAll() }.getOrDefault(emptyList())
        fun pick(category: Int) = pickOfDay(items.filter { it.Category == category }, shift) { it.Priority + 1 }
            ?.let { WatchPick(it, cover(context, it.CoverImagePath, 240)) }
        return WatchData(pick(0), pick(1))
    }

    // Two posters side by side, as large as the widget allows, the title under each.
    @Composable
    override fun Content(context: Context, data: WatchData) {
        WidgetCard(Material.CINEMA, GlanceModifier.clickable(actionStartActivity(W.open(context, "Collections")))) {
            Row(GlanceModifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                Text("À VOIR CE SOIR", style = TextStyle(color = W.accent, fontSize = 11.sp, fontWeight = FontWeight.Bold), modifier = GlanceModifier.defaultWeight())
                if (data.film != null || data.animation != null) Text(
                    "↻", style = TextStyle(color = W.muted, fontSize = 16.sp),
                    modifier = GlanceModifier.padding(start = 8.dp).clickable(actionRunCallback<ShuffleAction>(actionParametersOf(WIDGET_KEY to "watch"))),
                )
            }
            if (data.film == null && data.animation == null) {
                Text("Liste « À voir » vide.", style = TextStyle(color = W.muted, fontSize = 13.sp))
                return@WidgetCard
            }
            Spacer(GlanceModifier.height(6.dp))
            Row(GlanceModifier.fillMaxSize()) {
                Poster(data.film, "Film", GlanceModifier.defaultWeight())
                Spacer(GlanceModifier.width(10.dp))
                Poster(data.animation, "Animation", GlanceModifier.defaultWeight())
            }
        }
    }

    @Composable
    private fun Poster(p: WatchPick?, label: String, modifier: GlanceModifier) {
        Column(modifier.fillMaxHeight()) {
            Box(GlanceModifier.fillMaxWidth().defaultWeight().cornerRadius(10.dp).background(W.tile), contentAlignment = Alignment.Center) {
                if (p?.cover != null) Image(ImageProvider(p.cover), contentDescription = p.item.Title, contentScale = ContentScale.Crop, modifier = GlanceModifier.fillMaxSize().cornerRadius(10.dp))
                else Text(label, style = TextStyle(color = W.faint, fontSize = 12.sp))
            }
            Spacer(GlanceModifier.height(4.dp))
            Text(p?.item?.Title ?: "—", style = TextStyle(color = W.text, fontSize = 13.sp, fontWeight = FontWeight.Medium), maxLines = 2)
        }
    }

    // « Classique »: the dark card, Animation and Film side by side, a small cover beside each title.
    @Composable
    override fun Classic(context: Context, data: WatchData) {
        ClassicCard(GlanceModifier.clickable(actionStartActivity(W.open(context, "Collections")))) {
            HeaderRow("À voir ce soir", if (data.film != null || data.animation != null) "watch" else null, classic = true)
            if (data.film == null && data.animation == null) {
                Text("Liste « À voir » vide.", style = TextStyle(color = W.muted, fontSize = 13.sp))
                return@ClassicCard
            }
            Spacer(GlanceModifier.height(4.dp))
            Row(GlanceModifier.fillMaxWidth()) {
                ClassicPick(data.animation, "Animation", GlanceModifier.defaultWeight())
                Spacer(GlanceModifier.width(10.dp))
                ClassicPick(data.film, "Film", GlanceModifier.defaultWeight())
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

data class OrgProject(val title: String, val done: Int, val total: Int)
data class OrgData(val reminders: List<String>, val projects: List<OrgProject>)

// The reminders pinned to the desktop in italics, then each active project with its progress bar.
class OrganisationWidget : AkashicWidget<OrgData>() {
    override suspend fun load(context: Context, shift: Int): OrgData = runCatching {
        val db = AkashicDatabase.default(context)
        val reminders = db.transitionDao().getAll().filter { it.ShowOnDesktop && it.ReminderText.isNotBlank() }.map { it.ReminderText }
        val projects = db.personalProjectDao().getAll().filter { it.Status == 0 }.map { p ->
            val tasks = db.projectTaskDao().forProject(p.Id)
            OrgProject(p.Title, tasks.count { it.IsDone }, tasks.size)
        }
        OrgData(reminders, projects)
    }.getOrDefault(OrgData(emptyList(), emptyList()))

    @Composable
    override fun Content(context: Context, data: OrgData) {
        WidgetCard(Material.BOARD, GlanceModifier.clickable(actionStartActivity(W.open(context, "Organisation")))) {
            WidgetHeader("Projets")
            Spacer(GlanceModifier.height(6.dp))
            if (data.reminders.isEmpty() && data.projects.isEmpty()) Text("Aucun projet actif.", style = TextStyle(color = W.muted, fontSize = 13.sp))
            data.reminders.take(2).forEach {
                Text("« $it »", style = TextStyle(color = W.muted, fontSize = 13.sp, fontStyle = FontStyle.Italic), maxLines = 2)
                Spacer(GlanceModifier.height(4.dp))
            }
            data.projects.take(4).forEach { p ->
                Row(GlanceModifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                    Text(p.title, style = TextStyle(color = W.text, fontSize = 14.sp, fontWeight = FontWeight.Medium), maxLines = 2, modifier = GlanceModifier.defaultWeight())
                    if (p.total > 0) Text("${p.done}/${p.total}", style = TextStyle(color = W.muted, fontSize = 12.sp))
                }
                LinearProgressIndicator(
                    progress = if (p.total == 0) 0f else p.done.toFloat() / p.total,
                    modifier = GlanceModifier.fillMaxWidth().height(4.dp), color = W.accent, backgroundColor = W.tile,
                )
                Spacer(GlanceModifier.height(8.dp))
            }
        }
    }

    // « Classique »: the dark card, one line per reminder (•) then per project (with its tasks done / total).
    @Composable
    override fun Classic(context: Context, data: OrgData) {
        val lines = data.reminders.map { "• $it" } + data.projects.map { p -> if (p.total == 0) p.title else "${p.title}  ${p.done}/${p.total}" }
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

    // A polaroid: the photo in a white frame with a deeper bottom edge, where its title is written by hand; ↻ in the
    // bottom corner of the frame.
    @Composable
    override fun Content(context: Context, data: PhotoData) {
        WidgetCard(Material.POLAROID, GlanceModifier.clickable(actionStartActivity(W.open(context, "Archives"))), padded = false) {
            Column(GlanceModifier.fillMaxSize().padding(start = 10.dp, end = 10.dp, top = 10.dp)) {
                Box(GlanceModifier.fillMaxWidth().defaultWeight().background(W.tile), contentAlignment = Alignment.Center) {
                    if (data.bitmap != null) Image(ImageProvider(data.bitmap), contentDescription = data.title, contentScale = ContentScale.Crop, modifier = GlanceModifier.fillMaxSize())
                    else Text(if (!data.any) "Aucune photo pour l'instant." else "Photo absente du téléphone", style = TextStyle(color = W.muted, fontSize = 13.sp))
                }
                Row(GlanceModifier.fillMaxWidth().height(40.dp), verticalAlignment = Alignment.CenterVertically) {
                    Text(
                        data.title?.takeIf { it.isNotBlank() } ?: "Souvenir du jour",
                        style = TextStyle(color = W.text, fontSize = 16.sp, fontFamily = FontFamily.Cursive, textAlign = TextAlign.Center),
                        maxLines = 1, modifier = GlanceModifier.defaultWeight(),
                    )
                    if (data.any) Text(
                        "↻", style = TextStyle(color = W.muted, fontSize = 18.sp),
                        modifier = GlanceModifier.padding(start = 6.dp).clickable(actionRunCallback<ShuffleAction>(actionParametersOf(WIDGET_KEY to "photo"))),
                    )
                }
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
