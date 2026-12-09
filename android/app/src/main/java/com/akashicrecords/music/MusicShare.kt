package com.akashicrecords.music

import android.content.Context
import android.content.Intent
import android.widget.Toast
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.sync.SyncService
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

// « Partager → Télécharger la musique » (the .ShareMusic alias of MainActivity): a YouTube link (or several) goes to
// the server's download board, in the zone used last in the ⤓ sheet. Not paired, or the server out of reach: it goes
// to this phone's own queue (the local downloader; when paired, that queue is sent to the server at the next sync).
// Nothing is opened: a short message says where it went.
object MusicShare {
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)

    fun receive(context: Context, intent: Intent) {
        val app = context.applicationContext
        val text = intent.getStringExtra(Intent.EXTRA_TEXT).orEmpty()
        val links = DownloadInput.links(text)
        if (links.isEmpty()) {
            Toast.makeText(app, "Aucun lien à télécharger dans ce partage.", Toast.LENGTH_LONG).show()
            return
        }
        val subject = intent.getStringExtra(Intent.EXTRA_SUBJECT)
        scope.launch {
            val message = runCatching { send(app, links, subject) }.getOrElse { "Téléchargement non ajouté : ${it.message ?: it.javaClass.simpleName}" }
            withContext(Dispatchers.Main) { Toast.makeText(app, message, Toast.LENGTH_LONG).show() }
        }
    }

    private suspend fun send(context: Context, links: List<String>, subject: String?): String {
        val label = { link: String -> if (links.size == 1) DownloadInput.shareLabel(subject, link) else link }
        val count = if (links.size == 1) "Ajouté" else "${links.size} liens ajoutés"
        var left = links
        if (SyncService.credentials(context) != null) {
            val zone = context.getSharedPreferences("akashic_downloads", Context.MODE_PRIVATE).getString("zone", null)
            // The zone used last in the ⤓ sheet, when it is still on the board.
            HubDownloads.refresh(context)
            val zoneId = zone?.takeIf { HubDownloads.board.value?.zone(it) != null }
            left = links.filterNot { HubDownloads.add(context, it, label(it), zoneId) }
            if (left.size < links.size) HubDownloads.followUntilDone(context)
            if (left.isEmpty()) return "$count à la file du serveur."
        }
        val db = AkashicDatabase.get(context)
        left.forEach { Downloader.enqueue(db, it, label(it), null) }
        return if (SyncService.credentials(context) != null) "Serveur injoignable : gardé ici, il partira à la prochaine synchro."
        else "$count à la file de téléchargement du téléphone."
    }
}
