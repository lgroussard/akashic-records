using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AkashicRecords.Domain;

namespace AkashicRecords.App.Views;

// Recueil de poésie in the Nouveau style, « Encre de nuit » (Themes\Redesign\Poesie*.xaml): what the styles cannot do.
// The book's header folds away (its actions move under the poem list: « Bibliothèque », « Gérer le recueil ⋯ ») and the
// recueils show as handwritten tabs over the list; the formatting tools and the recueil picker move under the sheet (the
// « plumier »); the tags box and the Image… / Supprimer buttons move into the sheet's margin, beside the observations
// and the taped photo. Classique: every moved control goes back to its place, as it was.
public partial class JournauxView
{
    private bool? _poetryArrangedNew;
    private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");

    // Where each moved control lives in Classique: its parent and index there.
    private readonly Dictionary<FrameworkElement, (FrameworkElement Parent, int Index)> _poetryHome = new();

    private static void Detach(FrameworkElement element)
    {
        switch (element.Parent)
        {
            case Panel panel: panel.Children.Remove(element); break;
            case Decorator decorator: decorator.Child = null; break;
        }
    }

    private void MoveForNouveau(FrameworkElement element, FrameworkElement target)
    {
        if (ReferenceEquals(element.Parent, target)) return;
        if (!_poetryHome.ContainsKey(element) && element.Parent is Panel home)
            _poetryHome[element] = (home, home.Children.IndexOf(element));
        Detach(element);
        if (target is Panel panel) panel.Children.Add(element);
        else if (target is Decorator decorator) decorator.Child = element;
    }

    private void MoveAllHome()
    {
        foreach (var (element, (parent, index)) in _poetryHome.OrderBy(e => e.Value.Index))
        {
            if (ReferenceEquals(element.Parent, parent)) continue;
            Detach(element);
            var children = ((Panel)parent).Children;
            children.Insert(Math.Min(index, children.Count), element);
        }
    }

    private void ArrangePoetry(bool isNew)
    {
        if (_poetryArrangedNew == isNew) return;
        _poetryArrangedNew = isNew;
        PoetryRoot.Margin = isNew ? new Thickness(14, 0, 28, 0) : new Thickness(0);
        PoetryBookHeader.Visibility = isNew ? Visibility.Collapsed : Visibility.Visible;
        PoemSideColumn.Width = isNew ? new GridLength(250) : new GridLength(0);
        PoemOrganisationRow.Visibility = isNew ? Visibility.Collapsed : Visibility.Visible;
        PoemTextInput.HorizontalAlignment = isNew ? HorizontalAlignment.Left : HorizontalAlignment.Center;
        UpdatePoemWrittenButton();

        if (isNew)
        {
            MoveForNouveau(PoemFormattingToolbar, PlumierToolsHost);
            MoveForNouveau(PoemRecueilLabel, PlumierRecueilHost);
            MoveForNouveau(PoemRecueilPicker, PlumierRecueilHost);
            MoveForNouveau(PoemTagsInput, PoemMarginTagsHost);
            MoveForNouveau(PoemSetImageButton, PoemMarginActions);
            MoveForNouveau(RemovePoemImageButton, PoemMarginActions);
            MoveForNouveau(DeletePoemButton, PoemMarginActions);
            PoemFormattingToolbar.Margin = new Thickness(0);
            PoemTagsInput.SetResourceReference(FontFamilyProperty, "Rd.Font.Hand");
            PoemTagsInput.FontSize = 18;
            PoemTagsInput.Width = double.NaN;
            PoemTagsInput.Margin = new Thickness(0);
            PoemTagsInput.Visibility = Visibility.Collapsed;
            PoemTagsDisplay.Visibility = Visibility.Visible;
            RemovePoemImageButton.ToolTip = "Retirer l'image";
            // The recueil fly-out opens from « Gérer le recueil ⋯ », at the foot of the list.
            PoetryRailMenu.HorizontalAlignment = HorizontalAlignment.Left;
            PoetryRailMenu.VerticalAlignment = VerticalAlignment.Bottom;
            PoetryRailMenu.Margin = new Thickness(20, 0, 0, 56);
        }
        else
        {
            MoveAllHome();
            PoemFormattingToolbar.Margin = new Thickness(0, 0, 0, 8);
            PoemTagsInput.ClearValue(FontFamilyProperty);
            PoemTagsInput.FontSize = 11;
            PoemTagsInput.Width = 160;
            PoemTagsInput.Margin = new Thickness(0, 0, 12, 0);
            PoemTagsInput.Visibility = Visibility.Visible;
            RemovePoemImageButton.ClearValue(ToolTipProperty);
            PoetryRailMenu.HorizontalAlignment = HorizontalAlignment.Right;
            PoetryRailMenu.VerticalAlignment = VerticalAlignment.Top;
            PoetryRailMenu.Margin = new Thickness(0, 72, 26, 0);
        }

        // The plumier's short labels.
        PoemWidthLabel.Text = isNew ? "Larg." : "Largeur";
        PoemFontLabel.Visibility = isNew ? Visibility.Collapsed : Visibility.Visible;
        PoemFontSizeText.Visibility = isNew ? Visibility.Collapsed : Visibility.Visible;
        PoemWidthResetButton.Content = isNew ? "↺" : "0";
        PoemMarginResetButton.Content = isNew ? "↺" : "0";

        ApplyPoemFormatting(_selectedPoem);
        RefreshPoemImage();
        UpdatePoemPaging();
        UpdatePoemMargin();
        SyncPoetryList();
    }

    // --- The shelf ---

    // The catch-all and « ＋ Nouveau recueil » covers: the classic hatch, or in Nouveau the section's plain cloth.
    private Brush ShelfHatchBrush =>
        _styler.Applied?["Rd.Poesie.PlainCover"] as Brush ?? HatchedPatternBrush;

    // A recueil's cover: the classic gradient, or in Nouveau one of the notebook cloths (Poesie.xaml).
    private Brush ShelfCoverBrushFor(int id) =>
        _styler.Applied?[$"Rd.Poesie.Cloth{Math.Abs(id) % 8}"] is Color cloth ? new SolidColorBrush(cloth) : CoverBrushFor(id);

    private static readonly Brush ClassicSpineBrush = Freeze(new SolidColorBrush(Color.FromArgb(0x3F, 0, 0, 0)));

    private static Brush Freeze(Brush brush)
    {
        brush.Freeze();
        return brush;
    }

    // The notebook's hinge: its cloth, darker.
    private static Brush SpineFor(Brush cover) => cover is SolidColorBrush { Color: var c }
        ? Freeze(new SolidColorBrush(Color.FromArgb(c.A, (byte)(c.R * 0.68), (byte)(c.G * 0.68), (byte)(c.B * 0.68))))
        : ClassicSpineBrush;

    // --- The poem list ---

    // A recueil tab over the list (Nouveau): « Tous », then each recueil; the open one is underlined in gold.
    private sealed record RecueilTabItem(string Title, Recueil? Recueil, bool IsSelected)
    {
        public Visibility UnderlineVisibility => IsSelected ? Visibility.Visible : Visibility.Collapsed;
    }

    // Brings the Nouveau parts of the list in line with what is open: tabs, count, the open poem's gold rule.
    private void SyncPoetryList()
    {
        var cards = PoemCardList.ItemsSource as IEnumerable<PoemCardItem> ?? Enumerable.Empty<PoemCardItem>();
        var count = 0;
        foreach (var card in cards)
        {
            card.IsSelected = card.Poem.Id == _selectedPoem?.Id;
            count++;
        }
        if (_poetryArrangedNew != true) return;

        PoetryListCountText.Text = count == 1 ? "1 poème" : $"{count} poèmes";
        var all = _recueilRepository.GetAll();
        var recueils = all.OrderBy(r => r.Id == UnclassifiedIn(all)?.Id).ToList();
        var tabs = new List<RecueilTabItem> { new("Tous", null, _openRecueil is null) };
        tabs.AddRange(recueils.Select(r => new RecueilTabItem(r.Title, r, r.Id == _openRecueil?.Id)));
        RecueilTabStrip.ItemsSource = tabs;
    }

    private void RecueilTab_OnClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: RecueilTabItem tab }) return;
        FlushPoemEdits();
        if (tab.Recueil is { } recueil)
        {
            _selectedRecueilFilterItem = new RecueilFilterItem(recueil.Title, recueil, RecueilFilterKind.Recueil);
            _selectedPoem = null;
            OpenRecueilBook(recueil);
        }
        else
        {
            // « Tous »: every poem, as the search lists them (the search box narrows them further).
            _selectedRecueilFilterItem = new RecueilFilterItem("Tout", null, RecueilFilterKind.All);
            _selectedPoem = null;
            PoemSearchInput_OnTextChanged(PoemSearchInput, null!);
        }
    }

    private void PoetryManageButton_OnClick(object sender, RoutedEventArgs e) =>
        SetPoetryMenuOpen(PoetryMenuScrim.Visibility != Visibility.Visible);

    // « 28 nov. · Loire » under a poem's title in the list.
    private static string PoemHandMeta(Poem poem, string recueilName) =>
        poem.CreatedAt.ToString("d MMM", Fr) + "  ·  " + recueilName;

    // --- The sheet ---

    // « le 28 novembre 2026 » above the title.
    private void UpdatePoemMeta(Poem? poem) =>
        PoemDateText.Text = poem is null ? "" : "le " + poem.CreatedAt.ToString("d MMMM yyyy", Fr);

    // Prev/next: « ‹ Ce que disait le train » / « Marée basse › » in Nouveau, the classic arrows otherwise.
    private void UpdatePoemPaging()
    {
        if (_poetryArrangedNew != true || _selectedPoem is null)
        {
            PoemPrevButton.Content = "◀ Préc.";
            PoemNextButton.Content = "Suiv. ▶";
            PoemPrevButton.Visibility = PoemNextButton.Visibility = Visibility.Visible;
            return;
        }
        var poems = PoemsInCurrentBook();
        var index = poems.FindIndex(p => p.Id == _selectedPoem.Id);
        var prev = index > 0 ? poems[index - 1] : null;
        var next = index >= 0 && index < poems.Count - 1 ? poems[index + 1] : null;
        PoemPrevButton.Content = "‹ " + Shorten(prev?.Title);
        PoemNextButton.Content = Shorten(next?.Title) + " ›";
        PoemPrevButton.Visibility = prev is null ? Visibility.Hidden : Visibility.Visible;
        PoemNextButton.Visibility = next is null ? Visibility.Hidden : Visibility.Visible;
    }

    private static string Shorten(string? title) =>
        title is null ? "" : title.Length > 32 ? title[..31].TrimEnd() + "…" : title;

    // One observation written in the margin: its words in the blue hand, its date under them, slightly askew.
    private sealed record MarginNote(string Text, string Date, double Tilt);

    // « En marge »: the poem's observations, its tags (« #fleuve  #hiver »), its image as a taped photo.
    private void UpdatePoemMargin()
    {
        if (_poetryArrangedNew != true) return;
        var poem = _selectedPoem;
        var notes = poem is null
            ? new List<MarginNote>()
            : _observationRepository.GetByOwner(Observation.PoemOwner, poem.Id)
                .OrderBy(o => o.CreatedAt)
                .Select((o, i) => new MarginNote(
                    o.Subject.Length > 0 && o.Content.Length > 0 ? $"{o.Subject} : {o.Content}" : o.Subject + o.Content,
                    o.CreatedAt.ToString("d MMM", Fr),
                    i % 2 == 0 ? -1.5 : 1.0))
                .ToList();
        PoemMarginNotes.ItemsSource = notes;
        UpdatePoemTagsDisplay();
    }

    private void UpdatePoemTagsDisplay()
    {
        var tags = (PoemTagsInput.Text ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        PoemTagsDisplay.Text = tags.Length == 0 ? "+ tags" : string.Join("  ", tags.Select(t => t.StartsWith('#') ? t : "#" + t));
        PoemTagsDisplay.Opacity = tags.Length == 0 ? 0.6 : 1;
    }

    private bool _tagsEditHooked;

    // The tags are written by hand in the margin; a click opens the box to edit them (comma-separated, as always).
    private void PoemTagsDisplay_OnClick(object sender, MouseButtonEventArgs e)
    {
        if (_selectedPoem is null) return;
        if (!_tagsEditHooked)
        {
            _tagsEditHooked = true;
            PoemTagsInput.LostFocus += (_, _) =>
            {
                if (_poetryArrangedNew != true) return;
                PoemTagsInput.Visibility = Visibility.Collapsed;
                PoemTagsDisplay.Visibility = Visibility.Visible;
                UpdatePoemTagsDisplay();
            };
            PoemTagsInput.KeyDown += (_, args) =>
            {
                if (args.Key is Key.Enter or Key.Escape) Keyboard.ClearFocus();
            };
        }
        PoemTagsDisplay.Visibility = Visibility.Collapsed;
        PoemTagsInput.Visibility = Visibility.Visible;
        PoemTagsInput.Focus();
        PoemTagsInput.CaretIndex = PoemTagsInput.Text.Length;
    }

    private void PoemMarginNote_OnClick(object sender, MouseButtonEventArgs e) => PoemObservationsButton_OnClick(sender, e);
}
