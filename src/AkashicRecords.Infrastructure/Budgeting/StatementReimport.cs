using System.Globalization;

namespace AkashicRecords.Infrastructure.Budgeting;

// A row already in the database, as the re-import sees it.
public sealed record ExistingStatementRow(int Id, DateTime Date, string Label, decimal Amount, int? CategoryId, string? ExternalId);

// A freshly parsed row with its dedup identity (rank-suffixed for same-day identical operations).
public sealed record IncomingStatementRow(ParsedRow Row, string ExternalId);

// An existing row rewritten in place: same operation (date + amount), better label from the new read.
public sealed record StatementRowUpdate(int Id, string Label, string ExternalId, int? CategoryId);

public sealed record StatementReimportPlan(
    int Unchanged,
    IReadOnlyList<StatementRowUpdate> Updates,
    IReadOnlyList<IncomingStatementRow> Inserts,
    IReadOnlyList<int> Deletes);

// Re-importing a statement whose read is PROVEN complete (StatementCheck = Verified) makes the
// database equal to that statement for its period, instead of only adding to it. An older, buggier
// read left rows behind that a plain "skip if the id exists" re-import can never remove: their labels
// were mangled, so their ids differ from the clean ones and both stayed (counted twice).
//
// Matching, per period:
//   1. same ExternalId → untouched;
//   2. else same date + amount (best label overlap among candidates) → same operation, relabelled in
//      place; its category survives only if it was a manual choice (it differs from what the
//      classifier gives the old label) — an automatic one is cleared and recomputed on the new label;
//   3. new rows left over → inserted; old rows left over → not on the statement → deleted.
public static class StatementReimport
{
    // Two real operations can share date, label and amount (two tickets the same day): within one
    // statement the 2nd, 3rd… get a rank in their identity, so only a re-import counts as a duplicate.
    public static IReadOnlyList<IncomingStatementRow> WithIds(IEnumerable<ParsedRow> rows)
    {
        var seen = new Dictionary<string, int>();
        var result = new List<IncomingStatementRow>();
        foreach (var row in rows)
        {
            var ext = StatementImporter.ExternalIdOf(row);
            var rank = seen[ext] = seen.GetValueOrDefault(ext) + 1;
            if (rank > 1) ext += "|#" + rank.ToString(CultureInfo.InvariantCulture);
            result.Add(new IncomingStatementRow(row, ext));
        }
        return result;
    }

    public static StatementReimportPlan Plan(
        IReadOnlyList<IncomingStatementRow> incoming,
        IReadOnlyList<ExistingStatementRow> existing,
        Func<string, decimal, int?> autoCategory)
    {
        var left = existing.ToList();
        var unchanged = 0;
        var pending = new List<IncomingStatementRow>();
        foreach (var n in incoming)
        {
            var same = left.FindIndex(e => e.ExternalId == n.ExternalId);
            if (same >= 0) { left.RemoveAt(same); unchanged++; }
            else pending.Add(n);
        }

        var updates = new List<StatementRowUpdate>();
        var inserts = new List<IncomingStatementRow>();
        foreach (var n in pending)
        {
            var candidates = left.Where(e => e.Date.Date == n.Row.Date.Date && e.Amount == n.Row.Amount).ToList();
            if (candidates.Count == 0) { inserts.Add(n); continue; }
            var newTokens = Tokens(n.Row.Label);
            var match = candidates.OrderByDescending(e => Tokens(e.Label).Count(newTokens.Contains)).First();
            left.Remove(match);
            var manual = match.CategoryId is { } cat && cat != autoCategory(match.Label, match.Amount);
            updates.Add(new StatementRowUpdate(match.Id, n.Row.Label, n.ExternalId, manual ? match.CategoryId : null));
        }

        return new StatementReimportPlan(unchanged, updates, inserts, left.Select(e => e.Id).ToList());
    }

    private static HashSet<string> Tokens(string label) =>
        LabelMatcher.Fold(label).Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(t => t.Length >= 3).ToHashSet();
}
