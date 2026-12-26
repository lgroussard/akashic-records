package com.akashicrecords.references

import kotlin.math.ceil
import kotlin.random.Random

/** Which pictures a sketch session shows. Same rules on the PC (Domain/Sketch.cs): change both. Pure: unit-tested. */
object SketchDraw {
    val DURATIONS = listOf(30, 120, 300)
    const val DEFAULT_COUNT = 10
    const val MAX_COUNT = 50

    /**
     * Up to [count] of [images], none twice: those never seen first, then those seen the longest ago, by day (within a
     * day, chance decides: a second round is not the first one again). [lastSeen]: the stored date text, null = never.
     * The ones kept are shown in a random order. Fewer pictures than asked: all of them.
     */
    fun <T> pick(images: List<T>, lastSeen: (T) -> String?, count: Int, random: Random = Random.Default): List<T> =
        images.map { Triple(it, lastSeen(it)?.take(10).orEmpty(), random.nextDouble()) }
            .sortedWith(compareBy({ it.second }, { it.third }))
            .take(count.coerceAtLeast(0)).map { it.first }.shuffled(random)

    /** « 30 s », « 2 min ». */
    fun durationText(seconds: Int) = if (seconds < 60) "$seconds s" else "${seconds / 60} min"

    fun countText(images: Int) = if (images == 1) "1 image" else "$images images"

    /** « 10 images de 2 min : 20 minutes ». */
    fun planText(images: Int, seconds: Int): String {
        val total = images * seconds
        val length = when {
            total < 60 -> "$total secondes"
            total % 60 != 0 -> "${total / 60} min ${total % 60} s"
            total == 60 -> "1 minute"
            else -> "${total / 60} minutes"
        }
        return "${countText(images)} de ${durationText(seconds)} : $length"
    }

    /** The line under the choices: how many pictures there are, and what happens when there are too few. */
    fun poolText(available: Int, asked: Int): String = when {
        available == 0 -> "Aucune image dans ces tableaux."
        available < asked -> "${countText(available)} dans ces tableaux : la séance en montrera $available, sans répétition."
        else -> "${countText(available)} dans ces tableaux. Celles que tu n'as pas vues depuis longtemps passent d'abord."
    }
}

/**
 * The time of one picture, on a [clock] in milliseconds that only goes forward. Paused, it stands still. [spent]: what
 * had already gone (the screen made again by a rotation).
 */
class SketchTimer(seconds: Int, spent: Long = 0, private val clock: () -> Long) {
    private val length = seconds * 1000L
    private var before = spent // time counted up to the last pause
    private var since: Long? = clock() // when it last started running (null: paused)

    val paused get() = since == null
    val elapsed: Long get() = (before + (since?.let { (clock() - it).coerceAtLeast(0) } ?: 0)).coerceAtMost(length)
    val remaining: Long get() = length - elapsed
    val fraction: Float get() = if (length <= 0) 1f else elapsed.toFloat() / length
    val done get() = remaining <= 0

    /** « 1:12 »: whole seconds left, 0:00 only once it is over. */
    val text: String
        get() {
            val left = ceil(remaining / 1000.0).toInt()
            return "${left / 60}:${(left % 60).toString().padStart(2, '0')}"
        }

    fun pause() { before = elapsed; since = null }

    fun resume() { if (since == null) since = clock() }

    /** The next picture: the whole time again. Still paused if it was. */
    fun restart() { before = 0; if (since != null) since = clock() }
}
