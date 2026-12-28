package com.akashicrecords.ladder

import android.content.Context
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import java.security.SecureRandom

/** What the base ([HomeBase]) does with the Ladder tables: read again and written at once each time, never kept in memory (the
 *  PC's BaseLedger). */
object BaseLedger {
    private val gate = Mutex() // the screens and the background loop never count the same games twice

    private suspend fun all(context: Context): List<Pair<Int, HomeBase>> =
        LadderStore.games(context).filter { GameState.kind(it.State) == HomeBase.KIND }.sortedWith(compareBy({ it.CreatedAt }, { it.Id }))
            .mapNotNull { g -> HomeBase.fromJson(g.State)?.let { g.Id to it } }

    /** The base (the oldest one when two devices each made theirs), or null before the first count. */
    suspend fun find(context: Context): HomeBase? = all(context).firstOrNull()?.second

    /** The pictures the chess hold, with their ranks. */
    suspend fun hostages(context: Context): List<HomeBase.Missing> =
        ChessLedger.hostages(context).map { (_, shot) -> HomeBase.Missing(shot.ImagePath, LadderPrompts.RANKS[LadderPrompts.rankOf(shot.Stage)].letter, false) }

    /** Every lost picture: stolen from the base, then held by the chess. */
    suspend fun missing(context: Context): List<HomeBase.Missing> = (find(context)?.stolen ?: emptyList()) + hostages(context)

    /** Counts what was played since the last time ([HomeBase.settle]), the base being made if there is none. */
    suspend fun settle(context: Context): Boolean = gate.withLock {
        val now = HomeBase.Tally.of(LadderStore.games(context).map { it.State })
        val all = all(context)
        if (all.isEmpty()) {
            LadderStore.startOfKind(context, "", HomeBase.new(SecureRandom().nextLong(), now).toJson())
            return true
        }
        val (id, mine) = all[0]
        var merged = false
        for ((otherId, other) in all.drop(1)) {
            if (other.isEmpty) continue
            mine.absorb(other)
            LadderStore.saveOfKind(context, otherId, other.toJson())
            merged = true
        }
        val freed = ArrayList<String>()
        if (!mine.settle(now, hostages(context), LadderStore.collection(context), freed, LadderStore.coins(context)) && !merged) return false
        LadderStore.saveOfKind(context, id, mine.toJson())
        ChessLedger.freePaths(context, freed)
        true
    }

    /** A change asked by the player, given the coins there are now; false when it was refused. */
    suspend fun change(context: Context, change: (HomeBase, Int) -> Boolean): Boolean = gate.withLock {
        val (id, mine) = all(context).firstOrNull() ?: return false
        if (!change(mine, LadderStore.coins(context))) return false
        LadderStore.saveOfKind(context, id, mine.toJson())
        true
    }

    /** What the wall gives of one kind (HomeBase.LUCK…). */
    suspend fun bonus(context: Context, kind: Int): Int = find(context)?.bonus(kind, LadderStore.collection(context)) ?: 0

    /** For the chess: the trapped pictures, then those in the safe. */
    suspend fun forChess(context: Context): Pair<List<String>, List<String>> = find(context)?.let { it.traps to it.safe } ?: (emptyList<String>() to emptyList())
}
