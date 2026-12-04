using System.Globalization;

namespace AkashicRecords.Domain;

/// <summary>
/// A run of the roguelike (docs/ladder-rogue/RULES.md), at one instant: everything the game keeps between two moments
/// of play, stored as JSON in LadderGame.State (v 2). Pure (no clock, no storage, no UI); ported line for line to
/// Kotlin (android .../ladder/RogueRun.kt). The live fight is <see cref="RogueFight"/>; the numbers are
/// <see cref="RogueMath"/> and <see cref="RoguePassives"/>.
///
/// Phases: Fight (Room 0 and 1 = the two rooms, 2 = the boss; `Left` enemies to go) → Pick (a passive after rooms 0
/// and 1; any choice may hold a legendary instead) → … → boss won → Reward (a skill) → Farm (stay as long as wanted, safe; time away counts here only) →
/// LeaveFarm → next floor's room 0. Death → Dead; floor 15's boss → Won. A new run (<see cref="Next"/>) keeps only the
/// palier, the run count and which pictures each run reached (the gallery).
/// </summary>
public sealed class RogueRun
{
    public const int Fight = 0, Pick = 1, Reward = 2, Farm = 3, Dead = 4, Won = 5;

    public DateTime AsOf { get; set; }
    public int Palier { get; set; }
    /// <summary>Runs started in this game before this one (0 = the first): the pictures of a run are LadderShot.Round.</summary>
    public int RunIndex { get; set; }
    public ulong Rng { get; set; }
    public int Floor { get; set; } = 1;
    public int Phase { get; set; }
    /// <summary>In the floor: 0, 1 = rooms, 2 = the boss.</summary>
    public int Room { get; set; }
    /// <summary>Enemies left in the current fight (the one being fought included).</summary>
    public int Left { get; set; }
    public double Life { get; set; }
    public double Gold { get; set; }
    public double Earned { get; set; }
    public int ClickLv { get; set; }
    public int LifeLv { get; set; }
    public int CritLv { get; set; }
    /// <summary>Farm kills of the whole run: Menace and the farm's gold multiplier.</summary>
    public int FarmKills { get; set; }
    /// <summary>Farm kills since the current stay began (the loot shrinks with them).</summary>
    public int StayKills { get; set; }
    public int Rerolls { get; set; }
    public int[] Owned { get; set; } = new int[RogueMath.AllyCount];
    public int[] Skills { get; set; } = new int[RogueMath.Skills];
    public List<int> Passives { get; set; } = new();
    /// <summary>Traits per floor (index 1..15), and the boss's own on top.</summary>
    public int[] Traits { get; set; } = new int[RogueMath.Floors + 2];
    public int[] BossTraits { get; set; } = new int[RogueMath.Floors + 2];
    /// <summary>The choice on screen in Pick (passive ids) or Reward (skill indexes).</summary>
    public int[] Offer { get; set; } = Array.Empty<int>();
    /// <summary>Per run index: the highest floor whose boss (its picture) was reached; the gallery shows no further.</summary>
    public List<int> Reached { get; set; } = new();
    /// <summary>The game's « Points faibles » (what the weak points are, in the player's words; "" = the AI picks).</summary>
    public string Hint { get; set; } = "";
    /// <summary>This run's twist: an index in <see cref="LadderPrompts.Twists"/>, rolled when the run starts.</summary>
    public int Twist { get; set; }

    // ---------------------------------------------------------------- derived

    public double MaxLife => RogueMath.MaxLife(LifeLv);
    public double AllyBase
    {
        get { var s = 0.0; for (var i = 0; i < Owned.Length; i++) s += Owned[i] * RogueMath.AllyRate(i) * RogueMath.AllyMilestoneMult(Owned[i]); return s; }
    }
    /// <summary>The auto-clicker's level (0 = not bought) and where it sits on the picture (0..1000).</summary>
    public int AutoLv { get; set; }
    public int AutoX { get; set; } = 500;
    public int AutoY { get; set; } = 500;
    /// <summary>The health left to the enemy being fought (0 = a fresh one): a fight reopened later goes on from it.</summary>
    public double FoeHp { get; set; }
    /// <summary>The legendaries of this run (<see cref="RogueLegends"/> ids), whether Phénix was spent, and where the
    /// second auto-clicker (Double main) sits.</summary>
    public List<int> Legends { get; set; } = new();
    public bool PhenixUsed { get; set; }
    public int Auto2X { get; set; } = 250;
    public int Auto2Y { get; set; } = 750;
    public bool Has(int legend) => Legends.Contains(legend);
    /// <summary>This run's statistics per floor (<see cref="RogueStats"/>), and the finished runs' (newest last).</summary>
    public double[][] Stats { get; set; } = RogueStats.Empty();
    public List<RogueStats.Summary> History { get; set; } = new();

    /// <summary>Adds `amount` to statistic `field` of the current floor.</summary>
    public void Stat(int field, double amount)
    {
        if (amount != 0 && Floor >= 1 && Floor <= RogueMath.Floors) Stats[Floor][field] += amount;
    }

    /// <summary>The build columns of the current floor, at the end of a fight (`clickValue`: a click's damage then).</summary>
    public void Snap(double clickValue)
    {
        if (Floor < 1 || Floor > RogueMath.Floors) return;
        var row = Stats[Floor];
        row[RogueStats.ClickLv] = ClickLv; row[RogueStats.CritLv] = CritLv; row[RogueStats.LifeLv] = LifeLv; row[RogueStats.AutoLv] = AutoLvNow;
        row[RogueStats.AllyDps] = AllyBase; row[RogueStats.MaxLife] = MaxLife; row[RogueStats.ClickValue] = clickValue; row[RogueStats.Menace] = Menace;
        row[RogueStats.PassiveCount] = Passives.Count; row[RogueStats.LegendCount] = Legends.Count;
    }

    /// <summary>This run as a history entry.</summary>
    public RogueStats.Summary Summary() =>
        new(RunIndex, Palier, Floor, Phase == Won, Passives.ToArray(), Legends.ToArray(), Skills.ToArray(), Owned.ToArray(), Stats);
    /// <summary>The auto-clicker's level counting Surcharge, and its clicks a second.</summary>
    public int AutoLvNow => AutoLv + (Has(RogueLegends.Surcharge) ? RogueLegends.SurchargeLevels : 0);
    public double AutoRateNow => AutoRateAt(AutoLvNow);
    private double AutoRateAt(int level) => RogueMath.AutoRate(level, Has(RogueLegends.Surcharge) ? RogueLegends.SurchargeRateMax : RogueMath.AutoRateMax);
    public double Menace => RogueMath.Menace(FarmKills);
    public double GoldMult => RogueMath.FarmGold(FarmKills);
    public double CritMult => RogueMath.CritMultiplier(CritLv);
    public bool IsBoss => Room == 2;
    public int FightTraits => Traits[Floor] | (IsBoss ? BossTraits[Floor] : 0);
    public bool Nuee => !IsBoss && RoguePassives.Has(Traits[Floor], RoguePassives.Nuee);
    /// <summary>Enemies in the current fight.</summary>
    public int FightCount => IsBoss ? 1 : RogueMath.EnemiesPerRoom * (Nuee ? RoguePassives.NueeTimes : 1);
    public double EnemyHealthNow => IsBoss ? RogueMath.BossHealth(Floor, Menace, Palier)
        : RogueMath.EnemyHealth(Floor, Menace, Palier) / (Nuee ? RoguePassives.NueeTimes : 1);
    public double EnemyHitNow => IsBoss ? RogueMath.BossHit(Floor, Menace, Palier) : RogueMath.EnemyHit(Floor, Menace, Palier);
    public double HitEvery => IsBoss ? RogueMath.BossHitEvery : RogueMath.EnemyHitEvery;
    public double GoldEach => IsBoss ? RogueMath.BossGold(Floor, GoldMult, Palier)
        : RogueMath.EnemyGold(Floor, GoldMult, Palier) / (Nuee ? RoguePassives.NueeTimes : 1);
    /// <summary>A room enemy's health on this floor (Régénérant and Vampirique heal in shares of it).</summary>
    public double RefHealth => Nuee ? EnemyHealthNow : RogueMath.EnemyHealth(Floor, Menace, Palier);
    public double Ramp => IsBoss ? RogueMath.BossRampPerSecond : RogueMath.EnemyRampPerSecond;
    public double FarmEnemyHealth => RogueMath.EnemyHealth(Floor, Menace, Palier);
    public double FarmGoldNow => RogueMath.FarmKillGold(Floor, GoldMult, StayKills, Palier);
    public double GaugeRatio => RogueMath.GaugeRatio(Floor, FarmKills, StayKills, Life, MaxLife, Earned, Palier);
    public int GaugeLevel => RogueMath.Gauge(GaugeRatio);
    public bool Over => Phase is Dead or Won;

    /// <summary>How far the run is: floor, room, phase (fight → pick → reward → farm → over), enemies already down. It
    /// only ever grows within a run.</summary>
    public int Progress => Floor * 1000 + Room * 100 + (Phase switch { Fight => 0, Pick => 1, Reward => 2, Farm => 3, _ => 4 }) * 10
                           + (Phase == Fight ? 9 - Math.Clamp(Left, 0, 9) : 0);

    /// <summary>
    /// `a` is further than `b`: a later run, or the same run further on. The other device may have played on: a device
    /// never writes its run over one that is further (it takes that one instead), so an older copy kept in memory or
    /// opened late cannot undo the progress made elsewhere.
    /// </summary>
    public static bool IsAhead(RogueRun a, RogueRun b) => a.RunIndex != b.RunIndex ? a.RunIndex > b.RunIndex : a.Progress > b.Progress;

    // ---------------------------------------------------------------- random numbers (same on the phone)

    /// <summary>SplitMix64: the next number in [0, 1).</summary>
    public double Next01()
    {
        Rng += 0x9E3779B97F4A7C15UL;
        var z = Rng;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        z ^= z >> 31;
        return (z >> 11) * (1.0 / 9007199254740992.0);
    }

    public int NextInt(int n) => Math.Min(n - 1, (int)(Next01() * n));

    // ---------------------------------------------------------------- runs

    /// <summary>A new run: start gold, the first skill, traits rolled for every floor, floor 1's first room.</summary>
    public static RogueRun New(int palier, int runIndex, ulong seed, List<int> reached, DateTime utcNow, string hint = "")
    {
        var r = new RogueRun { AsOf = utcNow, Palier = palier, RunIndex = runIndex, Rng = seed, Reached = new List<int>(reached), Hint = hint.Trim() };
        while (r.Reached.Count <= runIndex) r.Reached.Add(0);
        r.Twist = r.NextInt(LadderPrompts.Twists.Length);
        r.Life = r.MaxLife;
        r.Gold = RogueMath.StartGold;
        r.Skills[RogueMath.SkillPowerStrike] = 1;
        for (var f = 1; f <= RogueMath.Floors + 1; f++)
        {
            r.Traits[f] = RoguePassives.RollTraits(RoguePassives.TraitCount(f, palier), r.Next01);
            r.BossTraits[f] = RoguePassives.RollTraits(RoguePassives.BossHasSignature(f, palier) ? 1 : 0, r.Next01, r.Traits[f]);
        }
        r.Rerolls = RoguePassives.RerollsPerFloor(palier);
        r.StartFight(0);
        return r;
    }

    /// <summary>The run after this one (this one over): palier +1 after a win, the gallery's record kept.</summary>
    public RogueRun Next(DateTime utcNow)
    {
        var seed = (ulong)(Next01() * 9007199254740992.0) ^ ((ulong)(RunIndex + 1) * 0x9E3779B97F4A7C15UL);
        var next = New(RogueMath.NextPalier(Palier, Phase == Won), RunIndex + 1, seed, Reached, utcNow, Hint);
        // The finished runs' statistics go along (the last HistoryMax).
        next.History = History.Append(Summary()).ToList();
        if (next.History.Count > RogueStats.HistoryMax) next.History.RemoveRange(0, next.History.Count - RogueStats.HistoryMax);
        return next;
    }

    private void StartFight(int room)
    {
        Phase = Fight;
        Room = room;
        Left = FightCount;
    }

    /// <summary>The boss of the floor is beaten (its new picture revealed): the gallery may show it.</summary>
    public void BossSeen()
    {
        while (Reached.Count <= RunIndex) Reached.Add(0);
        if (Reached[RunIndex] < Floor) Reached[RunIndex] = Floor;
    }

    /// <summary>An enemy of the current fight is down (its gold already given): true when the fight is won.</summary>
    public bool EnemyDown()
    {
        Left = Math.Max(0, Left - 1);
        return Left == 0;
    }

    public void AddGold(double amount)
    {
        if (!(amount > 0)) return;
        Gold += amount;
        Earned += amount;
    }

    /// <summary>The fight is won: a passive to pick after a room; after the boss, healing and a skill to choose (or the win).</summary>
    public void FightWon()
    {
        if (!IsBoss)
        {
            Phase = Pick;
            Offer = WithLegend(RoguePassives.Offer(Palier, Passives, Next01));
            return;
        }
        BossSeen(); // the new version is revealed: the gallery shows it from now on
        Life = Math.Min(MaxLife, Life + RogueMath.BossHealAmount(MaxLife));
        if (Floor >= RogueMath.Floors) { Phase = Won; Offer = Array.Empty<int>(); return; }
        Phase = Reward;
        Offer = WithLegend(SkillOffer());
    }

    /// <summary>Skills held (level 1 or more): at most RogueMath.MaxSkills.</summary>
    public int SkillsHeld => Skills.Count(l => l > 0);

    /// <summary>A boss's 3 skills: new ones while a slot is free, else only levels of the skills held.</summary>
    public int[] SkillOffer()
    {
        var skills = new List<int>();
        for (var s = 0; s < RogueMath.Skills; s++) if (Skills[s] > 0 || SkillsHeld < RogueMath.MaxSkills) skills.Add(s);
        while (skills.Count > 3) skills.RemoveAt(NextInt(skills.Count));
        return skills.ToArray();
    }

    /// <summary>Any choice may hold a legendary the run does not have yet (RogueLegends.Chance), in place of its last card.</summary>
    public int[] WithLegend(int[] offer)
    {
        var free = Enumerable.Range(0, RogueLegends.Count).Where(l => !Has(l)).ToList();
        if (offer.Length > 0 && free.Count > 0 && Next01() < RogueLegends.Chance) offer[^1] = RogueLegends.OfferBase + free[NextInt(free.Count)];
        return offer;
    }

    public void Died()
    {
        Life = 0;
        Phase = Dead;
        Offer = Array.Empty<int>();
    }

    /// <summary>Takes passive `id` from the offer; the next fight of the floor follows.</summary>
    public bool PickPassive(int id)
    {
        if (Phase != Pick || Array.IndexOf(Offer, id) < 0) return false;
        if (RogueLegends.IsLegend(id)) { if (!Has(id - RogueLegends.OfferBase)) Legends.Add(id - RogueLegends.OfferBase); }
        else Passives.Add(id);
        Offer = Array.Empty<int>();
        StartFight(Room + 1);
        return true;
    }

    /// <summary>A new offer instead of this one (Rerolls per floor, by palier).</summary>
    public bool Reroll()
    {
        if (Phase != Pick || Rerolls <= 0) return false;
        Rerolls--;
        Offer = WithLegend(RoguePassives.Offer(Palier, Passives, Next01));
        return true;
    }

    /// <summary>Skill `s` from the boss's reward: learnt, or one level more. The farm follows.</summary>
    public bool PickSkill(int s)
    {
        if (Phase != Reward || Array.IndexOf(Offer, s) < 0) return false;
        if (RogueLegends.IsLegend(s)) { if (!Has(s - RogueLegends.OfferBase)) Legends.Add(s - RogueLegends.OfferBase); }
        else if (s < 0 || s >= RogueMath.Skills || (Skills[s] == 0 && SkillsHeld >= RogueMath.MaxSkills)) return false;
        else Skills[s]++;
        Offer = Array.Empty<int>();
        Phase = Farm;
        StayKills = 0;
        return true;
    }

    /// <summary>One farm kill: its gold, its healing, and every enemy left a little stronger.</summary>
    public double FarmKill()
    {
        var g = FarmGoldNow;
        AddGold(g);
        var before = Life;
        Life = Math.Min(MaxLife, Life + RogueMath.FarmHealAmount(MaxLife));
        Stat(RogueStats.Gold, g);
        Stat(RogueStats.FarmKills, 1);
        Stat(RogueStats.Healed, Life - before);
        FarmKills++;
        StayKills++;
        return g;
    }

    /// <summary>Leaves the farm for the next floor's first room.</summary>
    public void LeaveFarm()
    {
        if (Phase != Farm) return;
        Floor++;
        StayKills = 0;
        Rerolls = RoguePassives.RerollsPerFloor(Palier);
        StartFight(0);
    }

    // ---------------------------------------------------------------- the farm while away

    /// <summary>The allies' damage per second with the static passives: the farm while nobody is there.</summary>
    public double AwayDps => AllyBase * (1 + RoguePassives.StaticSum(Passives, RoguePassives.SAlly));

    /// <summary>
    /// Brings the run to `utcNow`. Only the farm runs while away (allies alone, never hurt, at most OfflineCap seconds,
    /// `speed` for tests); anything else waits. Returns the farm kills made.
    /// </summary>
    public int CatchUp(DateTime utcNow, double speed = 1.0)
    {
        var kills = 0;
        if (Phase == Farm)
        {
            var seconds = Math.Min(Math.Max(0.0, (utcNow - AsOf).TotalSeconds), RogueMath.OfflineCap) * Math.Max(0.0, speed);
            var dps = AwayDps;
            while (dps > 0 && kills < 100_000)
            {
                var t = FarmEnemyHealth / dps;
                if (t > seconds) break;
                seconds -= t;
                FarmKill();
                kills++;
            }
        }
        AsOf = utcNow;
        return kills;
    }

    // ---------------------------------------------------------------- the shop

    public const int BuyClick = 100, BuyCrit = 101, BuyLife = 102, BuyAuto = 103;

    /// <summary>Price of `option`: an ally index (0..AllyCount-1), BuyClick, BuyCrit, BuyLife or BuyAuto; ∞ when not for sale.</summary>
    public double Cost(int option) => option switch
    {
        BuyAuto => AutoRateAt(AutoLvNow + 1) > AutoRateAt(AutoLvNow) ? RogueMath.AutoCost(AutoLv) : double.PositiveInfinity,
        BuyClick => RogueMath.ClickCost(ClickLv),
        BuyCrit => RogueMath.CritCost(CritLv),
        BuyLife => RogueMath.LifeCost(LifeLv),
        _ when option >= 0 && option < RogueMath.AlliesOpen(Floor) => RogueMath.AllyCost(option, Owned[option]),
        _ => double.PositiveInfinity,
    };

    public bool CanBuy(int option) => !Over && Gold >= Cost(option);

    /// <summary>Buys one of `option`; life keeps its share of the bar when max life grows.</summary>
    public bool Buy(int option)
    {
        if (!CanBuy(option)) return false;
        Gold = Math.Max(0, Gold - Cost(option));
        switch (option)
        {
            case BuyClick: ClickLv++; break;
            case BuyCrit: CritLv++; break;
            case BuyAuto: AutoLv++; break;
            case BuyLife: { var old = MaxLife; LifeLv++; Life = RogueMath.LifeAfterMaxChange(Life, old, MaxLife); break; }
            default: Owned[option]++; break;
        }
        return true;
    }

    // ---------------------------------------------------------------- JSON by hand (same on the phone)

    public string ToJson()
    {
        static string N(double d) => double.IsFinite(d) ? d.ToString("R", CultureInfo.InvariantCulture) : "0";
        static string I(int i) => i.ToString(CultureInfo.InvariantCulture);
        static string A(IEnumerable<int> a) => "[" + string.Join(",", a.Select(I)) + "]";
        return "{\"v\":2,\"asOf\":\"" + AsOf.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'", CultureInfo.InvariantCulture) +
               "\",\"palier\":" + I(Palier) + ",\"run\":" + I(RunIndex) + ",\"rng\":\"" + Rng.ToString("x16", CultureInfo.InvariantCulture) +
               "\",\"floor\":" + I(Floor) + ",\"phase\":" + I(Phase) + ",\"room\":" + I(Room) + ",\"left\":" + I(Left) +
               ",\"life\":" + N(Life) + ",\"gold\":" + N(Gold) + ",\"earned\":" + N(Earned) +
               ",\"clickLv\":" + I(ClickLv) + ",\"lifeLv\":" + I(LifeLv) + ",\"critLv\":" + I(CritLv) +
               ",\"farmKills\":" + I(FarmKills) + ",\"stayKills\":" + I(StayKills) + ",\"rerolls\":" + I(Rerolls) +
               ",\"owned\":" + A(Owned) + ",\"skills\":" + A(Skills) + ",\"passives\":" + A(Passives) +
               ",\"traits\":" + A(Traits) + ",\"bossTraits\":" + A(BossTraits) + ",\"offer\":" + A(Offer) + ",\"reached\":" + A(Reached) + ",\"twist\":" + I(Twist) +
               ",\"autoLv\":" + I(AutoLv) + ",\"autoX\":" + I(AutoX) + ",\"autoY\":" + I(AutoY) + ",\"foeHp\":" + N(FoeHp) +
               ",\"legends\":" + A(Legends) + ",\"phenix\":" + (PhenixUsed ? "1" : "0") + ",\"auto2X\":" + I(Auto2X) + ",\"auto2Y\":" + I(Auto2Y) +
               ",\"stats\":" + RogueStats.Write(Stats) + ",\"history\":[" + string.Join(",", History.Select(h => h.ToJson())) + "]" +
               ",\"hint\":" + System.Text.Json.JsonSerializer.Serialize(Hint) + "}";
    }

    /// <summary>True when `json` is a run (v 2), not an older game's state.</summary>
    public static bool IsRun(string? json) => json is not null && json.Contains("\"v\":2", StringComparison.Ordinal);

    /// <summary>Reads a run; null when it is not one (an older game) or cannot be read.</summary>
    public static RogueRun? FromJson(string? json)
    {
        if (!IsRun(json)) return null;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json!);
            var r = doc.RootElement;
            double D(string k) => r.TryGetProperty(k, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.Number ? v.GetDouble() : 0;
            int I(string k) => (int)Math.Max(0, D(k));
            int[] A(string k, int size)
            {
                var list = new List<int>();
                if (r.TryGetProperty(k, out var a) && a.ValueKind == System.Text.Json.JsonValueKind.Array)
                    foreach (var e in a.EnumerateArray()) list.Add(e.ValueKind == System.Text.Json.JsonValueKind.Number ? (int)e.GetDouble() : 0);
                if (size > 0) { while (list.Count < size) list.Add(0); if (list.Count > size) list.RemoveRange(size, list.Count - size); }
                return list.ToArray();
            }
            var asOf = r.TryGetProperty("asOf", out var at) && at.ValueKind == System.Text.Json.JsonValueKind.String
                && DateTime.TryParse(at.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var t)
                ? DateTime.SpecifyKind(t, DateTimeKind.Utc) : DateTime.UtcNow;
            var rng = r.TryGetProperty("rng", out var g) && g.ValueKind == System.Text.Json.JsonValueKind.String
                && ulong.TryParse(g.GetString(), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var u) ? u : 1UL;
            var run = new RogueRun
            {
                AsOf = asOf, Palier = I("palier"), RunIndex = I("run"), Rng = rng,
                Floor = Math.Clamp(I("floor"), 1, RogueMath.Floors), Phase = Math.Clamp(I("phase"), Fight, Won), Room = Math.Clamp(I("room"), 0, 2),
                Left = I("left"), Life = Math.Max(0, D("life")), Gold = Math.Max(0, D("gold")), Earned = Math.Max(0, D("earned")),
                ClickLv = I("clickLv"), LifeLv = I("lifeLv"), CritLv = I("critLv"), FarmKills = I("farmKills"), StayKills = I("stayKills"),
                Rerolls = I("rerolls"),
                Owned = A("owned", RogueMath.AllyCount), Skills = A("skills", RogueMath.Skills),
                Passives = A("passives", 0).Where(p => p >= 0 && p < RoguePassives.All.Length).ToList(),
                Traits = A("traits", RogueMath.Floors + 2), BossTraits = A("bossTraits", RogueMath.Floors + 2),
                Offer = A("offer", 0), Reached = A("reached", 0).ToList(),
                Twist = Math.Min(I("twist"), LadderPrompts.Twists.Length - 1),
                AutoLv = I("autoLv"),
                AutoX = r.TryGetProperty("autoX", out _) ? Math.Clamp(I("autoX"), 0, 1000) : 500,
                AutoY = r.TryGetProperty("autoY", out _) ? Math.Clamp(I("autoY"), 0, 1000) : 500,
                FoeHp = Math.Max(0, D("foeHp")),
                Legends = A("legends", 0).Where(l => l >= 0 && l < RogueLegends.Count).Distinct().ToList(),
                PhenixUsed = I("phenix") != 0,
                Auto2X = r.TryGetProperty("auto2X", out _) ? Math.Clamp(I("auto2X"), 0, 1000) : 250,
                Auto2Y = r.TryGetProperty("auto2Y", out _) ? Math.Clamp(I("auto2Y"), 0, 1000) : 750,
                Stats = r.TryGetProperty("stats", out var st) ? RogueStats.Read(st) : RogueStats.Empty(),
                History = r.TryGetProperty("history", out var hi) && hi.ValueKind == System.Text.Json.JsonValueKind.Array
                    ? hi.EnumerateArray().Select(RogueStats.Summary.Read).OfType<RogueStats.Summary>().TakeLast(RogueStats.HistoryMax).ToList() : new(),
                Hint = r.TryGetProperty("hint", out var h) && h.ValueKind == System.Text.Json.JsonValueKind.String ? h.GetString() ?? "" : "",
            };
            if (run.Phase == Fight && run.Left <= 0) run.Left = run.FightCount;
            return run;
        }
        catch (System.Text.Json.JsonException) { return null; }
    }
}
