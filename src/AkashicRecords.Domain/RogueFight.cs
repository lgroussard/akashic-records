namespace AkashicRecords.Domain;

/// <summary>Something that happened in a <see cref="RogueFight"/> step, for the screen (numbers, flashes, sounds).</summary>
public readonly record struct FightEvent(int Kind, double Amount)
{
    public const int Hit = 0, Blocked = 1, AllyStrike = 2, ZoneOn = 3, ZoneOff = 4, EnemyDown = 5, Won = 6, Died = 7, FarmKill = 8, Revived = 9;
}

/// <summary>
/// The live fight of a <see cref="RogueRun"/> (a room, the boss, or the farm), stepped by the screen: <see cref="Tick"/>
/// with the time since the last step, <see cref="Click"/> for each click on the picture, <see cref="UseSkill"/>. Pink
/// zones come every ZoneEvery seconds (sooner with passives) for ZoneLasts; which weak point lights up is the screen's
/// choice. The farm is the same fight with no hits taken: each kill is a farm kill (gold, healing, Menace).
/// The run is updated as it goes (gold, life, enemies left); save it after each <see cref="FightEvent.EnemyDown"/>.
/// Pure; ported line for line to Kotlin (android .../ladder/RogueFight.kt).
/// </summary>
public sealed class RogueFight
{
    public RogueRun Run { get; }
    public RogueCombat Combat { get; }
    public bool Farming { get; }
    public bool ZoneOn { get; private set; }
    /// <summary>Seconds left on the current pink zone (0 when none).</summary>
    public double ZoneLeft => ZoneOn ? Math.Max(0, _zoneStart + _zoneLen - _t) : 0;
    public double HitIn => Math.Max(0, Run.HitEvery - _hitTimer);
    public bool Finished { get; private set; }

    private double _t, _hitTimer, _allyTimer, _zoneStart, _zoneLen, _autoTimer;
    private bool _zoneCaught;

    /// <summary>`combat` is kept from one fight of the floor to the next (some passives keep their stacks).</summary>
    public RogueFight(RogueRun run, RogueCombat combat, bool keepStacks)
    {
        Run = run;
        Combat = combat;
        Farming = run.Phase == RogueRun.Farm;
        var traits = Farming ? run.Traits[run.Floor] & ~(1 << RoguePassives.Nuee) : run.FightTraits;
        combat.Begin(run.Passives.ToArray(), Math.Min(run.Life, run.MaxLife), run.MaxLife, RogueMath.Click(run.ClickLv), run.CritMult,
            run.AllyBase, run.Skills, traits, keepStacks);
        var resume = run.FoeHp;
        NextEnemy();
        // A fight left half-way (the window closed): the enemy keeps the health it had.
        if (!Farming && resume > 0 && resume < Combat.EnemyMax) Combat.EnemyHp = resume;
        _zoneStart = combat.ZoneInterval(RogueMath.ZoneEvery);
        combat.DamageTimes = !Farming && run.IsBoss && run.Has(RogueLegends.BossSlayer) ? RogueLegends.BossTimes : 1;
        combat.AllyCrit = false;
        combat.PowerTimesCrit = run.Has(RogueLegends.Chirurgicale);
    }

    /// <summary>Where the auto-clickers click (0..1000): the first, and the second with Double main; with Viseur both
    /// jump onto `lit` (the lit weak point's centre) while there is one.</summary>
    public List<(int X, int Y)> AutoSpots((int X, int Y)? lit)
    {
        var spots = new List<(int X, int Y)> { (Run.AutoX, Run.AutoY) };
        if (Run.Has(RogueLegends.DoubleMain)) spots.Add((Run.Auto2X, Run.Auto2Y));
        if (Run.Has(RogueLegends.Viseur) && ZoneOn && lit is { } z) for (var i = 0; i < spots.Count; i++) spots[i] = z;
        return spots;
    }

    private void NextEnemy()
    {
        if (Farming) Combat.StartEnemy(Run.FarmEnemyHealth, 0, Run.FarmEnemyHealth);
        else Combat.StartEnemy(Run.EnemyHealthNow, Run.EnemyHitNow, Run.RefHealth, Run.Ramp);
        _hitTimer = 0;
    }

    public double EnemyHealth => Math.Max(0, Combat.EnemyHp);
    public double EnemyMax => Combat.EnemyMax;

    /// <summary>How much harder a click hits (%): the wall of the base (HomeBase.Strength).</summary>
    public int Strength { get; set; }

    /// <summary>The run's numbers changed (a purchase): the fight takes them now.</summary>
    public void Refresh()
    {
        Combat.MaxLife = Run.MaxLife;
        Combat.Life = Math.Min(Run.Life, Run.MaxLife);
        Combat.BaseClick = RogueMath.Click(Run.ClickLv) * (100 + Strength) / 100;
        Combat.CritMult = Run.CritMult;
        Combat.AllyDps = Run.AllyBase;
    }

    /// <summary>A click on the picture; `inZone` = inside the lit weak point. Returns (damage, was it a crit).</summary>
    public (double Damage, bool Crit) Click(bool inZone, List<FightEvent> events, bool auto = false)
    {
        if (Finished) return (0, false);
        var caught = inZone && ZoneOn;
        if (caught) _zoneCaught = true;
        var plain = Combat.ClickValue();
        var pending = !auto && Combat.PendingCrits > 0;
        double dealtBefore = Combat.Dealt, healedBefore = Combat.Healed, takenBefore = Combat.Taken, orderBefore = Combat.OrderDealt;
        var dealt = Combat.Click(caught, auto);
        var order = Combat.OrderDealt - orderBefore; // Ordre d'attaque: the allies' share of the click
        var crit = caught || pending || dealt > plain * 1.5;
        Run.Stat(auto ? RogueStats.AutoDmg : RogueStats.ClickDmg, dealt);
        Run.Stat(auto ? RogueStats.AutoClicks : RogueStats.Clicks, 1);
        if (crit) { Run.Stat(RogueStats.CritDmg, dealt); Run.Stat(RogueStats.Crits, 1); }
        Run.Stat(RogueStats.AllyDmg, order);
        Run.Stat(RogueStats.OtherDmg, Combat.Dealt - dealtBefore - dealt - order); // what passives added to the click
        Run.Stat(RogueStats.Healed, Combat.Healed - healedBefore);
        Run.Stat(RogueStats.Taken, Combat.Taken - takenBefore); // Épineux: a click can hurt
        Settle(events);
        return (dealt, crit);
    }

    /// <summary>The auto-clicker's clicks due after `dt` seconds (the screen then calls <see cref="Click"/> for each, in
    /// the pink zone when the auto-clicker sits in the lit weak point). At most 5 at once.</summary>
    public int AutoDue(double dt)
    {
        var rate = Run.AutoRateNow * (Combat.Time < Combat.OverdriveUntil ? RogueMath.OverdriveTimes : 1); // Emballement
        if (Finished || rate <= 0 || !(dt > 0)) return 0;
        _autoTimer += Math.Min(dt, 0.5) * rate;
        var n = (int)Math.Floor(_autoTimer);
        _autoTimer -= n;
        return Math.Min(n, 5);
    }

    public bool UseSkill(int skill, List<FightEvent> events)
    {
        if (Finished) return false;
        double dealtBefore = Combat.Dealt, healedBefore = Combat.Healed;
        var used = Combat.UseSkill(skill);
        if (used)
        {
            Run.Stat(RogueStats.Skills, 1);
            Run.Stat(RogueStats.OtherDmg, Combat.Dealt - dealtBefore);
            Run.Stat(RogueStats.Healed, Combat.Healed - healedBefore);
            Expose(events);
            Settle(events);
        }
        return used;
    }

    /// <summary>Point faible: a weak point lights at once (or the lit one stays) for at least ExposeLasts seconds.</summary>
    private void Expose(List<FightEvent> events)
    {
        if (!Combat.ExposeAsked) return;
        Combat.ExposeAsked = false;
        if (ZoneOn) { _zoneLen = Math.Max(_zoneLen, _t - _zoneStart + RogueMath.ExposeLasts); return; }
        ZoneOn = true; _zoneCaught = false; _zoneStart = _t;
        _zoneLen = Math.Max(Combat.ZoneLength(RogueMath.ZoneLasts), RogueMath.ExposeLasts);
        events.Add(new FightEvent(FightEvent.ZoneOn, _zoneLen));
    }

    /// <summary>`dt` seconds of fight: zones, the allies' strikes (each second), the enemy's hits, regeneration.</summary>
    public void Tick(double dt, List<FightEvent> events)
    {
        if (Finished || !(dt > 0)) return;
        dt = Math.Min(dt, 0.5);
        _t += dt;
        double dealtBefore = Combat.Dealt, healedBefore = Combat.Healed, ally = 0;
        Run.Stat(Farming ? RogueStats.FarmTime : RogueStats.Time, dt);
        if (!ZoneOn && _t >= _zoneStart)
        {
            ZoneOn = true; _zoneCaught = false; _zoneLen = Combat.ZoneLength(RogueMath.ZoneLasts);
            events.Add(new FightEvent(FightEvent.ZoneOn, _zoneLen));
        }
        if (ZoneOn && _t >= _zoneStart + _zoneLen)
        {
            ZoneOn = false;
            Combat.ZoneEnd(_zoneCaught);
            _zoneStart = _t + Combat.ZoneInterval(RogueMath.ZoneEvery) - _zoneLen;
            events.Add(new FightEvent(FightEvent.ZoneOff, _zoneCaught ? 1 : 0));
        }
        _allyTimer += dt;
        if (_allyTimer >= 1)
        {
            _allyTimer -= 1;
            var before = Combat.Dealt;
            Combat.AllyCrit = ZoneOn && Run.Has(RogueLegends.Elite);
            Combat.AllyTick(ZoneOn && _zoneCaught);
            ally = Combat.Dealt - before;
            Run.Stat(RogueStats.AllyDmg, ally);
            if (Combat.Dealt > before) events.Add(new FightEvent(FightEvent.AllyStrike, Combat.Dealt - before));
        }
        if (!Farming)
        {
            _hitTimer += dt;
            if (_hitTimer >= Run.HitEvery && !Combat.EnemyDown)
            {
                _hitTimer -= Run.HitEvery;
                var before = Combat.Taken;
                Combat.EnemyHit(Run.EnemyHitNow);
                var took = Combat.Taken - before;
                if (took > 0) Run.Stat(RogueStats.Taken, took);
                else Run.Stat(RogueStats.Blocked, 1);
                events.Add(took > 0 ? new FightEvent(FightEvent.Hit, took) : new FightEvent(FightEvent.Blocked, 0));
            }
        }
        Combat.Advance(dt);
        // Automate: the skills that are ready go off on their own (never Frappe puissante; Second souffle when it heals).
        if (Run.Has(RogueLegends.Automate) && !Combat.EnemyDown)
            for (var s = 0; s < RogueMath.Skills; s++)
            {
                if (s == RogueMath.SkillPowerStrike || s == RogueMath.SkillSecondWind && Combat.Life >= RogueLegends.SecondWindBelow * Combat.MaxLife) continue;
                if (Combat.UseSkill(s)) Run.Stat(RogueStats.Skills, 1);
            }
        Expose(events);
        Run.Stat(RogueStats.OtherDmg, Combat.Dealt - dealtBefore - ally);
        Run.Stat(RogueStats.Healed, Combat.Healed - healedBefore);
        Settle(events);
    }

    // Kills, death and the run's life after anything that changed the fight.
    private void Settle(List<FightEvent> events)
    {
        if (Farming) Combat.Life = Math.Max(Combat.Life, 1);
        // Phénix: the first death of the run is undone, at half life.
        if (!Farming && Combat.Life <= 0 && Run.Has(RogueLegends.Phenix) && !Run.PhenixUsed)
        {
            Run.PhenixUsed = true;
            Combat.Life = RogueLegends.PhenixLife * Combat.MaxLife;
            Run.Stat(RogueStats.Revived, 1);
            events.Add(new FightEvent(FightEvent.Revived, Combat.Life));
        }
        Run.Life = Math.Clamp(Combat.Life, 0, Run.MaxLife);
        if (!Farming) Run.FoeHp = Combat.EnemyDown || Combat.Life <= 0 ? 0 : Combat.EnemyHp;
        if (!Farming && Combat.Life <= 0)
        {
            Finished = true;
            Run.Snap(Combat.ClickValue());
            Run.Died();
            events.Add(new FightEvent(FightEvent.Died, 0));
            return;
        }
        if (!Combat.EnemyDown) return;
        if (Farming)
        {
            var gold = Run.FarmKill();
            if (Combat.LootArmed) // Butin
            {
                Combat.LootArmed = false;
                var extra = gold * (RogueMath.LootTimes - 1);
                Run.AddGold(extra);
                Run.Stat(RogueStats.Gold, extra);
                gold += extra;
            }
            Combat.Life = Math.Min(Run.Life, Run.MaxLife);
            events.Add(new FightEvent(FightEvent.FarmKill, gold));
            NextEnemy();
            return;
        }
        var each = Run.GoldEach;
        if (Run.Has(RogueLegends.Midas) && Combat.EnemyTime < RogueLegends.MidasSeconds) each *= RogueLegends.MidasTimes; // a quick kill
        var loot = Combat.LootArmed ? each * RogueMath.LootTimes : each; // Butin: this kill only (the fight-end bonus counts the plain gold)
        Combat.LootArmed = false;
        Run.AddGold(loot);
        Run.Stat(RogueStats.Gold, loot);
        Run.Stat(RogueStats.Kills, 1);
        events.Add(new FightEvent(FightEvent.EnemyDown, loot));
        if (Run.EnemyDown())
        {
            Finished = true;
            Run.AddGold(Combat.GoldBonus * each);
            Run.Stat(RogueStats.Gold, Combat.GoldBonus * each);
            Run.Life = Math.Clamp(Combat.Life, 0, Run.MaxLife);
            Run.Snap(Combat.ClickValue());
            Run.FightWon();
            events.Add(new FightEvent(FightEvent.Won, 0));
            return;
        }
        NextEnemy();
    }
}
