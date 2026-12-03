package com.akashicrecords.debug

import android.app.Activity
import android.app.Application
import android.content.BroadcastReceiver
import android.content.ContentProvider
import android.content.ContentValues
import android.content.Context
import android.content.Intent
import android.graphics.Bitmap
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.LinearGradient
import android.graphics.Paint
import android.graphics.Path
import android.graphics.Shader
import android.os.Bundle
import android.util.Log
import android.view.WindowManager
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.ladder.LadderMath
import com.akashicrecords.ladder.LadderState
import com.akashicrecords.ladder.LadderStore
import com.akashicrecords.ladder.LadderTime
import com.akashicrecords.media.MediaFiles
import com.akashicrecords.slot.ProfileSlot
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.GlobalScope
import kotlinx.coroutines.launch
import java.io.ByteArrayOutputStream
import kotlin.math.cos
import kotlin.math.sin

/**
 * Debug builds only: test hooks for the Ladder screens on an emulator, in a throw-away profile slot (the app process
 * must be inside it). Neutral test data only.
 * ```
 * adb shell am broadcast -n com.akashicrecords/.debug.LadderTestReceiver --es mode seed --ei shots 6 --ei reach 6 --ez icons true
 * adb shell am broadcast -n com.akashicrecords/.debug.LadderTestReceiver --es mode clear      (rows and files of the Ladder removed)
 * adb shell am broadcast -n com.akashicrecords/.debug.LadderTestReceiver --es mode capture    (the open screen may be captured)
 * ```
 * Logcat tag "LadderTest" says what was done.
 */
class LadderTestReceiver : BroadcastReceiver() {
    @OptIn(kotlinx.coroutines.DelicateCoroutinesApi::class)
    override fun onReceive(context: Context, intent: Intent) {
        val app = context.applicationContext
        val mode = intent.getStringExtra("mode") ?: return
        if (mode == "capture") {
            TestActivities.resumed?.let { a -> a.runOnUiThread { a.window.clearFlags(WindowManager.LayoutParams.FLAG_SECURE) } }
            Log.i(TAG, "capture allowed on ${TestActivities.resumed?.javaClass?.simpleName}")
            return
        }
        if (!ProfileSlot.active) { Log.w(TAG, "not in a profile slot: nothing done"); return }
        val pending = goAsync()
        GlobalScope.launch(Dispatchers.IO) {
            try {
                when (mode) {
                    "seed" -> seed(app, intent.getIntExtra("shots", 3), intent.getIntExtra("reach", 3), intent.getBooleanExtra("icons", true))
                    "clear" -> clear(app)
                }
            } catch (e: Exception) {
                Log.e(TAG, "failed", e)
            } finally {
                pending.finish()
            }
        }
    }

    private suspend fun seed(context: Context, shots: Int, reach: Int, icons: Boolean) {
        // No clear first: deleting every row of a small slot trips the sync's brake (a new game is the current one).
        val state = LadderState.new(LadderTime.now())
        val id = LadderStore.startGame(context, "Une lanterne, de la bougie au grand phare", "Atelier de verre", "Éclats", state)
        val names = listOf(
            "Bougie nue", "Petite lanterne", "Lanterne de fer", "Lanterne à vitraux", "Fanal de quai", "Lampe tempête", "Lanterne double",
            "Lampe de veille", "Feu de port", "Tourelle claire", "Petit phare", "Phare rayé", "Phare de cap", "Grand phare", "Phare légendaire",
        )
        LadderStore.addStages(context, id, names.mapIndexed { i, n -> n to "Stage ${i + 1} of a lantern." })
        val tools = listOf("Pince fine" to "", "Chalumeau" to "", "Four à verre" to "", "Tour de souffleur" to "", "Atelier vitré" to "")
        LadderStore.addTier(context, id, 0, tools)
        if (icons) for ((i, tool) in LadderStore.tools(context, id).withIndex()) {
            LadderStore.setIcon(context, tool.Id, LadderStore.storePicture(context, jpeg(icon(i))))
        }
        for (k in 1..shots.coerceIn(0, LadderMath.STAGES)) LadderStore.addShot(context, id, 0, k, LadderStore.storePicture(context, jpeg(picture(k))))
        // The play: the given stage reached, a few tools owned.
        val s = LadderState.new(LadderTime.now())
        s.roundEarned = LadderMath.threshold(0, reach.coerceIn(1, LadderMath.STAGES)) * 1.15
        s.earned = s.roundEarned
        s.balance = s.roundEarned * 0.12
        s.owned.addAll(listOf(12, 8, 5, 2, 0).take(if (reach > 1) 5 else 0))
        LadderStore.saveState(context, id, s)
        Log.i(TAG, "seeded game $id: $shots pictures, stage $reach reached, icons $icons")
    }

    private suspend fun clear(context: Context) {
        val db = AkashicDatabase.get(context)
        val dao = db.ladderDao()
        val files = mutableListOf<String>()
        for (g in dao.games()) {
            files += dao.shots(g.Id).map { it.ImagePath }
            files += dao.tools(g.Id).map { it.IconPath }.filter { it.isNotEmpty() }
        }
        for (f in files) MediaFiles.delete(context, f)
        db.openHelper.writableDatabase.apply {
            for (t in listOf("LadderShot", "LadderTool", "LadderStage", "LadderGame")) execSQL("DELETE FROM `$t`")
        }
        Log.i(TAG, "cleared: ${files.size} files")
    }

    // A neutral test picture: a shape that grows and gains sides with the stage, on a soft gradient.
    private fun picture(stage: Int): Bitmap {
        val side = 1024
        val b = Bitmap.createBitmap(side, side, Bitmap.Config.ARGB_8888)
        val c = Canvas(b)
        val bg = Paint().apply { shader = LinearGradient(0f, 0f, 0f, side.toFloat(), Color.rgb(32, 40, 64), Color.rgb(84, 70, 58), Shader.TileMode.CLAMP) }
        c.drawRect(0f, 0f, side.toFloat(), side.toFloat(), bg)
        val glow = Paint(Paint.ANTI_ALIAS_FLAG).apply { color = Color.rgb(250, 214, 140); alpha = 255 }
        val r = 80f + stage * 24f
        val sides = 3 + stage
        val path = Path()
        for (i in 0 until sides) {
            val a = Math.PI * 2 * i / sides - Math.PI / 2
            val x = side / 2f + (r * cos(a)).toFloat()
            val y = side / 2f + (r * sin(a)).toFloat()
            if (i == 0) path.moveTo(x, y) else path.lineTo(x, y)
        }
        path.close()
        c.drawPath(path, glow)
        val core = Paint(Paint.ANTI_ALIAS_FLAG).apply { color = Color.rgb(255, 245, 220) }
        c.drawCircle(side / 2f, side / 2f, r * 0.35f, core)
        return b
    }

    private fun icon(i: Int): Bitmap {
        val side = 192
        val b = Bitmap.createBitmap(side, side, Bitmap.Config.ARGB_8888)
        val c = Canvas(b)
        c.drawColor(Color.rgb(238, 232, 220))
        val colors = listOf(Color.rgb(96, 140, 190), Color.rgb(200, 120, 70), Color.rgb(120, 170, 110), Color.rgb(170, 110, 170), Color.rgb(210, 170, 70))
        val p = Paint(Paint.ANTI_ALIAS_FLAG).apply { color = colors[i % colors.size] }
        c.drawRoundRect(40f, 40f, 152f, 152f, 24f + i * 8f, 24f + i * 8f, p)
        return b
    }

    private fun jpeg(b: Bitmap): ByteArray = ByteArrayOutputStream().also { b.compress(Bitmap.CompressFormat.JPEG, 90, it); b.recycle() }.toByteArray()

    companion object {
        const val TAG = "LadderTest"
    }
}

/** Debug builds only: keeps the activity in front, for [LadderTestReceiver]'s « capture ». */
class TestActivities : ContentProvider() {
    companion object {
        @Volatile var resumed: Activity? = null
    }

    override fun onCreate(): Boolean {
        (context?.applicationContext as? Application)?.registerActivityLifecycleCallbacks(object : Application.ActivityLifecycleCallbacks {
            override fun onActivityResumed(activity: Activity) { resumed = activity }
            override fun onActivityPaused(activity: Activity) { if (resumed === activity) resumed = null }
            override fun onActivityCreated(activity: Activity, savedInstanceState: Bundle?) {}
            override fun onActivityStarted(activity: Activity) {}
            override fun onActivityStopped(activity: Activity) {}
            override fun onActivitySaveInstanceState(activity: Activity, outState: Bundle) {}
            override fun onActivityDestroyed(activity: Activity) {}
        })
        return true
    }

    override fun query(uri: android.net.Uri, p: Array<out String>?, s: String?, a: Array<out String>?, o: String?): android.database.Cursor? = null
    override fun getType(uri: android.net.Uri): String? = null
    override fun insert(uri: android.net.Uri, values: ContentValues?): android.net.Uri? = null
    override fun delete(uri: android.net.Uri, s: String?, a: Array<out String>?): Int = 0
    override fun update(uri: android.net.Uri, values: ContentValues?, s: String?, a: Array<out String>?): Int = 0
}
