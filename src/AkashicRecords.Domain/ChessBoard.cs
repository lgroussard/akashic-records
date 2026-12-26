namespace AkashicRecords.Domain;

/// <summary>
/// A chess position and its rules (docs/echecs/RULES.md): legal moves, moves made and taken back, how a game ends. Squares:
/// 0 = a1, 7 = h1, 63 = h8. Pieces: 1 pawn, 2 knight, 3 bishop, 4 rook, 5 queen, 6 king, negative for black. A move is
/// from | to &lt;&lt; 6 | promotion piece &lt;&lt; 12. Pure; the phone's ChessBoard.kt is the same line for line: change both.
/// </summary>
public sealed class ChessBoard
{
    public const int Pawn = 1, Knight = 2, Bishop = 3, Rook = 4, Queen = 5, King = 6;
    public const string StartFen = "rnbqkbnr/pppppppp/8/8/8/8/PPPPPPPP/RNBQKBNR w KQkq - 0 1";
    private const string Letters = " pnbrqk";

    /// <summary>How a game stands.</summary>
    public enum End { None, Mate, Stalemate, Repetition, FiftyMoves, Material }

    public readonly int[] Squares = new int[64];
    public bool WhiteToMove { get; private set; } = true;
    /// <summary>The square a pawn taken « en passant » is taken on, or -1 (only when an enemy pawn stands ready to).</summary>
    public int Passing { get; private set; } = -1;
    /// <summary>Half-moves since the last pawn move or capture.</summary>
    public int Quiet { get; private set; }
    public ulong Key { get; private set; }
    public int Made => _undo.Count;

    private int _castling; // 1 white short, 2 white long, 4 black short, 8 black long
    private readonly int[] _kings = new int[2]; // white, black

    private readonly record struct Undo(int Move, int Moved, int Taken, int TakenAt, int Castling, int Passing, int Quiet, ulong Key);
    private readonly List<Undo> _undo = new();

    private static readonly ulong[] PieceKeys = new ulong[13 * 64];
    private static readonly ulong[] CastlingKeys = new ulong[16], PassingKeys = new ulong[64];
    private static readonly ulong SideKey;
    private static readonly int[] CastlingMask = new int[64]; // rights that stay when a move touches this square

    private static readonly (int F, int R)[] KnightSteps = { (1, 2), (2, 1), (2, -1), (1, -2), (-1, -2), (-2, -1), (-2, 1), (-1, 2) };
    private static readonly (int F, int R)[] KingSteps = { (0, 1), (1, 0), (0, -1), (-1, 0), (1, 1), (1, -1), (-1, -1), (-1, 1) }; // straight first, then slanted
    private static readonly int[][] KnightTo = new int[64][], KingTo = new int[64][];
    private static readonly int[][] Rays = new int[64 * 8][]; // [square * 8 + direction], nearest first

    static ChessBoard()
    {
        var seed = 0x41C6CE57UL;
        for (var i = 0; i < PieceKeys.Length; i++) PieceKeys[i] = Mix(ref seed);
        for (var i = 0; i < 16; i++) CastlingKeys[i] = Mix(ref seed);
        for (var i = 0; i < 64; i++) PassingKeys[i] = Mix(ref seed);
        SideKey = Mix(ref seed);
        Array.Fill(CastlingMask, 15);
        CastlingMask[4] = 12; CastlingMask[7] = 14; CastlingMask[0] = 13;
        CastlingMask[60] = 3; CastlingMask[63] = 11; CastlingMask[56] = 7;
        for (var s = 0; s < 64; s++)
        {
            KnightTo[s] = Reach(s, KnightSteps);
            KingTo[s] = Reach(s, KingSteps);
            for (var d = 0; d < 8; d++)
            {
                var ray = new List<int>();
                for (int f = s % 8 + KingSteps[d].F, r = s / 8 + KingSteps[d].R; f is >= 0 and < 8 && r is >= 0 and < 8; f += KingSteps[d].F, r += KingSteps[d].R) ray.Add(r * 8 + f);
                Rays[s * 8 + d] = ray.ToArray();
            }
        }
    }

    private static int[] Reach(int s, (int F, int R)[] steps) =>
        steps.Select(d => (F: s % 8 + d.F, R: s / 8 + d.R)).Where(t => t.F is >= 0 and < 8 && t.R is >= 0 and < 8).Select(t => t.R * 8 + t.F).ToArray();

    /// <summary>The next of a row of random numbers (splitmix64), the same on both devices.</summary>
    public static ulong Mix(ref ulong seed)
    {
        seed += 0x9E3779B97F4A7C15UL;
        var z = seed;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }

    public ChessBoard(string fen = StartFen)
    {
        var parts = fen.Split(' ');
        int f = 0, r = 7;
        foreach (var c in parts[0])
        {
            if (c == '/') { f = 0; r--; }
            else if (char.IsDigit(c)) f += c - '0';
            else
            {
                var piece = Letters.IndexOf(char.ToLowerInvariant(c));
                Squares[r * 8 + f] = char.IsUpper(c) ? piece : -piece;
                if (piece == King) _kings[char.IsUpper(c) ? 0 : 1] = r * 8 + f;
                f++;
            }
        }
        WhiteToMove = parts[1] == "w";
        _castling = (parts[2].Contains('K') ? 1 : 0) | (parts[2].Contains('Q') ? 2 : 0) | (parts[2].Contains('k') ? 4 : 0) | (parts[2].Contains('q') ? 8 : 0);
        if (parts[3] != "-" && PawnReady(Square(parts[3]), WhiteToMove)) Passing = Square(parts[3]);
        Quiet = parts.Length > 4 ? int.Parse(parts[4]) : 0;
        for (var s = 0; s < 64; s++) if (Squares[s] != 0) Key ^= PieceKeys[(Squares[s] + 6) * 64 + s];
        Key ^= CastlingKeys[_castling];
        if (Passing >= 0) Key ^= PassingKeys[Passing];
        if (!WhiteToMove) Key ^= SideKey;
    }

    // ------------------------------------------------------------------ names

    public static int From(int move) => move & 63;
    public static int To(int move) => (move >> 6) & 63;
    public static int Promotion(int move) => move >> 12;
    public static int Move(int from, int to, int promotion = 0) => from | to << 6 | promotion << 12;
    public static int Square(string name) => (name[1] - '1') * 8 + name[0] - 'a';
    public static string Name(int square) => $"{(char)('a' + square % 8)}{square / 8 + 1}";

    /// <summary>« e2e4 », « e7e8q ».</summary>
    public static string Text(int move) => Name(From(move)) + Name(To(move)) + (Promotion(move) > 0 ? Letters[Promotion(move)].ToString() : "");

    /// <summary>The legal move of this name, or 0.</summary>
    public int Parse(string text) => LegalMoves().FirstOrDefault(m => Text(m) == text);

    // ------------------------------------------------------------------ attacks

    public bool InCheck => Attacked(_kings[WhiteToMove ? 0 : 1], !WhiteToMove);
    public int KingSquare(bool white) => _kings[white ? 0 : 1];

    // A pawn of the side to move stands beside, ready to take on `square`.
    private bool PawnReady(int square, bool white)
    {
        var from = square + (white ? -8 : 8);
        var pawn = white ? Pawn : -Pawn;
        return (square % 8 > 0 && Squares[from - 1] == pawn) || (square % 8 < 7 && Squares[from + 1] == pawn);
    }

    public bool Attacked(int square, bool byWhite)
    {
        var sign = byWhite ? 1 : -1;
        var from = square - 8 * sign; // where a pawn's rank stands
        if (from is >= 0 and < 64)
        {
            if (square % 8 > 0 && Squares[from - 1] == sign * Pawn) return true;
            if (square % 8 < 7 && Squares[from + 1] == sign * Pawn) return true;
        }
        foreach (var s in KnightTo[square]) if (Squares[s] == sign * Knight) return true;
        foreach (var s in KingTo[square]) if (Squares[s] == sign * King) return true;
        for (var d = 0; d < 8; d++)
        {
            var slider = d < 4 ? Rook : Bishop;
            foreach (var s in Rays[square * 8 + d])
            {
                var p = Squares[s] * sign;
                if (p == 0) continue;
                if (p == slider || p == Queen) return true;
                break;
            }
        }
        return false;
    }

    /// <summary>How many squares a rook, bishop or queen standing there sees.</summary>
    public int Sees(int square, int kind)
    {
        var n = 0;
        for (var d = kind == Bishop ? 4 : 0; d < (kind == Rook ? 4 : 8); d++)
            foreach (var s in Rays[square * 8 + d]) { n++; if (Squares[s] != 0) break; }
        return n;
    }

    // ------------------------------------------------------------------ moves

    /// <summary>Every move of the side to move, its king's safety not looked at (<see cref="Make"/> says it); only captures
    /// and promotions to a queen when asked. Returns how many were written.</summary>
    public int Moves(int[] into, bool capturesOnly = false)
    {
        var n = 0;
        var sign = WhiteToMove ? 1 : -1;
        for (var s = 0; s < 64; s++)
        {
            var piece = Squares[s] * sign;
            if (piece <= 0) continue;
            switch (piece)
            {
                case Pawn: n = PawnMoves(into, n, s, sign, capturesOnly); break;
                case Knight:
                case King:
                    foreach (var t in piece == Knight ? KnightTo[s] : KingTo[s])
                    {
                        var there = Squares[t] * sign;
                        if (there < 0 || (there == 0 && !capturesOnly)) into[n++] = Move(s, t);
                    }
                    if (piece == King && !capturesOnly) n = Castles(into, n, s);
                    break;
                default:
                    for (var d = piece == Bishop ? 4 : 0; d < (piece == Rook ? 4 : 8); d++)
                        foreach (var t in Rays[s * 8 + d])
                        {
                            var there = Squares[t] * sign;
                            if (there > 0) break;
                            if (there < 0) { into[n++] = Move(s, t); break; }
                            if (!capturesOnly) into[n++] = Move(s, t);
                        }
                    break;
            }
        }
        return n;
    }

    private int PawnMoves(int[] into, int n, int s, int sign, bool capturesOnly)
    {
        var up = s + 8 * sign;
        var last = up / 8 is 0 or 7;
        if (Squares[up] == 0)
        {
            if (last) n = Promotions(into, n, s, up, capturesOnly);
            else if (!capturesOnly)
            {
                into[n++] = Move(s, up);
                if (s / 8 == (sign > 0 ? 1 : 6) && Squares[up + 8 * sign] == 0) into[n++] = Move(s, up + 8 * sign);
            }
        }
        for (var side = -1; side <= 1; side += 2)
        {
            if (s % 8 + side is < 0 or > 7) continue;
            var t = up + side;
            if (Squares[t] * sign >= 0 && t != Passing) continue;
            if (last) n = Promotions(into, n, s, t, capturesOnly);
            else into[n++] = Move(s, t);
        }
        return n;
    }

    private static int Promotions(int[] into, int n, int from, int to, bool queenOnly)
    {
        into[n++] = Move(from, to, Queen);
        if (queenOnly) return n;
        into[n++] = Move(from, to, Rook);
        into[n++] = Move(from, to, Bishop);
        into[n++] = Move(from, to, Knight);
        return n;
    }

    // The king's own arrival square is checked by Make, as for any move.
    private int Castles(int[] into, int n, int s)
    {
        var rights = WhiteToMove ? _castling & 3 : _castling >> 2;
        if (rights == 0 || Attacked(s, !WhiteToMove)) return n;
        if ((rights & 1) != 0 && Squares[s + 1] == 0 && Squares[s + 2] == 0 && !Attacked(s + 1, !WhiteToMove)) into[n++] = Move(s, s + 2);
        if ((rights & 2) != 0 && Squares[s - 1] == 0 && Squares[s - 2] == 0 && Squares[s - 3] == 0 && !Attacked(s - 1, !WhiteToMove)) into[n++] = Move(s, s - 2);
        return n;
    }

    private void Put(int square, int piece)
    {
        var old = Squares[square];
        if (old != 0) Key ^= PieceKeys[(old + 6) * 64 + square];
        if (piece != 0) Key ^= PieceKeys[(piece + 6) * 64 + square];
        Squares[square] = piece;
    }

    /// <summary>Plays a move of <see cref="Moves"/>; false, and nothing changed, when it leaves the king in check.</summary>
    public bool Make(int move)
    {
        int from = From(move), to = To(move), moved = Squares[from], sign = WhiteToMove ? 1 : -1, kind = moved * sign;
        var takenAt = kind == Pawn && to == Passing ? to - 8 * sign : to;
        var taken = Squares[takenAt];
        _undo.Add(new Undo(move, moved, taken, takenAt, _castling, Passing, Quiet, Key));
        if (taken != 0) Put(takenAt, 0);
        Put(from, 0);
        Put(to, Promotion(move) > 0 ? Promotion(move) * sign : moved);
        if (kind == King)
        {
            _kings[WhiteToMove ? 0 : 1] = to;
            if (to - from == 2) { Put(from + 1, Squares[from + 3]); Put(from + 3, 0); }
            else if (to - from == -2) { Put(from - 1, Squares[from - 4]); Put(from - 4, 0); }
        }
        var rights = _castling & CastlingMask[from] & CastlingMask[to];
        Key ^= CastlingKeys[_castling] ^ CastlingKeys[rights] ^ SideKey;
        _castling = rights;
        if (Passing >= 0) Key ^= PassingKeys[Passing];
        Passing = -1;
        Quiet = kind == Pawn || taken != 0 ? 0 : Quiet + 1;
        WhiteToMove = !WhiteToMove;
        if (kind == Pawn && to - from == 16 * sign && PawnReady(from + 8 * sign, WhiteToMove))
        {
            Passing = from + 8 * sign;
            Key ^= PassingKeys[Passing];
        }
        if (!Attacked(_kings[WhiteToMove ? 1 : 0], WhiteToMove)) return true;
        Unmake();
        return false;
    }

    public void Unmake()
    {
        var u = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        WhiteToMove = !WhiteToMove;
        (_castling, Passing, Quiet) = (u.Castling, u.Passing, u.Quiet);
        if (u.Moved == 0) { Key = u.Key; return; } // a turn passed
        int from = From(u.Move), to = To(u.Move);
        Squares[to] = 0;
        Squares[from] = u.Moved;
        if (u.Taken != 0) Squares[u.TakenAt] = u.Taken;
        if (Math.Abs(u.Moved) == King)
        {
            _kings[WhiteToMove ? 0 : 1] = from;
            if (to - from == 2) { Squares[from + 3] = Squares[from + 1]; Squares[from + 1] = 0; }
            else if (to - from == -2) { Squares[from - 4] = Squares[from - 1]; Squares[from - 1] = 0; }
        }
        Key = u.Key;
    }

    /// <summary>The turn given to the other side (the search only, never in check); taken back by <see cref="Unmake"/>.</summary>
    public void Pass()
    {
        _undo.Add(new Undo(0, 0, 0, 0, _castling, Passing, Quiet, Key));
        if (Passing >= 0) Key ^= PassingKeys[Passing];
        Key ^= SideKey;
        Passing = -1;
        Quiet = 0; // no repetition is looked for across a turn passed
        WhiteToMove = !WhiteToMove;
    }

    public List<int> LegalMoves()
    {
        var all = new int[256];
        var n = Moves(all);
        var legal = new List<int>();
        for (var i = 0; i < n; i++)
            if (Make(all[i])) { Unmake(); legal.Add(all[i]); }
        return legal;
    }

    /// <summary>The piece a move takes (1..6), or 0.</summary>
    public int Taken(int move) =>
        Squares[To(move)] != 0 ? Math.Abs(Squares[To(move)]) : To(move) == Passing && Math.Abs(Squares[From(move)]) == Pawn ? Pawn : 0;

    // ------------------------------------------------------------------ the end

    /// <summary>How many times the position was there before since the last capture or pawn move.</summary>
    public int SeenBefore()
    {
        var seen = 0;
        for (var back = 4; back <= Quiet && back <= _undo.Count; back += 2) if (_undo[^back].Key == Key) seen++;
        return seen;
    }

    /// <summary>Neither side can ever mate: bare kings, one knight or bishop, or bishops all on one colour.</summary>
    public bool TooFewPieces()
    {
        int knights = 0, light = 0, dark = 0;
        for (var s = 0; s < 64; s++)
            switch (Math.Abs(Squares[s]))
            {
                case 0: case King: break;
                case Knight: knights++; break;
                case Bishop: if ((s / 8 + s % 8) % 2 == 0) dark++; else light++; break;
                default: return false;
            }
        return knights + light + dark <= 1 || (knights == 0 && (light == 0 || dark == 0));
    }

    public End Outcome()
    {
        if (LegalMoves().Count == 0) return InCheck ? End.Mate : End.Stalemate;
        if (TooFewPieces()) return End.Material;
        if (Quiet >= 100) return End.FiftyMoves;
        return SeenBefore() >= 2 ? End.Repetition : End.None;
    }
}
