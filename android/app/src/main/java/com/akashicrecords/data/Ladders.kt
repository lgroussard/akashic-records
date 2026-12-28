package com.akashicrecords.data

import androidx.room.Dao
import androidx.room.Entity
import androidx.room.Insert
import androidx.room.PrimaryKey
import androidx.room.Query
import androidx.room.Transaction

// ---- Ladder (profile slot only, empty elsewhere; same tables in the desktop SchemaInitializer, Room v16) ----
//
// A game: Subject = the sentence its stages come from, ToolTheme = the sentence its tools come from, Currency = the
// name shown for its points, State = the whole economy as one JSON value (ladder.LadderState), so the sync carries it
// as one value. IsCurrent: the game being played; older games stay for their pictures. Rows are written through
// ladder.LadderStore, which refuses to run outside a slot.
@Entity(tableName = "LadderGame")
data class LadderGame(
    @PrimaryKey(autoGenerate = true) val Id: Int = 0,
    val Subject: String,
    val ToolTheme: String,
    val Currency: String,
    val State: String,
    val IsCurrent: Boolean,
    val CreatedAt: String,
    val UpdatedAt: String,
)

/** A game's settings kept under a name (« Parties enregistrées »): the pictures' subject, the allies' theme, the weak
 *  points (empty: the AI chooses). Same table as the PC's LadderRepository.Presets, synced. */
@Entity(tableName = "LadderPreset")
data class LadderPreset(
    @PrimaryKey(autoGenerate = true) val Id: Int = 0,
    val Name: String,
    val Subject: String,
    val ToolTheme: String,
    val Hint: String,
    val CreatedAt: String,
    val UpdatedAt: String,
)

/** One of the 15 stages (Position 1..15) of a game's subject: a short name and what its picture shows. */
@Entity(tableName = "LadderStage")
data class LadderStage(
    @PrimaryKey(autoGenerate = true) val Id: Int = 0,
    val GameId: Int,
    val Position: Int,
    val Name: String,
    val Picture: String,
    /** The run (RogueRun.runIndex) these stages belong to; 0 for an older game. */
    @androidx.room.ColumnInfo(defaultValue = "0") val Round: Int = 0,
    /** The floor's two enemies, JSON [{"name","look"}x2] (LadderPrompts.enemies); "" for an older game. */
    @androidx.room.ColumnInfo(defaultValue = "''") val Enemies: String = "",
)

/** A tool: tier (0, 1, …), position in its tier (0..4), name, the icon's description and its stored file ("" until
 *  made). Its global index (owned counts, cost, output) is Tier * 5 + Position. */
@Entity(tableName = "LadderTool")
data class LadderTool(
    @PrimaryKey(autoGenerate = true) val Id: Int = 0,
    val GameId: Int,
    val Tier: Int,
    val Position: Int,
    val Name: String,
    val Icon: String,
    val IconPath: String,
) {
    val index: Int get() = Tier * com.akashicrecords.ladder.LadderMath.TIER_SIZE + Position
}

/** A picture of a round: stage 1 made from text, each next one an edit of the one before. */
@Entity(tableName = "LadderShot")
data class LadderShot(
    @PrimaryKey(autoGenerate = true) val Id: Int = 0,
    val GameId: Int,
    val Round: Int,
    val Stage: Int,
    val ImagePath: String,
    val CreatedAt: String,
    /** The weak points (pink zones), JSON [[x1,y1,x2,y2],...] in 0..1000 (LadderPrompts.cleanZones); "" until found. */
    @androidx.room.ColumnInfo(defaultValue = "''") val Zones: String = "",
)

@Dao
abstract class LadderDao {
    // The other games (« La conquête »…) keep theirs in the same table: the start of their state (ladder.GameState) tells
    // them apart, and each kind has its current game ("" for the 15 floors).
    @Query("SELECT * FROM LadderGame WHERE IsCurrent = 1 AND (CASE WHEN :kind = '' THEN substr(State, 1, 9) <> :start ELSE instr(State, :start || :kind || '\"') = 1 END) ORDER BY CreatedAt DESC, Id DESC LIMIT 1")
    abstract suspend fun current(kind: String = "", start: String = com.akashicrecords.ladder.GameState.START): LadderGame?

    @Query("SELECT * FROM LadderGame ORDER BY CreatedAt DESC, Id DESC")
    abstract suspend fun games(): List<LadderGame>

    @Query("SELECT * FROM LadderGame WHERE Id = :id")
    abstract suspend fun game(id: Int): LadderGame?

    @Query("SELECT * FROM LadderPreset")
    abstract suspend fun presets(): List<LadderPreset>

    @Insert
    abstract suspend fun insertPreset(preset: LadderPreset): Long

    @Query("UPDATE LadderPreset SET Name = :name, Subject = :subject, ToolTheme = :theme, Hint = :hint, UpdatedAt = :now WHERE Id = :id")
    abstract suspend fun updatePreset(id: Int, name: String, subject: String, theme: String, hint: String, now: String)

    @Query("DELETE FROM LadderPreset WHERE Id = :id")
    abstract suspend fun deletePreset(id: Int)

    @Query("UPDATE LadderGame SET IsCurrent = 0, UpdatedAt = :now WHERE IsCurrent = 1 AND (CASE WHEN :kind = '' THEN substr(State, 1, 9) <> :start ELSE instr(State, :start || :kind || '\"') = 1 END)")
    protected abstract suspend fun clearCurrent(now: String, kind: String, start: String = com.akashicrecords.ladder.GameState.START)

    @Insert
    protected abstract suspend fun insertGame(game: LadderGame): Long

    /** A new game becomes the current one of its kind (the others stay, for their pictures). */
    @Transaction
    open suspend fun start(game: LadderGame): Int {
        clearCurrent(game.CreatedAt, com.akashicrecords.ladder.GameState.kind(game.State))
        return insertGame(game).toInt()
    }

    @Query("UPDATE LadderGame SET State = :state, UpdatedAt = :now WHERE Id = :id")
    abstract suspend fun saveState(id: Int, state: String, now: String)

    @Query("UPDATE LadderGame SET Subject = :subject, UpdatedAt = :now WHERE Id = :id")
    abstract suspend fun setSubject(id: Int, subject: String, now: String)

    @Query("UPDATE LadderGame SET Currency = :currency, UpdatedAt = :now WHERE Id = :id")
    abstract suspend fun setCurrency(id: Int, currency: String, now: String)

    @Query("SELECT * FROM LadderStage WHERE GameId = :gameId ORDER BY Position, Id")
    abstract suspend fun stages(gameId: Int): List<LadderStage>

    @Query("SELECT COUNT(*) FROM LadderStage WHERE GameId = :gameId")
    protected abstract suspend fun stageCount(gameId: Int): Int

    @Insert
    protected abstract suspend fun insertStages(stages: List<LadderStage>)

    /** Writes the game's stages unless it already has them; true when written. */
    @Transaction
    open suspend fun addStages(gameId: Int, stages: List<LadderStage>): Boolean {
        if (stageCount(gameId) > 0) return false
        insertStages(stages)
        return true
    }

    @Query("SELECT * FROM LadderTool WHERE GameId = :gameId ORDER BY Tier, Position, Id")
    abstract suspend fun tools(gameId: Int): List<LadderTool>

    @Query("SELECT COUNT(*) FROM LadderTool WHERE GameId = :gameId AND Tier = :tier")
    protected abstract suspend fun tierCount(gameId: Int, tier: Int): Int

    @Insert
    protected abstract suspend fun insertTools(tools: List<LadderTool>)

    /** Writes a tier of tools unless the game already has it; true when written. */
    @Transaction
    open suspend fun addTier(gameId: Int, tier: Int, tools: List<LadderTool>): Boolean {
        if (tierCount(gameId, tier) > 0) return false
        insertTools(tools)
        return true
    }

    /** The icon of a tool that has none yet; the number of rows changed (0: it already had one). */
    @Query("UPDATE LadderTool SET IconPath = :path WHERE Id = :toolId AND IconPath = ''")
    abstract suspend fun setIcon(toolId: Int, path: String): Int

    @Query("SELECT * FROM LadderShot WHERE GameId = :gameId ORDER BY Round, Stage, Id")
    abstract suspend fun shots(gameId: Int): List<LadderShot>

    @Query("SELECT * FROM LadderShot WHERE GameId = :gameId AND Round = :round ORDER BY Round, Stage, Id")
    abstract suspend fun shotsOf(gameId: Int, round: Int): List<LadderShot>

    @Query("SELECT COUNT(*) FROM LadderShot WHERE GameId = :gameId AND Round = :round AND Stage = :stage")
    protected abstract suspend fun shotCount(gameId: Int, round: Int, stage: Int): Int

    @Insert
    protected abstract suspend fun insertShot(shot: LadderShot): Long

    /** Records a picture of a round unless that stage already has one; true when recorded. */
    @Transaction
    open suspend fun addShot(shot: LadderShot): Boolean {
        if (shotCount(shot.GameId, shot.Round, shot.Stage) > 0) return false
        insertShot(shot)
        return true
    }

    @Query("SELECT COUNT(*) FROM LadderGame")
    abstract suspend fun gameCount(): Int

    // ---- the roguelike (RogueRun in LadderGame.State)

    @Query("SELECT * FROM LadderStage WHERE GameId = :gameId AND Round = :round ORDER BY Round, Position, Id")
    abstract suspend fun stagesOf(gameId: Int, round: Int): List<LadderStage>

    @Query("SELECT COUNT(*) FROM LadderStage WHERE GameId = :gameId AND Round = :round")
    protected abstract suspend fun roundStageCount(gameId: Int, round: Int): Int

    /** Writes the stages of run [round] unless the run has them; true when written (the PC's AddRunStages). */
    @Transaction
    open suspend fun addRunStages(gameId: Int, round: Int, stages: List<LadderStage>): Boolean {
        if (roundStageCount(gameId, round) > 0) return false
        insertStages(stages)
        return true
    }

    /** The picture's weak points, once (the PC's SetZones); the number of rows changed. */
    @Query("UPDATE LadderShot SET Zones = :zones WHERE Id = :shotId AND Zones = ''")
    abstract suspend fun setZones(shotId: Int, zones: String): Int

    /** The weak points placed by hand, replacing whatever was there (the PC's ReplaceZones). */
    @Query("UPDATE LadderShot SET Zones = :zones WHERE Id = :shotId")
    abstract suspend fun replaceZones(shotId: Int, zones: String): Int

    @Query("DELETE FROM LadderShot WHERE Id = :shotId")
    abstract suspend fun deleteShot(shotId: Int)
}
