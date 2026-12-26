namespace AkashicRecords.Domain;

/// <summary>
/// The computer's chess (docs/echecs/RULES.md), five levels. Work is counted in positions, never in time, and what is left to
/// chance comes from the seed given: same position, same seed, same move on both devices. Slow (up to a few seconds at the last
/// level): never called on the screen's thread. Textbook techniques, own numbers; the phone's ChessEngine.kt is the same line
/// for line: change both (ChessTest compares them).
/// </summary>
public sealed class ChessEngine
{
    public const int Levels = 5, Mate = 30000;
    private const int Infinite = 32000, MaxPly = 64, TableSize = 1 << 18;
    private const int OpeningMoves = 6, OpeningDepth = 4, OpeningNoise = 25;

    // Depth: half-moves looked ahead; Nodes: positions at most; Noise: the most a move's worth is misjudged by (hundredths of a
    // pawn); Blunder: one move in so many played at random (0: never); Calm: exchanges under way are followed to their end.
    private readonly record struct Level(int Depth, int Nodes, int Noise, int Blunder, bool Calm);
    private static readonly Level[] All = { new(1, int.MaxValue, 120, 5, false), new(2, int.MaxValue, 80, 0, true), new(3, int.MaxValue, 30, 0, true), new(5, 40_000, 0, 0, true), new(40, 600_000, 0, 0, true) };

    private readonly ChessBoard _b;
    private readonly int[][] _moves = new int[MaxPly + 1][], _order = new int[MaxPly + 1][];
    private readonly int[] _killers = new int[(MaxPly + 1) * 2], _history = new int[2 * 64 * 64];
    private readonly ulong[] _keys = new ulong[TableSize];
    private readonly long[] _data = new long[TableSize]; // move, score, depth, kind of score
    private const int Exact = 1, AtLeast = 2, AtMost = 3;
    private int _budget = int.MaxValue;
    private bool _calm = true, _stopped;

    /// <summary>Set from another thread: the search ends at once, its answer is not to be played.</summary>
    public volatile bool Cancelled;
    public int Nodes { get; private set; }
    /// <summary>The worth of the move answered, for the side that plays it (hundredths of a pawn).</summary>
    public int Score { get; private set; }

    /// <summary>The board is searched in place, and left as it was: give a copy when it is on screen.</summary>
    public ChessEngine(ChessBoard board)
    {
        _b = board;
        for (var i = 0; i <= MaxPly; i++) (_moves[i], _order[i]) = (new int[256], new int[256]);
    }

    /// <summary>The move a level (1 to 5) plays here, or 0 when there is none.</summary>
    public int Best(int level, ulong seed)
    {
        var how = All[Math.Clamp(level, 1, Levels) - 1];
        var legal = _b.LegalMoves();
        if (legal.Count <= 1) return legal.FirstOrDefault();
        _calm = how.Calm;
        if (how.Blunder > 0 && ChessBoard.Mix(ref seed) % (ulong)how.Blunder == 0) return legal[(int)(ChessBoard.Mix(ref seed) % (ulong)legal.Count)];
        if (how.Noise > 0) return Noisy(legal, how.Depth, how.Noise, ref seed);
        // The strong levels do not always open the same way.
        if (_b.Made < OpeningMoves) return Noisy(legal, OpeningDepth, OpeningNoise, ref seed);
        _budget = how.Nodes;
        var best = legal[0];
        for (var depth = 1; depth <= how.Depth; depth++)
        {
            var score = Search(depth, -Infinite, Infinite, 0, false);
            if (_stopped) break; // the depth before is the answer
            best = (int)(_data[Slot(_b.Key)] & 0xFFFF);
            Score = score;
            if (Math.Abs(score) > Mate - MaxPly) break; // a mate seen: no need to look further
        }
        return best;
    }

    // Every move weighed for itself, then misjudged a little.
    private int Noisy(List<int> legal, int depth, int noise, ref ulong seed)
    {
        int best = 0, top = -Infinite * 2;
        foreach (var move in legal)
        {
            _b.Make(move);
            var score = -Search(depth - 1, -Infinite, Infinite, 1, false);
            _b.Unmake();
            if (Cancelled) return move;
            var seen = score + (int)(ChessBoard.Mix(ref seed) % (ulong)(noise + 1));
            if (Math.Abs(score) > Mate - MaxPly) seen = score; // a mate is never missed
            if (seen <= top) continue;
            (best, top, Score) = (move, seen, score);
        }
        return best;
    }

    private static int Slot(ulong key) => (int)(key & (TableSize - 1));

    private bool Counted()
    {
        Nodes++;
        if (Nodes >= _budget || Cancelled) _stopped = true;
        return !_stopped;
    }

    private int Search(int depth, int alpha, int beta, int ply, bool canPass)
    {
        if (ply > 0 && (_b.Quiet >= 100 || _b.SeenBefore() > 0)) return 0;
        var check = _b.InCheck;
        if (check) depth++;
        if (depth <= 0) return _calm ? Exchanges(alpha, beta, ply) : Evaluate();
        if (!Counted()) return 0;
        if (ply >= MaxPly) return Evaluate();

        var slot = Slot(_b.Key);
        var known = 0;
        if (_keys[slot] == _b.Key && _data[slot] != 0)
        {
            var data = _data[slot];
            known = (int)(data & 0xFFFF);
            var kind = (int)(data >> 24 & 3);
            var score = (int)(data >> 32);
            if (score > Mate - 1000) score -= ply; else if (score < -Mate + 1000) score += ply;
            if (ply > 0 && (int)(data >> 16 & 0xFF) >= depth && (kind == Exact || (kind == AtLeast && score >= beta) || (kind == AtMost && score <= alpha))) return score;
        }

        // So good that even giving the turn away stays too good: not looked at further.
        if (canPass && !check && depth >= 3 && beta < Mate - 1000 && HasPieces() && Evaluate() >= beta)
        {
            _b.Pass();
            var score = -Search(depth - 3, -beta, -beta + 1, ply + 1, false);
            _b.Unmake();
            if (_stopped) return 0;
            if (score >= beta) return beta;
        }

        int[] moves = _moves[ply], order = _order[ply];
        var n = _b.Moves(moves);
        var side = _b.WhiteToMove ? 0 : 4096;
        for (var i = 0; i < n; i++) order[i] = Rank(moves[i], known, ply, side);
        int best = -Infinite, bestMove = 0, first = alpha, played = 0;
        for (var i = 0; i < n; i++)
        {
            var move = Next(moves, order, i, n);
            var quiet = _b.Taken(move) == 0 && ChessBoard.Promotion(move) == 0;
            if (!_b.Make(move)) continue;
            played++;
            int score;
            if (played == 1) score = -Search(depth - 1, -beta, -alpha, ply + 1, true);
            else
            {
                // Late quiet moves are looked at less far first; whatever looks better than expected is looked at again in full.
                var less = depth >= 3 && played > 3 && quiet && !check && !_b.InCheck ? played > 10 && depth > 3 ? 2 : 1 : 0;
                score = -Search(depth - 1 - less, -alpha - 1, -alpha, ply + 1, true);
                if (score > alpha && less > 0) score = -Search(depth - 1, -alpha - 1, -alpha, ply + 1, true);
                if (score > alpha && score < beta) score = -Search(depth - 1, -beta, -alpha, ply + 1, true);
            }
            _b.Unmake();
            if (_stopped) return 0;
            if (score > best) (best, bestMove) = (score, move);
            if (score > alpha) alpha = score;
            if (alpha < beta) continue;
            if (quiet)
            {
                if (_killers[ply * 2] != move) (_killers[ply * 2 + 1], _killers[ply * 2]) = (_killers[ply * 2], move);
                var at = side + (move & 4095);
                _history[at] = Math.Min(800_000, _history[at] + depth * depth);
            }
            break;
        }
        if (played == 0) return check ? -Mate + ply : 0;
        var stored = best > Mate - 1000 ? best + ply : best < -Mate + 1000 ? best - ply : best;
        _keys[slot] = _b.Key;
        _data[slot] = (long)stored << 32 | (long)(best >= beta ? AtLeast : best > first ? Exact : AtMost) << 24 | (long)Math.Min(depth, 255) << 16 | (long)bestMove;
        return best;
    }

    // Captures only, until nothing hangs any more.
    private int Exchanges(int alpha, int beta, int ply)
    {
        if (!Counted()) return 0;
        var best = Evaluate();
        if (best >= beta || ply >= MaxPly) return best;
        if (best > alpha) alpha = best;
        int[] moves = _moves[ply], order = _order[ply];
        var n = _b.Moves(moves, true);
        for (var i = 0; i < n; i++) order[i] = Rank(moves[i], 0, ply, 0);
        for (var i = 0; i < n; i++)
        {
            var move = Next(moves, order, i, n);
            if (!_b.Make(move)) continue;
            var score = -Exchanges(-beta, -alpha, ply + 1);
            _b.Unmake();
            if (_stopped) return 0;
            if (score > best) best = score;
            if (score > alpha) alpha = score;
            if (alpha >= beta) break;
        }
        return best;
    }

    // What to try first: the move known from before, the biggest piece by the smallest, then what worked elsewhere.
    private int Rank(int move, int known, int ply, int side)
    {
        if (move == known) return 3_000_000;
        var taken = _b.Taken(move);
        if (taken > 0 || ChessBoard.Promotion(move) > 0) return 2_000_000 + (taken + ChessBoard.Promotion(move)) * 10 - Math.Abs(_b.Squares[ChessBoard.From(move)]);
        if (move == _killers[ply * 2]) return 1_000_001;
        return move == _killers[ply * 2 + 1] ? 1_000_000 : _history[side + (move & 4095)];
    }

    private static int Next(int[] moves, int[] order, int from, int n)
    {
        var at = from;
        for (var i = from + 1; i < n; i++) if (order[i] > order[at]) at = i;
        (moves[from], moves[at]) = (moves[at], moves[from]);
        (order[from], order[at]) = (order[at], order[from]);
        return moves[from];
    }

    private bool HasPieces()
    {
        var sign = _b.WhiteToMove ? 1 : -1;
        for (var s = 0; s < 64; s++) if (_b.Squares[s] * sign is > ChessBoard.Pawn and < ChessBoard.King) return true;
        return false;
    }

    // ------------------------------------------------------------------ what a position is worth

    private static readonly int[] Worth = { 0, 100, 320, 335, 500, 950, 0 }, WorthLate = { 0, 120, 300, 325, 530, 960, 0 }, Weight = { 0, 0, 1, 1, 2, 4, 0 };
    // A piece's place, for white, by [piece * 64 + square], early and late in the game.
    private static readonly int[] Early = new int[7 * 64], Late = new int[7 * 64];

    static ChessEngine()
    {
        for (var s = 0; s < 64; s++)
        {
            int f = s % 8, r = s / 8;
            int cf = Math.Min(f, 7 - f), centre = cf + Math.Min(r, 7 - r); // 0 in a corner, 6 in the middle
            void Set(int piece, int early, int late) => (Early[piece * 64 + s], Late[piece * 64 + s]) = (Worth[piece] + early, WorthLate[piece] + late);
            Set(ChessBoard.Pawn, (r - 1) * 4 + (r is 3 or 4 ? cf * 6 : 0) - (r == 1 && cf == 3 ? 14 : 0), (r - 1) * 8);
            Set(ChessBoard.Knight, centre * 11 - 42, centre * 8 - 30);
            Set(ChessBoard.Bishop, centre * 4 - 10 - (r == 0 ? 8 : 0), centre * 3 - 8);
            Set(ChessBoard.Rook, (r == 6 ? 16 : 0) + (r == 0 ? cf * 3 : 0), r == 6 ? 12 : 0);
            Set(ChessBoard.Queen, centre * 2 - 6 - (r is > 1 and < 6 ? 6 : 0), centre * 5 - 14);
            Set(ChessBoard.King, (r == 0 ? cf <= 1 ? 26 : cf == 2 ? 4 : -6 : -22 * r), centre * 9 - 26);
        }
    }

    // By file (1 to 8, one more on each side): how many pawns, the furthest back white one, the furthest back black one.
    private readonly int[] _whitePawns = new int[10], _blackPawns = new int[10], _whiteBack = new int[10], _blackBack = new int[10];

    /// <summary>The position's worth for the side to move, in hundredths of a pawn.</summary>
    public int Evaluate()
    {
        var squares = _b.Squares;
        for (var f = 0; f < 10; f++) (_whitePawns[f], _blackPawns[f], _whiteBack[f], _blackBack[f]) = (0, 0, 7, 0);
        int pieces = 0, pawns = 0;
        for (var s = 0; s < 64; s++)
        {
            var p = squares[s];
            if (p == 0) continue;
            int f = s % 8 + 1, r = s / 8;
            if (p == ChessBoard.Pawn) { pawns++; _whitePawns[f]++; if (r < _whiteBack[f]) _whiteBack[f] = r; }
            else if (p == -ChessBoard.Pawn) { pawns++; _blackPawns[f]++; if (r > _blackBack[f]) _blackBack[f] = r; }
            else pieces += Weight[Math.Abs(p)];
        }
        if (pawns == 0 && pieces <= 2 && _b.TooFewPieces()) return 0;

        int early = 0, late = 0, whiteBishops = 0, blackBishops = 0;
        for (var s = 0; s < 64; s++)
        {
            var p = squares[s];
            if (p == 0) continue;
            var white = p > 0;
            var sign = white ? 1 : -1;
            var kind = p * sign;
            var seen = kind * 64 + (white ? s : s ^ 56);
            int e = Early[seen], l = Late[seen], f = s % 8 + 1, r = white ? s / 8 : 7 - s / 8;
            int[] own = white ? _whitePawns : _blackPawns, other = white ? _blackPawns : _whitePawns;
            switch (kind)
            {
                case ChessBoard.Pawn:
                    if (own[f] > 1) { e -= 8; l -= 14; }
                    if (own[f - 1] + own[f + 1] == 0) { e -= 12; l -= 10; }
                    var free = white
                        ? _blackBack[f - 1] <= r && _blackBack[f] <= r && _blackBack[f + 1] <= r
                        : _whiteBack[f - 1] >= 7 - r && _whiteBack[f] >= 7 - r && _whiteBack[f + 1] >= 7 - r;
                    if (free) { e += r * r * 2; l += r * r * 4; }
                    break;
                case ChessBoard.Bishop:
                    if (white) whiteBishops++; else blackBishops++;
                    var sees = _b.Sees(s, kind);
                    e += sees * 4 - 24; l += sees * 4 - 24;
                    break;
                case ChessBoard.Rook:
                    if (own[f] == 0) { e += other[f] == 0 ? 20 : 10; l += 6; }
                    l += _b.Sees(s, kind) * 3 - 20;
                    break;
                case ChessBoard.King:
                    for (var file = f - 2; file <= f; file++) // the pawns just in front
                        if (r < 7 && file is >= 0 and < 8 && squares[s - s % 8 + 8 * sign + file] == sign * ChessBoard.Pawn) e += 11;
                    break;
            }
            early += e * sign;
            late += l * sign;
        }
        if (whiteBishops >= 2) { early += 28; late += 42; }
        if (blackBishops >= 2) { early -= 28; late -= 42; }

        // Far ahead against a bare side: its king is pushed to an edge, ours comes close.
        if (Math.Abs(late) > 350 && pieces <= 12)
        {
            var strong = late > 0;
            if ((strong ? _blackPawns : _whitePawns).Sum() == 0)
            {
                int k = _b.KingSquare(!strong), mine = _b.KingSquare(strong);
                var edge = 6 - Math.Min(k % 8, 7 - k % 8) - Math.Min(k / 8, 7 - k / 8);
                var apart = Math.Abs(k % 8 - mine % 8) + Math.Abs(k / 8 - mine / 8);
                late += (edge * 12 + (14 - apart) * 5) * (strong ? 1 : -1);
            }
        }
        var phase = Math.Min(24, pieces);
        var score = (early * phase + late * (24 - phase)) / 24;
        return (_b.WhiteToMove ? score : -score) + 10;
    }
}
