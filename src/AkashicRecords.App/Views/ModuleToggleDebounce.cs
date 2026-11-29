namespace AkashicRecords.App.Views;

/// <summary>
/// Counts quick back-and-forth flips of one module switch: `Count` flips within `Window` raise Burst once (and the
/// count starts again). A slower flip simply ages out.
/// </summary>
internal sealed class ModuleToggleDebounce
{
    private static readonly TimeSpan Window = TimeSpan.FromSeconds(15);
    private const int Count = 6;

    private readonly Queue<DateTime> _flips = new();

    public event Action? Burst;

    public void Flip()
    {
        var now = DateTime.UtcNow;
        _flips.Enqueue(now);
        while (_flips.Count > 0 && now - _flips.Peek() > Window) _flips.Dequeue();
        if (_flips.Count < Count) return;
        _flips.Clear();
        Burst?.Invoke();
    }
}
