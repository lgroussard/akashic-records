using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AkashicRecords.Domain;

namespace AkashicRecords.App.Views;

// « Style de l'app » = Nouveau, the shapes of the Art tabs the styles cannot reach (see ApplyStyleDictionary).
public partial class JournauxView
{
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

    // The style changed: the open board is redrawn in the other look; the mode toggle reads « Tableau » in both looks.
    private void SyncArtBoardLook(bool isNew)
    {
        CanvasModeToggle.Content = "Tableau";
        if (_currentProject is not { } project || _artBoardLookNew == isNew) return;
        // A note being typed on the board (the switch comes from Settings, another window) saves on LostFocus: commit
        // it before the board is rebuilt from the database.
        if (Window.GetWindow(this) is { } window && FocusManager.GetFocusedElement(window) is TextBox box && box.IsDescendantOf(ElementCanvas))
            FocusManager.SetFocusedElement(window, null);
        OpenProject(project, fit: false); // the same view, in the other look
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
