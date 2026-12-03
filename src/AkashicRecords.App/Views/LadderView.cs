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
/// « Jeux » › « Échelle » (profile slot only): an idle game. The economy is <see cref="LadderMath"/>, the AI work is
/// <see cref="LadderWorker"/>, the rows <see cref="LadderRepository"/>. Three screens: the setup (subject of the
/// pictures, theme of the tools, currency), the game (the current picture large and zoomable, the score, the click,
/// the tools bought automatically) and the gallery of every round. Nouveau: the Photos personality; Classique: the
/// app's usual brushes and styles.
/// </summary>
public sealed class LadderView : UserControl, Themes.IStyledSection
{
    /// <summary>Test hook: how fast game time runs (1 in normal play).</summary>
    internal static double Speed { get; set; } = 1.0;

    private static readonly TimeSpan SaveEvery = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan KickEvery = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan LastPictureFor = TimeSpan.FromSeconds(15);

    private readonly AppConfig _config;
    private readonly Themes.SectionStyler _styler;
    private readonly Border _root = new();
    private readonly ContentControl _body = new();
    private readonly ToggleButton _gameTab = new() { Content = "Partie" };
    private readonly ToggleButton _galleryTab = new() { Content = "Galerie" };
    private readonly StackPanel _gameActions = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private readonly LadderRepository _repo = new(new SqliteConnectionFactory());
    private readonly Dictionary<string, BitmapImage> _pictures = new(StringComparer.OrdinalIgnoreCase);

    private LadderGame? _game;
    private LadderState? _state;
    private List<LadderStage> _stages = new();
    private List<LadderTool> _tools = new();
    private List<LadderShot> _shots = new();
    private int _toolCount;
    private bool _setupAgain; // « Nouvelle partie » asked while a game exists
    private DateTime _savedAt = DateTime.UtcNow;
    private DateTime _kickedAt = DateTime.MinValue;
    private DateTime? _lastPictureSince;
    private (int Round, int Stage) _savedNeeds = (-1, -1);
    private string _notice = "";

    // The game screen's live parts.
    private ZoomableImage? _picture;
    private TextBlock? _pictureWait, _stageLine, _progressText, _workLine, _balance, _rate, _memoire, _clickText;
    private ProgressBar? _progress;
    private StackPanel? _toolList;
    private readonly List<(LadderTool Tool, Button Row, TextBlock Owned, TextBlock Cost)> _toolRows = new();
    private int _shownStage = -1;
    private string _toolsKey = "";
    private TextBlock? _prepList, _prepWork; // the preparation screen's live parts (null when the game shows)

    public LadderView(AppConfig config)
    {
        _config = config;
        _styler = new Themes.SectionStyler(_root, Themes.RedesignTheme.Section.Photos, config);
        Content = _root;
        Focusable = true;

        var header = new DockPanel { Margin = new Thickness(24, 18, 24, 10), LastChildFill = false };
        var title = new TextBlock { Text = "Jeux", FontSize = 24, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 20, 0) };
        title.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        header.Children.Add(title);
        foreach (var tab in new[] { _gameTab, _galleryTab })
        {
            tab.SetResourceReference(StyleProperty, "NavButtonStyle");
            tab.Margin = new Thickness(0, 0, 6, 0);
            tab.VerticalAlignment = VerticalAlignment.Center;
            header.Children.Add(tab);
        }
        _gameTab.IsChecked = true;
        _gameTab.Click += (_, _) => ShowTab(gallery: false);
        _galleryTab.Click += (_, _) => ShowTab(gallery: true);
        DockPanel.SetDock(_gameActions, Dock.Right);
        header.Children.Add(_gameActions);

        var layout = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        layout.Children.Add(header);
        _body.Margin = new Thickness(24, 0, 24, 20);
        layout.Children.Add(_body);
        _root.Child = layout;

        _timer.Tick += (_, _) => Tick();
        Loaded += (_, _) =>
        {
            ApplySectionStyle();
            LadderWorker.Instance.Changed += OnWorkerChanged;
            Load();
            ShowTab(_galleryTab.IsChecked == true);
            _timer.Start();
        };
        Unloaded += (_, _) =>
        {
            _timer.Stop();
            LadderWorker.Instance.Changed -= OnWorkerChanged;
            Save();
        };
    }

    // ------------------------------------------------------------------ style

    public bool OwnsPage => _styler.IsNew;

    public void ApplyAppStyle()
    {
        if (ApplySectionStyle()) ShowTab(_galleryTab.IsChecked == true);
    }

    private bool ApplySectionStyle()
    {
        var changed = _styler.Apply();
        _root.Background = _styler.IsNew ? _styler.Brush("Rd.Page") : Brushes.Transparent;
        return changed;
    }

    private static TextBlock Text(string text, double size = 14, string brush = "TextBrush", FontWeight? weight = null)
    {
        var t = new TextBlock { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap, FontWeight = weight ?? FontWeights.Normal };
        t.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return t;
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

    // ------------------------------------------------------------------ data

    private void Load()
    {
        _game = _repo.Current();
        _state = _game is null ? null : LadderState.FromJson(_game.State, DateTime.UtcNow);
        ReloadRows();
        if (_state is not null)
        {
            // Offline progress: the time since the state was last written, at most LadderMath.OfflineCap; none while
            // the game is still being prepared.
            Play(DateTime.UtcNow);
            Save();
        }
        LadderWorker.Instance.Kick();
    }

    private void ReloadRows()
    {
        if (_game is null) { _stages = new(); _tools = new(); _shots = new(); _toolCount = 0; return; }
        if (_repo.Game(_game.Id) is { } fresh) _game.Currency = fresh.Currency; // the worker may have named the currency
        _stages = _repo.Stages(_game.Id);
        _tools = _repo.Tools(_game.Id);
        _toolCount = LadderRepository.ToolCount(_tools);
        _shots = _state is null ? new() : _repo.Shots(_game.Id, _state.Round);
    }

    private void Save()
    {
        if (_game is null || _state is null) return;
        try { _repo.SaveState(_game.Id, _state); } catch (Exception) { /* the next save tries again */ }
        _savedAt = DateTime.UtcNow;
    }

    private void OnWorkerChanged() => Dispatcher.InvokeAsync(() =>
    {
        if (!IsLoaded) return;
        ReloadRows();
        if (_gameTab.IsChecked == true && _game is not null && !_setupAgain)
        {
            if (_prepList is not null) { if (IsReady) ShowTab(false); else RefreshPreparation(); }
            else RefreshGame(rebuildTools: true);
        }
        else if (_galleryTab.IsChecked == true) ShowTab(gallery: true);
    });

    private string Currency => _game is { Currency.Length: > 0 } g ? g.Currency : "points";

    // ------------------------------------------------------------------ screens

    private void ShowTab(bool gallery)
    {
        _gameTab.IsChecked = !gallery;
        _galleryTab.IsChecked = gallery;
        _gameActions.Children.Clear();
        _picture = null;
        _toolRows.Clear();
        _toolsKey = "";
        _shownStage = -1;
        if (gallery) { _body.Content = BuildGallery(); return; }
        if (_game is null || _setupAgain) { _body.Content = BuildSetup(); return; }
        _gameActions.Children.Add(Action("Renommer la monnaie", "SecondaryButtonStyle", RenameCurrency));
        _gameActions.Children.Add(Action("Nouvelle partie", "SecondaryButtonStyle", () => { _setupAgain = true; ShowTab(false); }));
        _prepList = _prepWork = null;
        if (!IsReady) { _body.Content = BuildPreparation(); RefreshPreparation(); return; }
        _body.Content = BuildGame();
        RefreshGame(rebuildTools: true);
    }

    private UIElement BuildSetup()
    {
        var panel = new StackPanel();
        panel.Children.Add(Text(_game is null ? "Nouvelle partie" : "Recommencer avec un autre thème", 20, weight: FontWeights.SemiBold));
        panel.Children.Add(Text("Un jeu qui avance tout seul : des outils rapportent de la monnaie, la monnaie achète d'autres outils, et une image se dévoile " +
                                "à chaque palier. Tu peux aussi cliquer pour aller plus vite, mais rien ne l'exige.", 13, "TextMutedBrush"));
        panel.Children[^1].SetValue(MarginProperty, new Thickness(0, 6, 0, 18));

        panel.Children.Add(Text("Ce que montrent les images : un sujet et comment il évolue", 13, weight: FontWeights.SemiBold));
        var subject = Field(multiline: true);
        subject.ToolTip = "Par exemple : un gâteau, du simple biscuit à la pièce montée de concours";
        panel.Children.Add(subject);
        panel.Children.Add(Text("Thème des outils", 13, weight: FontWeights.SemiBold));
        var theme = Field(multiline: true);
        theme.ToolTip = "Par exemple : cuisine, de la petite cuillère au grand chef";
        panel.Children.Add(theme);
        panel.Children.Add(Text("Nom de la monnaie (vide : l'IA en propose un)", 13, weight: FontWeights.SemiBold));
        var currency = Field(multiline: false);
        panel.Children.Add(currency);
        if (_game is not null) { subject.Text = _game.Subject; theme.Text = _game.ToolTheme; currency.Text = _game.Currency; }

        var hints = Text("15 images par manche : la première est dessinée à partir de ta phrase, chacune des suivantes transforme la précédente. " +
                         "Après la 15e, une nouvelle manche repart de la première étape, le score continue, et chaque manche rapporte de la « Mémoire » " +
                         "(un bonus sur les revenus) et une nouvelle série d'outils plus puissants.", 12.5, "TextMutedBrush");
        hints.Margin = new Thickness(0, 0, 0, 14);
        panel.Children.Add(hints);

        var error = Text("", 13, "AccentBrush");
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        var start = Action("Commencer", "PrimaryButtonStyle", () =>
        {
            if (subject.Text.Trim().Length < 3 || theme.Text.Trim().Length < 3) { error.Text = "Écris le sujet des images et le thème des outils."; return; }
            StartGame(subject.Text, theme.Text, currency.Text);
        });
        start.Margin = new Thickness(0);
        buttons.Children.Add(start);
        if (_game is not null)
            buttons.Children.Add(Action("Annuler", "SecondaryButtonStyle", () => { _setupAgain = false; ShowTab(false); }));
        panel.Children.Add(buttons);
        error.Margin = new Thickness(0, 10, 0, 0);
        panel.Children.Add(error);
        if (_game is not null)
            panel.Children.Add(Text("Les images des parties précédentes restent dans la galerie.", 12.5, "TextMutedBrush"));

        var card = Card(panel, new Thickness(28));
        card.MaxWidth = 680;
        card.HorizontalAlignment = HorizontalAlignment.Center;
        card.VerticalAlignment = VerticalAlignment.Top;
        card.Margin = new Thickness(0, 12, 0, 0);
        SetupFields = (subject, theme, currency);
        return new ScrollViewer { Content = card, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    /// <summary>The setup's fields (headless check fills them).</summary>
    internal (TextBox Subject, TextBox Theme, TextBox Currency)? SetupFields { get; private set; }

    internal void StartGame(string subject, string theme, string currency)
    {
        Save();
        var id = _repo.StartGame(subject, theme, currency, LadderState.New(DateTime.UtcNow));
        _setupAgain = false;
        _pictures.Clear();
        _game = _repo.Game(id);
        _state = LadderState.FromJson(_game!.State, DateTime.UtcNow);
        _notice = "";
        ReloadRows();
        ShowTab(false);
        LadderWorker.Instance.Kick();
    }

    private void RenameCurrency()
    {
        if (_game is null) return;
        var name = ThemedDialog.AskText(this, _styler.Applied, "Monnaie", "Nom de la monnaie", _game.Currency);
        if (string.IsNullOrWhiteSpace(name)) return;
        _repo.SetCurrency(_game.Id, name);
        _game.Currency = name.Trim();
        RefreshGame(rebuildTools: false);
    }

    // ------------------------------------------------------------------ preparation (before the game starts)

    private bool IsReady => _state is not null && LadderMath.Ready(_state, _stages.Count, _shots.Any(s => s.Stage == 1),
        _tools.Count(t => t.Tier == 0), _tools.Count(t => t.Tier == 0 && t.IconPath.Length > 0));

    /// <summary>Brings the game to `utcNow` when it is ready; else it waits there, nothing played. Returns IsReady.</summary>
    private bool Play(DateTime utcNow)
    {
        if (_state is null) return false;
        if (!IsReady) { LadderMath.Wait(_state, utcNow); return false; }
        LadderMath.CatchUp(_state, _toolCount, utcNow, Speed);
        return true;
    }

    private UIElement BuildPreparation()
    {
        var panel = new StackPanel();
        panel.Children.Add(Text("Préparation de la partie…", 20, weight: FontWeights.SemiBold));
        var intro = Text("La partie commence quand la première image et tous les premiers outils sont prêts. D'ici là, rien ne s'accumule.",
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
        return card;
    }

    private void RefreshPreparation()
    {
        if (_prepList is null || _prepWork is null) return;
        var named = _tools.Count(t => t.Tier == 0);
        var icons = _tools.Count(t => t.Tier == 0 && t.IconPath.Length > 0);
        static string Mark(bool done) => done ? "✓" : "…";
        _prepList.Text = string.Join("\n",
            $"{Mark(_stages.Count >= LadderMath.Stages)}  Les {LadderMath.Stages} étapes du sujet",
            $"{Mark(named >= LadderMath.TierSize)}  Les {LadderMath.TierSize} premiers outils",
            $"{Mark(icons >= LadderMath.TierSize)}  Leurs icônes ({Math.Min(icons, LadderMath.TierSize)}/{LadderMath.TierSize})",
            $"{Mark(_shots.Any(s => s.Stage == 1))}  La première image");
        var worker = LadderWorker.Instance;
        _prepWork.Text = worker.Error ?? worker.Status;
    }

    private UIElement BuildGame()
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(400) });

        // Left: the picture, its stage, the way to the next one.
        var left = new DockPanel();
        _stageLine = Text("", 16, weight: FontWeights.SemiBold);
        _stageLine.Margin = new Thickness(0, 0, 0, 8);
        DockPanel.SetDock(_stageLine, Dock.Top);
        left.Children.Add(_stageLine);
        var bottom = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        _progress = new ProgressBar { Height = 8, Minimum = 0, Maximum = 1, BorderThickness = new Thickness(0) };
        _progress.SetResourceReference(ForegroundProperty, "AccentBrush");
        _progress.SetResourceReference(BackgroundProperty, "Surface2Brush");
        bottom.Children.Add(_progress);
        _progressText = Text("", 12.5, "TextMutedBrush");
        _progressText.Margin = new Thickness(0, 6, 0, 0);
        bottom.Children.Add(_progressText);
        _workLine = Text("", 12.5, "TextMutedBrush");
        bottom.Children.Add(_workLine);
        DockPanel.SetDock(bottom, Dock.Bottom);
        left.Children.Add(bottom);
        var frame = new Grid { ClipToBounds = true };
        _picture = new ZoomableImage { ToolTip = "Molette : zoom · glisser : déplacer · double-clic : ajuster" };
        frame.Children.Add(_picture);
        _pictureWait = Text("", 15, "TextMutedBrush");
        _pictureWait.HorizontalAlignment = HorizontalAlignment.Center;
        _pictureWait.VerticalAlignment = VerticalAlignment.Center;
        _pictureWait.TextAlignment = TextAlignment.Center;
        _pictureWait.MaxWidth = 420;
        frame.Children.Add(_pictureWait);
        left.Children.Add(Card(frame, new Thickness(8)));
        grid.Children.Add(left);

        // Right: the score, the click, the tools.
        var right = new DockPanel { Margin = new Thickness(18, 0, 0, 0) };
        Grid.SetColumn(right, 1);
        var score = new StackPanel();
        _balance = Text("0", 34, weight: FontWeights.SemiBold);
        score.Children.Add(_balance);
        _rate = Text("", 13.5, "TextMutedBrush");
        score.Children.Add(_rate);
        _memoire = Text("", 13.5, "TextMutedBrush");
        _memoire.Margin = new Thickness(0, 4, 0, 12);
        score.Children.Add(_memoire);
        _clickText = new TextBlock { FontSize = 16, FontWeight = FontWeights.SemiBold };
        var click = new Button { Content = _clickText, MinHeight = 52, HorizontalAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(12, 8, 12, 8) };
        click.SetResourceReference(StyleProperty, "PrimaryButtonStyle");
        click.Click += (_, _) =>
        {
            if (_state is null) return;
            LadderMath.Click(_state, _toolCount);
            RefreshGame(rebuildTools: false);
        };
        score.Children.Add(click);
        var scoreCard = Card(score);
        scoreCard.Margin = new Thickness(0, 0, 0, 12);
        DockPanel.SetDock(scoreCard, Dock.Top);
        right.Children.Add(scoreCard);

        var tools = new DockPanel();
        var toolsTitle = Text("Outils · achats automatiques", 14, weight: FontWeights.SemiBold);
        toolsTitle.Margin = new Thickness(0, 0, 0, 8);
        DockPanel.SetDock(toolsTitle, Dock.Top);
        tools.Children.Add(toolsTitle);
        _toolList = new StackPanel();
        tools.Children.Add(new ScrollViewer { Content = _toolList, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        right.Children.Add(Card(tools, new Thickness(14)));
        grid.Children.Add(right);
        return grid;
    }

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

    private void RebuildTools()
    {
        if (_toolList is null) return;
        var key = string.Join("|", _tools.Select(t => t.Index + ":" + t.IconPath.Length));
        if (key == _toolsKey) return;
        _toolsKey = key;
        _toolList.Children.Clear();
        _toolRows.Clear();
        if (_tools.Count == 0)
        {
            _toolList.Children.Add(Text("Les premiers outils sont en cours d'écriture…", 13, "TextMutedBrush"));
            return;
        }
        foreach (var tool in _tools.Where(t => t.Index < _toolCount).OrderBy(t => t.Index))
        {
            var row = new Grid { Margin = new Thickness(0, 0, 0, 0) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(48) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            FrameworkElement icon;
            if (tool.IconPath.Length > 0 && Picture(tool.IconPath, 96) is { } bitmap)
                icon = new Border { Width = 40, Height = 40, CornerRadius = new CornerRadius(8), Background = new ImageBrush(bitmap) { Stretch = Stretch.UniformToFill } };
            else
            {
                var letter = Text(tool.Name.Length > 0 ? tool.Name[..1].ToUpperInvariant() : "?", 16, weight: FontWeights.SemiBold);
                letter.HorizontalAlignment = HorizontalAlignment.Center;
                letter.VerticalAlignment = VerticalAlignment.Center;
                var b = new Border { Width = 40, Height = 40, CornerRadius = new CornerRadius(8), Child = letter, ToolTip = "Icône en préparation" };
                b.SetResourceReference(Border.BackgroundProperty, "Surface2Brush");
                icon = b;
            }
            icon.HorizontalAlignment = HorizontalAlignment.Left;
            row.Children.Add(icon);
            var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var name = Text(tool.Name, 14, weight: FontWeights.SemiBold);
            name.TextWrapping = TextWrapping.NoWrap;
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            names.Children.Add(name);
            var cost = Text("", 12.5, "TextMutedBrush");
            names.Children.Add(cost);
            Grid.SetColumn(names, 1);
            row.Children.Add(names);
            var owned = Text("0", 18, weight: FontWeights.SemiBold);
            owned.VerticalAlignment = VerticalAlignment.Center;
            owned.Margin = new Thickness(8, 0, 4, 0);
            Grid.SetColumn(owned, 2);
            row.Children.Add(owned);
            var button = new Button
            {
                Content = row, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(6), Margin = new Thickness(0, 0, 0, 4),
                Background = Brushes.Transparent, BorderThickness = new Thickness(0), Cursor = Cursors.Hand, ToolTip = "Acheter un de plus",
            };
            button.SetResourceReference(ForegroundProperty, "TextBrush");
            var index = tool.Index;
            button.Click += (_, _) =>
            {
                if (_state is null) return;
                LadderMath.Buy(_state, index);
                RefreshGame(rebuildTools: false);
            };
            _toolList.Children.Add(button);
            _toolRows.Add((tool, button, owned, cost));
        }
        if (_toolCount < LadderMath.TierSize * LadderMath.TiersWanted(_state ?? new LadderState()))
            _toolList.Children.Add(Text("Une nouvelle série d'outils est en cours d'écriture…", 12.5, "TextMutedBrush"));
    }

    private void RefreshGame(bool rebuildTools)
    {
        if (_state is null || _game is null || _picture is null) return;
        if (rebuildTools) RebuildTools();
        var income = LadderMath.Income(_state, _toolCount);
        _balance!.Text = LadderMath.Format(_state.Balance);
        _rate!.Text = $"{Currency} · {LadderMath.Format(income)} par seconde · score {LadderMath.Format(_state.Earned)}";
        _memoire!.Text = $"Manche {_state.Round + 1} · Mémoire {_state.Memoire} (revenus ×{LadderMath.Multiplier(_state):0.##})";
        _clickText!.Text = $"Récolter  +{LadderMath.Format(LadderMath.ClickValue(_state, _toolCount))}";
        foreach (var (tool, row, owned, cost) in _toolRows)
        {
            var n = _state.OwnedOf(tool.Index);
            var price = LadderMath.Cost(tool.Index, n);
            owned.Text = n.ToString();
            cost.Text = $"{LadderMath.Format(price)} · +{LadderMath.Format(LadderMath.Output(tool.Index) * LadderMath.Multiplier(_state))}/s";
            row.Opacity = _state.Balance >= price ? 1.0 : 0.75;
        }

        var ready = _shots.Select(s => s.Stage).ToHashSet();
        var reached = LadderMath.StageReached(_state);
        var shown = LadderMath.ShownStage(_state, ready);
        if (shown != _shownStage)
        {
            _shownStage = shown;
            var shot = _shots.FirstOrDefault(s => s.Stage == shown);
            _picture.Source = shot is null ? null : Picture(shot.ImagePath);
        }
        var stageName = _stages.FirstOrDefault(s => s.Position == Math.Max(1, shown))?.Name ?? "";
        _stageLine!.Text = shown == 0 ? $"Manche {_state.Round + 1}" : $"Manche {_state.Round + 1} · étape {shown}/{LadderMath.Stages} · {stageName}";
        _pictureWait!.Text = shown == 0
            ? (_stages.Count == 0 ? "Les étapes sont en cours d'écriture…" : "La première image est en préparation…")
            : "";
        if (reached > shown && shown > 0) _pictureWait.Text = "";
        _progress!.Value = reached >= LadderMath.Stages ? 1 : LadderMath.StageProgress(_state);
        _progressText!.Text = reached > shown && shown > 0
            ? $"Étape {shown + 1} atteinte : son image est en préparation…"
            : reached >= LadderMath.Stages
                ? "Dernière étape : la manche suivante va commencer."
                : $"Prochaine image : {LadderMath.StageProgress(_state):P0}";
        if (_notice.Length > 0) _progressText.Text = _notice + "  ·  " + _progressText.Text;
        var worker = LadderWorker.Instance;
        _workLine!.Text = worker.Error ?? worker.Status;
    }

    private void Tick()
    {
        if (_state is null || _game is null) return;
        var now = DateTime.UtcNow;
        if (!Play(now))
        {
            if (now - _kickedAt >= KickEvery) { _kickedAt = now; Save(); LadderWorker.Instance.Kick(); }
            if (_gameTab.IsChecked == true && !_setupAgain) RefreshPreparation();
            return;
        }
        if (_prepList is not null && _gameTab.IsChecked == true && !_setupAgain) ShowTab(false); // ready now: the game appears

        // The round closes once its last picture has been on screen a moment.
        var lastReady = _shots.Any(s => s.Stage == LadderMath.Stages);
        if (LadderMath.RoundComplete(_state, lastReady))
        {
            _lastPictureSince ??= now;
            if (now - _lastPictureSince.Value >= TimeSpan.FromTicks((long)(LastPictureFor.Ticks / Math.Max(1.0, Speed))))
            {
                var gain = LadderMath.CloseRound(_state);
                _notice = $"Manche terminée : +{gain} Mémoire";
                _lastPictureSince = null;
                Save();
                ReloadRows();
                _shownStage = -1;
                RebuildTools();
            }
        }
        else _lastPictureSince = null;

        if (now - _savedAt >= SaveEvery) Save();
        if (now - _kickedAt >= KickEvery)
        {
            _kickedAt = now;
            // The worker reads the state from the database: written before it looks when what it needs moved on.
            var needs = (_state.Round, LadderMath.StageReached(_state));
            if (needs != _savedNeeds) { Save(); _savedNeeds = needs; }
            LadderWorker.Instance.Kick();
        }
        if (_gameTab.IsChecked == true && !_setupAgain) RefreshGame(rebuildTools: false);
    }

    // ------------------------------------------------------------------ gallery

    private UIElement BuildGallery()
    {
        var panel = new StackPanel();
        var games = _repo.Gallery();
        if (games.Count == 0)
        {
            panel.Children.Add(Text("Les images apparaîtront ici au fil des manches.", 14, "TextMutedBrush"));
        }
        foreach (var (game, shots) in games)
        {
            var stages = _repo.Stages(game.Id);
            foreach (var round in shots.GroupBy(s => s.Round).OrderByDescending(g => g.Key))
            {
                var heading = Text($"Manche {round.Key + 1} · {game.Subject}", 15, weight: FontWeights.SemiBold);
                heading.Margin = new Thickness(0, 6, 0, 8);
                panel.Children.Add(heading);
                var wrap = new WrapPanel { Margin = new Thickness(0, 0, 0, 14) };
                var list = round.OrderBy(s => s.Stage).ToList();
                foreach (var shot in list)
                {
                    var bitmap = Picture(shot.ImagePath, 320);
                    var caption = Text($"{shot.Stage}. {stages.FirstOrDefault(s => s.Position == shot.Stage)?.Name}", 12.5, "TextMutedBrush");
                    caption.TextTrimming = TextTrimming.CharacterEllipsis;
                    caption.TextWrapping = TextWrapping.NoWrap;
                    caption.Width = 180;
                    caption.Margin = new Thickness(0, 4, 0, 0);
                    var tile = new StackPanel();
                    tile.Children.Add(new Border { Width = 180, Height = 180, CornerRadius = new CornerRadius(8), Background = bitmap is null ? Brushes.Gray : new ImageBrush(bitmap) { Stretch = Stretch.UniformToFill } });
                    tile.Children.Add(caption);
                    var button = new Button { Content = tile, Margin = new Thickness(0, 0, 12, 12), Padding = new Thickness(0), Background = Brushes.Transparent, BorderThickness = new Thickness(0), Cursor = Cursors.Hand };
                    var at = list.IndexOf(shot);
                    button.Click += (_, _) => OpenViewer(list, stages, at);
                    wrap.Children.Add(button);
                }
                panel.Children.Add(wrap);
            }
        }
        return new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    /// <summary>A picture of the gallery large, zoomable, with the round's other pictures one key away (← →).</summary>
    private void OpenViewer(List<LadderShot> shots, List<LadderStage> stages, int at)
    {
        var owner = Window.GetWindow(this);
        var window = new Window
        {
            Title = "Échelle", Owner = owner, Width = 1100, Height = 900, ShowInTaskbar = false,
            WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
        };
        if (_styler.Applied is { } dictionary) window.Resources.MergedDictionaries.Add(dictionary);
        window.SetResourceReference(BackgroundProperty, _styler.IsNew ? "Rd.Page" : "AppBgBrush");
        var image = new ZoomableImage();
        var caption = Text("", 14);
        caption.Margin = new Thickness(14, 10, 14, 10);
        var layout = new DockPanel();
        DockPanel.SetDock(caption, Dock.Bottom);
        layout.Children.Add(caption);
        layout.Children.Add(image);
        window.Content = layout;
        void Show(int i)
        {
            at = Math.Clamp(i, 0, shots.Count - 1);
            image.Source = Picture(shots[at].ImagePath);
            caption.Text = $"Étape {shots[at].Stage}/{LadderMath.Stages} · {stages.FirstOrDefault(s => s.Position == shots[at].Stage)?.Name}   (← → pour passer d'une image à l'autre)";
        }
        window.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Left) { Show(at - 1); e.Handled = true; }
            else if (e.Key == Key.Right) { Show(at + 1); e.Handled = true; }
            else if (e.Key == Key.Escape) window.Close();
        };
        Show(at);
        window.Show();
    }

    /// <summary>Headless check: opens the gallery tab.</summary>
    internal void ShowGalleryForCheck() => ShowTab(gallery: true);

    internal int ShotCount(int round) => _game is null ? 0 : _repo.Shots(_game.Id, round).Count;

    internal (int Icons, int Tools) IconCount() => _game is null ? (0, 0) : (_repo.Tools(_game.Id).Count(t => t.IconPath.Length > 0), _repo.Tools(_game.Id).Count);

    internal LadderState? StateForCheck => _state;
    internal bool ReadyForCheck => IsReady;
}
