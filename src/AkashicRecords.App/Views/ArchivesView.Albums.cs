using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AkashicRecords.Domain;

namespace AkashicRecords.App.Views;

// The albums of the sidebar, what the right click offers on every album (normal app and profile slot alike):
//  - « Ranger l'album » / « Ressortir »: a put-away album (PhotoAlbum.HiddenAt, synced) leaves the list and its photos
//    leave « Tout » and the favourites; it is kept, listed under « Albums rangés (N) » (collapsed) at the bottom, and
//    opens normally from there;
//  - « Renommer… »: a new name (the phone: « Renommer » in the album's long-press bar);
//  - « Supprimer l'album… »: the album and its photos go to the Corbeille Akashic together; restoring the album there
//    brings them back.
// The phone offers the same two actions (long press on an album chip, archives/PhotoAlbums.kt).
public partial class ArchivesView
{
    // « Albums rangés »: open or closed, for this session (opens by itself while one of them is the open album).
    private bool _showHiddenAlbums;

    private void AddAlbumActions(ContextMenu menu, PhotoAlbum album)
    {
        var rename = new MenuItem { Header = "Renommer…" };
        rename.Click += (_, _) => RenameAlbum(album);
        menu.Items.Add(rename);
        var hide = new MenuItem { Header = album.IsHidden ? "Ressortir" : "Ranger l'album" };
        hide.Click += (_, _) => SetAlbumHidden(album, !album.IsHidden);
        var delete = new MenuItem { Header = "Supprimer l'album…" };
        delete.Click += (_, _) => DeleteAlbum(album);
        menu.Items.Add(hide);
        menu.Items.Add(delete);
    }

    // « Renommer… »: the same rules as « Nouvel album » (not empty, not the name of another album).
    private void RenameAlbum(PhotoAlbum album)
    {
        var name = PromptForText("Renommer l'album", "Nouveau nom", album.Name)?.Trim();
        if (string.IsNullOrEmpty(name) || name == album.Name) return;
        if (_albumRepo.GetAll().Any(a => a.Id != album.Id && string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            MessageBox.Show($"Un album « {name} » existe déjà.", "Renommer l'album", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        _albumRepo.Rename(album.Id, name);
        BuildAlbumList();
        RefreshGrid();
    }

    private void SetAlbumHidden(PhotoAlbum album, bool hidden)
    {
        _albumRepo.SetHidden(album.Id, hidden);
        // Put away while open: back to « Tout » (the album waits under « Albums rangés »).
        if (hidden && _albumFilterId == album.Id) ShowAllPhotos();
        BuildAlbumList();
        RefreshGrid();
    }

    private void DeleteAlbum(PhotoAlbum album)
    {
        var count = _photoRepo.GetAll().Count(p => p.AlbumId == album.Id);
        var question = count == 0
            ? $"Supprimer l'album « {album.Name} » ?"
            : $"Supprimer l'album « {album.Name} » et ses {count} photo(s) ?";
        if (!ConfirmDelete.ToBin(question, "PhotoAlbum", album.Id)) return;
        if (_albumFilterId == album.Id) ShowAllPhotos();
        BuildAlbumList();
        RefreshGrid();
    }

    private void ShowAllPhotos()
    {
        _albumFilterId = null;
        _config.ArchivesAlbumFilterId = null;
        _favoritesOnly = false;
        _config.ArchivesFavoritesOnly = false;
        FavoritesToggle.IsChecked = false;
        AllPhotosToggle.IsChecked = true;
    }

    // « Albums rangés (N) »: one quiet row (not a ToggleButton: the album rows are found by their ToggleButton tag),
    // ▸ closed, ▾ open.
    private Button BuildHiddenAlbumsHeader(int count)
    {
        var text = new TextBlock
        {
            Text = $"{(_showHiddenAlbums ? "▾" : "▸")}  Albums rangés ({count})",
            FontSize = 12.5,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        text.SetResourceReference(TextBlock.ForegroundProperty, _styler.IsNew ? "Rd.InkSoft" : "TextMutedBrush");
        var button = new Button
        {
            Content = text,
            Margin = new Thickness(0, 10, 0, 2),
            Padding = new Thickness(10, 7, 10, 7),
            Cursor = Cursors.Hand,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            ToolTip = _showHiddenAlbums ? "Masquer les albums rangés" : "Voir les albums rangés",
            Template = HiddenHeaderTemplate(),
        };
        button.Click += (_, _) =>
        {
            _showHiddenAlbums = !_showHiddenAlbums;
            BuildAlbumList();
        };
        return button;
    }

    // ------------------------------------------------------------------ headless captures (App --screenshot Archives:…)

    /// <summary>The album menu opened for a capture (its own popup: App draws it over the window's picture).</summary>
    public static ContextMenu? ScreenshotMenu { get; private set; }

    /// <summary>The album row the menu belongs to (the menu is drawn under it, as a right click there opens it).</summary>
    public static FrameworkElement? ScreenshotMenuAnchor { get; private set; }

    /// <summary>While true the capture waits (the delete question is open; it is captured from outside).</summary>
    public static bool ScreenshotHold { get; private set; }

    // AlbumMenu: the right-click menu of the first album; AlbumsRanges: « Albums rangés » open on its first album;
    // AlbumDelete: nothing any more (a delete asks no question now: it goes to the bin with « Annuler »; a capture must
    // never delete).
    private void AlbumsForScreenshot(string what)
    {
        var albums = _albumRepo.GetAll();
        if (what == "AlbumsRanges" && albums.FirstOrDefault(a => a.IsHidden) is { } hidden)
        {
            _showHiddenAlbums = true;
            _albumFilterId = hidden.Id;
            BuildAlbumList();
            RefreshGrid();
            return;
        }
        BuildAlbumList();
        RefreshGrid();
        var row = AlbumList.Children.OfType<System.Windows.Controls.Primitives.ToggleButton>().FirstOrDefault(r => r.Tag is int);
        if (what == "AlbumMenu" && row?.ContextMenu is { } menu)
        {
            ScreenshotMenu = menu;
            ScreenshotMenuAnchor = row;
        }
    }

    private static ControlTemplate? _hiddenHeaderTemplate;

    private static ControlTemplate HiddenHeaderTemplate()
    {
        if (_hiddenHeaderTemplate is not null) return _hiddenHeaderTemplate;
        var template = new ControlTemplate(typeof(Button));
        var border = new FrameworkElementFactory(typeof(Border), "Bg");
        border.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
        border.SetValue(Border.PaddingProperty, new TemplateBindingExtension(PaddingProperty));
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Left);
        border.AppendChild(presenter);
        template.VisualTree = border;
        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Border.BackgroundProperty, new SolidColorBrush(Color.FromArgb(0x22, 0x80, 0x80, 0x80)), "Bg"));
        template.Triggers.Add(hover);
        return _hiddenHeaderTemplate = template;
    }
}
