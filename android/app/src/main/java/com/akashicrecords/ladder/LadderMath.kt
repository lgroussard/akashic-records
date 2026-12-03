package com.akashicrecords.ladder

import org.json.JSONObject
import java.math.BigDecimal
import java.math.MathContext
import java.math.RoundingMode
import java.time.Instant
import java.time.LocalDateTime
import java.time.OffsetDateTime
import java.time.ZoneOffset
import java.time.format.DateTimeFormatter
import kotlin.math.floor
import kotlin.math.max
import kotlin.math.min
import kotlin.math.pow
import kotlin.math.round
import kotlin.math.sqrt

// The Ladder's economy, ported line for line from the desktop's src/AkashicRecords.Domain/Ladder.cs (LadderState,
// LadderMath): same constants, same formulas, doubles everywhere, the same order of operations. Change both together.
// Times are "ticks" as on the PC: 100 ns units, here counted from 1970-01-01 UTC ([LadderTime]).

/** UTC instants as 100 ns ticks since 1970-01-01, and the JSON form the PC writes ("yyyy-MM-ddTHH:mm:ss.fffffffZ"). */
object LadderTime {
    const val TICKS_PER_SECOND = 10_000_000L
    private val FORMAT = DateTimeFormatter.ofPattern("yyyy-MM-dd'T'HH:mm:ss")

    fun now(): Long = fromInstant(Instant.now())

    fun fromInstant(i: Instant): Long = i.epochSecond * TICKS_PER_SECOND + i.nano / 100

    fun toInstant(ticks: Long): Instant =
        Instant.ofEpochSecond(Math.floorDiv(ticks, TICKS_PER_SECOND), Math.floorMod(ticks, TICKS_PER_SECOND) * 100)

    fun format(ticks: Long): String {
        val seconds = Math.floorDiv(ticks, TICKS_PER_SECOND)
        val fraction = Math.floorMod(ticks, TICKS_PER_SECOND)
        return LocalDateTime.ofEpochSecond(seconds, 0, ZoneOffset.UTC).format(FORMAT) + "." + fraction.toString().padStart(7, '0') + "Z"
    }

    /** Reads an ISO time (offset or "Z"; none = UTC, as the PC's AssumeUniversal); null when unreadable. */
    fun parse(text: String): Long? {
        val s = text.trim()
        runCatching { return fromInstant(Instant.parse(s)) }
        runCatching { return fromInstant(OffsetDateTime.parse(s).toInstant()) }
        runCatching { return fromInstant(LocalDateTime.parse(s).toInstant(ZoneOffset.UTC)) }
        return null
    }
}

/**
 * The economy of a game at one instant ([asOf], UTC ticks). JSON (LadderGame.State, the PC reads and writes the same):
 * {"v":1,"asOf":"2026-12-03T10:00:00.0000000Z","balance":0.0,"earned":0.0,"roundEarned":0.0,"round":0,
 *  "memoire":0,"clicks":0,"owned":[0,0,...]}
 */
class LadderState(
    var asOf: Long = 0L,
    /** What can be spent. */
    var balance: Double = 0.0,
    /** Everything ever earned (the score). */
    var earned: Double = 0.0,
    /** Earned since the current round started: drives the stages. */
    var roundEarned: Double = 0.0,
    /** Rounds completed (0 during the first one). */
    var round: Int = 0,
    /** « Mémoire » points: the income multiplier. */
    var memoire: Long = 0,
    var clicks: Long = 0,
    /** Owned count per tool global index (missing = 0). */
    val owned: MutableList<Int> = mutableListOf(),
) {
    fun ownedOf(index: Int): Int = if (index < owned.size) owned[index] else 0

    fun copy(): LadderState = LadderState(asOf, balance, earned, roundEarned, round, memoire, clicks, owned.toMutableList())

    // ---- JSON by hand: the same text as the PC (its double "R" form, invariant numbers).

    fun toJson(): String {
        fun n(d: Double) = if (d.isFinite()) LadderNumbers.roundTrip(d) else "0"
        return "{\"v\":1,\"asOf\":\"" + LadderTime.format(asOf) +
            "\",\"balance\":" + n(balance) + ",\"earned\":" + n(earned) + ",\"roundEarned\":" + n(roundEarned) +
            ",\"round\":" + round + ",\"memoire\":" + memoire + ",\"clicks\":" + clicks +
            ",\"owned\":[" + owned.joinToString(",") + "]}"
    }

    companion object {
        fun new(nowTicks: Long) = LadderState(asOf = nowTicks)

        /** Reads the JSON; anything missing or unreadable gives a fresh state at [fallbackNow]. */
        fun fromJson(json: String?, fallbackNow: Long): LadderState {
            if (json.isNullOrBlank()) return new(fallbackNow)
            return try {
                val r = JSONObject(json)
                fun d(k: String): Double = (r.opt(k) as? Number)?.toDouble() ?: 0.0
                fun l(k: String): Long = (r.opt(k) as? Number)?.toDouble()?.toLong() ?: 0L
                val asOf = (r.opt("asOf") as? String)?.let { LadderTime.parse(it) } ?: fallbackNow
                val owned = mutableListOf<Int>()
                r.optJSONArray("owned")?.let { a ->
                    for (i in 0 until a.length()) owned.add(((a.opt(i) as? Number)?.toDouble()?.toInt() ?: 0).coerceAtLeast(0))
                }
                LadderState(
                    asOf = asOf, balance = max(0.0, d("balance")), earned = max(0.0, d("earned")), roundEarned = max(0.0, d("roundEarned")),
                    round = max(0L, l("round")).toInt(), memoire = max(0L, l("memoire")), clicks = max(0L, l("clicks")), owned = owned,
                )
            } catch (e: org.json.JSONException) {
                new(fallbackNow)
            }
        }
    }
}

/**
 * The game's arithmetic, pure (no clock, no storage, no UI), the PC's LadderMath line for line.
 * (i = tool global index, n = owned of tool i, r = rounds completed, k = stage 1..15, m = Mémoire):
 *   cost(i, n)        = Cost0 * CostStep^i * CostGrowth^n
 *   output(i)         = Rate0 * RateStep^i                                 per second per unit
 *   multiplier        = 1 + MemoireBonus * m
 *   income            = (BaseIncome + Σ n_i * output(i)) * multiplier      per second
 *   click             = (ClickBase + ClickShare * income)                  per click
 *   threshold(r, 1)   = 0;  threshold(r, k) = StageBase * StageStep^(k-2) * RoundStep^r   (roundEarned needed)
 *   stageReached      = the highest k with roundEarned >= threshold(r, k)
 *   memoireGain       = max(1, floor(MemoirePerRound * sqrt(roundEarned / threshold(r, 15))))
 *   auto-buy          = the cheapest next unit among the tools that exist (ties: the lower index)
 *   offline           = at most OfflineCap seconds are counted when a device opens the game
 */
object LadderMath {
    const val STAGES = 15
    const val TIER_SIZE = 5

    const val BASE_INCOME = 1.0
    const val COST0 = 15.0
    const val COST_STEP = 10.0
    const val COST_GROWTH = 1.15
    const val RATE0 = 0.5
    const val RATE_STEP = 10.0
    const val MEMOIRE_BONUS = 0.02
    const val CLICK_BASE = 1.0
    const val CLICK_SHARE = 0.05
    const val STAGE_BASE = 60.0
    const val STAGE_STEP = 2.6
    const val ROUND_STEP = 1000.0
    const val MEMOIRE_PER_ROUND = 10.0
    const val OFFLINE_CAP = 24 * 3600.0

    /** Purchases made by one [advance] at most (a very long absence cannot loop forever). */
    const val MAX_PURCHASES_PER_ADVANCE = 100_000

    fun cost(index: Int, owned: Int): Double = COST0 * COST_STEP.pow(index) * COST_GROWTH.pow(owned)

    fun output(index: Int): Double = RATE0 * RATE_STEP.pow(index)

    fun multiplier(s: LadderState): Double = 1.0 + MEMOIRE_BONUS * s.memoire

    /** Income per second with [toolCount] tools existing (the owned counts of others are ignored). */
    fun income(s: LadderState, toolCount: Int): Double {
        var sum = BASE_INCOME
        for (i in 0 until toolCount) sum += s.ownedOf(i) * output(i)
        return sum * multiplier(s)
    }

    fun clickValue(s: LadderState, toolCount: Int): Double = CLICK_BASE + CLICK_SHARE * income(s, toolCount)

    fun threshold(round: Int, stage: Int): Double =
        if (stage <= 1) 0.0 else STAGE_BASE * STAGE_STEP.pow(stage - 2) * ROUND_STEP.pow(round)

    fun stageReached(s: LadderState): Int {
        var k = 1
        while (k < STAGES && s.roundEarned >= threshold(s.round, k + 1)) k++
        return k
    }

    /** Share (0..1) of the way from the reached stage to the next one (1 at the last stage). */
    fun stageProgress(s: LadderState): Double {
        val k = stageReached(s)
        if (k >= STAGES) return 1.0
        val from = threshold(s.round, k)
        val to = threshold(s.round, k + 1)
        return ((s.roundEarned - from) / (to - from)).coerceIn(0.0, 1.0)
    }

    fun memoireGain(s: LadderState): Long =
        max(1L, floor(MEMOIRE_PER_ROUND * sqrt(s.roundEarned / threshold(s.round, STAGES))).toLong())

    /** The next automatic purchase: (index, cost), or (-1, 0) when no tool exists. */
    fun cheapest(s: LadderState, toolCount: Int): Pair<Int, Double> {
        var best = -1
        var bestCost = 0.0
        for (i in 0 until toolCount) {
            val c = cost(i, s.ownedOf(i))
            if (best < 0 || c < bestCost) { best = i; bestCost = c }
        }
        return best to bestCost
    }

    /** Buys one unit of tool [index] if the balance allows; true when bought. */
    fun buy(s: LadderState, index: Int): Boolean {
        val c = cost(index, s.ownedOf(index))
        if (s.balance < c) return false
        s.balance = max(0.0, s.balance - c)
        while (s.owned.size <= index) s.owned.add(0)
        s.owned[index]++
        return true
    }

    private fun earn(s: LadderState, amount: Double) {
        s.balance += amount
        s.earned += amount
        s.roundEarned += amount
    }

    /** A click: adds [clickValue]; returns it. */
    fun click(s: LadderState, toolCount: Int): Double {
        val v = clickValue(s, toolCount)
        earn(s, v)
        s.clicks++
        return v
    }

    /**
     * Moves the state [seconds] forward (income, and with [autoBuy] the cheapest purchase as soon as it is affordable,
     * at the exact second it becomes so). asOf moves by the same amount. Returns the number of purchases.
     */
    fun advance(s: LadderState, toolCount: Int, seconds: Double, autoBuy: Boolean = true): Int {
        if (!(seconds > 0)) return 0
        var remaining = seconds
        var bought = 0
        while (bought < MAX_PURCHASES_PER_ADVANCE) {
            val rate = income(s, toolCount)
            if (autoBuy && toolCount > 0) {
                val (index, cost) = cheapest(s, toolCount)
                if (s.balance >= cost) { buy(s, index); bought++; continue }
                if (rate > 0) {
                    val wait = (cost - s.balance) / rate
                    if (wait <= remaining) {
                        earn(s, rate * wait)
                        remaining -= wait
                        if (s.balance < cost) s.balance = cost // rounding: the wait was computed to reach it exactly
                        buy(s, index)
                        bought++
                        continue
                    }
                }
            }
            earn(s, rate * remaining)
            remaining = 0.0
            break
        }
        if (remaining > 0) earn(s, income(s, toolCount) * remaining) // purchase cap reached: the rest at the last rate
        // Math.Round on the PC: to even at .5, as Kotlin's round.
        s.asOf += round(seconds * LadderTime.TICKS_PER_SECOND).toLong()
        return bought
    }

    /**
     * Brings the state to [nowTicks]: the time since asOf (never negative, at most [OFFLINE_CAP]) times [speed]
     * (1 in normal play; a test may speed time up) is played, then asOf = now. Returns the seconds played.
     */
    fun catchUp(s: LadderState, toolCount: Int, nowTicks: Long, speed: Double = 1.0, autoBuy: Boolean = true): Double {
        val elapsed = (nowTicks - s.asOf).toDouble() / LadderTime.TICKS_PER_SECOND
        val played = min(max(0.0, elapsed), OFFLINE_CAP) * max(0.0, speed)
        advance(s, toolCount, played, autoBuy)
        s.asOf = nowTicks
        return played
    }

    /** A new game does not run until what it shows is there: the 15 stages written, the first picture made and the
     *  first tier of tools named with all their icons. Until then no time is played (asOf stays now), no click, no
     *  purchase. A game already under way (a round closed, anything earned) is never stopped again. Same as the PC. */
    fun ready(s: LadderState, stagesWritten: Int, firstPicture: Boolean, firstTierNamed: Int, firstTierIcons: Int): Boolean =
        s.round > 0 || s.earned > 0 ||
            (stagesWritten >= STAGES && firstPicture && firstTierNamed >= TIER_SIZE && firstTierIcons >= TIER_SIZE)

    /** While not [ready]: the state waits at `nowTicks`, nothing is played. */
    fun wait(s: LadderState, nowTicks: Long) { s.asOf = nowTicks }

    /** True when the round can close: its last stage is reached and its last picture is there. */
    fun roundComplete(s: LadderState, lastPictureReady: Boolean): Boolean = stageReached(s) >= STAGES && lastPictureReady

    /** Closes the round: Mémoire gained, next round from stage 1. Balance, score and tools are kept. */
    fun closeRound(s: LadderState): Long {
        val gain = memoireGain(s)
        s.memoire += gain
        s.round++
        s.roundEarned = 0.0
        return gain
    }

    /** How many tool tiers the game should have now: one per round played, the current one included. */
    fun tiersWanted(s: LadderState): Int = s.round + 1

    /** Which stage's picture to show: the highest reached stage whose picture exists, the chain being unbroken from
     *  stage 1 ([ready] = stages with a picture this round). 0 = none yet. */
    fun shownStage(s: LadderState, ready: Set<Int>): Int {
        val reached = stageReached(s)
        var shown = 0
        var k = 1
        while (k <= reached && k in ready) { shown = k; k++ }
        return shown
    }

    /** The next picture to make this round (the chain: stage k needs k-1), looking [ahead] stages past the reached
     *  one; 0 when nothing is needed. */
    fun nextPictureToMake(s: LadderState, ready: Set<Int>, ahead: Int = 2): Int {
        val limit = min(STAGES, stageReached(s) + ahead)
        for (k in 1..limit) if (k !in ready) return k
        return 0
    }

    /** A number as shown: "1 234", "12,35 k", "4,56 M", "7,89 Md", then 1,23e21 (the PC's fr-FR formats). */
    fun format(value: Double): String {
        var v = floor(max(0.0, value) * 10) / 10
        if (v < 10) return LadderNumbers.fixed(v, 1)
        if (v < 10_000) return LadderNumbers.grouped(floor(v))
        val units = arrayOf("k", "M", "Md", "Bn", "Bd", "Tn")
        if (v >= 1e21) return LadderNumbers.scientific(v)
        var u = -1
        while (v >= 1000 && u < units.size - 1) { v /= 1000; u++ }
        return LadderNumbers.fixed(v, if (v < 100) 2 else 1) + " " + units[u]
    }
}

/** The number texts of .NET the PC writes or shows, rebuilt exactly. */
internal object LadderNumbers {
    /** double.ToString("R", invariant): the shortest digits that read back to [d]; scientific ("1E+17", "1E-05")
     *  from 1e17 up and below 1e-4. */
    fun roundTrip(d: Double): String {
        if (d == 0.0) return if (1.0 / d < 0) "-0" else "0"
        val exact = BigDecimal(d)
        var digits = exact
        for (p in 1..17) {
            val r = exact.round(MathContext(p, RoundingMode.HALF_EVEN))
            if (r.toDouble() == d) { digits = r; break }
        }
        val stripped = digits.stripTrailingZeros()
        val unscaled = stripped.unscaledValue().abs().toString()
        val exponent = unscaled.length - 1 - stripped.scale() // of the first digit
        val sign = if (d < 0) "-" else ""
        if (exponent >= 17 || exponent < -4) {
            val mantissa = if (unscaled.length == 1) unscaled else unscaled[0] + "." + unscaled.substring(1)
            val e = kotlin.math.abs(exponent).toString().padStart(2, '0')
            return sign + mantissa + "E" + (if (exponent < 0) "-" else "+") + e
        }
        return sign + stripped.abs().toPlainString()
    }

    // .NET's custom formats read a double to 15 significant digits first, then round half away from zero.
    private fun fifteen(v: Double): BigDecimal = BigDecimal(v).round(MathContext(15, RoundingMode.HALF_EVEN))

    /** v.ToString("0.#…" with [decimals] optional decimals, fr-FR): "1,5", "12", "12,35". */
    fun fixed(v: Double, decimals: Int): String {
        val r = fifteen(v).setScale(decimals, RoundingMode.HALF_UP).stripTrailingZeros()
        val plain = (if (r.scale() < 0) r.setScale(0) else r).toPlainString()
        return plain.replace('.', ',')
    }

    /** v.ToString("#,0", fr-FR) with its narrow spaces as plain ones: "1 234". */
    fun grouped(v: Double): String {
        val whole = fifteen(v).setScale(0, RoundingMode.HALF_UP).toBigInteger().toString()
        val b = StringBuilder()
        for (i in whole.indices) {
            if (i > 0 && (whole.length - i) % 3 == 0) b.append(' ')
            b.append(whole[i])
        }
        return b.toString()
    }

    /** v.ToString("0.00e0", fr-FR): "1,23e21". */
    fun scientific(v: Double): String {
        val r = fifteen(v).round(MathContext(3, RoundingMode.HALF_UP))
        val unscaled = r.unscaledValue().toString().padEnd(3, '0')
        val exponent = r.precision() - 1 - r.scale()
        return unscaled[0] + "," + unscaled.substring(1, 3) + "e" + exponent
    }
}
