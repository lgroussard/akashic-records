namespace AkashicRecords.Domain;

// A quick note (Quotidien › Notes, PC and phone): free text, or a checklist whose lines are "[ ] item" / "[x] item".
// The first line is its title in lists. Pinned notes come first.
public sealed class QuickNote
{
    public int Id { get; set; }
    public string Text { get; set; } = string.Empty;
    public bool IsChecklist { get; set; }
    public bool IsPinned { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public static class QuickNoteChecklist
{
    /// <summary>A checklist's lines as (text, done), blank ones left out: « Vers projet » makes one task of each.</summary>
    public static List<(string Text, bool Done)> Items(string text) =>
        text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).Select(l =>
        {
            var done = l.StartsWith("[x]", StringComparison.OrdinalIgnoreCase);
            var t = done || l.StartsWith("[ ]") ? l[3..].Trim() : l;
            return (t, done);
        }).Where(i => i.t.Length > 0).ToList();

    /// <summary>
    /// « Vers projet »: the first line is the note's title (as in the list of notes), so it names the project and is not
    /// also its first task; the other lines are the tasks. A list of one line gives a project with that one task.
    /// Null for an empty list.
    /// </summary>
    public static (string Title, List<(string Text, bool Done)> Tasks)? ToProject(string text)
    {
        var items = Items(text);
        if (items.Count == 0) return null;
        return (items[0].Text, items.Count == 1 ? items : items.Skip(1).ToList());
    }
}
