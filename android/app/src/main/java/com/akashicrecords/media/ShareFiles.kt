package com.akashicrecords.media

import android.content.ClipData
import android.content.Context
import android.content.Intent
import android.net.Uri
import android.webkit.MimeTypeMap
import androidx.core.content.FileProvider
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import java.io.File

/**
 * « Partager » a picture (or several) of the app with another app: each file is copied to cache/share/ under a readable
 * name (the last share's copies are removed first) and lent through the app's FileProvider (res/xml/vault_camera_paths.xml).
 * Never from a private profile: its pictures would leave it unencrypted.
 */
object ShareFiles {
    /** One file to share: where it is, and the name it gets (its extension says its type). */
    class Item(val file: File, val name: String)

    /** A file name made of [title] (or [fallback]) and the extension of [path]. */
    fun nameFor(title: String?, fallback: String, path: String?): String {
        val ext = path?.substringAfterLast('.', "")?.lowercase()?.takeIf { it.length in 2..5 && it.all(Char::isLetterOrDigit) } ?: "jpg"
        val base = (title?.trim()?.takeIf { it.isNotEmpty() } ?: fallback)
            .replace(Regex("""[\\/:*?"<>|\r\n\t]"""), " ").replace(Regex("""\s+"""), " ").trim().take(60).ifEmpty { fallback }
        return "$base.$ext"
    }

    /** Copies [items] and opens Android's share sheet. Returns null when it opened, else a message for the user. */
    suspend fun share(context: Context, items: List<Item>): String? {
        if (com.akashicrecords.slot.ProfileSlot.active) return "Le partage n'est pas proposé depuis le profil."
        if (items.isEmpty()) return "Rien à partager."
        val uris = withContext(Dispatchers.IO) {
            val dir = File(context.cacheDir, "share")
            dir.listFiles()?.forEach { it.deleteRecursively() }
            items.mapIndexedNotNull { i, item ->
                runCatching {
                    // Each copy in its own folder: two pictures of the same title keep their name.
                    val target = File(File(dir, i.toString()).apply { mkdirs() }, item.name)
                    MediaFiles.openRead(item.file).use { input -> target.outputStream().use { input.copyTo(it) } }
                    FileProvider.getUriForFile(context, "${context.packageName}.vaultcamera", target)
                }.getOrNull()
            }
        }
        if (uris.isEmpty()) return "Le fichier n'a pas pu être lu."
        val types = items.map { mimeOf(it.name) }.distinct()
        val type = types.singleOrNull() ?: if (types.all { it.startsWith("image/") }) "image/*" else "*/*"
        val send = if (uris.size == 1) Intent(Intent.ACTION_SEND).putExtra(Intent.EXTRA_STREAM, uris[0])
        else Intent(Intent.ACTION_SEND_MULTIPLE).putParcelableArrayListExtra(Intent.EXTRA_STREAM, ArrayList<Uri>(uris))
        send.type = type
        send.clipData = ClipData.newRawUri("", uris[0]).apply { uris.drop(1).forEach { addItem(ClipData.Item(it)) } }
        send.addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION)
        val chooser = Intent.createChooser(send, "Partager").addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
        return runCatching { context.startActivity(chooser); null }.getOrElse { "Aucune application ne peut recevoir ce partage." }
    }

    private fun mimeOf(name: String): String =
        MimeTypeMap.getSingleton().getMimeTypeFromExtension(name.substringAfterLast('.').lowercase()) ?: "application/octet-stream"
}
