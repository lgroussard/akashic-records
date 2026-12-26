using System.Windows;
using AkashicRecords.App.Views;
using AkashicRecords.Infrastructure.Persistence;

namespace AkashicRecords.App;

// Bibliothèque › « Blind test » (Views/BlindTestWindow): the player pauses and steps aside for the game, and comes back
// as it was when the game closes.
public partial class MusicPlayerWindow
{
    private BlindTestWindow? _blindTest;

    private void BlindTestButton_OnClick(object sender, RoutedEventArgs e) => OpenBlindTest(false);

    private BlindTestWindow OpenBlindTest(bool capture)
    {
        if (_blindTest is { } open) { open.Activate(); return open; }
        var moods = _moodRepository.GetAll()
            .Select(m => (m.Name, (IReadOnlyList<Domain.MusicTrack>)_trackRepository.GetByMood(m.Id).Where(MusicLibraryScanner.IsOnThisDevice).ToList())).ToList();
        var wasPlaying = _isPlaying;
        if (wasPlaying) PlayPauseButton_OnClick(this, new RoutedEventArgs());
        var game = new BlindTestWindow(_styler, AllTracks(), moods, _mediaPlayer.Volume, new BlindTestRepository(new SqliteConnectionFactory()), capture);
        _blindTest = game;
        game.Closed += (_, _) =>
        {
            _blindTest = null;
            if (_isExiting) return;
            Show();
            if (wasPlaying && !_isPlaying) PlayPauseButton_OnClick(this, new RoutedEventArgs());
        };
        game.Show();
        Hide();
        return game;
    }

    /// <summary>Headless capture: a page of the game ("", Round, Answer, End), with nothing written.</summary>
    internal BlindTestWindow OpenBlindTestForCapture(string page)
    {
        var game = OpenBlindTest(true);
        game.ShowForCapture(page);
        return game;
    }
}
