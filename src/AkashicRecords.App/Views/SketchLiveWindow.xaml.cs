using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AkashicRecords.Domain;
using AkashicRecords.Infrastructure.Persistence;

namespace AkashicRecords.App.Views;

/// <summary>
/// The running « Séance de croquis »: each picture over the whole screen for its time, then the next one. Espace pauses,
/// → goes on, M mirrors, Échap stops. The time of a picture starts once it is on screen; the screen does not go to sleep
/// meanwhile. The session's row is written with its first picture, each picture as it shows.
/// </summary>
public partial class SketchLiveWindow : Window
{
    private readonly IReadOnlyList<RefImage> _images;
    private readonly int _seconds;
    private readonly string _boards;
    private readonly SketchRepository _repository;
    private readonly SketchTimer _timer;
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private int _index = -1;
    private int _shown; // pictures written so far: their place in the session
    private bool _loading = true;
    private bool _paused;
    private bool _mirrored;

    /// <summary>The session as stored; null when nothing was shown.</summary>
    public SketchSession? Session { get; private set; }

    public SketchLiveWindow(Window owner, IReadOnlyList<RefImage> images, int seconds, string boards, SketchRepository repository, Brush timeBrush)
    {
        InitializeComponent();
        (_images, _seconds, _boards, _repository) = (images, seconds, boards, repository);
        var clock = Stopwatch.StartNew();
        _timer = new SketchTimer(seconds, () => clock.Elapsed.TotalSeconds);
        _timer.Pause();
        TimeBar.Fill = timeBrush;
        Owner = owner;
        // Starts on the app's screen, then fills it (taskbar included).
        Left = owner.Left + Math.Max(0, owner.ActualWidth / 2 - 200);
        Top = owner.Top + Math.Max(0, owner.ActualHeight / 2 - 150);
        SourceInitialized += (_, _) => WindowState = WindowState.Maximized;
        _tick.Tick += (_, _) => Tick();
        Loaded += (_, _) =>
        {
            KeepScreenOn(true);
            _tick.Start();
            Focus();
            _ = NextAsync();
        };
        Closed += (_, _) => { _tick.Stop(); KeepScreenOn(false); };
    }

    private void Tick()
    {
        if (_loading) return;
        if (_timer.Done) { _ = NextAsync(); return; }
        ShowTime();
    }

    private void ShowTime()
    {
        TimeScale.ScaleX = _timer.Fraction;
        Info.Text = $"Image {_index + 1} sur {_images.Count} · {_timer.Text}";
    }

    // The next picture that can be read, at once in a fast decode, then in full resolution for zooming; past the last one, the end.
    private async Task NextAsync()
    {
        if (_loading && _index >= 0) return; // already on its way
        _loading = true;
        _timer.Pause();
        BitmapSource? fast = null;
        var path = "";
        while (fast is null)
        {
            if (++_index >= _images.Count) { Close(); return; }
            path = MediaStorage.ResolveFullPath(_images[_index].ImagePath);
            fast = await Task.Run(() => ReferencesView.DecodeFile(path, 1800));
            if (!IsLoaded) return; // stopped meanwhile
        }
        SetMirror(false);
        Picture.Source = fast;
        _timer.Restart();
        if (!_paused) _timer.Resume();
        _loading = false;
        if (!App.Headless) // a capture writes nothing
        {
            Session ??= _repository.Start(_seconds, _boards);
            _repository.Seen(Session.Id, _images[_index].Id, _shown++);
        }
        ShowTime();

        var index = _index;
        var full = await Task.Run(() => ReferencesView.DecodeFile(path, 0));
        if (IsLoaded && index == _index && !_loading && full is not null) Picture.ReplaceSource(full);
    }

    private void SetMirror(bool on)
    {
        _mirrored = on;
        // On the zoomable picture itself: its wheel and drag follow the turned picture.
        Picture.RenderTransform = on ? new ScaleTransform(-1, 1) : Transform.Identity;
        MirrorButton.Background = on ? new SolidColorBrush(Color.FromRgb(0x4A, 0x4A, 0x47)) : Brushes.Transparent;
    }

    private void TogglePause()
    {
        _paused = !_paused;
        if (_paused) _timer.Pause();
        else if (!_loading) _timer.Resume();
        PauseButton.Content = _paused ? "Reprendre" : "Pause";
        PauseButton.Tag = FindResource(_paused ? "PlayIcon" : "PauseIcon");
    }

    private void Mirror_OnClick(object sender, RoutedEventArgs e) => SetMirror(!_mirrored);
    private void Pause_OnClick(object sender, RoutedEventArgs e) => TogglePause();
    private void Next_OnClick(object sender, RoutedEventArgs e) => _ = NextAsync();
    private void Stop_OnClick(object sender, RoutedEventArgs e) => Close();

    private void Window_OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.IsRepeat && e.Key is (Key.Space or Key.Right or Key.M)) { e.Handled = true; return; } // a key held down counts once
        switch (e.Key)
        {
            case Key.Space: TogglePause(); break;
            case Key.Right: _ = NextAsync(); break;
            case Key.M: SetMirror(!_mirrored); break;
            case Key.Escape: Close(); break;
            default: return;
        }
        e.Handled = true;
    }

    // ES_CONTINUOUS, with ES_DISPLAY_REQUIRED while the session runs.
    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint flags);

    private static void KeepScreenOn(bool on) => SetThreadExecutionState(0x80000000u | (on ? 0x2u : 0u));
}
