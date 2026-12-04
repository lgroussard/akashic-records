using System.Globalization;

namespace AkashicRecords.Domain;

/// <summary>
/// One "Ladder" game (table LadderGame). Subject = the sentence its stages come from, ToolTheme = the sentence its
/// tools come from, Currency = the name shown for its points. State = <see cref="LadderState"/> as JSON (one column,
/// so the sync carries the whole economy as one value: two devices never mix one's balance with the other's tools).
/// </summary>
public sealed class LadderGame
{
    public int Id { get; set; }
    public string Subject { get; set; } = "";
    public string ToolTheme { get; set; } = "";
    public string Currency { get; set; } = "";
    public string State { get; set; } = "";
    /// <summary>1 for the game being played; older games stay for their pictures.</summary>
    public bool IsCurrent { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

/// <summary>A game's settings kept under a name (« Parties enregistrées »), to start the same kind of game again in one
/// touch: the pictures' subject, the allies' theme, the weak points (empty: the AI chooses). Synced like the games.</summary>
public sealed class LadderPreset
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string Subject { get; set; } = "";
    public string ToolTheme { get; set; } = "";
    public string Hint { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

/// <summary>One of the 15 stages (Position 1..15) of a game's subject: a short name and what its picture shows.</summary>
public sealed class LadderStage
{
    public int Id { get; set; }
    public int GameId { get; set; }
    public int Position { get; set; }
    public string Name { get; set; } = "";
    public string Picture { get; set; } = "";
    /// <summary>The run (LadderShot.Round) these stages belong to; 0 for older games.</summary>
    public int Round { get; set; }
    /// <summary>Roguelike: the floor's two enemies, JSON [{"name","look"}x2] (see LadderPrompts.Enemies); "" for older games.</summary>
    public string Enemies { get; set; } = "";
}

/// <summary>A tool of a game: tier (0, 1, …), position in its tier (0..TierSize-1), name, the icon's description and
/// its stored file ("" until made). Its global index (owned counts, cost, output) is Tier * TierSize + Position.</summary>
public sealed class LadderTool
{
    public int Id { get; set; }
    public int GameId { get; set; }
    public int Tier { get; set; }
    public int Position { get; set; }
    public string Name { get; set; } = "";
    public string Icon { get; set; } = "";
    public string IconPath { get; set; } = "";
    public int Index => Tier * LadderMath.TierSize + Position;
}

/// <summary>A picture of a round: stage 1 made from text, each next one an edit of the one before.</summary>
public sealed class LadderShot
{
    public int Id { get; set; }
    public int GameId { get; set; }
    public int Round { get; set; }
    public int Stage { get; set; }
    public string ImagePath { get; set; } = "";
    /// <summary>Roguelike: the picture's weak points (pink zones), JSON [[x1,y1,x2,y2],...] in 0..1000; "" until found.</summary>
    public string Zones { get; set; } = "";
    public DateTime CreatedAt { get; set; }
}

/// <summary>
/// The economy of a game at one instant (<see cref="AsOf"/>, UTC). Everything else is derived from it and the time:
/// a device opening the game advances it from AsOf to now (<see cref="LadderMath.Advance"/>), so two devices working
/// from the same synced state agree, and none counts the same seconds twice.
/// JSON (LadderGame.State, the phone reads and writes the same):
/// {"v":1,"asOf":"2026-12-03T10:00:00.0000000Z","balance":0.0,"earned":0.0,"roundEarned":0.0,"round":0,
///  "memoire":0,"clicks":0,"owned":[0,0,...]}
/// </summary>
public sealed class LadderState
{
    public DateTime AsOf { get; set; }
    /// <summary>What can be spent.</summary>
    public double Balance { get; set; }
    /// <summary>Everything ever earned (the score).</summary>
    public double Earned { get; set; }
    /// <summary>Earned since the current round started: drives the stages.</summary>
    public double RoundEarned { get; set; }
    /// <summary>Rounds completed (0 during the first one).</summary>
    public int Round { get; set; }
    /// <summary>« Mémoire » points: the income multiplier.</summary>
    public long Memoire { get; set; }
    public long Clicks { get; set; }
    /// <summary>Owned count per tool global index (missing = 0).</summary>
    public List<int> Owned { get; set; } = new();

    public int OwnedOf(int index) => index < Owned.Count ? Owned[index] : 0;

    public LadderState Copy() => new()
    {
        AsOf = AsOf, Balance = Balance, Earned = Earned, RoundEarned = RoundEarned, Round = Round,
        Memoire = Memoire, Clicks = Clicks, Owned = new List<int>(Owned),
    };

    public static LadderState New(DateTime utcNow) => new() { AsOf = utcNow };

    // ---- JSON by hand: no serializer differences between the PC and the phone, invariant numbers.

    public string ToJson()
    {
        static string N(double d) => double.IsFinite(d) ? d.ToString("R", CultureInfo.InvariantCulture) : "0";
        return "{\"v\":1,\"asOf\":\"" + AsOf.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'", CultureInfo.InvariantCulture) +
               "\",\"balance\":" + N(Balance) + ",\"earned\":" + N(Earned) + ",\"roundEarned\":" + N(RoundEarned) +
               ",\"round\":" + Round.ToString(CultureInfo.InvariantCulture) + ",\"memoire\":" + Memoire.ToString(CultureInfo.InvariantCulture) +
               ",\"clicks\":" + Clicks.ToString(CultureInfo.InvariantCulture) +
               ",\"owned\":[" + string.Join(",", Owned.Select(o => o.ToString(CultureInfo.InvariantCulture))) + "]}";
    }

    /// <summary>Reads the JSON; anything missing or unreadable gives a fresh state at `fallbackNow`.</summary>
    public static LadderState FromJson(string? json, DateTime fallbackNow)
    {
        if (string.IsNullOrWhiteSpace(json)) return New(fallbackNow);
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            var r = doc.RootElement;
            double D(string k) => r.TryGetProperty(k, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.Number ? v.GetDouble() : 0;
            long L(string k) => r.TryGetProperty(k, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.Number ? (long)v.GetDouble() : 0;
            var asOf = r.TryGetProperty("asOf", out var a) && a.ValueKind == System.Text.Json.JsonValueKind.String
                && DateTime.TryParse(a.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var at)
                ? DateTime.SpecifyKind(at, DateTimeKind.Utc) : fallbackNow;
            var owned = new List<int>();
            if (r.TryGetProperty("owned", out var o) && o.ValueKind == System.Text.Json.JsonValueKind.Array)
                foreach (var e in o.EnumerateArray()) owned.Add(e.ValueKind == System.Text.Json.JsonValueKind.Number ? Math.Max(0, (int)e.GetDouble()) : 0);
            return new LadderState
            {
                AsOf = asOf, Balance = Math.Max(0, D("balance")), Earned = Math.Max(0, D("earned")), RoundEarned = Math.Max(0, D("roundEarned")),
                Round = (int)Math.Max(0, L("round")), Memoire = Math.Max(0, L("memoire")), Clicks = Math.Max(0, L("clicks")), Owned = owned,
            };
        }
        catch (System.Text.Json.JsonException) { return New(fallbackNow); }
    }
}

/// <summary>
/// The game's arithmetic, pure (no clock, no storage, no UI): written to be ported line for line to Kotlin
/// (android .../ladder/LadderMath.kt): same constants, same formulas, doubles everywhere, the same order of operations.
///
/// Formulas (i = tool global index, n = owned of tool i, r = rounds completed, k = stage 1..15, m = Mémoire):
///   cost(i, n)        = Cost0 * CostStep^i * CostGrowth^n
///   output(i)         = Rate0 * RateStep^i                                 per second per unit
///   multiplier        = 1 + MemoireBonus * m
///   income            = (BaseIncome + Σ n_i * output(i)) * multiplier      per second
///   click             = (ClickBase + ClickShare * income)                  per click
///   threshold(r, 1)   = 0;  threshold(r, k) = StageBase * StageStep^(k-2) * RoundStep^r   (roundEarned needed)
///   stageReached      = the highest k with roundEarned >= threshold(r, k)
///   memoireGain       = max(1, floor(MemoirePerRound * sqrt(roundEarned / threshold(r, 15))))
///   auto-buy          = the cheapest next unit among the tools that exist (ties: the lower index)
///   offline           = at most OfflineCap seconds are counted when a device opens the game
/// </summary>
public static class LadderMath
{
    public const int Stages = 15;
    public const int TierSize = 5;

    public const double BaseIncome = 1.0;
    public const double Cost0 = 15.0;
    public const double CostStep = 10.0;
    public const double CostGrowth = 1.15;
    public const double Rate0 = 0.5;
    public const double RateStep = 10.0;
    public const double MemoireBonus = 0.02;
    public const double ClickBase = 1.0;
    public const double ClickShare = 0.05;
    public const double StageBase = 60.0;
    public const double StageStep = 2.6;
    public const double RoundStep = 1000.0;
    public const double MemoirePerRound = 10.0;
    public const double OfflineCap = 24 * 3600.0;

    /// <summary>Purchases made by one <see cref="Advance"/> at most (a very long absence cannot loop forever).</summary>
    public const int MaxPurchasesPerAdvance = 100_000;

    public static double Cost(int index, int owned) => Cost0 * Math.Pow(CostStep, index) * Math.Pow(CostGrowth, owned);

    public static double Output(int index) => Rate0 * Math.Pow(RateStep, index);

    public static double Multiplier(LadderState s) => 1.0 + MemoireBonus * s.Memoire;

    /// <summary>Income per second with `toolCount` tools existing (the owned counts of others are ignored).</summary>
    public static double Income(LadderState s, int toolCount)
    {
        var sum = BaseIncome;
        for (var i = 0; i < toolCount; i++) sum += s.OwnedOf(i) * Output(i);
        return sum * Multiplier(s);
    }

    public static double ClickValue(LadderState s, int toolCount) => ClickBase + ClickShare * Income(s, toolCount);

    public static double Threshold(int round, int stage) =>
        stage <= 1 ? 0.0 : StageBase * Math.Pow(StageStep, stage - 2) * Math.Pow(RoundStep, round);

    public static int StageReached(LadderState s)
    {
        var k = 1;
        while (k < Stages && s.RoundEarned >= Threshold(s.Round, k + 1)) k++;
        return k;
    }

    /// <summary>Share (0..1) of the way from the reached stage to the next one (1 at the last stage).</summary>
    public static double StageProgress(LadderState s)
    {
        var k = StageReached(s);
        if (k >= Stages) return 1.0;
        double from = Threshold(s.Round, k), to = Threshold(s.Round, k + 1);
        return Math.Clamp((s.RoundEarned - from) / (to - from), 0.0, 1.0);
    }

    public static long MemoireGain(LadderState s) =>
        Math.Max(1L, (long)Math.Floor(MemoirePerRound * Math.Sqrt(s.RoundEarned / Threshold(s.Round, Stages))));

    /// <summary>The next automatic purchase: (index, cost), or (-1, 0) when no tool exists.</summary>
    public static (int Index, double Cost) Cheapest(LadderState s, int toolCount)
    {
        var best = -1;
        var bestCost = 0.0;
        for (var i = 0; i < toolCount; i++)
        {
            var c = Cost(i, s.OwnedOf(i));
            if (best < 0 || c < bestCost) { best = i; bestCost = c; }
        }
        return (best, bestCost);
    }

    /// <summary>Buys one unit of tool `index` if the balance allows; true when bought.</summary>
    public static bool Buy(LadderState s, int index)
    {
        var c = Cost(index, s.OwnedOf(index));
        if (s.Balance < c) return false;
        s.Balance = Math.Max(0.0, s.Balance - c);
        while (s.Owned.Count <= index) s.Owned.Add(0);
        s.Owned[index]++;
        return true;
    }

    private static void Earn(LadderState s, double amount)
    {
        s.Balance += amount;
        s.Earned += amount;
        s.RoundEarned += amount;
    }

    /// <summary>A click: adds <see cref="ClickValue"/>; returns it.</summary>
    public static double Click(LadderState s, int toolCount)
    {
        var v = ClickValue(s, toolCount);
        Earn(s, v);
        s.Clicks++;
        return v;
    }

    /// <summary>
    /// Moves the state `seconds` forward (income, and with `autoBuy` the cheapest purchase as soon as it is affordable,
    /// at the exact second it becomes so). AsOf moves by the same amount. Returns the number of purchases.
    /// </summary>
    public static int Advance(LadderState s, int toolCount, double seconds, bool autoBuy = true)
    {
        if (!(seconds > 0)) return 0;
        var remaining = seconds;
        var bought = 0;
        while (bought < MaxPurchasesPerAdvance)
        {
            var rate = Income(s, toolCount);
            if (autoBuy && toolCount > 0)
            {
                var (index, cost) = Cheapest(s, toolCount);
                if (s.Balance >= cost) { Buy(s, index); bought++; continue; }
                if (rate > 0)
                {
                    var wait = (cost - s.Balance) / rate;
                    if (wait <= remaining)
                    {
                        Earn(s, rate * wait);
                        remaining -= wait;
                        if (s.Balance < cost) s.Balance = cost; // rounding: the wait was computed to reach it exactly
                        Buy(s, index);
                        bought++;
                        continue;
                    }
                }
            }
            Earn(s, rate * remaining);
            remaining = 0;
            break;
        }
        if (remaining > 0) Earn(s, Income(s, toolCount) * remaining); // purchase cap reached: the rest at the last rate
        s.AsOf = s.AsOf.AddTicks((long)Math.Round(seconds * TimeSpan.TicksPerSecond));
        return bought;
    }

    /// <summary>
    /// Brings the state to `utcNow`: the time since AsOf (never negative, at most <see cref="OfflineCap"/>) times
    /// `speed` (1 in normal play; a test may speed time up) is played, then AsOf = utcNow. Returns the seconds played.
    /// </summary>
    public static double CatchUp(LadderState s, int toolCount, DateTime utcNow, double speed = 1.0, bool autoBuy = true)
    {
        var elapsed = (utcNow - s.AsOf).TotalSeconds;
        var played = Math.Min(Math.Max(0.0, elapsed), OfflineCap) * Math.Max(0.0, speed);
        Advance(s, toolCount, played, autoBuy);
        s.AsOf = utcNow;
        return played;
    }

    /// <summary>
    /// A new game does not run until what it shows is there: the 15 stages written, the first picture made and the
    /// first tier of tools named with all their icons. Until then no time is played (AsOf stays now), no click, no
    /// purchase. A game already under way (a round closed, anything earned) is never stopped again.
    /// </summary>
    public static bool Ready(LadderState s, int stagesWritten, bool firstPicture, int firstTierNamed, int firstTierIcons) =>
        s.Round > 0 || s.Earned > 0 ||
        (stagesWritten >= Stages && firstPicture && firstTierNamed >= TierSize && firstTierIcons >= TierSize);

    /// <summary>While not <see cref="Ready"/>: the state waits at `utcNow`, nothing is played.</summary>
    public static void Wait(LadderState s, DateTime utcNow) => s.AsOf = utcNow;

    /// <summary>True when the round can close: its last stage is reached and its last picture is there.</summary>
    public static bool RoundComplete(LadderState s, bool lastPictureReady) => StageReached(s) >= Stages && lastPictureReady;

    /// <summary>Closes the round: Mémoire gained, next round from stage 1. Balance, score and tools are kept.</summary>
    public static long CloseRound(LadderState s)
    {
        var gain = MemoireGain(s);
        s.Memoire += gain;
        s.Round++;
        s.RoundEarned = 0;
        return gain;
    }

    /// <summary>How many tool tiers the game should have now: one per round played, the current one included.</summary>
    public static int TiersWanted(LadderState s) => s.Round + 1;

    /// <summary>Which stage's picture to show: the highest reached stage whose picture exists, the chain being
    /// unbroken from stage 1 (`ready` = stages with a picture this round). 0 = none yet.</summary>
    public static int ShownStage(LadderState s, ISet<int> ready)
    {
        var reached = StageReached(s);
        var shown = 0;
        for (var k = 1; k <= reached && ready.Contains(k); k++) shown = k;
        return shown;
    }

    /// <summary>The next picture to make this round (the chain: stage k needs k-1), looking `ahead` stages past the
    /// reached one; 0 when nothing is needed.</summary>
    public static int NextPictureToMake(LadderState s, ISet<int> ready, int ahead = 2)
    {
        var limit = Math.Min(Stages, StageReached(s) + ahead);
        for (var k = 1; k <= limit; k++)
            if (!ready.Contains(k)) return k;
        return 0;
    }

    /// <summary>A number as shown: "1 234", "12,3 k", "4,56 M", "7,89 Md", then 1,23e15.</summary>
    public static string Format(double v)
    {
        var fr = CultureInfo.GetCultureInfo("fr-FR");
        v = Math.Floor(Math.Max(0, v) * 10) / 10;
        if (v < 10) return v.ToString("0.#", fr);
        if (v < 10_000) return Math.Floor(v).ToString("#,0", fr).Replace(' ', ' ').Replace(' ', ' ');
        string[] units = ["k", "M", "Md", "Bn", "Bd", "Tn"];
        if (v >= 1e21) return v.ToString("0.00e0", fr);
        var u = -1;
        while (v >= 1000 && u < units.Length - 1) { v /= 1000; u++; }
        return v.ToString(v < 100 ? "0.##" : "0.#", fr) + " " + units[u];
    }
}
