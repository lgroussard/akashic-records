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
import androidx.compose.foundation.clickable
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.akashicrecords.CardBlock
import com.akashicrecords.Palette
import com.akashicrecords.SwipePages
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.data.Recipe
import com.akashicrecords.media.LocalImage
import com.akashicrecords.media.MediaFiles
import com.akashicrecords.sync.ScreenshotJobs
import com.akashicrecords.sync.ScreenshotReadingsBar
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

// Desktop "Journal de recettes": search (title/tags/ingredients) + category chips + list,
// then one recipe page with photo and auto-saved fields; Préc./Suiv. walk the filtered set.
/** In place of a recipe id: open the shopping list (the « Courses » widget). */
internal const val OPEN_SHOPPING = Int.MAX_VALUE // positive: Launch keeps only ids > 0

// « Style de l'app »: Nouveau = RecipesNew.kt, Classique = the screens below, unchanged.
@Composable
internal fun RecipesJournal(db: AkashicDatabase, initialOpen: Int? = null) {
    if (com.akashicrecords.style.isNewLook()) RecipesJournalNew(db, initialOpen) else RecipesJournalClassic(db, initialOpen)
}

@Composable
private fun RecipesJournalClassic(db: AkashicDatabase, initialOpen: Int?) {
    val scope = rememberCoroutineScope()
    var recipes by remember { mutableStateOf<List<Recipe>>(emptyList()) }
    var search by remember { mutableStateOf("") }
    var category by remember { mutableStateOf<String?>(null) }
    var untested by remember { mutableStateOf(false) } // « À tester »: only the recipes never cooked
    var openId by remember { mutableStateOf(initialOpen?.takeIf { it != OPEN_SHOPPING && cookRequest(it) == null }) }
    var shopping by remember { mutableStateOf(initialOpen == OPEN_SHOPPING) }
    // The recipe « + » just created: removed if left as it came, as in the Nouveau look (dropRecipeIfUntouched).
    var fresh by remember { mutableStateOf<Int?>(null) }
    com.akashicrecords.collections.DropUntouchedOnLeave({ fresh }) { dropRecipeIfUntouched(db, it) }
    var logs by remember { mutableStateOf<List<com.akashicrecords.data.CookLog>>(emptyList()) }
    // The widget's « Cuisiner »: that recipe straight in cooking mode, as in the Nouveau look (its page when it has no step).
    var cooking by rememberSaveable(stateSaver = CookingSessionSaver) { mutableStateOf<CookingSession?>(null) }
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
    // A sync wrote recipes coming from another device: the list follows once nothing is being typed (and the open
    // page, see RecipePage's RefreshAfterSync).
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
    val versionCounts = remember(recipes) { recipes.groupingBy { RecipeVersions.groupOf(it) }.eachCount() }
    val week = rememberWeekPlan(db, dishes, logs)
    val openVersion = { id: Int -> scope.launch { reload(); openId = id }; Unit }

    cooking?.let { c ->
        BackHandler { cooking = null; scope.launch { reload() } }
        com.akashicrecords.style.ProvideSectionStyle(com.akashicrecords.style.RecipesStyles) {
            CookingMode(db, c, onExit = { cooking = null; scope.launch { reload() } })
        }
        return
    }

    val open = openId
    if (open != null) {
        BackHandler { openId = null; scope.launch { reload() } }
        val index = filtered.indexOfFirst { it.Id == open }
        PageNav(
            onBack = { openId = null; scope.launch { reload() } },
            onPrev = filtered.getOrNull(index - 1)?.let { p -> { openId = p.Id } },
            onNext = filtered.getOrNull(index + 1)?.takeIf { index >= 0 }?.let { n -> { openId = n.Id } },
            onDelete = null,
        )
        if (index < 0) {
            // Not in the loaded list yet (e.g. a deep link before the first load): plain page, no swipe.
            key(open) {
                RecipeLoader(db, open, onDeleted = { if (openId == open) { openId = null; scope.launch { reload() } } }, onSaved = { scope.launch { reload() } }, onOpenVersion = openVersion)
            }
            return
        }
        // An open recipe swipes through the recipes of the list it was opened from (same filter).
        val pages = filtered
        SwipePages(
            count = pages.size,
            page = index,
            onPageChange = { openId = pages[it].Id },
            key = { pages[it].Id },
            modifier = Modifier.fillMaxSize(),
        ) { p ->
            val pid = pages[p].Id
            RecipeLoader(db, pid, onDeleted = { if (openId == pid) { openId = null; scope.launch { reload() } } }, onSaved = { scope.launch { reload() } }, onOpenVersion = openVersion)
        }
        return
    }

    if (shopping) {
        ShoppingList(db, recipes, onBack = { shopping = false })
        return
    }

    // List pages: "Toutes" then one per category — the chips and a swipe move between them.
    val pagesByCategory: List<String?> = listOf<String?>(null) + categories

    val context = androidx.compose.ui.platform.LocalContext.current
    val readShots = rememberRecipeShots(category) { reload() }
    // The search, « + », 🛒 and the chips; sideways they stand at the left and the list takes the full height at the right.
    val header: @Composable () -> Unit = {
        Row(Modifier.padding(horizontal = 12.dp), verticalAlignment = Alignment.CenterVertically) {
            OutlinedTextField(
                search, { search = it },
                placeholder = { Text("Titre, tag, ingrédient") },
                singleLine = true,
                modifier = Modifier.weight(1f),
            )
            Spacer(Modifier.width(8.dp))
            Button(onClick = {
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
            }) { Text("+") }
            Spacer(Modifier.width(8.dp))
            OutlinedButton(onClick = readShots) { Text("📷") } // « Lire des captures » (RecipeShots)
            Spacer(Modifier.width(8.dp))
            OutlinedButton(onClick = { shopping = true }) { Text("🛒") }
        }
        ScreenshotReadingsBar(ScreenshotJobs.RECIPE, context, Palette.Surface2, Palette.Text, Palette.Accent, Modifier.padding(top = 6.dp)) {
            ScreenshotJobs.remove(context, it.id)
            openId = it.recipeId
        }
        if (recipes.isNotEmpty()) {
            val chipRow = rememberChipRowState()
            Row(Modifier.chipRowScroll(chipRow).padding(horizontal = 12.dp)) {
                FilterChip(selected = category == null, onClick = { category = null }, label = { Text("Toutes") }, modifier = Modifier.keepInView(chipRow, category == null))
                Spacer(Modifier.width(4.dp))
                FilterChip(selected = untested, onClick = { untested = !untested }, label = { Text("À tester") })
                categories.forEach { c ->
                    Spacer(Modifier.width(4.dp))
                    FilterChip(selected = category == c, onClick = { category = if (category == c) null else c }, label = { Text(c) }, modifier = Modifier.keepInView(chipRow, category == c))
                }
            }
        }
    }
    val list: @Composable (Modifier) -> Unit = { modifier ->
        SwipePages(
            count = pagesByCategory.size,
            page = pagesByCategory.indexOf(category).coerceAtLeast(0),
            onPageChange = { category = pagesByCategory[it] },
            modifier = modifier,
        ) { page ->
            val shown = RecipeVersions.onePerDish(recipes.filter { inCategory(it, pagesByCategory[page]) })
            LazyColumn(Modifier.fillMaxSize()) {
                // « Cette semaine » heads the whole list (« Toutes », nothing searched), as in the Nouveau look.
                if (week != null && page == 0 && search.isBlank()) item(key = "week") { WeekSectionClassic(week, cooks) { openId = it } }
                if (shown.isEmpty()) item {
                    Text(if (recipes.isEmpty()) "Aucune recette. « + » pour en créer une." else "Aucun résultat.", color = Palette.TextMuted, modifier = Modifier.padding(12.dp))
                }
                items(shown, key = { it.Id }) { r ->
                    Row(
                        Modifier.fillMaxWidth().clickable { openId = r.Id }.padding(horizontal = 12.dp, vertical = 6.dp),
                        verticalAlignment = Alignment.CenterVertically,
                    ) {
                        LocalImage(r.CoverImagePath, Modifier.size(48.dp).clip(RoundedCornerShape(6.dp)), maxSide = 200)
                        Spacer(Modifier.width(10.dp))
                        Column {
                            Text(r.Title, fontWeight = FontWeight.Bold)
                            if (r.Category.isNotBlank()) Text(r.Category, fontSize = 11.sp, color = Palette.TextMuted)
                            val count = versionCounts[RecipeVersions.groupOf(r)] ?: 1
                            Text(CookStats.cardLine(cooks[r.Id]) + if (count > 1) " · $count versions" else "", fontSize = 11.sp, color = Palette.TextMuted)
                        }
                    }
                }
            }
        }
    }
    if (com.akashicrecords.isLandscape()) {
        Row(Modifier.fillMaxSize()) {
            Column(Modifier.weight(0.4f).fillMaxHeight().verticalScroll(rememberScrollState())) { header() }
            list(Modifier.weight(0.6f).fillMaxHeight())
        }
    } else {
        Column(Modifier.fillMaxSize()) {
            header()
            list(Modifier.fillMaxWidth().weight(1f))
        }
    }
}

// Always reads the row fresh from the DB, so a page reopened after Préc./Suiv. never shows a stale copy.
@Composable
private fun RecipeLoader(db: AkashicDatabase, id: Int, onDeleted: () -> Unit, onSaved: () -> Unit, onOpenVersion: (Int) -> Unit) {
    var recipe by remember { mutableStateOf<Recipe?>(null) }
    // After a sync the open page refreshes itself in place (RefreshAfterSync: once the keyboard is closed, what is
    // pending saved first), never rebuilt over unsaved typing.
    LaunchedEffect(id) {
        awaitPendingWrites()
        // Gone (left untouched and dropped, or in the bin): the page closes instead of showing nothing to type into.
        recipe = withContext(Dispatchers.IO) { db.recipeDao().getById(id) } ?: run { onDeleted(); null }
    }
    recipe?.let { RecipePage(db, it, onDeleted, onSaved, onOpenVersion) }
}

@Composable
private fun RecipePage(db: AkashicDatabase, recipe: Recipe, onDeleted: () -> Unit, onSaved: () -> Unit, onOpenVersion: (Int) -> Unit) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    var r by remember { mutableStateOf(recipe) }
    var confirm by remember { mutableStateOf(false) }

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
            // The old picture's file is kept: the Akashic bin holds rows, not loose files (as on the PC).
            saveRecipeEdits(db, before, r)
            onSaved()
        }
    }

    Column(Modifier.fillMaxSize().verticalScroll(rememberScrollState()).padding(horizontal = 12.dp)) {
        LocalImage(
            r.CoverImagePath,
            Modifier.fillMaxWidth().height(180.dp).clip(RoundedCornerShape(10.dp))
                .clickable { pick.launch(PickVisualMediaRequest(ActivityResultContracts.PickVisualMedia.ImageOnly)) },
        )
        Text("Toucher la photo pour la changer", fontSize = 10.sp, color = Palette.TextFaint)
        // The carnet, as on the Nouveau page (« Cuisinée 3 fois · la dernière : 14 nov. » / « Jamais testée »).
        var cooked by remember { mutableStateOf<List<com.akashicrecords.data.CookLog>?>(null) }
        LaunchedEffect(r.Id) { cooked = withContext(Dispatchers.IO) { db.cookLogDao().forRecipe(r.Id) } }
        cooked?.let { log ->
            Text(
                CookStats.pageLine(log.firstOrNull()?.let { CookStats.Summary(log.size, it.CookedAt) }),
                fontSize = 12.sp, color = Palette.TextMuted, modifier = Modifier.padding(top = 4.dp),
            )
        }
        // « Je l'ai faite »: counts a time cooked without the cooking mode (also for a recipe with no step). Once per opening.
        var loggedNow by remember { mutableStateOf(false) }
        TextButton(
            onClick = { loggedNow = true; scope.launch { cooked = logCookedNow(db, r.Id); onSaved() } },
            enabled = !loggedNow,
        ) { Text(if (loggedNow) "Notée ✓" else "Je l'ai faite") }
        // The versions of this dish (« Vegan », « Classique »): a touch switches; « + Version » copies this one to change it.
        Row(Modifier.horizontalScroll(rememberScrollState()), verticalAlignment = Alignment.CenterVertically) {
            if (versions.size > 1) versions.forEachIndexed { i, v ->
                FilterChip(
                    selected = v.Id == r.Id, onClick = { if (v.Id != r.Id) onOpenVersion(v.Id) },
                    label = { Text(RecipeVersions.label(if (v.Id == r.Id) r.VersionName else v.VersionName, i)) },
                )
                Spacer(Modifier.width(4.dp))
            }
            TextButton(onClick = { scope.launch { onOpenVersion(RecipeVersions.create(db, r)) } }) { Text("+ Version") }
        }
        Field("Titre", r.Title, { r = r.copy(Title = it) })
        if (versions.size > 1) Field("Version (vegan, classique…)", r.VersionName, { r = r.copy(VersionName = it) })
        Field("Catégorie", r.Category, { r = r.copy(Category = it) })
        // Empty = not said; the shopping list then falls back on a "Pour 4 personnes" line in the ingredients.
        Field(
            "Portions que donne la recette",
            if (r.Servings > 0) r.Servings.toString() else "",
            { r = r.copy(Servings = it.filter(Char::isDigit).take(3).toIntOrNull() ?: 0) },
        )
        Field("Ingrédients", r.Ingredients, { r = r.copy(Ingredients = it) }, minLines = 4)
        Field("Préparation", r.Instructions, { r = r.copy(Instructions = it) }, minLines = 6)
        Field("Notes personnelles", r.Notes, { r = r.copy(Notes = it) }, minLines = 2)
        Field("Tags", r.Tags, { r = r.copy(Tags = it) })
        ObservationsBlock(db, "Recipe", r.Id)
        TextButton(onClick = { confirm = true }) { Text("Supprimer la recette", color = Palette.TextMuted) }
        Spacer(Modifier.height(24.dp))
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
