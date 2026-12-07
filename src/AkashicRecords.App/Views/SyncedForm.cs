using System.Windows.Controls;
using System.Windows.Input;

namespace AkashicRecords.App.Views;

/// <summary>
/// A section with save-on-blur forms (no « Enregistrer »), told about a sync while a field has the keyboard.
/// Without it, such a form kept showing what it held before the sync, and leaving the field saved those old values
/// over what another device had just changed (title, notes…). Now: <see cref="OnBeforeSync"/> saves the form (the
/// engine merges it with the other devices' changes), <see cref="OnSyncedDataChanged"/> puts the merged values back
/// in the fields, the one being typed in included only when the sync changed it. See MainWindow's sync hooks.
/// </summary>
public interface ISyncedForm
{
    void OnBeforeSync();
    void OnSyncedDataChanged();
}

/// <summary>What a form's fields held when it was saved for a sync, to tell after it which ones the sync changed.</summary>
internal sealed class SyncedFormSnapshot
{
    private readonly Dictionary<TextBox, string> _saved = new();

    public void Take(params TextBox[] boxes)
    {
        _saved.Clear();
        foreach (var box in boxes) _saved[box] = box.Text;
    }

    public void Clear() => _saved.Clear();

    /// <summary>A field not being typed in takes the database value. The focused one keeps its text (and what was typed
    /// during the sync), unless the sync replaced what was saved: then the merged value, the caret kept in range.</summary>
    public void Put(TextBox box, string? value)
    {
        value ??= string.Empty;
        if (!box.IsKeyboardFocusWithin)
        {
            if (box.Text != value) box.Text = value;
            return;
        }
        // Compared trimmed: the forms save trimmed text, and a space just typed must not count as a change.
        if (!_saved.TryGetValue(box, out var saved) || saved.Trim() == value.Trim()) return;
        var caret = box.CaretIndex;
        box.Text = value;
        box.CaretIndex = Math.Min(caret, value.Length);
    }

    /// <summary>The text box that has the keyboard inside [root], if any.</summary>
    public static TextBox? Focused(System.Windows.DependencyObject root) =>
        Keyboard.FocusedElement is TextBox box && (ReferenceEquals(box, root) || IsInside(box, root)) ? box : null;

    private static bool IsInside(System.Windows.DependencyObject child, System.Windows.DependencyObject root) =>
        root is System.Windows.Media.Visual visual && child is System.Windows.Media.Visual c && visual.IsAncestorOf(c);
}
