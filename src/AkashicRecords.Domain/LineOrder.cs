using System.Globalization;

namespace AkashicRecords.Domain;

// Ordered lines (a project's tasks, a transition's steps): moving one up or down, and a transition's history.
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

    private static readonly CultureInfo French = CultureInfo.GetCultureInfo("fr-FR");

    /// <summary>« Historique : 3 déc. Chercher un studio · 10 déc. Signer le bail »: the done steps by the day they were
    /// done (oldest first); "" when no step has a date.</summary>
    public static string StepHistory(IEnumerable<TransitionStep> steps)
    {
        var done = steps.Where(s => s.IsDone && s.DoneAt is not null).OrderBy(s => s.DoneAt).ThenBy(s => s.SortOrder).ToList();
        if (done.Count == 0) return "";
        var thisYear = DateTime.Today.Year;
        return "Historique : " + string.Join(" · ", done.Select(s =>
            s.DoneAt!.Value.ToString(s.DoneAt.Value.Year == thisYear ? "d MMM" : "d MMM yyyy", French) + " " + s.Text.Trim()));
    }
}
