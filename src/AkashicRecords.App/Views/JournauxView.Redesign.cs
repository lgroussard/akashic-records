using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AkashicRecords.Domain;

namespace AkashicRecords.App.Views;

// « Style de l'app » = Nouveau, the shapes of the Art tabs the styles cannot reach (see ApplyStyleDictionary).
public partial class JournauxView
{
    private bool? _poetryArrangedNew;
    private readonly Dictionary<UIElement, (Thickness Margin, HorizontalAlignment Alignment)> _poemRowClassic = new();

    // Poésie: the page gets the window's side margins, and the poem's organisational row (recueil, tags, image,
    // observations, delete) moves into a right-hand column, one item under the other — the mockup's side notes.
    // Classique: everything back where it was, with its own margins.
    private void ArrangePoetry(bool isNew)
    {
        if (_poetryArrangedNew == isNew) return;
        _poetryArrangedNew = isNew;
        PoetryRoot.Margin = isNew ? new Thickness(28, 0, 28, 0) : new Thickness(0);

        if (_poemRowClassic.Count == 0)
            foreach (var child in PoemOrganisationRow.Children.OfType<FrameworkElement>())
                _poemRowClassic[child] = (child.Margin, child.HorizontalAlignment);

        PoemSideColumn.Width = isNew ? new GridLength(230) : new GridLength(0);
        Grid.SetRow(PoemOrganisationRow, isNew ? 1 : 5);
        Grid.SetColumn(PoemOrganisationRow, isNew ? 1 : 0);
        Grid.SetRowSpan(PoemOrganisationRow, isNew ? 4 : 1);
        PoemOrganisationRow.Orientation = isNew ? Orientation.Vertical : Orientation.Horizontal;
        PoemOrganisationRow.Margin = isNew ? new Thickness(24, 28, 0, 0) : new Thickness(0, 12, 0, 0);
        PoemOrganisationRow.VerticalAlignment = isNew ? VerticalAlignment.Top : VerticalAlignment.Center;
        foreach (var child in PoemOrganisationRow.Children.OfType<FrameworkElement>())
        {
            var (margin, alignment) = _poemRowClassic[child];
            child.Margin = isNew ? new Thickness(0, 0, 0, child is TextBlock ? 4 : 14) : margin;
            child.HorizontalAlignment = isNew ? HorizontalAlignment.Left : alignment;
        }
    }

    // The catch-all and « ＋ Nouveau recueil » covers: the classic hatch, or in Nouveau the section's plain cover
    // (Rd.Poesie.PlainCover), so their white titles read on a light page too.
    private System.Windows.Media.Brush ShelfHatchBrush =>
        _styler.Applied?["Rd.Poesie.PlainCover"] as System.Windows.Media.Brush ?? HatchedPatternBrush;

    // « LOIRE · 28 NOVEMBRE 2026 » under the poem's title (shown in Nouveau only, see PoemMetaStyle).
    private void UpdatePoemMeta(Poem? poem)
    {
        if (poem is null)
        {
            PoemMetaText.Text = "";
            return;
        }
        var fr = CultureInfo.GetCultureInfo("fr-FR");
        var recueil = poem.RecueilId is { } id ? _recueilRepository.GetAll().FirstOrDefault(r => r.Id == id)?.Title : null;
        var date = poem.CreatedAt.ToString("d MMMM yyyy", fr);
        PoemMetaText.Text = (recueil is { Length: > 0 } ? recueil + "  ·  " + date : date).ToUpper(fr);
    }

    // --- Archive artistique: the board, designed dark in both themes (ArchiveArt*.xaml) ---

    /// <summary>The board's elements are drawn in the Nouveau look (whatever tab is open, so leaving and coming back
    /// to the board does not rebuild it and lose its undo history).</summary>
    private bool IsArtBoardNew => IsNewStyle;
    private bool _artBoardLookNew;
    private ResourceDictionary? _artTokens;

    // The resting outline of an element: the classic blue hairline, none in Nouveau.
    private System.Windows.Media.Brush NormalBorderBrush =>
        IsArtBoardNew ? System.Windows.Media.Brushes.Transparent : ClassicElementBorderBrush;

    private T ArtToken<T>(string key) where T : class
    {
        _artTokens ??= Themes.RedesignTheme.Create(Themes.RedesignTheme.Section.ArchiveArt, dark: true);
        return (T)_artTokens[key];
    }

    // The style changed: the open board is redrawn in the other look; the mode toggle takes its Nouveau name.
    private void SyncArtBoardLook(bool isNew)
    {
        CanvasModeToggle.Content = isNew ? "Tableau" : "Canvas";
        if (_currentProject is not { } project || _artBoardLookNew == isNew) return;
        // A note being typed on the board (the switch comes from Settings, another window) saves on LostFocus: commit
        // it before the board is rebuilt from the database.
        if (Window.GetWindow(this) is { } window && FocusManager.GetFocusedElement(window) is TextBox box && box.IsDescendantOf(ElementCanvas))
            FocusManager.SetFocusedElement(window, null);
        OpenProject(project);
    }

    // One element of the board in the Nouveau look: pictures as prints with a deep shadow, slightly askew; a quote
    // (a note opening on « or ") as a slip of paper in italic serif; any other note, and observation references, as a
    // dashed idea card. The delete cross and the resize grip stay, quieter.
    private void ApplyArtLook(CanvasElement element, Border border)
    {
        if (border.Child is not Grid grid || grid.Children.Count < 3) return;
        var content = (FrameworkElement)grid.Children[0];
        var delete = (Button)grid.Children[1];
        var handle = (System.Windows.Shapes.Rectangle)grid.Children[2];
        var tilt = new[] { -2.0, 1.5, 0, 1.0, -1.2, 0.6 }[Math.Abs(element.Id) % 6];

        delete.Foreground = ArtToken<System.Windows.Media.Brush>("Rd.Art.InkFaint");
        handle.Fill = ArtToken<System.Windows.Media.Brush>("Rd.Art.Handle");
        handle.Width = handle.Height = 8;
        handle.Opacity = 0.8;
        border.CornerRadius = new CornerRadius(2);
        border.BorderThickness = new Thickness(1.5);
        border.BorderBrush = System.Windows.Media.Brushes.Transparent;
        border.Background = System.Windows.Media.Brushes.Transparent;

        var quote = element.Type == CanvasElementType.TextNote
                    && (element.TextContent ?? "").TrimStart() is { Length: > 0 } t && "«\"“".Contains(t[0]);
        if (element.Type == CanvasElementType.Image)
        {
            border.Padding = new Thickness(0);
            content.Margin = new Thickness(0);
            if (content is System.Windows.Controls.Image image) image.Stretch = System.Windows.Media.Stretch.UniformToFill;
            border.ClipToBounds = false;
            border.Effect = ArtToken<System.Windows.Media.Effects.Effect>("Rd.Art.PrintShadow");
            delete.Foreground = ArtToken<System.Windows.Media.Brush>("Rd.Art.OnPrint");
            delete.Margin = new Thickness(0, 4, 6, 0);
            handle.Margin = new Thickness(0, 0, 4, 4);
        }
        else if (quote)
        {
            border.Padding = new Thickness(20, 16, 12, 12);
            border.Background = ArtToken<System.Windows.Media.Brush>("Rd.Art.Paper");
            border.Effect = ArtToken<System.Windows.Media.Effects.Effect>("Rd.Art.PrintShadow");
            delete.Foreground = ArtToken<System.Windows.Media.Brush>("Rd.Art.PaperInkFaint");
            if (content is TextBox box)
            {
                box.Foreground = ArtToken<System.Windows.Media.Brush>("Rd.Art.PaperInk");
                box.CaretBrush = box.Foreground;
                box.FontFamily = ArtToken<System.Windows.Media.FontFamily>("Rd.Font.Quote");
                box.FontStyle = FontStyles.Italic;
                box.FontSize = 21;
            }
        }
        else
        {
            border.Padding = new Thickness(16, 14, 10, 10);
            // A dashed outline (a Border cannot dash): a rectangle behind the content, over the padding.
            var dashed = new System.Windows.Shapes.Rectangle
            {
                Stroke = ArtToken<System.Windows.Media.Brush>("Rd.Art.Dash"), StrokeThickness = 1,
                StrokeDashArray = new System.Windows.Media.DoubleCollection { 4, 3 },
                Margin = new Thickness(-16, -14, -10, -10), IsHitTestVisible = false,
                Fill = ArtToken<System.Windows.Media.Brush>("Rd.Art.IdeaFill"),
            };
            Panel.SetZIndex(dashed, -1);
            grid.Children.Add(dashed);
            var ink = ArtToken<System.Windows.Media.Brush>("Rd.Art.Ink");
            if (content is TextBox box)
            {
                box.Foreground = ink;
                box.CaretBrush = ink;
                box.FontFamily = ArtToken<System.Windows.Media.FontFamily>("Rd.Font.Sans");
                box.FontSize = 14;
            }
            else
            {
                foreach (var text in LogicalTreeHelper.GetChildren(content).OfType<TextBlock>()) text.Foreground = ink;
            }
            tilt = 0;
        }
        border.RenderTransformOrigin = new Point(0.5, 0.5);
        border.RenderTransform = new System.Windows.Media.RotateTransform(tilt);
    }

    // An arrow of the board: the gold dashed thread of the mockup.
    private void ApplyArtThread(System.Windows.Shapes.Line line, System.Windows.Shapes.Polygon head)
    {
        var thread = ArtToken<System.Windows.Media.Brush>("Rd.Art.Thread");
        line.Stroke = thread;
        line.StrokeThickness = 1.5;
        line.StrokeDashArray = new System.Windows.Media.DoubleCollection { 3, 3 };
        head.Fill = thread;
        head.Opacity = 0.9;
    }

    /// <summary>Headless capture (App --screenshot Art:Artistic:Fil): the project's Fil once the board is up.</summary>
    public void ShowFilForScreenshot() => Loaded += (_, _) => Dispatcher.BeginInvoke(() => SetFilMode(true),
        System.Windows.Threading.DispatcherPriority.Background);
}
