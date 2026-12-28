using System.Windows;
using System.Windows.Controls;
using AkashicRecords.Domain;
using AkashicRecords.Infrastructure.Persistence;

namespace AkashicRecords.App.Views;

// The break-in (docs/echecs/RULES.md): a trapped picture was taken, its house is open. The rules are Heist, its state the series'.
public sealed partial class LadderView
{
    private HeistView? _chHouse;

    private void EnterHouse()
    {
        if (_ch is null) return;
        _ch.Enter(ChessLedger.Hostages(_repo).Select(h => h.Shot.ImagePath).ToList());
        SaveChess();
        ShowTab();
    }

    // The card that says a door is open: on the levels and at the end of a game.
    private Border ChDoor(ChessRun run)
    {
        var words = new StackPanel();
        words.Children.Add(Text("Ton piège a marché !", 16, weight: FontWeights.SemiBold));
        var more = Text($"L'ordi a emporté l'image piégée chez lui, et la porte du niveau {run.Doors[0].Level} est restée ouverte. Va reprendre ce qui est à toi, et un peu plus.", 13.5);
        more.Margin = new Thickness(0, 4, 0, 10);
        words.Children.Add(more);
        var go = Action("Entrer chez l'ordi", "PrimaryButtonStyle", EnterHouse);
        go.Margin = new Thickness(0);
        go.HorizontalAlignment = HorizontalAlignment.Left;
        words.Children.Add(go);
        var card = Card(words, new Thickness(14));
        card.Margin = new Thickness(0, 0, 0, 12);
        return card;
    }

    private UIElement BuildHouse()
    {
        var run = _ch!;
        var shots = ChessLedger.Hostages(_repo).Select(h => h.Shot.ImagePath).ToHashSet(StringComparer.Ordinal);
        return HousePage(run.House!, $"Chez l'ordi, niveau {run.House!.Level}", "tes images restent en otage chez l'ordi", "Retour aux échecs", () => { run.RobClose(); SaveChess(); ShowTab(); },
            LeaveHouse, RobMove, i => shots.Contains(run.Baits[i]) ? Picture(run.Baits[i], 200) : null);
    }

    /// <summary>A break-in, at the computer's or at a collector's: the house, what to take, the way out.</summary>
    private UIElement HousePage(Heist house, string title, string caught, string back, Action close, Action leaveHouse, Action<int> move, Func<int, System.Windows.Media.ImageSource?> picture)
    {
        var side = new StackPanel { Width = 320, Margin = new Thickness(20, 0, 0, 0) };
        void Add(params UIElement[] children)
        {
            var box = new StackPanel();
            foreach (var c in children) box.Children.Add(c);
            var card = Card(box, new Thickness(16));
            card.Margin = new Thickness(0, 0, 0, 12);
            side.Children.Add(card);
        }

        if (house.Over)
        {
            var words = Text(house.Caught ? "Un garde t'a vu. Tu lâches tout et tu files : " + caught + "."
                : house.Taken.Count == 0 ? "Tu ressors les mains vides, mais entier." : "Tout ce que tu portais est à toi, et de retour dans ta collection.", 14);
            words.Margin = new Thickness(0, 6, 0, 12);
            var done = Action(back, "PrimaryButtonStyle", close);
            done.Margin = new Thickness(0);
            done.HorizontalAlignment = HorizontalAlignment.Left;
            Add(Text(house.Caught ? "Attrapé !" : "Te voilà dehors", 20, weight: FontWeights.SemiBold), words, done);
        }
        else
        {
            var rule = Text("Tu avances d'une case, puis les gardes bougent. Ne finis jamais ton tour sur une case éclairée : c'est là qu'ils regarderont. La porte est toujours sûre.", 13.5);
            rule.Margin = new Thickness(0, 6, 0, 8);
            Add(Text(title, 18, weight: FontWeights.SemiBold), rule,
                Text("Flèches ou ZQSD, espace pour attendre, ou clique une case voisine.", 13, "TextMutedBrush"));
            var leave = Action(house.Taken.Count == 0 ? "Ressortir les mains vides" : "Sortir avec le butin", house.Taken.Count == 0 ? "SecondaryButtonStyle" : "PrimaryButtonStyle", leaveHouse);
            leave.Margin = new Thickness(0, 10, 0, 0);
            leave.IsEnabled = house.AtDoor;
            leave.ToolTip = house.AtDoor ? null : "Reviens d'abord à la porte.";
            ToolTipService.SetShowOnDisabled(leave, true);
            var next = Text("Chaque image prise réveille un garde de plus ; celle du coffre, deux.", 13, "TextMutedBrush");
            next.Margin = new Thickness(0, 6, 0, 0);
            Add(Text($"Gardes debout : {house.GuardsUp(house.Alarm)}", 14, weight: FontWeights.SemiBold), next, leave);
        }
        var loot = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        for (var i = 0; i < house.Loot.Length; i++)
        {
            var got = house.Taken.Contains(i);
            var name = house.Loot[i] == 0 ? "La tienne" : $"Rang {ChessRun.Rank(house.Loot[i])}";
            loot.Children.Add(Chip(got ? "✓ " + name : name, got ? Rgb(0xDCEAD8) : PaleFill, got ? Rgb(0x2C5A2A) : PaleInk));
        }
        Add(Text(house.Caught ? "Ce que tu portais" : "À prendre", 14, weight: FontWeights.SemiBold), loot);

        _chHouse = new HeistView(house, picture);
        _chHouse.Asked += move;
        var view = _chHouse;
        view.Loaded += (_, _) => { if (!_chStill) view.Focus(); };
        var page = new DockPanel { LastChildFill = true };
        var scroll = new ScrollViewer { Content = side, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        DockPanel.SetDock(scroll, Dock.Right);
        page.Children.Add(scroll);
        page.Children.Add(view);
        return page;
    }

    private void RobMove(int move)
    {
        if (_ch is null || !_ch.RobMove(move)) return;
        SaveChess();
        if (_ch.House is { Over: true }) { ShowTab(); return; }
        _chKey = ChKey();
        _body.Content = BuildHouse();
    }

    private void LeaveHouse()
    {
        if (_ch?.RobLeave() is not { } mine) return;
        SaveChess();
        ChessLedger.FreePaths(_repo, mine); // held by another series
        ShowTab();
    }
}
