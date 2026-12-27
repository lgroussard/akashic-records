using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using AkashicRecords.Domain;

namespace AkashicRecords.App.Views;

/// <summary>The computer's house on screen (<see cref="Heist"/>): the squares lit are those to stay off with the next move. A move is
/// a click on a square beside the player (on the player: wait), or an arrow key (space: wait); it is only asked for.</summary>
internal sealed class HeistView : FrameworkElement
{
    private static readonly Brush Floor = Fill(0x3B3F52), FloorAlt = Fill(0x424760), WallTop = Fill(0x1D1F2B), Lit = Fill(0xF2B63C, 0.62), Step = Fill(0x7FD1A0, 0.55),
        DoorFill = Fill(0x8A5A2C), DoorOpen = Fill(0xD9A441), Me = Fill(0x5FC58C), MeHurt = Fill(0xE0564A), Veil = Fill(0x8E2F3A), Label = Fill(0xFFF7EA);
    private static readonly Pen Frame = Line(0xD9A441, 3), MeEdge = Line(0x14301F, 2.5), Beam = Line(0x9A6A10, 1.5);

    private readonly Heist _house;
    private readonly Func<int, ImageSource?> _picture; // the player's own picture at a loot, shown in its frame

    public event Action<int>? Asked;

    public HeistView(Heist house, Func<int, ImageSource?> picture)
    {
        (_house, _picture) = (house, picture);
        Focusable = true;
        FocusVisualStyle = null;
        ClipToBounds = true;
    }

    private static Brush Fill(uint rgb, double opacity = 1)
    {
        var b = new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb)) { Opacity = opacity };
        b.Freeze();
        return b;
    }

    private static Pen Line(uint rgb, double width)
    {
        var p = new Pen(Fill(rgb), width);
        p.Freeze();
        return p;
    }

    private double Cell => Math.Min(ActualWidth / _house.Width, ActualHeight / _house.Height);
    private Point Origin => new((ActualWidth - Cell * _house.Width) / 2, (ActualHeight - Cell * _house.Height) / 2);

    private int MoveTo(Point p)
    {
        if (Cell <= 0) return -1;
        int x = (int)Math.Floor((p.X - Origin.X) / Cell), y = (int)Math.Floor((p.Y - Origin.Y) / Cell);
        if (_house.Cell(x, y) == Heist.Wall) return -1;
        for (var m = Heist.Wait; m <= Heist.Left; m++) if (_house.To(_house.At, m) == y * _house.Width + x) return m;
        return -1;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        Focus();
        if (_house.Over || MoveTo(e.GetPosition(this)) is not (>= 0 and var move)) return;
        e.Handled = true;
        Asked?.Invoke(move);
    }

    protected override void OnMouseMove(MouseEventArgs e) => Cursor = !_house.Over && MoveTo(e.GetPosition(this)) >= 0 ? Cursors.Hand : null;

    protected override void OnKeyDown(KeyEventArgs e)
    {
        var move = e.Key switch { Key.Up or Key.Z => Heist.Up, Key.Right or Key.D => Heist.Right, Key.Down or Key.S => Heist.Down, Key.Left or Key.Q => Heist.Left, Key.Space => Heist.Wait, _ => -1 };
        if (move < 0) return;
        e.Handled = true;
        if (!_house.Over) Asked?.Invoke(move);
    }

    protected override Size MeasureOverride(Size available) =>
        new(double.IsInfinity(available.Width) ? 600 : available.Width, double.IsInfinity(available.Height) ? 700 : available.Height);

    protected override void OnRender(DrawingContext dc)
    {
        var cell = Cell;
        if (cell <= 0) return;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, ActualHeight)); // takes the clicks around the house too
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        Rect At(int c) => new(Origin.X + c % _house.Width * cell, Origin.Y + c / _house.Width * cell, cell + 0.5, cell + 0.5);
        // Once caught, what is lit is what saw the player.
        var up = _house.GuardsUp(_house.Alarm);
        var lit = _house.Caught ? _house.Watched(_house.Turn, up) : _house.Danger();
        for (var c = 0; c < _house.Width * _house.Height; c++)
        {
            var (x, y) = (c % _house.Width, c / _house.Width);
            var wall = _house.Cell(x, y) == Heist.Wall;
            dc.DrawRectangle(wall ? WallTop : (x + y) % 2 == 0 ? Floor : FloorAlt, null, At(c));
            if (wall || !lit[c]) continue;
            dc.DrawRectangle(Lit, null, At(c));
            // Stripes too: the lit squares do not rest on colour alone.
            var r = At(c);
            dc.DrawLine(Beam, new Point(r.X + cell * 0.15, r.Y + cell * 0.85), new Point(r.X + cell * 0.85, r.Y + cell * 0.15));
        }
        var door = At(_house.Door);
        dc.DrawRoundedRectangle(_house.Taken.Count > 0 ? DoorOpen : DoorFill, null, Rect.Inflate(door, -cell * 0.08, -cell * 0.08), 6, 6);
        Write(dc, "Porte", door, cell * 0.24, _house.Taken.Count > 0 ? WallTop : Label, dpi);
        if (!_house.Over)
            for (var m = Heist.Up; m <= Heist.Left; m++)
                if (_house.To(_house.At, m) is >= 0 and var to && !lit[to]) dc.DrawEllipse(Step, null, new Point(At(to).X + cell / 2, At(to).Y + cell / 2), cell * 0.12, cell * 0.12);
        for (var i = 0; i < _house.Places.Length; i++)
        {
            if (_house.Taken.Contains(i)) continue;
            var box = Rect.Inflate(At(_house.Places[i]), -cell * 0.17, -cell * 0.17);
            var mine = _house.Loot[i] == 0;
            dc.DrawRectangle(mine && _picture(i) is { } source ? new ImageBrush(source) { Stretch = Stretch.UniformToFill } : Veil, Frame, box);
            if (!mine) Write(dc, ChessRun.Rank(_house.Loot[i]), box, cell * 0.4, Label, dpi);
        }
        for (var g = 0; g < up; g++)
        {
            var at = At(_house.Guards[g].At(_house.Turn));
            ChessBoardView.DrawPiece(dc, -_house.Guards[g].Piece, new Point(at.X + cell * 0.08, at.Y + cell * 0.08), cell * 0.84);
        }
        var me = At(_house.At);
        dc.DrawEllipse(_house.Caught ? MeHurt : Me, MeEdge, new Point(me.X + cell / 2, me.Y + cell / 2), cell * 0.27, cell * 0.27);
        dc.DrawEllipse(WallTop, null, new Point(me.X + cell * 0.42, me.Y + cell * 0.46), cell * 0.04, cell * 0.04);
        dc.DrawEllipse(WallTop, null, new Point(me.X + cell * 0.58, me.Y + cell * 0.46), cell * 0.04, cell * 0.04);
    }

    private static void Write(DrawingContext dc, string text, Rect box, double size, Brush ink, double dpi)
    {
        var t = new FormattedText(text, System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal), Math.Max(8, size), ink, dpi);
        dc.DrawText(t, new Point(box.X + (box.Width - t.Width) / 2, box.Y + (box.Height - t.Height) / 2));
    }
}
