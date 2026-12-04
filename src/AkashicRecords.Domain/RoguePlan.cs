namespace AkashicRecords.Domain;

/// <summary>
/// What the AI makes next for a run, in order (the PC's LadderWorker and the phone's LadderJobs follow the same plan):
/// the current floor first, its two enemies (and their weak points), then its stage picture (and its weak points),
/// then the allies' icons, then every next floor up to the 15th the same way. A fight starts only once its pictures and zones are there
/// (<see cref="FightReady"/>), so pictures always come before the play reaches them. Pure; ported to Kotlin.
/// </summary>
public static class RoguePlan
{
    public const int None = 0, Enemy = 1, Stage = 2, Zones = 3, Icon = 4;

    public readonly record struct Work(int Kind, int Floor = 0, int Index = 0, int Stage = 0);

    /// <summary>Ally tiers the game should have by now: the open ones and the next floor's.</summary>
    public static int TiersWanted(RogueRun run)
    {
        var floor = Math.Min(RogueMath.Floors, run.Floor + 1);
        var n = 0;
        for (var t = 0; t < RogueMath.AllyTiers; t++) if (floor >= RogueMath.TierOpensAt(t)) n++;
        return Math.Max(1, n);
    }

    /// <summary>The next piece of work; `shots` = this run's pictures (LadderShot.Stage, whether its zones are found).</summary>
    public static Work Next(RogueRun run, IReadOnlyList<(int Stage, bool HasZones)> shots, bool iconMissing)
    {
        if (run.Over) return iconMissing ? new Work(Icon) : new Work(None);
        bool Has(int stage) { foreach (var s in shots) if (s.Stage == stage) return true; return false; }
        bool Zoned(int stage) { foreach (var s in shots) if (s.Stage == stage && s.HasZones) return true; return false; }
        // The boss shows the picture unlocked on the floor before: kept, or made again when it was deleted.
        if (run.Floor > 1)
        {
            if (!Has(run.Floor - 1)) return new Work(Stage, run.Floor - 1);
            if (!Zoned(run.Floor - 1)) return new Work(Zones, 0, 0, run.Floor - 1);
        }
        for (var f = run.Floor; f <= RogueMath.Floors; f++) // every floor left: the run is made ahead of the play
        {
            for (var e = 0; e < 2; e++)
            {
                var stage = LadderPrompts.EnemyStage(f, e);
                if (!Has(stage)) return new Work(Enemy, f, e);
                if (!Zoned(stage)) return new Work(Zones, f, e, stage);
            }
            if (!Has(f)) return new Work(Stage, f);
            if (!Zoned(f)) return new Work(Zones, f, 0, f);
            if (f == run.Floor && iconMissing) return new Work(Icon);
        }
        return iconMissing ? new Work(Icon) : new Work(None);
    }

    /// <summary>
    /// The picture a fight shows: for the boss, the version unlocked on the floor before (floor 1: its own picture, shown
    /// as a dark silhouette, <see cref="BossHidden"/>); the floor's new picture is revealed once the boss is beaten
    /// (<see cref="RevealStage"/>). Rooms: enemy 0 (room 1) or 1 (room 2).
    /// </summary>
    public static int FightStage(RogueRun run) => run.IsBoss ? Math.Max(1, run.Floor - 1) : LadderPrompts.EnemyStage(run.Floor, run.Room);

    /// <summary>The boss of floor 1 has no earlier version: its own picture, darkened until it is beaten.</summary>
    public static bool BossHidden(RogueRun run) => run.IsBoss && run.Floor == 1;

    /// <summary>The picture revealed when the boss of the floor is beaten (the new version).</summary>
    public static int RevealStage(RogueRun run) => run.Floor;

    /// <summary>The farm shows the floor's enemies, in turn.</summary>
    public static int FarmStage(RogueRun run, int kill) => LadderPrompts.EnemyStage(run.Floor, kill % 2);

    /// <summary>A fight can start: its picture and its weak points are there (and, at the very start, the allies).</summary>
    public static bool FightReady(RogueRun run, IReadOnlyList<(int Stage, bool HasZones)> shots, int toolsNamed)
    {
        if (toolsNamed < RogueMath.AllyTierSize) return false;
        var stage = run.Phase == RogueRun.Farm ? FarmStage(run, 0) : FightStage(run);
        var ready = false;
        foreach (var s in shots) if (s.Stage == stage && s.HasZones) ready = true;
        // The boss waits for the picture it will reveal too.
        if (ready && run.IsBoss && run.Phase == RogueRun.Fight)
        {
            ready = false;
            foreach (var s in shots) if (s.Stage == RevealStage(run)) ready = true;
        }
        return ready;
    }
}
