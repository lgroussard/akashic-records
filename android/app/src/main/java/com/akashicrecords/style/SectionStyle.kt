package com.akashicrecords.style

import android.content.Context
import androidx.compose.runtime.Composable
import androidx.compose.runtime.Immutable
import androidx.compose.runtime.MutableState
import androidx.compose.runtime.compositionLocalOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.Font
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import com.akashicrecords.R
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.TextUnit
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.akashicrecords.data.ConfigStore

// The redesigned look (« Style de l'app » = Nouveau), as tokens. Every colour, font, radius and spacing the new
// screens use comes from here: nothing in them is written out directly, so a later "edit mode" can override any
// token. One shared base (the cohesion rules, identical in every redesigned section) and one SectionStyle per
// section (its personality), handed down with LocalSectionStyle.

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

/**
 * The fonts, in one place: bundled static TTFs in res/font (SIL OFL 1.1, licences in assets/licenses). No
 * italic file is bundled: Fraunces italic is synthesized by the platform from the upright.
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
    val buttonHeight: Dp = 44.dp,
    /** Soft shadow under cards; no borders. */
    val cardShadow: Dp = 2.dp,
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

/** One section's personality, on top of the shared [base]. */
@Immutable
data class SectionStyle(
    val base: StyleBase = StyleBase(),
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
    // Ink, from strongest to faintest.
    val ink: Color,
    val inkSoft: Color,
    val inkMuted: Color,
    val inkFaint: Color,
    // Accent.
    val accent: Color,
    val onAccent: Color,
    /** Accent when used as text or a small mark on paper (darker than [accent], to stay readable). */
    val accentInk: Color,
    val accentSoft: Color,
    val chip: Color,
    val chipInk: Color,
    val divider: Color,
    /** Days written in the calendar. */
    val mark: Color,
    /** Ruled lines of the page (journal). */
    val rule: Color,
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
)

/** Recettes: warm paper, terracotta, deep brown ink, large photos. */
val RecipesStyle = SectionStyle(
    display = StyleFonts.youngSerif,
    displayItalic = false,
    pageInsetStart = 24.dp,
    page = Color(0xFFFBF6EF),
    pageAlt = Color(0xFFF1E4D4),
    card = Color(0xFFFFFFFF),
    bar = Color(0xFFF1E4D4),
    ink = Color(0xFF3B2416),
    inkSoft = Color(0xFF5A3824),
    inkMuted = Color(0xFF8C7360),
    inkFaint = Color(0xFFA08A76),
    accent = Color(0xFFE07A47),
    onAccent = Color(0xFFFFFFFF),
    accentInk = Color(0xFFB4532A),
    accentSoft = Color(0xFFFBE3D2),
    chip = Color(0xFFEADCCB),
    chipInk = Color(0xFF6B4A33),
    divider = Color(0xFFE8D9C6),
    mark = Color(0xFFE07A47),
    rule = Color(0x00000000),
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

/** Journal personnel: cream page, ruled, calm, the day's text as the hero. */
val JournalStyle = SectionStyle(
    display = StyleFonts.fraunces,
    displayItalic = true,
    pageInsetStart = 52.dp,
    page = Color(0xFFF7F1E4),
    pageAlt = Color(0xFFEADFCB),
    card = Color(0xFFF2EBDD),
    bar = Color(0xFFEFE6D4),
    ink = Color(0xFF2B2B3A),
    inkSoft = Color(0xFF34344A),
    inkMuted = Color(0xFF6A5A44),
    inkFaint = Color(0xFF9A8A70),
    accent = Color(0xFF2B2B3A),
    onAccent = Color(0xFFF7F1E4),
    accentInk = Color(0xFF8A5A3A),
    accentSoft = Color(0xFFEADFCB),
    chip = Color(0xFFEADFCB),
    chipInk = Color(0xFF6A5A44),
    divider = Color(0xFFE3D7C1),
    mark = Color(0xFFB5864A),
    rule = Color(0x597896BE),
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

val LocalSectionStyle = compositionLocalOf { RecipesStyle }
