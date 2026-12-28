using System.Windows;
using System.Windows.Controls;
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
        var stars = new string('★', home.Stars) + new string('☆', HomeBase.StarsMax - home.Stars);
        words.Children.Add(Text($"Ton musée  {stars}", 18, weight: FontWeights.SemiBold));
        var (visits, wages) = (home.Visits(collection), home.WagesTotal);
        words.Children.Add(MuLine($"À chaque partie finie : +{visits} pièces de visiteurs, −{wages} de frais, soit {visits - wages:+0;−0;0}."));
        var next = home.NextStar > 0 ? $"Réputation {home.Reputation}, prochaine étoile à {home.NextStar}. " : $"Réputation {home.Reputation}. ";
        words.Children.Add(BsNote(next + "Chaque étoile amène 5 % de visiteurs en plus, mais aussi des voleurs plus forts."));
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

    private void MuRooms(HomeBase home, List<CollectedPicture> collection, Action<string, string> head, Panel panel)
    {
        for (var i = 1; i <= home.Rooms.Count; i++)
        {
            var room = i;
            var there = home.Pictures(room, collection);
            var set = there.Count == 0 ? "Salle vide." : HomeBase.Gathers(there) switch
            {
                HomeBase.Series => "Série complète : attrait × 2,5.", HomeBase.SameRank => "Cinq images du même rang : attrait × 2.",
                HomeBase.SameGame => "Images d'une même partie : attrait × 1,5.", _ => "Rien ne va ensemble : attrait simple.",
            };
            var level = home.Levels[room - 1];
            head($"Salle {room} · {there.Count}/{HomeBase.RoomPlaces}", $"{set} Attrait {home.RoomAppeal(room, collection)}{(level > 0 ? $", agrandie {level} fois" : "")}, loyer {HomeBase.Rent * (1 + level)}.");
            panel.Children.Add(BsTiles(there, HomeBase.RoomPlaces, home, p => MuInterest(home, p.Shot.ImagePath)));
            var buttons = new WrapPanel();
            buttons.Children.Add(MuFill(room, collection));
            if (home.LevelPrice(room) is > 0 and var price) buttons.Children.Add(BsBuy($"Agrandir (+20 % d'attrait) : {price}", price, (b, c) => b.Enlarge(room, c)));
            panel.Children.Add(buttons);
        }
        if (home.RoomPrice == 0) return;
        head("Une salle de plus", $"Cinq places. Trois images d'une même partie, cinq du même rang ou une série complète de D à S y attirent bien plus de monde. Loyer : {HomeBase.Rent} par partie finie.");
        panel.Children.Add(BsBuy($"Ouvrir la salle {home.Rooms.Count + 1} : {home.RoomPrice}", home.RoomPrice, (b, c) => b.BuyRoom(c)));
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
        if (!Confirm("Vendre au collectionneur ?", $"Elle sort de ta collection, contre {coins} pièces. Son fichier n'est pas effacé, mais tu ne pourras pas annuler la vente.", "Vendre")) return;
        if (BaseLedger.Change(_repo, (b, _) => b.CanGive(rank) && b.Give(path, collection))) BsLeave(path);
        SyncService.Instance.RunSoon();
        ShowTab();
    }
}
