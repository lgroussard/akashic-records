namespace AkashicRecords.Domain;

/// <summary>
/// The roguelike clicker's arithmetic (docs/ladder-rogue/RULES.md, numbers tuned by src/AkashicRecords.Rogue.Sim, see
/// docs/ladder-rogue/SIM.md). Pure: no clock, no storage, no UI. Written to be ported line for line to Kotlin: same
/// constants, same formulas, doubles everywhere, the same order of operations. Passives, traits and the fight core are
/// in RoguePassives.cs (RoguePassives, RogueCombat).
///
/// Formulas (f = floor 1..15, p = palier 0.., M = Menace multiplier, G = farm gold multiplier, k = farm kills this run,
/// s = farm kills of the current stay on the farm):
///   M                  = MenaceStep^k                 G = FarmGoldStep^k
///   enemy health       = EnemyHealth0 * EnemyHealthStep^(f-1) * PalierHealthStep^p * PalierRamp^(p*(f-1)) * M
///   enemy hit          = EnemyHit0 * EnemyHitStep^(f-1) * PalierHitStep^p * PalierRamp^(p*(f-1)) * M          every EnemyHitEvery s
///   enemy gold         = EnemyGold0 * EnemyGoldStep^(f-1) * PalierGoldStep^p * G
///   boss               = health * BossHealthTimes, hit * BossHitTimes every BossHitEvery s, gold * BossGoldTimes
///   ally i (0..14)     cost = AllyCost0 * AllyStep^i * AllyCostGrowth^owned,  damage = AllyRate0 * AllyStep^i /s/unit
///                      tier t (= i / AllyTierSize) opens at floor 1 + AllyTierFloors * t
///   click              = ClickBase * ClickStep^level + ClickShare * allies' damage per second
///   max life           = Life0 * LifeStep^level  (a higher max life keeps the life's share: LifeAfterMaxChange)
///   crit multiplier    = CritBase + CritAdd * level
///   farm kill          gold = enemy gold * FarmGoldShare * FarmLootDecay^s, heal = FarmHeal * max life
///   boss reward heal   = BossHeal * max life;  run start: StartGold in hand, life full, skill Coup puissant
///   palier             a won run raises the next run's palier by 1 (a lost run keeps it); nothing else is carried
///   Menace gauge       = GaugeRatio; green >= GaugeGreen, orange >= GaugeOrange, red below
/// </summary>
public static class RogueMath
{
    public const int Floors = 15;
    public const int RoomsPerFloor = 2;
    public const int EnemiesPerRoom = 3;

    // ---- Player
    public const double Life0 = 1000.0;
    public const double ClickBase = 6.0;
    public const double CritBase = 7;
    /// <summary>Gold in hand when a run starts (the first tools are bought before the first enemy).</summary>
    public const double StartGold = 800;

    // ---- Crit zones (pink weak points)
    public const double ZoneEvery = 4.0;
    public const double ZoneLasts = 1.5;

    // ---- Enemies
    public const double EnemyHealth0 = 30000;
    public const double EnemyHealthStep = 1.70;
    public const double EnemyHit0 = 2.45;
    public const double EnemyHitStep = 1.6;
    public const double EnemyHitEvery = 2.5;
    public const double EnemyGold0 = 10.0;
    public const double EnemyGoldStep = 1.55;

    public const double BossHealthTimes = 3.0;
    public const double BossHitTimes = 1.0;
    public const double BossHitEvery = 3.0;
    /// <summary>A boss's hits grow by this share of its hit per second spent against it (it gets angry: a slow fight hurts more).</summary>
    public const double BossRampPerSecond = 0.015;
    /// <summary>Same for a room enemy (its clock starts when it shows up).</summary>
    public const double EnemyRampPerSecond = 0.01;
    public const double BossGoldTimes = 10.0;
    /// <summary>Share of max life given back after a boss.</summary>
    public const double BossHeal = 0.20;

    // ---- Paliers (difficulty levels carried between runs)
    public const int PalierMax = 10;
    public const double PalierHealthStep = 1.04;   // x per palier on every floor...
    public const double PalierHitStep = 1.04;
    public const double PalierRamp = 1.021;        // ...and x per palier per floor climbed (palier 5, floor 15: x2.3)
    public const double PalierGoldStep = 1.06;

    // ---- Farm and Menace
    /// <summary>Share of max life given back per farm kill.</summary>
    public const double FarmHeal = 0.10;
    public const double MenaceStep = 1.008;
    public const double FarmGoldStep = 1.002;
    /// <summary>The first farm kill of a stay gives this share of a room enemy's gold...</summary>
    public const double FarmGoldShare = 6.0;
    /// <summary>...and each next kill of the same stay this much of the one before (the loot dries up).</summary>
    public const double FarmLootDecay = 0.95;
    /// <summary>Most seconds of farm counted while away.</summary>
    public const double OfflineCap = 24 * 3600.0;
    public const double GaugeGreen = 1.0;
    public const double GaugeOrange = 0.5;
    /// <summary>The gauge weighs a kill's gold against the gold earned so far plus the gold of the next GaugeHorizon floors.</summary>
    public const int GaugeHorizon = 5;

    // ---- Allies
    public const int AllyTierSize = 5;
    public const int AllyTiers = 3;
    public const int AllyTierFloors = 5;
    public const double AllyCost0 = 15.0;
    public const double AllyStep = 2.0;
    public const double AllyCostGrowth = 1.15;
    public const double AllyRate0 = 1.4;

    // ---- Shop upgrades
    public const double ClickShare = 1.2;
    public const double ClickStep = 1.25;
    public const double ClickCost0 = 15.0;
    public const double ClickCostStep = 1.45;
    public const double LifeStep = 1.2;
    public const double LifeCost0 = 30.0;
    public const double LifeCostStep = 1.5;
    public const double CritAdd = 1.0;
    public const double CritCost0 = 100.0;
    public const double CritCostStep = 2.5;

    // ---- Skills (boss rewards; the run starts with Coup puissant). A level shortens the cooldown:
    //      cooldown / (1 + SkillLevelSpeed * (level - 1)).
    //      A run holds at most MaxSkills of them: once full, a boss only offers levels of the ones held.
    public const int Skills = 9, MaxSkills = 4;
    public const int SkillPowerStrike = 0, SkillShield = 1, SkillSecondWind = 2, SkillFrenzy = 3,
        SkillOverdrive = 4, SkillExpose = 5, SkillCounter = 6, SkillLoot = 7, SkillCommand = 8;
    /// <summary>Emballement: the auto-clickers click this many times faster for a while.</summary>
    public const double OverdriveTimes = 2.0, OverdriveLasts = 8.0, OverdriveCooldown = 30.0;
    /// <summary>Point faible: a weak point lights at once and stays lit at least this long.</summary>
    public const double ExposeLasts = 4.0, ExposeCooldown = 20.0;
    /// <summary>Contre-coup (no button): after CounterHits enemy hits, the player's next click deals ×(CounterTimes +
    /// CounterPerLevel per level above 1).</summary>
    public const int CounterHits = 3;
    public const double CounterTimes = 3.0, CounterPerLevel = 1.0;
    /// <summary>Butin: the next kill gives this many times its gold.</summary>
    public const double LootTimes = 3.0, LootCooldown = 20.0;
    /// <summary>Ordre d'attaque: for a while, every click (own or auto) also makes the allies strike this share of
    /// their damage per second.</summary>
    public const double CommandShare = 0.1, CommandLasts = 10.0, CommandCooldown = 30.0;
    public const double SkillLevelSpeed = 0.25;
    public const double PowerStrikeTimes = 20.0;
    public const double PowerStrikeCooldown = 15.0;
    public const int ShieldHits = 3;
    public const double ShieldCooldown = 25.0;
    public const double SecondWindHeal = 0.08;
    public const double SecondWindCooldown = 300.0;
    public const double FrenzyTimes = 3.0;
    public const double FrenzyLasts = 5.0;
    public const double FrenzyCooldown = 30.0;

    // ---------------------------------------------------------------- enemies

    public static double Menace(int farmKills) => Math.Pow(MenaceStep, farmKills);
    public static double FarmGold(int farmKills) => Math.Pow(FarmGoldStep, farmKills);

    public static double EnemyHealth(int floor, double menace, int palier = 0) =>
        EnemyHealth0 * Math.Pow(EnemyHealthStep, floor - 1) * Math.Pow(PalierHealthStep, palier) * Math.Pow(PalierRamp, palier * (floor - 1)) * menace;
    public static double EnemyHit(int floor, double menace, int palier = 0) =>
        EnemyHit0 * Math.Pow(EnemyHitStep, floor - 1) * Math.Pow(PalierHitStep, palier) * Math.Pow(PalierRamp, palier * (floor - 1)) * menace;
    public static double EnemyGold(int floor, double farmGold, int palier = 0) =>
        EnemyGold0 * Math.Pow(EnemyGoldStep, floor - 1) * Math.Pow(PalierGoldStep, palier) * farmGold;
    public static double BossHealth(int floor, double menace, int palier = 0) => EnemyHealth(floor, menace, palier) * BossHealthTimes;
    public static double BossHit(int floor, double menace, int palier = 0) => EnemyHit(floor, menace, palier) * BossHitTimes;
    public static double BossGold(int floor, double farmGold, int palier = 0) => EnemyGold(floor, farmGold, palier) * BossGoldTimes;

    public static double FarmHealAmount(double maxLife) => FarmHeal * maxLife;
    /// <summary>Gold of farm kill number `stayKill` (0 = first) of the current stay.</summary>
    public static double FarmKillGold(int floor, double farmGold, int stayKill = 0, int palier = 0) =>
        EnemyGold(floor, farmGold, palier) * FarmGoldShare * Math.Pow(FarmLootDecay, stayKill);
    public static double BossHealAmount(double maxLife) => BossHeal * maxLife;

    /// <summary>Next run's palier: +1 after a win (up to PalierMax), unchanged after a loss.</summary>
    public static int NextPalier(int palier, bool won) => won ? Math.Min(PalierMax, palier + 1) : palier;

    // ---------------------------------------------------------------- allies

    public static int AllyCount => AllyTierSize * AllyTiers;

    /// <summary>Floor at which ally tier `tier` (0, 1, 2) opens.</summary>
    public static int TierOpensAt(int tier) => 1 + AllyTierFloors * tier;

    /// <summary>Allies that can be bought on `floor` (a multiple of AllyTierSize).</summary>
    public static int AlliesOpen(int floor)
    {
        var n = 0;
        for (var t = 0; t < AllyTiers; t++) if (floor >= TierOpensAt(t)) n += AllyTierSize;
        return n;
    }

    public static double AllyCost(int index, int owned) => AllyCost0 * Math.Pow(AllyStep, index) * Math.Pow(AllyCostGrowth, owned);
    public static double AllyRate(int index) => AllyRate0 * Math.Pow(AllyStep, index);

    /// <summary>Copies of one ally at which that ally hits twice as hard (each one doubles again).</summary>
    public static readonly int[] AllyMilestones = [10, 25, 50, 100];

    /// <summary>×2 per milestone reached by `owned` copies of an ally.</summary>
    public static double AllyMilestoneMult(int owned)
    {
        var m = 1.0;
        foreach (var at in AllyMilestones) if (owned >= at) m *= 2;
        return m;
    }

    /// <summary>The next milestone of `owned` copies (0 when all are reached).</summary>
    public static int NextAllyMilestone(int owned)
    {
        foreach (var at in AllyMilestones) if (owned < at) return at;
        return 0;
    }

    // ---- the auto-clicker: bought in the shop, placed on the picture; each level clicks faster. Its clicks are
    //      ordinary clicks (allies' share, passives, the pink zone's crit when it sits in the lit weak point).
    public const double AutoCost0 = 150.0;
    public const double AutoCostStep = 1.9;
    public const double AutoRateMax = 10.0;

    /// <summary>Clicks a second at `level` (0 = not bought): 1, 1.5, 2… up to AutoRateMax.</summary>
    public static double AutoRate(int level) => AutoRate(level, AutoRateMax);
    /// <summary>The same with another cap (Surcharge's).</summary>
    public static double AutoRate(int level, double max) => level <= 0 ? 0 : Math.Min(max, 0.5 + 0.5 * level);
    public static double AutoCost(int level) => AutoCost0 * Math.Pow(AutoCostStep, level);

    // ---------------------------------------------------------------- upgrades

    public static double Click(int level) => ClickBase * Math.Pow(ClickStep, level);
    /// <summary>What one click deals before passives: the bought click plus a share of the allies' damage per second.</summary>
    public static double ClickDamage(int level, double allyDps) => Click(level) + ClickShare * allyDps;
    public static double ClickCost(int level) => ClickCost0 * Math.Pow(ClickCostStep, level);
    public static double MaxLife(int level) => Life0 * Math.Pow(LifeStep, level);
    /// <summary>Life after max life changes from `oldMax` to `newMax`: the same share (an upgrade is not a full heal).</summary>
    public static double LifeAfterMaxChange(double life, double oldMax, double newMax) => oldMax > 0 ? life / oldMax * newMax : newMax;
    public static double LifeCost(int level) => LifeCost0 * Math.Pow(LifeCostStep, level);
    public static double CritMultiplier(int level) => CritBase + CritAdd * level;
    public static double CritCost(int level) => CritCost0 * Math.Pow(CritCostStep, level);

    // ---------------------------------------------------------------- skills

    public static double SkillCooldown(double baseCooldown, int level) =>
        baseCooldown / (1.0 + SkillLevelSpeed * Math.Max(0, level - 1));

    /// <summary>A skill's cooldown at level 1 (Contre-coup has none: enemy hits charge it).</summary>
    public static double SkillBaseCooldown(int s) => s switch
    {
        SkillPowerStrike => PowerStrikeCooldown, SkillShield => ShieldCooldown, SkillSecondWind => SecondWindCooldown,
        SkillFrenzy => FrenzyCooldown, SkillOverdrive => OverdriveCooldown, SkillExpose => ExposeCooldown,
        SkillLoot => LootCooldown, SkillCommand => CommandCooldown, _ => 0.0,
    };

    /// <summary>Contre-coup's multiplier at `level`.</summary>
    public static double CounterAt(int level) => CounterTimes + CounterPerLevel * Math.Max(0, level - 1);

    // ---------------------------------------------------------------- Menace gauge

    /// <summary>
    /// The Menace gauge: what one more farm kill on `floor` brings against what it costs, as relative changes (logs).
    ///   brings = ln(1 + healed / life)                          the life it gives back (0 once life is full)
    ///          + ln(1 + kill gold / (earned + next floor's gold)) its gold, against what you have and will soon have;
    ///                                                            it shrinks kill after kill (FarmLootDecay)
    ///   costs  = 2 ln(MenaceStep) - ln(FarmGoldStep)             every enemy left: health and hit * MenaceStep
    /// `earned` = gold earned this run so far, `stayKills` = farm kills since this stay began.
    /// </summary>
    public static double GaugeRatio(int floor, int farmKills, int stayKills, double life, double maxLife, double earned, int palier = 0)
    {
        var g = FarmGold(farmKills);
        var healed = Math.Min(FarmHealAmount(maxLife), Math.Max(0.0, maxLife - life));
        var heal = life > 0 ? Math.Log(1.0 + healed / life) : 1.0;
        var ahead = 0.0;
        for (var j = floor + 1; j <= floor + GaugeHorizon; j++) // past floor 15 too: gold keeps its weight up to the end
            ahead += (RoomsPerFloor * EnemiesPerRoom + BossGoldTimes) * EnemyGold(j, g, palier);
        var buy = Math.Log(1.0 + FarmKillGold(floor, g, stayKills, palier) / Math.Max(1.0, earned + ahead));
        var cost = 2.0 * Math.Log(MenaceStep) - Math.Log(FarmGoldStep);
        return cost > 0 ? (heal + buy) / cost : double.PositiveInfinity;
    }

    /// <summary>0 = green « ça rapporte », 1 = orange « ça ralentit », 2 = red « tu te fais rattraper ».</summary>
    public static int Gauge(double ratio) => ratio >= GaugeGreen ? 0 : ratio >= GaugeOrange ? 1 : 2;
}
