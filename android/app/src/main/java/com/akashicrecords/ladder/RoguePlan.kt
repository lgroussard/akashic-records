package com.akashicrecords.ladder

import kotlin.math.max
import kotlin.math.min

/**
 * What the AI makes next for a run, in order (the PC's LadderWorker and the phone's LadderJobs follow the same plan):
 * the desktop's RoguePlan.cs line for line. A fight starts only once its pictures and zones are there ([fightReady]).
 */
object RoguePlan {
    const val NONE = 0
    const val ENEMY = 1
    const val STAGE = 2
    const val ZONES = 3
    const val ICON = 4

    data class Work(val kind: Int, val floor: Int = 0, val index: Int = 0, val stage: Int = 0)

    /** A picture of the run as the plan sees it: its stage and whether its zones are found. */
    data class Shot(val stage: Int, val hasZones: Boolean)

    /** Ally tiers the game should have by now: the open ones and the next floor's. */
    fun tiersWanted(run: RogueRun): Int {
        val floor = min(RogueMath.FLOORS, run.floor + 1)
        var n = 0
        for (t in 0 until RogueMath.ALLY_TIERS) if (floor >= RogueMath.tierOpensAt(t)) n++
        return max(1, n)
    }

    /** The next piece of work; [shots] = this run's pictures. */
    fun next(run: RogueRun, shots: List<Shot>, iconMissing: Boolean): Work {
        if (run.over) return if (iconMissing) Work(ICON) else Work(NONE)
        fun has(stage: Int): Boolean { for (s in shots) if (s.stage == stage) return true; return false }
        fun zoned(stage: Int): Boolean { for (s in shots) if (s.stage == stage && s.hasZones) return true; return false }
        // The boss shows the picture unlocked on the floor before (as on the PC): kept, or made again when deleted.
        if (run.floor > 1) {
            if (!has(run.floor - 1)) return Work(STAGE, run.floor - 1)
            if (!zoned(run.floor - 1)) return Work(ZONES, 0, 0, run.floor - 1)
        }
        for (f in run.floor..RogueMath.FLOORS) { // every floor left: the run is made ahead of the play
            for (e in 0 until 2) {
                val stage = LadderPrompts.enemyStage(f, e)
                if (!has(stage)) return Work(ENEMY, f, e)
                if (!zoned(stage)) return Work(ZONES, f, e, stage)
            }
            if (!has(f)) return Work(STAGE, f)
            if (!zoned(f)) return Work(ZONES, f, 0, f)
            if (f == run.floor && iconMissing) return Work(ICON)
        }
        return if (iconMissing) Work(ICON) else Work(NONE)
    }

    /** The picture a fight shows: for the boss, the version unlocked on the floor before (as on the PC), else enemy 0 or 1. */
    fun fightStage(run: RogueRun): Int = if (run.isBoss) maxOf(1, run.floor - 1) else LadderPrompts.enemyStage(run.floor, run.room)

    /** The boss of floor 1 has no earlier version: its own picture, darkened until it is beaten (as on the PC). */
    fun bossHidden(run: RogueRun): Boolean = run.isBoss && run.floor == 1

    /** The picture revealed when the boss of the floor is beaten (the new version). */
    fun revealStage(run: RogueRun): Int = run.floor

    /** The farm shows the floor's enemies, in turn. */
    fun farmStage(run: RogueRun, kill: Int): Int = LadderPrompts.enemyStage(run.floor, kill % 2)

    /** A fight can start: its picture and its weak points are there (and, at the very start, the allies). */
    fun fightReady(run: RogueRun, shots: List<Shot>, toolsNamed: Int): Boolean {
        if (toolsNamed < RogueMath.ALLY_TIER_SIZE) return false
        val stage = if (run.phase == RogueRun.FARM) farmStage(run, 0) else fightStage(run)
        var ready = shots.any { it.stage == stage && it.hasZones }
        // The boss waits for the picture it will reveal too (as on the PC).
        if (ready && run.isBoss && run.phase == RogueRun.FIGHT) ready = shots.any { it.stage == revealStage(run) }
        return ready
    }
}
