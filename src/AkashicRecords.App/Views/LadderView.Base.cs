using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AkashicRecords.App.Sync;
using AkashicRecords.Domain;
using AkashicRecords.Infrastructure.Persistence;

namespace AkashicRecords.App.Views;

// « Base » (docs/base/RULES.md): the wall and its bonuses, the safe, the reserve, the next attack, what was lost and found. The
// rules are HomeBase; BaseLedger reads and writes it at once, nothing is kept here.
public sealed partial class LadderView
{
    private bool _base;         // the « Base » tab is the one chosen (the gallery may be over it)
    private string? _bsPicked;  // the picture looked at (its ImagePath)

    /// <summary>Counts what was played since the last time: attacks, pictures found again. Said on the tab until the base is opened.</summary>
    private void SettleBase()
    {
        try
        {
            if (BaseLedger.Settle(_repo)) SyncService.Instance.RunSoon();
            var unread = BaseLedger.Find(_repo)?.Base.Unread ?? 0;
            _baseTab.Content = unread == 0 ? "Base" : $"Base ({unread})";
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
        ShowTab(false);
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
        if (_bsPicked is { } path && collection.FirstOrDefault(p => p.Shot.ImagePath == path) is { } picked) return BuildBsPicture(home, picked, collection);
        _bsPicked = null;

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
        panel.Children.Add(BsAttack(home, collection));
        if (home.Events.Count > 0) panel.Children.Add(BsNews(home, unread));

        var wall = collection.Where(p => home.Wall.Contains(p.Shot.ImagePath)).ToList();
        Head($"Le mur · {wall.Count}/{HomeBase.WallPlaces}", "Chaque image accrochée donne un bonus, plus grand avec son rang. C'est aussi ce que les voleurs visent d'abord.");
        panel.Children.Add(BsTiles(wall, HomeBase.WallPlaces, home, p => BsBonus(p.Shot.ImagePath, p.Rank)));

        var safe = collection.Where(p => home.Safe.Contains(p.Shot.ImagePath)).ToList();
        Head($"Le coffre · {safe.Count}/{home.SafePlaces}", "Ici, rien ne peut être volé, même aux échecs, sauf une image piégée. Mais rien ne donne de bonus.");
        panel.Children.Add(BsTiles(safe, home.SafePlaces, home, null));
        if (home.SafePrice > 0) panel.Children.Add(BsBuy($"Une place de plus : {home.SafePrice}", home.SafePrice, (b, c) => b.BuySafe(c)));

        if (home.Stolen.Count > 0)
        {
            Head(home.Stolen.Count == 1 ? "1 image volée" : $"{home.Stolen.Count} images volées",
                "Gagne un tableau de conquête ou bats un boss d'étage : une image perdue de ce rang au plus revient. Certaines passent aussi aux enchères.");
            var chips = new WrapPanel();
            foreach (var group in home.Stolen.GroupBy(m => HomeBase.RankIndex(m.Rank)).OrderByDescending(g => g.Key))
                chips.Children.Add(Chip($"Rang {"DCBAS"[group.Key]} : {group.Count()}", AuRankColours[group.Key].Bg, AuRankColours[group.Key].Ink));
            panel.Children.Add(chips);
        }

        var rest = collection.Where(p => !home.Wall.Contains(p.Shot.ImagePath) && !home.Safe.Contains(p.Shot.ImagePath)).ToList();
        Head($"La réserve · {rest.Count}", rest.Count == 0 ? "Les images gagnées dans tous les jeux arrivent ici." : "Clique une image pour l'accrocher, la mettre au coffre ou la piéger.");
        panel.Children.Add(BsTiles(rest, rest.Count, home, null));
        return new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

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
        words.Children.Add(Text(quiet ? "Rien à voler pour l'instant" : home.Announced ? "Attaque après ta prochaine partie !" : $"Prochaine attaque dans {home.ToGo} parties finies", 18, weight: FontWeights.SemiBold));
        var more = Text(quiet ? "Les voleurs ne se déplacent que s'il y a au moins trois images hors du coffre."
            : home.Announced ? $"Force {home.Force} contre tes défenses : {home.Risk} % de risque qu'elle passe. Si elle passe, tu perds une ou deux images."
            : "Tu sauras sa force une partie avant.", 13.5);
        more.Margin = new Thickness(0, 4, 0, 10);
        words.Children.Add(more);
        var buttons = new WrapPanel();
        if (home.WallsPrice > 0) buttons.Children.Add(BsBuy($"Renforcer les murs, niveau {home.Walls + 1} : {home.WallsPrice}", home.WallsPrice, (b, c) => b.BuyWalls(c)));
        if (home.Announced && !quiet && !home.Guards) buttons.Children.Add(BsBuy($"Payer des gardes pour cette fois : {HomeBase.GuardsPrice}", HomeBase.GuardsPrice, (b, c) => b.BuyGuards(c)));
        words.Children.Add(buttons);
        if (home.Walls == 0 && !home.Guards) return Card(words, new Thickness(16));
        var state = Text($"Murs niveau {home.Walls} : −{home.Walls * HomeBase.WallsForce} % de risque" + (home.Guards ? $" · gardes en place : −{HomeBase.GuardsForce} %" : ""), 13, "TextMutedBrush");
        state.Margin = new Thickness(0, 8, 0, 0);
        words.Children.Add(state);
        return Card(words, new Thickness(16));
    }

    private static Border BsNews(HomeBase home, int unread)
    {
        var words = new StackPanel();
        words.Children.Add(Text("Ce qui s'est passé", 14, weight: FontWeights.SemiBold));
        var shown = Math.Max(3, unread);
        foreach (var (e, i) in home.Events.AsEnumerable().Reverse().Take(shown).Select((e, i) => (e, i)))
        {
            var line = Text(e.What switch
            {
                HomeBase.Held => "Une attaque a échoué : rien n'a bougé.", HomeBase.Lost => $"Des voleurs ont emporté une image de rang {e.Rank}.",
                _ => $"Une image de rang {e.Rank} est revenue chez toi.",
            }, 13.5, weight: i < unread ? FontWeights.SemiBold : FontWeights.Normal);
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
        foreach (var p in pictures)
        {
            var rank = HomeBase.RankIndex(p.Rank);
            var bitmap = Picture(p.Shot.ImagePath, 320);
            var tile = new StackPanel { Width = 150 };
            tile.Children.Add(new Border { Width = 150, Height = 150, CornerRadius = new CornerRadius(8), Background = bitmap is null ? Brushes.Gray : new ImageBrush(bitmap) { Stretch = Stretch.UniformToFill } });
            var line = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
            line.Children.Add(Chip(p.Rank, AuRankColours[rank].Bg, AuRankColours[rank].Ink));
            if (home.Traps.Contains(p.Shot.ImagePath)) line.Children.Add(Chip("Piégée", Rgb(0xF9E0DC), Rgb(0x93261A)));
            tile.Children.Add(line);
            if (about is not null) tile.Children.Add(Text(about(p), 12.5));
            var button = Flat(tile, 8, new Thickness(4));
            button.Background = Brushes.Transparent;
            button.VerticalContentAlignment = VerticalAlignment.Top;
            button.Margin = new Thickness(0, 0, 8, 8);
            button.Focusable = true;
            var path = p.Shot.ImagePath;
            button.Click += (_, _) => { _bsPicked = path; ShowTab(false); };
            wrap.Children.Add(button);
        }
        for (var i = pictures.Count; i < places; i++)
            wrap.Children.Add(new Border
            {
                Width = 150, Height = 150, CornerRadius = new CornerRadius(8), Background = PaleFill, Margin = new Thickness(4, 4, 12, 12), VerticalAlignment = VerticalAlignment.Top,
                Child = new TextBlock { Text = "Libre", FontSize = 13, Foreground = PaleInk, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            });
        return wrap;
    }

    private UIElement BuildBsPicture(HomeBase home, CollectedPicture mine, List<CollectedPicture> collection)
    {
        var (path, rank) = (mine.Shot.ImagePath, HomeBase.RankIndex(mine.Rank));
        var (onWall, inSafe) = (home.Wall.Contains(path), home.Safe.Contains(path));
        var words = new StackPanel();
        words.Children.Add(Text(_repo.Stages(mine.Game.Id, mine.Shot.Round).FirstOrDefault(s => s.Position == mine.Shot.Stage)?.Name is { Length: > 0 } name ? name : "Une image de ta collection", 20, weight: FontWeights.SemiBold));
        var chips = new WrapPanel { Margin = new Thickness(0, 8, 0, 8) };
        chips.Children.Add(Chip($"Rang {mine.Rank}", AuRankColours[rank].Bg, AuRankColours[rank].Ink));
        chips.Children.Add(Chip(onWall ? "Au mur" : inSafe ? "Au coffre" : "En réserve", PaleFill, PaleInk));
        words.Children.Add(chips);
        words.Children.Add(Text($"Au mur, elle donne : {BsBonus(path, mine.Rank)}.", 14));
        void Button(string label, bool primary, bool enabled, string why, Action click)
        {
            var b = Action(label, primary ? "PrimaryButtonStyle" : "SecondaryButtonStyle", click);
            b.Margin = new Thickness(0, 10, 0, 0);
            b.IsEnabled = enabled;
            if (!enabled) { b.ToolTip = why; ToolTipService.SetShowOnDisabled(b, true); }
            words.Children.Add(b);
        }
        void Put(bool wall, bool safe) => BsChange((b, _) => b.Put(path, wall, safe, collection));
        var wallFull = collection.Count(p => home.Wall.Contains(p.Shot.ImagePath)) >= HomeBase.WallPlaces;
        var safeFull = collection.Count(p => home.Safe.Contains(p.Shot.ImagePath)) >= home.SafePlaces;
        if (!onWall) Button("Accrocher au mur", true, !wallFull, "Le mur est plein : décroche d'abord une image.", () => Put(true, false));
        if (!inSafe) Button("Mettre au coffre", false, !safeFull, "Le coffre est plein.", () => Put(false, true));
        if (onWall || inSafe) Button("Remettre en réserve", false, true, "", () => Put(false, false));
        if (home.Traps.Contains(path)) words.Children.Add(BsNote("Elle est piégée : si l'ordi te prend une pièce de ce rang aux échecs, c'est elle qu'il emporte, et sa porte s'ouvre à toi."));
        else if (HomeBase.CanTrap(mine.Rank))
        {
            var price = HomeBase.TrapPrice(mine.Rank);
            Button($"Piéger : {price} pièces", false, _repo.Coins() >= price, $"Il te faut {price} pièces.", () => BsChange((b, c) => b.BuyTrap(path, mine.Rank, c)));
            var bait = mine.Rank switch { "D" => "un pion", "C" => "un cavalier ou un fou", "B" => "une tour", _ => "ta dame" };
            words.Children.Add(BsNote($"Aux échecs, laisse l'ordi te prendre {bait} : il emporte cette image, et tu entres chez lui la reprendre, avec les siennes. Le piège ne sert qu'une fois."));
        }
        else words.Children.Add(BsNote("L'ordi ne prend jamais d'image de rang S aux échecs : elle ne peut pas servir d'appât."));
        Button("Retour à la base", false, true, "", () => { _bsPicked = null; ShowTab(false); });
        return AuPage(AuPicture(mine.Shot), AuWords(words));
    }

    private static TextBlock BsNote(string text)
    {
        var t = Text(text, 13, "TextMutedBrush");
        t.Margin = new Thickness(0, 8, 0, 0);
        return t;
    }

    // ------------------------------------------------------------------ hooks for the headless capture

    internal void ShowBaseForCheck(string? picked = null)
    {
        (_base, _chess, _conquest, _auction, _bsPicked) = (true, false, false, false, picked);
        ShowTab(false);
    }
}
