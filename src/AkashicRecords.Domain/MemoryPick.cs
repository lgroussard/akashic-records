namespace AkashicRecords.Domain;

/// <summary>
/// « Il y a N ans »: the items whose day falls within <see cref="Days"/> days of today's date in an earlier year, for
/// the nearest such year (the phone's rule, archives/PhotosNew.kt, with N = 1 there). Closest days first.
/// </summary>
public static class MemoryPick
{
    public const int Days = 3;

    public static (int Years, List<T> Items)? Nearest<T>(IEnumerable<T> items, Func<T, DateTime> dayOf, DateTime today)
    {
        var list = items.Select(i => (Item: i, Day: dayOf(i).Date)).ToList();
        if (list.Count == 0) return null;
        var oldest = list.Min(x => x.Day.Year);
        for (var years = 1; today.Year - years >= oldest - 1; years++)
        {
            var target = today.Date.AddYears(-years);
            var hits = list.Where(x => Math.Abs((x.Day - target).TotalDays) <= Days)
                .OrderBy(x => Math.Abs((x.Day - target).TotalDays)).Select(x => x.Item).ToList();
            if (hits.Count > 0) return (years, hits);
        }
        return null;
    }
}
