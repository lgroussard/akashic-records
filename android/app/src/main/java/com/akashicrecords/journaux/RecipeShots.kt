package com.akashicrecords.journaux

import android.net.Uri
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.PickVisualMediaRequest
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.ui.platform.LocalContext
import com.akashicrecords.sync.ScreenshotJobs

/**
 * « Captures » on the recipe list (both looks): screenshots of a recipe go to the PC ([ScreenshotJobs]) and the recipe is
 * added by itself when it was read; nothing waits here, the list shows where it stands (ScreenshotReadingsBar).
 * [onAdded] loads the list again when one arrived. Returns what the button calls.
 */
@Composable
internal fun rememberRecipeShots(category: String?, onAdded: suspend () -> Unit): () -> Unit {
    val context = LocalContext.current
    val pick = rememberLauncherForActivityResult(ActivityResultContracts.PickMultipleVisualMedia(ScreenshotJobs.MAX_PICTURES)) { uris: List<Uri> ->
        ScreenshotJobs.start(context, ScreenshotJobs.RECIPE, uris, category.orEmpty())
    }
    val added = ScreenshotJobs.recipesAdded
    LaunchedEffect(added) { if (added > 0) onAdded() }
    return { pick.launch(PickVisualMediaRequest(ActivityResultContracts.PickVisualMedia.ImageOnly)) }
}
