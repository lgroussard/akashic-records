namespace AkashicRecords.Domain;

/// <summary>
/// The rules of the global search, the same on the PC (GlobalSearchService) and the phone (search/SearchCore.kt):
/// case- and accent-insensitive (TextFold), ranked title exact &gt; title start &gt; title contains &gt; another field
/// contains, then by title (folded) for a stable order; a one-line snippet of ~80 characters around the match.
/// Both pass tests/search-core.tsv.
/// </summary>
public static class SearchCore
{
    public const int SnippetLength = 80;

    /// <summary>0 = title exact, 1 = title start, 2 = title contains, 3 = another field contains; null = no match.
    /// <paramref name="query"/> is already folded.</summary>
    public static int? Rank(string query, string? title, params string?[] body)
    {
        if (query.Length == 0) return null;
        var t = TextFold.Fold(title);
        if (t.Length > 0)
        {
            if (t == query) return 0;
            if (t.StartsWith(query, StringComparison.Ordinal)) return 1;
            if (t.Contains(query, StringComparison.Ordinal)) return 2;
        }
        foreach (var field in body)
        {
            if (!string.IsNullOrEmpty(field) && TextFold.Fold(field).Contains(query, StringComparison.Ordinal)) return 3;
        }
        return null;
    }

    /// <summary>The matched field (the title first), on one line, cut around the match.</summary>
    public static string Snippet(string query, string? title, params string?[] body)
    {
        var t = title ?? string.Empty;
        if (t.Length > 0 && TextFold.Fold(t).Contains(query, StringComparison.Ordinal)) return Clip(t, query);
        foreach (var field in body)
        {
            if (!string.IsNullOrEmpty(field) && TextFold.Fold(field).Contains(query, StringComparison.Ordinal)) return Clip(field, query);
        }
        return Clip(t, query);
    }

    /// <summary>One line of ~80 characters. A long text is cut around the first match (starting at a word when that
    /// keeps the match in view), with « … » on the side(s) cut away.</summary>
    public static string Clip(string text, string query)
    {
        var normalized = text.Replace('\r', ' ').Replace('\n', ' ').Trim();
        if (normalized.Length <= SnippetLength) return normalized;

        var at = TextFold.IndexOf(normalized, query);
        if (at < 0) return normalized[..SnippetLength] + "…";

        var start = Math.Max(0, at - (SnippetLength - query.Length) / 2);
        start = Math.Min(start, normalized.Length - SnippetLength);
        if (start > 0)
        {
            var space = normalized.IndexOf(' ', start);
            if (space >= 0 && space < at) start = space + 1;
        }
        var end = Math.Min(normalized.Length, start + SnippetLength);
        var excerpt = normalized[start..end].Trim();
        return (start > 0 ? "…" : string.Empty) + excerpt + (end < normalized.Length ? "…" : string.Empty);
    }

    /// <summary>Best first: by rank, then by title (folded, then as written), capped.</summary>
    public static List<T> Order<T>(IEnumerable<(int Rank, string Title, T Item)> scored, int max) =>
        scored.OrderBy(s => s.Rank)
            .ThenBy(s => TextFold.Fold(s.Title), StringComparer.Ordinal)
            .ThenBy(s => s.Title, StringComparer.Ordinal)
            .Take(max)
            .Select(s => s.Item)
            .ToList();

    /// <summary>A quick note's name: its first non-empty line, without a checklist's « [ ] » / « [x] » mark.</summary>
    public static string NoteTitle(string text)
    {
        var first = text.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? string.Empty;
        if (first.StartsWith("[ ]") || first.StartsWith("[x]", StringComparison.OrdinalIgnoreCase)) first = first[3..].TrimStart();
        return first;
    }
}
