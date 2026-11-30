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
