package com.akashicrecords.sync

import android.content.Context
import android.content.SharedPreferences
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.net.Uri
import android.widget.Toast
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.data.Recipe
import com.akashicrecords.journaux.NEW_RECIPE_TITLE
import com.akashicrecords.journaux.nowIso
import com.akashicrecords.ladder.LadderJobs
import com.akashicrecords.media.MediaFiles
import com.akashicrecords.slot.Base64Text
import com.akashicrecords.slot.CacheClient
import com.akashicrecords.slot.ComputeBox
import com.akashicrecords.slot.ProfileSlot
import com.akashicrecords.slot.SlotPrefs
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import org.json.JSONArray
import org.json.JSONObject
import java.io.ByteArrayOutputStream
import java.security.GeneralSecurityException
import kotlin.math.sqrt

/**
 * « Captures » (recipes, words): screenshots read by Qwen3-VL on the PC. They go locked for the PC in the compute box
 * (a "read" job, [ComputeBox]); the PC reads them (its ScreenshotReader) and leaves the text — and for a recipe its
 * title, ingredients, steps and notes — locked with this request's one-time key.
 *
 * Nothing waits on screen: once sent, a request is written down with its key (the app's private preferences, or the
 * slot's own store in a profile slot) and followed for the whole process; after a restart [resume] takes it up again.
 * A recipe is added by itself when it arrives, to check then; words wait for « Voir » in Mots → Importer.
 * [items] is what the screens show ([ScreenshotReadingsBar]).
 */
object ScreenshotJobs {
    const val RECIPE = "recipe"
    const val WORDS = "words"
    const val MAX_PICTURES = 8

    /** Same limit as the PC (ScreenshotReading.MaxPixels): reduced here already, less to send. */
    private const val MAX_PIXELS = 1_500_000
    private const val POLL_MS = 4_000L
    private const val OFFER_EVERY_MS = 30_000L
    private const val GIVE_UP_MS = 24 * 3_600_000L
    private const val PREF_KEY = "ScreenshotReadings"

    enum class State { SENDING, READING, DONE, FAILED }

    /** One request. [text]: the words read (words, done) or why it failed; [recipeId], [title]: the recipe added. */
    data class Item(
        val id: String, val what: String, val pictures: Int, val state: State, val startedAt: Long, val category: String = "",
        val text: String = "", val recipeId: Int? = null, val title: String = "", internal val key: String = "",
    )

    private class Failure(message: String) : Exception(message)

    /** The requests of this data root, oldest first. */
    var items by mutableStateOf<List<Item>>(emptyList())
        private set

    /** Where the PC stands, for the requests being read. */
    var pcStatus by mutableStateOf("")
        private set

    /** Goes up each time a recipe was added: the lists load again. */
    var recipesAdded by mutableStateOf(0)
        private set

    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main)
    private val sending = HashMap<String, Job>()
    private var follower: Job? = null
    private var loaded = false

    /** At the start of the app, once its data root is chosen: the requests left from last time are followed again. */
    fun resume(context: Context) {
        load(context)
        follow(context.applicationContext)
    }

    /** Sends the pictures and returns at once; the rest shows in [items]. */
    fun start(context: Context, what: String, uris: List<Uri>, category: String = "") {
        if (uris.isEmpty()) return
        val app = context.applicationContext
        load(app)
        val item = Item(ComputeBox.newJobName(), what, uris.size, State.SENDING, System.currentTimeMillis(), category)
        items = items + item
        sending[item.id] = scope.launch {
            try {
                val key = withContext(Dispatchers.IO) { send(app, item, uris) }
                replace(app, item.copy(state = State.READING, key = key))
                follow(app)
            } catch (e: Failure) {
                replace(app, item.copy(state = State.FAILED, text = e.message.orEmpty()))
            } catch (e: HubException) {
                replace(app, item.copy(state = State.FAILED, text = "Les captures n'ont pas pu être envoyées (serveur injoignable ?)."))
            } catch (e: java.io.IOException) {
                replace(app, item.copy(state = State.FAILED, text = "Les captures n'ont pas pu être envoyées (serveur injoignable ?)."))
            } catch (e: SecurityException) {
                replace(app, item.copy(state = State.FAILED, text = "Une capture n'a pas pu être ouverte."))
            } finally {
                sending.remove(item.id)
            }
        }
    }

    /** Takes a request off the list; one still on its way is withdrawn from the box too. */
    fun remove(context: Context, id: String) {
        val app = context.applicationContext
        val item = items.firstOrNull { it.id == id } ?: return
        val upload = sending[id]
        upload?.cancel()
        items = items.filter { it.id != id }
        save(app)
        if (item.state == State.SENDING || item.state == State.READING) scope.launch(Dispatchers.IO) {
            upload?.join() // an upload under way ends first, else it would land after its removal
            val box = ComputeBox.client(app) ?: return@launch
            runCatching { box.delete(id) }
            runCatching { box.delete(ComputeBox.resultName(id)) }
        }
    }

    // ------------------------------------------------------------------ sending

    /** Leaves the job in the box; returns its one-time key (Base64). */
    private fun send(context: Context, item: Item, uris: List<Uri>): String {
        if (uris.size > MAX_PICTURES) throw Failure("$MAX_PICTURES captures au plus.")
        val box = ComputeBox.client(context) ?: throw Failure("Ce téléphone n'est pas relié au serveur (Réglages → Synchronisation).")
        val offer = ComputeBox.readOffer(box) ?: throw Failure("Le PC ne s'est pas encore annoncé : lance Akashic sur le PC.")
        if (!offer.read) throw Failure("Le PC ne lit pas encore les captures : mets Akashic à jour sur le PC.")
        val pictures = uris.map { prepare(context, it) }
        val data = ByteArray(pictures.sumOf { it.size })
        var at = 0
        for (p in pictures) { p.copyInto(data, at); at += p.size }
        val request = JSONObject().put("kind", "read").put("what", item.what).put("sizes", JSONArray(pictures.map { it.size }))
        pictures.forEach { it.fill(0) }
        val plain = ComputeBox.pack(request, data)
        data.fill(0)
        val (bytes, key) = try { ComputeBox.sealJob(offer.publicKey, item.id, plain) } finally { plain.fill(0) }
        try {
            box.put(item.id, bytes, ComputeBox.JOB_LABEL)
            return Base64Text.encode(key)
        } finally {
            key.fill(0)
        }
    }

    // A picture as JPEG, reduced to MAX_PIXELS.
    private fun prepare(context: Context, uri: Uri): ByteArray {
        val bytes = context.contentResolver.openInputStream(uri)?.use { it.readBytes() } ?: throw Failure("Une capture n'a pas pu être ouverte.")
        val bitmap = BitmapFactory.decodeByteArray(bytes, 0, bytes.size) ?: throw Failure("Une capture est illisible.")
        val pixels = bitmap.width.toDouble() * bitmap.height
        val scaled = if (pixels <= MAX_PIXELS) bitmap else {
            val f = sqrt(MAX_PIXELS / pixels)
            Bitmap.createScaledBitmap(bitmap, (bitmap.width * f).toInt().coerceAtLeast(1), (bitmap.height * f).toInt().coerceAtLeast(1), true)
        }
        return ByteArrayOutputStream().use { out ->
            scaled.compress(Bitmap.CompressFormat.JPEG, 92, out)
            if (scaled !== bitmap) scaled.recycle()
            bitmap.recycle()
            out.toByteArray()
        }
    }

    // ------------------------------------------------------------------ following

    private fun follow(app: Context) {
        if (follower?.isActive == true) return
        follower = scope.launch {
            var offerAt = 0L
            while (items.any { it.state == State.READING }) {
                val box = ComputeBox.client(app)
                if (box == null) pcStatus = "téléphone non relié au serveur"
                else {
                    if (System.currentTimeMillis() - offerAt > OFFER_EVERY_MS) {
                        offerAt = System.currentTimeMillis()
                        pcStatus = withContext(Dispatchers.IO) { describePc(box) }
                    }
                    for (item in items.filter { it.state == State.READING }) check(app, box, item)
                }
                delay(POLL_MS)
            }
        }
    }

    private fun describePc(box: CacheClient): String {
        val offer = try { ComputeBox.readOffer(box) } catch (e: Exception) { return "serveur injoignable, nouvel essai…" }
        return when {
            offer == null || LadderJobs.awayMinutes(offer.at, System.currentTimeMillis()) != null -> "attend le PC (éteint ou Akashic fermé)"
            !offer.edits -> "attend le PC (ComfyUI pas prêt)"
            else -> "lecture sur le PC"
        }
    }

    private suspend fun check(app: Context, box: CacheClient, item: Item) {
        val resultName = ComputeBox.resultName(item.id)
        val sealed = withContext(Dispatchers.IO) { runCatching { box.get(resultName) }.getOrNull() }
        if (items.none { it.id == item.id }) return // withdrawn meanwhile
        if (sealed == null) {
            if (System.currentTimeMillis() - item.startedAt > GIVE_UP_MS) {
                withContext(Dispatchers.IO) { runCatching { box.delete(item.id) } }
                replace(app, item.copy(state = State.FAILED, text = "Pas de réponse du PC en 24 heures.", key = ""))
            }
            return
        }
        val done = try {
            val (head, photo) = open(item, sealed)
            finish(app, item, head, photo)
        } catch (e: Failure) {
            item.copy(state = State.FAILED, text = e.message.orEmpty(), key = "")
        }
        replace(app, done)
        if (done.recipeId != null) recipesAdded++
        // Only over the default data: a profile slot says nothing outside its own screens.
        if (!ProfileSlot.active) Toast.makeText(app, when {
            done.state == State.FAILED -> "Captures : la lecture a échoué."
            done.what == RECIPE -> "Recette ajoutée : ${done.title}"
            else -> "Mots lus : à vérifier dans Mots → Importer."
        }, Toast.LENGTH_LONG).show()
        withContext(Dispatchers.IO) { runCatching { box.delete(resultName) } }
    }

    // The answer and, for a recipe, the photograph of the dish the PC cut out of the screenshots (JPEG; empty: none).
    private fun open(item: Item, sealed: ByteArray): Pair<JSONObject, ByteArray> {
        val key = Base64Text.decode(item.key)
        val plain = try { ComputeBox.openResult(key, item.id, sealed) } finally { key.fill(0) } ?: throw Failure("Réponse du PC illisible.")
        val (head, photo) = try { ComputeBox.unpack(plain) } catch (e: GeneralSecurityException) { throw Failure("Réponse du PC illisible.") } finally { plain.fill(0) }
        if (!head.isNull("error")) throw Failure("Le PC n'a pas pu lire les captures : " + head.optString("error"))
        return head to photo
    }

    private suspend fun finish(app: Context, item: Item, head: JSONObject, photo: ByteArray): Item {
        if (item.what != RECIPE) {
            val text = head.optString("text")
            if (text.isBlank()) throw Failure("Aucun mot trouvé sur ces captures.")
            return item.copy(state = State.DONE, text = text, key = "")
        }
        val ingredients = head.optString("ingredients")
        val instructions = head.optString("instructions")
        if (ingredients.isBlank() && instructions.isBlank()) throw Failure("Aucune recette trouvée sur ces captures.")
        val title = head.optString("title").ifBlank { NEW_RECIPE_TITLE }
        val id = withContext(Dispatchers.IO) {
            // The recipe comes without its cover rather than not at all when the picture cannot be written.
            val cover = if (photo.isEmpty()) null else runCatching {
                ("media\\recipes\\" + java.util.UUID.randomUUID().toString().replace("-", "") + ".jpg").also { rel -> MediaFiles.store(app, rel) { it.write(photo) } }
            }.getOrNull()
            AkashicDatabase.get(app).recipeDao().add(
                Recipe(
                    Title = title, Category = item.category, Ingredients = ingredients, Instructions = instructions,
                    Notes = head.optString("notes"), Tags = "", CoverImagePath = cover, CreatedAt = nowIso(),
                ),
            ).toInt()
        }
        return item.copy(state = State.DONE, recipeId = id, title = title, key = "")
    }

    // ------------------------------------------------------------------ kept

    private fun prefs(context: Context): SharedPreferences =
        if (ProfileSlot.active) SlotPrefs.get(context) else context.applicationContext.getSharedPreferences("screenshots", Context.MODE_PRIVATE)

    private fun replace(app: Context, item: Item) {
        if (items.none { it.id == item.id }) return
        items = items.map { if (it.id == item.id) item else it }
        save(app)
    }

    // A request still being sent is not kept: its pictures are only in memory.
    private fun save(app: Context) = prefs(app).edit().putString(PREF_KEY, encode(items)).apply()

    private fun load(context: Context) {
        if (loaded) return
        loaded = true
        items = decode(prefs(context).getString(PREF_KEY, null)) + items
    }

    internal fun encode(items: List<Item>): String = JSONArray(items.filter { it.state != State.SENDING }.map {
        JSONObject().put("id", it.id).put("what", it.what).put("pictures", it.pictures).put("state", it.state.name).put("at", it.startedAt)
            .put("category", it.category).put("text", it.text).put("recipe", it.recipeId ?: 0).put("title", it.title).put("key", it.key)
    }).toString()

    internal fun decode(json: String?): List<Item> = try {
        val a = JSONArray(json ?: "[]")
        (0 until a.length()).map { a.getJSONObject(it) }.map {
            Item(it.getString("id"), it.getString("what"), it.optInt("pictures"), State.valueOf(it.getString("state")), it.optLong("at"),
                it.optString("category"), it.optString("text"), it.optInt("recipe").takeIf { r -> r > 0 }, it.optString("title"), it.optString("key"))
        }
    } catch (e: org.json.JSONException) {
        emptyList()
    } catch (e: IllegalArgumentException) {
        emptyList()
    }
}

/**
 * In the layout of a screen (never over its content): one line per request of [what] — where it stands with « Annuler »,
 * then « Voir » ([onSee]) and « OK » once it arrived, or why it failed. Nothing when there is none.
 */
@Composable
fun ScreenshotReadingsBar(what: String, context: Context, bar: Color, ink: Color, accent: Color, modifier: Modifier = Modifier, onSee: (ScreenshotJobs.Item) -> Unit) {
    val shown = ScreenshotJobs.items.filter { it.what == what }
    if (shown.isEmpty()) return
    Column(modifier.fillMaxWidth()) {
        shown.forEach { item ->
            val shots = if (item.pictures > 1) "${item.pictures} captures" else "1 capture"
            Row(Modifier.fillMaxWidth().background(bar).heightIn(min = 48.dp).padding(start = 16.dp, end = 4.dp), verticalAlignment = Alignment.CenterVertically) {
                Text(
                    when (item.state) {
                        ScreenshotJobs.State.SENDING -> "$shots : envoi…"
                        ScreenshotJobs.State.READING -> "$shots : ${ScreenshotJobs.pcStatus.ifEmpty { "lecture sur le PC" }}. Tu peux faire autre chose."
                        ScreenshotJobs.State.DONE -> if (item.what == ScreenshotJobs.RECIPE) "« ${item.title} » ajoutée, à vérifier." else "Mots lus, à vérifier."
                        ScreenshotJobs.State.FAILED -> item.text
                    },
                    fontSize = 14.sp, color = ink, maxLines = 4, overflow = TextOverflow.Ellipsis, modifier = Modifier.weight(1f).padding(vertical = 6.dp),
                )
                if (item.state == ScreenshotJobs.State.DONE) TextButton(onClick = { onSee(item) }, modifier = Modifier.heightIn(min = 48.dp)) {
                    Text("Voir", fontSize = 14.sp, color = accent, fontWeight = FontWeight.Bold)
                }
                val waiting = item.state == ScreenshotJobs.State.SENDING || item.state == ScreenshotJobs.State.READING
                TextButton(onClick = { ScreenshotJobs.remove(context, item.id) }, modifier = Modifier.heightIn(min = 48.dp)) {
                    Text(if (waiting) "Annuler" else "OK", fontSize = 14.sp, color = accent)
                }
            }
        }
    }
}
