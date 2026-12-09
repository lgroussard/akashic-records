using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using AkashicRecords.Domain;
using AkashicRecords.Infrastructure.Persistence;

namespace AkashicRecords.App.Views;

/// <summary>
/// Quotidien › Notes: quick notes, free text or a checklist ("[ ] item" / "[x] item" lines, same as the phone).
/// Left, the notes (pinned first, then the latest changed) with a search; right, the open note, saved as you type.
/// </summary>
public sealed partial class NotesView : UserControl
{
    private readonly QuickNoteRepository _repo = new(new SqliteConnectionFactory());
    private readonly TextBox _search = new() { Margin = new Thickness(0, 0, 0, 10) };
    private readonly StackPanel _list = new();
    private readonly TextBox _classicQuick = new();
    private readonly Grid _editorHost = new();
    private readonly DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromMilliseconds(600) };
    private List<QuickNote> _notes = new();
    private QuickNote? _open;
    private bool _dirty;

    public NotesView()
    {
        _search.Style = Application.Current.TryFindResource("DarkTextBoxStyle") as Style;
        _search.TextChanged += (_, _) => RefreshList();
        _search.ToolTip = "Chercher dans les notes";

        var newNote = Pill("＋ Note", "PrimaryPillButtonStyle", () => Create(checklist: false));
        var newList = Pill("＋ Liste", "SecondaryPillButtonStyle", () => Create(checklist: true));
        newList.Margin = new Thickness(8, 0, 0, 0);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
        buttons.Children.Add(newNote);
        buttons.Children.Add(newList);

        // « Une idée, vite… », as on the Nouveau board: type, Entrée, the note is in the list.
        _classicQuick.Style = Application.Current.TryFindResource("DarkTextBoxStyle") as Style;
        _classicQuick.Margin = new Thickness(0, 0, 0, 10);
        _classicQuick.ToolTip = "Une note de texte, enregistrée avec Entrée";
        TextHint.SetText(_classicQuick, "Une idée, vite…");
        _classicQuick.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            CreateClassicQuick();
        };

        var left = new DockPanel { Margin = new Thickness(14) };
        DockPanel.SetDock(_classicQuick, Dock.Top);
        DockPanel.SetDock(buttons, Dock.Top);

        left.Children.Add(_classicQuick);
        left.Children.Add(buttons);
        var searchHint = new TextBlock { Text = "Chercher…", Foreground = Brush("TextFaintBrush"), Margin = new Thickness(9, 7, 0, 0), IsHitTestVisible = false };
        _search.TextChanged += (_, _) => searchHint.Visibility = _search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var searchBox = new Grid();
        searchBox.Children.Add(_search);
        searchBox.Children.Add(searchHint);
        DockPanel.SetDock(searchBox, Dock.Top);
        left.Children.Add(searchBox);
        left.Children.Add(new ScrollViewer { Content = _list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });

        var leftBorder = new Border
        {
            Child = left, Background = Brush("Surface1Brush"), BorderBrush = Brush("BorderStrongBrush"), BorderThickness = new Thickness(0, 0, 1, 0),
        };
        var root = new Grid();
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(280) });
        root.ColumnDefinitions.Add(new ColumnDefinition());
        Grid.SetColumn(_editorHost, 1);
        root.Children.Add(leftBorder);
        root.Children.Add(_editorHost);
        _classicRoot = root;
        Content = root;

        _saveTimer.Tick += (_, _) => { _saveTimer.Stop(); SaveOpen(); };
        Unloaded += (_, _) => SaveOpen();
        Loaded += (_, _) => Refresh();
    }

    /// <summary>Reloads the notes (another device may have changed them) and keeps the open one if it still exists.</summary>
    public void Refresh()
    {
        SaveOpen();
        _notes = _repo.GetAll().ToList();
        DropEmptyNotes();
        // Nouveau: the board alone until a note is opened; Classique opens the first one, as before.
        _open = _isNew ? (_open is null ? null : _notes.FirstOrDefault(n => n.Id == _open.Id))
            : _open is null ? _notes.FirstOrDefault() : _notes.FirstOrDefault(n => n.Id == _open.Id) ?? _notes.FirstOrDefault();
        RefreshList();
        ShowEditor();
    }

    /// <summary>Opens one note (a global search hit). Kept by Refresh, so it also holds if the pane loads later.</summary>
    public void OpenNote(int id)
    {
        SaveOpen();
        _notes = _repo.GetAll().ToList();
        if (_notes.FirstOrDefault(n => n.Id == id) is not { } note) return;
        _open = note;
        _search.Text = string.Empty;
        _boardSearch.Text = string.Empty;
        RefreshList();
        ShowEditor();
    }

    /// <summary>A note created and left blank used to stay behind as « (vide) ». Removed here: completely empty (no text,
    /// or a checklist with only empty lines), not the one open, and untouched for 10 minutes (so a note just created on
    /// the phone, still being typed, is left alone). Nothing with any content is ever removed.</summary>
    private void DropEmptyNotes()
    {
        var before = DateTime.Now.AddMinutes(-10);
        foreach (var note in _notes.Where(n => n.Id != _open?.Id && n.UpdatedAt < before && IsEmpty(n)).ToList())
        {
            _repo.Delete(note.Id);
            _notes.Remove(note);
        }
    }

    internal static bool IsEmpty(QuickNote note) =>
        note.Text.Split('\n').All(line => line.Trim() is "" or "[ ]" or "[x]" or "[X]");

    private void Create(bool checklist)
    {
        SaveOpen();
        DropEmptyNotes();
        var now = DateTime.Now;
        var note = new QuickNote { Text = checklist ? "[ ] " : "", IsChecklist = checklist, CreatedAt = now, UpdatedAt = now };
        note.Id = _repo.Add(note);
        _notes.Insert(_notes.Count(n => n.IsPinned), note);
        _open = note;
        RefreshList();
        ShowEditor(focus: true);
    }

    // The Classique quick bar: a text note added to the list; the note open on the right stays open.
    private void CreateClassicQuick()
    {
        var text = _classicQuick.Text.Trim();
        if (text.Length == 0) return;
        SaveOpen();
        var now = DateTime.Now;
        var note = new QuickNote { Text = text, CreatedAt = now, UpdatedAt = now };
        note.Id = _repo.Add(note);
        _notes.Insert(_notes.Count(n => n.IsPinned), note);
        _classicQuick.Clear();
        var opened = _open is null;
        _open ??= note;
        RefreshList();
        if (opened) ShowEditor();
    }

    private void RefreshList()
    {
        if (_isNew)
        {
            RefreshBoard();
            return;
        }
        _list.Children.Clear();
        var query = _search.Text.Trim();
        var shown = query.Length == 0 ? _notes : _notes.Where(n => TextFold.Contains(n.Text, query)).ToList();
        if (shown.Count == 0)
        {
            _list.Children.Add(new TextBlock
            {
                Text = _notes.Count == 0 ? "Aucune note. « ＋ Note » ou « ＋ Liste » pour commencer." : "Rien ne correspond.",
                TextWrapping = TextWrapping.Wrap, Foreground = Brush("TextMutedBrush"),
            });
            return;
        }
        foreach (var note in shown) _list.Children.Add(Row(note));
    }

    private Border Row(QuickNote note)
    {
        var lines = note.Text.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Trim().Length > 0).ToList();
        var title = lines.Count == 0 ? "(vide)" : Clean(lines[0]);
        var rest = string.Join(" · ", lines.Skip(1).Take(3).Select(Clean));
        if (note.IsChecklist && lines.Count > 0)
        {
            var done = lines.Count(l => l.TrimStart().StartsWith("[x]", StringComparison.OrdinalIgnoreCase));
            rest = $"{done}/{lines.Count} faits" + (rest.Length > 0 ? " · " + rest : "");
        }
        var stack = new StackPanel();
        stack.Children.Add(new TextBlock
        {
            Text = (note.IsPinned ? "📌 " : "") + title, FontWeight = FontWeights.SemiBold, Foreground = Brush("TextBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        if (rest.Length > 0)
            stack.Children.Add(new TextBlock { Text = rest, FontSize = 11.5, Foreground = Brush("TextMutedBrush"), TextTrimming = TextTrimming.CharacterEllipsis }.SmallText());
        stack.Children.Add(new TextBlock { Text = note.UpdatedAt.ToString("d MMM, HH:mm"), FontSize = 10.5, Foreground = Brush("TextFaintBrush") }.SmallText());
        var row = new Border
        {
            Child = stack, Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 0, 0, 4), CornerRadius = new CornerRadius(6),
            Background = note == _open ? Brush("AccentSoftBrush") : Brushes.Transparent, Cursor = Cursors.Hand,
        };
        row.MouseLeftButtonUp += (_, _) => { SaveOpen(); _open = note; RefreshList(); ShowEditor(); };
        return row;
    }

    private static string Clean(string line)
    {
        var t = line.TrimStart();
        if (t.StartsWith("[ ]") || t.StartsWith("[x]", StringComparison.OrdinalIgnoreCase)) t = t[3..].TrimStart();
        return t;
    }

    private void ShowEditor(bool focus = false)
    {
        if (_isNew)
        {
            ShowBoardEditor(focus);
            return;
        }
        _editorHost.Children.Clear();
        if (_open is not { } note)
        {
            _editorHost.Children.Add(new TextBlock
            {
                Text = "Choisis une note, ou crées-en une.", Foreground = Brush("TextMutedBrush"),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            });
            return;
        }

        var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12) };
        bar.Children.Add(Pill(note.IsPinned ? "📌 Épinglée" : "Épingler", "SecondaryPillButtonStyle", () => TogglePin(note)));
        var mode = Pill(note.IsChecklist ? "En texte" : "En liste", "SecondaryPillButtonStyle", () => ToggleChecklist(note));
        mode.Margin = new Thickness(8, 0, 0, 0);
        bar.Children.Add(mode);
        var delete = Pill("Supprimer", "SecondaryPillButtonStyle", () => DeleteNote(note));
        delete.Margin = new Thickness(8, 0, 0, 0);
        if (note.IsChecklist)
        {
            var toProject = Pill("Vers projet", "SecondaryPillButtonStyle", () => ToProject(note));
            toProject.Margin = new Thickness(8, 0, 0, 0);
            toProject.ToolTip = "Créer un projet dans Organisation : la première ligne pour titre, une tâche par ligne suivante (la liste reste ici)";
            bar.Children.Add(toProject);
        }
        bar.Children.Add(delete);

        var panel = new DockPanel { Margin = new Thickness(24, 18, 24, 18) };
        DockPanel.SetDock(bar, Dock.Top);
        panel.Children.Add(bar);
        panel.Children.Add(note.IsChecklist ? ChecklistEditor(note, focus) : TextEditor(note, focus));
        _editorHost.Children.Add(panel);
    }

    private void TogglePin(QuickNote note)
    {
        note.IsPinned = !note.IsPinned;
        Touch();
        SaveOpen();
        _notes = _repo.GetAll().ToList();
        _open = _notes.FirstOrDefault(n => n.Id == note.Id);
        RefreshList();
        ShowEditor();
    }

    private void ToggleChecklist(QuickNote note)
    {
        note.Text = note.IsChecklist ? string.Join("\n", Lines(note).Select(Clean)) : string.Join("\n", Lines(note).Select(l => "[ ] " + l.Trim()));
        note.IsChecklist = !note.IsChecklist;
        Touch();
        SaveOpen();
        RefreshList();
        ShowEditor();
    }

    // « Vers projet »: a project named after the list's first line (its title), one task per other line (ticked ones done), opened in
    // Organisation. The list itself stays in Notes.
    private void ToProject(QuickNote note)
    {
        SaveOpen();
        if (QuickNoteChecklist.ToProject(note.Text) is not { } project) return;
        var (title, items) = project;
        var factory = new SqliteConnectionFactory();
        var projectId = new PersonalProjectRepository(factory).Add(new PersonalProject
        {
            Title = title, Status = ProjectStatus.Active, CreatedAt = DateTime.Now,
        });
        var tasks = new ProjectTaskRepository(factory);
        for (var i = 0; i < items.Count; i++)
            tasks.Add(new ProjectTask { ProjectId = projectId, Text = items[i].Text, IsDone = items[i].Done, SortOrder = i });
        (Application.Current.MainWindow as MainWindow)?.NavigateToSearchResult(
            new SearchResult(SearchResultKind.PersonalProject, "Organisation", string.Empty, string.Empty, projectId, null, null));
    }

    private void DeleteNote(QuickNote note)
    {
        if (!ConfirmDelete.ToBin("Supprimer cette note ?", "QuickNote", note.Id)) return;
        _dirty = false;
        _notes.Remove(note);
        _open = null;
        RefreshList();
        ShowEditor();
    }

    private FrameworkElement TextEditor(QuickNote note, bool focus)
    {
        var box = new TextBox
        {
            Text = note.Text, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, FontSize = 15,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(10),
            Background = Brush("Surface1Brush"), Foreground = Brush("TextBrush"), BorderBrush = Brush("BorderStrongBrush"),
            CaretBrush = Brush("TextBrush"),
        };
        TextHint.SetText(box, "Écris ta note…");
        box.TextChanged += (_, _) => { note.Text = box.Text; Touch(); };
        if (focus) box.Loaded += (_, _) => { box.Focus(); box.CaretIndex = box.Text.Length; };
        return box;
    }

    private FrameworkElement ChecklistEditor(QuickNote note, bool focus)
    {
        var items = new StackPanel();
        var lines = Lines(note);
        if (lines.Count == 0) lines.Add("[ ] ");
        TextBox? first = null;
        TextBox? last = null;

        void Write()
        {
            note.Text = string.Join("\n", items.Children.OfType<DockPanel>().Select(row =>
            {
                var check = (CheckBox)row.Children[0];
                var text = (TextBox)row.Children[1];
                return (check.IsChecked == true ? "[x] " : "[ ] ") + text.Text;
            }));
            Touch();
        }

        DockPanel AddRow(string line, int at)
        {
            var isDone = line.TrimStart().StartsWith("[x]", StringComparison.OrdinalIgnoreCase);
            var check = new CheckBox { IsChecked = isDone, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            var text = new TextBox
            {
                Text = Clean(line), FontSize = 14, Padding = new Thickness(6, 4, 6, 4), BorderThickness = new Thickness(0, 0, 0, 1),
                Background = Brushes.Transparent, Foreground = Brush(isDone ? "TextMutedBrush" : "TextBrush"), BorderBrush = Brush("BorderStrongBrush"),
                CaretBrush = Brush("TextBrush"), ToolTip = "Alt+↑ / Alt+↓ : déplacer la ligne",
            };
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
            row.Children.Add(check);
            row.Children.Add(text);
            check.Click += (_, _) => { text.Foreground = Brush(check.IsChecked == true ? "TextMutedBrush" : "TextBrush"); Write(); };
            text.TextChanged += (_, _) => Write();
            text.PreviewKeyDown += (_, e) =>
            {
                var index = items.Children.IndexOf(row);
                // Alt+↑ / Alt+↓: the line moves up or down, the caret stays in it.
                if (e.Key == Key.System && e.SystemKey is Key.Up or Key.Down)
                {
                    var to = index + (e.SystemKey == Key.Up ? -1 : 1);
                    if (to >= 0 && to < items.Children.Count)
                    {
                        var caret = text.CaretIndex;
                        items.Children.Remove(row);
                        items.Children.Insert(to, row);
                        text.Focus();
                        text.CaretIndex = caret;
                        Write();
                    }
                    e.Handled = true;
                }
                else if (e.Key == Key.Enter)
                {
                    var next = AddRow("[ ] ", index + 1);
                    ((TextBox)next.Children[1]).Focus();
                    Write();
                    e.Handled = true;
                }
                else if (e.Key == Key.Back && text.Text.Length == 0 && items.Children.Count > 1)
                {
                    items.Children.Remove(row);
                    var focusAt = items.Children[Math.Max(0, index - 1)] as DockPanel;
                    if (focusAt?.Children[1] is TextBox previous) { previous.Focus(); previous.CaretIndex = previous.Text.Length; }
                    Write();
                    e.Handled = true;
                }
            };
            items.Children.Insert(Math.Min(at, items.Children.Count), row);
            first ??= text;
            last = text;
            return row;
        }

        for (var i = 0; i < lines.Count; i++) AddRow(lines[i], i);
        var add = Pill("＋ Élément", "SecondaryPillButtonStyle", () =>
        {
            var row = AddRow("[ ] ", items.Children.Count);
            ((TextBox)row.Children[1]).Focus();
            Write();
        });
        add.HorizontalAlignment = HorizontalAlignment.Left;
        add.Margin = new Thickness(0, 8, 0, 0);
        var clear = Pill("Retirer les éléments faits", "SecondaryPillButtonStyle", () =>
        {
            foreach (var row in items.Children.OfType<DockPanel>().Where(r => ((CheckBox)r.Children[0]).IsChecked == true).ToList())
                items.Children.Remove(row);
            if (items.Children.Count == 0) AddRow("[ ] ", 0);
            Write();
        });
        clear.HorizontalAlignment = HorizontalAlignment.Left;
        clear.Margin = new Thickness(8, 8, 0, 0);
        var actions = new StackPanel { Orientation = Orientation.Horizontal };
        actions.Children.Add(add);
        actions.Children.Add(clear);
        var stack = new StackPanel();
        stack.Children.Add(items);
        stack.Children.Add(actions);
        if (focus) stack.Loaded += (_, _) => last?.Focus();
        return new ScrollViewer { Content = stack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    private static List<string> Lines(QuickNote note) =>
        note.Text.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => !note.IsChecklist || l.Length > 0).ToList();

    private void Touch()
    {
        if (_open is null) return;
        _open.UpdatedAt = DateTime.Now;
        _dirty = true;
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private void SaveOpen()
    {
        _saveTimer.Stop();
        if (!_dirty || _open is null) return;
        _dirty = false;
        _repo.Update(_open);
        RefreshList();
    }

    private Button Pill(string text, string style, Action onClick)
    {
        var b = new Button { Content = text, Style = TryFindResource(style) as Style, Cursor = Cursors.Hand };
        b.Click += (_, _) => onClick();
        return b;
    }

    // Resolved from the view (Nouveau: the section's tokens behind the classic keys), else from the app, as before.
    private Brush Brush(string key) => TryFindResource(key) as Brush ?? Brushes.Gray;
}
