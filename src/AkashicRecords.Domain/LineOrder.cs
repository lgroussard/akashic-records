namespace AkashicRecords.Domain;

// Ordered lines (a project's tasks, a transition's steps): moving one up or down.
public static class LineOrder
{
    /// <summary>The ids in their new order once <paramref name="id"/> moved by <paramref name="delta"/> (-1 up, +1 down);
    /// null when it cannot move (first line up, last line down, unknown id). Each line then takes its index as SortOrder,
    /// which also mends two lines sharing one order.</summary>
    public static List<int>? Move(IReadOnlyList<int> ids, int id, int delta)
    {
        var from = ids.ToList().IndexOf(id);
        var to = from + delta;
        if (from < 0 || to < 0 || to >= ids.Count || delta == 0) return null;
        var order = ids.ToList();
        order.RemoveAt(from);
        order.Insert(to, id);
        return order;
    }
}
