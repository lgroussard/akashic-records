using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace AkashicRecords.App.Views;

/// <summary>
/// « Supprimé · Annuler »: a small line at the foot of the main window for a few seconds after something went to the
/// Corbeille Akashic (no question asked first). « Annuler » takes it back out at once; the bin keeps it 30 days anyway.
/// One at a time: a new one replaces the old (whose item stays in the bin). Also used for « La version ×4 est arrivée ·
/// Voir ». It never takes the keyboard from what the user is doing.
/// </summary>
internal static class UndoToast
{
    private static Window? _shown;
    private static DispatcherTimer? _timer;

    public static void Show(string text, string actionLabel, Action action, int seconds = 8)
    {
        var owner = Application.Current?.MainWindow;
        if (owner is null || !owner.IsVisible) return;
        Close();

        var label = new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, FontSize = 13, Margin = new Thickness(0, 0, 16, 0), MaxWidth = 520, TextTrimming = TextTrimming.CharacterEllipsis };
        label.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        var button = new Button { Content = actionLabel, Padding = new Thickness(14, 6, 14, 6), MinHeight = 32, Cursor = System.Windows.Input.Cursors.Hand };
        button.SetResourceReference(FrameworkElement.StyleProperty, "SecondaryButtonStyle");
        var close = new Button { Content = "✕", Padding = new Thickness(10, 6, 10, 6), MinHeight = 32, Margin = new Thickness(6, 0, 0, 0), Cursor = System.Windows.Input.Cursors.Hand, ToolTip = "Fermer" };
        close.SetResourceReference(FrameworkElement.StyleProperty, "SecondaryButtonStyle");
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(label);
        row.Children.Add(button);
        row.Children.Add(close);
        var card = new Border { Child = row, Padding = new Thickness(16, 10, 10, 10), CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1) };
        card.SetResourceReference(Border.BackgroundProperty, "Surface2Brush");
        card.SetResourceReference(Border.BorderBrushProperty, "BorderStrongBrush");

        var window = new Window
        {
            Owner = owner, Content = card, WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent,
            ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, ShowActivated = false, SizeToContent = SizeToContent.WidthAndHeight,
            WindowStartupLocation = WindowStartupLocation.Manual, Topmost = false,
        };
        window.Loaded += (_, _) => Place(window, owner);
        button.Click += (_, _) => { Close(); SaveTyping(owner); action(); };
        close.Click += (_, _) => Close();
        _shown = window;
        window.Show();
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(seconds) };
        _timer.Tick += (_, _) => Close();
        _timer.Start();
    }

    /// <summary>
    /// A text field of the main window still holding what is being typed (a title...): it leaves the field, so its
    /// save-on-blur handler writes it before « Annuler » reloads the open view (the restore rebuilds it, as after a
    /// sync, and would otherwise put the old text back). Clicking the toast does not take that focus by itself.
    /// </summary>
    private static void SaveTyping(Window owner)
    {
        if (FocusManager.GetFocusedElement(owner) is not System.Windows.Controls.Primitives.TextBoxBase box) return;
        FocusManager.SetFocusedElement(FocusManager.GetFocusScope(box), null); // LostFocus: the field saves
        if (box.IsKeyboardFocusWithin) Keyboard.ClearFocus(); // and the view may be reloaded (MainWindow's DataChanged)
    }

    private static void Place(Window window, Window owner)
    {
        // The owner's outer frame, in device-independent units (a maximised window starts a few pixels off-screen).
        var left = owner.WindowState == WindowState.Maximized ? SystemParameters.WorkArea.Left : owner.Left;
        var top = owner.WindowState == WindowState.Maximized ? SystemParameters.WorkArea.Top : owner.Top;
        var width = owner.WindowState == WindowState.Maximized ? SystemParameters.WorkArea.Width : owner.ActualWidth;
        var height = owner.WindowState == WindowState.Maximized ? SystemParameters.WorkArea.Height : owner.ActualHeight;
        window.Left = left + (width - window.ActualWidth) / 2;
        window.Top = top + height - window.ActualHeight - 36;
    }

    public static void Close()
    {
        _timer?.Stop();
        _timer = null;
        var shown = _shown;
        _shown = null;
        shown?.Close();
    }
}
