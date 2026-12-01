package com.akashicrecords.style

import androidx.compose.ui.graphics.Color
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp

// ---- Calendrier: crisp white page, navy ink, the day as a timeline of tinted cards (Calendrier.dc.html). ----

val CalendarLight = SectionStyle(
    display = ExtraFonts.interBold,
    displayItalic = false,
    pageInsetStart = 24.dp,
    page = Color(0xFFFFFFFF),
    pageAlt = Color(0xFFF3F6FF),
    card = Color(0xFFF3F6FF),
    bar = Color(0xFFF3F6FF),
    outline = Color(0x00000000),
    ink = Color(0xFF14213D),
    inkSoft = Color(0xFF4A5A7A),
    inkMuted = Color(0xFF61708F),
    inkFaint = Color(0xFF616F8F),
    accent = Color(0xFF14213D),
    onAccent = Color(0xFFFFFFFF),
    accentInk = Color(0xFF2F5FD0),
    accentSoft = Color(0xFFEEF3FF),
    chip = Color(0xFFF3F6FF),
    chipInk = Color(0xFF4A5A7A),
    divider = Color(0xFFE6EAF2),
    mark = Color(0xFF5B8CFF),
    rule = Color(0x00000000),
    onPhoto = Color(0xFFFFFFFF),
    writingSize = 15.sp,
    writingLineHeight = 23.sp,
    deep = Color(0xFF14213D),
    deepInk = Color(0xFFFFFFFF),
    deepMuted = Color(0xFFC9D3EA),
    deepRaised = Color(0xFF22325A),
    deepRaisedInk = Color(0xFFFFFFFF),
    deepLight = Color(0xFFFFFFFF),
    deepTrack = Color(0xFF4A5A7A),
    immersiveSize = 28.sp,
    immersiveLineHeight = 37.sp,
)

/**
 * Calendrier in the dark: a navy night (hue ≈ 222°, L ≈ 10 %), the cool white as ink, the selected day lifted to a
 * pale periwinkle with dark ink, the blue link colour lifted (≈ 7.6:1 on the page).
 */
val CalendarDark = CalendarLight.copy(
    base = DarkBase,
    page = Color(0xFF0E1422),
    pageAlt = Color(0xFF18203A),
    card = Color(0xFF161E30),
    bar = Color(0xFF1A2236),
    outline = Color(0xFF26304A),
    ink = Color(0xFFF3F6FF),
    inkSoft = Color(0xFFD5DCEC),
    inkMuted = Color(0xFF98A1B6),
    inkFaint = Color(0xFF7F879A),
    accent = Color(0xFFC9D6FF),
    onAccent = Color(0xFF0E1422),
    accentInk = Color(0xFF8FB0FF),
    accentSoft = Color(0xFF1E2A48),
    chip = Color(0xFF1A2236),
    chipInk = Color(0xFFC5CEE2),
    divider = Color(0xFF222B40),
    mark = Color(0xFF7FA5FF),
    deep = Color(0xFF0A0F1A),
    deepRaised = Color(0xFF1A2236),
    deepTrack = Color(0xFF26304A),
)

val CalendarStyles = SectionStyles(light = CalendarLight, dark = CalendarDark)
