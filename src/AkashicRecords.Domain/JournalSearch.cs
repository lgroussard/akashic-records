namespace AkashicRecords.Domain;

/// <summary>
/// The personal journal's own search and tags, the same on the PC (JournauxView.Diary) and the phone
/// (journaux/JournalSearch.kt): an entry's Tags column is comma-separated free text; tags compare without case or
/// accents (TextFold); the search is the global one's (SearchCore.Rank) over title, text and tags.
/// Both pass tests/journal-search.tsv.
/// </summary>
public static class JournalSearch
{
    /// <summary>The tags of one Tags column: trimmed, empty ones dropped, each once (the first spelling kept).</summary>
    public static List<string> ParseTags(string? tags)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var raw in (tags ?? string.Empty).Split(','))
        {
            var tag = raw.Trim();
            if (tag.Length > 0 && seen.Add(TextFold.Fold(tag))) result.Add(tag);
        }
        return result;
    }

    /// <summary>The tags in use across entries (their Tags columns, in the order given): each once, the first spelling
    /// met shown, the most used first, then by folded name.</summary>
    public static List<string> TagsInUse(IEnumerable<string?> tagColumns)
    {
        var spelling = new Dictionary<string, string>(StringComparer.Ordinal);
        var count = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var column in tagColumns)
        {
            foreach (var tag in ParseTags(column))
            {
                var key = TextFold.Fold(tag);
                spelling.TryAdd(key, tag);
                count[key] = count.GetValueOrDefault(key) + 1;
            }
        }
        return count.OrderByDescending(c => c.Value).ThenBy(c => c.Key, StringComparer.Ordinal)
            .Select(c => spelling[c.Key]).ToList();
    }

    /// <summary>Whether an entry carries <paramref name="tag"/> (no case, no accents).</summary>
    public static bool HasTag(string? tags, string tag)
    {
        var key = TextFold.Fold(tag.Trim());
        return ParseTags(tags).Any(t => TextFold.Fold(t) == key);
    }

    /// <summary>Whether an entry is kept by the search <paramref name="query"/> (as typed; empty = any) and the chosen
    /// <paramref name="tag"/> (null or empty = any).</summary>
    public static bool Matches(string? query, string? tag, string? title, string? text, string? tags)
    {
        if (!string.IsNullOrWhiteSpace(tag) && !HasTag(tags, tag)) return false;
        var q = TextFold.Fold(query?.Trim());
        return q.Length == 0 || SearchCore.Rank(q, title, text, tags) is not null;
    }
}
