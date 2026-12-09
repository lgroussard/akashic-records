package com.akashicrecords.style

import android.content.Context
import androidx.compose.foundation.isSystemInDarkTheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.Immutable
import androidx.compose.runtime.MutableState
import androidx.compose.runtime.compositionLocalOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.Font
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontStyle
import androidx.compose.ui.text.font.FontWeight
import com.akashicrecords.R
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.TextUnit
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.akashicrecords.data.ConfigStore

/**
 * The redesigned look (« Style de l'app » = Nouveau), as tokens. Every colour, font, radius and spacing the new
 * screens use comes from here: nothing in them is written out directly, so a later "edit mode" can override any
 * token. One shared base (the cohesion rules, identical in every redesigned section, [StyleBase]) and one
 * personality per section ([SectionStyle]), in a light AND a dark set ([SectionStyles]), picked by « Thème »
 * ([AppTheme]) and handed down with [LocalSectionStyle].
 *
 * Adding a section:
 * 1. Declare its two sets: `val FooLight = SectionStyle(...)` on [LightBase] and `val FooDark = SectionStyle(base =
 *    DarkBase, ...)`, then `val FooStyles = SectionStyles(light = FooLight, dark = FooDark)`. The dark set follows
 *    SPEC-2's dark rule: page = the section's own hue at ≈ 8–12 % lightness (never pure black, never the same as
 *    another section), cards a few % lighter, ink = the light set's paper colour, muted ink ≈ 60–65 % of it (as a
 *    solid colour, not an alpha: components call `.copy(alpha = …)` on inks), accents lifted to ≥ 4.5:1 on the
 *    page, rules/dividers toned down, shadows replaced by [SectionStyle.outline]. A section designed dark gives
 *    the same set twice.
 * 2. In the screen: `ProvideSectionStyle(FooStyles) { val s = LocalSectionStyle.current; … }` (or
 *    `rememberSectionStyle(FooStyles)` where only the resolved set is needed). The screen paints its own paper
 *    ([SectionStyle.page]) and reads every colour from `s`; shared pieces come from StyleComponents.kt, which read
 *    tokens only, so they follow the theme by themselves.
 */

/** « Style de l'app » of this phone, as observable state: switching it recomposes the open screens at once. */
object AppStyle {
    private var state: MutableState<String>? = null

    private fun state(context: Context): MutableState<String> =
        state ?: mutableStateOf(ConfigStore.appStyle(context.applicationContext)).also { state = it }

    fun current(context: Context): String = state(context).value

    fun save(context: Context, style: String) {
        state(context).value = style
        ConfigStore.saveAppStyle(context.applicationContext, style)
    }
}

/** True when this phone uses the new look (the default). */
@Composable
fun isNewLook(): Boolean = AppStyle.current(LocalContext.current) == ConfigStore.APP_STYLE_NEW

/** « Thème » of this phone (System / Light / Dark), as observable state like [AppStyle]: switching recomposes at once. */
object AppTheme {
    private var state: MutableState<String>? = null

    private fun state(context: Context): MutableState<String> =
        state ?: mutableStateOf(ConfigStore.appTheme(context.applicationContext)).also { state = it }

    fun current(context: Context): String = state(context).value

    fun save(context: Context, theme: String) {
        state(context).value = theme
        ConfigStore.saveAppTheme(context.applicationContext, theme)
    }
}

/** True when the redesigned sections are shown dark: « Sombre », or « Comme le système » with the system dark. */
@Composable
fun isDarkStyle(): Boolean = when (AppTheme.current(LocalContext.current)) {
    ConfigStore.APP_THEME_DARK -> true
    ConfigStore.APP_THEME_LIGHT -> false
    else -> isSystemInDarkTheme()
}

/**
 * The fonts, in one place: bundled static TTFs in res/font (SIL OFL 1.1, licences in assets/licenses). No
 * italic file is bundled for Fraunces (synthesized by the platform); Cormorant Garamond ships its own italics.
 */
object StyleFonts {
    val inter: FontFamily = FontFamily(
        Font(R.font.inter_regular, FontWeight.Normal),
        Font(R.font.inter_medium, FontWeight.Medium),
        Font(R.font.inter_semibold, FontWeight.SemiBold),
        Font(R.font.inter_bold, FontWeight.Bold),
    )
    val youngSerif: FontFamily = FontFamily(Font(R.font.young_serif_regular, FontWeight.Normal))
    val fraunces: FontFamily = FontFamily(
        Font(R.font.fraunces_regular, FontWeight.Normal),
        Font(R.font.fraunces_semibold, FontWeight.SemiBold),
    )
    /** Poésie « Encre de nuit »: the verse and titles (true italics bundled). */
    val cormorant: FontFamily = FontFamily(
        Font(R.font.cormorant_garamond_regular, FontWeight.Normal),
        Font(R.font.cormorant_garamond_italic, FontWeight.Normal, FontStyle.Italic),
        Font(R.font.cormorant_garamond_semibold, FontWeight.SemiBold),
        Font(R.font.cormorant_garamond_semibold_italic, FontWeight.SemiBold, FontStyle.Italic),
    )
    /** Poésie « Encre de nuit »: everything « written by hand in the margin » (dates, notes, tags). */
    val caveat: FontFamily = FontFamily(
        Font(R.font.caveat_regular, FontWeight.Normal),
        Font(R.font.caveat_semibold, FontWeight.SemiBold),
    )
}

/** The rules shared by every redesigned section (SPEC §3): only SectionStyle's own fields differ between them. */
@Immutable
data class StyleBase(
    val body: FontFamily = StyleFonts.inter,
    val grid: Dp = 8.dp,
    /** Side margin of a page (3 × grid). */
    val gutter: Dp = 24.dp,
    /** Space above the section title: the title sits at the same place on every redesigned screen. */
    val titleTop: Dp = 16.dp,
    val titleSize: TextUnit = 30.sp,
    val headingSize: TextUnit = 20.sp,
    val bodySize: TextUnit = 15.sp,
    val bodyLineHeight: TextUnit = 23.sp,
    val smallSize: TextUnit = 12.sp,
    val chipText: TextUnit = 13.sp,
    val buttonText: TextUnit = 14.sp,
    val cardRadius: Dp = 14.dp,
    val photoRadius: Dp = 10.dp,
    /** Height of the tappable pills, fields and buttons: 48 dp, the minimum touch target. */
    val buttonHeight: Dp = 48.dp,
    /** Soft shadow under cards; no borders. 0 in the dark: the cards get a faint [SectionStyle.outline] instead. */
    val cardShadow: Dp = 2.dp,
    /** Width of [SectionStyle.outline] (drawn only when that colour is not transparent). */
    val outlineWidth: Dp = 1.dp,
    val barHeight: Dp = 58.dp,
    val barRadius: Dp = 16.dp,
    // Large touch targets of an immersive screen (cooking mode).
    val heroButtonHeight: Dp = 86.dp,
    val heroButtonRadius: Dp = 22.dp,
    val heroButtonText: TextUnit = 22.sp,
    val stepButtonHeight: Dp = 64.dp,
    val stepButtonRadius: Dp = 18.dp,
    val stepButtonText: TextUnit = 17.sp,
)

/** The shared base of every light set. */
val LightBase = StyleBase()

/** The shared base of every dark set: same rules, shadows off (they turn into [SectionStyle.outline]). */
val DarkBase = StyleBase(cardShadow = 0.dp)

/** One section's personality, on top of the shared [base]. */
@Immutable
data class SectionStyle(
    val base: StyleBase = LightBase,
    /** Titles (Young Serif for Recettes, Fraunces for the journal). */
    val display: FontFamily,
    /** The section title and the day's date are set in italics. */
    val displayItalic: Boolean,
    /** Where the text of a page starts (the journal leaves a wider margin, like a notebook). */
    val pageInsetStart: Dp,
    // Paper.
    val page: Color,
    val pageAlt: Color,
    val card: Color,
    val bar: Color,
    /** Faint border of cards and photo frames where a shadow would not show (dark sets); transparent = none. */
    val outline: Color,
    // Ink, from strongest to faintest (solid colours).
    val ink: Color,
    val inkSoft: Color,
    val inkMuted: Color,
    val inkFaint: Color,
    // Accent.
    val accent: Color,
    val onAccent: Color,
    /** Accent when used as text or a small mark on paper (readable on [page]: ≥ 4.5:1). */
    val accentInk: Color,
    val accentSoft: Color,
    val chip: Color,
    val chipInk: Color,
    val divider: Color,
    /** Days written in the calendar. */
    val mark: Color,
    /** Ruled lines of the page (journal). */
    val rule: Color,
    /** A mark drawn over a photo (▶ of a video): the same in light and dark, photos don't change. */
    val onPhoto: Color,
    /** Body text of the hero writing (journal). */
    val writingSize: TextUnit,
    val writingLineHeight: TextUnit,
    // Immersive screen (cooking mode).
    val deep: Color,
    val deepInk: Color,
    val deepMuted: Color,
    val deepRaised: Color,
    val deepRaisedInk: Color,
    val deepLight: Color,
    val deepTrack: Color,
    val immersiveSize: TextUnit,
    val immersiveLineHeight: TextUnit,
    /**
     * A small palette a section paints its items with when they have no colour of their own (the sticky notes of
     * Notes, picked by note); empty = not used.
     */
    val swatches: List<Color> = emptyList(),
    /**
     * What a section « writes by hand » (Poésie's margin: dates, notes, tags) — null = not used, the body font then.
     * [handInk] is the colour of the notes written in that hand.
     */
    val hand: FontFamily? = null,
    val handInk: Color = Color.Unspecified,
    /** Corner of buttons and chips ([pillShape]): null = fully round (the origin); « Personnalisation » sets 10 or 3 dp. */
    val buttonCorner: Dp? = null,
    /** « Personnalisation »: the section's text a bit bigger / smaller (ProvideSectionStyle multiplies the font scale). */
    val textScale: Float = 1f,
)

/** A section's light and dark sets: « Thème » picks one (see [rememberSectionStyle]). */
@Immutable
data class SectionStyles(val light: SectionStyle, val dark: SectionStyle)

/**
 * The set of [styles] for the current « Thème » (recomposes when it, or the system's dark mode, changes), with the
 * user's « Personnalisation » applied (LookTweaks.kt: the stored rows, and the editor's draft while it is open).
 * Classique never changes.
 */
@Composable
fun rememberSectionStyle(styles: SectionStyles): SectionStyle {
    val dark = isDarkStyle()
    val origin = if (dark) styles.dark else styles.light
    if (!isNewLook()) return origin
    return LookTweaks.styleFor(styles, origin, dark)
}

// ---- Recettes: warm paper, terracotta, deep brown ink, large photos. ----

val RecipesLight = SectionStyle(
    display = StyleFonts.youngSerif,
    displayItalic = false,
    pageInsetStart = 24.dp,
    page = Color(0xFFFBF6EF),
    pageAlt = Color(0xFFF1E4D4),
    card = Color(0xFFFFFFFF),
    bar = Color(0xFFF1E4D4),
    outline = Color(0x00000000),
    ink = Color(0xFF3B2416),
    inkSoft = Color(0xFF5A3824),
    inkMuted = Color(0xFF776251),
    inkFaint = Color(0xFF806B59),
    accent = Color(0xFFC25621),
    onAccent = Color(0xFFFFFFFF),
    accentInk = Color(0xFFA64C27),
    accentSoft = Color(0xFFFBE3D2),
    chip = Color(0xFFEADCCB),
    chipInk = Color(0xFF6B4A33),
    divider = Color(0xFFE8D9C6),
    mark = Color(0xFFE07A47),
    rule = Color(0x00000000),
    onPhoto = Color(0xFFFFF6EC),
    writingSize = 15.sp,
    writingLineHeight = 23.sp,
    deep = Color(0xFF3B2416),
    deepInk = Color(0xFFFFF6EC),
    deepMuted = Color(0xFFE9C9AE),
    deepRaised = Color(0xFF5A3824),
    deepRaisedInk = Color(0xFFFBE3D2),
    deepLight = Color(0xFFFFF6EC),
    deepTrack = Color(0xFF6B4A33),
    immersiveSize = 28.sp,
    immersiveLineHeight = 37.sp,
)

/**
 * Recettes in the dark: terracotta-brown night (hue ≈ 26°, L ≈ 9 %), the warm paper as ink, terracotta lifted
 * (accent 7.4:1, accentInk 8:1 on the page; dark ink on the filled accent).
 */
val RecipesDark = RecipesLight.copy(
    base = DarkBase,
    page = Color(0xFF1C1510),
    pageAlt = Color(0xFF2B2119),
    card = Color(0xFF261D16),
    bar = Color(0xFF2B2119),
    outline = Color(0xFF382B21),
    ink = Color(0xFFFBF6EF),
    inkSoft = Color(0xFFF1E4D4),
    inkMuted = Color(0xFFA6A09A),
    inkFaint = Color(0xFF8D8781),
    accent = Color(0xFFEE8E5E),
    onAccent = Color(0xFF1C1510),
    accentInk = Color(0xFFF09868),
    accentSoft = Color(0xFF3A2418),
    chip = Color(0xFF33281F),
    chipInk = Color(0xFFE3CDB8),
    divider = Color(0xFF33281F),
    mark = Color(0xFFEE8E5E),
    // Cooking mode: darker than the page, so it still reads as the immersive screen.
    deep = Color(0xFF120D09),
    deepInk = Color(0xFFFFF6EC),
    deepMuted = Color(0xFFD9BCA3),
    deepRaised = Color(0xFF2E2219),
    deepRaisedInk = Color(0xFFFBE3D2),
    deepLight = Color(0xFFFFF6EC),
    deepTrack = Color(0xFF4A382B),
)

val RecipesStyles = SectionStyles(light = RecipesLight, dark = RecipesDark)

// ---- Journal personnel: cream page, ruled, calm, the day's text as the hero. ----

val JournalLight = SectionStyle(
    display = StyleFonts.fraunces,
    displayItalic = true,
    pageInsetStart = 52.dp,
    page = Color(0xFFF7F1E4),
    pageAlt = Color(0xFFEADFCB),
    card = Color(0xFFF2EBDD),
    bar = Color(0xFFEFE6D4),
    outline = Color(0x00000000),
    ink = Color(0xFF2B2B3A),
    inkSoft = Color(0xFF34344A),
    inkMuted = Color(0xFF6A5A44),
    inkFaint = Color(0xFF746752),
    accent = Color(0xFF2B2B3A),
    onAccent = Color(0xFFF7F1E4),
    accentInk = Color(0xFF855638),
    accentSoft = Color(0xFFEADFCB),
    chip = Color(0xFFEADFCB),
    chipInk = Color(0xFF6A5A44),
    divider = Color(0xFFE3D7C1),
    mark = Color(0xFFB5864A),
    rule = Color(0x597896BE),
    onPhoto = Color(0xFFF7F1E4),
    writingSize = 18.sp,
    writingLineHeight = 32.sp,
    deep = Color(0xFF2B2B3A),
    deepInk = Color(0xFFF7F1E4),
    deepMuted = Color(0xFFEADFCB),
    deepRaised = Color(0xFF34344A),
    deepRaisedInk = Color(0xFFF7F1E4),
    deepLight = Color(0xFFF7F1E4),
    deepTrack = Color(0xFF6A5A44),
    immersiveSize = 28.sp,
    immersiveLineHeight = 37.sp,
)

/**
 * The journal in the dark: a page at night in the hue of its ink (navy, hue 240°, L ≈ 10 %; keeps it apart from
 * Recettes' warm brown), cream writing, the navy accent lifted to a soft periwinkle (10.5:1), the brown and gold
 * marks lifted (≈ 8.3:1), the blue rules fainter.
 */
val JournalDark = JournalLight.copy(
    base = DarkBase,
    page = Color(0xFF15151F),
    pageAlt = Color(0xFF22222F),
    card = Color(0xFF1C1C28),
    bar = Color(0xFF1E1E2B),
    outline = Color(0xFF2C2C3B),
    ink = Color(0xFFF7F1E4),
    inkSoft = Color(0xFFEDE5D4),
    inkMuted = Color(0xFFA19D99),
    inkFaint = Color(0xFF878585),
    accent = Color(0xFFC4C3DA),
    onAccent = Color(0xFF15151F),
    accentInk = Color(0xFFD9A57E),
    accentSoft = Color(0xFF2A2A3C),
    chip = Color(0xFF262636),
    chipInk = Color(0xFFD8CDB8),
    divider = Color(0xFF2A2A38),
    mark = Color(0xFFD6A866),
    rule = Color(0x337896BE),
    deep = Color(0xFF0F0F17),
    deepInk = Color(0xFFF7F1E4),
    deepMuted = Color(0xFFD8CDB8),
    deepRaised = Color(0xFF262636),
    deepRaisedInk = Color(0xFFF7F1E4),
    deepLight = Color(0xFFF7F1E4),
    deepTrack = Color(0xFF3A3A4C),
)

val JournalStyles = SectionStyles(light = JournalLight, dark = JournalDark)

val LocalSectionStyle = compositionLocalOf { RecipesLight }
