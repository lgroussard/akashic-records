package com.akashicrecords.style

import androidx.compose.ui.graphics.Color
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp

// ---- Archives › Photos: a darkroom, warm black and amber (Photos.dc.html). Designed dark on both frames of the
// mockup (PC and phone), so, like Collections, the same set in both modes. ----

val PhotosSet = SectionStyle(
    base = DarkBase,
    display = StyleFonts.fraunces, // Instrument Serif in the mockup: not bundled
    displayItalic = false,
    pageInsetStart = 20.dp,
    page = Color(0xFF151311),
    pageAlt = Color(0xFF1C1916),
    card = Color(0xFF221E1A),
    bar = Color(0xFF221E1A),
    outline = Color(0xFF2E2924),
    ink = Color(0xFFF5E9DA),
    inkSoft = Color(0xFFCDBEA8),
    inkMuted = Color(0xFFA8977F),
    inkFaint = Color(0xFF918778),
    accent = Color(0xFFF0A35E),
    onAccent = Color(0xFF1A1714),
    accentInk = Color(0xFFF0A35E),
    accentSoft = Color(0xFF2E2419),
    chip = Color(0xFF221E1A),
    chipInk = Color(0xFFCDBEA8),
    divider = Color(0xFF2A2520),
    /** The ★ of a favourite. */
    mark = Color(0xFFF2C14E),
    rule = Color(0x00000000),
    onPhoto = Color(0xFFFFFFFF),
    writingSize = 15.sp,
    writingLineHeight = 23.sp,
    deep = Color(0xFF0B0A09),
    deepInk = Color(0xFFF5E9DA),
    deepMuted = Color(0xFFCDBEA8),
    deepRaised = Color(0xFF221E1A),
    deepRaisedInk = Color(0xFFF5E9DA),
    deepLight = Color(0xFFF5E9DA),
    deepTrack = Color(0xFF3A332C),
    immersiveSize = 28.sp,
    immersiveLineHeight = 37.sp,
)

val PhotosStyles = SectionStyles(light = PhotosSet, dark = PhotosSet)
