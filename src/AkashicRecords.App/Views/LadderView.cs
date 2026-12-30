using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AkashicRecords.App.Sync;
using AkashicRecords.Domain;
using AkashicRecords.Infrastructure.Configuration;
using AkashicRecords.Infrastructure.Persistence;

namespace AkashicRecords.App.Views;

/// <summary>
/// « Jeux » (profile slot only): the roguelike clicker (docs/ladder-rogue/RULES.md). The run is <see cref="RogueRun"/>
/// (saved as the game's state), the live fight <see cref="RogueFight"/>, the AI work <see cref="LadderWorker"/>, the
/// rows <see cref="LadderRepository"/>. Screens on the « Partie » tab: the setup (no run), the preparation (the fight's
/// picture is not made yet), the fight, the pick of a passive, the boss's reward, the farm, the end of a run; the
/// « Base » tab keeps every picture won. Split in partial files: .Fight (fight and farm), .Choice (pick, reward,
/// end), .Gallery. Nouveau: the Photos personality; Classique: the app's usual brushes and styles.
/// </summary>
public sealed partial class LadderView : UserControl, Themes.IStyledSection
{
    /// <summary>Test hook: how fast the farm's time away counts (1 in normal play).</summary>
    internal static double Speed { get; set; } = 1.0;

    private static readonly TimeSpan KickEvery = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan FarmSaveEvery = TimeSpan.FromSeconds(5);

    private enum Screen { None, Setup, Preparing, Fight, Pick, Reward, Farm, End }

    private readonly AppConfig _config;
    private readonly Themes.SectionStyler _styler;
    private readonly Border _root = new();
    private readonly ContentControl _body = new();
    private readonly ToggleButton _gameTab = new() { Content = "Étages" };
    private readonly ToggleButton _conquestTab = new() { Content = "Conquête" };
    private readonly ToggleButton _chessTab = new() { Content = "Échecs" };
    private readonly ToggleButton _auctionTab = new() { Content = "Enchères" };
    private readonly ToggleButton _baseTab = new() { Content = "Base" };
    private readonly StackPanel _gameActions = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _workLine = new() { FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 520 };
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(33) };
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly LadderRepository _repo = new(new SqliteConnectionFactory());
    private readonly Dictionary<string, BitmapImage> _pictures = new(StringComparer.OrdinalIgnoreCase);

    private LadderGame? _game;
    private RogueRun? _run;
    private List<LadderStage> _stages = new();
    private List<LadderTool> _tools = new();
    private List<LadderShot> _shots = new();
    private bool _setupAgain; // « Nouvelle partie » asked while a run exists
    private bool _oldGame;    // the current game is an older idle game (no longer playable)
    private DateTime _kickedAt = DateTime.MinValue;
    private DateTime _savedAt = DateTime.UtcNow;
    private double _lastTick;
    private Screen _screen = Screen.None;
    private string _shownKey = "";
    private string _notice = ""; // « Pendant ton absence : … » (the farm while away)

    public LadderView(AppConfig config)
    {
        _config = config;
        _styler = new Themes.SectionStyler(_root, Themes.RedesignTheme.Section.Photos, config);
        Content = _root;
        Focusable = true;

        var header = new DockPanel { Margin = new Thickness(24, 18, 24, 6), LastChildFill = false };
        var title = new TextBlock { Text = "Jeux", FontSize = 24, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 20, 0) };
        title.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        header.Children.Add(title);
        foreach (var tab in new[] { _gameTab, _conquestTab, _chessTab, _auctionTab, _baseTab })
        {
            tab.SetResourceReference(StyleProperty, "NavButtonStyle");
            tab.Margin = new Thickness(0, 0, 6, 0);
            tab.VerticalAlignment = VerticalAlignment.Center;
            header.Children.Add(tab);
        }
        _gameTab.IsChecked = true;
        _gameTab.Click += (_, _) => { _conquest = _chess = _auction = _base = false; ShowTab(); };
        _conquestTab.Click += (_, _) => { _conquest = true; _chess = _auction = _base = false; ShowTab(); LadderWorker.Instance.Kick(); };
        _chessTab.Click += (_, _) => { _conquest = _auction = _base = false; _chess = true; ShowTab(); LadderWorker.Instance.Kick(); };
        _auctionTab.Click += (_, _) => { _conquest = _chess = _auShop = _base = false; _auction = true; ShowTab(); LadderWorker.Instance.Kick(); };
        _baseTab.Click += (_, _) => { _conquest = _chess = _auction = false; OpenBase(byGame: _bsByGame, page: 0); };
        DockPanel.SetDock(_gameActions, Dock.Right);
        header.Children.Add(_gameActions);
        // What the game is preparing in the background, on every screen (« Écriture des 15 étages… »), or nothing.
        _workLine.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        header.Children.Add(_workLine);

        var layout = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        layout.Children.Add(header);
        _body.Margin = new Thickness(24, 0, 24, 20);
        layout.Children.Add(_body);
        _root.Child = layout;

        _timer.Tick += (_, _) => OnTimer();
        Loaded += (_, _) =>
        {
            ApplySectionStyle();
            LadderWorker.Instance.Changed += OnWorkerChanged;
            ShowWork();
            Load();
            ShowTab();
            _lastTick = _clock.Elapsed.TotalSeconds;
            _timer.Start();
        };
        Unloaded += (_, _) =>
        {
            _timer.Stop();
            StopBoard();
            StopChess();
            StopAuction();
            LadderWorker.Instance.Changed -= OnWorkerChanged;
            Save();
        };
    }

    // ------------------------------------------------------------------ style and small builders

    public bool OwnsPage => _styler.IsNew;

    public void ApplyAppStyle()
    {
        if (ApplySectionStyle()) ShowTab();
    }

    private bool ApplySectionStyle()
    {
        var changed = _styler.Apply();
        _root.Background = _styler.IsNew ? _styler.Brush("Rd.Page") : Brushes.Transparent;
        return changed;
    }

    private static SolidColorBrush Rgb(uint rgb)
    {
        var b = new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
        b.Freeze();
        return b;
    }

    // Game colours (the same in both themes; every text colour here reads at 4.5:1 or more on its background).
    private static readonly SolidColorBrush Pink = Rgb(0xFF3D9A);       // the crit zone (shape only)
    private static readonly SolidColorBrush PinkInk = Rgb(0xC2185B);    // pink for text and labels
    private static readonly SolidColorBrush HealthRed = Rgb(0x8E2F3A);
    private static readonly SolidColorBrush LifeGreen = Rgb(0x3E8A5C);
    private static readonly SolidColorBrush TrackBrush = Rgb(0xEFE6DC);
    private static readonly SolidColorBrush GaugeOrange = Rgb(0xD99A2B);
    private static readonly SolidColorBrush GaugeRed = Rgb(0xC0392B);
    private static readonly SolidColorBrush AccentFill = Rgb(0xB05E17);
    private static readonly SolidColorBrush AccentInk = Rgb(0x8D4B0F);
    private static readonly SolidColorBrush PaleFill = Rgb(0xE6DCD1);
    private static readonly SolidColorBrush PaleInk = Rgb(0x5E5145);
    private static readonly SolidColorBrush Cream = Rgb(0xFFFBF5);
    private static readonly SolidColorBrush CreamTint = Rgb(0xF4ECE3);
    private static readonly SolidColorBrush Ink = Rgb(0x2B2118);
    private static readonly SolidColorBrush Backdrop = Rgb(0x4A433D);
    private static readonly SolidColorBrush OnBackdrop = Rgb(0xEDE6DF);
    private static readonly SolidColorBrush[] RarityInk = { Rgb(0x5E5145), Rgb(0x2D63A8), Rgb(0x7A3DB0), Rgb(0x9A5B00) };
    private static readonly (SolidColorBrush Bg, SolidColorBrush Ink)[] TagColours =
    {
        (Rgb(0xE7E4F7), Rgb(0x3F3590)), (Rgb(0xFCE1EE), Rgb(0xA0124F)), (Rgb(0xE2F1E7), Rgb(0x23633A)), (Rgb(0xE3EDF7), Rgb(0x24527F)),
        (Rgb(0xF3E9D6), Rgb(0x6E4A0E)), (Rgb(0xF7E6D6), Rgb(0x8A430B)), (Rgb(0xF9E0DC), Rgb(0x93261A)), (Rgb(0xECE2F5), Rgb(0x5B2E8A)),
    };

    private static TextBlock Text(string text, double size = 14, string brush = "TextBrush", FontWeight? weight = null)
    {
        var t = new TextBlock { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap, FontWeight = weight ?? FontWeights.Normal };
        t.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return t;
    }

    private static TextBlock Fixed(string text, double size, Brush brush, FontWeight? weight = null)
    {
        return new TextBlock { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap, FontWeight = weight ?? FontWeights.Normal, Foreground = brush };
    }

    private static Button Action(string label, string style, Action click)
    {
        var b = new Button { Content = label, Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(14, 6, 14, 6), MinHeight = 34 };
        b.SetResourceReference(StyleProperty, style);
        b.Click += (_, _) => click();
        return b;
    }

    private static Border Card(UIElement child, Thickness? padding = null)
    {
        var b = new Border { Child = child, Padding = padding ?? new Thickness(18), CornerRadius = new CornerRadius(12) };
        b.SetResourceReference(StyleProperty, "CardBorderStyle");
        return b;
    }

    private static TextBox Field(bool multiline)
    {
        var t = new TextBox
        {
            AcceptsReturn = false, TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap, MinHeight = multiline ? 58 : 34,
            Padding = new Thickness(8, 6, 8, 6), Margin = new Thickness(0, 4, 0, 14), FontSize = 14, VerticalContentAlignment = VerticalAlignment.Top,
        };
        t.SetResourceReference(StyleProperty, "DarkTextBoxStyle");
        return t;
    }

    /// <summary>A button drawn as a flat rounded box (its Background, its content), a little lighter under the mouse.</summary>
    private static Button Flat(object content, double radius, Thickness padding)
    {
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(radius));
        border.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        border.SetBinding(Border.BorderBrushProperty, new System.Windows.Data.Binding("BorderBrush") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        border.SetBinding(Border.BorderThicknessProperty, new System.Windows.Data.Binding("BorderThickness") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        border.SetBinding(Border.PaddingProperty, new System.Windows.Data.Binding("Padding") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetBinding(ContentPresenter.HorizontalAlignmentProperty, new System.Windows.Data.Binding("HorizontalContentAlignment") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        presenter.SetBinding(ContentPresenter.VerticalAlignmentProperty, new System.Windows.Data.Binding("VerticalContentAlignment") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        border.AppendChild(presenter);
        var template = new ControlTemplate(typeof(Button)) { VisualTree = border };
        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(UIElement.OpacityProperty, 0.88));
        template.Triggers.Add(hover);
        return new Button
        {
            Template = template, Content = content, Padding = padding, Cursor = Cursors.Hand, BorderThickness = new Thickness(0),
            BorderBrush = Brushes.Transparent, Focusable = false, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
    }

    /// <summary>A small coloured label (a tag, a trait).</summary>
    private static Border Chip(string text, Brush bg, Brush ink, string? tip = null)
    {
        var b = new Border
        {
            Background = bg, CornerRadius = new CornerRadius(8), Padding = new Thickness(8, 2, 8, 3), Margin = new Thickness(0, 2, 6, 2),
            Child = new TextBlock { Text = text, FontSize = 12, FontWeight = FontWeights.Bold, Foreground = ink },
        };
        if (tip is not null) { b.ToolTip = tip; ToolTipService.SetInitialShowDelay(b, 150); }
        return b;
    }

    /// <summary>A progress bar: a rounded track and its fill, set as a share (0..1).</summary>
    private sealed class Bar
    {
        public readonly Border Track = new() { CornerRadius = new CornerRadius(7), ClipToBounds = true };
        public readonly Border Fill = new() { HorizontalAlignment = HorizontalAlignment.Left, CornerRadius = new CornerRadius(7) };
        private double _share;

        public Bar(double height, Brush fill)
        {
            Track.Height = height;
            Track.Background = TrackBrush;
            Track.CornerRadius = new CornerRadius(height / 2);
            Fill.CornerRadius = new CornerRadius(height / 2);
            Fill.Background = fill;
            Track.Child = Fill;
            Track.SizeChanged += (_, _) => Apply();
        }

        public void Set(double share)
        {
            _share = double.IsFinite(share) ? Math.Clamp(share, 0, 1) : 0;
            Apply();
        }

        private void Apply() => Fill.Width = Math.Max(0, Track.ActualWidth * _share);
    }

    /// <summary>A label line above a bar: name on the left, numbers on the right.</summary>
    private static (Grid Row, TextBlock Left, TextBlock Right) LabelRow(double size = 13)
    {
        var row = new Grid { Margin = new Thickness(0, 0, 0, 5) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var left = Text("", size, weight: FontWeights.SemiBold);
        left.TextTrimming = TextTrimming.CharacterEllipsis;
        left.TextWrapping = TextWrapping.NoWrap;
        var right = Text("", size, weight: FontWeights.SemiBold);
        right.Margin = new Thickness(12, 0, 0, 0);
        Grid.SetColumn(right, 1);
        row.Children.Add(left);
        row.Children.Add(right);
        return (row, left, right);
    }

    private static string F(double v) => LadderMath.Format(v);

    private BitmapImage? Picture(string relative, int decodeWidth = 0)
    {
        var key = relative + "|" + decodeWidth;
        if (_pictures.TryGetValue(key, out var cached)) return cached;
        try
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            if (decodeWidth > 0) bitmap.DecodePixelWidth = decodeWidth;
            MediaImage.SetSource(bitmap, MediaStorage.ResolveFullPath(relative));
            bitmap.EndInit();
            bitmap.Freeze();
            return _pictures[key] = bitmap;
        }
        catch (Exception) { return null; }
    }

    // ------------------------------------------------------------------ data

    private string Currency => _game is { Currency.Length: > 0 } g ? g.Currency : "or";

    private void Load()
    {
        _game = _repo.Current();
        _run = _game is null ? null : RogueRun.FromJson(_game.State);
        _oldGame = _game is not null && _run is null;
        ResetFight();
        ReloadRows();
        if (_run is not null)
        {
            // The farm went on while nobody was there (allies alone, never hurt); a fight waits.
            var gold = _run.Gold;
            var kills = _run.CatchUp(DateTime.UtcNow, Speed);
            if (kills > 0) _notice = $"Pendant ton absence : {kills} {(kills == 1 ? "ennemi vaincu" : "ennemis vaincus")}, +{F(_run.Gold - gold)} {Currency}";
            Save();
        }
        LadderWorker.Instance.Kick();
    }

    private void ReloadRows()
    {
        if (_game is null || _run is null) { _stages = new(); _tools = new(); _shots = new(); return; }
        if (TakeStoredRun()) return;
        if (_repo.Game(_game.Id) is { } fresh) _game.Currency = fresh.Currency; // the worker may have named the currency
        _stages = _repo.Stages(_game.Id, _run.RunIndex);
        _tools = _repo.Tools(_game.Id);
        _shots = _repo.Shots(_game.Id, _run.RunIndex);
    }

    private void Save()
    {
        if (_game is null || _run is null) return;
        try
        {
            _run.AsOf = DateTime.UtcNow;
            if (!_repo.SaveRun(_game.Id, _run)) TakeStoredRun();
        }
        catch (Exception) { /* the next save tries again */ }
        _savedAt = DateTime.UtcNow;
    }

    /// <summary>The stored run is further than the one on screen (played on the phone, brought by the sync): the screen
    /// takes it, and never writes the older one over it.</summary>
    private bool TakeStoredRun()
    {
        if (_game is null || _run is null || _repo.Game(_game.Id) is not { } stored || RogueRun.FromJson(stored.State) is not { } there
            || !RogueRun.IsAhead(there, _run)) return false;
        _run = there;
        _notice = "Partie reprise là où tu l'as laissée sur l'autre appareil.";
        ResetFight();
        _stages = _repo.Stages(_game.Id, _run.RunIndex);
        _tools = _repo.Tools(_game.Id);
        _shots = _repo.Shots(_game.Id, _run.RunIndex);
        _shownKey = "";
        Dispatcher.InvokeAsync(Sync);
        return true;
    }

    /// <summary>Saved, then the worker told: the run moved (a floor, a phase), what it makes next may change.</summary>
    private void SaveAndKick()
    {
        Save();
        _kickedAt = DateTime.UtcNow;
        LadderWorker.Instance.Kick();
    }

    private List<(int Stage, bool HasZones)> ShotKeys => _shots.Select(s => (s.Stage, s.Zones.Length > 0)).ToList();

    private bool Ready => _run is not null && RoguePlan.FightReady(_run, ShotKeys, LadderRepository.ToolCount(_tools));

    private LadderStage? StageRow(int floor) => _stages.FirstOrDefault(s => s.Position == floor);

    private LadderShot? Shot(int stage) => _shots.FirstOrDefault(s => s.Stage == stage);

    private string EnemyName(int floor, int e) =>
        StageRow(floor) is { } row ? LadderPrompts.Enemies(row.Enemies)[e].Name : "";

    /// <summary>The header's line: what is being prepared now, why it waits, or the last failure; empty when idle.</summary>
    private void ShowWork()
    {
        var worker = LadderWorker.Instance;
        var text = worker.Error is { } error ? "⚠ " + error
            : worker.Status.Length == 0 ? ""
            : worker.Running && ComfyUi.Instance.Busy && !ComfyUi.Instance.HeldByBackground
                ? "⟳ " + worker.Status + " (après une autre demande en cours)"
                : (worker.Running ? "⟳ " : "") + worker.Status;
        _workLine.Text = text;
        _workLine.ToolTip = text.Length > 0 ? text : null;
    }

    private void OnWorkerChanged() => Dispatcher.InvokeAsync(() =>
    {
        if (!IsLoaded) return;
        ShowWork();
        ReloadRows();
        if (_conquest) { RefreshConquest(); return; }
        if (_chess) { RefreshChess(); return; }
        if (_auction) { RefreshAuction(); return; }
        if (_base)
        {
            if (_bsPage == 2 && _bsPicked is null && _meet is null) ShowTab(); // lines just written
            return;
        }
        Sync();
        if (_screen == Screen.Preparing) RefreshPreparation();
    });

    // ------------------------------------------------------------------ screens

    private Screen Wanted()
    {
        if (_game is null || _run is null || _setupAgain) return Screen.Setup;
        return _run.Phase switch
        {
            RogueRun.Pick => Screen.Pick,
            RogueRun.Reward => Screen.Reward,
            RogueRun.Dead or RogueRun.Won => Screen.End,
            RogueRun.Farm => Ready ? Screen.Farm : Screen.Preparing,
            _ => Ready ? Screen.Fight : Screen.Preparing,
        };
    }

    private string KeyOf(Screen screen) => _run is null ? screen.ToString()
        : $"{screen}|{_run.RunIndex}|{_run.Floor}|{_run.Room}|{_run.Phase}|{string.Join(",", _run.Offer)}|{_reveal is not null}";

    /// <summary>Shows the screen the run is at, rebuilt only when it changed.</summary>
    private void Sync()
    {
        if (_conquest || _chess || _auction || _base) return;
        var wanted = Wanted();
        var key = KeyOf(wanted);
        if (key == _shownKey) return;
        ShowTab();
    }

    private void ShowTab()
    {
        _gameTab.IsChecked = !_conquest && !_chess && !_auction && !_base;
        _chessTab.IsChecked = _chess;
        _conquestTab.IsChecked = _conquest;
        _auctionTab.IsChecked = _auction;
        SettleBase();
        _baseTab.IsChecked = _base;
        LadderWorker.Instance.ConquestFirst = _conquest;
        LadderWorker.Instance.ChessFirst = _chess;
        LadderWorker.Instance.AuctionFirst = _auction;
        _gameActions.Children.Clear();
        ClearLive();
        StopBoard();
        StopChess();
        StopAuction();
        if (_conquest)
        {
            _screen = Screen.None;
            _shownKey = "";
            _body.Content = BuildConquest();
            return;
        }
        if (_chess)
        {
            _screen = Screen.None;
            _shownKey = "";
            _body.Content = BuildChess();
            return;
        }
        if (_auction)
        {
            _screen = Screen.None;
            _shownKey = "";
            _body.Content = BuildAuction();
            return;
        }
        if (_base)
        {
            _screen = Screen.None;
            _shownKey = "";
            _body.Content = BuildBase();
            return;
        }
        _screen = Wanted();
        _shownKey = KeyOf(_screen);
        if (_screen != Screen.Setup)
        {
            if (_screen is Screen.Fight or Screen.Farm)
            {
                var place = Action("Points faibles…", "SecondaryButtonStyle", StartPlacing);
                place.ToolTip = "Met le combat en pause pour placer toi-même les points faibles de cette image (clic : ajouter, clic sur un point : enlever).";
                _gameActions.Children.Add(place);
                if (_run is { AutoLvNow: > 0 })
                {
                    var auto = Action("Placer l'auto-clic", "SecondaryButtonStyle", StartMovingAuto);
                    auto.ToolTip = "Le prochain clic sur l'image dit où l'auto-clic frappe.";
                    _gameActions.Children.Add(auto);
                    if (_run.Has(RogueLegends.DoubleMain))
                    {
                        var second = Action("Placer l'auto-clic 2", "SecondaryButtonStyle", () => StartMovingAuto(true));
                        second.ToolTip = "Double main : le prochain clic sur l'image dit où le deuxième auto-clic frappe.";
                        _gameActions.Children.Add(second);
                    }
                }
            }
            if (_run is { Over: false })
                _gameActions.Children.Add(Action("Abandonner la run", "SecondaryButtonStyle", AskAbandon));
            if (_run is not null)
            {
                var export = Action("Exporter les stats", "SecondaryButtonStyle", ExportStats);
                export.ToolTip = "Montre les statistiques de la run et des runs finies (dégâts, soins, or, temps, build par étage) en JSON, à copier.";
                _gameActions.Children.Add(export);
            }
            _gameActions.Children.Add(Action("Nouvelle partie", "SecondaryButtonStyle", AskNewGame));
        }
        _body.Content = _reveal is not null && _screen is Screen.Reward or Screen.End ? BuildReveal() : _screen switch
        {
            Screen.Setup => BuildSetup(),
            Screen.Preparing => BuildPreparation(),
            Screen.Fight => BuildFight(farm: false),
            Screen.Farm => BuildFight(farm: true),
            Screen.Pick => BuildPick(),
            Screen.Reward => BuildReward(),
            _ => BuildEnd(),
        };
        if (_screen == Screen.Preparing) RefreshPreparation();
    }

    private void AskAbandon()
    {
        if (_run is null || _run.Over) return;
        if (!Confirm("Abandonner la run ?", "La run s'arrête ici, comme une défaite : or, alliés, améliorations et passifs sont perdus. " +
                                            "Les images atteintes restent dans ta base.", "Abandonner")) return;
        _run.Died();
        ResetFight();
        SaveAndKick();
        ShowTab();
    }

    private void AskNewGame()
    {
        if (_run is { Over: false } && !Confirm("Commencer une nouvelle partie ?",
                "La run en cours s'arrête. Ses images restent dans ta base.", "Nouvelle partie")) return;
        _setupAgain = true;
        ShowTab();
    }

    /// <summary>A yes / no question in the app's look; true for the primary button.</summary>
    private bool Confirm(string title, string text, string primary)
    {
        var body = Text(text, 13.5);
        return ThemedDialog.Show(this, _styler.Applied, title, body, primary);
    }

    // ------------------------------------------------------------------ setup

    private UIElement BuildSetup()
    {
        var panel = new StackPanel();
        panel.Children.Add(Text("Nouvelle partie", 20, weight: FontWeights.SemiBold));
        // The conquest, the chess and the auction ask for the same things, without allies nor weak points.
        var conquest = _conquest || _chess || _auction;
        var intro = Text(_auction ? AuctionIntro : _chess
            ? "Une série de cinq niveaux, avec une image cachée chacun, de plus en plus riche. Joue aux échecs contre l'ordi : chaque pièce prise en découvre un bout, " +
              "le mat la gagne. Quand il te prend une pièce, il peut garder une image de ta collection en otage ; bats-le pour la récupérer."
            : conquest
            ? "Cinq tableaux cachent chacun une image, de plus en plus riche. Trace un trait depuis le bord et reviens au bord : le morceau découpé est à toi. " +
              "À 75 %, l'image est gagnée. Si une tache touche ton trait avant, tu perds une vie ; tu en as trois. Tu gardes toujours les images et les pièces gagnées."
            : "Grimpe 15 étages en cliquant sur les ennemis et sur leurs points faibles, recrute des alliés qui frappent pour toi, " +
                         "choisis des bonus. Si ta vie tombe à zéro, la run s'arrête et tout repart de l'étage 1 ; les images atteintes restent dans ta base.",
                         13, "TextMutedBrush");
        intro.Margin = new Thickness(0, 6, 0, 18);
        panel.Children.Add(intro);
        if (!conquest && _oldGame && !_setupAgain)
        {
            var old = Text("Ta partie précédente utilisait l'ancien jeu, qui ne se joue plus : ses images restent dans ta base.", 13, "AccentBrush");
            old.Margin = new Thickness(0, -8, 0, 16);
            panel.Children.Add(old);
        }

        var presetsAt = panel.Children.Count; // the saved games go here, once the fields they fill exist
        panel.Children.Add(Text("Ce que montrent les images : un sujet et comment il évolue", 13, weight: FontWeights.SemiBold));
        var subject = Field(multiline: true);
        subject.ToolTip = "Par exemple : un gâteau, du simple biscuit à la pièce montée de concours";
        panel.Children.Add(subject);
        panel.Children.Add(BuildPlace());
        panel.Children.Add(BuildPerson());
        panel.Children.Add(BuildCriteria());
        panel.Children.Add(BuildFixed());
        var themeLabel = Text("Thème des alliés", 13, weight: FontWeights.SemiBold);
        panel.Children.Add(themeLabel);
        var theme = Field(multiline: true);
        theme.ToolTip = "Par exemple : cuisine, de la petite cuillère au grand chef";
        panel.Children.Add(theme);
        var hintLabel = Text("Points faibles (facultatif : vide, l'IA choisit)", 13, weight: FontWeights.SemiBold);
        panel.Children.Add(hintLabel);
        var hint = Field(multiline: false);
        hint.ToolTip = "Par exemple : les poignées des ustensiles";
        panel.Children.Add(hint);
        if (conquest) foreach (var unused in new UIElement[] { themeLabel, theme, hintLabel, hint }) unused.Visibility = Visibility.Collapsed;
        if (conquest) { if ((_auction ? _auGame : _chess ? _chGame : _cqGame) is { } last) FillSubject(subject, last.Subject); }
        else if (_game is not null && !_oldGame) { FillSubject(subject, _game.Subject); theme.Text = _game.ToolTheme; hint.Text = _run?.Hint ?? ""; }
        if (_setupKeep is { } kept) { FillSubject(subject, kept.Item1); (theme.Text, hint.Text) = (kept.Item2, kept.Item3); _setupKeep = null; }

        var hints = Text(conquest ? "Chaque partie a ses propres images, avec une variante tirée au sort (une saison, une époque, un lieu…)." : "Chaque run a ses 15 images : toutes dessinées à partir de ta phrase, chacune sous un autre angle, " +
                         "avec une variante tirée au sort (une saison, une époque, un lieu…). Elles sont de plus en plus riches : très simples au début, spectaculaires à la fin. Les zones roses sont les points faibles : un clic dedans fait bien plus mal.",
                         12.5, "TextMutedBrush");
        hints.Margin = new Thickness(0, 0, 0, 14);
        panel.Children.Add(hints);

        var error = Text("", 13, "AccentBrush");
        bool Incomplete() => subject.Text.Trim().Length < 3 || (!conquest && theme.Text.Trim().Length < 3);
        var asked = conquest ? "Écris ce que montrent les images" : "Écris le sujet des images et le thème des alliés";
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        var start = Action("Commencer", "PrimaryButtonStyle", () =>
        {
            if (Incomplete()) { error.Text = asked + "."; return; }
            if (HalfCriterion) { error.Text = HalfCriterionText; return; }
            if (_auction) StartAuction(FullSubject(subject));
            else if (_chess) StartChess(FullSubject(subject));
            else if (conquest) StartConquest(FullSubject(subject));
            else StartRun(FullSubject(subject), theme.Text, hint.Text);
        });
        start.Margin = new Thickness(0);
        buttons.Children.Add(start);
        buttons.Children.Add(Action("Enregistrer ces réglages", "SecondaryButtonStyle", () =>
        {
            if (Incomplete()) { error.Text = asked + " avant d'enregistrer."; return; }
            if (HalfCriterion) { error.Text = HalfCriterionText; return; }
            var full = FullSubject(subject);
            var name = ThemedDialog.AskText(this, _styler.Applied, "Enregistrer la partie", "Nom (le même nom remplace l'ancienne)",
                _presetName.Length > 0 ? _presetName : PresetName(subject.Text));
            if (string.IsNullOrWhiteSpace(name)) return;
            _repo.SavePreset(name, full, theme.Text, hint.Text);
            _presetName = name.Trim();
            _setupKeep = (full, theme.Text, hint.Text);
            ShowTab();
        }));
        if (_auction ? _auSetup : _chess ? _chSetup : conquest ? _cqSetup : _setupAgain)
            buttons.Children.Add(Action("Annuler", "SecondaryButtonStyle", () =>
            {
                if (_auction) _auSetup = false; else if (_chess) _chSetup = false; else if (conquest) _cqSetup = false; else _setupAgain = false;
                ShowTab();
            }));
        panel.Children.Add(buttons);
        error.Margin = new Thickness(0, 10, 0, 0);
        panel.Children.Add(error);

        var card = Card(panel, new Thickness(28));
        card.MaxWidth = 680;
        card.HorizontalAlignment = HorizontalAlignment.Center;
        card.VerticalAlignment = VerticalAlignment.Top;
        card.Margin = new Thickness(0, 12, 0, 0);
        panel.Children.Insert(presetsAt, BuildPresets(subject, theme, hint));
        SetupFields = (subject, theme, hint);
        return new ScrollViewer { Content = card, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    // ---- « Le lieu » : where every picture happens (LadderCriteria.PlaceOf)

    private TextBox? _place;

    private string FullSubject(TextBox subject) => LadderCriteria.WithFixed(LadderCriteria.WithPlace(LadderCriteria.Join(subject.Text, Criteria(), PeopleTexts()), _place!.Text), _fixed!.Text);

    private static string Everywhere(bool auction, bool conquest, bool chess) => auction ? "sur toutes les images" : conquest ? "sur tous les tableaux" : chess ? "à tous les niveaux" : "à tous les étages";

    private UIElement BuildPlace()
    {
        var box = new StackPanel();
        box.Children.Add(Text("Où ça se passe, pareil " + Everywhere(_auction, _conquest, _chess) + " (facultatif)", 13, weight: FontWeights.SemiBold));
        var note = Text("Un lieu précis ou un type de lieu, avec deux ou trois détails : l'image n'en sort jamais, et la variante tirée au sort n'en change que l'ambiance. Vide : l'IA invente un lieu par image.", 12.5, "TextMutedBrush");
        note.Margin = new Thickness(0, 2, 0, 4);
        box.Children.Add(note);
        _place = Field(multiline: false);
        TextHint.SetText(_place, "un vieux phare, murs de pierre ronds, escalier en colimaçon");
        box.Children.Add(_place);
        return box;
    }

    // ---- « Ce qui ne change pas » : what keeps the same look in every picture (LadderCriteria.FixedOf)

    private TextBox? _fixed;

    private UIElement BuildFixed()
    {
        var box = new StackPanel();
        box.Children.Add(Text("Ce qui ne change pas, pareil " + Everywhere(_auction, _conquest, _chess) + " (facultatif)", 13, weight: FontWeights.SemiBold));
        var note = Text("Ce qui garde la même couleur, la même forme et la même matière pendant que le reste évolue. Sans détail de ta part, l'IA en choisit un et s'y tient.", 12.5, "TextMutedBrush");
        note.Margin = new Thickness(0, 2, 0, 4);
        box.Children.Add(note);
        _fixed = Field(multiline: false);
        TextHint.SetText(_fixed, "le tronc de l'arbre, son écorce brune");
        box.Children.Add(_fixed);
        return box;
    }

    // ---- « Les personnes » : none at first, added one by one, each with ready-made traits (off at first) and the player's own words

    private readonly List<PersonBlock> _people = [];
    private StackPanel? _peopleBox;
    private Button? _addPerson;

    private string[] PeopleTexts() => _people.Select(p => p.Text).ToArray();

    private UIElement BuildPerson()
    {
        _people.Clear();
        var box = new StackPanel { Margin = new Thickness(0, 0, 0, 14) };
        box.Children.Add(Text("Qui est dans l'image, pareil " + Everywhere(_auction, _conquest, _chess) + " (facultatif)", 13, weight: FontWeights.SemiBold));
        var note = Text("Décris ici qui est dans l'image : ta phrase garde la scène. Sans rien ici, ta phrase ou un style décide seul.", 12.5, "TextMutedBrush");
        note.Margin = new Thickness(0, 2, 0, 8);
        box.Children.Add(note);
        _peopleBox = new StackPanel();
        box.Children.Add(_peopleBox);
        _addPerson = Action("+ Décrire la personne", "SecondaryButtonStyle", () => AddPerson(""));
        _addPerson.Margin = new Thickness(0);
        _addPerson.HorizontalAlignment = HorizontalAlignment.Left;
        box.Children.Add(_addPerson);
        return box;
    }

    private void FillPeople(string text)
    {
        _people.Clear();
        _peopleBox!.Children.Clear();
        foreach (var person in LadderCriteria.People(text)) AddPerson(person);
        _addPerson!.Visibility = Visibility.Visible;
        NumberPeople();
    }

    private void AddPerson(string person)
    {
        var block = new PersonBlock(person);
        block.Remove.Click += (_, _) =>
        {
            _people.Remove(block);
            _peopleBox!.Children.Remove(block.Panel);
            NumberPeople();
        };
        _people.Add(block);
        _peopleBox!.Children.Add(block.Panel);
        NumberPeople();
    }

    private void NumberPeople()
    {
        for (var i = 0; i < _people.Count; i++) _people[i].Title.Text = _people.Count == 1 ? "La personne" : "Personne " + (i + 1);
        _addPerson!.Content = _people.Count == 0 ? "+ Décrire la personne" : "+ Ajouter une autre personne";
        _addPerson!.Visibility = _people.Count >= LadderCriteria.MaxPeople ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>One person's fields: a pill per kind of trait (filled when one is on), under them the choices of the open
    /// kind (a second click turns one off), then the player's own words.</summary>
    private sealed class PersonBlock
    {
        private readonly string[] _traits;
        private readonly WrapPanel _kinds = new(), _choices = new() { Margin = new Thickness(14, 0, 0, 0) };
        private readonly TextBox _own, _character;
        private int _open = -1; // the kind whose choices are shown, -1 = none

        public StackPanel Panel { get; } = new() { Margin = new Thickness(0, 0, 0, 4) };
        public TextBlock Title { get; } = LadderView.Text("", 13, weight: FontWeights.SemiBold);
        public Button Remove { get; } = Action("✕", "SecondaryButtonStyle", () => { });
        public string Text => LadderCriteria.PersonOf(_traits, _own.Text, _character.Text);

        public PersonBlock(string person)
        {
            (_traits, var own) = LadderCriteria.PersonParts(person);
            var head = new DockPanel { Margin = new Thickness(0, 0, 0, 6), LastChildFill = false };
            Title.VerticalAlignment = VerticalAlignment.Center;
            Remove.ToolTip = "Enlever cette personne";
            DockPanel.SetDock(Remove, Dock.Right);
            head.Children.Add(Title);
            head.Children.Add(Remove);
            Panel.Children.Add(head);
            Panel.Children.Add(LadderView.Text("Personnage ou personne connue", 12.5, "TextMutedBrush"));
            _character = Field(multiline: false);
            _character.Text = LadderCriteria.CharacterOf(person);
            TextHint.SetText(_character, "Tracer d'Overwatch");
            _character.ToolTip = "Son nom, et l'œuvre d'où il vient. Le nom d'un de tes styles marche aussi.";
            Panel.Children.Add(_character);
            Panel.Children.Add(_kinds);
            Panel.Children.Add(_choices);
            _own = Field(multiline: false);
            _own.Text = own;
            TextHint.SetText(_own, "grain de beauté sur la joue, chapeau pointu noir");
            Panel.Children.Add(_own);
            Draw();
        }

        public void Open(int kind) { _open = kind; Draw(); }

        private Button Pill(string label, bool on, Action click)
        {
            var pill = Action(label, on ? "PrimaryButtonStyle" : "SecondaryButtonStyle", click);
            pill.Margin = new Thickness(0, 0, 8, 8);
            return pill;
        }

        private void Draw()
        {
            _kinds.Children.Clear();
            _choices.Children.Clear();
            for (var i = 0; i < LadderCriteria.PersonKinds.Length; i++)
            {
                var kind = i;
                var name = LadderCriteria.PersonKinds[i].Name;
                var on = _traits[i].Length > 0;
                var pill = Pill((on ? _traits[i] : name) + (_open == i ? " ▴" : " ▾"), on, () => Open(_open == kind ? -1 : kind));
                pill.ToolTip = name;
                _kinds.Children.Add(pill);
            }
            if (_open < 0) return;
            foreach (var choice in LadderCriteria.PersonKinds[_open].Choices)
                _choices.Children.Add(Pill(choice, _traits[_open] == choice, () =>
                {
                    _traits[_open] = _traits[_open] == choice ? "" : choice;
                    Open(-1);
                }));
        }
    }

    // ---- « Ce qui évolue » : the player's criteria, one row each (from → to)

    private readonly List<(TextBox From, TextBox To)> _criteria = [];
    private StackPanel? _criteriaRows;
    private Button? _addCriterion;
    private const string HalfCriterionText = "Une ligne de « Ce qui évolue » n'a que la moitié : écris le départ et l'arrivée, ou enlève-la.";

    private IEnumerable<(string From, string To)> Criteria() => _criteria.Select(c => (c.From.Text, c.To.Text));

    private bool HalfCriterion => Criteria().Any(c => c.From.Trim().Length == 0 != (c.To.Trim().Length == 0));

    private UIElement BuildCriteria()
    {
        _criteria.Clear();
        var box = new StackPanel { Margin = new Thickness(0, 0, 0, 14) };
        box.Children.Add(Text("Ce qui évolue en plus, " + (_auction ? "du rang D au rang S" : _conquest ? "du premier au dernier tableau" : _chess ? "du niveau 1 au niveau 5" : "de l'étage 1 à l'étage 15") + " (facultatif)", 13, weight: FontWeights.SemiBold));
        _criteriaRows = new StackPanel { Margin = new Thickness(0, 4, 0, 0) };
        box.Children.Add(_criteriaRows);
        _addCriterion = Action("+ Ajouter", "SecondaryButtonStyle", () => AddCriterion("", "").Focus());
        _addCriterion.Margin = new Thickness(0);
        _addCriterion.HorizontalAlignment = HorizontalAlignment.Left;
        box.Children.Add(_addCriterion);
        AddCriterion("", "");
        return box;
    }

    /// <summary>One more row; returns its first field.</summary>
    internal TextBox AddCriterion(string from, string to)
    {
        var row = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        foreach (var width in new[] { new GridLength(1, GridUnitType.Star), GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto })
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        TextBox End(string text, string sample, int column)
        {
            var field = Field(multiline: false);
            field.Margin = new Thickness(0);
            field.Text = text;
            TextHint.SetText(field, sample);
            Grid.SetColumn(field, column);
            row.Children.Add(field);
            return field;
        }
        var first = End(from, "pas de sourire", 0);
        var arrow = Text("→", 15, "TextMutedBrush");
        arrow.Margin = new Thickness(10, 0, 10, 0);
        arrow.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(arrow, 1);
        row.Children.Add(arrow);
        var last = End(to, "souriante", 2);
        var pair = (first, last);
        var remove = Action("✕", "SecondaryButtonStyle", () =>
        {
            _criteria.Remove(pair);
            _criteriaRows!.Children.Remove(row);
            _addCriterion!.Visibility = Visibility.Visible;
        });
        remove.ToolTip = "Enlever cette ligne";
        Grid.SetColumn(remove, 3);
        row.Children.Add(remove);
        _criteria.Add(pair);
        _criteriaRows!.Children.Add(row);
        _addCriterion!.Visibility = _criteria.Count >= LadderCriteria.Max ? Visibility.Collapsed : Visibility.Visible;
        return first;
    }

    // A stored subject back into the fields: its sentence, and one row per criterion (an empty one when it has none).
    private void FillSubject(TextBox subject, string text)
    {
        var (sentence, criteria) = LadderCriteria.Split(text);
        subject.Text = sentence;
        _place!.Text = LadderCriteria.PlaceOf(text);
        _fixed!.Text = LadderCriteria.FixedOf(text);
        FillPeople(text);
        _criteria.Clear();
        _criteriaRows!.Children.Clear();
        foreach (var (from, to) in criteria) AddCriterion(from, to);
        if (criteria.Count == 0) AddCriterion("", "");
    }

    private string _presetName = ""; // the saved game last filled in or saved (its name is offered again)
    private (string, string, string)? _setupKeep; // what the fields held, kept across the setup's rebuild

    /// <summary>A name for new settings: the subject's first words.</summary>
    private static string PresetName(string subject)
    {
        var words = subject.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var name = string.Join(' ', words.Take(5)).TrimEnd(',', '.', ';', ':');
        return name.Length > 0 ? char.ToUpper(name[0]) + name[1..] : "";
    }

    /// <summary>« Parties enregistrées »: each saved game plays in one click, fills the fields (its name), or goes.</summary>
    private UIElement BuildPresets(TextBox subject, TextBox theme, TextBox hint)
    {
        var box = new StackPanel { Margin = new Thickness(0, 0, 0, 18) };
        var presets = _repo.Presets();
        if (presets.Count == 0) return box;
        box.Children.Add(Text("Parties enregistrées", 13, weight: FontWeights.SemiBold));
        var note = Text("Jouer lance la partie telle quelle ; un clic sur le nom remplit les champs, pour la changer avant.", 12.5, "TextMutedBrush");
        note.Margin = new Thickness(0, 2, 0, 8);
        box.Children.Add(note);
        foreach (var p in presets)
        {
            var row = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var words = new StackPanel();
            words.Children.Add(Text(p.Name, 14, weight: FontWeights.SemiBold));
            var what = Text(LadderCriteria.Line(p.Subject) + (_conquest || _chess || _auction || p.ToolTheme.Length == 0 ? "" : " · alliés : " + p.ToolTheme) + (!_conquest && !_chess && !_auction && p.Hint.Length > 0 ? " · points faibles : " + p.Hint : ""), 12, "TextMutedBrush");
            what.TextTrimming = TextTrimming.CharacterEllipsis;
            what.TextWrapping = TextWrapping.NoWrap;
            words.Children.Add(what);
            var fill = Flat(words, 8, new Thickness(10, 6, 10, 6));
            fill.Background = Brushes.Transparent;
            fill.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            fill.Cursor = System.Windows.Input.Cursors.Hand;
            fill.ToolTip = "Remplir les champs avec cette partie";
            void Fill() { FillSubject(subject, p.Subject); theme.Text = p.ToolTheme; hint.Text = p.Hint; _presetName = p.Name; }
            fill.Click += (_, _) => Fill();
            row.Children.Add(fill);
            var play = Action("Jouer", "PrimaryButtonStyle", () =>
            {
                if (_auction) StartAuction(p.Subject);
                else if (_chess) StartChess(p.Subject);
                else if (_conquest) StartConquest(p.Subject);
                else if (p.ToolTheme.Trim().Length < 3) { Fill(); theme.Focus(); } // saved from a conquest: the allies are still to be chosen
                else StartRun(p.Subject, p.ToolTheme, p.Hint);
            });
            play.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(play, 1);
            row.Children.Add(play);
            var remove = Action("✕", "SecondaryButtonStyle", () =>
            {
                if (!Confirm("Supprimer « " + p.Name + " » ?", "Seuls ces réglages s'en vont : les images des parties jouées restent dans ta base.", "Supprimer")) return;
                _repo.DeletePreset(p.Id);
                if (_presetName == p.Name) _presetName = "";
                _setupKeep = (FullSubject(subject), theme.Text, hint.Text);
                ShowTab();
            });
            remove.ToolTip = "Supprimer ces réglages";
            remove.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(remove, 2);
            row.Children.Add(remove);
            box.Children.Add(row);
        }
        return box;
    }

    /// <summary>The setup's fields (the headless check fills them).</summary>
    internal (TextBox Subject, TextBox Theme, TextBox Hint)? SetupFields { get; private set; }

    /// <summary>Fills the setup as a saved game does, plus one empty criterion row (the headless capture).</summary>
    internal void FillForCheck(string subject, string theme)
    {
        if (SetupFields is not { } f) return;
        FillSubject(f.Subject, subject);
        f.Theme.Text = theme;
        if (_people.Count > 0) _people[^1].Open(2);
        AddCriterion("", "");
    }

    internal void StartRun(string subject, string theme, string hint)
    {
        if (_run is { Over: false }) { _run.Died(); Save(); } // the run under way ends (confirmed before)
        var seed = (ulong)Random.Shared.NextInt64() ^ (ulong)DateTime.UtcNow.Ticks;
        var run = RogueRun.New(0, 0, seed, new List<int>(), DateTime.UtcNow, hint);
        var id = _repo.StartRunGame(subject, theme, run);
        _setupAgain = false;
        _oldGame = false;
        _pictures.Clear();
        _game = _repo.Game(id);
        _run = RogueRun.FromJson(_game!.State);
        _notice = "";
        ResetFight();
        ReloadRows();
        ShowTab();
        _kickedAt = DateTime.UtcNow;
        LadderWorker.Instance.Kick();
    }

    // ------------------------------------------------------------------ preparation (the fight's picture is not made yet)

    private TextBlock? _prepList, _prepWork;

    private UIElement BuildPreparation()
    {
        var run = _run!;
        var panel = new StackPanel();
        var start = run.Floor == 1 && run.Room == 0 && run.Phase == RogueRun.Fight;
        var title = run.IsBoss && run.Phase == RogueRun.Fight ? "Le boss approche…"
            : start ? "Préparation de la run…" : $"L'étage {run.Floor} se prépare…";
        panel.Children.Add(Text(title, 20, weight: FontWeights.SemiBold));
        var intro = Text(run.IsBoss && run.Phase == RogueRun.Fight
                ? "Son image est en cours de création. Le combat commence dès qu'elle est prête, avec ses points faibles."
                : "Le combat commence quand son image et ses points faibles sont prêts. D'ici là, rien ne bouge : personne ne t'attaque.",
            13, "TextMutedBrush");
        intro.Margin = new Thickness(0, 6, 0, 16);
        panel.Children.Add(intro);
        _prepList = Text("", 14.5);
        _prepList.LineHeight = 26;
        panel.Children.Add(_prepList);
        _prepWork = Text("", 12.5, "TextMutedBrush");
        _prepWork.Margin = new Thickness(0, 14, 0, 0);
        panel.Children.Add(_prepWork);
        var card = Card(panel, new Thickness(28));
        card.MaxWidth = 680;
        card.HorizontalAlignment = HorizontalAlignment.Center;
        card.VerticalAlignment = VerticalAlignment.Top;
        card.Margin = new Thickness(0, 12, 0, 0);
        var page = new DockPanel();
        var path = BuildPath();
        DockPanel.SetDock(path, Dock.Top);
        page.Children.Add(path);
        page.Children.Add(card);
        return page;
    }

    private void RefreshPreparation()
    {
        if (_prepList is null || _prepWork is null || _run is null) return;
        var run = _run;
        static string Mark(bool done) => done ? "✓" : "…";
        var lines = new List<string> { $"{Mark(_stages.Count >= RogueMath.Floors)}  Les {RogueMath.Floors} étages de la run" };
        var named = LadderRepository.ToolCount(_tools);
        if (named < RogueMath.AllyTierSize || run.Floor == 1)
            lines.Add($"{Mark(named >= RogueMath.AllyTierSize)}  Les {RogueMath.AllyTierSize} premiers alliés");
        var stage = run.Phase == RogueRun.Farm ? RoguePlan.FarmStage(run, 0) : RoguePlan.FightStage(run);
        var what = LadderPrompts.IsEnemyStage(stage)
            ? (EnemyName(run.Floor, (stage - 100) % 2) is { Length: > 0 } enemy ? $"L'ennemi « {enemy} »" : $"Le premier ennemi de la salle {run.Room + 1}")
            : $"L'image de l'étage {run.Floor}{(StageRow(run.Floor) is { } row ? $" (« {row.Name} »)" : "")}";
        var shot = Shot(stage);
        lines.Add($"{Mark(shot is not null)}  {what}");
        lines.Add($"{Mark(shot is { Zones.Length: > 0 })}  Ses points faibles");
        _prepList.Text = string.Join("\n", lines);
        var worker = LadderWorker.Instance;
        _prepWork.Text = worker.Error ?? (worker.Status.Length > 0 ? worker.Status : "En attente de la préparation…");
    }

    // ------------------------------------------------------------------ the clock

    private void OnTimer()
    {
        var t = _clock.Elapsed.TotalSeconds;
        var dt = Math.Min(0.25, Math.Max(0, t - _lastTick));
        _lastTick = t;
        var now = DateTime.UtcNow;
        if (_game is null || _run is null)
        {
            if (now - _kickedAt < KickEvery) return;
            _kickedAt = now;
            LadderWorker.Instance.Kick();
            if (_conquestTab.IsChecked == true) RefreshConquest();
            if (_chessTab.IsChecked == true) RefreshChess();
            if (_auctionTab.IsChecked == true) RefreshAuction();
            return;
        }
        var onGame = _gameTab.IsChecked == true && !_setupAgain;
        if (onGame && _screen is Screen.Fight or Screen.Farm)
        {
            if (!Scripted) Step(dt);
            UpdateLive(dt);
            if (now - _savedAt >= FarmSaveEvery) Save(); // a fight too: the enemy's health survives a closed window
        }
        if (now - _kickedAt >= KickEvery)
        {
            _kickedAt = now;
            LadderWorker.Instance.Kick();
            if (_conquest && _conquestTab.IsChecked == true) RefreshConquest();
            if (_chessTab.IsChecked == true) RefreshChess();
            if (_auctionTab.IsChecked == true) RefreshAuction();
            if (onGame && _screen == Screen.Preparing) { ReloadRows(); Sync(); RefreshPreparation(); }
        }
    }

    // ------------------------------------------------------------------ hooks for the headless check

    /// <summary>The check plays by script (<see cref="AutoStep"/>): the clock then leaves the fight alone.</summary>
    internal bool Scripted { get; set; }

    internal RogueRun? RunForCheck => _run;
    internal string ScreenForCheck => _base ? "Base" : _screen.ToString();

    internal void ShowPicturesForCheck() => OpenBase(byGame: true);
    internal void ShowGameForCheck() { _conquest = _chess = _auction = _base = false; ShowTab(); }

    internal int ShotCount() => _game is null || _run is null ? 0 : _repo.Shots(_game.Id, _run.RunIndex).Count;

    internal (int Icons, int Tools) IconCount()
    {
        if (_game is null) return (0, 0);
        var tools = _repo.Tools(_game.Id);
        return (tools.Count(t => t.IconPath.Length > 0), tools.Count);
    }

    internal void PickFirstForCheck()
    {
        if (_run is { Phase: RogueRun.Pick, Offer.Length: > 0 }) PickPassive(_run.Offer[0]);
    }

    internal void ChooseFirstSkillForCheck()
    {
        if (_run is { Phase: RogueRun.Reward, Offer.Length: > 0 }) PickSkill(_run.Offer[0]);
    }

    internal void LeaveFarmForCheck() => LeaveFarm();

    internal void AbandonForCheck()
    {
        if (_run is null || _run.Over) return;
        _run.Died();
        ResetFight();
        SaveAndKick();
        ShowTab();
    }

    internal void RefreshForCheck() { ReloadRows(); Sync(); if (_screen == Screen.Preparing) RefreshPreparation(); }
}
