package com.akashicrecords.sync

import android.content.Context
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.net.Uri
import com.akashicrecords.ladder.LadderJobs
import com.akashicrecords.slot.ComputeBox
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.delay
import kotlinx.coroutines.withContext
import org.json.JSONArray
import org.json.JSONObject
import java.io.ByteArrayOutputStream
import java.security.GeneralSecurityException
import kotlin.math.sqrt

/**
 * « Lire des captures » (recipes, words): screenshots read by Qwen3-VL on the PC. They go locked for the PC in the
 * compute box (a "read" job, [ComputeBox]), the PC reads them (its ScreenshotReader) and leaves the text — and for a
 * recipe its title, ingredients, steps and notes — locked with this request's one-time key, held in memory only: leave
 * the screen and the request is withdrawn. The result always goes to an editable preview, never saved as is.
 */
object ScreenshotJobs {
    const val RECIPE = "recipe"
    const val WORDS = "words"
    const val MAX_PICTURES = 8

    /** Same limit as the PC (ScreenshotReading.MaxPixels): reduced here already, less to send. */
    private const val MAX_PIXELS = 1_500_000
    private const val POLL_MS = 3_000L
    private const val GIVE_UP_MS = 20 * 60_000L

    class Reading(val text: String, val title: String, val ingredients: String, val instructions: String, val notes: String)

    class Failure(message: String) : Exception(message)

    /** Sends the pictures and waits for the PC's answer; [status] says where it stands. Throws [Failure] with a message to show. */
    suspend fun read(context: Context, what: String, uris: List<Uri>, status: (String) -> Unit): Reading {
        if (uris.isEmpty()) throw Failure("Aucune capture.")
        if (uris.size > MAX_PICTURES) throw Failure("$MAX_PICTURES captures au plus.")
        val box = ComputeBox.client(context) ?: throw Failure("Ce téléphone n'est pas relié au serveur (Réglages → Synchronisation).")
        status("Envoi des captures…")
        val offer = withContext(Dispatchers.IO) { runCatching { ComputeBox.readOffer(box) }.getOrNull() }
            ?: throw Failure("Le PC ne s'est pas encore annoncé : lance Akashic sur le PC.")
        if (!offer.read) throw Failure("Le PC ne lit pas encore les captures : mets Akashic à jour sur le PC.")

        val pictures = withContext(Dispatchers.IO) { uris.map { prepare(context, it) } }
        val data = ByteArray(pictures.sumOf { it.size })
        var at = 0
        for (p in pictures) { p.copyInto(data, at); at += p.size; p.fill(0) }
        val request = JSONObject().put("kind", "read").put("what", what).put("sizes", JSONArray(pictures.map { it.size }))
        val plain = ComputeBox.pack(request, data)
        data.fill(0)
        val name = ComputeBox.newJobName()
        val (bytes, key) = try { ComputeBox.sealJob(offer.publicKey, name, plain) } finally { plain.fill(0) }
        val resultName = ComputeBox.resultName(name)
        var answered = false
        try {
            withContext(Dispatchers.IO) { box.put(name, bytes, ComputeBox.JOB_LABEL) }
            val started = System.currentTimeMillis()
            while (System.currentTimeMillis() - started < GIVE_UP_MS) {
                val away = LadderJobs.awayMinutes(offer.at, System.currentTimeMillis())
                status(when {
                    away != null -> "En attente du PC (éteint ou Akashic fermé)…"
                    !offer.edits -> "En attente du PC (son moteur d'images n'est pas prêt)…"
                    else -> "Lecture sur le PC… (une à trois minutes)"
                })
                delay(POLL_MS)
                val sealed = withContext(Dispatchers.IO) { runCatching { box.get(resultName) }.getOrNull() } ?: continue
                answered = true
                val opened = ComputeBox.openResult(key, name, sealed) ?: throw Failure("Réponse du PC illisible.")
                val (head, rest) = try { ComputeBox.unpack(opened) } catch (e: GeneralSecurityException) { throw Failure("Réponse du PC illisible.") }
                opened.fill(0)
                rest.fill(0)
                if (!head.isNull("error")) throw Failure("Le PC n'a pas pu lire les captures : " + head.optString("error"))
                return Reading(head.optString("text"), head.optString("title"), head.optString("ingredients"),
                    head.optString("instructions"), head.optString("notes"))
            }
            throw Failure("Pas de réponse du PC après 20 minutes.")
        } finally {
            key.fill(0)
            withContext(Dispatchers.IO + kotlinx.coroutines.NonCancellable) {
                runCatching { if (answered) box.delete(resultName) else box.delete(name) }
            }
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
}
