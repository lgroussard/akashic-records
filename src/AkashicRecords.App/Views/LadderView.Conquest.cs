using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AkashicRecords.App.Sync;
using AkashicRecords.Domain;
using AkashicRecords.Infrastructure.Persistence;

namespace AkashicRecords.App.Views;

// « Conquête » (docs/conquete/RULES.md): five boards hiding a picture each. The player draws lines with the arrows (or
// ZQSD); a closed piece shows its part of the picture, 75 % wins it; then on to the next board, or stop. The rules are
// ConquestRun and ConquestBoard; the pictures are made by LadderWorker, one board ahead of the play.
public sealed partial class LadderView
{
    private bool _conquest; // the « Conquête » tab is the one chosen
    private bool _cqSetup;  // « Nouvelle partie » asked while a conquest exists
    private LadderGame? _cqGame;
    private ConquestRun? _cq;
    private List<LadderShot> _cqShots = new();
    private bool _cqWritten;
    private string _cqKey = "";
    private ConquestBoardView? _board;
    private TextBlock? _cqPercent, _cqPiece, _cqLives, _cqPrep, _cqPrepWork;
    private Bar? _cqBar;
    private Button? _cqPause;

    private LadderShot? CqShot(int board) => _cqShots.FirstOrDefault(s => s.Stage == ConquestRun.Stage(board));

    private void ReloadConquest()
    {
        var game = _repo.CurrentConquest();
        var stored = ConquestRun.FromJson(game?.State);
        // The copy on screen stays unless the stored one is another game, or further (played on the phone).
        if (_cq is null || game?.Id != _cqGame?.Id || (stored is not null && ConquestRun.IsAhead(stored, _cq))) _cq = stored;
        _cqGame = game;
        _cqShots = game is null ? new() : _repo.Shots(game.Id, 0);
        _cqWritten = game is not null && _repo.Stages(game.Id, 0).Count >= LadderMath.Stages;
    }

    private void SaveConquest()
    {
        if (_cqGame is null || _cq is null) return;
        try { if (!_repo.SaveConquest(_cqGame.Id, _cq)) ReloadConquest(); }
        catch (Exception) { /* written at the next change */ }
        SyncService.Instance.RunSoon();
        LadderWorker.Instance.Kick();
    }

    private string CqScreen() =>
        _cqGame is null || _cq is null || _cqSetup ? "setup"
        : _cq.Phase == ConquestRun.Won ? "won"
        : _cq.IsOver ? "over"
        : CqShot(_cq.Board) is null ? "preparing" : "board";

    private string CqKey() => $"{CqScreen()}|{_cqGame?.Id}|{_cq?.Board}";

    private void RefreshConquest()
    {
        ReloadConquest();
        if (CqKey() != _cqKey) ShowTab();
        else RefreshCqPreparation();
    }

    private UIElement BuildConquest()
    {
        ReloadConquest();
        _cqKey = CqKey();
        var screen = CqScreen();
        var coins = Text($"Pièces : {_repo.Coins()}", 15, weight: FontWeights.SemiBold);
        coins.VerticalAlignment = VerticalAlignment.Center;
        coins.Margin = new Thickness(0, 0, 8, 0);
        _gameActions.Children.Add(coins);
        if (screen is "board" or "preparing") _gameActions.Children.Add(Action("Nouvelle partie", "SecondaryButtonStyle", AskNewConquest));
        return screen switch
        {
            "setup" => BuildSetup(),
            "preparing" => BuildCqPreparation(),
            "won" => BuildCqWon(),
            "over" => BuildCqOver(),
            _ => BuildCqBoard(),
        };
    }

    private void AskNewConquest()
    {
        _board?.Pause();
        if (!Confirm("Commencer une nouvelle partie ?", "La conquête en cours s'arrête. Ses images et ses pièces gagnées restent.", "Nouvelle partie")) return;
        _cqSetup = true;
        ShowTab();
    }

    internal void StartConquest(string subject)
    {
        if (_cq is { IsOver: false } && _cqGame is not null) { _cq.Stop(); SaveConquest(); }
        var id = _repo.StartConquest(subject, ConquestRun.New((ulong)Random.Shared.NextInt64()));
        _cqSetup = false;
        _cq = null;
        _cqGame = _repo.Game(id);
        ShowTab();
        SyncService.Instance.RunSoon();
        LadderWorker.Instance.Kick();
    }

    // ------------------------------------------------------------------ waiting for the picture

    private UIElement BuildCqPreparation()
    {
        var panel = new StackPanel();
        panel.Children.Add(Text($"Le tableau {_cq!.Board} se prépare…", 20, weight: FontWeights.SemiBold));
        var intro = Text("La partie commence dès que son image est prête. La première fois, compte quelques minutes : les cinq tableaux sont d'abord écrits. " +
                         "Ensuite, chaque image se prépare pendant que tu joues.", 13, "TextMutedBrush");
        intro.Margin = new Thickness(0, 6, 0, 16);
        panel.Children.Add(intro);
        _cqPrep = Text("", 14.5);
        _cqPrep.LineHeight = 26;
        panel.Children.Add(_cqPrep);
        _cqPrepWork = Text("", 12.5, "TextMutedBrush");
        _cqPrepWork.Margin = new Thickness(0, 14, 0, 0);
        panel.Children.Add(_cqPrepWork);
        RefreshCqPreparation();
        return CqCard(panel, 680);
    }

    private void RefreshCqPreparation()
    {
        if (_cqPrep is null || _cqPrepWork is null || _cq is null) return;
        _cqPrep.Text = $"{(_cqWritten ? "✓" : "…")}  Les {ConquestRun.Boards} tableaux de la partie\n…  L'image du tableau {_cq.Board}, rang {ConquestRun.Rank(_cq.Board)}";
        var worker = LadderWorker.Instance;
        _cqPrepWork.Text = worker.Error ?? (worker.Status.Length > 0 ? worker.Status : "En attente de la préparation…");
    }

    private static Border CqCard(UIElement child, double width)
    {
        var card = Card(child, new Thickness(28));
        card.MaxWidth = width;
        card.HorizontalAlignment = HorizontalAlignment.Center;
        card.VerticalAlignment = VerticalAlignment.Top;
        card.Margin = new Thickness(0, 12, 0, 0);
        return card;
    }

    // ------------------------------------------------------------------ the board

    private UIElement BuildCqBoard()
    {
        var run = _cq!;
        _board = new ConquestBoardView(new ConquestBoard(run.Board, run.Seed + (ulong)run.Lives * 104729, BaseLedger.Bonus(_repo, HomeBase.Slow)), Picture(CqShot(run.Board)!.ImagePath));
        _board.Happened += OnCqEvent;
        _board.PauseChanged += () => { if (_cqPause is not null) _cqPause.Content = _board is { Paused: true } ? "Reprendre" : "Pause"; };

        var side = new StackPanel { Width = 300, Margin = new Thickness(20, 0, 0, 0) };
        void Add(params UIElement[] children)
        {
            var box = new StackPanel();
            foreach (var c in children) box.Children.Add(c);
            var card = Card(box, new Thickness(16));
            card.Margin = new Thickness(0, 0, 0, 12);
            side.Children.Add(card);
        }
        _cqPercent = Text("0 %", 32, weight: FontWeights.Bold);
        _cqBar = new Bar(16, AccentFill);
        // The goal's mark, at 75 % of the bar.
        var goal = new Grid { Margin = new Thickness(0, 8, 0, 6) };
        goal.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(ConquestBoard.Goal, GridUnitType.Star) });
        goal.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(100 - ConquestBoard.Goal, GridUnitType.Star) });
        Grid.SetColumnSpan(_cqBar.Track, 2);
        _cqBar.Track.Margin = new Thickness(0, 4, 0, 4);
        goal.Children.Add(_cqBar.Track);
        goal.Children.Add(new Border { Width = 3, Background = Ink, HorizontalAlignment = HorizontalAlignment.Right });
        Add(Text("Surface découverte", 14, weight: FontWeights.SemiBold), _cqPercent, goal, Text($"À {ConquestBoard.Goal} %, l'image est gagnée.", 13, "TextMutedBrush"));

        var more = Text("L'image est plus riche à chaque tableau, et les taches sont plus nombreuses ou plus rapides.", 13, "TextMutedBrush");
        more.Margin = new Thickness(0, 8, 0, 0);
        Add(Text($"Tableau {run.Board} sur {ConquestRun.Boards}", 14, weight: FontWeights.SemiBold), CqRanks(run), more);

        _cqLives = Text("", 14, weight: FontWeights.SemiBold);
        _cqPiece = Text("Si une tache touche ton trait, tu perds une vie.", 13, "TextMutedBrush");
        _cqPiece.Margin = new Thickness(0, 6, 0, 0);
        Add(_cqLives, _cqPiece);

        _cqPause = Action("Pause", "SecondaryButtonStyle", () => { _board?.TogglePause(); _board?.Focus(); });
        _cqPause.Margin = new Thickness(0, 10, 0, 0);
        _cqPause.HorizontalAlignment = HorizontalAlignment.Left;
        Add(Text("Flèches ou ZQSD pour tracer. Échap pour mettre en pause. Rien ne bouge avant ton premier pas.", 13, "TextMutedBrush"), _cqPause);

        ShowCqNumbers();
        var page = new DockPanel { LastChildFill = true };
        var scroll = new ScrollViewer { Content = side, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        DockPanel.SetDock(scroll, Dock.Right);
        page.Children.Add(scroll);
        page.Children.Add(_board);
        var board = _board;
        board.Loaded += (_, _) => { if (_scriptedBoard is null) board.Focus(); };
        return page;
    }

    private static UIElement CqRanks(ConquestRun run)
    {
        var ranks = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1, Margin = new Thickness(0, 8, 0, 0) };
        for (var b = 1; b <= ConquestRun.Boards; b++)
        {
            var (bg, ink) = run.HasWon(b) ? (Rgb(0xDCEAD8), Rgb(0x2C5A2A)) : b == run.Board && !run.IsOver ? (AccentFill, Cream) : (PaleFill, PaleInk);
            ranks.Children.Add(new Border
            {
                Background = bg, CornerRadius = new CornerRadius(8), Padding = new Thickness(0, 6, 0, 7), Margin = new Thickness(0, 0, 6, 0),
                Child = new TextBlock { Text = ConquestRun.Rank(b), FontSize = 14, FontWeight = FontWeights.Bold, Foreground = ink, HorizontalAlignment = HorizontalAlignment.Center },
            });
        }
        return ranks;
    }

    private void ShowCqNumbers()
    {
        if (_board is null || _cq is null) return;
        _cqPercent!.Text = $"{_board.Board.Percent} %";
        _cqBar!.Set(_board.Board.Percent / 100.0);
        _cqLives!.Text = $"Vies : {_cq.Lives} sur {ConquestRun.MaxLives}";
    }

    private void OnCqEvent(ConquestBoard.Event what)
    {
        if (_board is null || _cq is null) return;
        var board = _board.Board;
        switch (what)
        {
            case ConquestBoard.Event.Piece:
                _cqPiece!.Text = $"Dernier morceau : {ConquestBoard.PercentOf(board.LastPieceCells)} % d'un coup. " +
                                 $"Ton plus gros ({ConquestBoard.PercentOf(board.BiggestCells)} %) rapporte 3 pièces par %.";
                break;
            case ConquestBoard.Event.Hit:
                _cq.LoseLife();
                _cqPiece!.Text = "Touché : ton trait est effacé, une vie en moins.";
                SaveConquest();
                break;
            case ConquestBoard.Event.Won:
                _cq.WinBoard(board.Percent, ConquestBoard.PercentOf(board.BiggestCells));
                SaveConquest();
                break;
        }
        ShowCqNumbers();
        if (CqKey() != _cqKey) ShowTab();
    }

    private void StopBoard()
    {
        _board?.Stop();
        _board = null;
        _cqPause = null;
        _cqPrep = _cqPrepWork = null;
    }

    // ------------------------------------------------------------------ a board won, the end

    private UIElement CqBig(int board)
    {
        var image = new ZoomableImage { Source = CqShot(board) is { } shot ? Picture(shot.ImagePath) : null };
        return new Border { Child = image, ClipToBounds = true };
    }

    private UIElement CqWinTable(ConquestRun.Win win)
    {
        var table = new Grid { Margin = new Thickness(0, 14, 0, 14) };
        table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        table.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var lines = new[] { ($"Surface : {win.Percent} %", win.SurfaceCoins), ($"Plus gros morceau : {win.Biggest} %", win.BiggestCoins), ($"Vies restantes : {win.Lives}", win.LivesCoins) };
        for (var i = 0; i < lines.Length; i++)
        {
            table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var name = Text(lines[i].Item1, 15);
            name.Margin = new Thickness(0, 5, 12, 5);
            var coins = Text($"+{lines[i].Item2} pièces", 15, weight: FontWeights.Bold);
            coins.Margin = new Thickness(0, 5, 0, 5);
            Grid.SetRow(name, i);
            Grid.SetRow(coins, i);
            Grid.SetColumn(coins, 1);
            table.Children.Add(name);
            table.Children.Add(coins);
        }
        return table;
    }

    /// <summary>The picture large (zoom and pan), and what goes beside it.</summary>
    private UIElement CqPage(int board, StackPanel words)
    {
        var card = Card(words, new Thickness(22));
        card.Width = 340;
        card.VerticalAlignment = VerticalAlignment.Top;
        card.Margin = new Thickness(20, 0, 0, 0);
        var page = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(card, Dock.Right);
        page.Children.Add(card);
        page.Children.Add(CqBig(board));
        return page;
    }

    private UIElement BuildCqWon()
    {
        var run = _cq!;
        var words = new StackPanel();
        words.Children.Add(Text($"Image gagnée, rang {ConquestRun.Rank(run.Board)}", 22, weight: FontWeights.SemiBold));
        words.Children.Add(Text("Elle est dans ta base.", 14, "TextMutedBrush"));
        words.Children.Add(CqWinTable(run.Wins[^1]));
        words.Children.Add(CqRanks(run));
        var next = Text($"Tableau suivant : le {run.Board + 1}, rang {ConquestRun.Rank(run.Board + 1)}. " +
                        (run.Lives < ConquestRun.MaxLives ? "Tu récupères une vie. " : "") +
                        "Si tu perds toutes tes vies, tu gardes les images et les pièces déjà gagnées.", 13, "TextMutedBrush");
        next.Margin = new Thickness(0, 14, 0, 14);
        words.Children.Add(next);
        var go = Action("Tableau suivant", "PrimaryButtonStyle", () => { run.GoOn(); SaveConquest(); ShowTab(); });
        go.Margin = new Thickness(0, 0, 0, 8);
        words.Children.Add(go);
        var stop = Action("M'arrêter là", "SecondaryButtonStyle", () => { run.Stop(); SaveConquest(); ShowTab(); });
        stop.Margin = new Thickness(0);
        words.Children.Add(stop);
        return CqPage(run.Board, words);
    }

    private UIElement BuildCqOver()
    {
        var run = _cq!;
        var words = new StackPanel();
        words.Children.Add(Text(run.Complete ? "Les cinq tableaux sont à toi !" : run.Lives == 0 ? $"Plus de vies au tableau {run.Board}" : "Partie arrêtée", 22, weight: FontWeights.SemiBold));
        var sum = Text(run.Wins.Count == 0 ? "Aucune image gagnée cette fois."
            : $"{run.Wins.Count} {(run.Wins.Count == 1 ? "image gagnée" : "images gagnées")}, +{run.Coins} pièces. Les images sont dans ta base.", 14, "TextMutedBrush");
        sum.Margin = new Thickness(0, 6, 0, 0);
        words.Children.Add(sum);
        if (run.Complete) words.Children.Add(CqWinTable(run.Wins[^1]));
        words.Children.Add(CqRanks(run));
        if (!run.Complete)
        {
            var dropped = Text(AuctionTexts.Dropped, 13, "TextMutedBrush");
            dropped.Margin = new Thickness(0, 12, 0, 0);
            words.Children.Add(dropped);
        }
        var again = Action("Nouvelle partie", "PrimaryButtonStyle", () => StartConquest(_cqGame!.Subject));
        again.ToolTip = "Le même sujet, avec une autre variante et de nouvelles images.";
        again.Margin = new Thickness(0, 18, 0, 8);
        words.Children.Add(again);
        var change = Action("Changer de sujet", "SecondaryButtonStyle", () => { _cqSetup = true; ShowTab(); });
        change.Margin = new Thickness(0);
        words.Children.Add(change);
        // The last picture won, if it is still there.
        var last = run.Wins.Select(w => w.Board).Where(b => CqShot(b) is not null).DefaultIfEmpty(0).Last();
        return last == 0 ? CqCard(words, 460) : CqPage(last, words);
    }

    // ------------------------------------------------------------------ hooks for the headless capture

    private static ConquestBoard? _scriptedBoard;

    /// <summary>Shows the conquest tab; with a board already played by the check, that one (still).</summary>
    internal void ShowConquestForCheck(ConquestBoard? board = null)
    {
        _scriptedBoard = board;
        _conquest = true;
        _cq = null;
        ShowTab();
        if (board is not null && _board is not null) { _board.Show(board); ShowCqNumbers(); }
    }
}

/// <summary>The board on screen: the picture, the hidden part over it, the line, the blobs and the player; runs the board at
/// 60 steps a second while a direction has been given, until paused or stopped.</summary>
internal sealed class ConquestBoardView : FrameworkElement
{
    private static readonly Brush HiddenFill = Frozen(new SolidColorBrush(Color.FromRgb(0x3A, 0x2C, 0x26)));
    private static readonly Pen Stripe = FrozenPen(Color.FromRgb(0x46, 0x37, 0x30), 1.6);
    private static readonly Pen Edge = FrozenPen(Color.FromRgb(0xFF, 0xF1, 0xDC), 0.42);
    private static readonly Pen LinePen = FrozenPen(Color.FromRgb(0xFF, 0xB0, 0x3B), 0.75);
    private static readonly Brush BlobFill = Frozen(new SolidColorBrush(Color.FromRgb(0xC9, 0x47, 0x52)));
    private static readonly Brush PlayerRing = Frozen(new SolidColorBrush(Color.FromRgb(0xB0, 0x5D, 0x16)));
    private static readonly Brush Veil = Frozen(new SolidColorBrush(Color.FromArgb(0xB4, 0x22, 0x1C, 0x18)));

    private readonly BitmapSource? _picture;
    private readonly List<int> _held = new(); // the directions held, the last pressed one counts
    private Geometry _hidden = Geometry.Empty;
    private int _drawnVersion = -1;
    private TimeSpan _last;
    private double _late, _px, _py, _time;
    private bool _running, _moving;

    public ConquestBoard Board { get; private set; }
    public bool Paused { get; private set; }
    public event Action<ConquestBoard.Event>? Happened;
    public event Action? PauseChanged;

    public ConquestBoardView(ConquestBoard board, BitmapSource? picture)
    {
        Board = board;
        _picture = picture;
        (_px, _py) = (board.X, board.Y);
        Focusable = true;
        FocusVisualStyle = null;
        ClipToBounds = true;
        Loaded += (_, _) => Start();
        Unloaded += (_, _) => Stop();
        MouseLeftButtonDown += (_, _) => { Focus(); if (Paused) TogglePause(); };
        LostKeyboardFocus += (_, _) => Pause();
    }

    private static T Frozen<T>(T f) where T : Freezable { f.Freeze(); return f; }
    private static Pen FrozenPen(Color c, double width) => Frozen(new Pen(new SolidColorBrush(c), width) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round });

    internal void Show(ConquestBoard board)
    {
        Board = board;
        (_px, _py) = (board.X, board.Y);
        _drawnVersion = -1;
        InvalidateVisual();
    }

    private void Start()
    {
        if (_running) return;
        _running = true;
        CompositionTarget.Rendering += OnFrame;
    }

    public void Stop()
    {
        if (!_running) return;
        _running = false;
        CompositionTarget.Rendering -= OnFrame;
    }

    public void Pause()
    {
        _held.Clear();
        if (Paused || !_moving) return; // nothing has moved yet: nothing to pause
        TogglePause();
    }

    public void TogglePause()
    {
        Paused = !Paused;
        _held.Clear();
        PauseChanged?.Invoke();
        InvalidateVisual();
    }

    private static int DirectionOf(Key key) => key switch
    {
        Key.Up or Key.Z or Key.W => ConquestBoard.Up,
        Key.Right or Key.D => ConquestBoard.Right,
        Key.Down or Key.S => ConquestBoard.Down,
        Key.Left or Key.Q or Key.A => ConquestBoard.Left,
        _ => ConquestBoard.None,
    };

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { TogglePause(); e.Handled = true; return; }
        var direction = DirectionOf(e.Key);
        if (direction == ConquestBoard.None || Keyboard.Modifiers != ModifierKeys.None) { base.OnKeyDown(e); return; }
        e.Handled = true;
        if (e.IsRepeat) return;
        if (Paused) TogglePause();
        _held.Remove(direction);
        _held.Add(direction);
        _moving = true;
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        var direction = DirectionOf(e.Key);
        if (direction == ConquestBoard.None) { base.OnKeyUp(e); return; }
        _held.Remove(direction);
        e.Handled = true;
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        var now = ((RenderingEventArgs)e).RenderingTime;
        if (now == _last) return;
        var dt = Math.Clamp((now - _last).TotalSeconds, 0, 0.1);
        _last = now;
        if (Paused || !_moving) return;
        _time += dt;
        _late += dt;
        while (_late >= ConquestBoard.Step && _running)
        {
            _late -= ConquestBoard.Step;
            var what = Board.Tick(_held.Count == 0 ? ConquestBoard.None : _held[^1]);
            if (what == ConquestBoard.Event.Nothing) continue;
            if (what == ConquestBoard.Event.Hit) { _held.Clear(); _moving = false; (_px, _py) = (Board.X, Board.Y); } // waits for the next key
            Happened?.Invoke(what);
            if (what != ConquestBoard.Event.Piece) break;
        }
        // The player glides from cell to cell.
        var glide = Math.Min(1, dt * 30);
        _px += (Board.X - _px) * glide;
        _py += (Board.Y - _py) * glide;
        InvalidateVisual();
    }

    protected override Size MeasureOverride(Size available)
    {
        var side = Math.Min(double.IsInfinity(available.Width) ? 900 : available.Width, double.IsInfinity(available.Height) ? 900 : available.Height);
        return new Size(side, side);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var side = Math.Min(ActualWidth, ActualHeight);
        if (side <= 0) return;
        var cell = side / ConquestBoard.Side;
        var left = (ActualWidth - side) / 2;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, ActualHeight)); // clicks count everywhere
        dc.PushTransform(new TranslateTransform(left, 0));
        dc.PushClip(new RectangleGeometry(new Rect(0, 0, side, side), 10, 10));
        if (_picture is not null)
        {
            // The picture's middle square, whatever its shape.
            var scale = Math.Max(side / _picture.PixelWidth, side / _picture.PixelHeight);
            var (w, h) = (_picture.PixelWidth * scale, _picture.PixelHeight * scale);
            dc.DrawImage(_picture, new Rect((side - w) / 2, (side - h) / 2, w, h));
        }
        dc.PushTransform(new ScaleTransform(cell, cell));
        if (_drawnVersion != Board.Version) { _hidden = Outline(Board); _drawnVersion = Board.Version; }
        dc.PushClip(_hidden);
        dc.DrawRectangle(HiddenFill, null, new Rect(0, 0, ConquestBoard.Side, ConquestBoard.Side));
        for (var i = 4; i < ConquestBoard.Side * 2; i += 6) dc.DrawLine(Stripe, new Point(i, 0), new Point(i - ConquestBoard.Side, ConquestBoard.Side));
        dc.Pop();
        dc.DrawGeometry(null, Edge, _hidden);

        if (Board.Drawing)
        {
            var points = Board.Trail.Select(i => new Point(i % ConquestBoard.Side + 0.5, i / ConquestBoard.Side + 0.5)).ToList();
            var line = new StreamGeometry();
            using (var g = line.Open())
            {
                g.BeginFigure(points[0], false, false);
                g.PolyLineTo(points, true, true);
            }
            dc.DrawGeometry(null, LinePen, line);
        }
        for (var i = 0; i < Board.Blobs.Count; i++) DrawBlob(dc, Board.Blobs[i], i);
        var player = new Point(_px + 0.5, _py + 0.5);
        dc.DrawEllipse(PlayerRing, null, player, 1.5, 1.5);
        dc.DrawEllipse(Brushes.White, null, player, 0.95, 0.95);
        dc.Pop();
        if (Paused)
        {
            dc.DrawRectangle(Veil, null, new Rect(0, 0, side, side));
            var words = new FormattedText("En pause\nClique ici ou appuie sur une flèche pour reprendre", System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                new Typeface("Segoe UI Semibold"), 18, Brushes.White, VisualTreeHelper.GetDpi(this).PixelsPerDip) { TextAlignment = TextAlignment.Center, MaxTextWidth = side * 0.8 };
            dc.DrawText(words, new Point(side * 0.1, side / 2 - words.Height / 2));
        }
        dc.Pop();
        dc.Pop();
    }

    // A soft body of four lobes that breathes, with two eyes looking where it goes.
    private void DrawBlob(DrawingContext dc, ConquestBoard.Blob b, int index)
    {
        var r = b.Radius;
        var breath = 1 + 0.05 * Math.Sin(_time * 5 + index * 2);
        var (rx, ry) = (r * 0.62 * breath, r * 0.62 / breath);
        foreach (var (x, y) in new[] { (-0.4, -0.38), (0.4, -0.38), (-0.42, 0.4), (0.4, 0.42) })
            dc.DrawEllipse(BlobFill, null, new Point(b.X + x * r, b.Y + y * r), rx, ry);
        foreach (var side in new[] { -0.33, 0.33 })
        {
            var eye = new Point(b.X + side * r, b.Y - 0.2 * r);
            dc.DrawEllipse(Brushes.White, null, eye, r * 0.23, r * 0.23);
            dc.DrawEllipse(Brushes.Black, null, new Point(eye.X + b.Dx * r * 0.09, eye.Y + b.Dy * r * 0.09), r * 0.11, r * 0.11);
        }
    }

    private static Geometry Outline(ConquestBoard board)
    {
        var shape = new StreamGeometry { FillRule = FillRule.EvenOdd };
        using (var g = shape.Open())
            foreach (var loop in board.Outlines())
            {
                g.BeginFigure(new Point(loop[0].X, loop[0].Y), true, true);
                g.PolyLineTo(loop.Skip(1).Select(p => new Point(p.X, p.Y)).ToList(), true, true);
            }
        shape.Freeze();
        return shape;
    }
}
