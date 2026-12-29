package com.akashicrecords.ladder

import android.content.Context
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.data.LadderGame
import com.akashicrecords.data.LadderPreset
import com.akashicrecords.data.LadderShot
import com.akashicrecords.data.LadderStage
import com.akashicrecords.data.LadderTool
import com.akashicrecords.journaux.nowIso
import com.akashicrecords.media.MediaFiles
import com.akashicrecords.slot.ProfileSlot
import com.akashicrecords.slot.SlotSync
import java.util.UUID

/**
 * The Ladder tables (data/Ladders.kt; same rows as the PC's LadderRepository). Profile slot only: every write refuses to
 * run outside one and every read gives nothing there; the pictures are stored with [storePicture] (a keyed slot file,
 * sent to the slot's store like any slot file). Rows two devices wrote for the same place (stage, tool, picture) are
 * read once, the first one counting, as on the PC.
 */
object LadderStore {
    /** Where the game's pictures go (relative path, keyed in the slot). */
    const val FOLDER = "media\\ladder\\"

    private fun guard() = check(ProfileSlot.active) { "Indisponible ici." }

    private fun dao(context: Context) = AkashicDatabase.get(context.applicationContext).ladderDao()

    suspend fun current(context: Context): LadderGame? = if (!ProfileSlot.active) null else dao(context).current()

    /** The conquest being played, or null. */
    suspend fun currentConquest(context: Context): LadderGame? = currentOf(context, ConquestRun.KIND)

    /** The game of a kind ([GameState.kind]) being played, or null. */
    suspend fun currentOf(context: Context, kind: String): LadderGame? = if (!ProfileSlot.active) null else dao(context).current(kind)

    /** A new conquest becomes the current one of its kind (as the PC's StartConquest). */
    suspend fun startConquest(context: Context, subject: String, run: ConquestRun): Int = startOfKind(context, subject, run.toJson())

    /** A new game whose state says its kind ([GameState]) becomes the current one of that kind. Returns its id. */
    suspend fun startOfKind(context: Context, subject: String, state: String): Int {
        guard()
        val now = nowIso()
        val id = dao(context).start(LadderGame(Subject = subject.trim(), ToolTheme = "", Currency = "", State = state, IsCurrent = true, CreatedAt = now, UpdatedAt = now))
        SlotSync.requestSoon(context)
        return id
    }

    /** Writes the state of a game of another kind, as given. */
    suspend fun saveOfKind(context: Context, gameId: Int, state: String) {
        guard()
        dao(context).saveState(gameId, state, nowIso())
        SlotSync.requestSoon(context)
    }

    /** The common collection: every picture won and still there, whatever the game, without those a game took out (as the
     *  PC's Collection). */
    suspend fun collection(context: Context): List<CollectedPicture> {
        val games = games(context)
        val gone = games.flatMap { GameState.gone(it.State) }.toHashSet()
        val found = games.flatMap { GameState.found(it.State) }.toHashSet() // a conquest's or a sale's, got later
        return games.flatMap { game ->
            val other = GameState.kind(game.State).isNotEmpty()
            val won = GameState.won(game.State)
            val run = if (other) null else RogueRun.fromJson(game.State)
            shots(context, game.Id).filter { shot ->
                shot.Stage in 1..LadderMath.STAGES && shot.ImagePath !in gone &&
                    (if (other) shot.Stage in won || shot.ImagePath in found else run != null && shot.Stage <= run.reached.getOrElse(shot.Round) { 0 })
            }.map { CollectedPicture(game, it, LadderPrompts.RANKS[LadderPrompts.rankOf(it.Stage)].letter) }
        }
    }

    /** Writes a conquest's state ([ConquestRun.toJson], taken by the caller), unless the stored one is further. */
    suspend fun saveConquest(context: Context, gameId: Int, json: String): Boolean {
        val mine = ConquestRun.fromJson(json) ?: return false
        val there = ConquestRun.fromJson(game(context, gameId)?.State)
        if (there != null && ConquestRun.isAhead(there, mine)) return false
        saveOfKind(context, gameId, json)
        return true
    }

    // What the ordinary sales left to others (AuctionSale.left).
    private suspend fun leftInSales(context: Context, games: List<LadderGame>): List<AuctionSale.HeldPicture> = games.flatMap { game ->
        val sale = AuctionSale.fromJson(game.State)?.takeIf { !it.isSpecial } ?: return@flatMap emptyList()
        val shots = shots(context, game.Id, 0)
        if (shots.isEmpty()) return@flatMap emptyList()
        val stages = stages(context, game.Id, 0)
        sale.left({ l -> shots.firstOrNull { it.Stage == sale.stage(l) }?.ImagePath ?: "" }, { l -> LadderPrompts.lotTitle(stages.firstOrNull { it.Position == sale.stage(l) }?.Enemies ?: "") })
    }

    /** The pictures of finished conquests never won, and the lots of ordinary sales nobody bought, that someone found: the lots of the special sales, without those already
     *  sold there or in the sale under way (as the PC's Finds). */
    suspend fun finds(context: Context): List<AuctionSale.Find> {
        val games = games(context)
        val taken = games.flatMap { GameState.found(it.State) + GameState.gone(it.State) }.toHashSet()
        val states = games.map { it.State }
        val left = leftInSales(context, games)
        AuctionSale.heldIn(states, left).mapTo(taken) { it.path }
        for (sale in states.mapNotNull { AuctionSale.fromJson(it) }) if (sale.isSpecial && !sale.isOver) sale.finds.drop(sale.results.size).mapTo(taken) { it.path }
        val unsold = left.filter { it.who == AuctionSale.NOBODY && it.path !in taken }.map { AuctionSale.Find(it.path, it.rank, it.title) }
        return unsold + games.flatMap { game ->
            val run = ConquestRun.fromJson(game.State)?.takeIf { it.isOver && !it.complete } ?: return@flatMap emptyList()
            val shots = shots(context, game.Id, 0)
            val stages = stages(context, game.Id, 0)
            (1..ConquestRun.BOARDS).filter { !run.hasWon(it) }.mapNotNull { b ->
                shots.firstOrNull { it.Stage == ConquestRun.stage(b) }?.takeIf { it.ImagePath.isNotEmpty() && it.ImagePath !in taken }
                    ?.let { shot -> AuctionSale.Find(shot.ImagePath, ConquestRun.rank(b), stages.firstOrNull { it.Position == shot.Stage }?.Name ?: "") }
            }
        }
    }

    /** What the collectors hold ([AuctionSale.heldIn]), without the pictures deleted since. */
    suspend fun held(context: Context): List<AuctionSale.HeldPicture> {
        val games = games(context)
        val held = AuctionSale.heldIn(games.map { it.State }, leftInSales(context, games))
        if (held.isEmpty()) return held
        val there = games.filter { GameState.kind(it.State).let { k -> k == ConquestRun.KIND || k == AuctionSale.KIND } }.flatMap { shots(context, it.Id, 0) }.map { it.ImagePath }.toHashSet()
        return held.filter { it.path in there }
    }

    /** Buys a picture back from its collector; false when it is no longer there or the coins are missing. */
    suspend fun payRansom(context: Context, imagePath: String): Boolean {
        val one = held(context).firstOrNull { it.path == imagePath } ?: return false
        val price = AuctionRansom.price(one.rank)
        if (coins(context) < price) return false
        addOfKind(context, AuctionRansom.toJson(imagePath, price))
        return true
    }

    /** Into a collector's house, the tools paid; false when there is nothing to take, no coins, or a break-in under way. */
    suspend fun startRaid(context: Context, who: Int): Boolean {
        val loot = Raid.loot(held(context), who)
        if (loot.isEmpty() || coins(context) < Raid.price(Raid.level(loot)) || Raid.fromJson(currentOf(context, Raid.KIND)?.State)?.closed == false) return false
        startOfKind(context, "", Raid.new(java.security.SecureRandom().nextLong(), loot).toJson())
        return true
    }

    /** Writes a break-in's state ([Raid.toJson], taken by the caller), unless the stored one is further. */
    suspend fun saveRaid(context: Context, gameId: Int, json: String): Boolean {
        val mine = Raid.fromJson(json) ?: return false
        val there = Raid.fromJson(game(context, gameId)?.State)
        if (there != null && Raid.isAhead(there, mine)) return false
        saveOfKind(context, gameId, json)
        return true
    }

    /** A game nobody plays (a sale missed, a ransom): kept for what it says, never the current one of its kind. */
    suspend fun addOfKind(context: Context, state: String) {
        guard()
        val now = nowIso()
        dao(context).insertGame(LadderGame(Subject = "", ToolTheme = "", Currency = "", State = state, IsCurrent = false, CreatedAt = now, UpdatedAt = now))
        SlotSync.requestSoon(context)
    }

    /** Writes a sale's state ([AuctionSale.toJson], taken by the caller), unless the stored one is as far or further: a choice
     *  is never made twice from the same place. */
    suspend fun saveAuction(context: Context, gameId: Int, json: String): Boolean {
        val mine = AuctionSale.fromJson(json) ?: return false
        val there = AuctionSale.fromJson(game(context, gameId)?.State)
        if (there != null && !AuctionSale.isAhead(mine, there)) return false
        saveOfKind(context, gameId, json)
        return true
    }

    /** Sells a picture of the collection to the shop (as the PC's SellPicture): its coins come in, the picture is deleted
     *  for good, file included. Returns the coins, 0 when it is no longer in the collection. */
    suspend fun sellPicture(context: Context, imagePath: String): Int {
        val mine = collection(context).firstOrNull { it.shot.ImagePath == imagePath } ?: return 0
        val coins = AuctionResale.price(mine.rank)
        startOfKind(context, "", AuctionResale.toJson(imagePath, coins)) // first: a deletion that fails must not lose the coins
        deleteShots(context, listOf(mine.shot))
        return coins
    }

    /** The coins, common to the games that give some, counted from every game (as the PC's Coins). */
    suspend fun coins(context: Context): Int = games(context).sumOf { GameState.coins(it.State) }

    suspend fun game(context: Context, id: Int): LadderGame? = if (!ProfileSlot.active) null else dao(context).game(id)

    suspend fun games(context: Context): List<LadderGame> = if (!ProfileSlot.active) emptyList() else dao(context).games()

    /** A new game becomes the current one (the others stay, for their pictures). Returns its id. */
    suspend fun startGame(context: Context, subject: String, theme: String, currency: String, state: LadderState): Int {
        guard()
        val now = nowIso()
        val id = dao(context).start(
            LadderGame(Subject = subject.trim(), ToolTheme = theme.trim(), Currency = currency.trim(), State = state.toJson(), IsCurrent = true, CreatedAt = now, UpdatedAt = now),
        )
        SlotSync.requestSoon(context)
        return id
    }

    suspend fun saveState(context: Context, gameId: Int, state: LadderState) {
        guard()
        dao(context).saveState(gameId, state.toJson(), nowIso())
    }

    /** The game's text changed after the fact: the player said who its pictures show. */
    suspend fun setSubject(context: Context, gameId: Int, subject: String) {
        guard()
        dao(context).setSubject(gameId, subject, nowIso())
        SlotSync.requestSoon(context)
    }

    suspend fun setCurrency(context: Context, gameId: Int, currency: String) {
        guard()
        dao(context).setCurrency(gameId, currency.trim(), nowIso())
        SlotSync.requestSoon(context)
    }

    /** The game's stages (of run [round] when given), one per (run, position): two devices' rows for one place are read
     *  once, the first one counting, as on the PC. */
    suspend fun stages(context: Context, gameId: Int, round: Int? = null): List<LadderStage> {
        if (!ProfileSlot.active) return emptyList()
        val seen = HashSet<Pair<Int, Int>>()
        val all = if (round == null) dao(context).stages(gameId).sortedWith(compareBy({ it.Round }, { it.Position }, { it.Id }))
        else dao(context).stagesOf(gameId, round)
        val subject = dao(context).game(gameId)?.Subject.orEmpty()
        return all.filter { seen.add(it.Round to it.Position) }.map { it.copy(Name = LadderPrompts.stageName(it.Name, subject)) }
    }

    // ------------------------------------------------------------------ saved games (settings kept under a name)

    /** The saved game settings, by name (as the PC's Presets). */
    suspend fun presets(context: Context): List<LadderPreset> =
        if (!ProfileSlot.active) emptyList() else dao(context).presets().sortedWith(compareBy(String.CASE_INSENSITIVE_ORDER) { it.Name })

    /** Keeps settings under a name; a preset of the same name (case ignored) is written over (as the PC's SavePreset). */
    suspend fun savePreset(context: Context, name: String, subject: String, theme: String, hint: String) {
        guard()
        val n = name.trim()
        val now = nowIso()
        val same = dao(context).presets().firstOrNull { it.Name.trim().equals(n, ignoreCase = true) }
        if (same != null) dao(context).updatePreset(same.Id, n, subject.trim(), theme.trim(), hint.trim(), now)
        else dao(context).insertPreset(LadderPreset(Name = n, Subject = subject.trim(), ToolTheme = theme.trim(), Hint = hint.trim(), CreatedAt = now, UpdatedAt = now))
        SlotSync.requestSoon(context)
    }

    suspend fun deletePreset(context: Context, id: Int) {
        guard()
        dao(context).deletePreset(id)
        SlotSync.requestSoon(context)
    }

    // ------------------------------------------------------------------ the roguelike (the PC's LadderRepository)

    /** A new game whose state is a run becomes the current one (as the PC's StartRunGame). Returns its id. */
    suspend fun startRunGame(context: Context, subject: String, theme: String, run: RogueRun): Int {
        val id = startGame(context, subject, theme, "", LadderState.new(run.asOf))
        saveRun(context, id, run)
        return id
    }

    /** The current game's run, or null when the current game is an older one (or none). */
    suspend fun currentRun(context: Context): Pair<LadderGame, RogueRun?>? = current(context)?.let { it to RogueRun.fromJson(it.State) }

    suspend fun saveRun(context: Context, gameId: Int, run: RogueRun) = saveRunJson(context, gameId, run.toJson())

    /** Writes a run's JSON ([RogueRun.toJson], taken by the caller) as the game's state. */
    /** Writes the run, unless the stored one is further (the PC played on; the screen takes it on its next read). */
    suspend fun saveRunJson(context: Context, gameId: Int, json: String): Boolean {
        guard()
        val mine = RogueRun.fromJson(json)
        val there = RogueRun.fromJson(game(context, gameId)?.State)
        if (mine != null && there != null && RogueRun.isAhead(there, mine)) return false
        dao(context).saveState(gameId, json, nowIso())
        SlotSync.requestSoon(context)
        return true
    }

    /** Writes the 15 stages of run [round] (positions 1..n, with their enemies) unless the run has them. */
    suspend fun addRunStages(context: Context, gameId: Int, round: Int, stages: List<LadderPrompts.RunStage>): Boolean {
        guard()
        val rows = stages.mapIndexed { i, s ->
            LadderStage(GameId = gameId, Position = i + 1, Name = s.name.trim(), Picture = s.picture.trim(), Round = round, Enemies = s.enemies)
        }
        return dao(context).addRunStages(gameId, round, rows).also { if (it) SlotSync.requestSoon(context) }
    }

    /** The picture's weak points (LadderPrompts.cleanZones), once. */
    suspend fun setZones(context: Context, shotId: Int, zones: String) {
        guard()
        if (dao(context).setZones(shotId, zones) > 0) SlotSync.requestSoon(context)
    }

    /** The weak points the player placed by hand, replacing the AI's (the PC's ReplaceZones). */
    suspend fun replaceZones(context: Context, shotId: Int, zones: String) {
        guard()
        if (dao(context).replaceZones(shotId, zones) > 0) SlotSync.requestSoon(context)
    }

    /** Deletes pictures (the gallery): their rows and their files, for good (the PC's DeleteShots). */
    suspend fun deleteShots(context: Context, shots: List<LadderShot>) {
        guard()
        // Every row of the same place goes (a second copy hidden behind the shown one would show up in its stead).
        val all = shots.flatMap { s -> dao(context).shotsOf(s.GameId, s.Round).filter { it.Stage == s.Stage } }.distinctBy { it.Id }
        for (s in all) {
            dao(context).deleteShot(s.Id)
            if (s.ImagePath.isNotEmpty()) MediaFiles.delete(context, s.ImagePath)
        }
        SlotSync.requestSoon(context)
    }

    /** Writes the game's stages (positions 1..n) unless it already has them. */
    suspend fun addStages(context: Context, gameId: Int, stages: List<Pair<String, String>>): Boolean {
        guard()
        val rows = stages.mapIndexed { i, (name, picture) -> LadderStage(GameId = gameId, Position = i + 1, Name = name.trim(), Picture = picture.trim()) }
        return dao(context).addStages(gameId, rows).also { if (it) SlotSync.requestSoon(context) }
    }

    suspend fun tools(context: Context, gameId: Int): List<LadderTool> {
        if (!ProfileSlot.active) return emptyList()
        val seen = HashSet<Int>()
        return dao(context).tools(gameId).filter { it.Position in 0 until LadderMath.TIER_SIZE && seen.add(it.index) }
    }

    /** The number of tools that exist without a gap from index 0 (the economy only counts those). */
    fun toolCount(tools: List<LadderTool>): Int {
        val indexes = tools.map { it.index }.toHashSet()
        var n = 0
        while (n in indexes) n++
        return n
    }

    /** Writes a tier of tools unless the game already has it. */
    suspend fun addTier(context: Context, gameId: Int, tier: Int, tools: List<Pair<String, String>>): Boolean {
        guard()
        val rows = tools.take(LadderMath.TIER_SIZE).mapIndexed { i, (name, icon) ->
            LadderTool(GameId = gameId, Tier = tier, Position = i, Name = name.trim(), Icon = icon.trim(), IconPath = "")
        }
        return dao(context).addTier(gameId, tier, rows).also { if (it) SlotSync.requestSoon(context) }
    }

    /** Gives a tool its icon (stored first with [storePicture]); false when it already had one (the file is removed). */
    suspend fun setIcon(context: Context, toolId: Int, path: String): Boolean {
        guard()
        val set = dao(context).setIcon(toolId, path) > 0
        if (!set) MediaFiles.delete(context, path) else SlotSync.requestSoon(context)
        return set
    }

    suspend fun shots(context: Context, gameId: Int, round: Int? = null): List<LadderShot> {
        if (!ProfileSlot.active) return emptyList()
        val seen = HashSet<Pair<Int, Int>>()
        val all = if (round == null) dao(context).shots(gameId) else dao(context).shotsOf(gameId, round)
        return all.filter { seen.add(it.Round to it.Stage) }
    }

    /** Every picture of every game, newest game first (the gallery). */
    suspend fun gallery(context: Context): List<Pair<LadderGame, List<LadderShot>>> =
        games(context).map { it to shots(context, it.Id) }.filter { it.second.isNotEmpty() }

    /** Records a picture of a round (stored first with [storePicture]); false when that stage already has one (another
     *  device's): the new file is then removed. */
    suspend fun addShot(context: Context, gameId: Int, round: Int, stage: Int, path: String): Boolean {
        guard()
        val added = dao(context).addShot(LadderShot(GameId = gameId, Round = round, Stage = stage, ImagePath = path, CreatedAt = nowIso()))
        if (!added) MediaFiles.delete(context, path) else SlotSync.requestSoon(context)
        return added
    }

    /** Stores a picture (JPEG bytes) as a slot file under [FOLDER]; returns its relative path. */
    fun storePicture(context: Context, jpeg: ByteArray): String {
        guard()
        val relative = FOLDER + UUID.randomUUID().toString().replace("-", "") + ".jpg"
        MediaFiles.store(context, relative) { it.write(jpeg) }
        return relative
    }
}
