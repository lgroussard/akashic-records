package com.akashicrecords.style

import androidx.compose.ui.graphics.Color
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp

// ---- Organisation: a sage notebook, forest green, small mono labels (Organisation.dc.html). ----

val OrganisationLight = SectionStyle(
    display = ExtraFonts.interBold, // DM Sans in the mockup: not bundled
    displayItalic = false,
    pageInsetStart = 22.dp,
    page = Color(0xFFF4F5F2),
    pageAlt = Color(0xFFE7EAE4),
    card = Color(0xFFFFFFFF),
    bar = Color(0xFFFFFFFF),
    outline = Color(0x00000000),
    ink = Color(0xFF1E2A22),
    inkSoft = Color(0xFF3A463E),
    inkMuted = Color(0xFF5F6A62),
    inkFaint = Color(0xFF687169),
    accent = Color(0xFF2F6B4F),
    onAccent = Color(0xFFFFFFFF),
    accentInk = Color(0xFF2F6B4F),
    accentSoft = Color(0xFFE7F0EA),
    chip = Color(0xFFE1E4DE),
    chipInk = Color(0xFF3A463E),
    /** Also the empty part of a progress bar. */
    divider = Color(0xFFE1E4DE),
    /** Every other project's colour (the first ones get [accent]). */
    mark = Color(0xFF6E9474),
    rule = Color(0x00000000),
    onPhoto = Color(0xFFFFFFFF),
    writingSize = 15.sp,
    writingLineHeight = 23.sp,
    deep = Color(0xFF1E4A36),
    deepInk = Color(0xFFFFFFFF),
    deepMuted = Color(0xFFCFE0D5),
    deepRaised = Color(0xFF2F6B4F),
    deepRaisedInk = Color(0xFFFFFFFF),
    deepLight = Color(0xFFFFFFFF),
    deepTrack = Color(0xFFD5DCD3),
    immersiveSize = 28.sp,
    immersiveLineHeight = 37.sp,
)

/**
 * Organisation in the dark: a forest night (hue ≈ 140°, L ≈ 9 %), the sage paper as ink, the green lifted to a soft
 * mint (≈ 8:1 on the page) with dark ink on it when filled.
 */
val OrganisationDark = OrganisationLight.copy(
    base = DarkBase,
    page = Color(0xFF111A14),
    pageAlt = Color(0xFF18231B),
    card = Color(0xFF18231C),
    bar = Color(0xFF18231C),
    outline = Color(0xFF253329),
    ink = Color(0xFFF4F5F2),
    inkSoft = Color(0xFFD6DCD5),
    inkMuted = Color(0xFF9FA8A0),
    inkFaint = Color(0xFF838C84),
    accent = Color(0xFF7FC29E),
    onAccent = Color(0xFF111A14),
    accentInk = Color(0xFF8DCDA9),
    accentSoft = Color(0xFF1F3326),
    chip = Color(0xFF1E2A22),
    chipInk = Color(0xFFD0D8CF),
    divider = Color(0xFF26342B),
    mark = Color(0xFFA5C4AA),
    deep = Color(0xFF0B120D),
    deepTrack = Color(0xFF26342B),
)

val OrganisationStyles = SectionStyles(light = OrganisationLight, dark = OrganisationDark)
