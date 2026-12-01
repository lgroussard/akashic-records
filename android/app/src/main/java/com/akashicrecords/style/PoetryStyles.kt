package com.akashicrecords.style

import androidx.compose.ui.graphics.Color
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp

// ---- Poésie: an ivory page, the poem as the hero in a book serif, oxblood accent, very little chrome. ----
// The mockup's Cormorant Garamond is not bundled: Fraunces (the closest bundled serif) stands in.

val PoetryLight = SectionStyle(
    display = StyleFonts.fraunces,
    displayItalic = true,
    pageInsetStart = 30.dp,
    page = Color(0xFFFBF8F1),
    pageAlt = Color(0xFFF2EDE2),
    card = Color(0xFFF4EFE5),
    bar = Color(0xFFFBF8F1),
    outline = Color(0x00000000),
    ink = Color(0xFF2A2522),
    inkSoft = Color(0xFF3A332E),
    inkMuted = Color(0xFF7F7567),
    inkFaint = Color(0xFFA89F90),
    accent = Color(0xFF8A3B2E),
    onAccent = Color(0xFFFBF8F1),
    accentInk = Color(0xFF8A3B2E),
    accentSoft = Color(0xFFF3E2DC),
    chip = Color(0xFFF0EADF),
    chipInk = Color(0xFF5E554B),
    divider = Color(0xFFEDE6D8),
    mark = Color(0xFF8A3B2E),
    rule = Color(0x00000000),
    onPhoto = Color(0xFFFBF8F1),
    writingSize = 21.sp,
    writingLineHeight = 34.sp,
    deep = Color(0xFF2A2522),
    deepInk = Color(0xFFFBF8F1),
    deepMuted = Color(0xFFE6DFD2),
    deepRaised = Color(0xFF3A332E),
    deepRaisedInk = Color(0xFFFBF8F1),
    deepLight = Color(0xFFFBF8F1),
    deepTrack = Color(0xFF7F7567),
    immersiveSize = 24.sp,
    immersiveLineHeight = 36.sp,
)

/** Poésie in the dark: a wine night (hue ≈ 350°, L ≈ 9 %), ivory ink, the oxblood lifted to a soft coral (6.9:1). */
val PoetryDark = PoetryLight.copy(
    base = DarkBase,
    page = Color(0xFF1C1416),
    pageAlt = Color(0xFF281D20),
    card = Color(0xFF241A1D),
    bar = Color(0xFF1C1416),
    outline = Color(0xFF35272B),
    ink = Color(0xFFFBF8F1),
    inkSoft = Color(0xFFEDE7DC),
    inkMuted = Color(0xFFA7A29C),
    inkFaint = Color(0xFF7C7774),
    accent = Color(0xFFE0907F),
    onAccent = Color(0xFF1C1416),
    accentInk = Color(0xFFE59A8A),
    accentSoft = Color(0xFF3A2226),
    chip = Color(0xFF2E2225),
    chipInk = Color(0xFFE2D8CC),
    divider = Color(0xFF33262A),
    mark = Color(0xFFE0907F),
    deep = Color(0xFF120D0E),
    deepRaised = Color(0xFF2E2225),
    deepTrack = Color(0xFF4A3A3E),
)

val PoetryStyles = SectionStyles(light = PoetryLight, dark = PoetryDark)
