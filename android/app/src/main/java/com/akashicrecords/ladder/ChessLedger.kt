package com.akashicrecords.ladder

import android.content.Context
import com.akashicrecords.data.LadderGame
import com.akashicrecords.data.LadderShot

/** What the chess series ([ChessRun]) do with the Ladder tables: saved, their hostages counted and freed across every series
 *  (the PC's ChessLedger). */
object ChessLedger {
    /** Writes a series ([ChessRun.toJson], taken by the caller), unless the stored one is further (played on the PC). */
    suspend fun save(context: Context, gameId: Int, json: String): Boolean {
        val mine = ChessRun.fromJson(json) ?: return false
        val there = ChessRun.fromJson(LadderStore.game(context, gameId)?.State)
        if (there != null && ChessRun.isAhead(there, mine)) return false
        LadderStore.saveOfKind(context, gameId, json)
        return true
    }

    /** The hostages of every series: which level holds them, and the picture's row when it is still there. */
    suspend fun hostages(context: Context): List<Pair<Int, LadderShot>> {
        val games = LadderStore.games(context)
        val held = games.mapNotNull { ChessRun.fromJson(it.State) }.flatMap { it.hostages }
        if (held.isEmpty()) return emptyList()
        val shots = games.flatMap { LadderStore.shots(context, it.Id) }.associateBy { it.ImagePath }
        return held.mapNotNull { h -> shots[h.path]?.let { h.level to it } }.sortedBy { it.first }
    }

    /** These pictures go back to the collection, whichever series held them. */
    suspend fun freePaths(context: Context, paths: Collection<String>) {
        if (paths.isEmpty()) return
        for (game in LadderStore.games(context)) {
            val run = ChessRun.fromJson(game.State) ?: continue
            if (run.free(paths) > 0) LadderStore.saveOfKind(context, game.Id, run.toJson())
        }
    }

    /** A hostage back against coins; false when it is no longer held or the coins are missing. */
    suspend fun ransom(context: Context, path: String, rank: String): Boolean {
        val price = ChessRun.ransomPrice(rank)
        if (LadderStore.coins(context) < price) return false
        for (game in LadderStore.games(context)) {
            val run = ChessRun.fromJson(game.State) ?: continue
            if (!run.ransom(path, price)) continue
            LadderStore.saveOfKind(context, game.Id, run.toJson())
            return true
        }
        return false
    }

    /** After a win at this level: the hostages of the other series, held up to it, go back. Returns how many. */
    suspend fun freeElsewhere(context: Context, gameId: Int, level: Int): Int {
        var freed = 0
        for (game in LadderStore.games(context)) {
            if (game.Id == gameId) continue
            val run = ChessRun.fromJson(game.State) ?: continue
            val n = run.free(level)
            if (n == 0) continue
            LadderStore.saveOfKind(context, game.Id, run.toJson())
            freed += n
        }
        return freed
    }

    /** Every series learns which of its pictures are there ([ChessRun.waiting]): deleted later, they are not made again. */
    suspend fun notePictures(context: Context) {
        for (game in LadderStore.games(context)) {
            val run = ChessRun.fromJson(game.State) ?: continue
            if (run.waiting.isNotEmpty() && run.notePictures(stagesMade(context, game))) LadderStore.saveOfKind(context, game.Id, run.toJson())
        }
    }

    private suspend fun stagesMade(context: Context, game: LadderGame) = LadderStore.shots(context, game.Id, 0).map { it.Stage }

    /** The next picture to make for a series (its level), or 0. */
    suspend fun nextPicture(context: Context, game: LadderGame): Int =
        ChessRun.fromJson(game.State)?.nextPicture(stagesMade(context, game), game.IsCurrent) ?: 0

    /** The series that still need a picture, the one being played first. */
    suspend fun toMake(context: Context): List<LadderGame> =
        LadderStore.games(context).filter { it.State.startsWith(ChessRun.MARK) }.sortedByDescending { it.IsCurrent }.filter { nextPicture(context, it) != 0 }
}
