package com.akashicrecords.slot

import android.content.Context
import android.os.Build
import org.json.JSONObject
import java.nio.ByteBuffer
import java.security.GeneralSecurityException
import java.security.KeyFactory
import java.security.MessageDigest
import java.security.PrivateKey
import java.security.PublicKey
import java.security.SecureRandom
import java.security.spec.MGF1ParameterSpec
import java.security.spec.X509EncodedKeySpec
import javax.crypto.Cipher
import javax.crypto.spec.GCMParameterSpec
import javax.crypto.spec.OAEPParameterSpec
import javax.crypto.spec.PSource
import javax.crypto.spec.SecretKeySpec

/**
 * "Blind" work on a picture (same wire as the PC's AkashicRecords.Sync.ComputeBox): from a profile slot, a picture
 * and what to do with it are left locked for the PC in a box every paired device can reach; the PC does it in
 * memory whatever it has open itself — it never holds the slot's keys — and leaves the result locked with the
 * request's one-time key, which only this phone holds (in the slot's own store, see [SlotJobs]).
 * ```
 * box keys = CacheKeys(SHA-256(UTF-8 "akashic compute box v1"))
 * offer    name = keys.keyed("offer"), label "offer"
 *          UTF-8 JSON {"v":1,"key": base64 SubjectPublicKeyInfo (RSA 3072),"device","edits": bool,"at"}
 * job      name = 64 random lowercase hex, label "job"
 *          "AKB1" | u16 BE n | RSA-OAEP-SHA256 (MGF1 SHA-256) of K (32 bytes), n bytes | nonce 12 |
 *          AES-256-GCM(K, nonce, plain, aad = UTF-8 "akashic-job\n" + name) | tag 16
 * result   name = keys.keyed("result\n" + job name), label "result"
 *          "AKR1" | nonce 12 | AES-256-GCM(K, nonce, plain, aad = UTF-8 "akashic-result\n" + job name) | tag 16
 * plain    u32 BE n | UTF-8 JSON, n bytes | data
 *          job JSON    {"kind","prompt","mask_text","erase","engine","mask","hide","keep_colors","styles"}; data = the picture
 *                      or {"kind": "generate","prompt","width","height","tries","styles"}; data empty
 *                      styles: [{"box","key","strength"}] (SlotJobs.StyleCopies), the prompt already rewritten
 *          result JSON {"error": null | message}; data = the result, JPEG
 *                      (generate: {"error","sizes": [n, ...]}; data = the pictures one after the other)
 * offer    also "styles": true and "generate": true from a PC that takes those jobs, and "ask": true from one that answers
 *          {"kind": "ask","prompt","max_length"}; data empty → result {"error","text"}; data empty (ladder.LadderJobs)
 *          and "game": true from one that makes a whole game from one job ({"kind": "game", ...}, ladder.GameSeries): the result is its
 *          progress, written again after each piece; each picture is an object of its own ([pieceName]), sealed for job name + "\n" + id
 * ```
 */
object ComputeBox {
    const val OFFER_LABEL = "offer"
    const val JOB_LABEL = "job"
    const val RESULT_LABEL = "result"

    private val JOB_MAGIC = "AKB1".toByteArray(Charsets.US_ASCII)
    private val RESULT_MAGIC = "AKR1".toByteArray(Charsets.US_ASCII)
    private val random = SecureRandom()

    val keys: CacheKeys by lazy { CacheKeys(MessageDigest.getInstance("SHA-256").digest("akashic compute box v1".toByteArray(Charsets.UTF_8))) }

    val offerName: String get() = keys.keyed("offer")
    fun resultName(jobName: String) = keys.keyed("result\n$jobName")

    /** A piece of a whole game: sealed like a result, for the job name + "\n" + [id]. */
    fun pieceName(jobName: String, id: String) = resultName("$jobName\n$id")

    fun newJobName(): String = ByteArray(32).also { random.nextBytes(it) }.let { ProfileSlotKey.hex(it, it.size) }

    /** The box with this phone's pairing (prefs "sync"), or null when not paired. */
    fun client(context: Context): CacheClient? {
        val p = context.applicationContext.getSharedPreferences("sync", Context.MODE_PRIVATE)
        val url = p.getString("hubUrl", "").orEmpty()
        val token = p.getString("token", "").orEmpty()
        return if (url.isNotEmpty() && token.isNotEmpty()) CacheClient(url, token, keys, "Téléphone ${Build.MODEL}") else null
    }

    /** What the PC announced: its public key and whether it can do AI edits right now. */
    class Offer(
        val publicKey: ByteArray, val device: String, val edits: Boolean, val at: String,
        /** It takes edits carrying styles, and pictures made from a sentence (the PC's StyleCopies; older PCs do not). */
        val styles: Boolean = false, val generate: Boolean = false,
        /** It answers "ask" jobs (a text from the language model: the Ladder's stages and tools). */
        val ask: Boolean = false,
        /** It answers "see" jobs (a text about the picture in data: the roguelike's weak points). */
        val see: Boolean = false,
        /** It reads screenshots ("read" jobs: a recipe or words, « Lire des captures »). */
        val read: Boolean = false,
        /** It makes a whole game from one "game" job, this phone closed or not. */
        val game: Boolean = false,
    )

    fun readOffer(box: CacheClient): Offer? {
        val bytes = box.get(offerName) ?: return null
        return try {
            val o = JSONObject(String(bytes, Charsets.UTF_8))
            Offer(
                Base64Text.decode(o.getString("key")), o.optString("device"), o.optBoolean("edits"), o.optString("at"),
                o.optBoolean("styles"), o.optBoolean("generate"), o.optBoolean("ask"), o.optBoolean("see"), o.optBoolean("read"), o.optBoolean("game"),
            )
        } catch (e: Exception) {
            null
        }
    }

    // ------------------------------------------------------------------ framing

    fun pack(json: JSONObject, data: ByteArray): ByteArray {
        val head = json.toString().toByteArray(Charsets.UTF_8)
        return ByteBuffer.allocate(4 + head.size + data.size).putInt(head.size).put(head).put(data).array()
    }

    fun unpack(plain: ByteArray): Pair<JSONObject, ByteArray> {
        if (plain.size < 4) throw GeneralSecurityException("short")
        val n = ByteBuffer.wrap(plain, 0, 4).int
        if (n < 0 || 4 + n > plain.size) throw GeneralSecurityException("bad length")
        val json = try { JSONObject(String(plain, 4, n, Charsets.UTF_8)) } catch (e: org.json.JSONException) { throw GeneralSecurityException("bad json") }
        return json to plain.copyOfRange(4 + n, plain.size)
    }

    // ------------------------------------------------------------------ crypto

    private val oaep = OAEPParameterSpec("SHA-256", "MGF1", MGF1ParameterSpec.SHA256, PSource.PSpecified.DEFAULT)

    private fun gcm(mode: Int, key: ByteArray, nonce: ByteArray, aad: String): Cipher =
        Cipher.getInstance("AES/GCM/NoPadding").apply {
            init(mode, SecretKeySpec(key, "AES"), GCMParameterSpec(128, nonce))
            updateAAD(aad.toByteArray(Charsets.UTF_8))
        }

    /** A job locked for the computer whose public key is [spki]: the bytes and the one-time key. */
    fun sealJob(spki: ByteArray, name: String, plain: ByteArray): Pair<ByteArray, ByteArray> {
        val publicKey: PublicKey = KeyFactory.getInstance("RSA").generatePublic(X509EncodedKeySpec(spki))
        val key = ByteArray(32).also { random.nextBytes(it) }
        val wrapped = Cipher.getInstance("RSA/ECB/OAEPPadding").apply { init(Cipher.ENCRYPT_MODE, publicKey, oaep) }.doFinal(key)
        val nonce = ByteArray(12).also { random.nextBytes(it) }
        val sealed = gcm(Cipher.ENCRYPT_MODE, key, nonce, "akashic-job\n$name").doFinal(plain) // cipher || tag
        val bytes = ByteBuffer.allocate(4 + 2 + wrapped.size + 12 + sealed.size)
            .put(JOB_MAGIC).putShort(wrapped.size.toShort()).put(wrapped).put(nonce).put(sealed).array()
        return bytes to key
    }

    /** The job's plain bytes and one-time key, or null when not locked for [privateKey] (the PC's side; for tests). */
    fun openJob(privateKey: PrivateKey, name: String, bytes: ByteArray): Pair<ByteArray, ByteArray>? = try {
        if (bytes.size < 6 || !bytes.copyOfRange(0, 4).contentEquals(JOB_MAGIC)) null
        else {
            val n = ByteBuffer.wrap(bytes, 4, 2).short.toInt() and 0xFFFF
            val key = Cipher.getInstance("RSA/ECB/OAEPPadding").apply { init(Cipher.DECRYPT_MODE, privateKey, oaep) }
                .doFinal(bytes, 6, n)
            val at = 6 + n
            val plain = gcm(Cipher.DECRYPT_MODE, key, bytes.copyOfRange(at, at + 12), "akashic-job\n$name").doFinal(bytes, at + 12, bytes.size - at - 12)
            plain to key
        }
    } catch (e: GeneralSecurityException) {
        null
    }

    /** The result locked with [key] (the PC's side; for tests). */
    fun sealResult(key: ByteArray, jobName: String, plain: ByteArray): ByteArray {
        val nonce = ByteArray(12).also { random.nextBytes(it) }
        val sealed = gcm(Cipher.ENCRYPT_MODE, key, nonce, "akashic-result\n$jobName").doFinal(plain)
        return ByteBuffer.allocate(4 + 12 + sealed.size).put(RESULT_MAGIC).put(nonce).put(sealed).array()
    }

    /** The result's plain bytes, or null when it was not locked with [key] for this job (or is damaged). */
    fun openResult(key: ByteArray, jobName: String, bytes: ByteArray): ByteArray? = try {
        if (bytes.size < 32 || !bytes.copyOfRange(0, 4).contentEquals(RESULT_MAGIC)) null
        else gcm(Cipher.DECRYPT_MODE, key, bytes.copyOfRange(4, 16), "akashic-result\n$jobName").doFinal(bytes, 16, bytes.size - 16)
    } catch (e: GeneralSecurityException) {
        null
    }

    // ---------------------------------------------------------------- what a slot left in the box

    /** Which record of a slot's store points into the box, and the aad it is sealed with (null: none). */
    internal fun leftoverAad(label: String?): String? = when {
        label == null -> null
        label.startsWith(SlotJobs.WAIT_PREFIX) || label.startsWith(SlotJobs.LABEL_PREFIX) -> "job\n"
        label.startsWith("ladder/") -> "ladder\n"
        label.startsWith(SlotJobs.StyleCopies.LABEL_PREFIX) -> "style\n"
        else -> null
    }

    /**
     * The box objects a slot's store points to: its style copies ("style/" records, field "box") and the jobs it sent
     * ("wait/", "jobs/", "ladder/" records, field "box_name"), each job with its result's name. Same as the PC's
     * ComputeBox.LeftoversAsync. Records that do not open with the store's keys are skipped.
     */
    fun leftovers(store: CacheClient): List<String> {
        val names = LinkedHashSet<String>()
        for (o in store.list()) {
            val aad = leftoverAad(o.label) ?: continue
            val bytes = store.get(o.name) ?: continue
            val plain = try { store.keys.open(String(bytes, Charsets.UTF_8), aad + o.name) } catch (e: GeneralSecurityException) { continue } catch (e: IllegalArgumentException) { continue }
            try {
                val json = JSONObject(String(plain, Charsets.UTF_8))
                val style = aad == "style\n"
                val box = json.optString(if (style) "box" else "box_name")
                if (isName(box)) {
                    names += box
                    if (!style) names += resultName(box)
                    json.optJSONArray("pieces")?.let { p -> for (i in 0 until p.length()) names += pieceName(box, p.optString(i)) }
                }
            } catch (e: org.json.JSONException) {
                // not a record of this kind
            } finally {
                plain.fill(0)
            }
        }
        return names.toList()
    }

    internal fun isName(s: String?): Boolean = s != null && s.length == 64 && s.all { it in '0'..'9' || it in 'a'..'f' }

    /** Deletes those box objects (one already gone is fine). Throws [com.akashicrecords.sync.HubException] when the hub is away. */
    fun removeLeftovers(store: CacheClient, box: CacheClient): Int {
        var removed = 0
        for (name in leftovers(store)) {
            try { box.delete(name); removed++ } catch (e: com.akashicrecords.sync.HubException) { if (e.status != 404) throw e }
        }
        return removed
    }
}
