// Balance simulator for the roguelike clicker. Plays whole runs (15 floors of room, room, boss) with a player model,
// a farm strategy, a passive picker and a palier, many seeds each, and prints what docs/ladder-rogue/SIM.md reports.
//   dotnet run --project src/AkashicRecords.Rogue.Sim               everything (300 seeds per line)
//   dotnet run --project src/AkashicRecords.Rogue.Sim -- 100        fewer seeds (faster)
//   dotnet run --project src/AkashicRecords.Rogue.Sim -- trace 7 0  one run (seed 7, palier 0), floor by floor
using System.Globalization;
using System.Text;
using AkashicRecords.Domain;
using P = AkashicRecords.Domain.RoguePassives;
using R = AkashicRecords.Domain.RogueMath;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
Console.OutputEncoding = Encoding.UTF8;

var active = new PlayerModel("actif", 4.0, 0.5);
var relaxed = new PlayerModel("tranquille", 2.0, 0.25);
var lazy = new PlayerModel("1 clic/s", 1.0, 0.0);
var idle = new PlayerModel("sans clic", 0.0, 0.0);
var green = Strategies.Gauge(R.GaugeGreen);

if (args.Length > 0 && args[0] == "trace")
{
    var seed = args.Length > 1 ? int.Parse(args[1]) : 1;
    var pal = args.Length > 2 ? int.Parse(args[2]) : 0;
    var run = new Run(new RunConfig(active, green, Pickers.Smart, pal), seed) { Trace = true };
    run.Play();
    return;
}

if (args.Length > 0 && args[0] == "catalogue")
{
    // The passives as Markdown rows for docs/ladder-rogue/PASSIVES.md (always in step with the code).
    Console.WriteLine("| # | Nom | Rareté | Tag | Déclencheur → effet (valeur) | Texte |");
    Console.WriteLine("|---|---|---|---|---|---|");
    string[] trig = { "toujours", "coup manuel", "critique", "zone ratée", "soin", "ennemi vaincu", "coup reçu", "bouclier cédé",
                      "compétence", "frappe d'alliés", "début de combat", "vie < 30 %", "toutes les 5 s", "coup bloqué" };
    foreach (var p in P.All)
    {
        var every = p.Every > 1 ? $" ×{p.Every}" : "";
        var cap = p.Cap > 0 ? $", max {p.Value * p.Cap:0.###}" : "";
        Console.WriteLine($"| {p.Id} | {p.Name} | {P.RarityNames[p.Rarity]} | {P.TagNames[p.Tag]} | {trig[p.Trigger]}{every} → {EffectName(p.Effect)} {p.Value:0.###}{cap} | {p.Text} |");
    }
    static string EffectName(int e) => e switch
    {
        P.EHeal => "soin (part de vie)", P.EShield => "bouclier (part de vie)", P.ENextHit => "prochain coup +", P.EClickStack => "cumul coups +",
        P.EAllyStack => "cumul alliés +", P.EAllyBuff => "alliés + (5 s)", P.ECooldown => "recharges − s", P.ECrits => "coups critiques",
        P.EDamage => "dégâts (coups)", P.EGold => "or (ennemis)", P.SClick => "coups +", P.SAlly => "alliés +", P.SCrit => "critique +",
        P.SZoneLonger => "zones + s", P.SLife => "vie max +", P.SArmor => "dégâts reçus −", P.SCooldown => "recharge −",
        P.SLowLifeClick => "coups + sous 50 %", P.SZoneSooner => "zones plus tôt − s", _ => "règle changée",
    };
    return;
}

var seeds = args.Length > 0 && int.TryParse(args[0], out var n) ? n : 300;
var only = args.Length > 1 ? args[1] : "all";
Console.WriteLine($"Seeds per line: {seeds}. Times in minutes of play (away time not counted). Picker: smart unless said.");

if (only is "tune" or "tunef")
{
    // Tuning loop: the main targets in one go (tunef adds the per-floor table).
    Console.WriteLine(Summary.Header);
    foreach (var (p, s, pal, pk) in new (PlayerModel, Strategy, int, Picker)[]
             {
                 (active, Strategies.Never, 0, Pickers.Smart), (active, Strategies.UntilFull, 0, Pickers.Smart), (active, green, 0, Pickers.Smart), (active, Strategies.Gauge(R.GaugeOrange), 0, Pickers.Smart),
                 (active, Strategies.Minutes(10), 0, Pickers.Smart), (active, green, 0, Pickers.Random), (relaxed, green, 0, Pickers.Smart),
                 (active, green, 3, Pickers.Smart), (active, green, 5, Pickers.Smart),
             })
    {
        var sm = Summary.Of(new RunConfig(p, s, pk, pal), seeds);
        Console.WriteLine(sm.Line() + $"  p{pal} {pk.Name}  reach6 {sm.Runs.Count(r => r.Won || r.DeathFloor >= 6) * 100 / seeds}%  rooms f1-5 {sm.RoomAvg(1, 5):0.0}");
        if (only == "tunef" && p == active && s == green && pal == 0 && pk == Pickers.Smart) Console.Write(sm.FloorTable());
    }
}

if (only == "frelax")
{
    foreach (var p in new[] { active, relaxed })
    {
        Console.WriteLine($"== Per floor, {p.Name}, palier 0, farm while green ==");
        Console.WriteLine(Summary.Of(new RunConfig(p, green, Pickers.Smart, 0), seeds).FloorTable());
    }
}

if (only == "fnever")
{
    Console.WriteLine("== Per floor, actif, palier 0, never farm ==");
    Console.WriteLine(Summary.Of(new RunConfig(active, Strategies.Never, Pickers.Smart, 0), seeds).FloorTable());
}

if (only is "all" or "main")
{
    Console.WriteLine();
    Console.WriteLine("== Palier 0, farm strategies ==");
    Console.WriteLine(Summary.Header);
    foreach (var (p, s) in new (PlayerModel, Strategy)[]
             {
                 (active, Strategies.Never), (active, Strategies.UntilFull), (active, green), (active, Strategies.Gauge(R.GaugeOrange)),
                 (active, Strategies.Minutes(5)), (active, Strategies.Minutes(10)), (active, Strategies.Minutes(30)),
                 (active, Strategies.Overnight(3, 8)), (relaxed, green), (lazy, green), (idle, Strategies.Never),
             })
        Console.WriteLine(Summary.Of(new RunConfig(p, s, Pickers.Smart, 0), seeds).Line());
}

if (only is "all" or "palier")
{
    Console.WriteLine();
    Console.WriteLine("== Paliers (farm while green) ==");
    Console.WriteLine("player      palier  win%  reach f6  death floor (median, p10-p90)  run min  rooms f1-5 (min)  rooms f6-15  final M");
    foreach (var p in new[] { active, relaxed })
        for (var pal = 0; pal <= 5; pal++)
            Console.WriteLine(Summary.Of(new RunConfig(p, green, Pickers.Smart, pal), seeds).PalierLine());
}

if (only == "quick")
{
    // Tuning loop: the palier targets and the palier-0 builds in one go.
    Console.WriteLine("player      palier  win%  reach f6  death floor (median, p10-p90)  run min  rooms f1-5 (min)  rooms f6-15  final M");
    foreach (var (p, pal) in new[] { (active, 0), (active, 5), (relaxed, 0) })
        Console.WriteLine(Summary.Of(new RunConfig(p, green, Pickers.Smart, pal), seeds).PalierLine());
    Console.WriteLine(Summary.Of(new RunConfig(idle, Strategies.Never, Pickers.Smart, 0), seeds).PalierLine());
    var pickers = new List<Picker> { Pickers.Smart, Pickers.Thumb, Pickers.Random };
    for (var t = 0; t < P.Tags; t++) pickers.Add(Pickers.Fixed(t));
    foreach (var pk in pickers) Console.WriteLine(Summary.Of(new RunConfig(active, green, pk, 0), seeds).BuildLine());
}

if (only == "picks")
{
    // How often the smart picker takes each passive when offered (what a player who tries them learns).
    foreach (var pal in new[] { 0, 3 })
    {
        var sm = Summary.Of(new RunConfig(active, green, Pickers.Smart, pal), seeds);
        Console.WriteLine($"== Smart picks, palier {pal}: taken / offered ==");
        foreach (var p in P.All.OrderByDescending(p => sm.Runs.Sum(r => r.Chosen[p.Id]) / (double)Math.Max(1, sm.Runs.Sum(r => r.Offered[p.Id]))))
        {
            var o = sm.Runs.Sum(r => r.Offered[p.Id]); var c = sm.Runs.Sum(r => r.Chosen[p.Id]);
            Console.WriteLine($"  {p.Name,-18} {P.RarityNames[p.Rarity],-10} {P.TagNames[p.Tag],-10} {c * 100.0 / Math.Max(1, o),4:0}%  ({o} offered)");
        }
    }
}

if (only is "all" or "builds")
{
    foreach (var pal in new[] { 0, 3 })
    {
        Console.WriteLine();
        Console.WriteLine($"== Builds, palier {pal}, actif, farm while green ==");
        Console.WriteLine("picker              win%  death floor  traits on the floor where it died (top 3)    deadliest traits (x = likelier to end the run than an average floor)");
        var pickers = new List<Picker> { Pickers.Smart, Pickers.Thumb, Pickers.Random };
        for (var t = 0; t < P.Tags; t++) pickers.Add(Pickers.Fixed(t));
        foreach (var pk in pickers) Console.WriteLine(Summary.Of(new RunConfig(active, green, pk, pal), seeds).BuildLine());
    }
}

if (only is "all" or "floors")
{
    Console.WriteLine();
    Console.WriteLine("== Per floor, actif, palier 0, farm while green (means over runs that reached the floor) ==");
    Console.WriteLine(Summary.Of(new RunConfig(active, green, Pickers.Smart, 0), seeds).FloorTable());
    Console.WriteLine("== Per floor, actif, palier 5 ==");
    Console.WriteLine(Summary.Of(new RunConfig(active, green, Pickers.Smart, 5), seeds).FloorTable());
}

if (only is "all" or "gauge")
{
    Console.WriteLine();
    Console.WriteLine("== Gauge phases per floor (actif, palier 0): farm after the boss, from the life the run has / from half life ==");
    Console.WriteLine("floor   life in  green  orange   | from 50 %: green  orange  (minutes)");
    Probes.GaugePhases(active, Math.Min(seeds, 100));
    Console.WriteLine();
    Console.WriteLine("Away on the floor 3 farm (allies only, no buying):");
    Probes.Plateau(active);
}

if (only is "all" or "campaign")
{
    Console.WriteLine();
    Console.WriteLine("== Campaign: 40 runs in a row from palier 0 (win = +1 palier), farm while green ==");
    foreach (var p in new[] { active, relaxed }) Probes.Campaign(p, 40, Math.Min(seeds, 100));
}

// =====================================================================================================================

record PlayerModel(string Name, double Cps, double ZoneCatch);

enum FarmMode { Never, UntilFull, Minutes, Gauge, Overnight }

record Strategy(string Name, FarmMode Mode, double Param = 0, int AwayFloor = 0, double AwayHours = 0);

static class Strategies
{
    public static Strategy Never => new("never farm", FarmMode.Never);
    public static Strategy UntilFull => new("farm until life full", FarmMode.UntilFull);
    public static Strategy Gauge(double t) => new(t >= R.GaugeGreen ? "farm while green" : t >= R.GaugeOrange ? "farm while not red" : $"farm while >={t:0.##}", FarmMode.Gauge, t);
    public static Strategy Minutes(double m) => new($"farm {m:0} min/floor", FarmMode.Minutes, m);
    public static Strategy Overnight(int floor, double hours) => new($"away {hours:0} h on f{floor}", FarmMode.Overnight, R.GaugeGreen, floor, hours);
}

enum PickKind { Smart, Random, Fixed, Thumb }

record Picker(string Name, PickKind Kind, int Tag = -1);

static class Pickers
{
    public static readonly Picker Smart = new("smart", PickKind.Smart);
    public static readonly Picker Random = new("random", PickKind.Random);
    public static readonly Picker Thumb = new("rules of thumb", PickKind.Thumb);
    public static Picker Fixed(int tag) => new("always " + P.TagNames[tag], PickKind.Fixed, tag);
}

/// <summary>The rules-of-thumb picker (a sensible player who does not try each choice): scores by rarity, how the
/// passive feeds / is fed by the build, how its tag fares against the traits shown, and defence when hurt.</summary>
static class Sense
{
    public const double RerollBelow = 1.6;
    static readonly double[] RarityValue = { 1.0, 1.4, 1.9, 2.6 };

    // how a tag fares against a trait (-1 bad .. +2 counters it); rows = tags, columns = traits
    // traits:                      Blindé Régén Fuyant Épineux Enragé Nuée Bouclier Vampirique
    static readonly double[,] Affinity =
    {
        /* Rythme    */ { -1,  1,  1, -1,  1,  0,  1,  0 },
        /* Précision */ {  2,  1, -1,  0,  1,  0,  0,  0 },
        /* Vampire   */ {  0,  0, -1,  1,  0,  1,  0,  1 },
        /* Rempart   */ {  0,  0,  0,  2,  1,  0,  0,  2 },
        /* Épines    */ {  0, -1,  0,  1,  2,  0,  0,  1 },
        /* Allié     */ {  2,  0,  2,  1,  0,  2, -1,  0 },
        /* Rage      */ {  0,  1,  2,  0,  1,  0,  0,  0 },
        /* Arcane    */ {  0,  2,  1,  0,  1,  0,  1,  0 },
    };

    static int[] Makes(PassiveDef p) => p.Effect switch
    {
        P.EHeal => new[] { P.THeal },
        P.EShield => new[] { P.TShieldBroken, P.TBlock },
        P.ECrits or P.SCrit or P.SZoneLonger or P.SZoneSooner => new[] { P.TCrit },
        P.EDamage or P.ENextHit => new[] { P.TKill },
        P.ECooldown or P.SCooldown => new[] { P.TSkillUsed },
        P.EAllyBuff or P.SAlly => new[] { P.TAllyHit },
        P.SFlag => p.Id switch
        {
            P.LCyclone => new[] { P.TCrit }, P.LForteresse => new[] { P.TShieldBroken, P.TBlock },
            P.LSangInverse => new[] { P.TKill }, _ => Array.Empty<int>(),
        },
        _ => Array.Empty<int>(),
    };

    static int Wants(PassiveDef p) => p.Id switch
    {
        P.LSangInverse or P.LForteresse => P.THeal, P.LMiroir => P.TDamageTaken, P.LFrappeConjointe => P.TCrit,
        P.LRageEternelle => -2, _ => p.Trigger,
    };

    static bool Feeds(PassiveDef from, PassiveDef to)
    {
        var want = Wants(to);
        if (want == -2) return from.Effect is P.EClickStack or P.EAllyStack;
        return want != P.TStatic && Makes(from).Contains(want);
    }

    public static double Score(int id, List<int> owned, int traits, double hurt)
    {
        var p = P.All[id];
        var s = RarityValue[p.Rarity];
        for (var t = 0; t < P.Traits; t++) if (P.Has(traits, t)) s += 0.35 * Affinity[p.Tag, t];
        var copies = 0;
        foreach (var o in owned)
        {
            var q = P.All[o];
            if (o == id) copies++;
            if (Feeds(q, p)) s += 0.35;
            if (Feeds(p, q)) s += 0.35;
            if (q.Tag == p.Tag) s += 0.1;
        }
        s -= 0.45 * copies;
        if (hurt > 0.45 && p.Tag is P.Vampire or P.Rempart or P.Epines) s += 0.5;
        return s;
    }
}

record RunConfig(PlayerModel Player, Strategy Strategy, Picker Picker, int Palier);

/// <summary>A fight to play: `count` enemies of `health`, hitting `hit` every `hitEvery` s, `gold` each.</summary>
record FightSpec(int Count, double Health, double Hit, double HitEvery, double Gold, int Traits, double RefHealth, double Ramp = 0);

sealed class FloorStat
{
    public double Room1, Room2, Boss, Farm, FarmKills, LifeOut, Menace, Dps, Damage, Healed, Hit;
}

sealed class Run
{
    public const double Dt = 0.1;
    public const double React = 0.5; // seconds before a caught zone is clicked

    readonly RunConfig _c;
    readonly PlayerModel _p;
    readonly Random _rng;
    public bool Trace;

    // state
    public int Floor = 1;
    public double Life, Gold, Earned, Time, AwayTime;
    public int ClickLv, LifeLv, CritLv, FarmKills;
    public int[] Owned = new int[R.AllyCount];
    public int[] SkillLv = new int[R.Skills];
    public List<int> Passives = new();
    public int[] Traits = new int[R.Floors + 2];
    public int[] BossTrait = new int[R.Floors + 2];
    int _rerolls;
    /// <summary>Experiment knob: rerolls per floor for every palier (env ROGUE_REROLLS), -1 = the rules.</summary>
    static readonly int RerollOverride = int.TryParse(Environment.GetEnvironmentVariable("ROGUE_REROLLS"), out var v) ? v : -1;
    readonly RogueCombat _cb = new();
    bool _practice;

    // results
    public bool Won;
    public int DeathFloor;
    public string DeathPlace = "";
    public int DeathTraits;
    public readonly List<FloorStat> Floors = new();
    public int StoppedAt;

    public Run(RunConfig c, int seed)
    {
        _c = c; _p = c.Player; _rng = new Random(seed);
        Life = MaxLife;
        Gold = R.StartGold;
        SkillLv[R.SkillPowerStrike] = 1;
        for (var f = 1; f <= R.Floors + 1; f++)
        {
            Traits[f] = P.RollTraits(P.TraitCount(f, c.Palier), _rng.NextDouble);
            BossTrait[f] = P.RollTraits(P.BossHasSignature(f, c.Palier) ? 1 : 0, _rng.NextDouble, Traits[f]);
        }
    }

    Run CopyForPractice()
    {
        var r = new Run(_c, 99) { _practice = true };
        r.Floor = Floor; r.Life = Life; r.ClickLv = ClickLv; r.LifeLv = LifeLv; r.CritLv = CritLv; r.FarmKills = FarmKills;
        Array.Copy(Owned, r.Owned, Owned.Length); Array.Copy(SkillLv, r.SkillLv, SkillLv.Length);
        r.Passives = new List<int>(Passives);
        Array.Copy(Traits, r.Traits, Traits.Length); Array.Copy(BossTrait, r.BossTrait, BossTrait.Length);
        return r;
    }

    // ---- derived numbers
    public double MaxLife => R.MaxLife(LifeLv);
    public double AllyBase { get { var s = 0.0; for (var i = 0; i < Owned.Length; i++) s += Owned[i] * R.AllyRate(i); return s; } }
    public double BaseClick => R.ClickDamage(ClickLv, AllyBase);
    public double CritMult => R.CritMultiplier(CritLv);
    public double Menace => R.Menace(FarmKills);
    public double GoldMult => R.FarmGold(FarmKills);
    int Pal => _c.Palier;

    /// <summary>Expected damage per second with static passives (buying and farm use it).</summary>
    public double Dps(PlayerModel p)
    {
        double S(int e) => P.StaticSum(Passives, e);
        var zoneLen = R.ZoneLasts + S(P.SZoneLonger);
        var every = Math.Max(1.5, R.ZoneEvery - S(P.SZoneSooner));
        var share = p.ZoneCatch * Math.Max(0, zoneLen - React) / every;
        var crit = CritMult + S(P.SCrit);
        var ally = AllyBase * (1 + S(P.SAlly));
        var click = p.Cps * (R.Click(ClickLv) + R.ClickShare * ally) * (1 + S(P.SClick)) * (1 + share * (crit - 1));
        return click + ally;
    }

    FightSpec Room(int f) => new(R.EnemiesPerRoom, R.EnemyHealth(f, Menace, Pal), R.EnemyHit(f, Menace, Pal), R.EnemyHitEvery, R.EnemyGold(f, GoldMult, Pal), Traits[f], R.EnemyHealth(f, Menace, Pal), R.EnemyRampPerSecond);
    FightSpec Boss(int f) => new(1, R.BossHealth(f, Menace, Pal), R.BossHit(f, Menace, Pal), R.BossHitEvery, R.BossGold(f, GoldMult, Pal), Traits[f] | BossTrait[f], R.EnemyHealth(f, Menace, Pal), R.BossRampPerSecond);

    // ---- the run
    public void Play(int from = 1, int stopAfterBoss = 0)
    {
        if (from == 1) BuyGreedy();
        for (Floor = from; Floor <= R.Floors; Floor++)
        {
            _rerolls = RerollOverride >= 0 ? RerollOverride : P.RerollsPerFloor(Pal);
            var st = new FloorStat { Hit = R.EnemyHit(Floor, Menace, Pal) / MaxLife };
            var dmg0 = 0.0;
            var t0 = Time;
            if (!Fight(Room(Floor), 0, ref dmg0)) { Die("room 1", Traits[Floor]); return; }
            st.Room1 = Time - t0; Pick(Boss(Floor), true);
            var t1 = Time;
            if (!Fight(Room(Floor), 1, ref dmg0)) { Die("room 2", Traits[Floor]); return; }
            st.Room2 = Time - t1; Pick(Boss(Floor), false);
            var t2 = Time;
            if (!Fight(Boss(Floor), 2, ref dmg0)) { Die("boss", Traits[Floor] | BossTrait[Floor]); return; }
            st.Boss = Time - t2;
            st.Damage = dmg0 / MaxLife; st.Healed = HealedThisFloor / MaxLife; HealedThisFloor = 0;
            Life = Math.Min(MaxLife, Life + R.BossHealAmount(MaxLife));
            var sk = _rng.Next(R.Skills);
            SkillLv[sk]++;
            BuyGreedy();
            if (Floor == R.Floors) { Won = true; Record(st); return; }
            if (Floor == stopAfterBoss) { StoppedAt = Floor; return; }
            var k0 = FarmKills; var t3 = Time;
            DoFarm();
            st.Farm = Time - t3; st.FarmKills = FarmKills - k0;
            Record(st);
        }
    }

    void Record(FloorStat st)
    {
        st.LifeOut = Life / MaxLife; st.Menace = Menace; st.Dps = Dps(_p);
        Floors.Add(st);
        if (Trace)
            Console.WriteLine($"f{Floor,2} [{TraitText(Traits[Floor])} | boss {TraitText(BossTrait[Floor])}] rooms {st.Room1 / 60:0.0}+{st.Room2 / 60:0.0} boss {st.Boss / 60:0.0} " +
                              $"farm {st.Farm / 60:0.0} ({st.FarmKills}) took {st.Damage * 100:0}% healed {st.Healed * 100:0}% life {Life / MaxLife * 100:0}% M {Menace:0.00} dps {Dps(_p):0} " +
                              $"passives: {string.Join(", ", Passives.Select(i => P.All[i].Name))}");
    }

    public static string TraitText(int mask) =>
        mask == 0 ? "-" : string.Join("+", Enumerable.Range(0, P.Traits).Where(t => P.Has(mask, t)).Select(t => P.TraitNames[t]));

    void Die(string where, int traits)
    {
        DeathFloor = Floor; DeathPlace = where; DeathTraits = traits;
        if (Trace) Console.WriteLine($"DEAD on floor {Floor}, {where} [{TraitText(traits)}], t {Time / 60:0} min, M {Menace:0.00}, passives: {string.Join(", ", Passives.Select(i => P.All[i].Name))}");
    }

    // ---- passives: an offer after each room
    void Pick(FightSpec nextFight, bool roomOne)
    {
        var offer = P.Offer(Pal, Passives, _rng.NextDouble);
        int choice;
        switch (_c.Picker.Kind)
        {
            case PickKind.Random: choice = offer[_rng.Next(offer.Length)]; break;
            case PickKind.Fixed:
            {
                int[] Mine(int[] o) => o.Where(id => P.All[id].Tag == _c.Picker.Tag).OrderByDescending(id => P.All[id].Rarity).ToArray();
                var mine = Mine(offer);
                if (mine.Length == 0 && _rerolls > 0) { _rerolls--; offer = P.Offer(Pal, Passives, _rng.NextDouble); mine = Mine(offer); }
                choice = mine.Length > 0 ? mine[0] : offer[_rng.Next(offer.Length)];
                break;
            }
            case PickKind.Thumb:
            {
                var next = Math.Min(R.Floors, Floor + 1);
                var traits = Traits[Floor] | BossTrait[Floor] | Traits[next] | BossTrait[next];
                var hurt = Floors.Count > 0 ? Floors[^1].Damage : 0.2;
                double Score(int id) => Sense.Score(id, Passives, traits, hurt);
                choice = offer.OrderByDescending(Score).First();
                if (Score(choice) < Sense.RerollBelow && _rerolls > 0)
                {
                    _rerolls--;
                    var again = P.Offer(Pal, Passives, _rng.NextDouble);
                    var c2 = again.OrderByDescending(Score).First();
                    if (Score(c2) > Score(choice)) choice = c2;
                }
                break;
            }
            default:
            {
                // smart: a player who knows how passives play. Each choice is tried with the build on practice fights
                // against what comes (this floor's next fight and the next floor's room, whose traits are shown one
                // floor ahead), so it weighs the traits and the build's chains at once; keeps the one that costs the
                // least life. Rerolls (when it has one) if no choice beats taking nothing.
                var tests = new[] { nextFight, Room(Math.Min(R.Floors, Floor + 1)) with { Traits = Traits[Math.Min(R.Floors, Floor + 1)] } };
                var baseCost = PracticeCost(-1, tests);
                (choice, var cost) = BestOf(offer, tests);
                if (cost >= baseCost && _rerolls > 0)
                {
                    _rerolls--;
                    var again = P.Offer(Pal, Passives, _rng.NextDouble);
                    var (c2, cost2) = BestOf(again, tests);
                    if (cost2 < cost) choice = c2;
                }
                break;
            }
        }
        Passives.Add(choice);
        if (!_practice) { foreach (var id in offer) Offered[id]++; Chosen[choice]++; }
    }
    public readonly int[] Offered = new int[P.All.Length];
    public readonly int[] Chosen = new int[P.All.Length];

    (int, double) BestOf(int[] offer, FightSpec[] tests)
    {
        var best = offer[0]; var bestCost = double.MaxValue;
        foreach (var id in offer)
        {
            var c = PracticeCost(id, tests);
            if (c < bestCost) { bestCost = c; best = id; }
        }
        return (best, bestCost);
    }

    /// <summary>Life (share of max) a practice copy loses clearing `tests` with passive `extra` added (-1 = none).</summary>
    double PracticeCost(int extra, FightSpec[] tests)
    {
        var sum = 0.0;
        foreach (var t in tests)
        {
            var r = CopyForPractice();
            if (extra >= 0) r.Passives.Add(extra);
            r.Life = 0.6 * r.MaxLife;
            var d = 0.0;
            r.Fight(t, 0, ref d);
            sum += r._practiceCost;
        }
        return sum;
    }

    double _practiceCost;

    /// <summary>One fight; false = died. `index` = 0, 1 (rooms) or 2 (boss) in the floor; `took` adds damage taken.</summary>
    public double HealedThisFloor;
    /// <summary>Damage the last room really dealt per second / the expected dps of the static numbers (see Fight).</summary>
    public double FarmPace = 1;

    bool Fight(FightSpec s, int index, ref double took)
    {
        var cb = _cb;
        var nuee = P.Has(s.Traits, P.Nuee);
        var count = s.Count * (nuee ? P.NueeTimes : 1);
        var hp = nuee ? s.Health / P.NueeTimes : s.Health;
        var goldEach = nuee ? s.Gold / P.NueeTimes : s.Gold;
        var startLife = Life;
        cb.Begin(Passives.ToArray(), Life, MaxLife, R.Click(ClickLv), CritMult, AllyBase, SkillLv, s.Traits, keepStacks: index > 0);
        cb.StartEnemy(hp, s.Hit, nuee ? hp : s.RefHealth, s.Ramp);
        var left = count;
        double tf = 0, hitTimer = 0, clickAcc = 0, allyAcc = 0, nextBuy = 1, zoneStart = cb.ZoneInterval(R.ZoneEvery), zoneLen = 0;
        bool zoneOn = false, caught = false;
        var catchP = _p.ZoneCatch > 0 ? Math.Min(1, _p.ZoneCatch + cb.ZoneCatchBonus()) : 0;
        var cap = _practice ? 240.0 : 6 * 3600.0;
        while (true)
        {
            // crit zones
            if (!zoneOn && tf >= zoneStart) { zoneOn = true; zoneLen = cb.ZoneLength(R.ZoneLasts); caught = _rng.NextDouble() < catchP; }
            if (zoneOn && tf >= zoneStart + zoneLen) { zoneOn = false; cb.ZoneEnd(caught); zoneStart += cb.ZoneInterval(R.ZoneEvery); }
            var inCaught = zoneOn && caught && tf - zoneStart >= React;
            // skills on cooldown (the player is there)
            if (_p.Cps > 0)
            {
                cb.UseSkill(R.SkillPowerStrike);
                cb.UseSkill(R.SkillFrenzy);
                if (cb.BlockCharges == 0) cb.UseSkill(R.SkillShield);
                if (cb.Life <= cb.MaxLife * (1 - R.SecondWindHeal)) cb.UseSkill(R.SkillSecondWind);
            }
            // clicks
            clickAcc += _p.Cps * Dt;
            while (clickAcc >= 1) { clickAcc -= 1; cb.Click(inCaught); if (cb.EnemyDown) break; }
            // allies, once per second
            allyAcc += Dt;
            if (allyAcc >= 1) { allyAcc -= 1; cb.AllyTick(inCaught); }
            // enemy hits
            hitTimer += Dt;
            if (hitTimer >= s.HitEvery && !cb.EnemyDown) { hitTimer -= s.HitEvery; var before = cb.Taken; cb.EnemyHit(s.Hit); took += cb.Taken - before; }
            cb.Advance(Dt);
            Time += Dt; tf += Dt;
            if (cb.Life <= 0 && !_practice) { Life = 0; return false; }
            if (cb.EnemyDown)
            {
                Gold += goldEach; Earned += goldEach;
                left--;
                if (left == 0) break;
                if (!_practice) Sync();
                cb.StartEnemy(hp, s.Hit, nuee ? hp : s.RefHealth, s.Ramp);
            }
            else if (tf >= nextBuy && !_practice) { nextBuy = tf + 1; Sync(); }
            if (tf > cap) break;
        }
        if (!_practice) HealedThisFloor += cb.Healed;
        // the farm is played like a room (same clicks, crits, skills and passives, but no hits taken): it kills at the
        // pace the last room showed, against the expected dps of the static numbers
        if (!_practice && index < 2 && tf > 0) FarmPace = Math.Clamp(cb.Dealt / tf / Math.Max(0.01, Dps(_p)), 0.5, 3.0);
        var bonus = cb.GoldBonus * goldEach;
        Gold += bonus; Earned += bonus;
        if (_practice)
        {
            var progress = (count - left + (left > 0 ? 1 - Math.Max(0, cb.EnemyHp) / cb.EnemyMax : 0)) / count;
            _practiceCost = (startLife - cb.Life) / MaxLife / Math.Max(0.05, progress) + (progress < 1 ? 1 : 0);
            return true;
        }
        Life = Math.Max(0, Math.Min(cb.Life, MaxLife));
        if (tf > cap) return false;
        BuyGreedy();
        return true;
    }

    /// <summary>Buys between hits and passes the new numbers to the fight.</summary>
    void Sync()
    {
        Life = _cb.Life;
        BuyGreedy();
        var c = _cb;
        c.Life = Math.Min(Life, MaxLife); c.MaxLife = MaxLife; c.BaseClick = R.Click(ClickLv); c.CritMult = CritMult; c.AllyDps = AllyBase;
    }

    // ---- farm
    void DoFarm()
    {
        switch (_c.Strategy.Mode)
        {
            case FarmMode.Never: return;
            case FarmMode.UntilFull: Farm(true, k => Life < MaxLife - 1e-9, 24 * 3600); return;
            case FarmMode.Minutes: Farm(true, k => true, _c.Strategy.Param * 60); return;
            case FarmMode.Gauge: Farm(true, k => GaugeNow(k) >= _c.Strategy.Param, 24 * 3600); return;
            case FarmMode.Overnight:
                if (Floor == _c.Strategy.AwayFloor)
                {
                    var t = Time;
                    Farm(false, k => true, _c.Strategy.AwayHours * 3600);
                    AwayTime += Time - t;
                    BuyGreedy();
                }
                Farm(true, k => GaugeNow(k) >= _c.Strategy.Param, 24 * 3600);
                return;
        }
    }

    /// <summary>Farms this floor (no damage taken, expected damage, passives off); `go(stayKills)` says when to go on.</summary>
    public int Farm(bool present, Func<int, bool> go, double maxSeconds, int stayStart = 0)
    {
        var start = Time;
        var kills = stayStart;
        var who = present ? _p : new PlayerModel("away", 0, 0);
        while (go(kills))
        {
            var dps = Dps(who) * (present ? FarmPace : 1);
            if (dps <= 0) { Time = start + maxSeconds; break; }
            var t = R.EnemyHealth(Floor, Menace, Pal) / dps;
            if (Time + t - start > maxSeconds) { Time = start + maxSeconds; break; }
            Time += t;
            var g = R.FarmKillGold(Floor, GoldMult, kills, Pal); Gold += g; Earned += g;
            FarmKills++; kills++;
            Life = Math.Min(MaxLife, Life + R.FarmHealAmount(MaxLife));
            if (present) BuyGreedy();
        }
        return kills - stayStart;
    }

    public double GaugeNow(int stayKills) => R.GaugeRatio(Floor, FarmKills, stayKills, Life, MaxLife, Earned, Pal);

    // ---- buying: best gain of ln(damage per second * max life) per gold, when affordable
    static double Strength(double dps, double maxLife) => Math.Log(Math.Max(dps, 0.01)) + Math.Log(maxLife);

    (int Option, double Cost) Best()
    {
        var dps = Dps(_p); var ml = MaxLife;
        var s0 = Strength(dps, ml);
        var best = -1; var bestCost = 0.0; var bestRate = 0.0;
        void Try(int option, double cost, double newDps, double newLife)
        {
            var rate = (Strength(newDps, newLife) - s0) / cost;
            if (rate > bestRate) { best = option; bestCost = cost; bestRate = rate; }
        }
        for (var i = 0; i < R.AlliesOpen(Floor); i++)
        {
            var c = R.AllyCost(i, Owned[i]);
            Owned[i]++; var d = Dps(_p); Owned[i]--;
            Try(i, c, d, ml);
        }
        { var c = R.ClickCost(ClickLv); ClickLv++; var d = Dps(_p); ClickLv--; Try(100, c, d, ml); }
        { var c = R.CritCost(CritLv); CritLv++; var d = Dps(_p); CritLv--; Try(101, c, d, ml); }
        Try(102, R.LifeCost(LifeLv), dps, ml * R.LifeStep);
        return (best, bestCost);
    }

    public void BuyGreedy()
    {
        for (var guard = 0; guard < 10_000; guard++)
        {
            var (o, cost) = Best();
            if (o < 0 || Gold < cost) return;
            Gold -= cost;
            if (o < 100) Owned[o]++;
            else if (o == 100) ClickLv++;
            else if (o == 101) CritLv++;
            else { var old = MaxLife; LifeLv++; Life = R.LifeAfterMaxChange(Life, old, MaxLife); }
        }
    }
}

sealed class Summary
{
    public RunConfig Config = null!;
    public List<Run> Runs = new();

    public const string Header = "player      strategy              win%  death floor (median, p10-p90)  run min (median)  farm kills  final M";

    public static Summary Of(RunConfig c, int seeds)
    {
        var runs = new Run[seeds];
        Parallel.For(0, seeds, i => { var r = new Run(c, 1000 + i); r.Play(); runs[i] = r; });
        return new Summary { Config = c, Runs = runs.ToList() };
    }

    static double Q(IList<double> v, double q)
    {
        if (v.Count == 0) return double.NaN;
        var a = v.OrderBy(x => x).ToList();
        return a[(int)Math.Clamp(Math.Round(q * (a.Count - 1)), 0, a.Count - 1)];
    }

    double Win => Runs.Count(r => r.Won) * 100.0 / Runs.Count;

    string Death()
    {
        var d = Runs.Where(r => !r.Won).Select(r => (double)r.DeathFloor).ToList();
        return d.Count == 0 ? "-" : $"{Q(d, 0.5):0} ({Q(d, 0.1):0}-{Q(d, 0.9):0})";
    }

    string Time()
    {
        var t = Runs.Where(r => r.Won).Select(r => (r.Time - r.AwayTime) / 60).ToList();
        return t.Count == 0 ? "-" : Q(t, 0.5).ToString("0");
    }

    public string Line() =>
        $"{Config.Player.Name,-11} {Config.Strategy.Name,-20} {Win,5:0}  {Death(),-30} {Time(),8}          {Runs.Average(r => (double)r.FarmKills),8:0}  {Runs.Average(r => r.Menace),7:0.00}";

    public string PalierLine()
    {
        var reach6 = Runs.Count(r => r.Won || r.DeathFloor >= 6) * 100.0 / Runs.Count;
        return $"{Config.Player.Name,-11} {Config.Palier,6}  {Win,4:0}  {reach6,7:0}%  {Death(),-30} {Time(),7}  {RoomAvg(1, 5),16:0.0}  {RoomAvg(6, 15),11:0.0}  {Runs.Average(r => r.Menace),7:0.00}";
    }

    /// <summary>Mean room length (minutes) on floors a..b, over the runs that cleared them.</summary>
    public double RoomAvg(int a, int b)
    {
        var v = Runs.SelectMany(r => r.Floors.Where((f, i) => i + 1 >= a && i + 1 <= b)).ToList();
        return v.Count == 0 ? double.NaN : v.Average(f => (f.Room1 + f.Room2) / 2) / 60;
    }

    public string BuildLine()
    {
        var killers = new int[P.Traits];
        foreach (var r in Runs.Where(r => !r.Won)) for (var t = 0; t < P.Traits; t++) if (P.Has(r.DeathTraits, t)) killers[t]++;
        var deaths = Math.Max(1, Runs.Count(r => !r.Won));
        var top = Enumerable.Range(0, P.Traits).OrderByDescending(t => killers[t]).Take(3).Select(t => $"{P.TraitNames[t]} {killers[t] * 100 / deaths}%");
        // lift: how much likelier a floor with the trait ends the run than an average floor (1 = no worse)
        var played = new int[P.Traits]; var floorsPlayed = 0;
        foreach (var r in Runs)
            for (var f = 1; f <= (r.Won ? R.Floors : r.DeathFloor); f++)
            {
                floorsPlayed++;
                var m = r.Traits[f] | r.BossTrait[f];
                for (var t = 0; t < P.Traits; t++) if (P.Has(m, t)) played[t]++;
            }
        var overall = Runs.Count(r => !r.Won) / (double)Math.Max(1, floorsPlayed);
        double Lift(int t) => played[t] == 0 || overall == 0 ? 0 : killers[t] / (double)played[t] / overall;
        var lifts = Enumerable.Range(0, P.Traits).OrderByDescending(Lift).Take(3).Select(t => $"{P.TraitNames[t]} x{Lift(t):0.0}");
        return $"{Config.Picker.Name,-18} {Win,5:0}  {Death(),-12} {string.Join(", ", top),-44} {string.Join(", ", lifts)}";
    }

    public string FloorTable()
    {
        var sb = new StringBuilder();
        sb.AppendLine("  floor  reached  room1  room2  boss  farm  kills  floor  hit   took  healed  life out  M     dps");
        for (var f = 1; f <= R.Floors; f++)
        {
            var st = Runs.Where(r => r.Floors.Count >= f).Select(r => r.Floors[f - 1]).ToList();
            if (st.Count == 0) break;
            double A(Func<FloorStat, double> g) => st.Average(g);
            var reached = Runs.Count(r => r.Won || r.DeathFloor >= f) * 100.0 / Runs.Count;
            sb.AppendLine($"  {f,5}  {reached,6:0}%  {A(s => s.Room1) / 60,5:0.0}  {A(s => s.Room2) / 60,5:0.0}  {A(s => s.Boss) / 60,4:0.0}  {A(s => s.Farm) / 60,4:0.0}  {A(s => s.FarmKills),5:0.0}  {A(s => s.Room1 + s.Room2 + s.Boss + s.Farm) / 60,5:0.0}  {A(s => s.Hit) * 100,4:0.0}%  {A(s => s.Damage) * 100,4:0}%  {A(s => s.Healed) * 100,5:0}%  {A(s => s.LifeOut) * 100,7:0}%  {A(s => s.Menace),4:0.00}  {A(s => s.Dps),6:0}");
        }
        return sb.ToString();
    }
}

static class Probes
{
    public static Run? PlayTo(Run run, int floor) { run.Play(1, floor); return run.StoppedAt == floor ? run : null; }

    /// <summary>Per floor: the green and orange phases of the farm after the boss, from the run's own life and from half life.</summary>
    public static void GaugePhases(PlayerModel p, int seeds)
    {
        for (var f = 1; f <= R.Floors - 1; f++)
        {
            var lifeIn = new double[seeds]; var g = new double[seeds]; var o = new double[seeds];
            var g50 = new double[seeds]; var o50 = new double[seeds]; var ok = new bool[seeds];
            Parallel.For(0, seeds, i =>
            {
                var cfg = new RunConfig(p, Strategies.Gauge(R.GaugeGreen), Pickers.Smart, 0);
                var a = PlayTo(new Run(cfg, 5000 + i), f);
                if (a == null) return;
                var b = PlayTo(new Run(cfg, 5000 + i), f)!;
                b.Life = 0.5 * b.MaxLife;
                lifeIn[i] = a.Life / a.MaxLife;
                foreach (var (r, isHalf) in new[] { (a, false), (b, true) })
                {
                    var t0 = r.Time;
                    var k = r.Farm(true, s => r.GaugeNow(s) >= R.GaugeGreen, 3600);
                    var t1 = r.Time;
                    r.Farm(true, s => r.GaugeNow(s) >= R.GaugeOrange, 3600, k); // carry on through orange
                    if (isHalf) { g50[i] = t1 - t0; o50[i] = r.Time - t1; } else { g[i] = t1 - t0; o[i] = r.Time - t1; }
                }
                ok[i] = true;
            });
            var n = ok.Count(x => x);
            if (n == 0) break;
            double S(double[] v) => Enumerable.Range(0, seeds).Where(i => ok[i]).Sum(i => v[i]) / n;
            Console.WriteLine($"{f,5}   {S(lifeIn) * 100,6:0}%  {S(g) / 60,5:0.0}  {S(o) / 60,6:0.0}   |            {S(g50) / 60,5:0.0}  {S(o50) / 60,6:0.0}");
        }
    }

    public static void Plateau(PlayerModel p)
    {
        var r = PlayTo(new Run(new RunConfig(p, Strategies.Gauge(R.GaugeGreen), Pickers.Smart, 0), 42), 3);
        if (r == null) { Console.WriteLine("  (died before floor 3)"); return; }
        var k0 = r.FarmKills; var g0 = r.Gold; var prev = 0.0; var stay = 0;
        Console.WriteLine($"  at start: M {r.Menace:0.00}, allies dps {r.AllyBase:0}");
        foreach (var h in new[] { 0.25, 1, 2, 4, 8, 16, 24 })
        {
            stay += r.Farm(false, s => true, (h - prev) * 3600, stay);
            prev = h;
            Console.WriteLine($"  after {h,5:0.##} h: {r.FarmKills - k0,4} kills, M {r.Menace,6:0.00}, gold earned {r.Gold - g0,8:0}, life {r.Life / r.MaxLife * 100:0}%");
        }
        r.BuyGreedy();
        r.Play(4);
        Console.WriteLine($"  coming back after 24 h: the run then {(r.Won ? "WINS" : $"dies on floor {r.DeathFloor} ({r.DeathPlace})")}");
    }

    /// <summary>A player playing `runs` runs in a row: win = next palier. Prints the palier reached (median over seeds).</summary>
    public static void Campaign(PlayerModel p, int runs, int seeds)
    {
        var reached = new int[seeds];
        var winsAt = new int[6]; var playedAt = new int[6];
        var lockObj = new object();
        Parallel.For(0, seeds, s =>
        {
            var pal = 0;
            for (var k = 0; k < runs; k++)
            {
                var r = new Run(new RunConfig(p, Strategies.Gauge(R.GaugeGreen), Pickers.Smart, pal), 100_000 + s * 1000 + k);
                r.Play();
                lock (lockObj) { if (pal <= 5) { playedAt[pal]++; if (r.Won) winsAt[pal]++; } }
                pal = R.NextPalier(pal, r.Won);
            }
            reached[s] = pal;
        });
        var sorted = reached.OrderBy(x => x).ToArray();
        Console.WriteLine($"  {p.Name,-11} after {runs} runs: palier median {sorted[seeds / 2]}, p10 {sorted[seeds / 10]}, p90 {sorted[seeds * 9 / 10]}; " +
                          $"runs played per palier 0..5: {string.Join(" ", playedAt.Select(x => (x / (double)seeds).ToString("0.0")))}");
    }
}
