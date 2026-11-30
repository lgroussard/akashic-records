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
import androidx.glance.layout.Alignment
import androidx.glance.layout.Box
import androidx.glance.layout.size
import androidx.glance.layout.Column
import androidx.glance.layout.Row
import androidx.glance.layout.Spacer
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

    @Composable
    override fun Content(context: Context, data: List<ShoppingItem>) {
        val todo = data.filter { !it.IsDone }
        val done = data.filter { it.IsDone }
        val open = W.open(context, "Journaux", "Recipes").apply { putExtra(Launch.EXTRA_ITEM, OPEN_SHOPPING) }
        WidgetCard() {
            // The count left to buy, large; the list under it, ticked lines last.
            Row(GlanceModifier.fillMaxWidth().clickable(actionStartActivity(open)), verticalAlignment = Alignment.Bottom) {
                Text(if (data.isEmpty()) "0" else todo.size.toString(), style = TextStyle(color = W.text, fontSize = 30.sp, fontWeight = FontWeight.Bold))
                Spacer(GlanceModifier.width(8.dp))
                Column(GlanceModifier.defaultWeight().padding(bottom = 5.dp)) {
                    Text(if (todo.size == 1) "article à prendre" else "articles à prendre", style = TextStyle(color = W.muted, fontSize = 12.sp))
                    WidgetHeader("Courses")
                }
                if (done.isNotEmpty()) Text(
                    "Retirer les cochés",
                    style = TextStyle(color = W.accent, fontSize = 11.sp),
                    modifier = GlanceModifier.padding(start = 8.dp, bottom = 6.dp).clickable(actionRunCallback<ClearDoneShoppingAction>()),
                )
            }
            Spacer(GlanceModifier.height(6.dp))
            if (data.isEmpty()) {
                Text(
                    "Liste vide. Ajoute des recettes depuis Recettes › 🛒.",
                    style = TextStyle(color = W.muted, fontSize = 13.sp),
                    modifier = GlanceModifier.clickable(actionStartActivity(open)),
                )
                return@WidgetCard
            }
            LazyColumn {
                items(todo + done, itemId = { it.Id.toLong() }) { item -> Line(item) }
            }
        }
    }

    @Composable
    private fun Line(item: ShoppingItem) {
        Row(
            GlanceModifier.fillMaxWidth().padding(vertical = 5.dp)
                .clickable(actionRunCallback<ToggleShoppingAction>(actionParametersOf(SHOPPING_ITEM to item.Id))),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            // A round checkbox: an empty ring, or filled when ticked.
            Box(
                GlanceModifier.size(20.dp).cornerRadius(10.dp).background(if (item.IsDone) W.accent else W.tile),
                contentAlignment = Alignment.Center,
            ) { if (item.IsDone) Text("✓", style = TextStyle(color = W.text, fontSize = 12.sp, fontWeight = FontWeight.Bold)) }
            Spacer(GlanceModifier.width(10.dp))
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
