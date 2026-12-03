package com.akashicrecords.journaux

import com.akashicrecords.style.chipRowScroll
import com.akashicrecords.style.keepInView
import com.akashicrecords.style.rememberChipRowState
import com.akashicrecords.sortedByFrench
import android.media.AudioManager
import android.media.ToneGenerator
import androidx.activity.compose.BackHandler
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.PickVisualMediaRequest
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Checkbox
import androidx.compose.material3.CheckboxDefaults
import androidx.compose.material3.Text
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalView
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.em
import com.akashicrecords.SwipePages
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.data.Observation
import com.akashicrecords.data.Recipe
import com.akashicrecords.media.LocalImage
import com.akashicrecords.media.MediaFiles
import com.akashicrecords.style.*
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

// Recettes in the new look (« Style de l'app » = Nouveau; Classique = RecipesJournal.kt). Same features as the
// classic screens: search, category chips (and swipe between them), new recipe, shopping list, one page per
// recipe swiped through the filtered list, auto-saved fields, cover photo, observations, delete. The page reads
// as a recipe (photo, ingredients ticked off and scaled to the portions, numbered steps) and « Modifier » opens
// its fields; « Passer en cuisine » shows one step at a time, large, with the screen kept on.

@Composable
internal fun RecipesJournalNew(db: AkashicDatabase, initialOpen: Int?) {
    val scope = rememberCoroutineScope()
    var recipes by remember { mutableStateOf<List<Recipe>>(emptyList()) }
    var search by rememberSaveable { mutableStateOf("") }
    var category by rememberSaveable { mutableStateOf<String?>(null) }
    var openId by rememberSaveable { mutableStateOf(initialOpen?.takeIf { it != OPEN_SHOPPING }) }
    var shopping by rememberSaveable { mutableStateOf(initialOpen == OPEN_SHOPPING) }
    // The recipe « + Nouvelle recette » just created: removed if left as it came (see dropRecipeIfUntouched).
    var fresh by rememberSaveable { mutableStateOf<Int?>(null) }
    com.akashicrecords.collections.DropUntouchedOnLeave({ fresh }) { dropRecipeIfUntouched(db, it) }
    // Kept across a rotation (and the app sent to the back): the cooking page, its step and timer stay where they were.
    var cooking by rememberSaveable(stateSaver = CookingSessionSaver) { mutableStateOf<CookingSession?>(null) }

    suspend fun reload() {
        recipes = withContext(Dispatchers.IO) { db.recipeDao().getAll() }.sortedByFrench { it.Title }
    }
    LaunchedEffect(Unit) { reload() }
    LaunchedEffect(openId) {
        val f = fresh ?: return@LaunchedEffect
        if (openId == f) return@LaunchedEffect
        fresh = null
        dropRecipeIfUntouched(db, f)
        reload()
    }
    val synced by com.akashicrecords.sync.SyncService.dataVersion.collectAsState()
    LaunchedEffect(synced) { if (synced > 0) reload() }

    val categories = recipeCategories(recipes)
    fun inCategory(r: Recipe, c: String?) =
        (c == null || sameCategory(r.Category, c)) &&
            (search.isBlank() || listOf(r.Title, r.Tags, r.Ingredients).any { it.contains(search, true) })
    val filtered = recipes.filter { inCategory(it, category) }
    val closePage = { openId = null; scope.launch { reload() }; Unit }

    // The shopping list has its own personality (« Marché », ShoppingNew.kt), picked inside ShoppingList.
    if (shopping) {
        ShoppingList(db, recipes, onBack = { shopping = false })
        return
    }

    ProvideSectionStyle(RecipesStyles) {
        val s = LocalSectionStyle.current
        val c = cooking
        val open = openId
        when {
            c != null -> {
                BackHandler { cooking = null }
                CookingMode(c, onExit = { cooking = null })
            }
            open != null -> Column(Modifier.fillMaxSize().background(s.page)) {
                BackHandler(onBack = closePage)
                val index = filtered.indexOfFirst { it.Id == open }
                RecipeNavBar(
                    onBack = closePage,
                    onPrev = filtered.getOrNull(index - 1)?.let { p -> { openId = p.Id } },
                    onNext = filtered.getOrNull(index + 1)?.takeIf { index >= 0 }?.let { n -> { openId = n.Id } },
                )
                val page: @Composable (Int) -> Unit = { id ->
                    RecipeLoaderNew(db, id, onDeleted = closePage, onSaved = { scope.launch { reload() } }, onCook = { cooking = it })
                }
                if (index < 0) {
                    key(open) { page(open) }
                } else {
                    SwipePages(
                        count = filtered.size,
                        page = index,
                        onPageChange = { openId = filtered[it].Id },
                        key = { filtered[it].Id },
                        modifier = Modifier.fillMaxSize(),
                    ) { p -> page(filtered[p].Id) }
                }
            }
            else -> RecipeList(
                recipes = recipes,
                categories = categories,
                search = search,
                onSearch = { search = it },
                category = category,
                onCategory = { category = it },
                inCategory = ::inCategory,
                onOpen = { openId = it },
                onShopping = { shopping = true },
                onNew = {
                    scope.launch {
                        val id = withContext(Dispatchers.IO) {
                            db.recipeDao().add(
                                Recipe(
                                    Title = NEW_RECIPE_TITLE, Category = category ?: "", Ingredients = "", Instructions = "",
                                    Notes = "", Tags = "", CoverImagePath = null, CreatedAt = nowIso(),
                                ),
                            ).toInt()
                        }
                        com.akashicrecords.sync.SyncHold.touch("Recipe", id) // just created: not sent before a word is in it
                        reload()
                        search = ""
                        fresh = id
                        openId = id
                    }
                },
            )
        }
    }
}

@Composable
private fun RecipeList(
    recipes: List<Recipe>,
    categories: List<String>,
    search: String,
    onSearch: (String) -> Unit,
    category: String?,
    onCategory: (String?) -> Unit,
    inCategory: (Recipe, String?) -> Boolean,
    onOpen: (Int) -> Unit,
    onShopping: () -> Unit,
    onNew: () -> Unit,
) {
    val s = LocalSectionStyle.current
    val g = s.base.grid
    // List pages: "Toutes" then one per category — the chips and a swipe move between them.
    val pagesByCategory: List<String?> = listOf<String?>(null) + categories
    // Sideways: the title, search, buttons and categories in a pane on the left, the list at full height on the
    // right (stacked, the header alone filled the screen and the list had no room left).
    val landscape = com.akashicrecords.isLandscape()
    val header: @Composable ColumnScope.() -> Unit = {
        Row(
            Modifier.fillMaxWidth().padding(start = s.pageInsetStart, end = s.base.gutter, top = s.base.titleTop),
            verticalAlignment = Alignment.Bottom,
        ) {
            SectionTitle("Recettes", Modifier.weight(1f))
            Text(
                if (recipes.size == 1) "1 recette" else "${recipes.size} recettes",
                style = TextStyle(fontFamily = s.base.body, fontSize = s.base.smallSize, color = s.inkMuted),
                modifier = Modifier.padding(bottom = g),
            )
        }
        Spacer(Modifier.height(g * 2))
        TokenTextField(
            search, onSearch,
            placeholder = "Chercher un plat, un ingrédient…",
            singleLine = true,
            modifier = Modifier.padding(horizontal = s.base.gutter),
        )
        Spacer(Modifier.height(g * 1.5f))
        Row(Modifier.padding(horizontal = s.base.gutter), horizontalArrangement = Arrangement.spacedBy(g)) {
            PillButton("+ Nouvelle recette", onNew)
            PillButton("Liste de courses", onShopping, primary = false)
        }
        if (categories.isNotEmpty()) {
            Spacer(Modifier.height(g * 1.5f))
            val chipRow = rememberChipRowState()
            Row(
                Modifier.chipRowScroll(chipRow).padding(horizontal = s.base.gutter),
                horizontalArrangement = Arrangement.spacedBy(g * 0.75f),
            ) {
                PillChip("Toutes", selected = category == null, modifier = Modifier.keepInView(chipRow, category == null), onClick = { onCategory(null) })
                categories.forEach { c -> PillChip(c, selected = category == c, modifier = Modifier.keepInView(chipRow, category == c), onClick = { onCategory(if (category == c) null else c) }) }
            }
        }
    }
    val list: @Composable (Modifier) -> Unit = { m ->
        SwipePages(
            count = pagesByCategory.size,
            page = pagesByCategory.indexOf(category).coerceAtLeast(0),
            onPageChange = { onCategory(pagesByCategory[it]) },
            modifier = m,
        ) { page ->
            val shown = recipes.filter { inCategory(it, pagesByCategory[page]) }
            LazyColumn(Modifier.fillMaxSize(), contentPadding = PaddingValues(horizontal = s.base.gutter - g, vertical = g)) {
                if (shown.isEmpty()) item {
                    Text(
                        if (recipes.isEmpty()) "Aucune recette. « + Nouvelle recette » pour en créer une." else "Aucun résultat.",
                        style = s.bodyText(s.inkMuted),
                        modifier = Modifier.padding(g),
                    )
                }
                items(shown, key = { it.Id }) { r -> RecipeRow(r) { onOpen(r.Id) } }
            }
        }
    }
    if (landscape) {
        Row(Modifier.fillMaxSize().background(s.page)) {
            Column(Modifier.fillMaxWidth(0.42f).fillMaxHeight().verticalScroll(rememberScrollState()).padding(bottom = g * 2)) { header() }
            list(Modifier.weight(1f).fillMaxHeight())
        }
    } else {
        Column(Modifier.fillMaxSize().background(s.page)) {
            header()
            Spacer(Modifier.height(g))
            list(Modifier.fillMaxWidth().weight(1f))
        }
    }
}

@Composable
private fun RecipeRow(r: Recipe, onClick: () -> Unit) {
    val s = LocalSectionStyle.current
    val g = s.base.grid
    Row(
        Modifier.fillMaxWidth().clip(s.cardShape).clickable(onClick = onClick).padding(g),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Box(Modifier.size(g * 9).clip(s.photoShape).background(s.pageAlt)) {
            LocalImage(r.CoverImagePath, Modifier.fillMaxSize(), maxSide = 300)
        }
        Spacer(Modifier.width(g * 1.5f))
        Column(Modifier.weight(1f)) {
            Text(r.Title, style = s.displayText(s.base.bodySize * 1.15f), maxLines = 2, overflow = TextOverflow.Ellipsis)
            val meta = listOfNotNull(
                r.Category.trim().takeIf { it.isNotEmpty() },
                servingsOf(r)?.let { "$it pers." },
            ).joinToString(" · ")
            if (meta.isNotEmpty()) Text(meta, style = TextStyle(fontFamily = s.base.body, fontSize = s.base.smallSize, color = s.inkMuted))
        }
    }
}

/** ← Recettes, and the neighbours in the list the page was opened from. */
@Composable
private fun RecipeNavBar(onBack: () -> Unit, onPrev: (() -> Unit)?, onNext: (() -> Unit)?) {
    val s = LocalSectionStyle.current
    Row(
        Modifier.fillMaxWidth().padding(horizontal = s.base.gutter - s.base.grid),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        TextAction("‹ Recettes", onBack)
        Spacer(Modifier.weight(1f))
        TextAction("Préc.", { onPrev?.invoke() }, enabled = onPrev != null, color = s.inkMuted)
        TextAction("Suiv.", { onNext?.invoke() }, enabled = onNext != null, color = s.inkMuted)
    }
}

// Always reads the row fresh from the DB (as the classic page), and again after a sync that received something.
@Composable
private fun RecipeLoaderNew(db: AkashicDatabase, id: Int, onDeleted: () -> Unit, onSaved: () -> Unit, onCook: (CookingSession) -> Unit) {
    var recipe by remember { mutableStateOf<Recipe?>(null) }
    val synced by com.akashicrecords.sync.SyncService.dataVersion.collectAsState()
    LaunchedEffect(id, synced) { awaitPendingWrites(); recipe = withContext(Dispatchers.IO) { db.recipeDao().getById(id) } }
    recipe?.let { key(it) { RecipePageNew(db, it, onDeleted, onSaved, onCook) } }
}

@Composable
private fun RecipePageNew(db: AkashicDatabase, recipe: Recipe, onDeleted: () -> Unit, onSaved: () -> Unit, onCook: (CookingSession) -> Unit) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    val s = LocalSectionStyle.current
    val g = s.base.grid
    var r by remember { mutableStateOf(recipe) }
    var confirm by remember { mutableStateOf(false) }
    // A recipe with nothing in it yet (just created) opens on its fields.
    var editing by rememberSaveable { mutableStateOf(recipe.Ingredients.isBlank() && recipe.Instructions.isBlank()) }
    var viewing by remember { mutableStateOf(false) }
    var status by remember { mutableStateOf<String?>(null) }

    AutoSave(r) { v -> withContext(Dispatchers.IO) { db.recipeDao().update(v) } }

    val pick = rememberLauncherForActivityResult(ActivityResultContracts.PickVisualMedia()) { uri ->
        if (uri != null) scope.launch {
            val old = r.CoverImagePath
            val rel = withContext(Dispatchers.IO) { MediaFiles.import(context, uri, "recipes") }
            r = r.copy(CoverImagePath = rel)
            withContext(Dispatchers.IO) {
                db.recipeDao().update(r)
                MediaFiles.delete(context, old) // only after the DB points at the new file
            }
            onSaved()
        }
    }
    val pickPhoto = { pick.launch(PickVisualMediaRequest(ActivityResultContracts.PickVisualMedia.ImageOnly)) }

    val base = servingsOf(r)
    var people by remember(base) { mutableStateOf(base ?: 0) }
    val factor = if (base != null && people > 0) people.toDouble() / base else 1.0
    val ingredients = RecipeText.ingredients(r.Ingredients, factor)
    val steps = RecipeText.steps(r.Instructions)
    var ticked by remember { mutableStateOf(emptySet<Int>()) }
    fun cook(start: Int) = onCook(CookingSession(r.Title, steps, ingredients, start))

    Column(Modifier.fillMaxSize().verticalScroll(rememberScrollState())) {
        // The photo, large. Touching it opens it full screen (zoom, pan, edits); no photo: touch to add one.
        Box(
            Modifier.padding(horizontal = s.base.gutter).fillMaxWidth().height(g * 30).clip(s.cardShape).background(s.pageAlt)
                .clickable { if (r.CoverImagePath != null) viewing = true else pickPhoto() },
            contentAlignment = Alignment.Center,
        ) {
            if (r.CoverImagePath != null) LocalImage(r.CoverImagePath, Modifier.fillMaxSize(), maxSide = 1600)
            else Text("Ajouter une photo", style = s.bodyText(s.accentInk))
        }
        Column(Modifier.padding(horizontal = s.base.gutter)) {
            Spacer(Modifier.height(g * 2))
            val kicker = listOfNotNull(r.Category.trim().takeIf { it.isNotEmpty() }, base?.let { "$it pers." }).joinToString(" · ")
            if (kicker.isNotEmpty()) Kicker(kicker)
            SectionTitle(r.Title.ifBlank { "Sans titre" }, Modifier.padding(top = g / 2), maxLines = 4) // the whole title, on as many lines as it needs
            Spacer(Modifier.height(g * 2))
            Row(horizontalArrangement = Arrangement.spacedBy(g), verticalAlignment = Alignment.CenterVertically) {
                if (steps.isNotEmpty() && !editing) PillButton("Passer en cuisine", { cook(0) })
                PillButton(if (editing) "Terminé" else "Modifier", { editing = !editing }, primary = false)
            }
            // No photo yet: the large tile above is the one « Ajouter une photo ». With one: changed from here.
            if (r.CoverImagePath != null) Row(Modifier.padding(top = g / 2), verticalAlignment = Alignment.CenterVertically) {
                TextAction("Changer la photo", pickPhoto, Modifier.offset(x = -g), size = s.base.smallSize)
            }

            if (editing) {
                Spacer(Modifier.height(g))
                val gap = Modifier.padding(vertical = g)
                TokenTextField(r.Title, { r = r.copy(Title = it) }, gap, label = "Titre", singleLine = true)
                TokenTextField(r.Category, { r = r.copy(Category = it) }, gap, label = "Catégorie", singleLine = true)
                // Empty = not said; the shopping list then falls back on a "Pour 4 personnes" line in the ingredients.
                TokenTextField(
                    if (r.Servings > 0) r.Servings.toString() else "",
                    { r = r.copy(Servings = it.filter(Char::isDigit).take(3).toIntOrNull() ?: 0) },
                    gap, label = "Portions que donne la recette", singleLine = true,
                )
                TokenTextField(r.Ingredients, { r = r.copy(Ingredients = it) }, gap, label = "Ingrédients (un par ligne)", minLines = 4)
                TokenTextField(r.Instructions, { r = r.copy(Instructions = it) }, gap, label = "Préparation (une étape par ligne)", minLines = 6)
                TokenTextField(r.Notes, { r = r.copy(Notes = it) }, gap, label = "Notes personnelles", minLines = 2)
                TokenTextField(r.Tags, { r = r.copy(Tags = it) }, gap, label = "Tags", singleLine = true)
            } else {
                if (ingredients.isEmpty() && steps.isEmpty()) {
                    Spacer(Modifier.height(g * 2))
                    Text("Rien d'écrit encore : « Modifier » pour remplir la recette.", style = s.bodyText(s.inkMuted))
                }
                if (ingredients.isNotEmpty()) {
                    Spacer(Modifier.height(g * 3))
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        SectionHeading("Ingrédients", Modifier.weight(1f))
                        if (base != null) ServingsStepper(people) { people = it }
                    }
                    Spacer(Modifier.height(g))
                    ingredients.forEachIndexed { i, ing -> IngredientRow(ing, i in ticked) { ticked = if (i in ticked) ticked - i else ticked + i } }
                    TextAction(
                        "Ajouter à la liste de courses →",
                        {
                            val snapshot = r
                            scope.launch {
                                withContext(Dispatchers.IO) { addRecipeToList(db, snapshot, factor) }
                                // The « Courses » widget follows the list (default data root only), as ShoppingList does.
                                if (!com.akashicrecords.slot.ProfileSlot.active) runCatching { com.akashicrecords.widgets.Widgets.refreshShopping(context.applicationContext) }
                                status = "Ajouté à la liste de courses" + if (base != null) " ($people pers.)." else "."
                            }
                        },
                        Modifier.offset(x = -g).padding(top = g),
                    )
                    status?.let { Text(it, style = TextStyle(fontFamily = s.base.body, fontSize = s.base.smallSize, color = s.inkMuted)) }
                }
                if (steps.isNotEmpty()) {
                    Spacer(Modifier.height(g * 3))
                    SectionHeading("Préparation")
                    Spacer(Modifier.height(g * 1.5f))
                    steps.forEachIndexed { i, step -> StepRow(i + 1, step) { cook(i) } }
                }
                if (r.Notes.isNotBlank()) {
                    Spacer(Modifier.height(g * 2))
                    StyleCard {
                        Text("Notes", style = s.displayText(s.base.bodySize * 1.1f))
                        Spacer(Modifier.height(g / 2))
                        Text(r.Notes, style = s.bodyText(s.inkSoft))
                    }
                }
                val tags = r.Tags.split(',').map { it.trim() }.filter { it.isNotEmpty() }
                if (tags.isNotEmpty()) {
                    Spacer(Modifier.height(g * 2))
                    Row(Modifier.horizontalScroll(rememberScrollState()), horizontalArrangement = Arrangement.spacedBy(g * 0.75f)) {
                        tags.forEach { PillChip(it) }
                    }
                }
            }
            StyledObservations(rememberObservations(db, "Recipe", r.Id))
            Spacer(Modifier.height(g * 2))
            TextAction("Supprimer la recette", { confirm = true }, Modifier.offset(x = -g), color = s.inkMuted, size = s.base.smallSize)
            Spacer(Modifier.height(g * 3))
        }
    }

    if (viewing) r.CoverImagePath?.let { path ->
        // View and zoom only: ImageEdits and the hub's upscaler don't handle the Recipe table (an edit would fail
        // after writing its file). The photo is changed with « Changer la photo ».
        PhotoViewer(listOf(path), 0, onDismiss = { viewing = false })
    }

    if (confirm) {
        com.akashicrecords.corbeille.ConfirmToBin("« ${r.Title} »", onConfirm = {
            AppScope.launch {
                com.akashicrecords.corbeille.BinUndo.put(db, "Recipe", r.Id)
                withContext(Dispatchers.Main) { onDeleted() }
            }
        }, onDismiss = { confirm = false })
    }
}

/** − 4 pers. + : the ingredients (and what « Ajouter à la liste de courses » adds) follow. */
@Composable
private fun ServingsStepper(value: Int, onChange: (Int) -> Unit) {
    val s = LocalSectionStyle.current
    val g = s.base.grid
    Row(
        Modifier.clip(s.pillShape).background(s.pageAlt).padding(horizontal = g * 0.75f, vertical = g / 2),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(g),
    ) {
        StepperButton("−", enabled = value > 1) { onChange(value - 1) }
        Text("$value pers.", style = TextStyle(fontFamily = s.base.body, fontSize = s.base.buttonText, fontWeight = FontWeight.SemiBold, color = s.ink))
        StepperButton("+", enabled = value < 99) { onChange(value + 1) }
    }
}

@Composable
private fun StepperButton(text: String, enabled: Boolean, onClick: () -> Unit) {
    val s = LocalSectionStyle.current
    TapTarget(onClick, enabled = enabled, visual = Modifier.size(s.base.grid * 4).background(s.card)) {
        Text(text, style = TextStyle(fontFamily = s.base.body, fontSize = s.base.headingSize * 0.8f, color = if (enabled) s.chipInk else s.inkFaint))
    }
}

@Composable
private fun IngredientRow(ing: RecipeText.Ingredient, checked: Boolean, onToggle: () -> Unit) {
    val s = LocalSectionStyle.current
    val g = s.base.grid
    if (ing.heading) {
        Kicker(ing.name, Modifier.padding(top = g * 1.5f, bottom = g / 2), color = s.inkMuted)
        return
    }
    val ink = if (checked) s.inkFaint else s.ink
    Row(
        Modifier.fillMaxWidth().clickable(onClick = onToggle).padding(vertical = g / 4),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Checkbox(
            checked = checked, onCheckedChange = null,
            colors = CheckboxDefaults.colors(checkedColor = s.accentInk, uncheckedColor = s.inkFaint, checkmarkColor = s.onAccent),
            modifier = Modifier.size(g * 4),
        )
        Spacer(Modifier.width(g))
        if (ing.amount.isNotEmpty()) {
            Text(
                ing.amount,
                style = s.bodyText(if (checked) s.inkFaint else s.accentInk).copy(fontWeight = FontWeight.SemiBold),
                modifier = Modifier.widthIn(min = g * 9).padding(end = g),
            )
        }
        Text(ing.name, style = s.bodyText(ink), modifier = Modifier.weight(1f))
    }
}

@Composable
private fun StepRow(n: Int, text: String, onCook: () -> Unit) {
    val s = LocalSectionStyle.current
    val g = s.base.grid
    Row(Modifier.fillMaxWidth().padding(bottom = g * 2), verticalAlignment = Alignment.Top) {
        Box(Modifier.size(g * 4).clip(CircleShape).background(s.pageAlt), contentAlignment = Alignment.Center) {
            Text("$n", style = s.displayText(s.base.bodySize * 1.1f, color = s.accentInk))
        }
        Spacer(Modifier.width(g * 2))
        Column(Modifier.weight(1f)) {
            Text(text, style = s.bodyText())
            // A duration in the step: its timer, started from the cooking mode at this step.
            RecipeText.timerMinutes(text)?.let { m ->
                TapTarget(onCook, Modifier.padding(top = g * 0.25f), shape = s.pillShape, visual = Modifier.background(s.accentSoft).padding(horizontal = g * 1.25f, vertical = g / 2)) {
                    Text(
                        "Minuteur ${RecipeText.formatMinutes(m)}",
                        style = TextStyle(fontFamily = s.base.body, fontSize = s.base.smallSize, fontWeight = FontWeight.SemiBold, color = s.accentInk),
                    )
                }
            }
        }
    }
}

/** Observations of an item in the section's look (subject + text, read only). Nothing when there is none. */
@Composable
internal fun StyledObservations(observations: List<Observation>) {
    if (observations.isEmpty()) return
    val s = LocalSectionStyle.current
    val g = s.base.grid
    Spacer(Modifier.height(g * 3))
    SectionHeading("Observations")
    observations.forEach { o ->
        Spacer(Modifier.height(g))
        StyleCard {
            if (o.Subject.isNotBlank()) Text(o.Subject, style = s.bodyText().copy(fontWeight = FontWeight.SemiBold))
            Text(o.Content, style = s.bodyText(s.inkSoft))
        }
    }
}

/** A recipe just created with « + Nouvelle recette » and left as it came (title, nothing written, no photo, portions or
 * observation) is removed once its page has closed, so backing out adds nothing (same as Collections). */
internal suspend fun dropRecipeIfUntouched(db: AkashicDatabase, id: Int) {
    awaitPendingWrites()
    withContext(Dispatchers.IO) {
        val r = db.recipeDao().getById(id) ?: return@withContext
        val untouched = r.Title == NEW_RECIPE_TITLE && r.Ingredients.isBlank() && r.Instructions.isBlank() && r.Notes.isBlank() &&
            r.Tags.isBlank() && r.CoverImagePath == null && r.Servings == 0 && db.observationDao().forOwner("Recipe", id).isEmpty()
        if (untouched) db.recipeDao().deleteById(id)
    }
}

internal const val NEW_RECIPE_TITLE = "Nouvelle recette"

internal data class CookingSession(val title: String, val steps: List<String>, val ingredients: List<RecipeText.Ingredient>, val start: Int)

/** Saves a [CookingSession] as plain lists (a rotation recreates the screen). */
private val CookingSessionSaver = androidx.compose.runtime.saveable.listSaver<CookingSession?, Any>(
    save = { c ->
        if (c == null) emptyList()
        else listOf(c.title, ArrayList(c.steps), ArrayList(c.ingredients.flatMap { listOf(it.amount, it.name, it.heading.toString()) }), c.start)
    },
    restore = { l ->
        @Suppress("UNCHECKED_CAST")
        if (l.isEmpty()) null
        else CookingSession(
            l[0] as String, l[1] as List<String>,
            (l[2] as List<String>).chunked(3).map { RecipeText.Ingredient(it[0], it[1], it[2].toBoolean()) }, l[3] as Int,
        )
    },
)

// Cooking mode: one step at a time in large type, the ingredients it uses, its timer, big Précédente / Suivante.
// The screen stays on while it is shown. The timer keeps running from one step to the next.
@Composable
@OptIn(ExperimentalLayoutApi::class)
private fun CookingMode(c: CookingSession, onExit: () -> Unit) {
    val s = LocalSectionStyle.current
    val g = s.base.grid
    val view = LocalView.current
    DisposableEffect(view) {
        val was = view.keepScreenOn
        view.keepScreenOn = true
        onDispose { view.keepScreenOn = was }
    }
    var step by rememberSaveable { mutableStateOf(c.start.coerceIn(0, (c.steps.size - 1).coerceAtLeast(0))) }
    // Timer: the moment it rings (wall clock, so a rotation or a trip to another app does not reset it) and the
    // seconds left; null = none running. done = it rang and waits for « OK ».
    var timerEnd by rememberSaveable { mutableStateOf<Long?>(null) }
    var left by remember { mutableStateOf(timerEnd?.let { ((it - System.currentTimeMillis() + 999) / 1000).toInt().coerceAtLeast(0) } ?: 0) }
    var done by rememberSaveable { mutableStateOf(false) }
    LaunchedEffect(timerEnd) {
        val end = timerEnd ?: return@LaunchedEffect
        while (true) {
            left = ((end - System.currentTimeMillis() + 999) / 1000).toInt().coerceAtLeast(0)
            if (left <= 0) break
            delay(250)
        }
        if (done) return@LaunchedEffect // it already rang before the rotation
        done = true
        runCatching {
            val tone = ToneGenerator(AudioManager.STREAM_ALARM, 90)
            repeat(3) { tone.startTone(ToneGenerator.TONE_PROP_BEEP2, 400); delay(700) }
            tone.release()
        }
    }
    val text = c.steps.getOrNull(step) ?: ""
    val minutes = RecipeText.timerMinutes(text)
    val small = TextStyle(fontFamily = s.base.body, fontSize = s.base.chipText, color = s.deepMuted)

    val running = timerEnd != null
    val timerLabel = when {
        done -> "Minuteur terminé · OK"
        running -> "%d:%02d · Arrêter".format(left / 60, left % 60)
        minutes != null -> "Lancer ${RecipeText.formatMinutes(minutes)}"
        else -> null
    }
    val onTimer = {
        if (running) { timerEnd = null; done = false } else minutes?.let { timerEnd = System.currentTimeMillis() + it * 60_000L }
    }
    val last = step >= c.steps.size - 1

    // The step itself (label, instruction, the ingredients it uses) scrolls on its own; the timer and Précédente /
    // Suivante live in a bar below it (portrait) or in a column beside it (landscape), never over the text.
    @Composable
    fun StepContent(modifier: Modifier, top: Dp) {
        // The gap above sits outside the scroll, so text scrolled up is cut clear of the progress bars.
        Column(modifier.padding(top = top).verticalScroll(rememberScrollState())) {
            Text(
                "Étape ${step + 1} sur ${c.steps.size}".uppercase(),
                style = TextStyle(fontFamily = s.base.body, fontSize = s.base.buttonText, letterSpacing = 0.1.em, color = s.deepMuted),
            )
            Text(
                text,
                style = s.displayText(s.immersiveSize, color = s.deepInk).copy(lineHeight = s.immersiveLineHeight),
                modifier = Modifier.padding(top = g * 1.5f),
            )
            val used = RecipeText.mentionedIn(text, c.ingredients)
            if (used.isNotEmpty()) {
                Spacer(Modifier.height(g * 2.5f))
                FlowRow(horizontalArrangement = Arrangement.spacedBy(g), verticalArrangement = Arrangement.spacedBy(g)) {
                    used.forEach { ing ->
                        Text(
                            ing.label,
                            style = TextStyle(fontFamily = s.base.body, fontSize = s.base.buttonText, color = s.deepRaisedInk),
                            modifier = Modifier.clip(s.pillShape).background(s.deepRaised).padding(horizontal = g * 1.5f, vertical = g * 0.75f),
                        )
                    }
                }
            }
            Spacer(Modifier.height(g * 2))
        }
    }

    @Composable
    fun TimerButton(modifier: Modifier) {
        Box(
            modifier.clip(RoundedCornerShape(s.base.heroButtonRadius)).background(s.accent).clickable { onTimer() },
            contentAlignment = Alignment.Center,
        ) {
            Text(timerLabel ?: "", style = TextStyle(fontFamily = s.base.body, fontSize = s.base.heroButtonText, fontWeight = FontWeight.SemiBold, color = s.onAccent))
        }
    }

    @Composable
    fun StepButtons() {
        Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(g * 1.5f)) {
            StepButton("Précédente", s.deepRaised, s.deepRaisedInk, enabled = step > 0, bold = false) { step-- }
            StepButton(if (last) "Terminer" else "Suivante", s.deepLight, s.deep, enabled = true, bold = true) { if (last) onExit() else step++ }
        }
    }

    BoxWithConstraints(Modifier.fillMaxSize().background(s.deep)) {
        val landscape = maxWidth > maxHeight
        Column(Modifier.fillMaxSize().padding(horizontal = s.base.gutter)) {
            Row(Modifier.fillMaxWidth().padding(top = if (landscape) 0.dp else g), verticalAlignment = Alignment.CenterVertically) {
                TextAction("‹ Quitter", onExit, Modifier.offset(x = -g), color = s.deepMuted, size = s.base.chipText)
                Text(c.title, style = small, maxLines = 1, overflow = TextOverflow.Ellipsis, modifier = Modifier.weight(1f))
                Text("Écran allumé", style = small)
            }
            Row(Modifier.fillMaxWidth().padding(top = if (landscape) g * 0.5f else g * 1.5f), horizontalArrangement = Arrangement.spacedBy(g * 0.75f)) {
                c.steps.indices.forEach { i ->
                    Box(Modifier.weight(1f).height(g / 2).clip(s.pillShape).background(if (i <= step) s.accent else s.deepTrack))
                }
            }
            if (landscape) {
                // Two columns: the step on the left, the controls on the right.
                Row(Modifier.weight(1f).fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(g * 3)) {
                    StepContent(Modifier.weight(1.6f).fillMaxHeight(), top = g * 1.5f)
                    Column(
                        Modifier.weight(1f).fillMaxHeight().padding(vertical = g * 1.5f),
                        verticalArrangement = Arrangement.spacedBy(g * 1.5f, Alignment.Bottom),
                    ) {
                        if (timerLabel != null) TimerButton(Modifier.fillMaxWidth().height(s.base.stepButtonHeight))
                        StepButtons()
                    }
                }
            } else {
                StepContent(Modifier.weight(1f).fillMaxWidth(), top = g * 3)
                // Bottom bar: a rule separates it from the step so nothing reads as covered.
                Box(Modifier.fillMaxWidth().height(1.dp).background(s.deepTrack))
                Column(Modifier.fillMaxWidth().padding(top = g * 1.75f, bottom = g * 2.5f), verticalArrangement = Arrangement.spacedBy(g * 1.75f)) {
                    if (timerLabel != null) TimerButton(Modifier.fillMaxWidth().height(s.base.heroButtonHeight))
                    StepButtons()
                }
            }
        }
    }
}

@Composable
private fun RowScope.StepButton(text: String, bg: androidx.compose.ui.graphics.Color, fg: androidx.compose.ui.graphics.Color, enabled: Boolean, bold: Boolean, onClick: () -> Unit) {
    val s = LocalSectionStyle.current
    Box(
        Modifier.weight(1f).height(s.base.stepButtonHeight).clip(RoundedCornerShape(s.base.stepButtonRadius))
            .background(if (enabled) bg else bg.copy(alpha = 0.4f)).clickable(enabled = enabled, onClick = onClick),
        contentAlignment = Alignment.Center,
    ) {
        Text(
            text,
            style = TextStyle(
                fontFamily = s.base.body, fontSize = s.base.stepButtonText,
                fontWeight = if (bold) FontWeight.SemiBold else FontWeight.Normal, color = if (enabled) fg else fg.copy(alpha = 0.5f),
            ),
        )
    }
}
