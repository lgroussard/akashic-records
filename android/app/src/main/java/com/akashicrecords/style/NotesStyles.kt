package com.akashicrecords.style

import androidx.compose.ui.graphics.Color
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp

// ---- Notes: a board of sticky notes on a pale paper, brown-olive ink, gold accent. ----
// The mockup's handwritten face (Kalam) is not bundled: Fraunces stands in for the titles.

val NotesLight = SectionStyle(
    display = StyleFonts.fraunces,
    displayItalic = false,
    pageInsetStart = 22.dp,
    page = Color(0xFFFBF7EC),
    pageAlt = Color(0xFFF3ECD8),
    card = Color(0xFFFFFFFF),
    bar = Color(0xFFF3ECD8),
    outline = Color(0xFFEDE3C8),
    ink = Color(0xFF3A3220),
    inkSoft = Color(0xFF5A4E30),
    inkMuted = Color(0xFF726542),
    inkFaint = Color(0xFF7C7048),
    accent = Color(0xFF8A6508),
    onAccent = Color(0xFFFFFFFF),
    accentInk = Color(0xFF856108),
    accentSoft = Color(0xFFF5E9C4),
    chip = Color(0xFFF1E8CF),
    chipInk = Color(0xFF5A4E30),
    divider = Color(0xFFEDE3C8),
    mark = Color(0xFFB8860B),
    rule = Color(0x00000000),
    onPhoto = Color(0xFFFBF7EC),
    writingSize = 17.sp,
    writingLineHeight = 27.sp,
    deep = Color(0xFF3A3220),
    deepInk = Color(0xFFFBF7EC),
    deepMuted = Color(0xFFE6DCC0),
    deepRaised = Color(0xFF5A4E30),
    deepRaisedInk = Color(0xFFFBF7EC),
    deepLight = Color(0xFFFBF7EC),
    deepTrack = Color(0xFF8A7A50),
    immersiveSize = 24.sp,
    immersiveLineHeight = 34.sp,
    // Sticky papers: yellow, white, green, peach, blue.
    swatches = listOf(Color(0xFFFFF1A8), Color(0xFFFFFFFF), Color(0xFFDDEFD8), Color(0xFFFFE1D2), Color(0xFFE4E8FF)),
)

/**
 * Notes in the dark: olive-brown night (hue ≈ 45°, L ≈ 9 %), the pale paper as ink, gold lifted (7.9:1), the
 * sticky papers as deep tints of their colours (same order), outlined instead of shadowed.
 */
val NotesDark = NotesLight.copy(
    base = DarkBase,
    page = Color(0xFF1A1710),
    pageAlt = Color(0xFF262117),
    card = Color(0xFF221E15),
    bar = Color(0xFF262117),
    outline = Color(0xFF353022),
    ink = Color(0xFFFBF7EC),
    inkSoft = Color(0xFFEDE5CF),
    inkMuted = Color(0xFFA6A193),
    inkFaint = Color(0xFF8B877A),
    accent = Color(0xFFDDB04A),
    onAccent = Color(0xFF1A1710),
    accentInk = Color(0xFFE2B856),
    accentSoft = Color(0xFF3A3018),
    chip = Color(0xFF2E2819),
    chipInk = Color(0xFFE6DCC0),
    divider = Color(0xFF2E2819),
    mark = Color(0xFFDDB04A),
    deep = Color(0xFF110F0A),
    deepRaised = Color(0xFF2E2819),
    deepTrack = Color(0xFF4A4330),
    swatches = listOf(Color(0xFF3A3318), Color(0xFF2A261E), Color(0xFF1F2E1D), Color(0xFF3A271F), Color(0xFF23273B)),
)

val NotesStyles = SectionStyles(light = NotesLight, dark = NotesDark)
