package com.akashicrecords.ladder

import com.akashicrecords.data.LadderGame
import com.akashicrecords.data.LadderStage
import com.akashicrecords.data.LadderTool
import org.json.JSONArray
import org.json.JSONObject

/**
 * Everything a game needs, asked from the PC at once (its GameSeries.cs, where the job and the state are written down): the phone
 * leaves one "game" job and may close, the PC makes the sentences then every picture, and [LadderJobs] files what is there when
 * the game is opened again. Pure: the job's words and what its progress says.
 */
object GameSeries {
    const val WHAT = "game"

    /** A style the subject or the allies' theme names; [layers]: its files' box copies ([{"box","key","strength"}]). */
    class Style(val name: String, val trigger: String, val words: String, val layers: JSONArray)

    fun job(game: LadderGame, at: String, round: Int, stages: List<LadderStage>, shots: List<Int>, tools: List<LadderTool>, styles: List<Style>): JSONObject = JSONObject()
        .put("kind", WHAT).put("v", 1).put("at", at).put("game_at", game.CreatedAt).put("state", game.State).put("current", game.IsCurrent)
        .put("subject", game.Subject).put("tool_theme", game.ToolTheme).put("currency", game.Currency).put("round", round)
        .put("stages", JSONArray().apply {
            if (stages.size >= LadderMath.STAGES) for (s in stages.sortedBy { it.Position }) put(JSONObject().put("name", s.Name).put("picture", s.Picture).put("enemies", s.Enemies))
        })
        .put("shots", JSONArray(shots))
        .put("tools", JSONArray().apply {
            for (t in tools.sortedBy { it.index }) put(JSONObject().put("index", t.index).put("name", t.Name).put("icon", t.Icon).put("made", t.IconPath.isNotEmpty()))
        })
        .put("styles", JSONArray().apply {
            for (s in styles) put(JSONObject().put("name", s.name).put("trigger", s.trigger).put("words", s.words).put("layers", s.layers))
        })

    /** Every piece such a game can leave in the box, for the day the profile is destroyed (ComputeBox.leftovers). */
    fun ids(state: String): List<String> = AuctionSale.fromJson(state)?.let { sale -> if (sale.isSpecial) emptyList() else (1..AuctionSale.LOTS).map { "s${sale.stage(it)}" } }
        ?: if (RogueRun.fromJson(state) == null) (1..ConquestRun.BOARDS).map { "s${ConquestRun.stage(it)}" }
        else (1..RogueMath.FLOORS).flatMap { f -> listOf("s$f", "s${LadderPrompts.enemyStage(f, 0)}", "s${LadderPrompts.enemyStage(f, 1)}") } + (0 until RogueMath.ALLY_COUNT).map { "i$it" }

    /** Whether the game still wants what was asked for its run [round]. */
    fun open(state: String, round: Int): Boolean {
        ConquestRun.fromJson(state)?.let { return !it.isOver }
        AuctionSale.fromJson(state)?.let { return !it.isOver && !it.isSpecial }
        if (ChessRun.fromJson(state) != null) return true
        val run = RogueRun.fromJson(state) ?: return false
        return !run.over && run.runIndex == round
    }

    class Piece(val id: String, val zones: String, val name: String) {
        /** The place of the picture (LadderShot.Stage), or -1; the ally's index, or -1. */
        val stage: Int get() = if (id.startsWith("s")) id.drop(1).toIntOrNull() ?: -1 else -1
        val tool: Int get() = if (id.startsWith("i")) id.drop(1).toIntOrNull() ?: -1 else -1
    }

    /** The progress the PC writes again after each piece. */
    class State(json: JSONObject) {
        val at: String = json.optString("at")
        val finished: Boolean = json.optBoolean("finished")
        /** Why something was given up, or null. */
        val failed: String? = if (json.isNull("failed")) null else json.optString("failed")
        val next: String = json.optString("next")
        val left: Int = json.optInt("left")
        val currency: String = json.optString("currency")
        val stages: List<LadderPrompts.RunStage> = objects(json, "stages").map { LadderPrompts.RunStage(it.optString("name"), it.optString("picture"), it.optString("enemies")) }
        val tiers: List<Pair<Int, List<Pair<String, String>>>> = objects(json, "tiers").map { t -> t.optInt("tier") to objects(t, "tools").map { it.optString("name") to it.optString("icon") } }
        val pieces: List<Piece> = objects(json, "pieces").map { Piece(it.optString("id"), it.optString("zones"), it.optString("name")) }

        /** « Image du niveau 3, encore 4 à faire ». */
        val text: String get() = next + if (left > 1) ", encore $left à faire" else ""

        /** The sentences the game has are those the pictures were made from. */
        fun sameStages(mine: List<LadderStage>): Boolean = stages.isEmpty() || stages.map { it.picture.trim() } == mine.sortedBy { it.Position }.map { it.Picture.trim() }
    }

    private fun objects(json: JSONObject, name: String): List<JSONObject> = json.optJSONArray(name)?.let { a -> (0 until a.length()).mapNotNull { a.optJSONObject(it) } }.orEmpty()
}
