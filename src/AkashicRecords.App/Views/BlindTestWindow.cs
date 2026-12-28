using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using AkashicRecords.App.Themes;
using AkashicRecords.Domain;
using AkashicRecords.Infrastructure.Persistence;
using AkashicRecords.Infrastructure.Storage;

namespace AkashicRecords.App.Views;

/// <summary>
/// Musique › « Blind test » (mockups docs/blind-test): the choices, then ten songs to recognise from 1, 2, 4, 8 and 15
/// seconds, each answer in turn, then the ten songs to hear again. The rules are in Domain/BlindTest.cs. It has a player of
/// its own: nothing heard here counts as a listen. Same screens on the phone (music/BlindTestScreens.kt).
/// </summary>
public sealed class BlindTestWindow : Window
{
    private enum Source { Library, Artist, Mood }

    // The choices stay as they were for the next game.
    private static Source _source = Source.Library;
    private static string _artist = "", _mood = "";
    private static bool _hard;

    private readonly SectionStyler _style;
    private readonly Dictionary<int, MusicTrack> _tracks;
    private readonly List<BlindSong> _songs;
    private readonly List<(string Name, List<BlindSong> Songs)> _moods;
    private readonly BlindTestRepository _results;
    private readonly bool _capture;
    private readonly Border _root = new() { ClipToBounds = true };

    private readonly MediaPlayer _media = new();
    private readonly DispatcherTimer _clock;
    private double? _until;        // where the excerpt stops, in seconds (null: the song goes on)
    private double _start;         // where it starts
    private bool _opened, _playWhenOpened, _playing;
    private int _heardId;          // the song in the player
    private Action? _playingChanged;

    private BlindTestGame? _game;
    private string _playedSource = "", _playedName = "";
    private bool _playedHard;

    public BlindTestWindow(SectionStyler style, IReadOnlyList<MusicTrack> tracks, IReadOnlyList<(string Name, IReadOnlyList<MusicTrack> Tracks)> moods,
        double volume, BlindTestRepository results, bool capture)
    {
        _style = style;
        _results = results;
        _capture = capture;
        _tracks = tracks.ToDictionary(t => t.Id);
        _songs = BlindTest.Pool(tracks.Select(Song));
        _moods = moods.Select(m => (m.Name, BlindTest.Pool(m.Tracks.Select(Song)))).Where(m => m.Item2.Count > 0).ToList();
        foreach (var t in moods.SelectMany(m => m.Tracks)) _tracks.TryAdd(t.Id, t);

        Title = "Blind test";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.CanMinimize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Width = Math.Min(860, SystemParameters.WorkArea.Width);
        Height = Math.Min(680, SystemParameters.WorkArea.Height);
        _root.CornerRadius = new CornerRadius(12);
        _root.BorderThickness = new Thickness(1);
        _root.BorderBrush = Look("Rd.CardLine", "BorderStrongBrush");
        _root.Background = _style.IsNew ? _style.Brush("Rd.Music.Bg") ?? Brushes.Black : Look("Rd.Page", "AppBgBrush");
        _root.MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) try { DragMove(); } catch (InvalidOperationException) { } };
        if (_style.Applied?["Rd.Font.Sans"] is FontFamily font) FontFamily = font;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        Content = _root;

        _media.Volume = volume;
        _media.MediaOpened += (_, _) => OnOpened();
        _media.MediaEnded += (_, _) => SetPlaying(false);
        _media.MediaFailed += (_, _) => OnFailed();
        // Only while an excerpt runs: it stops within a few hundredths of a second.
        _clock = new DispatcherTimer(DispatcherPriority.Send) { Interval = TimeSpan.FromMilliseconds(15) };
        _clock.Tick += (_, _) =>
        {
            if (_until is not { } end || _media.Position.TotalSeconds < end) return;
            _media.Pause();
            SetPlaying(false);
        };
        PreviewKeyDown += OnKey;
        Closed += (_, _) => { _clock.Stop(); _media.Close(); };
        ShowSetup();
    }

    private static BlindSong Song(MusicTrack t) => new(t.Id, t.Title, t.Artist, t.DurationSeconds);

    // ---- The sound ----

    private void SetPlaying(bool playing)
    {
        _playing = playing;
        if (playing && _until is not null) _clock.Start(); else _clock.Stop();
        _playingChanged?.Invoke();
    }

    /// <summary>Silence (the main player starts, the game stops).</summary>
    public void Hush()
    {
        _playWhenOpened = false;
        _media.Pause();
        SetPlaying(false);
    }

    private void Load(BlindSong song)
    {
        _opened = false;
        _heardId = song.Id;
        _start = 0;
        _media.Open(new Uri(MediaStorage.ResolveFullPath(_tracks[song.Id].FilePath)));
    }

    private void OnOpened()
    {
        _opened = true;
        if (_until is not null && _game?.Current is { } round && _media.NaturalDuration.HasTimeSpan)
            _start = BlindTest.StartAt(_media.NaturalDuration.TimeSpan.TotalSeconds, _playedHard, round.Spot);
        if (_playWhenOpened) PlayFromStart();
    }

    private void OnFailed()
    {
        SetPlaying(false);
        if (_game?.Current is not { Done: false } round || round.Song.Id != _heardId) return;
        // Unreadable: another song takes its place, nothing is lost.
        _game.Replace();
        if (_game.Over) ShowEnd(); else StartRound();
    }

    private void PlayExcerpt()
    {
        if (_game?.Current is not { } round) return;
        _until = _start + BlindTest.Steps[round.Step];
        PlayFromStart();
    }

    private void PlayFromStart()
    {
        if (!_opened) { _playWhenOpened = true; return; }
        _playWhenOpened = false;
        if (_until is not null && _game?.Current is { Done: false } round) _until = _start + BlindTest.Steps[round.Step];
        _media.Position = TimeSpan.FromSeconds(_start);
        _media.Play();
        SetPlaying(true);
    }

    // ---- 1. The choices ----

    private void ShowSetup()
    {
        _game = null;
        _playingChanged = null;
        var body = new StackPanel();
        body.Children.Add(Label("Morceaux"));
        var kinds = new WrapPanel();
        void Kind(Source source, string text) => kinds.Children.Add(Chip(text, _source == source, () => { _source = source; ShowSetup(); }));
        Kind(Source.Library, "Toute la bibliothèque");
        Kind(Source.Artist, "Un artiste");
        Kind(Source.Mood, "Une ambiance");
        body.Children.Add(kinds);

        var note = Muted("");
        var record = Muted("");
        record.VerticalAlignment = VerticalAlignment.Center;
        var start = Main("Commencer", Start);
        void ShowPool()
        {
            var count = Pool().Count;
            note.Text = count == 0 && _source == Source.Artist ? "Choisis un artiste."
                : count == 0 && _source == Source.Mood && _moods.Count > 0 ? "Choisis une ambiance." : BlindTest.PoolText(count);
            var songs = Math.Min(count, BlindTest.SongsPerGame);
            record.Text = BlindTest.Record(_results.GetAll(), SourceKey(), _hard, songs) is { } best ? $"Ton record ici : {best} sur {songs * BlindTest.Points[0]}" : "";
            start.IsEnabled = count > 0;
        }

        var choices = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        if (_source == Source.Mood)
        {
            if (_moods.All(m => m.Name != _mood)) _mood = "";
            foreach (var (name, songs) in _moods) choices.Children.Add(Chip($"{name} · {songs.Count}", name == _mood, () => { _mood = name; ShowSetup(); }));
            if (_moods.Count == 0) choices.Children.Add(Muted("Aucun morceau n'a encore d'ambiance."));
        }
        else if (_source == Source.Artist)
        {
            var search = Field("Chercher un artiste");
            search.Margin = new Thickness(0, 4, 0, 10);
            void Artists()
            {
                choices.Children.Clear();
                var found = BlindTest.Artists(_songs, search.Text, 14);
                foreach (var (name, songs) in found)
                    choices.Children.Add(Chip($"{name} · {songs}", MusicPicker.ArtistKey(name) == MusicPicker.ArtistKey(_artist), () => { _artist = name; Artists(); ShowPool(); }));
                if (found.Count == 0) choices.Children.Add(Muted($"Aucun artiste avec au moins {BlindTest.MinArtistSongs} morceaux."));
            }
            search.TextChanged += (_, _) => Artists();
            Artists();
            body.Children.Add(search);
        }
        body.Children.Add(choices);

        var hard = new CheckBox { IsChecked = _hard, VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand, Template = SwitchTemplate() };
        AutomationProperties.SetName(hard, "Mode difficile");
        hard.Click += (_, _) => { _hard = hard.IsChecked == true; ShowPool(); };
        var hardText = new StackPanel();
        hardText.Children.Add(Text("Mode difficile", 15, FontWeights.SemiBold));
        hardText.Children.Add(Muted("L'extrait est pris n'importe où, même dans l'intro ou à la fin."));
        body.Children.Add(Sides(hardText, hard, new Thickness(0, 20, 0, 0)));

        body.Children.Add(Label("Points"));
        body.Children.Add(Muted("Trouvé en 1 s : 10 points, puis 8, 6, 4 et 2." + (_source == Source.Artist ? "" : "\nLe bon artiste seul : la moitié.")));
        note.Margin = new Thickness(0, 16, 0, 0);
        body.Children.Add(note);
        ShowPool();
        SetPage(Sides(Heading("Blind test"), Link("Fermer", Close)), body, Sides(record, start));
    }

    private List<BlindSong> Pool() => _source switch
    {
        Source.Library => _songs,
        Source.Artist => _artist.Length == 0 ? [] : _songs.Where(s => s.ArtistKey == MusicPicker.ArtistKey(_artist)).ToList(),
        _ => _moods.FirstOrDefault(m => m.Name == _mood).Songs ?? [],
    };

    private static string SourceKey() => _source switch
    {
        Source.Library => BlindTest.Library,
        Source.Artist => BlindTest.ArtistSource(_artist),
        _ => BlindTest.MoodSource(_mood),
    };

    private void Start()
    {
        var pool = Pool();
        if (pool.Count == 0) return;
        _playedSource = SourceKey();
        _playedName = _source switch { Source.Library => "toute la bibliothèque", Source.Artist => _artist, _ => _mood };
        _playedHard = _hard;
        _game = new BlindTestGame(BlindTest.Draw(pool, Random.Shared), _source != Source.Artist);
        StartRound();
    }

    // ---- 2. A song to find ----

    private void StartRound()
    {
        if (_game?.Current is not { } round) return;
        _until = 0;
        Load(round.Song);
        ShowRound();
        if (!_capture) PlayExcerpt();
    }

    private UIElement GameHead() => Sides(
        Text($"Morceau {_game!.Index + 1} sur {_game.Rounds.Count}", 17, FontWeights.SemiBold),
        Row(Text(BlindTest.PointsText(_game.Score), 15), Link("Arrêter", () => { Hush(); if (_game.Played.Any()) ShowEnd(); else ShowSetup(); })));

    private void ShowRound()
    {
        var round = _game!.Current!;
        var body = new StackPanel();
        body.Children.Add(StepBar(round.Step));

        // Play / pause, what it is worth, « Passer ».
        var seconds = BlindTest.Steps[round.Step];
        var glyph = new System.Windows.Shapes.Path { Fill = Look("Rd.Music.PlayInk", "AppBgBrush"), Stretch = Stretch.Uniform, Width = 30, Height = 30 };
        var playText = Text("", 16, FontWeights.SemiBold);
        var play = Shaped(glyph, Look("Rd.Music.PlayBg", "AccentBrush"), null, 46, () => { if (_playing) Hush(); else PlayExcerpt(); });
        play.Width = play.Height = 92;
        play.Padding = new Thickness(0);
        void ShowPlaying()
        {
            glyph.Data = Geometry.Parse(_playing ? "M5,3 H10 V21 H5 Z M14,3 H19 V21 H14 Z" : "M5,2 L21,12 L5,22 Z");
            glyph.Margin = new Thickness(_playing ? 0 : 5, 0, 0, 0);
            playText.Text = _playing ? $"Extrait de {seconds} s" : $"Réécouter {seconds} s";
            AutomationProperties.SetName(play, _playing ? "Pause" : $"Réécouter {seconds} s");
        }
        _playingChanged = ShowPlaying;
        ShowPlaying();
        var worth = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Width = 200, Margin = new Thickness(22, 0, 22, 0) };
        worth.Children.Add(playText);
        worth.Children.Add(Muted($"{BlindTest.PointsText(BlindTest.Points[round.Step])} si tu trouves"));
        var pass = Second("Passer", () => Answer(null));
        pass.VerticalAlignment = VerticalAlignment.Center;
        var controls = Row(play, worth, pass);
        controls.HorizontalAlignment = HorizontalAlignment.Center;
        controls.Margin = new Thickness(0, 22, 0, 16);
        body.Children.Add(controls);

        foreach (var guess in round.Guesses)
        {
            var line = Muted($"{BlindTest.Steps[guess.Step]} s   ");
            if (guess.Song is null) line.Inlines.Add(new Run("Passé"));
            else line.Inlines.Add(new Run(guess.Song.Title) { FontWeight = FontWeights.SemiBold, Foreground = Ink });
            if (guess.GoodArtist) line.Inlines.Add(new Run("   bon artiste") { Foreground = Good });
            line.Margin = new Thickness(0, 2, 0, 2);
            body.Children.Add(line);
        }

        var input = Field("Tape un titre ou un artiste");
        input.Margin = new Thickness(0, 12, 0, 6);
        input.Name = "Answer";
        body.Children.Add(input);
        var offered = new StackPanel();
        body.Children.Add(offered);
        var chosen = 0;
        List<BlindSong> found = [];
        var tried = round.Guesses.Where(g => g.Song is not null).Select(g => g.Song!).ToList();
        void ShowOffered()
        {
            offered.Children.Clear();
            for (var i = 0; i < found.Count; i++)
            {
                var song = found[i];
                var text = new StackPanel();
                text.Children.Add(Trimmed(Text(song.Title, 15)));
                text.Children.Add(Trimmed(Muted(song.Artist, 13)));
                var row = Shaped(text, i == chosen ? Look("Rd.TintStrong", "AccentSoftBrush") : Look("Rd.Tint", "Surface1Brush"), null, 8, () => Answer(song));
                row.HorizontalContentAlignment = HorizontalAlignment.Left;
                row.Padding = new Thickness(14, 6, 14, 6);
                row.Margin = new Thickness(0, 0, 0, 3);
                row.Focusable = false; // the arrows and Entrée, from the field
                AutomationProperties.SetName(row, $"{song.Title}, {song.Artist}");
                offered.Children.Add(row);
            }
            if (found.Count == 0 && input.Text.Trim().Length > 0) offered.Children.Add(Muted("Aucun morceau de ta bibliothèque ne correspond."));
        }
        input.TextChanged += (_, _) =>
        {
            found = BlindTest.Suggest(_songs, input.Text, 5, s => tried.Any(t => t.SameTitle(s)));
            chosen = 0;
            ShowOffered();
        };
        input.PreviewKeyDown += (_, e) =>
        {
            switch (e.Key)
            {
                case Key.Down when chosen < found.Count - 1: chosen++; ShowOffered(); break;
                case Key.Up when chosen > 0: chosen--; ShowOffered(); break;
                case Key.Down or Key.Up: break;
                case Key.Enter: if (chosen < found.Count) Answer(found[chosen]); break;
                case Key.Escape when input.Text.Length > 0: input.Clear(); break;
                default: return;
            }
            e.Handled = true;
        };
        SetPage(GameHead(), body, Muted("↑ ↓ et Entrée pour choisir · Ctrl + Espace pour réécouter"));
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () => input.Focus());
    }

    private void Answer(BlindSong? song)
    {
        if (_game?.Current is not { Done: false } round) return;
        round.Answer(song);
        if (round.Done) ShowAnswer();
        else { ShowRound(); PlayExcerpt(); }
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Space && Keyboard.Modifiers == ModifierKeys.Control && _game?.Current is { Done: false })
        {
            PlayExcerpt();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && _game is null)
        {
            Close();
            e.Handled = true;
        }
    }

    private UIElement StepBar(int step)
    {
        var bar = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1 };
        for (var i = 0; i < BlindTest.Steps.Length; i++)
        {
            var part = new StackPanel { Margin = new Thickness(i == 0 ? 0 : 3, 0, i == BlindTest.Steps.Length - 1 ? 0 : 3, 0) };
            part.Children.Add(new Border { Height = 6, CornerRadius = new CornerRadius(3), Background = i <= step ? Ink : Look("Rd.TintStrong", "BorderStrongBrush"), Margin = new Thickness(0, 0, 0, 6) });
            var text = i == step ? Text($"{BlindTest.Steps[i]} s", 12, FontWeights.SemiBold) : Muted($"{BlindTest.Steps[i]} s", 12);
            text.HorizontalAlignment = HorizontalAlignment.Center;
            part.Children.Add(text);
            bar.Children.Add(part);
        }
        return bar;
    }

    // ---- 3. The answer; the song goes on ----

    private void ShowAnswer()
    {
        var round = _game!.Current!;
        _playingChanged = null;
        _until = null;
        if (!_capture && _opened) { _media.Play(); SetPlaying(true); }

        var body = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 34, 0, 0) };
        body.Children.Add(Cover(round.Song, 220, 14));
        body.Children.Add(Centred(Text(round.Song.Title, 24, FontWeights.Bold), 20));
        body.Children.Add(Centred(Muted(round.Song.Artist, 16), 2));
        var result = Centred(Text(round.ResultText, 18, FontWeights.SemiBold), 16);
        if (round.Points > 0) result.Foreground = Good;
        body.Children.Add(result);
        var last = _game.Index == _game.Rounds.Count - 1;
        var next = Main(last ? "Voir le résultat" : "Morceau suivant", () =>
        {
            Hush();
            _game.Next();
            if (_game.Over) ShowEnd(); else StartRound();
        });
        next.IsDefault = true;
        SetPage(GameHead(), body, Sides(new TextBlock(), next));
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () => next.Focus());
    }

    // ---- 4. The end ----

    private void ShowEnd()
    {
        Hush();
        var game = _game!;
        var record = Text("", 15, FontWeights.SemiBold);
        if (!game.Over) record.Text = "Partie arrêtée";
        else if (game.Rounds.Count > 0)
        {
            var best = BlindTest.Record(_results.GetAll(), _playedSource, _playedHard, game.Rounds.Count);
            if (!_capture) _results.Add(new BlindTestResult(DateTime.Now, _playedSource, _playedHard, game.Rounds.Count, game.Score));
            if (best is { } b && game.Score > b) { record.Text = "Nouveau record"; record.Foreground = Good; }
            else if (best is { } old) record.Text = $"Ton record : {old}";
        }
        var played = game.Played.ToList();

        var score = new TextBlock { Foreground = Ink };
        score.Inlines.Add(new Run(game.Score.ToString()) { FontSize = 52, FontWeight = FontWeights.Bold });
        score.Inlines.Add(new Run($" sur {(game.Over ? game.MaxScore : played.Count * BlindTest.Points[0])}") { FontSize = 20, FontWeight = FontWeights.SemiBold });
        var titles = new StackPanel();
        titles.Children.Add(Muted($"Blind test · {_playedName}" + (_playedHard ? " · difficile" : "")));
        titles.Children.Add(score);
        record.VerticalAlignment = VerticalAlignment.Bottom;
        record.Margin = new Thickness(0, 0, 0, 10);

        var list = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2, VerticalAlignment = VerticalAlignment.Top };
        if (played.Count == 0) list.Children.Add(Muted("Aucun de ces morceaux n'a pu être lu."));
        var glyphs = new List<(int Id, System.Windows.Shapes.Path Glyph, Button Row, string Name)>();
        for (var i = 0; i < played.Count; i++)
        {
            var round = played[i];
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 8, 0) };
            text.Children.Add(Trimmed(Text(round.Song.Title, 15)));
            text.Children.Add(Trimmed(Muted($"{round.Song.Artist} · {round.ShortText}", 13)));
            var points = Text(round.Points.ToString(), 14, FontWeights.SemiBold);
            points.VerticalAlignment = VerticalAlignment.Center;
            var glyph = new System.Windows.Shapes.Path { Stroke = Ink, StrokeThickness = 1.6, StrokeLineJoin = PenLineJoin.Round, Width = 14, Height = 16, Stretch = Stretch.Uniform, Margin = new Thickness(14, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center };
            var line = new DockPanel { Width = 350 };
            DockPanel.SetDock(glyph, Dock.Right);
            DockPanel.SetDock(points, Dock.Right);
            var cover = Cover(round.Song, 36, 7);
            DockPanel.SetDock(cover, Dock.Left);
            foreach (var part in new UIElement[] { glyph, points, cover, text }) line.Children.Add(part);
            var row = Shaped(line, Brushes.Transparent, null, 8, () =>
            {
                if (_playing && _heardId == round.Song.Id) { Hush(); return; }
                _until = null;
                if (_heardId == round.Song.Id && _opened) { _media.Play(); SetPlaying(true); }
                else { Hush(); Load(round.Song); PlayFromStart(); _playingChanged?.Invoke(); }
            });
            row.Padding = new Thickness(6);
            row.Margin = new Thickness(i % 2 == 0 ? 0 : 10, 0, i % 2 == 0 ? 10 : 0, 4);
            glyphs.Add((round.Song.Id, glyph, row, round.Song.Title));
            list.Children.Add(row);
        }
        void ShowPlaying()
        {
            foreach (var (id, glyph, row, name) in glyphs)
            {
                var on = _playing && _heardId == id;
                glyph.Data = Geometry.Parse(on ? "M1,1 V15 M9,1 V15" : "M1,1 L13,8 L1,15 Z");
                AutomationProperties.SetName(row, on ? $"Arrêter {name}" : $"Écouter {name}");
            }
        }
        _playingChanged = ShowPlaying;
        ShowPlaying();
        SetPage(Sides(titles, record), list, Sides(new TextBlock(), Row(Second("Rejouer", () => { Hush(); ShowSetup(); }), Main("Terminer", Close))));
    }

    internal void ShowForCapture(string page)
    {
        if (page.Length == 0) return;
        _game = new BlindTestGame(BlindTest.Draw(_songs, new Random(3)), true);
        _playedName = "toute la bibliothèque";
        if (page == "End")
        {
            for (var i = 0; _game.Current is { } r; i++)
            {
                for (var step = 0; step < i % 6; step++) r.Pass();
                r.Answer(r.Song);
                _game.Next();
            }
            ShowEnd();
            return;
        }
        var round = _game.Current!;
        round.Pass();
        if (_songs.FirstOrDefault(s => s.ArtistKey == round.Song.ArtistKey && !s.SameTitle(round.Song)) is { } same) round.Answer(same);
        if (page == "Answer") { round.Answer(round.Song); ShowAnswer(); return; }
        ShowRound();
        if (_root.Child is Grid grid && grid.Children.OfType<ScrollViewer>().First().Content is StackPanel body)
            body.Children.OfType<TextBox>().First().Text = round.Song.Title[..Math.Min(2, round.Song.Title.Length)];
    }

    // ---- Pieces, in the two looks ----

    private Brush Look(string nouveau, string classic) => _style.Brush(nouveau) ?? (Brush)Application.Current.FindResource(classic);
    private Brush Ink => Look("Rd.Ink", "TextBrush");
    private static readonly Brush Good = Frozen(Color.FromRgb(0x8F, 0xE0, 0xB0));

    private static Brush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private void SetPage(UIElement head, UIElement body, UIElement foot)
    {
        var page = new Grid { Margin = new Thickness(40, 28, 40, 26) };
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        page.RowDefinitions.Add(new RowDefinition());
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        page.Children.Add(head);
        var scroll = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0, 14, 0, 14), Focusable = false };
        Grid.SetRow(scroll, 1);
        page.Children.Add(scroll);
        Grid.SetRow(foot, 2);
        page.Children.Add(foot);
        _root.Child = page;
    }

    private TextBlock Text(string text, double size, FontWeight? weight = null) =>
        new() { Text = text, FontSize = size, FontWeight = weight ?? FontWeights.Normal, Foreground = Ink, VerticalAlignment = VerticalAlignment.Center };

    private TextBlock Muted(string text, double size = 14) =>
        new() { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap, Foreground = Look("Rd.InkMuted", "TextMutedBrush") };

    private TextBlock Heading(string text) => Text(text, 26, FontWeights.Bold);

    private TextBlock Label(string text)
    {
        var label = Text(text, 15, FontWeights.SemiBold);
        label.Margin = new Thickness(0, 14, 0, 8);
        return label;
    }

    private static TextBlock Trimmed(TextBlock text)
    {
        text.TextWrapping = TextWrapping.NoWrap;
        text.TextTrimming = TextTrimming.CharacterEllipsis;
        return text;
    }

    private static TextBlock Centred(TextBlock text, double above)
    {
        text.TextAlignment = TextAlignment.Center;
        text.TextWrapping = TextWrapping.Wrap;
        text.Margin = new Thickness(0, above, 0, 0);
        return text;
    }

    private static StackPanel Row(params UIElement[] parts)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var part in parts) row.Children.Add(part);
        return row;
    }

    private static DockPanel Sides(UIElement left, UIElement right, Thickness margin = default)
    {
        var sides = new DockPanel { Margin = margin };
        DockPanel.SetDock(right, Dock.Right);
        sides.Children.Add(right);
        sides.Children.Add(left);
        return sides;
    }

    private FrameworkElement Cover(BlindSong song, double size, double radius)
    {
        var fallback = _style.IsNew ? _style.Brush("Rd.Music.CoverFallback") : null;
        var cover = new Border { Width = size, Height = size, CornerRadius = new CornerRadius(radius), Background = fallback ?? Look("Rd.Tint", "Surface2Brush"), HorizontalAlignment = HorizontalAlignment.Center };
        if (fallback is null) cover.Child = new TextBlock { Text = "♪", FontSize = size / 2.4, Foreground = Look("Rd.InkMuted", "TextMutedBrush"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        if (_tracks[song.Id].CoverImagePath is { Length: > 0 } path) _ = Load();
        return cover;

        async Task Load()
        {
            // The picture arrives a moment later; an unreadable one leaves the square as it is.
            var picture = await Task.Run(() => { try { return ReferencesView.DecodeFile(MediaStorage.ResolveFullPath(path), (int)size * 3); } catch (Exception ex) when (ex is IOException or NotSupportedException or ArgumentException) { return null; } });
            if (picture is null) return;
            cover.Child = null;
            // A YouTube thumbnail is 16:9 with the art in its middle: cropped to a square.
            cover.Background = new ImageBrush(picture) { Stretch = Stretch.UniformToFill };
        }
    }

    private Button Chip(string text, bool on, Action click)
    {
        var chip = Shaped(new TextBlock { Text = text, FontSize = 14, Foreground = on ? Look("Rd.OnAccent", "TextBrush") : Ink },
            on ? Look("Rd.ChipSelectedBg", "AccentSoftBrush") : Look("Rd.Tint", "Surface2Brush"), on ? null : Look("Rd.Line", "BorderStrongBrush"), _style.IsNew ? 18 : 8, click);
        chip.Height = 36;
        chip.Padding = new Thickness(15, 0, 15, 0);
        chip.Margin = new Thickness(0, 0, 8, 8);
        AutomationProperties.SetName(chip, text);
        AutomationProperties.SetItemStatus(chip, on ? "choisi" : "");
        return chip;
    }

    private Button Big(string text, Brush background, Brush ink, Brush? line, Action click)
    {
        var button = Shaped(new TextBlock { Text = text, FontSize = 16, FontWeight = FontWeights.SemiBold, Foreground = ink }, background, line, _style.IsNew ? 24 : 8, click);
        button.Height = 48;
        button.Padding = new Thickness(26, 0, 26, 0);
        button.Margin = new Thickness(10, 0, 0, 0);
        AutomationProperties.SetName(button, text);
        return button;
    }

    private Button Main(string text, Action click) => Big(text, Look("Rd.Music.PlayBg", "AccentBrush"), _style.IsNew ? Look("Rd.Music.PlayInk", "TextBrush") : Brushes.White, null, click);
    private Button Second(string text, Action click) => Big(text, Brushes.Transparent, Ink, Look("Rd.InkMuted", "BorderStrongBrush"), click);

    private Button Link(string text, Action click)
    {
        var link = Shaped(new TextBlock { Text = text, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Look("Rd.AccentText", "AccentBrush") }, Brushes.Transparent, null, 8, click);
        link.Height = 36;
        link.Padding = new Thickness(12, 0, 12, 0);
        link.Margin = new Thickness(10, 0, -12, 0);
        AutomationProperties.SetName(link, text);
        return link;
    }

    private TextBox Field(string hint)
    {
        var field = new TextBox
        {
            FontSize = 16, Height = 46, Padding = new Thickness(12, 0, 12, 0), VerticalContentAlignment = VerticalAlignment.Center,
            Background = Look("Rd.Field", "Surface2Brush"), Foreground = Ink, CaretBrush = Ink, BorderBrush = Look("Rd.InkMuted", "AccentBrush"),
        };
        TextHint.SetText(field, hint);
        AutomationProperties.SetName(field, hint);
        return field;
    }

    // A rounded button: hovering and the keyboard's focus show on it, whatever its colours.
    private static Button Shaped(UIElement content, Brush background, Brush? line, double radius, Action click)
    {
        var button = new Button { Content = content, Background = background, BorderBrush = line ?? Brushes.Transparent, BorderThickness = new Thickness(1), Cursor = Cursors.Hand, Template = Template(radius) };
        button.Click += (_, _) => click();
        return button;
    }

    private static readonly Dictionary<double, ControlTemplate> Templates = [];

    private static ControlTemplate Template(double radius)
    {
        if (Templates.TryGetValue(radius, out var known)) return known;
        var content = new FrameworkElementFactory(typeof(ContentPresenter));
        content.SetValue(HorizontalAlignmentProperty, new TemplateBindingExtension(HorizontalContentAlignmentProperty));
        content.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        content.SetValue(MarginProperty, new TemplateBindingExtension(PaddingProperty));
        var veil = new FrameworkElementFactory(typeof(Border), "Veil");
        veil.SetValue(Border.CornerRadiusProperty, new CornerRadius(radius));
        veil.SetValue(Border.BackgroundProperty, Frozen(Color.FromRgb(0x80, 0x80, 0x80)));
        veil.SetValue(OpacityProperty, 0.0);
        var layers = new FrameworkElementFactory(typeof(Grid));
        layers.AppendChild(veil);
        layers.AppendChild(content);
        var border = new FrameworkElementFactory(typeof(Border), "Bg");
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(radius));
        border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(BackgroundProperty));
        border.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(BorderBrushProperty));
        border.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(BorderThicknessProperty));
        border.AppendChild(layers);
        var template = new ControlTemplate(typeof(Button)) { VisualTree = border };
        void When(DependencyProperty property, bool value, DependencyProperty set, object to, string target)
        {
            var trigger = new Trigger { Property = property, Value = value };
            trigger.Setters.Add(new Setter(set, to, target));
            template.Triggers.Add(trigger);
        }
        When(IsMouseOverProperty, true, OpacityProperty, 0.22, "Veil");
        When(IsKeyboardFocusedProperty, true, OpacityProperty, 0.22, "Veil");
        When(IsEnabledProperty, false, OpacityProperty, 0.4, "Bg");
        return Templates[radius] = template;
    }

    // « Mode difficile »: an on/off switch.
    private ControlTemplate SwitchTemplate()
    {
        var knob = new FrameworkElementFactory(typeof(Border), "Knob");
        knob.SetValue(WidthProperty, 20.0);
        knob.SetValue(HeightProperty, 20.0);
        knob.SetValue(MarginProperty, new Thickness(4));
        knob.SetValue(Border.CornerRadiusProperty, new CornerRadius(10));
        knob.SetValue(Border.BackgroundProperty, Ink);
        knob.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Left);
        var track = new FrameworkElementFactory(typeof(Border), "Track");
        track.SetValue(WidthProperty, 48.0);
        track.SetValue(HeightProperty, 28.0);
        track.SetValue(Border.CornerRadiusProperty, new CornerRadius(14));
        track.SetValue(Border.BackgroundProperty, Look("Rd.TintStrong", "BorderStrongBrush"));
        track.AppendChild(knob);
        var template = new ControlTemplate(typeof(CheckBox)) { VisualTree = track };
        var on = new Trigger { Property = System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, Value = true };
        on.Setters.Add(new Setter(HorizontalAlignmentProperty, HorizontalAlignment.Right, "Knob"));
        on.Setters.Add(new Setter(Border.BackgroundProperty, Look("Rd.Accent", "AccentBrush"), "Track"));
        template.Triggers.Add(on);
        return template;
    }
}
