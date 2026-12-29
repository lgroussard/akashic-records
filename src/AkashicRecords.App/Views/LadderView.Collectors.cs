using System.Windows;
using System.Windows.Controls;
using AkashicRecords.App.Sync;
using AkashicRecords.Domain;
using AkashicRecords.Infrastructure.Persistence;

namespace AkashicRecords.App.Views;

// « Chez les collectionneurs » (docs/encheres/RULES.md): the pictures they took home from the sales. Each is bought back for a
// ransom, or stolen from its house: the break-in is the chess's (Heist), its state Raid.
public sealed partial class LadderView
{
    internal void ShowHeldForCheck()
    {
        ShowAuctionForCheck();
        _auHeldShown = true;
        ShowTab();
    }

    internal void ShowPlanForCheck(bool shown)
    {
        ShowAuctionForCheck();
        _auPlanShown = shown;
        ShowTab();
    }

    // « Planning »: the special sales to come, their day and their hours.
    private UIElement BuildPlan()
    {
        var panel = new StackPanel();
        panel.Children.Add(Text("Planning des ventes spéciales", 20, weight: FontWeights.SemiBold));
        var intro = Text(_auPlan.Count == 0 ? AuctionTexts.NoPlan : AuctionTexts.Plan, 13, "TextMutedBrush");
        intro.Margin = new Thickness(0, 6, 0, 16);
        panel.Children.Add(intro);
        foreach (var slot in _auPlan)
        {
            var (from, to) = (DateTimeOffset.FromUnixTimeSeconds(slot.Opens).LocalDateTime, DateTimeOffset.FromUnixTimeSeconds(slot.Closes).LocalDateTime);
            var open = from <= DateTime.Now;
            var line = new DockPanel { LastChildFill = true };
            if (open && AuSpecialOpen)
            {
                var go = Action("Aller à la vente spéciale", "PrimaryButtonStyle", StartSpecial);
                go.Margin = new Thickness(16, 0, 0, 0);
                DockPanel.SetDock(go, Dock.Right);
                line.Children.Add(go);
            }
            var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            words.Children.Add(Text(open ? $"Ouverte maintenant, jusqu'à {When(slot.Closes, false).Replace("aujourd'hui à ", "")}" : PlanDay(from), 16, weight: FontWeights.SemiBold));
            words.Children.Add(Text((open ? "" : AuctionTexts.Slot(from.Hour, from.Minute, to.Hour, to.Minute, to.Date > from.Date) + " · ") + (slot.Lots == 1 ? "1 œuvre" : $"{slot.Lots} œuvres"), 14));
            line.Children.Add(words);
            var card = Card(line, new Thickness(16, 12, 16, 12));
            card.Width = 640;
            card.HorizontalAlignment = HorizontalAlignment.Left;
            card.Margin = new Thickness(0, 0, 0, 10);
            panel.Children.Add(card);
        }
        return new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    // « Demain, mardi 30 décembre ».
    private static string PlanDay(DateTime at)
    {
        var day = at.ToString("dddd d MMMM", System.Globalization.CultureInfo.GetCultureInfo("fr-FR"));
        return (at.Date - DateTime.Now.Date).Days switch { <= 0 => "Aujourd'hui, " + day, 1 => "Demain, " + day, _ => char.ToUpper(day[0]) + day[1..] };
    }

    private const int HeldFirst = 6; // the best ones of each, until all are asked for

    private UIElement BuildHeld()
    {
        var panel = new StackPanel();
        panel.Children.Add(Text("Chez les collectionneurs", 20, weight: FontWeights.SemiBold));
        var intro = Text(_auHeld.Count == 0 ? "Plus aucune de tes images n'est chez eux." :
            "Ces images leur sont revenues aux enchères. Paie la rançon pour en récupérer une à coup sûr, ou achète des outils et va te servir : si un garde te voit, tu repars sans rien.", 13, "TextMutedBrush");
        intro.Margin = new Thickness(0, 6, 0, 16);
        panel.Children.Add(intro);
        var coins = _repo.Coins();
        for (var who = 0; who < AuctionSale.Rivals; who++)
        {
            var theirs = _auHeld.Where(h => h.Who == who).OrderByDescending(h => HomeBase.RankIndex(h.Rank)).ThenBy(h => h.Path, StringComparer.Ordinal).ToList();
            if (theirs.Count == 0) continue;
            var box = new StackPanel();
            var head = new DockPanel { LastChildFill = true };
            var face = new AuctionFace(who) { Width = 46, Height = 46, Margin = new Thickness(0, 0, 12, 0) };
            DockPanel.SetDock(face, Dock.Left);
            head.Children.Add(face);
            var level = Raid.Level(Raid.Loot(_auHeld, who));
            var (thief, tools) = (who, Raid.Price(level));
            var enter = Action($"Aller les voler : {tools} pièces d'outils", "PrimaryButtonStyle", () => { _repo.StartRaid(thief); SyncService.Instance.RunSoon(); ShowTab(); });
            enter.Margin = new Thickness(16, 0, 0, 0);
            Affordable(enter, coins >= tools);
            DockPanel.SetDock(enter, Dock.Right);
            head.Children.Add(enter);
            var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            words.Children.Add(Text(AuctionTexts.Names[who], 15, weight: FontWeights.SemiBold));
            words.Children.Add(Text($"Maison de niveau {level}" + (theirs.Count > Raid.Most ? $", les {Raid.Most} plus belles y sont exposées" : ""), 13, "TextMutedBrush"));
            head.Children.Add(words);
            box.Children.Add(head);
            foreach (var one in _auHeldAll ? theirs : theirs.Take(HeldFirst))
            {
                var rank = HomeBase.RankIndex(one.Rank);
                var row = new DockPanel { Margin = new Thickness(0, 12, 0, 0), LastChildFill = true };
                var chip = Chip(one.Rank, AuRankColours[rank].Bg, AuRankColours[rank].Ink);
                chip.VerticalAlignment = VerticalAlignment.Center;
                DockPanel.SetDock(chip, Dock.Left);
                row.Children.Add(chip);
                var (path, price) = (one.Path, AuctionRansom.Price(one.Rank));
                var pay = Action($"Payer la rançon : {price}", "SecondaryButtonStyle", () =>
                {
                    if (!Confirm("Payer la rançon ?", $"L'image rejoint ta collection, contre {price} pièces.", "Payer")) return;
                    _repo.PayRansom(path);
                    SyncService.Instance.RunSoon();
                    ShowTab();
                });
                pay.Margin = new Thickness(16, 0, 0, 0);
                Affordable(pay, coins >= price);
                DockPanel.SetDock(pay, Dock.Right);
                row.Children.Add(pay);
                var title = Text($"« {one.Title} »", 14);
                title.VerticalAlignment = VerticalAlignment.Center;
                row.Children.Add(title);
                box.Children.Add(row);
            }
            if (!_auHeldAll && theirs.Count > HeldFirst)
            {
                var more = Action(theirs.Count == HeldFirst + 1 ? "Voir la dernière" : $"Voir les {theirs.Count - HeldFirst} autres", "SecondaryButtonStyle", () => { _auHeldAll = true; ShowTab(); });
                more.HorizontalAlignment = HorizontalAlignment.Left;
                more.Margin = new Thickness(0, 12, 0, 0);
                box.Children.Add(more);
            }
            var card = Card(box, new Thickness(16));
            card.MaxWidth = 900;
            card.HorizontalAlignment = HorizontalAlignment.Left;
            card.Width = 900;
            card.Margin = new Thickness(0, 0, 0, 12);
            panel.Children.Add(card);
        }
        return new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    private static void Affordable(Button button, bool enough)
    {
        button.IsEnabled = enough;
        if (enough) return;
        button.ToolTip = "Tu n'as pas assez de pièces.";
        ToolTipService.SetShowOnDisabled(button, true);
    }

    private UIElement BuildRaid(LadderGame game, Raid raid)
    {
        void Save()
        {
            _repo.SaveRaid(game.Id, raid);
            SyncService.Instance.RunSoon();
            ShowTab();
        }
        return HousePage(raid.House, char.ToUpper(AuctionTexts.At[raid.Who][0]) + AuctionTexts.At[raid.Who][1..], "les images restent sur ses murs", "Retour aux enchères",
            () => { raid.Close(); _auHeldShown = _repo.Held().Count > 0; Save(); }, () => { if (raid.House.Leave()) Save(); }, move => { if (raid.House.Move(move)) Save(); }, _ => null);
    }
}
