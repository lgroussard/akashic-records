using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AkashicRecords.App.Sync;
using AkashicRecords.Infrastructure.Configuration;
using AkashicRecords.Infrastructure.Persistence;

namespace AkashicRecords.App.Views;

/// <summary>
/// « Créer un style… » (profile slot, on an album): a view on the album's StyleDraft — the goal and the name, the
/// pictures with what Qwen3-VL said, « Analyser », « Entraîner ». Closing it loses nothing: the analysis and the
/// training go on (corner card, TrainingIndicator), the choices are saved, and opening it again shows them.
/// One window per album; it does not block the rest of Akashic.
/// </summary>
public sealed class CreateStyleWindow : Window
{
    private static readonly Dictionary<int, CreateStyleWindow> OpenWindows = new();

    private readonly StyleDraft _draft;
    private readonly TextBox _name = new() { Padding = new Thickness(8, 6, 8, 6), Margin = new Thickness(0, 0, 0, 10) };
    private readonly TextBox _goal = new() { Padding = new Thickness(8, 6, 8, 6), Margin = new Thickness(0, 0, 0, 10), TextWrapping = TextWrapping.Wrap, MinHeight = 48 };
    private readonly StackPanel _rows = new();
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
    private readonly ProgressBar _bar = new() { Height = 6, Margin = new Thickness(0, 10, 0, 0), Maximum = 1 };
    private readonly Button _analyse;
    private readonly Button _train;
    private readonly Button _stop;

    public static void Open(Window owner, int albumId, string albumName)
    {
        if (!AppPaths.InSlot) return;
        if (OpenWindows.TryGetValue(albumId, out var open))
        {
            if (open.WindowState == WindowState.Minimized) open.WindowState = WindowState.Normal;
            open.Activate();
            return;
        }
        if (StyleTrainer.Missing() is { } missing)
        {
            MessageBox.Show(owner, "Impossible de créer un style sur ce PC : " + missing, "Créer un style");
            return;
        }
        var window = new CreateStyleWindow(StyleDraft.Get(albumId, albumName)) { Owner = owner };
        OpenWindows[albumId] = window;
        window.Show();
    }

    private CreateStyleWindow(StyleDraft draft)
    {
        _draft = draft;
        Title = "Créer un style";
        Width = 900;
        Height = 760;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Brush("AppBgBrush");
        Foreground = Brush("TextBrush");
        _status.Foreground = Brush("TextMutedBrush");

        _analyse = new Button { Content = "Analyser les images", Style = Pill("SecondaryPillButtonStyle"), Margin = new Thickness(0, 0, 8, 0) };
        _train = new Button { Content = "Entraîner", Style = Pill("PrimaryPillButtonStyle"), Margin = new Thickness(0, 0, 8, 0) };
        _stop = new Button { Content = "Arrêter…", Style = Pill("SecondaryPillButtonStyle") };
        _analyse.Click += async (_, _) => await AnalyseAsync();
        _train.Click += async (_, _) => await TrainAsync();
        _stop.Click += (_, _) =>
        {
            var what = _draft.Now == StyleDraft.Phase.Training ? "l'entraînement (le style ne sera pas créé)" : "l'analyse";
            if (MessageBox.Show(this, $"Arrêter {what} ?", "Créer un style", MessageBoxButton.OKCancel) == MessageBoxResult.OK) _draft.Stop();
        };

        _name.Text = draft.Name;
        _goal.Text = draft.Goal;
        _name.TextChanged += (_, _) => _draft.Name = _name.Text.Trim();
        _goal.TextChanged += (_, _) => _draft.Goal = _goal.Text.Trim();

        var top = new StackPanel();
        top.Children.Add(new TextBlock { Text = "Créer un style", FontSize = 18, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) });
        top.Children.Add(Muted($"À partir de l'album « {draft.AlbumName} ». Tout se fait sur ce PC. Tu peux fermer cette fenêtre à tout moment : " +
                               "l'analyse et l'entraînement continuent (carte en bas à droite), tes choix sont gardés."));
        top.Children.Add(Label("Nom à taper dans la phrase"));
        top.Children.Add(_name);
        top.Children.Add(Label("Ce que le style doit savoir faire (en anglais de préférence)"));
        top.Children.Add(_goal);
        var actions = new DockPanel { Margin = new Thickness(0, 0, 0, 0), LastChildFill = true };
        foreach (var b in new[] { _analyse, _train, _stop }) { DockPanel.SetDock(b, Dock.Left); actions.Children.Add(b); }
        actions.Children.Add(_status);
        top.Children.Add(actions);
        top.Children.Add(_bar);

        var root = new DockPanel { Margin = new Thickness(20) };
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);
        root.Children.Add(new ScrollViewer { Content = _rows, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0, 12, 0, 0) });
        Content = root;

        void OnChanged(bool rows) => Dispatcher.BeginInvoke(() => { if (rows) ShowRows(); ShowState(); });
        _draft.Changed += OnChanged;
        Closed += (_, _) =>
        {
            _draft.Changed -= OnChanged;
            OpenWindows.Remove(_draft.AlbumId);
            _draft.Save();
        };
        ShowRows();
        ShowState();
    }

    private async Task AnalyseAsync()
    {
        if (_draft.Goal.Length < 3) { _status.Text = "Décris d'abord ce que le style doit savoir faire."; return; }
        await _draft.AnalyseAsync();
    }

    private async Task TrainAsync()
    {
        var name = _draft.Name;
        if (name.Length == 0 || !name.Any(char.IsLetterOrDigit)) { _status.Text = "Donne un nom au style."; return; }
        if (new StyleRepository(new SqliteConnectionFactory()).GetAll().Any(s => string.Equals(s.Name.Trim(), name, StringComparison.OrdinalIgnoreCase)))
        { _status.Text = "Un style porte déjà ce nom."; return; }
        if (_draft.Items.Count(i => i.Keep) < 5) { _status.Text = "Il faut au moins 5 images gardées."; return; }
        if (StyleTrainer.Busy) { _status.Text = "Un autre entraînement est en cours sur ce PC : attends qu'il finisse."; return; }
        var error = await _draft.TrainAsync();
        if (error is null && IsLoaded) Close(); // done: the corner card says it
    }

    private void ShowState()
    {
        var phase = _draft.Now;
        var idle = phase == StyleDraft.Phase.Idle;
        _status.Text = _draft.Status;
        _bar.Visibility = phase == StyleDraft.Phase.Idle ? Visibility.Collapsed : Visibility.Visible;
        _bar.IsIndeterminate = !idle && _draft.Fraction <= 0;
        _bar.Value = _draft.Fraction;
        _analyse.IsEnabled = idle && _draft.Items.Count > 0;
        _train.IsEnabled = idle && _draft.Items.Count(i => i.Keep) >= 5;
        _stop.Visibility = phase is StyleDraft.Phase.Analysing or StyleDraft.Phase.Training ? Visibility.Visible : Visibility.Collapsed;
        _name.IsEnabled = _goal.IsEnabled = idle || phase == StyleDraft.Phase.Loading;
        _rows.IsEnabled = phase != StyleDraft.Phase.Training;
    }

    private void ShowRows()
    {
        var offset = (_rows.Parent as ScrollViewer)?.VerticalOffset ?? 0;
        _rows.Children.Clear();
        foreach (var item in _draft.Items.ToList())
        {
            var keep = new CheckBox { IsChecked = item.Keep, Content = "Garder", Foreground = Brush("TextBrush"), Margin = new Thickness(0, 0, 0, 4) };
            keep.Checked += (_, _) => { item.Keep = true; ShowState(); };
            keep.Unchecked += (_, _) => { item.Keep = false; ShowState(); };
            var caption = new TextBox { Text = item.Caption, TextWrapping = TextWrapping.Wrap, Padding = new Thickness(6, 4, 6, 4), FontSize = 12 };
            caption.TextChanged += (_, _) => item.Caption = caption.Text.Trim();
            var info = item.Error is { } err ? "Analyse impossible : " + err
                : item.Caption.Length == 0 && item.FaceMask is null ? "Pas encore analysée."
                : string.Join(" · ", new[] { item.Detail ? "gros plan (recadré)" : "", item.Shows ? "montre le but" : "ne montre pas le but", item.View, item.HasFace ? "visage laissé de côté" : "" }.Where(s => s.Length > 0));
            var text = new StackPanel { Margin = new Thickness(12, 0, 0, 0) };
            text.Children.Add(keep);
            text.Children.Add(new TextBlock { Text = info, FontSize = 12, Foreground = item.Shows && item.Error is null ? Brush("TextMutedBrush") : Brushes.Orange, Margin = new Thickness(0, 0, 0, 4) });
            text.Children.Add(caption);
            var row = new DockPanel { Margin = new Thickness(item.Detail ? 40 : 0, 0, 0, 10) };
            var thumb = new Image { Width = 96, Height = 96, Stretch = Stretch.Uniform, Source = Thumb(item.Png) };
            DockPanel.SetDock(thumb, Dock.Left);
            row.Children.Add(thumb);
            row.Children.Add(text);
            _rows.Children.Add(row);
        }
        (_rows.Parent as ScrollViewer)?.ScrollToVerticalOffset(offset);
    }

    private static BitmapImage Thumb(byte[] png)
    {
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.DecodePixelWidth = 192;
        image.StreamSource = new MemoryStream(png);
        image.EndInit();
        image.Freeze();
        return image;
    }

    private TextBlock Label(string text) => new() { Text = text, FontSize = 12, Foreground = Brush("TextMutedBrush"), Margin = new Thickness(0, 0, 0, 3) };
    private TextBlock Muted(string text) => new() { Text = text, FontSize = 12, TextWrapping = TextWrapping.Wrap, Foreground = Brush("TextMutedBrush"), Margin = new Thickness(0, 0, 0, 12) };
    private static Brush Brush(string key) => (Brush)Application.Current.FindResource(key);
    private static Style Pill(string key) => (Style)Application.Current.FindResource(key);
}
