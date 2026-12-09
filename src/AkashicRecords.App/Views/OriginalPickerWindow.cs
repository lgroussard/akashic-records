using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AkashicRecords.Infrastructure.Persistence;

namespace AkashicRecords.App.Views;

/// <summary>
/// « Avec mon original… »: the original chosen among Akashic's own pictures — this picture's versions first, then the
/// Archives photos (newest first, 120 at a time) — or, at the bottom, a file of this computer. Thumbnails are drawn in
/// the background, a few at a time. Nothing is changed here: the choice goes back to the editor.
/// </summary>
public sealed class OriginalPickerWindow : Window
{
    private const int Side = 110;
    private const int Page = 120;
    private readonly WrapPanel _photos = new();
    private readonly Button _more;
    private readonly SemaphoreSlim _decode = new(3);
    private readonly string _current;
    private int _shown;

    /// <summary>The stored path chosen in Akashic, or null.</summary>
    public string? ChosenStored { get; private set; }

    /// <summary>A file of this computer chosen instead, or null.</summary>
    public string? ChosenFile { get; private set; }

    public OriginalPickerWindow(string currentStoredPath)
    {
        this.UseStyleSizes();
        _current = currentStoredPath;
        Title = "L'original de cette image";
        Width = 820;
        Height = 700;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Background = Brush("AppBgBrush");
        Foreground = Brush("TextBrush");

        var stack = new StackPanel { Margin = new Thickness(18) };
        stack.Children.Add(new TextBlock
        {
            Text = "Choisis l'original : une version de cette image, ou une photo des Archives (même un plan plus large : la partie qui correspond est retrouvée).",
            TextWrapping = TextWrapping.Wrap, Foreground = Brush("TextMutedBrush"), Margin = new Thickness(0, 0, 0, 12),
        });

        List<ImageEditing.ImageVersion> versions;
        try { versions = ImageEditing.Versions(currentStoredPath).Where(v => !v.Current && v.Here).ToList(); }
        catch (Exception) { versions = new(); }
        if (versions.Count > 0)
        {
            stack.Children.Add(Header("VERSIONS DE CETTE IMAGE"));
            var wrap = new WrapPanel { Margin = new Thickness(0, 0, 0, 14) };
            foreach (var v in versions) wrap.Children.Add(Tile(v.Path, v.Step == 0 ? "Original" : v.Step > 0 ? "Étape " + v.Step : "Essai"));
            stack.Children.Add(wrap);
        }

        stack.Children.Add(Header("ARCHIVES"));
        stack.Children.Add(_photos);
        _more = new Button { Content = "Afficher plus", Padding = new Thickness(12, 5, 12, 5), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 0) };
        _more.Click += (_, _) => ShowMore();
        stack.Children.Add(_more);

        var file = new Button { Content = "Un fichier de l'ordinateur…", Padding = new Thickness(12, 5, 12, 5), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 18, 0, 0) };
        file.Click += (_, _) =>
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = "L'original de cette image", Filter = "Images|*.jpg;*.jpeg;*.png;*.webp;*.heic;*.bmp;*.tif;*.tiff|Tous|*.*",
            };
            ProfileDialogs.Quiet(dialog);
            if (dialog.ShowDialog(this) != true) return;
            ChosenFile = dialog.FileName;
            DialogResult = true;
        };
        stack.Children.Add(file);

        Content = new ScrollViewer { Content = stack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Closed += (_, _) => _decode.Dispose();
        ShowMore();
    }

    private void ShowMore()
    {
        var paths = new List<string>();
        try
        {
            using var connection = new SqliteConnectionFactory().CreateOpenConnection();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT ImagePath FROM Photo WHERE DeletedAt IS NULL ORDER BY Id DESC LIMIT $n OFFSET $o;";
            command.Parameters.AddWithValue("$n", Page);
            command.Parameters.AddWithValue("$o", _shown);
            using var reader = command.ExecuteReader();
            while (reader.Read()) paths.Add(reader.GetString(0));
        }
        catch (Exception) { /* no Archives here */ }
        _shown += paths.Count;
        foreach (var p in paths.Where(p => !string.Equals(p, _current, StringComparison.OrdinalIgnoreCase))) _photos.Children.Add(Tile(p, null));
        _more.Visibility = paths.Count < Page ? Visibility.Collapsed : Visibility.Visible;
    }

    private Border Tile(string storedPath, string? label)
    {
        var image = new Image { Width = Side, Height = Side, Stretch = Stretch.UniformToFill };
        var stack = new StackPanel();
        stack.Children.Add(image);
        if (label is not null)
            stack.Children.Add(new TextBlock { Text = label, FontSize = 11, Foreground = Brush("TextMutedBrush"), HorizontalAlignment = HorizontalAlignment.Center }.SmallText());
        var tile = new Border
        {
            Child = stack, Margin = new Thickness(0, 0, 6, 6), Padding = new Thickness(2), Cursor = Cursors.Hand,
            Background = Brush("Surface1Brush"), ToolTip = "Prendre celle-ci comme original",
        };
        tile.MouseLeftButtonUp += (_, _) => { ChosenStored = storedPath; DialogResult = true; };
        _ = LoadAsync(storedPath, image);
        return tile;
    }

    private async Task LoadAsync(string storedPath, Image image)
    {
        try
        {
            await _decode.WaitAsync();
        }
        catch (ObjectDisposedException) { return; }
        try
        {
            if (!IsVisible && IsLoaded) return;
            using var thumb = await Task.Run(() => ImageEditing.VersionThumbnail(storedPath, Side * 2));
            if (thumb is not null) image.Source = ImageEditing.ToBitmapSource(thumb);
        }
        finally
        {
            try { _decode.Release(); } catch (ObjectDisposedException) { }
        }
    }

    private static TextBlock Header(string text) => new TextBlock
    {
        Text = text, FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = Brush("TextFaintBrush"), Margin = new Thickness(0, 0, 0, 6),
    }.SmallText();

    private static Brush Brush(string key) => Application.Current.TryFindResource(key) as Brush ?? Brushes.Gray;
}
