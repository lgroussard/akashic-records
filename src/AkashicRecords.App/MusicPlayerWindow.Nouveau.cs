using System.Windows;
using System.Windows.Controls.Primitives;

namespace AkashicRecords.App;

// « Style de l'app » = Nouveau: the music player as a night-club card (Themes\Redesign\Musique.*, designed dark: the same
// set in both themes). Closed, it is a pill: round cover, title, ⏮ ▶ ⏭. Open, a window with the cover large, the title,
// the position, big transport buttons, then one part at a time (À suivre, Ambiances, Bibliothèque). Every control is the
// classic one, rearranged; Classique keeps its bar and its panel exactly as before.
public partial class MusicPlayerWindow
{
    private readonly Themes.SectionStyler _styler;
    private const double NouveauWidth = 420;
    private const double NouveauOpenHeight = 860;
    private string _playerTab = "Queue";

    /// <summary>« Style de l'app » or « Thème » changed: restyles the player at once.</summary>
    public void ApplyAppStyle()
    {
        if (!_styler.Apply()) return;
        Width = _styler.IsNew ? NouveauWidth : SystemParameters.PrimaryScreenWidth / 5.0;
        if (ExpandedPanel.Visibility == Visibility.Visible && _styler.IsNew)
            Height = Math.Min(SystemParameters.WorkArea.Height * 0.85, NouveauOpenHeight);
        ApplyPlayerLayout();
        RefreshMoods();
        RefreshLibrary();
        RefreshQueue();
    }

    /// <summary>Headless capture: the player open, as the ▾ button opens it.</summary>
    public void ExpandForCapture() => ExpandButton_OnClick(ExpandButton, new RoutedEventArgs());

    /// <summary>Headless capture: one part of the open player (Queue, Moods, Library).</summary>
    public void ShowTabForCapture(string tab)
    {
        _playerTab = tab;
        ShowPlayerTab();
    }

    // Which parts show, for the style and whether the window is open or closed.
    private void ApplyPlayerLayout()
    {
        var isNew = _styler.IsNew;
        var open = ExpandedPanel.Visibility == Visibility.Visible;
        var pill = isNew && !open;
        var big = isNew && open;

        CoverFrame.Visibility = big ? Visibility.Collapsed : Visibility.Visible;
        TitleStack.Visibility = big ? Visibility.Collapsed : Visibility.Visible;
        PlayerHeaderText.Visibility = big ? Visibility.Visible : Visibility.Collapsed;
        PillTransport.Visibility = pill ? Visibility.Visible : Visibility.Collapsed;
        BigBlock.Visibility = big ? Visibility.Visible : Visibility.Collapsed;
        PositionRow.Visibility = pill ? Visibility.Collapsed : Visibility.Visible;
        ControlsRow.Visibility = pill ? Visibility.Collapsed : Visibility.Visible;
        PlayerTabs.Visibility = isNew ? Visibility.Visible : Visibility.Collapsed;
        PlayerHeaderText.Text = "Musique";
        // Small lines at 12 px in Nouveau; Classique keeps its sizes.
        ArtistText.FontSize = isNew ? 12 : 11;
        StatusText.FontSize = isNew ? 12 : 10;
        StatusText.Foreground = _styler.Brush("Rd.AccentText") ?? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xF5, 0x9E, 0x0B));
        // The pill is one line high (the classic bar keeps its minimum).
        if (pill) MinHeight = 0;
        else MinHeight = 120; // as in the XAML

        // The pill: fully round, its own darker fill; the open window keeps the style's card.
        if (pill)
        {
            PlayerRoot.CornerRadius = new CornerRadius(32);
            PlayerRoot.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "Rd.Music.PillBg");
            PlayerRoot.Padding = new Thickness(9, 9, 12, 9);
            CoverFrame.CornerRadius = new CornerRadius(23);
        }
        else
        {
            PlayerRoot.ClearValue(System.Windows.Controls.Border.CornerRadiusProperty);
            PlayerRoot.ClearValue(System.Windows.Controls.Border.BackgroundProperty);
            PlayerRoot.ClearValue(System.Windows.Controls.Border.PaddingProperty);
            CoverFrame.ClearValue(System.Windows.Controls.Border.CornerRadiusProperty);
        }
        ShowPlayerTab();
    }

    private void PlayerTab_OnClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string tab }) _playerTab = tab;
        ShowPlayerTab();
    }

    // Nouveau: À suivre = the queue and the similar tracks, Ambiances = the moods, Bibliothèque = the library and the
    // online search. Classique: every part, one under the other, as before.
    private void ShowPlayerTab()
    {
        var isNew = _styler.IsNew;
        QueueTabButton.IsChecked = _playerTab == "Queue";
        MoodTabButton.IsChecked = _playerTab == "Moods";
        LibraryTabButton.IsChecked = _playerTab == "Library";
        Visibility Show(bool on) => !isNew || on ? Visibility.Visible : Visibility.Collapsed;
        QueueSection.Visibility = Show(_playerTab == "Queue");
        SimilarSection.Visibility = Show(_playerTab == "Queue");
        MoodSection.Visibility = Show(_playerTab == "Moods");
        LibrarySection.Visibility = Show(_playerTab == "Library");
        SearchSection.Visibility = Show(_playerTab == "Library");
    }
}
