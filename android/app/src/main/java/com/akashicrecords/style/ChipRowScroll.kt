package com.akashicrecords.style

import androidx.compose.foundation.ScrollState
import androidx.compose.foundation.gestures.animateScrollBy
import androidx.compose.foundation.gestures.scrollBy
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.rememberScrollState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.Stable
import androidx.compose.runtime.remember
import androidx.compose.runtime.withFrameNanos
import androidx.compose.ui.Modifier
import androidx.compose.ui.composed
import androidx.compose.ui.layout.LayoutCoordinates
import androidx.compose.ui.layout.onPlaced
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.unit.dp

/**
 * A horizontal row of filter chips that keeps its selected chip on screen: when the row first shows (coming back to
 * a screen, a choice restored from the settings) and whenever the selection changes, also when it is set by code.
 *
 *     val chips = rememberChipRowState()
 *     Row(Modifier.chipRowScroll(chips).padding(…)) {
 *         FilterChip(selected = on, …, modifier = Modifier.keepInView(chips, on))
 *     }
 *
 * Only this row scrolls: the page around it never moves (unlike bringIntoView, which also scrolls the parents).
 */
@Stable
class ChipRowState internal constructor(val scroll: ScrollState) {
    internal var viewport: LayoutCoordinates? = null
}

@Composable
fun rememberChipRowState(): ChipRowState {
    val scroll = rememberScrollState()
    return remember(scroll) { ChipRowState(scroll) }
}

/** In place of `horizontalScroll(rememberScrollState())` on the row; padding after it scrolls with the chips. */
fun Modifier.chipRowScroll(state: ChipRowState): Modifier =
    onPlaced { state.viewport = it }.horizontalScroll(state.scroll)

/** On a chip of a [chipRowScroll] row: while [selected], it is scrolled fully into view (with a little margin). */
fun Modifier.keepInView(state: ChipRowState, selected: Boolean): Modifier = composed {
    val holder = remember { arrayOfNulls<LayoutCoordinates>(1) }
    val margin = with(LocalDensity.current) { 16.dp.toPx() }
    val firstRun = remember { booleanArrayOf(true) }
    LaunchedEffect(selected) {
        val first = firstRun[0]
        firstRun[0] = false
        if (!selected) return@LaunchedEffect
        // Laid out first (the row may just have appeared).
        withFrameNanos { }
        withFrameNanos { }
        val viewport = state.viewport ?: return@LaunchedEffect
        val chip = holder[0] ?: return@LaunchedEffect
        if (!viewport.isAttached || !chip.isAttached) return@LaunchedEffect
        val r = viewport.localBoundingBoxOf(chip, clipBounds = false)
        val width = viewport.size.width.toFloat()
        val delta = when {
            r.left < margin || r.width > width - 2 * margin -> r.left - margin
            r.right > width - margin -> r.right - (width - margin)
            else -> 0f
        }
        if (delta == 0f) return@LaunchedEffect
        // Showing up: straight there. A new choice: a short slide, so the eye follows.
        if (first) state.scroll.scrollBy(delta) else state.scroll.animateScrollBy(delta)
    }
    onPlaced { holder[0] = it }
}
