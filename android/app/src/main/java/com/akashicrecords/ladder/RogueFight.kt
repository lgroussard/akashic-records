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

    /** The run's numbers changed (a purchase): the fight takes them now. */
    fun refresh() {
        combat.maxLife = run.maxLife
        combat.life = min(run.life, run.maxLife)
        combat.baseClick = RogueMath.click(run.clickLv)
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
        val dealt = combat.click(caughtNow, auto)
        settle(events)
        return dealt to (caughtNow || pending || dealt > plain * 1.5)
    }

    /** The auto-clicker's clicks due after [dt] seconds (as on the PC, AutoDue); at most 5 at once. */
    fun autoDue(dt: Double): Int {
        val rate = RogueMath.autoRate(run.autoLv)
        if (finished || rate <= 0 || !(dt > 0)) return 0
        autoTimer += kotlin.math.min(dt, 0.5) * rate
        val n = kotlin.math.floor(autoTimer).toInt()
        autoTimer -= n
        return kotlin.math.min(n, 5)
    }

    fun useSkill(skill: Int, events: MutableList<FightEvent>): Boolean {
        if (finished) return false
        val used = combat.useSkill(skill)
        if (used) settle(events)
        return used
    }

    /** [dtIn] seconds of fight: zones, the allies' strikes (each second), the enemy's hits, regeneration. */
    fun tick(dtIn: Double, events: MutableList<FightEvent>) {
        if (finished || !(dtIn > 0)) return
        val dt = min(dtIn, 0.5)
        t += dt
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
            combat.allyTick(zoneOn && zoneCaught)
            if (combat.dealt > before) events.add(FightEvent(FightEvent.ALLY_STRIKE, combat.dealt - before))
        }
        if (!farming) {
            hitTimer += dt
            if (hitTimer >= run.hitEvery && !combat.enemyDown) {
                hitTimer -= run.hitEvery
                val before = combat.taken
                combat.enemyHit(run.enemyHitNow)
                val took = combat.taken - before
                events.add(if (took > 0) FightEvent(FightEvent.HIT, took) else FightEvent(FightEvent.BLOCKED, 0.0))
            }
        }
        combat.advance(dt)
        settle(events)
    }

    // Kills, death and the run's life after anything that changed the fight.
    private fun settle(events: MutableList<FightEvent>) {
        if (farming) combat.life = max(combat.life, 1.0)
        run.life = combat.life.coerceIn(0.0, run.maxLife)
        if (!farming) run.foeHp = if (combat.enemyDown || combat.life <= 0) 0.0 else combat.enemyHp
        if (!farming && combat.life <= 0) {
            finished = true
            run.died()
            events.add(FightEvent(FightEvent.DIED, 0.0))
            return
        }
        if (!combat.enemyDown) return
        if (farming) {
            val gold = run.farmKill()
            combat.life = min(run.life, run.maxLife)
            events.add(FightEvent(FightEvent.FARM_KILL, gold))
            nextEnemy()
            return
        }
        val each = run.goldEach
        run.addGold(each)
        events.add(FightEvent(FightEvent.ENEMY_DOWN, each))
        if (run.enemyDown()) {
            finished = true
            run.addGold(combat.goldBonus * each)
            run.life = combat.life.coerceIn(0.0, run.maxLife)
            run.fightWon()
            events.add(FightEvent(FightEvent.WON, 0.0))
            return
        }
        nextEnemy()
    }
}
