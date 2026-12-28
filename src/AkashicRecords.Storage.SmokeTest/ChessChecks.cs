using AkashicRecords.Domain;

/// <summary>« Les échecs à otages »: the rules against known counts, the ends of a game, the computer, the hostages. The phone's
/// ChessTest.kt does the same and replays chess-pc.txt, what this computer's engine gave.</summary>
static class ChessChecks
{
    private const string Kiwipete = "r3k2r/p1ppqpb1/bn2pnp1/3PN3/1p2P3/2N2Q1p/PPPBBPPP/R3K2R w KQkq - 0 1";

    // Positions made to catch castling, « en passant », promotion and pin mistakes, with the counts known for them.
    private static readonly (string Fen, long[] Counts)[] Perfts =
    {
        (ChessBoard.StartFen, new long[] { 20, 400, 8902, 197281 }),
        (Kiwipete, new long[] { 48, 2039, 97862 }),
        ("8/2p5/3p4/KP5r/1R3p1k/8/4P1P1/8 w - - 0 1", new long[] { 14, 191, 2812, 43238 }),
        ("r3k2r/Pppp1ppp/1b3nbN/nP6/BBP1P3/q4N2/Pp1P2PP/R2Q1RK1 w kq - 0 1", new long[] { 6, 264, 9467, 422333 }),
        ("rnbq1k1r/pp1Pbppp/2p5/8/2B5/8/PPP1NnPP/RNBQK2R w KQ - 1 8", new long[] { 44, 1486, 62379 }),
        ("r4rk1/1pp1qppp/p1np1n2/2b1p1B1/2B1P1b1/P1NP1N2/1PP1QPPP/R4RK1 w - - 0 10", new long[] { 46, 2079, 89890 }),
    };

    private static long Perft(ChessBoard b, int depth)
    {
        var moves = new int[256];
        var n = b.Moves(moves);
        long count = 0;
        for (var i = 0; i < n; i++)
        {
            if (!b.Make(moves[i])) continue;
            count += depth == 1 ? 1 : Perft(b, depth - 1);
            b.Unmake();
        }
        return count;
    }

    private static ChessBoard Played(string moves, string fen = ChessBoard.StartFen)
    {
        var b = new ChessBoard(fen);
        foreach (var m in moves.Split(' ', StringSplitOptions.RemoveEmptyEntries)) b.Make(b.Parse(m));
        return b;
    }

    private static List<CollectedPicture> Pictures() =>
        Enumerable.Range(0, 12).Select(i => new CollectedPicture(new LadderGame(), new LadderShot { ImagePath = $@"media\ladder\{i:00}.jpg" }, "DCBA"[i % 4].ToString())).ToList();

    /// <summary>A whole game: the player's side is played by the engine at `mine`.</summary>
    private static void PlayOut(ChessRun run, int level, int mine, List<CollectedPicture> collection)
    {
        run.Start(level);
        while (run.Playing)
        {
            if (run.PlayerToMove) run.PlayerMove(new ChessEngine(run.Board).Best(mine, run.MoveSeed));
            else run.ComputerMove(new ChessEngine(run.Board).Best(level, run.MoveSeed), collection);
        }
    }

    /// <summary>What the phone must find too: moves chosen, and series played.</summary>
    private static List<string> Reference()
    {
        var fens = Perfts.Select(p => p.Fen).Append("8/8/8/4k3/8/8/4K3/7R w - - 0 1").Append("7k/8/5K2/6Q1/8/8/8/8 w - - 12 60");
        var lines = fens.SelectMany(fen => Enumerable.Range(1, ChessEngine.Levels).Select(level => (fen, level))).AsParallel().AsOrdered().WithDegreeOfParallelism(6).Select(x =>
        {
            var engine = new ChessEngine(new ChessBoard(x.fen));
            var move = engine.Best(x.level, 77);
            return $"best|{x.fen}|{x.level}|{ChessBoard.Text(move)}|{engine.Nodes}|{engine.Score}";
        }).ToList();
        var run = ChessRun.New(12345);
        foreach (var (level, mine) in new[] { (1, 3), (3, 1), (2, 4) })
        {
            PlayOut(run, level, mine, Pictures());
            lines.Add($"run|{level}|{mine}|{string.Concat(run.Open().Select(o => o ? '1' : '0'))}|{run.ToJson()}");
            run.Leave();
        }
        return lines;
    }

    public static void Run(Action<bool, string> check)
    {
        var counted = Perfts.AsParallel().AsOrdered().WithDegreeOfParallelism(6).Select(p =>
        {
            var b = new ChessBoard(p.Fen);
            var key = b.Key;
            var found = Enumerable.Range(1, p.Counts.Length).Select(d => Perft(b, d)).ToArray();
            return (Ok: found.SequenceEqual(p.Counts) && b.Key == key, Found: string.Join(", ", found));
        }).ToList();
        foreach (var (ok, found) in counted) check(ok, $"chess: legal moves counted {found}");
        // The key kept along the moves is the one of the position read afresh.
        check(Played("e2e4 c7c5 e4e5 d7d5").Key == new ChessBoard("rnbqkbnr/pp2pppp/8/2ppP3/8/8/PPPP1PPP/RNBQKBNR w KQkq d6 0 3").Key
              && Played("e1g1 e8c8", Kiwipete).Key == new ChessBoard("2kr3r/p1ppqpb1/bn2pnp1/3PN3/1p2P3/2N2Q1p/PPPBBPPP/R4RK1 w - - 2 2").Key, "chess: a position's key, castling and « en passant » included");

        check(Played("f2f3 e7e5 g2g4 d8h4").Outcome() == ChessBoard.End.Mate, "chess: mate");
        check(new ChessBoard("7k/5Q2/6K1/8/8/8/8/8 b - - 0 1").Outcome() == ChessBoard.End.Stalemate, "chess: stalemate");
        check(Played("g1f3 g8f6 f3g1 f6g8 g1f3 g8f6 f3g1").Outcome() == ChessBoard.End.None && Played("g1f3 g8f6 f3g1 f6g8 g1f3 g8f6 f3g1 f6g8").Outcome() == ChessBoard.End.Repetition,
            "chess: the same position a third time is a draw");
        check(new ChessBoard("7k/8/8/8/8/8/R7/K7 w - - 99 80").Outcome() == ChessBoard.End.None && Played("a2b2", "7k/8/8/8/8/8/R7/K7 w - - 99 80").Outcome() == ChessBoard.End.FiftyMoves
              && Played("a1a8", "7k/8/6K1/8/8/8/8/R7 w - - 99 80").Outcome() == ChessBoard.End.Mate, "chess: 50 moves, a mate on the last one counts");
        // Bare kings, one knight, one bishop, a bishop each on one colour; then enough: two knights, bishops on two colours, a pawn, a knight each.
        var material = new[] { "7k/8/8/8/8/8/8/K7", "7k/8/8/8/8/8/N7/K7", "7k/8/8/8/8/8/B7/K7", "5b1k/8/8/8/8/8/8/K1B5", "7k/8/8/8/8/8/NN6/K7", "6bk/8/8/8/8/8/8/K1B5", "7k/8/8/8/8/8/P7/K7", "6nk/8/8/8/8/8/N7/K7" };
        check(string.Concat(material.Select(f => new ChessBoard(f + " w - - 0 1").Outcome() == ChessBoard.End.Material ? '1' : '0')) == "11110000", "chess: not enough material");

        var two = new ChessBoard("6k1/5ppp/8/8/8/8/1r3PPP/R2R2K1 w - - 0 1");
        check(new[] { 2, 3, 4, 5 }.All(l => ChessBoard.To(new ChessEngine(two).Best(l, 5)) / 8 == 7), "chess: a mate on the last rank is found from level 2");
        check(new[] { 2, 3, 4, 5 }.All(l => ChessBoard.Text(new ChessEngine(new ChessBoard("3qk3/8/8/8/3Q4/8/8/4K3 b - - 0 1")).Best(l, 9)) == "d8d4"), "chess: a queen offered is taken from level 2");
        var stopped = new ChessEngine(new ChessBoard(Kiwipete)) { Cancelled = true };
        stopped.Best(5, 1);
        check(stopped.Nodes <= 2, "chess: a search given up ends at once");

        // The series.
        var run = ChessRun.New(4);
        check(run is { Coins: 0, Phase: ChessRun.Menu } && run.NextPicture([]) == 1 && run.NextPicture([1]) == 2 && run.NextPicture([1, 5]) == 3 && run.NextPicture([.. Enumerable.Range(1, 5).Select(ChessRun.Stage)]) == 0 && run.NextPicture([], current: false) == 0,
            "chess: every picture made ahead");
        run.Start(4);
        check(run is { PlayerIsWhite: true, PlayerToMove: true } && run.NextPicture([1, 5]) == 4 && !run.PlayerMove(ChessBoard.Move(12, 36)) && run.ComputerMove(ChessBoard.Move(12, 28), []) is null && run.Moves.Count == 0,
            "chess: the level played comes first; only legal moves, each in turn");
        foreach (var m in "e2e4 d7d5 e4d5 d8d5 b1c3 d5a2 a1a2".Split(' '))
            if (run.PlayerToMove) run.PlayerMove(run.Board.Parse(m)); else run.ComputerMove(run.Board.Parse(m), []);
        check(run.Coins == (1 + 9) * 4 && run.Lost.Count == 2 && run.Open().Count(o => o) == 10 && run.Hostages.Count == 0, "chess: coins by value and level, tiles by value; no collection, no hostage");
        var again = ChessRun.FromJson(run.ToJson())!;
        check(again.ToJson() == run.ToJson() && again.Board.Key == run.Board.Key && again.Open().SequenceEqual(run.Open()), "chess: a game under way read back");
        run.GiveUp();
        check(run is { Result: ChessRun.Loss, Reason: ChessRun.ByGivingUp, Coins: 40, Phase: ChessRun.Over } && run.Won.Count == 0 && ChessRun.IsAhead(run, again) && !ChessRun.IsAhead(again, run), "chess: given up, the coins stay");

        // A knight taken by the computer: a picture of rank C, back once a level at least as strong is beaten.
        run = ChessRun.New(4);
        run.Start(2);
        CollectedPicture? taken = null;
        foreach (var m in "b1c3 e7e6 c3b5 a7a6 g1f3 a6b5".Split(' '))
            if (run.PlayerToMove) run.PlayerMove(run.Board.Parse(m)); else taken = run.ComputerMove(run.Board.Parse(m), Pictures());
        check(taken is { Rank: "C" } && GameState.Gone(run.ToJson()) is [var path] && path == taken.Shot.ImagePath && ChessRun.FromJson(run.ToJson())!.ToJson() == run.ToJson(), "chess: a piece taken, a hostage of its rank");
        run.GiveUp();
        PlayOut(run, 1, 4, []);
        check(run is { Result: ChessRun.Win, Hostages.Count: 1, Freed: 0 } && !run.PlayerIsWhite && GameState.Won(run.ToJson()) is [1] && run.Bonus == 40, "chess: a weaker level beaten does not give it back, its picture is won");
        check(run.NextPicture([], current: false) == 1 && run.NotePictures([1]) && run.NextPicture([], current: false) == 0, "chess: a picture won before it was made is made; one deleted since is not");
        PlayOut(run, 2, 5, []);
        check(run is { Result: ChessRun.Win, Hostages.Count: 0, Freed: 1 } && GameState.Gone(run.ToJson()).Count == 0, "chess: the level beaten, the hostage is back");

        Compare(check);
    }

    private static void Compare(Action<bool, string> check)
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !Directory.Exists(Path.Combine(folder.FullName, "android", "app"))) folder = folder.Parent;
        if (folder is null) return;
        var file = Path.Combine(folder.FullName, "android", "app", "src", "test", "resources", "ladder", "chess-pc.txt");
        var lines = Reference();
        if (Environment.GetEnvironmentVariable("ECRIRE_CHESS_PC") == "1") File.WriteAllText(file, string.Join("\n", lines) + "\n");
        check(File.Exists(file) && File.ReadAllLines(file).SequenceEqual(lines), "chess: chess-pc.txt (replayed by the phone) is what this engine gives");
    }

    /// <summary>CHESS_DUELS=level,games when the engine is tuned: games of a level against the one below, and how long its moves take; nothing else runs.</summary>
    public static void Duels(string asked)
    {
        var (high, games) = (int.Parse(asked.Split(',')[0]), int.Parse(asked.Split(',')[1]));
        {
            int won = 0, drawn = 0, moves = 0;
            long longest = 0, all = 0;
            var gate = new object();
            Parallel.For(0, games, new ParallelOptions { MaxDegreeOfParallelism = 3 }, g =>
            {
                var b = new ChessBoard();
                ChessBoard.End end;
                while ((end = b.Outcome()) == ChessBoard.End.None)
                {
                    var strong = b.WhiteToMove == (g % 2 == 0);
                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    var move = new ChessEngine(b).Best(strong ? high : high - 1, (ulong)(g * 7919 + b.Made));
                    if (strong) lock (gate) { moves++; all += watch.ElapsedMilliseconds; longest = Math.Max(longest, watch.ElapsedMilliseconds); }
                    b.Make(move);
                }
                lock (gate)
                {
                    if (end != ChessBoard.End.Mate) drawn++;
                    else if (b.WhiteToMove != (g % 2 == 0)) won++;
                }
            });
            Console.WriteLine($"chess duels: level {high} against {high - 1}: {won} won, {drawn} drawn, {games - won - drawn} lost; {all / moves} ms a move, {longest} at most");
        }
    }
}
