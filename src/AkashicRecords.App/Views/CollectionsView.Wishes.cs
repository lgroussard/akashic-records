using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AkashicRecords.Domain;
using AkashicRecords.Infrastructure.Persistence;
using AkashicRecords.Infrastructure.Web;
using Microsoft.Win32;

namespace AkashicRecords.App.Views;

// Collections' « Envies » besides « À voir »: À lire, À jouer, À acheter (WishItem; mockups collections-listes #2–#4).
// Each list works like « À voir »: add a title with its kind and how much it is wanted, a picture, then « Lu ✓ » /
// « Joué ✓ » files it in a ranked list with a tier (the work keeps the picture), « Acheté ✓ » takes it off the list
// (a book, a manga or a BD can go on to « À lire »), ✕ puts it in the Akashic bin. Both looks: the rows are the same,
// Nouveau adds the hero on top (RenderHero), Classique keeps its plain header.
public partial class CollectionsView
{
    /// <summary>The « Envies » list open (WishLists.Read…), null on « À voir » and on the ranked lists.</summary>
    private string? _wishList;

    private static string WishSubtitle(string list) => list switch
    {
        WishLists.Read => "Livres, mangas et BD à lire — « Lu ✓ » les range dans Livres ou Anime/manga.",
        WishLists.Play => "Jeux vidéo et jeux de société à essayer — « Joué ✓ » les range dans Jeux vidéo.",
        _ => "Tes envies d'achat (les courses restent dans Quotidien) — « Acheté ✓ » les retire de la liste.",
    };

    private static string WishNoun(string list) => list switch { WishLists.Read => "un livre", WishLists.Play => "un jeu", _ => "une envie" };

    private void PrepareWishPickers(string list)
    {
        WishKindPicker.Items.Clear();
        foreach (var kind in WishLists.Kinds(list)) WishKindPicker.Items.Add(new ComboBoxItem { Content = WishLists.KindLabel(kind), Tag = kind });
        WishKindPicker.SelectedIndex = 0;
        WishPriorityPicker.Items.Clear();
        for (var p = 1; p <= 3; p++) WishPriorityPicker.Items.Add(new ComboBoxItem { Content = WishLists.PriorityLabel(list, p), Tag = p });
        WishPriorityPicker.SelectedIndex = 1;
        TextHint.SetText(WishTitleInput, list switch { WishLists.Play => "Titre du jeu", WishLists.Buy => "Ce que tu veux acheter", _ => "Titre à ajouter" });
    }

    private void WishTitleInput_OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        AddWishButton_OnClick(sender, e);
    }

    private async void AddWishButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_wishList is not { } list) return;
        var title = WishTitleInput.Text.Trim();
        if (title.Length == 0) return;
        if (!ConfirmDuplicate.Allows(_wishRepository.GetByList(list).Select(w => w.Title), title,
                $"« {title} » est déjà dans la liste {WishLists.Label(list)}. L'ajouter quand même ?")) return;

        var kind = (WishKindPicker.SelectedItem as ComboBoxItem)?.Tag as string ?? WishLists.Kinds(list)[0];
        var priority = (WishPriorityPicker.SelectedItem as ComboBoxItem)?.Tag as int? ?? 2;
        var item = new WishItem { List = list, Title = title, Kind = kind, Priority = priority };
        _wishRepository.Add(item);
        WishTitleInput.Clear();
        WishesChanged();

        // Its picture, looked up online at once (best effort, offline-safe), as « À voir » does.
        var result = await _imageSearchService.TryFindImageAsync(item.Title, WishSearchKind(item.Kind));
        if (result is null || _wishRepository.GetById(item.Id) is not { CoverImagePath: null }) return;
        var relative = _mediaStorage.ImportCoverFromBytes(result.Value.Data, result.Value.Extension);
        _wishRepository.UpdateCover(item.Id, relative);
        WishesChanged();
    }

    private static ImageSearchKind WishSearchKind(string kind) => kind switch
    {
        WishLists.Livre or WishLists.Bd or WishLists.Artbook => ImageSearchKind.Book,
        WishLists.Manga => ImageSearchKind.Anime,
        WishLists.JeuVideo or WishLists.Jeu => ImageSearchKind.VideoGame,
        _ => ImageSearchKind.Generic,
    };

    /// <summary>A list changed here: its rows again when it is open, the hero in any case (Livres / Jeux vidéo show a pick).</summary>
    private void WishesChanged()
    {
        if (WishRoot.Visibility == Visibility.Visible) RefreshWishes();
        else RenderHero();
    }

    private void RefreshWishes()
    {
        WishPanel.Children.Clear();
        if (_wishList is not { } list) return;
        var items = _wishRepository.GetByList(list);
        foreach (var item in items) WishPanel.Children.Add(BuildWishRow(item));
        if (items.Count == 0) WishPanel.Children.Add(EmptyListBox(list));
        RenderHero();
    }

    // « Ta liste « À jouer » est vide. » in a dashed frame (mockup #3), what « done » does under it.
    private FrameworkElement EmptyListBox(string list)
    {
        var text = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 26, 0, 26) };
        var first = new TextBlock { Text = $"Ta liste « {WishLists.Label(list)} » est vide.", FontSize = 14, HorizontalAlignment = HorizontalAlignment.Center };
        first.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        text.Children.Add(first);
        var second = new TextBlock
        {
            Text = list switch
            {
                WishLists.Read => "« Lu ✓ » sur un livre l'ajoute à Livres (ou Anime/manga) pour le classer.",
                WishLists.Play => "« Joué ✓ » sur un jeu l'ajoute à Jeux vidéo pour le classer.",
                _ => "« Acheté ✓ » retire l'envie de la liste ; un livre, un manga ou une BD peut passer dans « À lire ».",
            },
            FontSize = 12, Margin = new Thickness(0, 6, 0, 0), HorizontalAlignment = HorizontalAlignment.Center, TextWrapping = TextWrapping.Wrap,
        };
        second.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        text.Children.Add(second);
        var dashes = new System.Windows.Shapes.Rectangle { StrokeDashArray = new DoubleCollection([4, 3]), StrokeThickness = 1.5, RadiusX = 10, RadiusY = 10 };
        dashes.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "TextMutedBrush");
        return new Grid { Margin = new Thickness(0, 6, 0, 0), Children = { dashes, text } };
    }

    private FrameworkElement BuildWishRow(WishItem item)
    {
        var row = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var cover = new Border { Width = 56, Height = 80, CornerRadius = new CornerRadius(6, 6, 0, 0), Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
        cover.Background = item.CoverImagePath is { } path && TryLoad(MediaStorage.ResolveFullPath(path)) is { } image
            ? new ImageBrush(image) { Stretch = Stretch.UniformToFill }
            : (Brush)StyleRoot.FindResource("Surface3Brush");
        if (item.CoverImagePath is { } large)
        {
            // The picture large, to zoom into (every large picture view zooms and pans).
            cover.Cursor = Cursors.Hand;
            cover.ToolTip = "Ouvrir en grand";
            cover.MouseLeftButtonUp += (_, _) => PhotoViewerWindow.OpenSingle(this, MediaStorage.ResolveFullPath(large));
        }
        row.Children.Add(cover);

        var info = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        info.Children.Add(new Emoji.Wpf.TextBlock { Text = item.Title, Foreground = (Brush)StyleRoot.FindResource("TextBrush"), FontSize = 13, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
        info.Children.Add(KindPills.Pill(WishLists.KindLabel(item.Kind), item.Kind));
        Grid.SetColumn(info, 1);
        row.Children.Add(info);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var priority = new ComboBox { Width = 170, Margin = new Thickness(0, 0, 6, 0), Style = (Style)StyleRoot.FindResource("DarkComboBoxStyle") };
        for (var p = 1; p <= 3; p++) priority.Items.Add(WishLists.PriorityLabel(item.List, p));
        priority.SelectedIndex = Math.Clamp(item.Priority, 1, 3) - 1;
        priority.SelectionChanged += (_, _) =>
        {
            _wishRepository.UpdatePriority(item.Id, priority.SelectedIndex + 1);
            RenderHero(); // the pick of the day weighs the priority
        };
        actions.Children.Add(priority);

        var pictureWord = item.List == WishLists.Read ? "Couverture" : "Image";
        var coverButton = new Button
        {
            Content = item.CoverImagePath is null ? $"{pictureWord}…" : $"{pictureWord} ✓",
            Margin = new Thickness(0, 0, 6, 0),
            Style = (Style)StyleRoot.FindResource("SecondaryButtonStyle"),
        };
        var coverMenu = new ContextMenu();
        var fromFile = new MenuItem { Header = "Choisir une image…" };
        fromFile.Click += (_, _) =>
        {
            var dialog = new OpenFileDialog { Filter = "Image files|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp" };
            ProfileDialogs.Quiet(dialog);
            if (dialog.ShowDialog() != true) return;
            string relative;
            try { relative = _mediaStorage.ImportCover(dialog.FileName); }
            catch (Exception ex)
            {
                MessageBox.Show($"Impossible de copier cette image : {ex.Message}", pictureWord, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            ReplaceWishCover(item, relative);
        };
        coverMenu.Items.Add(fromFile);
        var online = new MenuItem { Header = "Chercher en ligne" };
        online.Click += async (_, _) =>
        {
            coverButton.IsEnabled = false;
            coverButton.Content = "Recherche…";
            try
            {
                var result = await _imageSearchService.TryFindImageAsync(item.Title, WishSearchKind(item.Kind));
                if (result is null)
                {
                    MessageBox.Show($"Aucune image trouvée pour « {item.Title} ». Vérifie l'orthographe du titre ou choisis une image.",
                        "Recherche en ligne", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }
                ReplaceWishCover(item, _mediaStorage.ImportCoverFromBytes(result.Value.Data, result.Value.Extension));
            }
            finally
            {
                coverButton.IsEnabled = true;
            }
        };
        coverMenu.Items.Add(online);
        _styler.Follow(coverMenu);
        coverButton.ContextMenu = coverMenu;
        coverButton.Click += (_, _) =>
        {
            coverMenu.PlacementTarget = coverButton;
            coverMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            coverMenu.IsOpen = true;
        };
        actions.Children.Add(coverButton);

        actions.Children.Add(WishDoneButton(item));

        var deleteButton = new Button { Content = "✕", Style = (Style)StyleRoot.FindResource("MiniButtonStyle"), ToolTip = "Retirer (corbeille Akashic)" };
        deleteButton.Click += (_, _) =>
        {
            if (!ConfirmDelete.ToBin($"Retirer « {item.Title} » de la liste {WishLists.Label(item.List)} ?", "WishItem", item.Id)) return;
            WishesChanged();
        };
        actions.Children.Add(deleteButton);

        Grid.SetColumn(actions, 2);
        row.Children.Add(actions);
        return row;
    }

    // The new picture first; the old file goes once the row points at the new one.
    private void ReplaceWishCover(WishItem item, string relative)
    {
        var old = item.CoverImagePath;
        _wishRepository.UpdateCover(item.Id, relative);
        item.CoverImagePath = relative;
        if (old is not null && old != relative) MediaStorage.DeleteFile(old);
        WishesChanged();
    }

    /// <summary>« Lu ✓ » / « Joué ✓ »: a menu of the tiers, then the item moves into its ranked list with its picture and
    /// the work's page opens. « Acheté ✓ »: off the list (to the bin, « Annuler » for a few seconds), or on to « À lire ».</summary>
    private Button WishDoneButton(WishItem item, string style = "SecondaryButtonStyle")
    {
        var button = new Button
        {
            Content = WishLists.DoneLabel(item.List),
            Margin = new Thickness(0, 0, 6, 0),
            Style = (Style)StyleRoot.FindResource(style),
        };
        if (WishLists.DoneCategory(item.List, item.Kind) is { } category)
        {
            button.ToolTip = $"Le ranger dans {CategoryLabels[category].ToLowerInvariant()}, avec son image";
            var menu = new ContextMenu();
            menu.Items.Add(new MenuItem { Header = "Quel tier ?", IsEnabled = false });
            foreach (var tier in Enum.GetValues<Tier>())
            {
                var entry = new MenuItem { Header = $"Tier {tier}" };
                entry.Click += (_, _) =>
                {
                    if (_wishRepository.MoveToCollections(item, tier) is not { } id)
                    {
                        // Already filed or removed on another device meanwhile: nothing added (no second work), the list catches up.
                        WishesChanged();
                        return;
                    }
                    ApplySearchResult(new SearchResult(SearchResultKind.Artwork, "Collections", item.Title, string.Empty, id, null, (int)category));
                };
                menu.Items.Add(entry);
            }
            _styler.Follow(menu);
            button.ContextMenu = menu;
            button.Click += (_, _) =>
            {
                menu.PlacementTarget = button;
                menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
                menu.IsOpen = true;
            };
            return button;
        }

        button.ToolTip = "Acheté : le retirer de la liste";
        button.Click += (_, _) =>
        {
            if (WishLists.OffersToRead(item.List, item.Kind)
                && MessageBox.Show($"« {item.Title} » est acheté. Le mettre dans « À lire » ?", "Acheté ✓",
                    MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.Yes) == MessageBoxResult.Yes)
            {
                _wishRepository.MoveToList(item.Id, WishLists.Read);
                UndoToast.Show($"« {item.Title} » est dans « À lire »", "Annuler", () =>
                {
                    _wishRepository.MoveToList(item.Id, WishLists.Buy);
                    WishesChanged();
                });
                WishesChanged();
                return;
            }
            new AkashicBin(new SqliteConnectionFactory()).Put("WishItem", item.Id);
            UndoToast.Show($"« {item.Title} » acheté · retiré de la liste", "Annuler", () =>
            {
                new AkashicBin(new SqliteConnectionFactory()).Restore("WishItem", item.Id);
                WishesChanged();
            });
            WishesChanged();
        };
        return button;
    }

    // ------------------------------------------------------------------ the day's pick of a list (« Autre chose »)

    private static string Today => DateTime.Today.ToString("yyyy-MM-dd");

    private int WishShift(string list) =>
        _config.WishPickShiftDay == Today && _config.WishPickShifts.TryGetValue(list, out var shift) ? shift : 0;

    private void NextWishPick(string list)
    {
        var next = WishShift(list) + 1;
        if (_config.WishPickShiftDay != Today)
        {
            _config.WishPickShifts.Clear();
            _config.WishPickShiftDay = Today;
        }
        _config.WishPickShifts[list] = next;
    }

    private WishItem? WishPick(string list) => WishLists.Pick(_wishRepository.GetByList(list), DateOnly.FromDateTime(DateTime.Today), WishShift(list));
}
