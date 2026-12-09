package com.akashicrecords.style

import kotlin.math.abs
import kotlin.math.max
import kotlin.math.min
import kotlin.math.pow
import kotlin.math.roundToInt

// « Personnalisation » (docs/look-tweaks/SPEC.md), the parts with no Android in them, so the JVM tests reach them
// (LookColorsTest): colours as ARGB Ints, the WCAG contrast, the derived tones (§4), the refusal rule, the colours taken
// from a photo (§5), and the rows → values → draft logic (§1–§3). The PC applies the same formulas.

/** Colour maths on 0xAARRGGBB Ints (alpha ignored, colours are opaque). */
object LookColors {
    const val WHITE: Int = 0xFFFFFFFF.toInt()
    const val BLACK: Int = 0xFF000000.toInt()
    /** The dark choice of onAccent (§4). */
    const val NEAR_BLACK: Int = 0xFF1A1A1A.toInt()

    fun rgb(r: Int, g: Int, b: Int): Int = (0xFF shl 24) or (r.coerceIn(0, 255) shl 16) or (g.coerceIn(0, 255) shl 8) or b.coerceIn(0, 255)
    fun red(c: Int) = (c shr 16) and 0xFF
    fun green(c: Int) = (c shr 8) and 0xFF
    fun blue(c: Int) = c and 0xFF

    /** "#RRGGBB" → colour; anything else → null (a bad value is ignored, §3). */
    fun parse(hex: String): Int? {
        val h = hex.trim()
        if (h.length != 7 || h[0] != '#') return null
        val v = h.substring(1).toLongOrNull(16) ?: return null
        return (0xFF000000L or v).toInt()
    }

    fun hex(c: Int): String = "#%02X%02X%02X".format(red(c), green(c), blue(c))

    /** Linear mix in sRGB space: t = 0 → a, t = 1 → b. */
    fun mix(a: Int, b: Int, t: Double): Int {
        val k = t.coerceIn(0.0, 1.0)
        fun ch(x: Int, y: Int) = (x + (y - x) * k).roundToInt()
        return rgb(ch(red(a), red(b)), ch(green(a), green(b)), ch(blue(a), blue(b)))
    }

    /** WCAG 2.x relative luminance. */
    fun luminance(c: Int): Double {
        fun lin(v: Int): Double {
            val s = v / 255.0
            return if (s <= 0.04045) s / 12.92 else ((s + 0.055) / 1.055).pow(2.4)
        }
        return 0.2126 * lin(red(c)) + 0.7152 * lin(green(c)) + 0.0722 * lin(blue(c))
    }

    /** WCAG 2.x contrast ratio, 1 to 21. */
    fun contrast(a: Int, b: Int): Double {
        val la = luminance(a)
        val lb = luminance(b)
        return (max(la, lb) + 0.05) / (min(la, lb) + 0.05)
    }

    /** HSL lightness, 0 to 1. */
    fun lightness(c: Int): Double = (max(red(c), max(green(c), blue(c))) + min(red(c), min(green(c), blue(c)))) / 510.0

    /** HSL saturation, 0 to 1. */
    fun saturation(c: Int): Double {
        val mx = max(red(c), max(green(c), blue(c))) / 255.0
        val mn = min(red(c), min(green(c), blue(c))) / 255.0
        if (mx == mn) return 0.0
        val l = (mx + mn) / 2
        val d = mx - mn
        return if (l > 0.5) d / (2 - mx - mn) else d / (mx + mn)
    }

    /** HSL → colour (h in degrees, s and l 0..1): the free colour picker. */
    fun hsl(h: Double, s: Double, l: Double): Int {
        val c = (1 - abs(2 * l - 1)) * s
        val hp = ((h % 360) + 360) % 360 / 60
        val x = c * (1 - abs(hp % 2 - 1))
        val (r1, g1, b1) = when {
            hp < 1 -> Triple(c, x, 0.0)
            hp < 2 -> Triple(x, c, 0.0)
            hp < 3 -> Triple(0.0, c, x)
            hp < 4 -> Triple(0.0, x, c)
            hp < 5 -> Triple(x, 0.0, c)
            else -> Triple(c, 0.0, x)
        }
        val m = l - c / 2
        return rgb(((r1 + m) * 255).roundToInt(), ((g1 + m) * 255).roundToInt(), ((b1 + m) * 255).roundToInt())
    }

    /** Colour → HSL (h degrees, s, l). */
    fun toHsl(c: Int): Triple<Double, Double, Double> {
        val r = red(c) / 255.0
        val g = green(c) / 255.0
        val b = blue(c) / 255.0
        val mx = max(r, max(g, b))
        val mn = min(r, min(g, b))
        val d = mx - mn
        val h = when {
            d == 0.0 -> 0.0
            mx == r -> 60 * (((g - b) / d) % 6)
            mx == g -> 60 * ((b - r) / d + 2)
            else -> 60 * ((r - g) / d + 4)
        }
        return Triple((h + 360) % 360, saturation(c), lightness(c))
    }

    // ---- §4, the derived tones.

    /**
     * inkMuted (threshold 5.5) / inkFaint (4.6): the first mix(ink, page, t), t from 0 up in steps of 0.02, whose contrast
     * against page drops below [threshold], taking the previous step.
     */
    fun fadedInk(ink: Int, page: Int, threshold: Double): Int {
        var previous = ink
        var i = 0
        while (i <= 50) {
            val c = mix(ink, page, i * 0.02)
            if (contrast(c, page) < threshold) return previous
            previous = c
            i++
        }
        return previous
    }

    /** White if it reads at least as well as #1A1A1A on [accent], else #1A1A1A. */
    fun onAccent(accent: Int): Int = if (contrast(WHITE, accent) >= contrast(NEAR_BLACK, accent)) WHITE else NEAR_BLACK

    /** The accent as text on [page]: moved toward [ink] in steps of 0.05 until it reads ≥ 4.5:1. */
    fun accentText(accent: Int, ink: Int, page: Int): Int {
        var i = 0
        while (i <= 20) {
            val c = mix(accent, ink, i * 0.05)
            if (contrast(c, page) >= 4.5) return c
            i++
        }
        return ink
    }

    // ---- §4, the refusal rule.

    /** An ink/page pair the editor saves: ≥ 7:1. */
    fun inkPageOk(ink: Int, page: Int): Boolean = contrast(ink, page) >= 7.0

    /** An accent the editor saves: its best onAccent reads ≥ 4.5:1 on it. */
    fun accentOk(accent: Int): Boolean = contrast(onAccent(accent), accent) >= 4.5

    // ---- §5, the colours of a photo.

    data class PhotoColors(val page: Int, val ink: Int, val accent: Int?)

    /**
     * [pixels]: the photo downscaled to ~64 px wide (ARGB). Each pixel quantised to 4 bits per channel, the buckets
     * counted, the 8 most common kept (a bucket's colour = its quantised value × 17). Light: page = the lightest bucket
     * with lightness ≥ 0.85 (else the lightest mixed 80 % toward white), ink = the darkest mixed 60 % toward black;
     * dark: the same with light and dark swapped. Accent = the most saturated bucket with lightness 0.3–0.65 (null:
     * none, the accent stays as it is). Then the refusal rule: ink under 7:1 → pure black / white; an unreadable
     * accent → null. Null for an empty picture.
     */
    fun fromPhoto(pixels: IntArray, dark: Boolean): PhotoColors? {
        if (pixels.isEmpty()) return null
        val counts = HashMap<Int, Int>()
        for (p in pixels) {
            if ((p ushr 24) < 128) continue // transparent parts of a PNG say nothing about the picture
            val key = ((red(p) shr 4) shl 8) or ((green(p) shr 4) shl 4) or (blue(p) shr 4)
            counts[key] = (counts[key] ?: 0) + 1
        }
        if (counts.isEmpty()) return null
        val top = counts.entries.sortedWith(compareByDescending<Map.Entry<Int, Int>> { it.value }.thenBy { it.key }).take(8)
            .map { e -> rgb(((e.key shr 8) and 0xF) * 17, ((e.key shr 4) and 0xF) * 17, (e.key and 0xF) * 17) }
        val lightest = top.maxWith(compareBy<Int> { lightness(it) }.thenBy { it })
        val darkest = top.minWith(compareBy<Int> { lightness(it) }.thenBy { it })
        val page: Int
        var ink: Int
        if (!dark) {
            page = top.filter { lightness(it) >= 0.85 }.maxWithOrNull(compareBy<Int> { lightness(it) }.thenBy { it }) ?: mix(lightest, WHITE, 0.8)
            ink = mix(darkest, BLACK, 0.6)
        } else {
            page = top.filter { lightness(it) <= 0.15 }.minWithOrNull(compareBy<Int> { lightness(it) }.thenBy { it }) ?: mix(darkest, BLACK, 0.8)
            ink = mix(lightest, WHITE, 0.6)
        }
        if (!inkPageOk(ink, page)) ink = if (dark) WHITE else BLACK
        val accent = top.filter { lightness(it) in 0.3..0.65 }.maxWithOrNull(compareBy<Int> { saturation(it) }.thenBy { it })
            ?.takeIf { accentOk(it) }
        return PhotoColors(page, ink, accent)
    }
}

/** The keys of §3 and what they accept. */
object LookKeys {
    const val PAGE = "page"
    const val ACCENT = "accent"
    const val INK = "ink"
    const val CARD = "card"
    const val TITLE_FONT = "titleFont"
    const val BUTTON_SHAPE = "buttonShape"
    const val CARD_RADIUS = "cardRadius"
    const val TEXT_SCALE = "textScale"

    const val ALL = "*"
    const val LIGHT = "light"
    const val DARK = "dark"

    val COLOURS = listOf(PAGE, ACCENT, INK, CARD)
    val FONTS = listOf("YoungSerif", "Fraunces", "Cormorant", "Caveat", "Inter")
    val SHAPES = listOf("pill", "round", "square")

    fun mode(dark: Boolean) = if (dark) DARK else LIGHT

    /** The mode a key's row is written under: the theme for colours, "" for the rest. */
    fun modeOf(key: String, dark: Boolean) = if (key in COLOURS) mode(dark) else ""

    /** True when [value] is a value [key] accepts (unknown keys and bad values are ignored, §3). */
    fun valid(key: String, value: String): Boolean = when (key) {
        in COLOURS -> LookColors.parse(value) != null
        TITLE_FONT -> value in FONTS
        BUTTON_SHAPE -> value in SHAPES
        CARD_RADIUS -> value.toIntOrNull()?.let { it in 0..24 } == true
        TEXT_SCALE -> value.toDoubleOrNull()?.let { it in 0.9..1.3 } == true
        else -> false
    }

    /** A text scale written with a dot decimal (never the phone's locale). */
    fun scaleText(v: Double): String = String.format(java.util.Locale.US, "%.2f", v)
}

/** One stored row, without the Room columns. */
data class TweakRow(val scope: String, val mode: String, val key: String, val value: String)

/** What applies to one section in one mode: null = the origin. */
data class LookValues(
    val page: Int? = null,
    val accent: Int? = null,
    val ink: Int? = null,
    val card: Int? = null,
    val titleFont: String? = null,
    val buttonShape: String? = null,
    val cardRadius: Int? = null,
    val textScale: Double? = null,
) {
    val isEmpty: Boolean get() = this == LookValues()

    companion object {
        /** Origin < "*" < the section's own rows; rows of the other mode, unknown keys and bad values are skipped. */
        fun resolve(rows: List<TweakRow>, scope: String, dark: Boolean): LookValues {
            var v = LookValues()
            for (s in listOf(LookKeys.ALL, scope)) for (r in rows) {
                if (r.scope != s) continue
                if (!LookKeys.valid(r.key, r.value)) continue
                if (r.mode != LookKeys.modeOf(r.key, dark)) continue
                v = when (r.key) {
                    LookKeys.PAGE -> v.copy(page = LookColors.parse(r.value))
                    LookKeys.ACCENT -> v.copy(accent = LookColors.parse(r.value))
                    LookKeys.INK -> v.copy(ink = LookColors.parse(r.value))
                    LookKeys.CARD -> v.copy(card = LookColors.parse(r.value))
                    LookKeys.TITLE_FONT -> v.copy(titleFont = r.value)
                    LookKeys.BUTTON_SHAPE -> v.copy(buttonShape = r.value)
                    LookKeys.CARD_RADIUS -> v.copy(cardRadius = r.value.toInt())
                    LookKeys.TEXT_SCALE -> v.copy(textScale = r.value.toDouble())
                    else -> v
                }
            }
            return v
        }
    }
}

/**
 * The colours a section ends up with once [LookValues] are applied (§4); the caller copies them into its style. [bar]
 * and [divider] are phone tokens the spec doesn't name: they follow the page (bar = pageAlt, divider = 12 % of the ink
 * on the page) so the bottom bar and the rules don't keep the origin paper's colour on a changed page.
 */
data class DerivedColours(
    val page: Int, val pageAlt: Int, val bar: Int, val divider: Int, val card: Int, val outline: Int?,
    val ink: Int, val inkSoft: Int, val inkMuted: Int, val inkFaint: Int,
    val accent: Int, val onAccent: Int, val accentInk: Int, val accentSoft: Int, val chip: Int, val chipInk: Int,
)

/** The origin colours of a section in one mode (from its SectionStyle); outline null = none (shadows instead). */
data class OriginColours(
    val page: Int, val pageAlt: Int, val bar: Int, val divider: Int, val card: Int, val outline: Int?,
    val ink: Int, val inkSoft: Int, val inkMuted: Int, val inkFaint: Int,
    val accent: Int, val onAccent: Int, val accentInk: Int, val accentSoft: Int, val chip: Int, val chipInk: Int,
)

object LookDerive {
    /** §4: only what a set key touches changes; everything else keeps its origin value. */
    fun derive(o: OriginColours, v: LookValues): DerivedColours {
        val page = v.page ?: o.page
        val ink = v.ink ?: o.ink
        val card = v.card ?: o.card
        val accent = v.accent ?: o.accent
        val pageAlt = if (v.page != null) LookColors.mix(page, ink, 0.05) else o.pageAlt
        val bar = if (v.page != null) pageAlt else o.bar
        val inkSet = v.ink != null || v.page != null
        val divider = if (inkSet) LookColors.mix(page, ink, 0.12) else o.divider
        val inkSoft = if (inkSet) LookColors.mix(ink, page, 0.15) else o.inkSoft
        val inkMuted = if (inkSet) LookColors.fadedInk(ink, page, 5.5) else o.inkMuted
        val inkFaint = if (inkSet) LookColors.fadedInk(ink, page, 4.6) else o.inkFaint
        val chipInk = if (inkSet) inkSoft else o.chipInk
        val accentSet = v.accent != null || v.page != null
        val onAccent = if (accentSet) LookColors.onAccent(accent) else o.onAccent
        val accentInk = if (accentSet) LookColors.accentText(accent, ink, page) else o.accentInk
        val accentSoft = if (accentSet) LookColors.mix(page, accent, 0.14) else o.accentSoft
        val chip = if (accentSet) accentSoft else o.chip
        val outline = if (v.card != null && o.outline != null) LookColors.mix(card, ink, 0.18) else o.outline
        return DerivedColours(page, pageAlt, bar, divider, card, outline, ink, inkSoft, inkMuted, inkFaint, accent, onAccent, accentInk, accentSoft, chip, chipInk)
    }
}

/**
 * The editor's unsaved changes for one section. [values]: (mode, key) → the new value, or null = back to the origin
 * for that key. [toAll]: « Toute l'app » (written under "*", and the section's own value for the same key is dropped so
 * the choice shows). [resetSection]: « Revenir à l'origine pour cette section » (its rows deleted first).
 */
data class LookDraft(
    val scope: String,
    val values: Map<Pair<String, String>, String?> = emptyMap(),
    val toAll: Boolean = false,
    val resetSection: Boolean = false,
) {
    sealed class Op {
        data class Put(val scope: String, val mode: String, val key: String, val value: String) : Op()
        data class Delete(val scope: String, val mode: String, val key: String) : Op()
        data class DeleteScope(val scope: String) : Op()
    }

    val isEmpty: Boolean get() = values.isEmpty() && !resetSection

    /** What « Garder » writes, in order. */
    fun ops(): List<Op> {
        val out = mutableListOf<Op>()
        if (resetSection) out += Op.DeleteScope(scope)
        for ((mk, value) in values) {
            val (mode, key) = mk
            // An element's rows (« el|… », §7.1) always stay in the section, even with « Toute l'app ».
            val element = LookElements.isElementKey(key)
            val target = if (toAll && !element) LookKeys.ALL else scope
            out += if (value == null) Op.Delete(target, mode, key) else Op.Put(target, mode, key, value)
            if (toAll && !element) out += Op.Delete(scope, mode, key)
        }
        return out
    }

    /** The stored rows as they will be once [ops] are written: what the screen shows while editing. */
    fun applyTo(rows: List<TweakRow>): List<TweakRow> {
        if (isEmpty) return rows
        val out = rows.toMutableList()
        for (op in ops()) when (op) {
            is Op.DeleteScope -> out.removeAll { it.scope == op.scope }
            is Op.Delete -> out.removeAll { it.scope == op.scope && it.mode == op.mode && it.key == op.key }
            is Op.Put -> {
                out.removeAll { it.scope == op.scope && it.mode == op.mode && it.key == op.key }
                out += TweakRow(op.scope, op.mode, op.key, op.value)
            }
        }
        return out
    }
}
