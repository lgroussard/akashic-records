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
/// « Créer un style… » (profile slot, on an album): the goal and the name, then Qwen3-VL looks at each picture
/// (kept or not, caption, faces left out of the training), the user corrects, and the style is trained on this
/// computer (StyleTrainer). The pictures stay in memory here; in clear on disk only in the trainer's work folder,
/// deleted at the end.
/// </summary>
public sealed class CreateStyleWindow : Window
{
    private readonly int _albumId;
    private readonly TextBox _name = new() { Padding = new Thickness(8, 6, 8, 6), Margin = new Thickness(0, 0, 0, 10) };
    private readonly TextBox _goal = new() { Padding = new Thickness(8, 6, 8, 6), Margin = new Thickness(0, 0, 0, 10), TextWrapping = TextWrapping.Wrap, MinHeight = 48 };
    private readonly StackPanel _rows = new();
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
    private readonly ProgressBar _bar = new() { Height = 6, Margin = new Thickness(0, 10, 0, 0), Visibility = Visibility.Collapsed, Maximum = 1 };
    private readonly Button _analyse;
    private readonly Button _train;
    private readonly List<StyleTrainer.Item> _items = new();
    private CancellationTokenSource? _cancel;
    private bool _busy;
    private bool _training;
    private bool _stopAnalysis;

    public static void Open(Window owner, int albumId, string albumName)
    {
        if (!AppPaths.InSlot) return;
        if (StyleTrainer.Busy)
        {
            MessageBox.Show(owner, "Un entraînement est déjà en cours sur ce PC : le style arrivera dans Styles quand il sera fini.", "Créer un style");
            return;
        }
        if (StyleTrainer.Missing() is { } missing)
        {
            MessageBox.Show(owner, "Impossible de créer un style sur ce PC : " + missing, "Créer un style");
            return;
        }
        new CreateStyleWindow(albumId, albumName) { Owner = owner, Topmost = owner.Topmost }.ShowDialog();
    }

    private CreateStyleWindow(int albumId, string albumName)
    {
        _albumId = albumId;
        Title = "Créer un style";
        Width = 900;
        Height = 760;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Background = Brush("AppBgBrush");
        Foreground = Brush("TextBrush");
        _status.Foreground = Brush("TextMutedBrush");

        _analyse = new Button { Content = "Analyser les images", Style = Pill("SecondaryPillButtonStyle"), Margin = new Thickness(0, 0, 8, 0) };
        _train = new Button { Content = "Entraîner", Style = Pill("PrimaryPillButtonStyle"), IsEnabled = false };
        _analyse.Click += async (_, _) => await AnalyseAsync();
        _train.Click += async (_, _) => await TrainAsync();

        var top = new StackPanel();
        top.Children.Add(new TextBlock { Text = "Créer un style", FontSize = 18, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) });
        top.Children.Add(Muted($"À partir de l'album « {albumName} ». Tout se fait sur ce PC ; les images en clair sont effacées à la fin."));
        top.Children.Add(Label("Nom à taper dans la phrase"));
        top.Children.Add(_name);
        top.Children.Add(Label("Ce que le style doit savoir faire (en anglais de préférence)"));
        top.Children.Add(_goal);
        var actions = new DockPanel { Margin = new Thickness(0, 0, 0, 10), LastChildFill = true };
        DockPanel.SetDock(_analyse, Dock.Left);
        DockPanel.SetDock(_train, Dock.Left);
        actions.Children.Add(_analyse);
        actions.Children.Add(_train);
        actions.Children.Add(_status);
        top.Children.Add(actions);
        top.Children.Add(_bar);

        var root = new DockPanel { Margin = new Thickness(20) };
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);
        root.Children.Add(new ScrollViewer { Content = _rows, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0, 8, 0, 0) });
        Content = root;

        // Closing while it trains: the training goes on (a message says when the style is ready); while it looks at
        // the pictures: that stops.
        Closing += (_, _) => { if (!_training) _stopAnalysis = true; };
        Closed += (_, _) => { foreach (var i in _items) System.Security.Cryptography.CryptographicOperations.ZeroMemory(i.Png); };
        Loaded += async (_, _) => await LoadPicturesAsync();
    }

    private async Task LoadPicturesAsync()
    {
        SetBusy(true, "Lecture de l'album…");
        try
        {
            var photos = new PhotoRepository(new SqliteConnectionFactory()).GetByAlbum(_albumId);
            foreach (var photo in photos)
            {
                try { _items.Add(new StyleTrainer.Item { Source = photo.ImagePath, Png = await Task.Run(() => StyleTrainer.PrepareSource(photo.ImagePath)) }); }
                catch (Exception ex) when (ex is IOException or InvalidOperationException or FileNotFoundException) { /* a video or an unreadable file: left out */ }
            }
            ShowRows();
            SetBusy(false, $"{_items.Count} image(s). Écris le but, puis « Analyser les images ».");
        }
        catch (Exception ex)
        {
            SetBusy(false, "Lecture impossible : " + ex.Message);
        }
    }

    private async Task AnalyseAsync()
    {
        if (_busy) return;
        var goal = _goal.Text.Trim();
        if (goal.Length < 3) { _status.Text = "Décris d'abord ce que le style doit savoir faire."; return; }
        SetBusy(true, "");
        _bar.Visibility = Visibility.Visible;
        // A new analysis starts from the album's pictures again (the close-ups of a previous one are dropped).
        _items.RemoveAll(i => i.Detail);
        var originals = _items.ToList();
        for (var i = 0; i < originals.Count; i++)
        {
            if (_stopAnalysis) return;
            _status.Text = $"Analyse {i + 1} / {originals.Count} (Qwen3-VL sur ce PC)…";
            _bar.Value = (double)i / originals.Count;
            await StyleTrainer.LookAsync(originals[i], goal);
            // A close-up around where the goal is, right after its picture: the detail gets more pixels in training.
            if (originals[i].Shows && originals[i].Error is null && await Task.Run(() => StyleTrainer.CloseUp(originals[i])) is { } close)
                _items.Insert(_items.IndexOf(originals[i]) + 1, close);
            ShowRows();
        }
        _bar.Value = 1;
        var kept = _items.Count(i => i.Keep);
        SetBusy(false, $"{kept} image(s) gardée(s) sur {_items.Count}. Vérifie, corrige les légendes, puis « Entraîner ».");
        _train.IsEnabled = kept >= 5;
    }

    private async Task TrainAsync()
    {
        if (_busy) return;
        var name = _name.Text.Trim();
        if (name.Length == 0 || !name.Any(char.IsLetterOrDigit)) { _status.Text = "Donne un nom au style."; return; }
        if (new StyleRepository(new SqliteConnectionFactory()).GetAll().Any(s => string.Equals(s.Name.Trim(), name, StringComparison.OrdinalIgnoreCase)))
        { _status.Text = "Un style porte déjà ce nom."; return; }
        if (_items.Count(i => i.Keep) < 5) { _status.Text = "Il faut au moins 5 images gardées."; return; }

        _cancel = new CancellationTokenSource();
        _training = true;
        SetBusy(true, "Démarrage… Tu peux fermer cette fenêtre : l'entraînement continue, un message dira quand le style est prêt.");
        _bar.Visibility = Visibility.Visible;
        _bar.Value = 0;
        _analyse.Content = "Arrêter";
        _analyse.IsEnabled = true;
        RoutedEventHandler stop = (_, _) => _cancel.Cancel();
        _analyse.Click += stop;
        var progress = new Progress<StyleTrainer.Progress>(p =>
        {
            if (p.Total > 0 && p.Step > 0)
            {
                _bar.Value = (double)p.Step / p.Total;
                _status.Text = $"Étape {p.Step} / {p.Total}" + (p.Remaining.Length > 0 ? $" · reste {p.Remaining}" : "") + " · mémoire surveillée";
            }
            else _status.Text = p.Phase + "…";
        });
        try
        {
            var style = await StyleTrainer.Instance.TrainAsync(name, _items, progress, _cancel.Token);
            _training = false;
            var done = $"Style « {style.Name} » créé. Tape « {style.Name} » dans une modification Qwen pour l'utiliser.";
            if (IsLoaded) { _busy = false; _bar.Value = 1; _status.Text = done; }
            MessageBox.Show(IsLoaded ? this : Application.Current.MainWindow, done, "Créer un style");
            if (IsLoaded) Close();
        }
        catch (Exception ex)
        {
            _training = false;
            if (IsLoaded) _status.Text = ex.Message;
            else MessageBox.Show(Application.Current.MainWindow, "Le style n'a pas pu être créé : " + ex.Message, "Créer un style");
        }
        finally
        {
            _training = false;
            _analyse.Click -= stop;
            _analyse.Content = "Analyser les images";
            if (IsLoaded) SetBusy(false, _status.Text);
        }
    }

    private void ShowRows()
    {
        _rows.Children.Clear();
        foreach (var item in _items)
        {
            var keep = new CheckBox { IsChecked = item.Keep, Content = "Garder", Foreground = Brush("TextBrush"), Margin = new Thickness(0, 0, 0, 4) };
            keep.Checked += (_, _) => { item.Keep = true; UpdateTrain(); };
            keep.Unchecked += (_, _) => { item.Keep = false; UpdateTrain(); };
            var caption = new TextBox { Text = item.Caption, TextWrapping = TextWrapping.Wrap, Padding = new Thickness(6, 4, 6, 4), FontSize = 12 };
            caption.TextChanged += (_, _) => item.Caption = caption.Text.Trim();
            var info = item.Error is { } err ? "Analyse impossible : " + err
                : item.Caption.Length == 0 && item.FaceMask is null ? "Pas encore analysée."
                : string.Join(" · ", new[] { item.Detail ? "gros plan (recadré)" : "", item.Shows ? "montre le but" : "ne montre pas le but", item.View, item.HasFace ? "visage laissé de côté" : "" }.Where(s => s.Length > 0));
            var text = new StackPanel { Margin = new Thickness(12, 0, 0, 0) };
            text.Children.Add(keep);
            text.Children.Add(new TextBlock { Text = info, FontSize = 12, Foreground = item.Shows && item.Error is null ? Brush("TextMutedBrush") : Brushes.Orange, Margin = new Thickness(0, 0, 0, 4) });
            text.Children.Add(caption);
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
            var thumb = new Image { Width = 96, Height = 96, Stretch = Stretch.Uniform, Source = Thumb(item.Png) };
            DockPanel.SetDock(thumb, Dock.Left);
            row.Children.Add(thumb);
            row.Children.Add(text);
            _rows.Children.Add(row);
        }
    }

    private void UpdateTrain() => _train.IsEnabled = !_busy && _items.Count(i => i.Keep) >= 5;

    private void SetBusy(bool busy, string status)
    {
        _busy = busy;
        _analyse.IsEnabled = !busy;
        _name.IsEnabled = _goal.IsEnabled = !busy;
        _rows.IsEnabled = !busy;
        _status.Text = status;
        if (!busy) UpdateTrain(); else _train.IsEnabled = false;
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
