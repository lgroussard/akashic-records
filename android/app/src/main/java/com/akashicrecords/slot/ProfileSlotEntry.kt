package com.akashicrecords.slot

import android.app.Activity
import android.content.Context
import android.content.ContextWrapper
import android.os.SystemClock
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.input.PasswordVisualTransformation
import androidx.compose.ui.unit.dp
import com.akashicrecords.Palette
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

/**
 * Counts quick back-and-forth flips of one module switch: [COUNT] flips within [WINDOW_MS] raise a burst once (and
 * the count starts again). A slower flip simply ages out. Same rule as the PC's ModuleToggleDebounce.
 */
class ModuleToggleDebounce {
    private val flips = ArrayDeque<Long>()

    /** True when this flip completes a burst. */
    fun flip(now: Long = SystemClock.elapsedRealtime()): Boolean {
        flips.addLast(now)
        while (flips.isNotEmpty() && now - flips.first() > WINDOW_MS) flips.removeFirst()
        if (flips.size < COUNT) return false
        flips.clear()
        return true
    }

    companion object {
        const val WINDOW_MS = 15_000L
        const val COUNT = 6
        /** The module whose switch is counted. */
        const val MODULE = "Jeux.Crosswords"
    }
}

/**
 * The key entry under the module switches (see ProfileSlotSession): an existing slot is entered at once; an unknown
 * one is asked once more, and the same twice creates it; a mismatch or an empty entry closes the field. Inside a
 * slot the burst locks it instead (handled by the caller). No message either way.
 */
@Composable
fun ProfileSlotEntry(onClose: () -> Unit) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    var text by remember { mutableStateOf("") }
    var busy by remember { mutableStateOf(false) }
    var pending by remember { mutableStateOf<ProfileSlotKey?>(null) }
    val focus = remember { FocusRequester() }
    // Focused when shown and again once a key is derived (the field is disabled meanwhile).
    LaunchedEffect(busy) { if (!busy) runCatching { focus.requestFocus() } }

    fun submit() {
        val entered = text
        text = ""
        if (entered.isEmpty()) { pending?.wipe(); onClose(); return }
        busy = true
        scope.launch {
            val key = withContext(Dispatchers.Default) { ProfileSlotKey.derive(entered) }
            busy = false
            val first = pending
            if (first == null) {
                if (withContext(Dispatchers.IO) { ProfileSlot.exists(context, key) }) {
                    onClose()
                    context.findActivity()?.let { ProfileSlotSession.restart(it, key) }
                } else {
                    pending = key
                }
                return@launch
            }
            val same = first.sameAs(key)
            first.wipe()
            pending = null
            onClose()
            if (same) context.findActivity()?.let { ProfileSlotSession.restart(it, key) } else key.wipe()
        }
    }

    Column(Modifier.fillMaxWidth().padding(top = 6.dp)) {
        OutlinedTextField(
            value = text,
            onValueChange = { text = it },
            enabled = !busy,
            singleLine = true,
            placeholder = { Text(if (pending == null) "…" else "↻", color = Palette.TextFaint) },
            visualTransformation = PasswordVisualTransformation(),
            keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Password, imeAction = ImeAction.Done, autoCorrect = false),
            keyboardActions = KeyboardActions(onDone = { submit() }),
            modifier = Modifier.width(220.dp).focusRequester(focus),
        )
        if (busy) LinearProgressIndicator(Modifier.width(220.dp).padding(top = 2.dp))
    }
}

/** The activity behind a composition context. */
fun Context.findActivity(): Activity? {
    var c: Context? = this
    while (c is ContextWrapper) {
        if (c is Activity) return c
        c = c.baseContext
    }
    return null
}
