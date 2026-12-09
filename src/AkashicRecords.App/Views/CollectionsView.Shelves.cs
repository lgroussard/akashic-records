using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using AkashicRecords.Domain;
using AkashicRecords.Infrastructure.Persistence;

namespace AkashicRecords.App.Views;

// « Style de l'app » = Nouveau: Collections as a dark screening room (Themes\Redesign\Collections.*). On top, « Ce soir »:
// the day's pick of the « À voir » list (the Film du jour) over its own poster; below, one shelf per tier with the posters
// in a row. The fiche, the add dialog and the watchlist are the classic ones, in the section's colours. Classique never
// runs any of this: it keeps the tier bands exactly as they were.
public partial class CollectionsView
{
    private readonly Themes.SectionStyler _styler;

    /// <summary>The screening room paints its own translucent page in Nouveau (MainWindow drops its backdrop).</summary>
    public bool OwnsPage => _styler.IsNew;

    private const double PosterWidth = 120, PosterHeight = 176;

    /// <summary>« Style de l'app » or « Thème » changed: restyles the open screen at once.</summary>
    public void ApplyAppStyle()
    {
        if (!_styler.Apply()) return;
        RefreshArtworks();
        if (WatchlistRoot.Visibility == Visibility.Visible) RefreshWatchlist();
        if (WishRoot.Visibility == Visibility.Visible) RefreshWishes();
        if (_selectedFilm is { } open) ApplyTierPillSelection(FicheTierPillsPanel, open.Tier);
    }

    private static string CategoryNoun(ArtworkCategory category, int count) => category switch
    {
        ArtworkCategory.Film or ArtworkCategory.FilmAnimation => count > 1 ? "films" : "film",
        ArtworkCategory.TvSeries => count > 1 ? "séries" : "série",
        ArtworkCategory.Livre => count > 1 ? "livres" : "livre",
        ArtworkCategory.VideoGame => count > 1 ? "jeux" : "jeu",
        _ => count > 1 ? "œuvres" : "œuvre",
    };

    // ------------------------------------------------------------------ shelves

    private void RenderShelves(IReadOnlyList<Artwork> films, IReadOnlyDictionary<int, int> observationCounts)
    {
        ShelvesPanel.Children.Clear();
        foreach (var tier in TierOrder)
        {
            var works = films.Where(f => f.Tier == tier).ToList();
            var shelf = new StackPanel { Margin = new Thickness(0, 0, 0, 22) };

            var header = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
            var name = new TextBlock
            {
                Text = tier.ToString(),
                FontSize = 30,
                VerticalAlignment = VerticalAlignment.Bottom,
            };
            name.SetResourceReference(TextBlock.FontFamilyProperty, "Rd.Font.Display");
            name.SetResourceReference(TextBlock.FontStretchProperty, "Rd.Font.DisplayStretch");
            name.SetResourceReference(TextBlock.ForegroundProperty, $"Rd.Coll.Tier{tier}");
            header.Children.Add(name);
            if (tier == Tier.D)
            {
                // As in Classique, D keeps its name beside the letter: « Nostalgie ».
                var nostalgia = new TextBlock
                {
                    Text = "Nostalgie",
                    FontSize = 13,
                    FontWeight = FontWeights.SemiBold,
                    Margin = new Thickness(10, 0, 0, 6),
                    VerticalAlignment = VerticalAlignment.Bottom,
                };
                nostalgia.SetResourceReference(TextBlock.ForegroundProperty, $"Rd.Coll.Tier{tier}");
                header.Children.Add(nostalgia);
            }
            var count = new TextBlock
            {
                Text = $"{works.Count} {CategoryNoun(_selectedCategory, works.Count)}",
                FontSize = 12,
                Margin = new Thickness(12, 0, 0, 7),
                VerticalAlignment = VerticalAlignment.Bottom,
            };
            count.SetResourceReference(TextBlock.ForegroundProperty, "Rd.InkFaint");
            header.Children.Add(count);
            shelf.Children.Add(header);

            var row = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (var film in works) row.Children.Add(BuildPoster(film, observationCounts));
            row.Children.Add(BuildAddPoster(tier));
            var scroll = new ScrollViewer
            {
                Content = row,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Focusable = false,
                PanningMode = PanningMode.HorizontalOnly,
                Padding = new Thickness(0, 0, 0, 8),
            };
            if (TryFindResource("ThinHorizontalScrollBarStyle") is Style thin)
                scroll.Resources[typeof(System.Windows.Controls.Primitives.ScrollBar)] = thin;
            // The wheel scrolls the page; Shift + wheel (or a tilt wheel, see HookHorizontalWheel) scrolls the shelf.
            scroll.PreviewMouseWheel += (_, e) =>
            {
                e.Handled = true;
                if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) scroll.ScrollToHorizontalOffset(scroll.HorizontalOffset - e.Delta);
                else ShelvesScroll.ScrollToVerticalOffset(ShelvesScroll.VerticalOffset - e.Delta);
            };
            shelf.Children.Add(scroll);
            ShelvesPanel.Children.Add(shelf);
        }
    }

    // The largest size from max down to min at which the text's longest word fits the width.
    private static double FitLongestWord(TextBlock block, double width, double max, double min)
    {
        var typeface = new Typeface(block.FontFamily, block.FontStyle, block.FontWeight, block.FontStretch);
        var dpi = VisualTreeHelper.GetDpi(block).PixelsPerDip;
        var widest = block.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(word => new FormattedText(word, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, max, Brushes.Black, dpi).Width)
            .DefaultIfEmpty(0).Max();
        return widest <= width ? max : Math.Max(min, Math.Floor(max * width / widest));
    }

    // A poster: the cover large, the title under it, its observation count when it has some (no overall score).
    private Button BuildPoster(Artwork film, IReadOnlyDictionary<int, int> observationCounts)
    {
        var cover = new Border
        {
            Width = PosterWidth,
            Height = PosterHeight,
            CornerRadius = new CornerRadius(5),
        };
        if (film.CoverImagePath is { } path)
        {
            try { cover.Background = new ImageBrush(LoadImage(MediaStorage.ResolveFullPath(path))) { Stretch = Stretch.UniformToFill }; }
            catch { cover.SetResourceReference(Border.BackgroundProperty, "Rd.Coll.PosterFallback"); }
        }
        else
        {
            cover.SetResourceReference(Border.BackgroundProperty, "Rd.Coll.PosterFallback");
            var initial = new TextBlock
            {
                Text = film.Title.Length > 0 ? film.Title.ToUpper(CultureInfo.CurrentCulture) : "?",
                FontSize = 20,
                // Lines break between words only; a word too long even at the smallest size ends in « … ».
                TextWrapping = TextWrapping.WrapWithOverflow,
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextAlignment = TextAlignment.Center,
                Margin = new Thickness(10),
                VerticalAlignment = VerticalAlignment.Center,
            };
            initial.SetResourceReference(TextBlock.FontFamilyProperty, "Rd.Font.Display");
            initial.SetResourceReference(TextBlock.ForegroundProperty, "Rd.InkMuted");
            // The font (a token) is known once in the tree: shrink until the longest word fits the poster's width.
            initial.Loaded += (_, _) => initial.FontSize = FitLongestWord(initial, PosterWidth - 20, 20, 12);
            cover.Child = initial;
        }

        var outline = new Border
        {
            Child = cover,
            BorderThickness = new Thickness(2),
            BorderBrush = Brushes.Transparent,
            CornerRadius = new CornerRadius(7),
        };

        var title = new Emoji.Wpf.TextBlock
        {
            Text = film.Title,
            FontSize = 12.5,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(2, 6, 2, 0),
        };
        title.SetResourceReference(TextBlock.ForegroundProperty, "Rd.InkSoft");
        var stack = new StackPanel { Width = PosterWidth + 4 };
        stack.Children.Add(outline);
        stack.Children.Add(title);

        var badges = new List<string>();
        if (observationCounts.TryGetValue(film.Id, out var obsCount) && obsCount > 0) badges.Add($"{obsCount} obs.");
        if (badges.Count > 0)
        {
            var meta = new TextBlock { Text = string.Join("  ·  ", badges), FontSize = 12, Margin = new Thickness(2, 2, 2, 0) };
            meta.SetResourceReference(TextBlock.ForegroundProperty, "Rd.InkFaint");
            stack.Children.Add(meta);
        }

        var poster = new Button
        {
            Content = stack,
            Margin = new Thickness(0, 0, 12, 0),
            Cursor = Cursors.Hand,
            Template = PlainButtonTemplate(),
            ToolTip = film.Title,
        };
        poster.MouseEnter += (_, _) => outline.SetResourceReference(Border.BorderBrushProperty, "Rd.Accent");
        poster.MouseLeave += (_, _) => outline.BorderBrush = Brushes.Transparent;
        poster.Click += (_, _) => OpenFiche(film);
        var menu = BuildItemContextMenu(film);
        _styler.Follow(menu);
        poster.ContextMenu = menu;
        return poster;
    }

    // The end of a shelf: an empty frame that adds a work straight into this tier.
    private Button BuildAddPoster(Tier tier)
    {
        var plus = new TextBlock
        {
            Text = "＋",
            FontSize = 26,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        plus.SetResourceReference(TextBlock.ForegroundProperty, "Rd.InkFaint");
        var frame = new Border
        {
            Width = PosterWidth,
            Height = PosterHeight,
            CornerRadius = new CornerRadius(5),
            BorderThickness = new Thickness(1.5),
            Margin = new Thickness(2),
            Child = plus,
        };
        frame.SetResourceReference(Border.BorderBrushProperty, "Rd.Line");
        var button = new Button
        {
            Content = frame,
            Cursor = Cursors.Hand,
            Template = PlainButtonTemplate(),
            ToolTip = $"Ajouter une œuvre en {tier}",
            VerticalAlignment = VerticalAlignment.Top,
        };
        button.MouseEnter += (_, _) => frame.SetResourceReference(Border.BorderBrushProperty, "Rd.Accent");
        button.MouseLeave += (_, _) => frame.SetResourceReference(Border.BorderBrushProperty, "Rd.Line");
        button.Click += (_, _) => OpenAddModal(tier);
        return button;
    }

    private static ControlTemplate PlainButtonTemplate()
    {
        var template = new ControlTemplate(typeof(Button));
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        template.VisualTree = presenter;
        return template;
    }

    // ------------------------------------------------------------------ « Ce soir »

    // The day's pick: the same rule as the Film du jour widget and the phone's « Ce soir » (TonightPick), with this
    // PC's shift of the day shared with the widget's ↻ (FilmPicks).
    // Saves the day's shift at once after « Autre chose » (as the widget's ↻ does): the same AppConfig as MainWindow's.
    private readonly AkashicRecords.Infrastructure.Configuration.ConfigService _configService = new();

    private WatchlistItem? TonightsPick(WatchlistCategory category) =>
        FilmPicks.Pick(_watchlistRepository, category, _config);

    /// <summary>
    /// The « Nouveau » header, the same on every tab: Films / Films d'animation / Séries / Anime show « Ce soir » of their
    /// kind from « À voir », « À voir » itself any kind; Livres and « À lire » the pick of « À lire », Jeux vidéo and
    /// « À jouer » that of « À jouer », « À acheter » its « Envie du moment ». An empty list: its name and a short line;
    /// a ranked list with nothing to pick: its name alone. Classique keeps its plain header (nothing here).
    /// </summary>
    private void RenderHero()
    {
        HeroHost.Child = null;
        if (!_styler.IsNew) return;
        if (WatchlistRoot.Visibility == Visibility.Visible)
        {
            if (FilmPicks.PickAny(_watchlistRepository, _config) is { } any) RenderWatchHero(any, onList: true);
            else RenderEmptyHero("Ce soir", "Ajoute un film, une série ou un anime ci-dessous, il apparaîtra ici.");
            return;
        }
        if (_wishList is { } list && WishRoot.Visibility == Visibility.Visible)
        {
            if (WishPick(list) is { } wish) RenderWishHero(wish, onList: true);
            else RenderEmptyHero(WishLists.PickKicker(list), $"Ajoute {WishNoun(list)} ci-dessous, {(list is WishLists.Read or WishLists.Play ? "il" : "elle")} apparaîtra ici.");
            return;
        }
        if (WatchlistItem.ForArtworkCategory(_selectedCategory) is { } kind && TonightsPick(kind) is { } pick)
        {
            RenderWatchHero(pick, onList: false);
            return;
        }
        if (WishLists.ForArtworkCategory(_selectedCategory) is { } wishList && WishPick(wishList) is { } next)
        {
            RenderWishHero(next, onList: false);
            return;
        }

        // No pick: just the section's name, where the hero would be.
        var title = new TextBlock
        {
            Text = CategoryLabels[_selectedCategory].ToUpper(CultureInfo.CurrentCulture),
            FontSize = 44,
            Margin = new Thickness(34, 22, 34, 0),
        };
        title.SetResourceReference(TextBlock.FontFamilyProperty, "Rd.Font.Display");
        title.SetResourceReference(TextBlock.FontStretchProperty, "Rd.Font.DisplayStretch");
        title.SetResourceReference(TextBlock.ForegroundProperty, "Rd.Ink");
        HeroHost.Child = title;
    }

    private void RenderWatchHero(WatchlistItem pick, bool onList)
    {
        var buttons = new List<Button>();
        if (!onList)
        {
            var open = new Button { Content = "Ouvrir la liste À voir", Style = (Style)StyleRoot.FindResource("Coll.HeroButton") };
            open.Click += (_, _) => ShowList(WatchlistTab);
            buttons.Add(open);
        }
        // Seen tonight: straight into Collections from here.
        buttons.Add(WatchedButton(pick, "Coll.HeroButton"));
        // « Autre chose »: the next pick for today on this PC, the same shift as the desktop widget's ↻ (FilmPicks), saved
        // at once as ↻ does. Not with a single item to pick from (nothing else to show), as on the phone.
        var pool = onList ? _watchlistRepository.GetAll().Count : _watchlistRepository.GetByCategory(pick.Category).Count;
        if (pool > 1)
        {
            var other = new Button { Content = "Autre chose", Style = (Style)StyleRoot.FindResource("Coll.HeroButton") };
            other.Click += (_, _) => { FilmPicks.Next(_config); _configService.Save(_config); RenderHero(); };
            buttons.Add(other);
        }
        var since = pick.AddedAt.ToString("MMMM yyyy", CultureInfo.CurrentCulture);
        HeroHost.Child = BuildHero(pick.CoverImagePath, "Ce soir", pick.Title,
            $"{WatchlistItem.Label(pick.Category)} · dans ta liste « À voir » depuis {since}",
            pick.Priority switch
            {
                WatchPriority.NeedToWatch => "À voir absolument",
                WatchPriority.ShouldWatchSomeday => "À voir un jour",
                _ => "Envie de voir",
            }, buttons);
    }

    private void RenderWishHero(WishItem pick, bool onList)
    {
        var buttons = new List<Button>();
        if (!onList)
        {
            var open = new Button { Content = $"Ouvrir la liste {WishLists.Label(pick.List)}", Style = (Style)StyleRoot.FindResource("Coll.HeroButton") };
            open.Click += (_, _) => ShowList(WishTab(pick.List));
            buttons.Add(open);
        }
        buttons.Add(WishDoneButton(pick, "Coll.HeroButton"));
        if (_wishRepository.GetByList(pick.List).Count > 1) // as above: hidden with one item, saved at once
        {
            var other = new Button { Content = "Autre chose", Style = (Style)StyleRoot.FindResource("Coll.HeroButton") };
            other.Click += (_, _) => { NextWishPick(pick.List); _configService.Save(_config); RenderHero(); };
            buttons.Add(other);
        }
        var since = DateTime.TryParse(pick.CreatedAt, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at)
            ? $" depuis {at.ToString("MMMM yyyy", CultureInfo.CurrentCulture)}" : "";
        var where = pick.List == WishLists.Buy ? "dans « À acheter »" : $"dans ta liste « {WishLists.Label(pick.List)} »";
        HeroHost.Child = BuildHero(pick.CoverImagePath, WishLists.PickKicker(pick.List), pick.Title,
            $"{WishLists.KindLabel(pick.Kind)} · {where}{since}", WishLists.PriorityLabel(pick.List, pick.Priority), buttons);
    }

    // An empty « Envies » list (mockup #3): its kicker, « Rien pour l'instant », what to do.
    private void RenderEmptyHero(string kicker, string line)
    {
        var text = new StackPanel { Margin = new Thickness(34, 24, 34, 26) };
        text.Children.Add(Kicker(kicker));
        var name = new TextBlock { Text = "RIEN POUR L'INSTANT", FontSize = 52, Margin = new Thickness(0, 2, 0, 8) };
        name.SetResourceReference(TextBlock.FontFamilyProperty, "Rd.Font.Display");
        name.SetResourceReference(TextBlock.FontStretchProperty, "Rd.Font.DisplayStretch");
        name.SetResourceReference(TextBlock.ForegroundProperty, "Rd.Ink");
        text.Children.Add(name);
        var meta = new TextBlock { Text = line, FontSize = 14 };
        meta.SetResourceReference(TextBlock.ForegroundProperty, "Rd.InkSoft");
        text.Children.Add(meta);
        var hero = new Grid { ClipToBounds = true };
        hero.SetResourceReference(Panel.BackgroundProperty, "Rd.Coll.HeroBg");
        var fade = new Border();
        fade.SetResourceReference(Border.BackgroundProperty, "Rd.Coll.HeroFade");
        hero.Children.Add(fade);
        hero.Children.Add(text);
        HeroHost.Child = hero;
    }

    private static TextBlock Kicker(string text)
    {
        var kicker = new TextBlock { Text = text.ToUpper(CultureInfo.CurrentCulture), FontSize = 22 };
        kicker.SetResourceReference(TextBlock.FontFamilyProperty, "Rd.Font.Display");
        kicker.SetResourceReference(TextBlock.FontStretchProperty, "Rd.Font.DisplayStretch");
        kicker.SetResourceReference(TextBlock.ForegroundProperty, "Rd.AccentText");
        return kicker;
    }

    // The hero: the picture large over its own blurred copy, the kicker, the title in capitals, a line, the priority
    // chip and the buttons.
    private Grid BuildHero(string? coverPath, string kickerText, string titleText, string metaText, string priorityText, IEnumerable<Button> buttons)
    {
        var cover = coverPath is { } path ? TryLoad(MediaStorage.ResolveFullPath(path)) : null;
        var hero = new Grid { Height = 270, ClipToBounds = true };
        hero.SetResourceReference(Panel.BackgroundProperty, "Rd.Coll.HeroBg");
        if (cover is not null)
            hero.Children.Add(new Border
            {
                Background = new ImageBrush(cover) { Stretch = Stretch.UniformToFill, Opacity = 0.45 },
                Effect = new BlurEffect { Radius = 40 },
                Margin = new Thickness(-40),
            });
        var fade = new Border();
        fade.SetResourceReference(Border.BackgroundProperty, "Rd.Coll.HeroFade");
        hero.Children.Add(fade);

        // Poster, then the text in the width left (a horizontal StackPanel gave it unlimited width: a long title ran out).
        var content = new Grid { Margin = new Thickness(34, 26, 34, 26) };
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var poster = new Border
        {
            Width = 150,
            Height = 218,
            CornerRadius = new CornerRadius(6),
            Effect = new DropShadowEffect { BlurRadius = 36, ShadowDepth = 12, Direction = 270, Opacity = 0.6, Color = Colors.Black },
        };
        if (cover is not null)
        {
            poster.Background = new ImageBrush(cover) { Stretch = Stretch.UniformToFill };
            // The picture large, to zoom into.
            poster.Cursor = Cursors.Hand;
            poster.MouseLeftButtonUp += (_, _) => PhotoViewerWindow.OpenSingle(this, MediaStorage.ResolveFullPath(coverPath!));
        }
        else poster.SetResourceReference(Border.BackgroundProperty, "Rd.Coll.PosterFallback");
        content.Children.Add(poster);

        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(30, 0, 0, 0), MaxWidth = 900, HorizontalAlignment = HorizontalAlignment.Left };
        Grid.SetColumn(text, 1);
        text.Children.Add(Kicker(kickerText));
        // A long title (« Ushijima, l'usurier de l'ombre ») in a smaller size, on two lines at most, inside the hero.
        var nameSize = HeroTitleSize(titleText);
        var name = new Emoji.Wpf.TextBlock
        {
            Text = titleText.ToUpper(CultureInfo.CurrentCulture),
            FontSize = nameSize,
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
            LineHeight = nameSize * 1.05,
            MaxHeight = nameSize * 1.05 * (nameSize >= 62 ? 1 : 2) + 2,
            Margin = new Thickness(0, 2, 0, 6),
        };
        name.SetResourceReference(TextBlock.FontFamilyProperty, "Rd.Font.Display");
        name.SetResourceReference(TextBlock.FontStretchProperty, "Rd.Font.DisplayStretch");
        name.SetResourceReference(TextBlock.ForegroundProperty, "Rd.Ink");
        text.Children.Add(name);
        var meta = new TextBlock { Text = metaText, FontSize = 14 };
        meta.SetResourceReference(TextBlock.ForegroundProperty, "Rd.InkSoft");
        text.Children.Add(meta);

        var chips = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 14, 0, 0) };
        var priority = new Border
        {
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(12, 5, 12, 5),
            Margin = new Thickness(0, 0, 8, 0),
            Child = new TextBlock { Text = priorityText, FontSize = 13 },
        };
        priority.SetResourceReference(Border.BackgroundProperty, "Rd.Tint");
        ((TextBlock)priority.Child).SetResourceReference(TextBlock.ForegroundProperty, "Rd.TintInk");
        chips.Children.Add(priority);
        foreach (var button in buttons)
        {
            button.Margin = new Thickness(0, 0, 8, 0);
            chips.Children.Add(button);
        }
        text.Children.Add(chips);
        content.Children.Add(text);
        hero.Children.Add(content);
        return hero;
    }

    // The hero title's size: large for a short title (one line), smaller as it grows (two lines), so it stays in the
    // hero's 270 px with the kicker, the line under it and the buttons.
    private static double HeroTitleSize(string title) => title.Trim().Length switch { <= 16 => 62, <= 34 => 46, _ => 36 };

    private static ImageSource? TryLoad(string fullPath)
    {
        try { return LoadImage(fullPath); }
        catch { return null; }
    }
}
