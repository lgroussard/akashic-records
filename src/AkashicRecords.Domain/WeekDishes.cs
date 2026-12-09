namespace AkashicRecords.Domain;

// « Plats de la semaine »: the dishes picked for a week (Monday to Sunday) from the recipes. The SAME rule is written in
// the phone app (android .../journaux/WeekDishes.kt) so the PC and the phone suggest the same dishes the same week. Only
// synced values are used (Title, Ingredients, Category, the cooking dates), never local row ids, which differ between
// devices. Keep both files identical in behaviour; both tests read tests/week-dishes.tsv.
//
//   1. candidates: the recipes whose category is not a drink or a dessert (all of them if that leaves fewer than
//      Count); sorted by Title (ordinal), then Ingredients (ordinal);
//   2. weight: 3 when never cooked before the week, 2 when last cooked 28 days or more before it, 1 otherwise —
//      what has not been cooked lately comes up more;
//   3. pool = each recipe repeated weight times; start = TonightPick.Mix(Monday as days since 1970-01-01) mod pool size;
//   4. order = the pool read from start, wrapping, each recipe kept once; the picks are order[shift·Count …], Count
//      of them, wrapping. shift 0 is the shared pick; « Autres idées » adds to shift on that device only.
public static class WeekDishes
{
    public const int Count = 2;

    private static readonly int EpochDay = new DateOnly(1970, 1, 1).DayNumber;

    /// <summary>Monday of the week the day falls in.</summary>
    public static DateOnly WeekStart(DateOnly day) => day.AddDays(-(((int)day.DayOfWeek + 6) % 7));

    /// <param name="lastCooked">When the recipe was last cooked before <paramref name="monday"/> (null: never).</param>
    public static IReadOnlyList<T> Pick<T>(IEnumerable<T> recipes, Func<T, string> title, Func<T, string> ingredients,
        Func<T, string> category, Func<T, DateOnly?> lastCooked, DateOnly monday, int shift = 0)
    {
        var all = recipes.ToList();
        var mains = all.Where(r => !IsSide(category(r))).ToList();
        var sorted = (mains.Count >= Count ? mains : all)
            .OrderBy(title, StringComparer.Ordinal).ThenBy(ingredients, StringComparer.Ordinal).ToList();
        if (sorted.Count == 0) return [];
        var pool = sorted.SelectMany(r => Enumerable.Repeat(r, Weight(lastCooked(r), monday))).ToList();
        var start = (int)(TonightPick.Mix(monday.DayNumber - EpochDay) % (ulong)pool.Count);
        var order = new List<T>();
        for (var i = 0; i < pool.Count; i++)
        {
            var r = pool[(start + i) % pool.Count];
            if (!order.Contains(r)) order.Add(r);
        }
        var n = Math.Min(Count, order.Count);
        var first = (int)(((long)shift * n % order.Count + order.Count) % order.Count);
        return Enumerable.Range(0, n).Select(i => order[(first + i) % order.Count]).ToList();
    }

    public static int Weight(DateOnly? lastCooked, DateOnly monday) =>
        lastCooked is not { } d || d >= monday ? 3 : monday.DayNumber - d.DayNumber >= 28 ? 2 : 1;

    // A drink or a dessert is not a dish of the week.
    private static bool IsSide(string category)
    {
        var c = category.Trim().ToLowerInvariant();
        return c.Contains("boisson") || c.Contains("dessert") || c.Contains("cocktail") || c.Contains("smoothie") || c.Contains("goûter");
    }
}
