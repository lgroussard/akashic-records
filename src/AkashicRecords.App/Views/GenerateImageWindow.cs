using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AkashicRecords.App.Sync;
using AkashicRecords.Domain;
using AkashicRecords.Infrastructure.Configuration;
using AkashicRecords.Infrastructure.Persistence;

namespace AkashicRecords.App.Views;

/// <summary>
/// « Générer une image… » (profile slot, on an album or on « Tout »): a sentence, a format, a number of tries; Qwen
/// Image 2.1 makes the pictures on this computer (the styles the sentence names are loaded, as in an edit). The
/// versions stay in memory; « Garder » stores one in the album, or with no album from « Tout » (encrypted, synced).
/// Does not block the rest of Akashic.
/// </summary>
public sealed class GenerateImageWindow : Window
{
    private static readonly Dictionary<int, GenerateImageWindow> OpenWindows = new(); // by album id, 0 for no album

    private readonly int? _albumId;
    private readonly TextBox _prompt = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 70, Padding = new Thickness(8, 6, 8, 6), Margin = new Thickness(0, 0, 0, 6) };
    private readonly WrapPanel _chips = new() { Margin = new Thickness(0, 0, 0, 8) };
    private readonly ComboBox _format = new() { Width = 150, Margin = new Thickness(8, 0, 16, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly ComboBox _tries = new() { Width = 60, Margin = new Thickness(8, 0, 16, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _go;
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, FontSize = 12 };
    private readonly WrapPanel _results = new();
    private readonly List<ImageStyle> _styles;
    private bool _busy;

    /// <summary>For album <paramref name="albumId"/>, or with no album when null (the pictures kept go in « Tout »).</summary>
    public static void Open(Window owner, int? albumId, string? albumName)
    {
        if (!AppPaths.InSlot) return;
        var key = albumId ?? 0;
        if (OpenWindows.TryGetValue(key, out var open)) { open.Activate(); return; }
        if (ComfyUi.Instance.Missing() is { } missing)
        {
            MessageBox.Show(owner, "Impossible de générer sur ce PC : " + missing, "Générer une image");
            return;
        }
        var window = new GenerateImageWindow(albumId, albumName) { Owner = owner };
        OpenWindows[key] = window;
        window.Closed += (_, _) => OpenWindows.Remove(key);
        window.Show();
    }

    private GenerateImageWindow(int? albumId, string? albumName)
    {
        _albumId = albumId;
        Title = "Générer une image";
        Width = 940;
        Height = 780;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Brush("AppBgBrush");
        Foreground = Brush("TextBrush");
        _status.Foreground = Brush("TextMutedBrush");
        try { _styles = new StyleRepository(new SqliteConnectionFactory()).GetAll().ToList(); } catch (Exception) { _styles = new(); }

        foreach (var (label, w, h) in new[] { ("Portrait", 896, 1152), ("Carré", 1024, 1024), ("Paysage", 1152, 896) })
            _format.Items.Add(new ComboBoxItem { Content = label, Tag = (w, h) });
        _format.SelectedIndex = 0;
        foreach (var n in new[] { 1, 2, 4 }) _tries.Items.Add(new ComboBoxItem { Content = n.ToString(), Tag = n });
        _tries.SelectedIndex = 1;
        _go = new Button { Content = "Générer", Style = Pill("PrimaryPillButtonStyle"), Margin = new Thickness(0, 0, 12, 0) };
        _go.Click += async (_, _) => await GenerateAsync();
        _prompt.TextChanged += (_, _) => ShowChips();

        var top = new StackPanel();
        top.Children.Add(new TextBlock { Text = "Générer une image", FontSize = 18, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) });
        top.Children.Add(new TextBlock
        {
            Text = (albumId is null ? "Sans album : les images gardées vont dans « Tout »." : $"Pour l'album « {albumName} ».") +
                   " Fait sur ce PC avec Qwen Image 2.1 ; les noms de tes styles sont reconnus. " +
                   "Les versions restent en mémoire : « Garder » met celle que tu veux " + Destination + ".",
            TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = Brush("TextMutedBrush"), Margin = new Thickness(0, 0, 0, 12),
        });
        top.Children.Add(new TextBlock { Text = "Ce que l'image doit montrer (en anglais de préférence)", FontSize = 12, Foreground = Brush("TextMutedBrush"), Margin = new Thickness(0, 0, 0, 3) });
        top.Children.Add(_prompt);
        top.Children.Add(_chips);
        var options = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
        options.Children.Add(new TextBlock { Text = "Format", VerticalAlignment = VerticalAlignment.Center, Foreground = Brush("TextMutedBrush") });
        options.Children.Add(_format);
        options.Children.Add(new TextBlock { Text = "Essais", VerticalAlignment = VerticalAlignment.Center, Foreground = Brush("TextMutedBrush") });
        options.Children.Add(_tries);
        options.Children.Add(_go);
        options.Children.Add(_status);
        top.Children.Add(options);

        var root = new DockPanel { Margin = new Thickness(20) };
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);
        root.Children.Add(new ScrollViewer { Content = _results, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Content = root;
        Loaded += (_, _) => _prompt.Focus();
    }

    private void ShowChips()
    {
        _chips.Children.Clear();
        foreach (var style in StyleMatch.Called(_prompt.Text, _styles))
            _chips.Children.Add(new Border
            {
                Background = Brush("AccentSoftBrush"), CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(0, 0, 6, 0),
                Child = new TextBlock { Text = "✓ Style : " + style.Name, Foreground = Brush("AccentBrush"), FontSize = 12 },
            });
    }

    private async Task GenerateAsync()
    {
        if (_busy) return;
        var prompt = _prompt.Text.Trim();
        if (prompt.Length == 0) { _status.Text = "Écris d'abord ce que l'image doit montrer."; return; }
        if (StyleTrainer.Busy) { _status.Text = "Un entraînement de style occupe la carte graphique : attends qu'il finisse."; return; }
        var (w, h) = ((int, int))((ComboBoxItem)_format.SelectedItem).Tag;
        var tries = (int)((ComboBoxItem)_tries.SelectedItem).Tag;
        _busy = true;
        _go.IsEnabled = false;
        var working = tries == 1 ? "Génération… (environ 15 s, plus au premier lancement)" : $"Génération de {tries} versions… (environ 15 s chacune, plus au premier lancement)";
        // While the card finishes something else (the game preparing ahead, another edit), say so: this one goes next.
        var started = false;
        void Follow() => Dispatcher.InvokeAsync(() =>
        {
            if (!_busy || started) return;
            if (ComfyUi.Instance.Busy && ComfyUi.Instance.UserWaiting)
                _status.Text = ComfyUi.Instance.HeldByBackground
                    ? "En attente de la carte graphique : le jeu finit une étape de préparation, ton image passe juste après."
                    : "En attente de la carte graphique : une autre demande se termine, ton image passe juste après.";
            else
            {
                started = true;
                _status.Text = working;
            }
        });
        _status.Text = working;
        ComfyUi.Instance.TurnChanged += Follow;
        try
        {
            var versions = await Task.Run(() => ComfyUi.Instance.GenerateAsync(prompt, w, h, tries));
            foreach (var png in versions) _results.Children.Insert(0, Card(png, prompt));
            _status.Text = "Fait. « Garder » met une version " + Destination + ".";
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or System.Net.Http.HttpRequestException)
        {
            _status.Text = "La génération n'a pas pu se faire : " + ex.Message;
        }
        finally
        {
            ComfyUi.Instance.TurnChanged -= Follow;
            _busy = false;
            _go.IsEnabled = true;
        }
    }

    private Border Card(byte[] png, string prompt)
    {
        var image = new Image { Width = 280, Height = 320, Stretch = Stretch.Uniform, Source = Picture(png), Cursor = System.Windows.Input.Cursors.Hand };
        image.MouseLeftButtonUp += (_, _) => Preview(png);
        var keep = new Button { Content = "Garder", Style = Pill("SecondaryPillButtonStyle"), Margin = new Thickness(0, 6, 6, 0) };
        var drop = new Button { Content = "Retirer", Style = Pill("SecondaryPillButtonStyle"), Margin = new Thickness(0, 6, 0, 0) };
        var card = new Border { Margin = new Thickness(0, 0, 12, 12) };
        keep.Click += (_, _) =>
        {
            try
            {
                var relative = new MediaStorage().ImportArchiveFromBytes(png, ".png");
                new PhotoRepository(new SqliteConnectionFactory()).Add(new Photo
                {
                    ImagePath = relative, Title = "Générée", Description = prompt, AlbumId = _albumId, ImportedAt = DateTime.Now,
                });
                SyncService.Instance.NotifyLocalChange();
                keep.Content = _albumId is null ? "✓ Gardée" : "✓ Dans l'album";
                keep.IsEnabled = false;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _status.Text = "Impossible de garder l'image : " + ex.Message; }
        };
        drop.Click += (_, _) => _results.Children.Remove(card);
        card.Child = new StackPanel { Children = { image, new StackPanel { Orientation = Orientation.Horizontal, Children = { keep, drop } } } };
        return card;
    }

    // Full size, zoomable with the wheel and draggable (every large picture view zooms).
    private void Preview(byte[] png)
    {
        var image = new Image { Source = Picture(png, 0), Stretch = Stretch.Uniform };
        var scale = new ScaleTransform(1, 1);
        var shift = new TranslateTransform();
        image.RenderTransform = new TransformGroup { Children = { scale, shift } };
        image.RenderTransformOrigin = new Point(0.5, 0.5);
        Point? from = null;
        image.MouseWheel += (_, e) => { var k = e.Delta > 0 ? 1.15 : 1 / 1.15; scale.ScaleX = scale.ScaleY = Math.Clamp(scale.ScaleX * k, 1, 8); };
        image.MouseLeftButtonDown += (_, e) => { from = e.GetPosition(null); image.CaptureMouse(); };
        image.MouseLeftButtonUp += (_, _) => { from = null; image.ReleaseMouseCapture(); };
        image.MouseMove += (_, e) =>
        {
            if (from is not { } f) return;
            var p = e.GetPosition(null);
            shift.X += p.X - f.X;
            shift.Y += p.Y - f.Y;
            from = p;
        };
        new Window
        {
            Title = "Aperçu", Owner = this, Width = 900, Height = 900, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = Brush("AppBgBrush"), Content = new Border { ClipToBounds = true, Child = image },
        }.Show();
    }

    private static BitmapImage Picture(byte[] png, int decodeWidth = 560)
    {
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        if (decodeWidth > 0) image.DecodePixelWidth = decodeWidth;
        image.StreamSource = new MemoryStream(png);
        image.EndInit();
        image.Freeze();
        return image;
    }

    private string Destination => _albumId is null ? "dans « Tout »" : "dans l'album";

    private static Brush Brush(string key) => (Brush)Application.Current.FindResource(key);
    private static Style Pill(string key) => (Style)Application.Current.FindResource(key);
}
