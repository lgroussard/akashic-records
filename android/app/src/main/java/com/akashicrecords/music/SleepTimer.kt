package com.akashicrecords.music

import android.os.Handler
import android.os.Looper
import androidx.compose.foundation.layout.Box
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableLongStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.unit.TextUnit
import androidx.media3.common.Player
import com.akashicrecords.style.TextAction
import java.lang.ref.WeakReference
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow

// « ☾ Minuterie »: the music pauses by itself after 15 min … 1 h 30. Kept by the playback service's own player (not the
// screen), so it works with the app closed and the screen off (the player keeps the phone awake while it plays).
object SleepTimer {
    val choices = listOf(15, 30, 45, 60, 90)

    private val _endsAt = MutableStateFlow<Long?>(null) // System.currentTimeMillis() when the music pauses
    val endsAt: StateFlow<Long?> = _endsAt

    private val handler = Handler(Looper.getMainLooper())
    private var player: WeakReference<Player>? = null
    private val fire = Runnable {
        _endsAt.value = null
        player?.get()?.pause()
    }

    /** The service's player, on its creation; the service gone, no timer left. */
    fun attach(p: Player) { player = WeakReference(p) }
    fun detach() { cancel(); player = null }

    fun start(minutes: Int) {
        handler.removeCallbacks(fire)
        _endsAt.value = System.currentTimeMillis() + minutes * 60_000L
        handler.postDelayed(fire, minutes * 60_000L)
    }

    fun cancel() {
        handler.removeCallbacks(fire)
        _endsAt.value = null
    }
}

// Apart from SleepTimer (whose Handler needs Android), so the unit tests can read them.
/** « ☾ » when off, « ☾ 12 min » while it runs (rounded up: never « 0 min » before it stops). */
internal fun sleepTimerLabel(endsAt: Long?, now: Long): String {
    if (endsAt == null) return "☾"
    val minutes = ((endsAt - now).coerceAtLeast(0) + 59_999) / 60_000
    return "☾ $minutes min"
}

internal fun sleepChoiceLabel(minutes: Int) =
    if (minutes < 60) "$minutes min" else if (minutes % 60 == 0) "${minutes / 60} h" else "${minutes / 60} h ${minutes % 60}"

/** The ☾ action of the player's controls row (Nouveau: a text action; Classique: a text button) and its menu. */
@Composable
internal fun SleepTimerButton(newLook: Boolean, color: Color, size: TextUnit) {
    val endsAt by SleepTimer.endsAt.collectAsState()
    var now by remember { mutableLongStateOf(System.currentTimeMillis()) }
    LaunchedEffect(endsAt) {
        while (endsAt != null) {
            now = System.currentTimeMillis()
            delay(15_000)
        }
    }
    var open by remember { mutableStateOf(false) }
    val text = sleepTimerLabel(endsAt, now)
    Box {
        if (newLook) TextAction(text, { open = true }, color = color, size = size)
        else TextButton(onClick = { open = true }) { Text(text, color = color) }
        DropdownMenu(expanded = open, onDismissRequest = { open = false }) {
            SleepTimer.choices.forEach { m ->
                DropdownMenuItem(text = { Text("Pause dans " + sleepChoiceLabel(m)) }, onClick = { SleepTimer.start(m); open = false })
            }
            if (endsAt != null) DropdownMenuItem(text = { Text("Annuler la minuterie") }, onClick = { SleepTimer.cancel(); open = false })
        }
    }
}
