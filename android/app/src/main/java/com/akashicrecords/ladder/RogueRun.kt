package com.akashicrecords.ladder

import org.json.JSONArray
import org.json.JSONObject
import kotlin.math.max
import kotlin.math.min

/**
 * A run of the roguelike (docs/ladder-rogue/RULES.md), at one instant: everything the game keeps between two moments
 * of play, stored as JSON in LadderGame.State (v 2). The desktop's src/AkashicRecords.Domain/RogueRun.cs line for line
 * (same random numbers, same JSON text): a run saved on one device carries on on the other. Times are UTC ticks
 * ([LadderTime]); the random state is a 64-bit word kept in a Long (SplitMix64 with wrapping arithmetic and ushr).
 *
 * Phases: FIGHT (room 0 and 1 = the two rooms, 2 = the boss; [left] enemies to go) → PICK (a passive after rooms 0 and
 * 1) → … → boss won → REWARD (a skill) → FARM (safe; time away counts here only) → leaveFarm → next floor's room 0.
 * Death → DEAD; floor 15's boss → WON. A new run ([next]) keeps only the palier, the run count and the gallery's record.
 */
class RogueRun {
    companion object {
        const val FIGHT = 0
        const val PICK = 1
        const val REWARD = 2
        const val FARM = 3
        const val DEAD = 4
        const val WON = 5

        const val BUY_CLICK = 100
        const val BUY_CRIT = 101
        const val BUY_LIFE = 102
        const val BUY_AUTO = 103

        private const val GOLDEN = -0x61c8864680b583ebL // 0x9E3779B97F4A7C15
        private const val MIX1 = -0x40a7b892e31b1a47L // 0xBF58476D1CE4E5B9
        private const val MIX2 = -0x6b2fb644ecceee15L // 0x94D049BB133111EB

        /** A new run: start gold, the first skill, traits rolled for every floor, floor 1's first room. */
        fun new(palier: Int, runIndex: Int, seed: Long, reached: List<Int>, nowTicks: Long, hint: String = ""): RogueRun {
            val r = RogueRun()
            r.asOf = nowTicks; r.palier = palier; r.runIndex = runIndex; r.rng = seed; r.reached = reached.toMutableList(); r.hint = dotnetTrim(hint)
            while (r.reached.size <= runIndex) r.reached.add(0)
            r.twist = r.nextInt(LadderPrompts.TWISTS.size)
            r.life = r.maxLife
            r.gold = RogueMath.START_GOLD
            r.skills[RogueMath.SKILL_POWER_STRIKE] = 1
            for (f in 1..RogueMath.FLOORS + 1) {
                r.traits[f] = RoguePassives.rollTraits(RoguePassives.traitCount(f, palier), r::next01)
                r.bossTraits[f] = RoguePassives.rollTraits(if (RoguePassives.bossHasSignature(f, palier)) 1 else 0, r::next01, r.traits[f])
            }
            r.rerolls = RoguePassives.rerollsPerFloor(palier)
            r.startFight(0)
            return r
        }

        /** [a] is further than [b]: a later run, or the same run further on (as on the PC, IsAhead). A device never
         *  writes its run over one that is further: it takes that one instead. */
        fun isAhead(a: RogueRun, b: RogueRun): Boolean = if (a.runIndex != b.runIndex) a.runIndex > b.runIndex else a.progress > b.progress

        /** True when [json] is a run (v 2), not an older game's state. */
        fun isRun(json: String?): Boolean = json != null && json.contains("\"v\":2")

        /** Reads a run; null when it is not one (an older game) or cannot be read. */
        fun fromJson(json: String?): RogueRun? {
            if (!isRun(json)) return null
            return try {
                val r = JSONObject(json!!)
                fun d(k: String): Double = (r.opt(k) as? Number)?.toDouble() ?: 0.0
                fun i(k: String): Int = max(0.0, d(k)).toInt()
                fun a(k: String, size: Int): IntArray {
                    val list = ArrayList<Int>()
                    val arr = r.opt(k) as? JSONArray
                    if (arr != null) for (j in 0 until arr.length()) list.add((arr.opt(j) as? Number)?.toDouble()?.toInt() ?: 0)
                    if (size > 0) { while (list.size < size) list.add(0); while (list.size > size) list.removeAt(list.size - 1) }
                    return list.toIntArray()
                }
                val asOf = (r.opt("asOf") as? String)?.let { LadderTime.parse(it) } ?: LadderTime.now()
                val rng = (r.opt("rng") as? String)?.let { runCatching { java.lang.Long.parseUnsignedLong(it.trim(), 16) }.getOrNull() } ?: 1L
                val run = RogueRun()
                run.asOf = asOf; run.palier = i("palier"); run.runIndex = i("run"); run.rng = rng
                run.floor = i("floor").coerceIn(1, RogueMath.FLOORS); run.phase = i("phase").coerceIn(FIGHT, WON); run.room = i("room").coerceIn(0, 2)
                run.left = i("left"); run.life = max(0.0, d("life")); run.gold = max(0.0, d("gold")); run.earned = max(0.0, d("earned"))
                run.clickLv = i("clickLv"); run.lifeLv = i("lifeLv"); run.critLv = i("critLv"); run.farmKills = i("farmKills"); run.stayKills = i("stayKills")
                run.rerolls = i("rerolls")
                run.owned = a("owned", RogueMath.ALLY_COUNT); run.skills = a("skills", RogueMath.SKILLS)
                run.passives = a("passives", 0).filter { it >= 0 && it < RoguePassives.ALL.size }.toMutableList()
                run.traits = a("traits", RogueMath.FLOORS + 2); run.bossTraits = a("bossTraits", RogueMath.FLOORS + 2)
                run.offer = a("offer", 0); run.reached = a("reached", 0).toMutableList()
                run.twist = min(i("twist"), LadderPrompts.TWISTS.size - 1)
                run.autoLv = i("autoLv")
                run.autoX = if (r.has("autoX")) i("autoX").coerceIn(0, 1000) else 500
                run.autoY = if (r.has("autoY")) i("autoY").coerceIn(0, 1000) else 500
                run.foeHp = max(0.0, d("foeHp"))
                run.legends = a("legends", 0).filter { it >= 0 && it < RogueLegends.COUNT }.distinct().toMutableList()
                run.phenixUsed = i("phenix") != 0
                run.auto2X = if (r.has("auto2X")) i("auto2X").coerceIn(0, 1000) else 250
                run.auto2Y = if (r.has("auto2Y")) i("auto2Y").coerceIn(0, 1000) else 750
                run.stats = if (r.has("stats")) RogueStats.read(r.opt("stats")) else RogueStats.empty()
                val hist = r.opt("history") as? JSONArray
                run.history = if (hist == null) mutableListOf()
                else (0 until hist.length()).mapNotNull { RogueStats.Summary.read(hist.opt(it)) }.takeLast(RogueStats.HISTORY_MAX).toMutableList()
                run.hint = r.opt("hint") as? String ?: ""
                if (run.phase == FIGHT && run.left <= 0) run.left = run.fightCount
                run
            } catch (e: Exception) {
                null
            }
        }

        /** .NET's string.Trim(): the characters char.IsWhiteSpace calls white (not quite Kotlin's trim()). */
        internal fun dotnetTrim(s: String): String {
            fun white(c: Char): Boolean = c in '\t'..'\r' || c == ' ' || c == '\u0085' || c == ' ' ||
                Character.getType(c).let { it == Character.SPACE_SEPARATOR.toInt() || it == Character.LINE_SEPARATOR.toInt() || it == Character.PARAGRAPH_SEPARATOR.toInt() }
            var a = 0
            var b = s.length
            while (a < b && white(s[a])) a++
            while (b > a && white(s[b - 1])) b--
            return s.substring(a, b)
        }
    }

    var asOf: Long = 0L
    var palier = 0
    /** Runs started in this game before this one (0 = the first): the pictures of a run are LadderShot.Round. */
    var runIndex = 0
    var rng: Long = 0L
    var floor = 1
    var phase = 0
    /** In the floor: 0, 1 = rooms, 2 = the boss. */
    var room = 0
    /** Enemies left in the current fight (the one being fought included). */
    var left = 0
    var life = 0.0
    var gold = 0.0
    var earned = 0.0
    var clickLv = 0
    var lifeLv = 0
    var critLv = 0
    /** Farm kills of the whole run: Menace and the farm's gold multiplier. */
    var farmKills = 0
    /** Farm kills since the current stay began (the loot shrinks with them). */
    var stayKills = 0
    var rerolls = 0
    var owned = IntArray(RogueMath.ALLY_COUNT)
    var skills = IntArray(RogueMath.SKILLS)
    var passives: MutableList<Int> = ArrayList()
    /** Traits per floor (index 1..15), and the boss's own on top. */
    var traits = IntArray(RogueMath.FLOORS + 2)
    var bossTraits = IntArray(RogueMath.FLOORS + 2)
    /** The choice on screen in PICK (passive ids) or REWARD (skill indexes). */
    var offer = IntArray(0)
    /** Per run index: the highest floor whose boss (its picture) was reached; the gallery shows no further. */
    var reached: MutableList<Int> = ArrayList()
    /** The game's « Points faibles » ("" = the AI picks). */
    var hint = ""
    /** This run's twist: an index in [LadderPrompts.TWISTS], rolled when the run starts. */
    var twist = 0

    /** How far the run is (as on the PC, Progress): floor, room, phase, enemies already down. */
    val progress: Int get() = floor * 1000 + room * 100 + (when (phase) { FIGHT -> 0; PICK -> 1; REWARD -> 2; FARM -> 3; else -> 4 }) * 10 +
        (if (phase == FIGHT) 9 - left.coerceIn(0, 9) else 0)
    /** The auto-clicker's level (0 = not bought) and where it sits on the picture (0..1000). */
    var autoLv = 0
    var autoX = 500
    var autoY = 500
    /** The health left to the enemy being fought (0 = a fresh one): a fight reopened later goes on from it. */
    var foeHp = 0.0
    /** The legendaries of this run ([RogueLegends] ids), whether Phénix was spent, and the second auto-clicker (Double main). */
    var legends: MutableList<Int> = mutableListOf()
    var phenixUsed = false
    var auto2X = 250
    var auto2Y = 750
    fun has(legend: Int): Boolean = legends.contains(legend)
    /** This run's statistics per floor ([RogueStats]), and the finished runs' (newest last). */
    var stats: Array<DoubleArray> = RogueStats.empty()
    var history: MutableList<RogueStats.Summary> = mutableListOf()

    /** Adds [amount] to statistic [field] of the current floor. */
    fun stat(field: Int, amount: Double) {
        if (amount != 0.0 && floor >= 1 && floor <= RogueMath.FLOORS) stats[floor][field] += amount
    }

    /** The build columns of the current floor, at the end of a fight ([clickValue]: a click's damage then). */
    fun snap(clickValue: Double) {
        if (floor < 1 || floor > RogueMath.FLOORS) return
        val row = stats[floor]
        row[RogueStats.CLICK_LV] = clickLv.toDouble(); row[RogueStats.CRIT_LV] = critLv.toDouble(); row[RogueStats.LIFE_LV] = lifeLv.toDouble()
        row[RogueStats.AUTO_LV] = autoLvNow.toDouble(); row[RogueStats.ALLY_DPS] = allyBase; row[RogueStats.MAX_LIFE] = maxLife
        row[RogueStats.CLICK_VALUE] = clickValue; row[RogueStats.MENACE] = menace
        row[RogueStats.PASSIVE_COUNT] = passives.size.toDouble(); row[RogueStats.LEGEND_COUNT] = legends.size.toDouble()
    }

    /** This run as a history entry. */
    fun summary(): RogueStats.Summary =
        RogueStats.Summary(runIndex, palier, floor, phase == WON, passives.toIntArray(), legends.toIntArray(), skills.copyOf(), owned.copyOf(), stats)
    /** The auto-clicker's level counting Surcharge, and its clicks a second. */
    val autoLvNow: Int get() = autoLv + (if (has(RogueLegends.SURCHARGE)) RogueLegends.SURCHARGE_LEVELS else 0)
    val autoRateNow: Double get() = autoRateAt(autoLvNow)
    private fun autoRateAt(level: Int): Double =
        RogueMath.autoRate(level, if (has(RogueLegends.SURCHARGE)) RogueLegends.SURCHARGE_RATE_MAX else RogueMath.AUTO_RATE_MAX)

    // ---------------------------------------------------------------- derived

    val maxLife: Double get() = RogueMath.maxLife(lifeLv)
    val allyBase: Double get() { var s = 0.0; for (i in owned.indices) s += owned[i] * RogueMath.allyRate(i) * RogueMath.allyMilestoneMult(owned[i]); return s }
    val menace: Double get() = RogueMath.menace(farmKills)
    val goldMult: Double get() = RogueMath.farmGold(farmKills)
    val critMult: Double get() = RogueMath.critMultiplier(critLv)
    val isBoss: Boolean get() = room == 2
    val fightTraits: Int get() = traits[floor] or (if (isBoss) bossTraits[floor] else 0)
    val nuee: Boolean get() = !isBoss && RoguePassives.has(traits[floor], RoguePassives.NUEE)
    /** Enemies in the current fight. */
    val fightCount: Int get() = if (isBoss) 1 else RogueMath.ENEMIES_PER_ROOM * (if (nuee) RoguePassives.NUEE_TIMES else 1)
    val enemyHealthNow: Double get() = if (isBoss) RogueMath.bossHealth(floor, menace, palier)
        else RogueMath.enemyHealth(floor, menace, palier) / (if (nuee) RoguePassives.NUEE_TIMES else 1)
    val enemyHitNow: Double get() = if (isBoss) RogueMath.bossHit(floor, menace, palier) else RogueMath.enemyHit(floor, menace, palier)
    val hitEvery: Double get() = if (isBoss) RogueMath.BOSS_HIT_EVERY else RogueMath.ENEMY_HIT_EVERY
    val goldEach: Double get() = if (isBoss) RogueMath.bossGold(floor, goldMult, palier)
        else RogueMath.enemyGold(floor, goldMult, palier) / (if (nuee) RoguePassives.NUEE_TIMES else 1)
    /** A room enemy's health on this floor (Régénérant and Vampirique heal in shares of it). */
    val refHealth: Double get() = if (nuee) enemyHealthNow else RogueMath.enemyHealth(floor, menace, palier)
    val ramp: Double get() = if (isBoss) RogueMath.BOSS_RAMP_PER_SECOND else RogueMath.ENEMY_RAMP_PER_SECOND
    val farmEnemyHealth: Double get() = RogueMath.enemyHealth(floor, menace, palier)
    val farmGoldNow: Double get() = RogueMath.farmKillGold(floor, goldMult, stayKills, palier)
    val gaugeRatio: Double get() = RogueMath.gaugeRatio(floor, farmKills, stayKills, life, maxLife, earned, palier)
    val gaugeLevel: Int get() = RogueMath.gauge(gaugeRatio)
    val over: Boolean get() = phase == DEAD || phase == WON

    // ---------------------------------------------------------------- random numbers (same on the PC)

    /** SplitMix64: the next number in [0, 1). */
    fun next01(): Double {
        rng += GOLDEN
        var z = rng
        z = (z xor (z ushr 30)) * MIX1
        z = (z xor (z ushr 27)) * MIX2
        z = z xor (z ushr 31)
        return (z ushr 11).toDouble() * (1.0 / 9007199254740992.0)
    }

    fun nextInt(n: Int): Int = min(n - 1, (next01() * n).toInt())

    // ---------------------------------------------------------------- runs

    /** The run after this one (this one over): palier +1 after a win, the gallery's record kept. */
    fun next(nowTicks: Long): RogueRun {
        val seed = (next01() * 9007199254740992.0).toLong() xor ((runIndex + 1).toLong() * GOLDEN)
        val next = new(RogueMath.nextPalier(palier, phase == WON), runIndex + 1, seed, reached, nowTicks, hint)
        // The finished runs' statistics go along (the last HISTORY_MAX).
        next.history = (history + summary()).toMutableList()
        while (next.history.size > RogueStats.HISTORY_MAX) next.history.removeAt(0)
        return next
    }

    private fun startFight(room: Int) {
        phase = FIGHT
        this.room = room
        left = fightCount
    }

    /** The boss is on screen (its picture seen): the gallery may show it. */
    fun bossSeen() {
        while (reached.size <= runIndex) reached.add(0)
        if (reached[runIndex] < floor) reached[runIndex] = floor
    }

    /** An enemy of the current fight is down (its gold already given): true when the fight is won. */
    fun enemyDown(): Boolean {
        left = max(0, left - 1)
        return left == 0
    }

    fun addGold(amount: Double) {
        if (!(amount > 0)) return
        gold += amount
        earned += amount
    }

    /** The fight is won: a passive to pick after a room; after the boss, healing and a skill to choose (or the win). */
    fun fightWon() {
        if (!isBoss) {
            phase = PICK
            offer = withLegend(RoguePassives.offer(palier, passives, ::next01))
            return
        }
        bossSeen() // the new version is revealed: the gallery shows it from now on (as on the PC)
        life = min(maxLife, life + RogueMath.bossHealAmount(maxLife))
        if (floor >= RogueMath.FLOORS) { phase = WON; offer = IntArray(0); return }
        phase = REWARD
        offer = withLegend(skillOffer())
    }

    /** Skills held (level 1 or more): at most [RogueMath.MAX_SKILLS]. */
    val skillsHeld: Int get() = skills.count { it > 0 }

    /** A boss's 3 skills: new ones while a slot is free, else only levels of the skills held. */
    fun skillOffer(): IntArray {
        val list = ArrayList<Int>()
        for (s in 0 until RogueMath.SKILLS) if (skills[s] > 0 || skillsHeld < RogueMath.MAX_SKILLS) list.add(s)
        while (list.size > 3) list.removeAt(nextInt(list.size))
        return list.toIntArray()
    }

    /** Any choice may hold a legendary the run does not have yet ([RogueLegends.CHANCE]), in place of its last card. */
    fun withLegend(offer: IntArray): IntArray {
        val free = (0 until RogueLegends.COUNT).filter { !has(it) }
        if (offer.isNotEmpty() && free.isNotEmpty() && next01() < RogueLegends.CHANCE) offer[offer.size - 1] = RogueLegends.OFFER_BASE + free[nextInt(free.size)]
        return offer
    }

    fun died() {
        life = 0.0
        phase = DEAD
        offer = IntArray(0)
    }

    /** Takes passive [id] from the offer; the next fight of the floor follows. */
    fun pickPassive(id: Int): Boolean {
        if (phase != PICK || offer.indexOf(id) < 0) return false
        if (RogueLegends.isLegend(id)) { if (!has(id - RogueLegends.OFFER_BASE)) legends.add(id - RogueLegends.OFFER_BASE) }
        else passives.add(id)
        offer = IntArray(0)
        startFight(room + 1)
        return true
    }

    /** A new offer instead of this one (Rerolls per floor, by palier). */
    fun reroll(): Boolean {
        if (phase != PICK || rerolls <= 0) return false
        rerolls--
        offer = withLegend(RoguePassives.offer(palier, passives, ::next01))
        return true
    }

    /** Skill [s] from the boss's reward: learnt, or one level more. The farm follows. */
    fun pickSkill(s: Int): Boolean {
        if (phase != REWARD || offer.indexOf(s) < 0) return false
        if (RogueLegends.isLegend(s)) { if (!has(s - RogueLegends.OFFER_BASE)) legends.add(s - RogueLegends.OFFER_BASE) }
        else if (s < 0 || s >= RogueMath.SKILLS || (skills[s] == 0 && skillsHeld >= RogueMath.MAX_SKILLS)) return false
        else skills[s]++
        offer = IntArray(0)
        phase = FARM
        stayKills = 0
        return true
    }

    /** One farm kill: its gold, its healing, and every enemy left a little stronger. */
    fun farmKill(): Double {
        val g = farmGoldNow
        addGold(g)
        val before = life
        life = min(maxLife, life + RogueMath.farmHealAmount(maxLife))
        stat(RogueStats.GOLD, g)
        stat(RogueStats.FARM_KILLS, 1.0)
        stat(RogueStats.HEALED, life - before)
        farmKills++
        stayKills++
        return g
    }

    /** Leaves the farm for the next floor's first room. */
    fun leaveFarm() {
        if (phase != FARM) return
        floor++
        stayKills = 0
        rerolls = RoguePassives.rerollsPerFloor(palier)
        startFight(0)
    }

    // ---------------------------------------------------------------- the farm while away

    /** The allies' damage per second with the static passives: the farm while nobody is there. */
    val awayDps: Double get() = allyBase * (1 + RoguePassives.staticSum(passives, RoguePassives.S_ALLY))

    /** Brings the run to [nowTicks]. Only the farm runs while away (allies alone, never hurt, at most OfflineCap
     *  seconds, [speed] for tests); anything else waits. Returns the farm kills made. */
    fun catchUp(nowTicks: Long, speed: Double = 1.0): Int {
        var kills = 0
        if (phase == FARM) {
            var seconds = min(max(0.0, (nowTicks - asOf).toDouble() / LadderTime.TICKS_PER_SECOND), RogueMath.OFFLINE_CAP) * max(0.0, speed)
            val dps = awayDps
            while (dps > 0 && kills < 100_000) {
                val t = farmEnemyHealth / dps
                if (t > seconds) break
                seconds -= t
                farmKill()
                kills++
            }
        }
        asOf = nowTicks
        return kills
    }

    // ---------------------------------------------------------------- the shop

    /** Price of [option]: an ally index (0..AllyCount-1), BUY_CLICK, BUY_CRIT or BUY_LIFE; ∞ when not for sale. */
    fun cost(option: Int): Double = when {
        option == BUY_AUTO -> if (autoRateAt(autoLvNow + 1) > autoRateAt(autoLvNow)) RogueMath.autoCost(autoLv) else Double.POSITIVE_INFINITY
        option == BUY_CLICK -> RogueMath.clickCost(clickLv)
        option == BUY_CRIT -> RogueMath.critCost(critLv)
        option == BUY_LIFE -> RogueMath.lifeCost(lifeLv)
        option >= 0 && option < RogueMath.alliesOpen(floor) -> RogueMath.allyCost(option, owned[option])
        else -> Double.POSITIVE_INFINITY
    }

    fun canBuy(option: Int): Boolean = !over && gold >= cost(option)

    /** Buys one of [option]; life keeps its share of the bar when max life grows. */
    fun buy(option: Int): Boolean {
        if (!canBuy(option)) return false
        gold = max(0.0, gold - cost(option))
        when (option) {
            BUY_CLICK -> clickLv++
            BUY_CRIT -> critLv++
            BUY_AUTO -> autoLv++
            BUY_LIFE -> { val old = maxLife; lifeLv++; life = RogueMath.lifeAfterMaxChange(life, old, maxLife) }
            else -> owned[option]++
        }
        return true
    }

    // ---------------------------------------------------------------- JSON by hand (same on the PC)

    fun toJson(): String {
        fun n(d: Double) = if (d.isFinite()) LadderNumbers.roundTrip(d) else "0"
        fun a(list: Iterable<Int>) = "[" + list.joinToString(",") + "]"
        return "{\"v\":2,\"asOf\":\"" + LadderTime.format(asOf) +
            "\",\"palier\":" + palier + ",\"run\":" + runIndex + ",\"rng\":\"" + java.lang.Long.toHexString(rng).padStart(16, '0') +
            "\",\"floor\":" + floor + ",\"phase\":" + phase + ",\"room\":" + room + ",\"left\":" + left +
            ",\"life\":" + n(life) + ",\"gold\":" + n(gold) + ",\"earned\":" + n(earned) +
            ",\"clickLv\":" + clickLv + ",\"lifeLv\":" + lifeLv + ",\"critLv\":" + critLv +
            ",\"farmKills\":" + farmKills + ",\"stayKills\":" + stayKills + ",\"rerolls\":" + rerolls +
            ",\"owned\":" + a(owned.asIterable()) + ",\"skills\":" + a(skills.asIterable()) + ",\"passives\":" + a(passives) +
            ",\"traits\":" + a(traits.asIterable()) + ",\"bossTraits\":" + a(bossTraits.asIterable()) + ",\"offer\":" + a(offer.asIterable()) +
            ",\"reached\":" + a(reached) + ",\"twist\":" + twist +
            ",\"autoLv\":" + autoLv + ",\"autoX\":" + autoX + ",\"autoY\":" + autoY + ",\"foeHp\":" + n(foeHp) +
            ",\"legends\":" + a(legends) + ",\"phenix\":" + (if (phenixUsed) "1" else "0") + ",\"auto2X\":" + auto2X + ",\"auto2Y\":" + auto2Y +
            ",\"stats\":" + RogueStats.write(stats) + ",\"history\":[" + history.joinToString(",") { it.toJson() } + "]" +
            ",\"hint\":" + LadderPrompts.jsonString(hint) + "}"
    }
}
