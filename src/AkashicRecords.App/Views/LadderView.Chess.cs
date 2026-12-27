using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AkashicRecords.App.Sync;
using AkashicRecords.Domain;
using AkashicRecords.Infrastructure.Persistence;

namespace AkashicRecords.App.Views;

// « Échecs » (docs/echecs/RULES.md): a level is picked, then a chess game against the computer beside its hidden picture. The
// rules are ChessRun, the computer ChessEngine (in the background), the pictures LadderWorker's work; nothing waits for them.
public sealed partial class LadderView
{
    private static readonly TimeSpan ThinkAtLeast = TimeSpan.FromMilliseconds(550);
    private static readonly (string Name, string About)[] ChLevels =
    {
        ("Niveau 1", "Étourdi : il joue parfois au hasard."), ("Niveau 2", "Débutant : il voit les prises simples."), ("Niveau 3", "Amateur : il se trompe encore un peu."),
        ("Niveau 4", "Solide : il ne laisse rien traîner."), ("Niveau 5", "Redoutable : il calcule loin."),
    };

    private bool _chess;   // the « Échecs » tab is the one chosen (the gallery may be over it)
    private bool _chSetup; // « Nouvelle série » asked while one exists
    private LadderGame? _chGame;
    private ChessRun? _ch;
    private List<LadderShot> _chShots = new();
    private string _chKey = "", _chNews = "";
    private ChessBoardView? _chBoard;
    private ChessEngine? _chThinking;
    private ZoomableImage? _chPicture;
    private TextBlock? _chPurse, _chTurn, _chSays, _chCoins, _chTiles;
    private ChessPiecesRow? _chCaught, _chLost;
    private int _chCharm; // what the wall of the base adds to the S picture's chance
    private bool _chStill; // the headless capture: the computer does not play

    private LadderShot? ChShot(int level) => _chShots.FirstOrDefault(s => s.Stage == ChessRun.Stage(level));
    private static string Many(int n, string one, string many) => $"{n} {(n == 1 ? one : many)}";

    private void ReloadChess()
    {
        var game = _repo.Current(ChessRun.Kind);
        var stored = ChessRun.FromJson(game?.State);
        // The copy on screen stays unless the stored one is another series, or further (played on the phone).
        if (_ch is null || game?.Id != _chGame?.Id || (stored is not null && ChessRun.IsAhead(stored, _ch)))
        {
            if (_ch is not null) _chKey = "";
            StopThinking();
            _ch = stored;
            _chNews = "";
        }
        _chGame = game;
        _chShots = game is null ? new() : _repo.Shots(game.Id, 0);
        if (_ch is not null && _ch.NotePictures(_chShots.Select(s => s.Stage).ToHashSet())) SaveChess();
    }

    private void SaveChess()
    {
        if (_chGame is null || _ch is null) return;
        try { ChessLedger.Save(_repo, _chGame.Id, _ch); } // a further copy there is taken at the next reload
        catch (Exception) { /* written at the next change */ }
        SyncService.Instance.RunSoon();
        LadderWorker.Instance.Kick();
    }

    private string ChKey() => _chGame is null || _ch is null || _chSetup ? "setup" : $"{_ch.Phase}|{_chGame.Id}|{_ch.Game}|{_ch.House?.Turn}";

    private void RefreshChess()
    {
        ReloadChess();
        if (ChKey() != _chKey) { ShowTab(false); return; }
        if (_ch is { Playing: true }) ShowChPicture();
        else if (_ch is not null && !_chSetup && _chShots.Count != _chShown) ShowTab(false);
    }

    private int _chShown; // how many pictures there were when the screen was drawn

    private UIElement BuildChess()
    {
        ReloadChess();
        _chKey = ChKey();
        _chShown = _chShots.Count;
        _chCharm = BaseLedger.Bonus(_repo, HomeBase.Luck);
        var coins = _chPurse = Text($"Pièces : {_repo.Coins()}", 15, weight: FontWeights.SemiBold);
        coins.VerticalAlignment = VerticalAlignment.Center;
        coins.Margin = new Thickness(0, 0, 8, 0);
        _gameActions.Children.Add(coins);
        if (_chGame is null || _ch is null || _chSetup) return BuildSetup();
        if (_ch is { Phase: ChessRun.Rob, House: not null }) return BuildHouse();
        if (_ch.Phase == ChessRun.Menu)
        {
            _gameActions.Children.Add(Action("Piéger une image", "SecondaryButtonStyle", () => { _chess = false; _base = true; ShowTab(false); }));
            _gameActions.Children.Add(Action("Nouvelle série", "SecondaryButtonStyle", () => { _chSetup = true; ShowTab(false); }));
            return BuildChMenu();
        }
        if (_ch.Playing) _gameActions.Children.Add(Action("Abandonner", "SecondaryButtonStyle", AskGiveUp));
        return BuildChTable();
    }

    internal void StartChess(string subject)
    {
        if (_ch is { Playing: true }) { _ch.GiveUp(); SaveChess(); }
        var id = _repo.StartOfKind(subject, ChessRun.New((ulong)Random.Shared.NextInt64()).ToJson());
        _chSetup = false;
        _ch = null;
        _chGame = _repo.Game(id);
        ShowTab(false);
        SyncService.Instance.RunSoon();
        LadderWorker.Instance.Kick();
    }

    // ------------------------------------------------------------------ the levels

    private UIElement BuildChMenu()
    {
        var run = _ch!;
        var hostages = ChessLedger.Hostages(_repo);
        var panel = new StackPanel { MaxWidth = 900 };
        panel.Children.Add(Text("Choisis ton adversaire", 20, weight: FontWeights.SemiBold));
        var intro = Text($"Chaque pièce prise découvre un bout de l'image et rapporte de la monnaie. Le mat gagne l'image entière. Tu joues les {(run.Game % 2 == 0 ? "blancs" : "noirs")} à la prochaine partie.", 13, "TextMutedBrush");
        intro.Margin = new Thickness(0, 6, 0, 14);
        panel.Children.Add(intro);
        if (run.Doors.Count > 0) panel.Children.Add(ChDoor(run));
        for (var level = 1; level <= ChessRun.Levels; level++) panel.Children.Add(ChLevelCard(run, level, hostages.Count(h => h.Level == level), hostages.Any(h => h.Shot.Id == ChShot(level)?.Id)));
        panel.Children.Add(ChHostages(hostages));
        if (run.Won.Count == ChessRun.Levels)
        {
            var more = Action("Nouvelle série, même sujet", "PrimaryButtonStyle", () => StartChess(_chGame!.Subject));
            more.Margin = new Thickness(0, 16, 0, 0);
            more.HorizontalAlignment = HorizontalAlignment.Left;
            more.ToolTip = "Les cinq images de cette série sont à toi : cinq nouvelles t'attendent.";
            panel.Children.Add(more);
        }
        return new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    private UIElement ChLevelCard(ChessRun run, int level, int held, bool away)
    {
        var row = new Grid();
        foreach (var width in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto }) row.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        var won = run.HasWon(level);
        var picture = won && !away && ChShot(level) is { } shot ? Picture(shot.ImagePath, 160) : null;
        var tile = new Border
        {
            Width = 72, Height = 72, CornerRadius = new CornerRadius(10), Margin = new Thickness(0, 0, 16, 0),
            Background = picture is null ? Rgb(0x3A332E) : new ImageBrush(picture) { Stretch = Stretch.UniformToFill },
            Child = picture is null ? new TextBlock { Text = ChessRun.Rank(level), FontSize = 28, FontWeight = FontWeights.Bold, Foreground = OnBackdrop, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } : null,
        };
        row.Children.Add(tile);
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        words.Children.Add(Text($"{ChLevels[level - 1].Name}, rang {ChessRun.Rank(level)}", 15.5, weight: FontWeights.SemiBold));
        words.Children.Add(Text(ChLevels[level - 1].About, 13, "TextMutedBrush"));
        words.Children.Add(Text($"Prises comptées ×{level} · mat : +{ChessRun.MateBonus(level)}", 13));
        if (level < ChessRun.Levels && !run.HasWon(ChessRun.Levels))
        {
            var luck = Text($"Mat : {run.SChance(level, _chCharm)} % de chances d'avoir aussi l'image S", 13, weight: FontWeights.SemiBold);
            luck.ToolTip = "Chaque mat qui ne la donne pas ajoute sa chance au suivant. Certaines images accrochées dans ta base en ajoutent encore.";
            words.Children.Add(luck);
        }
        var chips = new WrapPanel { Margin = new Thickness(0, 2, 0, 0) };
        if (won) chips.Children.Add(Chip(away ? "Image gagnée, en otage" : "Image gagnée", Rgb(0xDCEAD8), Rgb(0x2C5A2A)));
        if (held > 0) chips.Children.Add(Chip($"Garde {Many(held, "otage", "otages")}", Rgb(0xF9E0DC), Rgb(0x93261A), "Bats ce niveau, ou un plus fort, pour les récupérer, ou paie leur rançon plus bas."));
        if (chips.Children.Count > 0) words.Children.Add(chips);
        Grid.SetColumn(words, 1);
        row.Children.Add(words);
        var play = Action("Jouer", won ? "SecondaryButtonStyle" : "PrimaryButtonStyle", () => PlayLevel(level));
        play.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(play, 2);
        row.Children.Add(play);
        var card = Card(row, new Thickness(14));
        card.Margin = new Thickness(0, 0, 0, 10);
        return card;
    }

    private UIElement ChHostages(List<(int Level, LadderShot Shot)> hostages)
    {
        var box = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        box.Children.Add(Text(hostages.Count == 0 ? "Aucun otage" : Many(hostages.Count, "image en otage", "images en otage"), 15, weight: FontWeights.SemiBold));
        var note = Text("Quand l'ordi te prend une pièce, il peut garder une image de ta collection : pion D, cavalier ou fou C, tour B, dame A. " +
                        "Trois au plus par partie. Elles reviennent si tu bats le niveau qui les garde, ou un plus fort, si tu paies leur rançon, " +
                        "ou en gagnant ailleurs : un tableau de conquête ou un boss d'étage en ramène une de son rang au plus.", 13, "TextMutedBrush");
        note.Margin = new Thickness(0, 4, 0, 8);
        box.Children.Add(note);
        var wrap = new WrapPanel();
        foreach (var (level, shot) in hostages)
        {
            var one = new StackPanel { Width = 110, Margin = new Thickness(0, 0, 10, 10) };
            var picture = Picture(shot.ImagePath, 200);
            one.Children.Add(new Border { Width = 110, Height = 110, CornerRadius = new CornerRadius(8), Background = picture is null ? Brushes.Gray : new ImageBrush(picture) { Stretch = Stretch.UniformToFill, Opacity = 0.75 } });
            var rank = LadderPrompts.Ranks[LadderPrompts.RankOf(shot.Stage)].Letter;
            one.Children.Add(Text($"Niveau {level}, rang {rank}", 12.5, "TextMutedBrush"));
            var price = ChessRun.RansomPrice(rank);
            var pay = Action($"Payer {price}", "SecondaryButtonStyle", () => PayRansom(shot.ImagePath, rank));
            pay.Margin = new Thickness(0, 4, 0, 0);
            pay.Padding = new Thickness(6, 3, 6, 3);
            pay.IsEnabled = _repo.Coins() >= price;
            pay.ToolTip = pay.IsEnabled ? "Rançon : l'image revient tout de suite dans ta collection." : "Tu n'as pas assez de pièces.";
            ToolTipService.SetShowOnDisabled(pay, true);
            one.Children.Add(pay);
            wrap.Children.Add(one);
        }
        box.Children.Add(wrap);
        return box;
    }

    private void PayRansom(string path, string rank)
    {
        if (!Confirm("Payer la rançon ?", $"L'image de rang {rank} revient dans ta collection contre {ChessRun.RansomPrice(rank)} pièces.", "Payer")) return;
        ChessLedger.Ransom(_repo, path, rank);
        SyncService.Instance.RunSoon();
        ShowTab(false); // the series on screen takes the stored copy, which is further
    }

    private void PlayLevel(int level)
    {
        if (_ch is null) return;
        if (_ch.Phase == ChessRun.Over) _ch.Leave();
        _ch.Start(level, _chCharm);
        _chNews = "";
        SaveChess();
        ShowTab(false);
    }

    private void AskGiveUp()
    {
        if (_ch is not { Playing: true } run) return;
        if (!Confirm("Abandonner la partie ?", "Elle compte comme perdue. Tes pièces de monnaie restent, les otages déjà pris aussi.", "Abandonner") || !run.Playing) return;
        run.GiveUp();
        SaveChess();
        ShowTab(false);
    }

    // ------------------------------------------------------------------ the table: board, picture, words

    private UIElement BuildChTable()
    {
        var run = _ch!;
        var side = new StackPanel { Width = 330, Margin = new Thickness(20, 0, 0, 0) };
        void Add(params UIElement[] children)
        {
            var box = new StackPanel();
            foreach (var c in children) box.Children.Add(c);
            var card = Card(box, new Thickness(14));
            card.Margin = new Thickness(0, 0, 0, 12);
            side.Children.Add(card);
        }
        if (!run.Playing)
        {
            if (run.Doors.Count > 0) side.Children.Add(ChDoor(run));
            Add(ChResult(run));
        }
        else
        {
            _chTurn = Text("", 17, weight: FontWeights.SemiBold);
            _chSays = Text("", 13, "TextMutedBrush");
            _chSays.Margin = new Thickness(0, 3, 0, 0);
            _chSays.MinHeight = 36;
            Add(_chTurn, _chSays);
        }

        _chPicture = new ZoomableImage();
        _chCovered = (null, -1);
        _chTiles = Text("", 13, "TextMutedBrush");
        _chTiles.Margin = new Thickness(0, 8, 0, 0);
        Add(new Border { Height = 300, Child = _chPicture, ClipToBounds = true, Background = Rgb(0x3A2C26) }, _chTiles);

        _chCaught = new ChessPiecesRow { HorizontalAlignment = HorizontalAlignment.Left };
        _chLost = new ChessPiecesRow { HorizontalAlignment = HorizontalAlignment.Left };
        _chCoins = Text("", 14, weight: FontWeights.SemiBold);
        var lost = Text("Prises par l'ordi", 13, "TextMutedBrush");
        lost.Margin = new Thickness(0, 8, 0, 0);
        Add(_chCoins, _chCaught, lost, _chLost);

        _chBoard = new ChessBoardView { FromWhite = run.PlayerIsWhite };
        _chBoard.Asked += OnChAsked;
        ShowChPosition(slide: false);
        ShowChPicture();
        if (run.ComputerToMove) Think();

        var page = new DockPanel { LastChildFill = true };
        var scroll = new ScrollViewer { Content = side, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        DockPanel.SetDock(scroll, Dock.Right);
        page.Children.Add(scroll);
        page.Children.Add(_chBoard);
        return page;
    }

    private void ShowChPosition(bool slide)
    {
        if (_ch is not { } run || _chBoard is null) return;
        _chBoard.Show(run.Board, run.Moves.Count == 0 ? 0 : run.Moves[^1], run.PlayerToMove ? run.Board.LegalMoves() : new(), slide);
        _chCaught!.Show(run.Caught, !run.PlayerIsWhite);
        _chLost!.Show(run.Lost, run.PlayerIsWhite);
        _chCoins!.Text = $"Tes prises : +{Many(run.GameCoins, "pièce", "pièces")}";
        if (_chTurn is null || !run.Playing) return;
        _chTurn.Text = !run.PlayerToMove ? "L'ordi réfléchit…" : run.Board.InCheck ? "Échec ! Protège ton roi" : "À toi de jouer";
        _chSays!.Text = _chNews.Length > 0 ? _chNews : $"Niveau {run.Level}. Tu as les {(run.PlayerIsWhite ? "blancs" : "noirs")} : clique une pièce puis sa case, ou fais-la glisser.";
    }

    // The picture with its closed tiles drawn over it, as one image: it zooms and moves as a whole.
    private void ShowChPicture()
    {
        if (_ch is not { } run || _chPicture is null) return;
        var open = run.Open();
        var source = ChShot(run.Level) is { } shot ? Picture(shot.ImagePath) : null;
        var count = open.Count(o => o);
        _chTiles!.Text = source is null ? (run.HasWon(run.Level) && !run.Waiting.Contains(run.Level) ? "Tu as supprimé cette image de ta galerie." : $"L'image se prépare : elle apparaîtra ici toute seule. {Many(count, "morceau déjà découvert", "morceaux déjà découverts")}.")
            : run.HasWon(run.Level) ? "Image gagnée. Molette pour zoomer, glisser pour déplacer." : $"{Many(count, "morceau", "morceaux")} sur {open.Length}. Molette pour zoomer.";
        if (_chCovered == (source, count)) return; // nothing new to draw
        _chCovered = (source, count);
        var picture = new DrawingImage(Covered(source, open));
        picture.Freeze();
        _chPicture.ReplaceSource(picture);
    }

    private (BitmapSource?, int) _chCovered;

    private static Drawing Covered(BitmapSource? source, bool[] open)
    {
        double w = source?.PixelWidth ?? 700, h = source?.PixelHeight ?? 700;
        var group = new DrawingGroup { ClipGeometry = new RectangleGeometry(new Rect(0, 0, w, h)) };
        if (source is null) group.Children.Add(new GeometryDrawing(Rgb(0x7A6A5C), null, new RectangleGeometry(new Rect(0, 0, w, h))));
        else group.Children.Add(new ImageDrawing(source, new Rect(0, 0, w, h)));
        double tw = w / ChessRun.Tiles, th = h / ChessRun.Tiles;
        var closed = new GeometryGroup { FillRule = FillRule.Nonzero };
        for (var t = 0; t < open.Length; t++) if (!open[t]) closed.Children.Add(new RectangleGeometry(new Rect(t % ChessRun.Tiles * tw, t / ChessRun.Tiles * th, tw, th)));
        if (closed.Children.Count > 0) group.Children.Add(new GeometryDrawing(Rgb(0x3A2C26), new Pen(Rgb(0x54443B), w / 250), closed));
        return group;
    }

    // ------------------------------------------------------------------ a move, then the computer's

    private void OnChAsked(int from, int to)
    {
        if (_ch is not { PlayerToMove: true } run) return;
        var moves = run.Board.LegalMoves().Where(m => ChessBoard.From(m) == from && ChessBoard.To(m) == to).ToList();
        if (moves.Count == 1) { PlayerPlays(moves[0]); return; }
        if (moves.Count == 0) return;
        // A pawn arrived: what it becomes.
        var menu = new ContextMenu { PlacementTarget = _chBoard, Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint };
        foreach (var (piece, name) in new[] { (ChessBoard.Queen, "Dame"), (ChessBoard.Rook, "Tour"), (ChessBoard.Bishop, "Fou"), (ChessBoard.Knight, "Cavalier") })
        {
            var item = new MenuItem { Header = "Promouvoir en " + name.ToLowerInvariant() };
            item.Click += (_, _) => PlayerPlays(moves.First(m => ChessBoard.Promotion(m) == piece));
            menu.Items.Add(item);
        }
        _styler.Follow(menu);
        menu.IsOpen = true;
    }

    private static string PieceName(int piece, bool yours) => (yours ? piece switch { 1 => "ton pion", 2 => "ton cavalier", 3 => "ton fou", 4 => "ta tour", _ => "ta dame" }
        : piece switch { 1 => "un pion", 2 => "un cavalier", 3 => "un fou", 4 => "une tour", _ => "la dame" });

    private void PlayerPlays(int move)
    {
        if (_ch is not { } run) return;
        var before = run.Caught.Count;
        if (!run.PlayerMove(move)) return;
        _chNews = run.Caught.Count == before ? "" : $"Tu prends {PieceName(run.Caught[^1], false)} : +{Many(ChessRun.Value(run.Caught[^1]) * run.Level, "pièce", "pièces")}" + (run.HasWon(run.Level) ? "." : ", un bout d'image en plus.");
        if (run.Phase == ChessRun.Over && run.Result == ChessRun.Win) run.AlsoFreed(ChessLedger.FreeElsewhere(_repo, _chGame!.Id, run.Level));
        AfterMove();
    }

    private void AfterMove()
    {
        SaveChess();
        if (ChKey() != _chKey) { ShowTab(false); return; } // the game is over
        _chPurse!.Text = $"Pièces : {_repo.Coins()}";
        ShowChPosition(slide: true);
        ShowChPicture();
        if (_ch!.ComputerToMove) Think();
    }

    private async void Think()
    {
        if (_chStill || _ch is not { ComputerToMove: true } run) return;
        StopThinking();
        // Its own copy of the position (with what was played before, for the repetitions), on another thread.
        var engine = new ChessEngine(ChessRun.FromJson(run.ToJson())!.Board);
        _chThinking = engine;
        var (step, level, seed) = (run.Step, run.Level, run.MoveSeed);
        var pause = Task.Delay(ThinkAtLeast);
        try
        {
            var (move, collection, (traps, safe)) = await Task.Run(() => (engine.Best(level, seed), _repo.Collection(), BaseLedger.ForChess(_repo)));
            await pause;
            if (engine.Cancelled || _chThinking != engine || _ch != run || run.Step != step) return;
            _chThinking = null;
            var before = run.Lost.Count;
            var doors = run.Doors.Count;
            var taken = run.ComputerMove(move, collection, traps, safe);
            var trapped = run.Doors.Count > doors;
            if (trapped) BaseLedger.Change(_repo, (b, _) => b.TrapUsed(taken!.Shot.ImagePath));
            _chNews = run.Lost.Count == before ? "" : $"L'ordi prend {PieceName(run.Lost[^1], true)}" + (taken is null ? "." : trapped ? " et emporte l'image piégée ! Sa porte est ouverte : entre chez lui après la partie." : $" et garde en otage une image de rang {taken.Rank}. Bats-le pour la récupérer.");
            AfterMove();
        }
        catch (Exception ex)
        {
            if (_chThinking == engine) _chThinking = null;
            if (_chSays is not null) _chSays.Text = "L'ordi n'a pas pu jouer (" + ex.Message + "). Change d'onglet et reviens pour réessayer.";
        }
    }

    private void StopThinking()
    {
        if (_chThinking is not null) _chThinking.Cancelled = true;
        _chThinking = null;
    }

    /// <summary>The screen goes: nothing thinks behind it (coming back starts the same search again).</summary>
    private void StopChess()
    {
        StopThinking();
        _chBoard = null;
        _chHouse = null;
        _chPicture = null;
        _chTurn = _chSays = _chCoins = _chTiles = null;
    }

    // ------------------------------------------------------------------ the end

    private UIElement ChResult(ChessRun run)
    {
        var words = new StackPanel();
        words.Children.Add(Text(run.Result switch { ChessRun.Win => "Échec et mat, tu gagnes !", ChessRun.Draw => "Partie nulle", _ => run.Reason == ChessRun.ByMate ? "Échec et mat, l'ordi gagne" : "Partie abandonnée" }, 20, weight: FontWeights.SemiBold));
        var lines = new List<string>();
        if (run.Reason switch
            {
                ChessRun.ByStalemate => "Pat : plus aucun coup possible, sans échec.", ChessRun.ByRepetition => "La même position est revenue trois fois.",
                ChessRun.ByFifty => "Cinquante coups sans prise ni pion avancé.", ChessRun.ByMaterial => "Plus assez de pièces pour mater.", _ => "",
            } is { Length: > 0 } why) lines.Add(why);
        if (run.Result == ChessRun.Win) lines.Add($"Image de rang {ChessRun.Rank(run.Level)} gagnée, mat : +{run.Bonus} pièces.");
        if (run.Lucky) lines.Add("Coup de chance : l'image de rang S de la série est à toi aussi !");
        else if (run.Result == ChessRun.Win && !run.HasWon(ChessRun.Levels)) lines.Add($"Pas d'image S cette fois : {run.SChance(run.Level, _chCharm)} % au prochain mat de ce niveau.");
        if (run.Freed > 0) lines.Add($"{Many(run.Freed, "otage libéré : l'image est revenue", "otages libérés : les images sont revenues")} dans ta collection.");
        if (run.Result != ChessRun.Win && run.Stolen > 0) lines.Add($"L'ordi garde {Many(run.Stolen, "image", "images")} de cette partie. Bats le niveau {run.Level}, ou un plus fort, pour {(run.Stolen == 1 ? "la" : "les")} récupérer.");
        var said = Text(string.Join("\n", lines), 13.5);
        said.Margin = new Thickness(0, 6, 0, 12);
        if (lines.Count > 0) words.Children.Add(said);
        var buttons = new WrapPanel();
        var pick = Action("Choisir un niveau", "PrimaryButtonStyle", () => { run.Leave(); SaveChess(); ShowTab(false); });
        pick.Margin = new Thickness(0, 0, 8, 0);
        buttons.Children.Add(pick);
        var again = Action("Rejouer", "SecondaryButtonStyle", () => PlayLevel(run.Level));
        again.Margin = new Thickness(0);
        buttons.Children.Add(again);
        words.Children.Add(buttons);
        return words;
    }

    // ------------------------------------------------------------------ hooks for the headless capture

    /// <summary>Shows the chess tab as stored, the computer still; a square picked when given.</summary>
    internal void ShowChessForCheck(int picked = -1, string news = "")
    {
        _chStill = true;
        _chess = true;
        _conquest = _base = false;
        _ch = null;
        ReloadChess();
        _chNews = news;
        ShowTab(false);
        if (picked >= 0) _chBoard?.PickForCheck(picked);
    }
}
