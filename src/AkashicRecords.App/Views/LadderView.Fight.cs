using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using AkashicRecords.Domain;
using AkashicRecords.Infrastructure.Persistence;

namespace AkashicRecords.App.Views;

// The fight and the farm (docs/ladder-rogue/fight.png, farm.png): the run's path, the picture to click with its pink
// weak point, the enemy's and your life, the skills; on the side the gold, the Menace and the shop's four tabs.
// A DispatcherTimer (~30 fps) steps the RogueFight; the run is saved after each enemy down, each purchase, and every few
// seconds on the farm.
public sealed partial class LadderView
{
    private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");
    private static readonly SolidColorBrush GreenInk = Rgb(0x2E6B47);
    private static readonly SolidColorBrush Dark = Rgb(0x2B2622);
    private static readonly string[] SkillNames =
        { "Coup puissant", "Bouclier", "Second souffle", "Frénésie", "Emballement", "Point faible", "Contre-coup", "Butin", "Ordre d'attaque" };

    private RogueFight? _fight;
    private RogueCombat _combat = new();
    private string _fightKey = "";
    private int _fightFloor;
    private readonly List<FightEvent> _events = new();
    private List<(double X1, double Y1, double X2, double Y2)> _zones = new();
    private (double X1, double Y1, double X2, double Y2)? _zone;
    // Placing weak points by hand: the fight is paused, a click adds or removes a zone, Enregistrer keeps them.
    private List<(double X1, double Y1, double X2, double Y2)>? _placing;
    private LadderShot? _placingShot;
    private int _farmPicture = -1;

    // Live parts of the fight / farm screen (null on the other screens).
    private PictureStage? _stageView;
    private Bar? _enemyBar, _lifeBar, _menaceBar;
    private TextBlock? _enemyName, _enemyHp, _lifeNumbers, _infoLine, _gold, _goldLine, _menaceLeft, _menaceRight, _gaugeText, _gaugeAdvice, _nextEnemy;
    private Ellipse? _gaugeDot;
    private Grid? _gaugeTrack;
    private Border? _gaugeMarker;
    private readonly List<(int Skill, Button Button, TextBlock Name, TextBlock State)> _skillButtons = new();
    private readonly List<Floater> _floats = new();
    private readonly List<Action> _sideRefresh = new();
    private ContentControl? _sideContent;
    private readonly List<Border> _sideTabs = new();
    private int _sideTab;
    private string _sideKey = "";
    private double _sideAge;

    private sealed class Floater
    {
        public required FrameworkElement Element;
        public double Age, Life, Y, Vy;
    }

    private static string N(double v, string format) => v.ToString(format, Fr);

    private static string Seconds(double s) => s >= 90 ? N(s / 60, "0.#") + " min" : N(s, s < 10 ? "0.#" : "0") + " s";


    private static string SkillWhat(int s) => s switch
    {
        RogueMath.SkillPowerStrike => $"Ton prochain clic frappe ×{N(RogueMath.PowerStrikeTimes, "0")} (dans la zone rose : ×{N(RogueMath.PowerStrikeTimes, "0")} ou le critique, le plus fort des deux).",
        RogueMath.SkillShield => $"Bloque les {RogueMath.ShieldHits} prochains coups reçus.",
        RogueMath.SkillSecondWind => $"Te rend {N(RogueMath.SecondWindHeal * 100, "0")} % de ta vie max.",
        RogueMath.SkillFrenzy => $"Tes alliés frappent ×{N(RogueMath.FrenzyTimes, "0")} pendant {N(RogueMath.FrenzyLasts, "0")} s.",
        RogueMath.SkillOverdrive => $"L'auto-clic clique ×{N(RogueMath.OverdriveTimes, "0")} plus vite pendant {N(RogueMath.OverdriveLasts, "0")} s.",
        RogueMath.SkillExpose => $"Un point faible s'allume tout de suite et reste allumé au moins {N(RogueMath.ExposeLasts, "0")} s.",
        RogueMath.SkillCounter => $"Sans bouton : tous les {RogueMath.CounterHits} coups que l'ennemi te porte, ton clic suivant frappe ×{N(RogueMath.CounterTimes, "0")} (+{N(RogueMath.CounterPerLevel, "0")} par niveau).",
        RogueMath.SkillLoot => $"Ton prochain ennemi vaincu donne ×{N(RogueMath.LootTimes, "0")} d'or.",
        _ => $"Pendant {N(RogueMath.CommandLasts, "0")} s, chacun de tes clics (et de l'auto-clic) fait aussi frapper tes alliés ({N(RogueMath.CommandShare * 100, "0")} % de leurs dégâts par seconde).",
    };

    private static string SkillShort(int s) => s switch
    {
        RogueMath.SkillPowerStrike => $"×{N(RogueMath.PowerStrikeTimes, "0")}",
        RogueMath.SkillShield => $"{RogueMath.ShieldHits} coups",
        RogueMath.SkillSecondWind => $"+{N(RogueMath.SecondWindHeal * 100, "0")} % vie",
        RogueMath.SkillFrenzy => $"alliés ×{N(RogueMath.FrenzyTimes, "0")}",
        RogueMath.SkillOverdrive => $"auto ×{N(RogueMath.OverdriveTimes, "0")}",
        RogueMath.SkillExpose => "zone rose",
        RogueMath.SkillCounter => "×" + N(RogueMath.CounterTimes, "0"),
        RogueMath.SkillLoot => $"or ×{N(RogueMath.LootTimes, "0")}",
        _ => "alliés au clic",
    };

    private static string Cooldown(int s, int level) => s == RogueMath.SkillCounter
        ? $"{RogueMath.CounterHits} coups reçus"
        : Seconds(RogueMath.SkillCooldown(RogueMath.SkillBaseCooldown(s), Math.Max(1, level)));

    // ------------------------------------------------------------------ the fight's lifetime

    private void ResetFight()
    {
        _fight = null;
        _fightKey = "";
        _combat = new RogueCombat();
        _zone = null;
        _farmPicture = -1;
    }

    /// <summary>The live fight of the run's current room, boss or farm (kept when the screen is only rebuilt).</summary>
    private void EnsureFight(bool farm)
    {
        var run = _run!;
        var key = $"{run.RunIndex}|{run.Floor}|{run.Room}|{run.Phase}";
        if (_fight is not null && !_fight.Finished && key == _fightKey) return;
        if (run.Floor != _fightFloor) { _combat = new RogueCombat(); _fightFloor = run.Floor; }
        _fight = new RogueFight(run, _combat, keepStacks: !farm && run.Room > 0) { Strength = BaseLedger.Bonus(_repo, HomeBase.Strength) };
        _fight.Refresh();
        _fightKey = key;
        _zone = null;
        _farmPicture = -1;

    }

    private void ClearLive()
    {
        _movingAuto = false;
        _placing = null;
        _placingShot = null;
        _stageView = null;
        _enemyBar = _lifeBar = _menaceBar = null;
        _enemyName = _enemyHp = _lifeNumbers = _infoLine = _gold = _goldLine = _menaceLeft = _menaceRight = _gaugeText = _gaugeAdvice = _nextEnemy = null;
        _gaugeDot = null;
        _gaugeTrack = null;
        _gaugeMarker = null;
        _skillButtons.Clear();
        _floats.Clear();
        _sideRefresh.Clear();
        _sideContent = null;
        _sideTabs.Clear();
        _sideKey = "";
        _prepList = _prepWork = null;
    }

    // ------------------------------------------------------------------ the path (floor, rooms, boss)

    private FrameworkElement BuildPath()
    {
        var run = _run!;
        var row = new DockPanel { Margin = new Thickness(0, 4, 0, 12), LastChildFill = false };
        var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var floor = Text($"Étage {run.Floor} / {RogueMath.Floors}", 13.5, weight: FontWeights.SemiBold);
        floor.VerticalAlignment = VerticalAlignment.Center;
        floor.Margin = new Thickness(4, 0, 12, 0);
        left.Children.Add(floor);
        var allDone = run.Phase is RogueRun.Farm or RogueRun.Reward or RogueRun.Won;
        for (var r = 0; r < 3; r++)
        {
            var done = allDone || r < run.Room || (r == run.Room && run.Phase == RogueRun.Pick);
            var now = !done && r == run.Room && run.Phase is RogueRun.Fight or RogueRun.Dead;
            var label = new TextBlock
            {
                Text = r == 2 ? "B" : (r + 1).ToString(), FontSize = 12, FontWeight = FontWeights.Bold,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                Foreground = done ? Brushes.White : now ? AccentInk : PaleInk,
            };
            var dot = new Border
            {
                Width = 26, Height = 26, CornerRadius = new CornerRadius(r == 2 ? 6 : 13), Child = label,
                Background = done ? AccentFill : now ? Brushes.White : CreamTint,
                BorderBrush = AccentFill, BorderThickness = new Thickness(now ? 3 : 0),
                ToolTip = r == 2 ? "Le boss de l'étage" : $"Salle {r + 1} : {RogueMath.EnemiesPerRoom} ennemis",
            };
            left.Children.Add(dot);
            if (r < 2) left.Children.Add(new Border { Width = 14, Height = 2, Background = PaleFill, Margin = new Thickness(4, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center });
        }
        var (status, brush) = run.Phase switch
        {
            RogueRun.Farm => ("Étage terminé — tu farmes (sans danger)", GreenInk),
            RogueRun.Reward => ("Boss vaincu", AccentInk),
            RogueRun.Pick => ($"Salle {run.Room + 1} nettoyée", AccentInk),
            _ when run.IsBoss => ($"Boss : « {StageRow(run.Floor)?.Name ?? "…"} »", AccentInk),
            _ => (EnemyName(run.Floor, run.Room) is { Length: > 0 } enemy ? $"Salle {run.Room + 1} : « {enemy} »" : $"Salle {run.Room + 1}", AccentInk),
        };
        var statusText = Fixed("· " + status, 13, brush, FontWeights.SemiBold);
        statusText.VerticalAlignment = VerticalAlignment.Center;
        statusText.Margin = new Thickness(12, 0, 0, 0);
        left.Children.Add(statusText);
        row.Children.Add(left);

        var right = new TextBlock { FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
        right.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        right.Inlines.Add(new System.Windows.Documents.Run("Variante de la run : "));
        var twist = new System.Windows.Documents.Run(LadderPrompts.Twists[Math.Clamp(run.Twist, 0, LadderPrompts.Twists.Length - 1)].Name) { FontWeight = FontWeights.Bold };
        twist.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "TextBrush");
        right.Inlines.Add(twist);
        right.Inlines.Add(new System.Windows.Documents.Run($"  ·  palier {run.Palier}"));
        if (run.Legends.Count > 0)
        {
            // The run's legendaries, in gold; each one's effect in the tooltip.
            var legends = new System.Windows.Documents.Run("  ·  ★ " + string.Join(", ", run.Legends.Select(l => RogueLegends.All[l].Name)))
                { FontWeight = FontWeights.Bold, Foreground = RarityInk[RoguePassives.Legendary] };
            right.Inlines.Add(legends);
        }
        right.ToolTip = "Chaque run a sa variante, tirée au sort : ses 15 images sont dessinées avec. Le palier monte de 1 après chaque victoire."
            + string.Concat(run.Legends.Select(l => $"\n★ {RogueLegends.All[l].Name} : {RogueLegends.All[l].Text}"));
        DockPanel.SetDock(right, Dock.Right);
        row.Children.Insert(0, right);
        return row;
    }

    // ------------------------------------------------------------------ the screen

    private UIElement BuildFight(bool farm)
    {
        var run = _run!;
        EnsureFight(farm);
        var page = new DockPanel();
        var path = BuildPath();
        DockPanel.SetDock(path, Dock.Top);
        page.Children.Add(path);

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(382) });
        page.Children.Add(grid);

        // ---- left: the stage
        var stage = new DockPanel();
        var top = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        var (enemyRow, enemyName, enemyHp) = LabelRow();
        _enemyName = enemyName;
        _enemyHp = enemyHp;
        top.Children.Add(enemyRow);
        _enemyBar = new Bar(14, HealthRed);
        top.Children.Add(_enemyBar.Track);
        if (!farm) top.Children.Add(BuildTraits());
        if (farm && _notice.Length > 0)
        {
            var notice = Fixed(_notice, 13.5, GreenInk, FontWeights.SemiBold);
            notice.Margin = new Thickness(0, 8, 0, 0);
            top.Children.Add(notice);
        }
        DockPanel.SetDock(top, Dock.Top);
        stage.Children.Add(top);

        var bottom = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        var (lifeRow, lifeLabel, lifeNumbers) = LabelRow();
        lifeLabel.Text = farm ? "Ta vie — le farm te soigne" : "Ta vie";
        _lifeNumbers = lifeNumbers;
        bottom.Children.Add(lifeRow);
        _lifeBar = new Bar(18, LifeGreen);
        bottom.Children.Add(_lifeBar.Track);
        _infoLine = Text("", 13, "TextMutedBrush");
        _infoLine.Margin = new Thickness(0, 5, 0, 0);
        bottom.Children.Add(_infoLine);
        bottom.Children.Add(BuildSkills()); // the farm too: Frénésie and Frappe puissante speed it up
        if (farm)
        {
            var label = Fixed(run.Floor >= RogueMath.Floors ? "Continuer" : $"Continuer vers l'étage {run.Floor + 1}  →", 16, Brushes.White, FontWeights.SemiBold);
            label.HorizontalAlignment = HorizontalAlignment.Center;
            var go = Flat(label, 24, new Thickness(26, 12, 26, 12));
            go.Background = AccentFill;
            go.HorizontalAlignment = HorizontalAlignment.Center;
            go.Margin = new Thickness(0, 12, 0, 0);
            go.ToolTip = "Quitter le farm : la salle 1 de l'étage suivant commence. On ne revient pas en arrière.";
            go.Click += (_, _) => LeaveFarm();
            bottom.Children.Add(go);
        }
        DockPanel.SetDock(bottom, Dock.Bottom);
        stage.Children.Add(bottom);

        _stageView = new PictureStage();
        _stageView.Clicked += ClickAt;
        stage.Children.Add(_stageView.Viewport);
        ShowFightPicture();
        var stageCard = Card(stage, new Thickness(16));
        grid.Children.Add(stageCard);

        // ---- right: gold, Menace, shop
        var side = new DockPanel();
        Grid.SetColumn(side, 2);
        var goldCard = Card(BuildGoldPanel(farm), new Thickness(16));
        goldCard.Margin = new Thickness(0, 0, 0, 14);
        DockPanel.SetDock(goldCard, Dock.Top);
        side.Children.Add(goldCard);
        side.Children.Add(Card(BuildShop(), new Thickness(16)));
        grid.Children.Add(side);

        UpdateLive(0);
        return page;
    }

    /// <summary>The traits of this floor (and the boss's own) and of the next one, their rules in a tooltip.</summary>
    private FrameworkElement BuildTraits()
    {
        var run = _run!;
        var wrap = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        void Label(string text)
        {
            var t = Text(text, 12.5, "TextMutedBrush", FontWeights.SemiBold);
            t.VerticalAlignment = VerticalAlignment.Center;
            t.Margin = new Thickness(0, 0, 6, 0);
            wrap.Children.Add(t);
        }
        void Traits(int mask, string suffix)
        {
            for (var t = 0; t < RoguePassives.Traits; t++)
                if (RoguePassives.Has(mask, t))
                    wrap.Children.Add(Chip(RoguePassives.TraitNames[t] + suffix, Rgb(0xEFE2DF), Rgb(0x6B2A22), RoguePassives.TraitTexts[t]));
        }
        var here = run.Traits[run.Floor];
        var boss = run.IsBoss ? run.BossTraits[run.Floor] : 0;
        Label("Ici :");
        if (here == 0 && boss == 0) Label("aucun trait");
        Traits(here, "");
        Traits(boss, " (boss)");
        if (run.Floor < RogueMath.Floors)
        {
            var next = Text("   Étage suivant :", 12.5, "TextMutedBrush", FontWeights.SemiBold);
            next.VerticalAlignment = VerticalAlignment.Center;
            next.Margin = new Thickness(0, 0, 6, 0);
            wrap.Children.Add(next);
            if (run.Traits[run.Floor + 1] == 0) Label("aucun trait");
            Traits(run.Traits[run.Floor + 1], "");
        }
        return wrap;
    }

    private FrameworkElement BuildSkills()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 12, 0, 0) };
        var run = _run!;
        var learnt = 0;
        for (var s = 0; s < RogueMath.Skills; s++)
        {
            if (run.Skills[s] <= 0) continue;
            learnt++;
            var name = Fixed(SkillNames[s], 13, Brushes.White, FontWeights.SemiBold);
            name.HorizontalAlignment = HorizontalAlignment.Center;
            var state = Fixed("", 12, Brushes.White);
            state.HorizontalAlignment = HorizontalAlignment.Center;
            var content = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { name, state } };
            var button = Flat(content, 12, new Thickness(6));
            button.Width = 128;
            button.Height = 66;
            button.Margin = new Thickness(5, 0, 5, 0);
            button.ToolTip = $"{SkillNames[s]} (niveau {run.Skills[s]}) : {SkillWhat(s)} Recharge {Cooldown(s, run.Skills[s])}.";
            var skill = s;
            button.Click += (_, _) => UseSkill(skill);
            row.Children.Add(button);
            _skillButtons.Add((s, button, name, state));
        }
        if (learnt < RogueMath.MaxSkills)
        {
            var grid = new Grid { Width = 128, Height = 66, Margin = new Thickness(5, 0, 5, 0) };
            grid.Children.Add(new Rectangle { Stroke = PaleFill, StrokeThickness = 2, StrokeDashArray = new DoubleCollection { 3, 2 }, RadiusX = 12, RadiusY = 12 });
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var a = Fixed("Emplacement libre", 13, PaleInk, FontWeights.SemiBold);
            a.HorizontalAlignment = HorizontalAlignment.Center;
            var b = Fixed($"après un boss ({learnt}/{RogueMath.MaxSkills})", 12, PaleInk);
            b.HorizontalAlignment = HorizontalAlignment.Center;
            text.Children.Add(a);
            text.Children.Add(b);
            grid.Children.Add(text);
            row.Children.Add(grid);
        }
        return row;
    }

    private FrameworkElement BuildGoldPanel(bool farm)
    {
        var panel = new StackPanel();
        _gold = Text("", 34, weight: FontWeights.Bold);
        panel.Children.Add(_gold);
        _goldLine = Text("", 13, "TextMutedBrush");
        panel.Children.Add(_goldLine);
        var (menaceRow, menaceLeft, menaceRight) = LabelRow();
        menaceRow.Margin = new Thickness(0, 12, 0, 5);
        menaceRow.ToolTip = "Chaque ennemi vaincu sur un farm rend tous les ennemis restants de la run un peu plus forts, boss compris.";
        _menaceLeft = menaceLeft;
        _menaceRight = menaceRight;
        panel.Children.Add(menaceRow);
        if (!farm)
        {
            menaceRight.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
            menaceRight.FontWeight = FontWeights.Normal;
            _menaceBar = new Bar(10, AccentFill);
            panel.Children.Add(_menaceBar.Track);
            return panel;
        }
        // The farm: the gauge, green → orange → red, and what the next enemy brings and costs.
        var right = new StackPanel { Orientation = Orientation.Horizontal };
        _gaugeDot = new Ellipse { Width = 11, Height = 11, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
        _gaugeText = Text("", 13, weight: FontWeights.SemiBold);
        right.Children.Add(_gaugeDot);
        right.Children.Add(_gaugeText);
        menaceRight.Visibility = Visibility.Collapsed;
        Grid.SetColumn(right, 1);
        menaceRow.Children.Add(right);
        _gaugeTrack = new Grid { Height = 16 };
        _gaugeTrack.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(8),
            Background = new LinearGradientBrush(new GradientStopCollection
            {
                new(LifeGreen.Color, 0), new(LifeGreen.Color, 0.22), new(GaugeOrange.Color, 0.5), new(GaugeRed.Color, 0.8), new(GaugeRed.Color, 1),
            }, 0),
        });
        _gaugeMarker = new Border { Width = 4, Height = 24, Background = Dark, CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, -4, 0, -4) };
        _gaugeTrack.Children.Add(_gaugeMarker);
        _gaugeTrack.SizeChanged += (_, _) => UpdateGauge();
        panel.Children.Add(_gaugeTrack);
        var ends = new Grid { Margin = new Thickness(0, 6, 0, 0) };
        foreach (var (text, align) in new[] { ("ça rapporte", HorizontalAlignment.Left), ("ça ralentit", HorizontalAlignment.Center), ("tu te fais rattraper", HorizontalAlignment.Right) })
        {
            var t = Text(text, 12, "TextMutedBrush");
            t.HorizontalAlignment = align;
            ends.Children.Add(t);
        }
        panel.Children.Add(ends);
        _gaugeAdvice = Text("", 13, weight: FontWeights.SemiBold);
        _gaugeAdvice.Margin = new Thickness(0, 8, 0, 0);
        panel.Children.Add(_gaugeAdvice);
        _nextEnemy = new TextBlock { FontSize = 13, TextWrapping = TextWrapping.Wrap, LineHeight = 20, Foreground = Ink };
        var box = new Border { Background = CreamTint, CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 10, 12, 10), Margin = new Thickness(0, 10, 0, 0), Child = _nextEnemy };
        panel.Children.Add(box);
        return panel;
    }

    // ------------------------------------------------------------------ the shop (Alliés / Améliorations / Compétences / Passifs)

    private FrameworkElement BuildShop()
    {
        var dock = new DockPanel();
        var seg = new Grid();
        var segBox = new Border { Background = CreamTint, CornerRadius = new CornerRadius(10), Padding = new Thickness(4), Margin = new Thickness(0, 0, 0, 10), Child = seg };
        var names = new[] { "Alliés", "Améliorations", "Compétences", "Passifs" };
        for (var i = 0; i < names.Length; i++)
        {
            seg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var label = new TextBlock { Text = names[i], FontSize = 13, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center };
            var tab = new Border { CornerRadius = new CornerRadius(7), Padding = new Thickness(2, 7, 2, 7), Child = label, Cursor = Cursors.Hand };
            var index = i;
            tab.MouseLeftButtonUp += (_, _) => { _sideTab = index; _sideKey = ""; RefreshSide(); };
            Grid.SetColumn(tab, i);
            seg.Children.Add(tab);
            _sideTabs.Add(tab);
        }
        DockPanel.SetDock(segBox, Dock.Top);
        dock.Children.Add(segBox);
        _sideContent = new ContentControl();
        dock.Children.Add(new ScrollViewer { Content = _sideContent, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        RefreshSide();
        return dock;
    }

    private string SideKey()
    {
        var run = _run!;
        return $"{_sideTab}|{RogueMath.AlliesOpen(run.Floor)}|{run.Passives.Count}|{string.Join(",", run.Skills)}|"
               + string.Join(",", _tools.Select(t => t.Index + ":" + t.IconPath.Length));
    }

    /// <summary>Rebuilds the shop's tab when what it lists changed, else only its numbers.</summary>
    private void RefreshSide()
    {
        if (_sideContent is null || _run is null) return;
        for (var i = 0; i < _sideTabs.Count; i++)
        {
            var on = i == _sideTab;
            _sideTabs[i].Background = on ? Brushes.White : Brushes.Transparent;
            ((TextBlock)_sideTabs[i].Child).Foreground = on ? Ink : PaleInk;
        }
        var key = SideKey();
        if (key != _sideKey)
        {
            _sideKey = key;
            _sideRefresh.Clear();
            _sideContent.Content = _sideTab switch
            {
                0 => BuildAllies(),
                1 => BuildUpgrades(),
                2 => BuildSkillList(),
                _ => BuildPassives(),
            };
        }
        foreach (var refresh in _sideRefresh) refresh();
    }

    private static Grid ShopRow(FrameworkElement? icon, out TextBlock name, out TextBlock sub)
    {
        var row = new Grid { Margin = new Thickness(0) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = icon is null ? new GridLength(0) : new GridLength(46) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        if (icon is not null) row.Children.Add(icon);
        var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        name = Text("", 14, weight: FontWeights.SemiBold);
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        name.TextWrapping = TextWrapping.NoWrap;
        names.Children.Add(name);
        sub = Text("", 12, "TextMutedBrush");
        names.Children.Add(sub);
        Grid.SetColumn(names, 1);
        row.Children.Add(names);
        return row;
    }

    private static Border Separated(UIElement row)
    {
        var b = new Border { Child = row, Padding = new Thickness(0, 8, 0, 8), BorderThickness = new Thickness(0, 0, 0, 1) };
        b.SetResourceReference(Border.BorderBrushProperty, "BorderStrongBrush");
        return b;
    }

    /// <summary>A price button: orange when affordable, pale otherwise.</summary>
    private (Button Button, TextBlock Label) PricePill(Action click)
    {
        var label = new TextBlock { FontSize = 13, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center };
        var pill = Flat(label, 9, new Thickness(10, 6, 10, 6));
        pill.MinWidth = 64;
        pill.VerticalAlignment = VerticalAlignment.Center;
        pill.Margin = new Thickness(8, 0, 0, 0);
        pill.Click += (_, _) => click();
        Grid.SetColumn(pill, 2);
        return (pill, label);
    }

    private void PaintPill(Button pill, TextBlock label, string text, bool can)
    {
        label.Text = text;
        pill.Background = can ? AccentFill : PaleFill;
        label.Foreground = can ? Brushes.White : PaleInk;
        pill.Cursor = can ? Cursors.Hand : Cursors.Arrow;
    }

    private FrameworkElement ToolIcon(LadderTool tool)
    {
        if (tool.IconPath.Length > 0 && Picture(tool.IconPath, 96) is { } bitmap)
            return new Border { Width = 38, Height = 38, CornerRadius = new CornerRadius(8), Background = new ImageBrush(bitmap) { Stretch = Stretch.UniformToFill }, HorizontalAlignment = HorizontalAlignment.Left };
        var letter = Text(tool.Name.Length > 0 ? tool.Name[..1].ToUpperInvariant() : "?", 16, weight: FontWeights.SemiBold);
        letter.HorizontalAlignment = HorizontalAlignment.Center;
        letter.VerticalAlignment = VerticalAlignment.Center;
        var b = new Border { Width = 38, Height = 38, CornerRadius = new CornerRadius(8), Child = letter, ToolTip = "Icône en préparation", HorizontalAlignment = HorizontalAlignment.Left };
        b.SetResourceReference(Border.BackgroundProperty, "Surface2Brush");
        return b;
    }

    private FrameworkElement BuildAllies()
    {
        var run = _run!;
        var list = new StackPanel();
        var open = RogueMath.AlliesOpen(run.Floor);
        var tools = _tools.Where(t => t.Index < RogueMath.AllyCount).OrderBy(t => t.Index).ToList();
        if (tools.Count == 0) list.Children.Add(Text("Les alliés sont en cours d'écriture…", 13, "TextMutedBrush"));
        foreach (var tool in tools)
        {
            var row = ShopRow(ToolIcon(tool), out var name, out var sub);
            name.Text = tool.Name;
            var index = tool.Index;
            var (pill, label) = PricePill(() => Buy(index));
            row.Children.Add(pill);
            list.Children.Add(Separated(row));
            if (index >= open)
            {
                var opensAt = RogueMath.TierOpensAt(index / RogueMath.AllyTierSize);
                row.Opacity = 0.8;
                pill.ToolTip = $"Se recrute à partir de l'étage {opensAt}.";
                _sideRefresh.Add(() =>
                {
                    sub.Text = $"{run.Owned[index]} · {F(RogueMath.AllyRate(index))} dégâts/s chacun";
                    PaintPill(pill, label, $"Étage {opensAt}", false);
                });
                continue;
            }
            pill.ToolTip = $"Recruter un de plus. À {string.Join(", ", RogueMath.AllyMilestones)} exemplaires, cet allié frappe deux fois plus fort (à chaque fois).";
            _sideRefresh.Add(() =>
            {
                var owned = run.Owned[index];
                var each = RogueMath.AllyRate(index) * RogueMath.AllyMilestoneMult(owned);
                var next = RogueMath.NextAllyMilestone(owned);
                sub.Text = $"{owned} · {F(each)} dégât{(each >= 2 ? "s" : "")}/s chacun" + (next > 0 ? $" · ×2 à {next}" : "");
                PaintPill(pill, label, F(run.Cost(index)), run.CanBuy(index));
            });
        }
        var share = Text("", 12.5, "TextMutedBrush");
        share.Margin = new Thickness(0, 8, 0, 0);
        share.TextWrapping = TextWrapping.Wrap;
        list.Children.Add(share);
        _sideRefresh.Add(() =>
        {
            var dps = _fight?.Combat.AllyDamagePerSecond(false) ?? run.AllyBase;
            share.Text = $"Tes alliés : {F(dps)} dégâts/s, et +{F(RogueMath.ClickShare * run.AllyBase)} à chacun de tes clics (et de l'auto-clic).";
        });
        if (LadderRepository.ToolCount(_tools) < Math.Min(RogueMath.AllyCount, open))
            list.Children.Add(Text("D'autres alliés sont en cours d'écriture…", 12.5, "TextMutedBrush"));

        var passives = Text("Passifs de la run", 13, weight: FontWeights.SemiBold);
        passives.Margin = new Thickness(0, 14, 0, 4);
        list.Children.Add(passives);
        list.Children.Add(TagCounts(run.Passives, "Aucun pour l'instant : tu en choisis un après chaque salle."));
        return list;
    }

    private FrameworkElement TagCounts(IList<int> passives, string empty)
    {
        var wrap = new WrapPanel();
        var counts = new int[RoguePassives.Tags];
        foreach (var id in passives) counts[RoguePassives.All[id].Tag]++;
        for (var t = 0; t < RoguePassives.Tags; t++)
            if (counts[t] > 0) wrap.Children.Add(Chip($"{RoguePassives.TagNames[t]} {counts[t]}", TagColours[t].Bg, TagColours[t].Ink));
        if (wrap.Children.Count == 0) wrap.Children.Add(Text(empty, 12.5, "TextMutedBrush"));
        return wrap;
    }

    private FrameworkElement BuildUpgrades()
    {
        var run = _run!;
        var list = new StackPanel();
        void Row(int option, string title, Func<string> what, string tip)
        {
            var row = ShopRow(null, out var name, out var sub);
            name.Text = title;
            var (pill, label) = PricePill(() => Buy(option));
            pill.ToolTip = tip;
            row.Children.Add(pill);
            list.Children.Add(Separated(row));
            _sideRefresh.Add(() => { sub.Text = what(); PaintPill(pill, label, F(run.Cost(option)), run.CanBuy(option)); });
        }
        Row(RogueRun.BuyClick, "Clic", () => $"Niveau {run.ClickLv} : {F(RogueMath.Click(run.ClickLv))} → {F(RogueMath.Click(run.ClickLv + 1))} par clic, plus une part des alliés",
            "Chaque clic frappe plus fort.");
        Row(RogueRun.BuyAuto, "Auto-clic", () => run.AutoLvNow == 0
                ? "Clique tout seul, 1 fois par seconde, là où tu le places sur l'image"
                : $"Niveau {run.AutoLvNow} : {N(run.AutoRateNow, "0.#")} clics/s · « Placer l'auto-clic » en haut",
            "Un clic automatique comme les tiens : posé dans la zone rose quand elle s'allume, il fait un coup critique.");
        Row(RogueRun.BuyCrit, "Points faibles", () => $"Un clic dans la zone rose : ×{N(run.CritMult, "0.#")} → ×{N(RogueMath.CritMultiplier(run.CritLv + 1), "0.#")}",
            "Les clics dans les zones roses frappent plus fort.");
        Row(RogueRun.BuyLife, "Vie max", () => $"{F(run.MaxLife)} → {F(RogueMath.MaxLife(run.LifeLv + 1))} (ta vie garde sa part)",
            "Plus de vie : ta barre grandit, elle ne se remplit pas.");
        var note = Text("Les achats comptent tout de suite, même en plein combat. Tout est perdu à la fin de la run.", 12.5, "TextMutedBrush");
        note.Margin = new Thickness(0, 10, 0, 0);
        list.Children.Add(note);
        return list;
    }

    private FrameworkElement BuildSkillList()
    {
        var run = _run!;
        var list = new StackPanel();
        for (var s = 0; s < RogueMath.Skills; s++)
        {
            var lv = run.Skills[s];
            var row = new StackPanel();
            var name = Text(lv > 0 ? $"{SkillNames[s]} · niveau {lv}" : SkillNames[s], 14, lv > 0 ? "TextBrush" : "TextMutedBrush", FontWeights.SemiBold);
            row.Children.Add(name);
            row.Children.Add(Text(SkillWhat(s) + (lv > 0 ? $" Recharge {Cooldown(s, lv)}." : ""), 12.5, "TextMutedBrush"));
            if (lv == 0) row.Children.Add(Text(run.SkillsHeld < RogueMath.MaxSkills ? "Pas encore apprise : une récompense de boss possible." : "Tes 4 emplacements sont pris : elle ne sera plus proposée.", 12.5, "TextMutedBrush"));
            list.Children.Add(Separated(row));
        }
        var note = Text($"Après chaque boss, tu choisis une compétence : une nouvelle, ou un niveau de plus (recharge plus courte). Tu en gardes {RogueMath.MaxSkills} au plus : une fois pleines, seuls des niveaux sont proposés.", 12.5, "TextMutedBrush");
        note.Margin = new Thickness(0, 10, 0, 0);
        list.Children.Add(note);
        return list;
    }

    private FrameworkElement BuildPassives()
    {
        var run = _run!;
        var list = new StackPanel();
        list.Children.Add(TagCounts(run.Passives, "Aucun passif pour l'instant : tu en choisis un après chaque salle."));
        foreach (var group in run.Passives.GroupBy(id => id))
        {
            var p = RoguePassives.All[group.Key];
            var row = new StackPanel();
            var title = new WrapPanel();
            var name = Fixed(p.Name + (group.Count() > 1 ? $" ×{group.Count()}" : ""), 14, RarityInk[p.Rarity], FontWeights.SemiBold);
            name.Margin = new Thickness(0, 0, 8, 0);
            title.Children.Add(name);
            title.Children.Add(Chip(RoguePassives.RarityNames[p.Rarity], CreamTint, RarityInk[p.Rarity]));
            title.Children.Add(Chip(RoguePassives.TagNames[p.Tag], TagColours[p.Tag].Bg, TagColours[p.Tag].Ink));
            row.Children.Add(title);
            row.Children.Add(Text(p.Text, 12.5, "TextMutedBrush"));
            list.Children.Add(Separated(row));
        }
        return list;
    }

    // ------------------------------------------------------------------ actions

    private void Buy(int option)
    {
        if (_run is null || !_run.Buy(option)) return;
        _fight?.Refresh();
        Save();
        RefreshSide();
        if (option == RogueRun.BuyAuto && _run.AutoLv == 1) { _shownKey = ""; Sync(); } // the « Placer l'auto-clic » button appears
    }

    private void UseSkill(int skill)
    {
        if (_fight is null || _fight.Finished) return;
        _events.Clear();
        if (_fight.UseSkill(skill, _events)) Handle(_events);
    }

    /// <summary>A click on the picture at `at` (0..1000 of its width and height).</summary>
    private void ClickAt(Point at)
    {
        if (_placing is not null) { _placing = LadderPrompts.ToggleZone(_placing, at.X, at.Y); _stageView?.ShowZones(_placing); PlacingInfo(); return; }
        if (_movingAuto && _run is not null)
        {
            var x = (int)Math.Clamp(Math.Round(at.X), 0, 1000);
            var y = (int)Math.Clamp(Math.Round(at.Y), 0, 1000);
            if (_movingSecond) { _run.Auto2X = x; _run.Auto2Y = y; }
            else { _run.AutoX = x; _run.AutoY = y; }
            _movingAuto = false;
            Save();
            _shownKey = "";
            Sync();
            return;
        }
        if (_fight is null || _fight.Finished || _stageView is null) return;
        var inZone = _zone is { } z && at.X >= z.X1 - 25 && at.X <= z.X2 + 25 && at.Y >= z.Y1 - 25 && at.Y <= z.Y2 + 25;
        _events.Clear();
        var (damage, crit) = _fight.Click(inZone, _events);
        if (damage > 0)
        {
            var p = _stageView.ToHost(at);
            Float(crit ? $"−{F(damage)} !" : $"−{F(damage)}", crit ? 26 : 18, crit ? PinkInk : AccentInk, p.X + 10, p.Y - 30);
        }
        else if (RoguePassives.Has(_fight.Combat.TraitMask, RoguePassives.Bouclier))
        {
            var p = _stageView.ToHost(at);
            Float("Paré", 16, PaleInk, p.X + 10, p.Y - 30);
        }
        Handle(_events);
    }

    private void Step(double dt)
    {
        if (_fight is null || _fight.Finished || _placing is not null || _movingAuto) return;
        _events.Clear();
        _fight.Tick(dt, _events);
        Handle(_events);
        AutoClicks(dt);
    }

    private void Handle(List<FightEvent> events)
    {
        if (_run is null) return;
        var over = false;
        foreach (var e in events.ToArray())
        {
            var size = _stageView?.Size ?? new Size(400, 400);
            switch (e.Kind)
            {
                case FightEvent.ZoneOn:
                    var zones = _zones.Count > 0 ? _zones : new List<(double, double, double, double)> { (400, 400, 600, 600) };
                    _zone = zones[Random.Shared.Next(zones.Count)];
                    break;
                case FightEvent.ZoneOff:
                    _zone = null;
                    break;
                case FightEvent.AllyStrike:
                    Float($"−{F(e.Amount)}", 14, PaleInk, size.Width * (0.15 + 0.7 * Random.Shared.NextDouble()), size.Height * (0.7 + 0.15 * Random.Shared.NextDouble()));
                    break;
                case FightEvent.Hit:
                    Float($"−{F(e.Amount)} vie", 18, HealthRed, size.Width * 0.08, size.Height * 0.85);
                    break;
                case FightEvent.Blocked:
                    Float("Bloqué !", 18, GreenInk, size.Width * 0.08, size.Height * 0.85);
                    break;
                case FightEvent.EnemyDown:
                    Float($"+{F(e.Amount)} {Currency}", 20, AccentInk, size.Width * 0.4, size.Height * 0.12);
                    Save();
                    break;
                case FightEvent.FarmKill:
                    Float($"+{F(e.Amount)} {Currency}", 20, AccentInk, size.Width * 0.4, size.Height * 0.12);
                    ShowFightPicture();
                    break;
                case FightEvent.Won:
                    // The boss beaten: its new version is revealed before the reward.
                    if (_fight is { Farming: false } && _run.Room == 2)
                        _reveal = (RoguePlan.FightStage(_run), RoguePlan.RevealStage(_run), RoguePlan.BossHidden(_run));
                    over = true;
                    break;
                case FightEvent.Died:
                    over = true;
                    break;
                case FightEvent.Revived:
                    Float("Phénix ! La vie revient", 24, RarityInk[RoguePassives.Legendary], size.Width * 0.3, size.Height * 0.4);
                    Save();
                    break;
            }
        }
        if (!over) return;
        _zone = null;
        SaveAndKick();
        Sync();
    }

    // ------------------------------------------------------------------ the auto-clicker

    private bool _movingAuto, _movingSecond;

    /// <summary>The lit weak point's centre (0..1000), for Viseur.</summary>
    private (int X, int Y)? LitCentre => _zone is { } z ? ((int)((z.X1 + z.X2) / 2), (int)((z.Y1 + z.Y2) / 2)) : null;

    /// <summary>The auto-clickers' clicks due: ordinary clicks at their places (two with Double main, on the lit weak
    /// point with Viseur), a crit when one sits in the lit weak point.</summary>
    private void AutoClicks(double dt)
    {
        if (_run is null || _fight is null || _stageView is null) return;
        var n = _fight.AutoDue(dt);
        for (var i = 0; i < n && !_fight.Finished; i++)
            foreach (var (sx, sy) in _fight.AutoSpots(LitCentre))
            {
                if (_fight.Finished) break;
                double x = sx, y = sy;
                var inZone = _zone is { } z && x >= z.X1 - 25 && x <= z.X2 + 25 && y >= z.Y1 - 25 && y <= z.Y2 + 25;
                _events.Clear();
                var (damage, crit) = _fight.Click(inZone, _events, auto: true);
                if (damage > 0)
                {
                    var p = _stageView.ToHost(new Point(x, y));
                    Float(crit ? $"−{F(damage)} !" : $"−{F(damage)}", crit ? 22 : 14, crit ? PinkInk : PaleInk, p.X + 14, p.Y - 26);
                }
                Handle(_events);
            }
    }

    /// <summary>The next click on the picture places the auto-clicker (`second`: Double main's), the fight waiting meanwhile.</summary>
    private void StartMovingAuto() => StartMovingAuto(false);

    private void StartMovingAuto(bool second)
    {
        if (_run is not { AutoLvNow: > 0 } || _placing is not null) return;
        _movingAuto = true;
        _movingSecond = second;
        if (_infoLine is not null) _infoLine.Text = second ? "Combat en pause · clique sur l'image là où le deuxième auto-clic doit frapper."
            : "Combat en pause · clique sur l'image là où l'auto-clic doit frapper.";
        _gameActions.Children.Clear();
        _gameActions.Children.Add(Action("Annuler", "SecondaryButtonStyle", () => { _movingAuto = false; _shownKey = ""; Sync(); }));
    }

    // ------------------------------------------------------------------ placing weak points by hand

    /// <summary>Pauses the fight and shows every weak point of the picture on screen; clicks add or remove them.</summary>
    private void StartPlacing()
    {
        if (_run is null || _stageView is null || _placing is not null) return;
        var farm = _run.Phase == RogueRun.Farm;
        var stage = farm ? RoguePlan.FarmStage(_run, _farmPicture < 0 ? 0 : _farmPicture) : RoguePlan.FightStage(_run);
        _placingShot = Shot(stage);
        if (_placingShot is null) return;
        _placing = LadderPrompts.Zones(_placingShot.Zones);
        _zone = null;
        _stageView.ShowZone(null, "", 0);
        _stageView.ShowZones(_placing);
        _gameActions.Children.Clear();
        _gameActions.Children.Add(Action("Enregistrer", "PrimaryButtonStyle", () => EndPlacing(true)));
        _gameActions.Children.Add(Action("Annuler", "SecondaryButtonStyle", () => EndPlacing(false)));
        PlacingInfo();
    }

    private void PlacingInfo()
    {
        if (_infoLine is null || _placing is null) return;
        _infoLine.Text = $"Combat en pause · clique sur l'image pour ajouter un point faible, sur un point rose pour l'enlever ({_placing.Count}/{LadderPrompts.ZonesMax}).";
    }

    private void EndPlacing(bool keep)
    {
        if (_placing is null) return;
        if (keep && _placing.Count == 0) { Confirm("Aucun point faible", "Garde au moins un point faible sur l'image.", "OK"); return; }
        if (keep && _placingShot is not null)
        {
            var json = LadderPrompts.CleanZones(_placing);
            _repo.ReplaceZones(_placingShot.Id, json);
            AkashicRecords.App.Sync.SyncService.Instance.RunSoon();
            ReloadRows();
            _zones = LadderPrompts.Zones(json);
        }
        _placing = null;
        _placingShot = null;
        _stageView?.ShowZones(null);
        _shownKey = "";
        Sync();
    }

    private void LeaveFarm()
    {
        if (_run is not { Phase: RogueRun.Farm }) return;
        _run.LeaveFarm();
        _notice = "";
        SaveAndKick();
        Sync();
    }

    /// <summary>The picture of the fight (the farm: the floor's enemies in turn) and its weak points.</summary>
    private void ShowFightPicture()
    {
        if (_run is null || _stageView is null) return;
        var farm = _run.Phase == RogueRun.Farm;
        int stage;
        if (farm)
        {
            var turn = _run.StayKills % 2;
            if (turn == _farmPicture && _stageView.Image.Source is not null) return;
            _farmPicture = turn;
            stage = RoguePlan.FarmStage(_run, _run.StayKills);
            if (Shot(stage) is null) stage = RoguePlan.FarmStage(_run, 0);
        }
        else stage = RoguePlan.FightStage(_run);
        var shot = Shot(stage);
        _zones = shot is null ? new() : LadderPrompts.Zones(shot.Zones);
        _stageView.SetSource(shot is null ? null : Picture(shot.ImagePath));
        _stageView.Shade.Visibility = !farm && RoguePlan.BossHidden(_run) ? Visibility.Visible : Visibility.Collapsed;
    }

    // ------------------------------------------------------------------ the live numbers (~30 times a second)

    private void Float(string text, double size, Brush brush, double x, double y)
    {
        if (_stageView is null) return;
        var label = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xE6, 0xFF, 0xFB, 0xF5)), CornerRadius = new CornerRadius(8), Padding = new Thickness(6, 0, 6, 1),
            Child = new TextBlock { Text = text, FontSize = size, FontWeight = FontWeights.ExtraBold, Foreground = brush },
            IsHitTestVisible = false,
        };
        Canvas.SetLeft(label, x);
        Canvas.SetTop(label, y);
        _stageView.Overlay.Children.Add(label);
        _floats.Add(new Floater { Element = label, Life = size >= 24 ? 1.1 : 0.9, Y = y, Vy = -46 });
        while (_floats.Count > 24) { _stageView.Overlay.Children.Remove(_floats[0].Element); _floats.RemoveAt(0); }
    }

    private void UpdateLive(double dt)
    {
        if (_run is null || _fight is null || _stageView is null) return;
        var run = _run;
        var fight = _fight;
        var farm = fight.Farming;

        for (var i = _floats.Count - 1; i >= 0; i--)
        {
            var f = _floats[i];
            f.Age += dt;
            f.Y += f.Vy * dt;
            Canvas.SetTop(f.Element, f.Y);
            f.Element.Opacity = Math.Clamp(2.0 - 2.0 * f.Age / f.Life, 0, 1);
            if (f.Age >= f.Life) { _stageView.Overlay.Children.Remove(f.Element); _floats.RemoveAt(i); }
        }

        _stageView.ShowAuto(run.AutoLvNow > 0 && _placing is null && _fight is not null
            ? _fight.AutoSpots(LitCentre).Select(s => new Point(s.X, s.Y)).ToList() : null);

        // The lit weak point (while the player places them, all of them are shown instead).
        if (_placing is not null) { }
        else if (_zone is { } z && fight.ZoneOn)
        {
            var left = fight.ZoneLeft;
            _stageView.ShowZone(z, $"Point faible ×{N(fight.Combat.Crit(), "0.#")}", left < 0.35 ? left / 0.35 : 1);
        }
        else _stageView.ShowZone(null, "", 0);

        // The enemy.
        if (_enemyName is not null && _enemyHp is not null && _enemyBar is not null)
        {
            if (farm)
            {
                var e = run.StayKills % 2;
                if (Shot(RoguePlan.FarmStage(run, run.StayKills)) is null) e = 0;
                var n = run.StayKills + 1;
                _enemyName.Text = $"{(EnemyName(run.Floor, e) is { Length: > 0 } en ? en : "Ennemi")} · {n}{(n == 1 ? "er" : "e")} ici";
            }
            else if (run.IsBoss) _enemyName.Text = $"{StageRow(run.Floor)?.Name ?? "Le boss"} — boss";
            else
            {
                var k = run.FightCount - run.Left + 1;
                _enemyName.Text = $"{(EnemyName(run.Floor, run.Room) is { Length: > 0 } en ? en : "Ennemi")} · ennemi {Math.Clamp(k, 1, run.FightCount)}/{run.FightCount}";
            }
            _enemyHp.Text = $"{F(fight.EnemyHealth)} / {F(fight.EnemyMax)}";
            _enemyBar.Set(fight.EnemyMax > 0 ? fight.EnemyHealth / fight.EnemyMax : 0);
        }

        // You.
        if (_lifeNumbers is not null && _lifeBar is not null && _infoLine is not null)
        {
            _lifeNumbers.Text = farm ? $"{F(run.Life)} / {F(run.MaxLife)} · +{N(RogueMath.FarmHeal * 100, "0")} % par ennemi" : $"{F(run.Life)} / {F(run.MaxLife)}";
            _lifeBar.Set(run.MaxLife > 0 ? run.Life / run.MaxLife : 0);
            _lifeBar.Fill.Background = run.Life < 0.3 * run.MaxLife && !farm ? GaugeRed : LifeGreen;
            var c = fight.Combat;
            if (farm) _infoLine.Text = c.PowerArmed ? "Coup puissant armé : clique !" : "Personne ne te frappe ici. Tes alliés continuent même quand tu n'es pas là.";
            else
            {
                var parts = new List<string> { $"{(run.IsBoss ? "Le boss" : "L'ennemi")} frappe dans {N(fight.HitIn, "0.0")} s" };
                if (c.BlockCharges > 0) parts.Add($"Bouclier : {c.BlockCharges} coup{(c.BlockCharges > 1 ? "s" : "")} bloqué{(c.BlockCharges > 1 ? "s" : "")}");
                if (c.Shield > 0.5) parts.Add($"protection {F(c.Shield)}");
                if (c.PowerArmed) parts.Add("Coup puissant armé : clique !");
                if (c.EnemyShield > 0) parts.Add($"son bouclier : {F(c.EnemyShield)}");
                if (c.CounterArmed) parts.Add("Contre-coup prêt : clique !");
                if (c.LootArmed) parts.Add("Butin : le prochain ennemi rapporte plus");
                _infoLine.Text = string.Join(" · ", parts);
            }
            foreach (var (skill, button, name, state) in _skillButtons)
            {
                var ready = c.SkillReadyNow(skill);
                var wait = Math.Max(0, c.SkillReady[skill] - c.Time);
                string text;
                if (skill == RogueMath.SkillShield && c.BlockCharges > 0) text = $"actif · {c.BlockCharges} coups";
                else if (skill == RogueMath.SkillFrenzy && c.Time < c.FrenzyUntil) text = $"actif · {N(c.FrenzyUntil - c.Time, "0")} s";
                else if (skill == RogueMath.SkillPowerStrike && c.PowerArmed) text = "armé : clique !";
                else if (skill == RogueMath.SkillOverdrive && c.Time < c.OverdriveUntil) text = $"actif · {N(c.OverdriveUntil - c.Time, "0")} s";
                else if (skill == RogueMath.SkillCommand && c.Time < c.CommandUntil) text = $"actif · {N(c.CommandUntil - c.Time, "0")} s";
                else if (skill == RogueMath.SkillLoot && c.LootArmed) text = "armé";
                else if (skill == RogueMath.SkillCounter) text = c.CounterArmed ? "prêt : clique !" : $"{c.CounterCount} / {RogueMath.CounterHits} coups";
                else text = ready ? $"{SkillShort(skill)} · prêt" : Seconds(wait);
                state.Text = text;
                var lit = ready || skill == RogueMath.SkillCounter && c.CounterArmed;
                button.Background = lit ? AccentFill : PaleFill;
                name.Foreground = state.Foreground = lit ? Brushes.White : PaleInk;
            }
        }

        // Gold and Menace.
        if (_gold is not null && _goldLine is not null && _menaceLeft is not null && _menaceRight is not null)
        {
            _gold.Text = F(run.Gold);
            var allies = fight.Combat.AllyDamagePerSecond(false);
            _goldLine.Text = farm
                ? $"{Currency} · +{F(run.FarmGoldNow)} par ennemi · alliés {F(allies)} dégâts/s"
                : $"{Currency} · tes alliés font {F(allies)} dégâts/s · clic {F(fight.Combat.ClickValue())}";
            _menaceLeft.Text = farm ? $"Menace ×{N(run.Menace, "0.00")}" : "Menace";
            _menaceRight.Text = run.FarmKills == 0 ? "×1,00 · pas encore de farm"
                : $"×{N(run.Menace, "0.00")} · {run.FarmKills} ennemi{(run.FarmKills > 1 ? "s" : "")} farmé{(run.FarmKills > 1 ? "s" : "")}";
            _menaceBar?.Set(Math.Log(run.Menace) / Math.Log(4));
            if (farm) UpdateGauge();
        }

        _sideAge += dt;
        if (_sideAge >= 0.2 || dt == 0) { _sideAge = 0; RefreshSide(); }
    }

    private void UpdateGauge()
    {
        if (_run is null || _gaugeTrack is null || _gaugeMarker is null || _gaugeText is null || _gaugeDot is null || _gaugeAdvice is null || _nextEnemy is null) return;
        var run = _run;
        var r = run.GaugeRatio;
        var level = RogueMath.Gauge(r);
        // green third: ratio 3+ → 1; orange third: 1 → 0.5; red third: 0.5 → 0.
        double pos = level switch
        {
            0 => (1 - Math.Min(1, (r - RogueMath.GaugeGreen) / 2)) / 3,
            1 => 1.0 / 3 + (RogueMath.GaugeGreen - r) / (RogueMath.GaugeGreen - RogueMath.GaugeOrange) / 3,
            _ => 2.0 / 3 + Math.Min(1, (RogueMath.GaugeOrange - r) / RogueMath.GaugeOrange) / 3,
        };
        if (!double.IsFinite(pos)) pos = 0;
        _gaugeMarker.Margin = new Thickness(Math.Max(0, Math.Clamp(pos, 0, 1) * _gaugeTrack.ActualWidth - 2), -4, 0, -4);
        _gaugeText.Text = level switch { 0 => "ça rapporte", 1 => "ça ralentit", _ => "tu te fais rattraper" };
        _gaugeDot.Fill = level switch { 0 => LifeGreen, 1 => GaugeOrange, _ => GaugeRed };
        _gaugeAdvice.Text = level switch
        {
            0 => "Rester ici rapporte encore.",
            1 => "Ça ralentit : pense à continuer.",
            _ => "Les ennemis te rattrapent : continue vers l'étage suivant.",
        };
        var heal = Math.Min(RogueMath.FarmHealAmount(run.MaxLife), Math.Max(0, run.MaxLife - run.Life));
        var missing = Math.Max(0, run.MaxLife - run.Life);
        _nextEnemy.Inlines.Clear();
        _nextEnemy.Inlines.Add(new System.Windows.Documents.Run("Le prochain ennemi ici :\n") { FontWeight = FontWeights.Bold });
        _nextEnemy.Inlines.Add(new System.Windows.Documents.Run(heal > 0
            ? $"+ {F(heal)} vie (encore {F(missing)} à récupérer)\n"
            : "+ 0 vie (ta vie est pleine)\n"));
        _nextEnemy.Inlines.Add(new System.Windows.Documents.Run($"+ {F(run.FarmGoldNow)} {Currency}\n"));
        _nextEnemy.Inlines.Add(new System.Windows.Documents.Run($"− tous les ennemis restants plus forts (+{N((RogueMath.MenaceStep - 1) * 100, "0.#")} %), boss compris")
            { Foreground = HealthRed });
    }

    // ------------------------------------------------------------------ the scripted player of the headless check

    /// <summary>One quarter second of play as the smoke test's scripted player: 4 clicks a second (half the pink zones
    /// caught), every skill when ready, buys whatever it can.</summary>
    internal void AutoStep(Random rng)
    {
        if (_fight is null || _fight.Finished || _run is null || _screen is not (Screen.Fight or Screen.Farm)) return;
        Step(0.25);
        if (_fight is null || _fight.Finished || _run.Phase is not (RogueRun.Fight or RogueRun.Farm)) return;
        if (_fight.ZoneOn && _zone is { } z && rng.NextDouble() < 0.5) ClickAt(new Point((z.X1 + z.X2) / 2, (z.Y1 + z.Y2) / 2));
        else
        {
            var p = new Point(150 + rng.NextDouble() * 700, 150 + rng.NextDouble() * 700);
            if (_zone is { } zz && p.X >= zz.X1 - 30 && p.X <= zz.X2 + 30 && p.Y >= zz.Y1 - 30 && p.Y <= zz.Y2 + 30) p = new Point(30, 30);
            ClickAt(p);
        }
        if (_fight is null || _fight.Finished) return;
        if (!_fight.Farming)
        {
            foreach (var s in new[] { RogueMath.SkillPowerStrike, RogueMath.SkillFrenzy, RogueMath.SkillShield }) UseSkill(s);
            if (_run.Life < _run.MaxLife * 0.9) UseSkill(RogueMath.SkillSecondWind);
        }
        if (_fight is null || _fight.Finished) return;
        var bought = false;
        foreach (var o in new[] { RogueRun.BuyLife, RogueRun.BuyClick }.Concat(Enumerable.Range(0, RogueMath.AlliesOpen(_run.Floor)).Reverse()))
            while (_run.Buy(o)) bought = true;
        if (bought) { _fight.Refresh(); Save(); }
    }

    internal bool ZoneVisibleForCheck => _zone is not null && _fight is { ZoneOn: true };

    // ------------------------------------------------------------------ the clickable picture

    /// <summary>
    /// The fight's picture with its overlay (pink zone, floating numbers). A left click attacks; the wheel zooms around
    /// the cursor (up to ×4) and a right drag moves the zoomed picture, overlay included, so it zooms and pans like every
    /// large picture of the app without taking the left click away.
    /// </summary>
    private sealed class PictureStage
    {
        public readonly Border Viewport = new() { ClipToBounds = true, Background = Brushes.Transparent };
        public readonly Grid Host = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Background = Brushes.Transparent, Cursor = Cursors.Hand };
        public readonly Image Image = new() { Stretch = Stretch.Fill };
        public readonly Canvas Overlay = new() { IsHitTestVisible = false, ClipToBounds = false };
        /// <summary>Floor 1's boss: its own picture as a dark silhouette until it is beaten.</summary>
        public readonly Border Shade = new() { Background = new SolidColorBrush(Color.FromArgb(0xD8, 0x0A, 0x08, 0x07)), IsHitTestVisible = false, Visibility = Visibility.Collapsed };
        private readonly Ellipse _zone = new()
        {
            Stroke = Pink, StrokeThickness = 4, Fill = new SolidColorBrush(Color.FromArgb(0x38, 0xFF, 0x3D, 0x9A)), Visibility = Visibility.Collapsed,
            Effect = new DropShadowEffect { Color = Color.FromRgb(0xFF, 0x3D, 0x9A), BlurRadius = 26, ShadowDepth = 0, Opacity = 0.9 },
        };
        private readonly Border _tag = new() { Background = PinkInk, CornerRadius = new CornerRadius(10), Padding = new Thickness(8, 1, 8, 2), Visibility = Visibility.Collapsed };
        private readonly TextBlock _tagText = new() { FontSize = 12, FontWeight = FontWeights.Bold, Foreground = Brushes.White };
        private readonly MatrixTransform _transform = new();
        private double _scale = 1;
        private Vector _offset;
        private Point? _dragFrom;
        private Vector _dragOffset;

        public event Action<Point>? Clicked;

        public PictureStage()
        {
            RenderOptions.SetBitmapScalingMode(Image, BitmapScalingMode.HighQuality);
            _tag.Child = _tagText;
            Host.Children.Add(Image);
            Host.Children.Add(Shade);
            Host.Children.Add(Overlay);
            Overlay.Children.Add(_zone);
            Overlay.Children.Add(_tag);
            Host.RenderTransform = _transform;
            Viewport.Child = Host;
            Viewport.ToolTip = "Clique sur l'ennemi ; dans la zone rose, c'est un coup critique. Molette : zoom · clic droit glissé : déplacer.";
            ToolTipService.SetInitialShowDelay(Viewport, 1500);
            Viewport.SizeChanged += (_, _) => Fit();
            Host.MouseLeftButtonDown += (_, e) =>
            {
                var p = e.GetPosition(Host);
                if (Host.ActualWidth > 0 && Host.ActualHeight > 0)
                    Clicked?.Invoke(new Point(p.X / Host.ActualWidth * 1000, p.Y / Host.ActualHeight * 1000));
                e.Handled = true;
            };
            Viewport.MouseWheel += (_, e) =>
            {
                ZoomAt(e.GetPosition(Viewport), _scale * Math.Pow(1.2, e.Delta / 120.0));
                e.Handled = true;
            };
            Viewport.MouseRightButtonDown += (_, e) =>
            {
                _dragFrom = e.GetPosition(Viewport);
                _dragOffset = _offset;
                Viewport.CaptureMouse();
                e.Handled = true;
            };
            Viewport.MouseMove += (_, e) =>
            {
                if (_dragFrom is not { } from || e.RightButton != MouseButtonState.Pressed) return;
                _offset = _dragOffset + (e.GetPosition(Viewport) - from);
                Apply();
            };
            Viewport.MouseRightButtonUp += (_, e) =>
            {
                _dragFrom = null;
                Viewport.ReleaseMouseCapture();
                e.Handled = true;
            };
        }

        public Size Size => new(Host.Width is > 0 ? Host.Width : 400, Host.Height is > 0 ? Host.Height : 400);

        public void SetSource(ImageSource? source)
        {
            Image.Source = source;
            Fit();
        }

        /// <summary>The largest picture that fits, its aspect kept.</summary>
        private void Fit()
        {
            var aspect = Image.Source is BitmapSource b && b.PixelHeight > 0 ? b.PixelWidth / (double)b.PixelHeight : 1;
            var vw = Viewport.ActualWidth;
            var vh = Viewport.ActualHeight;
            if (vw <= 0 || vh <= 0) return;
            var w = Math.Min(vw, vh * aspect);
            Host.Width = Overlay.Width = w;
            Host.Height = Overlay.Height = w / aspect;
            Apply();
        }

        /// <summary>A point in 0..1000 as a point of the (unzoomed) picture.</summary>
        public Point ToHost(Point at) => new(at.X / 1000 * Size.Width, at.Y / 1000 * Size.Height);

        private readonly List<Ellipse> _placed = new();
        private readonly List<Grid> _autos = new();
        private readonly List<Point> _autoShown = new();
        private (double X1, double Y1, double X2, double Y2)? _zoneShown;
        private string _labelShown = "";
        private double _opacityShown = -1;
        private Size _autoSize, _zoneSize;

        /// <summary>The auto-clickers' marks at `spots` (0..1000), or none. Called every frame: only a change touches
        /// the marks (no effect on them either), so a still screen costs no redraw.</summary>
        public void ShowAuto(IReadOnlyList<Point>? spots)
        {
            var count = spots?.Count ?? 0;
            if (Size == _autoSize && count == _autoShown.Count && (count == 0 || spots!.SequenceEqual(_autoShown))) return;
            _autoSize = Size;
            _autoShown.Clear();
            if (spots is not null) _autoShown.AddRange(spots);
            while (_autos.Count < count)
            {
                // A target: a dark outline (no blur effect: it cost a redraw every frame), two rings, a red centre, a cross.
                var mark = new Grid { Width = 36, Height = 36, IsHitTestVisible = false };
                var red = new SolidColorBrush(Color.FromRgb(0xE5, 0x39, 0x35));
                mark.Children.Add(new Ellipse { Width = 35, Height = 35, Stroke = new SolidColorBrush(Color.FromArgb(0x99, 0, 0, 0)), StrokeThickness = 3 });
                mark.Children.Add(new Ellipse { Width = 30, Height = 30, Stroke = Brushes.White, StrokeThickness = 3, Fill = new SolidColorBrush(Color.FromArgb(0x40, 0, 0, 0)) });
                mark.Children.Add(new Ellipse { Width = 16, Height = 16, Stroke = red, StrokeThickness = 3 });
                mark.Children.Add(new Ellipse { Width = 5, Height = 5, Fill = red });
                mark.Children.Add(new Line { X1 = 18, Y1 = 0, X2 = 18, Y2 = 9, Stroke = Brushes.White, StrokeThickness = 2 });
                mark.Children.Add(new Line { X1 = 18, Y1 = 27, X2 = 18, Y2 = 36, Stroke = Brushes.White, StrokeThickness = 2 });
                mark.Children.Add(new Line { X1 = 0, Y1 = 18, X2 = 9, Y2 = 18, Stroke = Brushes.White, StrokeThickness = 2 });
                mark.Children.Add(new Line { X1 = 27, Y1 = 18, X2 = 36, Y2 = 18, Stroke = Brushes.White, StrokeThickness = 2 });
                Overlay.Children.Add(mark);
                _autos.Add(mark);
            }
            for (var i = 0; i < _autos.Count; i++)
            {
                if (i >= count) { _autos[i].Visibility = Visibility.Collapsed; continue; }
                var p = ToHost(spots![i]);
                Canvas.SetLeft(_autos[i], p.X - 18);
                Canvas.SetTop(_autos[i], p.Y - 18);
                _autos[i].Visibility = Visibility.Visible;
            }
        }

        /// <summary>Every weak point at once (while the player places them), or none.</summary>
        public void ShowZones(IReadOnlyList<(double X1, double Y1, double X2, double Y2)>? zones)
        {
            foreach (var e in _placed) Overlay.Children.Remove(e);
            _placed.Clear();
            Host.Cursor = zones is null ? Cursors.Hand : Cursors.Cross;
            if (zones is null) return;
            foreach (var z in zones)
            {
                var a = ToHost(new Point(z.X1, z.Y1));
                var b = ToHost(new Point(z.X2, z.Y2));
                var e = new Ellipse { Stroke = Pink, StrokeThickness = 3, Fill = new SolidColorBrush(Color.FromArgb(0x50, 0xFF, 0x3D, 0x9A)), Width = Math.Max(16, b.X - a.X), Height = Math.Max(16, b.Y - a.Y) };
                Canvas.SetLeft(e, a.X);
                Canvas.SetTop(e, a.Y);
                Overlay.Children.Add(e);
                _placed.Add(e);
            }
        }

        public void ShowZone((double X1, double Y1, double X2, double Y2)? zone, string label, double opacity)
        {
            // Called every frame: nothing is touched while it shows the same (its glow is costly to redraw).
            opacity = Math.Round(opacity, 2);
            if (Size == _zoneSize && zone == _zoneShown && label == _labelShown && opacity == _opacityShown) return;
            _zoneSize = Size;
            _zoneShown = zone; _labelShown = label; _opacityShown = opacity;
            if (zone is not { } z)
            {
                _zone.Visibility = _tag.Visibility = Visibility.Collapsed;
                return;
            }
            var a = ToHost(new Point(z.X1, z.Y1));
            var b = ToHost(new Point(z.X2, z.Y2));
            _zone.Width = Math.Max(24, b.X - a.X);
            _zone.Height = Math.Max(24, b.Y - a.Y);
            Canvas.SetLeft(_zone, a.X);
            Canvas.SetTop(_zone, a.Y);
            _tagText.Text = label;
            _tag.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Canvas.SetLeft(_tag, a.X + _zone.Width / 2 - _tag.DesiredSize.Width / 2);
            Canvas.SetTop(_tag, a.Y - _tag.DesiredSize.Height - 4);
            _zone.Opacity = _tag.Opacity = opacity;
            _zone.Visibility = _tag.Visibility = Visibility.Visible;
        }

        private Vector LayoutOffset => new((Viewport.ActualWidth - Size.Width) / 2, (Viewport.ActualHeight - Size.Height) / 2);

        private void ZoomAt(Point p, double scale)
        {
            scale = Math.Clamp(scale, 1, 4);
            var o = LayoutOffset;
            var q = new Point((p.X - o.X - _offset.X) / _scale, (p.Y - o.Y - _offset.Y) / _scale);
            _scale = scale;
            _offset = new Vector(p.X - o.X - scale * q.X, p.Y - o.Y - scale * q.Y);
            Apply();
        }

        private static double Clamp1(double offset, double layout, double size, double view) =>
            size <= view ? (view - size) / 2 - layout : Math.Clamp(offset, view - size - layout, -layout);

        private void Apply()
        {
            var o = LayoutOffset;
            _offset = new Vector(Clamp1(_offset.X, o.X, Size.Width * _scale, Viewport.ActualWidth), Clamp1(_offset.Y, o.Y, Size.Height * _scale, Viewport.ActualHeight));
            _transform.Matrix = new Matrix(_scale, 0, 0, _scale, _offset.X, _offset.Y);
        }
    }
}
