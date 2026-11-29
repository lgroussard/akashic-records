package com.akashicrecords.slot

import android.app.Activity
import android.app.Service
import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.content.ServiceConnection
import android.os.Bundle
import android.os.Handler
import android.os.IBinder
import android.os.Looper
import android.os.Message
import android.os.Messenger
import android.os.Process
import android.os.SystemClock
import kotlinx.coroutines.launch
import kotlinx.coroutines.suspendCancellableCoroutine
import kotlinx.coroutines.withTimeoutOrNull
import kotlin.coroutines.resume

/**
 * Restarting the app on another data root (ProfileSlot). Every singleton of the app (database, music library,
 * image caches, sync state, playback) belongs to one data root, so the switch is a new process, never a reset:
 *
 *  1. with a slot to enter, its 32-byte master key goes to [SlotHandoffService], a tiny service in the separate
 *     process ":h", through a Binder message (memory only: no file, no preference, no intent extra);
 *  2. [RestartActivity] (also in ":h") is started, and this process ends;
 *  3. RestartActivity starts MainActivity again, in a new main process, with [EXTRA_RESTART] (a bare flag);
 *  4. the new MainActivity asks the service for the key before touching any data ([receive]), enters the slot,
 *     and the service forgets the key and ends its process.
 * Without a key (locking) the same restart lands on the default root.
 *
 * In a slot the app locks itself when it stays in the background: after [GRACE_MS], or at once on coming back
 * after longer (a frozen cached process does not run its timers).
 */
object ProfileSlotSession {
    const val EXTRA_RESTART = "akashic.r"
    internal const val EXTRA_TARGET = "akashic.c"
    private const val GRACE_MS = 60_000L

    /** Restarts on the slot of [key], or on the default root when null; [forward] is opened there instead of the home. */
    fun restart(activity: Activity, key: ProfileSlotKey?, forward: Intent? = null) {
        // What is typed and not saved yet goes to this process's database first.
        kotlinx.coroutines.MainScope().launch {
            runCatching { kotlinx.coroutines.withTimeout(3_000) { com.akashicrecords.journaux.PendingEdits.flushAll() } }
            handOver(activity, key, forward)
        }
    }

    /** Back to the default root at once, nothing written first: after « Détruire » (SlotSpace), whose files are gone. */
    fun leaveNow(activity: Activity) = relaunch(activity, null, handoff = false)

    private fun handOver(activity: Activity, key: ProfileSlotKey?, forward: Intent?) {
        if (key == null) {
            relaunch(activity, forward, handoff = false)
            return
        }
        val app = activity.applicationContext
        val intent = Intent(app, SlotHandoffService::class.java)
        app.startService(intent)
        val conn = object : ServiceConnection {
            override fun onServiceConnected(name: ComponentName?, service: IBinder) {
                val reply = Messenger(Handler(Looper.getMainLooper()) {
                    runCatching { app.unbindService(this) }
                    relaunch(activity, forward, handoff = true)
                    true
                })
                Messenger(service).send(Message.obtain(null, SlotHandoffService.PUT).apply {
                    data = Bundle().apply { putByteArray("m", key.master) }
                    replyTo = reply
                })
            }
            override fun onServiceDisconnected(name: ComponentName?) {}
        }
        if (!app.bindService(intent, conn, Context.BIND_AUTO_CREATE)) relaunch(activity, forward, handoff = false)
    }

    private fun relaunch(activity: Activity, forward: Intent?, handoff: Boolean) {
        val next = (forward?.let { Intent(it) } ?: Intent()).apply {
            putExtra(EXTRA_TARGET, forward?.component?.className ?: "com.akashicrecords.MainActivity")
            component = ComponentName(activity, RestartActivity::class.java)
            if (handoff) putExtra(EXTRA_RESTART, true) else removeExtra(EXTRA_RESTART)
            flags = Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_NO_ANIMATION or
                (forward?.flags?.and(Intent.FLAG_GRANT_READ_URI_PERMISSION) ?: 0)
        }
        activity.startActivity(next)
        activity.finishAndRemoveTask()
        Process.killProcess(Process.myPid())
    }

    /** The slot key handed over by the previous process (null when there is none, after at most ~4 s). */
    suspend fun receive(context: Context): ProfileSlotKey? {
        val app = context.applicationContext
        val intent = Intent(app, SlotHandoffService::class.java)
        var bound: ServiceConnection? = null
        val master = withTimeoutOrNull(4_000) {
            suspendCancellableCoroutine<ByteArray?> { cont ->
                val conn = object : ServiceConnection {
                    override fun onServiceConnected(name: ComponentName?, service: IBinder) {
                        val reply = Messenger(Handler(Looper.getMainLooper()) { msg ->
                            if (cont.isActive) cont.resume(msg.data?.getByteArray("m"))
                            true
                        })
                        runCatching {
                            Messenger(service).send(Message.obtain(null, SlotHandoffService.TAKE).apply { replyTo = reply })
                        }.onFailure { if (cont.isActive) cont.resume(null) }
                    }
                    override fun onServiceDisconnected(name: ComponentName?) {
                        if (cont.isActive) cont.resume(null)
                    }
                }
                bound = conn
                if (!app.bindService(intent, conn, Context.BIND_AUTO_CREATE)) cont.resume(null)
            }
        }
        bound?.let { runCatching { app.unbindService(it) } }
        if (master == null || master.size != ProfileSlotKey.KEY_SIZE) return null
        return ProfileSlotKey.fromMaster(master).also { master.fill(0) }
    }

    // ---- Locking when the app is left --------------------------------------------------------------------

    private val handler = Handler(Looper.getMainLooper())
    private var stoppedAt = 0L
    private var pending: Runnable? = null

    /** MainActivity.onStop: in a slot, the app locks after [GRACE_MS] in the background. */
    fun onStop(activity: Activity) {
        if (!ProfileSlot.active) return
        stoppedAt = SystemClock.elapsedRealtime()
        pending?.let { handler.removeCallbacks(it) }
        pending = Runnable {
            // Leaves nothing behind: no task in the recents, no process with the key.
            activity.finishAndRemoveTask()
            Process.killProcess(Process.myPid())
        }.also { handler.postDelayed(it, GRACE_MS) }
    }

    /** MainActivity.onStart: back within the grace, nothing happens; later than that, back to the default root. */
    fun onStart(activity: Activity) {
        if (!ProfileSlot.active) return
        pending?.let { handler.removeCallbacks(it) }
        pending = null
        if (stoppedAt != 0L && SystemClock.elapsedRealtime() - stoppedAt > GRACE_MS) restart(activity, null)
    }
}

/** Holds a slot key for the few hundred milliseconds of a restart (see ProfileSlotSession), in process ":h". */
class SlotHandoffService : Service() {
    companion object {
        const val PUT = 1
        const val TAKE = 2
        private var held: ByteArray? = null
    }

    private val handler = Handler(Looper.getMainLooper())
    private val end = Runnable { finish() }

    private val messenger = Messenger(Handler(Looper.getMainLooper()) { msg ->
        when (msg.what) {
            PUT -> {
                held?.fill(0)
                held = msg.data?.getByteArray("m")
                msg.data?.clear()
                handler.removeCallbacks(end)
                handler.postDelayed(end, 15_000) // never taken: forgotten
                runCatching { msg.replyTo?.send(Message.obtain(null, PUT)) }
            }
            TAKE -> {
                val m = held
                held = null
                runCatching { msg.replyTo?.send(Message.obtain(null, TAKE).apply { if (m != null) data = Bundle().apply { putByteArray("m", m) } }) }
                m?.fill(0)
                finish()
            }
        }
        true
    })

    override fun onBind(intent: Intent?): IBinder = messenger.binder

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        handler.removeCallbacks(end)
        handler.postDelayed(end, 15_000)
        return START_NOT_STICKY
    }

    private fun finish() {
        held?.fill(0)
        held = null
        stopSelf()
        // This process has nothing else to do.
        handler.postDelayed({ Process.killProcess(Process.myPid()) }, 500)
    }
}

/** The relaunch step of a restart (ProfileSlotSession), in process ":h": starts the app again in a fresh process. */
class RestartActivity : Activity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        val target = intent.getStringExtra(ProfileSlotSession.EXTRA_TARGET) ?: "com.akashicrecords.MainActivity"
        val next = Intent(intent).apply {
            removeExtra(ProfileSlotSession.EXTRA_TARGET)
            component = ComponentName(this@RestartActivity, target)
            flags = Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_CLEAR_TASK or Intent.FLAG_ACTIVITY_NO_ANIMATION or
                (intent.flags and Intent.FLAG_GRANT_READ_URI_PERMISSION)
        }
        // A little later: the previous process must be gone first, or the new activity would start in it.
        Handler(Looper.getMainLooper()).postDelayed({
            startActivity(next)
            finish()
            @Suppress("DEPRECATION") overridePendingTransition(0, 0)
            // Nothing left for this process once the next one is started (a handoff, if any, ends it too).
            if (!intent.getBooleanExtra(ProfileSlotSession.EXTRA_RESTART, false)) {
                Handler(Looper.getMainLooper()).postDelayed({ android.os.Process.killProcess(android.os.Process.myPid()) }, 1_000)
            }
        }, 150)
    }
}
