package com.akashicrecords.widgets

import android.content.Context
import androidx.compose.runtime.Composable
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.glance.GlanceId
import androidx.glance.GlanceModifier
import androidx.glance.action.ActionParameters
import androidx.glance.action.actionParametersOf
import androidx.glance.action.clickable
import androidx.glance.appwidget.GlanceAppWidgetReceiver
import androidx.glance.appwidget.action.ActionCallback
import androidx.glance.appwidget.action.actionRunCallback
import androidx.glance.appwidget.action.actionStartActivity
import androidx.glance.appwidget.lazy.LazyColumn
import androidx.glance.appwidget.lazy.items
import androidx.glance.appwidget.cornerRadius
import androidx.glance.background
import androidx.glance.Image
import androidx.glance.ImageProvider
import androidx.glance.layout.ContentScale
import androidx.glance.text.FontFamily
import androidx.glance.text.TextAlign
import androidx.glance.layout.Alignment
import androidx.glance.layout.Box
import androidx.glance.layout.size
import androidx.glance.layout.Column
import androidx.glance.layout.Row
import androidx.glance.layout.Spacer
import androidx.glance.layout.fillMaxSize
import androidx.glance.layout.fillMaxWidth
import androidx.glance.layout.height
import androidx.glance.layout.padding
import androidx.glance.layout.width
import androidx.glance.text.FontWeight
import androidx.glance.text.Text
import androidx.glance.text.TextDecoration
import androidx.glance.text.TextStyle
import com.akashicrecords.Launch
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.data.ShoppingItem
import com.akashicrecords.journaux.OPEN_SHOPPING
import com.akashicrecords.journaux.ShoppingParser

// ---- Courses: the shopping list on the home screen, ticked off without opening the app ----
//
// The lines still to buy first, then the ticked ones (struck through). A tap on a line ticks or unticks it;
// « Retirer les cochés » clears the ticked ones; the title opens the list in the app (Recettes › 🛒), where
// recipes are added to it.

class ShoppingWidget : AkashicWidget<List<ShoppingItem>>() {
    override suspend fun load(context: Context, shift: Int): List<ShoppingItem> =
        runCatching { AkashicDatabase.default(context).shoppingItemDao().getAll() }.getOrDefault(emptyList())
    // A till receipt: typewriter ink on white, square corners, « COURSES » centred over a dashed rule, one line per
    // item with its amount (ticked ones greyed), the count to buy at the bottom, a torn zigzag edge.
    @Composable
    override fun Content(context: Context, data: List<ShoppingItem>) {
        val todo = data.filter { !it.IsDone }
        val done = data.filter { it.IsDone }
        val open = W.open(context, "Journaux", "Recipes").apply { putExtra(Launch.EXTRA_ITEM, OPEN_SHOPPING) }
        val mono = FontFamily.Monospace
        // Drawn here rather than in WidgetCard: the paper colour stops above the torn edge, so its teeth show against
        // the wallpaper (under a full-size background they were paper on paper).
        InMaterial(Material.RECEIPT) { InsetBox(Material.RECEIPT) { Column(GlanceModifier.fillMaxSize()) {
            Column(GlanceModifier.fillMaxWidth().defaultWeight().background(W.bg).padding(horizontal = 10.dp, vertical = 10.dp)) {
                Text(
                    "COURSES", style = TextStyle(color = W.text, fontSize = 15.sp, fontWeight = FontWeight.Bold, fontFamily = mono, textAlign = TextAlign.Center),
                    modifier = GlanceModifier.fillMaxWidth().clickable(actionStartActivity(open)),
                )
                Text("- - - - - - - - - - - - - - - - - -", style = TextStyle(color = W.faint, fontSize = 11.sp, fontFamily = mono, textAlign = TextAlign.Center), maxLines = 1, modifier = GlanceModifier.fillMaxWidth())
                if (data.isEmpty()) {
                    Spacer(GlanceModifier.height(8.dp))
                    Text("Liste vide. Ajoute des recettes depuis Recettes.", style = TextStyle(color = W.muted, fontSize = 13.sp, fontFamily = mono), modifier = GlanceModifier.clickable(actionStartActivity(open)))
                } else {
                    LazyColumn(GlanceModifier.defaultWeight()) {
                        items(todo + done, itemId = { it.Id.toLong() }) { item -> Line(item) }
                    }
                    Row(GlanceModifier.fillMaxWidth().padding(top = 4.dp), verticalAlignment = Alignment.CenterVertically) {
                        Text("${todo.size} À PRENDRE", style = TextStyle(color = W.text, fontSize = 13.sp, fontWeight = FontWeight.Bold, fontFamily = mono), modifier = GlanceModifier.defaultWeight())
                        if (done.isNotEmpty()) Text(
                            "retirer cochés", style = TextStyle(color = W.muted, fontSize = 12.sp, fontFamily = mono),
                            modifier = GlanceModifier.clickable(actionRunCallback<ClearDoneShoppingAction>()),
                        )
                    }
                }
            }
            Image(ImageProvider(TornEdge.bitmap), contentDescription = null, contentScale = ContentScale.FillBounds, modifier = GlanceModifier.fillMaxWidth().height(8.dp))
        } } }
    }

    @Composable
    private fun Line(item: ShoppingItem) {
        val mono = FontFamily.Monospace
        val ink = if (item.IsDone) W.faint else W.text
        Row(
            GlanceModifier.fillMaxWidth().padding(vertical = 3.dp)
                .clickable(actionRunCallback<ToggleShoppingAction>(actionParametersOf(SHOPPING_ITEM to item.Id))),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            // A two-character box (was « [ ] », four): the item gets the width; long ones wrap onto up to three lines
            // instead of being cut after a dozen characters.
            Text(if (item.IsDone) "☑ " else "☐ ", style = TextStyle(color = ink, fontSize = 14.sp))
            Text(
                ShoppingParser.display(item.Name.trim(), item.Quantity, item.Unit),
                style = TextStyle(color = ink, fontSize = 13.sp, fontFamily = mono, textDecoration = if (item.IsDone) TextDecoration.LineThrough else TextDecoration.None),
                maxLines = 3, modifier = GlanceModifier.defaultWeight(),
            )
        }
    }

    // « Classique »: the dark card, the count in the title, « Retirer les cochés », a ☐ / ☑ list.
    @Composable
    override fun Classic(context: Context, data: List<ShoppingItem>) {
        val todo = data.filter { !it.IsDone }
        val done = data.filter { it.IsDone }
        val open = W.open(context, "Journaux", "Recipes").apply { putExtra(Launch.EXTRA_ITEM, OPEN_SHOPPING) }
        ClassicCard {
            Row(GlanceModifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                Text(
                    if (data.isEmpty()) "Courses" else "Courses · ${todo.size} à prendre",
                    style = TextStyle(color = W.accent, fontSize = 12.sp, fontWeight = FontWeight.Bold),
                    modifier = GlanceModifier.defaultWeight().clickable(actionStartActivity(open)),
                )
                if (done.isNotEmpty()) Text(
                    "Retirer les cochés",
                    style = TextStyle(color = W.muted, fontSize = 11.sp),
                    modifier = GlanceModifier.padding(start = 8.dp).clickable(actionRunCallback<ClearDoneShoppingAction>()),
                )
            }
            Spacer(GlanceModifier.height(4.dp))
            if (data.isEmpty()) {
                Text(
                    "Liste vide. Ajoute des recettes depuis Recettes › 🛒.",
                    style = TextStyle(color = W.muted, fontSize = 13.sp),
                    modifier = GlanceModifier.clickable(actionStartActivity(open)),
                )
                return@ClassicCard
            }
            LazyColumn {
                items(todo + done, itemId = { it.Id.toLong() }) { item -> ClassicLine(item) }
            }
        }
    }

    @Composable
    private fun ClassicLine(item: ShoppingItem) {
        Row(
            GlanceModifier.fillMaxWidth().padding(vertical = 5.dp)
                .clickable(actionRunCallback<ToggleShoppingAction>(actionParametersOf(SHOPPING_ITEM to item.Id))),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            Text(if (item.IsDone) "☑" else "☐", style = TextStyle(color = if (item.IsDone) W.faint else W.text, fontSize = 17.sp))
            Spacer(GlanceModifier.width(8.dp))
            Column(GlanceModifier.defaultWeight()) {
                Text(
                    ShoppingParser.display(item.Name, item.Quantity, item.Unit),
                    style = TextStyle(
                        color = if (item.IsDone) W.faint else W.text, fontSize = 14.sp,
                        textDecoration = if (item.IsDone) TextDecoration.LineThrough else TextDecoration.None,
                    ),
                    maxLines = 2,
                )
                if (item.Source.isNotBlank() && !item.IsDone) Text(item.Source, style = TextStyle(color = W.faint, fontSize = 10.sp), maxLines = 1)
            }
        }
    }
}

/** The receipt's torn bottom edge: paper teeth on transparent, drawn once. */
private object TornEdge {
    val bitmap: android.graphics.Bitmap by lazy {
        val w = 480
        val h = 16
        android.graphics.Bitmap.createBitmap(w, h, android.graphics.Bitmap.Config.ARGB_8888).also { b ->
            val canvas = android.graphics.Canvas(b)
            val paint = android.graphics.Paint(android.graphics.Paint.ANTI_ALIAS_FLAG).apply { color = 0xFFFCFCF8.toInt() }
            val path = android.graphics.Path()
            path.moveTo(0f, 0f)
            var x = 0f
            while (x < w) { path.lineTo(x + 8f, h.toFloat()); path.lineTo(x + 16f, 0f); x += 16f }
            path.close()
            canvas.drawPath(path, paint)
        }
    }
}

internal val SHOPPING_ITEM = ActionParameters.Key<Int>("shoppingItem")

class ToggleShoppingAction : ActionCallback {
    override suspend fun onAction(context: Context, glanceId: GlanceId, parameters: ActionParameters) {
        val id = parameters[SHOPPING_ITEM] ?: return
        val dao = AkashicDatabase.default(context).shoppingItemDao()
        dao.getAll().firstOrNull { it.Id == id }?.let { dao.update(it.copy(IsDone = !it.IsDone)) }
        Widgets.refreshShopping(context)
    }
}

class ClearDoneShoppingAction : ActionCallback {
    override suspend fun onAction(context: Context, glanceId: GlanceId, parameters: ActionParameters) {
        AkashicDatabase.default(context).shoppingItemDao().deleteDone()
        Widgets.refreshShopping(context)
    }
}

class ShoppingWidgetReceiver : GlanceAppWidgetReceiver() {
    override val glanceAppWidget = ShoppingWidget()
}
