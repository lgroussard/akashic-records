using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using AkashicRecords.Domain;

namespace AkashicRecords.App.Views;

// The boss beaten: a short reveal before the skill choice. The version fought (the floor before's picture, or floor 1's
// own picture as a dark silhouette) swells and flashes white, the new version appears from the light, then its name.
// A click skips to the end; « Continuer » goes on to the reward (or the run's end).
public sealed partial class LadderView
{
    /// <summary>The reveal waiting to be shown: the stage fought, the stage revealed, whether the fought one was hidden.</summary>
    private (int From, int To, bool Hidden)? _reveal;

    private UIElement BuildReveal()
    {
        var (from, to, hidden) = _reveal!.Value;
        var oldShot = Shot(from);
        var newShot = Shot(to);
        var name = StageRow(to)?.Name ?? "";

        var stage = new Grid { ClipToBounds = true, Background = Rgb(0x1E1A17) };
        var oldImage = new Image { Source = oldShot is null ? null : Picture(oldShot.ImagePath), Stretch = Stretch.Uniform, RenderTransformOrigin = new Point(0.5, 0.5) };
        var oldScale = new ScaleTransform(1, 1);
        oldImage.RenderTransform = oldScale;
        var shade = new Rectangle { Fill = Brushes.Black, Opacity = hidden ? 0.82 : 0, IsHitTestVisible = false };
        var newImage = new Image { Source = newShot is null ? null : Picture(newShot.ImagePath), Stretch = Stretch.Uniform, Opacity = 0, RenderTransformOrigin = new Point(0.5, 0.5) };
        var newScale = new ScaleTransform(1.18, 1.18);
        newImage.RenderTransform = newScale;
        var flash = new Rectangle { Fill = Brushes.White, Opacity = 0, IsHitTestVisible = false };
        var pictures = new Grid { Margin = new Thickness(24) };
        pictures.Children.Add(oldImage);
        pictures.Children.Add(shade);
        pictures.Children.Add(newImage);
        stage.Children.Add(pictures);
        stage.Children.Add(flash);

        var caption = new StackPanel { Opacity = 0, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 14, 0, 0) };
        var kicker = Fixed($"Boss vaincu · étage {to} · +{HomeBase.FloorCoins(to)} pièces", 14, PaleInk, FontWeights.SemiBold);
        kicker.HorizontalAlignment = HorizontalAlignment.Center;
        var title = Fixed(name.Length > 0 ? $"Nouvelle version : {name}" : "Nouvelle version débloquée", 26, Brushes.White, FontWeights.SemiBold);
        title.HorizontalAlignment = HorizontalAlignment.Center;
        title.TextAlignment = TextAlignment.Center;
        title.TextWrapping = TextWrapping.Wrap;
        caption.Children.Add(kicker);
        caption.Children.Add(title);
        var go = Action(RunPhaseAfterReveal(), "PrimaryButtonStyle", EndReveal);
        go.HorizontalAlignment = HorizontalAlignment.Center;
        go.Margin = new Thickness(0, 14, 0, 18);
        go.MinWidth = 200;
        go.Opacity = 0;

        var page = new DockPanel { Background = Rgb(0x1E1A17) };
        var bottom = new StackPanel();
        bottom.Children.Add(caption);
        bottom.Children.Add(go);
        DockPanel.SetDock(bottom, Dock.Bottom);
        page.Children.Add(bottom);
        page.Children.Add(stage);

        // The timeline (seconds): swell 0–0.7, flash up 0.45–0.75, the new version 0.75–2.0, flash down 0.75–1.6,
        // the name 1.7–2.3, the button 2.3–2.7.
        var board = new Storyboard();
        void Add(DependencyObject target, string property, double? fromValue, double toValue, double begin, double length, IEasingFunction? ease = null)
        {
            var a = new DoubleAnimation { To = toValue, BeginTime = TimeSpan.FromSeconds(begin), Duration = TimeSpan.FromSeconds(length), EasingFunction = ease };
            if (fromValue is { } f) a.From = f;
            Storyboard.SetTarget(a, target);
            Storyboard.SetTargetProperty(a, new PropertyPath(property));
            board.Children.Add(a);
        }
        var easeOut = new CubicEase { EasingMode = EasingMode.EaseOut };
        var easeIn = new CubicEase { EasingMode = EasingMode.EaseIn };
        Add(oldImage, "RenderTransform.ScaleX", 1, 1.1, 0, 0.75, easeIn);
        Add(oldImage, "RenderTransform.ScaleY", 1, 1.1, 0, 0.75, easeIn);
        Add(flash, "Opacity", 0, 1, 0.45, 0.3, easeIn);
        Add(oldImage, "Opacity", 1, 0, 0.75, 0.01);
        Add(shade, "Opacity", null, 0, 0.75, 0.01);
        Add(newImage, "Opacity", 0, 1, 0.75, 0.01);
        Add(newImage, "RenderTransform.ScaleX", 1.18, 1, 0.75, 1.25, easeOut);
        Add(newImage, "RenderTransform.ScaleY", 1.18, 1, 0.75, 1.25, easeOut);
        Add(flash, "Opacity", 1, 0, 0.75, 0.85, easeOut);
        Add(caption, "Opacity", 0, 1, 1.7, 0.6, easeOut);
        Add(go, "Opacity", 0, 1, 2.3, 0.4, easeOut);
        page.Loaded += (_, _) => board.Begin(page, true);
        // A click before the end: straight to the end of the reveal.
        page.MouseLeftButtonDown += (_, e) =>
        {
            if (go.Opacity >= 1) return;
            board.SkipToFill(page);
            e.Handled = true;
        };
        page.Cursor = Cursors.Hand;
        return page;
    }

    private string RunPhaseAfterReveal() => _run?.Phase == RogueRun.Won ? "Voir la fin de la run" : "Choisir une compétence";

    private void EndReveal()
    {
        _reveal = null;
        _shownKey = "";
        Sync();
    }
}
