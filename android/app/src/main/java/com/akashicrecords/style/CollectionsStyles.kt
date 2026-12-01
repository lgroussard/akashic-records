package com.akashicrecords.style

import androidx.compose.ui.graphics.Color
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp

// ---- Collections: a cinema at night (Collections.dc.html), designed dark: the same set in both modes. ----

val CollectionsSet = SectionStyle(
    base = DarkBase,
    display = ExtraFonts.interBold, // Bebas Neue in the mockup: not bundled
    displayItalic = false,
    pageInsetStart = 22.dp,
    page = Color(0xFF0A0A0A),
    pageAlt = Color(0xFF141414),
    card = Color(0xFF1C1C1C),
    bar = Color(0xFF1C1C1C),
    outline = Color(0xFF262626),
    ink = Color(0xFFFFFFFF),
    inkSoft = Color(0xFFDDDDDD),
    inkMuted = Color(0xFFA0A0A0),
    inkFaint = Color(0xFF8A8A8A),
    accent = Color(0xFFE5484D),
    onAccent = Color(0xFFFFFFFF),
    accentInk = Color(0xFFF06A6E),
    accentSoft = Color(0xFF1C1C1C),
    chip = Color(0xFF1C1C1C),
    chipInk = Color(0xFFDDDDDD),
    divider = Color(0xFF1F1F1F),
    mark = Color(0xFFE5484D),
    rule = Color(0x00000000),
    onPhoto = Color(0xFFFFFFFF),
    writingSize = 15.sp,
    writingLineHeight = 23.sp,
    deep = Color(0xFF000000),
    deepInk = Color(0xFFFFFFFF),
    deepMuted = Color(0xFFCFCFCF),
    deepRaised = Color(0xFF1C1C1C),
    deepRaisedInk = Color(0xFFFFFFFF),
    deepLight = Color(0xFFFFFFFF),
    deepTrack = Color(0xFF333333),
    immersiveSize = 28.sp,
    immersiveLineHeight = 37.sp,
)

val CollectionsStyles = SectionStyles(light = CollectionsSet, dark = CollectionsSet)

/** Shelf titles by tier (S, A, B, C, D): red, amber, then cooler and quieter down the tiers. */
val CollectionsTierColors = listOf(
    Color(0xFFE5484D),
    Color(0xFFF0A35E),
    Color(0xFF6FB5E0),
    Color(0xFFA0A0A0),
    Color(0xFF7A7A7A),
)

/** The darkening at the foot of the « Ce soir » poster, under its title. */
val CollectionsScrim = Color(0xD9000000)
