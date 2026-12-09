package com.akashicrecords.references

import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.unit.dp
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.data.RefImage
import com.akashicrecords.media.MediaFiles
import com.akashicrecords.media.ShareFiles
import com.akashicrecords.search.SearchCore
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

/** The board's filter box and the viewer's « Préc. / Suiv. » (both looks). Pure: unit-tested. */
object RefFilters {
    /** True when every word of [query] is in the image's title, author, source or note (case and accents ignored). */
    fun matches(img: RefImage, query: String): Boolean {
        val words = SearchCore.fold(query).split(' ').filter { it.isNotBlank() }
        if (words.isEmpty()) return true
        val text = SearchCore.fold(listOf(img.Title, img.Author, img.Source, img.Note).joinToString(" "))
        return words.all { it in text }
    }

    /** The images before and after [id] in [list] (null at an end, or when it is not in the list). */
    fun neighbours(list: List<RefImage>, id: Int): Pair<RefImage?, RefImage?> {
        val i = list.indexOfFirst { it.Id == id }
        if (i < 0) return null to null
        return list.getOrNull(i - 1) to list.getOrNull(i + 1)
    }
}

/** « Partager » one or several references (their files, named after their titles). Null when the share sheet opened. */
suspend fun shareReferences(context: android.content.Context, images: List<RefImage>): String? {
    val items = withContext(Dispatchers.IO) {
        images.mapNotNull { img ->
            MediaFiles.resolve(context, img.ImagePath)?.takeIf { com.akashicrecords.slot.DataFiles.exists(it) }
                ?.let { ShareFiles.Item(it, ShareFiles.nameFor(img.Title, "Référence", img.ImagePath)) }
        }
    }
    if (items.isEmpty()) return "Ces images ne sont pas sur ce téléphone."
    return ShareFiles.share(context, items)
}

/** « Titre et auteur » of a reference: two fields, saved on « Enregistrer » (the row's Title and Author, synced). */
@Composable
internal fun RefInfoDialog(db: AkashicDatabase, img: RefImage, onDone: (saved: Boolean) -> Unit) {
    var title by remember(img.Id) { mutableStateOf(img.Title) }
    var author by remember(img.Id) { mutableStateOf(img.Author) }
    val scope = rememberCoroutineScope()
    AlertDialog(
        onDismissRequest = { onDone(false) },
        containerColor = androidx.compose.material3.MaterialTheme.colorScheme.surface,
        title = { Text("Titre et auteur") },
        text = {
            Column {
                OutlinedTextField(title, { title = it }, label = { Text("Titre") }, singleLine = true, modifier = Modifier.fillMaxWidth())
                OutlinedTextField(author, { author = it }, label = { Text("Auteur") }, singleLine = true, modifier = Modifier.fillMaxWidth().padding(top = 8.dp))
            }
        },
        confirmButton = {
            TextButton(onClick = {
                scope.launch {
                    withContext(Dispatchers.IO) {
                        val fresh = db.refImageDao().getById(img.Id) ?: img
                        db.refImageDao().update(fresh.copy(Title = title.trim(), Author = author.trim()))
                    }
                    onDone(true)
                }
            }) { Text("Enregistrer") }
        },
        dismissButton = { TextButton(onClick = { onDone(false) }) { Text("Annuler") } },
    )
}
