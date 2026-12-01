package com.akashicrecords.style

import androidx.compose.ui.graphics.Color
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp

// ---- Lecture: a warm library, books in progress up front, umber ink, a leather-brown accent. ----
// The mockup's Literata is not bundled: Fraunces (the closest bundled book serif) stands in for the titles.
// The page of a book keeps the reader's own settings (Clair / Sépia / Sombre, font, size): these sets dress the
// library and the reader's bars only. accentSoft = the highlighter yellow (passages); rule = the shelf plank.

val LectureLight = SectionStyle(
    display = StyleFonts.fraunces,
    displayItalic = false,
    pageInsetStart = 22.dp,
    page = Color(0xFFF4ECDD),
    pageAlt = Color(0xFFEADFCB),
    card = Color(0xFFFBF6EC),
    bar = Color(0xFFF7F0E2),
    outline = Color(0x00000000),
    ink = Color(0xFF3A2A1A),
    inkSoft = Color(0xFF5A4430),
    inkMuted = Color(0xFF79664D),
    inkFaint = Color(0xFF78674F),
    accent = Color(0xFF7A4A1E),
    onAccent = Color(0xFFF7F0E2),
    accentInk = Color(0xFF7A4A1E),
    accentSoft = Color(0xFFF2D98A),
    chip = Color(0xFFE2D4BC),
    chipInk = Color(0xFF5A4430),
    divider = Color(0xFFEADFCB),
    mark = Color(0xFF7A4A1E),
    rule = Color(0xFFC9B08A),
    onPhoto = Color(0xFFF7F0E2),
    writingSize = 18.sp,
    writingLineHeight = 31.sp,
    deep = Color(0xFF3A2A1A),
    deepInk = Color(0xFFF7F0E2),
    deepMuted = Color(0xFFE2D4BC),
    deepRaised = Color(0xFF5A4430),
    deepRaisedInk = Color(0xFFF7F0E2),
    deepLight = Color(0xFFF7F0E2),
    deepTrack = Color(0xFF7E6A50),
    immersiveSize = 24.sp,
    immersiveLineHeight = 34.sp,
)

/**
 * Lecture in the dark: a library at night in a low-saturation umber (hue ≈ 30°, S ≈ 14 %, L ≈ 9 %; greyer than
 * Recettes' terracotta night), the paper as ink, the leather accent lifted to amber (8.4:1), the highlighter a deep
 * ochre under light ink.
 */
val LectureDark = LectureLight.copy(
    base = DarkBase,
    page = Color(0xFF1A1714),
    pageAlt = Color(0xFF27221D),
    card = Color(0xFF221E1A),
    bar = Color(0xFF1F1B17),
    outline = Color(0xFF332D27),
    ink = Color(0xFFF4ECDD),
    inkSoft = Color(0xFFE6DCCA),
    inkMuted = Color(0xFFA7A097),
    inkFaint = Color(0xFF8D867E),
    accent = Color(0xFFD9A066),
    onAccent = Color(0xFF1A1714),
    accentInk = Color(0xFFDDA870),
    accentSoft = Color(0xFF4A3B1A),
    chip = Color(0xFF332D27),
    chipInk = Color(0xFFE2D4BC),
    divider = Color(0xFF2E2823),
    mark = Color(0xFFD9A066),
    rule = Color(0xFF4A3F33),
    deep = Color(0xFF110F0D),
    deepMuted = Color(0xFFCFC3AE),
    deepRaised = Color(0xFF2E2823),
    deepTrack = Color(0xFF4A4036),
)

val LectureStyles = SectionStyles(light = LectureLight, dark = LectureDark)
