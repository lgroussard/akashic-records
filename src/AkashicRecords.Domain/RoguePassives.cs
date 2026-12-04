namespace AkashicRecords.Domain;

/// <summary>One passive (« bonus ») of the catalogue: when `Trigger` happens (every `Every`-th time), `Effect` with
/// `Value` (and `Cap` for stacks). Trigger Static = always on. Texts are French and fit any theme.</summary>
public sealed class PassiveDef
{
    public int Id;
    public string Name = "";
    public int Rarity;
    public int Tag;
    public int Trigger;
    public int Every = 1;
    public int Effect;
    public double Value;
    public double Cap;
    public string Text = "";

    public PassiveDef(int id, string name, int rarity, int tag, int trigger, int every, int effect, double value, double cap, string text)
    {
        Id = id; Name = name; Rarity = rarity; Tag = tag; Trigger = trigger; Every = every; Effect = effect; Value = value; Cap = cap; Text = text;
    }
}

/// <summary>
/// Passives, enemy traits and offers (docs/ladder-rogue/PASSIVES.md). Pure, ported line for line to Kotlin.
/// Units: « coups » = the player's click damage at that moment (so effects scale with the run); life and shields are
/// shares of max life.
/// </summary>
public static class RoguePassives
{
    // ---- rarities
    public const int Common = 0, Rare = 1, Epic = 2, Legendary = 3;
    public static readonly string[] RarityNames = { "Commun", "Rare", "Épique", "Légendaire" };

    // ---- tags
    public const int Tags = 8;
    public const int Rythme = 0, Precision = 1, Vampire = 2, Rempart = 3, Epines = 4, Allie = 5, Rage = 6, Arcane = 7;
    public static readonly string[] TagNames = { "Rythme", "Précision", "Vampire", "Rempart", "Épines", "Allié", "Rage", "Arcane" };

    // ---- triggers (events of RogueCombat)
    public const int TStatic = 0, TManualHit = 1, TCrit = 2, TZoneMissed = 3, THeal = 4, TKill = 5, TDamageTaken = 6,
        TShieldBroken = 7, TSkillUsed = 8, TAllyHit = 9, TFightStart = 10, TLowLife = 11, TTick = 12, TBlock = 13;
    public const int Triggers = 14;
    /// <summary>Seconds between two Tick events.</summary>
    public const double TickEvery = 5.0;
    /// <summary>LowLife fires once per fight when life drops under this share.</summary>
    public const double LowLifeShare = 0.30;

    // ---- effects
    public const int EHeal = 0, EShield = 1, ENextHit = 2, EClickStack = 3, EAllyStack = 4, EAllyBuff = 5, ECooldown = 6,
        ECrits = 7, EDamage = 8, EGold = 9;
    // static effects (trigger Static)
    public const int SClick = 20, SAlly = 21, SCrit = 22, SZoneLonger = 23, SLife = 24, SArmor = 25, SCooldown = 26,
        SLowLifeClick = 27, SZoneSooner = 28, SFlag = 29;

    public const double ShieldCap = 0.5;        // shield at most 50 % of max life
    public const double NextHitCap = 10.0;      // next hit at most +1000 %
    public const int PendingCritCap = 12;
    public const double AllyBuffLasts = 5.0;
    public const int MaxChainDepth = 4;         // an effect's event can fire passives, at most 4 levels deep

    // ---- legendaries that change a mechanic (Effect = SFlag)
    public const int LCyclone = 9, LSangInverse = 14, LForteresse = 19, LMiroir = 24, LFrappeConjointe = 29, LRageEternelle = 34;
    public const double CycloneCatch = 0.25;    // + chance to catch a zone
    public const double CycloneLength = 2.0;    // zones last x2
    public const double SangInverseClicks = 8.0; // 1 % of max life healed = 8 coups to the enemy
    public const double MiroirTimes = 3.0;      // ripostes x3 and can crit
    public const double FrappeConjointeAllies = 1.5; // allies +50 % on top of their crits in caught zones
    public const double RageEternelleCap = 2.0; // stacks go twice as high

    public static readonly PassiveDef[] All =
    {
        // Rythme: manual hits
        new(0, "Cadence", Common, Rythme, TStatic, 1, SClick, 0.40, 0, "Coups manuels +40 %."),
        new(1, "Échauffement", Common, Rythme, TManualHit, 6, EClickStack, 0.03, 20, "Tous les 6 coups : coups +3 % (jusqu'à +60 %, le temps du combat)."),
        new(2, "Souffle du geste", Rare, Rythme, TManualHit, 15, EHeal, 0.002, 0, "Tous les 15 coups : rend 0,2 % de vie."),
        new(3, "Élan", Epic, Rythme, TKill, 1, ECrits, 6, 0, "Chaque ennemi vaincu : tes 6 coups suivants sont critiques."),
        new(4, "Transe", Legendary, Rythme, TManualHit, 30, ECrits, 4, 0, "Tous les 30 coups : les 4 coups suivants sont critiques."),
        // Précision: crits and zones
        new(5, "Œil vif", Common, Precision, TStatic, 1, SZoneLonger, 0.2, 0, "Les zones roses durent 0,2 s de plus."),
        new(6, "Coup précis", Common, Precision, TStatic, 1, SCrit, 1.0, 0, "Critiques ×1 de plus (×7 devient ×8)."),
        new(7, "Exécution", Rare, Precision, TCrit, 5, ECooldown, 1.0, 0, "Tous les 5 critiques : compétences −1 s."),
        new(8, "Double cible", Epic, Precision, TStatic, 1, SZoneSooner, 0.5, 0, "Une zone rose toutes les 3,5 s au lieu de 4."),
        new(9, "Œil du cyclone", Legendary, Precision, TStatic, 1, SFlag, 0, 0, "Les zones roses durent deux fois plus et se touchent plus facilement."),
        // Vampire: heals
        new(10, "Morsure", Common, Vampire, TCrit, 2, EHeal, 0.003, 0, "Tous les 2 critiques : rend 0,3 % de vie."),
        new(11, "Festin", Common, Vampire, TKill, 1, EHeal, 0.03, 0, "Chaque ennemi vaincu : rend 3 % de vie."),
        new(12, "Sang chaud", Rare, Vampire, THeal, 1, ENextHit, 2.0, 0, "Chaque soin : ton prochain coup +200 %."),
        new(13, "Soif", Epic, Vampire, THeal, 2, EClickStack, 0.05, 12, "Tous les 2 soins : coups +5 % (jusqu'à +60 %, le temps du combat)."),
        new(14, "Sang inversé", Legendary, Vampire, TStatic, 1, SFlag, 0, 0, "Tes soins blessent aussi l'ennemi : 1 % de vie rendu = 8 coups."),
        // Rempart: shields and blocks
        new(15, "Écorce", Common, Rempart, TFightStart, 1, EShield, 0.08, 0, "Début de combat : bouclier de 8 % de vie."),
        new(16, "Garde parfaite", Common, Rempart, TCrit, 4, EShield, 0.02, 0, "Tous les 4 critiques : bouclier +2 % de vie."),
        new(17, "Contre", Rare, Rempart, TBlock, 1, EDamage, 4, 0, "Chaque coup bloqué : riposte de 4 coups."),
        new(18, "Muraille", Epic, Rempart, TShieldBroken, 1, EHeal, 0.03, 0, "Quand ton bouclier cède : rend 3 % de vie."),
        new(19, "Forteresse", Legendary, Rempart, TStatic, 1, SFlag, 0, 0, "Les soins au-delà du maximum deviennent bouclier."),
        // Épines: damage taken
        new(20, "Ronces", Common, Epines, TDamageTaken, 1, EDamage, 1.0, 0, "Chaque coup reçu : riposte d'un coup."),
        new(21, "Peau dure", Common, Epines, TStatic, 1, SArmor, 0.15, 0, "Dégâts reçus −15 %."),
        new(22, "Rancœur", Rare, Epines, TDamageTaken, 3, ENextHit, 2.0, 0, "Tous les 3 coups reçus : ton prochain coup +200 %."),
        new(23, "Écho", Epic, Epines, TDamageTaken, 3, EShield, 0.04, 0, "Tous les 3 coups reçus : bouclier +4 % de vie."),
        new(24, "Miroir", Legendary, Epines, TStatic, 1, SFlag, 0, 0, "Tes ripostes triplent et sont critiques."),
        // Allié: allies
        new(25, "Renforts", Common, Allie, TStatic, 1, SAlly, 0.40, 0, "Alliés +40 %."),
        new(26, "Pillage", Common, Allie, TKill, 1, EGold, 0.25, 0, "Chaque ennemi vaincu : +25 % d'or."),
        new(27, "Relais", Rare, Allie, TAllyHit, 2, ENextHit, 2.0, 0, "Toutes les 2 frappes d'alliés : ton prochain coup +200 %."),
        new(28, "Meute", Epic, Allie, TCrit, 1, EAllyBuff, 2.0, 0, "Chaque critique : alliés +200 % pendant 5 s."),
        new(29, "Frappe conjointe", Legendary, Allie, TStatic, 1, SFlag, 0, 0, "Alliés +50 %, et ils frappent aussi les zones roses que tu touches (critiques)."),
        // Rage: missed zones, low life, damage taken
        new(30, "Colère", Common, Rage, TZoneMissed, 1, EClickStack, 0.10, 6, "Chaque zone ratée : coups +10 % (jusqu'à +60 %, le temps du combat)."),
        new(31, "Dos au mur", Common, Rage, TStatic, 1, SLowLifeClick, 1.0, 0, "Sous 50 % de vie : coups +100 %."),
        new(32, "Furie", Rare, Rage, TLowLife, 1, ECrits, 12, 0, "Sous 30 % de vie (une fois par combat) : 12 coups critiques."),
        new(33, "Vengeance", Epic, Rage, TDamageTaken, 2, EClickStack, 0.05, 12, "Tous les 2 coups reçus : coups +5 % (jusqu'à +60 %, le temps du combat)."),
        new(34, "Rage éternelle", Legendary, Rage, TStatic, 1, SFlag, 0, 0, "Tes cumuls montent deux fois plus haut et ne retombent plus entre les combats d'un étage."),
        // Arcane: skills
        new(35, "Concentration", Common, Arcane, TStatic, 1, SCooldown, 0.15, 0, "Compétences −15 % de recharge."),
        new(36, "Étincelle", Common, Arcane, TSkillUsed, 1, EDamage, 5, 0, "Chaque compétence lancée : 5 coups de dégâts."),
        new(37, "Flux", Rare, Arcane, TKill, 1, ECooldown, 1.0, 0, "Chaque ennemi vaincu : compétences −1 s."),
        new(38, "Résonance", Epic, Arcane, TSkillUsed, 1, EHeal, 0.002, 0, "Chaque compétence lancée : rend 0,2 % de vie."),
        new(39, "Tempête", Legendary, Arcane, TTick, 1, ECooldown, 1.0, 0, "Toutes les 5 s : compétences −1 s."),
    };

    /// <summary>Common and rare passives can be taken again (they add up); epic and legendary ones once per run.</summary>
    public static bool Repeatable(PassiveDef p) => p.Rarity <= Rare;

    // ---------------------------------------------------------------- offers

    /// <summary>Weight of a rarity in offers at `palier`: rarer passives get likelier with the palier.</summary>
    public static double RarityWeight(int rarity, int palier)
    {
        var p = Math.Min(palier, 5);
        return rarity switch { Common => 60 - 6 * p, Rare => 28 + 2 * p, Epic => 10 + 2 * p, _ => 2 + 2 * p };
    }

    /// <summary>Choices offered after each room: 3, 4 from palier 3.</summary>
    public static int OfferCount(int palier) => palier >= 3 ? 4 : 3;

    /// <summary>Rerolls of an offer per floor: none at palier 0-1, 1 from palier 2.</summary>
    public static int RerollsPerFloor(int palier) => palier >= 2 ? 1 : 0;

    /// <summary>
    /// An offer: OfferCount(palier) different passives, drawn by rarity weight (then evenly within the rarity), never an
    /// epic or legendary already owned. `next01` gives uniform numbers in [0, 1).
    /// </summary>
    public static int[] Offer(int palier, IList<int> owned, Func<double> next01)
    {
        var n = OfferCount(palier);
        var result = new List<int>();
        for (var guard = 0; result.Count < n && guard < 1000; guard++)
        {
            var total = 0.0;
            for (var r = Common; r <= Legendary; r++) total += RarityWeight(r, palier);
            var x = next01() * total;
            var rarity = Common;
            for (var r = Common; r <= Legendary; r++) { x -= RarityWeight(r, palier); if (x < 0) { rarity = r; break; } }
            var pool = new List<int>();
            foreach (var p in All)
                if (p.Rarity == rarity && !result.Contains(p.Id) && (Repeatable(p) || !owned.Contains(p.Id))) pool.Add(p.Id);
            if (pool.Count == 0) continue;
            result.Add(pool[Math.Min(pool.Count - 1, (int)(next01() * pool.Count))]);
        }
        return result.ToArray();
    }

    // ---------------------------------------------------------------- enemy traits

    public const int Traits = 8;
    public const int Blinde = 0, Regenerant = 1, Fuyant = 2, Epineux = 3, Enrage = 4, Nuee = 5, Bouclier = 6, Vampirique = 7;
    public static readonly string[] TraitNames = { "Blindé", "Régénérant", "Fuyant", "Épineux", "Enragé", "Nuée", "Bouclier", "Vampirique" };
    public static readonly string[] TraitTexts =
    {
        "Tes clics non critiques −90 % : seuls les critiques le blessent vraiment.",
        "Regagne 3 % de sa vie par seconde ; seul un de tes critiques l'arrête, 3 s. Un boss regagne autant qu'un ennemi de salle.",
        "Les zones roses durent 20 % de moins.",
        "Chaque clic de ta part hors d'une zone rose te renvoie 10 % d'un de ses coups.",
        "Ses coups +4 % par seconde passée contre lui : ne traîne pas.",
        "Trois fois plus d'ennemis, trois fois moins solides ; tes alliés frappent la nuée (+50 %).",
        "Un bouclier de 30 % de sa vie, qui revient toutes les 6 s : frappe fort pour le percer.",
        "Chaque coup qui te touche lui rend 8 % de sa vie (un boss : autant qu'un ennemi de salle).",
    };
    public const double BlindeNonCrit = 0.1;
    public const double RegenPerSecond = 0.03;
    public const double RegenPause = 3.0;       // a crit of the player stops the regeneration for 3 s
    public const double FuyantZone = 0.8;
    public const double EpineuxShare = 0.10;
    public const double EnragePerSecond = 0.04;
    public const int NueeTimes = 3;
    public const double NueeAllies = 1.5;
    public const double BouclierShare = 0.3, BouclierEvery = 6.0;
    public const double VampiriqueHeal = 0.08;

    /// <summary>Traits of a floor's room enemies: one from floor 4 (from floor 3 at palier 2+), two from floor
    /// max(6, 11 - palier).</summary>
    public static int TraitCount(int floor, int palier) =>
        (floor >= (palier >= 2 ? 3 : 4) ? 1 : 0) + (floor >= Math.Max(6, 11 - palier) ? 1 : 0);

    /// <summary>A boss has its own signature trait (on top of its floor's) from floor 3, from floor 1 at palier 3+.</summary>
    public static bool BossHasSignature(int floor, int palier) => floor >= (palier >= 3 ? 1 : 3);

    /// <summary>A floor's traits as a bit mask (bit t = trait t), `count` different ones.</summary>
    public static int RollTraits(int count, Func<double> next01, int exclude = 0)
    {
        var mask = 0;
        for (var guard = 0; Bits(mask) < count && guard < 100; guard++)
        {
            var t = Math.Min(Traits - 1, (int)(next01() * Traits));
            if ((exclude & (1 << t)) == 0) mask |= 1 << t;
        }
        return mask;
    }

    public static bool Has(int mask, int trait) => (mask & (1 << trait)) != 0;

    public static int Bits(int mask) { var n = 0; for (var m = mask; m != 0; m &= m - 1) n++; return n; }

    /// <summary>Sum of a static effect over owned passives (e.g. SClick: +0.4 = +40 %).</summary>
    public static double StaticSum(IList<int> owned, int effect)
    {
        var sum = 0.0;
        foreach (var id in owned) { var p = All[id]; if (p.Trigger == TStatic && p.Effect == effect) sum += p.Value; }
        return sum;
    }
}

/// <summary>
/// The fight core: one fight (a room's enemies or a boss), driven by the game (or the simulator) through events:
/// Begin, StartEnemy, Click, AllyTick, EnemyHit, ZoneEnd, UseSkill, Advance. It applies passives and traits and keeps
/// the state that changes during a fight. Pure; ported line for line to Kotlin.
///
/// Chains: an effect that causes an event (a heal, a shield breaking, a kill...) fires that event's passives. A chain
/// stops MaxChainDepth levels deep, and one passive fires at most once per chain, so it always ends.
/// </summary>
public sealed class RogueCombat
{
    // ---- set by Begin
    public int[] Passives = Array.Empty<int>();
    public double MaxLife, Life;
    public double BaseClick;      // the bought click (RogueMath.Click), without the allies' share: ClickValue adds
                                  // ClickShare * allies' damage per second * Allié static passives
    public double CritMult;       // before passives
    public double AllyDps;        // allies' damage per second before passives
    public int[] SkillLevel = new int[RogueMath.Skills];
    public int TraitMask;
    // static modifiers from passives
    public double ClickMult = 1, AllyMult = 1, CritBonus, ZoneBonus, ZoneSooner, Armor, CooldownMult = 1, LowLifeClick;
    public bool Cyclone, SangInverse, Forteresse, Miroir, FrappeConjointe, RageEternelle;

    // ---- changes during the fight
    public double Time, Shield, NextHitBonus, AllyBuffUntil, AllyBuffAmount, FrenzyUntil, TickTimer;
    public int PendingCrits, BlockCharges;
    public bool PowerArmed, LowLifeFired;
    /// <summary>Set by the fight from the run's legendaries: every damage to the enemy is multiplied by DamageTimes
    /// (Tueur de boss); the allies' strikes are critical while AllyCrit (Armée d'élite, a weak point lit).</summary>
    public double DamageTimes = 1;
    public bool AllyCrit;
    public double[] SkillReady = new double[RogueMath.Skills];
    public double[] Stacks = Array.Empty<double>();   // per owned passive (index in Passives)
    public int[] Counters = Array.Empty<int>();
    public double EnemyHp, EnemyMax, EnemyHitBase, EnemyTime, HitRamp;
    /// <summary>A room enemy's health on this floor: Régénérant and Vampirique heal in shares of it (a boss heals the
    /// same amount as a room enemy, so a smaller share of its own health).</summary>
    public double EnemyRef;
    public double RegenPausedUntil;
    /// <summary>Bouclier (trait): the enemy's shield, taken before its health, back to full every BouclierEvery s.</summary>
    public double EnemyShield, EnemyShieldTimer;
    /// <summary>Skills of the moment: Emballement and Ordre d'attaque until a time, Butin armed for the next kill,
    /// Point faible asked (the fight lights a zone), Contre-coup's hits counted and its armed click.</summary>
    public double OverdriveUntil, CommandUntil;
    public bool LootArmed, ExposeAsked, CounterArmed;
    public int CounterCount;
    /// <summary>Frappe chirurgicale (set by the fight): Coup puissant on a crit multiplies the crit.</summary>
    public bool PowerTimesCrit;
    /// <summary>The allies' damage dealt on Ordre d'attaque's clicks (the driver counts it as the allies').</summary>
    public double OrderDealt;
    public bool EnemyDown;
    // results the driver reads
    public int Kills;
    public double GoldBonus;      // in enemy golds (0.5 = half an enemy's gold)
    public double Dealt, Taken, Healed;

    int _depth;
    int _chain;
    int[] _firedInChain = Array.Empty<int>();

    /// <summary>Starts a fight: passives owned, life, the player's numbers, the fight's traits.</summary>
    public void Begin(int[] passives, double life, double maxLife, double baseClick, double critMult, double allyDps,
                      int[] skillLevel, int traitMask, bool keepStacks)
    {
        var oldStacks = Stacks;
        Passives = passives; Life = life; MaxLife = maxLife; BaseClick = baseClick; CritMult = critMult; AllyDps = allyDps;
        SkillLevel = skillLevel; TraitMask = traitMask;
        ClickMult = 1 + RoguePassives.StaticSum(passives, RoguePassives.SClick);
        AllyMult = 1 + RoguePassives.StaticSum(passives, RoguePassives.SAlly);
        CritBonus = RoguePassives.StaticSum(passives, RoguePassives.SCrit);
        ZoneBonus = RoguePassives.StaticSum(passives, RoguePassives.SZoneLonger);
        ZoneSooner = RoguePassives.StaticSum(passives, RoguePassives.SZoneSooner);
        Armor = Math.Min(0.6, RoguePassives.StaticSum(passives, RoguePassives.SArmor));
        CooldownMult = Math.Max(0.4, 1 - RoguePassives.StaticSum(passives, RoguePassives.SCooldown));
        LowLifeClick = RoguePassives.StaticSum(passives, RoguePassives.SLowLifeClick);
        Cyclone = Owns(RoguePassives.LCyclone); SangInverse = Owns(RoguePassives.LSangInverse);
        Forteresse = Owns(RoguePassives.LForteresse); Miroir = Owns(RoguePassives.LMiroir);
        FrappeConjointe = Owns(RoguePassives.LFrappeConjointe); RageEternelle = Owns(RoguePassives.LRageEternelle);
        // passives are only ever added at the end, so stack i still belongs to passive i after a pick
        Stacks = new double[passives.Length];
        if (keepStacks && RageEternelle)
            for (var i = 0; i < Math.Min(oldStacks.Length, Stacks.Length); i++) Stacks[i] = oldStacks[i];
        Counters = new int[passives.Length];
        _firedInChain = new int[passives.Length];
        Shield = 0; NextHitBonus = 0; PendingCrits = 0; BlockCharges = 0; LowLifeFired = false; PowerArmed = false;
        AllyBuffUntil = 0; FrenzyUntil = 0; OverdriveUntil = 0; CommandUntil = 0; ExposeAsked = false; TickTimer = 0; Kills = 0; GoldBonus = 0; Dealt = 0; Taken = 0; Healed = 0;
        Fire(RoguePassives.TFightStart, 0);
    }

    public bool Owns(int id) { foreach (var p in Passives) if (p == id) return true; return false; }

    /// <summary>A new enemy: its health, its hit, a room enemy's health on this floor (see EnemyRef) and how much its
    /// hits grow per second spent against it (a boss: RogueMath.BossRampPerSecond; rooms: 0).</summary>
    public void StartEnemy(double health, double hit, double roomEnemyHealth, double hitRamp = 0)
    {
        EnemyRef = roomEnemyHealth; HitRamp = hitRamp;
        EnemyMax = health; EnemyHp = health; EnemyHitBase = hit; EnemyTime = 0; EnemyDown = false; RegenPausedUntil = 0;
        EnemyShield = RoguePassives.Has(TraitMask, RoguePassives.Bouclier) ? RoguePassives.BouclierShare * health : 0;
        EnemyShieldTimer = 0;
    }

    // ---- numbers of the moment

    double StackSum(int effect)
    {
        var s = 0.0;
        for (var i = 0; i < Passives.Length; i++) if (RoguePassives.All[Passives[i]].Effect == effect) s += Stacks[i];
        return s;
    }

    /// <summary>One click's damage right now, before crit and next-hit bonus.</summary>
    public double ClickValue() =>
        (BaseClick + RogueMath.ClickShare * AllyDps * AllyMult) * (ClickMult + StackSum(RoguePassives.EClickStack) + (Life < 0.5 * MaxLife ? LowLifeClick : 0));

    public double Crit() => CritMult + CritBonus;

    public double ZoneLength(double baseLength) =>
        (baseLength + ZoneBonus) * (Cyclone ? RoguePassives.CycloneLength : 1) * (RoguePassives.Has(TraitMask, RoguePassives.Fuyant) ? RoguePassives.FuyantZone : 1);

    public double ZoneInterval(double baseEvery) => Math.Max(1.5, baseEvery - ZoneSooner);

    public double ZoneCatchBonus() => Cyclone ? RoguePassives.CycloneCatch : 0;

    public double AllyDamagePerSecond(bool zoneCaughtNow) =>
        AllyDps * (AllyMult + StackSum(RoguePassives.EAllyStack)) * (Time < AllyBuffUntil ? 1 + AllyBuffAmount : 1)
        * (Time < FrenzyUntil ? RogueMath.FrenzyTimes : 1)
        * (RoguePassives.Has(TraitMask, RoguePassives.Nuee) ? RoguePassives.NueeAllies : 1)
        * (FrappeConjointe ? RoguePassives.FrappeConjointeAllies * (zoneCaughtNow ? Crit() : 1) : 1)
        * (AllyCrit ? Crit() : 1);

    // ---- events from the driver

    /// <summary>A manual click on the enemy; `inCaughtZone` = inside a pink zone. Returns the damage dealt. An auto-clicker
    /// click (`auto`) leaves the stored one-shot bonuses (Frappe puissante, stored crits, next-hit bonus) to the player's
    /// own next click.</summary>
    public double Click(bool inCaughtZone, bool auto = false)
    {
        if (EnemyDown) return 0;
        var crit = inCaughtZone;
        if (!auto && PendingCrits > 0) { crit = true; PendingCrits--; }
        var d = ClickValue();
        // Frappe puissante does not stack with a crit: the higher of the two counts (Frappe chirurgicale: both).
        var power = !auto && PowerArmed;
        if (crit) d *= power ? (PowerTimesCrit ? Crit() * RogueMath.PowerStrikeTimes : Math.Max(Crit(), RogueMath.PowerStrikeTimes)) : Crit();
        else
        {
            if (RoguePassives.Has(TraitMask, RoguePassives.Blinde)) d *= RoguePassives.BlindeNonCrit;
            if (power) d *= RogueMath.PowerStrikeTimes;
        }
        if (!auto)
        {
            d *= 1 + NextHitBonus;
            NextHitBonus = 0;
            PowerArmed = false;
            // Contre-coup: charged by the enemy's hits, spent on the player's own click.
            if (CounterArmed) { d *= RogueMath.CounterAt(SkillLevel[RogueMath.SkillCounter]); CounterArmed = false; }
        }
        // Régénérant: only a crit stops it.
        if (crit) RegenPausedUntil = Time + RoguePassives.RegenPause;
        var dealt = HitEnemy(d);
        // Ordre d'attaque: every click also makes the allies strike.
        if (Time < CommandUntil && AllyDps > 0) OrderDealt += HitEnemy(RogueMath.CommandShare * AllyDamagePerSecond(false));
        // Épineux: only the player's own clicks outside a zone hurt (never the auto-clicker's).
        if (!auto && !crit && RoguePassives.Has(TraitMask, RoguePassives.Epineux)) { NewChain(); TakeDamage(RoguePassives.EpineuxShare * EnemyHitBase, false); }
        NewChain();
        Fire(RoguePassives.TManualHit, dealt);
        if (crit) { NewChain(); Fire(RoguePassives.TCrit, dealt); }
        CheckKill();
        return dealt;
    }

    /// <summary>The allies' strike, once per second.</summary>
    public void AllyTick(bool zoneCaughtNow)
    {
        if (EnemyDown || AllyDps <= 0) return;
        var dealt = HitEnemy(AllyDamagePerSecond(zoneCaughtNow));
        NewChain();
        Fire(RoguePassives.TAllyHit, dealt);
        CheckKill();
    }

    /// <summary>The enemy hits (its hit before Menace-free modifiers is EnemyHitBase; bosses pass their own).</summary>
    public void EnemyHit(double hit)
    {
        if (EnemyDown) return;
        hit *= 1 + (HitRamp + (RoguePassives.Has(TraitMask, RoguePassives.Enrage) ? RoguePassives.EnragePerSecond : 0)) * EnemyTime;
        // Contre-coup: every enemy hit (blocked or not) charges it.
        if (SkillLevel[RogueMath.SkillCounter] > 0 && !CounterArmed && ++CounterCount >= RogueMath.CounterHits) { CounterArmed = true; CounterCount = 0; }
        NewChain();
        if (BlockCharges > 0) { BlockCharges--; Fire(RoguePassives.TBlock, hit); return; }
        TakeDamage(hit, true);
        CheckKill();
    }

    /// <summary>A pink zone ended; `caught` = the player clicked it.</summary>
    public void ZoneEnd(bool caught)
    {
        if (caught) return;
        NewChain();
        Fire(RoguePassives.TZoneMissed, 0);
    }

    public bool SkillReadyNow(int s) => s != RogueMath.SkillCounter && SkillLevel[s] > 0 && Time >= SkillReady[s];

    /// <summary>Uses a skill if it is ready; true when used.</summary>
    public bool UseSkill(int s)
    {
        if (!SkillReadyNow(s)) return false;
        SkillReady[s] = Time + RogueMath.SkillCooldown(RogueMath.SkillBaseCooldown(s), SkillLevel[s]) * CooldownMult;
        NewChain();
        switch (s)
        {
            case RogueMath.SkillPowerStrike: PowerArmed = true; break;
            case RogueMath.SkillShield: BlockCharges = RogueMath.ShieldHits; break;
            case RogueMath.SkillSecondWind: Heal(RogueMath.SecondWindHeal * MaxLife); break;
            case RogueMath.SkillFrenzy: FrenzyUntil = Time + RogueMath.FrenzyLasts; break;
            case RogueMath.SkillOverdrive: OverdriveUntil = Time + RogueMath.OverdriveLasts; break;
            case RogueMath.SkillExpose: ExposeAsked = true; break;
            case RogueMath.SkillLoot: LootArmed = true; break;
            case RogueMath.SkillCommand: CommandUntil = Time + RogueMath.CommandLasts; break;
        }
        Fire(RoguePassives.TSkillUsed, 0);
        CheckKill();
        return true;
    }

    /// <summary>Time goes on: regeneration (Régénérant), Enragé's clock, Tick events.</summary>
    public void Advance(double dt)
    {
        Time += dt; EnemyTime += dt; TickTimer += dt;
        if (!EnemyDown && Time >= RegenPausedUntil && RoguePassives.Has(TraitMask, RoguePassives.Regenerant))
            EnemyHp = Math.Min(EnemyMax, EnemyHp + RoguePassives.RegenPerSecond * EnemyRef * dt);
        if (!EnemyDown && RoguePassives.Has(TraitMask, RoguePassives.Bouclier))
        {
            EnemyShieldTimer += dt;
            if (EnemyShieldTimer >= RoguePassives.BouclierEvery) { EnemyShieldTimer = 0; EnemyShield = RoguePassives.BouclierShare * EnemyMax; }
        }
        while (TickTimer >= RoguePassives.TickEvery) { TickTimer -= RoguePassives.TickEvery; NewChain(); Fire(RoguePassives.TTick, 0); }
        CheckKill();
    }

    // ---- inner workings

    double HitEnemy(double d)
    {
        if (EnemyDown || d <= 0) return 0;
        d *= DamageTimes;
        if (EnemyShield > 0) { var soak = Math.Min(EnemyShield, d); EnemyShield -= soak; d -= soak; if (d <= 0) return 0; }
        var dealt = Math.Min(d, EnemyHp); // what is past its health is lost
        EnemyHp -= dealt;
        Dealt += dealt;
        return dealt;
    }

    void CheckKill()
    {
        if (EnemyDown || EnemyHp > 0) return;
        EnemyDown = true;
        Kills++;
        NewChain();
        Fire(RoguePassives.TKill, 0);
    }

    void TakeDamage(double hit, bool fromEnemyHit)
    {
        hit *= 1 - Armor;
        var absorbed = Math.Min(Shield, hit);
        if (absorbed > 0)
        {
            Shield -= absorbed;
            if (Shield <= 1e-9) { Shield = 0; Fire(RoguePassives.TShieldBroken, absorbed); }
        }
        var rest = hit - absorbed;
        if (rest <= 0) { if (fromEnemyHit) Fire(RoguePassives.TBlock, hit); return; }
        Life -= rest;
        Taken += rest;
        if (fromEnemyHit && RoguePassives.Has(TraitMask, RoguePassives.Vampirique))
            EnemyHp = Math.Min(EnemyMax, EnemyHp + RoguePassives.VampiriqueHeal * EnemyRef);
        Fire(RoguePassives.TDamageTaken, rest);
        if (!LowLifeFired && Life < RoguePassives.LowLifeShare * MaxLife) { LowLifeFired = true; Fire(RoguePassives.TLowLife, 0); }
    }

    public void Heal(double amount)
    {
        if (amount <= 0) return;
        var real = Math.Min(amount, Math.Max(0, MaxLife - Life));
        var over = amount - real;
        Life += real;
        Healed += real;
        if (Forteresse && over > 0) Shield = Math.Min(RoguePassives.ShieldCap * MaxLife, Shield + over);
        if (real <= 0) return;
        if (SangInverse) HitEnemy(real / MaxLife * 100 * RoguePassives.SangInverseClicks * ClickValue());
        Fire(RoguePassives.THeal, real);
    }

    /// <summary>A new chain starts with each event from outside (not with events caused by effects).</summary>
    void NewChain() { if (_depth == 0) _chain++; }

    void Fire(int trigger, double amount)
    {
        if (_depth >= RoguePassives.MaxChainDepth) return;
        _depth++;
        for (var i = 0; i < Passives.Length; i++)
        {
            var p = RoguePassives.All[Passives[i]];
            if (p.Trigger != trigger) continue;
            if (_firedInChain[i] == _chain) continue; // once per chain
            Counters[i]++;
            if (Counters[i] < p.Every) continue;
            Counters[i] = 0;
            _firedInChain[i] = _chain;
            Apply(i, p);
        }
        _depth--;
    }

    void Apply(int i, PassiveDef p)
    {
        switch (p.Effect)
        {
            case RoguePassives.EHeal: Heal(p.Value * MaxLife); break;
            case RoguePassives.EShield: Shield = Math.Min(RoguePassives.ShieldCap * MaxLife, Shield + p.Value * MaxLife); break;
            case RoguePassives.ENextHit: NextHitBonus = Math.Min(RoguePassives.NextHitCap, NextHitBonus + p.Value); break;
            case RoguePassives.EClickStack:
            case RoguePassives.EAllyStack: Stacks[i] = Math.Min(p.Value * p.Cap * (RageEternelle ? RoguePassives.RageEternelleCap : 1), Stacks[i] + p.Value); break;
            case RoguePassives.EAllyBuff: AllyBuffUntil = Time + RoguePassives.AllyBuffLasts; AllyBuffAmount = Math.Max(AllyBuffAmount, p.Value); break;
            case RoguePassives.ECooldown: // Second souffle (the healing skill) is not hurried by passives
                for (var s = 0; s < SkillReady.Length; s++) if (s != RogueMath.SkillSecondWind) SkillReady[s] -= p.Value;
                break;
            case RoguePassives.ECrits: PendingCrits = Math.Min(RoguePassives.PendingCritCap, PendingCrits + (int)p.Value); break;
            case RoguePassives.EDamage:
            {
                var d = p.Value * ClickValue();
                if (Miroir && p.Tag == RoguePassives.Epines || Miroir && p.Trigger == RoguePassives.TBlock) d *= RoguePassives.MiroirTimes * Crit();
                HitEnemy(d);
                CheckKill();
                break;
            }
            case RoguePassives.EGold: GoldBonus += p.Value; break;
        }
    }
}
