package com.akashicrecords.archives

import android.content.Intent
import android.net.Uri
import androidx.activity.ComponentActivity
import androidx.lifecycle.lifecycleScope
import com.akashicrecords.data.AkashicDatabase
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

/**
 * « Partager → Archives Akashic » (the .ShareArchives alias of MainActivity): the pictures and videos shared from the
 * gallery or another app go through the Archives' own import (the + : duplicates left out, date read from the file),
 * with no album; then a short confirmation and [onDone] (MainActivity opens Archives → Photos).
 */
object ShareToArchives {
    fun isFor(intent: Intent?) = intent?.component?.className?.endsWith(".ShareArchives") == true

    @Suppress("DEPRECATION")
    fun urisOf(intent: Intent): List<Uri> = when (intent.action) {
        Intent.ACTION_SEND -> listOfNotNull(intent.getParcelableExtra<Uri>(Intent.EXTRA_STREAM))
        Intent.ACTION_SEND_MULTIPLE -> intent.getParcelableArrayListExtra<Uri>(Intent.EXTRA_STREAM).orEmpty()
        else -> emptyList()
    }

    /** Imports what [intent] shares (nothing usable: says so), then calls [onDone] on the main thread. */
    fun handle(activity: ComponentActivity, intent: Intent?, onDone: () -> Unit) {
        if (intent == null || !isFor(intent)) return
        val uris = urisOf(intent)
        val app = activity.applicationContext
        if (uris.isEmpty()) {
            android.widget.Toast.makeText(activity, "Ce partage ne contient ni photo ni vidéo.", android.widget.Toast.LENGTH_LONG).show()
            return
        }
        activity.lifecycleScope.launch {
            val db = AkashicDatabase.get(app)
            val before = withContext(Dispatchers.IO) { db.photoDao().getAll().size }
            withContext(Dispatchers.IO) { importArchivePhotos(app, db, uris, null) }
            val added = withContext(Dispatchers.IO) { db.photoDao().getAll().size } - before
            if (added > 0) android.widget.Toast.makeText(
                app, if (added == 1) "1 photo ajoutée aux Archives." else "$added photos ajoutées aux Archives.", android.widget.Toast.LENGTH_SHORT,
            ).show()
            onDone()
        }
    }
}
