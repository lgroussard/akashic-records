using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;
using AkashicRecords.App.Sync;

namespace AkashicRecords.App.Views;

/// <summary>
/// Where the making of a style shows itself without its window: a small card in the bottom-right corner (« Masquer »
/// or ✕ hide it, the work goes on; « Ouvrir » brings the window back) and the progress on Akashic's taskbar icon.
/// Fed by StyleDraft (the analysis) and StyleTrainer's events (the training, also one found running at start).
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
        StyleTrainer.Status += p => Working("Entraînement d'un style",
            p.Total > 0 && p.Step > 0 ? $"Étape {p.Step} / {p.Total}" + (p.Remaining.Length > 0 ? $" · reste {p.Remaining}" : "") : p.Phase + "…",
            p.Total > 0 && p.Step > 0 ? (double)p.Step / p.Total : 0, canStop: true);
        StyleTrainer.Finished += (name, error) => Done(error is null ? "Style prêt" : "Entraînement arrêté",
            error is null ? $"« {name} » est dans Styles : tape ce nom dans une modification Qwen." : error, canOpen: error is not null, failed: error is not null);
    }

    /// <summary>Work in progress (any thread): `fraction` 0 = not known yet.</summary>
    public static void Working(string title, string line, double fraction, bool canStop) => Ui(() =>
    {
        Taskbar(fraction > 0 ? TaskbarItemProgressState.Normal : TaskbarItemProgressState.Indeterminate, fraction);
        if (_hidden) return;
        Ensure();
        _title!.Text = title;
        _line!.Text = line;
        _bar!.Visibility = Visibility.Visible;
        _bar.IsIndeterminate = fraction <= 0;
        _bar.Value = fraction;
        _buttons!.Children.Clear();
        _buttons.Children.Add(Button("Ouvrir", OpenWindow));
        _buttons.Children.Add(Button("Masquer", Hide));
        if (canStop) _buttons.Children.Add(Button("Arrêter…", AskStop));
        if (!_card!.IsVisible) _card.Show();
    });

    /// <summary>The work ended (any thread): shown even if the card was hidden.</summary>
    public static void Done(string title, string line, bool canOpen, bool failed = false) => Ui(() =>
    {
        Taskbar(failed ? TaskbarItemProgressState.Error : TaskbarItemProgressState.None, 1);
        _hidden = false;
        Ensure();
        _title!.Text = title;
        _line!.Text = line;
        _bar!.Visibility = Visibility.Collapsed;
        _buttons!.Children.Clear();
        if (canOpen) _buttons.Children.Add(Button("Ouvrir", OpenWindow));
        _buttons.Children.Add(Button("Fermer", () => _card!.Hide()));
        _card!.Show();
    });

    private static void Ui(Action a) => Application.Current?.Dispatcher.BeginInvoke(a, DispatcherPriority.Background);

    private static void OpenWindow()
    {
        if (Application.Current?.MainWindow is not { } main) return;
        if ((StyleDraft.Active ?? StyleDraft.Last) is { } draft) CreateStyleWindow.Open(main, draft.AlbumId, draft.AlbumName);
        else MessageBox.Show(main, "Cet entraînement a été lancé avant la dernière fermeture d'Akashic : sa fenêtre n'existe plus, le style arrivera dans Styles.", "Styles");
    }

    private static void AskStop()
    {
        var training = StyleDraft.Active?.Now != StyleDraft.Phase.Analysing;
        if (MessageBox.Show(_card!, training ? "Arrêter l'entraînement ? Le style ne sera pas créé." : "Arrêter l'analyse des images ?", "Styles",
                MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
        if (StyleDraft.Active is { } draft) draft.Stop();
        else StyleTrainer.Instance.Stop();
    }

    private static void Taskbar(TaskbarItemProgressState state, double value)
    {
        if (Application.Current?.MainWindow is not { } main) return;
        main.TaskbarItemInfo ??= new TaskbarItemInfo();
        main.TaskbarItemInfo.ProgressState = state;
        main.TaskbarItemInfo.ProgressValue = value;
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
        close.Click += (_, _) => { if (_bar.Visibility == Visibility.Visible) Hide(); else _card!.Hide(); };
        var head = new DockPanel();
        DockPanel.SetDock(close, Dock.Right);
        head.Children.Add(close);
        head.Children.Add(_title);
        _card = new Window
        {
            WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, Topmost = true, ShowInTaskbar = false,
            ShowActivated = false, ResizeMode = ResizeMode.NoResize, Width = 320, SizeToContent = SizeToContent.Height, Title = "Styles",
            Content = new Border
            {
                Background = B("AppBgBrush"), BorderBrush = B("BorderStrongBrush"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12),
                Padding = new Thickness(14, 10, 14, 12),
                Child = new StackPanel { Children = { head, _line, _bar, _buttons } },
            },
        };
        void Place()
        {
            var area = SystemParameters.WorkArea;
            _card.Left = area.Right - _card.ActualWidth - 16;
            _card.Top = area.Bottom - _card.ActualHeight - 16;
        }
        _card.Loaded += (_, _) => Place();
        _card.SizeChanged += (_, _) => Place();
        if (Application.Current.MainWindow is { } main) main.Closed += (_, _) => _card?.Close();
    }
}
