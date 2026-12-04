package com.akashicrecords.ladder

import kotlin.math.ln
import kotlin.math.max
import kotlin.math.min

/**
 * The roguelike clicker's arithmetic (docs/ladder-rogue/RULES.md, numbers tuned by the PC's simulator, SIM.md): the
 * desktop's src/AkashicRecords.Domain/RogueMath.cs line for line. Pure: same constants, same formulas, doubles
 * everywhere, the same order of operations. Change both together. Passives, traits and the fight core are in
 * RoguePassives.kt (RoguePassives, RogueCombat).
 *
 * Formulas (f = floor 1..15, p = palier 0.., M = Menace multiplier, G = farm gold multiplier, k = farm kills this run,
 * s = farm kills of the current stay on the farm):
 *   M                  = MenaceStep^k                 G = FarmGoldStep^k
 *   enemy health       = EnemyHealth0 * EnemyHealthStep^(f-1) * PalierHealthStep^p * PalierRamp^(p*(f-1)) * M
 *   enemy hit          = EnemyHit0 * EnemyHitStep^(f-1) * PalierHitStep^p * PalierRamp^(p*(f-1)) * M   every EnemyHitEvery s
 *   enemy gold         = EnemyGold0 * EnemyGoldStep^(f-1) * PalierGoldStep^p * G
 *   boss               = health * BossHealthTimes, hit * BossHitTimes every BossHitEvery s, gold * BossGoldTimes
 *   ally i (0..14)     cost = AllyCost0 * AllyStep^i * AllyCostGrowth^owned,  damage = AllyRate0 * AllyStep^i /s/unit
 *   click              = ClickBase * ClickStep^level + ClickShare * allies' damage per second
 *   max life           = Life0 * LifeStep^level;  crit multiplier = CritBase + CritAdd * level
 *   farm kill          gold = enemy gold * FarmGoldShare * FarmLootDecay^s, heal = FarmHeal * max life
 */
object RogueMath {
    const val FLOORS = 15
    const val ROOMS_PER_FLOOR = 2
    const val ENEMIES_PER_ROOM = 3

    // ---- Player
    const val LIFE0 = 1000.0
    const val CLICK_BASE = 6.0
    const val CRIT_BASE = 7.0
    /** Gold in hand when a run starts (the first tools are bought before the first enemy). */
    const val START_GOLD = 800.0

    // ---- Crit zones (pink weak points)
    const val ZONE_EVERY = 4.0
    const val ZONE_LASTS = 1.5

    // ---- Enemies
    const val ENEMY_HEALTH0 = 30000.0
    const val ENEMY_HEALTH_STEP = 1.70
    const val ENEMY_HIT0 = 2.45
    const val ENEMY_HIT_STEP = 1.6
    const val ENEMY_HIT_EVERY = 2.5
    const val ENEMY_GOLD0 = 10.0
    const val ENEMY_GOLD_STEP = 1.55

    const val BOSS_HEALTH_TIMES = 3.0
    const val BOSS_HIT_TIMES = 1.0
    const val BOSS_HIT_EVERY = 3.0
    /** A boss's hits grow by this share of its hit per second spent against it. */
    const val BOSS_RAMP_PER_SECOND = 0.015
    /** Same for a room enemy (its clock starts when it shows up). */
    const val ENEMY_RAMP_PER_SECOND = 0.01
    const val BOSS_GOLD_TIMES = 10.0
    /** Share of max life given back after a boss. */
    const val BOSS_HEAL = 0.20

    // ---- Paliers (difficulty levels carried between runs)
    const val PALIER_MAX = 10
    const val PALIER_HEALTH_STEP = 1.04
    const val PALIER_HIT_STEP = 1.04
    const val PALIER_RAMP = 1.021
    const val PALIER_GOLD_STEP = 1.06

    // ---- Farm and Menace
    const val FARM_HEAL = 0.10
    const val MENACE_STEP = 1.008
    const val FARM_GOLD_STEP = 1.002
    const val FARM_GOLD_SHARE = 6.0
    const val FARM_LOOT_DECAY = 0.95
    /** Most seconds of farm counted while away. */
    const val OFFLINE_CAP = 24 * 3600.0
    const val GAUGE_GREEN = 1.0
    const val GAUGE_ORANGE = 0.5
    const val GAUGE_HORIZON = 5

    // ---- Allies
    const val ALLY_TIER_SIZE = 5
    const val ALLY_TIERS = 3
    const val ALLY_TIER_FLOORS = 5
    const val ALLY_COST0 = 15.0
    const val ALLY_STEP = 2.0
    const val ALLY_COST_GROWTH = 1.15
    const val ALLY_RATE0 = 1.4

    // ---- Shop upgrades
    const val CLICK_SHARE = 1.2
    const val CLICK_STEP = 1.25
    const val CLICK_COST0 = 15.0
    const val CLICK_COST_STEP = 1.45
    const val LIFE_STEP = 1.2
    const val LIFE_COST0 = 30.0
    const val LIFE_COST_STEP = 1.5
    const val CRIT_ADD = 1.0
    const val CRIT_COST0 = 100.0
    const val CRIT_COST_STEP = 2.5

    // ---- Skills (boss rewards; the run starts with Coup puissant): cooldown / (1 + SkillLevelSpeed * (level - 1)).
    //      A run holds at most MAX_SKILLS of them: once full, a boss only offers levels of the ones held.
    const val SKILLS = 9
    const val MAX_SKILLS = 4
    const val SKILL_POWER_STRIKE = 0
    const val SKILL_SHIELD = 1
    const val SKILL_SECOND_WIND = 2
    const val SKILL_FRENZY = 3
    const val SKILL_OVERDRIVE = 4
    const val SKILL_EXPOSE = 5
    const val SKILL_COUNTER = 6
    const val SKILL_LOOT = 7
    const val SKILL_COMMAND = 8
    const val OVERDRIVE_TIMES = 2.0
    const val OVERDRIVE_LASTS = 8.0
    const val OVERDRIVE_COOLDOWN = 30.0
    const val EXPOSE_LASTS = 4.0
    const val EXPOSE_COOLDOWN = 20.0
    const val COUNTER_HITS = 3
    const val COUNTER_TIMES = 3.0
    const val COUNTER_PER_LEVEL = 1.0
    const val LOOT_TIMES = 3.0
    const val LOOT_COOLDOWN = 20.0
    const val COMMAND_SHARE = 0.1
    const val COMMAND_LASTS = 10.0
    const val COMMAND_COOLDOWN = 30.0
    const val SKILL_LEVEL_SPEED = 0.25
    const val POWER_STRIKE_TIMES = 20.0
    const val POWER_STRIKE_COOLDOWN = 15.0
    const val SHIELD_HITS = 3
    const val SHIELD_COOLDOWN = 25.0
    const val SECOND_WIND_HEAL = 0.08
    const val SECOND_WIND_COOLDOWN = 300.0
    const val FRENZY_TIMES = 3.0
    const val FRENZY_LASTS = 5.0
    const val FRENZY_COOLDOWN = 30.0

    private fun pow(x: Double, n: Int): Double = Math.pow(x, n.toDouble())

    // ---------------------------------------------------------------- enemies

    fun menace(farmKills: Int): Double = pow(MENACE_STEP, farmKills)
    fun farmGold(farmKills: Int): Double = pow(FARM_GOLD_STEP, farmKills)

    fun enemyHealth(floor: Int, menace: Double, palier: Int = 0): Double =
        ENEMY_HEALTH0 * pow(ENEMY_HEALTH_STEP, floor - 1) * pow(PALIER_HEALTH_STEP, palier) * pow(PALIER_RAMP, palier * (floor - 1)) * menace
    fun enemyHit(floor: Int, menace: Double, palier: Int = 0): Double =
        ENEMY_HIT0 * pow(ENEMY_HIT_STEP, floor - 1) * pow(PALIER_HIT_STEP, palier) * pow(PALIER_RAMP, palier * (floor - 1)) * menace
    fun enemyGold(floor: Int, farmGold: Double, palier: Int = 0): Double =
        ENEMY_GOLD0 * pow(ENEMY_GOLD_STEP, floor - 1) * pow(PALIER_GOLD_STEP, palier) * farmGold
    fun bossHealth(floor: Int, menace: Double, palier: Int = 0): Double = enemyHealth(floor, menace, palier) * BOSS_HEALTH_TIMES
    fun bossHit(floor: Int, menace: Double, palier: Int = 0): Double = enemyHit(floor, menace, palier) * BOSS_HIT_TIMES
    fun bossGold(floor: Int, farmGold: Double, palier: Int = 0): Double = enemyGold(floor, farmGold, palier) * BOSS_GOLD_TIMES

    fun farmHealAmount(maxLife: Double): Double = FARM_HEAL * maxLife
    /** Gold of farm kill number [stayKill] (0 = first) of the current stay. */
    fun farmKillGold(floor: Int, farmGold: Double, stayKill: Int = 0, palier: Int = 0): Double =
        enemyGold(floor, farmGold, palier) * FARM_GOLD_SHARE * pow(FARM_LOOT_DECAY, stayKill)
    fun bossHealAmount(maxLife: Double): Double = BOSS_HEAL * maxLife

    /** Next run's palier: +1 after a win (up to PalierMax), unchanged after a loss. */
    fun nextPalier(palier: Int, won: Boolean): Int = if (won) min(PALIER_MAX, palier + 1) else palier

    // ---------------------------------------------------------------- allies

    val ALLY_COUNT: Int get() = ALLY_TIER_SIZE * ALLY_TIERS

    /** Floor at which ally tier [tier] (0, 1, 2) opens. */
    fun tierOpensAt(tier: Int): Int = 1 + ALLY_TIER_FLOORS * tier

    /** Allies that can be bought on [floor] (a multiple of AllyTierSize). */
    fun alliesOpen(floor: Int): Int {
        var n = 0
        for (t in 0 until ALLY_TIERS) if (floor >= tierOpensAt(t)) n += ALLY_TIER_SIZE
        return n
    }

    fun allyCost(index: Int, owned: Int): Double = ALLY_COST0 * pow(ALLY_STEP, index) * pow(ALLY_COST_GROWTH, owned)
    fun allyRate(index: Int): Double = ALLY_RATE0 * pow(ALLY_STEP, index)

    /** Copies of one ally at which that ally hits twice as hard (as on the PC, AllyMilestones). */
    val ALLY_MILESTONES = intArrayOf(10, 25, 50, 100)

    fun allyMilestoneMult(owned: Int): Double { var m = 1.0; for (at in ALLY_MILESTONES) if (owned >= at) m *= 2.0; return m }

    fun nextAllyMilestone(owned: Int): Int { for (at in ALLY_MILESTONES) if (owned < at) return at; return 0 }

    // ---- the auto-clicker (as on the PC): bought in the shop, placed on the picture; each level clicks faster.
    const val AUTO_COST0 = 150.0
    const val AUTO_COST_STEP = 1.9
    const val AUTO_RATE_MAX = 10.0

    fun autoRate(level: Int): Double = autoRate(level, AUTO_RATE_MAX)
    /** The same with another cap (Surcharge's). */
    fun autoRate(level: Int, max: Double): Double = if (level <= 0) 0.0 else kotlin.math.min(max, 0.5 + 0.5 * level)
    fun autoCost(level: Int): Double = AUTO_COST0 * pow(AUTO_COST_STEP, level)

    // ---------------------------------------------------------------- upgrades

    fun click(level: Int): Double = CLICK_BASE * pow(CLICK_STEP, level)
    /** What one click deals before passives: the bought click plus a share of the allies' damage per second. */
    fun clickDamage(level: Int, allyDps: Double): Double = click(level) + CLICK_SHARE * allyDps
    fun clickCost(level: Int): Double = CLICK_COST0 * pow(CLICK_COST_STEP, level)
    fun maxLife(level: Int): Double = LIFE0 * pow(LIFE_STEP, level)
    /** Life after max life changes from [oldMax] to [newMax]: the same share (an upgrade is not a full heal). */
    fun lifeAfterMaxChange(life: Double, oldMax: Double, newMax: Double): Double = if (oldMax > 0) life / oldMax * newMax else newMax
    fun lifeCost(level: Int): Double = LIFE_COST0 * pow(LIFE_COST_STEP, level)
    fun critMultiplier(level: Int): Double = CRIT_BASE + CRIT_ADD * level
    fun critCost(level: Int): Double = CRIT_COST0 * pow(CRIT_COST_STEP, level)

    // ---------------------------------------------------------------- skills

    fun skillCooldown(baseCooldown: Double, level: Int): Double =
        baseCooldown / (1.0 + SKILL_LEVEL_SPEED * max(0, level - 1))

    /** A skill's cooldown at level 1 (Contre-coup has none: enemy hits charge it). */
    fun skillBaseCooldown(s: Int): Double = when (s) {
        SKILL_POWER_STRIKE -> POWER_STRIKE_COOLDOWN
        SKILL_SHIELD -> SHIELD_COOLDOWN
        SKILL_SECOND_WIND -> SECOND_WIND_COOLDOWN
        SKILL_FRENZY -> FRENZY_COOLDOWN
        SKILL_OVERDRIVE -> OVERDRIVE_COOLDOWN
        SKILL_EXPOSE -> EXPOSE_COOLDOWN
        SKILL_LOOT -> LOOT_COOLDOWN
        SKILL_COMMAND -> COMMAND_COOLDOWN
        else -> 0.0
    }

    /** Contre-coup's multiplier at [level]. */
    fun counterAt(level: Int): Double = COUNTER_TIMES + COUNTER_PER_LEVEL * max(0, level - 1)

    // ---------------------------------------------------------------- Menace gauge

    /**
     * The Menace gauge: what one more farm kill on [floor] brings against what it costs, as relative changes (logs).
     * See the PC's RogueMath.GaugeRatio.
     */
    fun gaugeRatio(floor: Int, farmKills: Int, stayKills: Int, life: Double, maxLife: Double, earned: Double, palier: Int = 0): Double {
        val g = farmGold(farmKills)
        val healed = min(farmHealAmount(maxLife), max(0.0, maxLife - life))
        val heal = if (life > 0) ln(1.0 + healed / life) else 1.0
        var ahead = 0.0
        for (j in floor + 1..floor + GAUGE_HORIZON) // past floor 15 too: gold keeps its weight up to the end
            ahead += (ROOMS_PER_FLOOR * ENEMIES_PER_ROOM + BOSS_GOLD_TIMES) * enemyGold(j, g, palier)
        val buy = ln(1.0 + farmKillGold(floor, g, stayKills, palier) / max(1.0, earned + ahead))
        val cost = 2.0 * ln(MENACE_STEP) - ln(FARM_GOLD_STEP)
        return if (cost > 0) (heal + buy) / cost else Double.POSITIVE_INFINITY
    }

    /** 0 = green « ça rapporte », 1 = orange « ça ralentit », 2 = red « tu te fais rattraper ». */
    fun gauge(ratio: Double): Int = if (ratio >= GAUGE_GREEN) 0 else if (ratio >= GAUGE_ORANGE) 1 else 2
}
