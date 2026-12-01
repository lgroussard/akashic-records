package com.akashicrecords.style

import androidx.compose.ui.graphics.Color
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp

// ---- Références: a neutral gallery wall, the pictures carry the colour; black ink and black selected chips. ----
// The mockup's Inter Tight (extra bold) is not bundled: Inter stands in (titles set bold where the screen needs it).

val ReferencesLight = SectionStyle(
    display = StyleFonts.inter,
    displayItalic = false,
    pageInsetStart = 20.dp,
    page = Color(0xFFF3F3F1),
    pageAlt = Color(0xFFE8E8E5),
    card = Color(0xFFFFFFFF),
    bar = Color(0xFFFFFFFF),
    outline = Color(0xFFE2E2DE),
    ink = Color(0xFF111111),
    inkSoft = Color(0xFF333333),
    inkMuted = Color(0xFF6E6E6A),
    inkFaint = Color(0xFF8A8A86),
    accent = Color(0xFF111111),
    onAccent = Color(0xFFFFFFFF),
    accentInk = Color(0xFF111111),
    accentSoft = Color(0xFFE6E6E3),
    chip = Color(0xFFFFFFFF),
    chipInk = Color(0xFF333333),
    divider = Color(0xFFE2E2DE),
    mark = Color(0xFF111111),
    rule = Color(0x00000000),
    onPhoto = Color(0xFFFFFFFF),
    writingSize = 15.sp,
    writingLineHeight = 23.sp,
    deep = Color(0xFF111111),
    deepInk = Color(0xFFF3F3F1),
    deepMuted = Color(0xFFB8B8B4),
    deepRaised = Color(0xFF2A2A28),
    deepRaisedInk = Color(0xFFF3F3F1),
    deepLight = Color(0xFFF3F3F1),
    deepTrack = Color(0xFF4A4A47),
    immersiveSize = 24.sp,
    immersiveLineHeight = 34.sp,
)

/**
 * Références in the dark: a gallery with the lights down, a faintly warm graphite (hue ≈ 60°, saturation ≈ 4 %,
 * L ≈ 8 %) rather than the plain grey of other sections; the off-white as ink, and the selected chip inverted
 * (off-white on graphite).
 */
val ReferencesDark = ReferencesLight.copy(
    base = DarkBase,
    page = Color(0xFF151513),
    pageAlt = Color(0xFF22221F),
    card = Color(0xFF1E1E1B),
    bar = Color(0xFF1E1E1B),
    outline = Color(0xFF2E2E2A),
    ink = Color(0xFFF3F3F1),
    inkSoft = Color(0xFFDADAD6),
    inkMuted = Color(0xFFA2A29E),
    inkFaint = Color(0xFF7A7A76),
    accent = Color(0xFFF3F3F1),
    onAccent = Color(0xFF151513),
    accentInk = Color(0xFFF3F3F1),
    accentSoft = Color(0xFF2A2A27),
    chip = Color(0xFF262623),
    chipInk = Color(0xFFDADAD6),
    divider = Color(0xFF2A2A27),
    mark = Color(0xFFF3F3F1),
    deep = Color(0xFF0D0D0C),
)

val ReferencesStyles = SectionStyles(light = ReferencesLight, dark = ReferencesDark)
