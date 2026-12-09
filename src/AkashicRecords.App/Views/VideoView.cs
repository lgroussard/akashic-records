using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using AkashicRecords.Infrastructure.Configuration;
using AkashicRecords.Infrastructure.Persistence;
using AkashicRecords.Infrastructure.Storage;

namespace AkashicRecords.App.Views;

/// <summary>
/// A stored video played in place of a picture in the viewers: the picture area, and under it a bar with play/pause,
/// the position (drag to seek), the time, and the sound (mute, volume). Default mode: played from its file. In a
/// profile slot: from a URL of the loopback server (LocalMediaServer), which decrypts it as it is read, by ranges
/// fetched from the hub for a video kept there. Space toggles play/pause while the bar has the focus.
/// </summary>
public sealed class VideoView : Grid
{
    private readonly MediaElement _media = new() { LoadedBehavior = MediaState.Manual, UnloadedBehavior = MediaState.Close, Stretch = Stretch.Uniform };
    private readonly Button _play;
    private readonly Slider _position = new() { Minimum = 0, Maximum = 1, VerticalAlignment = VerticalAlignment.Center, IsMoveToPointEnabled = true };
    private readonly TextBlock _time = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 10, 0), MinWidth = 90 };
    private readonly Button _mute;
    private readonly Slider _volume = new() { Minimum = 0, Maximum = 1, Value = 0.8, Width = 80, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _message = new()
    {
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap,
        Foreground = new SolidColorBrush(Color.FromRgb(0x9A, 0x9A, 0xB5)), Visibility = Visibility.Collapsed, Margin = new Thickness(24),
    };
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private string? _url; // loopback URL of the shown video (slot), to give back
    private bool _playing;
    private bool _dragging;

    public VideoView()
    {
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Children.Add(_media);
        Children.Add(_message);

        _play = BarButton("▶", TogglePlay);
        _play.ToolTip = "Lecture / pause (Espace)";
        _mute = BarButton("🔊", () => { _media.IsMuted = !_media.IsMuted; _mute!.Content = _media.IsMuted ? "🔇" : "🔊"; });
        _mute.ToolTip = "Couper le son";
        _media.Volume = _volume.Value;
        _volume.ValueChanged += (_, e) => _media.Volume = e.NewValue;
        _time.Foreground = (Brush)Application.Current.FindResource("TextMutedBrush");

        var bar = new DockPanel { Margin = new Thickness(16, 6, 16, 4), LastChildFill = true };
        DockPanel.SetDock(_play, Dock.Left);
        bar.Children.Add(_play);
        var right = new StackPanel { Orientation = Orientation.Horizontal };
        right.Children.Add(_time);
        right.Children.Add(_mute);
        right.Children.Add(_volume);
        DockPanel.SetDock(right, Dock.Right);
        bar.Children.Add(right);
        _position.Margin = new Thickness(10, 0, 0, 0);
        bar.Children.Add(_position);
        SetRow(bar, 1);
        Children.Add(bar);

        _position.AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler((_, _) => _dragging = true));
        _position.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((_, _) => { _dragging = false; Seek(); }));
        _position.PreviewMouseLeftButtonUp += (_, _) => { if (!_dragging) Seek(); };
        _media.MediaOpened += (_, _) =>
        {
            _message.Visibility = Visibility.Collapsed;
            _position.Maximum = _media.NaturalDuration.HasTimeSpan ? Math.Max(0.1, _media.NaturalDuration.TimeSpan.TotalSeconds) : 1;
            UpdateTime();
        };
        _media.MediaEnded += (_, _) => { _media.Pause(); _media.Position = TimeSpan.Zero; SetPlaying(false); UpdateTime(); Ended?.Invoke(); };
        _media.MediaFailed += (_, e) =>
        {
            SetPlaying(false);
            _message.Text = "Cette vidéo ne peut pas être lue sur ce PC (" + (e.ErrorException?.Message ?? "format inconnu") + ").";
            _message.Visibility = Visibility.Visible;
            Ended?.Invoke();
        };
        _tick.Tick += (_, _) => { if (!_dragging) UpdateTime(); };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Space && Keyboard.FocusedElement is not System.Windows.Controls.Primitives.TextBoxBase) { TogglePlay(); e.Handled = true; }
        };
        Unloaded += (_, _) => Close();
    }

    /// <summary>Shows a stored video (full path), paused on its start.</summary>
    public void Open(string fullPath)
    {
        Close();
        _message.Visibility = Visibility.Collapsed;
        if (!DataFiles.Exists(fullPath))
        {
            _message.Text = AppPaths.InSlot ? "Vidéo indisponible pour l'instant (serveur injoignable)." : "Vidéo en cours d'arrivée.";
            _message.Visibility = Visibility.Visible;
            return;
        }
        Uri source;
        if (AppPaths.InSlot)
        {
            var name = MediaStorage.DisplayName(fullPath);
            _url = LocalMediaServer.Register(() => DataFiles.OpenRead(fullPath), MediaKinds.VideoContentType(name), Path.GetExtension(name));
            source = new Uri(_url);
        }
        else
        {
            source = new Uri(fullPath);
        }
        _position.Value = 0;
        _media.Source = source;
        // Opened paused: a first Play/Pause loads it and shows its first frame.
        _media.Play();
        _media.Pause();
        SetPlaying(false);
        _tick.Start();
    }

    /// <summary>Raised when the shown video reaches its end, or cannot be played (the slideshow moves on).</summary>
    public event Action? Ended;

    /// <summary>Whether a video is loaded (false when its file has not arrived).</summary>
    public bool HasMedia => _media.Source is not null;

    /// <summary>Starts playing the loaded video (the slideshow).</summary>
    public void Play()
    {
        if (_media.Source is null || _playing) return;
        _media.Play();
        SetPlaying(true);
    }

    /// <summary>Stops and lets go of the shown video (and of its loopback URL).</summary>
    public void Close()
    {
        _tick.Stop();
        _media.Stop();
        _media.Close();
        _media.Source = null;
        SetPlaying(false);
        LocalMediaServer.Unregister(_url);
        _url = null;
    }

    public void TogglePlay()
    {
        if (_media.Source is null) return;
        if (_playing) _media.Pause(); else _media.Play();
        SetPlaying(!_playing);
    }

    private void SetPlaying(bool playing)
    {
        _playing = playing;
        _play.Content = playing ? "⏸" : "▶";
    }

    private void Seek()
    {
        if (_media.Source is null) return;
        _media.Position = TimeSpan.FromSeconds(_position.Value);
        UpdateTime();
    }

    private void UpdateTime()
    {
        var now = _media.Position;
        if (!_dragging) _position.Value = Math.Min(_position.Maximum, now.TotalSeconds);
        var total = _media.NaturalDuration.HasTimeSpan ? _media.NaturalDuration.TimeSpan : TimeSpan.Zero;
        _time.Text = $"{Format(now)} / {Format(total)}";
    }

    private static string Format(TimeSpan t) => t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");

    private static Button BarButton(string text, Action onClick)
    {
        var button = new Button
        {
            Content = text,
            MinWidth = 40,
            Padding = new Thickness(10, 4, 10, 4),
            Cursor = Cursors.Hand,
            Style = Application.Current.TryFindResource("SecondaryButtonStyle") as Style,
        };
        button.Click += (_, _) => onClick();
        return button;
    }
}
