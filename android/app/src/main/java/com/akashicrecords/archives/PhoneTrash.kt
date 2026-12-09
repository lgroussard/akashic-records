package com.akashicrecords.archives

import android.Manifest
import android.app.Activity
import android.content.ContentUris
import android.content.Context
import android.content.pm.PackageManager
import android.graphics.Bitmap
import android.graphics.ImageDecoder
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.os.Environment
import android.provider.MediaStore
import android.util.Size
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.IntentSenderRequest
import androidx.activity.result.contract.ActivityResultContracts
import androidx.annotation.RequiresApi
import androidx.compose.foundation.ExperimentalFoundationApi
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.combinedClickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.grid.GridCells
import androidx.compose.foundation.lazy.grid.LazyVerticalGrid
import androidx.compose.foundation.pager.HorizontalPager
import androidx.compose.foundation.pager.rememberPagerState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateListOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.ImageBitmap
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
import com.akashicrecords.Palette
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.data.PhotoAlbum
import com.akashicrecords.journaux.nowIso
import com.akashicrecords.media.VideoPage
import com.akashicrecords.media.VideoSource
import com.akashicrecords.media.ZoomableBitmap
import com.akashicrecords.media.rememberPageZoomState
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

// Plus → « Corbeille du téléphone »: the pictures and videos Android keeps in its own trash (MediaStore, Android 11+)
// before removing them for good. A grid (long press selects several), a full-screen viewer to swipe through
// (pictures zoom), and for each: « Restaurer » (back in the phone's gallery), « Relier aux Archives » (a copy becomes
// a photo of the Archives, album « Récupérées »; the original stays in the trash) or « Supprimer définitivement ».
// Restoring and deleting go through Android's own confirmation. Normal mode only (hidden in a profile slot).

private val TrashWarn = Color(0xFFF87171)
private val TrashGood = Color(0xFF34D399)
private const val RecoveredAlbum = "Récupérées"

/**
 * One item of a trash. [expires]: when it is removed for good (epoch seconds, 0 = unknown). [file]: set for an item
 * found on the disk rather than through Android's MediaStore (a file another app trashed, or a gallery's own trash
 * folder); it is restored and deleted directly, with « accès à tous les fichiers ». [gallery]: from a gallery's own
 * trash folder, whose original place is not known (restored into Pictures/Récupérées).
 */
internal data class TrashItem(
    val uri: Uri, val name: String, val video: Boolean, val size: Long, val expires: Long, val folder: String,
    val file: java.io.File? = null, val gallery: Boolean = false,
)

internal object PhoneTrash {
    val supported get() = Build.VERSION.SDK_INT >= Build.VERSION_CODES.R

    /** What to ask for so the trash can be read: pictures and videos (Android 13+), or the storage before. */
    val permissions: Array<String>
        get() = if (Build.VERSION.SDK_INT >= 33) arrayOf(Manifest.permission.READ_MEDIA_IMAGES, Manifest.permission.READ_MEDIA_VIDEO)
        else arrayOf(Manifest.permission.READ_EXTERNAL_STORAGE)

    fun hasAccess(context: Context): Boolean =
        (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R && Environment.isExternalStorageManager()) ||
            permissions.all { context.checkSelfPermission(it) == PackageManager.PERMISSION_GRANTED }

    /** The trashed pictures and videos, the ones removed soonest first. */
    @RequiresApi(Build.VERSION_CODES.R)
    fun list(context: Context): List<TrashItem> {
        val out = mutableListOf<TrashItem>()
        val known = mutableSetOf<String>() // paths MediaStore listed, so the disk scan does not list them twice
        for ((collection, video) in listOf(
            MediaStore.Images.Media.getContentUri(MediaStore.VOLUME_EXTERNAL) to false,
            MediaStore.Video.Media.getContentUri(MediaStore.VOLUME_EXTERNAL) to true,
        )) {
            val args = Bundle().apply {
                putInt(MediaStore.QUERY_ARG_MATCH_TRASHED, MediaStore.MATCH_ONLY)
                putStringArray(android.content.ContentResolver.QUERY_ARG_SORT_COLUMNS, arrayOf(MediaStore.MediaColumns.DATE_EXPIRES))
            }
            @Suppress("DEPRECATION")
            val columns = arrayOf(
                MediaStore.MediaColumns._ID, MediaStore.MediaColumns.DISPLAY_NAME, MediaStore.MediaColumns.SIZE,
                MediaStore.MediaColumns.DATE_EXPIRES, MediaStore.MediaColumns.RELATIVE_PATH, MediaStore.MediaColumns.IS_TRASHED,
                MediaStore.MediaColumns.DATA,
            )
            runCatching {
                context.contentResolver.query(collection, columns, args, null)?.use { c ->
                    while (c.moveToNext()) {
                        if (c.getInt(5) != 1) continue
                        c.getString(6)?.let { known += it }
                        val name = c.getString(1) ?: "?"
                        out += TrashItem(
                            uri = ContentUris.withAppendedId(collection, c.getLong(0)),
                            // A trashed file is renamed ".trashed-<expiry>-name" on the disk; the name shown without it.
                            name = name.replace(Regex("^\\.trashed-\\d+-"), ""),
                            video = video, size = c.getLong(2), expires = c.getLong(3), folder = c.getString(4) ?: "",
                        )
                    }
                }
            }
        }
        if (Environment.isExternalStorageManager()) runCatching { out += scanDisk(known) }
        return out.sortedBy { if (it.expires > 0) it.expires else Long.MAX_VALUE }
    }

    /** True when the app may read the whole storage, so other apps' trash shows too. */
    val allFiles: Boolean get() = Build.VERSION.SDK_INT >= Build.VERSION_CODES.R && Environment.isExternalStorageManager()

    private val trashedName = Regex("^\\.trashed-(\\d+)-(.+)$")
    private val imageExt = setOf("jpg", "jpeg", "png", "webp", "heic", "heif", "gif", "bmp", "dng")
    private val videoExt = setOf("mp4", "mov", "3gp", "mkv", "webm", "m4v", "avi")

    /** "image", "video" or null, by the name's extension, else by the first bytes (gallery trash files lose theirs). */
    private fun kindOf(f: java.io.File): String? {
        val ext = f.name.substringAfterLast('.', "").lowercase()
        if (ext in imageExt) return "image"
        if (ext in videoExt) return "video"
        val head = ByteArray(12)
        val n = runCatching { f.inputStream().use { it.read(head) } }.getOrDefault(-1)
        if (n < 12) return null
        val b = head.map { it.toInt() and 0xFF }
        if (b[0] == 0xFF && b[1] == 0xD8) return "image"
        if (b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47) return "image"
        if (String(head, 0, 4, Charsets.US_ASCII) == "RIFF" && String(head, 8, 4, Charsets.US_ASCII) == "WEBP") return "image"
        if (String(head, 4, 4, Charsets.US_ASCII) == "ftyp") {
            val brand = String(head, 8, 4, Charsets.US_ASCII)
            return if (brand in setOf("heic", "heix", "mif1", "msf1", "avif")) "image" else "video"
        }
        return null
    }

    /** The extension to give a gallery trash file back, from its kind and first bytes. */
    private fun extensionFor(f: java.io.File, video: Boolean): String {
        val ext = f.name.substringAfterLast('.', "").lowercase()
        if (ext in imageExt || ext in videoExt) return ext
        val head = runCatching { f.inputStream().use { s -> ByteArray(12).also { s.read(it) } } }.getOrNull() ?: return if (video) "mp4" else "jpg"
        return when {
            (head[0].toInt() and 0xFF) == 0x89 -> "png"
            String(head, 8, 4, Charsets.US_ASCII).startsWith("hei") || String(head, 8, 4, Charsets.US_ASCII) == "mif1" -> "heic"
            String(head, 8, 4, Charsets.US_ASCII).startsWith("qt") -> "mov"
            video -> "mp4"
            else -> "jpg"
        }
    }

    /**
     * Trash on the disk itself, readable with « accès à tous les fichiers »: files Android's trash renamed
     * ".trashed-<expiry>-<name>" (whoever trashed them) and galleries' own trash folders (Samsung Galerie keeps its
     * trash under Android/.Trash). Android/data and Android/obb stay closed to every app, and are skipped.
     */
    private fun scanDisk(known: Set<String>): List<TrashItem> {
        val root = Environment.getExternalStorageDirectory()
        val out = mutableListOf<TrashItem>()
        fun add(f: java.io.File, gallery: Boolean) {
            if (f.absolutePath in known || f.length() == 0L) return
            val kind = kindOf(f) ?: return
            val m = trashedName.find(f.name)
            out += TrashItem(
                uri = Uri.fromFile(f),
                name = m?.groupValues?.get(2) ?: f.name,
                video = kind == "video", size = f.length(),
                expires = m?.groupValues?.get(1)?.toLongOrNull() ?: 0L,
                folder = f.parentFile?.absolutePath?.removePrefix(root.absolutePath)?.trimStart('/') ?: "",
                file = f, gallery = gallery,
            )
        }
        fun walk(dir: java.io.File, depth: Int, gallery: Boolean) {
            if (depth > 10 || out.size > 5000) return
            val children = dir.listFiles() ?: return
            for (f in children) {
                if (f.isDirectory) {
                    val n = f.name
                    if (dir == root && n == "Android") continue // handled below
                    if (!gallery && n.startsWith(".") && !n.equals(".Trash", true) && !n.equals(".trash", true)) continue
                    walk(f, depth + 1, gallery || n.equals(".Trash", true) || n.equals(".trash", true))
                } else if (gallery || f.name.startsWith(".trashed-")) add(f, gallery)
            }
        }
        walk(root, 0, false)
        // Galleries' trash folders under Android/ (Samsung: Android/.Trash/com.sec.android.gallery3d/…).
        java.io.File(root, "Android").listFiles()?.filter { it.isDirectory && it.name.equals(".Trash", true) }?.forEach { walk(it, 1, true) }
        return out
    }

    /** Puts disk items back: a ".trashed-" file gets its name back in its folder; a gallery trash file goes to
     * Pictures/Récupérées (its original place is not known). Returns how many could not be moved. */
    fun restoreFiles(context: Context, items: List<TrashItem>): Int {
        var failed = 0
        val scan = mutableListOf<String>()
        for (item in items) {
            val f = item.file ?: continue
            val target = if (item.gallery) {
                val dir = java.io.File(Environment.getExternalStoragePublicDirectory(Environment.DIRECTORY_PICTURES), RecoveredAlbum).apply { mkdirs() }
                val base = item.name.substringBeforeLast('.').ifBlank { "recuperee" }
                java.io.File(dir, "$base.${extensionFor(f, item.video)}")
            } else java.io.File(f.parentFile, item.name)
            val free = freeName(target)
            val ok = f.renameTo(free) || runCatching { f.copyTo(free); f.delete() }.getOrDefault(false)
            if (ok) { scan += f.absolutePath; scan += free.absolutePath } else failed++
        }
        if (scan.isNotEmpty()) android.media.MediaScannerConnection.scanFile(context, scan.toTypedArray(), null, null)
        return failed
    }

    /** Erases disk items for good. Returns how many could not be erased. */
    /** Erases MediaStore items directly (needs « accès à tous les fichiers »). Returns how many could not be erased. */
    @RequiresApi(Build.VERSION_CODES.R)
    fun deleteMedia(context: Context, items: List<TrashItem>): Int {
        val extras = Bundle().apply { putInt(MediaStore.QUERY_ARG_MATCH_TRASHED, MediaStore.MATCH_INCLUDE) }
        return items.filter { it.file == null }.count { item ->
            runCatching { context.contentResolver.delete(item.uri, extras) }.getOrDefault(0) == 0
        }
    }

    fun deleteFiles(context: Context, items: List<TrashItem>): Int {
        val gone = items.mapNotNull { it.file }.filter { it.delete() || !it.exists() }
        if (gone.isNotEmpty()) android.media.MediaScannerConnection.scanFile(context, gone.map { it.absolutePath }.toTypedArray(), null, null)
        return items.count { it.file != null } - gone.size
    }

    private fun freeName(f: java.io.File): java.io.File {
        if (!f.exists()) return f
        val base = f.name.substringBeforeLast('.')
        val ext = f.name.substringAfterLast('.', "")
        var i = 2
        while (true) {
            val c = java.io.File(f.parentFile, if (ext.isEmpty()) "$base ($i)" else "$base ($i).$ext")
            if (!c.exists()) return c
            i++
        }
    }

    fun thumbnail(context: Context, item: TrashItem): Bitmap? {
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.R) return null
        item.file?.let { f ->
            if (!item.video) return decode(context, item.uri, 320)
            return runCatching {
                val r = android.media.MediaMetadataRetriever()
                try { r.setDataSource(f.absolutePath); r.getScaledFrameAtTime(1_000_000, android.media.MediaMetadataRetriever.OPTION_CLOSEST_SYNC, 320, 320) }
                finally { r.release() }
            }.getOrNull()
        }
        return runCatching { context.contentResolver.loadThumbnail(item.uri, Size(320, 320), null) }.getOrNull()
            ?: if (!item.video) decode(context, item.uri, 320) else null
    }

    /** The picture at most [maxSide] px on its long side, turned upright. */
    fun decode(context: Context, uri: Uri, maxSide: Int): Bitmap? = if (Build.VERSION.SDK_INT < Build.VERSION_CODES.R) null else runCatching {
        ImageDecoder.decodeBitmap(ImageDecoder.createSource(context.contentResolver, uri)) { decoder, info, _ ->
            val w = info.size.width; val h = info.size.height
            val scale = maxSide.toFloat() / maxOf(w, h)
            if (scale < 1f) decoder.setTargetSize(maxOf(1, (w * scale).toInt()), maxOf(1, (h * scale).toInt()))
            decoder.allocator = ImageDecoder.ALLOCATOR_SOFTWARE
        }
    }.getOrNull()

    fun daysLeft(item: TrashItem): Int? {
        if (item.expires <= 0) return null
        val left = item.expires - System.currentTimeMillis() / 1000
        return ((left + 86_399) / 86_400).toInt().coerceAtLeast(0)
    }

    fun expiryText(item: TrashItem): String = when (val d = daysLeft(item)) {
        null -> "Dans la corbeille"
        0 -> "Supprimé définitivement aujourd'hui"
        1 -> "Supprimé définitivement demain"
        else -> "Supprimé définitivement dans $d jours"
    }

    /** Copies [items] into the Archives (album « Récupérées », made when missing). Returns the ones copied. */
    suspend fun linkToArchives(context: Context, items: List<TrashItem>): List<Uri> = withContext(Dispatchers.IO) {
        val db = AkashicDatabase.get(context)
        val album = db.photoAlbumDao().getAll().firstOrNull { it.Name == RecoveredAlbum }?.Id
            ?: db.photoAlbumDao().add(PhotoAlbum(Name = RecoveredAlbum, CreatedAt = nowIso())).toInt()
        // One already in the Archives counts as linked (not copied a second time).
        val duplicates = ArchiveDuplicates.load(context, db)
        items.filter { importArchivePhoto(context, db, it.uri, album, duplicates) != ImportOutcome.Failed }.map { it.uri }
    }
}

private fun size(bytes: Long): String = when {
    bytes >= 1L shl 30 -> "%.1f Go".format(bytes / (1024.0 * 1024 * 1024))
    bytes >= 1L shl 20 -> "%.1f Mo".format(bytes / (1024.0 * 1024))
    else -> "${(bytes / 1024).coerceAtLeast(1)} Ko"
}

@OptIn(ExperimentalFoundationApi::class)
@Composable
fun PhoneTrashScreen(onClose: () -> Unit) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    var items by remember { mutableStateOf<List<TrashItem>?>(null) }
    var access by remember { mutableStateOf(PhoneTrash.hasAccess(context)) }
    var asked by remember { mutableStateOf(false) }
    val selected = remember { mutableStateListOf<Uri>() }
    val linked = remember { mutableStateListOf<Uri>() } // copied into the Archives during this visit
    var viewing by remember { mutableStateOf<Int?>(null) }
    var busy by remember { mutableStateOf(false) }
    var askDelete by remember { mutableStateOf<List<TrashItem>?>(null) }

    suspend fun load() {
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.R || !access) return
        val list = withContext(Dispatchers.IO) { PhoneTrash.list(context) }
        items = list
        val present = list.map { it.uri }.toSet()
        selected.retainAll(present)
    }
    val askAccess = rememberLauncherForActivityResult(ActivityResultContracts.RequestMultiplePermissions()) {
        asked = true
        access = PhoneTrash.hasAccess(context)
    }
    LaunchedEffect(Unit) { if (PhoneTrash.supported && !access) askAccess.launch(PhoneTrash.permissions) }
    var allFiles by remember { mutableStateOf(PhoneTrash.allFiles) }
    LaunchedEffect(access, allFiles) { load() }
    // Back from Android's settings page (« accès à tous les fichiers »): read the rights and the trash again.
    val lifecycle = androidx.lifecycle.compose.LocalLifecycleOwner.current.lifecycle
    androidx.compose.runtime.DisposableEffect(lifecycle) {
        val observer = androidx.lifecycle.LifecycleEventObserver { _, e ->
            if (e == androidx.lifecycle.Lifecycle.Event.ON_RESUME) {
                access = PhoneTrash.hasAccess(context)
                allFiles = PhoneTrash.allFiles
            }
        }
        lifecycle.addObserver(observer)
        onDispose { lifecycle.removeObserver(observer) }
    }

    // Restore and delete: Android asks the user itself; the list is read again afterwards either way.
    val system = rememberLauncherForActivityResult(ActivityResultContracts.StartIntentSenderForResult()) { r ->
        if (r.resultCode == Activity.RESULT_OK) selected.clear()
        scope.launch { load() }
    }
    // Disk items (found with « accès à tous les fichiers ») are moved directly; the others go through Android.
    fun onDisk(list: List<TrashItem>, work: (List<TrashItem>) -> Int, verb: String) {
        val disk = list.filter { it.file != null }
        if (disk.isEmpty()) return
        scope.launch {
            val failed = withContext(Dispatchers.IO) { work(disk) }
            if (failed > 0) android.widget.Toast.makeText(context, "$failed élément(s) non $verb", android.widget.Toast.LENGTH_LONG).show()
            selected.removeAll(disk.map { it.uri }.toSet())
            load()
        }
    }
    fun restore(all: List<TrashItem>) {
        onDisk(all, { PhoneTrash.restoreFiles(context, it) }, "restauré(s)")
        val list = all.filter { it.file == null }
        if (list.isEmpty() || Build.VERSION.SDK_INT < Build.VERSION_CODES.R) return
        runCatching { MediaStore.createTrashRequest(context.contentResolver, list.map { it.uri }, false) }
            .onSuccess { system.launch(IntentSenderRequest.Builder(it.intentSender).build()) }
            .onFailure { android.widget.Toast.makeText(context, "Échec : ${it.message}", android.widget.Toast.LENGTH_LONG).show() }
    }
    fun deleteForGood(all: List<TrashItem>) {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R && PhoneTrash.allFiles) {
            // With « accès à tous les fichiers » the app erases everything itself, after its own confirmation: one
            // pass for a whole bin, without Android's dialog for each batch.
            busy = true
            scope.launch {
                val failed = withContext(Dispatchers.IO) { PhoneTrash.deleteFiles(context, all) + PhoneTrash.deleteMedia(context, all) }
                busy = false
                val done = all.size - failed
                android.widget.Toast.makeText(
                    context, "$done élément(s) supprimé(s) définitivement" + if (failed > 0) " · $failed impossible(s)" else "",
                    android.widget.Toast.LENGTH_LONG,
                ).show()
                selected.clear()
                load()
            }
            return
        }
        onDisk(all, { PhoneTrash.deleteFiles(context, it) }, "supprimé(s)")
        var list = all.filter { it.file == null }
        if (list.isEmpty() || Build.VERSION.SDK_INT < Build.VERSION_CODES.R) return
        // Android's dialog takes a limited batch: the rest stays for the next press.
        if (list.size > 500) {
            list = list.take(500)
            android.widget.Toast.makeText(context, "500 à la fois : appuie à nouveau pour la suite.", android.widget.Toast.LENGTH_LONG).show()
        }
        runCatching { MediaStore.createDeleteRequest(context.contentResolver, list.map { it.uri }) }
            .onSuccess { system.launch(IntentSenderRequest.Builder(it.intentSender).build()) }
            .onFailure { android.widget.Toast.makeText(context, "Échec : ${it.message}", android.widget.Toast.LENGTH_LONG).show() }
    }
    fun link(list: List<TrashItem>) {
        val todo = list.filter { it.uri !in linked }
        if (todo.isEmpty() || busy) return
        busy = true
        scope.launch {
            val done = PhoneTrash.linkToArchives(context, todo)
            linked.addAll(done)
            busy = false
            val failed = todo.size - done.size
            android.widget.Toast.makeText(
                context,
                (if (done.size == 1) "Reliée aux Archives › $RecoveredAlbum" else "${done.size} reliées aux Archives › $RecoveredAlbum") +
                    if (failed > 0) " · $failed non copiée(s)" else "",
                android.widget.Toast.LENGTH_LONG,
            ).show()
            if (failed == 0) selected.clear()
        }
    }

    val list = items.orEmpty()
    LaunchedEffect(list.isEmpty()) { if (list.isEmpty()) viewing = null }

    Dialog(onDismissRequest = { if (selected.isNotEmpty()) selected.clear() else onClose() }, properties = DialogProperties(usePlatformDefaultWidth = false)) {
        Column(Modifier.fillMaxSize().background(Palette.AppBg)) {
            Row(Modifier.fillMaxWidth().padding(horizontal = 4.dp), verticalAlignment = Alignment.CenterVertically) {
                if (selected.isEmpty()) {
                    TextButton(onClick = onClose) { Text("‹ Retour") }
                    Text("Corbeille du téléphone", fontWeight = FontWeight.Bold, textAlign = TextAlign.Center, modifier = Modifier.weight(1f))
                    TextButton(onClick = { scope.launch { load() } }) { Text("↻") }
                } else {
                    TextButton(onClick = { selected.clear() }) { Text("Annuler") }
                    Text("${selected.size} sélectionné(s)", fontWeight = FontWeight.Bold, textAlign = TextAlign.Center, modifier = Modifier.weight(1f))
                    TextButton(onClick = { selected.clear(); selected.addAll(list.map { it.uri }) }) { Text("Tout") }
                }
            }
            if (PhoneTrash.supported && access && !allFiles) Column(
                Modifier.fillMaxWidth().padding(horizontal = 10.dp, vertical = 4.dp).clip(RoundedCornerShape(10.dp))
                    .background(Palette.Surface2).padding(10.dp),
            ) {
                Text(
                    "Android ne montre ici que ce qu'Akashic a supprimé lui-même. Pour voir ce que la Galerie, Google Photos " +
                        "ou les autres applis ont mis à la corbeille, autorise « l'accès à tous les fichiers ».",
                    fontSize = 12.sp, color = Palette.TextMuted,
                )
                Button(onClick = { com.akashicrecords.sync.PhoneDisk.askAccess(context) }, modifier = Modifier.padding(top = 6.dp)) {
                    Text("Autoriser l'accès à tous les fichiers", fontSize = 13.sp)
                }
            } else if (allFiles) Text(
                "Les fichiers venant de la corbeille de la Galerie reviennent dans Images › $RecoveredAlbum. " +
                    "Google Photos garde une partie de sa corbeille dans le cloud, invisible ici.",
                fontSize = 11.sp, color = Palette.TextFaint, modifier = Modifier.padding(horizontal = 14.dp, vertical = 2.dp),
            )
            Box(Modifier.fillMaxWidth().weight(1f)) {
                when {
                    !PhoneTrash.supported -> Message("La corbeille du système n'existe qu'à partir d'Android 11 : rien à afficher sur ce téléphone.")
                    !access -> Column(Modifier.padding(14.dp)) {
                        Text(
                            "Pour voir les photos et vidéos supprimées, Akashic a besoin de l'accès aux photos et vidéos du téléphone. " +
                                "Rien n'est envoyé ni modifié sans que tu le demandes.",
                            fontSize = 13.sp, color = Palette.TextMuted,
                        )
                        Button(onClick = {
                            if (asked) {
                                // Refused twice: Android no longer asks, its settings page for the app does.
                                context.startActivity(android.content.Intent(android.provider.Settings.ACTION_APPLICATION_DETAILS_SETTINGS, Uri.parse("package:" + context.packageName)))
                            } else askAccess.launch(PhoneTrash.permissions)
                        }, modifier = Modifier.padding(top = 10.dp)) { Text(if (asked) "Ouvrir les réglages de l'app" else "Autoriser") }
                        TextButton(onClick = { access = PhoneTrash.hasAccess(context) }) { Text("J'ai autorisé, relire") }
                    }
                    items == null -> Message("Lecture…")
                    list.isEmpty() -> Message("La corbeille du téléphone est vide.")
                    else -> LazyVerticalGrid(
                        columns = GridCells.Adaptive(110.dp),
                        contentPadding = PaddingValues(4.dp),
                        horizontalArrangement = Arrangement.spacedBy(3.dp),
                        verticalArrangement = Arrangement.spacedBy(3.dp),
                        modifier = Modifier.fillMaxSize(),
                    ) {
                        items(list.size, key = { list[it].uri.toString() }) { i ->
                            val item = list[i]
                            val isSelected = item.uri in selected
                            Box(
                                Modifier.aspectRatio(1f).clip(RoundedCornerShape(4.dp)).background(Palette.Surface2)
                                    .then(if (isSelected) Modifier.border(3.dp, Palette.Accent, RoundedCornerShape(4.dp)) else Modifier)
                                    .combinedClickable(
                                        onClick = {
                                            if (selected.isEmpty()) viewing = i
                                            else if (isSelected) selected.remove(item.uri) else selected.add(item.uri)
                                        },
                                        onLongClick = { if (!isSelected) selected.add(item.uri) },
                                    ),
                            ) {
                                TrashThumb(item, Modifier.fillMaxSize())
                                if (item.video) Text("▶", fontSize = 20.sp, color = Color.White.copy(alpha = 0.9f), modifier = Modifier.align(Alignment.Center))
                                PhoneTrash.daysLeft(item)?.let { d ->
                                    Text("${d} j", fontSize = 10.sp, color = Color.White, modifier = Modifier.align(Alignment.BottomStart)
                                        .padding(3.dp).clip(RoundedCornerShape(3.dp)).background(Color.Black.copy(alpha = 0.55f)).padding(horizontal = 4.dp))
                                }
                                if (item.uri in linked) Text("✓", fontSize = 14.sp, color = TrashGood, modifier = Modifier.align(Alignment.TopEnd)
                                    .padding(3.dp).clip(RoundedCornerShape(3.dp)).background(Color.Black.copy(alpha = 0.55f)).padding(horizontal = 4.dp))
                                if (isSelected) Text("●", color = Palette.Accent, modifier = Modifier.align(Alignment.TopStart).padding(4.dp))
                            }
                        }
                    }
                }
            }
            // The bar of actions: on the selection, or a hint when nothing is selected.
            Column(Modifier.fillMaxWidth().background(Palette.Surface1).padding(horizontal = 10.dp, vertical = 8.dp)) {
                val chosen = list.filter { it.uri in selected }
                if (chosen.isEmpty()) Row(verticalAlignment = Alignment.CenterVertically) {
                    Text(
                        if (list.isEmpty()) "Android vide sa corbeille tout seul, en général 30 jours après la suppression."
                        else "${list.size} élément(s) · ${size(list.sumOf { it.size })}. Touche pour voir en grand, appui long pour en choisir plusieurs.",
                        fontSize = 11.sp, color = Palette.TextFaint, modifier = Modifier.weight(1f),
                    )
                    if (list.isNotEmpty()) TextButton(onClick = { askDelete = list }, enabled = !busy) {
                        Text(if (busy) "Suppression…" else "Vider la corbeille", fontSize = 13.sp, color = TrashWarn)
                    }
                } else {
                    TrashActions(
                        busy = busy, allLinked = chosen.all { it.uri in linked }, linkedLabel = "✓ Reliées aux Archives",
                        onRestore = { restore(chosen) }, onLink = { link(chosen) }, onDelete = { askDelete = chosen },
                    )
                }
            }
        }
    }
    // Over the grid: the item opened full screen, then the « cannot be undone » question (over either).
    viewing?.let { start ->
        if (list.isNotEmpty()) TrashViewer(
            list, start.coerceIn(0, list.size - 1), linked, busy,
            onRestore = { restore(listOf(it)) }, onLink = { link(listOf(it)) }, onDelete = { askDelete = listOf(it) },
            onClose = { viewing = null },
        )
    }
    askDelete?.let { gone ->
        AlertDialog(
            onDismissRequest = { askDelete = null },
            title = { Text("Supprimer définitivement") },
            text = {
                Text(
                    (if (gone.size == 1) "« ${gone[0].name} » sera effacé du téléphone." else "${gone.size} éléments (${size(gone.sumOf { it.size })}) seront effacés du téléphone.") +
                        " Ce ne sera pas annulable." + if (gone.any { it.file == null } && !PhoneTrash.allFiles) " Android demande ensuite de confirmer." else "",
                )
            },
            confirmButton = { TextButton(onClick = { askDelete = null; deleteForGood(gone) }) { Text("Supprimer", color = TrashWarn) } },
            dismissButton = { TextButton(onClick = { askDelete = null }) { Text("Annuler") } },
        )
    }
}

@Composable
private fun Message(text: String) = Text(text, color = Palette.TextMuted, modifier = Modifier.padding(16.dp))

@Composable
private fun TrashActions(busy: Boolean, allLinked: Boolean, linkedLabel: String, onRestore: () -> Unit, onLink: () -> Unit, onDelete: () -> Unit) {
    Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(6.dp), verticalAlignment = Alignment.CenterVertically) {
        OutlinedButton(onClick = onRestore, enabled = !busy, contentPadding = PaddingValues(horizontal = 10.dp)) { Text("Restaurer", fontSize = 13.sp) }
        if (allLinked) Text(linkedLabel, fontSize = 12.sp, color = TrashGood, modifier = Modifier.weight(1f), textAlign = TextAlign.Center)
        else Button(onClick = onLink, enabled = !busy, contentPadding = PaddingValues(horizontal = 10.dp), modifier = Modifier.weight(1f)) {
            Text(if (busy) "Copie…" else "Relier aux Archives", fontSize = 13.sp, maxLines = 1)
        }
        TextButton(onClick = onDelete, enabled = !busy, contentPadding = PaddingValues(horizontal = 6.dp)) { Text("Supprimer", fontSize = 13.sp, color = TrashWarn) }
    }
}

@Composable
private fun TrashThumb(item: TrashItem, modifier: Modifier) {
    val context = LocalContext.current
    var thumb by remember(item.uri) { mutableStateOf<ImageBitmap?>(null) }
    LaunchedEffect(item.uri) { thumb = withContext(Dispatchers.IO) { PhoneTrash.thumbnail(context, item) }?.asImageBitmap() }
    thumb?.let { Image(it, contentDescription = item.name, contentScale = ContentScale.Crop, modifier = modifier) }
        ?: Box(modifier, contentAlignment = Alignment.Center) { Text(item.name, fontSize = 10.sp, color = Palette.TextFaint, maxLines = 3, overflow = TextOverflow.Ellipsis, modifier = Modifier.padding(4.dp)) }
}

// An item opened full screen: pictures large and zoomable (pinch, double tap), videos with the player, a swipe to
// the next one (not while zoomed), and in the bars what it is, when Android removes it, and the three actions.
@Composable
private fun TrashViewer(
    items: List<TrashItem>, start: Int, linked: List<Uri>, busy: Boolean,
    onRestore: (TrashItem) -> Unit, onLink: (TrashItem) -> Unit, onDelete: (TrashItem) -> Unit, onClose: () -> Unit,
) {
    val context = LocalContext.current
    val pager = rememberPagerState(initialPage = start) { items.size }
    var zoomed by remember { mutableStateOf(false) }

    Dialog(onDismissRequest = onClose, properties = DialogProperties(usePlatformDefaultWidth = false)) {
        Column(Modifier.fillMaxSize().background(Palette.AppBg)) {
            val f = items[pager.currentPage.coerceIn(0, items.size - 1)]
            Row(Modifier.fillMaxWidth().padding(horizontal = 4.dp), verticalAlignment = Alignment.CenterVertically) {
                TextButton(onClick = onClose) { Text("‹ Retour") }
                Column(Modifier.weight(1f), horizontalAlignment = Alignment.CenterHorizontally) {
                    Text(f.name, fontWeight = FontWeight.Bold, fontSize = 14.sp, maxLines = 1, overflow = TextOverflow.Ellipsis)
                    Text("${pager.currentPage + 1} / ${items.size} · ${size(f.size)}", fontSize = 11.sp, color = Palette.TextFaint)
                }
                Spacer(Modifier.width(72.dp))
            }
            HorizontalPager(state = pager, modifier = Modifier.fillMaxWidth().weight(1f), userScrollEnabled = !zoomed, key = { items[it].uri.toString() }) { page ->
                val p = items[page]
                val current = page == pager.currentPage
                if (p.video) VideoPage(VideoSource.Content(p.uri), active = current, modifier = Modifier.fillMaxSize())
                else {
                    val zoom = rememberPageZoomState(current) { zoomed = it }
                    var image by remember(p.uri) { mutableStateOf<ImageBitmap?>(null) }
                    var missing by remember(p.uri) { mutableStateOf(false) }
                    LaunchedEffect(p.uri) {
                        image = withContext(Dispatchers.IO) { PhoneTrash.decode(context, p.uri, 2560) }?.asImageBitmap()
                        missing = image == null
                    }
                    ZoomableBitmap(image, zoom, Modifier.fillMaxSize(), contentDescription = p.name) {
                        Box(Modifier.fillMaxSize(), contentAlignment = Alignment.Center) {
                            Text(if (missing) "Impossible de lire cette image" else "Chargement…", fontSize = 12.sp, color = Palette.TextFaint)
                        }
                    }
                }
            }
            Column(Modifier.fillMaxWidth().background(Palette.Surface1).padding(horizontal = 10.dp, vertical = 8.dp)) {
                Text(PhoneTrash.expiryText(f), fontSize = 12.sp, color = if ((PhoneTrash.daysLeft(f) ?: 99) <= 3) TrashWarn else Palette.TextMuted)
                if (f.folder.isNotEmpty()) Text("Était dans ${f.folder.trimEnd('/')}", fontSize = 11.sp, color = Palette.TextFaint, maxLines = 1, overflow = TextOverflow.Ellipsis)
                TrashActions(
                    busy = busy, allLinked = f.uri in linked, linkedLabel = "✓ Reliée aux Archives › $RecoveredAlbum",
                    onRestore = { onRestore(f) }, onLink = { onLink(f) }, onDelete = { onDelete(f) },
                )
            }
        }
    }
}
