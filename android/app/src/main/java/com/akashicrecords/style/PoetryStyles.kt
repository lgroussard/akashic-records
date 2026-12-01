package com.akashicrecords.style

import androidx.compose.ui.graphics.Color
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp

// ---- Poésie « Encre de nuit »: a night manuscript — blue-black paper, moon-white verse in Cormorant Garamond italic,
// gold ink, and what is « written in the margin » (dates, observations, tags) in the Caveat hand, the notes in a pale
// blue ink. Designed dark first; the light set is the pale « vélin » of the board (blue-black ink, brown gold).
// Fonts (bundled, res/font): cormorant_garamond_{regular,italic,semibold,semibold_italic}.ttf, caveat_{regular,semibold}.ttf.

/** The set the section was designed in. */
val PoetryDark = SectionStyle(
    base = DarkBase,
    display = StyleFonts.cormorant,
    displayItalic = true,
    pageInsetStart = 26.dp,
    page = Color(0xFF111829),
    pageAlt = Color(0xFF161F34),
    card = Color(0xFF1D2740),
    bar = Color(0xFF111829),
    outline = Color(0x00000000),
    ink = Color(0xFFEDE7D7),
    inkSoft = Color(0xFFDCD5C4),
    inkMuted = Color(0xFF9C998F),
    inkFaint = Color(0xFF8A90A4),
    accent = Color(0xFFDDB86E),
    onAccent = Color(0xFF15100A),
    accentInk = Color(0xFFDDB86E),
    accentSoft = Color(0xFF1D2740),
    chip = Color(0xFF1D2740),
    chipInk = Color(0xFFDCD5C4),
    divider = Color(0xFF253049),
    mark = Color(0xFFDDB86E),
    rule = Color(0x00000000),
    onPhoto = Color(0xFFF3EFE4),
    writingSize = 21.sp,
    writingLineHeight = 30.sp,
    deep = Color(0xFF0A0E18),
    deepInk = Color(0xFFEDE7D7),
    deepMuted = Color(0xFF9C998F),
    deepRaised = Color(0xFF1D2740),
    deepRaisedInk = Color(0xFFEDE7D7),
    deepLight = Color(0xFFEDE7D7),
    deepTrack = Color(0xFF253049),
    immersiveSize = 24.sp,
    immersiveLineHeight = 34.sp,
    hand = StyleFonts.caveat,
    handInk = Color(0xFF9DBBEE),
)

/** « Vélin »: warm pale paper, blue-black ink, brown-gold accents, notes in a blue-ink hand. */
val PoetryLight = PoetryDark.copy(
    base = LightBase,
    page = Color(0xFFF5F2EA),
    pageAlt = Color(0xFFFCFAF5),
    card = Color(0xFFEAE6DB),
    bar = Color(0xFFF5F2EA),
    ink = Color(0xFF1A2238),
    inkSoft = Color(0xFF2B3450),
    inkMuted = Color(0xFF616479),
    inkFaint = Color(0xFF636474),
    accent = Color(0xFF94641C),
    onAccent = Color(0xFFFFF9EE),
    accentInk = Color(0xFF895D1A),
    accentSoft = Color(0xFFEAE6DB),
    chip = Color(0xFFEAE6DB),
    chipInk = Color(0xFF2B3450),
    divider = Color(0xFFDDD8CC),
    mark = Color(0xFF94641C),
    deep = Color(0xFF1A2238),
    deepInk = Color(0xFFF5F2EA),
    deepMuted = Color(0xFFDDD8CC),
    deepRaised = Color(0xFF2B3450),
    deepRaisedInk = Color(0xFFF5F2EA),
    deepLight = Color(0xFFF5F2EA),
    deepTrack = Color(0xFF6B6F86),
    handInk = Color(0xFF2A4C9C),
)

val PoetryStyles = SectionStyles(light = PoetryLight, dark = PoetryDark)
