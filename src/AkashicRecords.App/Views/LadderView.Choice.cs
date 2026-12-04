using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AkashicRecords.App.Sync;
using AkashicRecords.Domain;

namespace AkashicRecords.App.Views;

// The choices between fights (docs/ladder-rogue/bonus.png): a passive after each room, a skill after each boss; and the
// end of a run (death or win) with « Nouvelle run ».
public sealed partial class LadderView
{
    /// <summary>The dark page the choices and the end of a run sit on, with a title and a line under it.</summary>
    private static (Border Page, StackPanel Content) ChoicePage(string title, string subtitle)
    {
        var content = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(24) };
        var heading = Fixed(title, 26, Brushes.White, FontWeights.Bold);
        heading.HorizontalAlignment = HorizontalAlignment.Center;
        heading.TextAlignment = TextAlignment.Center;
        content.Children.Add(heading);
        var sub = Fixed(subtitle, 14, OnBackdrop);
        sub.HorizontalAlignment = HorizontalAlignment.Center;
        sub.TextAlignment = TextAlignment.Center;
        sub.Margin = new Thickness(0, 6, 0, 22);
        content.Children.Add(sub);
        var page = new Border
        {
            Background = Backdrop, CornerRadius = new CornerRadius(14), Margin = new Thickness(0, 6, 0, 0),
            Child = new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
        };
        return (page, content);
    }

    /// <summary>A choice card: a chip on top, a title, a text, a note at the bottom.</summary>
    private static Button ChoiceCard(UIElement chip, string title, Brush titleBrush, string? subtitle, Brush? subtitleBrush, string text, string note, Brush edge)
    {
        var body = new DockPanel { LastChildFill = true };
        var noteBox = new Border
        {
            Background = CreamTint, CornerRadius = new CornerRadius(9), Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 14, 0, 0),
            Child = Fixed(note, 12.5, PaleInk),
        };
        DockPanel.SetDock(noteBox, Dock.Bottom);
        body.Children.Add(noteBox);
        var top = new StackPanel();
        top.Children.Add(chip);
        var name = Fixed(title, 20, titleBrush, FontWeights.SemiBold);
        name.Margin = new Thickness(0, 10, 0, 0);
        top.Children.Add(name);
        if (subtitle is not null)
        {
            var s = Fixed(subtitle, 13, subtitleBrush ?? PaleInk, FontWeights.SemiBold);
            s.Margin = new Thickness(0, 2, 0, 0);
            top.Children.Add(s);
        }
        var t = Fixed(text, 14, Ink);
        t.Margin = new Thickness(0, 12, 0, 0);
        top.Children.Add(t);
        body.Children.Add(top);
        var card = Flat(body, 14, new Thickness(20));
        card.Background = Cream;
        card.BorderBrush = edge;
        card.BorderThickness = new Thickness(3);
        card.Width = 290;
        card.MinHeight = 330;
        card.Margin = new Thickness(10);
        card.VerticalContentAlignment = VerticalAlignment.Stretch;
        return card;
    }

    private string TagSummary(IList<int> passives)
    {
        var counts = new int[RoguePassives.Tags];
        foreach (var id in passives) counts[RoguePassives.All[id].Tag]++;
        var parts = Enumerable.Range(0, RoguePassives.Tags).Where(t => counts[t] > 0).Select(t => $"{RoguePassives.TagNames[t]} {counts[t]}").ToList();
        return parts.Count == 0 ? "aucun passif encore" : "tes passifs : " + string.Join(" · ", parts);
    }

    /// <summary>
    /// No choice by accident when the screen appears under a click still going: the cards wait ChoiceLock seconds, then
    /// a click only selects a card, and « Choisir » takes it.
    /// </summary>
    private const double ChoiceLock = 1.2;

    private void ChooseThenConfirm(StackPanel content, List<(Button Card, Action Pick)> choices)
    {
        Action? chosen = null;
        var confirm = Action("Choisir", "PrimaryButtonStyle", () => chosen?.Invoke());
        confirm.HorizontalAlignment = HorizontalAlignment.Center;
        confirm.Margin = new Thickness(0, 14, 0, 0);
        confirm.MinWidth = 180;
        confirm.IsEnabled = false;
        var edges = choices.Select(c => c.Card.BorderBrush).ToList();
        for (var i = 0; i < choices.Count; i++)
        {
            var (card, pick) = choices[i];
            card.IsEnabled = false;
            card.Opacity = 0.55;
            card.Click += (_, _) =>
            {
                for (var j = 0; j < choices.Count; j++) { choices[j].Card.BorderBrush = edges[j]; choices[j].Card.BorderThickness = new Thickness(3); }
                card.BorderBrush = AccentFill;
                card.BorderThickness = new Thickness(5);
                chosen = pick;
                confirm.IsEnabled = true;
            };
        }
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(ChoiceLock) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            foreach (var (card, _) in choices) { card.IsEnabled = true; card.Opacity = 1; }
        };
        timer.Start();
        content.Children.Add(confirm);
    }

    // ------------------------------------------------------------------ a passive after a room

    private UIElement BuildPick()
    {
        var run = _run!;
        var (page, content) = ChoicePage($"Salle {run.Room + 1} nettoyée — choisis un passif",
            $"Vie {F(run.Life)} / {F(run.MaxLife)} · {TagSummary(run.Passives)}");
        var cards = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center };
        var choices = new List<(Button Card, Action Pick)>();
        foreach (var id in run.Offer)
        {
            if (RogueLegends.IsLegend(id))
            {
                var legendCard = LegendCard(id);
                choices.Add((legendCard, () => PickPassive(id)));
                cards.Children.Add(legendCard);
                continue;
            }
            if (id < 0 || id >= RoguePassives.All.Length) continue;
            var p = RoguePassives.All[id];
            var have = run.Passives.Count(x => RoguePassives.All[x].Tag == p.Tag);
            var chip = Chip($"{RoguePassives.TagNames[p.Tag]} {have + 1}", TagColours[p.Tag].Bg, TagColours[p.Tag].Ink,
                $"Tu aurais {have + 1} passif{(have + 1 > 1 ? "s" : "")} « {RoguePassives.TagNames[p.Tag]} ».");
            chip.HorizontalAlignment = HorizontalAlignment.Left;
            var owned = run.Passives.Count(x => x == id);
            var note = RoguePassives.Repeatable(p)
                ? owned > 0 ? $"Tu l'as déjà ({owned}) : les effets s'additionnent." : "Peut se reprendre plus tard : les effets s'additionnent."
                : "Une seule fois par run.";
            var card = ChoiceCard(chip, p.Name, Ink, RoguePassives.RarityNames[p.Rarity], RarityInk[p.Rarity], p.Text, note,
                p.Rarity >= RoguePassives.Epic ? RarityInk[p.Rarity] : Cream);
            choices.Add((card, () => PickPassive(id)));
            cards.Children.Add(card);
        }
        content.Children.Add(cards);
        ChooseThenConfirm(content, choices);
        if (run.Rerolls > 0)
        {
            var reroll = Action($"Proposer d'autres passifs ({run.Rerolls})", "SecondaryButtonStyle", Reroll);
            reroll.HorizontalAlignment = HorizontalAlignment.Center;
            reroll.Margin = new Thickness(0, 16, 0, 0);
            content.Children.Add(reroll);
        }
        var next = Fixed(run.Room == 0 ? "Ensuite : la salle 2." : "Ensuite : le boss de l'étage.", 13, OnBackdrop);
        next.HorizontalAlignment = HorizontalAlignment.Center;
        next.Margin = new Thickness(0, 14, 0, 0);
        content.Children.Add(next);
        return page;
    }

    private void PickPassive(int id)
    {
        if (_run is null || !_run.PickPassive(id)) return;
        SaveAndKick();
        Sync();
    }

    private void Reroll()
    {
        if (_run is null || !_run.Reroll()) return;
        Save();
        Sync();
    }

    // ------------------------------------------------------------------ a skill after a boss

    private UIElement BuildReward()
    {
        var run = _run!;
        var (page, content) = ChoicePage($"Boss de l'étage {run.Floor} vaincu ! Choisis une compétence",
            $"+{N(RogueMath.BossHeal * 100, "0")} % de vie rendue · vie {F(run.Life)} / {F(run.MaxLife)}");
        var cards = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center };
        var choices = new List<(Button Card, Action Pick)>();
        foreach (var s in run.Offer)
        {
            if (RogueLegends.IsLegend(s))
            {
                var legendCard = LegendCard(s);
                legendCard.MinHeight = 260;
                var legend = s;
                choices.Add((legendCard, () => PickSkill(legend)));
                cards.Children.Add(legendCard);
                continue;
            }
            if (s < 0 || s >= RogueMath.Skills) continue;
            var lv = run.Skills[s];
            var chip = Chip(lv == 0 ? "Nouvelle" : $"Niveau {lv} → {lv + 1}", lv == 0 ? TagColours[RoguePassives.Arcane].Bg : CreamTint,
                lv == 0 ? TagColours[RoguePassives.Arcane].Ink : AccentInk);
            chip.HorizontalAlignment = HorizontalAlignment.Left;
            var note = s == RogueMath.SkillCounter
                ? lv == 0 ? $"Prend un de tes {RogueMath.MaxSkills} emplacements ({run.SkillsHeld}/{RogueMath.MaxSkills})." : $"×{N(RogueMath.CounterAt(lv), "0")} → ×{N(RogueMath.CounterAt(lv + 1), "0")}."
                : lv == 0
                ? $"Recharge {Cooldown(s, 1)}. Prend un de tes {RogueMath.MaxSkills} emplacements ({run.SkillsHeld}/{RogueMath.MaxSkills})."
                : $"Recharge {Cooldown(s, lv)} → {Cooldown(s, lv + 1)}.";
            var card = ChoiceCard(chip, SkillNames[s], Ink, null, null, SkillWhat(s), note, Cream);
            card.MinHeight = 260;
            var skill = s;
            choices.Add((card, () => PickSkill(skill)));
            cards.Children.Add(card);
        }
        content.Children.Add(cards);
        ChooseThenConfirm(content, choices);
        var next = Fixed("Ensuite : le farm de cet étage, sans danger, puis l'étage suivant quand tu veux.", 13, OnBackdrop);
        next.HorizontalAlignment = HorizontalAlignment.Center;
        next.Margin = new Thickness(0, 14, 0, 0);
        content.Children.Add(next);
        return page;
    }

    /// <summary>A legendary's card (any choice may hold one): kept for the rest of the run, in gold.</summary>
    private Button LegendCard(int offer)
    {
        var (name, text) = RogueLegends.All[offer - RogueLegends.OfferBase];
        var gold = RarityInk[RoguePassives.Legendary];
        var chip = Chip("★ Légendaire", Rgb(0xFBEFD5), gold, "Très rare : garde-le jusqu'à la fin de la run.");
        chip.HorizontalAlignment = HorizontalAlignment.Left;
        return ChoiceCard(chip, name, gold, "Pour toute la run", gold, text, "Très rare, et une seule fois par run.", gold);
    }

    private void PickSkill(int skill)
    {
        if (_run is null || !_run.PickSkill(skill)) return;
        SaveAndKick();
        Sync();
    }

    // ------------------------------------------------------------------ the end of a run

    private UIElement BuildEnd()
    {
        var run = _run!;
        var won = run.Phase == RogueRun.Won;
        var where = run.IsBoss ? "face au boss" : $"salle {run.Room + 1}";
        var (page, content) = ChoicePage(won ? "Victoire !" : "La run s'arrête ici",
            won ? $"Les {RogueMath.Floors} étages sont franchis · palier {run.Palier}"
                : $"Tombé à l'étage {run.Floor} / {RogueMath.Floors}, {where} · palier {run.Palier}");

        // How far the run went: the 15 floors, the reached ones filled.
        var floors = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 22) };
        for (var f = 1; f <= RogueMath.Floors; f++)
        {
            var passed = f < run.Floor || won;
            var here = f == run.Floor && !won;
            floors.Children.Add(new Border
            {
                Width = 30, Height = 30, CornerRadius = new CornerRadius(f == RogueMath.Floors ? 6 : 15), Margin = new Thickness(3, 0, 3, 0),
                Background = passed ? AccentFill : here ? GaugeRed : Rgb(0x6A625B),
                Child = new TextBlock
                {
                    Text = f.ToString(), FontSize = 12, FontWeight = FontWeights.Bold, Foreground = Brushes.White,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                },
            });
        }
        content.Children.Add(floors);

        var reached = run.Reached.Count > run.RunIndex ? run.Reached[run.RunIndex] : 0;
        var stats = new StackPanel();
        void Line(string text)
        {
            var t = Fixed(text, 14.5, Ink);
            t.Margin = new Thickness(0, 3, 0, 3);
            stats.Children.Add(t);
        }
        Line($"{F(run.Earned)} {Currency} gagnés");
        Line($"{run.Passives.Count} passif{(run.Passives.Count > 1 ? "s" : "")} · {TagSummary(run.Passives)}");
        Line($"{run.FarmKills} ennemi{(run.FarmKills > 1 ? "s" : "")} farmé{(run.FarmKills > 1 ? "s" : "")} (Menace ×{N(run.Menace, "0.00")})");
        Line($"{reached} image{(reached > 1 ? "s" : "")} d'étage débloquée{(reached > 1 ? "s" : "")} dans la galerie");
        var next = Fixed(won
                ? $"La prochaine run passe au palier {RogueMath.NextPalier(run.Palier, true)} : ennemis plus solides, bonus rares plus fréquents."
                : $"Tout repart de l'étage 1 avec une nouvelle variante. La prochaine run reste au palier {run.Palier}.",
            13.5, PaleInk);
        next.Margin = new Thickness(0, 12, 0, 18);
        stats.Children.Add(next);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        var go = Action("Nouvelle run", "PrimaryButtonStyle", NewRun);
        go.Margin = new Thickness(0);
        buttons.Children.Add(go);
        buttons.Children.Add(Action("Voir la galerie", "SecondaryButtonStyle", () => ShowTab(gallery: true)));
        stats.Children.Add(buttons);
        var card = new Border { Background = Cream, CornerRadius = new CornerRadius(14), Padding = new Thickness(26, 22, 26, 22), Width = 560, Child = stats, HorizontalAlignment = HorizontalAlignment.Center };
        content.Children.Add(card);
        return page;
    }

    private void NewRun()
    {
        if (_run is not { Over: true }) return;
        _run = _run.Next(DateTime.UtcNow);
        _notice = "";
        ResetFight();
        Save();
        ReloadRows();
        _kickedAt = DateTime.UtcNow;
        LadderWorker.Instance.Kick();
        ShowTab(false);
    }
}
