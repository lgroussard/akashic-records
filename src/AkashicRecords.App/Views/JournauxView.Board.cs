using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using AkashicRecords.Domain;
using AkashicRecords.Infrastructure.Configuration;
using AkashicRecords.Infrastructure.Persistence;
using Microsoft.Win32;

namespace AkashicRecords.App.Views;

// The artistic tab's board (« Archive artistique »): projects, the canvas, its elements, arrows, undo / redo.
public partial class JournauxView
{
    // Re-syncs the toolbar picker with the repository. The board itself never hides: arriving on the
    // artistic tab lands straight on the canvas, with the newest project open when none is current.
    // The picker lists the projects in French alphabetical order, as the phone does.
    private void RefreshProjectsList()
    {
        var byDate = _projectRepository.GetAll(); // CreatedAt-ascending
        var projects = byDate.OrderBy(p => p.Title, FrenchOrder.Comparer).ToList();
        ArtisticProject? toSelect = null;
        if (_currentProject is not null)
        {
            foreach (var p in projects) if (p.Id == _currentProject.Id) toSelect = p;
        }
        else if (byDate.Count > 0)
        {
            toSelect = projects.First(p => p.Id == byDate[^1].Id); // the newest
        }
        _suppressProjectEvent = true;
        ProjectPicker.ItemsSource = projects;
        ProjectPicker.SelectedItem = toSelect;
        _suppressProjectEvent = false;
        if (toSelect is not null && _currentProject?.Id != toSelect.Id) OpenProject(toSelect);
        UpdateArtToolbar();
    }

    // The board's tools only with a project open (there is nothing to add to otherwise): without one, a line
    // says how to start instead. Undo / redo, on the right, belong to the board (hidden on the Fil).
    private void UpdateArtToolbar()
    {
        var hasProject = _currentProject is not null;
        CanvasToolsPanel.Visibility = hasProject && !_filMode ? Visibility.Visible : Visibility.Collapsed;
        CanvasHistoryPanel.Visibility = hasProject && !_filMode ? Visibility.Visible : Visibility.Collapsed;
        FilAddButton.Visibility = hasProject && _filMode ? Visibility.Visible : Visibility.Collapsed;
        NoProjectHint.Visibility = hasProject ? Visibility.Collapsed : Visibility.Visible;
        RenameProjectButton.Visibility = hasProject ? Visibility.Visible : Visibility.Collapsed;
        DeleteProjectButton.Visibility = RenameProjectButton.Visibility;
    }

    private void NewProjectButton_OnClick(object sender, RoutedEventArgs e)
    {
        var title = NewProjectTitleInput.Text.Trim();
        if (title.Length == 0) return;

        _projectRepository.Add(new ArtisticProject { Title = title, CreatedAt = DateTime.Now });
        NewProjectTitleInput.Clear();
        _currentProject = null; // make RefreshProjectsList land on the newest — the one just created
        RefreshProjectsList();
    }

    private void ProjectPicker_OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressProjectEvent) return;
        if (ProjectPicker.SelectedItem is ArtisticProject project && _currentProject?.Id != project.Id)
            OpenProject(project);
    }

    // What the open board holds in the database (elements with their place, size and content, and the arrows): taken
    // before a sync and compared after it, so the board is rebuilt only when the sync changed it (rebuilding clears undo).
    private string? _boardBeforeSync;

    private string BoardStamp(int projectId) =>
        string.Join("|", _canvasRepository.GetByProject(projectId).Select(e =>
            FormattableString.Invariant($"{e.Id},{e.Type},{e.X},{e.Y},{e.Width},{e.Height},{e.ObservationId},{e.ImagePath},{e.TextContent}")))
        + "#" + string.Join("|", _connectorRepository.GetByProject(projectId).Select(c => $"{c.Id},{c.FromElementId},{c.ToElementId}"));

    // After a sync: the project list again; the open board rebuilt when the sync changed it (scroll kept), else its Fil
    // refreshed; a project removed on the other device gives way to the newest one.
    private void ReloadArtAfterSync()
    {
        if (_currentProject is { } open && _projectRepository.GetAll().All(p => p.Id != open.Id)) _currentProject = null;
        var before = _currentProject?.Id;
        RefreshProjectsList();
        if (_currentProject is { } project && project.Id == before && _boardBeforeSync is { } stamp && BoardStamp(project.Id) != stamp)
        {
            var (h, v) = (CanvasScrollViewer.HorizontalOffset, CanvasScrollViewer.VerticalOffset);
            OpenProject(ProjectPicker.SelectedItem as ArtisticProject ?? project, fit: false);
            CanvasScrollViewer.ScrollToHorizontalOffset(h);
            CanvasScrollViewer.ScrollToVerticalOffset(v);
        }
        else if (_filMode) RefreshFil();
        _boardBeforeSync = null;
    }

    private void OpenProject(ArtisticProject project, bool fit = true)
    {
        _currentProject = project;
        _suppressProjectEvent = true;
        ProjectPicker.SelectedItem = project;
        _suppressProjectEvent = false;
        SaveActiveItem();
        _undoStack.Clear();
        _redoStack.Clear();
        _elementVisuals.Clear();
        _connectorVisuals.Clear();
        _isConnectMode = false;
        _pendingConnectFromId = null;
        DrawArrowButton.Content = "Tracer une flèche";
        _artBoardLookNew = IsArtBoardNew;
        _selectedConnectorId = null;

        ElementCanvas.Children.Clear();

        foreach (var element in _canvasRepository.GetByProject(project.Id))
        {
            var visual = CreateVisual(element);
            _elementVisuals[element.Id] = visual;
            ElementCanvas.Children.Add(visual);
        }

        foreach (var connector in _connectorRepository.GetByProject(project.Id))
        {
            AddConnectorVisual(connector);
        }

        if (_filMode) RefreshFil();
        UpdateArtToolbar();
        CanvasRoot.Focus();
        // Opens as « Recentrer » shows it: every item in view (zoomed out when they do not fit at 100 %), once laid out.
        if (fit) Dispatcher.BeginInvoke(() => { if (_currentProject?.Id == project.Id) FitBoard(); }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    // Escape cancels an in-flight arrow (the board has no "back to list" anymore); Ctrl+Z/Ctrl+Y drive
    // undo/redo unless focus is in a text note, where the native textbox undo should apply instead.
    private void CanvasRoot_OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            if (_selectedConnectorId is not null) { SelectConnector(null); e.Handled = true; }
            if (_isConnectMode)
            {
                DrawArrowButton_OnClick(sender, e);
                e.Handled = true;
            }
            return;
        }

        if (Keyboard.FocusedElement is TextBox) return;

        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && e.Key == Key.Z)
        {
            Undo();
            e.Handled = true;
        }
        else if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && e.Key == Key.Y)
        {
            Redo();
            e.Handled = true;
        }
        else if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && e.Key == Key.V)
        {
            // A copied picture or picture files land on the board.
            if (PasteBoardImages()) e.Handled = true;
        }
        else if (e.Key is Key.Delete or Key.Back && Keyboard.Modifiers == ModifierKeys.None)
        {
            if (DeleteSelectedConnector()) e.Handled = true;
        }
    }

    private void UndoButton_OnClick(object sender, RoutedEventArgs e) => Undo();
    private void RedoButton_OnClick(object sender, RoutedEventArgs e) => Redo();

    private void Undo()
    {
        if (_undoStack.Count == 0) return;
        var command = _undoStack.Pop();
        command.Undo();
        _redoStack.Push(command);
    }

    private void Redo()
    {
        if (_redoStack.Count == 0) return;
        var command = _redoStack.Pop();
        command.Do();
        _undoStack.Push(command);
    }

    private void Execute(ICanvasCommand command)
    {
        command.Do();
        _undoStack.Push(command);
        _redoStack.Clear();
    }

    private void AddTextNoteButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_currentProject is null) return;
        var at = NewPlace(DefaultTextWidth, DefaultTextHeight);
        AddElement(new CanvasElement
        {
            ProjectId = _currentProject.Id,
            Type = CanvasElementType.TextNote,
            X = at.X,
            Y = at.Y,
            TextContent = "Nouvelle note",
            Width = DefaultTextWidth,
            Height = DefaultTextHeight
        });
    }

    private void AddImageButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_currentProject is null) return;

        var dialog = new OpenFileDialog { Filter = "Image files|*.png;*.jpg;*.jpeg;*.bmp;*.gif" };
        ProfileDialogs.Quiet(dialog);
        if (dialog.ShowDialog() != true) return;

        var relativePath = _mediaStorage.ImportArtwork(dialog.FileName);
        var at = NewPlace(DefaultImageWidth, DefaultImageHeight);
        AddElement(new CanvasElement
        {
            ProjectId = _currentProject.Id,
            Type = CanvasElementType.Image,
            X = at.X,
            Y = at.Y,
            ImagePath = relativePath,
            Width = DefaultImageWidth,
            Height = DefaultImageHeight
        });
    }

    private void AddReferenceButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_currentProject is null) return;

        // Observations on any kind of item. From the Fil, the ones the project already holds are left out.
        var all = _observationRepository.GetAllWithOwner();
        if (_filMode)
        {
            var linked = _referenceRepository.GetByProject(_currentProject.Id).Select(r => r.ObservationId).ToHashSet();
            all = all.Where(o => !linked.Contains(o.ObservationId)).ToList();
        }
        ShowObservationPicker(all);
    }

    private void ReferencePickerOverlay_OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            ReferencePickerOverlay.Visibility = Visibility.Collapsed;
            e.Handled = true;
        }
    }

    private void ObservationPickerList_OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ObservationPickerList.SelectedItem is not ObservationRepository.ObservationSummary summary || _currentProject is null) return;

        ReferencePickerOverlay.Visibility = Visibility.Collapsed;
        ObservationPickerList.SelectedItem = null;

        // From the Fil the observation is only linked to the project; no box is put on the board.
        if (_filMode)
        {
            _referenceRepository.Link(summary.ObservationId, _currentProject.Id);
            RefreshFil();
            return;
        }

        var at = NewPlace(DefaultReferenceWidth, DefaultReferenceHeight);
        AddElement(new CanvasElement
        {
            ProjectId = _currentProject.Id,
            Type = CanvasElementType.ObservationReference,
            X = at.X,
            Y = at.Y,
            ObservationId = summary.ObservationId,
            Width = DefaultReferenceWidth,
            Height = DefaultReferenceHeight
        });
    }

    // Toggles "connect mode": the next two element clicks draw a schematic arrow between them.
    private void DrawArrowButton_OnClick(object sender, RoutedEventArgs e)
    {
        _isConnectMode = !_isConnectMode;
        if (_pendingConnectFromId is int previousId && _elementVisuals.TryGetValue(previousId, out var previousVisual) && previousVisual is Border previousBorder)
        {
            previousBorder.BorderBrush = NormalBorderBrush;
        }
        _pendingConnectFromId = null;
        DrawArrowButton.Content = _isConnectMode ? "Annuler la flèche" : "Tracer une flèche";
    }

    private void HandleConnectClick(int elementId, Border border)
    {
        if (_pendingConnectFromId is null)
        {
            _pendingConnectFromId = elementId;
            border.BorderBrush = PendingConnectBrush;
        }
        else if (_pendingConnectFromId == elementId)
        {
            border.BorderBrush = NormalBorderBrush;
            _pendingConnectFromId = null;
        }
        else
        {
            var fromId = _pendingConnectFromId.Value;
            if (_elementVisuals.TryGetValue(fromId, out var fromVisual) && fromVisual is Border fromBorder)
            {
                fromBorder.BorderBrush = NormalBorderBrush;
            }
            AddConnector(fromId, elementId);
            _pendingConnectFromId = null;
            _isConnectMode = false;
            DrawArrowButton.Content = "Tracer une flèche";
        }
    }

    /// <summary>Where a new note, image or observation goes: in the middle of the part of the board on screen (it used to
    /// be always 100,100, so new items stacked there, maybe out of sight), moved down-right a step while another item
    /// already starts at that spot.</summary>
    private (double X, double Y) NewPlace(double width, double height)
    {
        // In board units: the view is scaled by the zoom.
        var x = CanvasScrollViewer.HorizontalOffset / BoardScale + Math.Max(0, (CanvasScrollViewer.ViewportWidth / BoardScale - width) / 2);
        var y = CanvasScrollViewer.VerticalOffset / BoardScale + Math.Max(0, (CanvasScrollViewer.ViewportHeight / BoardScale - height) / 2);
        if (_currentProject is null) return (Math.Round(x), Math.Round(y));
        var taken = _canvasRepository.GetByProject(_currentProject.Id).Select(e => (e.X, e.Y)).ToList();
        for (var i = 0; i < 20 && taken.Any(t => Math.Abs(t.X - x) < 12 && Math.Abs(t.Y - y) < 12); i++)
        {
            x += 24;
            y += 24;
        }
        return (Math.Round(x), Math.Round(y));
    }

    private void AddElement(CanvasElement element)
    {
        FrameworkElement? visual = null;
        // Putting an observation on the board links it to the project (it then shows in the Fil). The
        // link is only this command's to undo when the command created it: an observation already in
        // the Fil keeps its link.
        var createdLink = false;

        Execute(new CanvasCommand(
            doAction: () =>
            {
                // A redo puts back the same row (same Id) and the same visual: the commands stacked after
                // this one (move, resize, delete, arrows) hold that Id and that visual.
                if (visual is null) element.Id = _canvasRepository.Add(element);
                else _canvasRepository.Restore(element);
                if (element.Type == CanvasElementType.ObservationReference && element.ObservationId is int obsId)
                {
                    createdLink = !_referenceRepository.Exists(obsId, element.ProjectId);
                    _referenceRepository.Link(obsId, element.ProjectId);
                }
                visual ??= CreateVisual(element);
                _elementVisuals[element.Id] = visual;
                ElementCanvas.Children.Add(visual);
            },
            undoAction: () =>
            {
                ElementCanvas.Children.Remove(visual);
                _elementVisuals.Remove(element.Id);
                _canvasRepository.Delete(element.Id);
                if (createdLink && element.ObservationId is int obsId) _referenceRepository.Unlink(obsId, element.ProjectId);
            }));
    }

    // Removing an observation's box only takes it off the board: the project keeps referencing the
    // observation, which stays in the Fil (unlink it there).
    private void DeleteElement(CanvasElement element, FrameworkElement visual)
    {
        // Arrows attached to this element can't dangle - they're removed together with it and restored together on undo.
        var affectedConnectors = _connectorRepository.GetByProject(element.ProjectId)
            .Where(c => c.FromElementId == element.Id || c.ToElementId == element.Id)
            .ToList();

        Execute(new CanvasCommand(
            doAction: () =>
            {
                foreach (var connector in affectedConnectors) RemoveConnectorVisual(connector.Id);
                ElementCanvas.Children.Remove(visual);
                _elementVisuals.Remove(element.Id);
                _canvasRepository.Delete(element.Id);
            },
            undoAction: () =>
            {
                _canvasRepository.Restore(element);
                _elementVisuals[element.Id] = visual;
                ElementCanvas.Children.Add(visual);
                foreach (var connector in affectedConnectors)
                {
                    _connectorRepository.Restore(connector);
                    AddConnectorVisual(connector);
                }
            }));
    }

    private void MoveElement(CanvasElement element, FrameworkElement visual, double oldX, double oldY, double newX, double newY)
    {
        Execute(new CanvasCommand(
            doAction: () =>
            {
                Canvas.SetLeft(visual, newX);
                Canvas.SetTop(visual, newY);
                _canvasRepository.UpdatePosition(element.Id, newX, newY);
                element.X = newX;
                element.Y = newY;
                UpdateConnectorsFor(element.Id);
            },
            undoAction: () =>
            {
                Canvas.SetLeft(visual, oldX);
                Canvas.SetTop(visual, oldY);
                _canvasRepository.UpdatePosition(element.Id, oldX, oldY);
                element.X = oldX;
                element.Y = oldY;
                UpdateConnectorsFor(element.Id);
            }));
    }

    private void ResizeElement(CanvasElement element, FrameworkElement visual, double oldWidth, double oldHeight, double newWidth, double newHeight)
    {
        Execute(new CanvasCommand(
            doAction: () =>
            {
                visual.Width = newWidth;
                visual.Height = newHeight;
                _canvasRepository.UpdateSize(element.Id, newWidth, newHeight);
                element.Width = newWidth;
                element.Height = newHeight;
                UpdateConnectorsFor(element.Id);
            },
            undoAction: () =>
            {
                visual.Width = oldWidth;
                visual.Height = oldHeight;
                _canvasRepository.UpdateSize(element.Id, oldWidth, oldHeight);
                element.Width = oldWidth;
                element.Height = oldHeight;
                UpdateConnectorsFor(element.Id);
            }));
    }

    private void EditText(CanvasElement element, TextBox textBox, string oldText, string newText)
    {
        Execute(new CanvasCommand(
            doAction: () =>
            {
                textBox.Text = newText;
                _canvasRepository.UpdateText(element.Id, newText);
                element.TextContent = newText;
            },
            undoAction: () =>
            {
                textBox.Text = oldText;
                _canvasRepository.UpdateText(element.Id, oldText);
                element.TextContent = oldText;
            }));
    }

    private void AddConnector(int fromElementId, int toElementId)
    {
        if (_currentProject is null) return;

        var connector = new CanvasConnector { ProjectId = _currentProject.Id, FromElementId = fromElementId, ToElementId = toElementId };
        var added = false;

        Execute(new CanvasCommand(
            doAction: () =>
            {
                // Same Id on a redo, for the same reason as in AddElement.
                if (!added) connector.Id = _connectorRepository.Add(connector);
                else _connectorRepository.Restore(connector);
                added = true;
                AddConnectorVisual(connector);
            },
            undoAction: () => RemoveConnectorVisual(connector.Id)));
    }

    private void AddConnectorVisual(CanvasConnector connector)
    {
        var connectorBrush = (Brush)Application.Current.FindResource("Accent2Brush");
        var line = new Line { Stroke = connectorBrush, StrokeThickness = 2 };
        var arrowHead = new Polygon { Fill = connectorBrush };
        if (IsArtBoardNew) ApplyArtThread(line, arrowHead);

        // A click chooses the arrow (drawn thicker); Suppr then removes it — a stray click no longer deletes one.
        line.ToolTip = "Cliquer pour choisir la flèche, puis Suppr pour l'effacer";
        line.MouseLeftButtonDown += (_, e) => { e.Handled = true; SelectConnector(connector.Id); };
        arrowHead.MouseLeftButtonDown += (_, e) => { e.Handled = true; SelectConnector(connector.Id); };

        Panel.SetZIndex(line, 0);
        Panel.SetZIndex(arrowHead, 0);
        ElementCanvas.Children.Add(line);
        ElementCanvas.Children.Add(arrowHead);
        _connectorVisuals[connector.Id] = new ConnectorVisual(line, arrowHead, connector.FromElementId, connector.ToElementId);
        UpdateConnectorVisual(connector.Id);
    }

    private void RemoveConnectorVisual(int connectorId)
    {
        if (_connectorVisuals.TryGetValue(connectorId, out var visual))
        {
            ElementCanvas.Children.Remove(visual.Line);
            ElementCanvas.Children.Remove(visual.ArrowHead);
            _connectorVisuals.Remove(connectorId);
            if (_selectedConnectorId == connectorId) _selectedConnectorId = null;
        }
        _connectorRepository.Delete(connectorId);
    }

    private void UpdateConnectorsFor(int elementId)
    {
        foreach (var connectorId in _connectorVisuals
                     .Where(kv => kv.Value.FromElementId == elementId || kv.Value.ToElementId == elementId)
                     .Select(kv => kv.Key)
                     .ToList())
        {
            UpdateConnectorVisual(connectorId);
        }
    }

    private void UpdateConnectorVisual(int connectorId)
    {
        if (!_connectorVisuals.TryGetValue(connectorId, out var visual)) return;
        if (!_elementVisuals.TryGetValue(visual.FromElementId, out var fromElement)) return;
        if (!_elementVisuals.TryGetValue(visual.ToElementId, out var toElement)) return;

        var fromRect = GetBounds(fromElement);
        var toRect = GetBounds(toElement);
        var fromCenter = GetCenter(fromRect);
        var toCenter = GetCenter(toRect);

        // Clip to each box's edge so the arrow touches the border instead of crossing through the middle.
        var from = ClipToRectEdge(fromRect, fromCenter, toCenter);
        var to = ClipToRectEdge(toRect, toCenter, fromCenter);

        visual.Line.X1 = from.X;
        visual.Line.Y1 = from.Y;
        visual.Line.X2 = to.X;
        visual.Line.Y2 = to.Y;

        var angle = Math.Atan2(to.Y - from.Y, to.X - from.X);
        const double arrowLength = 12, arrowWidth = 7;
        var baseCenter = new Point(to.X - arrowLength * Math.Cos(angle), to.Y - arrowLength * Math.Sin(angle));
        var left = new Point(baseCenter.X - arrowWidth * Math.Sin(angle), baseCenter.Y + arrowWidth * Math.Cos(angle));
        var right = new Point(baseCenter.X + arrowWidth * Math.Sin(angle), baseCenter.Y - arrowWidth * Math.Cos(angle));

        visual.ArrowHead.Points = new PointCollection { to, left, right };
    }

    // Uses the explicitly-set Width/Height (not ActualWidth/ActualHeight) so this is correct even
    // before WPF has run a layout pass on a freshly-created element (e.g. right after opening a project).
    private static Rect GetBounds(FrameworkElement element) =>
        new(Canvas.GetLeft(element), Canvas.GetTop(element), element.Width, element.Height);

    private static Point GetCenter(Rect rect) => new(rect.X + rect.Width / 2, rect.Y + rect.Height / 2);

    // Finds where the line from `center` towards `target` crosses the edge of `rect` (axis-aligned box centered on `center`).
    private static Point ClipToRectEdge(Rect rect, Point center, Point target)
    {
        var dx = target.X - center.X;
        var dy = target.Y - center.Y;
        if (dx == 0 && dy == 0) return center;

        var halfWidth = rect.Width / 2;
        var halfHeight = rect.Height / 2;
        var scaleX = dx != 0 ? halfWidth / Math.Abs(dx) : double.PositiveInfinity;
        var scaleY = dy != 0 ? halfHeight / Math.Abs(dy) : double.PositiveInfinity;
        var scale = Math.Min(scaleX, scaleY);

        return new Point(center.X + dx * scale, center.Y + dy * scale);
    }

    private FrameworkElement CreateVisual(CanvasElement element)
    {
        FrameworkElement content = element.Type switch
        {
            CanvasElementType.TextNote => CreateTextNoteContent(element),
            CanvasElementType.Image => CreateImageContent(element),
            CanvasElementType.ObservationReference => CreateReferenceContent(element),
            _ => new Emoji.Wpf.TextBlock { Text = "?" }
        };
        // Reserve space so long text/images don't render underneath the delete button or resize handle.
        content.Margin = new Thickness(0, 0, 16, 12);

        var deleteButton = new Button
        {
            Content = "✕",
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Foreground = (Brush)Application.Current.FindResource("TextMutedBrush"),
            Cursor = Cursors.Hand,
            Padding = new Thickness(2),
            VerticalAlignment = VerticalAlignment.Top,
            HorizontalAlignment = HorizontalAlignment.Right
        };

        var resizeHandle = new Rectangle
        {
            Width = 10,
            Height = 10,
            Fill = (Brush)Application.Current.FindResource("TextMutedBrush"),
            Cursor = Cursors.SizeNWSE,
            Tag = "ResizeHandle",
            VerticalAlignment = VerticalAlignment.Bottom,
            HorizontalAlignment = HorizontalAlignment.Right
        };

        var grid = new Grid();
        grid.Children.Add(content);
        grid.Children.Add(deleteButton);
        grid.Children.Add(resizeHandle);

        var border = new Border
        {
            Background = (Brush)Application.Current.FindResource("Surface3Brush"),
            BorderBrush = NormalBorderBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(8),
            Width = element.Width ?? DefaultTextWidth,
            Height = element.Height ?? DefaultTextHeight,
            Child = grid,
            Cursor = Cursors.SizeAll
        };
        Panel.SetZIndex(border, 1);
        border.Tag = element; // read by OpenCanvasImageLarge, to step through the board's pictures

        Canvas.SetLeft(border, element.X);
        Canvas.SetTop(border, element.Y);

        Point? dragStart = null;
        double dragStartLeft = 0, dragStartTop = 0;

        border.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (_selectedConnectorId is not null) { SelectConnector(null); e.Handled = true; }
            if (_isConnectMode)
            {
                e.Handled = true;
                HandleConnectClick(element.Id, border);
                return;
            }

            if (ShouldSkipDrag(e.OriginalSource as DependencyObject)) return;

            // Double-click on a picture: shown large (zoom, ←/→ through the board's pictures). The first click of
            // the pair was an ordinary press-release without a move, so nothing was moved; this one starts no drag.
            if (e.ClickCount == 2 && element.Type == CanvasElementType.Image && !string.IsNullOrEmpty(element.ImagePath))
            {
                e.Handled = true;
                dragStart = null;
                if (border.IsMouseCaptured) border.ReleaseMouseCapture();
                OpenCanvasImageLarge(element);
                return;
            }

            dragStart = e.GetPosition(ElementCanvas);
            dragStartLeft = Canvas.GetLeft(border);
            dragStartTop = Canvas.GetTop(border);
            border.CaptureMouse();
            e.Handled = true;
        };
        border.MouseMove += (_, e) =>
        {
            if (dragStart is null || e.LeftButton != MouseButtonState.Pressed) return;
            var pos = e.GetPosition(ElementCanvas);
            Canvas.SetLeft(border, dragStartLeft + (pos.X - dragStart.Value.X));
            Canvas.SetTop(border, dragStartTop + (pos.Y - dragStart.Value.Y));
            UpdateConnectorsFor(element.Id);
        };
        border.MouseLeftButtonUp += (_, _) =>
        {
            if (dragStart is null) return;
            border.ReleaseMouseCapture();
            dragStart = null;

            var finalLeft = Canvas.GetLeft(border);
            var finalTop = Canvas.GetTop(border);
            if (Math.Abs(finalLeft - dragStartLeft) > 0.5 || Math.Abs(finalTop - dragStartTop) > 0.5)
            {
                MoveElement(element, border, dragStartLeft, dragStartTop, finalLeft, finalTop);
            }
        };

        deleteButton.Click += (_, e) =>
        {
            e.Handled = true;
            DeleteElement(element, border);
        };

        // Right-click on a picture: edit it in place (or undo the edit), or have the hub upscale it; the ×4 version
        // lands on this canvas, next to it.
        if (element.Type == CanvasElementType.Image && !string.IsNullOrEmpty(element.ImagePath))
        {
            var menu = new ContextMenu();
            var editItem = new MenuItem { Header = ImageEditing.EditLabel };
            editItem.Click += (_, _) => ShowEditedImage(element, border, content, ImageEditing.Edit(this, "CanvasElement", element.Id));
            menu.Items.Add(editItem);
            var undoItem = new MenuItem { Header = ImageEditing.UndoLabel };
            undoItem.Click += (_, _) => ShowEditedImage(element, border, content, ImageEditing.Undo(this, "CanvasElement", element.Id));
            menu.Items.Add(undoItem);
            var revertItem = new MenuItem { Header = ImageEditing.RevertLabel };
            revertItem.Click += (_, _) => ShowEditedImage(element, border, content, ImageEditing.Revert(this, "CanvasElement", element.Id));
            menu.Items.Add(revertItem);
            var finalItem = new MenuItem { Header = ImageEditing.FinalLabel };
            finalItem.Click += (_, _) => ShowEditedImage(element, border, content, ImageEditing.MakeFinal(this, "CanvasElement", element.Id));
            menu.Items.Add(finalItem);
            // The path changes with each edit: whether there is an original to go back to is decided on opening.
            menu.Opened += (_, _) => finalItem.Visibility = revertItem.Visibility =
                ImageEditing.IsEdited(element.ImagePath) ? Visibility.Visible : Visibility.Collapsed;
            if (UpscaleAction.Available)
            {
                var upscaleItem = new MenuItem { Header = UpscaleAction.Label };
                upscaleItem.Click += async (_, _) => await UpscaleAction.RequestAsync(upscaleItem, "CanvasElement", element.Id);
                menu.Items.Add(upscaleItem);
            }
            border.ContextMenu = menu;
        }

        Point? resizeStart = null;
        double resizeStartWidth = 0, resizeStartHeight = 0;

        resizeHandle.PreviewMouseLeftButtonDown += (_, e) =>
        {
            resizeStart = e.GetPosition(ElementCanvas);
            resizeStartWidth = border.Width;
            resizeStartHeight = border.Height;
            resizeHandle.CaptureMouse();
            e.Handled = true;
        };
        resizeHandle.PreviewMouseMove += (_, e) =>
        {
            if (resizeStart is null || e.LeftButton != MouseButtonState.Pressed) return;
            var pos = e.GetPosition(ElementCanvas);
            border.Width = Math.Max(MinElementWidth, resizeStartWidth + (pos.X - resizeStart.Value.X));
            border.Height = Math.Max(MinElementHeight, resizeStartHeight + (pos.Y - resizeStart.Value.Y));
            UpdateConnectorsFor(element.Id);
            e.Handled = true;
        };
        resizeHandle.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (resizeStart is null) return;
            resizeHandle.ReleaseMouseCapture();
            resizeStart = null;
            if (Math.Abs(border.Width - resizeStartWidth) > 0.5 || Math.Abs(border.Height - resizeStartHeight) > 0.5)
            {
                ResizeElement(element, border, resizeStartWidth, resizeStartHeight, border.Width, border.Height);
            }
            e.Handled = true;
        };

        if (IsArtBoardNew) ApplyArtLook(element, border);
        return border;
    }

    private FrameworkElement CreateTextNoteContent(CanvasElement element)
    {
        var textBox = new TextBox
        {
            Text = element.TextContent ?? string.Empty,
            TextWrapping = TextWrapping.Wrap,
            AcceptsReturn = true,
            Background = Brushes.Transparent,
            Foreground = Brushes.White,
            BorderThickness = new Thickness(0)
        };

        var originalText = textBox.Text;
        textBox.GotFocus += (_, _) => originalText = textBox.Text;
        textBox.LostFocus += (_, _) =>
        {
            if (textBox.Text != originalText)
            {
                EditText(element, textBox, originalText, textBox.Text);
                originalText = textBox.Text;
            }
        };

        return textBox;
    }

    private FrameworkElement CreateImageContent(CanvasElement element)
    {
        // A picture whose file is missing (not arrived yet from the other device, or removed) must not stop the
        // whole board from opening: it shows a placeholder until the file is there.
        ImageSource? source = null;
        try { source = LoadImage(MediaStorage.ResolveFullPath(element.ImagePath!)); }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException) { }
        return new Image { Source = source ?? MissingImagePlaceholder, Stretch = Stretch.Uniform };
    }

    // A small neutral tile for a canvas picture whose file can't be read.
    private static readonly DrawingImage MissingImagePlaceholder = CreateMissingImagePlaceholder();

    private static DrawingImage CreateMissingImagePlaceholder()
    {
        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing(new SolidColorBrush(Color.FromRgb(0xE4, 0xE1, 0xDA)), null,
            new RectangleGeometry(new Rect(0, 0, 160, 120))));
        var text = new FormattedText("Image absente", System.Globalization.CultureInfo.GetCultureInfo("fr-FR"),
            FlowDirection.LeftToRight, new Typeface("Segoe UI"), 14, new SolidColorBrush(Color.FromRgb(0x55, 0x55, 0x55)), 1.0);
        group.Children.Add(new GeometryDrawing(new SolidColorBrush(Color.FromRgb(0x55, 0x55, 0x55)), null,
            text.BuildGeometry(new Point((160 - text.Width) / 2, (120 - text.Height) / 2))));
        var image = new DrawingImage(group);
        image.Freeze();
        return image;
    }

    // The board's pictures in reading order (top to bottom, then left to right), opened large on this one, with
    // « Modifier » / « Revenir à l'original » / « Agrandir ×4 » as for journal photos. Edits made there show here after.
    private void OpenCanvasImageLarge(CanvasElement clicked)
    {
        var images = _elementVisuals.Values.OfType<Border>()
            .Where(b => b.Tag is CanvasElement { Type: CanvasElementType.Image, ImagePath.Length: > 0 })
            .OrderBy(Canvas.GetTop).ThenBy(Canvas.GetLeft)
            .ToList();
        var index = images.FindIndex(b => ((CanvasElement)b.Tag).Id == clicked.Id);
        if (index < 0) return;

        var elements = images.Select(b => (CanvasElement)b.Tag).ToList();
        var viewer = new PhotoViewerWindow(
            elements.Select(el => MediaStorage.ResolveFullPath(el.ImagePath!)).ToList(), index,
            "CanvasElement", elements.Select(el => (long)el.Id).ToList()) { Owner = Window.GetWindow(this) };
        viewer.ShowDialog();
        if (!viewer.ImagesChanged) return;

        for (var i = 0; i < images.Count; i++)
        {
            var element = elements[i];
            if (_canvasRepository.GetById(element.Id) is not { } fresh || fresh.ImagePath == element.ImagePath || fresh.ImagePath is null) continue;
            var content = images[i].Child is Grid { Children.Count: > 0 } grid ? (FrameworkElement)grid.Children[0] : null;
            if (content is null) continue;
            var height = fresh.Height is double h && h != element.Height ? h : (double?)null;
            ShowEditedImage(element, images[i], content, new ImageEditOutcome(fresh.ImagePath, 0, 0, height));
        }
    }

    // After « Modifier » / « Revenir à l'original »: the element shows its new file (and, after an edit, takes the
    // new picture's shape at the same width), without rebuilding the board.
    private void ShowEditedImage(CanvasElement element, Border border, FrameworkElement content, ImageEditOutcome? outcome)
    {
        if (outcome is null) return;
        element.ImagePath = outcome.ImagePath;
        if (content is Image image) image.Source = LoadImage(MediaStorage.ResolveFullPath(outcome.ImagePath));
        if (outcome.CanvasHeight is double height)
        {
            element.Height = height;
            border.Height = Math.Max(MinElementHeight, height);
        }
        UpdateConnectorsFor(element.Id);
    }

    private FrameworkElement CreateReferenceContent(CanvasElement element)
    {
        // The owner can be any kind of item (a work, a poem, a journal day…), so the title comes from the summary.
        var observation = element.ObservationId is int obsId ? _observationRepository.GetSummary(obsId) : null;

        // Shown directly on the canvas (no popup) - resize the element to read more of the observation.
        var header = observation?.Label ?? "(observation supprimée)";
        var body = observation?.Content ?? string.Empty;

        var panel = new StackPanel();
        panel.Children.Add(new Emoji.Wpf.TextBlock
        {
            Text = header,
            Foreground = Brushes.White,
            FontWeight = FontWeights.Bold,
            FontStyle = FontStyles.Italic,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 4)
        });
        if (body.Length > 0)
        {
            panel.Children.Add(new Emoji.Wpf.TextBlock
            {
                Text = body,
                Foreground = (Brush)Application.Current.FindResource("TextBrush"),
                TextWrapping = TextWrapping.Wrap
            });
        }

        return panel;
    }
}
