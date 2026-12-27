using System.Globalization;

namespace AkashicRecords.Domain;

/// <summary>
/// « Les échecs à otages » (docs/echecs/RULES.md): a series of five levels, ranks D to S, each hiding a picture; any level can be
/// played at any time. This is the series' saved state (LadderGame.State as JSON): the moves of the game under way, the coins,
/// the levels won, the pictures held hostage. Pure; the phone's ChessRun.kt is the same line for line: change both.
/// </summary>
public sealed class ChessRun
{
    public const int Levels = ChessEngine.Levels, Tiles = 7, MaxTaken = 3, PawnOneIn = 4;
    public const string Kind = "chess";
    public const string Mark = GameState.Start + Kind + "\"";
    /// <summary>Phases: a level is to be picked; a game is under way; it is over (its result is shown).</summary>
    public const string Menu = "menu", Play = "play", Over = "over", Rob = "rob";
    /// <summary>What a mate gives as a chance (out of 100) to win the S picture, by level. Each miss adds as much to the next.</summary>
    private static readonly int[] Chances = { 5, 10, 20, 40, 100 };
    private const int MaxBaits = 3;
    public const string Win = "win", Loss = "loss", Draw = "draw";
    /// <summary>Why a game ended.</summary>
    public const string ByMate = "mate", ByStalemate = "stalemate", ByRepetition = "repetition", ByFifty = "fifty", ByMaterial = "material", ByGivingUp = "quit";

    /// <summary>A picture held by a level (its ImagePath).</summary>
    public sealed record Hostage(int Level, string Path);
    /// <summary>A trap that worked: the level's house is open, its bait inside.</summary>
    public sealed record OpenDoor(int Level, string Bait);

    public ulong Seed { get; private set; }
    /// <summary>The look picked for this series' pictures (LadderPrompts.Twists).</summary>
    public int Twist { get; private set; }
    /// <summary>Grows at each change: the further copy of two devices is the one kept.</summary>
    public int Step { get; private set; }
    public string Phase { get; private set; } = Menu;
    /// <summary>The level played, or played last.</summary>
    public int Level { get; private set; } = 1;
    /// <summary>How many games were started; the odd ones are played with white.</summary>
    public int Game { get; private set; }
    public string Result { get; private set; } = "";
    public string Reason { get; private set; } = "";
    /// <summary>The coins of the finished games.</summary>
    public int Bank { get; private set; }
    /// <summary>The bonus and the hostages back, of the last game.</summary>
    public int Bonus { get; private set; }
    public int Freed { get; private set; }
    /// <summary>The hostages taken during this game.</summary>
    public int Stolen { get; private set; }
    /// <summary>The S picture's chance: added by the misses so far, and by the wall of the base for the game under way.</summary>
    public int Pity { get; private set; }
    public int Charm { get; private set; }
    /// <summary>The last game's mate won the S picture by luck.</summary>
    public bool Lucky { get; private set; }
    /// <summary>The doors open to a break-in, oldest first.</summary>
    public List<OpenDoor> Doors { get; } = new();
    /// <summary>The break-in under way or just over, and the player's own pictures in the house (the loots of value 0, in order).</summary>
    public Heist? House { get; private set; }
    public List<string> Baits { get; } = new();
    public List<int> Won { get; } = new();
    /// <summary>Levels won whose picture was not there yet: it is still to be made (a picture deleted since is not).</summary>
    public List<int> Waiting { get; } = new();
    public List<Hostage> Hostages { get; } = new();
    public List<int> Moves { get; } = new();
    /// <summary>The pieces taken by the player, and by the computer, in order.</summary>
    public List<int> Caught { get; } = new();
    public List<int> Lost { get; } = new();
    /// <summary>The position; its moves are played through this class only.</summary>
    public ChessBoard Board { get; private set; } = new();

    public static ChessRun New(ulong seed) => new() { Seed = seed & 0x1FFFFFFFFFFFFF, Twist = (int)(seed % (ulong)LadderPrompts.Twists.Length) };

    /// <summary>The floor (1..15) whose sentence and richness a level's picture takes: those of the conquest's boards.</summary>
    public static int Stage(int level) => ConquestRun.Stage(level);
    public static string Rank(int level) => ConquestRun.Rank(level);

    /// <summary>What a piece (1..6) is worth.</summary>
    public static int Value(int piece) => piece switch { ChessBoard.Pawn => 1, ChessBoard.Knight or ChessBoard.Bishop => 3, ChessBoard.Rook => 5, ChessBoard.Queen => 9, _ => 0 };
    public static int MateBonus(int level) => level switch { 1 => 40, 2 => 80, 3 => 130, 4 => 200, _ => 300 };
    /// <summary>The rank of the picture taken with a piece.</summary>
    public static string HostageRank(int piece) => piece switch { ChessBoard.Pawn => "D", ChessBoard.Knight or ChessBoard.Bishop => "C", ChessBoard.Rook => "B", _ => "A" };

    public bool Playing => Phase == Play;
    public bool PlayerIsWhite => Game % 2 == 1;
    public bool PlayerToMove => Playing && Board.WhiteToMove == PlayerIsWhite;
    public bool ComputerToMove => Playing && Board.WhiteToMove != PlayerIsWhite;
    public bool HasWon(int level) => Won.Contains(level);
    /// <summary>What the pieces taken in this game bring.</summary>
    public int GameCoins => Caught.Sum(Value) * Level;
    public int Coins => Bank + (Playing ? GameCoins : 0);
    /// <summary>The chance (out of 100) that a mate at this level wins the S picture; 0 once it is won.</summary>
    public int SChance(int level, int charm) => HasWon(Levels) ? 0 : Math.Min(100, Chances[level - 1] + (level == Levels ? 0 : Pity + charm));
    /// <summary>The coins asked for a hostage's return.</summary>
    public static int RansomPrice(string rank) => rank switch { "D" => 20, "C" => 50, "B" => 100, "A" => 180, _ => 320 };
    /// <summary>What the computer draws its luck from, for the move to come.</summary>
    public ulong MoveSeed => Seed * 31 + (ulong)Game * 1_000_003 + (ulong)Moves.Count;

    public void Start(int level, int charm = 0)
    {
        if (Playing || Phase == Rob || level < 1 || level > Levels) return;
        Level = level;
        Game++;
        Phase = Play;
        Result = Reason = "";
        Bonus = Freed = Stolen = 0;
        Charm = charm;
        Lucky = false;
        Moves.Clear();
        Caught.Clear();
        Lost.Clear();
        Board = new ChessBoard();
        Step++;
    }

    /// <summary>Back to the choice of a level, once the result is seen.</summary>
    public void Leave()
    {
        if (Phase != Over) return;
        Phase = Menu;
        Step++;
    }

    /// <summary>The player's move; false when it is not one.</summary>
    public bool PlayerMove(int move)
    {
        if (!PlayerToMove || !Board.LegalMoves().Contains(move)) return false;
        Apply(move);
        Step++;
        return true;
    }

    /// <summary>The computer's move. When it takes a piece, it may take a picture of the collection too: the one returned.
    /// Never one of the base's safe, unless it is trapped.</summary>
    public CollectedPicture? ComputerMove(int move, IReadOnlyList<CollectedPicture> collection, IReadOnlyCollection<string>? traps = null, IReadOnlyCollection<string>? safe = null)
    {
        if (!ComputerToMove || !Board.LegalMoves().Contains(move)) return null;
        var luck = MoveSeed ^ 0x5EED;
        var before = Lost.Count;
        Apply(move);
        Step++;
        if (Lost.Count == before || Stolen >= MaxTaken) return null;
        var piece = Lost[^1];
        if (piece == ChessBoard.Pawn && ChessBoard.Mix(ref luck) % PawnOneIn != 0) return null;
        var rank = HostageRank(piece);
        var there = collection.Where(c => c.Rank == rank && Hostages.All(h => h.Path != c.Shot.ImagePath)
            && (safe?.Contains(c.Shot.ImagePath) != true || traps?.Contains(c.Shot.ImagePath) == true)).OrderBy(c => c.Shot.ImagePath, StringComparer.Ordinal).ToList();
        if (there.Count == 0) return null;
        // A trapped picture is always the one it takes: its house opens.
        var bait = traps is null ? null : there.FirstOrDefault(c => traps.Contains(c.Shot.ImagePath));
        var taken = bait ?? there[(int)(ChessBoard.Mix(ref luck) % (ulong)there.Count)];
        if (bait is not null) Doors.Add(new OpenDoor(Level, bait.Shot.ImagePath));
        // A move that mates ends the game: the picture is taken all the same.
        Hostages.Add(new Hostage(Level, taken.Shot.ImagePath));
        Stolen++;
        return taken;
    }

    public void GiveUp()
    {
        if (!Playing) return;
        Finish(Loss, ByGivingUp);
        Step++;
    }

    private void Apply(int move)
    {
        var taken = Board.Taken(move);
        if (taken > 0) (PlayerToMove ? Caught : Lost).Add(taken);
        Board.Make(move);
        Moves.Add(move);
        var end = Board.Outcome();
        if (end == ChessBoard.End.None) return;
        if (end == ChessBoard.End.Mate) Finish(ComputerToMove ? Win : Loss, ByMate);
        else Finish(Draw, end switch { ChessBoard.End.Stalemate => ByStalemate, ChessBoard.End.Repetition => ByRepetition, ChessBoard.End.FiftyMoves => ByFifty, _ => ByMaterial });
    }

    private void Finish(string result, string reason)
    {
        (Result, Reason) = (result, reason);
        Bonus = result == Win ? MateBonus(Level) : 0;
        Bank += GameCoins + Bonus;
        Phase = Over;
        if (result != Win) return;
        if (Level < Levels && !HasWon(Levels))
        {
            var luck = MoveSeed ^ 0x57A2;
            Lucky = (int)(ChessBoard.Mix(ref luck) % 100) < SChance(Level, Charm);
            Pity = Lucky ? 0 : Math.Min(100, Pity + Chances[Level - 1]);
            if (Lucky) Gain(Levels);
        }
        Gain(Level);
        Freed = Hostages.RemoveAll(h => h.Level <= Level);
    }

    private void Gain(int level)
    {
        if (HasWon(level)) return;
        Won.Add(level);
        Waiting.Add(level);
    }

    /// <summary>These pictures go back to the collection (found in another game, carried out of a house). Returns how many were here.</summary>
    public int Free(IReadOnlyCollection<string> paths)
    {
        var n = Hostages.RemoveAll(h => paths.Contains(h.Path));
        if (n > 0) Step++;
        return n;
    }

    /// <summary>A hostage of this series back against coins; false when it is not here.</summary>
    public bool Ransom(string path, int coins)
    {
        if (Free([path]) == 0) return false;
        Bank -= coins;
        return true;
    }

    // ------------------------------------------------------------------ the break-in (Heist)

    /// <summary>Into the house of the oldest open door, with every picture held, whatever the series: the bait if it still is, two
    /// others at most; then the pictures of this series not won yet, up to one rank above the level, and the vault's.</summary>
    public void Enter(IReadOnlyCollection<string> hostages)
    {
        if (Phase is not (Menu or Over) || Doors.Count == 0) return;
        var door = Doors[0];
        Doors.RemoveAt(0);
        Baits.Clear();
        Baits.AddRange(hostages.Distinct().OrderBy(p => p == door.Bait ? 0 : 1).ThenBy(p => p, StringComparer.Ordinal).Take(MaxBaits));
        var loot = Baits.Select(_ => 0).Concat(Enumerable.Range(1, Levels).Where(l => !HasWon(l) && (l <= door.Level + 1 || l == Levels))).ToList();
        House = new Heist(door.Level, (Seed * 13 + (ulong)Step) & 0x1FFFFFFFFFFFFF, loot);
        Freed = 0;
        Phase = Rob;
        Step++;
    }

    public bool RobMove(int move)
    {
        if (Phase != Rob || House is null || !House.Move(move)) return false;
        Step++;
        return true;
    }

    /// <summary>Out with what was taken: the levels' pictures are won. Returns the player's own pictures carried out (to be freed in
    /// every series), or null when that is not possible now.</summary>
    public List<string>? RobLeave()
    {
        if (Phase != Rob || House is null || !House.Leave()) return null;
        foreach (var i in House.Taken) if (House.Loot[i] > 0) Gain(House.Loot[i]);
        var mine = House.Taken.Where(i => House.Loot[i] == 0).Select(i => Baits[i]).ToList();
        Free(mine);
        Step++;
        return mine;
    }

    /// <summary>The break-in is over and its end seen.</summary>
    public void RobClose()
    {
        if (Phase != Rob || House is not { Over: true }) return;
        House = null;
        Baits.Clear();
        Phase = Menu;
        Step++;
    }

    /// <summary>In another series: the hostages of the levels up to this one go back, after a win. Returns how many.</summary>
    public int Free(int level)
    {
        var n = Hostages.RemoveAll(h => h.Level <= level);
        if (n > 0) Step++;
        return n;
    }

    /// <summary>The hostages of older series freed with this win, added to the count shown.</summary>
    public void AlsoFreed(int n)
    {
        if (n == 0) return;
        Freed += n;
        Step++;
    }

    /// <summary>The pictures that are there now wait no more; true when that changed something.</summary>
    public bool NotePictures(IReadOnlyCollection<int> stagesMade)
    {
        if (Waiting.RemoveAll(l => stagesMade.Contains(Stage(l))) == 0) return false;
        Step++;
        return true;
    }

    /// <summary>The level whose picture is to be made next, or 0: the one played, those won without it, then (for the series being
    /// played) the next one to win and the one after.</summary>
    public int NextPicture(IReadOnlyCollection<int> stagesMade, bool current = true)
    {
        bool Missing(int level) => !stagesMade.Contains(Stage(level));
        if (current && Playing && !HasWon(Level) && Missing(Level)) return Level;
        foreach (var level in Waiting) if (Missing(level)) return level;
        if (!current) return 0;
        var ahead = 0;
        for (var i = 0; i < Levels && ahead < 2; i++)
        {
            var level = (Level - 1 + i) % Levels + 1;
            if (HasWon(level)) continue;
            if (Missing(level)) return level;
            ahead++;
        }
        return 0;
    }

    /// <summary>Which tiles of the hidden picture are open: one per point of the pieces taken, side by side when possible.</summary>
    public bool[] Open()
    {
        var open = new bool[Tiles * Tiles];
        if (HasWon(Level)) { Array.Fill(open, true); return open; }
        var luck = Seed * 17 + (ulong)Game;
        foreach (var piece in Caught)
        {
            var last = -1;
            for (var i = Value(piece); i > 0; i--)
            {
                var beside = new List<int>();
                var any = new List<int>();
                for (var t = 0; t < open.Length; t++)
                {
                    if (open[t]) continue;
                    any.Add(t);
                    if (last >= 0 && Math.Abs(t % Tiles - last % Tiles) + Math.Abs(t / Tiles - last / Tiles) == 1) beside.Add(t);
                }
                if (any.Count == 0) return open;
                var from = beside.Count > 0 ? beside : any;
                last = from[(int)(ChessBoard.Mix(ref luck) % (ulong)from.Count)];
                open[last] = true;
            }
        }
        return open;
    }

    public static bool IsAhead(ChessRun a, ChessRun b) => a.Seed == b.Seed && a.Step > b.Step;

    public string ToJson()
    {
        static string N(long v) => v.ToString(CultureInfo.InvariantCulture);
        static string S(string v) => "\"" + v.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
        return Mark + ",\"v\":1,\"seed\":" + N((long)Seed) + ",\"twist\":" + N(Twist) + ",\"step\":" + N(Step) + ",\"phase\":" + S(Phase)
               + ",\"level\":" + N(Level) + ",\"game\":" + N(Game) + ",\"result\":" + S(Result) + ",\"reason\":" + S(Reason) + ",\"bank\":" + N(Bank)
               + ",\"bonus\":" + N(Bonus) + ",\"freed\":" + N(Freed) + ",\"stolen\":" + N(Stolen) + ",\"moves\":" + S(string.Join(" ", Moves.Select(ChessBoard.Text)))
               + ",\"levels\":[" + string.Join(",", Won.Select(l => N(l))) + "],\"waiting\":[" + string.Join(",", Waiting.Select(l => N(l)))
               + "],\"held\":[" + string.Join(",", Hostages.Select(h => N(h.Level)))
               + "],\"pity\":" + N(Pity) + ",\"charm\":" + N(Charm) + ",\"lucky\":" + N(Lucky ? 1 : 0)
               + ",\"doors\":[" + string.Join(",", Doors.Select(d => N(d.Level))) + "],\"doorBaits\":[" + string.Join(",", Doors.Select(d => S(d.Bait)))
               + "],\"house\":[" + (House is null ? "" : N(House.Level) + "," + N((long)House.Seed) + "," + N(House.Out ? 1 : 0))
               + "],\"loot\":[" + string.Join(",", (House?.Loot ?? []).Select(l => N(l))) + "],\"steps\":" + S(string.Concat(House?.Moves ?? []))
               + ",\"baits\":[" + string.Join(",", Baits.Select(S))
               + "],\"coins\":" + N(Coins) + ",\"won\":[" + string.Join(",", Won.Select(l => N(Stage(l)))) // what every game says (GameState)
               + "],\"gone\":[" + string.Join(",", Hostages.Select(h => S(h.Path))) + "]}";
    }

    public static bool Is(string? json) => json is not null && json.StartsWith(Mark, StringComparison.Ordinal);

    public static ChessRun? FromJson(string? json)
    {
        if (!Is(json)) return null;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json!);
            var r = doc.RootElement;
            int I(string name) => r.GetProperty(name).GetInt32();
            string T(string name) => r.GetProperty(name).GetString() ?? "";
            var run = new ChessRun
            {
                Seed = (ulong)r.GetProperty("seed").GetInt64(), Twist = I("twist"), Step = I("step"), Phase = T("phase"), Level = Math.Clamp(I("level"), 1, Levels),
                Game = I("game"), Result = T("result"), Reason = T("reason"), Bank = I("bank"), Bonus = I("bonus"), Freed = I("freed"), Stolen = I("stolen"),
            };
            foreach (var l in r.GetProperty("levels").EnumerateArray()) run.Won.Add(l.GetInt32());
            foreach (var l in r.GetProperty("waiting").EnumerateArray()) run.Waiting.Add(l.GetInt32());
            var held = r.GetProperty("held");
            var gone = r.GetProperty("gone");
            for (var i = 0; i < gone.GetArrayLength(); i++) run.Hostages.Add(new Hostage(held[i].GetInt32(), gone[i].GetString() ?? ""));
            // Older saves know nothing of what follows.
            if (r.TryGetProperty("pity", out var pity))
            {
                (run.Pity, run.Charm, run.Lucky) = (pity.GetInt32(), I("charm"), I("lucky") != 0);
                var (doors, baits, house) = (r.GetProperty("doors"), r.GetProperty("doorBaits"), r.GetProperty("house"));
                for (var i = 0; i < doors.GetArrayLength(); i++) run.Doors.Add(new OpenDoor(doors[i].GetInt32(), baits[i].GetString() ?? ""));
                foreach (var b in r.GetProperty("baits").EnumerateArray()) run.Baits.Add(b.GetString() ?? "");
                if (house.GetArrayLength() == 3)
                {
                    run.House = new Heist(house[0].GetInt32(), (ulong)house[1].GetInt64(), r.GetProperty("loot").EnumerateArray().Select(l => l.GetInt32()).ToList());
                    foreach (var step in T("steps")) run.House.Move(step - '0');
                    if (house[2].GetInt32() != 0) run.House.Leave();
                }
            }
            if (run.Phase == Rob && run.House is null) run.Phase = Menu;
            foreach (var name in T("moves").Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                var move = run.Board.Parse(name);
                if (move == 0) return null;
                var taken = run.Board.Taken(move);
                if (taken > 0) (run.Board.WhiteToMove == run.PlayerIsWhite ? run.Caught : run.Lost).Add(taken);
                run.Board.Make(move);
                run.Moves.Add(move);
            }
            return run;
        }
        catch (Exception e) when (e is System.Text.Json.JsonException or KeyNotFoundException or InvalidOperationException or FormatException or IndexOutOfRangeException) { return null; }
    }
}
