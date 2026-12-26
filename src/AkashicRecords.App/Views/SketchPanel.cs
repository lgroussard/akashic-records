using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using AkashicRecords.Domain;
using AkashicRecords.Infrastructure.Persistence;
using AkashicRecords.Infrastructure.Storage;
using Microsoft.Win32;

namespace AkashicRecords.App.Views;

/// <summary>
/// Références › « Séance de croquis » (mockups docs/seance-croquis), in place of the boards while open: the choices
/// (boards, time per picture, how many), then the session itself (SketchLiveWindow), then its pictures and the photo of
/// the sheet; and the past sessions. Both looks: every style is resolved live from the section's dictionary. Same
/// screens on the phone (references/SketchScreens.kt).
/// </summary>
public sealed class SketchPanel : UserControl
{
    private const int All = -1;
    private const int Unsorted = -2;
    private static readonly CultureInfo French = CultureInfo.GetCultureInfo("fr-FR");
    private static readonly string[] SheetExtensions = [".jpg", ".jpeg", ".png", ".webp", ".bmp", ".gif"];

    private enum Page { Setup, End, Past, Session }

    private readonly SketchRepository _sketches = new(new SqliteConnectionFactory());
    private readonly RefBoardRepository _boardRepository = new(new SqliteConnectionFactory());
    private readonly RefImageRepository _imageRepository = new(new SqliteConnectionFactory());

    private Page _page = Page.Setup;
    private bool _live;
    private bool _large; // the sheet is shown over the page
    private int _sessionId; // Page.End and Page.Session
    // The choices stay as they were for the next session.
    private readonly HashSet<int> _chosen = [];
    private int _seconds = 120;
    private int _count = SketchDraw.DefaultCount;

    private IReadOnlyList<RefBoard> _boards = [];
    private IReadOnlyList<RefImage> _images = [];

    /// <summary>« Fermer » / « Terminer »: back to the boards.</summary>
    public event Action? Closed;
    /// <summary>A picture of a session was clicked: shown in the section's viewer.</summary>
    public event Action<int>? ImageOpened;

    public SketchPanel()
    {
        Focusable = true;
        AllowDrop = true;
        Background = Brushes.Transparent;
        DragOver += (_, e) =>
        {
            e.Effects = _page is Page.End or Page.Session && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true; // the section would file it in a board
        };
        Drop += (_, e) =>
        {
            e.Handled = true;
            if (_page is not (Page.End or Page.Session)) return;
            var file = (e.Data.GetData(DataFormats.FileDrop) as string[])?.FirstOrDefault(IsPicture);
            if (file is not null) SetSheet(file);
        };
    }

    /// <summary>Opens on the choices; the board on screen (<paramref name="filter"/>) is the one ticked at first.</summary>
    public void Open(int filter)
    {
        _page = Page.Setup;
        _large = false;
        _chosen.Clear();
        _chosen.Add(filter);
        Refresh();
        Focus();
    }

    /// <summary>Reads everything again and draws the page shown (after a change here, or a sync).</summary>
    public void Refresh()
    {
        if (_live || _large) return; // drawn when the session ends, when the sheet is closed
        _boards = _boardRepository.GetAll();
        _images = _imageRepository.GetAll();
        _chosen.RemoveWhere(id => id >= 0 && _boards.All(b => b.Id != id));
        if (_chosen.Count == 0) _chosen.Add(All);
        if (_page is Page.End or Page.Session && _sketches.GetAll().All(s => s.Id != _sessionId)) _page = _page == Page.End ? Page.Setup : Page.Past;
        Content = _page switch
        {
            Page.Setup => SetupPage(),
            Page.Past => PastPage(),
            _ => SessionPage(_sketches.GetAll().First(s => s.Id == _sessionId)),
        };
    }

    private void Go(Page page, int sessionId = 0)
    {
        _page = page;
        _sessionId = sessionId;
        Refresh();
    }

    /// <summary>The running session's window during a headless capture (App --screenshot).</summary>
    internal static SketchLiveWindow? LiveForScreenshot { get; private set; }

    internal void ShowForScreenshot(string page)
    {
        if (page == "Past") Go(Page.Past);
        else if (page == "End" && _sketches.GetAll().FirstOrDefault() is { } last) Go(Page.End, last.Id);
        else if (page == "Live") LiveForScreenshot = Start(Pool());
    }

    /// <summary>Échap: one step back.</summary>
    public void Back()
    {
        if (_large) CloseLarge();
        else if (_page is Page.Setup or Page.End) Closed?.Invoke();
        else Go(_page == Page.Session ? Page.Past : Page.Setup);
    }

    // ---- 1. The choices ----

    // Only the pictures whose file is on this computer: a missing one would eat its time on an empty screen.
    private List<RefImage> Pool() => _images
        .Where(i => _chosen.Contains(All) || _chosen.Contains(i.BoardId ?? Unsorted))
        .Where(i => DataFiles.Exists(MediaStorage.ResolveFullPath(i.ImagePath))).ToList();

    private string BoardNames() => _chosen.Contains(All) ? "Tout" : string.Join(", ",
        new[] { _chosen.Contains(Unsorted) ? "À trier" : null }.Concat(_boards.Where(b => _chosen.Contains(b.Id)).Select(b => b.Title)).OfType<string>());

    private UIElement SetupPage()
    {
        var body = new StackPanel();
        body.Children.Add(Label("Tableaux"));
        var boards = new WrapPanel();
        void Board(int id, string title, int count) => boards.Children.Add(Chip($"{title} · {count}", _chosen.Contains(id), () =>
        {
            if (id == All) _chosen.Clear();
            else _chosen.Remove(All);
            if (!_chosen.Remove(id)) _chosen.Add(id);
            Refresh(); // nothing left ticked: back to « Tout »
        }));
        Board(All, "Tout", _images.Count);
        Board(Unsorted, "À trier", _images.Count(i => i.BoardId is null));
        foreach (var b in _boards) Board(b.Id, b.Title, _images.Count(i => i.BoardId == b.Id));
        body.Children.Add(boards);

        body.Children.Add(Label("Temps par image"));
        var times = new WrapPanel();
        foreach (var seconds in SketchDraw.Durations)
            times.Children.Add(Chip(SketchDraw.DurationText(seconds), seconds == _seconds, () => { _seconds = seconds; Refresh(); }));
        body.Children.Add(times);

        body.Children.Add(Label("Nombre d'images"));
        var pool = Pool();
        var away = _images.Count(i => _chosen.Contains(All) || _chosen.Contains(i.BoardId ?? Unsorted)) - pool.Count;
        var number = new TextBlock { FontSize = 22, FontWeight = FontWeights.SemiBold, MinWidth = 64, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        Ink(number, "TextBrush");
        var hint = Muted("");
        hint.Margin = new Thickness(0, 18, 0, 0);
        var plan = Muted("");
        plan.VerticalAlignment = VerticalAlignment.Center;
        void ShowCount()
        {
            number.Text = _count.ToString(French);
            hint.Text = SketchDraw.PoolText(pool.Count, _count)
                + (away == 0 ? "" : away == 1 ? "\n1 autre n'est pas sur cet ordinateur." : $"\n{away} autres ne sont pas sur cet ordinateur.");
            plan.Text = pool.Count == 0 ? "" : SketchDraw.PlanText(Math.Min(_count, pool.Count), _seconds);
        }
        var stepper = new StackPanel { Orientation = Orientation.Horizontal };
        void Step(string sign, string name, int by)
        {
            var chip = Chip(sign, false, () => { _count = Math.Clamp(_count + by, 1, SketchDraw.MaxCount); ShowCount(); });
            chip.Width = 48;
            chip.Height = 48;
            chip.Padding = new Thickness(0);
            chip.FontSize = 20;
            chip.Margin = new Thickness(0);
            System.Windows.Automation.AutomationProperties.SetName(chip, name);
            stepper.Children.Add(chip);
        }
        Step("−", "Une image de moins", -1);
        stepper.Children.Add(number);
        Step("+", "Une image de plus", 1);
        body.Children.Add(stepper);
        body.Children.Add(hint);
        ShowCount();

        var start = Primary("Commencer", () => Start(pool));
        start.IsEnabled = pool.Count > 0;
        return Frame("Séance de croquis", null, body, plan, [start],
            Quiet("Séances passées", () => Go(Page.Past)), Quiet("Fermer", () => Closed?.Invoke()));
    }

    // ---- 2. The session ----

    private SketchLiveWindow? Start(List<RefImage> pool)
    {
        if (Window.GetWindow(this) is not { } owner) return null;
        var seen = _sketches.LastSeen();
        var images = SketchDraw.Pick(pool, i => seen.TryGetValue(i.Id, out var at) ? at : null, _count, Random.Shared);
        var fill = TryFindResource("Rd.Ref.ChipSelected") is null ? (Brush)FindResource("AccentBrush") : new SolidColorBrush(Color.FromRgb(0xF3, 0xF3, 0xF1));
        var window = new SketchLiveWindow(owner, images, _seconds, BoardNames(), _sketches, fill);
        _live = true;
        window.Closed += (_, _) =>
        {
            _live = false;
            if (window.Session is { } session) Go(Page.End, session.Id);
            else Go(Page.Setup);
            Focus();
        };
        window.Show();
        window.Activate();
        return window;
    }

    // ---- 3. The end, and a past session ----

    private List<RefImage> ImagesOf(int sessionId, ILookup<int, int> shots)
    {
        var byId = _images.ToDictionary(i => i.Id);
        return shots[sessionId].Where(byId.ContainsKey).Select(id => byId[id]).ToList();
    }

    private static string Meta(SketchSession s, int images) =>
        $"{SketchDraw.CountText(images)} de {SketchDraw.DurationText(s.Seconds)}" + (s.Boards.Length > 0 ? $" · {s.Boards}" : "");

    private static string DayOf(DateTime at) =>
        at.Date == DateTime.Today ? "aujourd'hui" : at.Date == DateTime.Today.AddDays(-1) ? "hier" : at.ToString(at.Year == DateTime.Today.Year ? "d MMMM" : "d MMMM yyyy", French);

    private UIElement SessionPage(SketchSession session)
    {
        var past = _page == Page.Session;
        var shots = _sketches.Images();
        var images = ImagesOf(session.Id, shots);
        var body = new StackPanel();
        var grid = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        foreach (var image in images)
        {
            var tile = Tile(image.ImagePath, 210, 168, image.Title.Length > 0 ? image.Title : "Voir l'image");
            tile.Click += (_, _) => ImageOpened?.Invoke(image.Id);
            grid.Children.Add(tile);
        }
        body.Children.Add(grid);
        body.Children.Add(session.SheetPath is { } sheet ? SheetShown(session, sheet) : SheetZone());

        var meta = Muted(Meta(session, shots[session.Id].Count()) + " · " + DayOf(session.CreatedAt));
        return past
            ? Frame("Séance de croquis", meta, body, null, [], Quiet("Supprimer la séance", () =>
            {
                ConfirmDelete.ToBin("Supprimer cette séance ?", "SketchSession", session.Id);
                Go(Page.Past);
            }), Quiet("← Séances passées", () => Go(Page.Past)))
            : Frame("Séance terminée", meta, body, null, [Secondary("Nouvelle séance", () => Go(Page.Setup)), Primary("Terminer", () => Closed?.Invoke())]);
    }

    private UIElement SheetZone()
    {
        var text = new StackPanel { Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        var title = new TextBlock { Text = "Ajouter la photo de ta feuille", FontSize = 15, FontWeight = FontWeights.SemiBold };
        Ink(title, "TextBrush");
        text.Children.Add(title);
        text.Children.Add(Muted("Choisis un fichier, ou glisse-le ici. Elle reste avec cette séance."));
        var icon = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M3,8 H7 L9,5 H15 L17,8 H21 V19 H3 Z M12,9.4 A3.6,3.6 0 1 0 12,16.6 A3.6,3.6 0 1 0 12,9.4"),
            StrokeThickness = 1.8, StrokeLineJoin = PenLineJoin.Round, Width = 28, Height = 24, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center,
        };
        icon.SetResourceReference(Shape.StrokeProperty, "TextBrush");
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(18) };
        row.Children.Add(icon);
        row.Children.Add(text);
        var dashes = new Rectangle { StrokeThickness = 1.5, StrokeDashArray = [4, 3], RadiusX = 10, RadiusY = 10, Fill = Brushes.Transparent };
        dashes.SetResourceReference(Shape.StrokeProperty, "TextMutedBrush");
        var zone = new Grid();
        zone.Children.Add(dashes);
        zone.Children.Add(row);
        var button = Bare(zone);
        button.Margin = new Thickness(0, 14, 0, 12);
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        System.Windows.Automation.AutomationProperties.SetName(button, "Ajouter la photo de ta feuille");
        button.Click += (_, _) =>
        {
            var dialog = new OpenFileDialog { Filter = "Images|*.jpg;*.jpeg;*.png;*.webp;*.bmp;*.gif" };
            ProfileDialogs.Quiet(dialog);
            if (dialog.ShowDialog() == true) SetSheet(dialog.FileName);
        };
        return button;
    }

    private UIElement SheetShown(SketchSession session, string path)
    {
        var box = new StackPanel();
        box.Children.Add(Label("Ta feuille"));
        var image = new Image { Stretch = Stretch.Uniform, MaxHeight = 420, HorizontalAlignment = HorizontalAlignment.Left };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        _ = Fill(image, path, 1000);
        var open = Bare(image);
        open.HorizontalAlignment = HorizontalAlignment.Left;
        open.ToolTip = "Voir en grand";
        open.Click += (_, _) => ShowLarge(path);
        box.Children.Add(open);
        var remove = Quiet("Retirer la photo", () =>
        {
            if (!ConfirmDelete.Ask("Retirer la photo de ta feuille ?")) return;
            _sketches.SetSheet(session.Id, null);
            MediaStorage.DeleteFile(path);
            Refresh();
        });
        remove.HorizontalAlignment = HorizontalAlignment.Left;
        remove.Margin = new Thickness(0, 6, 0, 12);
        box.Children.Add(remove);
        return box;
    }

    // The sheet over the page, zoomable, its button in the bar under it.
    private void ShowLarge(string path)
    {
        _large = true;
        var picture = new ZoomableImage();
        var close = Secondary("Fermer", CloseLarge);
        close.HorizontalAlignment = HorizontalAlignment.Right;
        close.Margin = new Thickness(0, 12, 0, 16);
        var view = new Grid();
        view.RowDefinitions.Add(new RowDefinition());
        view.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        view.Children.Add(picture);
        Grid.SetRow(close, 1);
        view.Children.Add(close);
        view.SetResourceReference(StyleProperty, "RefPageStyle");
        Content = view;
        _ = Load();
        async Task Load() => picture.Source = await Task.Run(() => ReferencesView.DecodeFile(MediaStorage.ResolveFullPath(path), 0));
    }

    private void CloseLarge()
    {
        _large = false;
        Refresh();
    }

    private static bool IsPicture(string file) => SheetExtensions.Contains(System.IO.Path.GetExtension(file).ToLowerInvariant());

    private void SetSheet(string file)
    {
        try
        {
            var old = _sketches.GetAll().FirstOrDefault(s => s.Id == _sessionId)?.SheetPath;
            if (old is not null && !ConfirmDelete.Ask("Remplacer la photo de ta feuille ? L'ancienne sera supprimée.")) return;
            _sketches.SetSheet(_sessionId, new MediaStorage().ImportSketchSheet(file));
            if (old is not null) MediaStorage.DeleteFile(old);
            Refresh();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show("La photo n'a pas pu être ajoutée : " + ex.Message, "Séance de croquis", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    // ---- Past sessions ----

    private UIElement PastPage()
    {
        var body = new StackPanel();
        var shots = _sketches.Images();
        var sessions = _sketches.GetAll();
        if (sessions.Count == 0) body.Children.Add(Muted("Aucune séance pour l'instant."));
        foreach (var session in sessions)
        {
            var row = new StackPanel { Margin = new Thickness(0, 0, 0, 18) };
            var title = new TextBlock { Text = Capital(DayOf(session.CreatedAt)), FontSize = 16, FontWeight = FontWeights.SemiBold };
            Ink(title, "TextBrush");
            row.Children.Add(title);
            row.Children.Add(Muted(Meta(session, shots[session.Id].Count())));
            var strip = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
            var paths = ImagesOf(session.Id, shots).Take(6).Select(i => i.ImagePath);
            foreach (var path in session.SheetPath is { } sheet ? paths.Prepend(sheet) : paths)
            {
                var tile = Tile(path, 96, 96, null);
                tile.IsHitTestVisible = false; // the whole row opens the session
                tile.Focusable = false;
                strip.Children.Add(tile);
            }
            row.Children.Add(strip);
            var open = Bare(row);
            open.HorizontalContentAlignment = HorizontalAlignment.Left;
            open.Click += (_, _) => Go(Page.Session, session.Id);
            body.Children.Add(open);
        }
        return Frame("Séances passées", null, body, null, [], Quiet("← Nouvelle séance", () => Go(Page.Setup)), Quiet("Fermer", () => Closed?.Invoke()));
    }

    // ---- Pieces ----

    // Title (and actions at its right), the page's scrolling body, the main buttons at the bottom.
    private static Grid Frame(string title, TextBlock? meta, UIElement body, UIElement? note, Button[] buttons, params Button[] actions)
    {
        var page = new Grid();
        page.SetResourceReference(StyleProperty, "RefPageStyle");
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        page.RowDefinitions.Add(new RowDefinition());
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var top = new DockPanel { Margin = new Thickness(0, 6, 0, 10) };
        var side = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
        foreach (var action in actions) { action.Margin = new Thickness(8, 0, 0, 0); side.Children.Add(action); }
        DockPanel.SetDock(side, Dock.Right);
        top.Children.Add(side);
        var heading = new TextBlock { Text = title, FontSize = 26, FontWeight = FontWeights.Bold };
        Ink(heading, "TextBrush");
        heading.SetResourceReference(TextBlock.FontFamilyProperty, "Rd.Font.Display");
        var titles = new StackPanel();
        titles.Children.Add(heading);
        if (meta is not null) titles.Children.Add(meta);
        top.Children.Add(titles);
        page.Children.Add(top);

        var scroll = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        Grid.SetRow(scroll, 1);
        page.Children.Add(scroll);

        if (buttons.Length > 0)
        {
            var bottom = new DockPanel { Margin = new Thickness(0, 12, 0, 18) };
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (var button in buttons) { button.Margin = new Thickness(10, 0, 0, 0); row.Children.Add(button); }
            DockPanel.SetDock(row, Dock.Right);
            bottom.Children.Add(row);
            bottom.Children.Add(note ?? new TextBlock());
            Grid.SetRow(bottom, 2);
            page.Children.Add(bottom);
        }
        return page;
    }

    private static void Ink(TextBlock text, string brush)
    {
        text.SetResourceReference(TextBlock.ForegroundProperty, brush);
        text.SetResourceReference(TextBlock.FontFamilyProperty, "Rd.Font.Sans"); // Nouveau only: absent in Classique
    }

    private static TextBlock Label(string text)
    {
        var label = new TextBlock { Text = text, FontSize = 14, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 18, 0, 8) };
        Ink(label, "TextBrush");
        return label;
    }

    private static TextBlock Muted(string text)
    {
        var line = new TextBlock { Text = text, FontSize = 14, TextWrapping = TextWrapping.Wrap };
        Ink(line, "TextMutedBrush");
        return line;
    }

    private Button Chip(string text, bool selected, Action click)
    {
        var chip = new Button { Content = text, Margin = new Thickness(0, 0, 8, 8) };
        // As the boards of the section: Nouveau has its own selected chip; Classique tints the plain one.
        var own = selected && TryFindResource("Rd.Ref.ChipSelected") is not null;
        chip.SetResourceReference(StyleProperty, own ? "Rd.Ref.ChipSelected" : "ChipButtonStyle");
        if (selected && !own) chip.SetResourceReference(BackgroundProperty, "AccentSoftBrush");
        System.Windows.Automation.AutomationProperties.SetItemStatus(chip, selected ? "choisi" : "");
        chip.Click += (_, _) => click();
        return chip;
    }

    private static Button Action(string text, string style, Action click)
    {
        var button = new Button { Content = text };
        button.SetResourceReference(StyleProperty, style);
        button.Click += (_, _) => click();
        return button;
    }

    private static Button Primary(string text, Action click) => Action(text, "PrimaryButtonStyle", click);
    private static Button Secondary(string text, Action click) => Action(text, "SecondaryButtonStyle", click);
    private static Button Quiet(string text, Action click) => Action(text, "SecondaryButtonStyle", click);

    private static string Capital(string text) => text.Length == 0 ? text : char.ToUpper(text[0], French) + text[1..];

    // A button with nothing of its own around its content (a picture, the sheet's zone, a session's row).
    private static readonly ControlTemplate BareTemplate = MakeBare();

    private static ControlTemplate MakeBare()
    {
        var content = new FrameworkElementFactory(typeof(ContentPresenter));
        content.SetValue(HorizontalAlignmentProperty, new TemplateBindingExtension(HorizontalContentAlignmentProperty));
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        border.AppendChild(content);
        return new ControlTemplate(typeof(Button)) { VisualTree = border };
    }

    private static Button Bare(UIElement content) => new() { Content = content, Template = BareTemplate, Cursor = Cursors.Hand };

    private Button Tile(string path, double width, double height, string? tip)
    {
        var image = new Image { Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        var frame = new Border
        {
            Width = width, Height = height, Child = image, Background = TryFindResource("Rd.Ref.Placeholder") as Brush ?? (Brush)FindResource("Surface2Brush"),
            CornerRadius = new CornerRadius(10), Clip = new RectangleGeometry(new Rect(0, 0, width, height), 10, 10),
        };
        _ = Fill(image, path, 480);
        var tile = Bare(frame);
        tile.Margin = new Thickness(0, 0, 10, 10);
        tile.ToolTip = tip;
        return tile;
    }

    private static async Task Fill(Image image, string path, int width) =>
        image.Source = await Task.Run(() => ReferencesView.DecodeFile(MediaStorage.ResolveFullPath(path), width));
}
