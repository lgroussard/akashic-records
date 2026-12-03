using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace AkashicRecords.App;

// In-app notification card for the calendar (§57): today's agenda at startup (the "toast du
// matin") and lead-time reminders before dated events. Dumb widget like DesktopReminderWidget —
// MainWindow computes the items and decides when to show it. Clicking a row raises ItemClicked
// so the app can jump to the Calendrier section.
public partial class CalendarToast : Window
{
    // Set only via ForceClose() on real app exit; otherwise closing hides (DragMove/Alt+F4 safety).
    private bool _isExiting;

    private DispatcherTimer? _autoCloseTimer;

    // Raised when the user clicks a row (parameter: the item's notification key) — MainWindow
    // opens the calendar section.
    public event Action<string>? ItemClicked;

    // Raised when the user dismisses with ✕.
    public event Action? Dismissed;

    // « Style des widgets »: Classique = the XAML's W.* values; Nouveau = Calendrier (white / navy, blue accent).
    private readonly Themes.WidgetStyler _styler;

    public CalendarToast(AkashicRecords.Infrastructure.Configuration.AppConfig config)
    {
        InitializeComponent();
        _styler = new Themes.WidgetStyler(WidgetCard, Themes.RedesignTheme.Section.Calendrier, config,
            Themes.WidgetStyler.NouveauValues(title: 13), Themes.WidgetStyler.CommonAliases);
        _styler.Apply();
    }

    /// <summary>« Style des widgets » or « Thème » changed: restyles the card at once.</summary>
    public void ApplyWidgetStyle() => _styler.Apply();

    // Replaces the displayed rows. keys[i] identifies row i for ItemClicked. When autoCloseSeconds
    // > 0 the card fades itself away (lead-time reminders); the daily toast passes 0 and stays
    // until dismissed.
    public void SetItems(string header, IReadOnlyList<ToastLine> lines, int autoCloseSeconds = 0)
    {
        StopAutoClose();
        HeaderText.Text = header.ToUpperInvariant();
        ItemsPanel.Children.Clear();

        foreach (var line in lines)
            ItemsPanel.Children.Add(BuildLine(line));

        if (autoCloseSeconds > 0)
        {
            _autoCloseTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(autoCloseSeconds) };
            _autoCloseTimer.Tick += (_, _) =>
            {
                StopAutoClose();
                Hide();
            };
            _autoCloseTimer.Start();
        }
    }

    public sealed record ToastLine(Color DotColor, string TimeText, string Title, string Subtitle, string Key);

    private void StopAutoClose()
    {
        _autoCloseTimer?.Stop();
        _autoCloseTimer = null;
    }

    private FrameworkElement BuildLine(ToastLine line)
    {
        var grid = new Grid { Margin = new Thickness(0, 0, 0, 8), Cursor = Cursors.Hand };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var dot = new Ellipse
        {
            Width = 8,
            Height = 8,
            Margin = new Thickness(0, 0, 7, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Fill = new SolidColorBrush(line.DotColor),
        };
        Grid.SetColumn(dot, 0);
        grid.Children.Add(dot);

        if (line.TimeText.Length > 0)
        {
            // Colours and sizes from the W.* keys (Classique: #7FB0FF 11, white 12, #AAAAC8 10.5 as before).
            var time = new Emoji.Wpf.TextBlock
            {
                Text = line.TimeText,
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(0, 0, 7, 0),
                VerticalAlignment = VerticalAlignment.Top,
            };
            time.SetResourceReference(TextBlock.ForegroundProperty, "W.Accent");
            time.SetResourceReference(TextBlock.FontSizeProperty, "W.Size.Body");
            Grid.SetColumn(time, 1);
            grid.Children.Add(time);
        }

        var stack = new StackPanel();
        var title = new Emoji.Wpf.TextBlock
        {
            Text = line.Title,
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
        };
        title.SetResourceReference(TextBlock.ForegroundProperty, "W.Ink");
        title.SetResourceReference(TextBlock.FontSizeProperty, "W.Size.Title");
        stack.Children.Add(title);
        if (line.Subtitle.Length > 0)
        {
            var subtitle = new Emoji.Wpf.TextBlock
            {
                Text = line.Subtitle,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 1, 0, 0),
            };
            subtitle.SetResourceReference(TextBlock.ForegroundProperty, "W.Muted");
            subtitle.SetResourceReference(TextBlock.FontSizeProperty, "W.Size.Small");
            stack.Children.Add(subtitle);
        }
        Grid.SetColumn(stack, 2);
        grid.Children.Add(stack);

        var key = line.Key;
        grid.MouseLeftButtonUp += (_, _) =>
        {
            Hide();
            ItemClicked?.Invoke(key);
        };

        return grid;
    }

    private void CloseButton_OnClick(object sender, RoutedEventArgs e)
    {
        StopAutoClose();
        Hide();
        Dismissed?.Invoke();
    }

    // Only DragMove when the click didn't originate on an interactive element — same visual-tree
    // walk as DesktopReminderWidget (OriginalSource is often a template part, not the control).
    private void Root_OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (IsInteractiveOrigin(e.OriginalSource as DependencyObject)) return;
        try
        {
            DragMove();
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

    public void ForceClose()
    {
        _isExiting = true;
        StopAutoClose();
        Close();
    }

    private void CalendarToast_OnClosing(object? sender, CancelEventArgs e)
    {
        if (_isExiting) return;
        e.Cancel = true;
        StopAutoClose();
        Hide();
    }
}
