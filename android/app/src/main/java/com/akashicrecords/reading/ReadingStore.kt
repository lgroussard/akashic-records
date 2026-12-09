package com.akashicrecords.reading

import android.content.Context
import android.net.Uri
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.data.Artwork
import com.akashicrecords.data.Book
import com.akashicrecords.data.BookHighlight
import com.akashicrecords.data.Observation
import com.akashicrecords.data.Reference
import com.akashicrecords.data.deleteObservation
import com.akashicrecords.journaux.nowIso
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import java.io.File
import java.util.UUID
import com.akashicrecords.media.MediaFiles
import com.akashicrecords.slot.DataFiles
import com.akashicrecords.slot.ProfileSlot

// Books on the phone: <filesDir>/books/<uuid>.epub, covers in <filesDir>/books/covers/. Paths are stored relative to
// filesDir with backslashes, like the media paths (MediaFiles.resolve reads both).
object ReadingStore {
    private fun booksDir(context: Context) = File(context.filesDir, "books").apply { mkdirs() }

    fun fileOf(context: Context, book: Book): File =
        if (ProfileSlot.active) ProfileSlot.file(context, book.FilePath) else File(context.filesDir, book.FilePath.replace('\\', '/'))

    /** The book's file as the readers open it (ZipFile, PdfRenderer): in a profile slot, its decrypted copy in memory. */
    fun readable(context: Context, book: Book): File = DataFiles.readable(fileOf(context, book))

    // What the place a book came from knows about it, used when the file itself says nothing useful (no title, an
    // identifier as title, no cover — typical of Internet Archive conversions and of PDFs/CBZs).
    data class Hints(val title: String? = null, val author: String? = null, val coverUrl: String? = null)

    // Where a book arrives before it is recognised: a .tmp in books/; in a profile slot, a file in memory.
    private fun incoming(context: Context): File =
        if (ProfileSlot.active) DataFiles.scratch() else File(booksDir(context), UUID.randomUUID().toString().replace("-", "") + ".tmp")

    private fun discard(file: File) {
        if (DataFiles.isScratch(file)) DataFiles.release(file) else file.delete()
    }

    // Copies the picked file in (epub, PDF or CBZ), then as importFile. Its display name is the fallback title.
    suspend fun import(context: Context, db: AkashicDatabase, source: Uri): Book = withContext(Dispatchers.IO) {
        val file = incoming(context)
        try {
            context.contentResolver.openInputStream(source)!!.use { input -> file.outputStream().use { input.copyTo(it) } }
        } catch (e: Exception) {
            if (DataFiles.isScratch(file)) discard(file)
            throw e
        }
        val shown = context.contentResolver.query(source, arrayOf(android.provider.OpenableColumns.DISPLAY_NAME), null, null, null)
            ?.use { c -> if (c.moveToFirst()) c.getString(0) else null }
        importFile(context, db, file, Hints(title = shown?.substringBeforeLast('.')))
    }

    // Downloads a book from the catalogue (or a direct link) straight into the shelf.
    suspend fun download(context: Context, db: AkashicDatabase, hints: Hints, fetch: (File) -> Unit): Book = withContext(Dispatchers.IO) {
        val file = incoming(context)
        try {
            fetch(file)
        } catch (e: Exception) {
            discard(file)
            throw e
        }
        importFile(context, db, file, hints)
    }

    // A title that is really a file name or an archive identifier ("lesmiserables0001hugo", a random id).
    private fun looksLikeId(title: String, name: String) =
        title.isBlank() || title == name || (' ' !in title.trim() && title.length > 12 && title.any { it.isDigit() })

    // [tmp] (a .tmp in books/) is recognised from its content, renamed with its extension, its cover extracted
    // (epub cover, or the first page of a PDF/CBZ, else the catalogue's), then the row is added.
    // In a profile slot [tmp] is in memory: read from there, then stored encrypted under the book's keyed name.
    private suspend fun importFile(context: Context, db: AkashicDatabase, tmp: File, hints: Hints): Book =
        try {
            importChecked(context, db, tmp, hints)
        } finally {
            if (DataFiles.isScratch(tmp)) DataFiles.release(tmp)
        }

    private suspend fun importChecked(context: Context, db: AkashicDatabase, tmp: File, hints: Hints): Book {
        val slot = ProfileSlot.active
        val format = BookFormat.sniff(tmp) ?: run {
            tmp.delete()
            throw IllegalArgumentException("Ce fichier n'est ni un epub, ni un PDF, ni une BD (CBZ).")
        }
        val name = if (slot) UUID.randomUUID().toString().replace("-", "") else tmp.nameWithoutExtension
        val file = if (slot) tmp else File(tmp.parentFile, "$name." + format.name.lowercase()).also { tmp.renameTo(it) }
        val coversDir = if (slot) File("") else File(booksDir(context), "covers").apply { mkdirs() }
        // A cover file "books\covers\<file>": written in books/covers/, or stored keyed in a slot.
        fun writeCover(fileName: String, write: (java.io.OutputStream) -> Unit): String {
            val relative = "books\\covers\\$fileName"
            if (slot) {
                DataFiles.create(requireNotNull(MediaFiles.resolve(context, relative))).use(write)
                ProfileSlot.register(context, relative)
            } else {
                File(coversDir, fileName).outputStream().use(write)
            }
            return relative
        }
        var title: String
        var author: String
        var cover: String? = null

        if (format == BookFormat.EPUB) {
            val epub = try {
                Epub.open(file)
            } catch (e: Exception) {
                file.delete()
                throw IllegalArgumentException(e.message ?: "Ce fichier n'est pas un epub lisible.")
            }
            title = epub.title
            author = epub.author
            cover = epub.coverPath?.let { path ->
                epub.read(path)?.let { bytes ->
                    // From the content, not the name: Wikisource covers have no extension ("….djvu.org_utm_…").
                    val ext = when {
                        bytes.size > 3 && bytes[0] == 0x89.toByte() && bytes[1] == 'P'.code.toByte() -> "png"
                        bytes.size > 3 && bytes[0] == 'G'.code.toByte() && bytes[1] == 'I'.code.toByte() -> "gif"
                        bytes.size > 11 && bytes[8] == 'W'.code.toByte() && bytes[9] == 'E'.code.toByte() -> "webp"
                        else -> "jpg"
                    }
                    writeCover("$name.$ext") { it.write(bytes) }
                }
            }
        } else {
            val doc = try {
                PageDoc.open(file, format)
            } catch (e: Exception) {
                file.delete()
                throw IllegalArgumentException("Ce fichier ne s'ouvre pas : ${e.message}")
            }
            try {
                if (doc.pageCount == 0) throw IllegalArgumentException("Ce fichier ne contient aucune page.")
                cover = doc.render(0, 400)?.let { bmp ->
                    writeCover("$name.jpg") { bmp.compress(android.graphics.Bitmap.CompressFormat.JPEG, 85, it) }
                }
            } catch (e: Exception) {
                file.delete()
                throw e
            } finally {
                doc.close()
            }
            title = ""
            author = ""
        }

        if (looksLikeId(title, name)) title = hints.title?.takeIf { it.isNotBlank() } ?: title.ifBlank { "Sans titre" }
        if (author.isBlank()) author = hints.author.orEmpty()
        if (cover == null) cover = hints.coverUrl?.let { url ->
            fetchBytes(url)?.let { bytes ->
                writeCover("$name.jpg") { it.write(bytes) }
            }
        }

        val stored = "books\\$name." + format.name.lowercase()
        if (slot) {
            file.inputStream().use { DataFiles.copyIn(it, requireNotNull(MediaFiles.resolve(context, stored)), file.length()) }
            ProfileSlot.register(context, stored)
        }
        val book = Book(
            Title = title, Author = author, FilePath = if (slot) stored else "books\\${file.name}", CoverPath = cover,
            AddedAt = nowIso(), LastReadAt = null, Locator = null, Progress = 0.0, ArtworkId = null,
        )
        return book.copy(Id = db.bookDao().add(book).toInt())
    }

    // Small download (a cover), following redirects; null on any failure.
    private fun fetchBytes(start: String): ByteArray? = runCatching {
        var url = start
        repeat(5) {
            val c = java.net.URL(url).openConnection() as java.net.HttpURLConnection
            c.instanceFollowRedirects = false
            c.connectTimeout = 10_000
            c.readTimeout = 20_000
            try {
                val code = c.responseCode
                if (code in 300..399) { url = Catalog.absolute(url, c.getHeaderField("Location") ?: return null); return@repeat }
                return if (code in 200..299) c.inputStream.use { it.readBytes() } else null
            } finally {
                c.disconnect()
            }
        }
        null
    }.getOrNull()

    // Where reading stopped. Overall progress: given by the epub (chapters weighted by their length), else
    // chapters (or pages) done + share of the current one.
    suspend fun savePosition(db: AkashicDatabase, bookId: Int, chapter: Int, progression: Double, chapterCount: Int, overallRead: Double? = null) {
        val overall = overallRead?.coerceIn(0.0, 1.0)
            ?: if (chapterCount <= 0) 0.0 else ((chapter + progression.coerceIn(0.0, 1.0)) / chapterCount).coerceIn(0.0, 1.0)
        db.bookDao().setPosition(bookId, "$chapter:$progression", overall, nowIso())
    }

    fun parseLocator(locator: String?): Pair<Int, Double> {
        val parts = locator?.split(':') ?: return 0 to 0.0
        return (parts.getOrNull(0)?.toIntOrNull() ?: 0) to (parts.getOrNull(1)?.toDoubleOrNull() ?: 0.0)
    }

    // The book and its highlights go; the observations they fed stay in the Collections fiche (they are notes of
    // their own by then), and so does the fiche.
    suspend fun delete(context: Context, db: AkashicDatabase, book: Book) = withContext(Dispatchers.IO) {
        db.bookHighlightDao().deleteForBook(book.Id)
        db.bookDao().deleteById(book.Id)
        ReaderPrefs.forget(context, book.Id) // its bookmarks (the id may come back for another book)
        if (ProfileSlot.active) {
            MediaFiles.delete(context, book.FilePath)
            MediaFiles.delete(context, book.CoverPath)
            return@withContext
        }
        fileOf(context, book).delete()
        book.CoverPath?.let { File(context.filesDir, it.replace('\\', '/')).delete() }
        Unit
    }
}

// Lecture ↔ Collections: a book has a fiche in Collections → Livres (Artwork, Category 3) and each highlight is an
// observation of that fiche, which can be referenced by artistic projects (Reference), like any other observation.
object ReadingLinks {
    const val LIVRES = 3 // desktop ArtworkCategory.Livre
    private const val DEFAULT_TIER = 2 // B, the desktop's default for a new work

    // The book's fiche: the linked one if it still exists, else a Livres fiche with the same title, else a new one
    // (with the book cover). Stored on the book.
    suspend fun ensureArtwork(context: Context, db: AkashicDatabase, book: Book): Artwork = withContext(Dispatchers.IO) {
        val artworks = db.artworkDao().getAll()
        val found = book.ArtworkId?.let { id -> artworks.firstOrNull { it.Id == id } }
            ?: artworks.firstOrNull { it.Category == LIVRES && it.Title.trim().equals(book.Title.trim(), ignoreCase = true) }
        val artwork = found ?: run {
            val cover = book.CoverPath?.let { copyCover(context, it) }
            val a = Artwork(Title = book.Title, Category = LIVRES, Tier = DEFAULT_TIER, CreatedAt = nowIso(), CoverImagePath = cover, WatchPriority = 0)
            a.copy(Id = db.artworkDao().add(a).toInt())
        }
        if (book.ArtworkId != artwork.Id) db.bookDao().setArtwork(book.Id, artwork.Id)
        artwork
    }

    private fun copyCover(context: Context, relative: String): String? {
        if (ProfileSlot.active) {
            val src = MediaFiles.resolve(context, relative)?.takeIf { DataFiles.exists(it) } ?: return null
            val target = "media\\covers\\" + UUID.randomUUID().toString().replace("-", "") + "." + relative.substringAfterLast('.', "jpg")
            MediaFiles.store(context, target) { out -> MediaFiles.openRead(src).use { it.copyTo(out) } }
            return target
        }
        val src = File(context.filesDir, relative.replace('\\', '/')).takeIf { it.isFile } ?: return null
        val name = UUID.randomUUID().toString().replace("-", "") + "." + src.extension
        val dir = File(context.filesDir, "media/covers").apply { mkdirs() }
        src.copyTo(File(dir, name))
        return "media\\covers\\$name"
    }

    fun observationText(h: BookHighlight) = "« ${h.Text.trim()} »" + if (h.Note.isNotBlank()) "\n\n${h.Note.trim()}" else ""

    // New highlight: saved, then mirrored as an observation of the book's fiche.
    suspend fun addHighlight(context: Context, db: AkashicDatabase, book: Book, h: BookHighlight, subject: String): BookHighlight =
        withContext(Dispatchers.IO) {
            val artwork = ensureArtwork(context, db, book)
            val draft = h.copy(Id = db.bookHighlightDao().add(h).toInt())
            val obsId = db.observationDao().add(Observation.ofArtwork(artwork.Id, subject, observationText(draft), draft.CreatedAt)).toInt()
            draft.copy(ObservationId = obsId).also { db.bookHighlightDao().update(it) }
        }

    // Note edited: the observation follows.
    suspend fun updateHighlight(db: AkashicDatabase, h: BookHighlight) = withContext(Dispatchers.IO) {
        db.bookHighlightDao().update(h)
        val obsId = h.ObservationId ?: return@withContext
        db.observationDao().getById(obsId)?.let { db.observationDao().update(it.copy(Content = observationText(h))) }
    }

    // Removed from the book: its observation and what points at it (project references, canvas boxes) go too.
    suspend fun deleteHighlight(db: AkashicDatabase, h: BookHighlight) = withContext(Dispatchers.IO) {
        h.ObservationId?.let { obsId -> db.deleteObservation(obsId) }
        db.bookHighlightDao().deleteById(h.Id)
    }

    suspend fun projectsOf(db: AkashicDatabase, h: BookHighlight): Set<Int> = withContext(Dispatchers.IO) {
        h.ObservationId?.let { db.referenceDao().forObservation(it).map { r -> r.ProjectId }.toSet() }.orEmpty()
    }

    suspend fun setProject(db: AkashicDatabase, h: BookHighlight, projectId: Int, linked: Boolean) = withContext(Dispatchers.IO) {
        val obsId = h.ObservationId ?: return@withContext
        val existing = db.referenceDao().forObservation(obsId).filter { it.ProjectId == projectId }
        if (linked && existing.isEmpty()) db.referenceDao().add(Reference(ObservationId = obsId, ProjectId = projectId))
        if (!linked) existing.forEach { db.referenceDao().deleteById(it.Id) }
    }

    // After a PC import refilled Artwork/Observation with the PC's rows (other Ids): each book finds its fiche again
    // (or gets one) and each highlight its observation (or a new one), so nothing written on the phone is lost.
    // Project links of a recreated observation are not recoverable (the Reference rows came from the PC).
    suspend fun relinkAfterImport(context: Context, db: AkashicDatabase) = withContext(Dispatchers.IO) {
        val highlights = db.bookHighlightDao().getAll().groupBy { it.BookId }
        for (book in db.bookDao().getAll()) {
            val bookHighlights = highlights[book.Id].orEmpty()
            val stale = book.ArtworkId?.let { id -> db.artworkDao().getAll().none { it.Id == id && it.Category == LIVRES && it.Title.equals(book.Title, true) } } ?: false
            if (bookHighlights.isEmpty() && (book.ArtworkId == null || !stale)) continue
            val artwork = ensureArtwork(context, db, if (stale) book.copy(ArtworkId = null) else book)
            val observations = db.observationDao().forArtwork(artwork.Id)
            for (h in bookHighlights) {
                val text = observationText(h)
                val match = observations.firstOrNull { it.Id == h.ObservationId && it.Content == text } ?: observations.firstOrNull { it.Content == text }
                val obsId = match?.Id ?: db.observationDao().add(Observation.ofArtwork(artwork.Id, book.Title, text, h.CreatedAt)).toInt()
                if (obsId != h.ObservationId) db.bookHighlightDao().update(h.copy(ObservationId = obsId))
            }
        }
    }
}
