using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AkashicRecords.Domain;
using AkashicRecords.Infrastructure.Persistence;

namespace AkashicRecords.App.Views;

// « Style de l'app » = Nouveau: the calendar as a planner (Themes\Redesign\Calendrier.*). One bar on top (range, ‹ Aujourd'hui ›,
// filters, actions, Jour | Semaine | Mois), the days laid out over the hours (Jour, Semaine) or the month as a ruled grid,
// and the chosen day + what is coming in a column on the right, where the forms open as before. Classique never runs
// any of this: it keeps the month card and the agenda exactly as they were.
public partial class CalendarView
{
    private readonly Themes.SectionStyler _styler;

    private enum CalViewMode { Day, Week, Month }

    private CalViewMode _viewMode = CalViewMode.Week;

    /// <summary>The planner paints its own translucent page in Nouveau (MainWindow drops its backdrop).</summary>
    public bool OwnsPage => _styler.IsNew;

    /// <summary>« Style de l'app » or « Thème » changed: restyles the open screen at once.</summary>
    public void ApplyAppStyle()
    {
        if (!_styler.Apply()) return;
        ApplyLayout();
        RefreshAll();
        if (FormRoot.Visibility == Visibility.Visible) RenderLinks();
    }

    // The parts of the layout that are not styles: the columns' widths and the month grid's margin.
    private void ApplyLayout()
    {
        var isNew = _styler.IsNew;
        GridColumn.Width = isNew ? new GridLength(1, GridUnitType.Star) : new GridLength(540);
        if (isNew) UpdateSideWidth();
        else SideColumn.Width = new GridLength(1, GridUnitType.Star);
        MonthGrid.Margin = isNew ? new Thickness(16, 0, 16, 0) : new Thickness(0);
        UpdateModeButtons();
    }

    // The right column: the day and what is coming; wider while a form or the notification settings are open in it.
    private void UpdateSideWidth()
    {
        if (!_styler.IsNew) return;
        var wide = FormRoot.Visibility == Visibility.Visible || SettingsRoot.Visibility == Visibility.Visible;
        SideColumn.Width = new GridLength(wide ? 600 : 440);
    }

    private void ViewModeButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string tag } && Enum.TryParse<CalViewMode>(tag, out var mode)) _viewMode = mode;
        _displayMonth = new DateTime(_selectedDate.Year, _selectedDate.Month, 1);
        UpdateModeButtons();
        RefreshAll();
    }

    private void UpdateModeButtons()
    {
        DayModeButton.IsChecked = _viewMode == CalViewMode.Day;
        WeekModeButton.IsChecked = _viewMode == CalViewMode.Week;
        MonthModeButton.IsChecked = _viewMode == CalViewMode.Month;
    }

    private void PreviousRangeButton_OnClick(object sender, RoutedEventArgs e) => ShiftRange(-1);

    private void NextRangeButton_OnClick(object sender, RoutedEventArgs e) => ShiftRange(1);

    private void ShiftRange(int delta)
    {
        switch (_viewMode)
        {
            case CalViewMode.Month: ShiftMonth(delta); break;
            case CalViewMode.Week: NavigateToDay(_selectedDate.AddDays(7 * delta)); break;
            default: NavigateToDay(_selectedDate.AddDays(delta)); break;
        }
    }

    private void UpdateRangeHeader()
    {
        var culture = CultureInfo.CurrentCulture;
        RangeHeader.Text = _viewMode switch
        {
            CalViewMode.Month => Capitalize(_displayMonth.ToString("MMMM yyyy", culture)),
            CalViewMode.Day => Capitalize(_selectedDate.ToString("dddd d MMMM", culture)),
            _ => WeekLabel(WeekStart(_selectedDate)),
        };
    }

    private static DateTime WeekStart(DateTime day) => day.Date.AddDays(-(((int)day.DayOfWeek + 6) % 7));

    // "30 nov. – 6 déc.", or "7 – 13 déc." inside one month.
    private static string WeekLabel(DateTime monday)
    {
        var culture = CultureInfo.CurrentCulture;
        var sunday = monday.AddDays(6);
        return monday.Month == sunday.Month
            ? $"{monday.Day} – {sunday.ToString("d MMM", culture)}"
            : $"{monday.ToString("d MMM", culture)} – {sunday.ToString("d MMM", culture)}";
    }

    // ------------------------------------------------------------------ colours

    private static string CategoryToken(AgendaItem item) => item.Source switch
    {
        AgendaSource.Birthday => "Rd.Cal.Birthday",
        AgendaSource.Deadline => "Rd.Cal.Deadline",
        _ => item.EventKind switch
        {
            CalendarEventKind.Sortie => "Rd.Cal.Sortie",
            CalendarEventKind.Plan => "Rd.Cal.Plan",
            CalendarEventKind.Voyage => "Rd.Cal.Voyage",
            CalendarEventKind.Rendezvous => "Rd.Cal.Rendezvous",
            _ => "Rd.Cal.Autre",
        },
    };

    // The source's colour: the section's token in Nouveau, the classic palette otherwise.
    private Brush CategoryBrush(AgendaItem item) =>
        _styler.Brush(CategoryToken(item)) ?? new SolidColorBrush(ColorFor(item));

    // An event block's fill: a little of its colour on the card (opaque, so the hour lines stay under it).
    private Brush EventFill(AgendaItem item)
    {
        var color = CategoryBrush(item) is SolidColorBrush solid ? solid.Color : ColorFor(item);
        var share = _styler.Applied?["Rd.Cal.EventTint"] is double t ? t : 0.12;
        var page = (_styler.Brush("Rd.Surface") as SolidColorBrush)?.Color ?? Colors.White;
        byte Mix(byte a, byte b) => (byte)Math.Round(a * (1 - share) + b * share);
        var fill = new SolidColorBrush(Color.FromRgb(Mix(page.R, color.R), Mix(page.G, color.G), Mix(page.B, color.B)));
        fill.Freeze();
        return fill;
    }

    // Opens what a block stands for: its form when it can be edited here, its day; a deadline opens its project.
    private void OpenPlannerItem(AgendaItem item)
    {
        if (item.Source == AgendaSource.Deadline) { OpenDeadlineProject(item.RefId); return; }
        NavigateToDay(item.Date);
        OpenEditForm(item);
    }

    // ------------------------------------------------------------------ Jour / Semaine

    // The days side by side over the hours (8 h – 20 h, stretched to the earliest and latest timed item). Items without
    // an hour (birthdays, deadlines, all-day events, the following days of a trip) sit in a strip under the day's name.
    // The app stores no duration, so a timed event takes one hour.
    private void BuildTimeGrid()
    {
        var days = _viewMode == CalViewMode.Day
            ? new[] { _selectedDate.Date }
            : Enumerable.Range(0, 7).Select(i => WeekStart(_selectedDate).AddDays(i)).ToArray();
        var items = GetVisibleRange(days[0], days[^1]);
        var timed = items.Where(i => i.Hour is not null).ToList();
        var first = Math.Min(8, timed.Count > 0 ? timed.Min(i => i.Hour!.Value) : 8);
        var last = Math.Max(20, timed.Count > 0 ? Math.Min(24, timed.Max(i => i.Hour!.Value) + 1) : 20);
        var hours = last - first;
        var slots = hours * 4; // quarter hours
        const int body = 2;    // rows 0 and 1: the day's name, the all-day strip

        var grid = new Grid { Margin = new Thickness(0, 0, 16, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(56) });
        foreach (var _ in days) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(40) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (var i = 0; i < slots; i++) grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        for (var d = 0; d < days.Length; d++)
        {
            var day = days[d];
            var column = new Border { BorderThickness = new Thickness(d == 0 ? 1 : 0, 0, 1, 0), Background = Brushes.Transparent };
            column.SetResourceReference(Border.BorderBrushProperty, "Rd.Cal.GridLine");
            if (day == DateTime.Today) column.SetResourceReference(Border.BackgroundProperty, "Rd.Cal.TodayBg");
            column.MouseLeftButtonUp += (_, _) => { if (day != _selectedDate.Date) NavigateToDay(day); };
            Grid.SetColumn(column, d + 1);
            Grid.SetRowSpan(column, body + slots);
            grid.Children.Add(column);
        }

        for (var h = 0; h < hours; h++)
        {
            var line = new Border { BorderThickness = new Thickness(0, 1, 0, 0), IsHitTestVisible = false };
            line.SetResourceReference(Border.BorderBrushProperty, "Rd.Cal.GridLine");
            Grid.SetRow(line, body + h * 4);
            Grid.SetRowSpan(line, 4);
            Grid.SetColumn(line, 1);
            Grid.SetColumnSpan(line, days.Length);
            grid.Children.Add(line);

            var label = new TextBlock
            {
                Text = $"{first + h}h",
                FontSize = 12,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 3, 10, 0),
            };
            label.SetResourceReference(TextBlock.ForegroundProperty, "Rd.InkFaint");
            Grid.SetRow(label, body + h * 4);
            Grid.SetRowSpan(label, 4);
            grid.Children.Add(label);
        }

        for (var d = 0; d < days.Length; d++)
        {
            var day = days[d];
            grid.Children.Add(BuildPlannerDayHeader(day, d + 1));

            var allDay = new StackPanel { Margin = new Thickness(5, 0, 5, 4) };
            foreach (var item in items.Where(i => i.Date.Date == day && i.Hour is null)) allDay.Children.Add(BuildPlannerChip(item, false));
            Grid.SetRow(allDay, 1);
            Grid.SetColumn(allDay, d + 1);
            grid.Children.Add(allDay);

            // Timed events, in clusters of the ones that overlap (each one hour long), side by side inside a cluster.
            var dayTimed = timed.Where(i => i.Date.Date == day)
                .Select(i => (Item: i, Start: (i.Hour!.Value - first) * 4 + (i.Minute ?? 0) / 15))
                .OrderBy(e => e.Start).ToList();
            var index = 0;
            while (index < dayTimed.Count)
            {
                var cluster = new List<(AgendaItem Item, int Start)> { dayTimed[index] };
                var end = dayTimed[index].Start + 4;
                while (++index < dayTimed.Count && dayTimed[index].Start < end)
                {
                    cluster.Add(dayTimed[index]);
                    end = Math.Max(end, dayTimed[index].Start + 4);
                }
                end = Math.Min(end, slots);
                var start = cluster[0].Start;
                var host = new Grid();
                for (var r = start; r < end; r++) host.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
                foreach (var _ in cluster) host.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                for (var c = 0; c < cluster.Count; c++)
                {
                    var block = BuildPlannerEvent(cluster[c].Item);
                    Grid.SetRow(block, cluster[c].Start - start);
                    Grid.SetRowSpan(block, Math.Max(1, Math.Min(4, end - cluster[c].Start)));
                    Grid.SetColumn(block, c);
                    host.Children.Add(block);
                }
                Grid.SetRow(host, body + start);
                Grid.SetRowSpan(host, end - start);
                Grid.SetColumn(host, d + 1);
                grid.Children.Add(host);
            }
        }

        TimeGridHost.Children.Clear();
        TimeGridHost.Children.Add(grid);
    }

    private Border BuildPlannerDayHeader(DateTime day, int column)
    {
        var isToday = day == DateTime.Today;
        var isSelected = day == _selectedDate.Date;
        var culture = CultureInfo.CurrentCulture;
        var text = new TextBlock
        {
            Text = _viewMode == CalViewMode.Day ? day.ToString("dddd d MMMM", culture) : day.ToString("ddd d", culture),
            FontSize = 13,
            FontWeight = isToday || isSelected ? FontWeights.Bold : FontWeights.Medium,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        text.SetResourceReference(TextBlock.ForegroundProperty, isToday ? "Rd.Cal.TodayInk" : isSelected ? "Rd.Ink" : "Rd.InkSoft");
        var header = new Border
        {
            Child = text,
            CornerRadius = new CornerRadius(8),
            Margin = new Thickness(8, 5, 8, 5),
            Background = Brushes.Transparent,
            Cursor = Cursors.Hand,
        };
        if (isSelected) header.SetResourceReference(Border.BackgroundProperty, "Rd.Selection");
        header.MouseLeftButtonUp += (_, _) => NavigateToDay(day);
        Grid.SetColumn(header, column);
        return header;
    }

    // A one-line item (all-day strip, month cell): a soft fill, a coloured edge, the title.
    private Border BuildPlannerChip(AgendaItem item, bool withTime)
    {
        var title = item.Source == AgendaSource.Birthday && withTime ? CalendarService.BirthdayChipName(item.Title) : item.Title;
        var text = new Emoji.Wpf.TextBlock
        {
            Text = withTime && item.TimeText.Length > 0 ? $"{item.TimeText}  {title}" : title,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        text.SetResourceReference(TextBlock.ForegroundProperty, "Rd.Ink");
        var chip = new Border
        {
            Child = text,
            Background = EventFill(item),
            BorderBrush = CategoryBrush(item),
            BorderThickness = new Thickness(3, 0, 0, 0),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(6, 2, 6, 3),
            Margin = new Thickness(0, 0, 0, 3),
            Cursor = Cursors.Hand,
            ToolTip = item.Subtitle.Length > 0 ? $"{item.Title} · {item.Subtitle}" : item.Title,
        };
        chip.MouseLeftButtonUp += (_, e) => { e.Handled = true; OpenPlannerItem(item); };
        return chip;
    }

    // A timed event over the hours: title, then the time and where.
    private Border BuildPlannerEvent(AgendaItem item)
    {
        var stack = new StackPanel();
        var title = new Emoji.Wpf.TextBlock
        {
            Text = item.Title,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        title.SetResourceReference(TextBlock.ForegroundProperty, "Rd.Ink");
        stack.Children.Add(title);
        var detail = item.Subtitle.Length > 0 ? $"{item.TimeText} · {item.Subtitle}" : item.TimeText;
        var sub = new Emoji.Wpf.TextBlock { Text = detail, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };
        sub.SetResourceReference(TextBlock.ForegroundProperty, "Rd.InkSoft");
        stack.Children.Add(sub);
        var block = new Border
        {
            Child = stack,
            Background = EventFill(item),
            BorderBrush = CategoryBrush(item),
            BorderThickness = new Thickness(3, 0, 0, 0),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(7, 4, 6, 4),
            Margin = new Thickness(4, 1, 4, 2),
            ClipToBounds = true,
            Cursor = Cursors.Hand,
            ToolTip = $"{item.Title}\n{detail}",
        };
        block.MouseLeftButtonUp += (_, e) => { e.Handled = true; OpenPlannerItem(item); };
        return block;
    }

    // ------------------------------------------------------------------ Mois

    // The month as a ruled grid: thin lines, the day's number (today in a filled pill), up to three items, then "+N".
    private Border BuildPlannerDayCell(DateTime date, int slot)
    {
        var inMonth = date.Month == _displayMonth.Month;
        var isToday = date.Date == DateTime.Today;
        var isSelected = date.Date == _selectedDate.Date;
        var dayItems = _monthItems.Where(i => i.Date.Date == date.Date).ToList();

        var stack = new StackPanel();
        var number = new TextBlock
        {
            Text = date.Day.ToString(CultureInfo.CurrentCulture),
            FontSize = 13,
            FontWeight = isToday ? FontWeights.Bold : FontWeights.Medium,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        number.SetResourceReference(TextBlock.ForegroundProperty, isToday ? "Rd.OnAccent" : inMonth ? "Rd.InkSoft" : "Rd.InkFaint");
        var pill = new Border
        {
            Child = number,
            MinWidth = 26,
            Height = 26,
            CornerRadius = new CornerRadius(13),
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 0, 0, 4),
            Padding = new Thickness(4, 0, 4, 0),
        };
        if (isToday) pill.SetResourceReference(Border.BackgroundProperty, "Rd.Accent");
        stack.Children.Add(pill);
        foreach (var item in dayItems.Take(3)) stack.Children.Add(BuildPlannerChip(item, true));
        if (dayItems.Count > 3)
        {
            var more = new TextBlock { Text = $"+{dayItems.Count - 3} autre(s)", FontSize = 12, Margin = new Thickness(2, 0, 0, 0) };
            more.SetResourceReference(TextBlock.ForegroundProperty, "Rd.InkMuted");
            stack.Children.Add(more);
        }

        var cell = new Border
        {
            Child = new ScrollViewer
            {
                Content = stack,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Focusable = false,
            },
            BorderThickness = new Thickness(slot % 7 == 0 ? 1 : 0, slot < 7 ? 1 : 0, 1, 1),
            Padding = new Thickness(8, 6, 8, 4),
            Background = Brushes.Transparent,
            Cursor = Cursors.Hand,
            Opacity = inMonth ? 1.0 : 0.6,
        };
        cell.SetResourceReference(Border.BorderBrushProperty, "Rd.Cal.GridLine");
        if (isSelected) cell.SetResourceReference(Border.BackgroundProperty, "Rd.Selection");
        else if (isToday) cell.SetResourceReference(Border.BackgroundProperty, "Rd.Cal.TodayBg");
        var clicked = date;
        cell.MouseLeftButtonUp += (_, _) => NavigateToDay(clicked);
        return cell;
    }
}
