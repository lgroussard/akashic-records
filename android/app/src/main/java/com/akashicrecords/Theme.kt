package com.akashicrecords

import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.material3.ColorScheme
import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.Composable
import androidx.compose.material3.Typography
import androidx.compose.material3.darkColorScheme
import androidx.compose.ui.unit.sp

// Design tokens translated 1:1 from the desktop App.xaml brushes so the mobile
// app matches the validated mockups. Dark surface ramp + accent + tier pills.
object Palette {
    val AppBg = Color(0xFF0E0E1A)
    val Surface1 = Color(0xFF16162A)
    val Surface2 = Color(0xFF1C1C34)
    val Surface3 = Color(0xFF232342)
    val SurfaceFaint = Color(0x08FFFFFF)
    val BorderStrong = Color(0x24FFFFFF)
    val Text = Color(0xFFECECF4)
    val TextMuted = Color(0xFFA0A0BD)
    // Lightened from #6F6F8C (3.95:1 on AppBg, 3.66:1 on Surface1) to pass 4.5:1: 5.73:1 on AppBg, 5.31:1 on Surface1,
    // 4.97:1 on Surface2, 4.52:1 on Surface3.
    val TextFaint = Color(0xFF8A8AA8)
    val Accent = Color(0xFF5B8CFF)
    val Accent2 = Color(0xFF9B7BFF)
    val AccentSoft = Color(0x295B8CFF)

    // Tier colours, keyed by the Artwork.Tier ordinal (0..4): the same set as « Nouveau » (CollectionsTierColors) and the
    // PC, in every look. Text ON a tier colour uses TierInk (S 5.1, A 9.5, B 8.8, C 7.6, D 4.6 :1).
    val tierColors = listOf(
        Color(0xFFE5484D), // S
        Color(0xFFF0A35E), // A
        Color(0xFF6FB5E0), // B
        Color(0xFFA0A0A0), // C
        Color(0xFF7A7A7A), // D
    )
    val TierInk = Color(0xFF0A0A0A)
}

val AkashicColorScheme: ColorScheme = darkColorScheme(
    primary = Palette.Accent,
    onPrimary = Palette.AppBg,
    secondary = Palette.Accent2,
    background = Palette.AppBg,
    surface = Palette.Surface1,
    onBackground = Palette.Text,
    onSurface = Palette.Text,
)

val AkashicTypography = Typography(
    titleMedium = androidx.compose.ui.text.TextStyle(
        fontFamily = FontFamily.Default,
        fontWeight = FontWeight.Bold,
        fontSize = 18.sp,
        color = Palette.Text,
    ),
    bodyMedium = androidx.compose.ui.text.TextStyle(
        fontFamily = FontFamily.Default,
        fontSize = 13.sp,
        color = Palette.Text,
    ),
)

/**
 * The classic Material look (dark scheme, app typography) for a classic piece shown from a redesigned screen (a photo
 * viewer, an editor sheet painted in [Palette]): inside ProvideSectionStyle it would otherwise take the section's scheme
 * (style/StyleComponents.kt), and its buttons and fields the section's accent on the classic dark paper.
 */
@Composable
fun ClassicMaterial(content: @Composable () -> Unit) =
    MaterialTheme(colorScheme = AkashicColorScheme, typography = AkashicTypography, content = content)
