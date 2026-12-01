package com.akashicrecords.style

import androidx.compose.ui.graphics.Color
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp

// ---- Archive artistique: a studio wall at night, warm charcoal, chrome yellow, notes on ivory paper. ----
// Designed dark in the mockup, so the same set serves both « Thème » modes (SPEC-2 §1).
// The mockup's display face (Syne, extra bold) is not bundled: Inter Bold in capitals stands in.
// Section-specific roles: swatches[0] = the ivory paper of text notes on the canvas and quotes in the fil,
// deep = the ink written on that paper.

val ArtDesigned = SectionStyle(
    base = DarkBase,
    display = StyleFonts.inter,
    displayItalic = false,
    pageInsetStart = 22.dp,
    page = Color(0xFF1C1B19),
    pageAlt = Color(0xFF2C2A26),
    card = Color(0xFF24221F),
    bar = Color(0xFF24221F),
    outline = Color(0xFF3A3730),
    ink = Color(0xFFF2EEE4),
    inkSoft = Color(0xFFC9C3B4),
    inkMuted = Color(0xFFA9A497),
    inkFaint = Color(0xFF8F8B80),
    accent = Color(0xFFE8C547),
    onAccent = Color(0xFF1C1B19),
    accentInk = Color(0xFFE8C547),
    accentSoft = Color(0xFF3A331A),
    chip = Color(0xFF2C2A26),
    chipInk = Color(0xFFC9C3B4),
    divider = Color(0xFF2C2A26),
    mark = Color(0xFFE8C547),
    rule = Color(0xFF3A3730),
    onPhoto = Color(0xFFF2EEE4),
    writingSize = 19.sp,
    writingLineHeight = 27.sp,
    deep = Color(0xFF2A2522),
    deepInk = Color(0xFFF2EEE4),
    deepMuted = Color(0xFF5A564C),
    deepRaised = Color(0xFF2C2A26),
    deepRaisedInk = Color(0xFFF2EEE4),
    deepLight = Color(0xFFF2EEE4),
    deepTrack = Color(0xFF5A564C),
    immersiveSize = 24.sp,
    immersiveLineHeight = 34.sp,
    swatches = listOf(Color(0xFFF2EEE4)),
)

val ArtStyles = SectionStyles(light = ArtDesigned, dark = ArtDesigned)
