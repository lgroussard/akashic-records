package com.akashicrecords

import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.compose.LocalLifecycleOwner
import androidx.lifecycle.repeatOnLifecycle
import kotlinx.coroutines.CoroutineScope

/**
 * A [LaunchedEffect] that runs only while the app is on screen: stopped when it leaves (home button, screen off, music
 * playing in the background), started again from the top when it comes back. For the loops that keep a screen fresh
 * (a position ticker, a hub probe, a board refreshed every few seconds): a plain LaunchedEffect goes on in the
 * background as long as the activity lives, waking the phone and its radio for nothing.
 */
@Composable
fun WhileOnScreen(vararg keys: Any?, block: suspend CoroutineScope.() -> Unit) {
    val lifecycle = LocalLifecycleOwner.current.lifecycle
    LaunchedEffect(lifecycle, *keys) { lifecycle.repeatOnLifecycle(Lifecycle.State.STARTED, block) }
}
