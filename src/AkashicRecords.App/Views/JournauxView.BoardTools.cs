using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using AkashicRecords.Domain;
using AkashicRecords.Infrastructure.Persistence;
using Microsoft.Win32;

namespace AkashicRecords.App.Views;

// The artistic board's extra tools: renaming a project, pictures pasted (Ctrl+V), dropped or taken from Références,
// zoom (Ctrl+molette) with « Recentrer », the observation picker's filter, and arrows chosen then removed with Suppr.
public partial class JournauxView
{
    private static readonly string[] BoardImageExtensions = [".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp"];

    // --- « Renommer » and « Supprimer » the open project ---

    private void RenameProjectButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_currentProject is not { } project || sender is not UIElement anchor) return;
        var input = new TextBox { Text = project.Title, Width = 240 };
        input.SetResourceReference(StyleProperty, "DarkTextBoxStyle");
        var ok = new Button { Content = "Renommer", Margin = new Thickness(6, 0, 0, 0) };
        ok.SetResourceReference(StyleProperty, "SecondaryButtonStyle");
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(input);
        row.Children.Add(ok);
        var frame = new Border { Child = row, Padding = new Thickness(8), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6) };
        frame.SetResourceReference(Border.BackgroundProperty, "Surface1Brush");
        frame.SetResourceReference(Border.BorderBrushProperty, "AppBorderBrush");
        var popup = new Popup { Child = frame, PlacementTarget = anchor, Placement = PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = true };

        void Commit()
        {
            popup.IsOpen = false;
            var title = input.Text.Trim();
            if (title.Length == 0 || title == project.Title) return;
            _projectRepository.Rename(project.Id, title);
            project.Title = title;
            RefreshProjectsList(); // the picker shows the new name, in its French place
        }

        ok.Click += (_, _) => Commit();
        input.KeyDown += (_, ke) =>
        {
            if (ke.Key == Key.Enter) { Commit(); ke.Handled = true; }
            else if (ke.Key == Key.Escape) { popup.IsOpen = false; ke.Handled = true; }
        };
        popup.Opened += (_, _) => Dispatcher.BeginInvoke(() => { input.Focus(); input.SelectAll(); },
            System.Windows.Threading.DispatcherPriority.Input);
        popup.IsOpen = true;
    }

    // « Supprimer » the open project: to the Akashic bin at once (30 days, canvas untouched), « Annuler » at the foot of
    // the window for a few seconds (ConfirmDelete.ToBin; the restore reaches this board through OnSyncedDataChanged →
    // ReloadArtAfterSync), or later from the bin window. The board moves on to the newest project left, or empties.
    private void DeleteProjectButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_currentProject is not { } project) return;
        if (!ConfirmDelete.ToBin($"Supprimer le projet « {project.Title} » et son tableau ?", "ArtisticProject", project.Id)) return;
        _currentProject = null;
        _undoStack.Clear();
        _redoStack.Clear();
        _elementVisuals.Clear();
        _connectorVisuals.Clear();
        _selectedConnectorId = null;
        ElementCanvas.Children.Clear();
        RefreshProjectsList();
        if (_filMode) RefreshFil();
    }

    // --- Pictures: pasted, dropped, or taken from Références ---

    /// <summary>Puts a picture file on the board (copied into the media folder), centred on <paramref name="at"/> when
    /// given (a drop), else where new items go.</summary>
    private void AddBoardImage(string fullPath, Point? at = null)
    {
        if (_currentProject is null || !File.Exists(fullPath)) return;
        var relativePath = _mediaStorage.ImportArtwork(fullPath);
        var place = at is { } p
            ? (X: Math.Round(Math.Max(0, p.X - DefaultImageWidth / 2)), Y: Math.Round(Math.Max(0, p.Y - DefaultImageHeight / 2)))
            : NewPlace(DefaultImageWidth, DefaultImageHeight);
        AddElement(new CanvasElement
        {
            ProjectId = _currentProject.Id,
            Type = CanvasElementType.Image,
            X = place.X,
            Y = place.Y,
            ImagePath = relativePath,
            Width = DefaultImageWidth,
            Height = DefaultImageHeight
        });
    }

    private static bool IsBoardImageFile(string path) =>
        BoardImageExtensions.Contains(System.IO.Path.GetExtension(path).ToLowerInvariant());

    /// <summary>Ctrl+V on the board: a copied picture (screenshot, browser « Copier l'image ») or copied picture files.</summary>
    private bool PasteBoardImages()
    {
        if (_currentProject is null || _filMode) return false;
        if (Clipboard.ContainsFileDropList())
        {
            var files = Clipboard.GetFileDropList().Cast<string>().Where(IsBoardImageFile).ToList();
            foreach (var file in files) AddBoardImage(file);
            return files.Count > 0;
        }
        if (!Clipboard.ContainsImage() || Clipboard.GetImage() is not { } image) return false;

        var temp = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"akashic-paste-{Guid.NewGuid():N}.png");
        try
        {
            using (var stream = File.Create(temp))
            {
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(image));
                encoder.Save(stream);
            }
            AddBoardImage(temp);
        }
        finally
        {
            try { File.Delete(temp); } catch (IOException) { }
        }
        return true;
    }

    private void ElementCanvas_OnDragOver(object sender, DragEventArgs e)
    {
        var files = e.Data.GetDataPresent(DataFormats.FileDrop) ? e.Data.GetData(DataFormats.FileDrop) as string[] : null;
        e.Effects = _currentProject is not null && files?.Any(IsBoardImageFile) == true ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void ElementCanvas_OnDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] files) return;
        var at = e.GetPosition(ElementCanvas);
        foreach (var file in files.Where(IsBoardImageFile))
        {
            AddBoardImage(file, at);
            at = new Point(at.X + 24, at.Y + 24);
        }
        e.Handled = true;
    }

    // « Depuis Références »: the pictures kept in Références, as thumbnails with a filter; a click puts one on the board.
    private void AddImageFromReferencesButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_currentProject is null) return;
        var images = new RefImageRepository(new SqliteConnectionFactory()).GetAll();
        var filter = new TextBox { Margin = new Thickness(0, 0, 0, 8) };
        filter.SetResourceReference(StyleProperty, "DarkTextBoxStyle");
        TextHint.SetText(filter, "Filtrer (titre, auteur, note)");
        var grid = new WrapPanel();
        var dialog = new Window
        {
            Title = "Image depuis Références", Width = 640, Height = 560,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Owner = Window.GetWindow(this),
        };
        dialog.SetResourceReference(BackgroundProperty, "Surface1Brush");

        void Fill()
        {
            grid.Children.Clear();
            var search = filter.Text.Trim();
            foreach (var image in images.Where(i => search.Length == 0 || TextFold.Contains(i.Title, search)
                         || TextFold.Contains(i.Author, search) || TextFold.Contains(i.Note, search)).Take(200))
            {
                var full = MediaStorage.ResolveFullPath(image.ImagePath);
                if (!File.Exists(full)) continue;
                var thumb = new Image { Width = 132, Height = 100, Stretch = Stretch.Uniform };
                try
                {
                    var bitmap = new BitmapImage();
                    bitmap.BeginInit();
                    bitmap.CacheOption = BitmapCacheOption.OnLoad;
                    bitmap.DecodePixelWidth = 264;
                    MediaImage.SetSource(bitmap, full);
                    bitmap.EndInit();
                    bitmap.Freeze();
                    thumb.Source = bitmap;
                }
                catch (Exception) { continue; } // an unreadable file is left out
                var pick = new Button
                {
                    Content = thumb, Margin = new Thickness(0, 0, 8, 8), Padding = new Thickness(4), Cursor = Cursors.Hand,
                    ToolTip = string.Join(" — ", new[] { image.Title, image.Author }.Where(s => s.Length > 0)) is { Length: > 0 } tip ? tip : null,
                };
                pick.SetResourceReference(StyleProperty, "MiniButtonStyle");
                pick.Click += (_, _) =>
                {
                    dialog.Close();
                    AddBoardImage(full);
                };
                grid.Children.Add(pick);
            }
            if (grid.Children.Count == 0)
            {
                var none = new TextBlock { Text = images.Count == 0 ? "Aucune image dans Références." : "Aucune image ne correspond." };
                none.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
                grid.Children.Add(none);
            }
        }

        filter.TextChanged += (_, _) => Fill();
        var root = new DockPanel { Margin = new Thickness(14) };
        DockPanel.SetDock(filter, Dock.Top);
        root.Children.Add(filter);
        root.Children.Add(new ScrollViewer { Content = grid, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        dialog.Content = root;
        dialog.KeyDown += (_, ke) => { if (ke.Key == Key.Escape) dialog.Close(); };
        Fill();
        dialog.Loaded += (_, _) => filter.Focus();
        dialog.ShowDialog();
    }

    // « Ajouter image » offers the two sources: a file, or Références.
    private void AddImageMenuButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button) return;
        var menu = new ContextMenu { PlacementTarget = button, Placement = PlacementMode.Bottom };
        var fromFile = new MenuItem { Header = "Depuis un fichier…" };
        fromFile.Click += AddImageButton_OnClick;
        var fromRefs = new MenuItem { Header = "Depuis Références…" };
        fromRefs.Click += AddImageFromReferencesButton_OnClick;
        menu.Items.Add(fromFile);
        menu.Items.Add(fromRefs);
        menu.IsOpen = true;
    }

    // --- Zoom: Ctrl+molette around the mouse, « Recentrer » on all the board's items (100 %, or less when they do not fit) ---

    private const double MinBoardScale = 0.3, MaxBoardScale = 2.0;
    private readonly ScaleTransform _boardScale = new(1, 1);

    private double BoardScale => _boardScale.ScaleX;

    private void ZoomBoard(double factor, Point mouseInViewer)
    {
        if (ElementCanvas.LayoutTransform != _boardScale) ElementCanvas.LayoutTransform = _boardScale;
        var old = BoardScale;
        var scale = Math.Clamp(old * factor, MinBoardScale, MaxBoardScale);
        if (Math.Abs(scale - old) < 0.001) return;
        // The board point under the mouse stays under it.
        var boardX = (CanvasScrollViewer.HorizontalOffset + mouseInViewer.X) / old;
        var boardY = (CanvasScrollViewer.VerticalOffset + mouseInViewer.Y) / old;
        _boardScale.ScaleX = _boardScale.ScaleY = scale;
        CanvasScrollViewer.UpdateLayout();
        CanvasScrollViewer.ScrollToHorizontalOffset(boardX * scale - mouseInViewer.X);
        CanvasScrollViewer.ScrollToVerticalOffset(boardY * scale - mouseInViewer.Y);
        UpdateZoomLabel();
    }

    private void UpdateZoomLabel() =>
        RecenterBoardButton.ToolTip = $"Recentrer (zoom {Math.Round(BoardScale * 100)} %, Ctrl+molette pour zoomer)";

    private void RecenterBoardButton_OnClick(object sender, RoutedEventArgs e)
    {
        FitBoard();
        CanvasRoot.Focus();
    }

    /// <summary>
    /// « Recentrer », also when a board opens: every item in view. At 100 % when they fit; zoomed out just enough
    /// otherwise (not under <see cref="MinBoardScale"/>, where the top-left of the items shows), their middle in the
    /// middle of the view.
    /// </summary>
    private void FitBoard()
    {
        _boardScale.ScaleX = _boardScale.ScaleY = 1;
        ElementCanvas.LayoutTransform = _boardScale;
        CanvasScrollViewer.UpdateLayout();
        var (viewW, viewH) = (CanvasScrollViewer.ViewportWidth, CanvasScrollViewer.ViewportHeight);
        // A text note sizes itself: its laid-out size then.
        var boxes = _elementVisuals.Values.Select(v => GetBounds(v) is var r && (double.IsNaN(r.Width) || double.IsNaN(r.Height))
                ? new Rect(r.X, r.Y, double.IsNaN(r.Width) ? v.ActualWidth : r.Width, double.IsNaN(r.Height) ? v.ActualHeight : r.Height) : r)
            .Where(r => !double.IsNaN(r.X) && !double.IsNaN(r.Y)).ToList();
        if (boxes.Count == 0 || viewW <= 0 || viewH <= 0)
        {
            CanvasScrollViewer.ScrollToHorizontalOffset(0);
            CanvasScrollViewer.ScrollToVerticalOffset(0);
        }
        else
        {
            const double margin = 24;
            var left = boxes.Min(r => r.Left) - margin;
            var top = boxes.Min(r => r.Top) - margin;
            var right = boxes.Max(r => r.Right) + margin;
            var bottom = boxes.Max(r => r.Bottom) + margin;
            var scale = Math.Clamp(Math.Min(viewW / (right - left), viewH / (bottom - top)), MinBoardScale, 1);
            if (scale < 1)
            {
                _boardScale.ScaleX = _boardScale.ScaleY = scale;
                CanvasScrollViewer.UpdateLayout();
            }
            // The items' middle in the middle of the view; when they still do not fit, their top-left corner in view.
            var x = (right - left) * scale <= viewW ? (left + right) / 2 * scale - viewW / 2 : left * scale;
            var y = (bottom - top) * scale <= viewH ? (top + bottom) / 2 * scale - viewH / 2 : top * scale;
            CanvasScrollViewer.ScrollToHorizontalOffset(Math.Max(0, x));
            CanvasScrollViewer.ScrollToVerticalOffset(Math.Max(0, y));
        }
        UpdateZoomLabel();
    }

    // --- Observation picker filter ---

    private IReadOnlyList<ObservationRepository.ObservationSummary> _pickerObservations = [];

    private void ShowObservationPicker(IReadOnlyList<ObservationRepository.ObservationSummary> observations)
    {
        _pickerObservations = observations;
        ObservationFilterInput.Text = string.Empty;
        ObservationPickerList.ItemsSource = observations;
        ReferencePickerOverlay.Visibility = Visibility.Visible;
        Dispatcher.BeginInvoke(() => ObservationFilterInput.Focus(), System.Windows.Threading.DispatcherPriority.Input);
    }

    private void ObservationFilterInput_OnTextChanged(object sender, TextChangedEventArgs e)
    {
        var search = ObservationFilterInput.Text.Trim();
        ObservationPickerList.ItemsSource = search.Length == 0
            ? _pickerObservations
            : _pickerObservations.Where(o => TextFold.Contains(o.Label, search) || TextFold.Contains(o.Content, search)).ToList();
    }

    // --- Arrows: a click chooses one (drawn thicker, in the accent colour), Suppr removes it ---

    private int? _selectedConnectorId;

    private void SelectConnector(int? connectorId)
    {
        if (_selectedConnectorId is { } previous && _connectorVisuals.TryGetValue(previous, out var old)) StyleConnector(old, false);
        _selectedConnectorId = connectorId is { } id && _connectorVisuals.ContainsKey(id) ? id : null;
        if (_selectedConnectorId is { } chosen && _connectorVisuals.TryGetValue(chosen, out var visual)) StyleConnector(visual, true);
        if (_selectedConnectorId is not null) CanvasRoot.Focus();
    }

    private void StyleConnector(ConnectorVisual visual, bool selected)
    {
        if (selected)
        {
            var accent = (Brush)Application.Current.FindResource("AccentBrush");
            visual.Line.Stroke = accent;
            visual.ArrowHead.Fill = accent;
            visual.Line.StrokeThickness = 3.5;
            visual.Line.StrokeDashArray = null;
            visual.ArrowHead.Opacity = 1;
            return;
        }
        var brush = (Brush)Application.Current.FindResource("Accent2Brush");
        visual.Line.Stroke = brush;
        visual.ArrowHead.Fill = brush;
        visual.Line.StrokeThickness = 2;
        if (IsArtBoardNew) ApplyArtThread(visual.Line, visual.ArrowHead);
    }

    private bool DeleteSelectedConnector()
    {
        if (_selectedConnectorId is not { } id || _currentProject is null) return false;
        var connector = _connectorRepository.GetByProject(_currentProject.Id).FirstOrDefault(c => c.Id == id);
        _selectedConnectorId = null;
        if (connector is null) return false;
        Execute(new CanvasCommand(
            doAction: () => RemoveConnectorVisual(connector.Id),
            undoAction: () =>
            {
                _connectorRepository.Restore(connector);
                AddConnectorVisual(connector);
            }));
        return true;
    }
}
