package com.akashicrecords

import android.content.res.Configuration
import android.view.ViewTreeObserver
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.LocalView
import androidx.core.view.ViewCompat
import androidx.core.view.WindowInsetsCompat
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.luminance
import com.akashicrecords.style.SectionStyle
import com.akashicrecords.style.SectionStyles

/**
 * What the screens tell the app's frame (the bottom bar in MainActivity): a book is open in the reader (the bar
 * steps aside, the page gets the height), and which section colours the bar wears in the new look when a sub-page
 * has its own (Recettes inside Quotidien…). Observable state: the frame recomposes when either changes.
 */
object AppChrome {
    /** A book is open (epub, PDF or comic reader). */
    var reading by mutableStateOf(false)
        internal set

    /** The colours of the page on screen, when it differs from its section's own (null = the section's). */
    var barStyles by mutableStateOf<SectionStyles?>(null)
        internal set
}

/** Call from the reader: while it is on screen, the bottom bar is hidden. */
@Composable
fun HideBottomBarWhileShown() {
    DisposableEffect(Unit) {
        AppChrome.reading = true
        onDispose { AppChrome.reading = false }
    }
}

/** Call from a page with its own colours (new look): the bottom bar wears [styles] while the page is shown. */
@Composable
fun TintBottomBar(styles: SectionStyles) {
    DisposableEffect(styles) {
        AppChrome.barStyles = styles
        onDispose { if (AppChrome.barStyles == styles) AppChrome.barStyles = null }
    }
}

/** True when the screen is wider than tall (the phone turned sideways). */
@Composable
fun isLandscape(): Boolean = LocalConfiguration.current.orientation == Configuration.ORIENTATION_LANDSCAPE

/**
 * True while the on-screen keyboard is up. The app does not draw behind the system bars, so Compose's
 * WindowInsets.ime stays at 0 here; the root view's insets still know (adjustResize relays the frame when the
 * keyboard comes and goes, so a layout listener sees every change).
 */
@Composable
fun rememberKeyboardOpen(): Boolean {
    val view = LocalView.current
    var open by remember { mutableStateOf(false) }
    DisposableEffect(view) {
        fun check() {
            open = ViewCompat.getRootWindowInsets(view)?.isVisible(WindowInsetsCompat.Type.ime()) == true
        }
        val listener = ViewTreeObserver.OnGlobalLayoutListener { check() }
        view.viewTreeObserver.addOnGlobalLayoutListener(listener)
        check()
        onDispose { view.viewTreeObserver.removeOnGlobalLayoutListener(listener) }
    }
    return open
}

/** WCAG contrast ratio of two solid colours (1 … 21). */
internal fun contrastRatio(a: Color, b: Color): Float {
    val la = a.luminance() + 0.05f
    val lb = b.luminance() + 0.05f
    return maxOf(la, lb) / minOf(la, lb)
}

/**
 * The bottom bar's background in the colours of [s] (new look): its bar, unless that section uses « bar » for a
 * strip of its own its ink cannot be read on (Mots croisés: the black clue bar) — then its tray, [SectionStyle.pageAlt].
 */
internal fun navBarColor(s: SectionStyle): Color = if (contrastRatio(s.inkMuted, s.bar) >= 4.5f) s.bar else s.pageAlt
