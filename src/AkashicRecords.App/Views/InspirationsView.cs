using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AkashicRecords.Domain;
using AkashicRecords.Infrastructure.Persistence;

namespace AkashicRecords.App.Views;

/// <summary>
/// Art › Inspirations (mockup collections-listes #5): text kept for later — quotes, memories, ideas, poem sources, « Mon
/// expression », artists to discover, activities, reminders. On the left the kinds with their counts (« Tout » first), on
/// the right the cards in columns, a search box and « + Ajouter ». A click on a card edits it (kind, title, text, author,
/// tags) or puts it in the Akashic bin. A quote shows its text in a serif face with « — Author ». Nouveau: the Art
/// archive's gold (the ArchiveArt dictionary JournauxView merges for this tab); Classique: the app's plain surfaces.
/// Same table and screen on the phone (journaux/Inspirations.kt), synced (Inspiration).
/// </summary>
public sealed class InspirationsView : UserControl
{
    private readonly InspirationRepository _repository = new(new SqliteConnectionFactory());
    private readonly StackPanel _kinds = new() { Margin = new Thickness(16, 18, 16, 16) };
    private readonly TextBlock _heading = new() { FontSize = 30, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBox _search = new() { Width = 260, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _add = new() { Content = "+ Ajouter", VerticalAlignment = VerticalAlignment.Center };
    private readonly Grid _columns = new();
    private readonly TextBlock _empty = new() { FontSize = 14, Margin = new Thickness(0, 30, 0, 0), TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
    private readonly Border _side = new() { BorderThickness = new Thickness(0, 0, 1, 0) };

    private IReadOnlyList<Inspiration> _all = [];
    private string? _kind; // null = « Tout »
    private bool _isNew;
    private int _columnCount;

    public InspirationsView()
    {
        var root = new Grid();
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(280) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        _side.Child = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _kinds };
        root.Children.Add(_side);

        var main = new Grid { Margin = new Thickness(32, 22, 32, 0) };
        main.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        main.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 18), LastChildFill = true };
        var tools = new StackPanel { Orientation = Orientation.Horizontal };
        tools.Children.Add(_search);
        tools.Children.Add(_add);
        DockPanel.SetDock(tools, Dock.Right);
        top.Children.Add(tools);
        top.Children.Add(_heading);
        main.Children.Add(top);
        var list = new StackPanel();
        list.Children.Add(_empty);
        list.Children.Add(_columns);
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = list, Padding = new Thickness(0, 0, 0, 24) };
        Grid.SetRow(scroll, 1);
        main.Children.Add(scroll);
        Grid.SetColumn(main, 1);
        root.Children.Add(main);
        Content = root;

        TextHint.SetText(_search, "Chercher…");
        _search.TextChanged += (_, _) => ShowCards();
        _add.Click += (_, _) => Edit(null);
        SizeChanged += (_, _) => { if (ColumnsFor(ActualWidth) != _columnCount) ShowCards(); };
        Loaded += (_, _) => Refresh();
        ApplyStyle(false);
    }

    /// <summary>« Style de l'app »: Nouveau (the Art archive's gold tokens) or Classique (the app's plain surfaces).</summary>
    public void ApplyStyle(bool isNew)
    {
        _isNew = isNew;
        _search.SetResourceReference(StyleProperty, "DarkTextBoxStyle");
        _add.SetResourceReference(StyleProperty, isNew ? "Rd.PrimaryButton" : "PrimaryButtonStyle");
        _heading.SetResourceReference(TextBlock.ForegroundProperty, isNew ? "Rd.AccentText" : "TextBrush");
        _empty.SetResourceReference(TextBlock.ForegroundProperty, isNew ? "Rd.InkMuted" : "TextMutedBrush");
        _side.SetResourceReference(Border.BorderBrushProperty, isNew ? "Rd.Line" : "AppBorderBrush");
        if (isNew) _side.SetResourceReference(Border.BackgroundProperty, "Rd.PageAlt");
        else _side.Background = Brushes.Transparent;
        if (IsLoaded) Refresh();
    }

    /// <summary>The section's Nouveau dictionary for the editor dialog (JournauxView sets it with the look).</summary>
    public ResourceDictionary? DialogTheme { get; set; }

    private string Key(string newKey, string classicKey) => _isNew ? newKey : classicKey;

    /// <summary>Reads the cards again (after a sync, a restore from the bin…).</summary>
    public void Refresh()
    {
        _all = _repository.GetAll();
        ShowKinds();
        ShowCards();
    }

    /// <summary>Opens a card for editing (search hit).</summary>
    public void OpenCard(int id)
    {
        Refresh();
        if (_all.FirstOrDefault(c => c.Id == id) is { } card) Edit(card);
    }

    private void ShowKinds()
    {
        _kinds.Children.Clear();
        var label = new TextBlock { Text = "INSPIRATIONS", FontSize = 11, FontWeight = FontWeights.SemiBold, Margin = new Thickness(8, 0, 0, 12) };
        label.SetResourceReference(TextBlock.ForegroundProperty, Key("Rd.InkFaint", "TextMutedBrush"));
        _kinds.Children.Add(label);
        _kinds.Children.Add(KindRow(null, "Tout", _all.Count));
        foreach (var kind in Inspirations.Kinds)
            _kinds.Children.Add(KindRow(kind, Inspirations.PluralLabel(kind), _all.Count(c => c.Kind == kind)));
    }

    private Button KindRow(string? kind, string name, int count)
    {
        var selected = _kind == kind;
        var row = new DockPanel { LastChildFill = true };
        var number = new TextBlock { Text = count.ToString(CultureInfo.CurrentCulture), FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(number, Dock.Right);
        row.Children.Add(number);
        var text = new TextBlock { Text = name, FontSize = 14, FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(text);
        var frame = new Border { Padding = new Thickness(12, 9, 12, 9), CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 0, 0, 4), Child = row };
        if (selected)
        {
            frame.SetResourceReference(Border.BackgroundProperty, Key("Rd.Tint", "Surface2Brush"));
            text.SetResourceReference(TextBlock.ForegroundProperty, Key("Rd.AccentText", "TextBrush"));
            number.SetResourceReference(TextBlock.ForegroundProperty, Key("Rd.AccentText", "TextBrush"));
        }
        else
        {
            frame.Background = Brushes.Transparent;
            text.SetResourceReference(TextBlock.ForegroundProperty, Key("Rd.InkSoft", "TextBrush"));
            number.SetResourceReference(TextBlock.ForegroundProperty, Key("Rd.InkMuted", "TextMutedBrush"));
        }
        var button = new Button { Content = frame, Cursor = Cursors.Hand, Template = PlainTemplate(), HorizontalContentAlignment = HorizontalAlignment.Stretch, MinHeight = 40 };
        button.Click += (_, _) => { _kind = kind; ShowKinds(); ShowCards(); };
        return button;
    }

    private static int ColumnsFor(double width) => Math.Clamp((int)((width - 280 - 64) / 330), 1, 4);

    private void ShowCards()
    {
        _heading.Text = _kind is null ? "Tout" : Inspirations.PluralLabel(_kind);
        var query = _search.Text;
        var shown = _all.Where(c => (_kind is null || c.Kind == _kind) && Inspirations.Matches(query, c.Title, c.Body, c.Author, c.Tags)).ToList();
        _columnCount = ColumnsFor(ActualWidth > 0 ? ActualWidth : 1400);
        _columns.Children.Clear();
        _columns.ColumnDefinitions.Clear();
        var stacks = new List<StackPanel>();
        for (var i = 0; i < _columnCount; i++)
        {
            _columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var stack = new StackPanel { Margin = new Thickness(i == 0 ? 0 : 9, 0, i == _columnCount - 1 ? 0 : 9, 0) };
            Grid.SetColumn(stack, i);
            _columns.Children.Add(stack);
            stacks.Add(stack);
        }
        for (var i = 0; i < shown.Count; i++) stacks[i % _columnCount].Children.Add(Card(shown[i]));

        _empty.Visibility = shown.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        _empty.Text = _all.Count == 0
            ? "Rien ici pour l'instant. « + Ajouter » garde une citation, un souvenir, une idée, une source de poème…"
            : query.Trim().Length > 0 ? $"Rien ne contient « {query.Trim()} »." : "Rien de cette sorte pour l'instant.";
    }

    private FrameworkElement Card(Inspiration card)
    {
        var stack = new StackPanel();
        var kicker = new TextBlock { Text = Inspirations.Label(card.Kind).ToUpper(CultureInfo.CurrentCulture), FontSize = 11, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 8) };
        kicker.SetResourceReference(TextBlock.ForegroundProperty, Key("Rd.AccentText", "AccentBrush"));
        stack.Children.Add(kicker);

        var quote = card.Kind == Inspirations.Quote;
        if (card.Title.Length > 0 && !(quote && card.Body.Length > 0 && card.Title == card.Body))
        {
            var title = new Emoji.Wpf.TextBlock { Text = card.Title, FontSize = 15, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6) };
            title.SetResourceReference(TextBlock.ForegroundProperty, Key("Rd.Ink", "TextBrush"));
            stack.Children.Add(title);
        }
        if (card.Body.Length > 0)
        {
            // The text as it was typed (its line breaks too), cut after a few lines on the card; whole in the editor.
            var body = new Emoji.Wpf.TextBlock
            {
                Text = quote ? $"« {card.Body.Trim()} »" : card.Body,
                FontSize = quote ? 15.5 : 13.5,
                TextWrapping = TextWrapping.Wrap,
                TextTrimming = TextTrimming.WordEllipsis,
                MaxHeight = quote ? 200 : 150,
                LineHeight = quote ? 22 : 20,
            };
            if (quote)
            {
                if (_isNew) body.SetResourceReference(TextBlock.FontFamilyProperty, "Rd.Font.Quote");
                else body.FontFamily = new FontFamily("Georgia");
            }
            body.SetResourceReference(TextBlock.ForegroundProperty, Key(quote ? "Rd.Ink" : "Rd.InkSoft", "TextBrush"));
            stack.Children.Add(body);
        }
        if (card.Author is { Length: > 0 } author)
        {
            var by = new TextBlock { Text = "— " + author, FontStyle = FontStyles.Italic, FontSize = 13, Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap };
            by.SetResourceReference(TextBlock.ForegroundProperty, Key("Rd.InkMuted", "TextMutedBrush"));
            stack.Children.Add(by);
        }
        var tags = Inspirations.TagList(card.Tags);
        if (tags.Count > 0)
        {
            var row = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
            foreach (var tag in tags)
            {
                var chip = new Border { CornerRadius = new CornerRadius(9), Padding = new Thickness(8, 2, 8, 3), Margin = new Thickness(0, 0, 6, 4), Child = new TextBlock { Text = tag, FontSize = 11.5 } };
                chip.SetResourceReference(Border.BackgroundProperty, Key("Rd.Tint", "Surface3Brush"));
                ((TextBlock)chip.Child).SetResourceReference(TextBlock.ForegroundProperty, Key("Rd.TintInk", "TextBrush"));
                row.Children.Add(chip);
            }
            stack.Children.Add(row);
        }

        var frame = new Border { Padding = new Thickness(18, 16, 18, 16), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 0, 18), Child = stack };
        frame.SetResourceReference(Border.BackgroundProperty, Key("Rd.Surface", "Surface1Brush"));
        frame.SetResourceReference(Border.BorderBrushProperty, Key("Rd.Line", "AppBorderBrush"));
        var button = new Button { Content = frame, Cursor = Cursors.Hand, Template = PlainTemplate(), ToolTip = "Modifier", HorizontalContentAlignment = HorizontalAlignment.Stretch };
        button.Click += (_, _) => Edit(card);
        return button;
    }

    /// <summary>The card's editor (a new one when <paramref name="card"/> is null): kind, title, text, author, tags; « Mettre à la
    /// corbeille » for an existing card.</summary>
    private void Edit(Inspiration? card)
    {
        var kind = new ComboBox { Margin = new Thickness(0, 0, 0, 4) };
        kind.SetResourceReference(StyleProperty, "DarkComboBoxStyle");
        foreach (var k in Inspirations.Kinds) kind.Items.Add(new ComboBoxItem { Content = Inspirations.Label(k), Tag = k });
        var current = card?.Kind ?? _kind ?? Inspirations.Idea;
        kind.SelectedIndex = Math.Max(0, Inspirations.Kinds.ToList().IndexOf(current));
        var title = ThemedDialog.Field(card?.Title ?? "");
        var body = ThemedDialog.Field(card?.Body ?? "");
        body.AcceptsReturn = true;
        body.TextWrapping = TextWrapping.Wrap;
        body.Height = 170;
        body.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        body.VerticalContentAlignment = VerticalAlignment.Top;
        var author = ThemedDialog.Field(card?.Author ?? "");
        var tags = ThemedDialog.Field(card?.Tags ?? "");
        var form = new StackPanel
        {
            Children =
            {
                ThemedDialog.Label("Sorte"), kind,
                ThemedDialog.Label("Titre", 10), title,
                ThemedDialog.Label("Texte (gardé tel quel)", 10), body,
                ThemedDialog.Label("Auteur (pour une citation)", 10), author,
                ThemedDialog.Label("Étiquettes, séparées par des virgules", 10), tags,
            },
        };
        var deleted = false;
        Window? window = null;
        if (card is not null)
        {
            var delete = new Button { Content = "Mettre à la corbeille", Margin = new Thickness(0, 14, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
            delete.SetResourceReference(StyleProperty, "SecondaryButtonStyle");
            delete.Click += (_, _) => { deleted = true; if (window is not null) window.DialogResult = false; };
            form.Children.Add(delete);
        }
        var theme = _isNew ? DialogTheme : null;
        window = ThemedDialog.Build(this, theme, card is null ? "Nouvelle inspiration" : "Modifier l'inspiration", form, "Enregistrer",
            () => title.Text.Trim().Length == 0 && body.Text.Trim().Length == 0 ? "Écris au moins un titre ou un texte." : null);
        window.Loaded += (_, _) => (card is null ? (UIElement)title : body).Focus();
        var saved = window.ShowDialog() == true;
        if (deleted && card is not null)
        {
            ConfirmDelete.ToBin($"Mettre « {(card.Title.Length > 0 ? card.Title : Inspirations.Label(card.Kind))} » à la corbeille ?", "Inspiration", card.Id);
            Refresh();
            return;
        }
        if (!saved) return;
        var item = card ?? new Inspiration();
        item.Kind = (kind.SelectedItem as ComboBoxItem)?.Tag as string ?? Inspirations.Idea;
        item.Title = title.Text.Trim();
        item.Body = body.Text; // kept exactly as typed
        item.Author = author.Text.Trim().Length > 0 ? author.Text.Trim() : null;
        item.Tags = string.Join(", ", Inspirations.TagList(tags.Text));
        if (card is null) _repository.Add(item); else _repository.Update(item);
        Refresh();
    }

    private static ControlTemplate PlainTemplate()
    {
        var template = new ControlTemplate(typeof(Button));
        template.VisualTree = new FrameworkElementFactory(typeof(ContentPresenter));
        return template;
    }
}
