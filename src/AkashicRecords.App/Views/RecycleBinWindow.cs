using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AkashicRecords.Domain;
using AkashicRecords.Infrastructure.Configuration;
using AkashicRecords.Infrastructure.Persistence;
using AkashicRecords.Infrastructure.Storage;

namespace AkashicRecords.App.Views;

// Outils → « Corbeille de Windows » (normal mode only): what this user deleted on every drive of the PC, pictures
// and videos first (Images / Vidéos / Tout). A list (several chosen with Ctrl or Maj), a double-click or Entrée opens
// an item large: pictures zoom and pan (ZoomableImage), videos play (VideoView), ‹ › or the arrow keys step through.
// For the chosen items or the one shown: « Restaurer » (back where it was, its folder made again, « (restauré) » when
// something is there now), « Relier aux Archives » (a copy becomes a photo of the Archives, album « Récupérées »;
// the original stays in the bin) and « Supprimer définitivement » (after a « cannot be undone » question).
public sealed class RecycleBinWindow : Window
{
    private enum Filter { Pictures, Videos, All }

    private static readonly HashSet<string> PictureExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp", ".tif", ".tiff", ".heic", ".heif", ".avif", ".jfif" };
    private const string RecoveredAlbum = "Récupérées";

    /// <summary>Copied into the Archives during this run (by their $I record), for the ✓.</summary>
    private static readonly HashSet<string> Linked = new(StringComparer.OrdinalIgnoreCase);

    private static readonly SemaphoreSlim ThumbGate = new(3);

    private List<RecycleBinItem> _all = new();
    private List<RecycleBinItem> _shown = new();
    private Filter _filter = Filter.Pictures;

    private readonly ListBox _list = new();
    private readonly TextBlock _count = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0), FontSize = 12 };
    private readonly TextBlock _status = new() { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, FontSize = 12 };
    private readonly Dictionary<Filter, Button> _chips = new();
    private readonly Button _restore, _link, _delete;
    private readonly Grid _listPage = new();

    // The item shown large.
    private readonly Grid _viewerPage = new() { Visibility = Visibility.Collapsed };
    private readonly ZoomableImage _image = new() { Margin = new Thickness(12) };
    private readonly VideoView _video = new() { Margin = new Thickness(12, 12, 12, 0), Visibility = Visibility.Collapsed };
    private readonly TextBlock _noPreview = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, FontSize = 13, Visibility = Visibility.Collapsed };
    private readonly TextBlock _viewTitle = new() { FontWeight = FontWeights.SemiBold, FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _viewInfo = new() { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _viewCounter = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 10, 0) };
    private readonly Button _viewLink;
    private readonly TextBlock _viewLinked = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0), Text = "✓ Reliée aux Archives › " + RecoveredAlbum };
    private int _viewIndex = -1;
    private int _viewVersion;

    public RecycleBinWindow()
    {
        this.UseStyleSizes();
        Title = "Corbeille de Windows";
        Background = Res("AppBgBrush");
        Foreground = Res("TextBrush");
        Width = Math.Min(1100, SystemParameters.WorkArea.Width * 0.8);
        Height = SystemParameters.WorkArea.Height * 0.85;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        _count.Foreground = Res("TextMutedBrush");
        _status.Foreground = Res("TextMutedBrush");
        _noPreview.Foreground = Res("TextFaintBrush");
        _viewInfo.Foreground = Res("TextMutedBrush");
        _viewCounter.Foreground = Res("TextMutedBrush");
        _viewLinked.Foreground = new SolidColorBrush(Color.FromRgb(0x34, 0xD3, 0x99));

        // ---- the list page
        _listPage.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _listPage.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _listPage.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _listPage.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var top = new DockPanel { Margin = new Thickness(16, 14, 16, 6) };
        var refresh = BarButton("↻ Relire", () => _ = LoadAsync());
        DockPanel.SetDock(refresh, Dock.Right);
        top.Children.Add(refresh);
        var chips = new StackPanel { Orientation = Orientation.Horizontal };
        chips.Children.Add(new TextBlock { Text = "CORBEILLE DE WINDOWS", FontWeight = FontWeights.Bold, FontSize = 14, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) });
        foreach (var (f, label) in new[] { (Filter.Pictures, "Images"), (Filter.Videos, "Vidéos"), (Filter.All, "Tout") })
        {
            var chip = BarButton(label, () => { _filter = f; ApplyFilter(); });
            chip.Padding = new Thickness(12, 4, 12, 4);
            chip.Margin = new Thickness(0, 0, 6, 0);
            _chips[f] = chip;
            chips.Children.Add(chip);
        }
        chips.Children.Add(_count);
        top.Children.Add(chips);
        _listPage.Children.Add(top);

        var hint = new TextBlock
        {
            Text = "Les fichiers que tu as supprimés sur ce PC, tous disques. Double-clic pour voir en grand ; Ctrl ou Maj pour en choisir plusieurs. " +
                   "« Relier aux Archives » en fait une copie dans les Archives, l'original reste dans la corbeille.",
            Foreground = Res("TextFaintBrush"), FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(16, 0, 16, 8),
        }.SmallText();
        Grid.SetRow(hint, 1);
        _listPage.Children.Add(hint);

        _list.SelectionMode = SelectionMode.Extended;
        _list.Background = Brushes.Transparent;
        _list.BorderThickness = new Thickness(0);
        _list.Foreground = Res("TextBrush");
        _list.Margin = new Thickness(10, 0, 10, 0);
        _list.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        VirtualizingPanel.SetIsVirtualizing(_list, true);
        VirtualizingPanel.SetVirtualizationMode(_list, VirtualizationMode.Recycling);
        _list.ItemContainerStyle = RowStyle();
        _list.SelectionChanged += (_, _) => UpdateActions();
        _list.MouseDoubleClick += (_, e) => { if (ItemOf(e.OriginalSource) is { } i) { OpenViewer(_shown.IndexOf(i)); e.Handled = true; } };
        _list.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && _list.SelectedItem is FrameworkElement { Tag: RecycleBinItem i }) { OpenViewer(_shown.IndexOf(i)); e.Handled = true; }
            if (e.Key == Key.Delete && Chosen().Count > 0) { _ = DeleteAsync(Chosen()); e.Handled = true; }
        };
        Grid.SetRow(_list, 2);
        _listPage.Children.Add(_list);

        var bar = new DockPanel { Margin = new Thickness(16, 10, 16, 14) };
        var actions = new StackPanel { Orientation = Orientation.Horizontal };
        _restore = BarButton("Restaurer", () => _ = RestoreAsync(Chosen()));
        _link = BarButton("Relier aux Archives", () => _ = LinkAsync(Chosen()), primary: true);
        _delete = BarButton("Supprimer définitivement", () => _ = DeleteAsync(Chosen()));
        _delete.Foreground = new SolidColorBrush(Color.FromRgb(0xF8, 0x71, 0x71));
        foreach (var b in new[] { _restore, _link, _delete }) { b.Margin = new Thickness(8, 0, 0, 0); actions.Children.Add(b); }
        DockPanel.SetDock(actions, Dock.Right);
        bar.Children.Add(actions);
        bar.Children.Add(_status);
        Grid.SetRow(bar, 3);
        _listPage.Children.Add(bar);

        // ---- the viewer page: the item, then its bar
        _viewerPage.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _viewerPage.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _image.Background = Res("Surface1Brush");
        _viewerPage.Children.Add(_image);
        _viewerPage.Children.Add(_video);
        _viewerPage.Children.Add(_noPreview);
        var vbar = new Grid { Margin = new Thickness(16, 8, 16, 14) };
        vbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        vbar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        vbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var nav = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        nav.Children.Add(BarButton("‹", () => Step(-1)));
        nav.Children.Add(_viewCounter);
        nav.Children.Add(BarButton("›", () => Step(1)));
        vbar.Children.Add(nav);
        var text = new StackPanel { Margin = new Thickness(16, 0, 16, 0), VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(_viewTitle);
        text.Children.Add(_viewInfo);
        Grid.SetColumn(text, 1);
        vbar.Children.Add(text);
        var vactions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        vactions.Children.Add(_viewLinked);
        vactions.Children.Add(BarButton("Restaurer", () => { if (Current() is { } i) _ = RestoreAsync(new() { i }); }));
        _viewLink = BarButton("Relier aux Archives", () => { if (Current() is { } i) _ = LinkAsync(new() { i }); }, primary: true);
        vactions.Children.Add(_viewLink);
        var vdelete = BarButton("Supprimer définitivement", () => { if (Current() is { } i) _ = DeleteAsync(new() { i }); });
        vdelete.Foreground = _delete.Foreground;
        vactions.Children.Add(vdelete);
        vactions.Children.Add(BarButton("Fermer", CloseViewer));
        foreach (UIElement c in vactions.Children) if (c is Button b) b.Margin = new Thickness(8, 0, 0, 0);
        Grid.SetColumn(vactions, 2);
        vbar.Children.Add(vactions);
        Grid.SetRow(vbar, 1);
        vbar.Background = Brushes.Transparent;
        vbar.MouseWheel += (_, e) => { Step(e.Delta < 0 ? 1 : -1); e.Handled = true; };
        _viewerPage.Children.Add(vbar);

        var root = new Grid { Background = Res("AppBgBrush") };
        root.Children.Add(_listPage);
        root.Children.Add(_viewerPage);
        Content = root;

        PreviewKeyDown += (_, e) =>
        {
            if (_viewerPage.Visibility != Visibility.Visible) { if (e.Key == Key.Escape) { Close(); e.Handled = true; } return; }
            switch (e.Key)
            {
                case Key.Left: Step(-1); e.Handled = true; break;
                case Key.Right: Step(1); e.Handled = true; break;
                case Key.Escape: CloseViewer(); e.Handled = true; break;
                case Key.Space when _video.Visibility == Visibility.Visible: _video.TogglePlay(); e.Handled = true; break;
            }
        };
        Closed += (_, _) => _video.Close();
        Loaded += async (_, _) => await LoadAsync();
        ShowChips();
        UpdateActions();
    }

    /// <summary>Opens the window (never in a profile slot: it reads and changes this PC's own files).</summary>
    public static void Open(Window? owner)
    {
        if (AppPaths.InSlot) return;
        new RecycleBinWindow { Owner = owner }.Show();
    }

    /// <summary>For the headless capture (--screenshot Corbeille:Viewer): the first item shown large.</summary>
    internal void OpenFirstForScreenshot() => OpenViewer(0);

    private static Brush Res(string key) => (Brush)Application.Current.FindResource(key);

    private static Button BarButton(string text, Action onClick, bool primary = false)
    {
        var button = new Button
        {
            Content = text,
            Padding = new Thickness(14, 6, 14, 6),
            Cursor = Cursors.Hand,
            Style = Application.Current.TryFindResource(primary ? "PrimaryButtonStyle" : "SecondaryButtonStyle") as Style,
        };
        button.Click += (_, _) => onClick();
        return button;
    }

    // A row: no system blue, a soft highlight when chosen.
    private static Style RowStyle() => (Style)XamlReader.Parse(
        """
        <Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" TargetType="ListBoxItem">
            <Setter Property="Padding" Value="6,4"/>
            <Setter Property="Margin" Value="0,1"/>
            <Setter Property="Template">
                <Setter.Value>
                    <ControlTemplate TargetType="ListBoxItem">
                        <Border x:Name="Bg" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" Background="Transparent" CornerRadius="6" Padding="{TemplateBinding Padding}">
                            <ContentPresenter/>
                        </Border>
                        <ControlTemplate.Triggers>
                            <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Bg" Property="Background" Value="#1AFFFFFF"/></Trigger>
                            <Trigger Property="IsSelected" Value="True"><Setter TargetName="Bg" Property="Background" Value="#405B8CFF"/></Trigger>
                        </ControlTemplate.Triggers>
                    </ControlTemplate>
                </Setter.Value>
            </Setter>
        </Style>
        """);

    private static bool IsPicture(RecycleBinItem i) => !i.IsFolder && PictureExtensions.Contains(Path.GetExtension(i.OriginalPath));
    private static bool IsVideo(RecycleBinItem i) => !i.IsFolder && MediaKinds.IsVideo(i.OriginalPath);

    // ------------------------------------------------------------------ the list

    private async Task LoadAsync()
    {
        _status.Text = "Lecture de la corbeille…";
        try
        {
            _all = await Task.Run(RecycleBin.List);
            _status.Text = "";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            _status.Text = "La corbeille n'a pas pu être lue : " + e.Message;
        }
        ApplyFilter();
    }

    private void ShowChips()
    {
        foreach (var (f, chip) in _chips)
        {
            chip.Background = f == _filter ? Res("AccentBrush") : Res("Surface2Brush");
            chip.Foreground = f == _filter ? Brushes.White : Res("TextBrush");
        }
    }

    private void ApplyFilter()
    {
        ShowChips();
        _shown = _filter switch
        {
            Filter.Pictures => _all.Where(IsPicture).ToList(),
            Filter.Videos => _all.Where(IsVideo).ToList(),
            _ => _all.OrderByDescending(i => IsPicture(i) || IsVideo(i)).ThenByDescending(i => i.DeletedAt).ToList(),
        };
        _list.ItemsSource = _shown.Select(Row).ToList();
        var pictures = _all.Count(IsPicture);
        var videos = _all.Count(IsVideo);
        _count.Text = $"{_shown.Count} affiché(s) · {pictures} image(s), {videos} vidéo(s), {_all.Count} en tout · {ServerWindow.Size(_shown.Sum(i => i.Size))}";
        if (_shown.Count == 0 && _status.Text.Length == 0)
            _status.Text = _all.Count == 0 ? "La corbeille est vide." : "Rien de ce genre dans la corbeille : essaie « Tout ».";
        UpdateActions();
    }

    private FrameworkElement Row(RecycleBinItem item)
    {
        var row = new Grid { Tag = item, Background = Brushes.Transparent };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(76) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var box = new Border
        {
            Width = 64, Height = 64, CornerRadius = new CornerRadius(5), Background = Res("Surface2Brush"), ClipToBounds = true,
            Child = new TextBlock { Text = item.IsFolder ? "📁" : IsVideo(item) ? "🎬" : IsPicture(item) ? "🖼" : "📄", FontSize = 22, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        var loaded = false;
        box.Loaded += (_, _) => { if (!loaded) { loaded = true; _ = LoadThumbAsync(item, box); } };
        row.Children.Add(box);

        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 12, 0) };
        text.Children.Add(new TextBlock { Text = item.Name + (Linked.Contains(item.InfoPath) ? "   ✓ dans les Archives" : ""), FontWeight = FontWeights.SemiBold, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis });
        text.Children.Add(new TextBlock { Text = Path.GetDirectoryName(item.OriginalPath) ?? "", Foreground = Res("TextFaintBrush"), FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis }.SmallText());
        Grid.SetColumn(text, 1);
        row.Children.Add(text);

        var right = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
        right.Children.Add(new TextBlock { Text = Deleted(item), Foreground = Res("TextMutedBrush"), FontSize = 12, HorizontalAlignment = HorizontalAlignment.Right });
        right.Children.Add(new TextBlock { Text = ServerWindow.Size(item.Size), Foreground = Res("TextFaintBrush"), FontSize = 11, HorizontalAlignment = HorizontalAlignment.Right }.SmallText());
        Grid.SetColumn(right, 2);
        row.Children.Add(right);
        return row;
    }

    private static string Deleted(RecycleBinItem i) => i.DeletedAt == DateTime.MinValue ? "supprimé (date inconnue)" : $"supprimé le {i.DeletedAt:dd/MM/yyyy HH:mm}";

    // The small picture of a row: the picture itself decoded small, a video's poster frame (ffmpeg, when there).
    private static async Task LoadThumbAsync(RecycleBinItem item, Border box)
    {
        if (!IsPicture(item) && !IsVideo(item)) return;
        await ThumbGate.WaitAsync();
        ImageSource? image;
        try
        {
            image = await Task.Run(() => Decode(item, 144));
        }
        finally { ThumbGate.Release(); }
        if (image is not null) box.Child = new Image { Source = image, Stretch = Stretch.UniformToFill };
    }

    private static BitmapImage? Decode(RecycleBinItem item, int width)
    {
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bmp.DecodePixelWidth = width;
            if (IsVideo(item)) bmp.StreamSource = new MemoryStream(VideoPosters.Jpeg(item.DataPath), writable: false);
            else { bmp.UriSource = new Uri(item.DataPath); MediaImage.TurnUpright(bmp, item.DataPath); }
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch (Exception e) when (e is IOException or NotSupportedException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or System.Runtime.InteropServices.COMException)
        {
            return null; // a format this PC has no codec for (HEIC without the extension…): the icon stays
        }
    }

    private static RecycleBinItem? ItemOf(object source)
    {
        for (var d = source as DependencyObject; d is not null; d = VisualTreeHelper.GetParent(d))
        {
            if (d is ListBoxItem { Content: FrameworkElement { Tag: RecycleBinItem i } }) return i;
            if (d is FrameworkElement { Tag: RecycleBinItem j }) return j;
            if (d is ListBox) return null;
        }
        return null;
    }

    private List<RecycleBinItem> Chosen() =>
        _list.SelectedItems.OfType<FrameworkElement>().Select(r => r.Tag).OfType<RecycleBinItem>().ToList();

    private void UpdateActions()
    {
        var chosen = Chosen();
        _restore.IsEnabled = chosen.Count > 0;
        _delete.IsEnabled = chosen.Count > 0;
        _link.IsEnabled = chosen.Any(i => (IsPicture(i) || IsVideo(i)) && !Linked.Contains(i.InfoPath));
        foreach (var b in new[] { _restore, _link, _delete }) b.Opacity = b.IsEnabled ? 1 : 0.45; // the shared button styles have no disabled look
        if (chosen.Count > 0) _status.Text = $"{chosen.Count} choisi(s) · {ServerWindow.Size(chosen.Sum(i => i.Size))}";
        else if (_status.Text.Contains("choisi(s)")) _status.Text = "";
    }

    // ------------------------------------------------------------------ the viewer

    private RecycleBinItem? Current() => _viewIndex >= 0 && _viewIndex < _shown.Count ? _shown[_viewIndex] : null;

    private void OpenViewer(int index)
    {
        if (index < 0 || index >= _shown.Count) return;
        _listPage.Visibility = Visibility.Collapsed;
        _viewerPage.Visibility = Visibility.Visible;
        ShowItem(index);
        Focus();
    }

    private void CloseViewer()
    {
        _video.Close();
        _image.Source = null;
        _viewerPage.Visibility = Visibility.Collapsed;
        _listPage.Visibility = Visibility.Visible;
        if (Current() is { } shown)
        {
            var row = _list.Items.OfType<FrameworkElement>().FirstOrDefault(r => ReferenceEquals(r.Tag, shown));
            if (row is not null) { _list.SelectedItem = row; _list.ScrollIntoView(row); }
        }
        _viewIndex = -1;
        _list.Focus();
    }

    private void Step(int delta)
    {
        if (_shown.Count == 0) return;
        var next = Math.Clamp(_viewIndex + delta, 0, _shown.Count - 1);
        if (next != _viewIndex) ShowItem(next);
    }

    private void ShowItem(int index)
    {
        _viewIndex = index;
        var version = ++_viewVersion;
        var item = _shown[index];
        _viewCounter.Text = $"{index + 1} / {_shown.Count}";
        _viewTitle.Text = item.Name;
        _viewInfo.Text = $"{Deleted(item)} · {ServerWindow.Size(item.Size)} · était dans {Path.GetDirectoryName(item.OriginalPath)}";
        var media = IsPicture(item) || IsVideo(item);
        var linked = Linked.Contains(item.InfoPath);
        _viewLinked.Visibility = linked ? Visibility.Visible : Visibility.Collapsed;
        _viewLink.Visibility = media && !linked ? Visibility.Visible : Visibility.Collapsed;

        _video.Close();
        _image.Source = null;
        _image.Visibility = IsPicture(item) ? Visibility.Visible : Visibility.Collapsed;
        _video.Visibility = IsVideo(item) ? Visibility.Visible : Visibility.Collapsed;
        _noPreview.Visibility = media ? Visibility.Collapsed : Visibility.Visible;
        _noPreview.Text = item.IsFolder ? "Un dossier supprimé : « Restaurer » le remet en entier à sa place." : "Pas d'aperçu pour ce fichier.";
        if (IsVideo(item)) _video.Open(item.DataPath);
        else if (IsPicture(item))
        {
            _ = Task.Run(() => Decode(item, 2400)).ContinueWith(t =>
            {
                if (version != _viewVersion) return;
                if (t.Result is { } img) _image.Source = img;
                else { _image.Visibility = Visibility.Collapsed; _noPreview.Text = "Ce PC ne sait pas afficher cette image (format sans décodeur)."; _noPreview.Visibility = Visibility.Visible; }
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }
    }

    // ------------------------------------------------------------------ the actions

    private async Task RestoreAsync(List<RecycleBinItem> items)
    {
        if (items.Count == 0) return;
        if (Current() is { } c && items.Contains(c)) _video.Close(); // the player holds the file
        var failed = new List<string>();
        var places = new List<string>();
        await Task.Run(() =>
        {
            foreach (var i in items)
            {
                try { places.Add(RecycleBin.Restore(i)); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { failed.Add($"{i.Name} ({e.Message})"); }
            }
        });
        AfterChange(items);
        _status.Text = (places.Count == 1 ? $"Restauré : {places[0]}" : $"{places.Count} élément(s) restauré(s) à leur place d'origine.")
                       + (failed.Count > 0 ? $"  Pas restauré(s) : {string.Join(" ; ", failed)}" : "");
    }

    private async Task DeleteAsync(List<RecycleBinItem> items)
    {
        if (items.Count == 0) return;
        var what = items.Count == 1 ? $"« {items[0].Name} »" : $"ces {items.Count} éléments ({ServerWindow.Size(items.Sum(i => i.Size))})";
        if (MessageBox.Show(this, $"Supprimer définitivement {what} de la corbeille ?\n\nCe ne pourra pas être annulé.",
                "Supprimer définitivement", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        if (Current() is { } c && items.Contains(c)) _video.Close();
        var failed = new List<string>();
        await Task.Run(() =>
        {
            foreach (var i in items)
            {
                try { RecycleBin.DeleteForGood(i); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { failed.Add($"{i.Name} ({e.Message})"); }
            }
        });
        AfterChange(items);
        _status.Text = $"{items.Count - failed.Count} élément(s) supprimé(s) définitivement."
                       + (failed.Count > 0 ? $"  Pas supprimé(s) : {string.Join(" ; ", failed)}" : "");
    }

    // A copy of each picture or video becomes a photo of the Archives (album « Récupérées »), as the Archives' own
    // « Importer » does. The original stays in the bin.
    private async Task LinkAsync(List<RecycleBinItem> items)
    {
        var todo = items.Where(i => (IsPicture(i) || IsVideo(i)) && !Linked.Contains(i.InfoPath)).ToList();
        if (todo.Count == 0) return;
        var failed = new List<string>();
        var done = 0;
        await Task.Run(() =>
        {
            var factory = new SqliteConnectionFactory();
            var albums = new PhotoAlbumRepository(factory);
            var photos = new PhotoRepository(factory);
            var storage = new MediaStorage();
            var album = albums.GetAll().FirstOrDefault(a => string.Equals(a.Name, RecoveredAlbum, StringComparison.OrdinalIgnoreCase))?.Id
                        ?? albums.Add(new PhotoAlbum { Name = RecoveredAlbum, CreatedAt = DateTime.Now });
            var duplicates = new ArchiveDuplicates(factory);
            foreach (var i in todo)
            {
                try
                {
                    // Already in the Archives (same content): counted as linked, not copied a second time.
                    var hash = ArchiveDuplicates.HashOf(i.DataPath);
                    if (!duplicates.Contains(hash))
                    {
                        var taken = PhotoTakenDate.ReadAsync(i.DataPath, i.Name).GetAwaiter().GetResult();
                        var relative = storage.ImportArchivePhoto(i.DataPath);
                        photos.Add(new Photo { ImagePath = relative, AlbumId = album, TakenDate = taken, ImportedAt = DateTime.Now });
                        duplicates.Add(hash);
                    }
                    lock (Linked) Linked.Add(i.InfoPath);
                    done++;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { failed.Add($"{i.Name} ({e.Message})"); }
            }
        });
        if (done > 0 && Sync.SyncService.Instance.Settings.IsPaired) _ = Sync.SyncService.Instance.RunAsync();
        var keep = Current();
        ApplyFilter(); // the ✓ in the rows
        if (keep is not null && _viewerPage.Visibility == Visibility.Visible) ShowItem(Math.Max(0, _shown.IndexOf(keep)));
        _status.Text = (done == 1 ? $"Reliée aux Archives › {RecoveredAlbum}." : $"{done} élément(s) reliés aux Archives › {RecoveredAlbum}.")
                       + (failed.Count > 0 ? $"  Pas copié(s) : {string.Join(" ; ", failed)}" : "");
    }

    // Items gone from the bin: out of the list; the viewer goes on with the next one, or back to the list.
    private void AfterChange(List<RecycleBinItem> gone)
    {
        var viewing = _viewerPage.Visibility == Visibility.Visible;
        var at = _viewIndex;
        _all = _all.Where(i => File.Exists(i.InfoPath)).ToList();
        ApplyFilter();
        if (!viewing) return;
        if (_shown.Count == 0) { _viewIndex = -1; CloseViewer(); return; }
        ShowItem(Math.Clamp(at, 0, _shown.Count - 1));
    }
}
