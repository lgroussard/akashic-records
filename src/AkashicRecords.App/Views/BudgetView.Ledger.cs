using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AkashicRecords.Domain;

namespace AkashicRecords.App.Views;

// « Style de l'app » = Nouveau: Budget as a ledger (Themes\Redesign\Budget.*). The overview opens on the month's balance in
// large figures, then the envelopes (what is left in each) beside the month's entries, the ones still to sort marked; the
// income, the trend and the import card follow. Same data, same import and statement logic: only the presentation moves.
// Classique never runs any of this.
public partial class BudgetView
{
    private readonly Themes.SectionStyler _styler;

    /// <summary>The ledger paints its own translucent page in Nouveau (MainWindow drops its backdrop).</summary>
    public bool OwnsPage => _styler.IsNew;

    /// <summary>« Style de l'app » or « Thème » changed: restyles the open screen at once.</summary>
    public void ApplyAppStyle()
    {
        if (!_styler.Apply()) return;
        ApplyLayout();
        RefreshAll();
    }

    private void ApplyLayout()
    {
        EnvelopeColumn.Width = new GridLength(_styler.IsNew ? 480 : 0);
        PlaceImport(_styler.IsNew);
    }

    // Nouveau: the import buttons and their status sit in a bar pinned under every tab (ImportFooter), reachable however
    // long the page gets; the guide opens above it. Classique: all of it stays in the overview's « Importer un relevé » card.
    private void PlaceImport(bool footer)
    {
        static void Move(Border from, Border to) { if (from.Child is { } c) { from.Child = null; to.Child = c; } }
        if (footer)
        {
            Move(CardButtonsHost, FooterButtonsHost);
            Move(CardStatusHost, FooterStatusHost);
            Move(CardGuideHost, FooterGuideHost);
        }
        else
        {
            Move(FooterButtonsHost, CardButtonsHost);
            Move(FooterStatusHost, CardStatusHost);
            Move(FooterGuideHost, CardGuideHost);
        }
        ImportStatus.Margin = new Thickness(0, footer ? 0 : 10, 0, 0);
        ImportCard.Visibility = footer ? Visibility.Collapsed : Visibility.Visible;
        ImportFooter.Visibility = footer ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ImportGuideButton_OnClick(object sender, RoutedEventArgs e) => ImportGuidePopup.IsOpen = !ImportGuidePopup.IsOpen;

    // ------------------------------------------------------------------ colours (classic values outside Nouveau)

    private Brush Tone(string token, Color classic) => _styler.Brush(token) ?? new SolidColorBrush(classic);

    private static Brush Faded(Brush brush, byte alpha)
    {
        if (alpha == 0xFF) return brush;
        var clone = brush.CloneCurrentValue();
        clone.Opacity = alpha / 255.0;
        return clone;
    }

    private Brush OutBrush(byte alpha = 0xFF) => Faded(Tone("Rd.Budget.Out", Color.FromRgb(0xFF, 0x7A, 0x8A)), alpha);

    private Brush InBrush(byte alpha = 0xFF) => Faded(Tone("Rd.Budget.In", Color.FromRgb(0x4A, 0xDE, 0x80)), alpha);

    private Brush TrackBrush(byte alpha) => _styler.Brush("Rd.Budget.Track") ?? new SolidColorBrush(Color.FromArgb(alpha, 0xFF, 0xFF, 0xFF));

    private FontFamily Mono => StyleRoot.TryFindResource("Rd.Font.Mono") as FontFamily ?? new FontFamily("Consolas");

    // "+ 1 850,00" / "− 42,90": the ledger's signed figures, without the currency sign. Zero takes no sign
    // (« Sorties 0,00 » with no outflow, not « + 0,00 »).
    private static string Signed(decimal v) => (v < 0 ? "− " : v > 0 ? "+ " : string.Empty) +Money(Math.Abs(v)).Replace(" €", string.Empty).Replace("€", string.Empty).Trim();

    private TextBlock Text(string text, double size, string ink, FontFamily? family = null, FontWeight? weight = null)
    {
        var block = new TextBlock { Text = text, FontSize = size, FontWeight = weight ?? FontWeights.Normal };
        if (family is not null) block.FontFamily = family;
        block.SetResourceReference(TextBlock.ForegroundProperty, ink);
        return block;
    }

    // ------------------------------------------------------------------ hero + entries

    private void RenderLedger(string? month, IReadOnlyList<BudgetTransaction> scoped, decimal income, decimal expense, decimal net)
    {
        var culture = CultureInfo.CurrentCulture;
        var label = month is not null && DateTime.TryParseExact(month, "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out var m)
            ? m.ToString("MMMM yyyy", culture) : "Toutes les opérations";
        label = char.ToUpper(label[0], culture) + label[1..];

        var hero = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 24) };
        var balance = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom };
        balance.Children.Add(Text($"{label} · solde du mois", 13, "Rd.InkMuted"));
        var figure = Text(Money(net), 52, "Rd.Ink", Mono, FontWeights.Medium);
        figure.Margin = new Thickness(-2, 2, 0, 0);
        balance.Children.Add(figure);
        hero.Children.Add(balance);

        var cells = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(40, 0, 0, 12) };
        void Cell(string name, string value, string ink)
        {
            var cell = new StackPanel { Margin = new Thickness(0, 0, 28, 0) };
            cell.Children.Add(Text(name, 12, "Rd.InkMuted"));
            cell.Children.Add(Text(value, 15, ink, Mono));
            cells.Children.Add(cell);
        }
        Cell("Entrées", Signed(income), "Rd.Budget.In");
        Cell("Sorties", Signed(-expense), "Rd.Ink");
        Cell("Opérations", scoped.Count.ToString(culture), "Rd.Ink");
        hero.Children.Add(cells);
        LedgerHeroHost.Child = hero;

        RenderLedgerEntries(scoped);
    }

    private const int EntriesShown = 40;

    private void RenderLedgerEntries(IReadOnlyList<BudgetTransaction> scoped)
    {
        var cats = _catRepo.GetAll().ToDictionary(c => c.Id, c => c.Name);
        var panel = new StackPanel();

        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var todo = scoped.Count(t => t.CategoryId is null);
        if (todo > 0)
        {
            var link = new TextBlock
            {
                Text = $"{todo} à classer", FontSize = 13, FontWeight = FontWeights.SemiBold,
            };
            link.SetResourceReference(TextBlock.ForegroundProperty, "Rd.AccentText");
            LinkToTransactions(link, "Ouvrir les opérations pour les classer");
            DockPanel.SetDock(link, Dock.Right);
            head.Children.Add(link);
        }
        var title = Text("ÉCRITURES", 11.5, "Rd.InkMuted", weight: FontWeights.SemiBold);
        head.Children.Add(title);
        panel.Children.Add(head);

        Grid Row()
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(90) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
            return grid;
        }
        void Put(Grid grid, UIElement element, int column)
        {
            Grid.SetColumn(element, column);
            grid.Children.Add(element);
        }

        var header = Row();
        Put(header, Text("Date", 12, "Rd.InkFaint"), 0);
        Put(header, Text("Libellé", 12, "Rd.InkFaint"), 1);
        Put(header, Text("Catégorie", 12, "Rd.InkFaint"), 2);
        var amountHead = Text("Montant", 12, "Rd.InkFaint");
        amountHead.HorizontalAlignment = HorizontalAlignment.Right;
        Put(header, amountHead, 3);
        var headerLine = new Border { Child = header, Padding = new Thickness(0, 8, 0, 8), BorderThickness = new Thickness(0, 0, 0, 1) };
        headerLine.SetResourceReference(Border.BorderBrushProperty, "Rd.Ink");
        panel.Children.Add(headerLine);

        foreach (var t in scoped.OrderByDescending(t => t.Date).ThenByDescending(t => t.Id).Take(EntriesShown))
        {
            var unsorted = t.CategoryId is null;
            var row = Row();
            var date = Text(t.Date.ToString("dd/MM", CultureInfo.InvariantCulture), 13, "Rd.InkMuted", Mono);
            date.VerticalAlignment = VerticalAlignment.Center;
            Put(row, date, 0);
            var label = new Emoji.Wpf.TextBlock { Text = t.Label, FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
            label.SetResourceReference(TextBlock.ForegroundProperty, "Rd.Ink");
            Put(row, label, 1);
            var tagText = Text(unsorted ? "À classer" : cats.TryGetValue(t.CategoryId!.Value, out var n) ? n : "—", 12, unsorted ? "Rd.Budget.TodoInk" : "Rd.Budget.TagInk");
            var tag = new Border { Child = tagText, Padding = new Thickness(8, 3, 8, 3), CornerRadius = new CornerRadius(4), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
            tag.SetResourceReference(Border.BackgroundProperty, unsorted ? "Rd.Budget.TodoBg" : "Rd.Budget.TagBg");
            Put(row, tag, 2);
            var amount = Text(Signed(t.Amount), 14, t.Amount > 0 ? "Rd.Budget.In" : "Rd.Ink", Mono);
            amount.HorizontalAlignment = HorizontalAlignment.Right;
            amount.VerticalAlignment = VerticalAlignment.Center;
            Put(row, amount, 3);
            var line = new Border { Child = row, Padding = new Thickness(0, 9, 0, 9), BorderThickness = new Thickness(0, 0, 0, 1) };
            line.SetResourceReference(Border.BorderBrushProperty, "Rd.Line");
            if (unsorted) line.SetResourceReference(Border.BackgroundProperty, "Rd.Budget.TodoRow");
            panel.Children.Add(line);
        }
        if (scoped.Count > EntriesShown)
        {
            var more = Text($"Voir les {scoped.Count} opérations", 13, "Rd.AccentText");
            more.Margin = new Thickness(0, 12, 0, 0);
            LinkToTransactions(more, null);
            panel.Children.Add(more);
        }
        if (scoped.Count == 0) panel.Children.Add(Text("Aucune opération pour cette période.", 13, "Rd.InkFaint"));
        LedgerEntriesHost.Child = panel;

        // Opens Transactions, unless that sub-tab is switched off on this device (the text then stays plain).
        void LinkToTransactions(TextBlock text, string? tip)
        {
            if (TransactionsTab.Visibility != Visibility.Visible) return;
            text.Cursor = Cursors.Hand;
            if (tip is not null) text.ToolTip = tip;
            text.MouseLeftButtonUp += (_, _) => SubTab_OnClick(TransactionsTab, new RoutedEventArgs());
        }
    }

    // ------------------------------------------------------------------ envelopes

    // An envelope: its name, what is left (or how much it is over) in mono, a thin bar of what is spent. Without an
    // envelope amount, what was spent, on a neutral bar scaled to the biggest spending.
    private FrameworkElement BuildEnvelope(string name, decimal spent, decimal? cap, decimal max, bool income = false)
    {
        var outer = new StackPanel { Margin = new Thickness(0, 0, 0, 14) };
        var head = new DockPanel();
        string right;
        string ink;
        double ratio;
        string bar;
        if (income)
        {
            // Money in: what came, against its planned amount when there is one.
            right = cap is { } target && target > 0 ? $"{Money(spent)} / {Money(target)}" : $"{Money(spent)} reçus";
            ink = "Rd.Budget.In";
            ratio = cap is { } t2 && t2 > 0 ? (double)Math.Min(1m, spent / t2) : max > 0 ? (double)Math.Min(1m, spent / max) : 0;
            bar = "Rd.Budget.In";
        }
        else if (cap is { } c && c > 0)
        {
            var left = c - spent;
            right = left >= 0 ? $"{Money(left)} restants" : $"{Money(left)} dépassé";
            ink = left >= 0 ? "Rd.Ink" : "Rd.Budget.OverInk";
            ratio = (double)Math.Min(1m, spent / c);
            bar = left >= 0 ? "Rd.Budget.Ok" : "Rd.Budget.Over";
        }
        else
        {
            right = $"{Money(spent)} dépensés";
            ink = "Rd.InkSoft";
            ratio = max > 0 ? (double)Math.Min(1m, spent / max) : 0;
            bar = "Rd.Budget.Neutral";
        }
        var amount = Text(right, 14, ink, Mono);
        DockPanel.SetDock(amount, Dock.Right);
        head.Children.Add(amount);
        var label = Text(name, 14, "Rd.Ink");
        label.TextTrimming = TextTrimming.CharacterEllipsis;
        head.Children.Add(label);
        outer.Children.Add(head);

        var track = new Grid { Height = 6, Margin = new Thickness(0, 6, 0, 0) };
        track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(ratio <= 0 ? 0.0001 : ratio, GridUnitType.Star) });
        track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(ratio >= 1 ? 0.0001 : 1 - ratio, GridUnitType.Star) });
        var back = new Border { CornerRadius = new CornerRadius(3) };
        back.SetResourceReference(Border.BackgroundProperty, "Rd.Budget.Track");
        Grid.SetColumnSpan(back, 2);
        track.Children.Add(back);
        var fill = new Border { CornerRadius = new CornerRadius(3) };
        fill.SetResourceReference(Border.BackgroundProperty, bar);
        track.Children.Add(fill);
        outer.Children.Add(track);
        return outer;
    }
}
