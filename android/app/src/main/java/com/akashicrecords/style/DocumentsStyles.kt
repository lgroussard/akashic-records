package com.akashicrecords.style

import androidx.compose.runtime.Composable
import androidx.compose.runtime.Immutable
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp

// ---- Archives › Documents: a wallet of papers, green-grey and calm (Documents.dc.html). The PC frame of the mockup
// is light, the phone frame dark: light set = the PC palette, dark set = the phone's. ----

val DocumentsLight = SectionStyle(
    display = ExtraFonts.interBold,
    displayItalic = false,
    pageInsetStart = 22.dp,
    page = Color(0xFFEEF2F0),
    pageAlt = Color(0xFFE2E8E6),
    card = Color(0xFFFFFFFF),
    bar = Color(0xFFFFFFFF),
    outline = Color(0x00000000),
    ink = Color(0xFF173A32),
    inkSoft = Color(0xFF2E5047),
    inkMuted = Color(0xFF5A7A70),
    inkFaint = Color(0xFF6A7F78),
    accent = Color(0xFF2B7A68),
    onAccent = Color(0xFFFFFFFF),
    accentInk = Color(0xFF236A5A),
    accentSoft = Color(0xFFDCEBE6),
    chip = Color(0xFFE2E8E6),
    chipInk = Color(0xFF2E5047),
    divider = Color(0xFFE2E8E6),
    /** An expiry coming soon (3 months). */
    mark = Color(0xFFB5651D),
    rule = Color(0x00000000),
    onPhoto = Color(0xFFFFFFFF),
    writingSize = 15.sp,
    writingLineHeight = 23.sp,
    deep = Color(0xFF173A32),
    deepInk = Color(0xFFE6F2EE),
    deepMuted = Color(0xFF8FC7B6),
    deepRaised = Color(0xFF1F4A40),
    deepRaisedInk = Color(0xFFE6F2EE),
    deepLight = Color(0xFFFFFFFF),
    deepTrack = Color(0xFF5A7A70),
    immersiveSize = 28.sp,
    immersiveLineHeight = 37.sp,
)

/** The phone frame of the mockup: deep green night (hue ≈ 165°, L ≈ 10 %), pale mint ink, the green lifted for text. */
val DocumentsDark = DocumentsLight.copy(
    base = DarkBase,
    page = Color(0xFF10201C),
    pageAlt = Color(0xFF162A25),
    card = Color(0xFF183029),
    bar = Color(0xFF183029),
    outline = Color(0xFF24423A),
    ink = Color(0xFFE6F2EE),
    inkSoft = Color(0xFFC4DCD4),
    inkMuted = Color(0xFF8FB0A5),
    inkFaint = Color(0xFF6FA594),
    accent = Color(0xFF2B7A68),
    onAccent = Color(0xFFFFFFFF),
    accentInk = Color(0xFF6FC7AE),
    accentSoft = Color(0xFF1C3A33),
    chip = Color(0xFF183029),
    chipInk = Color(0xFFC4DCD4),
    divider = Color(0xFF203A33),
    mark = Color(0xFFE0A060),
    deep = Color(0xFF0A1613),
)

val DocumentsStyles = SectionStyles(light = DocumentsLight, dark = DocumentsDark)

/** One card of the wallet: its paper, its title ink, its small (mono) lines. */
@Immutable
data class WalletCard(val paper: Color, val ink: Color, val ink2: Color)

/** The wallet's cards by category, and the colour of an expired paper, for one theme. */
@Immutable
data class DocumentsWallet(val cards: Map<String, WalletCard>, val other: WalletCard, val expired: Color)

private val WalletCards = mapOf(
    "Identité" to WalletCard(Color(0xFF1F4A40), Color(0xFFE6F2EE), Color(0xFF8FC7B6)),
    "Santé" to WalletCard(Color(0xFF3A6A3A), Color(0xFFEEF8EA), Color(0xFFA8D49A)),
    "Logement" to WalletCard(Color(0xFF6A5A2A), Color(0xFFFBF4E0), Color(0xFFD8C48A)),
    "Travail" to WalletCard(Color(0xFF2B5A70), Color(0xFFE6F2FA), Color(0xFF9AC7DE)),
    "Banque et impôts" to WalletCard(Color(0xFF4A3A6A), Color(0xFFF0EAFA), Color(0xFFBFAEE0)),
    "Véhicule" to WalletCard(Color(0xFF6A3A2A), Color(0xFFFAECE6), Color(0xFFE0A88F)),
    "Études" to WalletCard(Color(0xFF2A4A6A), Color(0xFFE6EEF8), Color(0xFF9AB7DA)),
)

val DocumentsWalletLight = DocumentsWallet(WalletCards, WalletCard(Color(0xFFFFFFFF), Color(0xFF173A32), Color(0xFF5A7A70)), expired = Color(0xFFB3261E))
val DocumentsWalletDark = DocumentsWallet(WalletCards, WalletCard(Color(0xFFE9EEEC), Color(0xFF173A32), Color(0xFF5A7A70)), expired = Color(0xFFF2A0A0))

@Composable
fun rememberDocumentsWallet(): DocumentsWallet = if (isDarkStyle()) DocumentsWalletDark else DocumentsWalletLight
