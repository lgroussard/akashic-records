package com.akashicrecords.style

import androidx.compose.ui.graphics.Color
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp

// ---- Mots croisés: black and white like a newspaper page, big letters, sharp squares. ----
// The mockup's faces are not bundled: Fraunces stands in for Playfair Display (titles), Inter Bold for Libre
// Franklin (letters, labels).
// Section-specific roles: card = an open square, deep = a black square, pageAlt = the keyboard tray,
// bar / onPhoto = the clue bar and its text, accentSoft = the selected square, swatches[0] = the squares of the
// current word, swatches[1] = a wrong letter.

val CrosswordLight = SectionStyle(
    display = StyleFonts.fraunces,
    displayItalic = false,
    pageInsetStart = 22.dp,
    page = Color(0xFFFFFFFF),
    pageAlt = Color(0xFFE8E8E8),
    card = Color(0xFFFFFFFF),
    bar = Color(0xFF111111),
    outline = Color(0xFF111111),
    ink = Color(0xFF111111),
    inkSoft = Color(0xFF333333),
    inkMuted = Color(0xFF555555),
    inkFaint = Color(0xFF747474),
    accent = Color(0xFF111111),
    onAccent = Color(0xFFFFFFFF),
    accentInk = Color(0xFF111111),
    accentSoft = Color(0xFFF2D98A),
    chip = Color(0xFFFFFFFF),
    chipInk = Color(0xFF111111),
    divider = Color(0xFFDDDDDD),
    mark = Color(0xFF111111),
    rule = Color(0xFF999999),
    onPhoto = Color(0xFFFFFFFF),
    writingSize = 15.sp,
    writingLineHeight = 22.sp,
    deep = Color(0xFF111111),
    deepInk = Color(0xFFFFFFFF),
    deepMuted = Color(0xFFBBBBBB),
    deepRaised = Color(0xFF2A2A2A),
    deepRaisedInk = Color(0xFFFFFFFF),
    deepLight = Color(0xFFFFFFFF),
    deepTrack = Color(0xFF555555),
    immersiveSize = 24.sp,
    immersiveLineHeight = 34.sp,
    swatches = listOf(Color(0xFFDCEBFF), Color(0xFFC62828)),
)

/**
 * Mots croisés in the dark: the newspaper read at night, a faintly cool ink-black page (hue ≈ 215°, L ≈ 8 %),
 * open squares a few steps lighter, black squares darker than the page, newsprint white as ink; the selected
 * square a deep ochre, the word a deep blue, a wrong letter a lifted red (5.6:1 on the squares).
 */
val CrosswordDark = CrosswordLight.copy(
    base = DarkBase,
    page = Color(0xFF121417),
    pageAlt = Color(0xFF1B1E22),
    card = Color(0xFF23262B),
    bar = Color(0xFF2C3036),
    outline = Color(0xFF8A8F96),
    ink = Color(0xFFF2F2F0),
    inkSoft = Color(0xFFDADADA),
    inkMuted = Color(0xFFA3A6AA),
    inkFaint = Color(0xFF8B8F94),
    accent = Color(0xFFF2F2F0),
    onAccent = Color(0xFF121417),
    accentInk = Color(0xFFF2F2F0),
    accentSoft = Color(0xFF6B5520),
    chip = Color(0xFF2C3036),
    chipInk = Color(0xFFF2F2F0),
    divider = Color(0xFF2C3036),
    mark = Color(0xFFF2F2F0),
    rule = Color(0xFF4A4F56),
    onPhoto = Color(0xFFF2F2F0),
    deep = Color(0xFF07080A),
    deepRaised = Color(0xFF2C3036),
    swatches = listOf(Color(0xFF22344D), Color(0xFFFF7A70)),
)

val CrosswordStyles = SectionStyles(light = CrosswordLight, dark = CrosswordDark)
