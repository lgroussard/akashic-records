package com.akashicrecords.media

import android.content.Context
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.graphics.ImageDecoder
import android.net.Uri
import android.os.Build
import com.akashicrecords.slot.DataFiles
import android.graphics.Canvas
import android.graphics.Paint
import android.graphics.Rect
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import kotlin.math.abs
import kotlin.math.max
import kotlin.math.roundToInt
import kotlin.math.sqrt

/**
 * « Rattraper les couleurs », the phone's copy of the PC's EditColorFix (src/AkashicRecords.App/Sync/EditColorFix.cs,
 * same rules and numbers): the colour cast the AI gave the parts that did not change is measured as one colour
 * transform and removed from the whole picture, and where the picture matches once that cast is removed, the earlier
 * version's own pixels are put back, with a soft edge around what changed. New AI edits get this on the PC; this is for
 * pictures edited before.
 */
object EditColorFix {
    private const val MEASURE = 192
    private const val CHANGED = 14.0
    private const val MIN_UNCHANGED = 0.30
    private const val MAX_SHIFT = 28.0
    private const val MAX_SIDE = 4096

    /** Why nothing was done, or null when it was. */
    class Outcome(val saved: ImageEdits.Saved?, val why: String?)


    /**
     * Compares [currentPath] with the earliest version of the same framing found on this phone and saves the corrected
     * picture as one more edit. Returns the saved edit, or the message to show.
     */
    suspend fun run(context: Context, currentPath: String): Outcome = withContext(Dispatchers.IO) {
        val currentFile = MediaFiles.resolve(context, currentPath) ?: return@withContext Outcome(null, "L'image n'est pas sur ce téléphone.")
        val (cw, ch) = ImageEdits.uprightSize(currentFile) ?: return@withContext Outcome(null, "L'image n'est pas lisible.")
        val ratio = cw.toDouble() / ch
        var reference: java.io.File? = null
        var path = currentPath
        for (step in 0 until 100) {
            if (!ImageEdits.isEdited(path)) break
            val previous = ImageEdits.previousOf(context, path) ?: break
            val file = MediaFiles.resolve(context, previous)?.takeIf { it.exists() } ?: break
            val (pw, ph) = ImageEdits.uprightSize(file) ?: break
            if (abs(pw.toDouble() / ph - ratio) / ratio > 0.02) break
            reference = file
            path = previous
        }
        val ref = reference ?: return@withContext Outcome(null,
            "La version d'avant n'est pas sur ce téléphone, ou l'image a été recadrée ou tournée juste avant : rien à comparer. " +
                "Si tu as l'original, utilise « Avec mon original… ».")
        fix(context, currentPath, currentFile, chosen = false) { side -> ImageEdits.decodeUpright(ref, side) }
    }

    /** « Avec mon original… »: the picture picked on the phone ([original], read only, never copied) is the original. */
    suspend fun runWith(context: Context, currentPath: String, original: Uri): Outcome = withContext(Dispatchers.IO) {
        val currentFile = MediaFiles.resolve(context, currentPath)?.takeIf { DataFiles.exists(it) }
            ?: return@withContext Outcome(null, "L'image n'est pas sur ce téléphone.")
        fix(context, currentPath, currentFile, chosen = true) { side -> decodeUri(context, original, side) }
    }

    private fun fix(context: Context, currentPath: String, currentFile: java.io.File, chosen: Boolean, decodeRef: (Int) -> Bitmap?): Outcome =
        try {
            correct(context, currentPath, currentFile, chosen, decodeRef, MAX_SIDE)
        } catch (e: OutOfMemoryError) {
            System.gc()
            correct(context, currentPath, currentFile, chosen, decodeRef, 2560)
        }

    private fun mutable(b: Bitmap): Bitmap =
        if (b.isMutable && b.config == Bitmap.Config.ARGB_8888) b else b.copy(Bitmap.Config.ARGB_8888, true).also { b.recycle() }

    private fun correct(context: Context, currentPath: String, currentFile: java.io.File, chosen: Boolean, decodeRef: (Int) -> Bitmap?, maxSide: Int): Outcome {
        val ref = decodeRef(maxSide) ?: return Outcome(null, if (chosen) "L'original choisi n'est pas lisible." else "La version d'avant n'est pas lisible.")
        val current = ImageEdits.decodeUpright(currentFile, maxSide)
        if (current == null) {
            ref.recycle()
            return Outcome(null, "L'image n'est pas lisible.")
        }
        // A reference much smaller than the picture (an original before a ×4): its pixels would blur it, only the
        // colours are taken, and the picture is corrected in place at its own size.
        val restore = ref.width >= current.width * 0.8
        val before = if (restore) mutable(ref) else ref
        val after = if (restore) current else mutable(current)
        try {
            val why = apply(before, after, restore, chosen)
            if (why != null) return Outcome(null, why)
            val output = if (restore) before else after
            val newPath = ImageEdits.newEditPath(context, currentPath)
            MediaFiles.store(context, newPath) { if (!output.compress(Bitmap.CompressFormat.JPEG, 92, it)) error("Échec de l'encodage.") }
            return Outcome(ImageEdits.Saved(newPath, output.width, output.height), null)
        } finally {
            before.recycle()
            after.recycle()
        }
    }

    /** An upright picture from a picked Uri, at most [maxSide] on its long side. */
    private fun decodeUri(context: Context, uri: Uri, maxSide: Int): Bitmap? = runCatching {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.P) {
            ImageDecoder.decodeBitmap(ImageDecoder.createSource(context.contentResolver, uri)) { decoder, info, _ ->
                decoder.allocator = ImageDecoder.ALLOCATOR_SOFTWARE
                val long = max(info.size.width, info.size.height)
                if (long > maxSide) {
                    val s = maxSide.toFloat() / long
                    decoder.setTargetSize((info.size.width * s).roundToInt().coerceAtLeast(1), (info.size.height * s).roundToInt().coerceAtLeast(1))
                }
            }
        } else {
            val bounds = BitmapFactory.Options().apply { inJustDecodeBounds = true }
            context.contentResolver.openInputStream(uri)?.use { BitmapFactory.decodeStream(it, null, bounds) }
            var sample = 1
            while (max(bounds.outWidth, bounds.outHeight) / (sample * 2) >= maxSide) sample *= 2
            context.contentResolver.openInputStream(uri)?.use { BitmapFactory.decodeStream(it, null, BitmapFactory.Options().apply { inSampleSize = sample }) }
        }
    }.getOrNull()

    /**
     * Corrects [after] against [before]. With [restore], the result goes into [before] (mutable, at its size: the
     * picture's pixels put back where nothing changed); without, into [after] (mutable: only the colour cast removed).
     * The caller recycles both. Null when done, else why not.
     */
    private fun apply(before: Bitmap, after: Bitmap, restore: Boolean, chosen: Boolean): String? {
        if (abs(before.width.toDouble() / before.height - after.width.toDouble() / after.height) / (before.width.toDouble() / before.height) > 0.02)
            return if (chosen) "L'original choisi n'a pas le même cadrage que l'image (recadrée, tournée, ou une autre photo) : rien à comparer."
                else "L'image a été recadrée depuis : rien à comparer."
        val target = if (restore) before else after
        val w = target.width
        val h = target.height
        val scale = MEASURE.toDouble() / max(w, h)
        val lw = max(8, (w * scale).roundToInt())
        val lh = max(8, (h * scale).roundToInt())
        val n = lw * lh
        val o = blur(small(before, lw, lh), lw, lh)
        val r = blur(small(after, lw, lh), lw, lh)

        val keep = BooleanArray(n) { true }
        var a = identity()
        val err = DoubleArray(n)
        for (pass in 0 until 5) {
            a = fit(r, o, keep) ?: break
            for (i in 0 until n) {
                err[i] = distance(a, r, o, i)
                keep[i] = err[i] < CHANGED
            }
        }
        val unchanged = keep.count { it } / n.toDouble()
        var shift = 0.0
        for (i in 0 until n) shift += distance(a, r, r, i)
        shift /= n
        if (unchanged < MIN_UNCHANGED || shift > MAX_SHIFT)
            return "Presque toute l'image a changé depuis l'original (fond, ambiance) : il n'y a rien de sûr à rattraper."

        var m = FloatArray(n) { i -> ((err[i] - CHANGED * 0.6) / (CHANGED * 0.6)).coerceIn(0.0, 1.0).toFloat() }
        m = boxBlur(boxBlur(grow(m, lw, lh), lw, lh), lw, lh)
        if (!restore) m.fill(1f)

        // Row by row at full size: the result scaled to the target, corrected, mixed through the mask (bilinear).
        val scaled = if (after.width == w && after.height == h) after else Bitmap.createScaledBitmap(after, w, h, true)
        try {
            val rowO = IntArray(w)
            val rowR = IntArray(w)
            for (y in 0 until h) {
                target.getPixels(rowO, 0, w, 0, y, w, 1)
                scaled.getPixels(rowR, 0, w, 0, y, w, 1)
                val fy = ((y + 0.5) * lh / h - 0.5).coerceIn(0.0, lh - 1.0)
                val y0 = fy.toInt(); val y1 = minOf(y0 + 1, lh - 1); val ty = (fy - y0).toFloat()
                for (x in 0 until w) {
                    val fx = ((x + 0.5) * lw / w - 0.5).coerceIn(0.0, lw - 1.0)
                    val x0 = fx.toInt(); val x1 = minOf(x0 + 1, lw - 1); val tx = (fx - x0).toFloat()
                    val top = m[y0 * lw + x0] * (1 - tx) + m[y0 * lw + x1] * tx
                    val bottom = m[y1 * lw + x0] * (1 - tx) + m[y1 * lw + x1] * tx
                    val k = top * (1 - ty) + bottom * ty
                    val pr = rowR[x]
                    val r0 = ((pr shr 16) and 255) / 255.0; val g0 = ((pr shr 8) and 255) / 255.0; val b0 = (pr and 255) / 255.0
                    val po = rowO[x]
                    var out = 0xFF shl 24
                    for (c in 0 until 3) {
                        val v = ((a[c][0] * r0 + a[c][1] * g0 + a[c][2] * b0 + a[c][3]) * 255).coerceIn(0.0, 255.0)
                        val orig = (po shr (16 - 8 * c)) and 255
                        val mixed = (orig * (1 - k) + v * k).roundToInt().coerceIn(0, 255)
                        out = out or (mixed shl (16 - 8 * c))
                    }
                    rowO[x] = out
                }
                target.setPixels(rowO, 0, w, 0, y, w, 1)
            }
        } finally {
            if (scaled !== after) scaled.recycle()
        }
        return null
    }

    private fun small(b: Bitmap, lw: Int, lh: Int): FloatArray {
        // Halving steps first, so every pixel counts (a single bilinear step would skip most of them).
        var cur = b
        while (cur.width / 2 >= lw * 2 && cur.height / 2 >= lh * 2) {
            val next = Bitmap.createScaledBitmap(cur, cur.width / 2, cur.height / 2, true)
            if (cur !== b) cur.recycle()
            cur = next
        }
        val s = Bitmap.createBitmap(lw, lh, Bitmap.Config.ARGB_8888)
        Canvas(s).drawBitmap(cur, null, Rect(0, 0, lw, lh), Paint(Paint.FILTER_BITMAP_FLAG))
        if (cur !== b) cur.recycle()
        val px = IntArray(lw * lh)
        s.getPixels(px, 0, lw, 0, 0, lw, lh)
        s.recycle()
        val v = FloatArray(lw * lh * 3)
        for (i in px.indices) {
            v[i * 3] = ((px[i] shr 16) and 255) / 255f
            v[i * 3 + 1] = ((px[i] shr 8) and 255) / 255f
            v[i * 3 + 2] = (px[i] and 255) / 255f
        }
        return v
    }

    private fun blur(v: FloatArray, lw: Int, lh: Int): FloatArray {
        val o = FloatArray(v.size)
        for (y in 0 until lh) for (x in 0 until lw) for (c in 0 until 3) {
            var s = 0f; var k = 0
            for (dy in -1..1) for (dx in -1..1) {
                val xx = x + dx; val yy = y + dy
                if (xx < 0 || yy < 0 || xx >= lw || yy >= lh) continue
                s += v[(yy * lw + xx) * 3 + c]; k++
            }
            o[(y * lw + x) * 3 + c] = s / k
        }
        return o
    }

    private fun boxBlur(m: FloatArray, lw: Int, lh: Int): FloatArray {
        val o = FloatArray(m.size)
        for (y in 0 until lh) for (x in 0 until lw) {
            var s = 0f; var k = 0
            for (dy in -1..1) for (dx in -1..1) {
                val xx = x + dx; val yy = y + dy
                if (xx < 0 || yy < 0 || xx >= lw || yy >= lh) continue
                s += m[yy * lw + xx]; k++
            }
            o[y * lw + x] = s / k
        }
        return o
    }

    private fun grow(m: FloatArray, lw: Int, lh: Int): FloatArray {
        val o = FloatArray(m.size)
        for (y in 0 until lh) for (x in 0 until lw) {
            var best = 0f
            for (dy in -1..1) for (dx in -1..1) {
                val xx = x + dx; val yy = y + dy
                if (xx < 0 || yy < 0 || xx >= lw || yy >= lh) continue
                best = max(best, m[yy * lw + xx])
            }
            o[y * lw + x] = best
        }
        return o
    }

    private fun identity() = arrayOf(doubleArrayOf(1.0, 0.0, 0.0, 0.0), doubleArrayOf(0.0, 1.0, 0.0, 0.0), doubleArrayOf(0.0, 0.0, 1.0, 0.0))

    private fun distance(a: Array<DoubleArray>, from: FloatArray, to: FloatArray, i: Int): Double {
        var s = 0.0
        for (c in 0 until 3) {
            val v = a[c][0] * from[i * 3] + a[c][1] * from[i * 3 + 1] + a[c][2] * from[i * 3 + 2] + a[c][3]
            val d = (v - to[i * 3 + c]) * 255
            s += d * d
        }
        return sqrt(s)
    }

    private fun fit(from: FloatArray, to: FloatArray, keep: BooleanArray): Array<DoubleArray>? {
        var count = 0
        val m = Array(4) { DoubleArray(4) }
        val b = Array(3) { DoubleArray(4) }
        val x = DoubleArray(4)
        for (i in keep.indices) {
            if (!keep[i]) continue
            count++
            x[0] = from[i * 3].toDouble(); x[1] = from[i * 3 + 1].toDouble(); x[2] = from[i * 3 + 2].toDouble(); x[3] = 1.0
            for (j in 0 until 4) {
                for (k in 0 until 4) m[j][k] += x[j] * x[k]
                for (c in 0 until 3) b[c][j] += x[j] * to[i * 3 + c]
            }
        }
        if (count < 50) return null
        val lambda = count * 0.002
        val id = identity()
        for (j in 0 until 4) {
            m[j][j] += lambda
            for (c in 0 until 3) b[c][j] += lambda * id[c][j]
        }
        return Array(3) { c -> solve(m, b[c]) ?: return null }
    }

    private fun solve(m0: Array<DoubleArray>, v: DoubleArray): DoubleArray? {
        val m = Array(4) { m0[it].copyOf() }
        val x = v.copyOf()
        for (col in 0 until 4) {
            var pivot = col
            for (r in col + 1 until 4) if (abs(m[r][col]) > abs(m[pivot][col])) pivot = r
            if (abs(m[pivot][col]) < 1e-12) return null
            if (pivot != col) {
                val t = m[col]; m[col] = m[pivot]; m[pivot] = t
                val tv = x[col]; x[col] = x[pivot]; x[pivot] = tv
            }
            for (r in 0 until 4) {
                if (r == col) continue
                val f = m[r][col] / m[col][col]
                for (k in 0 until 4) m[r][k] -= f * m[col][k]
                x[r] -= f * x[col]
            }
        }
        for (r in 0 until 4) x[r] /= m[r][r]
        return x
    }
}
