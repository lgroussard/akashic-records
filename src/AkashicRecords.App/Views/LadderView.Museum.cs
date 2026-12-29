using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using AkashicRecords.App.Sync;
using AkashicRecords.Domain;
using AkashicRecords.Infrastructure.Persistence;

namespace AkashicRecords.App.Views;

// The museum part of « Base » (docs/base/RULES.md): what comes in and goes out, the order, the rooms, the staff, the relics.
// The rules are HomeBase.Museum.cs; the phone's MuseumScreen.kt says the same.
public sealed partial class LadderView
{
    private static readonly (string Name, string Does)[] MuStaff =
    {
        ("Gardien", $"−{HomeBase.GuardForce} % de risque à chaque attaque"), ("Guide", "+30 % de visiteurs"),
        ("Enquêteur", $"retrouve une image volée toutes les {HomeBase.HuntGames} parties finies"), ("Faussaire", "une fois sur deux, les voleurs partent avec une copie"),
    };
    private static readonly string[] MuRelics =
    {
        "Le cadre doré : une place de plus dans le hall", "Le cadenas ancien : deux places de plus au coffre", "La lanterne : +20 % de visiteurs",
        "Le lion de pierre : −10 % de risque à chaque attaque", "La plaque d'honneur : une étoile de plus",
    };

    private static string MuPlace(int place) => place switch { HomeBase.Hall => "Hall", HomeBase.InSafe => "Au coffre", HomeBase.Reserve => "En réserve", _ => $"Salle {place}" };

    private static string? MuInterest(HomeBase home, string path) => home.Freshness(path) is < 100 and var f ? $"intérêt {f} %" : null;

    private static string MuNews(HomeBase.Event e)
    {
        switch (e.What)
        {
            case HomeBase.Held: return "Une attaque a échoué : rien n'a bougé.";
            case HomeBase.Lost: return $"Des voleurs ont emporté une image de rang {e.Rank}.";
            case HomeBase.Visited:
                var p = e.Path.Split('/');
                return p.Length < 3 ? "" : $"{(p[0] == "1" ? "Une partie finie" : p[0] + " parties finies")} : {p[1]} pièces de visiteurs, {p[2]} de frais.";
            case HomeBase.Left: return "Plus de quoi payer les salaires : toute l'équipe est partie.";
            case HomeBase.Expired: return "Une commande est partie sans réponse.";
            case HomeBase.Relic: return $"Trésor des 15 étages : {MuRelics[Math.Clamp(int.TryParse(e.Path, out var n) ? n : 0, 0, MuRelics.Length - 1)]}.";
            case HomeBase.Climbed: return $"L'expédition aux étages a rapporté {e.Path} pièces.";
            case HomeBase.SaleMissed: return $"Une vente spéciale est passée sans toi : {(e.Path == "1" ? "une image y était" : e.Path + " images y étaient")}, et les collectionneurs se sont servis.";
            case HomeBase.Embodied: return $"{e.Path} a quitté son cadre et vit maintenant chez toi.";
            case HomeBase.Copied: return $"Des voleurs ont emporté une copie : ton image de rang {e.Rank} est toujours là.";
            default: return $"Une image de rang {e.Rank} est revenue chez toi.";
        }
    }

    private static TextBlock MuLine(string text, double top = 6)
    {
        var t = Text(text, 13.5);
        t.Margin = new Thickness(0, top, 0, 0);
        return t;
    }

    private Border MuSummary(HomeBase home, List<CollectedPicture> collection)
    {
        var words = new StackPanel();
        var stars = home.Stars <= 5 ? new string('★', home.Stars) + new string('☆', 5 - home.Stars) : $"★ {home.Stars}";
        words.Children.Add(Text($"Ton musée  {stars}", 18, weight: FontWeights.SemiBold));
        var (visits, wages) = (home.Visits(collection), home.WagesTotal);
        words.Children.Add(MuLine($"À chaque partie finie : +{visits} pièces de visiteurs, −{wages} de frais, soit {visits - wages:+0;−0;0}."));
        words.Children.Add(BsNote($"Réputation {home.Reputation}, prochaine étoile à {home.NextStar}. Chaque étoile amène 5 % de visiteurs en plus et des commandes mieux payées."));
        return Card(words, new Thickness(16));
    }

    private static string MuAsk(HomeBase.Order o, HomeBase home) => o.Kind switch
    {
        HomeBase.Buys => $"Un collectionneur achète {o.Count} images de rang {o.Rank}, {o.Coins} pièces chacune (la boutique en donne {AuctionResale.Price(o.Rank)}). Déjà vendues : {home.Delivered}.",
        HomeBase.Sees => $"Un visiteur de marque veut voir {o.Count} images de rang {o.Rank}{(o.Rank == "S" ? "" : " ou mieux")} exposées. Récompense : {o.Coins} pièces.",
        HomeBase.WantsRank => $"Un critique veut une salle de cinq images du même rang. Récompense : {o.Coins} pièces.",
        _ => $"Un critique veut une salle avec une série complète, de D à S. Récompense : {o.Coins} pièces.",
    };

    private Border? MuOrder(HomeBase home, List<CollectedPicture> collection)
    {
        if (home.Asked is not { } order) return null;
        var words = new StackPanel();
        words.Children.Add(Text("Commande", 16, weight: FontWeights.SemiBold));
        words.Children.Add(MuLine(MuAsk(order, home)));
        words.Children.Add(BsNote((order.Kind == HomeBase.Buys ? "Pour vendre, ouvre une image de ce rang. " : "") + $"Elle attend encore {home.OrderLeft} {(home.OrderLeft > 1 ? "parties finies" : "partie finie")}."));
        var buttons = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        if (order.Kind != HomeBase.Buys)
        {
            var take = Action($"Recevoir {order.Coins} pièces", "PrimaryButtonStyle", () => BsChange((b, _) => b.TakeReward(collection)));
            take.Margin = new Thickness(0, 0, 8, 0);
            take.IsEnabled = home.OrderReady(collection);
            if (!take.IsEnabled) { take.ToolTip = "Ce qui est exposé ne répond pas encore à la commande."; ToolTipService.SetShowOnDisabled(take, true); }
            buttons.Children.Add(take);
        }
        buttons.Children.Add(Action("Refuser", "SecondaryButtonStyle", () => BsChange((b, _) => b.Refuse())));
        words.Children.Add(buttons);
        var card = Card(words, new Thickness(16));
        card.Margin = new Thickness(0, 12, 0, 0);
        return card;
    }

    private UIElement MuFill(int room, List<CollectedPicture> collection)
    {
        var fill = Action("Remplir au mieux", "SecondaryButtonStyle", () => BsChange((b, _) => b.Fill(room, collection)));
        fill.Margin = new Thickness(0, 0, 8, 0);
        fill.HorizontalAlignment = HorizontalAlignment.Left;
        fill.ToolTip = "Choisit parmi la réserve et ce qui est déjà ici. Le coffre et les autres salles ne bougent pas.";
        return fill;
    }

    private int _muRoom; // the room visited, 0 the hall

    /// <summary>The museum: what comes in, the order, the rooms one at a time, the staff, the relics.</summary>
    private void MuPage(HomeBase home, List<CollectedPicture> collection, HomeBase.Shown shown, int unread, Action<string, string> head, Panel panel)
    {
        panel.Children.Add(MuSummary(home, collection));
        if (home.Announced && home.Risk > 0)
        {
            var alarm = BsNote($"Prochaine attaque {When(home.NextAttack, true)} : {home.Risk} % de risque. Tes défenses sont dans « Maison ».");
            alarm.FontWeight = FontWeights.SemiBold;
            panel.Children.Add(alarm);
        }
        if (MuOrder(home, collection) is { } order) panel.Children.Add(order);
        if (home.Events.Count > 0) panel.Children.Add(BsNews(home, unread));

        _muRoom = Math.Clamp(_muRoom, 0, home.Rooms.Count);
        head($"Les salles · {home.Rooms.Count}", "Choisis une salle pour y entrer. Une image exposée longtemps lasse les visiteurs : elle se repose en réserve ou au coffre. Les voleurs visent d'abord ce qui est exposé.");
        var doors = new WrapPanel();
        for (var i = 0; i <= home.Rooms.Count; i++)
        {
            var room = i;
            var door = new ToggleButton { Content = room == 0 ? "Hall" : PpTheme(home, room), IsChecked = room == _muRoom, Margin = new Thickness(0, 0, 6, 6) };
            door.SetResourceReference(StyleProperty, "NavButtonStyle");
            door.Click += (_, _) => { _muRoom = room; ShowTab(); };
            doors.Children.Add(door);
        }
        panel.Children.Add(doors);
        MuRoom(home, collection, shown, head, panel);
        if (home.Rooms.Count > 1)
        {
            var all = Action("Remplir toutes les salles au mieux", "SecondaryButtonStyle", () => BsChange((b, _) => b.FillAll(collection)));
            all.Margin = new Thickness(0, 14, 0, 0);
            all.HorizontalAlignment = HorizontalAlignment.Left;
            all.ToolTip = "Redistribue la réserve et ce qui est en salle. Le hall et le coffre ne bougent pas.";
            panel.Children.Add(all);
        }
        if (home.RoomPrice > 0)
        {
            head("Une salle de plus", $"Cinq places, et dix de plus en réserve. Trois images d'une même partie, cinq du même rang ou une série complète de D à S y attirent bien plus de monde. Loyer : {HomeBase.Rent} par partie finie.");
            panel.Children.Add(BsBuy($"Ouvrir la salle {home.Rooms.Count + 1} : {home.RoomPrice}", home.RoomPrice, (b, c) => b.BuyRoom(c)));
        }
        else head("Une salle de plus", "La maison doit d'abord grandir : chaque niveau permet trois salles de plus.");
        head("L'équipe", "Un salaire à chaque partie finie. S'il n'y a plus de quoi payer, tout le monde part.");
        panel.Children.Add(MuTeam(home));
        head($"Trésors des étages · {home.Relics}/{HomeBase.RelicsMax}", "Les 15 étages sont les expéditions du musée : chaque boss vaincu rapporte de 15 à 85 pièces, et chaque montée jusqu'au 15e étage un trésor introuvable ailleurs.");
        panel.Children.Add(MuTreasures(home));
    }

    private void MuRoom(HomeBase home, List<CollectedPicture> collection, HomeBase.Shown shown, Action<string, string> head, Panel panel)
    {
        var room = _muRoom;
        var there = home.Pictures(room, collection);
        if (room == HomeBase.Hall)
        {
            head($"Le hall · {there.Count}/{home.HallPlaces}", $"Chaque image du hall donne un bonus, plus grand avec son rang. Attrait {home.RoomAppeal(room, collection)}.");
            panel.Children.Add(BsTiles(there, home.HallPlaces, home, p => BsBonus(p.Shot.ImagePath, p.Rank) + (MuInterest(home, p.Shot.ImagePath) is { } tired ? " · " + tired : "")));
            panel.Children.Add(MuFill(room, collection));
            return;
        }
        var set = there.Count == 0 ? "Salle vide." : HomeBase.Gathers(there) switch
        {
            HomeBase.Series => "Série complète : attrait × 2,5.", HomeBase.SameRank => "Cinq images du même rang : attrait × 2.",
            HomeBase.SameGame => "Images d'une même partie : attrait × 1,5.", _ => "Rien ne va ensemble : attrait simple.",
        };
        var level = home.Levels[room - 1];
        head($"{PpTheme(home, room)} · {there.Count}/{HomeBase.RoomPlaces}", $"{set} Attrait {home.RoomAppeal(room, collection)}{(level > 0 ? $", agrandie {level} fois" : "")}, loyer {HomeBase.Rent + HomeBase.LevelRent * level}.");
        foreach (var who in home.In(room)) panel.Children.Add(PpHere(home, who, room, shown));
        panel.Children.Add(BsTiles(there, HomeBase.RoomPlaces, home, p => MuInterest(home, p.Shot.ImagePath)));
        var buttons = new WrapPanel();
        buttons.Children.Add(MuFill(room, collection));
        buttons.Children.Add(BsBuy($"Agrandir (+10 % d'attrait) : {home.LevelPrice(room)}", home.LevelPrice(room), (b, c) => b.Enlarge(room, c)));
        var theme = Action(home.Themes[room - 1].Length == 0 ? "Choisir un thème…" : "Changer le thème…", "SecondaryButtonStyle", () => PpThemeOf(home, room));
        theme.Margin = new Thickness(0);
        theme.IsEnabled = home.People.All(p => p.Looks.All(l => l.Room != room));
        if (!theme.IsEnabled) { theme.ToolTip = "Quelqu'un vit dans cette salle : son thème ne change plus."; ToolTipService.SetShowOnDisabled(theme, true); }
        buttons.Children.Add(theme);
        panel.Children.Add(buttons);
    }

    /// <summary>The house: what its level opens.</summary>
    private void MuHouse(HomeBase home, Action<string, string> head, Panel panel)
    {
        head($"La maison · niveau {home.House}", $"Chaque niveau ouvre une chambre, trois salles de plus au musée, trois places de plus à acheter au coffre et quatre niveaux de murs. Aujourd'hui : {home.Bedrooms} {(home.Bedrooms > 1 ? "chambres" : "chambre")}, "
            + $"{home.RoomsAllowed} salles, {home.SafeAllowed} places au coffre et {home.WallsAllowed} niveaux de murs au plus.");
        if (home.HousePrice > 0) panel.Children.Add(BsBuy($"Agrandir la maison : {home.HousePrice}", home.HousePrice, (b, c) => b.BuyHouse(c)));
        else panel.Children.Add(BsNote("La maison ne dépasse pas le musée : ouvre d'abord une salle de plus."));
    }

    private UIElement MuTeam(HomeBase home)
    {
        var words = new StackPanel();
        for (var i = 0; i < MuStaff.Length; i++)
        {
            var who = i;
            var line = new DockPanel { Margin = new Thickness(0, i == 0 ? 0 : 10, 0, 0), LastChildFill = true };
            var here = home.Staff.Contains(who);
            var button = here ? Action("Renvoyer", "SecondaryButtonStyle", () => BsChange((b, _) => b.Dismiss(who)))
                : (Button)BsBuy($"Engager : {HomeBase.HirePrice(who)}", HomeBase.HirePrice(who), (b, c) => b.Hire(who, c));
            button.Margin = new Thickness(12, 0, 0, 0);
            DockPanel.SetDock(button, Dock.Right);
            line.Children.Add(button);
            var about = Text($"{MuStaff[who].Name}{(here ? " (dans l'équipe)" : "")} : {MuStaff[who].Does}. Salaire {HomeBase.Wages[who]}.", 13.5, weight: here ? FontWeights.SemiBold : FontWeights.Normal);
            about.VerticalAlignment = VerticalAlignment.Center;
            line.Children.Add(about);
            words.Children.Add(line);
        }
        return Card(words, new Thickness(16));
    }

    private static UIElement MuTreasures(HomeBase home)
    {
        var words = new StackPanel();
        for (var i = 0; i < MuRelics.Length; i++)
            words.Children.Add(i < home.Relics ? MuLine("✓ " + MuRelics[i], i == 0 ? 0 : 6) : Muted("À trouver : " + MuRelics[i], i == 0 ? 0 : 6));
        return Card(words, new Thickness(16));

        static TextBlock Muted(string text, double top)
        {
            var t = Text(text, 13.5, "TextMutedBrush");
            t.Margin = new Thickness(0, top, 0, 0);
            return t;
        }
    }

    private void MuGive(string path, string rank, int coins, List<CollectedPicture> collection)
    {
        if (!MaySell(path)) return;
        if (!Confirm("Vendre au collectionneur ?", $"Tu reçois {coins} pièces, et l'image est effacée pour de bon. Ce ne pourra pas être annulé.", "Vendre")) return;
        if (BaseLedger.Change(_repo, (b, _) => b.CanGive(rank) && b.Give(path, collection)))
        {
            BsLeave(path);
            if (collection.FirstOrDefault(p => p.Shot.ImagePath == path) is { } sold) { Delete([sold.Shot]); return; }
        }
        SyncService.Instance.RunSoon();
        ShowTab();
    }
}
