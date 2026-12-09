using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using AkashicRecords.Domain;

namespace AkashicRecords.App.Views;

/// <summary>
/// Notes in the Nouveau style (« Style de l'app »): a board of sticky notes. A quick bar on top (« Une idée, vite… »,
/// Texte / Liste, search), the notes as small coloured papers in columns, ticks clickable right on the board; a click
/// on a note opens it beside the board with the same actions as the classic editor (pin, text ↔ list, delete).
/// Colours and fonts come from Themes\Redesign\Notes*.xaml through the view's resources.
/// </summary>
public sealed partial class NotesView
{
    private bool _isNew;
    private Grid? _classicRoot;
    private Grid? _boardRoot;
    private readonly TextBox _quick = new();
    private readonly TextBox _boardSearch = new();
    private readonly Grid _columns = new();
    private readonly Border _boardEditor = new();
    private readonly ToggleButton _quickText = new() { Content = "Texte", IsChecked = true };
    private readonly ToggleButton _quickList = new() { Content = "☐ Liste" };
    private int _columnCount;

    // The papers' colours (tokens Rd.Notes.Paper1…5), picked from the note's id so a note keeps its colour.
    private static readonly string[] Papers = { "Rd.Notes.Paper1", "Rd.Notes.Paper2", "Rd.Notes.Paper3", "Rd.Notes.Paper4", "Rd.Notes.Paper5" };
    private static readonly double[] Tilts = { -1, 0.8, 1, -0.6, 0.6, -1.2 };

    /// <summary>« Style de l'app » changed (or first shown): the board in Nouveau, the list + editor in Classique.</summary>
    public void ApplyStyle(bool isNew)
    {
        var target = isNew ? _boardRoot ??= BuildBoard() : _classicRoot;
        if (Content == target)
        {
            // Same style, maybe another « Thème »: the editor's colours are read when it is built.
            if (isNew && IsLoaded) Refresh();
            return;
        }
        SaveOpen();
        _isNew = isNew;
        if (isNew) _open = null;
        Content = target;
        if (IsLoaded) Refresh();
    }

    private Grid BuildBoard()
    {
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition());
        root.ColumnDefinitions.Add(new ColumnDefinition());
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        // Quick bar: type, Enter, it is on the board.
        _quick.SetResourceReference(StyleProperty, "Rd.Notes.QuickBox");
        _quick.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            CreateQuick();
        };
        var hint = Text("Une idée, vite…", "Rd.Notes.QuickHint");
        hint.IsHitTestVisible = false;
        hint.VerticalAlignment = VerticalAlignment.Center;
        _quick.TextChanged += (_, _) => hint.Visibility = _quick.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var quickField = new Grid();
        quickField.Children.Add(_quick);
        quickField.Children.Add(hint);

        foreach (var toggle in new[] { _quickText, _quickList })
        {
            toggle.SetResourceReference(StyleProperty, "Rd.Notes.QuickMode");
            toggle.ToolTip = toggle == _quickText ? "La prochaine note sera du texte" : "La prochaine note sera une liste à cocher";
            toggle.Click += (s, _) =>
            {
                _quickText.IsChecked = s == _quickText;
                _quickList.IsChecked = s == _quickList;
            };
        }
        _boardSearch.SetResourceReference(StyleProperty, "Rd.Notes.SearchBox");
        _boardSearch.ToolTip = "Chercher dans les notes";
        _boardSearch.TextChanged += (_, _) => RefreshBoard();
        var searchHint = Text("⌕  Chercher", "Rd.Notes.SearchHint");
        searchHint.IsHitTestVisible = false;
        searchHint.VerticalAlignment = VerticalAlignment.Center;
        _boardSearch.TextChanged += (_, _) => searchHint.Visibility = _boardSearch.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var searchField = new Grid { Width = 170, Margin = new Thickness(18, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        searchField.Children.Add(_boardSearch);
        searchField.Children.Add(searchHint);

        var bar = new DockPanel();
        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        right.Children.Add(_quickText);
        right.Children.Add(_quickList);
        right.Children.Add(searchField);
        DockPanel.SetDock(right, Dock.Right);
        bar.Children.Add(right);
        bar.Children.Add(quickField);
        var quickCard = new Border { Child = bar };
        quickCard.SetResourceReference(StyleProperty, "Rd.Notes.QuickCard");
        Grid.SetColumnSpan(quickCard, 2);
        root.Children.Add(quickCard);

        // The board: columns of papers, as many as the width allows.
        var scroller = new ScrollViewer { Content = _columns, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(28, 6, 28, 26) };
        scroller.SizeChanged += (_, e) =>
        {
            var count = Math.Max(2, (int)((e.NewSize.Width - 56 + 18) / 330));
            if (count == _columnCount) return;
            _columnCount = count;
            RefreshBoard();
        };
        Grid.SetRow(scroller, 1);
        root.Children.Add(scroller);

        // The open note, beside the board.
        _boardEditor.Visibility = Visibility.Collapsed;
        _boardEditor.Width = 440;
        _boardEditor.Margin = new Thickness(0, 6, 28, 26);
        Grid.SetRow(_boardEditor, 1);
        Grid.SetColumn(_boardEditor, 1);
        root.Children.Add(_boardEditor);
        return root;
    }

    private void CreateQuick()
    {
        var text = _quick.Text.Trim();
        if (text.Length == 0) return;
        SaveOpen();
        var checklist = _quickList.IsChecked == true;
        var now = DateTime.Now;
        var note = new QuickNote { Text = checklist ? "[ ] " + text : text, IsChecklist = checklist, CreatedAt = now, UpdatedAt = now };
        note.Id = _repo.Add(note);
        _notes.Insert(_notes.Count(n => n.IsPinned), note);
        _quick.Clear();
        // A list goes on in the editor (one item per line); a text note stays a quick capture on the board.
        _open = checklist ? note : _open;
        RefreshBoard();
        ShowBoardEditor(focus: checklist);
    }

    private void RefreshBoard()
    {
        _columns.Children.Clear();
        _columns.ColumnDefinitions.Clear();
        var count = Math.Max(2, _columnCount == 0 ? 4 : _columnCount);
        var stacks = new StackPanel[count];
        for (var c = 0; c < count; c++)
        {
            _columns.ColumnDefinitions.Add(new ColumnDefinition());
            stacks[c] = new StackPanel { Margin = new Thickness(c == 0 ? 0 : 9, 0, c == count - 1 ? 0 : 9, 0) };
            Grid.SetColumn(stacks[c], c);
            _columns.Children.Add(stacks[c]);
        }

        var query = _boardSearch.Text.Trim();
        var shown = query.Length == 0 ? _notes : _notes.Where(n => TextFold.Contains(n.Text, query)).ToList();
        if (shown.Count == 0)
        {
            var empty = Text(_notes.Count == 0 ? "Aucune note. Écris une idée dans la barre ci-dessus, puis Entrée." : "Rien ne correspond.", "Rd.Notes.Empty");
            Grid.SetColumnSpan(empty, count);
            _columns.Children.Add(empty);
            return;
        }
        for (var i = 0; i < shown.Count; i++) stacks[i % count].Children.Add(Paper(shown[i]));
    }

    // One sticky note: a title in the hand-written face, then its lines (ticks clickable), then when it was touched.
    private Border Paper(QuickNote note)
    {
        var lines = note.Text.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Trim().Length > 0).ToList();
        var stack = new StackPanel();
        var body = lines;
        if (!note.IsChecklist && lines.Count > 0)
        {
            var title = Text(lines[0], "Rd.Notes.PaperTitle");
            if (note.IsPinned)
            {
                var head = new DockPanel();
                var pin = Text("📌", "Rd.Notes.PaperWhen");
                pin.Margin = new Thickness(8, 4, 0, 0);
                DockPanel.SetDock(pin, Dock.Right);
                head.Children.Add(pin);
                head.Children.Add(title);
                stack.Children.Add(head);
            }
            else stack.Children.Add(title);
            body = lines.Skip(1).ToList();
        }
        else if (note.IsPinned) stack.Children.Add(Text("📌", "Rd.Notes.PaperWhen"));

        foreach (var (line, index) in body.Take(8).Select((l, i) => (l, i)))
        {
            var t = line.TrimStart();
            var isItem = note.IsChecklist && (t.StartsWith("[ ]") || t.StartsWith("[x]", StringComparison.OrdinalIgnoreCase));
            if (!isItem)
            {
                stack.Children.Add(Text(line, "Rd.Notes.PaperLine"));
                continue;
            }
            var done = t.StartsWith("[x]", StringComparison.OrdinalIgnoreCase);
            var box = new CheckBox { IsChecked = done, Content = Clean(line), ToolTip = done ? "Décocher" : "Cocher" };
            box.SetResourceReference(StyleProperty, "Rd.Notes.PaperCheck");
            // By position, not by text: two identical items each tick their own line.
            var lineIndex = index + lines.Count - body.Count;
            box.Click += (_, e) =>
            {
                e.Handled = true;
                ToggleItem(note, lineIndex, box.IsChecked == true);
            };
            stack.Children.Add(box);
        }
        if (body.Count > 8) stack.Children.Add(Text($"… {body.Count - 8} de plus", "Rd.Notes.PaperWhen"));
        if (lines.Count == 0) stack.Children.Add(Text("(vide)", "Rd.Notes.PaperLine"));
        stack.Children.Add(Text(When(note.UpdatedAt), "Rd.Notes.PaperWhen"));

        var paper = new Border
        {
            Child = stack,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new RotateTransform(Tilts[Math.Abs(note.Id) % Tilts.Length]),
            Cursor = Cursors.Hand,
            ToolTip = "Ouvrir la note",
        };
        paper.SetResourceReference(StyleProperty, note == _open ? "Rd.Notes.PaperOpen" : "Rd.Notes.Paper");
        paper.SetResourceReference(Border.BackgroundProperty, Papers[Math.Abs(note.Id) % Papers.Length]);
        paper.MouseLeftButtonUp += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject source && FindParent<CheckBox>(source) is not null) return;
            SaveOpen();
            _open = note;
            RefreshBoard();
            ShowBoardEditor();
        };
        return paper;
    }

    // Ticks an item right on the board.
    private void ToggleItem(QuickNote note, int lineIndex, bool done)
    {
        var all = note.Text.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        var nonEmpty = all.Select((l, i) => (l, i)).Where(p => p.l.Trim().Length > 0).ToList();
        if (lineIndex < 0 || lineIndex >= nonEmpty.Count) return;
        var (line, at) = nonEmpty[lineIndex];
        all[at] = (done ? "[x] " : "[ ] ") + Clean(line);
        note.Text = string.Join("\n", all);
        note.UpdatedAt = DateTime.Now;
        _repo.Update(note);
        if (_open?.Id == note.Id) ShowBoardEditor();
        RefreshBoard();
    }

    private void ShowBoardEditor(bool focus = false)
    {
        if (_open is not { } note)
        {
            _boardEditor.Child = null;
            _boardEditor.Visibility = Visibility.Collapsed;
            return;
        }

        var bar = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
        bar.Children.Add(Pill(note.IsPinned ? "📌 Épinglée" : "Épingler", "Rd.Notes.EditorAction", () => TogglePin(note)));
        bar.Children.Add(Pill(note.IsChecklist ? "En texte" : "En liste", "Rd.Notes.EditorAction", () => ToggleChecklist(note)));
        if (note.IsChecklist) bar.Children.Add(Pill("Vers projet", "Rd.Notes.EditorAction", () => ToProject(note)));
        bar.Children.Add(Pill("Supprimer", "Rd.Notes.EditorAction", () => DeleteNote(note)));
        var close = Pill("✕", "Rd.Notes.EditorAction", () =>
        {
            SaveOpen();
            _open = null;
            RefreshBoard();
            ShowBoardEditor();
        });
        close.ToolTip = "Fermer";
        var head = new DockPanel();
        DockPanel.SetDock(close, Dock.Right);
        head.Children.Add(close);
        head.Children.Add(bar);

        var editor = note.IsChecklist ? ChecklistEditor(note, focus) : TextEditor(note, focus);
        if (editor is TextBox box)
        {
            box.Background = Brushes.Transparent;
            box.BorderThickness = new Thickness(0);
            box.Padding = new Thickness(0);
            box.SetResourceReference(FontFamilyProperty, "Rd.Font.Sans");
        }
        else
        {
            foreach (var check in FindChildren<CheckBox>(editor)) check.SetResourceReference(StyleProperty, "Rd.Notes.EditorCheck");
        }

        var panel = new DockPanel();
        DockPanel.SetDock(head, Dock.Top);
        panel.Children.Add(head);
        var updated = Text("Dernière modification : " + When(note.UpdatedAt) + " · enregistrée en tapant", "Rd.Notes.PaperWhen");
        DockPanel.SetDock(updated, Dock.Bottom);
        panel.Children.Add(updated);
        panel.Children.Add(editor);
        _boardEditor.Child = panel;
        _boardEditor.SetResourceReference(StyleProperty, "Rd.Notes.EditorCard");
        _boardEditor.SetResourceReference(Border.BackgroundProperty, Papers[Math.Abs(note.Id) % Papers.Length]);
        _boardEditor.Visibility = Visibility.Visible;
    }

    /// <summary>Headless capture (App --screenshot Journaux:Notes:Open): opens the first note once the view is up.</summary>
    public void OpenFirstForScreenshot() => Loaded += (_, _) => Dispatcher.BeginInvoke(() =>
    {
        _open = _notes.FirstOrDefault(n => !n.IsChecklist) ?? _notes.FirstOrDefault();
        RefreshList();
        ShowEditor();
    }, System.Windows.Threading.DispatcherPriority.Background);

    // « il y a 2 h », « hier », « sam. », « oct. »: how the papers say when they were last touched.
    private static string When(DateTime at)
    {
        var fr = CultureInfo.GetCultureInfo("fr-FR");
        var now = DateTime.Now;
        var ago = now - at;
        if (ago.TotalMinutes < 1) return "à l’instant";
        if (ago.TotalHours < 1) return $"il y a {(int)ago.TotalMinutes} min";
        if (at.Date == now.Date) return $"il y a {(int)ago.TotalHours} h";
        if (at.Date == now.Date.AddDays(-1)) return "hier";
        if (ago.TotalDays < 7) return at.ToString("ddd", fr);
        return at.Year == now.Year ? at.ToString("MMM", fr) : at.ToString("MMM yyyy", fr);
    }

    private TextBlock Text(string text, string style)
    {
        var block = new TextBlock { Text = text };
        block.SetResourceReference(StyleProperty, style);
        return block;
    }

    private static T? FindParent<T>(DependencyObject child) where T : DependencyObject
    {
        for (var node = child; node is not null; node = VisualTreeHelper.GetParent(node) ?? LogicalTreeHelper.GetParent(node))
            if (node is T found) return found;
        return null;
    }

    private static IEnumerable<T> FindChildren<T>(DependencyObject root) where T : DependencyObject
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            if (child is T found) yield return found;
            foreach (var deeper in FindChildren<T>(child)) yield return deeper;
        }
    }
}
