using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using AkashicRecords.Domain;
using AkashicRecords.Infrastructure.Persistence;

namespace AkashicRecords.App.Views;

// « Style de l'app » = Nouveau: Archives (Themes\Redesign\Photos.* for Photos and Archive familiale, Documents.* for
// Documents; the open tab picks the set). Photos: the albums as a quiet list of folders, « Il y a un an aujourd'hui »,
// the photos by month under serif headings, the years on the right to jump through them. The grid keeps everything it
// had: async thumbnails, Ctrl+click picking, drag onto an album, the zoomable viewer. Classique never runs any of this.
public partial class ArchivesView
{
    private readonly Themes.SectionStyler _styler;
    private const double TileSize = 176;

    /// <summary>Archives paints its own translucent page in Nouveau (MainWindow drops its backdrop).</summary>
    public bool OwnsPage => _styler.IsNew;

    /// <summary>« Style de l'app » or « Thème » changed: restyles the open screen at once.</summary>
    public void ApplyAppStyle()
    {
        if (!ApplySectionStyle()) return;
        BuildAlbumList();
        RefreshGrid();
        DocumentsPane.Restyle();
    }

    // The open tab's personality on the root, and the parts of the layout that are not styles.
    private bool ApplySectionStyle()
    {
        _styler.Section = DocumentsTab.IsChecked == true ? Themes.RedesignTheme.Section.Documents : Themes.RedesignTheme.Section.Photos;
        var changed = _styler.Apply();
        var isNew = _styler.IsNew;
        AlbumColumn.Width = new GridLength(isNew ? 220 : 240);
        YearColumn.Width = new GridLength(isNew ? 72 : 0);
        DocumentsLockHint.Text = isNew && DocumentsTab.IsChecked == true ? "Chiffrés · se verrouillent en quittant l'onglet" : "";
        if (changed && IsLoaded)
        {
            BuildAlbumList();
            RefreshGrid();
            DocumentsPane.Restyle();
        }
        return changed;
    }

    private static DateTime PhotoDay(Photo photo) => (photo.TakenDate ?? photo.ImportedAt).Date;

    // ------------------------------------------------------------------ folders

    private ToggleButton BuildFolderRow(string title, int count, int? albumId)
    {
        var text = new TextBlock { FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis };
        text.Inlines.Add(new System.Windows.Documents.Run(title));
        var countRun = new System.Windows.Documents.Run($"  ·  {count.ToString("N0", CultureInfo.CurrentCulture)}") { FontSize = 12.5 };
        countRun.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "Rd.InkFaint");
        text.Inlines.Add(countRun);
        var row = new ToggleButton
        {
            Content = text,
            Margin = new Thickness(0, 0, 0, 2),
            Tag = albumId,
            Style = FolderRowStyle(),
        };
        row.Click += (_, _) => SelectAlbumRow(row, albumId);
        AcceptPhotoDrops(row, albumId);
        return row;
    }

    private static Style? _folderRowStyle;

    // A folder of the list: plain text in soft ink, the open one in full ink on a faint pill.
    private static Style FolderRowStyle()
    {
        if (_folderRowStyle is not null) return _folderRowStyle;
        var style = new Style(typeof(ToggleButton));
        style.Setters.Add(new Setter(BackgroundProperty, Brushes.Transparent));
        style.Setters.Add(new Setter(ForegroundProperty, new DynamicResourceExtension("Rd.InkSoft")));
        style.Setters.Add(new Setter(PaddingProperty, new Thickness(10, 7, 10, 7)));
        style.Setters.Add(new Setter(CursorProperty, Cursors.Hand));
        style.Setters.Add(new Setter(HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
        var template = new ControlTemplate(typeof(ToggleButton));
        var border = new FrameworkElementFactory(typeof(Border), "Bg");
        border.SetValue(BackgroundProperty, new TemplateBindingExtension(BackgroundProperty));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
        border.SetValue(Border.PaddingProperty, new TemplateBindingExtension(PaddingProperty));
        border.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));
        template.VisualTree = border;
        template.Triggers.Add(new Trigger
        {
            Property = UIElement.IsMouseOverProperty, Value = true,
            Setters = { new Setter(BackgroundProperty, new DynamicResourceExtension("Rd.Hover")) },
        });
        template.Triggers.Add(new Trigger
        {
            Property = ToggleButton.IsCheckedProperty, Value = true,
            Setters =
            {
                new Setter(BackgroundProperty, new DynamicResourceExtension("Rd.Selection")),
                new Setter(ForegroundProperty, new DynamicResourceExtension("Rd.Ink")),
                new Setter(FontWeightProperty, FontWeights.SemiBold),
            },
        });
        style.Setters.Add(new Setter(TemplateProperty, template));
        return _folderRowStyle = style;
    }

    // ------------------------------------------------------------------ tiles

    private static ControlTemplate? _tileTemplate;

    // A photo tile: the picture to its corners (rounded a little), a frame only when picked.
    private static void StyleTile(Button button)
    {
        if (_tileTemplate is null)
        {
            var template = new ControlTemplate(typeof(Button));
            var border = new FrameworkElementFactory(typeof(Border));
            border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(BackgroundProperty));
            border.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(BorderBrushProperty));
            border.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(BorderThicknessProperty));
            border.SetValue(Border.CornerRadiusProperty, new CornerRadius(4));
            border.SetValue(UIElement.ClipToBoundsProperty, true);
            border.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));
            template.VisualTree = border;
            _tileTemplate = template;
        }
        button.Template = _tileTemplate;
        button.Margin = new Thickness(0, 0, 6, 6);
        button.SetResourceReference(BackgroundProperty, "Rd.Field");
    }

    // ------------------------------------------------------------------ months, memory, years

    private readonly Dictionary<int, FrameworkElement> _yearAnchors = new();

    private void RenderPhotoGroups()
    {
        PhotoGroupsPanel.Children.Clear();
        _yearAnchors.Clear();
        var culture = CultureInfo.CurrentCulture;
        foreach (var month in _filteredPhotos.GroupBy(p => new DateTime(PhotoDay(p).Year, PhotoDay(p).Month, 1)).OrderByDescending(g => g.Key))
        {
            var heading = new TextBlock { Margin = new Thickness(0, 14, 0, 10), FontSize = 28 };
            heading.SetResourceReference(TextBlock.FontFamilyProperty, "Rd.Font.Display");
            heading.SetResourceReference(TextBlock.FontStyleProperty, "Rd.Font.DisplayStyle");
            heading.SetResourceReference(TextBlock.ForegroundProperty, "Rd.Ink");
            var name = month.Key.ToString("MMMM yyyy", culture);
            heading.Inlines.Add(new System.Windows.Documents.Run(char.ToUpper(name[0], culture) + name[1..]));
            var count = new System.Windows.Documents.Run($"  ·  {month.Count()} photo{(month.Count() > 1 ? "s" : "")}") { FontSize = 15 };
            count.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "Rd.InkMuted");
            heading.Inlines.Add(count);
            PhotoGroupsPanel.Children.Add(heading);
            _yearAnchors.TryAdd(month.Key.Year, heading);

            var tiles = new WrapPanel();
            foreach (var photo in month.OrderByDescending(PhotoDay)) tiles.Children.Add(CreateThumbnail(photo, TileSize));
            PhotoGroupsPanel.Children.Add(tiles);
        }
        RenderYearRail();
        RenderMemory();
    }

    private void RenderYearRail()
    {
        YearRail.Children.Clear();
        var first = true;
        foreach (var year in _yearAnchors.Keys.OrderByDescending(y => y))
        {
            var label = new TextBlock
            {
                Text = year.ToString(CultureInfo.InvariantCulture),
                FontSize = 12.5,
                FontWeight = first ? FontWeights.Bold : FontWeights.Normal,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 16),
                Cursor = Cursors.Hand,
                ToolTip = $"Aller en {year}",
            };
            label.SetResourceReference(TextBlock.ForegroundProperty, first ? "Rd.AccentText" : "Rd.InkFaint");
            var target = year;
            label.MouseLeftButtonUp += (_, _) =>
            {
                if (_yearAnchors.TryGetValue(target, out var anchor))
                {
                    var top = anchor.TransformToAncestor(GridScrollViewer).Transform(new Point(0, 0)).Y;
                    GridScrollViewer.ScrollToVerticalOffset(GridScrollViewer.VerticalOffset + top);
                }
            };
            YearRail.Children.Add(label);
            first = false;
        }
    }

    // « Il y a un an aujourd'hui »: the photos of this day in earlier years (all albums), when there are some and the
    // whole archive is shown (no album, favourite or search filter).
    private void RenderMemory()
    {
        MemoryHost.Child = null;
        if (_albumFilterId is not null || _favoritesOnly || SearchInput.Text.Trim().Length > 0) return;
        var today = DateTime.Today;
        var day = _photoRepo.GetAll()
            .Where(p => PhotoDay(p).Month == today.Month && PhotoDay(p).Day == today.Day && PhotoDay(p).Year < today.Year)
            .GroupBy(p => PhotoDay(p).Year).OrderByDescending(g => g.Key).FirstOrDefault();
        if (day is null) return;
        var photos = day.ToList();
        var years = today.Year - day.Key;

        var thumbHost = new Border { Width = 84, Height = 60, CornerRadius = new CornerRadius(4), ClipToBounds = true };
        thumbHost.SetResourceReference(Border.BackgroundProperty, "Rd.Field");
        var image = new Image { Stretch = Stretch.UniformToFill };
        thumbHost.Child = image;
        var fullPath = MediaStorage.ResolveFullPath(photos[0].ImagePath);
        _ = Task.Run(() => LoadImage(fullPath, 200)).ContinueWith(t => image.Source = t.Result, TaskScheduler.FromCurrentSynchronizationContext());

        var title = new TextBlock { Text = years == 1 ? "Il y a un an aujourd'hui" : $"Il y a {years} ans aujourd'hui", FontSize = 22 };
        title.SetResourceReference(TextBlock.FontFamilyProperty, "Rd.Font.Display");
        title.SetResourceReference(TextBlock.FontStyleProperty, "Rd.Font.DisplayStyle");
        title.SetResourceReference(TextBlock.ForegroundProperty, "Rd.Ink");
        var sub = new TextBlock
        {
            Text = $"{day.First().TakenDate?.ToString("d MMMM yyyy", CultureInfo.CurrentCulture) ?? PhotoDay(photos[0]).ToString("d MMMM yyyy", CultureInfo.CurrentCulture)} · {photos.Count} photo{(photos.Count > 1 ? "s" : "")}"
                   + (photos.FirstOrDefault(p => p.Title.Length > 0) is { } named ? " · " + named.Title : ""),
            FontSize = 13,
        };
        sub.SetResourceReference(TextBlock.ForegroundProperty, "Rd.InkMuted");
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 0) };
        text.Children.Add(title);
        text.Children.Add(sub);
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(thumbHost);
        row.Children.Add(text);
        var card = new Border
        {
            Child = row,
            Padding = new Thickness(12),
            CornerRadius = new CornerRadius(10),
            Margin = new Thickness(22, 18, 22, 0),
            Cursor = Cursors.Hand,
            ToolTip = "Ouvrir ces photos",
        };
        card.SetResourceReference(Border.BackgroundProperty, "Rd.Surface");
        card.MouseLeftButtonUp += (_, _) =>
        {
            var shown = _filteredPhotos.FirstOrDefault(p => p.Id == photos[0].Id);
            if (shown is not null) OpenViewer(shown);
        };
        MemoryHost.Child = card;
    }
}
