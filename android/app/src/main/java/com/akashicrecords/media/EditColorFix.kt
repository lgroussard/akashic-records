package com.akashicrecords.media

import android.content.Context
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.graphics.Canvas
import android.graphics.ImageDecoder
import android.graphics.Paint
import android.graphics.Rect
import android.net.Uri
import android.os.Build
import com.akashicrecords.slot.DataFiles
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import java.io.File
import kotlin.math.abs
import kotlin.math.cbrt
import kotlin.math.max
import kotlin.math.pow
import kotlin.math.roundToInt
import kotlin.math.sqrt

/**
 * « Rattraper les couleurs », the phone's copy of the PC's EditColorFix in its "asked" form
 * (src/AkashicRecords.App/Sync/EditColorFix.cs, same rules and numbers): the picture is lined up with its original —
 * found inside it when the original is a wider photo — and the colour cast the AI gave the parts that did not change is
 * measured and removed from the whole picture, the original's own pixels put back where nothing changed. When the
 * picture no longer lines up (a redrawn pose or scene), it takes the original's colours overall. New AI edits get the
 * correction on the PC; this is for pictures edited before, on demand.
 */
object EditColorFix {
    private const val MEASURE = 192
    private const val CHANGED = 22.0 // the "asked" measure (the PC's automatic step uses 14)
    private const val MIN_UNCHANGED = 0.30
    private const val MAX_SIDE = 4096

    /** The saved edit, or why nothing was done; [approximate] when only the overall colours could be taken. */
    class Outcome(val saved: ImageEdits.Saved?, val why: String?, val approximate: Boolean = false)

    /** Against the earliest version of the same framing found on this phone. */
    suspend fun run(context: Context, currentPath: String): Outcome = withContext(Dispatchers.IO) {
        val currentFile = MediaFiles.resolve(context, currentPath) ?: return@withContext Outcome(null, "L'image n'est pas sur ce téléphone.")
        val (cw, ch) = ImageEdits.uprightSize(currentFile) ?: return@withContext Outcome(null, "L'image n'est pas lisible.")
        val ratio = cw.toDouble() / ch
        var reference: File? = null
        var path = currentPath
        for (step in 0 until 100) {
            if (!ImageEdits.isEdited(path)) break
            val previous = ImageEdits.previousOf(context, path) ?: break
            val file = MediaFiles.resolve(context, previous)?.takeIf { DataFiles.exists(it) } ?: break
            val (pw, ph) = ImageEdits.uprightSize(file) ?: break
            if (abs(pw.toDouble() / ph - ratio) / ratio > 0.02) break
            reference = file
            path = previous
        }
        val ref = reference ?: return@withContext Outcome(null,
            "La version d'avant n'est pas sur ce téléphone, ou l'image a été recadrée ou tournée juste avant : rien à comparer. " +
                "Si tu as l'original, utilise « Avec mon original… ».")
        fix(context, currentPath, currentFile) { side -> ImageEdits.decodeUpright(ref, side) }
    }

    /** « Avec mon original… » with a picture of Akashic ([original], a file on this phone or fetched from the hub). */
    suspend fun runWithFile(context: Context, currentPath: String, original: File): Outcome = withContext(Dispatchers.IO) {
        val currentFile = MediaFiles.resolve(context, currentPath)?.takeIf { DataFiles.exists(it) }
            ?: return@withContext Outcome(null, "L'image n'est pas sur ce téléphone.")
        fix(context, currentPath, currentFile) { side -> ImageEdits.decodeUpright(original, side) }
    }

    /** « Avec mon original… » with a picture of the phone's gallery (read only, never copied). */
    suspend fun runWith(context: Context, currentPath: String, original: Uri): Outcome = withContext(Dispatchers.IO) {
        val currentFile = MediaFiles.resolve(context, currentPath)?.takeIf { DataFiles.exists(it) }
            ?: return@withContext Outcome(null, "L'image n'est pas sur ce téléphone.")
        fix(context, currentPath, currentFile) { side -> decodeUri(context, original, side) }
    }

    private fun fix(context: Context, currentPath: String, currentFile: File, decodeRef: (Int) -> Bitmap?): Outcome =
        try {
            correct(context, currentPath, currentFile, decodeRef, MAX_SIDE)
        } catch (e: OutOfMemoryError) {
            System.gc()
            correct(context, currentPath, currentFile, decodeRef, 2560)
        }

    private fun correct(context: Context, currentPath: String, currentFile: File, decodeRef: (Int) -> Bitmap?, maxSide: Int): Outcome {
        val ref = decodeRef(maxSide) ?: return Outcome(null, "L'original n'est pas lisible.")
        val cur = ImageEdits.decodeUpright(currentFile, maxSide)
        if (cur == null) {
            ref.recycle()
            return Outcome(null, "L'image n'est pas lisible.")
        }
        try {
            var approximate = false
            val output = if (abs(ref.width.toDouble() / ref.height - cur.width.toDouble() / cur.height) / (ref.width.toDouble() / ref.height) > 0.02) {
                // The picture is a crop of the original (a wider photo): found in it, that part is the original.
                val part = locate(ref, cur)
                val inPart = part?.let { r ->
                    val region = Bitmap.createBitmap(ref, r.left, r.top, r.width(), r.height())
                    try { aligned(region, cur) } finally { if (region !== ref) region.recycle() }
                }
                inPart ?: transfer(ref, cur).also { approximate = true }
            } else {
                aligned(ref, cur) ?: transfer(ref, cur).also { approximate = true }
            }
            try {
                val newPath = ImageEdits.newEditPath(context, currentPath)
                MediaFiles.store(context, newPath) { if (!output.compress(Bitmap.CompressFormat.JPEG, 92, it)) error("Échec de l'encodage.") }
                return Outcome(ImageEdits.Saved(newPath, output.width, output.height), null, approximate)
            } finally {
                output.recycle()
            }
        } finally {
            ref.recycle()
            cur.recycle()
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
     * The picture corrected against an original of the same framing (a new bitmap; the inputs are left as they are),
     * or null when it does not line up. An original much smaller than the picture (before a ×4) only gives its
     * colours: the picture keeps its size, nothing of the original is put back.
     */
    private fun aligned(before: Bitmap, after: Bitmap): Bitmap? {
        val restore = before.width >= after.width * 0.8
        val w = if (restore) before.width else after.width
        val h = if (restore) before.height else after.height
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
        if (keep.count { it } / n.toDouble() < MIN_UNCHANGED) return null

        var m = FloatArray(n) { i -> ((err[i] - CHANGED * 0.6) / (CHANGED * 0.6)).coerceIn(0.0, 1.0).toFloat() }
        m = boxBlur(boxBlur(grow(m, lw, lh), lw, lh), lw, lh)
        if (!restore) m.fill(1f)

        // Row by row at full size: the result scaled to the target, corrected, mixed through the mask (bilinear).
        val target = (if (restore) before else after).copy(Bitmap.Config.ARGB_8888, true)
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
        return target
    }

    /** Where [picture] sits in [reference] (the wider original), or null: as on the PC (EditColorFix.Locate). */
    private fun locate(reference: Bitmap, picture: Bitmap): Rect? {
        val aspect = picture.width.toDouble() / picture.height
        var bestScore = -2.0; var bestX = 0.0; var bestY = 0.0; var bestH = 0.0
        for (side in intArrayOf(96, 192, 384)) {
            val scale = side.toDouble() / max(reference.width, reference.height)
            val rw = max(8, (reference.width * scale).toInt()); val rh = max(8, (reference.height * scale).toInt())
            val r = grayOf(reference, rw, rh)
            val coarse = side == 96
            val heights = mutableListOf<Int>()
            if (coarse) { var th = rh / 4.0; while (th <= rh) { heights.add(th.toInt()); th *= 1.05 } }
            else for (d in -2..2) heights.add((bestH * rh * 1.02.pow(d)).roundToInt())
            for (th in heights.distinct()) {
                val tw = (th * aspect).roundToInt()
                if (tw < 6 || th < 6 || tw > rw || th > rh) continue
                val t = grayOf(picture, tw, th)
                normalise(t)
                var x0 = 0; var x1 = rw - tw; var y0 = 0; var y1 = rh - th
                if (!coarse) {
                    val cx = (bestX * rw).roundToInt(); val cy = (bestY * rh).roundToInt()
                    x0 = max(0, cx - 3); x1 = minOf(rw - tw, cx + 3); y0 = max(0, cy - 3); y1 = minOf(rh - th, cy + 3)
                }
                val step = max(1, minOf(tw, th) / 24)
                for (y in y0..y1) for (x in x0..x1) {
                    var sr = 0.0; var srr = 0.0; var srt = 0.0; var k = 0
                    var j = 0
                    while (j < th) {
                        var i = 0
                        while (i < tw) {
                            val av = r[(y + j) * rw + x + i].toDouble(); val bv = t[j * tw + i].toDouble()
                            sr += av; srr += av * av; srt += av * bv; k++
                            i += step
                        }
                        j += step
                    }
                    val mean = sr / k
                    val sd = sqrt(max(1e-9, srr / k - mean * mean))
                    val score = srt / k / sd
                    if (score > bestScore) { bestScore = score; bestX = x.toDouble() / rw; bestY = y.toDouble() / rh; bestH = th.toDouble() / rh }
                }
            }
            if (coarse && bestScore < 0.3) return null
        }
        if (bestScore < 0.45) return null
        val height = (bestH * reference.height).roundToInt(); val width = (height * aspect).roundToInt()
        if (width < 8 || height < 8 || width > reference.width || height > reference.height) return null
        val left = (bestX * reference.width).roundToInt().coerceIn(0, reference.width - width)
        val top = (bestY * reference.height).roundToInt().coerceIn(0, reference.height - height)
        return Rect(left, top, left + width, top + height)
    }

    private fun grayOf(b: Bitmap, w: Int, h: Int): FloatArray {
        val v = small(b, w, h)
        return FloatArray(w * h) { i -> 0.3f * v[i * 3] + 0.59f * v[i * 3 + 1] + 0.11f * v[i * 3 + 2] }
    }

    private fun normalise(t: FloatArray) {
        var s = 0.0; var ss = 0.0
        for (v in t) { s += v; ss += v * v }
        val mean = s / t.size
        val sd = sqrt(max(1e-9, ss / t.size - mean * mean))
        for (i in t.indices) t[i] = ((t[i] - mean) / sd).toFloat()
    }

    /** The picture with the original's colours overall (Lab mean and spread per channel), as on the PC (TransferColours). */
    private fun transfer(before: Bitmap, after: Bitmap): Bitmap {
        fun stats(b: Bitmap): Pair<DoubleArray, DoubleArray> {
            val scale = MEASURE * 2.0 / max(b.width, b.height)
            val v = small(b, max(8, (b.width * scale).toInt()), max(8, (b.height * scale).toInt()))
            val n = v.size / 3
            val sum = DoubleArray(3); val sq = DoubleArray(3)
            for (i in 0 until n) {
                val lab = toLab(v[i * 3].toDouble(), v[i * 3 + 1].toDouble(), v[i * 3 + 2].toDouble())
                for (c in 0 until 3) { sum[c] += lab[c]; sq[c] += lab[c] * lab[c] }
            }
            val mean = DoubleArray(3) { sum[it] / n }
            return mean to DoubleArray(3) { sqrt(max(1e-6, sq[it] / n - mean[it] * mean[it])) }
        }
        val (mo, so) = stats(before)
        val (mr, sr) = stats(after)
        val gain = DoubleArray(3) { (so[it] / sr[it]).coerceIn(0.5, 2.0) }
        val out = after.copy(Bitmap.Config.ARGB_8888, true)
        val w = out.width
        val row = IntArray(w)
        for (y in 0 until out.height) {
            out.getPixels(row, 0, w, 0, y, w, 1)
            for (x in 0 until w) {
                val p = row[x]
                val lab = toLab(((p shr 16) and 255) / 255.0, ((p shr 8) and 255) / 255.0, (p and 255) / 255.0)
                for (c in 0 until 3) lab[c] = (lab[c] - mr[c]) * gain[c] + mo[c]
                row[x] = fromLab(lab[0], lab[1], lab[2])
            }
            out.setPixels(row, 0, w, 0, y, w, 1)
        }
        return out
    }

    private fun linear(c: Double) = if (c <= 0.04045) c / 12.92 else ((c + 0.055) / 1.055).pow(2.4)
    private fun gamma(c: Double) = if (c <= 0.0031308) 12.92 * c else 1.055 * c.pow(1 / 2.4) - 0.055

    private fun toLab(r0: Double, g0: Double, b0: Double): DoubleArray {
        val r = linear(r0); val g = linear(g0); val b = linear(b0)
        val x = (0.4124 * r + 0.3576 * g + 0.1805 * b) / 0.95047
        val y = 0.2126 * r + 0.7152 * g + 0.0722 * b
        val z = (0.0193 * r + 0.1192 * g + 0.9505 * b) / 1.08883
        fun f(t: Double) = if (t > 0.008856) cbrt(t) else 7.787 * t + 16.0 / 116
        val fx = f(x); val fy = f(y); val fz = f(z)
        return doubleArrayOf(116 * fy - 16, 500 * (fx - fy), 200 * (fy - fz))
    }

    private fun fromLab(l: Double, a: Double, bb: Double): Int {
        val fy = (l + 16) / 116; val fx = fy + a / 500; val fz = fy - bb / 200
        fun inv(t: Double) = if (t * t * t > 0.008856) t * t * t else (t - 16.0 / 116) / 7.787
        val x = inv(fx) * 0.95047; val y = inv(fy); val z = inv(fz) * 1.08883
        fun to(v: Double) = (gamma(v.coerceIn(0.0, 1.0)) * 255).roundToInt().coerceIn(0, 255)
        val r = to(3.2406 * x - 1.5372 * y - 0.4986 * z)
        val g = to(-0.9689 * x + 1.8758 * y + 0.0415 * z)
        val b = to(0.0557 * x - 0.2040 * y + 1.0570 * z)
        return (0xFF shl 24) or (r shl 16) or (g shl 8) or b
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
