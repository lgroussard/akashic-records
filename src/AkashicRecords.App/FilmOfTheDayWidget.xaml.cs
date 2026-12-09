using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AkashicRecords.Domain;

namespace AkashicRecords.App;

// Ambient, discreet desktop projection of the day's film pick (§32-34). Dumb widget: MainWindow
// supplies the already-chosen film. Hides on close (like MusicPlayerWindow) and only truly closes
// via ForceClose() on app exit.
public partial class FilmOfTheDayWidget : Window
{
    // Set only via ForceClose() when the app is genuinely exiting; otherwise closing hides the window.
    private bool _isExiting;

    // Raised when the user clicks the ✕ button so MainWindow can persist ShowFilmOfTheDay=false
    // and uncheck the tray item.
    public event Action? HideRequested;

    // Raised continuously while the widget moves so MainWindow can keep its in-memory position current.
    public event Action<double, double>? PositionChanged;

    // Raised once when a drag finishes so MainWindow can persist the final position to disk
    // (one write per drag rather than one per LocationChanged).
    public event Action<double, double>? PositionCommitted;

    private WatchlistItem? _film;
    private string? _filmCover;
    private WatchlistItem? _anim;
    private string? _animCover;
    private bool _showingAnimation;

    // « Style des widgets »: Classique = the XAML's W.* values; Nouveau = Collections' screening room (designed dark).
    private readonly Themes.WidgetStyler _styler;

    public FilmOfTheDayWidget(AkashicRecords.Infrastructure.Configuration.AppConfig config)
    {
        InitializeComponent();
        _styler = new Themes.WidgetStyler(WidgetCard, Themes.RedesignTheme.Section.Collections, config,
            Themes.WidgetStyler.NouveauValues(title: 15),
            [.. Themes.WidgetStyler.CommonAliases, ("W.Hint", "Rd.InkMuted"), ("W.Tile", "Rd.Coll.PosterFallback")]);
        _styler.Apply();
        LocationChanged += (_, _) => PositionChanged?.Invoke(Left, Top);
        _search = new AkashicRecords.Infrastructure.Web.ImageSearchService(config.TmdbApiKey, config.PinterestToken);
    }

    /// <summary>« Style des widgets » or « Thème » changed: restyles the open widget at once.</summary>
    public void ApplyWidgetStyle() => _styler.Apply();

    // Raised by ↻: MainWindow moves the day's shift (FilmPicks.Next) and supplies the new picks.
    public event Action? RerollRequested;

    // « Ouvrir dans Collections » / « Vu ✓ » in the flyout: MainWindow opens the main window on « À voir » or files the
    // film in Collections at the chosen tier.
    public event Action<WatchlistItem>? OpenRequested;
    public event Action<WatchlistItem, Tier>? WatchedRequested;

    private readonly AkashicRecords.Infrastructure.Web.ImageSearchService _search;
    private readonly Dictionary<string, string?> _synopses = new();

    // Supplies both daily picks (film + animated film). MainWindow resolves the covers.
    // Film first, then Animation (FilmPicks, as in Collections): the switch under the title shows the other pick.
    public void ShowPicks(WatchlistItem? film, string? filmCover, WatchlistItem? anim, string? animCover)
    {
        var wasAnimation = _showingAnimation && _anim?.Id == anim?.Id && anim is not null;
        _film = film;
        _filmCover = filmCover;
        _anim = anim;
        _animCover = animCover;
        // A refresh keeps the animated film shown when it is still the pick; otherwise the film comes first.
        _showingAnimation = film is null || (wasAnimation && anim is not null);
        DetailsPopup.IsOpen = false;
        Render();
    }

    private WatchlistItem? Current => _showingAnimation ? _anim : _film;

    private void Render()
    {
        var current = Current;
        var cover = _showingAnimation ? _animCover : _filmCover;
        var both = _film is not null && _anim is not null;
        FlipHint.Visibility = both ? Visibility.Visible : Visibility.Collapsed;
        FlipText.Text = _showingAnimation ? "Voir le film ›" : "Voir le film d'animation ›";

        if (current is null) return;

        InfoTitleText.Text = current.Title;
        InfoCategoryText.Text = _showingAnimation ? "Film d'animation" : "Film";
        InfoPriorityText.Text = PriorityLabel(current.Priority);

        PosterImage.Source = cover is not null && File.Exists(cover) ? TryLoad(cover) : null;
        if (PosterImage.Source is not null)
        {
            PosterImage.Visibility = Visibility.Visible;
            PosterFallback.Visibility = Visibility.Collapsed;
        }
        else
        {
            PosterImage.Visibility = Visibility.Collapsed;
            PosterFallback.Text = current.Title;
            PosterFallback.Visibility = Visibility.Visible;
        }
    }

    private static string PriorityLabel(WatchPriority priority) => priority switch
    {
        WatchPriority.ShouldWatchSomeday => "À voir un jour",
        WatchPriority.WantToWatch => "Envie de voir",
        WatchPriority.NeedToWatch => "À voir absolument",
        _ => string.Empty
    };

    private void FlipButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_showingAnimation && _film is not null) _showingAnimation = false;
        else if (!_showingAnimation && _anim is not null) _showingAnimation = true;
        else return;
        DetailsPopup.IsOpen = false;
        Render();
    }

    private void RerollButton_OnClick(object sender, RoutedEventArgs e) => RerollRequested?.Invoke();

    // The poster: the flyout with the synopsis (looked up online once per title), « Ouvrir dans Collections », « Vu ✓ ».
    private async void PosterButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (Current is not { } film) return;
        if (DetailsPopup.IsOpen) { DetailsPopup.IsOpen = false; return; }
        DetailsTitle.Text = film.Title;
        DetailsPopup.IsOpen = true;
        if (_synopses.TryGetValue(film.Title, out var known))
        {
            DetailsSynopsis.Text = known ?? "Pas de synopsis trouvé.";
            return;
        }
        DetailsSynopsis.Text = "Recherche du synopsis…";
        var synopsis = await _search.TryFindSynopsisAsync(film.Title, film.Category == WatchlistCategory.FilmAnimation);
        if (synopsis is not null || System.Net.NetworkInformation.NetworkInterface.GetIsNetworkAvailable()) _synopses[film.Title] = synopsis;
        if (Current?.Id == film.Id && DetailsPopup.IsOpen) DetailsSynopsis.Text = synopsis ?? "Pas de synopsis trouvé.";
    }

    private void OpenInCollections_OnClick(object sender, RoutedEventArgs e)
    {
        if (Current is not { } film) return;
        DetailsPopup.IsOpen = false;
        OpenRequested?.Invoke(film);
    }

    // « Vu ✓ »: which tier, then MainWindow files it (the widget then shows the next pick).
    private void WatchedButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (Current is not { } film) return;
        var menu = new ContextMenu { PlacementTarget = WatchedButton, Placement = PlacementMode.Bottom };
        menu.Items.Add(new MenuItem { Header = "Quel tier ?", IsEnabled = false });
        foreach (var tier in Enum.GetValues<Tier>())
        {
            var entry = new MenuItem { Header = $"Tier {tier}" };
            entry.Click += (_, _) =>
            {
                DetailsPopup.IsOpen = false;
                WatchedRequested?.Invoke(film, tier);
            };
            menu.Items.Add(entry);
        }
        menu.IsOpen = true;
    }

    private static BitmapImage? TryLoad(string path)
    {
        try { return LoadImage(path); }
        catch { return null; }
    }

    private void HideButton_OnClick(object sender, RoutedEventArgs e)
    {
        Hide();
        HideRequested?.Invoke();
    }

    // Only DragMove when the click didn't originate on an interactive control, otherwise
    // buttons would never receive the mouse (capture steals it first).
    private void Root_OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (IsInteractiveOrigin(e.OriginalSource as DependencyObject)) return;
        try
        {
            // DragMove blocks until the mouse button is released; on return a drag ran, so
            // persist the final position once (skipped if DragMove throws).
            DragMove();
            PositionCommitted?.Invoke(Left, Top);
        }
        catch { /* DragMove throws if button already released */ }
    }

    private static bool IsInteractiveOrigin(DependencyObject? source)
    {
        while (source is not null)
        {
            if (source is ButtonBase or TextBoxBase) return true;
            source = VisualTreeHelper.GetParent(source);
        }
        return false;
    }

    // Loads fully into memory and releases the file handle immediately, so the cover file
    // can be deleted/replaced afterwards without "file in use" errors.
    private static BitmapImage LoadImage(string fullPath)
    {
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.DecodePixelWidth = 200;
        Views.MediaImage.SetSource(bitmap, fullPath);
        bitmap.EndInit();
        bitmap.Freeze();
        return bitmap;
    }

    // Lets MainWindow truly close the widget on real app exit.
    public void ForceClose()
    {
        _isExiting = true;
        Close();
    }

    // Closing (e.g. Alt+F4) hides instead of tearing down, so it can be reopened; only a real
    // app exit (ForceClose) lets it actually close.
    private void FilmOfTheDayWidget_OnClosing(object? sender, CancelEventArgs e)
    {
        if (_isExiting) return;
        e.Cancel = true;
        Hide();
        HideRequested?.Invoke();
    }
}
