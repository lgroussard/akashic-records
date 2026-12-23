package com.akashicrecords.journaux

import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.data.Recipe
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext

/**
 * Several versions of one recipe (« Vegan », « Classique »): each is a recipe of its own — its ingredients, steps, notes,
 * carnet — linked to the first one by Recipe.VersionOfId. The lists show one line per dish; its page switches between them.
 * The PC has the same rules in Domain/RecipeVersions.cs: change both together.
 */
internal object RecipeVersions {
    /** What the versions of one dish share: the id of the first one (kept even while that one is in the bin). */
    fun groupOf(r: Recipe): Int = r.VersionOfId ?: r.Id

    /** The versions of this recipe's dish, itself included: the first one, then the others as they were made. */
    fun of(all: List<Recipe>, recipe: Recipe): List<Recipe> =
        all.filter { groupOf(it) == groupOf(recipe) }.sortedWith(compareBy({ if (it.VersionOfId == null) 0 else 1 }, { it.CreatedAt }))

    /** One recipe per dish, in the order given: the open one if it is there, else the first version, else the oldest there. */
    fun onePerDish(shown: List<Recipe>, openId: Int? = null): List<Recipe> {
        val kept = shown.groupBy { groupOf(it) }.values.map { g -> (g.firstOrNull { it.Id == openId } ?: of(g, g.first()).first()).Id }.toSet()
        return shown.filter { it.Id in kept }
    }

    /** What a version is called on its chip; [index] is its place in [of]. */
    fun label(name: String, index: Int): String = name.trim().ifEmpty { if (index == 0) "Originale" else "Version ${index + 1}" }

    /** The title with the version's name, where versions stand side by side (the shopping list's picker, a deletion). */
    fun fullTitle(r: Recipe): String = if (r.VersionName.isBlank()) r.Title else "${r.Title} (${r.VersionName.trim()})"

    /** A copy of [r] as it stands, as another version of its dish, to change then; returns its id. */
    suspend fun create(db: AkashicDatabase, r: Recipe): Int = withContext(Dispatchers.IO) {
        db.recipeDao().add(r.copy(Id = 0, VersionOfId = groupOf(r), VersionName = "", CreatedAt = nowIso(), DeletedAt = null)).toInt()
    }
}

/** The versions of [r]'s dish for its page, read again when a sync refreshed it ([generation]). */
@Composable
internal fun rememberVersions(db: AkashicDatabase, r: Recipe, generation: Int): List<Recipe> {
    var versions by remember { mutableStateOf<List<Recipe>>(emptyList()) }
    LaunchedEffect(r.Id, generation) { versions = withContext(Dispatchers.IO) { RecipeVersions.of(db.recipeDao().getAll(), r) } }
    return versions
}
