package com.akashicrecords.ladder

import android.content.Context
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import com.akashicrecords.data.LadderGame
import com.akashicrecords.journaux.nowIso
import com.akashicrecords.media.MediaFiles
import com.akashicrecords.slot.Base64Text
import com.akashicrecords.slot.CacheClient
import com.akashicrecords.slot.CacheKeys
import com.akashicrecords.slot.ComputeBox
import com.akashicrecords.slot.DataFiles
import com.akashicrecords.slot.ProfileSlot
import com.akashicrecords.slot.ProfileSlotKey
import com.akashicrecords.slot.SlotJobs
import com.akashicrecords.slot.SlotSync
import com.akashicrecords.sync.HubException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.launch
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.withContext
import org.json.JSONArray
import org.json.JSONObject
import java.io.ByteArrayOutputStream
import java.security.GeneralSecurityException
import java.security.SecureRandom

/**
 * What the current Ladder game needs, made by the PC for this phone (profile slot only): the phone has no image
 * engine, so each piece is a "blind" job of the compute box ([ComputeBox]), as the slot's AI edits are. Same order of
 * work as the PC's LadderWorker, one piece at a time: the 15 stages, a missing tool tier ("ask" jobs, read with
 * [LadderPrompts], one retry), the round's first picture ("generate"), the tools' icons ("generate", kept at 192 px),
 * then the next pictures up to two stages ahead ("edit" of the previous picture, engine "qwen", keep_colors).
 *
 * The one-time key of a job waits in the slot's own store, sealed like the slot's other requests (records below), so
 * only this slot can open its result; the result is filed in the slot (rows + slot files) and both are removed.
 * Pieces the PC (opened on the profile) or another device already made are skipped: before a job is sent the slot
 * syncs once, a job whose piece has arrived meanwhile is withdrawn, and a result that comes too late is dropped (the
 * rows' unique places keep one).
 * ```
 * record  name  = keyed("ladder\n" + id), label "ladder/" + id, bytes = UTF-8 of seal(UTF-8 JSON, aad = "ladder\n" + name)
 *         JSON  = {"id","game","game_at","what": "stages"|"tools"|"picture"|"icon","round","stage","tier","tool_id","tool",
 *                  "try","added_at","box_name","box_key"}
 * ```
 */
object LadderJobs {
    const val LABEL_PREFIX = "ladder/"
    private const val PAUSE_AFTER_ERROR_MS = 60_000L
    private const val JPEG_QUALITY = 92 // as the PC's ImageEditing.JpegQuality

    /** What is being made now ("" when nothing), and the last failure (null after a success), in plain French. */
    data class Status(val text: String = "", val error: String? = null)

    private val _status = MutableStateFlow(Status())
    val status: StateFlow<Status> = _status

    private val mutex = Mutex()
    private val random = SecureRandom()
    @Volatile private var pauseUntil = 0L

    private fun say(text: String, error: String? = null) {
        _status.value = Status(text, error)
    }

    private fun fail(message: String) {
        pauseUntil = System.currentTimeMillis() + PAUSE_AFTER_ERROR_MS
        say("", "La préparation s'est arrêtée : $message")
    }

    fun nameOf(keys: CacheKeys, id: String) = keys.keyed("ladder\n$id")

    fun seal(keys: CacheKeys, record: JSONObject): ByteArray {
        val plain = record.toString().toByteArray(Charsets.UTF_8)
        try {
            return keys.seal(plain, "ladder\n" + nameOf(keys, record.getString("id"))).toByteArray(Charsets.UTF_8)
        } finally {
            plain.fill(0)
        }
    }

    /** The record stored under [name], or null when it was not sealed with these keys under this name. */
    fun open(keys: CacheKeys, name: String, bytes: ByteArray): JSONObject? {
        val plain = try { keys.open(String(bytes, Charsets.UTF_8), "ladder\n$name") } catch (e: GeneralSecurityException) { return null }
        return try {
            JSONObject(String(plain, Charsets.UTF_8)).takeIf { nameOf(keys, it.optString("id")) == name }
        } catch (e: org.json.JSONException) {
            null
        } finally {
            plain.fill(0)
        }
    }

    /**
     * One pass: results the PC left are filed; with [queue] the next piece is sent when nothing is waiting (the game
     * screen asks for that; the slot's sync passes only collect). Never throws; does nothing while a pass runs.
     */
    suspend fun pass(context: Context, queue: Boolean) = withContext(Dispatchers.IO) {
        if (!ProfileSlot.active || !mutex.tryLock()) return@withContext
        try {
            // Never cut halfway by a screen closing (a record without its job, a result filed without its rows).
            withContext(NonCancellable) { step(context.applicationContext, queue) }
        } catch (e: HubException) {
            say("", "Serveur injoignable : la préparation reprendra plus tard.")
        } catch (e: Exception) {
            android.util.Log.e("LadderJobs", "pass failed", e)
            fail(e.message ?: e.javaClass.simpleName)
        } finally {
            mutex.unlock()
        }
    }

    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)

    /** A [pass] in the background (the game screen asks every few seconds; it reads the rows on its own clock). */
    fun kick(context: Context, queue: Boolean) {
        val app = context.applicationContext
        scope.launch { pass(app, queue) }
    }

    // ------------------------------------------------------------------ one pass

    private suspend fun step(context: Context, queue: Boolean) {
        val client = SlotSync.client()
        val box = ComputeBox.client(context)
        if (client == null || box == null) {
            say("", "Ce téléphone n'est pas relié au serveur : les images se préparent sur le PC (Réglages → Synchronisation).")
            return
        }
        val game = LadderStore.current(context) ?: run { say(""); return }

        var waiting: JSONObject? = null
        for (o in client.list()) {
            if (o.label?.startsWith(LABEL_PREFIX) != true) continue
            val record = client.get(o.name)?.let { open(client.keys, o.name, it) } ?: continue
            val wanted = record.optInt("game") == game.Id && record.optString("game_at") == game.CreatedAt && !done(context, game, record)
            val boxName = record.optString("box_name")
            val resultName = ComputeBox.resultName(boxName)
            val sealed = box.get(resultName)
            if (sealed == null) {
                if (wanted && !stale(record)) { waiting = record; continue }
                box.delete(boxName) // made elsewhere meanwhile, or an older game: withdrawn
                client.delete(o.name)
                continue
            }
            val key = Base64Text.decode(record.optString("box_key"))
            val plain = ComputeBox.openResult(key, boxName, sealed)
            key.fill(0)
            var again: JSONObject? = null
            try {
                if (plain == null) fail("résultat illisible.")
                else {
                    val (head, data) = try { ComputeBox.unpack(plain) } catch (e: GeneralSecurityException) { JSONObject().put("error", "résultat illisible.") to ByteArray(0) }
                    plain.fill(0)
                    try {
                        if (!head.isNull("error")) fail(head.optString("error"))
                        else if (wanted) again = file(context, game, record, head, data)
                    } finally {
                        data.fill(0)
                    }
                }
            } finally {
                box.delete(resultName)
                client.delete(o.name)
            }
            // An answer that could not be read: asked a second time, worded a little differently (as on the PC).
            if (again != null) {
                send(context, client, box, again) ?: return
                waiting = again
            }
        }
        if (waiting != null) {
            say(describe(waiting) + " : en préparation sur le PC…")
            return
        }
        if (!queue || System.currentTimeMillis() < pauseUntil) return

        // What comes next; the slot syncs once first, so that a piece the PC made meanwhile is not asked again.
        if (work(context, game) == null) { say(""); return }
        SlotSync.runOnce(context)
        val fresh = LadderStore.current(context)?.takeIf { it.Id == game.Id } ?: return
        val next = work(context, fresh) ?: run { say(""); return }
        send(context, client, box, next)
    }

    // A job left a day ago without an answer (lost with the box, or locked for a PC that is gone): withdrawn, asked anew.
    private fun stale(record: JSONObject): Boolean = runCatching {
        java.time.LocalDateTime.parse(record.optString("added_at").take(19)).isBefore(java.time.LocalDateTime.now().minusDays(1))
    }.getOrDefault(false)

    /** True when the piece [record] asks for is already there (made here, by the PC, or by another device). */
    private suspend fun done(context: Context, game: LadderGame, record: JSONObject): Boolean = when (record.optString("what")) {
        "stages" -> LadderStore.stages(context, game.Id).size >= LadderMath.STAGES
        "tools" -> LadderStore.tools(context, game.Id).any { it.Tier == record.optInt("tier") }
        "picture" -> LadderStore.shots(context, game.Id, record.optInt("round")).any { it.Stage == record.optInt("stage") }
        "icon" -> LadderStore.tools(context, game.Id).firstOrNull { it.Id == record.optInt("tool_id") }?.IconPath?.isNotEmpty() ?: true
        else -> true
    }

    private fun describe(record: JSONObject): String = when (record.optString("what")) {
        "stages" -> "Écriture des 15 étapes"
        "tools" -> if (record.optInt("tier") == 0) "Écriture des premiers outils" else "Écriture d'une nouvelle série d'outils"
        "picture" -> "Image ${record.optInt("stage")}"
        "icon" -> "Icône « ${record.optString("tool")} »"
        else -> "Préparation"
    }

    /** The next piece of work for [game], as a record (no box name yet), or null when nothing is needed now. */
    private suspend fun work(context: Context, game: LadderGame): JSONObject? {
        val state = LadderState.fromJson(game.State, LadderTime.now())
        fun record(what: String) = JSONObject()
            .put("id", ByteArray(16).also { random.nextBytes(it) }.let { ProfileSlotKey.hex(it, it.size) })
            .put("game", game.Id).put("game_at", game.CreatedAt).put("what", what).put("try", 0).put("added_at", nowIso())

        val stages = LadderStore.stages(context, game.Id)
        if (stages.size < LadderMath.STAGES) return record("stages").put("prompt", LadderPrompts.stagesQuestion(game.Subject))

        val tools = LadderStore.tools(context, game.Id)
        val tiers = LadderStore.toolCount(tools) / LadderMath.TIER_SIZE
        if (tiers < LadderMath.tiersWanted(state)) {
            val earlier = tools.sortedBy { it.index }.map { it.Name }
            return record("tools").put("tier", tiers)
                .put("prompt", LadderPrompts.toolsQuestion(game.ToolTheme, tiers, earlier, game.Currency.isEmpty()))
        }

        val shots = LadderStore.shots(context, game.Id, state.round)
        val ready = shots.map { it.Stage }.toSet()
        val next = LadderMath.nextPictureToMake(state, ready)
        // The profile's styles named in the subject go with every picture, those named in the tool theme with every
        // icon (as on the PC, LadderWorker.Named): their names are added to the sentence when the AI's text dropped them.
        val styles = runCatching { com.akashicrecords.data.AkashicDatabase.get(context.applicationContext).styleDao().getAll() }.getOrDefault(emptyList())
        fun named(prompt: String, source: String): String {
            val missing = com.akashicrecords.data.matchingStyles(source, styles)
                .filter { com.akashicrecords.data.matchingStyles(prompt, listOf(it)).isEmpty() }.map { it.Name.trim() }
            return if (missing.isEmpty()) prompt else prompt.trimEnd().trimEnd('.') + ". " + missing.joinToString(", ") + "."
        }
        fun picture(stage: Int): JSONObject? {
            val target = stages.firstOrNull { it.Position == stage } ?: return null
            val r = record("picture").put("round", state.round).put("stage", stage)
            return if (stage == 1) r.put("prompt", named(LadderPrompts.firstPicturePrompt(target.Picture), game.Subject))
            else r.put("prompt", named(LadderPrompts.editPrompt(target.Picture), game.Subject)).put("from", shots.first { it.Stage == stage - 1 }.ImagePath)
        }
        // The round's first picture comes first; then the icons (never held back by the pictures); then the others.
        if (next == 1) return picture(1)
        tools.firstOrNull { it.IconPath.isEmpty() }?.let { bare ->
            return record("icon").put("tool_id", bare.Id).put("tool", bare.Name)
                .put("prompt", named(LadderPrompts.iconPrompt(bare.Name, bare.Icon), game.ToolTheme))
        }
        return if (next > 0) picture(next) else null
    }

    /**
     * Locks [record]'s piece for the PC and leaves it in the box, the record (with the one-time key) first in the
     * slot's store. Returns the record, or null when it could not be sent (the status says why).
     */
    private suspend fun send(context: Context, client: CacheClient, box: CacheClient, record: JSONObject): JSONObject? {
        val offer = ComputeBox.readOffer(box)
        if (offer == null) {
            say("", "Le PC ne s'est pas encore annoncé : lance Akashic sur le PC (version à jour), les images s'y préparent.")
            return null
        }
        val what = record.getString("what")
        // Pictures and icons: the styles the sentence calls go with it (their box copies), the sentence rewritten.
        var styles = JSONArray()
        if (what == "icon" || what == "picture") {
            val (prompt, given) = SlotJobs.boxStyles(context, client, record.getString("prompt")) ?: run {
                say("", "Les styles du profil ne sont pas encore prêts pour le PC : ouvre le profil sur le PC, ils s'y préparent.")
                return null
            }
            if (given.length() > 0 && !offer.styles) { say("", "Le PC ne prend pas encore les styles : mets Akashic à jour sur le PC."); return null }
            record.put("prompt", prompt)
            styles = given
        }
        val request = JSONObject()
        var data = ByteArray(0)
        when (what) {
            "stages", "tools" -> {
                if (!offer.ask) { say("", "Le PC ne prépare pas encore ce jeu : mets Akashic à jour sur le PC."); return null }
                request.put("kind", "ask").put("prompt", record.getString("prompt")).put("max_length", LadderPrompts.ANSWER_LENGTH)
            }
            "icon" -> {
                if (!offer.generate) { say("", "Le PC ne prépare pas encore ce jeu : mets Akashic à jour sur le PC."); return null }
                request.put("kind", "generate").put("prompt", record.getString("prompt"))
                    .put("width", LadderPrompts.ICON_SIDE).put("height", LadderPrompts.ICON_SIDE).put("tries", 1).put("styles", styles)
            }
            "picture" -> if (record.optInt("stage") == 1) {
                if (!offer.generate) { say("", "Le PC ne prépare pas encore ce jeu : mets Akashic à jour sur le PC."); return null }
                request.put("kind", "generate").put("prompt", record.getString("prompt"))
                    .put("width", LadderPrompts.PICTURE_SIDE).put("height", LadderPrompts.PICTURE_SIDE).put("tries", 1).put("styles", styles)
            } else {
                // The previous picture, decrypted in memory only.
                val file = MediaFiles.resolve(context, record.getString("from")) ?: run { fail("l'image précédente manque."); return null }
                data = try { DataFiles.readBytes(file) } catch (e: java.io.IOException) { say("", "L'image précédente n'est pas lisible pour l'instant (serveur injoignable ?)."); return null }
                request.put("kind", "edit").put("prompt", record.getString("prompt")).put("mask_text", JSONObject.NULL).put("erase", false)
                    .put("engine", "qwen").put("mask", JSONObject.NULL).put("hide", JSONObject.NULL).put("keep_colors", true).put("styles", styles)
            }
            else -> return null
        }
        val plain = ComputeBox.pack(request, data)
        data.fill(0)
        val boxName = ComputeBox.newJobName()
        val (bytes, key) = try { ComputeBox.sealJob(offer.publicKey, boxName, plain) } finally { plain.fill(0) }
        val id = record.getString("id")
        record.remove("from")
        record.put("box_name", boxName).put("box_key", Base64Text.encode(key))
        key.fill(0)
        client.put(nameOf(client.keys, id), seal(client.keys, record), LABEL_PREFIX + id)
        box.put(boxName, bytes, ComputeBox.JOB_LABEL)
        say(describe(record) + if (offer.edits) " : en préparation sur le PC…" else " : en attente du PC (son moteur d'images n'est pas prêt).")
        return record
    }

    /**
     * Files a result for [record] in the slot. Returns a new record to send when an answer could not be read the first
     * time (asked again), else null.
     */
    private suspend fun file(context: Context, game: LadderGame, record: JSONObject, head: JSONObject, data: ByteArray): JSONObject? {
        val first = record.optInt("try") == 0
        fun retry(): JSONObject = JSONObject(record.toString()).apply {
            remove("box_name"); remove("box_key")
            put("id", ByteArray(16).also { random.nextBytes(it) }.let { ProfileSlotKey.hex(it, it.size) })
            put("try", 1).put("prompt", record.getString("prompt") + LadderPrompts.RETRY_SUFFIX).put("added_at", nowIso())
        }
        when (record.optString("what")) {
            "stages" -> {
                val parsed = LadderPrompts.parseStages(head.optString("text"))
                if (parsed == null) {
                    if (first) return retry()
                    fail("les étapes reçues étaient illisibles, nouvel essai dans une minute.")
                    return null
                }
                LadderStore.addStages(context, game.Id, parsed)
            }
            "tools" -> {
                val parsed = LadderPrompts.parseTools(head.optString("text"))
                if (parsed == null) {
                    if (first) return retry()
                    fail("les outils reçus étaient illisibles, nouvel essai dans une minute.")
                    return null
                }
                LadderStore.addTier(context, game.Id, record.optInt("tier"), parsed.first)
                val now = LadderStore.game(context, game.Id)
                if (now != null && now.Currency.isEmpty() && parsed.second.isNotEmpty()) LadderStore.setCurrency(context, game.Id, parsed.second)
            }
            "picture" -> {
                val jpeg = firstPicture(head, data) ?: run { fail("image vide."); return null }
                val path = LadderStore.storePicture(context, jpeg)
                jpeg.fill(0)
                LadderStore.addShot(context, game.Id, record.optInt("round"), record.optInt("stage"), path)
            }
            "icon" -> {
                val picture = firstPicture(head, data) ?: run { fail("icône vide."); return null }
                val jpeg = small(picture, LadderPrompts.ICON_STORED_SIDE) ?: run { fail("icône illisible."); return null }
                picture.fill(0)
                val path = LadderStore.storePicture(context, jpeg)
                jpeg.fill(0)
                LadderStore.setIcon(context, record.optInt("tool_id"), path)
            }
        }
        say("")
        return null
    }

    // A "generate" result holds its pictures one after the other ({"sizes": [n, …]}); an "edit" one, the picture alone.
    private fun firstPicture(head: JSONObject, data: ByteArray): ByteArray? {
        val sizes = head.optJSONArray("sizes")
        val n = if (sizes != null && sizes.length() > 0) sizes.optInt(0) else data.size
        if (n <= 0 || n > data.size) return null
        val jpeg = data.copyOfRange(0, n)
        val bounds = BitmapFactory.Options().apply { inJustDecodeBounds = true }
        BitmapFactory.decodeByteArray(jpeg, 0, jpeg.size, bounds)
        return if (bounds.outWidth > 0 && bounds.outHeight > 0) jpeg else null
    }

    // An icon kept small, as the PC does (a square JPEG).
    private fun small(picture: ByteArray, side: Int): ByteArray? {
        val bitmap = BitmapFactory.decodeByteArray(picture, 0, picture.size) ?: return null
        val scaled = Bitmap.createScaledBitmap(bitmap, side, side, true)
        val out = ByteArrayOutputStream()
        scaled.compress(Bitmap.CompressFormat.JPEG, JPEG_QUALITY, out)
        if (scaled !== bitmap) scaled.recycle()
        bitmap.recycle()
        return out.toByteArray()
    }
}
