package com.akashicrecords.style

import androidx.compose.ui.graphics.Color
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp

// ---- Courses, « Marché » (Courses.dc.html): kraft-paper page, a market slate at the head (title in chalk, Young
// Serif), tomato to act, leaf green to tick. The slate is [SectionStyle.deep] (its chalk [deepInk], its muted chalk
// [deepMuted]); the tick is [SectionStyle.mark]; the round « + » beside the add field is [chip]/[chipInk]. ----

val CoursesLight = SectionStyle(
    display = StyleFonts.youngSerif,
    displayItalic = false,
    pageInsetStart = 24.dp,
    page = Color(0xFFF4F1E8),
    pageAlt = Color(0xFFE9E3D3),
    card = Color(0xFFFFFFFF),
    bar = Color(0xFFE9E3D3),
    outline = Color(0x00000000),
    ink = Color(0xFF1E2B22),
    inkSoft = Color(0xFF4A5444),
    inkMuted = Color(0xFF5D665B),
    inkFaint = Color(0xFF676E63),
    accent = Color(0xFFD44226),
    onAccent = Color(0xFFFFFFFF),
    accentInk = Color(0xFFB5381F),
    accentSoft = Color(0xFFF6DED6),
    chip = Color(0xFFE9E3D3),
    chipInk = Color(0xFF5D665B),
    divider = Color(0xFFECE6D8),
    mark = Color(0xFF4C8A3A),
    rule = Color(0x00000000),
    onPhoto = Color(0xFFFFFFFF),
    writingSize = 16.sp,
    writingLineHeight = 22.sp,
    deep = Color(0xFF26302B),
    deepInk = Color(0xFFF4F1E8),
    deepMuted = Color(0xFFBFC8BE),
    deepRaised = Color(0xFF33403A),
    deepRaisedInk = Color(0xFFF4F1E8),
    // The ✓ inside a filled tick.
    deepLight = Color(0xFFFFFFFF),
    deepTrack = Color(0xFF4A5444),
    immersiveSize = 28.sp,
    immersiveLineHeight = 37.sp,
)

/** Courses in the dark: a green-black market at night (hue ≈ 170°, L ≈ 8 %), the kraft paper as ink, tomato and leaf lifted. */
val CoursesDark = CoursesLight.copy(
    base = DarkBase,
    page = Color(0xFF101716),
    pageAlt = Color(0xFF1E2826),
    card = Color(0xFF161E1C),
    bar = Color(0xFF1E2826),
    outline = Color(0xFF24302D),
    ink = Color(0xFFF4F1E8),
    inkSoft = Color(0xFFD6D6CC),
    inkMuted = Color(0xFFA3A69C),
    inkFaint = Color(0xFF82877E),
    accent = Color(0xFFF07A5E),
    onAccent = Color(0xFF101716),
    accentInk = Color(0xFFF28A70),
    accentSoft = Color(0xFF3A2620),
    chip = Color(0xFF1E2826),
    chipInk = Color(0xFFA3A69C),
    divider = Color(0xFF222C2A),
    mark = Color(0xFF8BC37A),
    deep = Color(0xFF1E2926),
    deepInk = Color(0xFFF4F1E8),
    deepMuted = Color(0xFFAEB8AE),
    deepRaised = Color(0xFF2A3633),
    deepLight = Color(0xFF101716),
    deepTrack = Color(0xFF3A4643),
)

val CoursesStyles = SectionStyles(light = CoursesLight, dark = CoursesDark)
