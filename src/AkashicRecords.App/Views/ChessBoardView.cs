using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using AkashicRecords.Domain;

namespace AkashicRecords.App.Views;

/// <summary>A chess board on screen: the pieces, the last move, the moves of the piece picked. A move is a click on the piece
/// then on its square, or a drag; it is only asked for (<see cref="Asked"/>), the game plays it.</summary>
internal sealed class ChessBoardView : FrameworkElement
{
    private static readonly Brush Light = Fill(0xF0E3D0), Dark = Fill(0xC08E66), Played = Fill(0xE8C35A, 0.62), Picked = Fill(0x5E9A5A, 0.72), Danger = Fill(0xD0453A, 0.75), Dot = Fill(0x2B2118, 0.42);
    private static readonly Brush LightName = Fill(0x7A4A24), DarkName = Fill(0x2B2118);
    private static readonly Brush WhiteFill = Fill(0xFFFAF0), BlackFill = Fill(0x34291F);
    private static readonly Pen WhiteEdge = Line(0x2B2118, 6), BlackEdge = Line(0x120C07, 6), WhiteDetail = Line(0x2B2118, 3), BlackDetail = Line(0xF0E3D0, 3);
    private static readonly Geometry[] Outlines = ChessShapes.Outlines.Select(d => Shape("F1 " + d)).ToArray(), Details = ChessShapes.Details.Select(Shape).ToArray();

    private readonly int[] _squares = new int[64];
    private List<int> _legal = new();
    private int _last, _picked = -1, _check = -1;
    private Point? _drag;
    private bool _pickedNow;

    /// <summary>The board is seen from white's side, or black's.</summary>
    public bool FromWhite { get; init; } = true;

    /// <summary>A move is wanted: from, to (the promotion is still to be chosen).</summary>
    public event Action<int, int>? Asked;

    // The last move's piece slides to its square.
    private static readonly DependencyProperty SlideProperty = DependencyProperty.Register("Slide", typeof(double), typeof(ChessBoardView),
        new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public ChessBoardView() => ClipToBounds = true;

    private static Brush Fill(uint rgb, double opacity = 1)
    {
        var b = new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb)) { Opacity = opacity };
        b.Freeze();
        return b;
    }

    private static Pen Line(uint rgb, double width)
    {
        var p = new Pen(Fill(rgb), width) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        p.Freeze();
        return p;
    }

    private static Geometry Shape(string data)
    {
        var g = Geometry.Parse(data);
        g.Freeze();
        return g;
    }

    /// <summary>Shows a position, the move that led to it (0: none) and the moves that may be asked (none: only to be looked at).</summary>
    public void Show(ChessBoard board, int last, List<int> legal, bool slide)
    {
        Array.Copy(board.Squares, _squares, 64);
        (_last, _legal, _picked, _drag) = (last, legal, -1, null);
        _check = board.InCheck ? board.KingSquare(board.WhiteToMove) : -1;
        BeginAnimation(SlideProperty, null);
        if (slide && last != 0) BeginAnimation(SlideProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(190)) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } });
        InvalidateVisual();
    }

    internal void PickForCheck(int square) { _picked = square; InvalidateVisual(); }

    // ------------------------------------------------------------------ where things are

    private double Side => Math.Min(ActualWidth, ActualHeight);
    private double Left => (ActualWidth - Side) / 2;

    private Point Corner(int square)
    {
        var cell = Side / 8;
        var (f, r) = FromWhite ? (square % 8, 7 - square / 8) : (7 - square % 8, square / 8);
        return new Point(Left + f * cell, r * cell);
    }

    private int SquareAt(Point p)
    {
        if (Side <= 0) return -1;
        int f = (int)Math.Floor((p.X - Left) / (Side / 8)), r = (int)Math.Floor(p.Y / (Side / 8));
        if (f is < 0 or > 7 || r is < 0 or > 7) return -1;
        return FromWhite ? (7 - r) * 8 + f : r * 8 + 7 - f;
    }

    // ------------------------------------------------------------------ the mouse

    private bool CanGo(int from, int to) => from >= 0 && _legal.Any(m => ChessBoard.From(m) == from && ChessBoard.To(m) == to);

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        var square = SquareAt(e.GetPosition(this));
        if (square < 0 || _legal.Count == 0) return;
        e.Handled = true;
        if (CanGo(_picked, square)) { Ask(square); return; }
        if (!_legal.Any(m => ChessBoard.From(m) == square)) { _picked = -1; InvalidateVisual(); return; }
        _pickedNow = _picked != square;
        _picked = square;
        _drag = e.GetPosition(this);
        CaptureMouse();
        InvalidateVisual();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var at = e.GetPosition(this);
        if (_drag is not null) { _drag = at; InvalidateVisual(); return; }
        var square = SquareAt(at);
        Cursor = square >= 0 && (CanGo(_picked, square) || _legal.Any(m => ChessBoard.From(m) == square)) ? Cursors.Hand : null;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (_drag is null) return;
        _drag = null;
        ReleaseMouseCapture();
        var square = SquareAt(e.GetPosition(this));
        if (CanGo(_picked, square)) Ask(square);
        else if (square == _picked && !_pickedNow) _picked = -1; // a second click puts it back
        InvalidateVisual();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        _drag = null;
        InvalidateVisual();
    }

    private void Ask(int to)
    {
        var from = _picked;
        _picked = -1;
        InvalidateVisual();
        Asked?.Invoke(from, to);
    }

    // ------------------------------------------------------------------ drawing

    protected override Size MeasureOverride(Size available)
    {
        var side = Math.Min(double.IsInfinity(available.Width) ? 720 : available.Width, double.IsInfinity(available.Height) ? 720 : available.Height);
        return new Size(side, side);
    }

    internal static void DrawPiece(DrawingContext dc, int piece, Point corner, double cell)
    {
        var kind = Math.Abs(piece);
        dc.PushTransform(new MatrixTransform(cell / 100, 0, 0, cell / 100, corner.X, corner.Y));
        dc.DrawGeometry(null, piece > 0 ? WhiteEdge : BlackEdge, Outlines[kind]);
        dc.DrawGeometry(piece > 0 ? WhiteFill : BlackFill, null, Outlines[kind]);
        dc.DrawGeometry(null, piece > 0 ? WhiteDetail : BlackDetail, Details[kind]);
        dc.Pop();
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (Side <= 0) return;
        var cell = Side / 8;
        dc.PushClip(new RectangleGeometry(new Rect(Left, 0, Side, Side), 10, 10));
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        for (var s = 0; s < 64; s++)
        {
            var at = new Rect(Corner(s), new Size(cell + 0.5, cell + 0.5));
            var dark = (s / 8 + s % 8) % 2 == 0;
            dc.DrawRectangle(dark ? Dark : Light, null, at);
            if (_last != 0 && (s == ChessBoard.From(_last) || s == ChessBoard.To(_last))) dc.DrawRectangle(Played, null, at);
            if (s == _picked) dc.DrawRectangle(Picked, null, at);
            if (s == _check) dc.DrawEllipse(Danger, null, new Point(at.X + cell / 2, at.Y + cell / 2), cell * 0.48, cell * 0.48);
            // The files' letters along the bottom, the ranks' numbers along the left.
            if (cell < 40) continue;
            if (s / 8 == (FromWhite ? 0 : 7)) Name(((char)('a' + s % 8)).ToString(), true);
            if (s % 8 == (FromWhite ? 0 : 7)) Name((s / 8 + 1).ToString(), false);
            void Name(string text, bool low)
            {
                var t = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI Semibold"), 13, dark ? DarkName : LightName, dpi);
                dc.DrawText(t, low ? new Point(at.X + cell - t.Width - 4, at.Y + cell - t.Height - 1) : new Point(at.X + 4, at.Y + 1));
            }
        }
        var slide = (double)GetValue(SlideProperty);
        int moving = -1;
        for (var s = 0; s < 64; s++)
        {
            if (_squares[s] == 0) continue;
            if (_last != 0 && s == ChessBoard.To(_last) && slide < 1) { moving = s; continue; }
            if (s == _picked && _drag is not null) continue;
            DrawPiece(dc, _squares[s], Corner(s), cell);
        }
        if (moving >= 0)
        {
            Point a = Corner(ChessBoard.From(_last)), b = Corner(moving);
            DrawPiece(dc, _squares[moving], a + (b - a) * slide, cell);
        }
        if (_picked >= 0)
            foreach (var to in _legal.Where(m => ChessBoard.From(m) == _picked).Select(ChessBoard.To).Distinct())
            {
                var c = Corner(to) + new Vector(cell / 2, cell / 2);
                if (_squares[to] == 0) dc.DrawEllipse(Dot, null, c, cell * 0.15, cell * 0.15);
                else dc.DrawEllipse(null, new Pen(Dot, cell * 0.08), c, cell * 0.44, cell * 0.44);
            }
        if (_picked >= 0 && _drag is { } d) DrawPiece(dc, _squares[_picked], new Point(d.X - cell * 0.55, d.Y - cell * 0.55), cell * 1.1);
        dc.Pop();
    }
}

/// <summary>A row of small pieces (those taken).</summary>
internal sealed class ChessPiecesRow : FrameworkElement
{
    private const double Cell = 26, Step = 19;
    private List<int> _pieces = new();

    public void Show(IEnumerable<int> pieces, bool white)
    {
        _pieces = pieces.OrderByDescending(p => p).Select(p => white ? p : -p).ToList();
        InvalidateMeasure();
        InvalidateVisual();
    }

    private static int PerLine(double width) => Math.Max(1, (int)((width - Cell) / Step) + 1);

    protected override Size MeasureOverride(Size available)
    {
        var line = PerLine(double.IsInfinity(available.Width) ? 300 : available.Width);
        return new Size(Math.Min(_pieces.Count, line) * Step + Cell - Step, Math.Max(1, (_pieces.Count + line - 1) / line) * Cell);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var line = PerLine(ActualWidth);
        for (var i = 0; i < _pieces.Count; i++) ChessBoardView.DrawPiece(dc, _pieces[i], new Point(i % line * Step, i / line * Cell), Cell);
    }
}
