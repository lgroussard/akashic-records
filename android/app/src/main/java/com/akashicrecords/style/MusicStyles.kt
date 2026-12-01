package com.akashicrecords.style

import androidx.compose.ui.graphics.Color
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp

// ---- Musique, the phone's full player: a plum night fading to black (Musique.dc.html, phone frame), designed dark:
// the same set in both modes. ----

val MusicSet = SectionStyle(
    base = DarkBase,
    display = ExtraFonts.interBold, // Space Grotesk in the mockup: not bundled
    displayItalic = false,
    pageInsetStart = 30.dp,
    page = Color(0xFF0C0A0E),
    pageAlt = Color(0xFF3A1530),
    card = Color(0xFF2A1F27),
    bar = Color(0xFF2A1F27),
    outline = Color(0xFF3A2C36),
    ink = Color(0xFFFFFFFF),
    inkSoft = Color(0xFFE7C9DA),
    inkMuted = Color(0xFFC9A8BC),
    inkFaint = Color(0xFFA08AA0),
    // The big round play button: white, the plum as its ink.
    accent = Color(0xFFFFFFFF),
    onAccent = Color(0xFF3A1530),
    accentInk = Color(0xFFF07AB6),
    accentSoft = Color(0xFF2A1F27),
    chip = Color(0xFF2A1F27),
    chipInk = Color(0xFFF7E6EF),
    divider = Color(0xFF2A1F27),
    mark = Color(0xFFF07AB6),
    rule = Color(0x00000000),
    onPhoto = Color(0xFFFFFFFF),
    writingSize = 15.sp,
    writingLineHeight = 23.sp,
    // The top of the screen's gradient.
    deep = Color(0xFF8A2F5E),
    deepInk = Color(0xFFFFFFFF),
    deepMuted = Color(0xFFE7C9DA),
    deepRaised = Color(0xFF3A1530),
    deepRaisedInk = Color(0xFFFFFFFF),
    deepLight = Color(0xFFFFFFFF),
    /** The unplayed part of the position bar. */
    deepTrack = Color(0x33FFFFFF),
    immersiveSize = 28.sp,
    immersiveLineHeight = 37.sp,
)

val MusicStyles = SectionStyles(light = MusicSet, dark = MusicSet)

/** The square standing in for the cover (no cover is known for a playing track): amber → pink → violet. */
val MusicArtGradient = listOf(Color(0xFFF0A35E), Color(0xFFE04F9A), Color(0xFF4A2A8A))

/**
 * The squares standing in for album covers in the library (Musique-Bibliotheque.dc.html): one per album, picked by
 * its name, so an album keeps its colours from one visit to the next.
 */
val MusicAlbumGradients = listOf(
    listOf(Color(0xFFF07A5E), Color(0xFFE04F9A), Color(0xFF8A3FC8)),
    listOf(Color(0xFFF0C05E), Color(0xFFF07A5E), Color(0xFFE04F9A)),
    listOf(Color(0xFFC08AF0), Color(0xFF8A3FC8), Color(0xFF4A2A8A)),
    listOf(Color(0xFF5EA8F0), Color(0xFF4A6AE0), Color(0xFF6A3FC8)),
    listOf(Color(0xFF5EF0C0), Color(0xFF3FB89A), Color(0xFF2A7A8A)),
    MusicArtGradient,
)