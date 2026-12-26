using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AkashicRecords.Domain;
using AkashicRecords.Infrastructure.Persistence;

namespace AkashicRecords.App.Views;

// The gallery: per game, per run, the stage pictures reached (never the enemies); floors not reached are dark locked
// tiles (no peeking). A picture opens large (zoom and pan, ← → to the run's others). A picture or a whole run can be
// deleted for good, after a confirmation, except what the run under way still needs (its current floor and the
// next one: the fight shows them). Every copy of a deleted picture goes, and the sync is told at once.
public sealed partial class LadderView
{
    private ScrollViewer? _galleryScroll;
    private HashSet<string> _held = new(); // the pictures the chess keep hostage: neither seen nor deleted

    private HashSet<string> _stolen = new(); // the pictures thieves took from the base

    private sealed record GalleryRun(LadderGame Game, int Round, string Title, List<(int Stage, LadderShot? Shot, bool Open)> Tiles, List<LadderShot> AllShots, List<LadderStage> Stages, bool Conquest = false, string Word = "Tableau", AuctionSale? Auction = null)
    {
        /// <summary>« Étage 5 », or a conquest's « Tableau 2, rang C ».</summary>
        public string Label(int stage)
        {
            if (Auction is not null) return AuctionLabel(Auction, stage);
            var board = Conquest ? Enumerable.Range(1, ConquestRun.Boards).FirstOrDefault(b => ConquestRun.Stage(b) == stage) : 0;
            return board == 0 ? $"Étage {stage}" : $"{Word} {board}, rang {ConquestRun.Rank(board)}";
        }
    }

    private UIElement BuildGallery()
    {
        var panel = new StackPanel();
        var runs = GalleryRuns();
        ChessLedger.NotePictures(_repo);
        _held = ChessLedger.Hostages(_repo).Select(h => h.Shot.ImagePath).ToHashSet(StringComparer.Ordinal);
        _stolen = (BaseLedger.Find(_repo)?.Base.Stolen ?? []).Select(m => m.Path).ToHashSet(StringComparer.Ordinal);
        var sold = _repo.Games().SelectMany(g => GameState.Gone(g.State)).ToHashSet(StringComparer.Ordinal); // out of the collection, the file stays
        if (runs.Count == 0) panel.Children.Add(Text("Les images apparaîtront ici au fil des runs.", 14, "TextMutedBrush"));
        var intro = Text("Les images des étages atteints, des tableaux et des lots gagnés. Les autres restent sombres. Clic droit sur une image pour la supprimer.", 12.5, "TextMutedBrush");
        intro.Margin = new Thickness(0, 4, 0, 12);
        if (runs.Count > 0) panel.Children.Add(intro);
        foreach (var run in runs)
        {
            var head = new DockPanel { Margin = new Thickness(0, 6, 0, 8), LastChildFill = true };
            if (run.AllShots.Count > 0)
            {
                var delete = Action(run.Conquest || run.Auction is not null ? "Supprimer cette partie…" : "Supprimer cette run…", "SecondaryButtonStyle", () => AskDeleteRun(run));
                delete.Padding = new Thickness(10, 3, 10, 3);
                delete.MinHeight = 28;
                DockPanel.SetDock(delete, Dock.Right);
                head.Children.Add(delete);
            }
            var heading = Text(run.Title, 15, weight: FontWeights.SemiBold);
            heading.VerticalAlignment = VerticalAlignment.Center;
            head.Children.Add(heading);
            panel.Children.Add(head);
            var wrap = new WrapPanel { Margin = new Thickness(0, 0, 0, 14) };
            var open = run.Tiles.Where(t => t.Open && t.Shot is not null && !sold.Contains(t.Shot.ImagePath)).Select(t => t.Shot!).ToList();
            foreach (var (stage, shot, isOpen) in run.Tiles)
            {
                var name = run.Stages.FirstOrDefault(s => s.Position == stage)?.Name ?? "";
                wrap.Children.Add(shot is not null && _held.Contains(shot.ImagePath) ? LockedTile(run.Label(stage), "en otage aux échecs") : shot is not null && _stolen.Contains(shot.ImagePath) ? LockedTile(run.Label(stage), "volée, à retrouver") : isOpen && shot is not null && !sold.Contains(shot.ImagePath) ? OpenTile(run, shot, name, open) : LockedTile(run.Label(stage), shot is null && isOpen ? run.Auction is { LentLot: > 0 } lent && lent.Stage(lent.LentLot) == stage ? "rendue à ta collection" : "image supprimée" : run.Auction is { } sale ? AuctionWhy(sale, stage) : run.Conquest ? "pas gagné" : "pas encore atteint", sold.Contains(shot?.ImagePath ?? "")));
            }
            panel.Children.Add(wrap);
        }
        _galleryScroll = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        return _galleryScroll;
    }

    private void RefreshGallery()
    {
        if (_galleryTab.IsChecked != true) return;
        var offset = _galleryScroll?.VerticalOffset ?? 0;
        _body.Content = BuildGallery();
        var scroll = _galleryScroll;
        scroll?.Dispatcher.InvokeAsync(() => scroll.ScrollToVerticalOffset(offset), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    /// <summary>Every game's runs (newest first), with which stage pictures may be seen.</summary>
    private List<GalleryRun> GalleryRuns()
    {
        var list = new List<GalleryRun>();
        foreach (var game in _repo.Games())
        {
            var shots = _repo.Shots(game.Id);
            var stages = _repo.Stages(game.Id);
            if (ConquestRun.FromJson(game.State) is { } conquest)
            {
                if (shots.Count == 0 && conquest.IsOver) continue;
                var boards = Enumerable.Range(1, ConquestRun.Boards)
                    .Select(b => (ConquestRun.Stage(b), shots.FirstOrDefault(s => s.Stage == ConquestRun.Stage(b)), conquest.HasWon(b))).ToList();
                list.Add(new GalleryRun(game, 0, $"Conquête{(conquest.IsOver ? "" : " (en cours)")} · {LadderCriteria.Split(game.Subject).Subject} · {conquest.Wins.Count}/{ConquestRun.Boards} tableaux",
                    boards, shots, stages, Conquest: true));
                continue;
            }
            if (ChessRun.FromJson(game.State) is { } chess)
            {
                if (shots.Count == 0 && !game.IsCurrent) continue;
                var levels = Enumerable.Range(1, ChessRun.Levels)
                    .Select(l => (ChessRun.Stage(l), shots.FirstOrDefault(s => s.Stage == ChessRun.Stage(l)), chess.HasWon(l))).ToList();
                list.Add(new GalleryRun(game, 0, $"Échecs{(game.IsCurrent ? " (en cours)" : "")} · {LadderCriteria.Split(game.Subject).Subject} · {chess.Won.Count}/{ChessRun.Levels} niveaux",
                    levels, shots, stages, Conquest: true, Word: "Niveau"));
                continue;
            }
            if (AuctionSale.FromJson(game.State) is { } sale)
            {
                if (AuctionGallery(game, sale, shots, stages) is { } lots) list.Add(lots);
                continue;
            }
            var run = RogueRun.FromJson(game.State);
            if (run is not null)
            {
                var last = Math.Max(run.RunIndex, Math.Max(shots.Count == 0 ? 0 : shots.Max(s => s.Round), stages.Count == 0 ? 0 : stages.Max(s => s.Round)));
                for (var r = last; r >= 0; r--)
                {
                    var roundShots = shots.Where(s => s.Round == r).ToList();
                    var roundStages = stages.Where(s => s.Round == r).ToList();
                    var inProgress = game.IsCurrent && r == run.RunIndex && !run.Over;
                    // A run whose pictures were deleted is gone (its floor names stay in the base, as on the phone).
                    if (roundShots.Count == 0 && !inProgress) continue;
                    var reached = r < run.Reached.Count ? run.Reached[r] : 0;
                    var tiles = Enumerable.Range(1, RogueMath.Floors)
                        .Select(f => (f, roundShots.FirstOrDefault(s => s.Stage == f), f <= reached)).ToList();
                    var current = inProgress ? " (en cours)" : "";
                    list.Add(new GalleryRun(game, r, $"Run {r + 1}{current} · {LadderCriteria.Split(game.Subject).Subject} · {reached}/{RogueMath.Floors} étages", tiles, roundShots, roundStages));
                }
                continue;
            }
            // An older idle game: every picture of its earlier rounds, the current round up to the stage it reached.
            var state = LadderState.FromJson(game.State, DateTime.UtcNow);
            foreach (var round in shots.GroupBy(s => s.Round).OrderByDescending(g => g.Key))
            {
                var limit = round.Key < state.Round ? LadderMath.Stages : LadderMath.StageReached(state);
                var tiles = Enumerable.Range(1, LadderMath.Stages)
                    .Select(f => (f, round.FirstOrDefault(s => s.Stage == f), f <= limit)).ToList();
                list.Add(new GalleryRun(game, round.Key, $"Manche {round.Key + 1} · {game.Subject} (ancien jeu)", tiles, round.ToList(),
                    stages.Where(s => s.Round == round.Key).ToList()));
            }
        }
        return list;
    }

    private Button OpenTile(GalleryRun run, LadderShot shot, string name, List<LadderShot> open)
    {
        var bitmap = Picture(shot.ImagePath, 320);
        var caption = Text(run.Conquest || run.Auction is not null ? $"{run.Label(shot.Stage)} · {name}" : $"{shot.Stage}. {name}", 12.5, "TextMutedBrush");
        caption.TextTrimming = TextTrimming.CharacterEllipsis;
        caption.TextWrapping = TextWrapping.NoWrap;
        caption.Width = 160;
        caption.Margin = new Thickness(0, 4, 0, 0);
        var tile = new StackPanel();
        tile.Children.Add(new Border { Width = 160, Height = 160, CornerRadius = new CornerRadius(8), Background = bitmap is null ? Brushes.Gray : new ImageBrush(bitmap) { Stretch = Stretch.UniformToFill } });
        tile.Children.Add(caption);
        var button = new Button
        {
            Content = tile, Margin = new Thickness(0, 0, 12, 12), Padding = new Thickness(0), Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            Cursor = Cursors.Hand, ToolTip = $"{run.Label(shot.Stage)} : {name}",
        };
        button.Click += (_, _) => OpenViewer(run, open, open.IndexOf(shot));
        var menu = new ContextMenu();
        var delete = new MenuItem { Header = "Supprimer cette image…" };
        if (Kept(run.Game, shot) is { } why) { delete.IsEnabled = false; delete.ToolTip = why; ToolTipService.SetShowOnDisabled(delete, true); }
        delete.Click += (_, _) => AskDeleteShot(run, shot);
        menu.Items.Add(delete);
        _styler.Follow(menu);
        button.ContextMenu = menu;
        return button;
    }

    private static FrameworkElement LockedTile(string label, string why, bool gone = false)
    {
        if (gone) why = "sortie de ta collection";
        var inner = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        var a = Fixed(label, 14, OnBackdrop, FontWeights.SemiBold);
        a.HorizontalAlignment = HorizontalAlignment.Center;
        var b = Fixed(why, 12, OnBackdrop);
        b.HorizontalAlignment = HorizontalAlignment.Center;
        inner.Children.Add(a);
        inner.Children.Add(b);
        var tile = new StackPanel { Margin = new Thickness(0, 0, 12, 12) };
        tile.Children.Add(new Border { Width = 160, Height = 160, CornerRadius = new CornerRadius(8), Background = Rgb(0x3A332E), Child = inner });
        var caption = new TextBlock { Text = " ", FontSize = 12.5, Margin = new Thickness(0, 4, 0, 0) };
        tile.Children.Add(caption);
        return tile;
    }

    /// <summary>Why a picture must stay (the run under way fights on its floor, or shows the floor below's picture as
    /// the one it opened last: the boss), or null when it may go.</summary>
    private string? Kept(LadderGame game, LadderShot shot)
    {
        if (_held.Contains(shot.ImagePath)) return "Cette image est en otage aux échecs : récupère-la d'abord.";
        if (_stolen.Contains(shot.ImagePath)) return "Cette image a été volée : retrouve-la d'abord.";
        if (ChessRun.FromJson(game.State) is { } chess)
            return game.IsCurrent && Enumerable.Range(1, ChessRun.Levels).Any(l => ChessRun.Stage(l) == shot.Stage && !chess.HasWon(l))
                ? "La série en cours a encore besoin de cette image : elle pourra être supprimée une fois gagnée." : null;
        if (ConquestRun.FromJson(game.State) is { } conquest)
            return !conquest.IsOver && shot.Stage >= ConquestRun.Stage(conquest.Board)
                ? "La conquête en cours a encore besoin de cette image : elle pourra être supprimée plus tard." : null;
        if (AuctionSale.FromJson(game.State) is { } sale)
            return !sale.IsOver && !sale.IsPlayed(shot.Stage) ? "La vente en cours a encore besoin de cette image : elle pourra être supprimée plus tard." : null;
        if (!game.IsCurrent || RogueRun.FromJson(game.State) is not { } run || run.Over || shot.Round != run.RunIndex) return null;
        var floor = LadderPrompts.IsEnemyStage(shot.Stage) ? (shot.Stage - 100) / 2 : shot.Stage;
        return floor >= KeptFrom(run)
            ? "La run en cours a encore besoin de cette image : elle pourra être supprimée quand la run sera montée plus haut ou finie."
            : null;
    }

    /// <summary>The first floor whose pictures the run under way still needs.</summary>
    private static int KeptFrom(RogueRun run) => Math.Max(1, run.Floor - 1);

    private void AskDeleteShot(GalleryRun run, LadderShot shot)
    {
        if (Kept(run.Game, shot) is { } why) { Confirm("Cette image doit rester", why, "OK"); return; }
        if (!Confirm("Supprimer cette image ?", $"L'image ({run.Label(shot.Stage)}) est effacée pour de bon. Ce ne pourra pas être annulé.", "Supprimer")) return;
        Delete(new[] { shot });
    }

    private void AskDeleteRun(GalleryRun run)
    {
        var deletable = run.AllShots.Where(s => Kept(run.Game, s) is null).ToList();
        var kept = run.AllShots.Count - deletable.Count;
        if (deletable.Count == 0)
        {
            Confirm("Ces images doivent rester", "La partie en cours en a encore besoin.", "OK");
            return;
        }
        var stagePictures = deletable.Count(s => !LadderPrompts.IsEnemyStage(s.Stage));
        var text = $"{stagePictures} image{(stagePictures > 1 ? "s" : "")}{(deletable.Count > stagePictures ? " et les images de ses ennemis" : "")} " +
                   "sont effacées pour de bon. Ce ne pourra pas être annulé.";
        if (kept > 0)
            text += "\n\nLa partie est en cours : les images dont elle a encore besoin restent.";
        if (!Confirm(kept > 0 ? "Supprimer les images déjà passées ?" : run.Conquest || run.Auction is not null ? "Supprimer cette partie ?" : "Supprimer cette run ?", text, "Supprimer")) return;
        Delete(deletable);
    }

    private void Delete(IReadOnlyCollection<LadderShot> shots)
    {
        try { _repo.DeleteShots(shots); }
        catch (Exception ex) { Confirm("Suppression impossible", ex.Message, "OK"); return; }
        AkashicRecords.App.Sync.SyncService.Instance.RunSoon(); // sent before the other device touches these rows again
        foreach (var key in _pictures.Keys.Where(k => shots.Any(s => k.StartsWith(s.ImagePath + "|", StringComparison.OrdinalIgnoreCase))).ToList())
            _pictures.Remove(key);
        ReloadRows();
        RefreshGallery();
    }

    /// <summary>A picture of the gallery large, zoomable and pannable, with the run's other open pictures one key away (← →).</summary>
    private void OpenViewer(GalleryRun run, List<LadderShot> shots, int at)
    {
        if (shots.Count == 0) return;
        var owner = Window.GetWindow(this);
        var window = new Window
        {
            Title = "Jeux", Owner = owner, Width = 1100, Height = 900, ShowInTaskbar = false,
            WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
        };
        if (_styler.Applied is { } dictionary) window.Resources.MergedDictionaries.Add(dictionary);
        window.SetResourceReference(BackgroundProperty, _styler.IsNew ? "Rd.Page" : "AppBgBrush");
        var image = new ZoomableImage();
        var caption = Text("", 14);
        caption.VerticalAlignment = VerticalAlignment.Center;
        var delete = Action("Supprimer…", "SecondaryButtonStyle", () => { });
        var bar = new DockPanel { Margin = new Thickness(14, 10, 14, 10) };
        DockPanel.SetDock(delete, Dock.Right);
        bar.Children.Add(delete);
        bar.Children.Add(caption);
        var layout = new DockPanel();
        DockPanel.SetDock(bar, Dock.Bottom);
        layout.Children.Add(bar);
        layout.Children.Add(image);
        window.Content = layout;
        void Show(int i)
        {
            at = Math.Clamp(i, 0, shots.Count - 1);
            var shot = shots[at];
            image.Source = Picture(shot.ImagePath);
            caption.Text = $"{run.Label(shot.Stage)} · {run.Stages.FirstOrDefault(s => s.Position == shot.Stage)?.Name}   " +
                           "(molette : zoom · glisser : déplacer · ← → : image suivante)";
            var why = Kept(run.Game, shot);
            delete.IsEnabled = why is null;
            delete.ToolTip = why;
            ToolTipService.SetShowOnDisabled(delete, true);
        }
        delete.Click += (_, _) =>
        {
            var shot = shots[at];
            if (Kept(run.Game, shot) is not null) return;
            if (!ThemedDialog.Show(window, _styler.Applied, "Supprimer cette image ?",
                    Text($"L'image ({run.Label(shot.Stage)}) est effacée pour de bon. Ce ne pourra pas être annulé.", 13.5), "Supprimer")) return;
            window.Close();
            Delete(new[] { shot });
        };
        window.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Left) { Show(at - 1); e.Handled = true; }
            else if (e.Key == Key.Right) { Show(at + 1); e.Handled = true; }
            else if (e.Key == Key.Escape) window.Close();
        };
        Show(at);
        window.Show();
    }
}
