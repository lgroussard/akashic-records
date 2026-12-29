using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using AkashicRecords.App.Sync;
using AkashicRecords.Domain;
using AkashicRecords.Infrastructure.Persistence;

namespace AkashicRecords.App.Views;

// « Enchères » (docs/encheres/RULES.md): six veiled lots against three collectors, and the shop where the player sells pictures
// of the collection. The rules are AuctionSale, its words AuctionTexts; every choice is saved before it is shown, then what
// the collectors answered is played one line at a time. The pictures are made by LadderWorker, one lot ahead.
public sealed partial class LadderView
{
    private const string AuctionIntro =
        "Six images voilées sont vendues une par une : deux de rang D, une C, une B, une A et une S, dans le désordre (le S n'est jamais dans les trois premiers lots). Tu ne connais que leur titre, qui donne un indice sur l'image, et l'endroit d'où elles viennent. " +
        "En face, trois collectionneurs insupportables, avec leurs manies et une bourse pour toute la vente : fais-les monter sur une croûte, ils n'auront plus rien quand le S arrivera. " +
        "Tu mises tes pièces, gagnées dans les autres jeux ou en revendant tes images.";

    private bool _auction; // the « Enchères » tab is the one chosen
    private bool _auSetup; // « Nouvelle vente » with another subject asked
    private bool _auShop;  // the shop is open over the sale
    private LadderShot? _auSelling; // the picture looked at in the shop
    private LadderGame? _auGame;
    private AuctionSale? _au;
    private List<LadderShot> _auShots = new();
    private List<LadderStage> _auStages = new();
    private string _auKey = "";
    private int _auWaiting; // the pictures found again for a special sale, 0 without one or while one is under way
    private long _auOpens, _auCloses;
    private bool _auHeldShown; // « Chez les collectionneurs » is open over the sale
    private bool _auHeldAll; // with every picture, not only the best ones of each
    private List<AuctionSale.HeldPicture> _auHeld = new();
    private bool _auPlanShown; // « Planning » is open over the sale
    private List<HomeBase.SaleSlot> _auPlan = new();
    private bool AuSpecialOpen => _auWaiting > 0 && _auOpens <= DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    // What the collectors answered, shown one after the other: how many lines are shown, and where the bidding stood before.
    private readonly DispatcherTimer _auTimer = new();
    private int _auSeen, _auBeforePrice, _auBeforeHolder = AuctionSale.Nobody, _auBeforeCoins;
    private bool _auPlaying;
    private TextBlock? _auWork;

    private LadderShot? AuShot(int lot) => _auShots.FirstOrDefault(s => s.Stage == _au!.Stage(lot));
    private string AuName(int lot) => _auStages.FirstOrDefault(s => s.Position == _au!.Stage(lot))?.Name ?? "";

    private string AuTitle(int lot) => lot == _au!.LentLot ? "Une de tes images perdues" : _au!.Title(lot, LadderPrompts.LotTitle(_auStages.FirstOrDefault(s => s.Position == _au.Stage(lot))?.Enemies ?? ""));

    private void ReloadAuction()
    {
        var game = _repo.Current(AuctionSale.Kind);
        var stored = AuctionSale.FromJson(game?.State);
        // The copy on screen stays unless the stored one is another sale, or further (played on the phone).
        if (_au is null || game?.Id != _auGame?.Id || (stored is not null && AuctionSale.IsAhead(stored, _au)))
        {
            _au = stored;
            EndPlay();
        }
        _auGame = game;
        // A picture won here and sold since is no longer shown.
        var gone = _repo.Games().SelectMany(g => GameState.Gone(g.State)).ToHashSet(StringComparer.Ordinal);
        _auShots = game is null ? new() : _repo.Shots(game.Id, 0).Where(s => !gone.Contains(s.ImagePath)).ToList();
        _auStages = game is null ? new() : _repo.Stages(game.Id, 0);
        // The lost picture among the lots is another game's: its file, at this lot's place.
        if (_au is { LentLot: > 0 }) _auShots.Add(new LadderShot { GameId = game!.Id, Stage = _au.Stage(_au.LentLot), ImagePath = _au.Lent });
        // A special sale's lots are the conquests' pictures, each at its lot's place.
        if (_au is { IsSpecial: true })
            _auShots.AddRange(_au.Finds.Select((f, i) => new LadderShot { GameId = game!.Id, Stage = _au.Stage(i + 1), ImagePath = f.Path }).Where(s => !gone.Contains(s.ImagePath)));
        (_auWaiting, _auHeld) = (0, _repo.Held());
        var home = BaseLedger.Find(_repo)?.Base;
        if (home is { SaleCloses: > 0 } && home.SaleCloses <= DateTimeOffset.UtcNow.ToUnixTimeSeconds())
        {
            SettleBase(); // it closed while this page was there
            (home, _auHeld) = (BaseLedger.Find(_repo)?.Base, _repo.Held());
        }
        _auPlan = home is { SaleOpens: > 0 } ? home.Upcoming(_repo.Finds().Count) : new();
        if (_au is { IsSpecial: true, IsOver: false }) return;
        if (home is { SaleOpens: > 0 }) (_auWaiting, _auOpens, _auCloses) = (_repo.Finds().Count, home.SaleOpens, home.SaleCloses);
    }

    private string AuKey() => _au is null || _auGame is null ? "setup" : $"{_auGame.Id}|{_au.Moves}|{_auSetup}|{_auShop}|{!_au.IsOver && AuShot(_au.Lot) is not null}|{_auStages.Count}|{_auWaiting}|{AuSpecialOpen}|{_auHeld.Count}|{_auHeldShown}|{_auHeldAll}|{_auPlanShown}|{string.Join(",", _auPlan)}";

    private void RefreshAuction()
    {
        if (_auPlaying) return;
        ReloadAuction();
        if (AuKey() != _auKey) ShowTab();
        else ShowAuWork();
    }

    private void StopAuction()
    {
        EndPlay();
        _auWork = null;
    }

    private void EndPlay()
    {
        _auTimer.Stop();
        _auPlaying = false;
    }

    /// <summary>A choice of the player: decided and written at once, then shown line by line.</summary>
    private void Play(Action<AuctionSale, int> choice)
    {
        if (_au is null || _auGame is null || _auPlaying) return;
        // The other device may have played on: nothing is decided on an older copy.
        var moves = _au.Moves;
        ReloadAuction();
        if (_au is null || _au.Moves != moves) { ShowTab(); return; }
        var coins = _repo.Coins();
        (_auBeforePrice, _auBeforeHolder, _auBeforeCoins) = (_au.Phase == AuctionSale.Bidding ? _au.Price : 0, _au.Phase == AuctionSale.Bidding ? _au.Holder : AuctionSale.Nobody, coins);
        choice(_au, coins);
        try
        {
            if (!_repo.SaveAuction(_auGame.Id, _au)) { _au = null; ShowTab(); return; } // the stored sale is the one that counts
        }
        catch (Exception ex)
        {
            // Not written: not played either.
            _au = null;
            ReloadAuction();
            Confirm("Ce choix n'a pas pu être enregistré", ex.Message, "OK");
            ShowTab();
            return;
        }
        SyncService.Instance.RunSoon();
        LadderWorker.Instance.Kick();
        _auSeen = 0;
        _auPlaying = _au.Happened.Count > 0;
        if (_auPlaying)
        {
            _auSeen = 1;
            _auTimer.Interval = TimeSpan.FromMilliseconds(_au.Happened.Count > 8 ? 280 : 620);
            _auTimer.Tick -= OnAuTick;
            _auTimer.Tick += OnAuTick;
            _auTimer.Start();
            _body.Content = BuildAuBidding();
        }
        else ShowTab();
    }

    private void OnAuTick(object? sender, EventArgs e)
    {
        if (_au is null || !_auPlaying) { EndPlay(); return; }
        if (_auSeen < _au.Happened.Count) { _auSeen++; _body.Content = BuildAuBidding(); return; }
        EndPlay();
        ShowTab();
    }

    private void AuQuit()
    {
        if (_au is not { IsOver: false } || _auGame is null) return;
        if (_au.Phase == AuctionSale.Bidding) _au.Leave(); // the lot under way is left to the others
        _au.Stop();
        _repo.SaveAuction(_auGame.Id, _au);
    }

    // The subject of the last sale stays with a special one, for the next ordinary sale.
    internal void StartSpecial()
    {
        if (_au is { IsOver: false } && !Confirm("Quitter cette vente ?", AuctionTexts.Leaving(_au.IsSpecial), "Vente spéciale")) return;
        if (AuSpecialOpen)
        {
            AuQuit();
            BaseLedger.StartSpecial(_repo, _auGame?.Subject ?? "");
        }
        _auSetup = _auShop = _auHeldShown = _auPlanShown = false;
        _au = null;
        ShowTab();
        SyncService.Instance.RunSoon();
    }

    internal void StartAuction(string subject)
    {
        AuQuit();
        var id = _repo.StartOfKind(subject, AuctionSale.New((ulong)Random.Shared.NextInt64(), BaseLedger.Missing(_repo).Select(m => (m.Path, m.Rank)).ToList()).ToJson());
        _auSetup = _auShop = false;
        _au = null;
        _auGame = _repo.Game(id);
        ShowTab();
        SyncService.Instance.RunSoon();
        LadderWorker.Instance.Kick();
    }

    private void AskNewAuction()
    {
        if (_au is { IsOver: false } && !Confirm("Quitter cette vente ?", AuctionTexts.Leaving(_au.IsSpecial), "Nouvelle vente")) return;
        _auSetup = true;
        ShowTab();
    }

    private UIElement BuildAuction()
    {
        ReloadAuction();
        _auKey = AuKey();
        var coins = Text($"Pièces : {_repo.Coins()}", 15, weight: FontWeights.SemiBold);
        coins.VerticalAlignment = VerticalAlignment.Center;
        coins.Margin = new Thickness(0, 0, 8, 0);
        _gameActions.Children.Add(coins);
        if (_repo.Current(Raid.Kind) is { } raid && Raid.FromJson(raid.State) is { Closed: false } inside) return BuildRaid(raid, inside);
        if (_auPlanShown)
        {
            _gameActions.Children.Add(Action("Retour à la vente", "SecondaryButtonStyle", () => { _auPlanShown = false; ShowTab(); }));
            return BuildPlan();
        }
        if (_auHeldShown)
        {
            _gameActions.Children.Add(Action("Retour à la vente", "SecondaryButtonStyle", () => { _auHeldShown = false; ShowTab(); }));
            return BuildHeld();
        }
        if (_auShop)
        {
            _gameActions.Children.Add(Action("Retour à la vente", "SecondaryButtonStyle", () => { _auShop = false; _auSelling = null; ShowTab(); }));
            return _auSelling is { } shot && _repo.Collection().FirstOrDefault(p => p.Shot.ImagePath == shot.ImagePath) is { } mine ? BuildAuSelling(mine) : BuildAuShop();
        }
        _gameActions.Children.Add(Action("Revendre mes images", "SecondaryButtonStyle", () => { _auShop = true; _auSelling = null; ShowTab(); }));
        _gameActions.Children.Add(Action("Planning", "SecondaryButtonStyle", () => { _auPlanShown = true; ShowTab(); }));
        if (_auHeld.Count > 0) _gameActions.Children.Add(Action($"Chez les collectionneurs ({_auHeld.Count})", "SecondaryButtonStyle", () => { (_auHeldShown, _auHeldAll) = (true, false); ShowTab(); }));
        if (AuSpecialOpen && _au is { IsOver: false } && !_auSetup) _gameActions.Children.Add(Action("Vente spéciale ouverte", "PrimaryButtonStyle", StartSpecial));
        if (_au is null || _auGame is null || _auSetup) return AuInvite(BuildSetup());
        if (!_au.IsOver) _gameActions.Children.Add(Action("Nouvelle vente", "SecondaryButtonStyle", AskNewAuction));
        return _au.Phase switch
        {
            AuctionSale.Sold => BuildAuSold(),
            AuctionSale.Over => AuInvite(BuildAuOver()),
            _ => BuildAuBidding(),
        };
    }

    /// <summary>« demain à 18 h 40 »: an hour of the clock (Unix time), said from now.</summary>
    private static string When(long time, bool about)
    {
        var at = DateTimeOffset.FromUnixTimeSeconds(time).LocalDateTime;
        return AuctionTexts.When((at.Date - DateTime.Now.Date).Days, (int)at.DayOfWeek, at.Hour, at.Minute, about);
    }

    // Above a page without a sale under way: the special sale, when there is one.
    private UIElement AuInvite(UIElement page)
    {
        if (_auWaiting == 0) return page;
        var all = new DockPanel { LastChildFill = true };
        if (!AuSpecialOpen)
        {
            var next = Text($"Prochaine vente spéciale {When(_auOpens, false)}.", 14, "TextMutedBrush");
            next.Margin = new Thickness(0, 0, 0, 12);
            DockPanel.SetDock(next, Dock.Top);
            all.Children.Add(next);
            all.Children.Add(page);
            return all;
        }
        var line = new DockPanel { LastChildFill = true };
        var go = Action("Aller à la vente spéciale", "PrimaryButtonStyle", StartSpecial);
        go.VerticalAlignment = VerticalAlignment.Center;
        go.Margin = new Thickness(16, 0, 0, 0);
        DockPanel.SetDock(go, Dock.Right);
        line.Children.Add(go);
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        words.Children.Add(Text($"Vente spéciale, ouverte jusqu'à {When(_auCloses, false).Replace("aujourd'hui à ", "")}", 17, weight: FontWeights.SemiBold));
        words.Children.Add(Text(AuctionTexts.Invite(_auWaiting), 14));
        line.Children.Add(words);
        var card = Card(line, new Thickness(16, 12, 16, 12));
        card.Margin = new Thickness(0, 0, 0, 14);
        DockPanel.SetDock(card, Dock.Top);
        all.Children.Add(card);
        all.Children.Add(page);
        return all;
    }

    // ------------------------------------------------------------------ the lot, veiled, and the room

    private static readonly (SolidColorBrush Bg, SolidColorBrush Ink)[] AuRankColours =
        { (Rgb(0xE6DCD1), Rgb(0x5E5145)), (Rgb(0xE2F1E7), Rgb(0x23633A)), (Rgb(0xE3EDF7), Rgb(0x24527F)), (Rgb(0xECE2F5), Rgb(0x5B2E8A)), (Rgb(0xFBE7B8), Rgb(0x6E4A0E)) };

    /// <summary>Which ranks are still to be sold: those gone are struck through.</summary>
    private static UIElement AuRanks(AuctionSale sale, int known)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        var gone = Enumerable.Range(1, known).Select(sale.RankIndex).ToList();
        var label = Text("Encore à vendre :", 13, "TextMutedBrush");
        label.VerticalAlignment = VerticalAlignment.Center;
        label.Margin = new Thickness(0, 0, 8, 0);
        row.Children.Add(label);
        foreach (var rank in Enumerable.Range(1, sale.Count).Select(sale.RankIndex).Order())
        {
            var sold = gone.Remove(rank);
            var chip = Chip(LadderPrompts.Ranks[rank].Letter, sold ? Brushes.Transparent : AuRankColours[rank].Bg, sold ? PaleInk : AuRankColours[rank].Ink, sold ? "Déjà vendu" : null);
            var letter = (TextBlock)chip.Child;
            letter.FontSize = 14;
            if (sold)
            {
                letter.TextDecorations = TextDecorations.Strikethrough;
                letter.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
            }
            row.Children.Add(chip);
        }
        return row;
    }

    // The room as it stands after the lines shown so far.
    private (int Price, int Holder) AuStanding()
    {
        var (price, holder) = _auPlaying ? (_auBeforePrice, _auBeforeHolder) : (_au!.Price, _au.Holder);
        if (_auPlaying)
            foreach (var h in _au!.Happened.Take(_auSeen))
                if (h.What is AuctionSale.Raise or AuctionSale.Jump) (price, holder) = (h.Price, h.Who);
        return (price, holder);
    }

    private static string AuWho(int who) => who switch { AuctionSale.Me => "Toi", AuctionSale.Nobody => "Personne", _ => AuctionTexts.Names[who] };

    private UIElement BuildAuBidding()
    {
        var sale = _au!;
        var show = sale.Phase == AuctionSale.Show;
        var (price, holder) = AuStanding();
        var shown = _auPlaying ? sale.Happened.Take(_auSeen).ToList() : sale.Happened.ToList();
        var fell = _auPlaying && shown.Count > 0 && shown[^1].What == AuctionSale.Hammer;
        var coins = _auPlaying ? _auBeforeCoins : _repo.Coins();

        var room = new StackPanel { Width = 400, Margin = new Thickness(20, 0, 0, 0) };
        for (var r = 0; r < AuctionSale.Rivals; r++) room.Children.Add(AuCollector(sale, r, show, holder == r, shown));

        // Under the picture: who leads, and what the player can do.
        var bar = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        var state = Text(show ? "Rien n'est encore misé."
            : fell ? (holder == AuctionSale.Nobody ? "Personne n'en veut. Le marteau tombe tristement." : $"{price} pièces. Une fois, deux fois… adjugé !")
            : holder == AuctionSale.Nobody ? "Personne n'a encore misé." : $"{price} pièces, {(holder == AuctionSale.Me ? "à toi" : AuctionTexts.To[holder])}", 20, weight: FontWeights.SemiBold);
        bar.Children.Add(state);
        var buttons = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        void Add(string label, bool primary, bool enabled, string? tip, Action click)
        {
            var b = Action(label, primary ? "PrimaryButtonStyle" : "SecondaryButtonStyle", click);
            b.Margin = new Thickness(0, 0, 8, 8);
            b.IsEnabled = enabled && !_auPlaying;
            b.ToolTip = tip;
            ToolTipService.SetShowOnDisabled(b, true);
            buttons.Children.Add(b);
        }
        string help;
        if (show)
        {
            var ready = AuShot(sale.Lot) is not null;
            Add("Ouvrir les enchères", true, ready, null, () => Play((s, _) => s.Open()));
            Add("Rentrer chez moi", false, true, "La vente s'arrête pour toi. Tu gardes ce que tu as gagné.", AskGoHome);
            help = ready ? "Écoute-les bien, puis ouvre les enchères. Regarder ne coûte rien." : "Le lot arrive des réserves : les enchères ouvrent dès que son image est prête.";
        }
        else
        {
            // While the answers are played the prices are those of the choice just made: the buttons wait, greyed.
            var next = sale.Phase == AuctionSale.Bidding ? sale.NextPrice : price;
            var jump = sale.Phase == AuctionSale.Bidding ? sale.JumpPrice : price;
            Add($"Miser {next}", true, sale.CanRaise(coins, false), next > coins ? "Tu n'as pas assez de pièces." : null, () => Play((s, c) => s.RaiseBid(c, false)));
            Add($"Frapper fort : {jump}", false, sale.CanRaise(coins, true), jump > coins ? "Tu n'as pas assez de pièces." : "Ça refroidit Grippesou, et ça vexe la Baronne.", () => Play((s, c) => s.RaiseBid(c, true)));
            if (sale.OthersIn) Add("Attendre", false, true, "Un tour sans toi. Si personne ne monte, le lot est vendu.", () => Play((s, _) => s.Wait()));
            Add("Laisser filer", false, true, "Tu quittes ce lot : les autres le finissent entre eux.", () => Play((s, _) => s.Leave()));
            help = _auPlaying ? " " : sale.NextPrice > coins ? "Ta bourse ne suit plus. Les autres jeux et la revente de tes images la remplissent."
                : "Si personne ne monte après toi, l'image est à toi, et le prix aussi.";
        }
        bar.Children.Add(buttons);
        bar.Children.Add(Text(help, 13, "TextMutedBrush"));
        _auWork = Text("", 12.5, "TextMutedBrush");
        _auWork.Margin = new Thickness(0, 4, 0, 0);
        bar.Children.Add(_auWork);
        ShowAuWork();

        var top = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        top.Children.Add(Text($"{(sale.IsSpecial ? "Vente spéciale · " : "")}Lot {sale.Lot} sur {sale.Count}", 13, "TextMutedBrush"));
        top.Children.Add(Text(_auStages.Count == 0 && !sale.IsSpecial ? "Le titre s'écrit…" : $"« {AuTitle(sale.Lot)} »", 22, weight: FontWeights.SemiBold));
        top.Children.Add(Text(sale.Origin(sale.Lot), 14, "TextMutedBrush"));
        top.Children.Add(AuRanks(sale, _auPlaying && sale.Phase == AuctionSale.Sold ? sale.Results.Count - 1 : sale.Results.Count));

        var left = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(bar, Dock.Bottom);
        left.Children.Add(top);
        left.Children.Add(bar);
        left.Children.Add(new AuctionVeil(sale.Lot, null, ""));
        return AuPage(left, room);
    }

    private static UIElement AuPage(UIElement main, UIElement side)
    {
        var page = new DockPanel { LastChildFill = true };
        var scroll = new ScrollViewer { Content = side, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        DockPanel.SetDock(scroll, Dock.Right);
        page.Children.Add(scroll);
        page.Children.Add(main);
        return page;
    }

    private void ShowAuWork()
    {
        if (_auWork is null || _au is null) return;
        var worker = LadderWorker.Instance;
        _auWork.Text = _au.Phase == AuctionSale.Show && AuShot(_au.Lot) is null ? worker.Error ?? (worker.Status.Length > 0 ? worker.Status : "En attente de la préparation…") : "";
    }

    private Border AuCollector(AuctionSale sale, int who, bool show, bool holds, List<AuctionSale.Happening> shown)
    {
        var last = shown.LastOrDefault(h => h.Who == who && h.What != AuctionSale.Hammer);
        var left = !show && (last.What == AuctionSale.Out || (!sale.In[who] && !(_auPlaying && sale.Happened.Skip(shown.Count).Any(h => h.Who == who && h.What != AuctionSale.Hammer))));
        // Sold just now: the purse still shows what it held during the bidding.
        var purse = sale.Purses[who] + (_auPlaying && sale.Phase == AuctionSale.Sold && sale.Results[^1].Buyer == who ? sale.Results[^1].Price : 0);
        var says = show ? sale.Words(who)
            : last.What switch
            {
                AuctionSale.Raise => AuctionTexts.Raises[who],
                AuctionSale.Jump => AuctionTexts.Jumps[who],
                AuctionSale.Out => AuctionTexts.Outs[who],
                _ => left ? AuctionTexts.Outs[who] : "…",
            };

        var head = new DockPanel { LastChildFill = true };
        var face = new AuctionFace(who) { Width = 58, Height = 58, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Top };
        DockPanel.SetDock(face, Dock.Left);
        head.Children.Add(face);
        var words = new StackPanel();
        var (row, name, state) = LabelRow(14);
        name.Text = AuctionTexts.Names[who];
        state.Text = show ? "" : holds ? "mène" : left ? "a lâché" : "";
        words.Children.Add(row);
        var speech = Text("« " + says + " »", 14);
        speech.MinHeight = 38;
        words.Children.Add(speech);
        head.Children.Add(words);

        var box = new StackPanel();
        box.Children.Add(head);
        var (purseRow, purseName, purseCoins) = LabelRow(12.5);
        purseRow.Margin = new Thickness(0, 8, 0, 4);
        purseName.Text = "Sa bourse";
        purseCoins.Text = $"{purse} pièces";
        box.Children.Add(purseRow);
        var bar = new Bar(8, holds ? AccentFill : GaugeOrange);
        bar.Set((double)purse / AuctionSale.StartPurses[who]);
        box.Children.Add(bar.Track);
        var rumour = Text(AuctionTexts.Rumours[who], 12.5, "TextMutedBrush");
        rumour.Margin = new Thickness(0, 8, 0, 0);
        box.Children.Add(rumour);
        var card = Card(box, new Thickness(14));
        card.Margin = new Thickness(0, 0, 0, 10);
        if (holds) { card.BorderBrush = AccentFill; card.BorderThickness = new Thickness(2); card.Padding = new Thickness(13); }
        return card;
    }

    private void AskGoHome()
    {
        if (!Confirm("Rentrer chez toi ?", AuctionTexts.Leaving(_au!.IsSpecial), "Rentrer")) return;
        Play((s, _) => s.Stop());
    }

    // ------------------------------------------------------------------ the hammer fell, the end

    private static Border AuWords(StackPanel words)
    {
        var card = Card(words, new Thickness(22));
        card.Width = 400;
        card.VerticalAlignment = VerticalAlignment.Top;
        card.Margin = new Thickness(20, 0, 0, 0);
        return card;
    }

    private UIElement AuPicture(LadderShot shot) => new Border { Child = new ZoomableImage { Source = Picture(shot.ImagePath) }, ClipToBounds = true };

    private UIElement BuildAuSold()
    {
        var sale = _au!;
        var lot = sale.Lot;
        var (buyer, price) = sale.Results[^1];
        var rank = sale.RankIndex(lot);
        var mine = buyer == AuctionSale.Me;
        var words = new StackPanel();
        words.Children.Add(Text(mine ? "Adjugé, c'est à toi !" : buyer == AuctionSale.Nobody ? "Invendu" : $"Adjugé {AuctionTexts.To[buyer]}", 22, weight: FontWeights.SemiBold));
        var badge = Chip($"Rang {sale.Rank(lot)}", AuRankColours[rank].Bg, AuRankColours[rank].Ink);
        ((TextBlock)badge.Child).FontSize = 16;
        badge.HorizontalAlignment = HorizontalAlignment.Left;
        badge.Margin = new Thickness(0, 8, 0, 8);
        words.Children.Add(badge);
        words.Children.Add(Text(buyer == AuctionSale.Nobody ? lot == sale.LentLot ? "Elle retourne dans les réserves, vexée." : AuctionTexts.Unsold : $"{(mine ? "Tu paies" : "Payé")} {price} pièces.", 15));
        var says = Text(mine ? AuctionTexts.Verdict(rank, price) : buyer == AuctionSale.Nobody ? "" : $"« {AuctionTexts.Takes(buyer, rank)} »", 15);
        says.Margin = new Thickness(0, 6, 0, 0);
        words.Children.Add(says);
        if (mine)
        {
            var name = Text((AuName(lot) is { Length: > 0 } real ? $"Sous le voile : {real}. " : "") + "Elle est dans ta base.", 14, "TextMutedBrush");
            name.Margin = new Thickness(0, 6, 0, 0);
            words.Children.Add(name);
        }
        else if (buyer != AuctionSale.Nobody)
        {
            var left = Text($"Il reste {sale.Purses[buyer]} pièces dans sa bourse.", 14, "TextMutedBrush");
            left.Margin = new Thickness(0, 6, 0, 0);
            words.Children.Add(left);
        }
        if (lot != sale.LentLot && buyer is >= 0 and < AuctionSale.Rivals) words.Children.Add(Text(AuctionTexts.Taken, 14, "TextMutedBrush"));
        var ranks = (FrameworkElement)AuRanks(sale, sale.Results.Count);
        ranks.Margin = new Thickness(0, 16, 0, 16);
        words.Children.Add(ranks);
        var go = Action(lot < sale.Count ? "Lot suivant" : "Voir le bilan", "PrimaryButtonStyle", () => Play((s, _) => s.GoOn()));
        go.Margin = new Thickness(0, 0, 0, 8);
        words.Children.Add(go);
        if (lot < sale.Count)
        {
            var stop = Action("Rentrer chez moi", "SecondaryButtonStyle", AskGoHome);
            stop.Margin = new Thickness(0);
            words.Children.Add(stop);
        }
        return AuPage(mine && AuShot(lot) is { } shot ? AuPicture(shot) : new AuctionVeil(lot, LadderPrompts.Ranks[rank].Letter, buyer == AuctionSale.Nobody ? "INVENDU" : "VENDU"), AuWords(words));
    }

    private UIElement BuildAuOver()
    {
        var sale = _au!;
        var words = new StackPanel();
        var won = Enumerable.Range(1, sale.Results.Count).Where(sale.HasWon).ToList();
        words.Children.Add(Text(sale.Results.Count < sale.Count ? "Tu as quitté la vente" : "La vente est finie", 22, weight: FontWeights.SemiBold));
        var sum = Text(won.Count == 0 ? "Tu repars les mains vides, mais la bourse pleine." : $"{won.Count} {(won.Count == 1 ? "image gagnée" : "images gagnées")} pour {sale.Spent} pièces.", 14, "TextMutedBrush");
        sum.Margin = new Thickness(0, 6, 0, 12);
        words.Children.Add(sum);
        for (var lot = 1; lot <= sale.Results.Count; lot++)
        {
            var (buyer, price) = sale.Results[lot - 1];
            var row = new DockPanel { Margin = new Thickness(0, 4, 0, 4), LastChildFill = true };
            var rank = sale.RankIndex(lot);
            var chip = Chip(sale.Rank(lot), AuRankColours[rank].Bg, AuRankColours[rank].Ink);
            chip.VerticalAlignment = VerticalAlignment.Top;
            DockPanel.SetDock(chip, Dock.Left);
            row.Children.Add(chip);
            var line = new StackPanel();
            line.Children.Add(Text(AuTitle(lot), 14, weight: buyer == AuctionSale.Me ? FontWeights.SemiBold : FontWeights.Normal));
            line.Children.Add(Text(buyer == AuctionSale.Nobody ? "invendu" : $"{AuWho(buyer)}, {price} pièces", 12.5, "TextMutedBrush"));
            row.Children.Add(line);
            words.Children.Add(row);
        }
        var again = Action("Nouvelle vente", "PrimaryButtonStyle", () => { if (_auGame!.Subject.Length > 0) StartAuction(_auGame.Subject); else { _auSetup = true; ShowTab(); } });
        if (_auGame!.Subject.Length > 0) again.ToolTip = "Le même sujet, avec une autre variante et de nouvelles images.";
        again.Margin = new Thickness(0, 16, 0, 8);
        words.Children.Add(again);
        var change = Action("Changer de sujet", "SecondaryButtonStyle", () => { _auSetup = true; ShowTab(); });
        change.Margin = new Thickness(0);
        words.Children.Add(change);
        // The best picture won, if it is still there.
        var best = won.Where(l => AuShot(l) is not null).OrderByDescending(sale.RankIndex).FirstOrDefault();
        return best == 0 ? CqCard(words, 480) : AuPage(AuPicture(AuShot(best)!), AuWords(words));
    }

    // ------------------------------------------------------------------ the shop

    private UIElement BuildAuShop()
    {
        var panel = new StackPanel();
        panel.Children.Add(Text("Revendre mes images", 20, weight: FontWeights.SemiBold));
        var pictures = _repo.Collection().OrderByDescending(p => "DCBAS".IndexOf(p.Rank, StringComparison.Ordinal)).ToList();
        var intro = Text(pictures.Count == 0 ? "Ta collection est vide : les images gagnées dans tous les jeux arrivent ici."
            : "Toute ta collection, tous jeux confondus. Clique sur une image pour la voir en grand et la vendre. Une image vendue est effacée pour de bon.", 13, "TextMutedBrush");
        intro.Margin = new Thickness(0, 6, 0, 16);
        panel.Children.Add(intro);
        var wrap = new WrapPanel();
        foreach (var p in pictures)
        {
            var rank = "DCBAS".IndexOf(p.Rank, StringComparison.Ordinal);
            var bitmap = Picture(p.Shot.ImagePath, 320);
            var tile = new StackPanel { Width = 160 };
            tile.Children.Add(new Border { Width = 160, Height = 160, CornerRadius = new CornerRadius(8), Background = bitmap is null ? Brushes.Gray : new ImageBrush(bitmap) { Stretch = Stretch.UniformToFill } });
            var line = new DockPanel { Margin = new Thickness(0, 4, 0, 0), LastChildFill = true };
            var chip = Chip(p.Rank, AuRankColours[rank].Bg, AuRankColours[rank].Ink);
            DockPanel.SetDock(chip, Dock.Left);
            line.Children.Add(chip);
            var price = Text($"{AuctionResale.Price(p.Rank)} pièces", 13);
            price.VerticalAlignment = VerticalAlignment.Center;
            line.Children.Add(price);
            tile.Children.Add(line);
            var button = Flat(tile, 8, new Thickness(4));
            button.Background = Brushes.Transparent;
            button.Margin = new Thickness(0, 0, 8, 8);
            button.Focusable = true;
            var shot = p.Shot;
            button.Click += (_, _) => { _auSelling = shot; ShowTab(); };
            wrap.Children.Add(button);
        }
        panel.Children.Add(wrap);
        return new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    /// <summary>Sells a picture to the shop once the player agreed, from the shop or from the base. False when nothing was sold.</summary>
    private bool AskSell(string path, string rank)
    {
        if (!MaySell(path)) return false;
        var trapped = BaseLedger.Find(_repo)?.Base.Traps.Contains(path) == true;
        if (!Confirm("Vendre cette image ?", $"Tu reçois {AuctionResale.Price(rank)} pièces, et l'image est effacée pour de bon.{(trapped ? " Son piège est perdu avec elle." : "")} Ce ne pourra pas être annulé.", "Vendre")) return false;
        try { _repo.SellPicture(path); }
        catch (Exception ex) { Confirm("Vente impossible", ex.Message, "OK"); return false; }
        Forget([path]);
        SyncService.Instance.RunSoon();
        return true;
    }

    // A picture sold is deleted: the run under way may still need it.
    private bool MaySell(string path)
    {
        if (_repo.Collection().FirstOrDefault(p => p.Shot.ImagePath == path) is not { } mine || Kept(mine.Game, mine.Shot) is null) return true;
        Confirm("Cette image doit rester", "La run en cours en a encore besoin : tu pourras la vendre quand la run sera montée plus haut ou finie.", "OK");
        return false;
    }

    private UIElement BuildAuSelling(CollectedPicture mine)
    {
        var rank = "DCBAS".IndexOf(mine.Rank, StringComparison.Ordinal);
        var coins = AuctionResale.Price(mine.Rank);
        var words = new StackPanel();
        words.Children.Add(Text(_repo.Stages(mine.Game.Id, mine.Shot.Round).FirstOrDefault(s => s.Position == mine.Shot.Stage)?.Name is { Length: > 0 } name ? name : "Une image de ta collection", 20, weight: FontWeights.SemiBold));
        var badge = Chip($"Rang {mine.Rank}", AuRankColours[rank].Bg, AuRankColours[rank].Ink);
        badge.HorizontalAlignment = HorizontalAlignment.Left;
        badge.Margin = new Thickness(0, 8, 0, 8);
        words.Children.Add(badge);
        words.Children.Add(Text($"La boutique t'en donne {coins} pièces, sans discuter.", 14));
        var sell = Action($"Vendre pour {coins} pièces", "PrimaryButtonStyle", () =>
        {
            if (!AskSell(mine.Shot.ImagePath, mine.Rank)) return;
            _auSelling = null;
            ShowTab();
        });
        sell.Margin = new Thickness(0, 16, 0, 8);
        words.Children.Add(sell);
        var back = Action("Garder", "SecondaryButtonStyle", () => { _auSelling = null; ShowTab(); });
        back.Margin = new Thickness(0);
        words.Children.Add(back);
        return AuPage(AuPicture(mine.Shot), AuWords(words));
    }

    // ------------------------------------------------------------------ its pictures, among those of the base

    // A lot not played yet must not tell its rank.
    private static string AuctionLabel(AuctionSale sale, int stage)
    {
        var lot = Array.IndexOf(sale.Stages(), stage) + 1;
        return lot <= sale.Results.Count ? $"Lot {lot}, rang {sale.Rank(lot)}" : $"Lot {lot}";
    }

    private static string AuctionWhy(AuctionSale sale, int stage)
    {
        var lot = Array.IndexOf(sale.Stages(), stage) + 1;
        if (lot > sale.Results.Count) return sale.IsOver ? "pas vendu" : "encore voilé";
        var buyer = sale.Results[lot - 1].Buyer;
        return buyer == AuctionSale.Nobody ? "invendu" : "chez " + (buyer == AuctionSale.Baroness ? "la Baronne" : buyer == AuctionSale.Colonel ? "le Colonel" : "Grippesou");
    }

    private static GalleryRun? AuctionGallery(LadderGame game, AuctionSale sale, List<LadderShot> shots, List<LadderStage> stages, HashSet<string> found)
    {
        if (sale.IsSpecial || (shots.Count == 0 && sale.IsOver)) return null; // a special sale's pictures are at their place in their conquests
        var won = Enumerable.Range(1, AuctionSale.Lots).Count(sale.HasWon);
        return new GalleryRun(game, 0, $"Enchères{(sale.IsOver ? "" : " (en cours)")} · {LadderCriteria.Split(game.Subject).Subject} · {won}/{AuctionSale.Lots} lots",
            Enumerable.Range(1, AuctionSale.Lots).Select(l => (Stage: sale.Stage(l), Shot: shots.FirstOrDefault(s => s.Stage == sale.Stage(l)), Won: sale.HasWon(l)))
                .Select(t => (t.Stage, t.Shot, t.Won || (t.Shot is not null && found.Contains(t.Shot.ImagePath)))).ToList(), shots, stages, Auction: sale);
    }

    // ------------------------------------------------------------------ hooks for the headless capture

    /// <summary>Shows the auction tab (or its shop), the stored sale read again.</summary>
    internal void ShowAuctionForCheck(bool shop = false, LadderShot? selling = null)
    {
        (_auction, _conquest, _base, _auShop, _auSelling, _au) = (true, false, false, shop, selling, null);
        ShowTab();
    }

    /// <summary>A choice as a click makes it, its answers shown to the end but not cleared.</summary>
    internal void PlayAuctionForCheck(Action<AuctionSale, int> choice)
    {
        Play(choice);
        EndPlay();
        ShowTab();
    }
}

/// <summary>A lot on its easel under a cloth, with its number; once sold to someone else, its rank and a stamp.</summary>
internal sealed class AuctionVeil(int lot, string? rank, string stamp) : FrameworkElement
{
    private static SolidColorBrush B(uint rgb) { var b = new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb)); b.Freeze(); return b; }
    private static readonly Brush Wall = B(0x4A433D), Wood = B(0x8A5A2C), Gold = B(0xD9A441), GoldDark = B(0xA87420), Cloth = B(0x8E2F3A), Fold = B(0x742530), Light = B(0xA63E4A), Label = B(0xFFF7EA), LabelInk = B(0x2B2118);

    protected override void OnRender(DrawingContext dc)
    {
        if (ActualWidth < 60 || ActualHeight < 60) return;
        dc.PushClip(new RectangleGeometry(new Rect(0, 0, ActualWidth, ActualHeight), 12, 12));
        dc.DrawRectangle(Wall, null, new Rect(0, 0, ActualWidth, ActualHeight));
        var u = Math.Min(ActualWidth, ActualHeight) / 100; // the drawing's unit, centred
        dc.PushTransform(new TranslateTransform(ActualWidth / 2 - 50 * u, ActualHeight / 2 - 50 * u));
        dc.PushTransform(new ScaleTransform(u, u));
        var leg = new Pen(Wood, 3) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        dc.DrawLine(leg, new Point(50, 4), new Point(20, 98));
        dc.DrawLine(leg, new Point(50, 4), new Point(80, 98));
        dc.DrawRectangle(Wood, null, new Rect(17, 84, 66, 3.5));
        dc.DrawRectangle(GoldDark, null, new Rect(18, 14, 64, 70));
        dc.DrawRectangle(Gold, null, new Rect(20, 16, 60, 66));
        // The cloth: over the top, down in folds, one corner of the frame showing.
        dc.DrawGeometry(Cloth, null, Geometry.Parse("M15,12 Q50,7 85,12 L87,80 Q80,85 74,79 Q67,87 60,80 Q52,88 45,80 Q38,87 31,79 Q26,83 23,72 L14,66 Z"));
        foreach (var (x, y) in new[] { (30, 76), (45, 78), (60, 78), (74, 77) })
            dc.DrawGeometry(Fold, null, Geometry.Parse(FormattableString.Invariant($"M{x},{y} Q{x - 3},45 {x + 1},13 Q{x + 3},45 {x},{y} Z")));
        foreach (var x in new[] { 22, 38, 53, 68, 81 })
            dc.DrawGeometry(Light, null, Geometry.Parse(FormattableString.Invariant($"M{x},66 Q{x - 1},40 {x},14 Q{x + 2},40 {x},66 Z")));
        dc.DrawRoundedRectangle(Label, null, new Rect(33, 34, 34, 24), 2, 2);
        Center(dc, rank is null ? $"Lot {lot}" : $"Rang {rank}", 50, stamp.Length > 0 ? 36 : 40, 8, LabelInk);
        if (stamp.Length > 0) Center(dc, stamp, 50, 47.5, 5.5, Cloth);
        dc.Pop();
        dc.Pop();
        dc.Pop();
    }

    private void Center(DrawingContext dc, string text, double x, double y, double size, Brush ink)
    {
        var t = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI Semibold"), size, ink, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        dc.DrawText(t, new Point(x - t.Width / 2, y));
    }
}

/// <summary>A collector's portrait, from the plain shapes of AuctionFaces.</summary>
internal sealed class AuctionFace(int who) : FrameworkElement
{
    private static readonly Brush Back = new SolidColorBrush(Color.FromRgb(0xF4, 0xEC, 0xE3));

    protected override void OnRender(DrawingContext dc)
    {
        var u = Math.Min(ActualWidth, ActualHeight) / 100;
        dc.PushClip(new RectangleGeometry(new Rect(0, 0, 100 * u, 100 * u), 14 * u, 14 * u));
        dc.PushTransform(new ScaleTransform(u, u));
        dc.DrawRectangle(Back, null, new Rect(0, 0, 100, 100));
        foreach (var s in AuctionFaces.All[who])
        {
            var fill = new SolidColorBrush(Color.FromRgb((byte)(s.Rgb >> 16), (byte)(s.Rgb >> 8), (byte)s.Rgb));
            if (s.Box) dc.DrawRectangle(fill, null, new Rect(s.X, s.Y, s.W, s.H));
            else dc.DrawEllipse(fill, null, new Point(s.X, s.Y), s.W, s.H);
        }
        dc.Pop();
        dc.Pop();
    }
}
