package com.akashicrecords.ladder

import android.content.Context
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import com.akashicrecords.data.LadderGame
import com.akashicrecords.data.layerFiles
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
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext
import org.json.JSONArray
import org.json.JSONObject
import java.io.ByteArrayOutputStream
import java.security.GeneralSecurityException
import java.security.SecureRandom

/**
 * What the current run needs, made by the PC for this phone (profile slot only): the phone has no image engine, so
 * each piece is a "blind" job of the compute box ([ComputeBox]), as the slot's AI edits are. The same plan as the PC's
 * LadderWorker, one piece at a time: the run's 15 stages ("ask", [LadderPrompts.runStagesQuestion], one retry), a
 * missing ally tier ("ask", [RoguePlan.tiersWanted]), then what [RoguePlan.next] says: an enemy picture ("generate",
 * [LadderPrompts.ENEMY_SIDE]), a stage picture ("generate" from its own sentence, every stage; a record with "from" left by
 * an older version is still sent as an "edit"), weak points ("see" with the stored picture,
 * [LadderPrompts.weakSpotQuestion] → parseBoxes → cleanZones; the hint first, the AI's own pick while fewer than 2),
 * an ally's icon ("generate", kept at 192 px). An older game (its state not a run) gets nothing more.
 *
 * A PC that says so ("game" in its offer) gets one job for the whole game instead ([GameSeries]): it makes everything, one piece
 * after the other, this phone closed or not (closed, the profile's process ends within a minute: nothing could be asked piece by
 * piece). The pieces wait in the box, locked, and are filed at the next passes. The single jobs above stay for an older PC and
 * for the weak points of a picture already here.
 *
 * The one-time key of a job waits in the slot's own store, sealed like the slot's other requests (records below), so
 * only this slot can open its result; the result is filed in the slot (rows + slot files) and both are removed.
 * Pieces the PC (opened on the profile) or another device already made are skipped: before a job is sent the slot
 * syncs once, a job whose piece has arrived meanwhile is withdrawn, and a result that comes too late is dropped.
 * ```
 * record  name  = keyed("ladder\n" + id), label "ladder/" + id, bytes = UTF-8 of seal(UTF-8 JSON, aad = "ladder\n" + name)
 *         JSON  = {"id","game","game_at","what": "story"|"stages"|"titles"|"tools"|"enemy"|"picture"|"zones"|"icon"|"lines"|"game","round","stage",
 *                  "tier","tool_id","tool","name","shot_id","from","hint","step","first","max_length","prompt",
 *                  "try","added_at","box_name","box_key","pieces": the ids a whole game can leave in the box}
 * ```
 */
object LadderJobs {
    const val LABEL_PREFIX = "ladder/"
    private const val PAUSE_AFTER_ERROR_MS = 60_000L
    private const val JPEG_QUALITY = 92 // as the PC's ImageEditing.JpegQuality
    private const val SEE_LENGTH = 400

    /** What is being made now ("" when nothing), and the last failure (null after a success), in plain French. */
    data class Status(val text: String = "", val error: String? = null)

    private val _status = MutableStateFlow(Status())
    val status: StateFlow<Status> = _status

    private val mutex = Mutex()
    private val random = SecureRandom()
    @Volatile private var pauseUntil = 0L

    /** « La conquête » is on screen: its pictures are asked before the 15-floor game's (else after). */
    @Volatile var conquestFirst = false

    /** The same for the chess. */
    @Volatile var chessFirst = false

    /** « La vente aux enchères » is on screen: its pictures are asked first. */
    @Volatile var auctionFirst = false

    // The base's own row comes with them while a character waits for their lines ("lines", sent alone).
    // The games being played, the one on screen first; the older chess series come last, for a picture won before it was made.
    private suspend fun games(context: Context): List<LadderGame> {
        val climb = LadderStore.current(context)
        val conquest = LadderStore.currentConquest(context)
        val chess = LadderStore.currentOf(context, ChessRun.KIND)
        val auction = LadderStore.currentOf(context, AuctionSale.KIND)
        val first = if (conquestFirst) conquest else if (chessFirst) chess else if (auctionFirst) auction else climb
        return (listOf(first, climb, conquest, chess, auction).filterNotNull() + ChessLedger.toMake(context) + listOfNotNull(BaseLedger.toVoice(context))).distinctBy { it.Id }
    }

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
        if (!ProfileSlot.active || SlotSync.isHalted || !mutex.tryLock()) return@withContext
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

    /** Waits for the pass running, if any (« Détruire », after SlotSync.halt: no pass starts any more). */
    suspend fun awaitIdle() = mutex.withLock { }

    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)

    /** « Réessayer » after a failure: the pause after an error is lifted and a pass runs now. */
    fun retry(context: Context) {
        pauseUntil = 0L
        say("Nouvel essai…")
        kick(context, queue = true)
    }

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
            say("", SlotSync.noLinkText(context))
            return
        }
        val games = games(context)
        if (games.isEmpty()) { say(""); return }

        var waiting: JSONObject? = null
        val making = HashMap<Int, String>() // the games being made whole, and what the PC is at
        for (o in client.list()) {
            if (o.label?.startsWith(LABEL_PREFIX) != true) continue
            val record = client.get(o.name)?.let { open(client.keys, o.name, it) } ?: continue
            val game = games.firstOrNull { record.optInt("game") == it.Id && record.optString("game_at") == it.CreatedAt }
            if (record.optString("what") == GameSeries.WHAT) {
                series(context, client, box, o.name, record, game)?.let { making[game!!.Id] = it }
                continue
            }
            val wanted = game != null && !done(context, game, record)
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
                        else if (game != null && wanted) again = file(context, game, record, head, data)
                    } finally {
                        data.fill(0)
                    }
                }
            } finally {
                box.delete(resultName)
                client.delete(o.name)
            }
            // An answer that could not be read (asked a second time, worded a little differently, as on the PC), or the
            // weak points' second question (the AI's own pick while the hint gave fewer than 2).
            if (again != null) {
                send(context, client, box, again) ?: return
                waiting = again
            }
        }
        val offer = ComputeBox.readOffer(box)
        val asking = queue && System.currentTimeMillis() >= pauseUntil
        if (asking && offer?.game == true) {
            fun free(g: LadderGame) = g.Id !in making && g.Id != waiting?.optInt("game")
            val lacking = games.filter { free(it) && work(context, it) != null }
            if (lacking.isNotEmpty()) {
                // Just started: nobody else can have made anything of it, and the phone may be closed within seconds.
                if (lacking.none { justStarted(context, it) }) SlotSync.runOnce(context)
                var refused = false
                for ((i, g) in games(context).withIndex()) {
                    val next = if (free(g)) work(context, g) ?: continue else continue
                    if (next.getString("what") == "zones" || next.getString("what") == "lines") {
                        if (waiting == null) waiting = send(context, client, box, next).also { if (it == null) refused = true }
                    } else sendSeries(context, client, box, offer, g, i)?.let { making[g.Id] = it } ?: run { refused = true }
                }
                if (refused) return // the status says why
            }
        }
        val making1 = games.firstNotNullOfOrNull { making[it.Id] }
        if (making1 != null || waiting != null) {
            val what = making1 ?: describe(waiting!!)
            // The PC renews its offer every 10 minutes while it runs: an older one means it is off (or Akashic closed).
            val away = if (offer == null) AWAY_UNKNOWN else awayMinutes(offer.at, System.currentTimeMillis())
            if (away == null) say("$what : en préparation sur le PC…")
            else say("$what : en attente du PC" + (if (away == AWAY_UNKNOWN) " (pas annoncé)." else ", éteint depuis ${awayText(away)}."))
            return
        }
        if (!asking) return

        // What comes next; the slot syncs once first, so that a piece the PC made meanwhile is not asked again.
        if (games.all { work(context, it) == null }) { say(""); return }
        SlotSync.runOnce(context)
        val next = games(context).firstNotNullOfOrNull { work(context, it) } ?: run { say(""); return }
        send(context, client, box, next)
    }

    private suspend fun justStarted(context: Context, game: LadderGame): Boolean =
        !older(game.CreatedAt, 2) && LadderStore.stages(context, game.Id).isEmpty()

    /** Leaves the PC the whole of what [game] lacks. What to say meanwhile, or null when it could not be sent (the status says why).
     *  [place]: the game on screen (0) is made before the others. */
    private suspend fun sendSeries(context: Context, client: CacheClient, box: CacheClient, offer: ComputeBox.Offer, game: LadderGame, place: Int): String? {
        val round = RogueRun.fromJson(game.State)?.runIndex ?: 0
        val all = runCatching { com.akashicrecords.data.AkashicDatabase.get(context).styleDao().getAll() }.getOrDefault(emptyList())
        val called = com.akashicrecords.data.matchingStyles(LadderCriteria.named(game.Subject) + "\n" + game.ToolTheme, all)
        val styles = called.map { style ->
            val layers = JSONArray()
            for ((path, strength) in style.layerFiles()) {
                val (name, key) = SlotJobs.StyleCopies.find(client, path) ?: run {
                    say("", "Les styles du profil ne sont pas encore prêts pour le PC : ouvre le profil sur le PC, ils s'y préparent.")
                    return null
                }
                layers.put(JSONObject().put("box", name).put("key", key).put("strength", strength))
            }
            GameSeries.Style(style.Name, style.Trigger, style.Words, layers)
        }
        val at = java.time.Instant.ofEpochMilli(System.currentTimeMillis() / 1000 * 1000 - place * 1000L).toString()
        val plain = ComputeBox.pack(
            GameSeries.job(game, at, round, LadderStore.stages(context, game.Id, round), LadderStore.shots(context, game.Id, round).map { it.Stage }, LadderStore.tools(context, game.Id), styles),
            ByteArray(0),
        )
        val boxName = ComputeBox.newJobName()
        val (bytes, key) = try { ComputeBox.sealJob(offer.publicKey, boxName, plain) } finally { plain.fill(0) }
        val id = newId()
        val record = JSONObject().put("id", id).put("game", game.Id).put("game_at", game.CreatedAt).put("what", GameSeries.WHAT).put("round", round)
            .put("added_at", nowIso()).put("box_name", boxName).put("box_key", Base64Text.encode(key)).put("pieces", JSONArray(GameSeries.ids(game.State)))
        key.fill(0)
        client.put(nameOf(client.keys, id), seal(client.keys, record), LABEL_PREFIX + id)
        box.put(boxName, bytes, ComputeBox.JOB_LABEL)
        return ASKED
    }

    private const val ASKED = "Toute la partie est demandée"

    /** Pieces filed whose removal from the box is done: not fetched again while their game goes on. */
    private val taken = java.util.Collections.synchronizedSet(HashSet<String>())

    /** Files what the PC made of a whole game since the last pass. What it is at, or null when it is over (done, or withdrawn). */
    private suspend fun series(context: Context, client: CacheClient, box: CacheClient, name: String, record: JSONObject, game: LadderGame?): String? {
        val boxName = record.optString("box_name")
        val round = record.optInt("round")
        val key = Base64Text.decode(record.optString("box_key"))
        try {
            val sealed = box.get(ComputeBox.resultName(boxName))
            val state = sealed?.let { ComputeBox.openResult(key, boxName, it) }?.let { plain ->
                try { GameSeries.State(ComputeBox.unpack(plain).first) } catch (e: GeneralSecurityException) { null } finally { plain.fill(0) }
            }
            // The job first (the PC stops at its next look), this phone's record last (it holds the key and the names).
            fun drop() {
                box.delete(boxName)
                for (p in state?.pieces.orEmpty()) ComputeBox.pieceName(boxName, p.id).let { if (!taken.remove(it)) box.delete(it) }
                box.delete(ComputeBox.resultName(boxName))
                client.delete(name)
            }
            if (game == null || !GameSeries.open(game.State, round)) { drop(); return null } // over, or another one was started
            if (sealed == null) {
                if (!stale(record)) return ASKED
                drop()
                return null
            }
            if (state == null) { drop(); fail("résultat illisible."); return null }

            if (state.stages.size >= LadderMath.STAGES && LadderStore.stages(context, game.Id, round).size < LadderMath.STAGES) LadderStore.addRunStages(context, game.Id, round, state.stages)
            // Another device wrote its own sentences first: these pictures would not match them.
            if (!state.sameStages(LadderStore.stages(context, game.Id, round))) { drop(); return null }
            for ((tier, tools) in state.tiers) LadderStore.addTier(context, game.Id, tier, tools)
            if (state.currency.isNotEmpty() && LadderStore.game(context, game.Id)?.Currency?.isEmpty() == true) LadderStore.setCurrency(context, game.Id, state.currency)

            val shots = LadderStore.shots(context, game.Id, round).map { it.Stage }.toHashSet()
            for (p in state.pieces) {
                val at = ComputeBox.pieceName(boxName, p.id)
                if (at in taken) continue
                val tool = if (p.tool < 0) null else LadderStore.tools(context, game.Id).firstOrNull { it.index == p.tool && it.IconPath.isEmpty() && it.Name.trim() == p.name.trim() }
                if (tool != null || (p.stage >= 0 && p.stage !in shots)) {
                    val jpeg = box.get(at)?.let { ComputeBox.openResult(key, "$boxName\n${p.id}", it) }?.let { plain ->
                        try { ComputeBox.unpack(plain) } catch (e: GeneralSecurityException) { null } finally { plain.fill(0) }
                    }?.let { (head, data) -> firstPicture(head, data).also { data.fill(0) } }
                    if (jpeg != null) {
                        val path = LadderStore.storePicture(context, jpeg)
                        jpeg.fill(0)
                        if (tool != null) LadderStore.setIcon(context, tool.Id, path)
                        else {
                            LadderStore.addShot(context, game.Id, round, p.stage, path)
                            if (p.zones.isNotEmpty()) LadderStore.shots(context, game.Id, round).firstOrNull { it.Stage == p.stage }?.let { LadderStore.setZones(context, it.Id, p.zones) }
                        }
                    }
                }
                box.delete(at)
                taken += at
            }
            if (state.finished) {
                drop()
                // What was given up is asked again after the pause.
                state.failed?.let { fail(it) }
                return null
            }
            if (older(state.at, STALE_HOURS * 60, utc = true)) { drop(); return null }
            return state.text
        } finally {
            key.fill(0)
        }
    }

    // A job left 6 hours ago without an answer (lost with the box, or locked for a PC key that is gone): withdrawn,
    // asked anew (locked for the key the PC announces then). Was a day: a run waited that long for nothing.
    private fun stale(record: JSONObject): Boolean = older(record.optString("added_at"), STALE_HOURS * 60)

    // [at] ("yyyy-MM-ddTHH:mm:ss…", this phone's time or UTC) is more than [minutes] ago; false when it cannot be read.
    private fun older(at: String, minutes: Long, utc: Boolean = false): Boolean = runCatching {
        val now = if (utc) java.time.LocalDateTime.now(java.time.ZoneOffset.UTC) else java.time.LocalDateTime.now()
        java.time.LocalDateTime.parse(at.take(19)).isBefore(now.minusMinutes(minutes))
    }.getOrDefault(false)

    private const val STALE_HOURS = 6L
    private const val AWAY_AFTER_MINUTES = 15L
    internal const val AWAY_UNKNOWN = -1L

    /** Minutes since the PC's offer was written ([at], UTC "yyyy-MM-ddTHH:mm:ssZ") when that is over 15 (the PC renews
     *  it every 10 while it runs), else null; [AWAY_UNKNOWN] when [at] cannot be read. */
    internal fun awayMinutes(at: String, nowMs: Long): Long? {
        val then = runCatching { java.time.Instant.parse(at).toEpochMilli() }.getOrNull() ?: return AWAY_UNKNOWN
        val minutes = (nowMs - then) / 60_000
        return if (minutes > AWAY_AFTER_MINUTES) minutes else null
    }

    /** « 20 min », « 3 h », « 2 j ». */
    internal fun awayText(minutes: Long): String = when {
        minutes < 60 -> "$minutes min"
        minutes < 48 * 60 -> "${minutes / 60} h"
        else -> "${minutes / (24 * 60)} j"
    }

    /** True when the piece [record] asks for is already there (made here, by the PC, or by another device), or belongs
     *  to a run that is over. */
    private suspend fun done(context: Context, game: LadderGame, record: JSONObject): Boolean {
        val what = record.optString("what")
        // The same lines still wait for a voice: they were not rewritten since, nor voiced elsewhere.
        if (what == "lines") return BaseLedger.find(context)?.people?.firstOrNull { it.key == record.optString("who") }?.looks?.none { it.room == record.optInt("room") && !it.voiced } ?: true
        if (what != "tools" && what != "icon") {
            val state = LadderStore.game(context, game.Id)?.State
            val conquest = ConquestRun.fromJson(state)
            val auction = AuctionSale.fromJson(state)
            if (conquest != null) { if (conquest.isOver) return true }
            else if (auction != null) { if (auction.isOver) return true }
            else if (ChessRun.fromJson(state) == null) {
                val run = RogueRun.fromJson(state) ?: return true
                if (record.optInt("round") != run.runIndex) return true
            }
        }
        val round = record.optInt("round")
        val stage = record.optInt("stage")
        return when (what) {
            "story", "stages", "titles" -> LadderStore.stages(context, game.Id, round).size >= LadderMath.STAGES
            "tools" -> LadderStore.tools(context, game.Id).any { it.Tier == record.optInt("tier") }
            "picture", "enemy" -> LadderStore.shots(context, game.Id, round).any { it.Stage == stage }
            "zones" -> LadderStore.shots(context, game.Id, round).firstOrNull { it.Stage == stage && it.Id == record.optInt("shot_id") }?.Zones?.isNotEmpty() ?: true
            "icon" -> LadderStore.tools(context, game.Id).firstOrNull { it.Id == record.optInt("tool_id") }?.IconPath?.isNotEmpty() ?: true
            else -> true
        }
    }

    // As the PC's LadderWorker says it.
    private fun describe(record: JSONObject): String = when (record.optString("what")) {
        "story", "stages", "titles" -> if (record.has("lot")) "Écriture du catalogue de la vente" else if (record.has("level")) "Écriture des images de la série" else if (record.has("board")) "Écriture des tableaux de la conquête" else "Écriture des 15 étages de la run"
        "tools" -> if (record.optInt("tier") == 0) "Écriture des premiers alliés" else "Écriture d'une nouvelle série d'alliés"
        "picture" -> if (record.has("lot")) "Image du lot ${record.optInt("lot")}" else if (record.has("level")) "Image du niveau ${record.optInt("level")}" else if (record.has("board")) "Image du tableau ${record.optInt("board")}" else "Image de l'étage ${record.optInt("stage")}"
        "enemy" -> "Ennemi « ${record.optString("name")} »"
        "zones" -> "Recherche des points faibles"
        "icon" -> "Icône « ${record.optString("tool")} »"
        "lines" -> "Répliques de ${record.optString("name")}"
        else -> "Préparation"
    }

    private fun newId(): String = ByteArray(16).also { random.nextBytes(it) }.let { ProfileSlotKey.hex(it, it.size) }

    /** Someone just out of their frames: their five lines in a room, to be said with their voice. */
    private fun lines(game: LadderGame, home: HomeBase): JSONObject? {
        val (who, look) = home.toVoice() ?: return null
        return JSONObject().put("id", newId()).put("game", game.Id).put("game_at", game.CreatedAt).put("what", "lines").put("round", 0).put("try", 0).put("added_at", nowIso())
            .put("who", who.key).put("name", who.name).put("room", look.room).put("asked", JSONArray(look.lines)).put("max_length", MuseumPeople.ANSWER_LENGTH)
            .put("prompt", MuseumPeople.linesQuestion(who.name, who.about, home.themes[look.room - 1], look.lines))
    }

    /** The next piece of work for [game], as a record (no box name yet), or null when nothing is needed now. */
    private suspend fun work(context: Context, game: LadderGame): JSONObject? {
        val conquest = ConquestRun.fromJson(game.State)
        val chess = ChessRun.fromJson(game.State)
        val run = RogueRun.fromJson(game.State)
        val auction = AuctionSale.fromJson(game.State)
        HomeBase.fromJson(game.State)?.let { return lines(game, it) }
        if (run == null && conquest == null && chess == null && auction == null) return null // an older game: nothing more to make
        val round = run?.runIndex ?: 0
        fun record(what: String) = JSONObject()
            .put("id", newId()).put("game", game.Id).put("game_at", game.CreatedAt).put("what", what).put("round", round)
            .put("try", 0).put("added_at", nowIso()).apply {
                if (conquest != null) put("board", conquest.board)
                if (chess != null) put("level", chess.level)
                if (auction != null) put("lot", auction.lot)
            }

        // The board or level whose picture is next; both take the same floors' sentences.
        val made = LadderStore.shots(context, game.Id, 0).map { it.Stage }
        val board = conquest?.nextPicture(made) ?: chess?.nextPicture(made, game.IsCurrent)
        val lot = auction?.nextPicture(made)
        if (board == 0 || lot == 0) return null
        val stages = LadderStore.stages(context, game.Id, round)
        if (stages.size < LadderMath.STAGES)
            return beforeStages(record("story"), game.Subject, game.Subject, emptyList())

        // The profile's styles named in the subject go with every stage picture (not the enemies), those named in the tool theme with
        // every icon (as on the PC, LadderWorker.Named): their names are added to the sentence when the AI's text dropped them.
        val styles = runCatching { com.akashicrecords.data.AkashicDatabase.get(context.applicationContext).styleDao().getAll() }.getOrDefault(emptyList())
        fun named(prompt: String, source: String): String {
            val missing = com.akashicrecords.data.matchingStyles(source, styles)
                .filter { com.akashicrecords.data.matchingStyles(prompt, listOf(it)).isEmpty() }.map { it.Name.trim() }
            return if (missing.isEmpty()) prompt else prompt.trimEnd().trimEnd('.') + ". " + missing.joinToString(", ") + "."
        }
        // A style the subject calls decides the look of the stage pictures.
        fun picturePrompt(picture: String, of: Int, stage: Int): String {
            val source = LadderCriteria.named(game.Subject)
            return named(LadderPrompts.runPicturePrompt(picture, of, stage, com.akashicrecords.data.matchingStyles(source, styles).isNotEmpty()), source)
        }
        if (board != null) {
            val stage = ConquestRun.stage(board)
            val target = stages.firstOrNull { it.Position == stage } ?: return null
            return record("picture").put(if (chess != null) "level" else "board", board).put("stage", stage)
                .put("prompt", picturePrompt(target.Picture, twistOf(game), stage))
        }
        if (auction != null && lot != null) {
            val stage = auction.stage(lot)
            val target = stages.firstOrNull { it.Position == stage } ?: return null
            return record("picture").put("lot", lot).put("stage", stage)
                .put("prompt", picturePrompt(target.Picture, auction.twist, stage))
        }
        if (run == null) return null

        val tools = LadderStore.tools(context, game.Id)
        val tiers = LadderStore.toolCount(tools) / LadderMath.TIER_SIZE
        if (tiers < RoguePlan.tiersWanted(run)) {
            val earlier = tools.sortedBy { it.index }.map { it.Name }
            return record("tools").put("tier", tiers).put("max_length", LadderPrompts.ANSWER_LENGTH)
                .put("prompt", LadderPrompts.toolsQuestion(game.ToolTheme, tiers, earlier, game.Currency.isEmpty()))
        }

        val shots = LadderStore.shots(context, game.Id, round)
        val w = RoguePlan.next(run, shots.map { RoguePlan.Shot(it.Stage, it.Zones.isNotEmpty()) }, tools.any { it.IconPath.isEmpty() })
        return when (w.kind) {
            RoguePlan.ENEMY -> {
                val target = stages.firstOrNull { it.Position == w.floor } ?: return null
                val (name, look) = LadderPrompts.enemies(target.Enemies)[w.index]
                record("enemy").put("stage", LadderPrompts.enemyStage(w.floor, w.index)).put("name", name)
                    .put("prompt", LadderPrompts.enemyPrompt(look)) // nothing of the subject (nor its styles) in enemies
            }
            RoguePlan.STAGE -> {
                val target = stages.firstOrNull { it.Position == w.floor } ?: return null
                // Each stage is generated fresh with its own framing (an edit of the one before kept the same pose).
                record("picture").put("stage", w.floor)
                    .put("prompt", picturePrompt(target.Picture, round, w.floor))
            }
            RoguePlan.ZONES -> {
                val shot = shots.firstOrNull { it.Stage == w.stage } ?: return null
                record("zones").put("stage", w.stage).put("shot_id", shot.Id).put("from", shot.ImagePath).put("hint", run.hint).put("step", 0)
                    .put("prompt", LadderPrompts.weakSpotQuestion(run.hint))
            }
            RoguePlan.ICON -> {
                val bare = tools.firstOrNull { it.IconPath.isEmpty() } ?: return null
                record("icon").put("tool_id", bare.Id).put("tool", bare.Name)
                    .put("prompt", named(LadderPrompts.iconPrompt(bare.Name, bare.Icon), game.ToolTheme))
            }
            else -> null
        }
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
        val update = "Le PC ne prépare pas encore ce jeu : mets Akashic à jour sur le PC."
        // Pictures, enemies and icons: the styles the sentence calls go with it (their box copies), the sentence rewritten.
        var styles = JSONArray()
        if (what == "icon" || what == "picture" || what == "enemy") {
            val (prompt, given) = SlotJobs.boxStyles(context, client, record.getString("prompt")) ?: run {
                say("", "Les styles du profil ne sont pas encore prêts pour le PC : ouvre le profil sur le PC, ils s'y préparent.")
                return null
            }
            if (given.length() > 0 && !offer.styles) { say("", "Le PC ne prend pas encore les styles : mets Akashic à jour sur le PC."); return null }
            record.put("prompt", prompt)
            styles = given
        }
        fun generate(side: Int): JSONObject? {
            if (!offer.generate) { say("", update); return null }
            return JSONObject().put("kind", "generate").put("prompt", record.getString("prompt"))
                .put("width", side).put("height", side).put("tries", 1).put("styles", styles)
        }
        // A stored picture, decrypted in memory only.
        fun stored(): ByteArray? {
            val file = MediaFiles.resolve(context, record.getString("from")) ?: run { fail("l'image manque."); return null }
            return try { DataFiles.readBytes(file) } catch (e: java.io.IOException) { say("", "L'image n'est pas lisible pour l'instant (serveur injoignable ?)."); null }
        }
        var data = ByteArray(0)
        val request: JSONObject = when (what) {
            "story", "stages", "titles", "tools", "lines" -> {
                if (!offer.ask) { say("", update); return null }
                JSONObject().put("kind", "ask").put("prompt", record.getString("prompt")).put("max_length", record.optInt("max_length", LadderPrompts.ANSWER_LENGTH))
            }
            "icon" -> generate(LadderPrompts.ICON_SIDE) ?: return null
            "enemy" -> generate(LadderPrompts.ENEMY_SIDE) ?: return null
            "picture" -> if (!record.has("from")) generate(LadderPrompts.PICTURE_SIDE) ?: return null else {
                if (!offer.generate) { say("", update); return null }
                data = stored() ?: return null
                JSONObject().put("kind", "edit").put("prompt", record.getString("prompt")).put("mask_text", JSONObject.NULL).put("erase", false)
                    .put("engine", "qwen").put("mask", JSONObject.NULL).put("hide", JSONObject.NULL).put("keep_colors", true).put("styles", styles)
            }
            "zones" -> {
                if (!offer.see) { say("", "Le PC ne trouve pas encore les points faibles : mets Akashic à jour sur le PC."); return null }
                data = stored() ?: return null
                JSONObject().put("kind", "see").put("prompt", record.getString("prompt")).put("max_length", SEE_LENGTH)
            }
            else -> return null
        }
        val plain = ComputeBox.pack(request, data)
        data.fill(0)
        val boxName = ComputeBox.newJobName()
        val (bytes, key) = try { ComputeBox.sealJob(offer.publicKey, boxName, plain) } finally { plain.fill(0) }
        val id = record.getString("id")
        if (what == "picture") record.remove("from") // "zones" keeps it: a second question may follow
        record.put("box_name", boxName).put("box_key", Base64Text.encode(key))
        key.fill(0)
        client.put(nameOf(client.keys, id), seal(client.keys, record), LABEL_PREFIX + id)
        box.put(boxName, bytes, ComputeBox.JOB_LABEL)
        say(describe(record) + if (offer.edits) " : en préparation sur le PC…" else " : en attente du PC (son moteur d'images n'est pas prêt).")
        return record
    }

    /** The next small question before the stages ([LadderPrompts.firstQuestion]), else the one that looks for a story; [subject]: the game's
     *  text as the answers left it, [asked]: the small questions already asked. */
    private fun beforeStages(record: JSONObject, own: String, subject: String, asked: List<String>): JSONObject {
        val first = LadderPrompts.firstQuestion(subject, asked)
        record.put("subject", subject).put("before", (asked + listOfNotNull(first?.first)).joinToString(" ")).put("small", first != null)
        return if (first != null) record.put("prompt", first.second).put("max_length", first.third)
        else record.put("prompt", LadderPrompts.storyQuestion(own)).put("max_length", LadderPrompts.RUN_ANSWER_LENGTH)
    }

    /**
     * Files a result for [record] in the slot. Returns a new record to send when an answer could not be read the first
     * time (asked again) or when the weak points need their second question, else null.
     */
    private suspend fun file(context: Context, game: LadderGame, record: JSONObject, head: JSONObject, data: ByteArray): JSONObject? {
        val first = record.optInt("try") == 0
        fun copy(): JSONObject = JSONObject(record.toString()).apply {
            remove("box_name"); remove("box_key")
            put("id", newId()).put("added_at", nowIso())
        }
        fun retry(): JSONObject = copy().put("try", 1).put("prompt", record.getString("prompt") + LadderPrompts.RETRY_SUFFIX)
        val round = record.optInt("round")
        when (record.optString("what")) {
            "story" -> {
                val before = record.optString("before").split(' ').filter { it.isNotEmpty() }
                if (record.optBoolean("small")) {
                    val asked = record.optString("subject").ifEmpty { game.Subject }
                    val answer = head.optString("text")
                    val next = copy()
                    val subject = when (before.lastOrNull()) {
                        "names" -> LadderPrompts.withNamed(asked, answer)
                        "fixed" -> LadderPrompts.withFixedSaid(asked, answer)
                        else -> asked.also { next.put("someone", LadderPrompts.hasSomeone(answer)) } // null: left out
                    }
                    return beforeStages(next, game.Subject, subject, before)
                }
                // The story's steps (as on the PC): the stages are then asked with them spread over the 15 floors.
                val story = LadderPrompts.parseStory(head.optString("text"), round)
                if (story == null) {
                    if (first) return retry()
                    fail("l'histoire reçue était illisible, nouvel essai dans une minute.")
                    return null
                }
                val twist = twistOf(game)
                val subject = record.optString("subject").ifEmpty { game.Subject }
                val someone = record.opt("someone") as? Boolean
                val question = if (story.steps.size >= 2) LadderPrompts.storyStagesQuestion(subject, story, twist, someone) else LadderPrompts.runStagesQuestion(subject, twist, someone)
                return copy().put("what", "stages").put("try", 0).put("prompt", question).put("max_length", LadderPrompts.RUN_ANSWER_LENGTH)
            }
            "stages" -> {
                val parsed = LadderPrompts.parseRunStages(head.optString("text"), twistOf(game), round, record.optString("subject").ifEmpty { game.Subject })
                if (parsed == null) {
                    if (first) return retry()
                    fail("les étages reçus étaient illisibles, nouvel essai dans une minute.")
                    return null
                }
                // A sale: its lots' titles are asked before the stages are written (as the PC's WriteStagesAsync).
                val sale = AuctionSale.fromJson(game.State)
                if (sale != null) return copy().put("what", "titles").put("try", 0).put("stages", head.optString("text"))
                    .put("prompt", LadderPrompts.lotTitlesQuestion(record.optString("subject").ifEmpty { game.Subject }, (1..AuctionSale.LOTS).map { parsed[sale.stage(it) - 1].picture })).put("max_length", LadderPrompts.LOT_TITLES_LENGTH)
                LadderStore.addRunStages(context, game.Id, round, parsed)
            }
            "titles" -> {
                val sale = AuctionSale.fromJson(game.State) ?: return null
                val parsed = LadderPrompts.parseRunStages(record.optString("stages"), sale.twist, round, record.optString("subject").ifEmpty { game.Subject }) ?: return null
                val titles = LadderPrompts.parseLotTitles(head.optString("text"), AuctionSale.LOTS)
                if (titles == null && first) return retry()
                // Unreadable twice: the auctioneer's own titles stay.
                LadderStore.addRunStages(context, game.Id, round, if (titles == null) parsed else LadderPrompts.withLotTitles(parsed, (1..AuctionSale.LOTS).map { sale.stage(it) }, titles))
            }
            "lines" -> {
                val said = MuseumPeople.parseLines(head.optString("text"))
                if (said == null && first) return retry()
                // Unreadable twice: the first ones stay.
                val asked = record.optJSONArray("asked")?.let { a -> (0 until a.length()).map { a.getString(it) } }.orEmpty()
                BaseLedger.change(context) { b, _ -> b.voice(record.optString("who"), record.optInt("room"), asked, said ?: asked) }
            }
            "tools" -> {
                val parsed = LadderPrompts.parseTools(head.optString("text"))
                if (parsed == null) {
                    if (first) return retry()
                    fail("les alliés reçus étaient illisibles, nouvel essai dans une minute.")
                    return null
                }
                LadderStore.addTier(context, game.Id, record.optInt("tier"), parsed.first)
                val now = LadderStore.game(context, game.Id)
                if (now != null && now.Currency.isEmpty() && parsed.second.isNotEmpty()) LadderStore.setCurrency(context, game.Id, parsed.second)
            }
            "picture", "enemy" -> {
                val jpeg = firstPicture(head, data) ?: run { fail("image vide."); return null }
                val path = LadderStore.storePicture(context, jpeg)
                jpeg.fill(0)
                LadderStore.addShot(context, game.Id, round, record.optInt("stage"), path)
            }
            "zones" -> {
                val boxes = LadderPrompts.parseBoxes(head.optString("text"))
                val hint = record.optString("hint")
                if (record.optInt("step") == 0) {
                    // The player's « Points faibles » gave fewer than 2: the AI's own pick is asked too (as the PC).
                    if (boxes.size < 2 && hint.trim().isNotEmpty())
                        return copy().put("step", 1).put("first", boxesJson(boxes)).put("prompt", LadderPrompts.weakSpotQuestion(null))
                    LadderStore.setZones(context, record.optInt("shot_id"), LadderPrompts.cleanZones(boxes))
                } else {
                    LadderStore.setZones(context, record.optInt("shot_id"), LadderPrompts.cleanZones(boxesOf(record.optString("first")), boxes))
                }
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

    private fun twistOf(game: LadderGame) = RogueRun.fromJson(game.State)?.twist ?: ConquestRun.fromJson(game.State)?.twist ?: ChessRun.fromJson(game.State)?.twist ?: AuctionSale.fromJson(game.State)?.twist ?: 0

    private fun boxesJson(boxes: List<LadderPrompts.Box>): String =
        JSONArray().apply { for (b in boxes) put(JSONArray().put(b.x1).put(b.y1).put(b.x2).put(b.y2)) }.toString()

    private fun boxesOf(json: String): List<LadderPrompts.Box> = LadderPrompts.zones(json)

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
