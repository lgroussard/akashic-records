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
    // Courses « Marché »: a white card (deep green-black at night) under a slate band where « Courses » is set in Young
    // Serif (drawn with the bundled font) beside the count to buy; one line per item, a round box to tick, the amount in
    // tomato then the product in the system sans; ticked lines struck through, « Retirer les cochés » at the bottom.
    @Composable
    override fun Content(context: Context, data: List<ShoppingItem>) {
        val todo = data.filter { !it.IsDone }
        val done = data.filter { it.IsDone }
        val open = W.open(context, "Journaux", "Recipes").apply { putExtra(Launch.EXTRA_ITEM, OPEN_SHOPPING) }
        WidgetCard(Material.SHOPPING, padded = false, dark = Material.SHOPPING_DARK) {
            Row(
                GlanceModifier.fillMaxWidth().background(dn(SLATE, SLATE_DARK)).padding(horizontal = 14.dp, vertical = 10.dp).clickable(actionStartActivity(open)),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                DisplayTitle(context, "Courses", Face.YOUNG_SERIF, 20f, fixed(BAND_INK), maxWidthDp = 120)
                Spacer(GlanceModifier.width(8.dp))
                if (data.isNotEmpty()) Text(
                    "${todo.size} à prendre", style = TextStyle(color = dn(0xFFBFC8BE, 0xFFAEB8AE), fontSize = 12.sp),
                    maxLines = 1, modifier = GlanceModifier.defaultWeight(),
                )
            }
            if (data.isEmpty()) {
                Text(
                    "Liste vide. Ajoute des recettes depuis Recettes.", style = TextStyle(color = W.muted, fontSize = 13.sp),
                    modifier = GlanceModifier.padding(14.dp).clickable(actionStartActivity(open)),
                )
                return@WidgetCard
            }
            LazyColumn(GlanceModifier.fillMaxWidth().defaultWeight().padding(horizontal = 14.dp)) {
                items(todo + done, itemId = { it.Id.toLong() }) { item -> Line(item) }
            }
            if (done.isNotEmpty()) Text(
                "Retirer les cochés", style = TextStyle(color = W.accent, fontSize = 12.sp, textAlign = TextAlign.End),
                modifier = GlanceModifier.fillMaxWidth().padding(start = 14.dp, end = 14.dp, top = 6.dp, bottom = 10.dp)
                    .clickable(actionRunCallback<ClearDoneShoppingAction>()),
            )
        }
    }

    @Composable
    private fun Line(item: ShoppingItem) {
        val name = item.Name.trim()
        val full = ShoppingParser.display(name, item.Quantity, item.Unit)
        // The amount alone (« 400 g de » → « 400 g »), set apart in tomato; the product after it.
        val amount = if (item.Quantity != null && full.endsWith(name) && full.length > name.length)
            full.removeSuffix(name).trim().removeSuffix(" de").removeSuffix(" d'").removeSuffix("d'").trim() else ""
        Column(GlanceModifier.fillMaxWidth().clickable(actionRunCallback<ToggleShoppingAction>(actionParametersOf(SHOPPING_ITEM to item.Id)))) {
            Box(GlanceModifier.fillMaxWidth().height(1.dp).background(W.tile)) {}
            Row(GlanceModifier.fillMaxWidth().padding(vertical = 6.dp), verticalAlignment = Alignment.CenterVertically) {
                if (item.IsDone) {
                    Box(GlanceModifier.size(20.dp).cornerRadius(10.dp).background(dn(TICK, TICK_DARK)), contentAlignment = Alignment.Center) {
                        Text("✓", style = TextStyle(color = dn(0xFFFFFFFF, 0xFF101716), fontSize = 12.sp, fontWeight = FontWeight.Bold))
                    }
                } else {
                    // A ring: the rule colour, a disc of the card inside.
                    Box(GlanceModifier.size(20.dp).cornerRadius(10.dp).background(W.faint).padding(2.dp)) {
                        Box(GlanceModifier.fillMaxSize().cornerRadius(8.dp).background(W.bg)) {}
                    }
                }
                Spacer(GlanceModifier.width(10.dp))
                if (amount.isNotEmpty() && !item.IsDone) {
                    Text(amount, style = TextStyle(color = W.accent, fontSize = 14.sp, fontWeight = FontWeight.Medium), maxLines = 1)
                    Spacer(GlanceModifier.width(4.dp))
                }
                Text(
                    if (item.IsDone || amount.isEmpty()) full else name,
                    style = TextStyle(
                        color = if (item.IsDone) W.faint else W.text, fontSize = 14.sp,
                        textDecoration = if (item.IsDone) TextDecoration.LineThrough else TextDecoration.None,
                    ),
                    maxLines = 2, modifier = GlanceModifier.defaultWeight(),
                )
            }
        }
    }

    private companion object {
        // Courses « Marché » tokens (copies until style/CoursesStyles.kt exists).
        const val SLATE = 0xFF26302B
        const val SLATE_DARK = 0xFF1E2926
        const val BAND_INK = 0xFFF4F1E8
        const val TICK = 0xFF4C8A3A
        const val TICK_DARK = 0xFF8BC37A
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
