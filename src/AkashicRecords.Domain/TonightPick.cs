namespace AkashicRecords.Domain;

// « Ce soir » / Film du jour: the film picked for an evening from the « À voir » list. The SAME rule is written in
// the phone app (android .../collections/TonightPick.kt) so the PC and the phone show the same film on the same
// evening. Only synced values are used (AddedAt as stored — the WatchlistItem match key —, Title, Priority), never
// local row ids. Keep both files identical in behaviour; both tests hold the same fixture with the same answers.
//
//   1. items sorted by AddedAt text (ordinal), then Title (ordinal);
//   2. pool = each item repeated max(1, Priority) times (Need ×3, Want ×2, Should ×1);
//   3. start = mix(local date as days since 1970-01-01) mod pool size (splitmix64);
//   4. order = the pool read from start, wrapping, each item kept once; the pick is order[shift mod count].
// shift 0 is the shared pick; a device's « Autre chose » / ↻ adds to shift on that device only (not synced).
//   5. ONE shift per device and day, used by both the app (« Ce soir », « Autre chose ») and the desktop widget (↻):
//      the stored shift counts only on the day it was stored (ShiftFor); a new day starts again from 0.
//   6. Shown in the order Film, then Animation (Kinds), in the widget and in the app.
public static class TonightPick
{
    public static int ShiftFor(string? storedDay, int storedShift, string today) => storedDay == today ? storedShift : 0;

    public static IReadOnlyList<WatchlistCategory> Kinds(bool hasFilm, bool hasAnimation)
    {
        var kinds = new List<WatchlistCategory>();
        if (hasFilm) kinds.Add(WatchlistCategory.Film);
        if (hasAnimation) kinds.Add(WatchlistCategory.FilmAnimation);
        return kinds;
    }

    public static WatchlistItem? Pick(IEnumerable<WatchlistItem> items, DateOnly day, int shift = 0) =>
        Pick(items, w => w.AddedAtText, w => w.Title, w => (int)w.Priority, day.DayNumber - EpochDay, shift);

    private static readonly int EpochDay = new DateOnly(1970, 1, 1).DayNumber;

    public static T? Pick<T>(IEnumerable<T> items, Func<T, string> addedAt, Func<T, string> title, Func<T, int> priority, long epochDay, int shift = 0)
        where T : class
    {
        var sorted = items
            .OrderBy(addedAt, StringComparer.Ordinal)
            .ThenBy(title, StringComparer.Ordinal)
            .ToList();
        if (sorted.Count == 0) return null;
        var pool = sorted.SelectMany(item => Enumerable.Repeat(item, Math.Max(1, priority(item)))).ToList();
        var start = (int)(Mix(epochDay) % (ulong)pool.Count);
        var order = new List<T>();
        for (var i = 0; i < pool.Count; i++)
        {
            var item = pool[(start + i) % pool.Count];
            if (!order.Contains(item)) order.Add(item);
        }
        var at = ((shift % order.Count) + order.Count) % order.Count;
        return order[at];
    }

    // splitmix64 of the day number: spreads consecutive days over the whole pool.
    public static ulong Mix(long epochDay)
    {
        unchecked
        {
            var z = (ulong)epochDay + 0x9E3779B97F4A7C15UL;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return z ^ (z >> 31);
        }
    }
}
