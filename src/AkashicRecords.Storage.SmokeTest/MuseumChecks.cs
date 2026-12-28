using AkashicRecords.Domain;

/// <summary>The museum: rooms, visitors, staff, orders, relics. MUSEUM_SIM=1 prints how a player gets on, game after game.</summary>
internal static class MuseumChecks
{
    private static CollectedPicture Shot(int i, string rank, int game, int round = 0) =>
        new(new LadderGame { Id = game }, new LadderShot { ImagePath = $"media\\ladder\\m{i:000}.jpg", GameId = game, Round = round }, rank);

    private static HomeBase.Tally Games(int n, int climb = 0, int summits = 0) => new(n, new int[5], [], climb, summits);

    public static void Run(Action<bool, string> check)
    {
        var one = "DCBAS".Select((r, i) => Shot(i, r.ToString(), 1)).ToList();
        var same = Enumerable.Range(10, 5).Select(i => Shot(i, "B", i)).ToList();
        var all = one.Concat(same).ToList();
        var b = HomeBase.New(9, Games(0));
        b.Open();
        check(!b.BuyRoom(149) && b.BuyRoom(150) && b.BuyRoom(1000) && b.Purse == -450 && b.RoomPrice == 500, "museum: rooms paid, each dearer");
        foreach (var p in one) check(b.Put(p.Shot.ImagePath, 1, all), "museum: a place in the room");
        check(!b.Put(same[0].Shot.ImagePath, 1, all) && !b.Put(same[0].Shot.ImagePath, 3, all), "museum: a full room, a room not bought");
        foreach (var p in same.Take(3)) b.Put(p.Shot.ImagePath, 2, all);
        check(HomeBase.Gathers(b.Pictures(1, all)) == HomeBase.Series && b.RoomAppeal(1, all) == 40 && HomeBase.Gathers(b.Pictures(2, all)) == HomeBase.Mixed && b.RoomAppeal(2, all) == 9,
            "museum: a whole series counts two and a half times");
        foreach (var p in same.Skip(3)) b.Put(p.Shot.ImagePath, 2, all);
        check(HomeBase.Gathers(b.Pictures(2, all)) == HomeBase.SameRank && b.Appeal(all) == 40 + 30 && b.Visits(all) == 70, "museum: a room of one rank counts twice");
        b.Put(one[0].Shot.ImagePath, HomeBase.Hall, all);
        check(b.PlaceOf(one[0].Shot.ImagePath) == HomeBase.Hall && HomeBase.Gathers(b.Pictures(1, all)) == HomeBase.SameGame && b.Rooms[0].Count == 4, "museum: moved, never in two places");
        b.Put(one[0].Shot.ImagePath, 1, all);

        var filler = HomeBase.New(9, Games(0));
        filler.BuyRoom(5000);
        filler.BuyRoom(5000);
        check(filler.Fill(1, all) && filler.Fill(2, all) && filler.RoomAppeal(1, all) == 40 && filler.RoomAppeal(2, all) == 30 && !filler.Fill(3, all), "museum: a room filled with the best set left");
        var purse = b.Purse;
        check(b.Hire(HomeBase.Guide, 100) && !b.Hire(HomeBase.Guide, 100) && b.Purse == purse - 36, "museum: someone hired once");
        purse = b.Purse;
        b.Settle(Games(1), [], all, [], 500);
        check(b.Purse == purse + 70 * 130 / 100 - 12 - 20 && b.Reputation == 4 && b.Asked is not null && b.Unread == 0, "museum: a finished game brings visitors, wages, an order");
        var tired = HomeBase.New(9, Games(0));
        tired.Open();
        tired.Put(one[4].Shot.ImagePath, HomeBase.Hall, one);
        for (var g = 1; g <= 30; g++) tired.Settle(Games(g), [], [one[4]], []);
        var worn = tired.Freshness(one[4].Shot.ImagePath);
        tired.Put(one[4].Shot.ImagePath, HomeBase.Reserve, one);
        for (var g = 31; g <= 35; g++) tired.Settle(Games(g), [], [one[4]], []);
        check(worn == 40 && tired.Freshness(one[4].Shot.ImagePath) == 100, "museum: visitors tire of a picture, which rests in the reserve");
        check(!b.Enlarge(3, 5000) && b.LevelPrice(1) == 400, "museum: only a room bought is enlarged");
        var poor = HomeBase.New(9, Games(0));
        poor.Open();
        poor.Hire(HomeBase.Guard, 1000);
        poor.Settle(Games(1), [], all, [], 0);
        check(poor.Staff.Count == 0 && poor.Purse == -30, "museum: unpaid, the staff leaves");

        // Every kind of order comes, can be answered, and pays once.
        var seen = new HashSet<int>();
        for (var g = 2; g < 60; g++)
        {
            var here = all.Where(p => !b.Given.Contains(p.Shot.ImagePath) && b.Stolen.All(m => m.Path != p.Shot.ImagePath)).ToList();
            if (b.Asked is { } o)
            {
                seen.Add(o.Kind);
                purse = b.Purse;
                if (b.OrderReady(here)) check(b.TakeReward(here) && b.Purse == purse + o.Coins && !b.TakeReward(here), "museum: an order answered pays once");
                else b.Refuse();
            }
            b.Settle(Games(g), [], here, [], 5000);
        }
        check(seen.Count == 4, "museum: every kind of order comes");
        var seller = HomeBase.New(1, Games(0));
        seller.Open();
        for (var g = 1; seller.Asked is not { Kind: HomeBase.Buys }; g++) { seller.Refuse(); seller.Settle(Games(g), [], [], [], 0); }
        var wanted = seller.Asked!;
        var stock = Enumerable.Range(50, 6).Select(i => Shot(i, wanted.Rank, i)).ToList();
        purse = seller.Purse;
        check(!seller.Give(Shot(99, "S", 1).Shot.ImagePath, stock) && !seller.CanGive("S") && stock.Take(wanted.Count).All(p => seller.Give(p.Shot.ImagePath, stock)) && !seller.Give(stock[5].Shot.ImagePath, stock)
              && seller.Purse == purse + wanted.Count * wanted.Coins && seller.Asked is null && GameState.Gone(seller.ToJson()).Count == wanted.Count && HomeBase.FromJson(seller.ToJson())!.ToJson() == seller.ToJson(),
            "museum: pictures sold to a collector are gone, paid, read back");

        // The floors.
        var run = RogueRun.New(0, 1, 5, [15, 3], DateTime.UtcNow);
        var tally = HomeBase.Tally.Of([run.ToJson()]);
        check(tally is { Climb: 750 + 60, Summits: 1 }, "museum: the coins of the floors, the runs to the top");
        var climber = HomeBase.New(3, Games(0));
        climber.Settle(Games(0, 750, 1), [], [], []);
        climber.Settle(Games(0, 750, 1), [], [], []);
        check(climber is { Purse: 750, Relics: 1, HallPlaces: 6 }, "museum: an expedition is paid once, its relic opens a place");
        climber.Settle(Games(0, 750 * 7, 7), [], [], []);
        check(climber.Relics == 5 && climber.Purse == 750 * 7 + 2 * HomeBase.SummitCoins && climber is { SafeTotal: 5, Stars: 1 }, "museum: five relics, then coins");
        // A base from before the museum: kept, and nothing of the past is paid.
        var old = HomeBase.FromJson(HomeBase.New(3, Games(4)).ToJson().Replace(",\"rooms\":[]", "").Replace(",\"climb\":0", ""))!;
        old.Settle(Games(4, 3000, 2), [], [], []);
        check(old is { Purse: 0, Relics: 0, Climb: 3000, Summits: 2 }, "museum: an older base goes on from where it was");
    }

    /// <summary>A player who earns 90 coins and one or two pictures a game, buys the cheapest thing within reach and hangs the best: 5000 games, to
    /// see that nothing ever stops. « wait »: the longest time without anything to buy since the line before.</summary>
    public static void Simulate()
    {
        Parallel.For(1, 3, seed =>
        {
            var luck = new Random(seed);
            var b = HomeBase.New((ulong)seed * 977, Games(0));
            b.Open();
            var wins = new int[5];
            var (all, earned, lost, orders, n, idle, wait, bought) = (new List<CollectedPicture>(), 100, 0, 0, 0, 0, 0, 0);
            for (var g = 1; g <= 5000; g++)
            {
                for (var k = luck.Next(1, 3); k > 0; k--, n++)
                    all.Add(new CollectedPicture(new LadderGame { Id = n / 5 }, new LadderShot { ImagePath = $"m{n:00000}.jpg", GameId = n / 5, CreatedAt = new DateTime(2026, 1, 1).AddMinutes(n) }, "DCBAS"[n % 5].ToString()));
                earned += 90;
                int Coins() => earned + b.Purse;
                var before = b.Stolen.Count;
                if (g % 3 == 0) wins[luck.Next(5)]++; // a board or a boss beaten brings one back
                List<CollectedPicture> Here() { var gone = b.Stolen.Select(m => m.Path).ToHashSet(); return all.Where(p => !gone.Contains(p.Shot.ImagePath)).ToList(); }
                b.Settle(new HomeBase.Tally(g, wins, []), [], Here(), [], Coins());
                lost += Math.Max(0, b.Stolen.Count - before);
                var mine = Here();
                var crates = b.Crates(mine);
                all.RemoveAll(p => crates.Contains(p.Shot.ImagePath) && (earned += AuctionResale.Price(p.Rank)) > 0);
                mine.RemoveAll(p => crates.Contains(p.Shot.ImagePath));
                if (b.OrderReady(mine) && b.TakeReward(mine)) orders++;
                if (g == 60) foreach (var who in new[] { 0, 1, 2, 3 }) b.Hire(who, Coins());
                if (g % 4 == 0) b.FillAll(mine);
                if (g % 4 == 0) b.Fill(HomeBase.Hall, mine);
                var some = false;
                for (var more = true; more;)
                {
                    var room = Enumerable.Range(1, b.Rooms.Count).OrderBy(b.LevelPrice).FirstOrDefault();
                    if (b.People.Count < b.Bedrooms && Coins() >= b.EmbodyPrice && g % 10 == 0)
                    {
                        for (var r = 1; r <= Math.Min(3, b.Rooms.Count); r++) b.SetTheme(r, "plage foret ville".Split(' ')[r - 1], Coins());
                        var key = "p" + b.People.Count;
                        var shots = Enumerable.Range(0, 15).Select(i => new Portrait(Shot(i, "DCBAS"[i % 5].ToString(), i / 5), new Dictionary<string, string> { [key] = key }, "plage foret ville".Split(' ')[i / 5])).ToList();
                        if (b.Embody(key, key, "", b.ShownIn(shots), Coins())) { some = true; bought++; }
                    }
                    var shop = new List<(int Price, Func<bool> Buy)>
                    {
                        (b.RoomPrice, () => b.BuyRoom(Coins())), (b.HousePrice, () => b.BuyHouse(Coins())), (b.LevelPrice(room), () => b.Enlarge(room, Coins())),
                        (b.Risk > 25 ? b.WallsPrice : 0, () => b.BuyWalls(Coins())), (g > 100 ? b.SafePrice : 0, () => b.BuySafe(Coins())),
                    };
                    var next = shop.Where(s => s.Price > 0).OrderBy(s => s.Price).First();
                    more = next.Price <= Coins() && next.Buy();
                    if (more) { some = true; bought++; }
                }
                idle = some ? 0 : idle + 1;
                wait = Math.Max(wait, idle);
                if (g is 30 or 60 or 100 or 200 or 400 or 700 or 1000 or 2000 or 3000 or 4000 or 5000)
                {
                    Console.WriteLine($"seed {seed} game {g,4}: {Coins(),7} coins, +{b.Visits(mine),5} −{b.WagesTotal,4}, {mine.Count,4}/{b.Capacity,4} pictures, {b.Rooms.Count,3} rooms, {b.Levels.Sum(),4} levels, house {b.House,2}, walls {b.Walls,2}, safe {b.SafePlaces,2}, stars {b.Stars,3}, people {b.People.Count,2} (next {b.EmbodyPrice,6}), next {b.RoomPrice}/{b.HousePrice}/{(b.Rooms.Count == 0 ? 0 : Enumerable.Range(1, b.Rooms.Count).Min(b.LevelPrice))}, risk {b.Risk,2}, stolen {lost,4}, orders {orders,3}, bought {bought,4}, wait {wait}");
                    wait = 0;
                }
            }
        });
    }
}
