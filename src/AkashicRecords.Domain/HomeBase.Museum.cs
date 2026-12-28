namespace AkashicRecords.Domain;

/// <summary>
/// The museum side of the base: the rooms beside the hall (the old wall), what visitors pay for each finished game, the staff and
/// its wages, the collectors' orders, the reputation, and the relics brought back from the 15 floors, now the museum's expeditions.
/// The phone's HomeBase.kt has the same: change both.
/// </summary>
public sealed partial class HomeBase
{
    public const int RoomPlaces = 5, OrderGames = 8, HuntGames = 5, RelicsMax = 5, Rent = 10, LevelRent = 1, LevelBase = 300, FreshGames = 5, TiredMax = 15, RelicForce = 10, GuardForce = 15, SummitCoins = 500;
    /// <summary>Where a picture is put: 0 the hall, 1… the rooms.</summary>
    public const int Reserve = -1, InSafe = -2, Hall = 0;
    /// <summary>The staff: the guard (attacks), the guide (visitors), the hunter (stolen pictures), the forger (copies).</summary>
    public const int Guard = 0, Guide = 1, Hunter = 2, Forger = 3;
    /// <summary>What a room gathers: nothing, three pictures or more of one game, five of one rank, a whole series from D to S.</summary>
    public const int Mixed = 0, SameGame = 1, SameRank = 2, Series = 3;
    /// <summary>What a collector asks: to buy pictures of a rank, to see three on display, a room of one rank, a whole series.</summary>
    public const int Buys = 0, Sees = 1, WantsRank = 2, WantsSeries = 3;

    public static readonly int[] Wages = { 10, 12, 8, 15 };
    private static readonly int[] RoomPrices = { 150, 300, 500, 800 }, Tenths = { 10, 15, 20, 25 };

    /// <summary>[Count] pictures of [Rank] (Sees: or better); [Coins] for each one (Buys) or for the whole.</summary>
    public sealed record Order(int Kind, string Rank, int Count, int Coins);

    public List<List<string>> Rooms { get; } = new();
    /// <summary>How far each room was enlarged : a tenth more visitors each time, and a little rent.</summary>
    public List<int> Levels { get; } = new();
    /// <summary>For how many finished games a picture was on display, less two for each one spent off it: visitors tire of it.</summary>
    public SortedDictionary<string, int> Seen { get; } = new(StringComparer.Ordinal);
    public List<int> Staff { get; } = new();
    /// <summary>Finished games since the hunter's last find.</summary>
    public int Hunt { get; private set; }
    public int Reputation { get; private set; }
    /// <summary>How many orders came, the finished games left for this one (0: none now), the pictures delivered for it.</summary>
    public int Orders { get; private set; }
    public int OrderLeft { get; private set; }
    public int Delivered { get; private set; }
    /// <summary>The pictures collectors bought: out of the collection for good.</summary>
    public List<string> Given { get; } = new();
    /// <summary>What the floors already brought: their coins, their runs won to the top. −1: a base from before, counted from now on.</summary>
    public int Climb { get; private set; } = -1;
    public int Summits { get; private set; }
    /// <summary>One more for each run won to the top, in this order: a place in the hall, two in the safe, 20 % more visitors, a weaker
    /// attack, a star.</summary>
    public int Relics { get; private set; }

    public int HallPlaces => WallPlaces + (Relics > 0 ? 1 : 0);
    public int SafeTotal => SafePlaces + (Relics > 1 ? 2 : 0);
    public int Stars => StarsFor(Reputation) + (Relics > 4 ? 1 : 0);
    // 20, 60, 120, 200, 300, 420…: never the last one.
    private static int StarsFor(int reputation)
    {
        var stars = 0;
        while (StarAt(stars + 1) <= reputation) stars++;
        return stars;
    }
    private static int StarAt(int star) => 10 * star * (star + 1);
    /// <summary>The reputation of the next star.</summary>
    public int NextStar => StarAt(StarsFor(Reputation) + 1);
    /// <summary>The next room, or 0 while the house must grow first.</summary>
    public int RoomPrice => Rooms.Count >= RoomsAllowed ? 0 : Rooms.Count < RoomPrices.Length ? RoomPrices[Rooms.Count] : 60 * Rooms.Count * Rooms.Count + 200;
    /// <summary>What each finished game costs: the staff and the rooms' rent.</summary>
    public int WagesTotal => Staff.Sum(s => Wages[s]) + Rent * Rooms.Count + LevelRent * Levels.Sum();
    public int LevelPrice(int room) => room >= 1 && room <= Rooms.Count ? LevelBase + 100 * Levels[room - 1] * (Levels[room - 1] + 3) : 0;

    /// <summary>What is left of the visitors' interest in a picture (100 to 40 %).</summary>
    public int Freshness(string path) => Math.Clamp(100 - 8 * (Seen.GetValueOrDefault(path) - FreshGames), 40, 100);
    public static int HirePrice(int who) => Wages[who] * 3;

    /// <summary>What the boss of a floor brings back.</summary>
    public static int FloorCoins(int floor) => 10 + 5 * floor;

    // ------------------------------------------------------------------ on display

    /// <summary>Where a picture is: a room's number, <see cref="InSafe"/> or <see cref="Reserve"/>.</summary>
    public int PlaceOf(string path) =>
        Wall.Contains(path) ? Hall : Safe.Contains(path) ? InSafe : Rooms.FindIndex(r => r.Contains(path)) is >= 0 and var i ? i + 1 : Reserve;

    public bool IsShown(string path) => PlaceOf(path) >= Hall;

    private static string SeriesOf(CollectedPicture p) => p.Game.Id + "/" + p.Shot.Round;

    /// <summary>What the pictures of a room gather.</summary>
    public static int Gathers(IReadOnlyList<CollectedPicture> room)
    {
        if (room.Count < 3) return Mixed;
        var one = room.Select(SeriesOf).Distinct().Count() == 1;
        var ranks = room.Select(p => p.Rank).Distinct().Count();
        if (room.Count == RoomPlaces && one && ranks == RoomPlaces) return Series;
        if (room.Count == RoomPlaces && ranks == 1) return SameRank;
        return one ? SameGame : Mixed;
    }

    /// <summary>How much visitors like a room (0 the hall, whose pictures give their bonuses instead of a set).</summary>
    public int RoomAppeal(int room, IReadOnlyList<CollectedPicture> collection) => AppealOf(room, Pictures(room, collection));

    private int AppealOf(int room, List<CollectedPicture> there) =>
        there.Sum(p => Value(p.Rank) * Freshness(p.Shot.ImagePath)) * (room == Hall ? 10 : Tenths[Gathers(there)]) * (room == Hall ? 10 : 10 + Levels[room - 1]) / 10000;

    public List<CollectedPicture> Pictures(int room, IReadOnlyList<CollectedPicture> collection)
    {
        var there = room == Hall ? Wall : Rooms[room - 1];
        return collection.Where(p => there.Contains(p.Shot.ImagePath)).ToList();
    }

    public int Appeal(IReadOnlyList<CollectedPicture> collection)
    {
        var there = Enumerable.Range(0, Rooms.Count + 1).Select(_ => new List<CollectedPicture>()).ToList();
        var rooms = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var path in Wall) rooms[path] = Hall;
        for (var r = 0; r < Rooms.Count; r++) foreach (var path in Rooms[r]) rooms[path] = r + 1;
        foreach (var p in collection) if (rooms.TryGetValue(p.Shot.ImagePath, out var room)) there[room].Add(p);
        return there.Select((pictures, room) => AppealOf(room, pictures)).Sum();
    }

    /// <summary>The coins visitors leave for one finished game.</summary>
    public int Visits(IReadOnlyList<CollectedPicture> collection) =>
        Appeal(collection) * (100 + Stars * 5 + (Staff.Contains(Guide) ? 30 : 0) + (Relics > 2 ? 20 : 0)) / 100 + Bonus(Income, collection);

    // ------------------------------------------------------------------ what the player does

    /// <summary>Hangs the best set for a room among its own pictures and the reserve: a series, one rank, one game or simply the best.</summary>
    public bool Fill(int room, IReadOnlyList<CollectedPicture> collection)
    {
        if (room < Hall || room > Rooms.Count || !Hang(room, collection, Crates(collection))) return false;
        Step++;
        return true;
    }

    private bool Hang(int room, IReadOnlyList<CollectedPicture> collection, HashSet<string> crates)
    {
        int Worth(CollectedPicture p) => Value(p.Rank) * Freshness(p.Shot.ImagePath);
        var taken = Placed();
        taken.ExceptWith(room == Hall ? Wall : Rooms[room - 1]);
        taken.UnionWith(crates);
        var free = collection.Where(p => !taken.Contains(p.Shot.ImagePath))
            .OrderByDescending(Worth).ThenBy(p => p.Shot.ImagePath, StringComparer.Ordinal).ToList();
        var places = room == Hall ? HallPlaces : RoomPlaces;
        var sets = new List<List<CollectedPicture>> { free.Take(places).ToList() };
        if (room != Hall)
        {
            foreach (var game in free.GroupBy(SeriesOf))
            {
                sets.Add(game.DistinctBy(p => p.Rank).ToList());
                sets.Add(game.Take(places).ToList());
            }
            foreach (var rank in free.GroupBy(p => p.Rank)) sets.Add(rank.Take(places).ToList());
        }
        int Score(List<CollectedPicture> set) => set.Sum(Worth) * (room == Hall ? 10 : Tenths[Gathers(set)]);
        var best = sets.MaxBy(Score)!; // the first of the best
        if (best.Count == 0) return false;
        var there = room == Hall ? Wall : Rooms[room - 1];
        there.Clear();
        there.AddRange(best.Select(p => p.Shot.ImagePath));
        return true;
    }

    public bool BuyRoom(int coins)
    {
        if (!Pay(RoomPrice, coins)) return false;
        Rooms.Add(new List<string>());
        Levels.Add(0);
        Themes.Add("");
        return true;
    }

    public bool Enlarge(int room, int coins)
    {
        if (!Pay(LevelPrice(room), coins)) return false;
        Levels[room - 1]++;
        return true;
    }

    public bool Hire(int who, int coins)
    {
        if (Staff.Contains(who) || !Pay(HirePrice(who), coins)) return false;
        Staff.Add(who);
        Staff.Sort();
        if (who == Hunter) Hunt = 0;
        return true;
    }

    public bool Dismiss(int who)
    {
        if (!Staff.Remove(who)) return false;
        Step++;
        return true;
    }

    // ------------------------------------------------------------------ orders

    /// <summary>The order waiting, or null.</summary>
    public Order? Asked
    {
        get
        {
            if (OrderLeft <= 0) return null;
            var luck = Seed * 11 + (ulong)Orders * 9001;
            var kind = (int)(ChessBoard.Mix(ref luck) % 4);
            if (Stars == 0) kind %= 2; // whole rooms once the museum is known
            var draw = (int)(ChessBoard.Mix(ref luck) % 60);
            int Fee(int coins) => coins * (10 + Stars) / 10; // the better known, the better paid
            var rank = kind switch { Buys => draw % 4, Sees => draw % 5, _ => 0 };
            return kind switch
            {
                Buys => new Order(kind, "DCBAS"[rank].ToString(), rank < 2 ? 3 : 2, Fee(AuctionSale.Resale[rank] * 5 / 2)),
                Sees => new Order(kind, "DCBAS"[rank].ToString(), 3, Fee(40 * (rank + 1))),
                WantsRank => new Order(kind, "", RoomPlaces, Fee(200)),
                _ => new Order(kind, "", RoomPlaces, Fee(350)),
            };
        }
    }

    /// <summary>What is on display answers the order (never for one that buys: <see cref="Give"/>).</summary>
    public bool OrderReady(IReadOnlyList<CollectedPicture> collection) => Asked is { } o && o.Kind switch
    {
        Sees => collection.Count(p => IsShown(p.Shot.ImagePath) && RankIndex(p.Rank) >= RankIndex(o.Rank)) >= o.Count,
        WantsRank => Enumerable.Range(1, Rooms.Count).Any(r => Gathers(Pictures(r, collection)) == SameRank),
        WantsSeries => Enumerable.Range(1, Rooms.Count).Any(r => Gathers(Pictures(r, collection)) == Series),
        _ => false,
    };

    private void OrderDone(Order o)
    {
        Reputation += o.Kind is WantsRank or WantsSeries ? 20 : 10;
        (OrderLeft, Delivered) = (0, 0);
    }

    public bool TakeReward(IReadOnlyList<CollectedPicture> collection)
    {
        if (!OrderReady(collection)) return false;
        var order = Asked!;
        Purse += order.Coins;
        OrderDone(order);
        Step++;
        return true;
    }

    public bool Refuse()
    {
        if (OrderLeft <= 0) return false;
        (OrderLeft, Delivered) = (0, 0);
        Step++;
        return true;
    }

    public bool CanGive(string rank) => Asked is { Kind: Buys } o && o.Rank == rank;

    /// <summary>Sells a picture to the collector who asked: it is gone for good, its trap with it.</summary>
    public bool Give(string path, IReadOnlyList<CollectedPicture> collection)
    {
        if (collection.FirstOrDefault(c => c.Shot.ImagePath == path) is not { } mine || Given.Contains(path) || !CanGive(mine.Rank)) return false;
        var order = Asked!;
        Leave(path);
        Safe.Remove(path);
        Traps.Remove(path);
        Given.Add(path);
        Purse += order.Coins;
        if (++Delivered >= order.Count) OrderDone(order);
        Step++;
        return true;
    }

    private void Leave(string path)
    {
        Wall.Remove(path);
        foreach (var room in Rooms) room.Remove(path);
    }

    // ------------------------------------------------------------------ a finished game

    // The visitors, the wages, the hunter and the collectors for one finished game; `have`: the coins there are.
    private (int Visits, int Wages) Day(int have, IReadOnlyList<CollectedPicture> collection)
    {
        var visits = Visits(collection);
        if (Staff.Count > 0 && have + visits < WagesTotal)
        {
            Staff.Clear();
            Tell(Left, "", "");
        }
        var wages = Math.Min(WagesTotal, Math.Max(0, have) + visits); // a rent that cannot be paid is let go
        Purse += visits - wages;
        var shown = Placed();
        shown.ExceptWith(Safe);
        foreach (var p in collection.Select(c => c.Shot.ImagePath))
        {
            var seen = Math.Clamp(Seen.GetValueOrDefault(p) + (shown.Contains(p) ? 1 : -2), 0, TiredMax);
            if (seen > 0) Seen[p] = seen;
            else Seen.Remove(p);
        }
        Reputation += Math.Min(5, Appeal(collection) / 15);
        if (Staff.Contains(Hunter) && Stolen.Count > 0 && ++Hunt >= HuntGames)
        {
            Hunt = 0;
            var found = Stolen[0];
            Stolen.RemoveAt(0);
            Tell(Back, found.Rank, found.Path);
        }
        if (OrderLeft == 0) (Orders, OrderLeft, Delivered) = (Orders + 1, OrderGames, 0);
        else if (--OrderLeft == 0)
        {
            Delivered = 0;
            Tell(Expired, "", "");
        }
        return (visits, wages);
    }

    // What the expeditions brought since the last time.
    private void Expeditions(Tally now)
    {
        if (Climb < 0)
        {
            (Climb, Summits) = (now.Climb, now.Summits);
            Step++;
            return;
        }
        if (now.Climb > Climb)
        {
            Purse += now.Climb - Climb;
            Quietly(Climbed, (now.Climb - Climb).ToString(System.Globalization.CultureInfo.InvariantCulture));
            Climb = now.Climb;
            Step++;
        }
        for (; Summits < now.Summits; Summits++)
        {
            if (Relics < RelicsMax) Tell(Relic, "", (Relics++).ToString(System.Globalization.CultureInfo.InvariantCulture));
            else Purse += SummitCoins;
            Step++;
        }
    }
}
