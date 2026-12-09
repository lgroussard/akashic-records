using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using AkashicRecords.Domain;
using AkashicRecords.Infrastructure.Configuration;
using AkashicRecords.Infrastructure.Persistence;
using Microsoft.Win32;

namespace AkashicRecords.App.Views;

// « Recueil de poésie »: the bookshelf, the open book, the poem page (Nouveau extras in JournauxView.Poesie.cs).
public partial class JournauxView
{
    // --- Recueil de poésie ---
    // A notebook, not a canvas: a sidebar (search + recueil filter + poem titles) and a single
    // poem "page" at a time, styled like verse rather than a plain form field.

    // A selectable row in the recueil filter list: either "All", "No recueil", or a real Recueil.
    private enum RecueilFilterKind { All, NoRecueil, Recueil }

    private sealed record RecueilFilterItem(string Title, Recueil? Recueil, RecueilFilterKind Kind);

    // The currently selected filter row (null while nothing meaningful is selected).
    private RecueilFilterItem? _selectedRecueilFilterItem;

    // The recueil whose cover asked for the inline rename bar; null while the bar is hidden.
    private int? _shelfManagedRecueilId;

    // Which of the three poetry panes is showing: the bookshelf (covers), an open book
    // (a recueil's poems), or the poem editor. The recueil currently open as a "book".
    private enum PoetryPane { Bookshelf, Book, Editor }
    private Recueil? _openRecueil;

    // A palette of gradient pairs for book spines, assigned deterministically by recueil id so a
    // given recueil always keeps the same colour. Each pair is (top, bottom) so the spine reads
    // darker at the head and lighter toward the foot, like the reference covers.
    private static readonly (string Top, string Bottom)[] CoverGradients =
    {
        ("#2E3E6B", "#5B8CFF"), // blue        - Amour
        ("#1E3A5F", "#2BD4EE"), // teal        - First poems
        ("#3E2B5C", "#8B5CF6"), // purple      - Nature
        ("#261C3F", "#5B3C8C"), // deep violet - Po sur
        ("#3A2B52", "#7B5AA6"), // mauve
        ("#5E2233", "#FF5B8C"), // rose
        ("#2B3A5E", "#5BA0FF"), // sky
        ("#1E4A3F", "#10B981"), // green
        ("#5E3A1E", "#F59E0B"), // amber
        ("#4A1E5E", "#F97316"), // orange
    };

    // A translucent brush for the "+ Nouveau recueil" card body; the dashed frame is drawn by
    // the DashedBorder control layered on top.
    private static readonly Brush DashedCardBackground = new SolidColorBrush(Color.FromRgb(0x1C, 0x1C, 0x34));

    // A tiled diagonal-line pattern used for the "Sans recueil" cover, so it reads as the
    // catch-all hatch rather than a real spine colour.
    private static readonly DrawingBrush HatchedPatternBrush = CreateHatchedPattern();

    private static DrawingBrush CreateHatchedPattern()
    {
        // Single-direction thin diagonals ("/"), tiling edge-to-edge like the mockup's catch-all
        // hatch, rather than a crosshatch grid. An absolute 12x12 Viewbox keeps each tile true-sized
        // so a lone line can't stretch into a giant wedge across the whole cover.
        var geometry = new GeometryGroup();
        geometry.Children.Add(new LineGeometry(new Point(0, 12), new Point(12, 0)));
        var drawing = new GeometryDrawing(
            null,
            new Pen(new SolidColorBrush(Color.FromRgb(0x6A, 0x6A, 0x99)), 1),
            geometry);
        // Tile a small 12x12 cell as an absolute pattern. Without an explicit Viewbox + absolute
        // mapping (defaulting to a single stretched tile) the lone diagonal blows up into one giant
        // wedge over the whole cover, which is exactly the bug this guards against.
        return new DrawingBrush(drawing)
        {
            TileMode = TileMode.Tile,
            Stretch = System.Windows.Media.Stretch.None,
            Viewbox = new Rect(0, 0, 12, 12),
            Viewport = new Rect(0, 0, 12, 12),
            ViewboxUnits = BrushMappingMode.Absolute,
            ViewportUnits = BrushMappingMode.Absolute,
        };
    }

    // View-model for a cover on the bookshelf. IsNewCard marks the "+ Nouveau recueil" card (routes the
    // click to the inline create panel); it is otherwise drawn exactly like a hatched cover, as poe3 does.
    // IsUnclassified italicises the title on the "Sans classement" catch-all cover, like the mockup's "Sans recueil".
    // NouveauLook: the « Encre de nuit » notebook (Poesie.xaml) — darker hinge, elastic band and gold rule, every title in
    // italic, and the action card as a dashed empty place without a hinge.
    private sealed record RecueilCoverItem(Recueil? Recueil, string Title, string PoemCountText, Brush CoverBrush, bool IsNewCard, bool IsUnclassified,
        bool NouveauLook = false)
    {
        // Every card carries the flush spine strip, including the hatch cards — poe3 draws them all alike.
        public System.Windows.Visibility SpineVisibility => NouveauLook && IsNewCard ? Visibility.Collapsed : Visibility.Visible;
        public Brush SpineBrush => NouveauLook ? SpineFor(CoverBrush) : ClassicSpineBrush;
        public System.Windows.FontStyle TitleFontStyle => IsUnclassified || NouveauLook ? FontStyles.Italic : FontStyles.Normal;
        public System.Windows.Visibility NotebookVisibility => NouveauLook && !IsNewCard ? Visibility.Visible : Visibility.Collapsed;
        public System.Windows.Visibility NewCardDashVisibility => NouveauLook && IsNewCard ? Visibility.Visible : Visibility.Collapsed;

        // Both per-cover chips (rename, delete) share one container and the same guard: the catch-all
        // must always be there to receive unassigned poems, and the "+ Nouveau recueil" card is an action, not a row.
        public System.Windows.Visibility ManageButtonVisibility =>
            IsNewCard || IsUnclassified ? Visibility.Collapsed : Visibility.Visible;
    }

    // View-model for a poem row inside the open-book sidebar. RecueilName is the anthology the
    // poem belongs to, shown as a muted subtitle ("Recueil : Amour") under the bold serif title,
    // exactly as poe8-book.png renders each row of the left list panel.
    // A mutable class, not a record: typing the title on the page renames the row beside it as one types,
    // and an immutable record has no way to signal that. Only Title moves, the rest of the row is fixed.
    private sealed class PoemCardItem : INotifyPropertyChanged
    {
        private string _title;
        private bool _isSelected;

        public PoemCardItem(Poem poem, string title, string recueilName, string preview)
        {
            Poem = poem;
            _title = title;
            RecueilName = recueilName;
            Preview = preview;
        }

        /// <summary>Nouveau: « 28 nov. · Loire », written by hand under the title.</summary>
        public string HandMeta => PoemHandMeta(Poem, RecueilName);

        /// <summary>The poem open on the page (Nouveau: the row's gold rule).</summary>
        public bool IsSelected
        {
            get => _isSelected;
            set
            {
                if (_isSelected == value) return;
                _isSelected = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
            }
        }

        public Poem Poem { get; }
        public string RecueilName { get; }
        public string Preview { get; }

        public string Title
        {
            get => _title;
            set
            {
                if (_title == value) return;
                _title = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Title)));
            }
        }

        // Bound by PoemRowTemplate — avoids StringFormat brace-escaping pitfalls in markup bindings.
        public string RecueilLabel => $"Recueil : {RecueilName}";

        public event PropertyChangedEventHandler? PropertyChanged;
    }

    private List<Poem> GetFilteredPoems()
    {
        var search = PoemSearchInput.Text.Trim();
        IEnumerable<Poem> poems = _poemRepository.GetAll();

        // "Recueil" narrows to that anthology; "No recueil" shows only standalone poems;
        // "All" leaves every poem (assigned and unassigned) in the list.
        switch (_selectedRecueilFilterItem?.Kind)
        {
            case RecueilFilterKind.Recueil:
                poems = poems.Where(p => p.RecueilId == _selectedRecueilFilterItem!.Recueil?.Id);
                break;
            case RecueilFilterKind.NoRecueil:
                poems = poems.Where(p => p.RecueilId is null);
                break;
        }

        poems = poems.Where(poem =>
            search.Length == 0 ||
            TextFold.Contains(poem.Title, search) ||
            TextFold.Contains(poem.Tags, search) ||
            TextFold.Contains(poem.Text, search));
        return OrderPoems(poems).ToList();
    }

    // The recueil id a selected poem should belong to, or null when the filter is "All"/"No recueil".
    private int? GetSelectedRecueilId() => _selectedRecueilFilterItem?.Recueil?.Id;

    private void RefreshPoetry()
    {
        EnsureUnclassifiedRecueil();
        RefreshRecueilFilterList();
        RefreshBookshelf();

        // If a poem was selected (e.g. restored or deep-linked), open straight to its editor.
        // The book must be opened first: the card list is fed by OpenRecueilBook/ShowStandalonePoems,
        // and the restore path used to jump to the page alone — leaving the spread's left column
        // bound to nothing, so a reopened session showed an empty book beside the poem.
        if (_selectedPoem is not null)
        {
            // Re-read after EnsureUnclassifiedRecueil may have just adopted this poem out of NULL, so the
            // fresh RecueilId — not the stale NULL the deep-link arrived with — decides which book opens.
            if (_poemRepository.GetById(_selectedPoem.Id) is { } fresh) _selectedPoem = fresh;

            _openRecueil = _selectedPoem.RecueilId is { } rid
                ? _recueilRepository.GetAll().FirstOrDefault(r => r.Id == rid)
                : null;
            if (_openRecueil is not null) OpenRecueilBook(_openRecueil);
            else ShowStandalonePoems();
            OpenPoemPage(_selectedPoem);
        }
        // A book (or the standalone list) left open without a page: back on this tab, show it again
        // rather than the shelf. Leaving a book for the shelf clears these fields first.
        else if (_openRecueil is not null
                 && _recueilRepository.GetAll().FirstOrDefault(r => r.Id == _openRecueil.Id) is { } openBook)
        {
            OpenRecueilBook(openBook);
        }
        else if (_poetryStandaloneActive)
        {
            OpenRecueilBook(GetUnclassifiedRecueil()); // the old « Sans recueil » list: its poems live in the catch-all
        }
        else
        {
            ShowPoetryPane(PoetryPane.Bookshelf);
        }
    }

    // The always-present "Sans classement" recueil that catches unclassified poems.
    private const string UnclassifiedTitle = "Sans classement";

    // The catch-all used to be named "Pas classé". A stored row still carrying that legacy title is
    // renamed in place, so the single catch-all is migrated instead of duplicated by the create below.
    // Idempotent: once renamed, the lookup above already finds it and the update never runs again.
    private const string LegacyUnclassifiedTitle = "Pas classé";

    // The catch-all is the OLDEST recueil carrying the reserved title. A second one (made before the title
    // was reserved, or brought by a sync from another device) is then an ordinary recueil: the user can
    // rename or delete it, and it never steals the catch-all's role because GetAll's order changed.
    private static Recueil? UnclassifiedIn(IEnumerable<Recueil> recueils) =>
        recueils.Where(r => r.Title == UnclassifiedTitle).MinBy(r => r.Id);

    private bool IsUnclassified(Recueil recueil) => UnclassifiedIn(_recueilRepository.GetAll())?.Id == recueil.Id;

    // The catch-all's title (and its old one) cannot be given to another recueil: a second "Sans classement"
    // reads as the catch-all while being an ordinary book. Compared without case or accents.
    private static bool IsReservedRecueilTitle(string title) =>
        TextFold.Fold(title.Trim()) == TextFold.Fold(UnclassifiedTitle) || TextFold.Fold(title.Trim()) == TextFold.Fold(LegacyUnclassifiedTitle);

    // Why a reserved title was refused. Callers put the input back first: the box takes the focus, and a
    // rename applied on LostFocus must not see the refused title a second time.
    private static void ShowReservedRecueilTitleMessage()
    {
        MessageBox.Show($"« {UnclassifiedTitle} » est réservé au recueil qui accueille les poèmes non classés. Choisis un autre nom.",
            "Nom réservé", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private Recueil EnsureUnclassifiedRecueil()
    {
        var all = _recueilRepository.GetAll();
        var existing = UnclassifiedIn(all);
        if (existing is null)
        {
            var legacy = all.FirstOrDefault(r => r.Title == LegacyUnclassifiedTitle);
            if (legacy is not null)
            {
                _recueilRepository.Update(legacy.Id, UnclassifiedTitle);
                existing = _recueilRepository.GetAll().First(r => r.Id == legacy.Id);
            }
            else
            {
                var id = _recueilRepository.Add(new Recueil { Title = UnclassifiedTitle, CreatedAt = DateTime.Now });
                existing = _recueilRepository.GetAll().First(r => r.Id == id);
            }
        }

        // An unfiled poem is meant to live in this catch-all, not float free of every book. Adopting any
        // legacy NULL row here is what sends a deep-linked orphan to "Sans classement" rather than a stray
        // standalone page. Idempotent — once adopted, no row still carries NULL and this is a no-op.
        _poemRepository.AssignUnassignedToRecueil(existing.Id);
        return existing;
    }

    private Recueil GetUnclassifiedRecueil() =>
        UnclassifiedIn(_recueilRepository.GetAll()) ?? EnsureUnclassifiedRecueil();

    private static Brush CoverBrushFor(int id)
    {
        var (top, bottom) = CoverGradients[Math.Abs(id) % CoverGradients.Length];
        var gradient = new LinearGradientBrush();
        gradient.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(top), 0));
        gradient.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(bottom), 1));
        return gradient;
    }

    // Switches which of the poetry panes is visible. poe8 shows the poem list AND the poem page at once,
    // so opening a poem keeps the book (and therefore its list) on screen — the page simply sits in the
    // stage's right-hand column beside it. Only the shelf replaces the whole spread.
    private void ShowPoetryPane(PoetryPane pane)
    {
        PoetryBookshelf.Visibility = pane == PoetryPane.Bookshelf ? Visibility.Visible : Visibility.Collapsed;
        PoetryBook.Visibility = pane == PoetryPane.Bookshelf ? Visibility.Collapsed : Visibility.Visible;
        PoemEditor.Visibility = pane == PoetryPane.Editor ? Visibility.Visible : Visibility.Collapsed;
        // The book with no page open: say what to do rather than leave the right-hand side blank.
        PoemPickHint.Visibility = pane == PoetryPane.Book ? Visibility.Visible : Visibility.Collapsed;
        PoemPickHint.Text = PoemCardList.Items.Count == 0
            ? "Pas encore de poème ici.\nÉcris le premier avec « + Nouveau poème »."
            : "Choisis un poème";
        ClosePoetryMenu();
        SyncPoetryList();
    }

    // The ⋯ button on the book header folds the recueil-management fly-out open or shut. This dialect ships
    // no Menu/ContextMenu control, so it is hand-built: a scrim plus a card, declared last in the poetry
    // region so it paints over the spread. The same button closes it, and so does any change of pane.
    private void SetPoetryMenuOpen(bool open)
    {
        PoetryMenuScrim.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        PoetryMenuButton.IsChecked = open;
    }

    private void ClosePoetryMenu() => SetPoetryMenuOpen(false);

    // Click fires after the toggle has flipped its own state, so the new state is read back from the button.
    private void PoetryMenuButton_OnToggle(object sender, RoutedEventArgs e)
        => SetPoetryMenuOpen(PoetryMenuButton.IsChecked == true);

    // Escape inside the notebook steps back through what is open — the fly-out, then the rename bar,
    // then the pane layer. For the pane steps the key is deliberately NOT marked handled, so the same
    // press keeps bubbling to the window's own handler, which collapses the whole section: one Escape
    // from a poem page closes the window at once, with the "last viewed item" pointer left on the pane
    // below. The ⋯ fly-out and the rename bar stay one-step-only (handled), since they sit on top of a
    // pane that is itself still one press away.
    private void PoetryRoot_OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;

        if (PoetryMenuScrim.Visibility == Visibility.Visible)
        {
            ClosePoetryMenu();
            e.Handled = true;
            return;
        }

        if (ShelfManageBar.Visibility == Visibility.Visible)
        {
            CancelShelfManage();
            e.Handled = true;
            return;
        }

        if (PoemEditor.Visibility == Visibility.Visible)
        {
            var toBook = _openRecueil is not null;
            // Leave no draft behind: the page's fields are read while the tree is still intact.
            FlushPoemEdits();
            // Pointer first, while the page is still the live one: the payload then carries
            // "Poetry:Poem:<id>", so reopening Journaux lands straight back on this poem's page
            // (RestoreActiveItem's Poem case reopens the book AND the page), not on the bare book.
            SaveActiveItem();
            _configService.Save(_config);
            ShowPoetryPane(toBook ? PoetryPane.Book : PoetryPane.Bookshelf);
            _selectedPoem = null;
            if (!toBook) _poetryStandaloneActive = false;
            // e.Handled left false on purpose: the window's Escape handler runs on this same press
            // and closes the section (one press = page → book/shelf → window shut).
            return;
        }

        if (_openRecueil is not null)
        {
            ShowPoetryPane(PoetryPane.Bookshelf);
            _openRecueil = null;
            _selectedPoem = null;
            _poetryStandaloneActive = false;
            SaveActiveItem();
            _configService.Save(_config);
        }
    }

    // Tab in the verse box indents a line rather than throwing the caret away. This TextBox has no
    // AcceptsTab member (same absent property as PlaceholderText — MC3072), so the key is taken on the
    // tunnel, before the focus manager can move the caret out of the poem.
    private void PoemTextInput_OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Tab) return;

        e.Handled = true;
        var insertAt = PoemTextInput.CaretPosition?.GetInsertionPosition(LogicalDirection.Forward);
        if (insertAt is null) return;
        var inserted = new TextRange(insertAt, insertAt) { Text = "\t" };
        PoemTextInput.CaretPosition = inserted.End;
    }

    // The verse TextBox only hit-tests over the text it already holds — its height follows the glyphs, so
    // the empty lower half of the page was inert and the caret could only be placed by striking an existing
    // letter. A click on the card that does not rise from a real control (Button/ComboBox/another field all
    // derive from Control and keep their own click) now focuses the verse and parks the caret at its end,
    // making the whole card the typing zone.
    private void PoemEditorCard_OnClick(object sender, MouseButtonEventArgs e)
    {
        if (_selectedPoem is null) return;

        // Walk up from the hit element only as far as the card itself: the view's root is a UserControl,
        // which is a Control, so an unbounded walk would bail at the top and never route the click.
        var cardRoot = sender as DependencyObject;
        for (var s = e.OriginalSource as DependencyObject; s is not null && !ReferenceEquals(s, cardRoot); s = VisualTreeHelper.GetParent(s))
        {
            if (s is Control) return;
        }

        PoemTextInput.Focus();
        PoemTextInput.CaretPosition = PoemTextInput.Document.ContentEnd;
    }

    // Builds the horizontal shelf of recueil covers.
    private void RefreshBookshelf()
    {
        var allPoems = _poemRepository.GetAll();
        var recueils = _recueilRepository.GetAll();
        var unclassifiedId = UnclassifiedIn(recueils)?.Id;

        // GetAl sorts by title, which would leave the catch-all standing among the real recueils. It is
        // pulled out of that order and pinned at the head of the row: the overflow shelf reads first, then
        // the user's own books, then the create card.
        RecueilCoverItem? unclassifiedCover = null;
        var nouveau = _styler.Applied is not null;
        var covers = new List<RecueilCoverItem>();
        foreach (var r in recueils)
        {
            var count = allPoems.Count(p => p.RecueilId == r.Id);
            var isUnclassified = r.Id == unclassifiedId;
            var countLabel = count == 0 ? "Vide" : count == 1 ? "1 poème" : $"{count} poèmes";
            var cover = new RecueilCoverItem(
                r, r.Title, countLabel,
                isUnclassified ? ShelfHatchBrush : ShelfCoverBrushFor(r.Id),
                IsNewCard: false, isUnclassified, nouveau);

            if (isUnclassified) unclassifiedCover = cover;
            else covers.Add(cover);
        }

        if (unclassifiedCover is not null) covers.Insert(0, unclassifiedCover);

        // The "+ Nouveau recueil" card sits last: poe3 draws it with the same hatch as the catch-all
        // cover and no dashed frame — the centred label alone marks it.
        covers.Add(nouveau
            ? new RecueilCoverItem(null, "+ nouveau carnet", "", Brushes.Transparent, IsNewCard: true, IsUnclassified: false, NouveauLook: true)
            : new RecueilCoverItem(null, "+ Nouveau recueil", "", ShelfHatchBrush, IsNewCard: true, IsUnclassified: false));

        // No shelf-wide count label: poe3 lets each cover carry its own state ("Vide", "3 poèmes") and
        // the header stays spare, so there is no count element to write to.
        RecueilCoverList.ItemsSource = covers;
    }

    // Opens a recueil as a "book": shows its summary and all its poems as cards.
    private void OpenRecueilBook(Recueil recueil)
    {
        _openRecueil = recueil;
        BookTitle.Text = recueil.Title;
        BookRenameInput.Text = recueil.Title;
        BookSummaryInput.Text = recueil.Summary;

        var poems = OrderPoems(_poemRepository.GetAll().Where(p => p.RecueilId == recueil.Id)).ToList();
        var isCatchAll = IsUnclassified(recueil);
        BookDeleteButton.IsEnabled = !isCatchAll;
        BookRenameInput.IsEnabled = !isCatchAll;

        PoemCardList.ItemsSource = poems.Select(p => new PoemCardItem(
            p,
            p.Title,
            recueil.Title,
            p.Text.Length > 160 ? p.Text[..160].Trim() + "…" : p.Text)).ToList();

        _poetryStandaloneActive = false;
        ShowPoetryPane(PoetryPane.Book);
        // Remember the book so a round-trip to another section returns here, not to the shelf.
        SaveActiveItem();
        OpenFirstPoemOf(poems);
    }

    // True when a click was raised by a Button anywhere under the hit element, walking up the visual
    // tree (a direct type test on OriginalSource is not enough: the source is often a template part).
    private static bool OriginatesFromButton(DependencyObject? source)
    {
        while (source is not null)
        {
            if (source is ButtonBase) return true;
            source = VisualTreeHelper.GetParent(source);
        }
        return false;
    }

    // Opens a recueil card. The ✕ chip on a cover raises its own Click; should that click also bubble to
    // this handler, the book of the recueil being deleted would fling open underneath, so button-originated
    // clicks are filtered out here rather than timed — a timestamp guard would lapse while the confirmation
    // dialog blocks the thread.
    private void RecueilCover_OnClick(object sender, MouseButtonEventArgs e)
    {
        if (OriginatesFromButton(e.OriginalSource as DependencyObject)) return;

        if (sender is not FrameworkElement { DataContext: RecueilCoverItem item }) return;

        // The "+ Nouveau recueil" card is the shelf's own create affordance: it drops the caret into the
        // field beside the title, where the name is typed, instead of hiding the form behind the fly-out.
        if (item.IsNewCard)
        {
            ShelfNewRecueilInput.Focus();
            return;
        }

        if (item.Recueil is { } recueil) OpenRecueilBook(recueil);
    }

    private void PoemCard_OnClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: PoemCardItem { Poem: { } poem } }) OpenPoemPage(poem);
    }

    // Landing back on the shelf is an explicit "leave the book/page" gesture: the pointer must be rewritten
    // to the shelf and persisted, otherwise the next round-trip through RestoreActiveItem would replay the
    // book or editor that was open when the user navigated away.
    private void GoBackToShelf()
    {
        _selectedPoem = null;
        _openRecueil = null;
        _poetryStandaloneActive = false;
        SaveActiveItem();
        _configService.Save(_config);
        RefreshBookshelf();
        ShowPoetryPane(PoetryPane.Bookshelf);
    }

    private void RecueilBookshelfButton_OnClick(object sender, RoutedEventArgs e) => GoBackToShelf();

    private void BookshelfBackButton_OnClick(object sender, RoutedEventArgs e) => GoBackToShelf();

    private void PoemEditorBackButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_openRecueil is not null) OpenRecueilBook(_openRecueil);
        else GoBackToShelf();
    }

    // Horizontal shelf: let the mouse wheel scroll sideways.
    private void BookshelfScrollViewer_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is ScrollViewer viewer)
        {
            viewer.ScrollToHorizontalOffset(viewer.HorizontalOffset - e.Delta);
            e.Handled = true;
        }
    }

    private void BookRenameButton_OnClick(object sender, RoutedEventArgs e) => ApplyBookRename();
    private void BookRenameInput_OnLostFocus(object sender, RoutedEventArgs e) => ApplyBookRename();

    private void ApplyBookRename()
    {
        if (_openRecueil is null || IsUnclassified(_openRecueil)) return;

        var title = BookRenameInput.Text.Trim();
        if (title.Length == 0 || title == _openRecueil.Title)
        {
            BookRenameInput.Text = _openRecueil.Title;
            return;
        }
        if (IsReservedRecueilTitle(title))
        {
            BookRenameInput.Text = _openRecueil.Title;
            ShowReservedRecueilTitleMessage();
            return;
        }

        _recueilRepository.Update(_openRecueil.Id, title);
        _openRecueil.Title = title;
        BookTitle.Text = title;
        RefreshRecueilFilterList();
    }

    private void BookDeleteButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_openRecueil is null || IsUnclassified(_openRecueil)) return;

        var poemsInRecueil = _poemRepository.GetAll().Where(p => p.RecueilId == _openRecueil.Id).ToList();
        var message = poemsInRecueil.Count == 0
            ? $"Supprimer le recueil « {_openRecueil.Title} » ?"
            : $"Supprimer le recueil « {_openRecueil.Title} » ? Ses {poemsInRecueil.Count} poème(s) restent visibles dans « {UnclassifiedTitle} » en attendant, et le retrouvent si tu le restaures.";

        // To the bin. Its poems keep pointing at it and show in the catch-all meanwhile (PoemRepository.GetAll).
        if (!ConfirmDelete.ToBin(message, "Recueil", _openRecueil.Id)) return;
        EnsureUnclassifiedRecueil();

        _openRecueil = null;
        RefreshRecueilFilterList();
        RefreshBookshelf();
        ShowPoetryPane(PoetryPane.Bookshelf);
    }

    // Deletes the recueil behind a shelf cover, from the ✕ chip on that cover. Same contract as the
    // fly-out's delete for the open book: poems are kept and unassigned, never destroyed with the shelf.
    // The catch-all and the "+ Nouveau recueil" card never surface this chip, so only user-created
    // recueils can ever reach this handler.
    private void DeleteRecueilCover_OnClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: RecueilCoverItem { Recueil: { } recueil } }) return;
        if (IsUnclassified(recueil)) return;

        var poemsInRecueil = _poemRepository.GetAll().Where(p => p.RecueilId == recueil.Id).ToList();
        var message = poemsInRecueil.Count == 0
            ? $"Supprimer le recueil « {recueil.Title} » ?"
            : $"Supprimer le recueil « {recueil.Title} » ? Ses {poemsInRecueil.Count} poème(s) restent visibles dans « {UnclassifiedTitle} » en attendant, et le retrouvent si tu le restaures.";

        if (!ConfirmDelete.ToBin(message, "Recueil", recueil.Id)) return;
        EnsureUnclassifiedRecueil();

        // A deleted recueil can no longer be the open book, nor a selected filter row.
        if (_openRecueil?.Id == recueil.Id) _openRecueil = null;
        RefreshRecueilFilterList();
        RefreshBookshelf();
        ShowPoetryPane(PoetryPane.Bookshelf);
    }

    private void BookSummaryInput_OnLostFocus(object sender, RoutedEventArgs e)
    {
        if (_openRecueil is null) return;

        var summary = BookSummaryInput.Text.Trim();
        if (summary == _openRecueil.Summary) return;

        _recueilRepository.UpdateSummary(_openRecueil.Id, summary);
        _openRecueil.Summary = summary;
    }

    private void RefreshRecueilFilterList()
    {
        var recueils = _recueilRepository.GetAll();
        // No « Sans recueil » row any more: an unassigned poem is adopted by the « Sans classement » catch-all
        // (EnsureUnclassifiedRecueil) the moment Poésie opens, so that list was always empty. The catch-all is
        // listed with the other recueils.
        var items = new List<RecueilFilterItem>
        {
            new("Tout", null, RecueilFilterKind.All),
        };
        items.AddRange(recueils.Select(r => new RecueilFilterItem(r.Title, r, RecueilFilterKind.Recueil)));
        RecueilFilterList.ItemsSource = items;

        // Preserve the current selection if it still exists.
        if (_selectedRecueilFilterItem is not null)
        {
            var stillThere = items.FirstOrDefault(i =>
                i.Kind == _selectedRecueilFilterItem.Kind &&
                i.Recueil?.Id == _selectedRecueilFilterItem.Recueil?.Id);
            if (stillThere is not null) RecueilFilterList.SelectedItem = stillThere;
        }

        // The recueil picker on the page needs a "none" option in addition to the actual recueils.
        // Reassigning the list drops the current selection and raises SelectionChanged — suppressed
        // so the programmatic clear is not read as a user edit (see _suppressRecueilPickerEvent).
        var withNone = new List<Recueil?> { null };
        withNone.AddRange(recueils);
        _suppressRecueilPickerEvent = true;
        PoemRecueilPicker.ItemsSource = withNone;
        _suppressRecueilPickerEvent = false;
    }

    private void RecueilFilterList_OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (RecueilFilterList.SelectedItem is not RecueilFilterItem item) return;

        // Remember the selection so the search box can narrow it down afterwards.
        _selectedRecueilFilterItem = item;

        switch (item.Kind)
        {
            case RecueilFilterKind.Recueil when item.Recueil is { } recueil:
                OpenRecueilBook(recueil);
                break;
            case RecueilFilterKind.NoRecueil:
                // "Sans recueil": show only the standalone poems (RecueilId is null).
                ShowStandalonePoems();
                break;
            default:
                // "Tout" just takes the user back to the shelf.
                RefreshBookshelf();
                ShowPoetryPane(PoetryPane.Bookshelf);
                break;
        }

    }

    // Shows every poem that has no recueil assigned, in the book pane.
    private void ShowStandalonePoems()
    {
        var poems = GetFilteredPoems();
        PoemCardList.ItemsSource = poems.Select(p => new PoemCardItem(
            p, p.Title, "Sans recueil", p.Text.Length > 160 ? p.Text[..160].Trim() + "…" : p.Text)).ToList();
        BookTitle.Text = "Sans recueil";
        BookRenameInput.IsEnabled = false;
        BookDeleteButton.IsEnabled = false;
        BookSummaryInput.Text = string.Empty;
        _openRecueil = null;
        _poetryStandaloneActive = true;
        ShowPoetryPane(PoetryPane.Book);
        // The standalone view is a destination too: persist it so returning reopens it, not the shelf.
        SaveActiveItem();
        OpenFirstPoemOf(poems);
    }

    // A book opened with no page beside it read as a blank screen: its first poem opens with it (or the poem
    // already open, when it is in this book — a restored page). An empty book shows the hint instead (ShowPoetryPane).
    private void OpenFirstPoemOf(IReadOnlyList<Poem> poems)
    {
        if (PoemRecueilPicker.ItemsSource is null) return; // poetry not filled yet: the page could not be shown
        var pick = poems.FirstOrDefault(p => p.Id == _selectedPoem?.Id) ?? poems.FirstOrDefault();
        if (pick is not null) OpenPoemPage(pick);
    }

    private void PoemSearchInput_OnTextChanged(object sender, TextChangedEventArgs e)
    {
        var search = PoemSearchInput.Text.Trim();

        // Keep the search filter in sync with the current sidebar selection.
        _selectedRecueilFilterItem ??= RecueilFilterList.SelectedItem as RecueilFilterItem;

        // While searching, the shelf is replaced by the matching poems from across the
        // current filter (recueil, "Sans recueil", or everything).
        var matches = GetFilteredPoems();
        PoemCardList.ItemsSource = matches.Select(p => new PoemCardItem(
            p, p.Title, p.RecueilId is { } rid
                ? _recueilRepository.GetAll().FirstOrDefault(r => r.Id == rid)?.Title ?? "Sans recueil"
                : "Sans recueil",
            p.Text.Length > 160 ? p.Text[..160].Trim() + "…" : p.Text)).ToList();
        BookTitle.Text = search.Length == 0 ? CurrentBookTitle() : $"Recherche : « {search} »";
        BookRenameInput.IsEnabled = false;
        BookDeleteButton.IsEnabled = false;
        BookSummaryInput.Text = string.Empty;
        _openRecueil = null;
        ShowPoetryPane(PoetryPane.Book);
    }

    // Title shown at the top of the book pane for the current filter.
    private string CurrentBookTitle() => _selectedRecueilFilterItem switch
    {
        RecueilFilterItem { Kind: RecueilFilterKind.Recueil, Recueil: { } recueil } => recueil.Title,
        RecueilFilterItem { Kind: RecueilFilterKind.NoRecueil } => "Sans recueil",
        _ => "Tout"
    };

    // The shelf's inline create. Comitting refreshes the covers at once, so the new book appears the
    // moment it exists: the fly-out form left the complaint that a created recueil showed nowhere,
    // because the only shelf that could show it had to be reopened first.
    private void NewRecueilButton_OnClick(object sender, RoutedEventArgs e) => CreateRecueilFromShelf();

    private void ShelfNewRecueilInput_OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;

        e.Handled = true;
        CreateRecueilFromShelf();
    }

    private void CreateRecueilFromShelf()
    {
        var title = ShelfNewRecueilInput.Text.Trim();
        if (title.Length == 0) return;
        if (IsReservedRecueilTitle(title))
        {
            ShowReservedRecueilTitleMessage();
            ShelfNewRecueilInput.Focus();
            ShelfNewRecueilInput.SelectAll();
            return;
        }
        if (!ConfirmDuplicate.Allows(_recueilRepository.GetAll().Select(r => r.Title), title,
                $"Un recueil « {title} » existe déjà. Le créer quand même ?")) return;

        _recueilRepository.Add(new Recueil { Title = title, CreatedAt = DateTime.Now });
        ShelfNewRecueilInput.Clear();
        ShelfNewRecueilInput.Focus();

        RefreshBookshelf();
        RefreshRecueilFilterList();
    }

    // The ✎ chip on a cover opens the rename bar prefilled with that cover's own title. Renaming is an
    // action on a book, so it belongs on the book's cover — no longer coupled to the create control, and
    // no longer reachable only after opening some other book and walking back out.
    private void RenameRecueilCover_OnClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: RecueilCoverItem { Recueil: { } recueil } }) return;

        _shelfManagedRecueilId = recueil.Id;
        ShelfManageBar.Visibility = Visibility.Visible;
        ShelfRenameInput.Text = recueil.Title;
        ShelfRenameInput.Focus();
        ShelfRenameInput.SelectAll();
    }

    private void ShelfRenameButton_OnClick(object sender, RoutedEventArgs e) => ApplyShelfRename();

    private void ShelfRenameInput_OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter:
                e.Handled = true;
                ApplyShelfRename();
                break;
            case Key.Escape:
                e.Handled = true;
                CancelShelfManage();
                break;
        }
    }

    private void ShelfManageCancel_OnClick(object sender, RoutedEventArgs e) => CancelShelfManage();

    private void CancelShelfManage()
    {
        _shelfManagedRecueilId = null;
        ShelfManageBar.Visibility = Visibility.Collapsed;
    }

    private void ApplyShelfRename()
    {
        if (_shelfManagedRecueilId is not { } id) return;

        var title = ShelfRenameInput.Text.Trim();
        if (title.Length == 0) return;
        if (IsReservedRecueilTitle(title))
        {
            ShowReservedRecueilTitleMessage();
            ShelfRenameInput.Focus();
            ShelfRenameInput.SelectAll();
            return;
        }
        if (!ConfirmDuplicate.Allows(_recueilRepository.GetAll().Where(r => r.Id != id).Select(r => r.Title), title,
                $"Un recueil « {title} » existe déjà. Le renommer ainsi quand même ?")) return;

        _recueilRepository.Update(id, title);

        if (_openRecueil?.Id == id)
        {
            _openRecueil.Title = title;
            BookTitle.Text = title;
            BookRenameInput.Text = title;
        }

        CancelShelfManage();
        RefreshBookshelf();
        RefreshRecueilFilterList();
    }

    // No title field above the button: the poem is created straight away under a placeholder title and
    // opens for editing, where a title belongs. Asking for a name before the poem existed read as a
    // hurdle to clear, not as creation.
    private void NewPoemButton_OnClick(object sender, RoutedEventArgs e)
    {
        // A new poem lands in the open recueil, or in the always-present "Sans classement" one.
        var recueilId = _openRecueil?.Id ?? GetUnclassifiedRecueil().Id;
        var poem = new Poem { Title = "Nouveau poème", RecueilId = recueilId, CreatedAt = DateTime.Now };
        poem.Id = _poemRepository.Add(poem);

        _openRecueil = _recueilRepository.GetAll().First(r => r.Id == recueilId);
        AddPoemCardToList(poem, _openRecueil.Title);
        OpenPoemPage(poem);

        PoemTitleInput.Focus();
        PoemTitleInput.SelectAll();
    }

    // A created poem must stand in the list the moment it exists. The ItemsControl does not watch the List
    // it was handed, so adding to the bound list after the fact paints nothing — the list is rebuilt from
    // the repository (which already holds the new poem) and reassigned, the same way every other site does it.
    private void AddPoemCardToList(Poem poem, string recueilName)
    {
        var poems = _openRecueil is null
            ? _poemRepository.GetAll().ToList()
            : _poemRepository.GetAll().Where(p => p.RecueilId == _openRecueil.Id).ToList();

        PoemCardList.ItemsSource = poems.Select(p => new PoemCardItem(
            p, p.Title, recueilName,
            p.Text.Length > 160 ? p.Text[..160].Trim() + "…" : p.Text)).ToList();
    }

    // Typing the title on the page renames the row beside it as one types.
    private void PoemTitleInput_OnTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_selectedPoem is null) return;

        _selectedPoem.Title = PoemTitleInput.Text;
        if (PoemCardList.ItemsSource is not IEnumerable<PoemCardItem> cards) return;

        foreach (var card in cards)
        {
            if (card.Poem.Id != _selectedPoem.Id) continue;
            card.Title = PoemTitleInput.Text;
            break;
        }
    }

    private void OpenPoemPage(Poem? poem)
    {
        _selectedPoem = poem;
        SaveActiveItem();
        var recueils = (List<Recueil?>)PoemRecueilPicker.ItemsSource;

        _poemSelectionToFormat = null;
        RefreshObservationButtons();
        PoemTitleInput.Text = poem?.Title ?? string.Empty;
        LoadPoemContent(poem);
        PoemTagsInput.Text = poem?.Tags ?? string.Empty;
        _suppressRecueilPickerEvent = true;
        PoemRecueilPicker.SelectedItem = recueils.FirstOrDefault(r => r?.Id == poem?.RecueilId);
        _suppressRecueilPickerEvent = false;
        ApplyPoemFormatting(poem);
        RefreshPoemImage();
        UpdatePoemMeta(poem);
        UpdatePoemWrittenButton();
        UpdatePoemPaging();
        UpdatePoemMargin();
        SyncPoetryList();

        var isEnabled = poem is not null;
        foreach (var control in new Control[]
                 {
                     PoemTitleInput, PoemTextInput, PoemTagsInput, PoemRecueilPicker, DeletePoemButton,
                     PoemAlignLeftButton, PoemAlignCenterButton, PoemAlignRightButton, PoemAlignJustifyButton,
                     PoemFontFamilyCombo, PoemBoldButton, PoemItalicButton,
                     PoemFontSizeDecreaseButton, PoemFontSizeIncreaseButton
                 })
        {
            control.IsEnabled = isEnabled;
        }

        if (poem is not null) ShowPoetryPane(PoetryPane.Editor);
    }

    private void ApplyPoemFormatting(Poem? poem)
    {
        if (poem is null) return;

        var doc = PoemTextInput.Document;
        doc.TextAlignment = Enum.Parse<TextAlignment>(poem.TextAlignment);
        // "Marges" is a page/reading margin: it must breathe the verse away from the frame from the INSIDE, over a
        // 14/12 base padding, so it can never shrink the box itself. Driving the OUTER Margin instead scaled the
        // whole painted rectangle (and, the box now being full-bleed, looked like it did nothing to the text) —
        // that is exactly what took the control its baseline purpose. Padding is what a page margin acts on.
        PoemTextInput.Padding = new Thickness(14 + poem.Margin, 12, 14 + poem.Margin, 12);
        // The typing box is a centred reading column whose WIDTH the reader controls (base 300); the box
        // stretches to fill the card's height so no vertical band is ever wasted.
        PoemTextInput.Width = Math.Clamp(poem.EditorWidth, 220, 1400);
        PoemWidthText.Text = $"{poem.EditorWidth:F0}";
        doc.FontSize = poem.FontSize;
        // Nouveau: the verse breathes as on the board (line ≈ 1.45 × the size); Classique keeps the font's own spacing.
        if (_poetryArrangedNew == true) doc.LineHeight = Math.Round(poem.FontSize * 1.45);
        else doc.ClearValue(FlowDocument.LineHeightProperty);
        doc.FontFamily = new FontFamily(poem.FontFamily);
        doc.FontStyle = poem.Italic ? FontStyles.Italic : FontStyles.Normal;
        doc.FontWeight = poem.Bold ? FontWeights.Bold : FontWeights.Normal;

        foreach (var button in new[] { PoemAlignLeftButton, PoemAlignCenterButton, PoemAlignRightButton, PoemAlignJustifyButton })
        {
            button.IsChecked = (string)button.Tag == poem.TextAlignment;
        }

        PoemFontFamilyCombo.SelectedItem = PoemFontFamilyCombo.Items.Cast<string>().FirstOrDefault(f => f == poem.FontFamily);
        PoemBoldButton.IsChecked = poem.Bold;
        PoemItalicButton.IsChecked = poem.Italic;
        PoemFontSizeText.Text = $"{poem.FontSize:F0}";
        PoemMarginText.Text = $"{poem.Margin:F0}";
    }

    // ── Rich poem content ─────────────────────────────────────────────────────────
    // The database always carried both columns — RichContent (the XAML-serialized FlowDocument) and
    // Text (plain, what search and previews read). This editor is what finally feeds and consumes
    // them, which is what makes per-word styling possible at all: a plain TextBox can only ever style
    // the whole control, which is why B/I used to repaint the entire poem.

    // The span the reader had selected when focus left the editor — a toolbar click takes focus first
    // (LostFocus fires before Click), so the button handlers can still reach the intended words.
    private TextRange? _poemSelectionToFormat;

    private void LoadPoemContent(Poem? poem)
    {
        var doc = (poem?.RichContent is { Length: > 0 } xaml ? TryParsePoemDocument(xaml) : null)
                  ?? BuildPlainPoemDocument(poem?.Text ?? string.Empty);
        // The stored XAML froze the baselines it was saved with; dropping those local values lets
        // ApplyPoemFormatting re-apply them from the poem, while genuine partial overrides — the
        // explicit values sitting on the Runs — survive the round-trip untouched.
        doc.ClearValue(FlowDocument.FontFamilyProperty);
        doc.ClearValue(FlowDocument.FontSizeProperty);
        doc.ClearValue(FlowDocument.FontStyleProperty);
        doc.ClearValue(FlowDocument.FontWeightProperty);
        doc.ClearValue(FlowDocument.TextAlignmentProperty);
        doc.ClearValue(FlowDocument.LineHeightProperty); // Nouveau's verse spacing is a look, not part of the poem
        PoemTextInput.Document = doc;
    }

    private static FlowDocument? TryParsePoemDocument(string xaml)
    {
        try
        {
            return System.Windows.Markup.XamlReader.Parse(xaml) as FlowDocument;
        }
        catch (Exception)
        {
            return null; // a corrupt blob is never worth losing the readable plain Text over
        }
    }

    // Plain text in, one paragraph per verse-line out — the line breaks the reader typed stay exactly
    // where they left them.
    private static FlowDocument BuildPlainPoemDocument(string text)
    {
        var doc = new FlowDocument();
        foreach (var line in text.Replace("\r\n", "\n").Split('\n'))
            doc.Blocks.Add(new Paragraph(new Run(line)) { Margin = new Thickness(0) });
        if (doc.Blocks.Count == 0) doc.Blocks.Add(new Paragraph(new Run()) { Margin = new Thickness(0) });
        return doc;
    }

    // Pushes the on-screen document back into Text (plain, for search) and RichContent (XAML), persisting both.
    private void SyncPoemTextFromEditor()
    {
        if (_selectedPoem is null) return;

        var doc = PoemTextInput.Document;
        var plain = new TextRange(doc.ContentStart, doc.ContentEnd).Text
            .Replace("\r\n", "\n").TrimEnd('\n');

        string xaml;
        try
        {
            xaml = System.Windows.Markup.XamlWriter.Save(doc);
        }
        catch (Exception)
        {
            return; // a transient serialization failure keeps the last good RichContent rather than wiping it
        }

        _selectedPoem.Text = plain;
        _selectedPoem.RichContent = xaml;
        _poemRepository.UpdateRichContent(_selectedPoem.Id, plain, xaml);
    }

    // Consumes the span captured at the editor's LostFocus: valid for exactly one use, so a later click
    // with no selection falls back to the whole-poem baseline instead of restyling stale words.
    private bool TryConsumePoemSelection([NotNullWhen(true)] out TextRange? selection)
    {
        selection = _poemSelectionToFormat is { } pending
                    && ReferenceEquals(DocumentOf(pending), PoemTextInput.Document)
                    && !pending.IsEmpty
            ? pending
            : null;
        _poemSelectionToFormat = null;
        return selection is not null;
    }

    // The FlowDocument a span belongs to, walked up the logical tree — a stale span must never be
    // applied to a document that has since been swapped under it.
    private static FlowDocument? DocumentOf(TextRange range)
    {
        var node = range.Start.Parent as FrameworkContentElement;
        while (node is not null and not FlowDocument) node = node.Parent as FrameworkContentElement;
        return node as FlowDocument;
    }

    // Is the style already in effect (uniformly) across the selection — the toggle's basis. A mixed
    // selection reads as inactive, so the next click applies it.
    private static bool StyleActiveIn(TextRange selection, DependencyProperty property, object expected) =>
        Equals(selection.GetPropertyValue(property), expected);

    private void ApplyToPoemSelection(TextRange selection, DependencyProperty property, object value)
    {
        selection.ApplyPropertyValue(property, value);
        SyncPoemTextFromEditor();
        PoemTextInput.Focus();
    }

    // Drops a local value the runs no longer need — see the bold/italic toggle-off contract above.
    // ReadLocalValue, not GetValue: an inherited Normal (a run that never had the style) must be left
    // alone — only an EXPLICIT off-value, the one the toggle just stamped, is worth removing.
    private void StripRunValues(DependencyProperty property, object offValue)
    {
        foreach (var block in PoemTextInput.Document.Blocks)
            if (block is Paragraph paragraph)
                foreach (Inline inline in paragraph.Inlines)
                    if (inline is Run run && Equals(run.ReadLocalValue(property), offValue))
                        run.ClearValue(property);
    }

    private void PopulateFontFamilies()
    {
        var families = new[]
        {
            "Georgia", "Arial", "Times New Roman", "Calibri", "Verdana", "Trebuchet MS"
        };
        PoemFontFamilyCombo.ItemsSource = families;
    }

    private void PoemAlignButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_selectedPoem is null || sender is not ToggleButton { Tag: string alignment }) return;

        // Alignment is a whole-document baseline; a pending word-selection would otherwise survive the
        // click (focus stayed inside the toolbar) and get applied by a later B/I press.
        _poemSelectionToFormat = null;
        _selectedPoem.TextAlignment = alignment;
        ApplyPoemFormatting(_selectedPoem);
        _poemRepository.UpdateFormatting(_selectedPoem.Id, _selectedPoem.TextAlignment, _selectedPoem.Margin, _selectedPoem.FontSize, _selectedPoem.FontFamily, _selectedPoem.Bold, _selectedPoem.Italic);
    }

    // The step was too coarse to place a verse and the range too short to be of any use; the readout now
    // shows where the margin stands and "0" drops it back in one press.
    private void PoemMarginIncreaseButton_OnClick(object sender, RoutedEventArgs e) => AdjustPoemMargin(10);
    private void PoemMarginDecreaseButton_OnClick(object sender, RoutedEventArgs e) => AdjustPoemMargin(-10);
    private void PoemMarginResetButton_OnClick(object sender, RoutedEventArgs e) => SetPoemMargin(0);

    // The window width is the second, separate axis: base 900, widened/narrowed by ±40, floored so the
    // column never collapses to a sliver and capped so it stays inside the card.
    private const double DefaultEditorWidth = 900;
    private void PoemWidthIncreaseButton_OnClick(object sender, RoutedEventArgs e) => AdjustPoemWidth(40);
    private void PoemWidthDecreaseButton_OnClick(object sender, RoutedEventArgs e) => AdjustPoemWidth(-40);
    private void PoemWidthResetButton_OnClick(object sender, RoutedEventArgs e) => SetPoemWidth(DefaultEditorWidth);

    private void AdjustPoemMargin(double delta)
    {
        if (_selectedPoem is null) return;
        SetPoemMargin(_selectedPoem.Margin + delta);
    }

    private void AdjustPoemWidth(double delta)
    {
        if (_selectedPoem is null) return;
        SetPoemWidth(_selectedPoem.EditorWidth + delta);
    }

    private void SetPoemMargin(double margin)
    {
        if (_selectedPoem is null) return;

        _selectedPoem.Margin = Math.Clamp(margin, 0, 400);
        ApplyPoemFormatting(_selectedPoem);
        PersistEditorLayout();
    }

    private void SetPoemWidth(double width)
    {
        if (_selectedPoem is null) return;

        _selectedPoem.EditorWidth = Math.Clamp(width, 220, 1400);
        ApplyPoemFormatting(_selectedPoem);
        PersistEditorLayout();
    }

    // Both layout axes are stored together; nudging one rewrites the two layout columns and leaves the
    // font/alignment row untouched.
    private void PersistEditorLayout()
    {
        if (_selectedPoem is null) return;
        _poemRepository.UpdateLayout(_selectedPoem.Id, _selectedPoem.Margin, _selectedPoem.EditorWidth);
    }

    private void PoemFontSizeIncreaseButton_OnClick(object sender, RoutedEventArgs e) => AdjustPoemFontSize(1);
    private void PoemFontSizeDecreaseButton_OnClick(object sender, RoutedEventArgs e) => AdjustPoemFontSize(-1);

    private void AdjustPoemFontSize(double delta)
    {
        if (_selectedPoem is null) return;

        // With a selection, A± nudges those words from their own effective size; without, the whole-poem baseline.
        if (TryConsumePoemSelection(out var selection))
        {
            var from = selection.GetPropertyValue(TextElement.FontSizeProperty) is double size ? size : _selectedPoem.FontSize;
            ApplyToPoemSelection(selection, TextElement.FontSizeProperty, Math.Clamp(from + delta, 9, 72));
            return;
        }

        _selectedPoem.FontSize = Math.Clamp(_selectedPoem.FontSize + delta, 9, 72);
        ApplyPoemFormatting(_selectedPoem);
        _poemRepository.UpdateFormatting(_selectedPoem.Id, _selectedPoem.TextAlignment, _selectedPoem.Margin, _selectedPoem.FontSize, _selectedPoem.FontFamily, _selectedPoem.Bold, _selectedPoem.Italic);
    }

    private void PoemFontFamilyCombo_OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_selectedPoem is null || PoemFontFamilyCombo.SelectedItem is not string family) return;

        // A live selection takes the family on those words only; the baseline is untouched.
        if (TryConsumePoemSelection(out var selection))
        {
            ApplyToPoemSelection(selection, TextElement.FontFamilyProperty, new FontFamily(family));
            return;
        }

        _selectedPoem.FontFamily = family;
        ApplyPoemFormatting(_selectedPoem);
        _poemRepository.UpdateFormatting(_selectedPoem.Id, _selectedPoem.TextAlignment, _selectedPoem.Margin, _selectedPoem.FontSize, _selectedPoem.FontFamily, _selectedPoem.Bold, _selectedPoem.Italic);
    }

    private void PoemBoldButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_selectedPoem is null || sender is not ToggleButton button) return;

        // Words selected → B toggles those words (Run-level override) and leaves the whole-poem
        // baseline alone; nothing selected → B stays the whole-poem toggle it always was.
        if (TryConsumePoemSelection(out var selection))
        {
            var wasBold = StyleActiveIn(selection, TextElement.FontWeightProperty, FontWeights.Bold);
            selection.ApplyPropertyValue(TextElement.FontWeightProperty,
                wasBold ? FontWeights.Normal : FontWeights.Bold);
            // Un-bolding while the baseline is plain: the explicit Normal the toggle just stamped is pure
            // shadowing — it would freeze those words against a later whole-poem B. Drop it, so they
            // inherit again. While the baseline IS bold, the explicit Normal must stay: it is the only
            // thing keeping those words light amid the bold.
            if (wasBold && !_selectedPoem.Bold) StripRunValues(TextElement.FontWeightProperty, FontWeights.Normal);
            SyncPoemTextFromEditor();
            PoemTextInput.Focus();
            button.IsChecked = !wasBold;
            return;
        }

        _selectedPoem.Bold = button.IsChecked ?? false;
        ApplyPoemFormatting(_selectedPoem);
        _poemRepository.UpdateFormatting(_selectedPoem.Id, _selectedPoem.TextAlignment, _selectedPoem.Margin, _selectedPoem.FontSize, _selectedPoem.FontFamily, _selectedPoem.Bold, _selectedPoem.Italic);
    }

    private void PoemItalicButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_selectedPoem is null || sender is not ToggleButton button) return;

        if (TryConsumePoemSelection(out var selection))
        {
            var wasItalic = StyleActiveIn(selection, TextElement.FontStyleProperty, FontStyles.Italic);
            selection.ApplyPropertyValue(TextElement.FontStyleProperty,
                wasItalic ? FontStyles.Normal : FontStyles.Italic);
            // Same contract as the bold toggle: an explicit off-value only survives while the baseline is on.
            if (wasItalic && !_selectedPoem.Italic) StripRunValues(TextElement.FontStyleProperty, FontStyles.Normal);
            SyncPoemTextFromEditor();
            PoemTextInput.Focus();
            button.IsChecked = !wasItalic;
            return;
        }

        _selectedPoem.Italic = button.IsChecked ?? false;
        ApplyPoemFormatting(_selectedPoem);
        _poemRepository.UpdateFormatting(_selectedPoem.Id, _selectedPoem.TextAlignment, _selectedPoem.Margin, _selectedPoem.FontSize, _selectedPoem.FontFamily, _selectedPoem.Bold, _selectedPoem.Italic);
    }

    private void PreviousPoemButton_OnClick(object sender, RoutedEventArgs e)
    {
        var poems = PoemsInCurrentBook();
        var index = _selectedPoem is null ? -1 : poems.FindIndex(p => p.Id == _selectedPoem.Id);
        if (index > 0) OpenPoemPage(poems[index - 1]);
    }

    private void NextPoemButton_OnClick(object sender, RoutedEventArgs e)
    {
        var poems = PoemsInCurrentBook();
        var index = _selectedPoem is null ? -1 : poems.FindIndex(p => p.Id == _selectedPoem.Id);
        if (index >= 0 && index < poems.Count - 1) OpenPoemPage(poems[index + 1]);
    }

    // The poems that make up the recueil the editor was opened from, for prev/next paging (in the list's order).
    private List<Poem> PoemsInCurrentBook()
    {
        var all = _poemRepository.GetAll();
        return OrderPoems(_openRecueil is null
            ? all
            : all.Where(p => p.RecueilId == _openRecueil.Id)).ToList();
    }

    // « Par date »: the poems in the order they were written (CreatedAt, « écrit le »), the oldest first, as the phone's
    // toggle; otherwise by title (French order, as the repository gives them). Lists and Préc./Suiv. follow it.
    private bool _poemsByDate;

    private IEnumerable<Poem> OrderPoems(IEnumerable<Poem> poems) =>
        _poemsByDate ? poems.OrderBy(p => p.CreatedAt.Date).ThenBy(p => p.CreatedAt).ThenBy(p => p.Id) : poems;

    private void PoemsByDateToggle_OnClick(object sender, RoutedEventArgs e)
    {
        _poemsByDate = PoemsByDateToggle.IsChecked == true;
        FlushPoemEdits();
        if (_openRecueil is not null && !_poetryStandaloneActive) OpenRecueilBook(_openRecueil);
        else PoemSearchInput_OnTextChanged(PoemSearchInput, null!);
        UpdatePoemPaging();
    }

    // « écrit le … »: a click on the poem's date opens a calendar; the day picked becomes its CreatedAt (time kept).
    private void PoemDate_OnClick(object sender, MouseButtonEventArgs e)
    {
        if (_selectedPoem is not { } poem || sender is not UIElement target) return;
        var calendar = new System.Windows.Controls.Calendar { SelectedDate = poem.CreatedAt.Date, DisplayDate = poem.CreatedAt.Date };
        var frame = new Border { Child = calendar, Padding = new Thickness(6), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6) };
        frame.SetResourceReference(Border.BackgroundProperty, "Surface1Brush");
        frame.SetResourceReference(Border.BorderBrushProperty, "AppBorderBrush");
        var popup = new Popup { Child = frame, PlacementTarget = target, Placement = PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = true };
        calendar.SelectedDatesChanged += (_, _) =>
        {
            Mouse.Capture(null); // the calendar keeps the mouse after a pick
            popup.IsOpen = false;
            if (calendar.SelectedDate is not { } day || day.Date == poem.CreatedAt.Date) return;
            var at = day.Date + poem.CreatedAt.TimeOfDay;
            _poemRepository.UpdateCreatedAt(poem.Id, at);
            poem.CreatedAt = at;
            UpdatePoemMeta(poem);
            UpdatePoemWrittenButton();
            if (_poemsByDate || _poetryArrangedNew == true)
            {
                // The list shows the date (Nouveau) or is ordered by it: read again, the poem stays open.
                if (_openRecueil is not null && !_poetryStandaloneActive) OpenRecueilBook(_openRecueil);
                else PoemSearchInput_OnTextChanged(PoemSearchInput, null!);
                UpdatePoemPaging();
            }
        };
        popup.IsOpen = true;
        e.Handled = true;
    }

    private void PoemWrittenButton_OnClick(object sender, RoutedEventArgs e) =>
        PoemDate_OnClick(sender, new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left));

    // Classique: « écrit le 3 déc. 2026 » between Préc. and Suiv. (Nouveau writes the date above the title).
    private void UpdatePoemWrittenButton()
    {
        PoemWrittenButton.Visibility = _poetryArrangedNew != true && _selectedPoem is not null ? Visibility.Visible : Visibility.Collapsed;
        PoemWrittenButton.Content = _selectedPoem is null ? "" : "écrit le " + _selectedPoem.CreatedAt.ToString("d MMM yyyy", Fr);
    }

    private void PoemField_OnLostFocus(object sender, RoutedEventArgs e)
    {
        if (_selectedPoem is null) return;

        // Capture the live selection before anything can move it: a toolbar click lands its LostFocus
        // here first, and the B/I/A±/police handlers consume exactly this span. The span survives only
        // while focus goes straight to one of those toolbar controls — leaving for any other control is
        // an abandoned selection, and a later toolbar click must then restyle the baseline, not stale words.
        if (ReferenceEquals(sender, PoemTextInput))
        {
            if (PoemTextInput.Selection is { IsEmpty: false } selection && FocusLeftEditorForFormattingTools())
                _poemSelectionToFormat = selection;
            else _poemSelectionToFormat = null;
        }

        FlushPoemEdits();
    }

    // The single write path for the page's three fields, shared by LostFocus, the Escape step-back and
    // the view's Unloaded. Called whenever the editor is still live; idempotent, so double calls are cheap.
    private void FlushPoemEdits()
    {
        if (_selectedPoem is null) return;

        _selectedPoem.Title = PoemTitleInput.Text.Trim();
        _selectedPoem.Tags = PoemTagsInput.Text.Trim();
        SyncPoemTextFromEditor();

        _poemRepository.Update(_selectedPoem.Id, _selectedPoem.RecueilId, _selectedPoem.Title, _selectedPoem.Text, _selectedPoem.Tags);
    }

    // True when focus moved somewhere the reader would consider "still working on these words": the
    // editor itself (a button that never took focus leaves it there) or any control inside the formatting
    // toolbar. Focus leaving for a title/tags/recueil field, a search box or an alignment button is an
    // abandoned selection, and the next toolbar click must then restyle the baseline, not stale words.
    // The focus can land on a template part, so the walk climbs to the toolbar rather than comparing directly.
    private bool FocusLeftEditorForFormattingTools()
    {
        var window = Window.GetWindow(this);
        if (window is null) return true;
        return FocusManager.GetFocusedElement(window) is not DependencyObject focused
               || focused == PoemTextInput
               || IsWithinFormattingToolbar(focused);
    }

    private bool IsWithinFormattingToolbar(DependencyObject element)
    {
        for (var el = element; el is not null; el = ParentOf(el))
        {
            if (el is FrameworkElement { Name: "PoemFormattingToolbar" }) return true;
        }
        return false;
    }

    private static DependencyObject? ParentOf(DependencyObject element) =>
        element is Visual or System.Windows.Media.Media3D.Visual3D
            ? VisualTreeHelper.GetParent(element)
            : LogicalTreeHelper.GetParent(element);

    private void PoemRecueilPicker_OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressRecueilPickerEvent) return;
        if (_selectedPoem is null || !PoemRecueilPicker.IsEnabled) return;

        var recueilId = (PoemRecueilPicker.SelectedItem as Recueil)?.Id;
        if (recueilId == _selectedPoem.RecueilId) return;

        _selectedPoem.RecueilId = recueilId;
        _poemRepository.Update(_selectedPoem.Id, _selectedPoem.RecueilId, _selectedPoem.Title, _selectedPoem.Text, _selectedPoem.Tags);
    }

    private void RefreshPoemImage()
    {
        if (_selectedPoem?.ImagePath is { } path)
        {
            PoemImage.Source = LoadImage(MediaStorage.ResolveFullPath(path));
            // Nouveau: the image is taped in the margin instead (it opens large the same way).
            PoemImage.Visibility = _poetryArrangedNew == true ? Visibility.Collapsed : Visibility.Visible;
            PoemPhoto.Source = PoemImage.Source;
            PoemPhotoFrame.Visibility = PoemImage.Source is not null ? Visibility.Visible : Visibility.Collapsed;
            RemovePoemImageButton.Visibility = Visibility.Visible;
        }
        else
        {
            PoemImage.Visibility = Visibility.Collapsed;
            PoemPhoto.Source = null;
            PoemPhotoFrame.Visibility = Visibility.Collapsed;
            RemovePoemImageButton.Visibility = Visibility.Collapsed;
        }
    }

    private void SetPoemImageButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_selectedPoem is null) return;

        var dialog = new OpenFileDialog { Filter = "Image files|*.png;*.jpg;*.jpeg;*.bmp;*.gif" };
        ProfileDialogs.Quiet(dialog);
        if (dialog.ShowDialog() != true) return;

        var relativePath = _mediaStorage.ImportPoemImage(dialog.FileName);
        _poemRepository.UpdateImage(_selectedPoem.Id, relativePath);
        _selectedPoem.ImagePath = relativePath;
        RefreshPoemImage();
    }

    private void RemovePoemImageButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_selectedPoem?.ImagePath is not { } path) return;

        _poemRepository.UpdateImage(_selectedPoem.Id, null);
        _selectedPoem.ImagePath = null;
        MediaStorage.DeleteFile(path);
        RefreshPoemImage();
    }

    private void DeletePoemButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_selectedPoem is null) return;
        if (!ConfirmDelete.ToBin($"Supprimer le poème « {_selectedPoem.Title} » ?", "Poem", _selectedPoem.Id)) return;

        _selectedPoem = null;
        if (_openRecueil is not null) OpenRecueilBook(_openRecueil);
        else { RefreshBookshelf(); ShowPoetryPane(PoetryPane.Bookshelf); }
    }
}
