using System.Globalization;

namespace AkashicRecords.Domain;

/// <summary>
/// The base (docs/base/RULES.md): a museum to run (HomeBase.Museum.cs) and defend. Pictures in the hall (Wall) give bonuses; those on display are what thieves go for;
/// those in the safe cannot be taken; the rest is the reserve. One game of its own kind, LadderGame.State as JSON. Attacks count
/// finished games, never time. Pure; the phone's HomeBase.kt is the same line for line: change both.
/// </summary>
public sealed partial class HomeBase
{
    public const string Kind = "base";
    public const string Mark = GameState.Start + Kind + "\"";
    public const int WallPlaces = 5, SafeStart = 3, WallsForce = 10, GuardsForce = 25, LeastExposed = 3;
    private const int EventsKept = 12;
    /// <summary>What a picture on the wall brings: its kind is drawn from its file name, its size from its rank.</summary>
    public const int Luck = 0, Slow = 1, Strength = 2, Income = 3, Bonuses = 4;
    /// <summary>What happened: an attack that failed, a picture stolen, one back; visitors (Path: "games/coins/wages"), the staff gone
    /// unpaid, an order too late, a relic (Path: its number), coins of an expedition (Path), a copy stolen instead, someone out of their frames (Path: the name),
    /// a special sale that went by without the player (Path: how many lots).</summary>
    public const int Held = 0, Lost = 1, Back = 2, Visited = 3, Left = 4, Expired = 5, Relic = 6, Climbed = 7, Copied = 8, Embodied = 9, SaleMissed = 10;

    public sealed record Event(int What, string Rank, string Path);
    /// <summary>A lost picture: stolen from the base, or held by the chess.</summary>
    public sealed record Missing(string Path, string Rank, bool Stolen);

    private static readonly int[] Units = { 1, 2, 4, 3 };

    public ulong Seed { get; private set; }
    public int Step { get; private set; }
    /// <summary>Attacks begin once the base has been opened.</summary>
    public bool Opened { get; private set; }
    /// <summary>What the base spent and earned.</summary>
    public int Purse { get; private set; }
    public int SafePlaces { get; private set; } = SafeStart;
    public int Walls { get; private set; }
    public bool Guards { get; private set; }
    /// <summary>When the next attack comes, and when the next special sale opens and closes (Unix time, seconds; 0: not known yet).
    /// They come at their hour, the player there or not: Settle catches up.</summary>
    public long NextAttack { get; private set; }
    public long SaleOpens { get; private set; }
    public long SaleCloses { get; private set; }
    /// <summary>The special sales there were.</summary>
    public int SaleTurn { get; private set; }
    public int Attacks { get; private set; }
    /// <summary>The events not read yet.</summary>
    public int Unread { get; private set; }
    /// <summary>What was already counted: finished games, victories by rank, sales whose lost lot was given back.</summary>
    public int Finished { get; private set; }
    public int[] Victories { get; private set; } = new int[5];
    public List<long> Sales { get; } = new();
    public List<string> Safe { get; } = new();
    public List<string> Wall { get; } = new();
    public List<string> Traps { get; } = new();
    public List<Missing> Stolen { get; } = new();
    public List<Event> Events { get; } = new();

    public static HomeBase New(ulong seed, Tally now)
    {
        var b = new HomeBase { Seed = seed & 0x1FFFFFFFFFFFFF, Finished = now.Finished, Victories = now.Victories.ToArray(), Climb = now.Climb, Summits = now.Summits };
        b.Sales.AddRange(now.Sales.Select(s => s.Seed));
        return b;
    }

    public static int RankIndex(string rank) => Math.Clamp("DCBAS".IndexOf(rank, StringComparison.Ordinal), 0, 4);
    private static int Value(string rank) => RankIndex(rank) is 4 ? 6 : RankIndex(rank) + 1;
    public static int TrapPrice(string rank) => rank switch { "D" => 150, "C" => 250, "B" => 400, _ => 600 };
    public static bool CanTrap(string rank) => rank != "S"; // the chess never take an S

    public static int BonusKind(string path)
    {
        var h = 2166136261u;
        foreach (var c in path) h = (h ^ c) * 16777619u;
        return (int)((h >> 8) % Bonuses);
    }

    public static int BonusSize(string path, string rank) => Value(rank) * Units[BonusKind(path)];

    /// <summary>What the wall gives of one kind, counting only the pictures still in the collection.</summary>
    public int Bonus(int kind, IReadOnlyList<CollectedPicture> collection) =>
        collection.Where(c => Wall.Contains(c.Shot.ImagePath) && BonusKind(c.Shot.ImagePath) == kind).Sum(c => BonusSize(c.Shot.ImagePath, c.Rank));

    // ------------------------------------------------------------------ what the player does

    public void Open()
    {
        if (Opened && Unread == 0) return;
        Opened = true;
        Unread = 0;
        Step++;
    }

    /// <summary>Puts a picture in a room (<see cref="Hall"/>, 1…), in the safe, or back in the reserve; false when there is no place.</summary>
    public bool Put(string path, int place, IReadOnlyList<CollectedPicture> collection)
    {
        // A picture that is no longer there leaves its place.
        bool Gone(string p) => collection.All(c => c.Shot.ImagePath != p);
        Wall.RemoveAll(Gone);
        Safe.RemoveAll(Gone);
        foreach (var room in Rooms) room.RemoveAll(Gone);
        if (place >= Hall && PlaceOf(path) == Reserve && Crates(collection).Contains(path)) return false; // in a crate
        var to = place switch { Hall => Wall, InSafe => Safe, Reserve => null, _ => place <= Rooms.Count ? Rooms[place - 1] : null };
        var places = place switch { Hall => HallPlaces, InSafe => SafeTotal, _ => RoomPlaces };
        if (Gone(path) || place > Rooms.Count || (to is not null && !to.Contains(path) && to.Count >= places)) return false;
        Leave(path);
        Safe.Remove(path);
        to?.Add(path);
        Step++;
        return true;
    }

    /// <summary>What the next one costs, or 0 while the house must grow first.</summary>
    public int SafePrice => SafePlaces < SafeAllowed ? 100 + 50 * (SafePlaces - SafeStart) : 0;
    public int WallsPrice => Walls < WallsAllowed ? 10 * (Walls + 2) * (Walls + 3) : 0;
    public int GuardsPrice => 40 + 10 * Rooms.Count;

    private bool Pay(int price, int coins)
    {
        if (price <= 0 || price > coins) return false;
        Purse -= price;
        Step++;
        return true;
    }

    public bool BuySafe(int coins)
    {
        if (!Pay(SafePrice, coins)) return false;
        SafePlaces++;
        return true;
    }

    public bool BuyWalls(int coins)
    {
        if (!Pay(WallsPrice, coins)) return false;
        Walls++;
        return true;
    }

    public bool BuyGuards(int coins)
    {
        if (Guards || !Announced || !Pay(GuardsPrice, coins)) return false;
        Guards = true;
        return true;
    }

    public bool BuyTrap(string path, string rank, int coins)
    {
        if (!CanTrap(rank) || Traps.Contains(path) || !Pay(TrapPrice(rank), coins)) return false;
        Traps.Add(path);
        return true;
    }

    /// <summary>The chess took the bait: the trap is spent.</summary>
    public bool TrapUsed(string path)
    {
        if (!Traps.Remove(path)) return false;
        Step++;
        return true;
    }

    // ------------------------------------------------------------------ attacks

    public bool Announced => Opened && NextAttack > 0;
    /// <summary>The next attack's force: 30 to 50, and more with the size of the museum, never with time.</summary>
    public int Force
    {
        get
        {
            var luck = Seed + (ulong)Attacks * 6007;
            return 30 + Fame + (int)(ChessBoard.Mix(ref luck) % 21);
        }
    }

    /// <summary>What the size of the museum adds to the force of the attacks.</summary>
    public int Fame => 5 * Rooms.Count + Levels.Sum() / 3;

    /// <summary>The chance (out of 100) that it gets through.</summary>
    public int Risk => Math.Clamp(Force - Walls * WallsForce - (Guards ? GuardsForce : 0) - (Staff.Contains(Guard) ? GuardForce : 0) - (Relics > 3 ? RelicForce : 0), 5, 90);

    private void Tell(int what, string rank, string path)
    {
        Events.Add(new Event(what, rank, path));
        if (Events.Count > EventsKept) Events.RemoveAt(0);
        Unread = Math.Min(EventsKept, Unread + 1);
    }

    // Told without the tab's count of news.
    private void Quietly(int what, string about)
    {
        Events.Add(new Event(what, "", about));
        if (Events.Count > EventsKept) Events.RemoveAt(0);
    }

    private void Attack(List<CollectedPicture> exposed)
    {
        var risk = Risk;
        var luck = Seed * 5 + (ulong)Attacks * 7027 + 1;
        Attacks++;
        Guards = false;
        if ((int)(ChessBoard.Mix(ref luck) % 100) >= risk) { Tell(Held, "", ""); return; }
        for (var n = ChessBoard.Mix(ref luck) % 3 == 0 ? 2 : 1; n > 0 && exposed.Count > 0; n--)
        {
            // What is on display first, seven times in ten.
            var shown = exposed.Where(c => IsShown(c.Shot.ImagePath)).ToList();
            var hidden = exposed.Where(c => !IsShown(c.Shot.ImagePath)).ToList();
            var from = hidden.Count == 0 || (shown.Count > 0 && ChessBoard.Mix(ref luck) % 10 < 7) ? shown : hidden;
            var taken = from[(int)(ChessBoard.Mix(ref luck) % (ulong)from.Count)];
            exposed.Remove(taken);
            if (Staff.Contains(Forger) && IsShown(taken.Shot.ImagePath) && ChessBoard.Mix(ref luck) % 2 == 0)
            {
                Tell(Copied, taken.Rank, taken.Shot.ImagePath);
                continue;
            }
            Leave(taken.Shot.ImagePath);
            Reputation = Math.Max(0, Reputation - Value(taken.Rank) * 2);
            Stolen.Add(new Missing(taken.Shot.ImagePath, taken.Rank, true));
            Tell(Lost, taken.Rank, taken.Shot.ImagePath);
        }
    }

    // ------------------------------------------------------------------ what comes at its hour

    /// <summary>The most attacks that come during one absence, however long.</summary>
    public const int MostAway = 3;

    // From `least` to `most` hours, drawn from the moment it is counted from: both devices find the same.
    private long Hours(int what, long from, int least, int most)
    {
        var luck = Seed * 11 + (ulong)from + (ulong)what * 7919;
        return (least * 60 + (long)(ChessBoard.Mix(ref luck) % (ulong)((most - least) * 60))) * 60;
    }

    private void Clock(long now, IReadOnlyList<CollectedPicture> collection)
    {
        if (!Opened || now <= 0) return;
        if (NextAttack == 0) { NextAttack = now + Hours(1, now, 10, 40); Step++; }
        for (var n = 0; NextAttack <= now; n++)
        {
            Step++;
            var exposed = collection.Where(c => !Safe.Contains(c.Shot.ImagePath) && Stolen.All(m => m.Path != c.Shot.ImagePath)).OrderBy(c => c.Shot.ImagePath, StringComparer.Ordinal).ToList();
            var gone = n == MostAway || exposed.Count < LeastExposed; // fewer: nothing worth the trip
            NextAttack = gone ? now + Hours(1, now, 10, 40) : NextAttack + Hours(1, NextAttack, 10, 40);
            if (gone) return;
            Attack(exposed);
        }
    }

    private void PlanSale(long opens)
    {
        (SaleOpens, SaleCloses) = (opens, opens + Hours(3, opens, 6, 14));
        Step++;
    }

    private ulong NextSale()
    {
        var luck = Seed * 17 + (ulong)SaleOpens;
        var seed = ChessBoard.Mix(ref luck) & 0x1FFFFFFFFFFFFF;
        SaleTurn++;
        PlanSale(SaleCloses + Hours(2, SaleCloses, 20, 60));
        return seed;
    }

    public bool SaleIsOpen(long now) => SaleOpens > 0 && SaleOpens <= now && now < SaleCloses;

    /// <summary>Plans the special sales while pictures wait: the first at once, the others 20 to 60 hours apart, each open for 6 to 14
    /// hours. The opening hour and the seed of one that closed without the player, or null; to be asked again until then.</summary>
    public (long Opened, ulong Seed)? MissedSale(long now, int waiting)
    {
        if (waiting == 0)
        {
            if (SaleOpens != 0) { SaleOpens = SaleCloses = 0; Step++; }
            return null;
        }
        if (SaleOpens == 0) PlanSale(SaleTurn == 0 ? now : now + Hours(2, now, 20, 60));
        if (now < SaleCloses) return null;
        Tell(SaleMissed, "", Math.Min(waiting, AuctionSale.MostFinds).ToString(CultureInfo.InvariantCulture));
        return (SaleOpens, NextSale());
    }

    public readonly record struct SaleSlot(long Opens, long Closes, int Lots);

    /// <summary>The special sales to come with the pictures that wait now, five at most, gone to or missed: their hours do not move.
    /// Pictures found meanwhile, or lots nobody bought, only add others after them.</summary>
    public List<SaleSlot> Upcoming(int waiting)
    {
        var list = new List<SaleSlot>();
        var (opens, closes) = (SaleOpens, SaleCloses);
        for (; opens > 0 && waiting > 0 && list.Count < 5; waiting -= AuctionSale.MostFinds)
        {
            list.Add(new SaleSlot(opens, closes, Math.Min(waiting, AuctionSale.MostFinds)));
            opens = closes + Hours(2, closes, 20, 60);
            closes = opens + Hours(3, opens, 6, 14);
        }
        return list;
    }

    /// <summary>The player goes to the sale: its opening hour and its seed, or null when it is not open.</summary>
    public (long Opened, ulong Seed)? GoToSale(long now) => SaleIsOpen(now) ? (SaleOpens, NextSale()) : null;

    // ------------------------------------------------------------------ what the other games bring

    /// <summary>What the stored games amount to: finished ones, boards and floors won by rank, sales with a lost picture bought,
    /// the coins of the floors beaten and the runs won to the top.</summary>
    public sealed record Tally(int Finished, int[] Victories, List<(long Seed, string Path)> Sales, int Climb = 0, int Summits = 0)
    {
        public static Tally Of(IEnumerable<string> states)
        {
            var finished = 0;
            var won = new int[5];
            var sales = new List<(long, string)>();
            var (climb, summits) = (0, 0);
            foreach (var state in states)
            {
                switch (GameState.Kind(state))
                {
                    case ChessRun.Kind:
                        if (ChessRun.FromJson(state) is { } chess) finished += chess.Game - (chess.Playing ? 1 : 0);
                        break;
                    case ConquestRun.Kind:
                        if (ConquestRun.FromJson(state) is not { } conquest) break;
                        if (conquest.IsOver) finished++;
                        foreach (var win in conquest.Wins) won[RankIndex(ConquestRun.Rank(win.Board))]++;
                        break;
                    case AuctionSale.Kind:
                        if (AuctionSale.FromJson(state) is not { } sale) break;
                        if (sale is { IsOver: true, IsSpecial: false }) finished++; // a special one goes on without the player too
                        if (sale.LentLot > 0 && sale.HasWon(sale.LentLot)) sales.Add(((long)sale.Seed, sale.Lent));
                        break;
                    case "":
                        if (RogueRun.FromJson(state) is not { } run) break;
                        finished += run.RunIndex + (run.Over ? 1 : 0);
                        foreach (var reached in run.Reached)
                        {
                            for (var f = 1; f <= Math.Min(reached, RogueMath.Floors); f++)
                            {
                                won[LadderPrompts.RankOf(f)]++;
                                climb += FloorCoins(f);
                            }
                            if (reached >= RogueMath.Floors) summits++;
                        }
                        break;
                }
            }
            return new Tally(finished, won, sales, climb, summits);
        }
    }

    /// <summary>Counts what was played since the last time: each board or boss beaten brings back a lost picture of its rank or below
    /// (the best one; stolen ones first), each lost lot bought comes back, the floors bring their coins, and each finished game its
    /// visitors and wages; the attacks come at their hour (`time`, Unix time in seconds). True when something changed; `freed`: the chess
    /// hostages to give back; `coins`: the purse now.</summary>
    public bool Settle(Tally now, IReadOnlyList<Missing> hostages, IReadOnlyList<CollectedPicture> collection, List<string> freed, int coins = 0, long time = 0)
    {
        var (before, purse) = (Step, Purse);
        var held = hostages.ToList();
        void Found(Missing one)
        {
            if (one.Stolen) Stolen.RemoveAll(m => m.Path == one.Path);
            else { held.RemoveAll(m => m.Path == one.Path); freed.Add(one.Path); }
            Tell(Back, one.Rank, one.Path);
        }
        List<Missing> All() => Stolen.Concat(held).ToList();

        foreach (var (seed, path) in now.Sales)
        {
            if (Sales.Contains(seed)) continue;
            Sales.Add(seed);
            Step++;
            if (All().FirstOrDefault(m => m.Path == path) is { } bought) Found(bought);
        }
        for (var rank = 4; rank >= 0; rank--)
        {
            for (var n = now.Victories[rank] - Victories[rank]; n > 0; n--)
                if (All().Where(m => RankIndex(m.Rank) <= rank).OrderByDescending(m => RankIndex(m.Rank)).ThenBy(m => m.Stolen ? 0 : 1).ThenBy(m => m.Path, StringComparer.Ordinal).FirstOrDefault() is { } back)
                    Found(back);
            if (now.Victories[rank] <= Victories[rank]) continue; // fewer: the other device's games are not here yet
            Victories[rank] = now.Victories[rank];
            Step++;
        }
        Expeditions(now);
        if (Shelves < 0)
        {
            var placed = Placed();
            Shelves = Math.Max(0, collection.Count(p => !placed.Contains(p.Shot.ImagePath)) - Capacity);
            Step++;
        }
        if (now.Finished > Finished)
        {
            var games = now.Finished - Finished;
            Finished = now.Finished;
            Step++;
            var (days, visits, wages) = (0, 0, 0);
            for (; Opened && games > 0; games--)
            {
                var here = collection.Where(c => Stolen.All(m => m.Path != c.Shot.ImagePath)).ToList();
                var day = Day(coins + Purse - purse, here);
                (days, visits, wages) = (days + 1, visits + day.Visits, wages + day.Wages);
            }
            if (visits + wages > 0) Quietly(Visited, FormattableString.Invariant($"{days}/{visits}/{wages}"));
        }
        Clock(time, collection);
        return Step != before;
    }

    /// <summary>Two devices each made a base before they met: this one takes in what the other had, which is left empty.</summary>
    public void Absorb(HomeBase other)
    {
        Purse += other.Purse;
        SafePlaces = Math.Max(SafePlaces, other.SafePlaces);
        Walls = Math.Max(Walls, other.Walls);
        Opened |= other.Opened;
        NextAttack = Math.Max(NextAttack, other.NextAttack);
        SaleTurn = Math.Max(SaleTurn, other.SaleTurn);
        for (var i = Rooms.Count; i < other.Rooms.Count; i++) { Rooms.Add(new List<string>()); Levels.Add(other.Levels[i]); Themes.Add(other.Themes[i]); }
        House = Math.Max(House, other.House);
        Shelves = Math.Max(Shelves, other.Shelves);
        if (People.Count == 0 && Themes.SequenceEqual(other.Themes)) { People.AddRange(other.People); other.People.Clear(); }
        Reputation = Math.Max(Reputation, other.Reputation);
        Relics = Math.Max(Relics, other.Relics);
        foreach (var g in other.Given) if (!Given.Contains(g)) Given.Add(g);
        other.Given.Clear();
        foreach (var t in other.Traps) if (!Traps.Contains(t)) Traps.Add(t);
        foreach (var m in other.Stolen) if (Stolen.All(x => x.Path != m.Path)) Stolen.Add(m);
        other.Purse = 0;
        other.Traps.Clear();
        other.Stolen.Clear();
        other.Step++;
        Step++;
    }

    public bool IsEmpty => Purse == 0 && Traps.Count == 0 && Stolen.Count == 0 && Given.Count == 0 && People.Count == 0;

    // ------------------------------------------------------------------ saving

    public string ToJson()
    {
        static string N(long v) => v.ToString(CultureInfo.InvariantCulture);
        static string S(string v) => "\"" + v.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
        static string L(IEnumerable<string> v) => "[" + string.Join(",", v) + "]";
        return Mark + ",\"v\":1,\"seed\":" + N((long)Seed) + ",\"step\":" + N(Step) + ",\"opened\":" + N(Opened ? 1 : 0) + ",\"places\":" + N(SafePlaces)
               + ",\"walls\":" + N(Walls) + ",\"guards\":" + N(Guards ? 1 : 0) + ",\"togo\":3,\"attack\":" + N(NextAttack) + ",\"opens\":" + N(SaleOpens) + ",\"closes\":" + N(SaleCloses) + ",\"turn\":" + N(SaleTurn) /* togo: an app from when attacks were counted in games still reads it */ + ",\"attacks\":" + N(Attacks) + ",\"unread\":" + N(Unread)
               + ",\"finished\":" + N(Finished) + ",\"victories\":" + L(Victories.Select(v => N(v))) + ",\"sales\":" + L(Sales.Select(N))
               + ",\"safe\":" + L(Safe.Select(S)) + ",\"wall\":" + L(Wall.Select(S)) + ",\"traps\":" + L(Traps.Select(S))
               + ",\"ranks\":" + L(Stolen.Select(m => S(m.Rank))) + ",\"events\":" + L(Events.Select(e => L([N(e.What), S(e.Rank), S(e.Path)])))
               + ",\"rooms\":" + L(Rooms.Select(r => L(r.Select(S)))) + ",\"levels\":" + L(Levels.Select(v => N(v))) + ",\"seen\":" + L(Seen.Select(s => L([S(s.Key), N(s.Value)]))) + ",\"staff\":" + L(Staff.Select(v => N(v))) + ",\"hunt\":" + N(Hunt) + ",\"rep\":" + N(Reputation)
               + ",\"orders\":" + N(Orders) + ",\"left\":" + N(OrderLeft) + ",\"delivered\":" + N(Delivered) + ",\"given\":" + L(Given.Select(S))
               + ",\"climb\":" + N(Climb) + ",\"summits\":" + N(Summits) + ",\"relics\":" + N(Relics)
               + ",\"themes\":" + L(Themes.Select(S)) + ",\"house\":" + N(House) + ",\"shelves\":" + N(Shelves)
               + ",\"people\":" + L(People.Select(p => L([S(p.Key), S(p.Name), S(p.About), L(p.Looks.Select(l => L([N(l.Room), N(l.Voiced ? 1 : 0), L(l.Lines.Select(S))])))])))
               + ",\"coins\":" + N(Purse) + ",\"won\":[],\"gone\":" + L(Stolen.Select(m => S(m.Path)).Concat(Given.Select(S))) + "}"; // what every game says (GameState)
    }

    public static HomeBase? FromJson(string? json)
    {
        if (json is null || !json.StartsWith(Mark, StringComparison.Ordinal)) return null;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            var r = doc.RootElement;
            int I(string name) => r.GetProperty(name).GetInt32();
            List<string> L(string name) => r.GetProperty(name).EnumerateArray().Select(e => e.GetString() ?? "").ToList();
            var b = new HomeBase
            {
                Seed = (ulong)r.GetProperty("seed").GetInt64(), Step = I("step"), Opened = I("opened") != 0, SafePlaces = Math.Max(I("places"), SafeStart),
                Walls = Math.Max(I("walls"), 0), Guards = I("guards") != 0, Attacks = I("attacks"), Unread = I("unread"),
                Finished = I("finished"), Victories = r.GetProperty("victories").EnumerateArray().Select(e => e.GetInt32()).ToArray(), Purse = I("coins"),
            };
            if (r.TryGetProperty("attack", out var attack))
                (b.NextAttack, b.SaleOpens, b.SaleCloses, b.SaleTurn) = (attack.GetInt64(), r.GetProperty("opens").GetInt64(), r.GetProperty("closes").GetInt64(), I("turn"));
            b.Sales.AddRange(r.GetProperty("sales").EnumerateArray().Select(e => e.GetInt64()));
            b.Safe.AddRange(L("safe"));
            b.Wall.AddRange(L("wall"));
            b.Traps.AddRange(L("traps"));
            b.Stolen.AddRange(L("gone").Zip(L("ranks"), (path, rank) => new Missing(path, rank, true)));
            foreach (var e in r.GetProperty("events").EnumerateArray()) b.Events.Add(new Event(e[0].GetInt32(), e[1].GetString() ?? "", e[2].GetString() ?? ""));
            if (r.TryGetProperty("rooms", out var rooms)) // a base from before the museum has none of it
            {
                foreach (var room in rooms.EnumerateArray()) b.Rooms.Add(room.EnumerateArray().Select(e => e.GetString() ?? "").ToList());
                b.Levels.AddRange(r.GetProperty("levels").EnumerateArray().Select(e => Math.Max(e.GetInt32(), 0)).Take(b.Rooms.Count));
                if (b.Levels.Count != b.Rooms.Count) return null;
                foreach (var s in r.GetProperty("seen").EnumerateArray()) b.Seen[s[0].GetString() ?? ""] = s[1].GetInt32();
                b.Staff.AddRange(r.GetProperty("staff").EnumerateArray().Select(e => e.GetInt32()).Where(s => s >= 0 && s < Wages.Length));
                (b.Hunt, b.Reputation, b.Orders, b.OrderLeft, b.Delivered) = (I("hunt"), I("rep"), I("orders"), I("left"), I("delivered"));
                b.Given.AddRange(L("given"));
                (b.Climb, b.Summits, b.Relics) = (I("climb"), I("summits"), Math.Clamp(I("relics"), 0, RelicsMax));
            }
            if (r.TryGetProperty("house", out _)) // nor one from before the house of its people
            {
                (b.House, b.Shelves) = (Math.Max(1, I("house")), I("shelves"));
                b.Themes.AddRange(L("themes").Take(b.Rooms.Count));
                foreach (var p in r.GetProperty("people").EnumerateArray())
                {
                    var who = new Resident { Key = p[0].GetString() ?? "", Name = p[1].GetString() ?? "", About = p[2].GetString() ?? "" };
                    who.Looks.AddRange(p[3].EnumerateArray().Select(l => new Look { Room = l[0].GetInt32(), Voiced = l[1].GetInt32() != 0, Lines = l[2].EnumerateArray().Select(e => e.GetString() ?? "").ToArray() })
                        .Where(l => l.Room >= 1 && l.Room <= b.Rooms.Count && l.Lines.Length == 5));
                    if (who.Looks.Count > 0) b.People.Add(who);
                }
            }
            while (b.Themes.Count < b.Rooms.Count) b.Themes.Add("");
            return b.Victories.Length == 5 ? b : null;
        }
        catch (Exception e) when (e is System.Text.Json.JsonException or KeyNotFoundException or InvalidOperationException or FormatException or IndexOutOfRangeException) { return null; }
    }
}
