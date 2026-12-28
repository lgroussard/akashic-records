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
        val time = System.currentTimeMillis() / 1000
        val now = HomeBase.Tally.of(LadderStore.games(context).map { it.State })
        val all = all(context)
        if (all.isEmpty()) {
            val made = HomeBase.new(SecureRandom().nextLong(), now)
            made.settle(now, emptyList(), LadderStore.collection(context), ArrayList()) // the reserve fits what is already there
            LadderStore.startOfKind(context, "", made.toJson())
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
        var changed = mine.settle(now, hostages(context), LadderStore.collection(context), freed, LadderStore.coins(context), time)
        while (true) {
            val finds = LadderStore.finds(context)
            val step = mine.step
            val missed = mine.missedSale(time, finds.size)
            changed = changed || step != mine.step
            val (opened, seed) = missed ?: break
            // It went by without the player: the collectors shared the lots.
            LadderStore.addOfKind(context, AuctionSale.special(seed, finds, opened).apply { stop() }.toJson())
        }
        if (!changed && !merged) return false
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

    /** To the special sale, when it is open: it becomes the sale under way. False when it is not, or no longer. */
    suspend fun startSpecial(context: Context, subject: String): Boolean = gate.withLock {
        val (id, mine) = all(context).firstOrNull() ?: return false
        val finds = LadderStore.finds(context)
        if (finds.isEmpty()) return false
        val (opened, seed) = mine.goToSale(System.currentTimeMillis() / 1000) ?: return false
        LadderStore.startOfKind(context, subject, AuctionSale.special(seed, finds, opened).toJson())
        LadderStore.saveOfKind(context, id, mine.toJson())
        true
    }

    /** The collection as the museum's people see it: who each picture shows and its title (the version's name, and the lot's title at the auction). */
    suspend fun portraits(context: Context, collection: List<CollectedPicture>): List<Portrait> = collection.groupBy { it.game.Id }.values.flatMap { pictures ->
        val game = pictures[0].game
        val who = MuseumPeople.whoIn(game.Subject)
        val sale = GameState.kind(game.State) == AuctionSale.KIND
        val titles = LadderStore.stages(context, game.Id).associate { (it.Round to it.Position) to if (sale) it.Name + " · " + LadderPrompts.lotTitle(it.Enemies) else it.Name }
        pictures.map { Portrait(it, who, titles[it.shot.Round to it.shot.Stage].orEmpty()) }
    }

    /** The player says who the pictures of a game show; false when the name says nothing. */
    suspend fun name(context: Context, gameId: Int, name: String): Boolean {
        val game = LadderStore.game(context, gameId) ?: return false
        if (MuseumPeople.keyOf(name).isEmpty()) return false
        LadderStore.setSubject(context, gameId, MuseumPeople.withCharacter(game.Subject, name))
        return true
    }

    /** The base's own game row when a character waits for their voice (LadderJobs). */
    suspend fun toVoice(context: Context): com.akashicrecords.data.LadderGame? =
        all(context).firstOrNull()?.takeIf { it.second.toVoice() != null }?.let { LadderStore.game(context, it.first) }

    /** What the wall gives of one kind (HomeBase.LUCK…). */
    suspend fun bonus(context: Context, kind: Int): Int = find(context)?.bonus(kind, LadderStore.collection(context)) ?: 0

    /** For the chess: the trapped pictures, then those in the safe. */
    suspend fun forChess(context: Context): Pair<List<String>, List<String>> = find(context)?.let { it.traps to it.safe } ?: (emptyList<String>() to emptyList())
}
