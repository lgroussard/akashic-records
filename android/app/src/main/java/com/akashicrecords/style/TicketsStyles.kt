package com.akashicrecords.style

import androidx.compose.ui.graphics.Color
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp

// ---- Billets: paper tickets on a kraft desk, a stub torn on a dashed line (Billets.dc.html). ----

val TicketsLight = SectionStyle(
    display = ExtraFonts.interBold, // Oswald in the mockup: not bundled (the screen sets its titles in capitals)
    displayItalic = false,
    pageInsetStart = 22.dp,
    page = Color(0xFFEFE9DD),
    pageAlt = Color(0xFFE5DDCC),
    card = Color(0xFFFFFDF7),
    bar = Color(0xFFFFFDF7),
    outline = Color(0x00000000),
    ink = Color(0xFF2A241A),
    inkSoft = Color(0xFF5A5040),
    inkMuted = Color(0xFF726753),
    inkFaint = Color(0xFF716755),
    accent = Color(0xFFCB4C24),
    onAccent = Color(0xFFFFFFFF),
    accentInk = Color(0xFFAB401C),
    accentSoft = Color(0xFFF6DDD0),
    chip = Color(0xFFE5DDCC),
    chipInk = Color(0xFF5A5040),
    /** The dashed tear line of a ticket. */
    divider = Color(0xFFD8CDB6),
    mark = Color(0xFFD9542B),
    rule = Color(0x00000000),
    onPhoto = Color(0xFFFFFFFF),
    writingSize = 15.sp,
    writingLineHeight = 23.sp,
    // The coloured head of the next ticket, and its ink.
    deep = Color(0xFF0A6E64),
    deepInk = Color(0xFFFFFFFF),
    deepMuted = Color(0xFFD5F3EE),
    deepRaised = Color(0xFF085850),
    deepRaisedInk = Color(0xFFFFFFFF),
    /** The paper a ticket's file is shown on (PDF pages are white). */
    deepLight = Color(0xFFFFFFFF),
    deepTrack = Color(0xFFD8CDB6),
    immersiveSize = 28.sp,
    immersiveLineHeight = 37.sp,
)

/**
 * Billets in the dark: a kraft-brown night (hue ≈ 40°, L ≈ 9 %), the ticket paper as ink, the orange lifted
 * (≈ 6.5:1 on the page). The ticket's coloured head and its file keep their colours.
 */
val TicketsDark = TicketsLight.copy(
    base = DarkBase,
    page = Color(0xFF1A1712),
    pageAlt = Color(0xFF221E17),
    card = Color(0xFF25211A),
    bar = Color(0xFF25211A),
    outline = Color(0xFF332D24),
    ink = Color(0xFFFFFDF7),
    inkSoft = Color(0xFFE3DCCC),
    inkMuted = Color(0xFFA7A196),
    inkFaint = Color(0xFF908A7F),
    accent = Color(0xFFEE7A52),
    onAccent = Color(0xFF1A1712),
    accentInk = Color(0xFFF08A64),
    accentSoft = Color(0xFF3A2419),
    chip = Color(0xFF2C271F),
    chipInk = Color(0xFFE0D6C4),
    divider = Color(0xFF3F382C),
    mark = Color(0xFFEE7A52),
    deepTrack = Color(0xFF3F382C),
)

val TicketsStyles = SectionStyles(light = TicketsLight, dark = TicketsDark)
