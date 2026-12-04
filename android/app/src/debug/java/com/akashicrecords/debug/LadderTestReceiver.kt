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
import com.akashicrecords.ladder.LadderPrompts
import com.akashicrecords.ladder.LadderStore
import com.akashicrecords.ladder.LadderTime
import com.akashicrecords.ladder.RogueMath
import com.akashicrecords.ladder.RoguePassives
import com.akashicrecords.ladder.RogueRun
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
 * must be inside it). Neutral test data only, no AI: placeholder pictures and weak points.
 * ```
 * adb shell am broadcast -n com.akashicrecords/.debug.LadderTestReceiver --es mode rogue --es phase fight --ei floor 3 --ez previous true
 *        phase: fight | boss | pick | reward | farm | dead | won   (a new game whose run is at that point)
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
                    "rogue" -> rogue(
                        app, intent.getStringExtra("phase") ?: "fight", intent.getIntExtra("floor", 3).coerceIn(1, RogueMath.FLOORS),
                        intent.getBooleanExtra("previous", true),
                    )
                    "clear" -> clear(app)
                }
            } catch (e: Exception) {
                Log.e(TAG, "failed", e)
            } finally {
                pending.finish()
            }
        }
    }

    private val names = listOf(
        "Bougie nue", "Petite lanterne", "Lanterne de fer", "Lanterne à vitraux", "Fanal de quai", "Lampe tempête", "Lanterne double",
        "Lampe de veille", "Feu de port", "Tourelle claire", "Petit phare", "Phare rayé", "Phare de cap", "Grand phare", "Phare légendaire",
    )
    private val foes = listOf("Mèche folle" to "Cire vive", "Papillon de nuit" to "Courant d'air", "Goutte de suie" to "Éclat rebelle")

    // Zones of the placeholder pictures (0..1000): the core of the lantern shape, a side of it; an enemy's eyes.
    private val stageZones = "[[440,440,560,560],[600,330,700,430]]"
    private val enemyZones = "[[330,360,430,460],[570,360,670,460]]"

    private suspend fun rogue(context: Context, phase: String, floor: Int, previous: Boolean) {
        // No clear first: deleting every row of a small slot trips the sync's brake (a new game is the current one).
        val now = LadderTime.now()
        val runIndex = if (previous) 1 else 0
        val reachedBefore = if (previous) listOf(6) else emptyList()
        val run = RogueRun.new(0, runIndex, 20261204L + floor, reachedBefore, now, "les vitres")
        val id = LadderStore.startRunGame(context, "Une lanterne, de la bougie au grand phare", "Atelier de verre", run)

        // Stages of this run (and of the previous one, for the gallery), with their enemies.
        for (round in (if (previous) listOf(0, 1) else listOf(0))) {
            LadderStore.addRunStages(context, id, round, names.mapIndexed { i, n ->
                val (a, b) = foes[i % foes.size]
                LadderPrompts.RunStage(n, "Stage ${i + 1} of a lantern.", "[{\"name\":\"$a\",\"look\":\"a small flame\"},{\"name\":\"$b\",\"look\":\"a small gust\"}]")
            })
        }
        val tools = listOf("Pince fine" to "", "Chalumeau" to "", "Four à verre" to "", "Tour de souffleur" to "", "Atelier vitré" to "")
        LadderStore.addTier(context, id, 0, tools)
        if (floor >= 5) LadderStore.addTier(context, id, 1, listOf("Grand four" to "", "Verrerie" to "", "Fonderie" to "", "Cristallerie" to "", "Manufacture" to ""))
        for ((i, tool) in LadderStore.tools(context, id).withIndex()) LadderStore.setIcon(context, tool.Id, LadderStore.storePicture(context, jpeg(icon(i))))

        suspend fun shot(round: Int, stage: Int, enemy: Boolean) {
            val bitmap = if (enemy) enemyPicture(stage) else picture(stage)
            LadderStore.addShot(context, id, round, stage, LadderStore.storePicture(context, jpeg(bitmap)))
            LadderStore.shots(context, id, round).firstOrNull { it.Stage == stage }?.let { LadderStore.setZones(context, it.Id, if (enemy) enemyZones else stageZones) }
        }
        if (previous) for (k in 1..6) { shot(0, k, false); shot(0, LadderPrompts.enemyStage(k, 0), true) }
        for (f in 1..minOf(RogueMath.FLOORS, floor + 1)) {
            shot(runIndex, LadderPrompts.enemyStage(f, 0), true)
            shot(runIndex, LadderPrompts.enemyStage(f, 1), true)
            shot(runIndex, f, false)
        }

        // The run at the asked point: a little bought, a few bonuses, earlier bosses seen.
        run.floor = floor
        run.gold = 1500.0 * floor
        run.earned = 4000.0 * floor
        run.clickLv = 2 + floor
        run.lifeLv = 1 + floor / 2
        run.critLv = floor / 4
        run.owned[0] = 6; run.owned[1] = 3; run.owned[2] = 1
        if (floor >= 6) { run.owned[5] = 2 }
        run.passives.addAll(listOf(6, 11, 25, 2, 6).take(minOf(5, floor + 1)))
        run.skills[RogueMath.SKILL_SHIELD] = if (floor > 1) 1 else 0
        run.skills[RogueMath.SKILL_FRENZY] = if (floor > 2) 1 else 0
        while (run.reached.size <= runIndex) run.reached.add(0)
        run.reached[runIndex] = floor - 1
        run.life = run.maxLife * 0.72
        when (phase) {
            "boss" -> { run.room = 2; run.left = 1; run.reached[runIndex] = floor }
            "pick" -> { run.room = 0; run.phase = RogueRun.PICK; run.offer = RoguePassives.offer(run.palier, run.passives, run::next01) }
            "reward" -> { run.room = 2; run.phase = RogueRun.REWARD; run.offer = intArrayOf(1, 2, 3); run.reached[runIndex] = floor }
            "farm" -> {
                run.room = 2; run.phase = RogueRun.FARM; run.reached[runIndex] = floor; run.farmKills = 8; run.stayKills = 3
                run.life = run.maxLife * 0.55
                run.asOf = now - 20 * 60 * LadderTime.TICKS_PER_SECOND // 20 minutes away: the catch-up summary shows
            }
            "dead" -> { run.room = 1; run.phase = RogueRun.DEAD; run.life = 0.0 }
            "won" -> { run.floor = RogueMath.FLOORS; run.room = 2; run.phase = RogueRun.WON; run.reached[runIndex] = RogueMath.FLOORS }
            else -> { run.room = 0; run.left = run.fightCount }
        }
        if (run.phase == RogueRun.FIGHT) run.left = run.fightCount
        LadderStore.saveRun(context, id, run)
        Log.i(TAG, "seeded run game $id: phase $phase, floor $floor, previous run $previous")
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

    // A neutral test enemy: a round shape with two eyes, its colour by floor.
    private fun enemyPicture(stage: Int): Bitmap {
        val side = 512
        val b = Bitmap.createBitmap(side, side, Bitmap.Config.ARGB_8888)
        val c = Canvas(b)
        c.drawColor(Color.rgb(46, 40, 36))
        val colors = listOf(Color.rgb(214, 170, 98), Color.rgb(120, 170, 200), Color.rgb(190, 120, 150), Color.rgb(140, 190, 120))
        val body = Paint(Paint.ANTI_ALIAS_FLAG).apply { color = colors[stage % colors.size] }
        c.drawOval(96f, 140f, 416f, 420f, body)
        val eye = Paint(Paint.ANTI_ALIAS_FLAG).apply { color = Color.rgb(30, 24, 20) }
        c.drawCircle(195f, 210f, 22f, eye)
        c.drawCircle(317f, 210f, 22f, eye)
        val mouth = Paint(Paint.ANTI_ALIAS_FLAG).apply { color = Color.rgb(30, 24, 20); style = Paint.Style.STROKE; strokeWidth = 10f }
        c.drawArc(200f, 280f, 312f, 340f, 200f, 140f, false, mouth)
        return b
    }

    private fun icon(i: Int): Bitmap {
        val side = 192
        val b = Bitmap.createBitmap(side, side, Bitmap.Config.ARGB_8888)
        val c = Canvas(b)
        c.drawColor(Color.rgb(238, 232, 220))
        val colors = listOf(Color.rgb(96, 140, 190), Color.rgb(200, 120, 70), Color.rgb(120, 170, 110), Color.rgb(170, 110, 170), Color.rgb(210, 170, 70))
        val p = Paint(Paint.ANTI_ALIAS_FLAG).apply { color = colors[i % colors.size] }
        c.drawRoundRect(40f, 40f, 152f, 152f, 24f + (i % 5) * 8f, 24f + (i % 5) * 8f, p)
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
