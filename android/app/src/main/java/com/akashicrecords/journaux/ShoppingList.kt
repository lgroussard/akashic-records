package com.akashicrecords.journaux

import androidx.activity.compose.BackHandler
import androidx.compose.foundation.clickable
import androidx.compose.foundation.combinedClickable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextDecoration
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.akashicrecords.Palette
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.data.Recipe
import com.akashicrecords.data.ShoppingItem
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import kotlin.math.roundToInt

// The shopping checklist, opened from the recipe list (🛒). It is filled from recipes — pick some, say for how
// many meals and people, and their ingredients are scaled and added up — or by hand, then ticked off in the
// shop. Phone only; see ShoppingItem.

// Portions the recipe gives as written: its own field, else a "Pour 4 personnes" line in the ingredients.
internal fun servingsOf(r: Recipe): Int? = r.Servings.takeIf { it > 0 } ?: ShoppingParser.servingsIn(r.Ingredients)

// Adds a recipe's ingredients, scaled by [factor], to the list. A product already waiting on the list (not
// ticked, same name and unit) grows instead of appearing twice.
internal suspend fun addRecipeToList(db: AkashicDatabase, recipe: Recipe, factor: Double) =
    addIngredientsToList(db, recipe.Title, recipe.Ingredients, factor)

// The same for some ingredient lines of a recipe only (cooking mode: « Ajouter le reste aux courses »). [source] is the
// recipe's title, shown on each line of the list.
internal suspend fun addIngredientsToList(db: AkashicDatabase, source: String, ingredients: String, factor: Double) {
    val dao = db.shoppingItemDao()
    val waiting = dao.getAll().filter { !it.IsDone }.associateBy { ShoppingParser.key(it.Name, it.Unit) }.toMutableMap()
    for (line in ShoppingParser.parse(ingredients)) {
        if (line.low != null) {
            // A range (« 5 à 6 c. à soupe d'huile ») stays a range, scaled: written out whole, it adds up with nothing.
            dao.add(ShoppingItem(Name = ShoppingParser.text(line, factor), Quantity = null, Unit = "", IsDone = false, Source = source, CreatedAt = nowIso()))
            continue
        }
        val key = ShoppingParser.key(line.name, line.unit)
        val quantity = line.quantity?.times(factor)
        val existing = waiting[key]
        if (existing == null) {
            val item = ShoppingItem(
                Name = line.name, Quantity = quantity, Unit = line.unit, IsDone = false,
                Source = source, CreatedAt = nowIso(),
            )
            waiting[key] = item.copy(Id = dao.add(item).toInt())
            continue
        }
        val sources = existing.Source.split(" · ").filter { it.isNotBlank() }
        val merged = existing.copy(
            // An amount adds to an amount; a line waiting without one ("citrons", typed by hand) takes the
            // recipe's, and one with an amount keeps it when the recipe gives none.
            Quantity = if (existing.Quantity != null && quantity != null) existing.Quantity + quantity else existing.Quantity ?: quantity,
            Source = (sources + source).distinct().joinToString(" · "),
        )
        dao.update(merged)
        waiting[key] = merged
    }
}

@Composable
internal fun ShoppingList(db: AkashicDatabase, recipes: List<Recipe>, onBack: () -> Unit) = com.akashicrecords.ClassicMaterial {
    val scope = rememberCoroutineScope()
    var items by remember { mutableStateOf<List<ShoppingItem>>(emptyList()) }
    var picking by remember { mutableStateOf(false) }
    var manual by remember { mutableStateOf("") }
    var confirmClear by remember { mutableStateOf(false) }

    val context = androidx.compose.ui.platform.LocalContext.current
    var changed by remember { mutableStateOf(false) }
    suspend fun reload() {
        items = withContext(Dispatchers.IO) { db.shoppingItemDao().getAll() }
        // The « Courses » widget shows the same list (default data root only): it follows every change made here.
        if (changed && !com.akashicrecords.slot.ProfileSlot.active) runCatching { com.akashicrecords.widgets.Widgets.refreshShopping(context.applicationContext) }
        changed = true
    }
    LaunchedEffect(Unit) { reload() }
    // Ticked from the widget while the list was open behind it: read again on coming back.
    val lifecycle = androidx.lifecycle.compose.LocalLifecycleOwner.current.lifecycle
    androidx.compose.runtime.DisposableEffect(lifecycle) {
        val observer = androidx.lifecycle.LifecycleEventObserver { _, e ->
            if (e == androidx.lifecycle.Lifecycle.Event.ON_RESUME) scope.launch { items = withContext(Dispatchers.IO) { db.shoppingItemDao().getAll() } }
        }
        lifecycle.addObserver(observer)
        onDispose { lifecycle.removeObserver(observer) }
    }

    // « Style de l'app » = Nouveau: the « Marché » look (ShoppingNew.kt), same state and actions.
    val newLook = com.akashicrecords.style.isNewLook()
    if (picking) {
        val onAddChosen: (List<Pair<Recipe, Double>>) -> Unit = { chosen ->
            scope.launch {
                withContext(Dispatchers.IO) { chosen.forEach { (recipe, factor) -> addRecipeToList(db, recipe, factor) } }
                reload()
                picking = false
            }
        }
        if (newLook) RecipePickerNew(recipes, onBack = { picking = false }, onAdd = onAddChosen)
        else RecipePicker(recipes, onBack = { picking = false }, onAdd = onAddChosen)
        return@ClassicMaterial
    }

    BackHandler(onBack = onBack)
    val todo = items.filter { !it.IsDone }
    val done = items.filter { it.IsDone }

    fun toggle(item: ShoppingItem) {
        scope.launch {
            withContext(Dispatchers.IO) { db.shoppingItemDao().update(item.copy(IsDone = !item.IsDone)) }
            reload()
        }
    }

    // « 200 g farine »: the amount read apart, so it adds up with the same product already waiting (from a recipe or typed).
    fun addManual() {
        val text = manual.trim()
        if (text.isEmpty()) return
        manual = ""
        scope.launch {
            withContext(Dispatchers.IO) {
                val line = ShoppingParser.typed(text)
                val dao = db.shoppingItemDao()
                val same = dao.getAll().firstOrNull { !it.IsDone && ShoppingParser.key(it.Name, it.Unit) == ShoppingParser.key(line.name, line.unit) }
                when {
                    same == null -> dao.add(ShoppingItem(Name = line.name, Quantity = line.quantity, Unit = line.unit, IsDone = false, Source = "", CreatedAt = nowIso()))
                    // An amount adds to an amount; a line waiting without one takes it; a bare name already waiting stays as it is.
                    line.quantity != null -> dao.update(same.copy(Quantity = (same.Quantity ?: 0.0) + line.quantity))
                    else -> {}
                }
            }
            reload()
        }
    }

    // A long press on a line: change its text (read again as typed: « 300 g farine ») or take it off the list.
    var editing by remember { mutableStateOf<ShoppingItem?>(null) }
    fun saveEdit(item: ShoppingItem, text: String) {
        val line = ShoppingParser.typed(text)
        if (line.name.isBlank()) return
        scope.launch {
            withContext(Dispatchers.IO) { db.shoppingItemDao().update(item.copy(Name = line.name, Quantity = line.quantity, Unit = line.unit)) }
            reload()
        }
    }

    // The lines go at once, with « Annuler » in the bottom bar for a few seconds (BinUndo): the table has no bin.
    fun remove(gone: List<ShoppingItem>, message: String) {
        if (gone.isEmpty()) return
        scope.launch {
            withContext(Dispatchers.IO) { db.shoppingItemDao().deleteIds(gone.map { it.Id }) }
            reload()
            com.akashicrecords.corbeille.BinUndo.offer(message) {
                withContext(Dispatchers.IO) { db.shoppingItemDao().restore(gone) }
                reload()
            }
        }
    }

    fun removeDone() = remove(items.filter { it.IsDone }, "Cochés retirés de la liste")

    if (newLook) ShoppingListNew(
        todo = todo,
        done = done,
        manual = manual,
        onManual = { manual = it },
        onAddManual = ::addManual,
        onToggle = ::toggle,
        onEdit = { editing = it },
        onPick = { picking = true },
        onBack = onBack,
        onRemoveDone = ::removeDone,
        onClear = { confirmClear = true },
    ) else Column(Modifier.fillMaxSize()) {
        Row(Modifier.fillMaxWidth().padding(horizontal = 4.dp), verticalAlignment = Alignment.CenterVertically) {
            TextButton(onClick = onBack) { Text("← Recettes") }
            Spacer(Modifier.weight(1f))
            TextButton(onClick = { picking = true }) { Text("＋ Depuis des recettes") }
        }
        Row(Modifier.padding(horizontal = 12.dp), verticalAlignment = Alignment.CenterVertically) {
            OutlinedTextField(
                manual, { manual = it },
                placeholder = { Text("Ajouter un article") },
                singleLine = true,
                modifier = Modifier.weight(1f),
            )
            Spacer(Modifier.width(8.dp))
            Button(onClick = { addManual() }, enabled = manual.isNotBlank()) { Text("+") }
        }
        LazyColumn(Modifier.fillMaxWidth().weight(1f)) {
            if (items.isEmpty()) item {
                Text(
                    "Liste vide. « ＋ Depuis des recettes » la remplit avec les ingrédients des recettes choisies.",
                    color = Palette.TextMuted, modifier = Modifier.padding(12.dp),
                )
            }
            // No item keys on purpose: a ticked line moves to the bottom block, and a keyed list would scroll after it
            // when it was the first one on screen. Without keys the view stays where the user was reading.
            // By aisle, as the shop is walked (a heading per aisle once there are two).
            val aisles = ShoppingAisles.group(todo) { it.Name }
            for ((aisle, lines) in aisles) {
                if (aisles.size > 1) item {
                    Text(aisle, fontSize = 12.sp, fontWeight = FontWeight.Bold, color = Palette.TextMuted, modifier = Modifier.padding(start = 12.dp, top = 10.dp, bottom = 2.dp))
                }
                items(lines) { ShoppingRow(it, onEdit = { editing = it }) { toggle(it) } }
            }
            if (done.isNotEmpty()) {
                item {
                    Row(Modifier.fillMaxWidth().padding(start = 12.dp, top = 10.dp), verticalAlignment = Alignment.CenterVertically) {
                        Text("Dans le panier (${done.size})", fontSize = 12.sp, color = Palette.TextMuted, modifier = Modifier.weight(1f))
                        TextButton(onClick = { removeDone() }) { Text("Retirer les cochés") }
                    }
                }
                items(done) { ShoppingRow(it, onEdit = { editing = it }) { toggle(it) } }
            }
            if (items.isNotEmpty()) item { Column {
                Text(SHOPPING_EDIT_HINT, fontSize = 12.sp, color = Palette.TextMuted, modifier = Modifier.padding(start = 12.dp, top = 12.dp))
                TextButton(onClick = { confirmClear = true }, modifier = Modifier.padding(start = 4.dp, top = 4.dp, bottom = 24.dp)) {
                    Text("Vider la liste", color = Palette.TextMuted)
                }
            } }
        }
    }

    if (confirmClear) {
        AlertDialog(
            onDismissRequest = { confirmClear = false },
            title = { Text("Vider la liste de courses ?") },
            text = { Text("Elle pourra être rétablie quelques secondes (« Annuler », en bas de l'écran).") },
            confirmButton = { TextButton(onClick = { confirmClear = false; remove(items, "Liste de courses vidée") }) { Text("Vider") } },
            dismissButton = { TextButton(onClick = { confirmClear = false }) { Text("Annuler") } },
        )
    }

    editing?.let { item ->
        var text by remember(item.Id) { mutableStateOf(ShoppingParser.display(item.Name, item.Quantity, item.Unit)) }
        AlertDialog(
            onDismissRequest = { editing = null },
            title = { Text("Article") },
            text = { OutlinedTextField(text, { text = it }, singleLine = true, modifier = Modifier.fillMaxWidth()) },
            confirmButton = {
                TextButton(onClick = { editing = null; saveEdit(item, text) }, enabled = text.isNotBlank()) { Text("Enregistrer") }
            },
            dismissButton = {
                Row {
                    TextButton(onClick = {
                        editing = null
                        remove(listOf(item), "« ${ShoppingParser.display(item.Name, item.Quantity, item.Unit)} » retiré de la liste")
                    }) { Text("Retirer", color = Palette.TextMuted) }
                    TextButton(onClick = { editing = null }) { Text("Annuler") }
                }
            },
        )
    }
}

internal const val SHOPPING_EDIT_HINT = "Appui long sur un article : le modifier ou le retirer."

@OptIn(androidx.compose.foundation.ExperimentalFoundationApi::class)
@Composable
private fun ShoppingRow(item: ShoppingItem, onEdit: () -> Unit, onToggle: () -> Unit) {
    Row(
        Modifier.fillMaxWidth().combinedClickable(onClick = onToggle, onLongClick = onEdit).padding(horizontal = 4.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Checkbox(checked = item.IsDone, onCheckedChange = { onToggle() })
        Column(Modifier.padding(vertical = 4.dp)) {
            Text(
                ShoppingParser.display(item.Name, item.Quantity, item.Unit),
                color = if (item.IsDone) Palette.TextMuted else Color.Unspecified,
                textDecoration = if (item.IsDone) TextDecoration.LineThrough else null,
            )
            if (item.Source.isNotBlank()) Text(item.Source, fontSize = 11.sp, color = Palette.TextFaint)
        }
    }
}

// Pick the recipes to shop for. "Personnes" applies to all of them; each ticked recipe has its own number of
// meals, starting at one (quantities × people × meals ÷ portions). A recipe that does not say its portions cannot be
// scaled: its quantities go in unchanged.
@Composable
private fun RecipePicker(recipes: List<Recipe>, onBack: () -> Unit, onAdd: (List<Pair<Recipe, Double>>) -> Unit) {
    BackHandler(onBack = onBack)
    var people by rememberSaveable { mutableStateOf(1) }
    // Recipe id -> meals wanted, for the ticked recipes.
    var meals by remember { mutableStateOf<Map<Int, Int>>(emptyMap()) }

    fun factorOf(r: Recipe): Double {
        val servings = servingsOf(r) ?: return 1.0
        // Applied once: the people to feed, times the meals, over the portions the recipe gives as written.
        return (meals[r.Id] ?: 1) * people / servings.toDouble()
    }

    Column(Modifier.fillMaxSize()) {
        Row(Modifier.fillMaxWidth().padding(horizontal = 4.dp), verticalAlignment = Alignment.CenterVertically) {
            TextButton(onClick = onBack) { Text("← Liste") }
            Spacer(Modifier.weight(1f))
            Button(
                onClick = { onAdd(recipes.filter { it.Id in meals }.map { it to factorOf(it) }) },
                enabled = meals.isNotEmpty(),
                modifier = Modifier.padding(end = 8.dp),
            ) { Text("Ajouter à la liste") }
        }
        Row(Modifier.fillMaxWidth().padding(horizontal = 12.dp), verticalAlignment = Alignment.CenterVertically) {
            Text("Personnes", modifier = Modifier.weight(1f))
            Stepper(people, min = 1) { people = it }
        }
        HorizontalDivider()
        LazyColumn(Modifier.fillMaxWidth().weight(1f)) {
            if (recipes.isEmpty()) item {
                Text("Aucune recette dans le journal.", color = Palette.TextMuted, modifier = Modifier.padding(12.dp))
            }
            items(recipes, key = { it.Id }) { r ->
                val servings = servingsOf(r)
                val chosen = r.Id in meals
                fun toggle() {
                    // One meal to start with, whatever « Personnes » says (it used to start at portions ÷ people, so the
                    // quantities depended on whether « Personnes » was set before or after ticking: counted twice).
                    meals = if (chosen) meals - r.Id else meals + (r.Id to 1)
                }
                Row(
                    Modifier.fillMaxWidth().clickable { toggle() }.padding(horizontal = 4.dp),
                    verticalAlignment = Alignment.CenterVertically,
                ) {
                    Checkbox(checked = chosen, onCheckedChange = { toggle() })
                    Column(Modifier.weight(1f).padding(vertical = 6.dp)) {
                        Text(RecipeVersions.fullTitle(r), fontWeight = FontWeight.Bold)
                        Text(
                            when {
                                servings == null -> "Portions non indiquées : quantités de la recette, sans ajustement"
                                chosen -> "Recette pour $servings portions · quantités × ${factorText(factorOf(r))}"
                                else -> "Recette pour $servings portions"
                            },
                            fontSize = 11.sp, color = Palette.TextMuted,
                        )
                    }
                    if (chosen && servings != null) {
                        Column(horizontalAlignment = Alignment.CenterHorizontally) {
                            Text("Repas", fontSize = 10.sp, color = Palette.TextFaint)
                            Stepper(meals[r.Id] ?: 1, min = 1) { meals = meals + (r.Id to it) }
                        }
                    }
                }
            }
        }
    }
}

internal fun factorText(f: Double): String {
    val r = (f * 100).roundToInt() / 100.0
    return if (r == r.toInt().toDouble()) r.toInt().toString() else r.toString().replace('.', ',')
}

@Composable
private fun Stepper(value: Int, min: Int, onChange: (Int) -> Unit) {
    Row(verticalAlignment = Alignment.CenterVertically) {
        TextButton(onClick = { onChange(value - 1) }, enabled = value > min) { Text("−", fontSize = 18.sp) }
        Text(value.toString(), fontWeight = FontWeight.Bold)
        TextButton(onClick = { onChange(value + 1) }, enabled = value < 99) { Text("+", fontSize = 18.sp) }
    }
}
