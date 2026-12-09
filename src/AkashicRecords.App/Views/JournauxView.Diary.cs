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

// « Journal personnel »: the calendar, the page of one day, its tags and photos.
public partial class JournauxView
{
    // --- Journal personnel ---
    // A calendar (chips mark days with an entry) + a "book" page showing one entry at a time,
    // in chronological order. Opens on today so writing a new entry is immediate.

    private DateTime _currentPageDate = DateTime.Today;

    private void RefreshCalendarChips()
    {
        EntryDateBackgroundConverter.DatesWithEntries = _journalEntryRepository.GetAll()
            .Select(entry => entry.EntryDate.Date)
            .ToHashSet();

        // WPF doesn't re-run the day-button Background binding on its own when the underlying set
        // changes - reassigning the style forces every day cell to rebuild and re-evaluate it. Re-attached as a
        // resource reference, so the « Style de l'app » dictionaries keep driving it.
        EntryCalendar.CalendarDayButtonStyle = null;
        EntryCalendar.SetResourceReference(System.Windows.Controls.Calendar.CalendarDayButtonStyleProperty, "EntryDayButtonStyle");
        UpdateMonthStats();
    }

    // Nouveau: « 18 pages écrites ce mois · série de 6 jours » under the calendar (hidden in Classique).
    private void UpdateMonthStats()
    {
        var shown = EntryCalendar.DisplayDate;
        var dates = EntryDateBackgroundConverter.DatesWithEntries;
        var pages = dates.Count(d => d.Year == shown.Year && d.Month == shown.Month);
        var day = DateTime.Today;
        if (!dates.Contains(day)) day = day.AddDays(-1);
        var streak = 0;
        while (dates.Contains(day)) { streak++; day = day.AddDays(-1); }

        var text = pages == 0 ? "Aucune page ce mois-ci" : $"{pages} page{(pages > 1 ? "s" : "")} écrite{(pages > 1 ? "s" : "")} ce mois";
        if (streak >= 2) text += $" · série de {streak} jours";
        JournalMonthStats.Text = text;
    }

    // Nouveau: « Ce jour-là », the pages written on this day in every past year (most recent first), at the foot of the
    // left page; a click opens one. A 29 February looks at the 28th in the other years (AddYears).
    private void UpdateJournalMemory(IEnumerable<JournalEntry> entries)
    {
        var byDay = entries.Where(entry => entry.Text.Trim().Length > 0)
            .GroupBy(entry => entry.EntryDate.Date)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(entry => entry.Text.Length).First());
        JournalMemoryList.Children.Clear();
        var first = byDay.Keys.DefaultIfEmpty(_currentPageDate).Min().Year;
        for (var years = 1; years <= _currentPageDate.Year - first; years++)
        {
            var day = _currentPageDate.AddYears(-years);
            if (!byDay.TryGetValue(day, out var memory)) continue;
            var excerpt = memory.Text.Trim().Replace('\n', ' ');
            if (excerpt.Length > 140) excerpt = excerpt[..140].TrimEnd() + "…";
            var line = new TextBlock
            {
                Text = $"{(years == 1 ? "Il y a un an" : $"Il y a {years} ans")} : « {excerpt} »",
                FontStyle = FontStyles.Italic, FontSize = 15, LineHeight = 22, TextWrapping = TextWrapping.Wrap,
                Cursor = Cursors.Hand, ToolTip = "Ouvrir cette page",
                Margin = new Thickness(0, JournalMemoryList.Children.Count == 0 ? 0 : 10, 0, 0),
            };
            line.SetResourceReference(TextBlock.FontFamilyProperty, "Rd.Font.Display");
            line.SetResourceReference(TextBlock.ForegroundProperty, "Rd.TintInk");
            line.MouseLeftButtonUp += (_, _) => { FlushEntryEdits(); NavigateToDate(day); };
            JournalMemoryList.Children.Add(line);
        }
        JournalMemoryBox.Visibility = JournalMemoryList.Children.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void NavigateToDate(DateTime date)
    {
        _currentPageDate = date.Date;
        // The phone can hold several entries for one day (an empty one left beside the written one): the page shows
        // the one with the most text, the latest on a tie, so an empty row never hides the day's writing.
        var entries = _journalEntryRepository.GetAll();
        _selectedEntry = entries
            .Where(entry => entry.EntryDate.Date == _currentPageDate)
            .OrderByDescending(entry => entry.Text.Length)
            .ThenByDescending(entry => entry.Id)
            .FirstOrDefault();
        SaveActiveItem();

        PageDateText.Text = _currentPageDate.ToString("dddd d MMMM yyyy", CultureInfo.CurrentCulture);
        var heroDate = _currentPageDate.ToString(_currentPageDate.Year == DateTime.Today.Year ? "dddd d MMMM" : "dddd d MMMM yyyy", CultureInfo.CurrentCulture);
        PageDateHero.Text = char.ToUpperInvariant(heroDate[0]) + heroDate[1..];
        UpdateJournalMemory(entries);
        EntryTitleInput.Text = _selectedEntry?.Title ?? string.Empty;
        EntryTextInput.Text = _selectedEntry?.Text ?? string.Empty;
        EntryTagsInput.Text = _selectedEntry?.Tags ?? string.Empty; // the field holds the tags (removed there too); a chip filters
        RefreshObservationButtons();
        UpdateDeleteEntryButton();
        RenderEntryTags();
        RefreshEntryPhotos();

        if (EntryCalendar.SelectedDate != _currentPageDate) EntryCalendar.SelectedDate = _currentPageDate;
        if (EntryCalendar.DisplayDate.Year != _currentPageDate.Year || EntryCalendar.DisplayDate.Month != _currentPageDate.Month)
        {
            EntryCalendar.DisplayDate = _currentPageDate;
        }
    }

    // Keeps the month label above the calendar in sync with the calendar's visible month.
    private void UpdateMonthHeader()
    {
        var month = EntryCalendar.DisplayDate.ToString("MMMM yyyy", CultureInfo.CurrentCulture);
        MonthHeader.Text = char.ToUpperInvariant(month[0]) + month.Substring(1);
        var monthName = EntryCalendar.DisplayDate.ToString("MMMM", CultureInfo.CurrentCulture);
        MonthHeaderNewMonth.Text = char.ToUpperInvariant(monthName[0]) + monthName[1..];
        MonthHeaderNewYear.Text = EntryCalendar.DisplayDate.Year.ToString(CultureInfo.InvariantCulture);
        UpdateMonthStats();
    }

    // The default Calendar template renders its own month/year header + prev/next arrows, and
    // wraps the day grid in a white PART_CalendarItemContainer Border. The app draws its own
    // header above the grid, so we collapse the native ones. We hook PART_CalendarItem.Loaded
    // (which fires after the CalendarItem's own template is applied) to reach the header.
    private void HideNativeCalendarHeader()
    {
        EntryCalendar.Loaded += (_, _) =>
        {
            try
            {
                EntryCalendar.ApplyTemplate();
                var calendarItem = FindChildByName(EntryCalendar, "PART_CalendarItem") as CalendarItem;
                if (calendarItem is null) return;
                calendarItem.ApplyTemplate();

                // The CalendarItem's root Grid's first child is the white Border that wraps the
                // header + day grid. Clear its background so the day grid sits on the card.
                var rootGrid = FindChildByName(calendarItem, "PART_Root") as Grid;
                if (rootGrid is not null && VisualTreeHelper.GetChild(rootGrid, 0) is Border whiteBorder)
                {
                    whiteBorder.Background = Brushes.Transparent;
                    whiteBorder.BorderBrush = Brushes.Transparent;
                    whiteBorder.BorderThickness = new Thickness(0);
                }

                // The CalendarItem and the Calendar root carry a solid white background that shows
                // as the outer frame around the chips. Clear them, plus any nested white Border,
                // so the day grid sits transparently on the card.
                calendarItem.Background = Brushes.Transparent;
                EntryCalendar.Background = Brushes.Transparent;
                ClearWhiteBorders(EntryCalendar, new System.Text.StringBuilder());

                // Hide the native month/year header button and the prev/next arrows inside the grid
                // (the app draws its own month navigation above the grid).
                foreach (var native in new[] { "PART_HeaderButton", "PART_PreviousButton", "PART_NextButton" })
                {
                    var el = FindChildByName(calendarItem, native) as FrameworkElement;
                    if (el is not null) el.Visibility = Visibility.Collapsed;
                }
                RecolorCalendarDayTitles();
            }
            catch (Exception ex)
            {
                if (!AkashicRecords.Infrastructure.Configuration.AppPaths.InSlot) // no log outside a profile slot's folder
                System.IO.File.WriteAllText(
                    System.IO.Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                        "AkashicRecords", "calendar-error.log"),
                    ex.ToString());
            }
        };
    }

    private static void ClearWhiteBorders(DependencyObject root, System.Text.StringBuilder log)
    {
        if (root is Border b)
        {
            var bg = b.Background as SolidColorBrush;
            var bb = b.BorderBrush as SolidColorBrush;
            var isWhite = (bg != null && bg.Color.R > 240 && bg.Color.G > 240 && bg.Color.B > 240)
                       || (bb != null && bb.Color.R > 240 && bb.Color.G > 240 && bb.Color.B > 240);
            if (isWhite)
            {
                log.AppendLine($"clearing white bg={(bg != null ? $"#{bg.Color.R:X2}{bg.Color.G:X2}{bg.Color.B:X2}" : "null")} bb={(bb != null ? $"#{bb.Color.R:X2}{bb.Color.G:X2}{bb.Color.B:X2}" : "null")} name={b.Name}");
                b.Background = Brushes.Transparent;
                b.BorderBrush = Brushes.Transparent;
                b.BorderThickness = new Thickness(0);
            }
        }
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            ClearWhiteBorders(VisualTreeHelper.GetChild(root, i), log);
    }

    private static FrameworkElement? FindChildByName(DependencyObject root, string name)
    {
        foreach (var child in Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(root))
                     .Select(i => VisualTreeHelper.GetChild(root, i)))
        {
            if (child is FrameworkElement el && el.Name == name) return el;
            var found = FindChildByName(child, name);
            if (found is not null) return found;
        }
        return null;
    }

    private void PreviousMonthButton_OnClick(object sender, RoutedEventArgs e)
    {
        EntryCalendar.DisplayDate = EntryCalendar.DisplayDate.AddMonths(-1);
        UpdateMonthHeader();
    }

    private void NextMonthButton_OnClick(object sender, RoutedEventArgs e)
    {
        EntryCalendar.DisplayDate = EntryCalendar.DisplayDate.AddMonths(1);
        UpdateMonthHeader();
    }

    // Renders the entry's tags as chips: under the text in Classique, beside the date in Nouveau. A click shows the pages
    // with that tag (the journal's tag filter, like the chips of the left page); the tags are edited, and removed, in
    // the Tags field below, which holds them all (comma-separated).
    private void RenderEntryTags()
    {
        EntryTagsPanel.Children.Clear();
        EntryHeaderTagsPanel.Children.Clear();

        var tags = string.IsNullOrWhiteSpace(_selectedEntry?.Tags)
            ? Array.Empty<string>()
            : _selectedEntry!.Tags.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        // Two sets of the same chips: under the text (Classique) and beside the date (Nouveau); the style shows one.
        // Resource references, so they take the colours of whichever style is on.
        foreach (var panel in new Panel[] { EntryTagsPanel, EntryHeaderTagsPanel })
        {
            foreach (var tag in tags)
            {
                var chip = new Button
                {
                    Content = tag,
                    Cursor = Cursors.Hand,
                    Margin = panel == EntryTagsPanel ? new Thickness(0, 0, 6, 6) : new Thickness(8, 0, 0, 0),
                    ToolTip = "Les pages avec ce tag"
                };
                chip.SetResourceReference(StyleProperty, "ChipButtonStyle");
                chip.SetResourceReference(BackgroundProperty, "Surface3Brush");
                chip.SetResourceReference(ForegroundProperty, "TextBrush");
                chip.Click += (_, _) =>
                {
                    FlushEntryEdits();
                    _journalTagFilter = tag;
                    RefreshJournalSearch();
                };
                panel.Children.Add(chip);
            }
        }

        UpdateEntryTagsInputPlaceholder();
        RefreshJournalSearch();
    }

    // --- Search and tags of the journal (left page) ---
    // A search field (title, text, tags; no case, no accents) and the tags in use as chips (a click filters, again
    // clears). While either is on, the matching pages, newest first, take the calendar's place; a click opens one.
    // The rules are JournalSearch's, the same as the phone's.

    private const int JournalTagChipsShown = 12;
    private string? _journalTagFilter;
    private bool _showAllJournalTags;

    private bool JournalFilterActive => _journalTagFilter is not null || JournalSearchInput.Text.Trim().Length > 0;

    private void RefreshJournalSearch()
    {
        var entries = _journalEntryRepository.GetAll()
            .OrderByDescending(entry => entry.EntryDate)
            .ThenByDescending(entry => entry.Text.Length)
            .ToList();

        // The chips: the most used tags first; the chosen one always shown, even beyond the first ones.
        var tags = JournalSearch.TagsInUse(entries.Select(entry => entry.Tags));
        if (_journalTagFilter is not null && !tags.Any(t => TextFold.Fold(t) == TextFold.Fold(_journalTagFilter)))
            _journalTagFilter = null; // its last page lost it
        JournalTagFilterPanel.Children.Clear();
        var shown = _showAllJournalTags ? tags : tags.Take(JournalTagChipsShown)
            .Concat(tags.Skip(JournalTagChipsShown).Where(t => TextFold.Fold(t) == TextFold.Fold(_journalTagFilter ?? string.Empty)))
            .ToList();
        foreach (var tag in shown)
        {
            var selected = _journalTagFilter is not null && TextFold.Fold(tag) == TextFold.Fold(_journalTagFilter);
            var chip = new Button { Content = tag, Margin = new Thickness(0, 0, 6, 6), ToolTip = selected ? "Retirer ce filtre" : "Les pages avec ce tag" };
            chip.SetResourceReference(StyleProperty, selected ? "RecipeFilterChipSelectedStyle" : "RecipeFilterChipStyle");
            chip.Click += (_, _) =>
            {
                _journalTagFilter = selected ? null : tag;
                RefreshJournalSearch();
            };
            JournalTagFilterPanel.Children.Add(chip);
        }
        if (tags.Count > JournalTagChipsShown)
        {
            var more = new Button
            {
                Content = _showAllJournalTags ? "Moins" : $"+{tags.Count - JournalTagChipsShown}",
                Margin = new Thickness(0, 0, 6, 6),
                ToolTip = _showAllJournalTags ? "Ne montrer que les tags les plus utilisés" : "Montrer tous les tags",
            };
            more.SetResourceReference(StyleProperty, "RecipeFilterChipStyle");
            more.Click += (_, _) => { _showAllJournalTags = !_showAllJournalTags; RefreshJournalSearch(); };
            JournalTagFilterPanel.Children.Add(more);
        }
        JournalTagFilterPanel.Visibility = tags.Count == 0 ? Visibility.Collapsed : Visibility.Visible;

        var active = JournalFilterActive;
        JournalSearchResultsPanel.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        JournalCalendarArea.Visibility = active ? Visibility.Collapsed : Visibility.Visible;
        JournalMonthHeaderRow.Visibility = active ? Visibility.Collapsed : Visibility.Visible;
        JournalSearchResultsList.Children.Clear();
        if (!active) return;

        var query = JournalSearchInput.Text.Trim();
        var folded = TextFold.Fold(query);
        // One line per day (the page shows the day's fullest entry), newest first.
        var found = entries
            .Where(entry => JournalSearch.Matches(query, _journalTagFilter, entry.Title, entry.Text, entry.Tags))
            .DistinctBy(entry => entry.EntryDate.Date)
            .ToList();
        JournalSearchCount.Text = found.Count switch { 0 => "Aucune page trouvée", 1 => "1 page", var n => $"{n} pages" };
        foreach (var entry in found)
        {
            var date = entry.EntryDate.Date;
            var dateText = date.ToString(date.Year == DateTime.Today.Year ? "ddd d MMMM" : "ddd d MMMM yyyy", CultureInfo.CurrentCulture);
            var line = folded.Length > 0
                ? SearchCore.Snippet(folded, entry.Title, entry.Text, entry.Tags)
                : SearchCore.Clip(entry.Text.Trim().Length > 0 ? entry.Text : entry.Tags, string.Empty);

            var head = new TextBlock { Text = entry.Title.Trim().Length > 0 ? $"{dateText} · {entry.Title.Trim()}" : dateText, FontSize = 13, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
            head.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
            var body = new TextBlock { Text = line, FontSize = 12, TextWrapping = TextWrapping.Wrap, MaxHeight = 34, Margin = new Thickness(0, 2, 0, 0) };
            body.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
            var stack = new StackPanel();
            stack.Children.Add(head);
            if (line.Length > 0) stack.Children.Add(body);

            var item = new Border { Child = stack, Padding = new Thickness(8, 6, 8, 6), Margin = new Thickness(0, 0, 0, 4), CornerRadius = new CornerRadius(6), Cursor = Cursors.Hand, ToolTip = "Ouvrir cette page" };
            if (date == _currentPageDate) item.SetResourceReference(Border.BackgroundProperty, "Surface3Brush");
            else item.Background = Brushes.Transparent;
            item.MouseEnter += (_, _) => item.SetResourceReference(Border.BackgroundProperty, "Surface3Brush");
            item.MouseLeave += (_, _) =>
            {
                if (date == _currentPageDate) return;
                item.ClearValue(Border.BackgroundProperty);
                item.Background = Brushes.Transparent;
            };
            item.MouseLeftButtonUp += (_, _) => { FlushEntryEdits(); NavigateToDate(date); };
            JournalSearchResultsList.Children.Add(item);
        }
    }

    private void JournalSearchInput_OnTextChanged(object sender, TextChangedEventArgs e) => RefreshJournalSearch();

    private void ClearJournalSearchButton_OnClick(object sender, RoutedEventArgs e)
    {
        _journalTagFilter = null;
        JournalSearchInput.Text = string.Empty; // refreshes
        RefreshJournalSearch();
    }

    private void UpdateEntryTagsInputPlaceholder()
    {
        // WPF TextBox has no native PlaceholderText, so we toggle an overlay TextBlock.
        EntryTagsPlaceholder.Visibility = EntryTagsInput.Text.Length > 0
            ? Visibility.Collapsed
            : Visibility.Visible;
    }

    // The Tags field holds the page's tags; it is saved when left (EntryTagsInput_OnLostFocus). While a tag is typed,
    // the tags already used in the journal that hold it are offered under the field (JournalSearch.SuggestTags, the
    // same as the phone's); a click completes it and the caret goes to the end, ready for the next one.
    private void EntryTagsInput_OnTextChanged(object sender, TextChangedEventArgs e)
    {
        UpdateEntryTagsInputPlaceholder();
        RenderTagSuggestions();
    }

    private void RenderTagSuggestions()
    {
        EntryTagSuggestionsPanel.Children.Clear();
        if (EntryTagsInput.IsKeyboardFocusWithin)
        {
            var inUse = JournalSearch.TagsInUse(_journalEntryRepository.GetAll().OrderByDescending(entry => entry.EntryDate).Select(entry => entry.Tags));
            foreach (var tag in JournalSearch.SuggestTags(EntryTagsInput.Text, inUse))
            {
                // Not focusable: the click leaves the caret in the field (no LostFocus save in between).
                var chip = new Button { Content = tag, Focusable = false, Margin = new Thickness(0, 4, 6, 0), ToolTip = "Ajouter ce tag" };
                chip.SetResourceReference(StyleProperty, "RecipeFilterChipStyle");
                chip.Click += (_, _) =>
                {
                    EntryTagsInput.Text = JournalSearch.CompleteTag(EntryTagsInput.Text, tag);
                    EntryTagsInput.CaretIndex = EntryTagsInput.Text.Length;
                    EntryTagsInput.Focus();
                };
                EntryTagSuggestionsPanel.Children.Add(chip);
            }
        }
        EntryTagSuggestionsPanel.Visibility = EntryTagSuggestionsPanel.Children.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void EntryCalendar_OnSelectedDatesChanged(object sender, SelectionChangedEventArgs e)
    {
        if (EntryCalendar.SelectedDate is { } date && date.Date != _currentPageDate)
        {
            NavigateToDate(date);
        }
    }

    private void PreviousEntryButton_OnClick(object sender, RoutedEventArgs e)
    {
        var previous = _journalEntryRepository.GetAll()
            .Where(entry => entry.EntryDate.Date < _currentPageDate)
            .OrderByDescending(entry => entry.EntryDate)
            .FirstOrDefault();
        if (previous is not null) NavigateToDate(previous.EntryDate);
    }

    private void NextEntryButton_OnClick(object sender, RoutedEventArgs e)
    {
        var next = _journalEntryRepository.GetAll()
            .Where(entry => entry.EntryDate.Date > _currentPageDate)
            .OrderBy(entry => entry.EntryDate)
            .FirstOrDefault();
        if (next is not null) NavigateToDate(next.EntryDate);
    }

    // The page for "today" (or any browsed date) has no db row until the user actually writes
    // something - avoids littering the journal with empty entries for dates merely browsed past.
    private JournalEntry EnsureSelectedEntryExists()
    {
        if (_selectedEntry is not null) return _selectedEntry;

        var entry = new JournalEntry { Title = string.Empty, EntryDate = _currentPageDate };
        entry.Id = _journalEntryRepository.Add(entry);
        _selectedEntry = entry;
        UpdateDeleteEntryButton();
        RefreshCalendarChips();
        return entry;
    }

    // « Supprimer cette entrée » only where there is an entry: a day merely browsed has no row, and the
    // button did nothing there.
    private void UpdateDeleteEntryButton() =>
        DeleteEntryButton.Visibility = _selectedEntry is null ? Visibility.Collapsed : Visibility.Visible;

    // What is typed on the journal page and not saved yet (the focused field has had no LostFocus).
    // A day with nothing typed still gets no row.
    private void FlushEntryEdits()
    {
        var title = EntryTitleInput.Text.Trim();
        var text = EntryTextInput.Text;
        var tags = FieldTags();

        if (_selectedEntry is null)
        {
            if (title.Length == 0 && text.Length == 0 && tags.Length == 0) return;
        }
        else if ((_selectedEntry.Title ?? string.Empty) == title && (_selectedEntry.Text ?? string.Empty) == text
                 && (_selectedEntry.Tags ?? string.Empty) == tags)
        {
            return;
        }

        var entry = EnsureSelectedEntryExists();
        entry.Title = title;
        entry.Text = text;
        entry.Tags = tags;
        _journalEntryRepository.Update(entry.Id, entry.Title, entry.Text, entry.EntryDate, entry.Tags);
    }

    private void EntryTitleInput_OnLostFocus(object sender, RoutedEventArgs e)
    {
        var title = EntryTitleInput.Text.Trim();
        if (_selectedEntry is null && title.Length == 0) return;

        var entry = EnsureSelectedEntryExists();
        entry.Title = title;
        _journalEntryRepository.Update(entry.Id, entry.Title, entry.Text, entry.EntryDate, entry.Tags);
        if (JournalFilterActive) RefreshJournalSearch();
    }

    private void EntryTextInput_OnLostFocus(object sender, RoutedEventArgs e)
    {
        if (_selectedEntry is null && EntryTextInput.Text.Length == 0) return;

        var entry = EnsureSelectedEntryExists();
        entry.Text = EntryTextInput.Text;
        _journalEntryRepository.Update(entry.Id, entry.Title, entry.Text, entry.EntryDate, entry.Tags);
        if (JournalFilterActive) RefreshJournalSearch();
    }

    private void EntryTagsInput_OnLostFocus(object sender, RoutedEventArgs e)
    {
        EntryTagSuggestionsPanel.Children.Clear();
        EntryTagSuggestionsPanel.Visibility = Visibility.Collapsed;
        var tags = FieldTags();
        if (tags == (_selectedEntry?.Tags ?? string.Empty)) return;

        var entry = EnsureSelectedEntryExists();
        entry.Tags = tags;
        _journalEntryRepository.Update(entry.Id, entry.Title, entry.Text, entry.EntryDate, entry.Tags);
        EntryTagsInput.Text = entry.Tags;
        RenderEntryTags();
    }

    // The Tags field as the entry's Tags column: each tag once, « , »-separated; the stored spelling when it says the same.
    private string FieldTags()
    {
        var typed = string.Join(", ", JournalSearch.ParseTags(EntryTagsInput.Text));
        var stored = _selectedEntry?.Tags ?? string.Empty;
        return typed == string.Join(", ", JournalSearch.ParseTags(stored)) ? stored : typed;
    }

    private void RefreshEntryPhotos()
    {
        EntryPhotosPanel.Children.Clear();
        EntryPhotosSummary.Text = string.Empty;
        if (_selectedEntry is null) return;

        var photos = _journalPhotoRepository.GetByEntry(_selectedEntry.Id);
        EntryPhotosSummary.Text = photos.Count switch { 0 => string.Empty, 1 => "1 photo", var n => $"{n} photos" };
        foreach (var photo in photos)
        {
            var image = new Image
            {
                Source = LoadImage(MediaStorage.ResolveFullPath(photo.ImagePath)),
                Height = 90,
                Stretch = Stretch.Uniform,
                Margin = new Thickness(0, 0, 6, 6),
                Cursor = Cursors.Hand,
                ToolTip = "Ouvrir en grand"
            };
            // A click opens the photo large, with the entry's other photos to step through and a "save as".
            image.MouseLeftButtonUp += (_, _) =>
            {
                var paths = photos.Select(p => MediaStorage.ResolveFullPath(p.ImagePath)).ToList();
                var ids = photos.Select(p => (long)p.Id).ToList();
                var viewer = new PhotoViewerWindow(paths, photos.ToList().IndexOf(photo), "JournalPhoto", ids) { Owner = Window.GetWindow(this) };
                viewer.ShowDialog();
                if (viewer.ImagesChanged) RefreshEntryPhotos();
            };

            // Right-click: edit (or undo the edit), or upscale, without opening it.
            var menu = new ContextMenu();
            var editItem = new MenuItem { Header = ImageEditing.EditLabel };
            editItem.Click += (_, _) => { if (ImageEditing.Edit(this, "JournalPhoto", photo.Id) is not null) RefreshEntryPhotos(); };
            menu.Items.Add(editItem);
            if (ImageEditing.IsEdited(photo.ImagePath))
            {
                if (ImageEditing.HasPreviousStep(photo.ImagePath))
                {
                    var undoItem = new MenuItem { Header = ImageEditing.UndoLabel };
                    undoItem.Click += (_, _) => { if (ImageEditing.Undo(this, "JournalPhoto", photo.Id) is not null) RefreshEntryPhotos(); };
                    menu.Items.Add(undoItem);
                }
                var revertItem = new MenuItem { Header = ImageEditing.RevertLabel };
                revertItem.Click += (_, _) => { if (ImageEditing.Revert(this, "JournalPhoto", photo.Id) is not null) RefreshEntryPhotos(); };
                menu.Items.Add(revertItem);
                var finalItem = new MenuItem { Header = ImageEditing.FinalLabel };
                finalItem.Click += (_, _) => { if (ImageEditing.MakeFinal(this, "JournalPhoto", photo.Id) is not null) RefreshEntryPhotos(); };
                menu.Items.Add(finalItem);
            }
            if (UpscaleAction.Available)
            {
                var upscaleItem = new MenuItem { Header = UpscaleAction.Label };
                upscaleItem.Click += async (_, _) => await UpscaleAction.RequestAsync(image, "JournalPhoto", photo.Id);
                menu.Items.Add(upscaleItem);
            }
            FollowSectionTheme(menu);
            image.ContextMenu = menu;

            var deleteButton = new Button
            {
                Content = "✕",
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Foreground = (Brush)Application.Current.FindResource("TextMutedBrush"),
                Cursor = Cursors.Hand,
                VerticalAlignment = VerticalAlignment.Top,
                HorizontalAlignment = HorizontalAlignment.Right
            };
            deleteButton.Click += (_, e) =>
            {
                e.Handled = true;
                if (!ConfirmDelete.ToBin("Supprimer cette photo du journal ?")) return;
                _journalPhotoRepository.Delete(photo.Id); // to the bin: the file stays until the bin lets it go
                RefreshEntryPhotos();
            };

            var grid = new Grid();
            grid.Children.Add(image);
            if (MediaKinds.IsVideo(photo.ImagePath))
            {
                // No editing or upscaling for a video: only the play mark over its poster.
                image.ContextMenu = null;
                image.ToolTip = "Lire la vidéo";
                var badge = VideoPosters.Badge(30);
                badge.Margin = new Thickness(0, 0, 6, 6);
                grid.Children.Add(badge);
            }
            grid.Children.Add(deleteButton);
            // A frame with no look in Classique; a print laid on the page, tilted one way or the other, in Nouveau.
            var frame = new Border { Child = grid };
            frame.SetResourceReference(StyleProperty, EntryPhotosPanel.Children.Count % 2 == 0 ? "JournalPhotoFrameStyleA" : "JournalPhotoFrameStyleB");
            EntryPhotosPanel.Children.Add(frame);
        }
    }

    // Several photos or videos at once (Ctrl / Maj in the dialog), added in the order chosen.
    private void AddEntryPhotoButton_OnClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = MediaKinds.PicturesAndVideosFilter, Multiselect = true };
        ProfileDialogs.Quiet(dialog);
        if (dialog.ShowDialog() != true || dialog.FileNames.Length == 0) return;

        var entry = EnsureSelectedEntryExists();
        foreach (var file in dialog.FileNames)
        {
            var relativePath = _mediaStorage.ImportJournalPhoto(file);
            _journalPhotoRepository.Add(new JournalPhoto { EntryId = entry.Id, ImagePath = relativePath });
        }
        RefreshEntryPhotos();
    }

    // In a profile slot only: entries of the default root brought here (SlotIntakeWindow).
    private void IntakeEntriesButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (SlotIntakeWindow.Show(this, SlotIntakeWindow.Kind.Entries) == 0) return;
        RefreshCalendarChips();
        NavigateToDate(_currentPageDate);
    }

    private void DeleteEntryButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_selectedEntry is null) return;
        // To the bin with its photos and observations (they stay attached to it, and come back with it).
        if (!ConfirmDelete.ToBin($"Supprimer l'entrée du {_currentPageDate:d MMMM yyyy}, avec ses photos et ses observations ?",
                "JournalEntry", _selectedEntry.Id)) return;

        RefreshCalendarChips();
        NavigateToDate(_currentPageDate);
    }
}
