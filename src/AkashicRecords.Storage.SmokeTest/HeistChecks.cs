using AkashicRecords.Domain;

/// <summary>The break-in and the base: their rules, and heist-pc.txt, replayed by the phone (HeistTest.kt).</summary>
internal static class HeistChecks
{
    private static readonly int[] Loot = { 0, 0, 1, 2, 3, 5 };

    // A walk that keeps off the watched squares when it can.
    private static void Walk(Heist h, ulong seed, int turns)
    {
        for (var i = 0; i < turns && !h.Over; i++)
        {
            var danger = h.Danger();
            var first = (int)(ChessBoard.Mix(ref seed) % 5);
            var move = Enumerable.Range(0, 5).Select(k => (first + k) % 5).Where(m => h.To(h.At, m) is >= 0 and var to && !danger[to]).DefaultIfEmpty(Heist.Wait).First();
            h.Move(move);
        }
    }

    private static List<string> Reference()
    {
        var lines = new List<string>();
        for (var level = 1; level <= 5; level++)
            for (ulong seed = 1; seed <= 6; seed++)
            {
                var h = new Heist(level, seed * 7919, Loot);
                Walk(h, seed, 60);
                lines.Add($"{level}|{seed * 7919}|{h.Awake}|{string.Join(",", h.Places)}|{string.Join(" ", h.Guards.Select(g => g.Piece + ":" + string.Join(",", g.Route)))}|{string.Concat(h.Moves)}|{h.At}|{(h.Caught ? 1 : 0)}|{string.Join(",", h.Taken)}|{string.Concat(h.Danger().Select(d => d ? '1' : '0'))}");
            }
        // The base: the same games counted by both devices.
        var b = Base();
        lines.Add("crates " + Crates());
        lines.Add("raid " + Robbed());
        var plan = HomeBase.New(8, new HomeBase.Tally(0, new int[5], []));
        plan.MissedSale(1_760_000_000, 1);
        lines.Add("plan " + string.Join(" ", plan.Upcoming(20).Select(s => $"{s.Opens}/{s.Closes}/{s.Lots}")));
        lines.Add("people " + string.Join(" ", b.People.Select((p, i) => p.Key + b.WhereIs(i) + ":" + string.Join(",", p.Looks.Select(l => l.Room))))
            + "|" + string.Join(" ", b.Forms(b.People[0], b.WhereIs(0), b.ShownIn(Portraits())).Select(f => f?.Shot.ImagePath)));
        foreach (var words in Titles) lines.Add($"words {words}|{string.Join(",", MuseumPeople.Words(words))}|{MuseumPeople.KeyOf(words)}|{MuseumPeople.Theme(words)}");
        lines.Add(b.ToJson());
        return lines;
    }

    private static readonly string[] Titles = { "La Forêt des Œufs, à l'aube", "Tracer d'Overwatch", "Les mers et les châteaux", "Yennefer de Vengerberg", "A2 from NieR", "Zoé", "sur le de la", "un, deux; trois quatre cinq six" };

    /// <summary>One someone in three series, whose titles go with three rooms.</summary>
    private static List<Portrait> Portraits() =>
        Pictures(20).Select((p, i) => new Portrait(p, new Dictionary<string, string> { ["zoe"] = "Zoé" }, new[] { "Une plage", "Les forêts", "Au château", "Mers calmes" }[i / 5])).ToList();

    // More pictures than the reserve holds: those from before have their place, the newest wait.
    private static string Crates()
    {
        var b = HomeBase.New(5, new HomeBase.Tally(0, new int[5], []));
        b.Open();
        b.Settle(new HomeBase.Tally(0, new int[5], []), [], Pictures(50), []);
        b.BuyRoom(5000);
        var all = Pictures(75);
        b.Fill(1, all);
        return b.Capacity + "|" + string.Join(",", b.Crates(all).Order(StringComparer.Ordinal)) + "|" + string.Join(",", b.Rooms[0]) + "|" + b.Put(b.Crates(all).First(), 1, all);
    }

    public static List<CollectedPicture> Pictures(int n) =>
        Enumerable.Range(0, n).Select(i => new CollectedPicture(new LadderGame(), new LadderShot { ImagePath = $"media\\ladder\\{i:00}.jpg" }, "DCBAS"[i % 5].ToString())).ToList();

    private static HomeBase Base()
    {
        var pictures = Pictures(20);
        var b = HomeBase.New(77, new HomeBase.Tally(3, [1, 0, 0, 0, 0], []));
        b.Open();
        foreach (var i in new[] { 0, 4, 7, 9 }) b.Put(pictures[i].Shot.ImagePath, HomeBase.Hall, pictures);
        b.Put(pictures[14].Shot.ImagePath, HomeBase.InSafe, pictures);
        b.BuyTrap(pictures[1].Shot.ImagePath, "C", 5000);
        b.BuyWalls(5000);
        for (var who = 0; who < 4; who++) b.Hire(who, 5000);
        for (var games = 4; games < 60; games++)
        {
            var here = pictures.Where(p => b.Stolen.All(m => m.Path != p.Shot.ImagePath) && !b.Given.Contains(p.Shot.ImagePath)).ToList();
            b.Settle(new HomeBase.Tally(games, [1 + games / 9, 0, 0, games / 14, 0], [], games * 20, games / 12), [], here, [], 5000, 1_760_000_000L + games * 21600L);
            if (games % 9 == 0) b.GoToSale(1_760_000_000L + games * 21600L);
            for (var n = 0; n < 5 && b.MissedSale(1_760_000_000L + games * 21600L, games % 13) is not null; n++) { }
            if (games % 7 == 0) b.BuyRoom(5000);
            if (games % 10 == 0) b.Enlarge(games / 10 % 4, 5000);
            foreach (var p in here.Skip(games % 5).Take(6)) b.Put(p.Shot.ImagePath, games % (b.Rooms.Count + 1), here);
            if (!b.TakeReward(here) && b.Asked is { Kind: HomeBase.Buys } && here.FirstOrDefault(p => b.CanGive(p.Rank)) is { } sold) b.Give(sold.Shot.ImagePath, here);
            if (games % 11 == 0) b.Refuse();
            if (games % 8 == 0) b.Fill(games / 8 % (b.Rooms.Count + 1), here);
        }
        // The house, three themes, someone out of their frames, their lines, then a few games more.
        while (b.Rooms.Count < 4) b.BuyRoom(5000);
        b.BuyHouse(5000);
        b.SetTheme(1, "plage, mer", 0);
        b.SetTheme(2, "forêt", 0);
        b.SetTheme(3, "Châteaux", 0);
        var shown = b.ShownIn(Portraits());
        b.Embody("zoe", "Zoé", "  Rit \"tout\"\nle temps. ", shown, 9000);
        b.Voice("zoe", 1, b.People[0].Looks[0].Lines.ToArray(), ["un", "deux", "trois", "quatre", "cinq"]);
        b.SetLine(0, 2, 4, "« Reste là »");
        b.FillAll(pictures);
        for (var games = 60; games < 66; games++) b.Settle(new HomeBase.Tally(games, [8, 0, 0, 5, 0], [], 1200, 5), [], pictures, [], 5000, 1_760_000_000L + games * 21600L);
        return b;
    }

    public static void Run(Action<bool, string> check)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var houses = Enumerable.Range(1, 5).SelectMany(l => Enumerable.Range(1, 40).Select(s => new Heist(l, (ulong)s * 104729, Loot))).ToList();
        var guards = string.Join(" ", houses.GroupBy(h => h.Level).Select(g => $"{g.Average(h => h.Awake):0.0}"));
        Console.WriteLine($"heist: 200 houses in {watch.ElapsedMilliseconds} ms, guards at the start by level: {guards}");
        check(houses.All(h => h.Awake >= 1 && h.Places.Distinct().Count() == Loot.Length && h.Guards.Count == h.Awake + Loot.Length + 1), "heist: every house has its guards and its pictures");
        check(houses.All(h => !h.Watched(3, h.Guards.Count)[h.Door] && Enumerable.Range(0, 8).All(t => h.Guards.All(g => g.At(t) == g.At(t + Heist.Period)))), "heist: the door is safe, the rounds come back");
        var one = houses[0];
        check(!one.Move(Heist.Down) && one.Move(Heist.Wait) && one.Turn == 1 && one.Leave() && !one.Move(Heist.Up), "heist: walls, waiting, out by the door");

        // The safe holds at chess too, except for a trapped picture.
        CollectedPicture? Taken(IReadOnlyList<CollectedPicture> mine, string[] trapped, string[] safe)
        {
            var game = ChessRun.New(4);
            game.Start(2);
            CollectedPicture? got = null;
            foreach (var m in "b1c3 e7e6 c3b5 a7a6 g1f3 a6b5".Split(' '))
                if (game.PlayerToMove) game.PlayerMove(game.Board.Parse(m)); else got = game.ComputerMove(game.Board.Parse(m), mine, trapped, safe) ?? got;
            return got;
        }
        var owned = Pictures(20);
        var cs = owned.Where(p => p.Rank == "C").Select(p => p.Shot.ImagePath).ToArray();
        check(cs.Length > 1 && Taken(owned, [], []) is not null && Taken(owned, [], cs) is null, "chess: nothing taken from the safe");
        check(cs.All(open => Taken(owned, [], cs.Where(c => c != open).ToArray())?.Shot.ImagePath == open), "chess: only the picture out of the safe can be taken");
        check(Taken(owned, [cs[1]], cs)?.Shot.ImagePath == cs[1], "chess: a trapped picture is taken, even from the safe");

        // A bait taken, the house entered, everything replayed when read back.
        var run = ChessRun.New(4);
        run.Start(2);
        var pictures = Pictures(20);
        var traps = new[] { pictures[16].Shot.ImagePath }; // a C
        foreach (var m in "b1c3 e7e6 c3b5 a7a6 g1f3 a6b5".Split(' '))
            if (run.PlayerToMove) run.PlayerMove(run.Board.Parse(m)); else run.ComputerMove(run.Board.Parse(m), pictures, traps);
        check(run.Doors is [{ Level: 2 }] && run.Hostages is [{ } h0] && h0.Path == traps[0], "heist: the trapped picture is the one taken, a door opens");
        run.Enter([traps[0]]);
        check(run.Phase == ChessRun.Play && run.Doors.Count == 1, "heist: not in the middle of a game");
        run.GiveUp();
        run.Enter([traps[0]]);
        check(run is { Phase: ChessRun.Rob, House: not null } && run.Doors.Count == 0 && run.House.Loot.SequenceEqual([0, 1, 2, 3, 5]), "heist: the bait, the levels up to one above, the vault");
        run.RobMove(Heist.Wait);
        run.RobMove(Heist.Wait);
        var again = ChessRun.FromJson(run.ToJson())!;
        check(again.ToJson() == run.ToJson() && again.House!.Turn == 2, "heist: read back under way");
        var mine = run.RobLeave();
        check(mine is { Count: 0 } && run.House!.Out && ChessRun.FromJson(run.ToJson())!.ToJson() == run.ToJson(), "heist: out with nothing");
        run.RobClose();
        check(run is { Phase: ChessRun.Menu, House: null, Hostages.Count: 1 } && run.Ransom(traps[0], 50) && run.Bank == -50 && run.Hostages.Count == 0, "chess: a hostage ransomed");

        // Someone who goes straight for a picture and back, off the watched squares, always gets out with it.
        check(houses.All(Rob), "heist: any picture can be reached and carried out");
        // Luck adds up.
        var luck = ChessRun.New(9);
        check(luck.SChance(1, 0) == 5 && luck.SChance(4, 6) == 46 && luck.SChance(5, 0) == 100, "chess: the S picture's chance by level, with the wall's");

        // The base.
        var b = HomeBase.New(5, new HomeBase.Tally(0, new int[5], []));
        check(!b.Announced && b.Settle(new HomeBase.Tally(5, new int[5], []), [], pictures, [], 0, 1000) && b is { Attacks: 0, NextAttack: 0 }, "base: no attack before it is opened");
        b.Open();
        const long H = 3600;
        b.Settle(new HomeBase.Tally(7, new int[5], []), [], pictures, [], 0, 1000);
        check(b is { Announced: true, Attacks: 0 } && b.NextAttack is >= 1000 + 10 * H and < 1000 + 40 * H && !b.BuyGuards(10) && b.BuyGuards(100) && b.Purse == -40, "base: the attack planned at its hour, guards paid");
        check(!b.Settle(new HomeBase.Tally(7, new int[5], []), [], pictures, [], 0, b.NextAttack - 1) && b.Attacks == 0, "base: nothing before the hour");
        var hour = b.NextAttack;
        check(b.Settle(new HomeBase.Tally(7, new int[5], []), [], pictures, [], 0, hour) && b.Attacks == 1 && !b.Guards && b.NextAttack >= hour + 10 * H, "base: attacked at its hour, without a game played");
        var away = HomeBase.FromJson(b.ToJson())!;
        away.Settle(new HomeBase.Tally(7, new int[5], []), [], pictures, [], 0, hour + 1000 * H);
        check(away.Attacks == 4 && away.NextAttack > hour + 1000 * H, "base: three attacks at most in one absence");
        for (var i = 0; i < 4; i++) b.Put(pictures[i].Shot.ImagePath, HomeBase.InSafe, pictures);
        check(b.Safe.Count == 3, "base: three places in the safe");
        for (var g = 8; g < 200; g++) b.Settle(new HomeBase.Tally(g, new int[5], []), [], pictures.Where(p => b.Stolen.All(m => m.Path != p.Shot.ImagePath)).ToList(), [], 0, hour + g * 12 * H);
        check(b.Stolen.Count is 15 or 16 && b.Stolen.All(m => !b.Safe.Contains(m.Path)) && GameState.Gone(b.ToJson()).Count == b.Stolen.Count, "base: thieves never open the safe, and leave when nothing is worth it");
        var freed = new List<string>();
        var (best, all) = (b.Stolen.Count(m => m.Rank == "S"), b.Stolen.Count);
        b.Settle(new HomeBase.Tally(200, [0, 0, 0, 0, 1], []), [new("x", "D", false)], pictures, freed);
        check(b.Stolen.Count(m => m.Rank == "S") == best - 1 && b.Stolen.Count == all - 1 && freed.Count == 0, "base: a board of rank S beaten brings back the best one lost");
        check(HomeBase.FromJson(b.ToJson())!.ToJson() == b.ToJson(), "base: read back");
        var sale = Enumerable.Range(1, 20).Select(i => AuctionSale.New((ulong)i, [("p", "A")])).First(s => s.LentLot > 0);
        check(sale.Rank(sale.LentLot) == "A" && AuctionSale.FromJson(sale.ToJson())!.ToJson() == sale.ToJson() && GameState.Kind(sale.ToJson()) == AuctionSale.Kind, "auction: a lost picture among the lots, at its rank");
        // The special sales: the first at once, their hours vary, missed or gone to.
        var plan = HomeBase.New(8, new HomeBase.Tally(0, new int[5], []));
        check(plan.MissedSale(1000, 0) is null && plan.SaleOpens == 0 && plan.MissedSale(1000, 2) is null && plan.SaleIsOpen(1000) && plan.SaleCloses is >= 1000 + 6 * H and < 1000 + 14 * H, "special sale: the first opens at once");
        var (gaps, opens) = (new HashSet<long>(), new HashSet<long>());
        for (var i = 0; i < 50; i++)
        {
            var (from, to) = (plan.SaleOpens, plan.SaleCloses);
            var told = plan.Upcoming(7);
            if (told.Count != 3 || told[0] != new HomeBase.SaleSlot(from, to, 3) || told[2].Lots != 1) opens.Add(-1);
            var got = i % 2 == 0 ? plan.MissedSale(to, 5) : plan.GoToSale(from + 60);
            if (got is not { } g1 || g1.Opened != from || plan.SaleOpens - to is < 20 * 3600 or >= 60 * 3600 || plan.GoToSale(to) is not null) opens.Add(-1);
            if (told[1].Opens != plan.SaleOpens || told[1].Closes != plan.SaleCloses) opens.Add(-1); // the hours told are kept
            gaps.Add(plan.SaleOpens - to);
            opens.Add(to - from);
        }
        check(!opens.Contains(-1) && gaps.Count > 40 && opens.Count > 30 && plan.SaleTurn == 50 && HomeBase.FromJson(plan.ToJson())!.ToJson() == plan.ToJson(), "special sale: varying hours, missed or gone to, read back");
        // A collector's house.
        var raid = Raid.New(77, Raid.Loot(Held, 1));
        check(raid is { Who: 1, House.Level: 5 } && raid.Paths.Count == 4 && GameState.Coins(raid.ToJson()) == -150 && GameState.Found(raid.ToJson()).Count == 0 && Raid.FromJson(raid.ToJson())!.ToJson() == raid.ToJson(), "raid: a house as hard as its best picture, the tools paid");
        check(Enumerable.Range(1, 40).All(s => Rob(Raid.New((ulong)s * 7919, Raid.Loot(Held, 1)).House)), "raid: any picture can be reached and carried out");
        var done = Raid.FromJson(Robbed())!;
        check(done.House is { Out: true, Taken.Count: > 0 } && GameState.Found(Robbed()).SequenceEqual(done.House.Taken.Select(i => done.Paths[i])) && Raid.IsAhead(done, raid) == (done.House.Seed == raid.House.Seed), "raid: what is carried out is found");
        Compare(check);
    }

    /// <summary>What the collectors hold in the checks: two S in one house among them.</summary>
    private static readonly List<AuctionSale.HeldPicture> Held = Enumerable.Range(0, 12).Select(i => new AuctionSale.HeldPicture("h" + i.ToString("00"), "DCBASS"[i % 6].ToString(), "", i % 3 == 0 ? 2 : 1)).ToList();

    // The shortest way to one picture and out, as a finished break-in's state.
    private static string Robbed()
    {
        var start = Raid.New(77, Raid.Loot(Held, 1));
        var todo = new Queue<string>([""]);
        var seen = new HashSet<(int, int, int)>();
        while (todo.Count > 0)
        {
            var steps = todo.Dequeue();
            for (var m = 0; m < 5; m++)
            {
                var raid = Raid.FromJson(start.ToJson())!;
                foreach (var c in steps) raid.House.Move(c - '0');
                if (!raid.House.Move(m) || raid.House.Caught) continue;
                if (raid.House.Taken.Count > 0 && raid.House.Leave()) return raid.ToJson();
                if (seen.Add((raid.House.At, raid.House.Turn % Heist.Period, raid.House.Taken.Sum(i => 1 << i)))) todo.Enqueue(steps + m);
            }
        }
        return "";
    }

    // Every state there is (square, turn, picture taken): is there a way in to that picture, then out, for each of them?
    private static bool Rob(Heist h)
    {
        var seen = new HashSet<(int At, int Turn, int Taken)>();
        var todo = new Queue<(int At, int Turn, int Taken)>();
        var carried = new HashSet<int>();
        todo.Enqueue((h.Door, 0, -1));
        while (todo.Count > 0)
        {
            var (at, turn, taken) = todo.Dequeue();
            if (taken >= 0 && at == h.Door) carried.Add(taken);
            var next = (turn + 1) % Heist.Period;
            var danger = h.Watched(next, h.GuardsUp(taken < 0 ? 0 : h.Loot[taken] == Heist.Vault ? 2 : 1));
            for (var m = 0; m < 5; m++)
            {
                var to = h.To(at, m);
                if (to < 0 || danger[to]) continue;
                var here = Array.IndexOf(h.Places, to);
                if (here >= 0 && taken >= 0 && here != taken) continue;
                var state = (to, next, here >= 0 ? here : taken);
                if (seen.Add(state)) todo.Enqueue(state);
            }
        }
        return carried.Count == h.Loot.Length;
    }

    private static void Compare(Action<bool, string> check)
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !Directory.Exists(Path.Combine(folder.FullName, "android", "app"))) folder = folder.Parent;
        if (folder is null) return;
        var file = Path.Combine(folder.FullName, "android", "app", "src", "test", "resources", "ladder", "heist-pc.txt");
        var lines = Reference();
        if (Environment.GetEnvironmentVariable("ECRIRE_CHESS_PC") == "1") File.WriteAllText(file, string.Join("\n", lines) + "\n");
        check(File.Exists(file) && File.ReadAllLines(file).SequenceEqual(lines), "heist: heist-pc.txt (replayed by the phone) is what these rules give");
    }
}
