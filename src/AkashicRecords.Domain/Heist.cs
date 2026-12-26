namespace AkashicRecords.Domain;

/// <summary>
/// The break-in (docs/echecs/RULES.md): the computer's house seen from above, turn by turn. The player moves one square, then the
/// guards do; they are chess pieces and watch as those move. Caught on a watched square; the door is always safe. Everything
/// follows from the level, the seed and the moves: same house on both devices. Pure; the phone's Heist.kt is the same: change both.
/// </summary>
public sealed class Heist
{
    public const int Free = 0, Wall = 1;
    public const int Wait = 0, Up = 1, Right = 2, Down = 3, Left = 4;
    /// <summary>Every guard is back where it was after this many turns.</summary>
    public const int Period = 8;
    public const int Sight = 2, Vault = 5;
    private const int Tries = 150;
    private static readonly int[] Widths = { 7, 7, 8, 8, 9 }, Heights = { 8, 9, 10, 11, 12 }, Watch = { 2, 2, 3, 3, 4 };
    private static readonly int[] Dx = { 0, 0, 1, 0, -1 }, Dy = { 0, -1, 0, 1, 0 };
    private static readonly (int X, int Y)[] Jumps = { (1, 2), (2, 1), (2, -1), (1, -2), (-1, -2), (-2, -1), (-2, 1), (-1, 2) };

    /// <summary>A guard: a chess piece (ChessBoard.Rook, Bishop or Knight) going back and forth along its route (cells).</summary>
    public sealed record Guard(int Piece, int[] Route)
    {
        public int At(int turn)
        {
            var back = 2 * (Route.Length - 1);
            var t = turn % back;
            return Route[t < Route.Length ? t : back - t];
        }
    }

    public int Level { get; }
    public ulong Seed { get; }
    /// <summary>What there is to take: 0 for one of the player's own pictures, 1 to 5 for the picture of that level.</summary>
    public int[] Loot { get; }
    public int Width { get; }
    public int Height { get; }
    public int Door { get; }
    /// <summary>The cell of each loot.</summary>
    public int[] Places { get; private set; } = [];
    public List<Guard> Guards { get; private set; } = new();
    /// <summary>The guards up at the start; each picture taken wakes one more, the vault two.</summary>
    public int Awake { get; private set; }

    public List<int> Moves { get; } = new();
    public int At { get; private set; }
    public bool Caught { get; private set; }
    public bool Out { get; private set; }
    public List<int> Taken { get; } = new();
    public int Turn => Moves.Count;
    public bool Over => Caught || Out;
    public bool AtDoor => At == Door;

    private int[] _cells = [];

    public Heist(int level, ulong seed, IReadOnlyList<int> loot)
    {
        Level = Math.Clamp(level, 1, 5);
        Seed = seed;
        Loot = loot.ToArray();
        Width = Widths[Level - 1];
        Height = Heights[Level - 1];
        Door = (Height - 1) * Width + Width / 2;
        At = Door;
        var luck = seed;
        // A house where every picture can be reached and carried out; fewer guards when none is found.
        for (var guards = Watch[Level - 1]; ; guards--)
            for (var i = 0; i < Tries; i++)
                if (Build(ref luck, Math.Max(0, guards)) && (guards <= 0 || Fair())) return;
    }

    public int Cell(int x, int y) => x < 0 || y < 0 || x >= Width || y >= Height ? Wall : _cells[y * Width + x];
    public int Alarm => Taken.Sum(i => Wakes(Loot[i]));
    private static int Wakes(int loot) => loot == Vault ? 2 : 1;
    public int GuardsUp(int alarm) => Math.Min(Guards.Count, Awake + alarm);

    private static int Draw(ref ulong luck, int n) => (int)(ChessBoard.Mix(ref luck) % (ulong)n);

    private bool Build(ref ulong luck, int guards)
    {
        _cells = new int[Width * Height];
        for (var c = 0; c < _cells.Length; c++)
            if (guards > 0 && c / Width < Height - 2 && Draw(ref luck, 100) < 16) _cells[c] = Wall;
        Places = new int[Loot.Length];
        for (var i = 0; i < Loot.Length; i++)
        {
            // The player's own pictures near the door; the others further in with their rank, the vault at the very end.
            var row = Loot[i] == 0 ? Height / 2 + Draw(ref luck, Height / 2 - 2) : Math.Min(5 - Loot[i], 3);
            var there = new List<int>();
            for (var x = 0; x < Width; x++) if (Cell(x, row) == Free && Array.IndexOf(Places, row * Width + x, 0, i) < 0) there.Add(row * Width + x);
            if (there.Count == 0) return false;
            Places[i] = there[Draw(ref luck, there.Count)];
        }
        Guards = new List<Guard>();
        Awake = guards;
        var wanted = guards == 0 ? 0 : guards + Loot.Length + 1;
        for (var i = 0; i < wanted * 40 && Guards.Count < wanted; i++) if (Route(ref luck) is { } guard) Guards.Add(guard);
        return Guards.Count == wanted;
    }

    private Guard? Route(ref ulong luck)
    {
        var piece = Draw(ref luck, 3) switch { 0 => ChessBoard.Rook, 1 => ChessBoard.Bishop, _ => ChessBoard.Knight };
        var x = Draw(ref luck, Width);
        var y = Draw(ref luck, Height - 3);
        var length = piece == ChessBoard.Knight ? 2 + Draw(ref luck, 2) : 3 + 2 * Draw(ref luck, 2);
        var way = Draw(ref luck, 8);
        var (dx, dy) = piece switch
        {
            ChessBoard.Rook => (Dx[way % 4 + 1], Dy[way % 4 + 1]),
            ChessBoard.Bishop => (way % 2 == 0 ? 1 : -1, way % 4 < 2 ? 1 : -1),
            _ => Jumps[way],
        };
        var route = new int[length];
        for (var i = 0; i < length; i++, x += dx, y += dy)
        {
            if (y >= Height - 3 || Cell(x, y) == Wall) return null;
            route[i] = y * Width + x;
        }
        return new Guard(piece, route);
    }

    /// <summary>The squares watched at a turn, with this many guards up. The door never is.</summary>
    public bool[] Watched(int turn, int up)
    {
        var seen = new bool[_cells.Length];
        for (var g = 0; g < up; g++)
        {
            var at = Guards[g].At(turn);
            var (x, y) = (at % Width, at / Width);
            seen[at] = true;
            if (Guards[g].Piece == ChessBoard.Knight)
            {
                foreach (var (jx, jy) in Jumps) if (Cell(x + jx, y + jy) == Free) seen[(y + jy) * Width + x + jx] = true;
                continue;
            }
            var straight = Guards[g].Piece == ChessBoard.Rook;
            for (var way = 0; way < 4; way++)
            {
                var dx = straight ? Dx[way + 1] : way % 2 == 0 ? 1 : -1;
                var dy = straight ? Dy[way + 1] : way < 2 ? 1 : -1;
                for (var i = 1; i <= Sight && Cell(x + dx * i, y + dy * i) == Free; i++) seen[(y + dy * i) * Width + x + dx * i] = true;
            }
        }
        seen[Door] = false;
        return seen;
    }

    /// <summary>The squares to stay off with the next move: where the guards will look once they have moved.</summary>
    public bool[] Danger() => Watched(Turn + 1, GuardsUp(Alarm));

    /// <summary>The cell a move leads to, or -1 (a wall).</summary>
    public int To(int from, int move)
    {
        var (x, y) = (from % Width + Dx[move], from / Width + Dy[move]);
        return Cell(x, y) == Wall ? -1 : y * Width + x;
    }

    /// <summary>One turn; false when that move is not possible.</summary>
    public bool Move(int move)
    {
        if (Over || move < Wait || move > Left || To(At, move) is var to && to < 0) return false;
        var danger = Danger();
        Moves.Add(move);
        At = to;
        if (danger[to]) { Caught = true; return true; }
        var here = Array.IndexOf(Places, to);
        if (here >= 0 && !Taken.Contains(here)) Taken.Add(here);
        return true;
    }

    /// <summary>Out by the door, with what was taken.</summary>
    public bool Leave()
    {
        if (Over || !AtDoor) return false;
        Out = true;
        return true;
    }

    // ------------------------------------------------------------------ is the house fair?

    // The first picture, whichever it is and whenever it is taken, always leaves a way out. Beyond, the risk is the player's.
    private bool Fair()
    {
        var first = Reach([Door * Period], 0);
        for (var i = 0; i < Places.Length; i++)
        {
            var any = false;
            for (var t = 0; t < Period; t++) any |= first[Places[i] * Period + t];
            if (!any) return false;
        }
        for (var i = 0; i < Places.Length; i++)
        {
            var alarm = Wakes(Loot[i]);
            var from = Arrivals(first, i);
            if (!AllGetOut(from, alarm)) return false;
        }
        return true;
    }

    private List<int> Arrivals(bool[] reached, int loot) =>
        Enumerable.Range(Places[loot] * Period, Period).Where(s => reached[s]).ToList();

    private bool[][] WatchedAll(int alarm) => Enumerable.Range(0, Period).Select(t => Watched(t, GuardsUp(alarm))).ToArray();

    // Every state (cell, turn) reached without being seen; a picture's square is reached, never gone through.
    private bool[] Reach(List<int> from, int alarm)
    {
        var seen = WatchedAll(alarm);
        var reached = new bool[_cells.Length * Period];
        var todo = new Stack<int>();
        foreach (var s in from) { reached[s] = true; todo.Push(s); }
        while (todo.Count > 0)
        {
            var s = todo.Pop();
            var next = (s % Period + 1) % Period;
            for (var m = Wait; m <= Left; m++)
            {
                var to = To(s / Period, m);
                if (to < 0 || seen[next][to] || reached[to * Period + next]) continue;
                reached[to * Period + next] = true;
                if (Array.IndexOf(Places, to) < 0) todo.Push(to * Period + next);
            }
        }
        return reached;
    }

    private bool AllGetOut(List<int> from, int alarm)
    {
        var seen = WatchedAll(alarm);
        foreach (var start in from)
        {
            var reached = new bool[_cells.Length * Period];
            var todo = new Stack<int>();
            todo.Push(start);
            var isOut = false;
            while (todo.Count > 0 && !isOut)
            {
                var s = todo.Pop();
                var next = (s % Period + 1) % Period;
                for (var m = Wait; m <= Left; m++)
                {
                    var to = To(s / Period, m);
                    if (to == Door) isOut = true;
                    if (to < 0 || seen[next][to] || reached[to * Period + next] || (Array.IndexOf(Places, to) >= 0 && to != start / Period)) continue;
                    reached[to * Period + next] = true;
                    todo.Push(to * Period + next);
                }
            }
            if (!isOut) return false;
        }
        return true;
    }
}
