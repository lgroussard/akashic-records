package com.akashicrecords.style

import androidx.compose.ui.text.font.Font
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import com.akashicrecords.R

/**
 * Display families built from the bundled fonts, for sections whose mockup titles are a heavy sans or a mono that
 * isn't bundled (Bebas Neue, Oswald, Space Grotesk, DM Sans → Inter heavy; DM Mono, IBM Plex Mono, Courier Prime →
 * the platform mono). [SectionStyle.display] is set at the regular weight by the shared components, so these
 * families map their regular weight to the heavy file: a title in [interBold] is bold without any new token.
 */
object ExtraFonts {
    val interBold: FontFamily = FontFamily(
        Font(R.font.inter_bold, FontWeight.Normal),
        Font(R.font.inter_bold, FontWeight.Bold),
    )
    val interSemiBold: FontFamily = FontFamily(
        Font(R.font.inter_semibold, FontWeight.Normal),
        Font(R.font.inter_bold, FontWeight.Bold),
    )
    /** Labels set in a mono in the mockups (DM Mono, IBM Plex Mono, Courier Prime): none is bundled. */
    val mono: FontFamily = FontFamily.Monospace
}
