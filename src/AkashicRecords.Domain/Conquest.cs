using System.Globalization;

namespace AkashicRecords.Domain;

/// <summary>
/// « La conquête » (docs/conquete/RULES.md): five boards, ranks D to S, each hiding a picture. This is a game's saved state
/// (LadderGame.State as JSON): the board reached, the lives, the coins, the pictures won. A board under way is not kept:
/// coming back starts it again with the lives left. Pure; the phone's Conquest.kt is the same line for line.
/// </summary>
public sealed class ConquestRun
{
    public const int Boards = 5, MaxLives = 3;
    /// <summary>How the state's JSON starts: tells these games from the others of the table.</summary>
    public const string Kind = "conquest";
    public const string Mark = GameState.Start + Kind + "\"";
    public const string Play = "play", Won = "won", Over = "over";

    public sealed record Win(int Board, int Percent, int Biggest, int Lives)
    {
        public int SurfaceCoins => Percent;
        public int BiggestCoins => Biggest * 3;
        public int LivesCoins => Lives * 10;
        public int Coins => SurfaceCoins + BiggestCoins + LivesCoins;
    }

    public ulong Seed { get; private set; }
    /// <summary>The look picked for this game's pictures (LadderPrompts.Twists).</summary>
    public int Twist { get; private set; }
    public int Board { get; private set; } = 1;
    public int Lives { get; private set; } = MaxLives;
    /// <summary>Play: the board is to be won; Won: its picture is shown, go on or stop; Over: stopped, lost or finished.</summary>
    public string Phase { get; private set; } = Play;
    public List<Win> Wins { get; } = new();

    public bool IsOver => Phase == Over;
    public int Coins => Wins.Sum(w => w.Coins);
    /// <summary>All five pictures won.</summary>
    public bool Complete => Wins.Count >= Boards;

    public static ConquestRun New(ulong seed) => new() { Seed = seed & 0x1FFFFFFFFFFFFF, Twist = (int)(seed % (ulong)LadderPrompts.Twists.Length) };

    /// <summary>The floor (1..15) whose sentence and richness a board's picture takes: one per rank, the first and the last included.</summary>
    public static int Stage(int board) => board switch { 1 => 1, 2 => 5, 3 => 8, 4 => 12, _ => 15 };

    public static string Rank(int board) => LadderPrompts.Ranks[LadderPrompts.RankOf(Stage(board))].Letter;

    public bool HasWon(int board) => Wins.Any(w => w.Board == board);

    /// <summary>The board whose picture is to be made next (the one played, then the one after it), or 0.</summary>
    public int NextPicture(IReadOnlyCollection<int> stagesMade)
    {
        if (IsOver) return 0;
        for (var b = Board; b <= Math.Min(Boards, Board + 1); b++) if (!stagesMade.Contains(Stage(b))) return b;
        return 0;
    }

    /// <summary>A life lost; the last one ends the game (its pictures and coins stay).</summary>
    public void LoseLife()
    {
        if (Phase != Play) return;
        Lives = Math.Max(0, Lives - 1);
        if (Lives == 0) Phase = Over;
    }

    public void WinBoard(int percent, int biggest)
    {
        if (Phase != Play || HasWon(Board)) return;
        Wins.Add(new Win(Board, Math.Clamp(percent, 0, 100), Math.Clamp(biggest, 0, 100), Lives));
        Phase = Board >= Boards ? Over : Won;
    }

    /// <summary>The next board; a life comes back (three at most).</summary>
    public void GoOn()
    {
        if (Phase != Won) return;
        Board++;
        Lives = Math.Min(MaxLives, Lives + 1);
        Phase = Play;
    }

    public void Stop() => Phase = Over;

    // How far a game is: the further copy of two devices is the one kept.
    private int Progress => (Board * 3 + (Phase == Play ? 0 : Phase == Won ? 1 : 2)) * 10 + (Phase == Play ? MaxLives - Lives : 0);

    public static bool IsAhead(ConquestRun a, ConquestRun b) => a.Seed == b.Seed && a.Progress > b.Progress;

    public string ToJson()
    {
        static string N(long v) => v.ToString(CultureInfo.InvariantCulture);
        return Mark + ",\"v\":1,\"seed\":" + N((long)Seed) + ",\"twist\":" + N(Twist) + ",\"board\":" + N(Board) + ",\"lives\":" + N(Lives)
               + ",\"phase\":\"" + Phase + "\",\"wins\":["
               + string.Join(",", Wins.Select(w => "[" + N(w.Board) + "," + N(w.Percent) + "," + N(w.Biggest) + "," + N(w.Lives) + "]"))
               + "],\"coins\":" + N(Coins) + ",\"won\":[" + string.Join(",", Wins.Select(w => N(Stage(w.Board)))) + "]}"; // what every game says (GameState)
    }

    public static bool Is(string? json) => json is not null && json.StartsWith(Mark, StringComparison.Ordinal);

    public static ConquestRun? FromJson(string? json)
    {
        if (!Is(json)) return null;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json!);
            var r = doc.RootElement;
            var run = new ConquestRun
            {
                Seed = (ulong)r.GetProperty("seed").GetInt64(), Twist = r.GetProperty("twist").GetInt32(),
                Board = Math.Clamp(r.GetProperty("board").GetInt32(), 1, Boards), Lives = Math.Clamp(r.GetProperty("lives").GetInt32(), 0, MaxLives),
                Phase = r.GetProperty("phase").GetString() is Won or Over ? r.GetProperty("phase").GetString()! : Play,
            };
            foreach (var w in r.GetProperty("wins").EnumerateArray()) run.Wins.Add(new Win(w[0].GetInt32(), w[1].GetInt32(), w[2].GetInt32(), w[3].GetInt32()));
            return run;
        }
        catch (Exception e) when (e is System.Text.Json.JsonException or KeyNotFoundException or InvalidOperationException or FormatException or IndexOutOfRangeException) { return null; }
    }
}

/// <summary>
/// One board being played: a square of cells, a taken border, blobs wandering in the hidden part. The player walks on what is
/// taken; walking into the hidden part draws a line, and coming back on taken ground closes it: every hidden part without a
/// blob is won. A blob touching the line costs a life. Fixed steps and its own random numbers: same moves, same game, on
/// both devices.
/// </summary>
public sealed class ConquestBoard
{
    /// <summary>Hidden cells on a side, and with the border.</summary>
    public const int Inner = 60, Side = Inner + 2;
    public const int Goal = 75;
    public const double Step = 1.0 / 60;
    private const double CellsPerTick = 24.0 / 60;

    public const byte Hidden = 0, Taken = 1, Line = 2;
    public const int None = 0, Up = 1, Right = 2, Down = 3, Left = 4;

    /// <summary>What a tick did.</summary>
    public enum Event { Nothing, Piece, Hit, Won }

    public sealed class Blob
    {
        public double X, Y, Dx, Dy, Radius, Turn;
    }

    // Per board: how many blobs, how fast (cells a second).
    private static readonly (int Count, double Speed)[] Levels = { (1, 9), (2, 10), (3, 11), (3, 13.5), (4, 15) };

    private readonly byte[] _cells = new byte[Side * Side];
    private readonly List<int> _line = new();
    private readonly double _speed;
    private ulong _rng;
    private double _steps;
    private int _from; // where the line started: the player goes back there

    public int X { get; private set; } = Side / 2;
    public int Y { get; private set; } = Side - 1;
    public List<Blob> Blobs { get; } = new();
    public IReadOnlyList<int> Trail => _line;
    public bool Drawing => _line.Count > 0;
    public int TakenCells { get; private set; }
    public int LastPieceCells { get; private set; }
    public int BiggestCells { get; private set; }
    /// <summary>Changes each time the taken part does (the screens redraw their mask then).</summary>
    public int Version { get; private set; }

    public static int PercentOf(int cells) => cells * 100 / (Inner * Inner);
    public int Percent => PercentOf(TakenCells);
    public byte Cell(int x, int y) => x < 0 || y < 0 || x >= Side || y >= Side ? Taken : _cells[y * Side + x];

    /// <param name="slow">How much slower the blobs go (%): the wall of the base.</param>
    public ConquestBoard(int board, ulong seed, int slow = 0)
    {
        _rng = seed + (ulong)board * 7919;
        for (var i = 0; i < Side; i++)
            _cells[i] = _cells[(Side - 1) * Side + i] = _cells[i * Side] = _cells[i * Side + Side - 1] = Taken;
        var level = Levels[Math.Clamp(board, 1, Levels.Length) - 1];
        _speed = level.Speed * (100 - Math.Clamp(slow, 0, 60)) / 100;
        for (var i = 0; i < level.Count; i++)
        {
            var blob = new Blob { X = 14 + Next01() * 34, Y = 12 + Next01() * 28, Radius = i == 0 ? 3.4 : 2.6 };
            Aim(blob);
            Blobs.Add(blob);
        }
        _from = Y * Side + X;
    }

    // SplitMix64, as RogueRun.Next01.
    private double Next01()
    {
        _rng += 0x9E3779B97F4A7C15UL;
        var z = _rng;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        z ^= z >> 31;
        return (z >> 11) * (1.0 / 9007199254740992.0);
    }

    // A new heading, never quite along an axis (a blob going back and forth on one row would be no danger).
    private void Aim(Blob b)
    {
        var x = 0.35 + Next01() * 0.65;
        var y = 0.35 + Next01() * 0.65;
        var length = Math.Sqrt(x * x + y * y);
        b.Dx = x / length * (Next01() < 0.5 ? -1 : 1);
        b.Dy = y / length * (Next01() < 0.5 ? -1 : 1);
        b.Turn = 1.2 + Next01() * 2;
    }

    /// <summary>One step of 1/60 s with the direction held (None: the player stands still, the blobs do not).</summary>
    public Event Tick(int direction)
    {
        if (Percent >= Goal) return Event.Won;
        var piece = false;
        if (direction == None) _steps = 0;
        else
        {
            _steps += CellsPerTick;
            while (_steps >= 1)
            {
                _steps -= 1;
                piece |= Walk(direction);
            }
        }
        if (Percent >= Goal) return Event.Won;
        foreach (var b in Blobs) Move(b);
        if (Drawing && Blobs.Any(Touches))
        {
            DropLine();
            return Event.Hit;
        }
        return piece ? Event.Piece : Event.Nothing;
    }

    // One cell further; true when that closed the line.
    private bool Walk(int direction)
    {
        var x = X + (direction == Right ? 1 : direction == Left ? -1 : 0);
        var y = Y + (direction == Down ? 1 : direction == Up ? -1 : 0);
        if (x < 0 || y < 0 || x >= Side || y >= Side) return false;
        var cell = _cells[y * Side + x];
        if (cell == Line)
        {
            // Never across the own line; shut in by it on all sides, the line is let go (no life lost).
            if (Cell(X + 1, Y) == Line && Cell(X - 1, Y) == Line && Cell(X, Y + 1) == Line && Cell(X, Y - 1) == Line) DropLine();
            return false;
        }
        if (cell == Hidden)
        {
            if (!Drawing) _from = Y * Side + X;
            _cells[y * Side + x] = Line;
            _line.Add(y * Side + x);
        }
        X = x;
        Y = y;
        if (cell != Taken || !Drawing) return false;
        Close();
        return true;
    }

    private void DropLine()
    {
        foreach (var i in _line) _cells[i] = Hidden;
        _line.Clear();
        X = _from % Side;
        Y = _from / Side;
        _steps = 0;
    }

    // The line becomes ground, then every hidden cell no blob can reach.
    private void Close()
    {
        foreach (var i in _line) _cells[i] = Taken;
        _line.Clear();
        var reached = new bool[_cells.Length];
        var todo = new Stack<int>();
        void Visit(int i)
        {
            if (_cells[i] != Hidden || reached[i]) return;
            reached[i] = true;
            todo.Push(i);
        }
        foreach (var b in Blobs) Visit((int)b.Y * Side + (int)b.X);
        while (todo.Count > 0)
        {
            var i = todo.Pop();
            Visit(i - 1);
            Visit(i + 1);
            Visit(i - Side);
            Visit(i + Side);
        }
        var taken = 0;
        for (var y = 1; y <= Inner; y++)
            for (var x = 1; x <= Inner; x++)
            {
                var i = y * Side + x;
                if (_cells[i] == Hidden && !reached[i]) _cells[i] = Taken;
                if (_cells[i] == Taken) taken++;
            }
        LastPieceCells = taken - TakenCells;
        BiggestCells = Math.Max(BiggestCells, LastPieceCells);
        TakenCells = taken;
        Version++;
    }

    /// <summary>The hidden part's outlines (corners of cells, one closed loop each), for the screens to draw.</summary>
    public List<List<(int X, int Y)>> Outlines()
    {
        const int w = Side + 1;
        // Each side between hidden and taken, walked clockwise around the hidden cell: from a corner to the next.
        var next = new Dictionary<int, List<int>>();
        void Add(int x1, int y1, int x2, int y2)
        {
            if (!next.TryGetValue(y1 * w + x1, out var to)) next[y1 * w + x1] = to = new List<int>();
            to.Add(y2 * w + x2);
        }
        for (var y = 1; y <= Inner; y++)
            for (var x = 1; x <= Inner; x++)
            {
                if (Cell(x, y) == Taken) continue;
                if (Cell(x, y - 1) == Taken) Add(x, y, x + 1, y);
                if (Cell(x + 1, y) == Taken) Add(x + 1, y, x + 1, y + 1);
                if (Cell(x, y + 1) == Taken) Add(x + 1, y + 1, x, y + 1);
                if (Cell(x - 1, y) == Taken) Add(x, y + 1, x, y);
            }
        var loops = new List<List<(int, int)>>();
        for (var start = 0; start < w * w; start++)
            while (next.TryGetValue(start, out var first) && first.Count > 0)
            {
                var loop = new List<(int, int)>();
                var at = start;
                var heading = 0;
                do
                {
                    var to = next[at][^1];
                    next[at].RemoveAt(next[at].Count - 1);
                    if (to - at != heading) loop.Add((at % w, at / w)); // corners only
                    heading = to - at;
                    at = to;
                } while (at != start);
                loops.Add(loop);
            }
        return loops;
    }

    // Straight on, back from what is taken; a new heading now and then. The centre never leaves the hidden part.
    private void Move(Blob b)
    {
        b.Turn -= Step;
        if (b.Turn <= 0) Aim(b);
        var x = b.X + b.Dx * _speed * Step;
        if (Free(x, b.Y) && Free(x + (b.Dx > 0 ? b.Radius : -b.Radius), b.Y)) b.X = x;
        else b.Dx = -b.Dx;
        var y = b.Y + b.Dy * _speed * Step;
        if (Free(b.X, y) && Free(b.X, y + (b.Dy > 0 ? b.Radius : -b.Radius))) b.Y = y;
        else b.Dy = -b.Dy;
    }

    private bool Free(double x, double y) => x >= 0 && y >= 0 && Cell((int)x, (int)y) != Taken;

    private bool Touches(Blob b)
    {
        var reach = b.Radius * 0.85;
        foreach (var i in _line)
        {
            var dx = i % Side + 0.5 - b.X;
            var dy = i / Side + 0.5 - b.Y;
            if (dx * dx + dy * dy < reach * reach) return true;
        }
        return false;
    }
}
