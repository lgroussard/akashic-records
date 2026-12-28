using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using AkashicRecords.App.Sync;
using AkashicRecords.Domain;
using AkashicRecords.Infrastructure.Persistence;

namespace AkashicRecords.App.Views;

// « Base » (docs/base/RULES.md): the museum (LadderView.Museum.cs), the hall and its bonuses, the safe, the lost pictures, the reserve (or every game with what it
// lacks), the next attack, what was lost and found. A picture opens large, the others of its row one key away (← →). The
// rules are HomeBase; BaseLedger reads and writes it at once, nothing is kept here.
public sealed partial class LadderView
{
    private bool _base;         // the « Base » tab is the one chosen
    private string? _bsPicked;  // the picture looked at (its ImagePath)
    private List<string> _bsList = new(); // the pictures of its row, for ← →
    private bool _bsByGame;     // the pictures by game rather than by rank
    private ScrollViewer? _bsScroll;
    private int _bsPage;        // 0 the museum, 1 the house, 2 the characters, 3 the pictures
    private int _bsMore = 1;    // hundreds of pictures drawn
    private double _bsOffset;   // where the base was left, found again after a picture or a change

    private void OpenBase(bool byGame, int page = 3)
    {
        _conquest = _chess = _auction = false;
        (_base, _bsByGame, _bsPicked, _bsScroll, _bsOffset, _bsPage, _bsMore, _meet) = (true, byGame, null, null, 0, page, 1, null);
        ShowTab();
    }

    /// <summary>Counts what was played since the last time: attacks, pictures found again. Said on the tab until the base is opened.</summary>
    private void SettleBase()
    {
        try
        {
            if (BaseLedger.Settle(_repo)) SyncService.Instance.RunSoon();
            var unread = BaseLedger.Find(_repo)?.Base.Unread ?? 0;
            _baseTab.Content = unread == 0 ? "Base" : $"Base ({unread})";
            // A special sale is open, and not for long.
            _auctionTab.Content = BaseLedger.Find(_repo)?.Base.SaleIsOpen(DateTimeOffset.UtcNow.ToUnixTimeSeconds()) == true ? "Enchères (vente spéciale)" : "Enchères";
        }
        catch (Exception) { /* counted at the next change of tab */ }
    }

    private static string BsBonus(string path, string rank)
    {
        var n = HomeBase.BonusSize(path, rank);
        return HomeBase.BonusKind(path) switch
        {
            HomeBase.Luck => $"+{n} % de chance de S aux échecs", HomeBase.Slow => $"taches {n} % plus lentes en conquête",
            HomeBase.Strength => $"clics {n} % plus forts aux étages", _ => $"+{n} pièces par partie finie",
        };
    }

    private void BsChange(Func<HomeBase, int, bool> change)
    {
        BaseLedger.Change(_repo, change);
        SyncService.Instance.RunSoon();
        ShowTab();
    }

    private UIElement BuildBase()
    {
        var coins = Text($"Pièces : {_repo.Coins()}", 15, weight: FontWeights.SemiBold);
        coins.VerticalAlignment = VerticalAlignment.Center;
        coins.Margin = new Thickness(0, 0, 8, 0);
        _gameActions.Children.Add(coins);
        if (BaseLedger.Find(_repo) is not { Base: var home }) return Text("La base n'a pas pu s'ouvrir. Change d'onglet et reviens.", 14);
        var unread = home.Unread;
        if (!home.Opened || unread > 0)
        {
            BaseLedger.Change(_repo, (b, _) => { b.Open(); return true; });
            home = BaseLedger.Find(_repo)!.Value.Base;
            _baseTab.Content = "Base";
        }
        var collection = _repo.Collection().OrderByDescending(p => HomeBase.RankIndex(p.Rank)).ToList();
        if (_bsScroll is not null) _bsOffset = _bsScroll.VerticalOffset;
        _bsScroll = null;
        ChessLedger.NotePictures(_repo);
        var hostages = ChessLedger.Hostages(_repo);
        _held = hostages.Select(h => h.Shot.ImagePath).ToHashSet(StringComparer.Ordinal);
        _stolen = home.Stolen.Select(m => m.Path).ToHashSet(StringComparer.Ordinal);
        var gone = _repo.Games().SelectMany(g => GameState.Gone(g.State)).ToHashSet(StringComparer.Ordinal); // out of the collection, the file stays
        var runs = GalleryRuns();
        _auHeld = _repo.Held();
        bool Seen(LadderShot? s, bool open) => open && s is not null && !_held.Contains(s.ImagePath) && !_stolen.Contains(s.ImagePath) && !gone.Contains(s.ImagePath);
        if (_bsPicked is { } path && runs.FirstOrDefault(r => r.AllShots.Any(s => s.ImagePath == path)) is { } from)
        {
            var mine = collection.FirstOrDefault(p => p.Shot.ImagePath == path);
            if (mine is not null || from.Tiles.Any(t => t.Shot?.ImagePath == path && Seen(t.Shot, t.Open)))
                return BuildBsPicture(home, from, from.AllShots.First(s => s.ImagePath == path), mine, collection);
        }
        _bsPicked = null;
        if (_meet is not null)
        {
            if (BuildMeeting(home, home.ShownIn(BaseLedger.Portraits(_repo, collection))) is { } meeting) return meeting;
            _meet = null;
        }

        var panel = new StackPanel { MaxWidth = 980 };
        void Head(string title, string note)
        {
            var head = Text(title, 17, weight: FontWeights.SemiBold);
            head.Margin = new Thickness(0, 18, 0, 0);
            var line = Text(note, 13, "TextMutedBrush");
            line.Margin = new Thickness(0, 3, 0, 8);
            panel.Children.Add(head);
            panel.Children.Add(line);
        }
        BsPages(panel);
        var portraits = _bsPage is 0 or 2 ? BaseLedger.Portraits(_repo, collection) : [];
        var shown = home.ShownIn(portraits);
        switch (_bsPage)
        {
            case 0: MuPage(home, collection, shown, unread, Head, panel); break;
            case 1: Defend(); break;
            case 2: PpPage(home, shown, portraits, Head, panel); break;
            default: Pictures(); break;
        }
        return Scrolled(panel);

        void Defend()
        {
            MuHouse(home, Head, panel);
            var attack = BsAttack(home, collection);
            attack.Margin = new Thickness(0, 12, 0, 0);
            panel.Children.Add(attack);

            var safe = collection.Where(p => home.Safe.Contains(p.Shot.ImagePath)).ToList();
            Head($"Le coffre · {safe.Count}/{home.SafeTotal}", "Ici, rien ne peut être volé, même aux échecs, sauf une image piégée. Mais rien ne donne de bonus.");
            panel.Children.Add(BsTiles(safe, home.SafeTotal, home, null));
            if (home.SafePrice > 0) panel.Children.Add(BsBuy($"Une place de plus : {home.SafePrice}", home.SafePrice, (b, c) => b.BuySafe(c)));
            else panel.Children.Add(BsNote("Pour d'autres places au coffre, agrandis la maison."));

            var lost = home.Stolen.Count + hostages.Count;
            if (lost > 0)
            {
                Head($"Images perdues · {lost}", "Gagne un tableau de conquête ou bats un boss d'étage : une image perdue de ce rang au plus revient. Certaines passent aussi aux enchères." +
                    (hostages.Count > 0 ? " Celles en otage se rachètent ou se reprennent aussi dans l'onglet Échecs." : ""));
                var wrap = new WrapPanel();
                foreach (var m in home.Stolen.OrderByDescending(m => HomeBase.RankIndex(m.Rank))) wrap.Children.Add(LockedTile($"Rang {m.Rank}", "emportée par des voleurs"));
                foreach (var (level, shot) in hostages)
                {
                    var rank = LadderPrompts.Ranks[LadderPrompts.RankOf(shot.Stage)].Letter;
                    wrap.Children.Add(LockedTile($"Rang {rank}", $"en otage aux échecs, niveau {level}", $"Rançon : {ChessRun.RansomPrice(rank)} pièces"));
                }
                panel.Children.Add(wrap);
            }

        }

        void Pictures()
        {
            var sorts = new WrapPanel { Margin = new Thickness(0, 14, 0, 0) };
            var by = Text("Ranger les images", 13.5);
            by.VerticalAlignment = VerticalAlignment.Center;
            by.Margin = new Thickness(0, 0, 10, 0);
            sorts.Children.Add(by);
            foreach (var (label, byGame) in new[] { ("Par rang", false), ("Par partie", true) })
            {
                var sort = new ToggleButton { Content = label, IsChecked = _bsByGame == byGame, Margin = new Thickness(0, 0, 6, 0) };
                sort.SetResourceReference(StyleProperty, "NavButtonStyle");
                sort.Click += (_, _) => { _bsByGame = byGame; ShowTab(); };
                sorts.Children.Add(sort);
            }
            panel.Children.Add(sorts);

            void Run(GalleryRun run)
            {
                var head = new DockPanel { Margin = new Thickness(0, 12, 0, 4), LastChildFill = true };
                if (run.AllShots.Count > 0)
                {
                    var delete = Action(run.Conquest || run.Auction is not null || run.Old ? "Supprimer cette partie…" : "Supprimer cette run…", "SecondaryButtonStyle", () => AskDeleteRun(run));
                    delete.Padding = new Thickness(10, 3, 10, 3);
                    delete.MinHeight = 28;
                    DockPanel.SetDock(delete, Dock.Right);
                    head.Children.Add(delete);
                }
                if (!run.Old && run.AllShots.Count > 0)
                {
                    var who = string.Join(", ", MuseumPeople.WhoIn(run.Game.Subject).Values);
                    var name = Action(who.Length > 0 ? $"Personnage : {who}" : "Indiquer le personnage…", "SecondaryButtonStyle", () => PpName(run.Game));
                    name.Padding = new Thickness(10, 3, 10, 3);
                    name.MinHeight = 28;
                    DockPanel.SetDock(name, Dock.Right);
                    head.Children.Add(name);
                }
                var heading = Text(run.Title, 15, weight: FontWeights.SemiBold);
                heading.VerticalAlignment = VerticalAlignment.Center;
                head.Children.Add(heading);
                panel.Children.Add(head);
                var wrap = new WrapPanel();
                var row = run.Tiles.Where(t => Seen(t.Shot, t.Open)).Select(t => t.Shot!.ImagePath).ToList();
                foreach (var (stage, shot, open) in run.Tiles)
                    if (Seen(shot, open)) wrap.Children.Add(BsTile(shot!, run, collection.FirstOrDefault(p => p.Shot.ImagePath == shot!.ImagePath)?.Rank, home, row, run.Label(stage), true));
                    else if (!run.Old) wrap.Children.Add(LockedTile(run.Label(stage), BsWhy(run, stage, shot, open, gone)));
                panel.Children.Add(wrap);
            }

            if (_bsByGame)
            {
                var games = runs.Where(r => !r.Old).ToList();
                Head($"Tes parties · {games.Count}", games.Count == 0 ? "Les images gagnées dans tous les jeux arrivent ici." : "Chaque partie avec ce qu'il y manque encore. Clique une image pour la voir en grand.");
                foreach (var run in games) Run(run);
            }
            else
            {
                var rest = collection.Where(p => home.PlaceOf(p.Shot.ImagePath) == HomeBase.Reserve).ToList();
                var crates = home.Crates(collection);
                if (crates.Count > 0) rest = rest.Where(p => !crates.Contains(p.Shot.ImagePath)).ToList();
                Head($"La réserve · {rest.Count}/{home.Capacity}", rest.Count == 0 ? "Les images gagnées dans tous les jeux arrivent ici." : "Clique une image pour la voir en grand, l'exposer, la mettre au coffre, la piéger, la vendre ou la supprimer.");
                BsMany(panel, rest, home);
                if (crates.Count > 0)
                {
                    Head($"En caisses · {crates.Count}", "La réserve est pleine : les images les plus récentes attendent ici. Tu peux les vendre ou les mettre au coffre, pas les exposer. Chaque salle ouverte ou agrandie fait de la place.");
                    BsMany(panel, collection.Where(p => crates.Contains(p.Shot.ImagePath)).ToList(), home);
                }
            }
            if (runs.Where(r => r.Old).ToList() is { Count: > 0 } old)
            {
                Head("L'ancien jeu", "Ces images ne font pas partie de ta collection : elles sont là pour être regardées ou supprimées.");
                foreach (var run in old) Run(run);
            }
        }

        UIElement Scrolled(Panel content)
        {
            var scroll = _bsScroll = new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            var offset = _bsOffset;
            if (offset > 0) scroll.Dispatcher.InvokeAsync(() => scroll.ScrollToVerticalOffset(offset), System.Windows.Threading.DispatcherPriority.Loaded);
            return scroll;
        }
    }

    /// <summary>The base's pages.</summary>
    private void BsPages(Panel panel)
    {
        var tabs = new WrapPanel { Margin = new Thickness(0, 4, 0, 12) };
        foreach (var (label, i) in new[] { ("Musée", 0), ("Maison", 1), ("Personnages", 2), ("Images", 3) })
        {
            var tab = new ToggleButton { Content = label, IsChecked = _bsPage == i, Margin = new Thickness(0, 0, 6, 0) };
            tab.SetResourceReference(StyleProperty, "NavButtonStyle");
            tab.Click += (_, _) => { (_bsPage, _bsOffset, _bsScroll, _bsMore) = (i, 0, null, 1); ShowTab(); };
            tabs.Children.Add(tab);
        }
        panel.Children.Add(tabs);
    }

    // A great many pictures: a hundred at a time.
    private void BsMany(Panel panel, List<CollectedPicture> pictures, HomeBase home)
    {
        var some = pictures.Take(_bsMore * 100).ToList();
        panel.Children.Add(BsTiles(some, some.Count, home, null));
        if (some.Count == pictures.Count) return;
        var more = Action($"Voir les {Math.Min(100, pictures.Count - some.Count)} suivantes", "SecondaryButtonStyle", () => { _bsMore++; ShowTab(); });
        more.HorizontalAlignment = HorizontalAlignment.Left;
        more.Margin = new Thickness(0);
        panel.Children.Add(more);
    }

    /// <summary>Why a place of a game is dark.</summary>
    private string BsWhy(GalleryRun run, int stage, LadderShot? shot, bool open, HashSet<string> gone) =>
        shot is not null && _held.Contains(shot.ImagePath) ? "en otage aux échecs"
        : shot is not null && _stolen.Contains(shot.ImagePath) ? "volée, à retrouver"
        : shot is not null && gone.Contains(shot.ImagePath) ? "sortie de ta collection"
        : open && shot is null ? run.Auction is { LentLot: > 0 } lent && lent.Stage(lent.LentLot) == stage ? "rendue à ta collection" : "image supprimée"
        : run.Auction is { } sale ? AuctionWhy(sale, stage) : shot is not null && _auHeld.FindIndex(h => h.Path == shot.ImagePath) is >= 0 and var at ? AuctionTexts.At[_auHeld[at].Who] : run.Conquest ? "pas gagné" : "pas encore atteint";

    private UIElement BsBuy(string label, int price, Func<HomeBase, int, bool> buy)
    {
        var button = Action(label, "SecondaryButtonStyle", () => BsChange(buy));
        button.Margin = new Thickness(0, 0, 8, 0);
        button.HorizontalAlignment = HorizontalAlignment.Left;
        button.IsEnabled = _repo.Coins() >= price;
        if (!button.IsEnabled) { button.ToolTip = "Tu n'as pas assez de pièces."; ToolTipService.SetShowOnDisabled(button, true); }
        return button;
    }

    private Border BsAttack(HomeBase home, List<CollectedPicture> collection)
    {
        var words = new StackPanel();
        var quiet = collection.Count(p => !home.Safe.Contains(p.Shot.ImagePath)) < HomeBase.LeastExposed;
        words.Children.Add(Text(quiet ? "Rien à voler pour l'instant" : $"Prochaine attaque {(home.Announced ? When(home.NextAttack, true) : "bientôt")}", 18, weight: FontWeights.SemiBold));
        var more = Text(quiet ? "Les voleurs ne se déplacent que s'il y a au moins trois images hors du coffre."
            : $"Elle viendra à son heure, que tu sois là ou pas. Force {home.Force} contre tes défenses : {home.Risk} % de risque qu'elle passe. Si elle passe, tu perds une ou deux images.", 13.5);
        more.Margin = new Thickness(0, 4, 0, 10);
        words.Children.Add(more);
        var buttons = new WrapPanel();
        if (home.WallsPrice > 0) buttons.Children.Add(BsBuy($"Renforcer les murs, niveau {home.Walls + 1} : {home.WallsPrice}", home.WallsPrice, (b, c) => b.BuyWalls(c)));
        if (home.Announced && !quiet && !home.Guards) buttons.Children.Add(BsBuy($"Payer des gardes pour cette fois : {home.GuardsPrice}", home.GuardsPrice, (b, c) => b.BuyGuards(c)));
        words.Children.Add(buttons);
        if (home.WallsPrice == 0) words.Children.Add(BsNote("Pour des murs plus hauts, agrandis la maison."));
        if (home.Walls == 0 && !home.Guards && !home.Staff.Contains(HomeBase.Guard) && home.Relics < 4) return Card(words, new Thickness(16));
        var state = Text($"Murs niveau {home.Walls} : −{home.Walls * HomeBase.WallsForce} % de risque" + (home.Staff.Contains(HomeBase.Guard) ? $" · gardien : −{HomeBase.GuardForce} %" : "") + (home.Relics > 3 ? $" · lion de pierre : −{HomeBase.RelicForce} %" : "") + (home.Guards ? $" · gardes en place : −{HomeBase.GuardsForce} %" : ""), 13, "TextMutedBrush");
        state.Margin = new Thickness(0, 8, 0, 0);
        words.Children.Add(state);
        return Card(words, new Thickness(16));
    }

    private static Border BsNews(HomeBase home, int unread)
    {
        var words = new StackPanel();
        words.Children.Add(Text("Ce qui s'est passé", 14, weight: FontWeights.SemiBold));
        var fresh = unread;
        foreach (var e in home.Events.AsEnumerable().Reverse().Take(Math.Max(4, unread + 2)))
        {
            // Visitors and expeditions are told but never counted as news.
            var isNew = e.What is not (HomeBase.Visited or HomeBase.Climbed) && fresh-- > 0;
            var line = Text(MuNews(e), 13.5, weight: isNew ? FontWeights.SemiBold : FontWeights.Normal);
            line.Margin = new Thickness(0, 4, 0, 0);
            words.Children.Add(line);
        }
        var card = Card(words, new Thickness(16));
        card.Margin = new Thickness(0, 12, 0, 0);
        return card;
    }

    private WrapPanel BsTiles(List<CollectedPicture> pictures, int places, HomeBase home, Func<CollectedPicture, string>? about)
    {
        var wrap = new WrapPanel();
        var row = pictures.Select(p => p.Shot.ImagePath).ToList();
        foreach (var p in pictures) wrap.Children.Add(BsTile(p.Shot, null, p.Rank, home, row, about?.Invoke(p), false));
        for (var i = pictures.Count; i < places; i++)
            wrap.Children.Add(new Border
            {
                Width = 150, Height = 150, CornerRadius = new CornerRadius(8), Background = PaleFill, Margin = new Thickness(4, 4, 12, 12), VerticalAlignment = VerticalAlignment.Top,
                Child = new TextBlock { Text = "Libre", FontSize = 13, Foreground = PaleInk, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            });
        return wrap;
    }

    /// <summary>A picture of the base: opens large, right click to sell or delete it. [rank] null: not in the collection (the old game).</summary>
    private Button BsTile(LadderShot shot, GalleryRun? run, string? rank, HomeBase home, List<string> row, string? about, bool places)
    {
        var path = shot.ImagePath;
        var bitmap = Picture(path, 320);
        var tile = new StackPanel { Width = 150 };
        tile.Children.Add(new Border { Width = 150, Height = 150, CornerRadius = new CornerRadius(8), Background = bitmap is null ? Brushes.Gray : new ImageBrush(bitmap) { Stretch = Stretch.UniformToFill } });
        var line = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        if (rank is not null) line.Children.Add(Chip(rank, AuRankColours[HomeBase.RankIndex(rank)].Bg, AuRankColours[HomeBase.RankIndex(rank)].Ink));
        if (places && home.PlaceOf(path) is not HomeBase.Reserve and var place) line.Children.Add(Chip(MuPlace(place), PaleFill, PaleInk));
        if (home.Traps.Contains(path)) line.Children.Add(Chip("Piégée", Rgb(0xF9E0DC), Rgb(0x93261A)));
        if (line.Children.Count > 0) tile.Children.Add(line);
        if (about is not null) tile.Children.Add(Text(about, 12.5));
        var button = Flat(tile, 8, new Thickness(4));
        button.Background = Brushes.Transparent;
        button.VerticalContentAlignment = VerticalAlignment.Top;
        button.Margin = new Thickness(0, 0, 8, 8);
        button.Focusable = true;
        button.Click += (_, _) => { (_bsPicked, _bsList) = (path, row.ToList()); ShowTab(); };
        var menu = new ContextMenu();
        if (rank is not null)
        {
            var sell = new MenuItem { Header = $"Vendre pour {AuctionResale.Price(rank)} pièces…" };
            sell.Click += (_, _) => BsSell(path, rank);
            menu.Items.Add(sell);
        }
        var delete = new MenuItem { Header = "Supprimer cette image…" };
        delete.Click += (_, _) => { if ((run ?? GalleryRuns().FirstOrDefault(r => r.AllShots.Any(s => s.ImagePath == path))) is { } from) AskDeleteShot(from, shot); };
        menu.Items.Add(delete);
        _styler.Follow(menu);
        button.ContextMenu = menu;
        return button;
    }

    private void BsSell(string path, string rank)
    {
        if (!AskSell(path, rank)) return;
        BsLeave(path);
        ShowTab();
    }

    /// <summary>A picture sold or deleted: when it was open, the next one of its row takes its place.</summary>
    private void BsLeave(string path)
    {
        if (_bsPicked != path) return;
        var at = _bsList.IndexOf(path);
        if (at >= 0) _bsList.RemoveAt(at);
        _bsPicked = _bsList.Count == 0 ? null : _bsList[Math.Clamp(at, 0, _bsList.Count - 1)];
    }

    private UIElement BuildBsPicture(HomeBase home, GalleryRun run, LadderShot shot, CollectedPicture? mine, List<CollectedPicture> collection)
    {
        var path = shot.ImagePath;
        var place = home.PlaceOf(path);
        var words = new StackPanel();
        void Step(int by)
        {
            if (_bsList.IndexOf(path) + by is var to && to >= 0 && to < _bsList.Count) { _bsPicked = _bsList[to]; ShowTab(); }
        }
        if (_bsList.Count > 1 && _bsList.IndexOf(path) is >= 0 and var at)
        {
            var steps = new DockPanel { Margin = new Thickness(0, 0, 0, 14), LastChildFill = true };
            var (before, after) = (Action("‹ Précédente", "SecondaryButtonStyle", () => Step(-1)), Action("Suivante ›", "SecondaryButtonStyle", () => Step(1)));
            (before.IsEnabled, after.IsEnabled) = (at > 0, at < _bsList.Count - 1);
            before.Margin = after.Margin = new Thickness(0);
            DockPanel.SetDock(before, Dock.Left);
            DockPanel.SetDock(after, Dock.Right);
            var count = Text($"{at + 1} / {_bsList.Count}", 13, "TextMutedBrush");
            (count.HorizontalAlignment, count.VerticalAlignment) = (HorizontalAlignment.Center, VerticalAlignment.Center);
            steps.Children.Add(before);
            steps.Children.Add(after);
            steps.Children.Add(count);
            words.Children.Add(steps);
        }
        words.Children.Add(Text(run.Stages.FirstOrDefault(s => s.Position == shot.Stage)?.Name is { Length: > 0 } name ? name : "Une image de ta collection", 20, weight: FontWeights.SemiBold));
        words.Children.Add(BsNote($"{run.Label(shot.Stage)} · {run.Title}"));
        void Button(string label, bool primary, bool enabled, string why, Action click)
        {
            var b = Action(label, primary ? "PrimaryButtonStyle" : "SecondaryButtonStyle", click);
            b.Margin = new Thickness(0, 10, 0, 0);
            b.IsEnabled = enabled;
            if (!enabled) { b.ToolTip = why; ToolTipService.SetShowOnDisabled(b, true); }
            words.Children.Add(b);
        }
        void Close() { _bsPicked = null; ShowTab(); }
        void Last()
        {
            var why = Kept(run.Game, shot);
            Button("Supprimer cette image…", false, why is null, why ?? "", () => AskDeleteShot(run, shot));
            Button("Retour à la base", false, true, "", Close);
        }
        UIElement Page()
        {
            var page = (DockPanel)AuPage(AuPicture(shot), AuWords(words));
            (page.Focusable, page.FocusVisualStyle) = (true, null);
            page.Loaded += (_, _) => page.Focus();
            page.PreviewKeyDown += (_, e) =>
            {
                if (Keyboard.Modifiers != ModifierKeys.None || e.Key is not (Key.Left or Key.Right or Key.Escape)) return;
                e.Handled = true;
                if (e.Key == Key.Escape) Close(); else Step(e.Key == Key.Left ? -1 : 1);
            };
            return page;
        }
        if (mine is null) { Last(); return Page(); } // the old game's: to look at or to delete

        var rank = HomeBase.RankIndex(mine.Rank);
        var chips = new WrapPanel { Margin = new Thickness(0, 8, 0, 8) };
        chips.Children.Add(Chip($"Rang {mine.Rank}", AuRankColours[rank].Bg, AuRankColours[rank].Ink));
        chips.Children.Add(Chip(MuPlace(place), PaleFill, PaleInk));
        words.Children.Add(chips);
        words.Children.Add(Text($"Dans le hall, elle donne : {BsBonus(path, mine.Rank)}.", 14));
        if (MuInterest(home, path) is { } tired) words.Children.Add(BsNote($"Les visiteurs s'en lassent ({tired}) : hors des salles, elle se repose à chaque partie finie."));
        if (home.CanGive(mine.Rank) && home.Asked is { } order)
            Button($"Vendre au collectionneur : {order.Coins} pièces…", true, true, "", () => MuGive(path, mine.Rank, order.Coins, collection));
        words.Children.Add(BsNote(PpGoesWith(home, mine)));
        void Put(int to) => BsChange((b, _) => b.Put(path, to, collection));
        var show = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        var crated = place == HomeBase.Reserve && home.Crates(collection).Contains(path);
        if (crated) words.Children.Add(BsNote("Elle attend dans une caisse : la réserve est pleine. Vends des images ou agrandis le musée pour pouvoir l'exposer."));
        // With many rooms, those with a free place, the hall and the one chosen at the museum.
        var rooms = Enumerable.Range(HomeBase.Hall, home.Rooms.Count + 1).Where(r => !crated && (home.Rooms.Count <= 6 || r == HomeBase.Hall || r == _muRoom || home.Pictures(r, collection).Count < HomeBase.RoomPlaces)).ToList();
        foreach (var to in rooms.Take(12))
        {
            if (to == place) continue;
            var full = home.Pictures(to, collection).Count >= (to == HomeBase.Hall ? home.HallPlaces : HomeBase.RoomPlaces);
            var b = Action(to == HomeBase.Hall ? "Exposer dans le hall" : $"Exposer en salle {to}", to == HomeBase.Hall ? "PrimaryButtonStyle" : "SecondaryButtonStyle", () => Put(to));
            b.Margin = new Thickness(0, 0, 8, 8);
            b.IsEnabled = !full;
            if (full) { b.ToolTip = "C'est plein : enlève d'abord une image."; ToolTipService.SetShowOnDisabled(b, true); }
            show.Children.Add(b);
        }
        if (show.Children.Count > 0) words.Children.Add(show);
        var safeFull = collection.Count(p => home.Safe.Contains(p.Shot.ImagePath)) >= home.SafeTotal;
        if (place != HomeBase.InSafe) Button("Mettre au coffre", false, !safeFull, "Le coffre est plein.", () => Put(HomeBase.InSafe));
        if (place != HomeBase.Reserve) Button("Remettre en réserve", false, true, "", () => Put(HomeBase.Reserve));
        if (home.Traps.Contains(path)) words.Children.Add(BsNote("Elle est piégée : si l'ordi te prend une pièce de ce rang aux échecs, c'est elle qu'il emporte, et sa porte s'ouvre à toi."));
        else if (HomeBase.CanTrap(mine.Rank))
        {
            var price = HomeBase.TrapPrice(mine.Rank);
            Button($"Piéger : {price} pièces", false, _repo.Coins() >= price, $"Il te faut {price} pièces.", () => BsChange((b, c) => b.BuyTrap(path, mine.Rank, c)));
            var bait = mine.Rank switch { "D" => "un pion", "C" => "un cavalier ou un fou", "B" => "une tour", _ => "ta dame" };
            words.Children.Add(BsNote($"Aux échecs, laisse l'ordi te prendre {bait} : il emporte cette image, et tu entres chez lui la reprendre, avec les siennes. Le piège ne sert qu'une fois."));
        }
        else words.Children.Add(BsNote("L'ordi ne prend jamais d'image de rang S aux échecs : elle ne peut pas servir d'appât."));
        Button($"Vendre pour {AuctionResale.Price(mine.Rank)} pièces…", false, true, "", () => BsSell(path, mine.Rank));
        Last();
        return Page();
    }

    // Who it shows and the room its title goes with.
    private string PpGoesWith(HomeBase home, CollectedPicture mine)
    {
        var portrait = BaseLedger.Portraits(_repo, [mine])[0];
        var who = string.Join(" et ", portrait.Who.Values);
        var room = home.RoomOf(portrait.Title);
        return who.Length == 0 ? "Personne n'est indiqué sur cette image : tu peux le faire dans « Images », par partie."
            : room == 0 ? $"Personnage : {who}. Son titre ne va avec le thème d'aucune salle."
            : $"Personnage : {who}. Son titre va avec la salle {room}, « {home.Themes[room - 1]} ».";
    }

    private static TextBlock BsNote(string text)
    {
        var t = Text(text, 13, "TextMutedBrush");
        t.Margin = new Thickness(0, 8, 0, 0);
        return t;
    }

    // ------------------------------------------------------------------ hooks for the headless capture

    internal void ScrollBaseForCheck(double to) { _bsScroll?.UpdateLayout(); _bsScroll?.ScrollToVerticalOffset(to); }

    internal void ShowBaseForCheck(string? picked = null, bool byGame = false, int page = 0)
    {
        (_base, _chess, _conquest, _auction, _bsPicked, _bsByGame) = (true, false, false, false, picked, byGame);
        _bsList = _repo.Collection().OrderByDescending(p => HomeBase.RankIndex(p.Rank)).Select(p => p.Shot.ImagePath).ToList();
        (_bsScroll, _bsOffset, _bsPage, _meet) = (null, 0, page, null);
        ShowTab();
    }
}
