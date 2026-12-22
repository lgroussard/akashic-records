package com.akashicrecords.journaux

import android.net.Uri
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.PickVisualMediaRequest
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.platform.LocalContext
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.data.Recipe
import com.akashicrecords.sync.ScreenshotJobs
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

/**
 * « Captures » on the recipe list (both looks): screenshots of a recipe read on the PC ([ScreenshotJobs]); the recipe
 * is made from what it read (title, ingredients, steps, notes, sorted out by the PC's RecipePaste) and opened, to check
 * and correct. While it reads, a dialog says where it stands; « Annuler » (or leaving the page) withdraws the request.
 * Returns what the button calls.
 */
@Composable
internal fun rememberRecipeShots(db: AkashicDatabase, category: String?, onCreated: suspend (Int) -> Unit): () -> Unit {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    var job by remember { mutableStateOf<Job?>(null) }
    var status by remember { mutableStateOf("") }
    var failure by remember { mutableStateOf<String?>(null) }
    val pick = rememberLauncherForActivityResult(ActivityResultContracts.PickMultipleVisualMedia(ScreenshotJobs.MAX_PICTURES)) { uris: List<Uri> ->
        if (uris.isEmpty()) return@rememberLauncherForActivityResult
        job = scope.launch {
            try {
                val r = ScreenshotJobs.read(context, ScreenshotJobs.RECIPE, uris) { status = it }
                if (r.ingredients.isBlank() && r.instructions.isBlank()) {
                    failure = "Aucune recette trouvée sur ces captures."
                    return@launch
                }
                val id = withContext(Dispatchers.IO) {
                    db.recipeDao().add(
                        Recipe(
                            Title = r.title.ifBlank { NEW_RECIPE_TITLE }, Category = category ?: "", Ingredients = r.ingredients,
                            Instructions = r.instructions, Notes = r.notes, Tags = "", CoverImagePath = null, CreatedAt = nowIso(),
                        ),
                    ).toInt()
                }
                onCreated(id)
            } catch (e: ScreenshotJobs.Failure) {
                failure = e.message
            } finally {
                job = null
                status = ""
            }
        }
    }
    if (job != null) {
        AlertDialog(
            onDismissRequest = {},
            title = { Text("Lire des captures") },
            text = { Text(status.ifEmpty { "…" }) },
            confirmButton = {},
            dismissButton = { TextButton(onClick = { job?.cancel() }) { Text("Annuler") } },
        )
    }
    failure?.let { message ->
        AlertDialog(
            onDismissRequest = { failure = null },
            title = { Text("Lire des captures") },
            text = { Text(message) },
            confirmButton = { TextButton(onClick = { failure = null }) { Text("OK") } },
        )
    }
    return { pick.launch(PickVisualMediaRequest(ActivityResultContracts.PickVisualMedia.ImageOnly)) }
}
