package com.akashicrecords.widgets

import android.content.Context
import androidx.compose.runtime.Composable
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.glance.GlanceId
import androidx.glance.GlanceModifier
import androidx.glance.action.ActionParameters
import androidx.glance.action.actionParametersOf
import androidx.glance.action.clickable
import androidx.glance.appwidget.GlanceAppWidgetReceiver
import androidx.glance.appwidget.action.ActionCallback
import androidx.glance.appwidget.action.actionRunCallback
import androidx.glance.appwidget.action.actionStartActivity
import androidx.glance.appwidget.cornerRadius
import androidx.glance.background
import androidx.glance.layout.Alignment
import androidx.glance.layout.Box
import androidx.glance.layout.Column
import androidx.glance.layout.ColumnScope
import androidx.glance.layout.Spacer
import androidx.glance.layout.fillMaxWidth
import androidx.glance.layout.height
import androidx.glance.layout.padding
import androidx.glance.text.FontWeight
import androidx.glance.text.Text
import androidx.glance.text.TextStyle
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.games.learn.LearnData
import com.akashicrecords.games.learn.LearnGameInfo
import com.akashicrecords.games.learn.LearnQuestion
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import org.json.JSONArray
import org.json.JSONObject

// ---- Jeux → « Défi »: one question of the learning games, answered in the widget ----
//
// A question picked at random among the learning games switched on (Mots, Cuisine, Mes observations, Vers manquant),
// on the same engine as the games (due cards first): tap a choice (or « Voir », then « Je savais » / « Pas encore »),
// ✓ / ✗ and the answer, the card updated, then « Suivant ». A new question comes every ~3 h on its own (the widget's
// update period). The title opens the game. One question for every Défi placed (kept in the phone's prefs).
data class DefiData(
    val message: String? = null,
    val q: LearnQuestion? = null,
    val phase: String = DefiState.ASK,
    val picked: String? = null,
    val right: Boolean? = null,
)

internal object DefiState {
    const val ASK = "ask"
    const val SHOWN = "shown" // recall: the answer shown, waiting for « Je savais » / « Pas encore »
    const val DONE = "done"
    private const val STALE_MS = 3 * 60 * 60 * 1000L

    private fun prefs(context: Context) = context.applicationContext.getSharedPreferences("akashic_defi", Context.MODE_PRIVATE)

    fun read(context: Context): Pair<DefiData, Long>? = runCatching {
        val o = JSONObject(prefs(context).getString("state", null) ?: return null)
        val q = o.getJSONObject("q").let { j ->
            LearnQuestion(
                game = j.getString("game"), itemKey = j.getString("key"), prompt = j.getString("prompt"),
                body = j.optString("body").ifEmpty { null },
                choices = j.getJSONArray("choices").let { a -> List(a.length()) { a.getString(it) } },
                answer = j.getString("answer"), reveal = j.optString("reveal").ifEmpty { null },
            )
        }
        DefiData(q = q, phase = o.getString("phase"), picked = o.optString("picked").ifEmpty { null },
            right = if (o.has("right")) o.getBoolean("right") else null) to o.getLong("at")
    }.getOrNull()

    fun write(context: Context, d: DefiData, at: Long) {
        val q = d.q ?: return
        val o = JSONObject()
            .put("q", JSONObject().put("game", q.game).put("key", q.itemKey).put("prompt", q.prompt).put("body", q.body ?: "")
                .put("choices", JSONArray(q.choices)).put("answer", q.answer).put("reveal", q.reveal ?: ""))
            .put("phase", d.phase).put("picked", d.picked ?: "").put("at", at)
        d.right?.let { o.put("right", it) }
        prefs(context).edit().putString("state", o.toString()).apply()
    }

    fun isStale(at: Long) = System.currentTimeMillis() - at > STALE_MS

    /** A new question, from one of [games] at random (the next one if it has nothing to ask). */
    suspend fun fresh(context: Context, games: List<LearnGameInfo>, avoid: String?): DefiData {
        val db = AkashicDatabase.default(context)
        for (g in games.shuffled()) {
            val q = LearnData.nextQuestion(context, db, g.game, listOfNotNull(avoid)) ?: continue
            return DefiData(q = q).also { write(context, it, System.currentTimeMillis()) }
        }
        prefs(context).edit().remove("state").apply()
        val message = if (games.any { LearnData.hasContent(context, db, it.game) }) {
            "Terminé pour aujourd'hui."
        } else {
            "Ajoute des mots, des observations ou des poèmes pour jouer."
        }
        return DefiData(message = message)
    }
}

class DefiWidget : AkashicWidget<DefiData>() {
    override suspend fun load(context: Context, shift: Int): DefiData {
        val games = LearnData.enabledGames(context)
        if (games.isEmpty()) return DefiData(message = "Les jeux d'apprentissage sont désactivés dans les réglages.")
        val saved = DefiState.read(context)
        val keep = saved != null && !DefiState.isStale(saved.second) && games.any { it.game == saved.first.q?.game }
        if (keep) return saved.first
        return DefiState.fresh(context, games, saved?.first?.q?.itemKey)
    }

    @Composable
    override fun Content(context: Context, data: DefiData) {
        WidgetCard(Material.CROSSWORD, dark = Material.CROSSWORD_DARK) { Body(context, data, classic = false) }
    }

    @Composable
    override fun Classic(context: Context, data: DefiData) {
        ClassicCard { Body(context, data, classic = true) }
    }

    @Composable
    private fun ColumnScope.Body(context: Context, data: DefiData, classic: Boolean) {
        val q = data.q
        val info = q?.let { LearnGameInfo.of(it.game) }
        val title = "Défi" + (info?.let { " · ${it.label}" } ?: "")
        val open = actionStartActivity(W.open(context, "Jeux", info?.moduleKey))
        // The title opens the game (48 dp high to touch).
        Box(GlanceModifier.fillMaxWidth().height(48.dp).clickable(open), contentAlignment = Alignment.CenterStart) {
            if (classic) ClassicHeader(title) else WidgetHeader(title, color = W.muted)
        }
        if (q == null) {
            Text(data.message ?: "", style = TextStyle(color = W.text, fontSize = 14.sp))
            return
        }
        Text(q.prompt, style = TextStyle(color = W.text, fontSize = 14.sp, fontWeight = FontWeight.Bold), maxLines = 2)
        q.body?.let { Text(it, style = TextStyle(color = W.text, fontSize = 13.sp), maxLines = 4, modifier = GlanceModifier.padding(top = 2.dp)) }
        Spacer(GlanceModifier.height(6.dp))
        when {
            data.phase == DefiState.DONE -> {
                val mark = if (data.right == true) "✓ Juste" else if (q.isRecall) "✗ Pas encore : il reviendra bientôt" else "✗ C'était : ${q.answer}"
                Text(mark, style = TextStyle(color = W.text, fontSize = 14.sp, fontWeight = FontWeight.Bold), maxLines = 3)
                q.reveal?.let { Text(it, style = TextStyle(color = W.muted, fontSize = 12.sp), maxLines = 4) }
                Spacer(GlanceModifier.height(6.dp))
                DefiButton("Suivant", "next", bold = true)
            }
            q.isRecall && data.phase == DefiState.ASK -> DefiButton("Voir", "see", bold = true)
            q.isRecall -> {
                Text(q.reveal ?: q.answer, style = TextStyle(color = W.text, fontSize = 13.sp), maxLines = 4)
                Spacer(GlanceModifier.height(6.dp))
                DefiButton("Je savais", "knew", bold = true)
                DefiButton("Pas encore", "notyet")
            }
            else -> q.choices.forEachIndexed { i, c -> DefiButton(c, "c$i") }
        }
    }

    /** A full-width choice, 48 dp high at least, on the card's tile colour (≥ 4.5:1 with its text in both looks). */
    @Composable
    private fun DefiButton(label: String, op: String, bold: Boolean = false) {
        Box(
            GlanceModifier.fillMaxWidth().padding(bottom = 4.dp),
        ) {
            Box(
                GlanceModifier.fillMaxWidth().height(48.dp).background(W.tile).cornerRadius(10.dp)
                    .clickable(actionRunCallback<DefiAction>(actionParametersOf(DEFI_OP to op))).padding(horizontal = 10.dp),
                contentAlignment = Alignment.CenterStart,
            ) {
                Text(label, style = TextStyle(color = W.text, fontSize = 13.sp, fontWeight = if (bold) FontWeight.Bold else FontWeight.Normal), maxLines = 2)
            }
        }
    }
}

internal val DEFI_OP = ActionParameters.Key<String>("defiOp")

/** A tap in the « Défi »: a choice, « Voir », « Je savais » / « Pas encore », « Suivant ». */
class DefiAction : ActionCallback {
    private companion object {
        /** One tap at a time: a double tap must not record one answer twice (the second sees the state the first wrote). */
        val lock = Mutex()
    }

    override suspend fun onAction(context: Context, glanceId: GlanceId, parameters: ActionParameters) {
        val op = parameters[DEFI_OP] ?: return
        lock.withLock { apply(context, op) }
        Widgets.refreshDefi(context)
    }

    private suspend fun apply(context: Context, op: String) {
        val (d, at) = DefiState.read(context) ?: (DefiData() to 0L)
        val q = d.q
        val db = AkashicDatabase.default(context)
        when {
            q == null || (op == "next" && d.phase == DefiState.DONE) -> DefiState.fresh(context, LearnData.enabledGames(context), q?.itemKey)
            op == "see" && d.phase == DefiState.ASK -> DefiState.write(context, d.copy(phase = DefiState.SHOWN), at)
            (op == "knew" || op == "notyet") && d.phase == DefiState.SHOWN -> {
                val right = op == "knew"
                LearnData.answer(db, q.game, q.itemKey, right)
                DefiState.write(context, d.copy(phase = DefiState.DONE, right = right), at)
            }
            op.startsWith("c") && d.phase == DefiState.ASK -> {
                val picked = q.choices.getOrNull(op.drop(1).toIntOrNull() ?: -1) ?: return
                val right = picked == q.answer
                LearnData.answer(db, q.game, q.itemKey, right)
                DefiState.write(context, d.copy(phase = DefiState.DONE, picked = picked, right = right), at)
            }
        }
    }
}

class DefiWidgetReceiver : GlanceAppWidgetReceiver() {
    override val glanceAppWidget = DefiWidget()
}
