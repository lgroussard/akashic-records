package com.akashicrecords.ladder

import kotlin.math.max
import kotlin.math.min

/** Something that happened in a [RogueFight] step, for the screen (numbers, flashes). */
data class FightEvent(val kind: Int, val amount: Double) {
    companion object {
        const val HIT = 0
        const val BLOCKED = 1
        const val ALLY_STRIKE = 2
        const val ZONE_ON = 3
        const val ZONE_OFF = 4
        const val ENEMY_DOWN = 5
        const val WON = 6
        const val DIED = 7
        const val FARM_KILL = 8
        const val REVIVED = 9
    }
}

/**
 * The live fight of a [RogueRun] (a room, the boss, or the farm), stepped by the screen: [tick] with the time since the
 * last step, [click] for each tap on the picture, [useSkill]. The desktop's RogueFight.cs line for line. Pink zones come
 * every ZoneEvery seconds (sooner with passives) for ZoneLasts; which weak point lights up is the screen's choice. The
 * farm is the same fight with no hits taken. The run is updated as it goes; save it after each ENEMY_DOWN.
 */
class RogueFight(val run: RogueRun, val combat: RogueCombat, keepStacks: Boolean) {
    val farming: Boolean = run.phase == RogueRun.FARM
    var zoneOn = false
        private set
    /** Seconds left on the current pink zone (0 when none). */
    val zoneLeft: Double get() = if (zoneOn) max(0.0, zoneStart + zoneLen - t) else 0.0
    val hitIn: Double get() = max(0.0, run.hitEvery - hitTimer)
    var finished = false
        private set

    private var t = 0.0
    private var hitTimer = 0.0
    private var allyTimer = 0.0
    private var zoneStart = 0.0
    private var zoneLen = 0.0
    private var zoneCaught = false
    private var autoTimer = 0.0

    init {
        val traits = if (farming) run.traits[run.floor] and (1 shl RoguePassives.NUEE).inv() else run.fightTraits
        combat.begin(
            run.passives.toIntArray(), min(run.life, run.maxLife), run.maxLife, RogueMath.click(run.clickLv), run.critMult,
            run.allyBase, run.skills, traits, keepStacks,
        )
        val resume = run.foeHp
        nextEnemy()
        // A fight left half-way (the window closed): the enemy keeps the health it had.
        if (!farming && resume > 0 && resume < combat.enemyMax) combat.enemyHp = resume
        zoneStart = combat.zoneInterval(RogueMath.ZONE_EVERY)
        combat.damageTimes = if (!farming && run.isBoss && run.has(RogueLegends.BOSS_SLAYER)) RogueLegends.BOSS_TIMES else 1.0
        combat.allyCrit = false
        combat.powerTimesCrit = run.has(RogueLegends.CHIRURGICALE)
    }

    /** Where the auto-clickers click (0..1000), as on the PC (AutoSpots): the first, the second with Double main; with
     *  Viseur both jump onto [lit] (the lit weak point's centre) while there is one. */
    fun autoSpots(lit: Pair<Int, Int>?): List<Pair<Int, Int>> {
        val spots = mutableListOf(run.autoX to run.autoY)
        if (run.has(RogueLegends.DOUBLE_MAIN)) spots.add(run.auto2X to run.auto2Y)
        if (run.has(RogueLegends.VISEUR) && zoneOn && lit != null) for (i in spots.indices) spots[i] = lit
        return spots
    }

    private fun nextEnemy() {
        if (farming) combat.startEnemy(run.farmEnemyHealth, 0.0, run.farmEnemyHealth)
        else combat.startEnemy(run.enemyHealthNow, run.enemyHitNow, run.refHealth, run.ramp)
        hitTimer = 0.0
    }

    val enemyHealth: Double get() = max(0.0, combat.enemyHp)
    val enemyMax: Double get() = combat.enemyMax
    /** Whether the current pink zone was caught (a tap inside it). */
    val caught: Boolean get() = zoneOn && zoneCaught

    /** How much harder a click hits (%): the wall of the base (HomeBase.STRENGTH). */
    var strength = 0

    /** The run's numbers changed (a purchase): the fight takes them now. */
    fun refresh() {
        combat.maxLife = run.maxLife
        combat.life = min(run.life, run.maxLife)
        combat.baseClick = RogueMath.click(run.clickLv) * (100 + strength) / 100
        combat.critMult = run.critMult
        combat.allyDps = run.allyBase
    }

    /** A tap on the picture; [inZone] = inside the lit weak point. Returns (damage, was it a crit). */
    fun click(inZone: Boolean, events: MutableList<FightEvent>, auto: Boolean = false): Pair<Double, Boolean> {
        if (finished) return 0.0 to false
        val caughtNow = inZone && zoneOn
        if (caughtNow) zoneCaught = true
        val plain = combat.clickValue()
        val pending = !auto && combat.pendingCrits > 0
        val dealtBefore = combat.dealt
        val healedBefore = combat.healed
        val takenBefore = combat.taken
        val orderBefore = combat.orderDealt
        val dealt = combat.click(caughtNow, auto)
        val order = combat.orderDealt - orderBefore // Ordre d'attaque: the allies' share of the click
        val crit = caughtNow || pending || dealt > plain * 1.5
        run.stat(if (auto) RogueStats.AUTO_DMG else RogueStats.CLICK_DMG, dealt)
        run.stat(if (auto) RogueStats.AUTO_CLICKS else RogueStats.CLICKS, 1.0)
        if (crit) { run.stat(RogueStats.CRIT_DMG, dealt); run.stat(RogueStats.CRITS, 1.0) }
        run.stat(RogueStats.ALLY_DMG, order)
        run.stat(RogueStats.OTHER_DMG, combat.dealt - dealtBefore - dealt - order) // what passives added to the click
        run.stat(RogueStats.HEALED, combat.healed - healedBefore)
        run.stat(RogueStats.TAKEN, combat.taken - takenBefore) // Épineux: a click can hurt
        settle(events)
        return dealt to crit
    }

    /** The auto-clicker's clicks due after [dt] seconds (as on the PC, AutoDue); at most 5 at once. */
    fun autoDue(dt: Double): Int {
        val rate = run.autoRateNow * (if (combat.time < combat.overdriveUntil) RogueMath.OVERDRIVE_TIMES else 1.0) // Emballement
        if (finished || rate <= 0 || !(dt > 0)) return 0
        autoTimer += kotlin.math.min(dt, 0.5) * rate
        val n = kotlin.math.floor(autoTimer).toInt()
        autoTimer -= n
        return kotlin.math.min(n, 5)
    }

    fun useSkill(skill: Int, events: MutableList<FightEvent>): Boolean {
        if (finished) return false
        val dealtBefore = combat.dealt
        val healedBefore = combat.healed
        val used = combat.useSkill(skill)
        if (used) {
            run.stat(RogueStats.SKILLS, 1.0)
            run.stat(RogueStats.OTHER_DMG, combat.dealt - dealtBefore)
            run.stat(RogueStats.HEALED, combat.healed - healedBefore)
            expose(events)
            settle(events)
        }
        return used
    }

    /** Point faible: a weak point lights at once (or the lit one stays) for at least EXPOSE_LASTS seconds. */
    private fun expose(events: MutableList<FightEvent>) {
        if (!combat.exposeAsked) return
        combat.exposeAsked = false
        if (zoneOn) { zoneLen = max(zoneLen, t - zoneStart + RogueMath.EXPOSE_LASTS); return }
        zoneOn = true; zoneCaught = false; zoneStart = t
        zoneLen = max(combat.zoneLength(RogueMath.ZONE_LASTS), RogueMath.EXPOSE_LASTS)
        events.add(FightEvent(FightEvent.ZONE_ON, zoneLen))
    }

    /** [dtIn] seconds of fight: zones, the allies' strikes (each second), the enemy's hits, regeneration. */
    fun tick(dtIn: Double, events: MutableList<FightEvent>) {
        if (finished || !(dtIn > 0)) return
        val dt = min(dtIn, 0.5)
        t += dt
        val dealtBefore = combat.dealt
        val healedBefore = combat.healed
        var ally = 0.0
        run.stat(if (farming) RogueStats.FARM_TIME else RogueStats.TIME, dt)
        if (!zoneOn && t >= zoneStart) {
            zoneOn = true; zoneCaught = false; zoneLen = combat.zoneLength(RogueMath.ZONE_LASTS)
            events.add(FightEvent(FightEvent.ZONE_ON, zoneLen))
        }
        if (zoneOn && t >= zoneStart + zoneLen) {
            zoneOn = false
            combat.zoneEnd(zoneCaught)
            zoneStart = t + combat.zoneInterval(RogueMath.ZONE_EVERY) - zoneLen
            events.add(FightEvent(FightEvent.ZONE_OFF, if (zoneCaught) 1.0 else 0.0))
        }
        allyTimer += dt
        if (allyTimer >= 1) {
            allyTimer -= 1
            val before = combat.dealt
            combat.allyCrit = zoneOn && run.has(RogueLegends.ELITE)
            combat.allyTick(zoneOn && zoneCaught)
            ally = combat.dealt - before
            run.stat(RogueStats.ALLY_DMG, ally)
            if (combat.dealt > before) events.add(FightEvent(FightEvent.ALLY_STRIKE, combat.dealt - before))
        }
        if (!farming) {
            hitTimer += dt
            if (hitTimer >= run.hitEvery && !combat.enemyDown) {
                hitTimer -= run.hitEvery
                val before = combat.taken
                combat.enemyHit(run.enemyHitNow)
                val took = combat.taken - before
                if (took > 0) run.stat(RogueStats.TAKEN, took)
                else run.stat(RogueStats.BLOCKED, 1.0)
                events.add(if (took > 0) FightEvent(FightEvent.HIT, took) else FightEvent(FightEvent.BLOCKED, 0.0))
            }
        }
        combat.advance(dt)
        // Automate: the skills that are ready go off on their own (never Frappe puissante; Second souffle when it heals).
        if (run.has(RogueLegends.AUTOMATE) && !combat.enemyDown)
            for (s in 0 until RogueMath.SKILLS) {
                if (s == RogueMath.SKILL_POWER_STRIKE || s == RogueMath.SKILL_SECOND_WIND && combat.life >= RogueLegends.SECOND_WIND_BELOW * combat.maxLife) continue
                if (combat.useSkill(s)) run.stat(RogueStats.SKILLS, 1.0)
            }
        expose(events)
        run.stat(RogueStats.OTHER_DMG, combat.dealt - dealtBefore - ally)
        run.stat(RogueStats.HEALED, combat.healed - healedBefore)
        settle(events)
    }

    // Kills, death and the run's life after anything that changed the fight.
    private fun settle(events: MutableList<FightEvent>) {
        if (farming) combat.life = max(combat.life, 1.0)
        // Phénix: the first death of the run is undone, at half life.
        if (!farming && combat.life <= 0 && run.has(RogueLegends.PHENIX) && !run.phenixUsed) {
            run.phenixUsed = true
            combat.life = RogueLegends.PHENIX_LIFE * combat.maxLife
            run.stat(RogueStats.REVIVED, 1.0)
            events.add(FightEvent(FightEvent.REVIVED, combat.life))
        }
        run.life = combat.life.coerceIn(0.0, run.maxLife)
        if (!farming) run.foeHp = if (combat.enemyDown || combat.life <= 0) 0.0 else combat.enemyHp
        if (!farming && combat.life <= 0) {
            finished = true
            run.snap(combat.clickValue())
            run.died()
            events.add(FightEvent(FightEvent.DIED, 0.0))
            return
        }
        if (!combat.enemyDown) return
        if (farming) {
            var gold = run.farmKill()
            if (combat.lootArmed) { // Butin
                combat.lootArmed = false
                val extra = gold * (RogueMath.LOOT_TIMES - 1)
                run.addGold(extra)
                run.stat(RogueStats.GOLD, extra)
                gold += extra
            }
            combat.life = min(run.life, run.maxLife)
            events.add(FightEvent(FightEvent.FARM_KILL, gold))
            nextEnemy()
            return
        }
        var each = run.goldEach
        if (run.has(RogueLegends.MIDAS) && combat.enemyTime < RogueLegends.MIDAS_SECONDS) each *= RogueLegends.MIDAS_TIMES // a quick kill
        val loot = if (combat.lootArmed) each * RogueMath.LOOT_TIMES else each // Butin: this kill only (the fight-end bonus counts the plain gold)
        combat.lootArmed = false
        run.addGold(loot)
        run.stat(RogueStats.GOLD, loot)
        run.stat(RogueStats.KILLS, 1.0)
        events.add(FightEvent(FightEvent.ENEMY_DOWN, loot))
        if (run.enemyDown()) {
            finished = true
            run.addGold(combat.goldBonus * each)
            run.stat(RogueStats.GOLD, combat.goldBonus * each)
            run.life = combat.life.coerceIn(0.0, run.maxLife)
            run.snap(combat.clickValue())
            run.fightWon()
            events.add(FightEvent(FightEvent.WON, 0.0))
            return
        }
        nextEnemy()
    }
}
