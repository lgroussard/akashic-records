using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;
using AkashicRecords.App.Sync;

namespace AkashicRecords.App.Views;

/// <summary>
/// Where a style training shows its progress without its window: a small card in the bottom-right corner (hidden
/// with « Masquer » or ✕, the training goes on) and the progress on Akashic's taskbar icon. Fed by StyleTrainer's
/// events, whatever started the training (the window, or a training found running when Akashic opened).
/// </summary>
public static class TrainingIndicator
{
    private static Window? _card;
    private static TextBlock? _line;
    private static TextBlock? _title;
    private static ProgressBar? _bar;
    private static StackPanel? _buttons;
    private static bool _hidden;

    public static void Attach()
    {
        StyleTrainer.Status += p => Ui(() => Show(p));
        StyleTrainer.Finished += (name, error) => Ui(() => Done(name, error));
    }

    private static void Ui(Action a) => Application.Current?.Dispatcher.BeginInvoke(a, DispatcherPriority.Background);

    private static void Show(StyleTrainer.Progress p)
    {
        var fraction = p.Total > 0 && p.Step > 0 ? (double)p.Step / p.Total : 0;
        Taskbar(fraction > 0 ? TaskbarItemProgressState.Normal : TaskbarItemProgressState.Indeterminate, fraction);
        if (_hidden) return;
        Ensure();
        _title!.Text = "Entraînement d'un style";
        _line!.Text = fraction > 0 ? $"Étape {p.Step} / {p.Total}" + (p.Remaining.Length > 0 ? $" · reste {p.Remaining}" : "") : p.Phase + "…";
        _bar!.IsIndeterminate = fraction == 0;
        _bar.Value = fraction;
        Buttons(training: true);
        if (!_card!.IsVisible) _card.Show();
    }

    private static void Done(string? name, string? error)
    {
        Taskbar(error is null ? TaskbarItemProgressState.None : TaskbarItemProgressState.Error, 1);
        if (Application.Current?.MainWindow is { } main && error is null) main.TaskbarItemInfo!.ProgressState = TaskbarItemProgressState.None;
        _hidden = false;
        Ensure();
        _title!.Text = error is null ? "Style prêt" : "Entraînement arrêté";
        _line!.Text = error is null ? $"« {name} » est dans Styles : tape ce nom dans une modification Qwen." : error;
        _bar!.IsIndeterminate = false;
        _bar.Value = error is null ? 1 : 0;
        Buttons(training: false);
        _card!.Show();
    }

    private static void Taskbar(TaskbarItemProgressState state, double value)
    {
        if (Application.Current?.MainWindow is not { } main) return;
        main.TaskbarItemInfo ??= new TaskbarItemInfo();
        main.TaskbarItemInfo.ProgressState = state;
        main.TaskbarItemInfo.ProgressValue = value;
    }

    private static void Buttons(bool training)
    {
        _buttons!.Children.Clear();
        if (training)
        {
            _buttons.Children.Add(Button("Masquer", Hide));
            _buttons.Children.Add(Button("Arrêter…", () =>
            {
                if (MessageBox.Show(_card!, "Arrêter l'entraînement ? Le style ne sera pas créé.", "Styles", MessageBoxButton.OKCancel) == MessageBoxResult.OK)
                    StyleTrainer.Instance.Stop();
            }));
        }
        else _buttons.Children.Add(Button("Fermer", () => _card!.Hide()));
    }

    private static void Hide()
    {
        _hidden = true;
        _card?.Hide();
    }

    private static Button Button(string text, Action click)
    {
        var b = new Button { Content = text, Margin = new Thickness(0, 0, 6, 0), Style = (Style)Application.Current.FindResource("SecondaryPillButtonStyle") };
        b.Click += (_, _) => click();
        return b;
    }

    private static void Ensure()
    {
        if (_card is not null) return;
        Brush B(string key) => (Brush)Application.Current.FindResource(key);
        _title = new TextBlock { FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = B("TextBrush"), VerticalAlignment = VerticalAlignment.Center };
        _line = new TextBlock { FontSize = 12, Foreground = B("TextMutedBrush"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 6) };
        _bar = new ProgressBar { Height = 6, Maximum = 1, Margin = new Thickness(0, 0, 0, 10) };
        _buttons = new StackPanel { Orientation = Orientation.Horizontal };
        var close = new Button { Content = "✕", Width = 24, Height = 24, Padding = new Thickness(0), Background = Brushes.Transparent, BorderThickness = new Thickness(0), Foreground = B("TextMutedBrush"), Cursor = System.Windows.Input.Cursors.Hand };
        close.Click += (_, _) => { if (_buttons.Children.Count > 1) Hide(); else _card!.Hide(); };
        var head = new DockPanel();
        DockPanel.SetDock(close, Dock.Right);
        head.Children.Add(close);
        head.Children.Add(_title);
        _card = new Window
        {
            WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, Topmost = true, ShowInTaskbar = false,
            ShowActivated = false, ResizeMode = ResizeMode.NoResize, Width = 300, SizeToContent = SizeToContent.Height, Title = "Styles",
            Content = new Border
            {
                Background = B("AppBgBrush"), BorderBrush = B("BorderStrongBrush"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12),
                Padding = new Thickness(14, 10, 14, 12),
                Child = new StackPanel { Children = { head, _line, _bar, _buttons } },
            },
        };
        _card.Loaded += (_, _) =>
        {
            var area = SystemParameters.WorkArea;
            _card.Left = area.Right - _card.ActualWidth - 16;
            _card.Top = area.Bottom - _card.ActualHeight - 16;
        };
        _card.SizeChanged += (_, _) =>
        {
            var area = SystemParameters.WorkArea;
            _card.Top = area.Bottom - _card.ActualHeight - 16;
        };
        if (Application.Current.MainWindow is { } main) main.Closed += (_, _) => _card?.Close();
    }
}
