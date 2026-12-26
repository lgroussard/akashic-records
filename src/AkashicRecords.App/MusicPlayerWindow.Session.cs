using System.Windows;
using System.Windows.Threading;
using AkashicRecords.Domain;
using AkashicRecords.Infrastructure.Configuration;
using AkashicRecords.Infrastructure.Persistence;
using Windows.Media;

namespace AkashicRecords.App;

// What the phone's player already did, on the PC:
//  - the keyboard's media keys (⏯ ⏭ ⏮) and the Windows media overlay, through Windows' own media controls
//    (SystemMediaTransportControls): Windows gives the keys to the player used last, so Akashic never steals them from
//    a browser or another player;
//  - shuffle (⇄): the songs still to come play in a random order; off again, they go back to their order;
//  - the volume, shuffle and the queue (with the song and where it was) kept across restarts: the player reopens
//    paused where it was left, ▶ goes on from there.
public partial class MusicPlayerWindow
{
    private AppConfig _sessionConfig = null!;
    private readonly ConfigService _sessionConfigService = new();
    private DispatcherTimer? _sessionSaveTimer;

    // Windows' media controls, borrowed from a WinRT player that never plays anything itself (its own command handling
    // is off): only its SystemMediaTransportControls are used, for the keys and the overlay.
    private global::Windows.Media.Playback.MediaPlayer? _smtcHost;
    private SystemMediaTransportControls? _smtc;

    // Shuffle: the queue as it was before shuffling, so turning it off puts the rest back in order.
    private bool _shuffle;
    private List<QueueEntry>? _unshuffled;
    private static readonly Random ShuffleRandom = new();

    // A queue brought back from the last session: its song is shown but not opened until ▶ (then from this position).
    private bool _restoredNotOpened;
    private double _resumeSeconds;

    private void InitSession(AppConfig config)
    {
        // The slider first: its change would otherwise save at once (and before the saved queue is read back).
        VolumeSlider.Value = Math.Clamp(config.MusicVolume, 0, 1);
        _sessionConfig = config;
        _mediaPlayer.Volume = VolumeSlider.Value;
        _shuffle = config.MusicShuffle;
        _sortRecent = config.MusicSortRecent;
        ShowSortState();
        ShowShuffleState();
    }

    // ---- Saving (debounced: the volume slider fires many times a second) ----

    private void SaveSessionSoon()
    {
        if (_sessionConfig is null) return;
        _sessionSaveTimer ??= NewSaveTimer();
        _sessionSaveTimer.Stop();
        _sessionSaveTimer.Start();
    }

    private DispatcherTimer NewSaveTimer()
    {
        var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        t.Tick += (_, _) => { t.Stop(); SaveSessionNow(); };
        return t;
    }

    private void SaveSessionNow()
    {
        if (_sessionConfig is null) return;
        _sessionSaveTimer?.Stop();
        _sessionConfig.MusicVolume = VolumeSlider.Value;
        _sessionConfig.MusicShuffle = _shuffle;
        _sessionConfig.MusicSortRecent = _sortRecent;
        // The saved queue is only replaced once it has been read back (else an early save would empty it).
        if (!_sessionRestored)
        {
            try { _sessionConfigService.Save(_sessionConfig); } catch { }
            return;
        }
        // Library songs only: a streamed suggestion is gone after the session.
        var kept = new List<string>();
        var index = -1;
        for (var i = 0; i < _queue.Count; i++)
        {
            if (_queue[i].Local is not { } track) continue;
            if (i == _currentIndex) index = kept.Count;
            kept.Add(track.FilePath);
        }
        _sessionConfig.MusicQueuePaths = kept;
        _sessionConfig.MusicQueueUnshuffledPaths = _shuffle && _unshuffled is not null
            ? _unshuffled.Where(q => q.Local is not null).Select(q => q.Local!.FilePath).ToList()
            : new List<string>();
        _sessionConfig.MusicQueueIndex = index;
        _sessionConfig.MusicQueuePosition = index < 0 ? 0
            : _restoredNotOpened ? _resumeSeconds : Math.Max(0, _mediaPlayer.Position.TotalSeconds);
        try { _sessionConfigService.Save(_sessionConfig); } catch { /* a locked config must not break playback */ }
    }

    // ---- The queue of the last session ----

    private bool _sessionRestored;

    private void RestoreSession()
    {
        if (_sessionRestored) return;
        _sessionRestored = true;
        if (_currentIndex >= 0 || _sessionConfig is not { MusicQueuePaths.Count: > 0 } config) return;
        var byPath = AllTracks().GroupBy(t => t.FilePath, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var tracks = config.MusicQueuePaths.Select(p => byPath.GetValueOrDefault(p)).ToList();
        var at = config.MusicQueueIndex;
        // Songs deleted since then drop out; the current one is followed to its new place.
        var current = at >= 0 && at < tracks.Count ? tracks[at] : null;
        var present = tracks.OfType<MusicTrack>().ToList();
        if (present.Count == 0) return;
        _queue.Clear();
        _queue.AddRange(present.Select(t => new QueueEntry { Local = t }));
        _currentIndex = current is null ? 0 : present.IndexOf(current);
        _runAlbum = _queue[_currentIndex].Local!.Album;
        _lastTitle = _queue[_currentIndex].Title;
        _lastArtist = _queue[_currentIndex].Artist;
        _restoredNotOpened = true;
        _resumeSeconds = current is null ? 0 : config.MusicQueuePosition;
        if (_shuffle) _unshuffled = RebuildUnshuffled(config.MusicQueueUnshuffledPaths);
        UpdateNowPlaying(_queue[_currentIndex].Local!);
        ElapsedText.Text = FormatTime(_resumeSeconds);
        RefreshQueue();
        UpdateSmtcDisplay();
    }

    /// <summary>
    /// The order before shuffling, from the saved paths, made of the restored queue's own entries (Unshuffle matches
    /// them by reference). Restored songs missing from the saved order (or an older config without it) keep their place
    /// at the end; with nothing saved, null (turning shuffle off then leaves the order as it is).
    /// </summary>
    private List<QueueEntry>? RebuildUnshuffled(IReadOnlyList<string>? paths)
    {
        if (paths is not { Count: > 0 }) return null;
        var unused = _queue.ToList();
        var order = new List<QueueEntry>();
        foreach (var path in paths)
        {
            var match = unused.FirstOrDefault(q => string.Equals(q.Local?.FilePath, path, StringComparison.OrdinalIgnoreCase));
            if (match is null) continue;
            unused.Remove(match);
            order.Add(match);
        }
        order.AddRange(unused);
        return order;
    }

    /// <summary>▶ on a queue brought back from the last session: opens its song, then goes on from where it was.</summary>
    private bool PlayRestored()
    {
        if (!_restoredNotOpened || _currentIndex < 0 || _queue[_currentIndex].Local is not { } track) return false;
        _restoredNotOpened = false;
        var resume = _resumeSeconds;
        try
        {
            OpenAndPlay(new Uri(MediaStorage.ResolveFullPath(track.FilePath)));
            if (resume > 1)
            {
                void Seek(object? s, EventArgs e)
                {
                    _mediaPlayer.MediaOpened -= Seek;
                    _mediaPlayer.Position = TimeSpan.FromSeconds(resume);
                }
                _mediaPlayer.MediaOpened += Seek;
            }
        }
        catch
        {
            StopPlayback();
        }
        return true;
    }

    // ---- Shuffle ----

    private void ShuffleButton_OnClick(object sender, RoutedEventArgs e)
    {
        _shuffle = !_shuffle;
        if (_shuffle) ShuffleRest();
        else Unshuffle();
        ShowShuffleState();
        RefreshQueue();
        SaveSessionSoon();
    }

    /// <summary>The songs after the current one, in a random order; the order before is kept to undo it.</summary>
    private void ShuffleRest()
    {
        _unshuffled = _queue.ToList();
        var from = _currentIndex + 1;
        if (from >= _queue.Count) return;
        var rest = _queue.Skip(from).OrderBy(_ => ShuffleRandom.Next()).ToList();
        _queue.RemoveRange(from, _queue.Count - from);
        _queue.AddRange(rest);
    }

    /// <summary>The songs still to come back in their order (suggestions added meanwhile stay at the end).</summary>
    private void Unshuffle()
    {
        if (_unshuffled is null) return;
        var from = _currentIndex + 1;
        if (from < _queue.Count)
        {
            var rest = _queue.Skip(from).ToHashSet();
            var ordered = _unshuffled.Where(rest.Contains).Concat(_queue.Skip(from).Where(q => !_unshuffled.Contains(q))).ToList();
            _queue.RemoveRange(from, _queue.Count - from);
            _queue.AddRange(ordered);
        }
        _unshuffled = null;
    }

    private void ShowShuffleState()
    {
        foreach (var b in new[] { ShuffleButton })
        {
            b.Opacity = _shuffle ? 1 : 0.45;
            b.ToolTip = _shuffle ? "Aléatoire : activé" : "Aléatoire : désactivé";
        }
    }

    // ---- Media keys and the Windows overlay ----

    private void EnsureSmtc()
    {
        if (_smtc is not null) return;
        try
        {
            _smtcHost = new global::Windows.Media.Playback.MediaPlayer();
            _smtcHost.CommandManager.IsEnabled = false;
            _smtc = _smtcHost.SystemMediaTransportControls;
            _smtc.IsEnabled = true;
            _smtc.IsPlayEnabled = true;
            _smtc.IsPauseEnabled = true;
            _smtc.IsNextEnabled = true;
            _smtc.IsPreviousEnabled = true;
            _smtc.ButtonPressed += (_, args) => Dispatcher.BeginInvoke(() => OnMediaKey(args.Button));
        }
        catch
        {
            // Older Windows or no media service: the player works without the keys.
            _smtc = null;
            return;
        }
        // Created on the first ▶: the song already on screen (a restored session's) gets its title in the overlay.
        UpdateSmtcDisplay();
    }

    private void OnMediaKey(SystemMediaTransportControlsButton button)
    {
        switch (button)
        {
            case SystemMediaTransportControlsButton.Play when !_isPlaying:
            case SystemMediaTransportControlsButton.Pause when _isPlaying:
                PlayPauseButton_OnClick(this, new RoutedEventArgs());
                break;
            case SystemMediaTransportControlsButton.Next:
                NextButton_OnClick(this, new RoutedEventArgs());
                break;
            case SystemMediaTransportControlsButton.Previous:
                PrevButton_OnClick(this, new RoutedEventArgs());
                break;
        }
    }

    /// <summary>Playing / paused / stopped, for the keys and the overlay. Called wherever _isPlaying changes.</summary>
    private void UpdateSmtcStatus()
    {
        if (_isPlaying) _blindTest?.Hush(); // the music and a game never play together
        if (_isPlaying) EnsureSmtc();
        if (_smtc is null) return;
        _smtc.PlaybackStatus = _isPlaying ? MediaPlaybackStatus.Playing
            : _currentIndex >= 0 ? MediaPlaybackStatus.Paused : MediaPlaybackStatus.Stopped;
    }

    /// <summary>The song's title and artist in the Windows overlay.</summary>
    private void UpdateSmtcDisplay()
    {
        if (_smtc is null || _currentIndex < 0 || _currentIndex >= _queue.Count) return;
        try
        {
            var d = _smtc.DisplayUpdater;
            d.Type = MediaPlaybackType.Music;
            d.MusicProperties.Title = _queue[_currentIndex].Title;
            d.MusicProperties.Artist = _queue[_currentIndex].Artist;
            d.Update();
        }
        catch { /* the overlay is a nicety */ }
    }

    private void DisposeSmtc()
    {
        try { _smtcHost?.Dispose(); } catch { }
        _smtcHost = null;
        _smtc = null;
    }
}
