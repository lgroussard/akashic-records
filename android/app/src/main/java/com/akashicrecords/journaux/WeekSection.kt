package com.akashicrecords.journaux

import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.akashicrecords.Palette
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.data.ConfigStore
import com.akashicrecords.data.CookLog
import com.akashicrecords.data.Recipe
import com.akashicrecords.media.LocalImage
import com.akashicrecords.style.*
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

// « Cette semaine » at the top of the recipes (both looks): the two dishes of the week (WeekDishes, the same as the PC's
// with lastCooked from the CookLog), « Autres idées » (this phone only, until Monday: WeekShift) and « Tout ajouter aux
// courses » (the same code as a recipe's « Ajouter à la liste de courses », « Annuler » in the bottom strip).

/** In place of a recipe id: open that recipe straight in cooking mode (the « Plat de la semaine » widget's « Cuisiner »). */
internal const val OPEN_COOK = 1_000_000_000 // + the recipe id; positive (Launch keeps only ids > 0), below OPEN_SHOPPING

/** The recipe id an [OPEN_COOK] item asks to cook, or null. */
internal fun cookRequest(initialOpen: Int?): Int? =
    initialOpen?.takeIf { it > OPEN_COOK && it != OPEN_SHOPPING }?.let { it - OPEN_COOK }

/** Cooking mode from the start (« Avant de commencer »), as « Passer en cuisine »; null when the recipe has no step. */
internal fun cookingSessionFor(r: Recipe): CookingSession? {
    val steps = RecipeText.steps(r.Instructions)
    if (steps.isEmpty()) return null
    val base = servingsOf(r)
    return CookingSession(r.Id, r.Title, steps, r.Ingredients, base, base ?: 0, 0, prep = true)
}

internal class WeekPlan(val dishes: List<Recipe>, val onOther: (() -> Unit)?, val onAddAll: () -> Unit)

/** The week's dishes and their actions; null when there is no recipe (the section is then hidden). */
@Composable
internal fun rememberWeekPlan(db: AkashicDatabase, recipes: List<Recipe>, logs: List<CookLog>): WeekPlan? {
    val context = LocalContext.current
    val config = remember { ConfigStore(context) }
    val monday = remember { WeekDishes.weekStart() }
    var shift by remember { mutableStateOf(config.weekDishesShift().let { (m, s) -> WeekShift.current(m, s, monday) }) }
    val last = remember(logs, monday) { CookStats.lastBefore(logs, monday) }
    val dishes = remember(recipes, last, shift) {
        WeekDishes.pick(recipes, { it.Title }, { it.Ingredients }, { it.Category }, { last[it.Id] }, monday, shift)
    }
    if (dishes.isEmpty()) return null
    val app = context.applicationContext
    val defaultRoot = !com.akashicrecords.slot.ProfileSlot.active
    return WeekPlan(
        dishes = dishes,
        onOther = if (recipes.size > dishes.size) ({
            val (m, s) = config.weekDishesShift()
            val (nm, ns) = WeekShift.next(m, s, monday)
            config.saveWeekDishesShift(nm, ns)
            shift = ns
            // The « Plat de la semaine » widget follows (default data root only).
            if (defaultRoot) AppScope.launch { runCatching { com.akashicrecords.widgets.Widgets.refreshRecipes(app) } }
        }) else null,
        onAddAll = {
            val snapshot = dishes
            AppScope.launch {
                val undo = addRecipesToListUndoable(db, snapshot)
                if (defaultRoot) runCatching { com.akashicrecords.widgets.Widgets.refreshShopping(app) }
                val message = if (snapshot.size == 1) "« ${snapshot[0].Title} » ajoutée aux courses" else "${snapshot.size} recettes ajoutées aux courses"
                withContext(Dispatchers.Main) {
                    com.akashicrecords.corbeille.BinUndo.offer(message) {
                        undo()
                        if (defaultRoot) runCatching { com.akashicrecords.widgets.Widgets.refreshShopping(app) }
                    }
                }
            }
        },
    )
}

/**
 * Adds the recipes' ingredients to the shopping list (each as its page's « Ajouter à la liste de courses », at the
 * portions the recipe gives) and returns what undoes exactly that: the lines it added removed, the lines it grew put
 * back as they were.
 */
internal suspend fun addRecipesToListUndoable(db: AkashicDatabase, recipes: List<Recipe>): suspend () -> Unit = withContext(Dispatchers.IO) {
    val dao = db.shoppingItemDao()
    val before = dao.getAll().associateBy { it.Id }
    recipes.forEach { addRecipeToList(db, it, 1.0) }
    val after = dao.getAll()
    val added = after.filter { it.Id !in before }.map { it.Id }
    val grown = after.mapNotNull { a -> before[a.Id]?.takeIf { it != a } }
    val undo: suspend () -> Unit = {
        withContext(Dispatchers.IO) {
            if (added.isNotEmpty()) dao.deleteIds(added)
            grown.forEach { dao.update(it) }
        }
    }
    undo
}

/** « Cette semaine » in the Nouveau look: two cards side by side, the two actions under them. */
@Composable
internal fun WeekSectionNew(plan: WeekPlan, cooks: Map<Int, CookStats.Summary>, onOpen: (Int) -> Unit) {
    val s = LocalSectionStyle.current
    val g = s.base.grid
    Column(Modifier.fillMaxWidth().padding(horizontal = g, vertical = g)) {
        Kicker("Cette semaine")
        Spacer(Modifier.height(g))
        Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(g * 1.5f)) {
            plan.dishes.forEach { r ->
                Column(Modifier.weight(1f).clip(s.cardShape).background(s.card).clickable { onOpen(r.Id) }) {
                    Box(Modifier.fillMaxWidth().height(g * 14).background(s.pageAlt)) {
                        LocalImage(r.CoverImagePath, Modifier.fillMaxSize(), maxSide = 500)
                    }
                    Column(Modifier.padding(g)) {
                        Text(r.Title, style = s.displayText(s.base.bodySize * 1.05f), maxLines = 2, overflow = TextOverflow.Ellipsis)
                        Text(
                            CookStats.cardLine(cooks[r.Id]),
                            style = TextStyle(fontFamily = s.base.body, fontSize = s.base.smallSize, color = s.inkMuted),
                            maxLines = 1, overflow = TextOverflow.Ellipsis,
                        )
                    }
                }
            }
            if (plan.dishes.size == 1) Spacer(Modifier.weight(1f))
        }
        Row(Modifier.offset(x = -g).padding(top = g / 2), verticalAlignment = Alignment.CenterVertically) {
            plan.onOther?.let { TextAction("Autres idées", it) }
            TextAction("Tout ajouter aux courses", plan.onAddAll)
        }
    }
}

/** « Cette semaine » in the Classique look: two rows like the list's, the two actions under them. */
@Composable
internal fun WeekSectionClassic(plan: WeekPlan, cooks: Map<Int, CookStats.Summary>, onOpen: (Int) -> Unit) {
    Column(Modifier.fillMaxWidth().padding(top = 6.dp)) {
        Text("CETTE SEMAINE", fontSize = 11.sp, fontWeight = FontWeight.Bold, color = Palette.TextFaint, modifier = Modifier.padding(horizontal = 12.dp))
        plan.dishes.forEach { r ->
            Row(
                Modifier.fillMaxWidth().clickable { onOpen(r.Id) }.padding(horizontal = 12.dp, vertical = 6.dp),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                LocalImage(r.CoverImagePath, Modifier.size(48.dp).clip(RoundedCornerShape(6.dp)), maxSide = 200)
                Spacer(Modifier.width(10.dp))
                Column {
                    Text(r.Title, fontWeight = FontWeight.Bold)
                    Text(CookStats.cardLine(cooks[r.Id]), fontSize = 11.sp, color = Palette.TextMuted)
                }
            }
        }
        Row(Modifier.padding(horizontal = 4.dp)) {
            plan.onOther?.let { TextButton(onClick = it) { Text("Autres idées") } }
            TextButton(onClick = plan.onAddAll) { Text("Tout ajouter aux courses") }
        }
    }
}
