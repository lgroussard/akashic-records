namespace AkashicRecords.Domain;

/// <summary>
/// The order of the evaluation axes offered on a work's fiche: the axes already used by a work of the same category
/// first, then the others; each group in French order. Same rule on the phone (collections/AxisOrder.kt), checked by
/// both against tests/axis-order.tsv.
/// </summary>
public static class AxisOrder
{
    public static IReadOnlyList<T> UsedFirst<T>(IEnumerable<T> axes, Func<T, string> name, Func<T, bool> used) =>
        axes.OrderBy(a => used(a) ? 0 : 1).ThenBy(name, FrenchOrder.Comparer).ToList();
}
