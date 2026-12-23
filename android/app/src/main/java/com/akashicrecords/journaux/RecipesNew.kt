package com.akashicrecords.journaux

import com.akashicrecords.containsFolded
import com.akashicrecords.style.chipRowScroll
import com.akashicrecords.style.keepInView
import com.akashicrecords.style.rememberChipRowState
import com.akashicrecords.sortedByFrench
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
import com.akashicrecords.sync.ScreenshotJobs
import com.akashicrecords.sync.ScreenshotReadingsBar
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
    var untested by rememberSaveable { mutableStateOf(false) } // « À tester »: only the recipes never cooked
    var openId by rememberSaveable { mutableStateOf(initialOpen?.takeIf { it != OPEN_SHOPPING && cookRequest(it) == null }) }
    var shopping by rememberSaveable { mutableStateOf(initialOpen == OPEN_SHOPPING) }
    var logs by remember { mutableStateOf<List<com.akashicrecords.data.CookLog>>(emptyList()) }
    // The recipe « + Nouvelle recette » just created: removed if left as it came (see dropRecipeIfUntouched).
    var fresh by rememberSaveable { mutableStateOf<Int?>(null) }
    com.akashicrecords.collections.DropUntouchedOnLeave({ fresh }) { dropRecipeIfUntouched(db, it) }
    // Kept across a rotation (and the app sent to the back): the cooking page, its step and timer stay where they were.
    var cooking by rememberSaveable(stateSaver = CookingSessionSaver) { mutableStateOf<CookingSession?>(null) }
    // The widget's « Cuisiner »: that recipe straight in cooking mode (its page when it has no step). Once only.
    var cookHandled by rememberSaveable { mutableStateOf(false) }
    LaunchedEffect(Unit) {
        val id = cookRequest(initialOpen) ?: return@LaunchedEffect
        if (cookHandled) return@LaunchedEffect
        cookHandled = true
        val r = withContext(Dispatchers.IO) { db.recipeDao().getById(id) } ?: return@LaunchedEffect
        cookingSessionFor(r)?.let { cooking = it } ?: run { openId = r.Id }
    }

    suspend fun reload() {
        val (all, cooked) = withContext(Dispatchers.IO) { db.recipeDao().getAll() to db.cookLogDao().getAll() }
        recipes = all.sortedByFrench { it.Title }
        logs = cooked
    }
    LaunchedEffect(Unit) { reload() }
    LaunchedEffect(openId) {
        val f = fresh ?: return@LaunchedEffect
        if (openId == f) return@LaunchedEffect
        fresh = null
        dropRecipeIfUntouched(db, f)
        reload()
    }
    // A sync brought something in: the list again, once nothing is being typed (the open page refreshes itself).
    val synced = rememberSyncedWhenIdle()
    LaunchedEffect(synced) { if (synced > 0) reload() }

    val categories = recipeCategories(recipes)
    val cooks = remember(logs) { CookStats.summaries(logs) }
    fun inCategory(r: Recipe, c: String?) =
        (c == null || sameCategory(r.Category, c)) &&
            recipeMatches(r, search) && (!untested || cooks[r.Id] == null)
    // One line per dish; the open version stands for it (Préc. / Suiv. go from dish to dish).
    val filtered = RecipeVersions.onePerDish(recipes.filter { inCategory(it, category) }, openId)
    val dishes = remember(recipes) { RecipeVersions.onePerDish(recipes) }
    val week = rememberWeekPlan(db, dishes, logs)
    var newVersion by rememberSaveable { mutableStateOf<Int?>(null) } // just made: opens on its fields
    val openVersion = { id: Int, isNew: Boolean -> scope.launch { reload(); if (isNew) newVersion = id; openId = id }; Unit }
    val closePage = { openId = null; scope.launch { reload() }; Unit }
    val readShots = rememberRecipeShots(category) { reload() }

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
                CookingMode(db, c, onExit = { cooking = null; scope.launch { reload() } })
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
                    RecipeLoaderNew(db, id, onDeleted = { if (openId == id) closePage() }, onSaved = { scope.launch { reload() } }, onCook = { cooking = it }, onOpenVersion = openVersion, startEditing = id == newVersion)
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
                untested = untested,
                onUntested = { untested = !untested },
                inCategory = ::inCategory,
                onOpen = { openId = it },
                onShopping = { shopping = true },
                onShots = readShots,
                cooks = cooks,
                week = week,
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
    untested: Boolean,
    onUntested: () -> Unit,
    inCategory: (Recipe, String?) -> Boolean,
    onOpen: (Int) -> Unit,
    onShopping: () -> Unit,
    onShots: () -> Unit,
    cooks: Map<Int, CookStats.Summary>,
    week: WeekPlan?,
    onNew: () -> Unit,
) {
    val context = androidx.compose.ui.platform.LocalContext.current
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
                RecipeVersions.onePerDish(recipes).size.let { if (it == 1) "1 recette" else "$it recettes" },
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
        Row(Modifier.horizontalScroll(rememberScrollState()).padding(horizontal = s.base.gutter), horizontalArrangement = Arrangement.spacedBy(g)) {
            PillButton("+ Nouvelle recette", onNew)
            PillButton("Captures", onShots, primary = false) // « Lire des captures » (RecipeShots)
            PillButton("Liste de courses", onShopping, primary = false)
        }
        ScreenshotReadingsBar(ScreenshotJobs.RECIPE, context, s.bar, s.ink, s.accentInk, Modifier.padding(top = g * 1.5f)) {
            ScreenshotJobs.remove(context, it.id)
            it.recipeId?.let(onOpen)
        }
        if (recipes.isNotEmpty()) {
            Spacer(Modifier.height(g * 1.5f))
            val chipRow = rememberChipRowState()
            Row(
                Modifier.chipRowScroll(chipRow).padding(horizontal = s.base.gutter),
                horizontalArrangement = Arrangement.spacedBy(g * 0.75f),
            ) {
                PillChip("Toutes", selected = category == null, modifier = Modifier.keepInView(chipRow, category == null), onClick = { onCategory(null) })
                PillChip("À tester", selected = untested, onClick = onUntested)
                categories.forEach { c -> PillChip(c, selected = category == c, modifier = Modifier.keepInView(chipRow, category == c), onClick = { onCategory(if (category == c) null else c) }) }
            }
        }
    }
    val versions = remember(recipes) { recipes.groupingBy { RecipeVersions.groupOf(it) }.eachCount() }
    val list: @Composable (Modifier) -> Unit = { m ->
        SwipePages(
            count = pagesByCategory.size,
            page = pagesByCategory.indexOf(category).coerceAtLeast(0),
            onPageChange = { onCategory(pagesByCategory[it]) },
            modifier = m,
        ) { page ->
            val shown = RecipeVersions.onePerDish(recipes.filter { inCategory(it, pagesByCategory[page]) })
            LazyColumn(Modifier.fillMaxSize(), contentPadding = PaddingValues(horizontal = s.base.gutter - g, vertical = g)) {
                // « Cette semaine » heads the whole list (« Toutes », nothing searched).
                if (week != null && page == 0 && search.isBlank()) item(key = "week") { WeekSectionNew(week, cooks, onOpen) }
                if (shown.isEmpty()) item {
                    Text(
                        if (recipes.isEmpty()) "Aucune recette. « + Nouvelle recette » pour en créer une." else "Aucun résultat.",
                        style = s.bodyText(s.inkMuted),
                        modifier = Modifier.padding(g),
                    )
                }
                items(shown, key = { it.Id }) { r -> RecipeRow(r, cooks[r.Id], versions[RecipeVersions.groupOf(r)] ?: 1) { onOpen(r.Id) } }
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
private fun RecipeRow(r: Recipe, cooked: CookStats.Summary?, versions: Int, onClick: () -> Unit) {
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
                if (versions > 1) "$versions versions" else null,
            ).joinToString(" · ")
            if (meta.isNotEmpty()) Text(meta, style = TextStyle(fontFamily = s.base.body, fontSize = s.base.smallSize, color = s.inkMuted))
            Text(CookStats.cardLine(cooked), style = TextStyle(fontFamily = s.base.body, fontSize = s.base.smallSize, color = s.inkMuted), maxLines = 1)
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

// Always reads the row fresh from the DB (as the classic page). After a sync the open page refreshes itself in place
// (RefreshAfterSync: once the keyboard is closed, what is pending saved first), never rebuilt over unsaved typing.
@Composable
private fun RecipeLoaderNew(
    db: AkashicDatabase, id: Int, onDeleted: () -> Unit, onSaved: () -> Unit, onCook: (CookingSession) -> Unit,
    onOpenVersion: (Int, Boolean) -> Unit, startEditing: Boolean,
) {
    var recipe by remember { mutableStateOf<Recipe?>(null) }
    LaunchedEffect(id) {
        awaitPendingWrites()
        // Gone (left untouched and dropped, or in the bin): the page closes instead of showing nothing to type into.
        recipe = withContext(Dispatchers.IO) { db.recipeDao().getById(id) } ?: run { onDeleted(); null }
    }
    recipe?.let { RecipePageNew(db, it, onDeleted, onSaved, onCook, onOpenVersion, startEditing) }
}

@Composable
@OptIn(ExperimentalLayoutApi::class)
private fun RecipePageNew(
    db: AkashicDatabase, recipe: Recipe, onDeleted: () -> Unit, onSaved: () -> Unit, onCook: (CookingSession) -> Unit,
    onOpenVersion: (Int, Boolean) -> Unit, startEditing: Boolean,
) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    val s = LocalSectionStyle.current
    val g = s.base.grid
    var r by remember { mutableStateOf(recipe) }
    var confirm by remember { mutableStateOf(false) }
    // A recipe with nothing in it yet (just created) opens on its fields.
    var editing by rememberSaveable { mutableStateOf(startEditing || recipe.Ingredients.isBlank() && recipe.Instructions.isBlank()) }
    var viewing by remember { mutableStateOf(false) }
    var status by remember { mutableStateOf<String?>(null) }
    var loggedNow by remember { mutableStateOf(false) }

    // Only the fields changed here, onto the row as it is now; the row gone or in the bin: the page closes.
    var generation by remember { mutableStateOf(0) }
    val gone by rememberUpdatedState(onDeleted)
    AutoSaveFrom(r, generation) { base, v -> if (!saveRecipeEdits(db, base, v)) withContext(Dispatchers.Main) { gone() } }
    RefreshAfterSync(r, read = { db.recipeDao().getById(r.Id) }, onFresh = { r = it; generation++ }, onGone = onDeleted)
    val versions = rememberVersions(db, r, generation)

    val pick = rememberLauncherForActivityResult(ActivityResultContracts.PickVisualMedia()) { uri ->
        if (uri != null) scope.launch {
            val rel = withContext(Dispatchers.IO) { MediaFiles.import(context, uri, "recipes") }
            val before = r
            r = r.copy(CoverImagePath = rel)
            // The old picture's file is kept: the Akashic bin holds rows, not loose files, so deleting it here could
            // not be taken back (as on the PC, which never deletes a replaced cover).
            saveRecipeEdits(db, before, r)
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
    // « Passer en cuisine » opens on « Avant de commencer »; a step's timer pill, straight on that step.
    fun cook(start: Int, prep: Boolean) = onCook(CookingSession(r.Id, r.Title, steps, r.Ingredients, base, people, start, prep))
    // The carnet (« Cuisinée 3 fois · la dernière : 14 nov. ») and the last word left by « C'est prêt ! ».
    var cooked by remember { mutableStateOf<List<com.akashicrecords.data.CookLog>?>(null) } // null until read: no « Jamais testée » flash
    LaunchedEffect(r.Id) { cooked = withContext(Dispatchers.IO) { db.cookLogDao().forRecipe(r.Id) } }
    val observations = rememberObservations(db, "Recipe", r.Id)
    val lastCookNote = observations.lastOrNull { it.Subject.startsWith(COOK_NOTE_SUBJECT) }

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
            // The versions of this dish (« Vegan », « Classique »): a touch switches.
            if (versions.size > 1) Row(Modifier.padding(top = g * 1.5f).horizontalScroll(rememberScrollState()), horizontalArrangement = Arrangement.spacedBy(g * 0.75f)) {
                versions.forEachIndexed { i, v ->
                    PillChip(RecipeVersions.label(if (v.Id == r.Id) r.VersionName else v.VersionName, i), selected = v.Id == r.Id, onClick = { if (v.Id != r.Id) onOpenVersion(v.Id, false) })
                }
            }
            Spacer(Modifier.height(g * 2))
            FlowRow(horizontalArrangement = Arrangement.spacedBy(g), verticalArrangement = Arrangement.spacedBy(g)) {
                if (steps.isNotEmpty() && !editing) PillButton("Passer en cuisine", { cook(0, prep = true) })
                PillButton(if (editing) "Terminé" else "Modifier", { editing = !editing }, primary = false)
                // « Je l'ai faite »: counts a time cooked without the cooking mode (also for a recipe with no step). Once per opening.
                if (!editing) PillButton(
                    if (loggedNow) "Notée ✓" else "Je l'ai faite",
                    { if (!loggedNow) { loggedNow = true; scope.launch { cooked = logCookedNow(db, r.Id); onSaved() } } },
                    primary = false,
                )
            }
            val log = cooked
            if (!editing && log != null) {
                Text(
                    CookStats.pageLine(log.firstOrNull()?.let { CookStats.Summary(log.size, it.CookedAt) }),
                    style = TextStyle(fontFamily = s.base.body, fontSize = s.base.smallSize, color = s.inkMuted),
                    modifier = Modifier.padding(top = g),
                )
            }
            if (!editing && lastCookNote != null) {
                Spacer(Modifier.height(g))
                StyleCard {
                    Kicker("La dernière fois", color = s.inkMuted)
                    Spacer(Modifier.height(g / 2))
                    Text(lastCookNote.Content, style = s.bodyText(s.inkSoft))
                }
            }
            // No photo yet: the large tile above is the one « Ajouter une photo ». With one: changed from here.
            Row(Modifier.padding(top = g / 2).offset(x = -g), verticalAlignment = Alignment.CenterVertically) {
                if (r.CoverImagePath != null) TextAction("Changer la photo", pickPhoto, size = s.base.smallSize)
                // A copy of this recipe as another version of the dish, opened on its fields.
                TextAction("+ Version", { scope.launch { onOpenVersion(RecipeVersions.create(db, r), true) } }, size = s.base.smallSize)
            }

            if (editing) {
                Spacer(Modifier.height(g))
                val gap = Modifier.padding(vertical = g)
                TokenTextField(r.Title, { r = r.copy(Title = it) }, gap, label = "Titre", singleLine = true)
                if (versions.size > 1) TokenTextField(r.VersionName, { r = r.copy(VersionName = it) }, gap, label = "Version (vegan, classique…)", singleLine = true)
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
                    steps.forEachIndexed { i, step -> StepRow(i + 1, step) { cook(i, prep = false) } }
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
            StyledObservations(observations)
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
        com.akashicrecords.corbeille.ConfirmToBin("« ${RecipeVersions.fullTitle(r)} »", onConfirm = {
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
