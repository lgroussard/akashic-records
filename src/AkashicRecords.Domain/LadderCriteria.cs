namespace AkashicRecords.Domain;

/// <summary>
/// What evolves over a run, besides the subject itself: criteria the player writes, each with a start and an end
/// (« pas de sourire → souriante »). They are kept inside the Subject text (LadderGame, LadderPreset), one line each
/// after the subject's own sentence, so nothing changes in the database or the sync, and a device that does not know
/// them yet reads them as part of the sentence. Same on the phone (LadderCriteria.kt).
/// </summary>
public static class LadderCriteria
{
    public const int Max = 4;
    private const string Bullet = "• ";
    private const string Arrow = " → ";

    /// <summary>The subject's sentence and its criteria, as one text. A row without both ends is left out.</summary>
    public static string Join(string subject, IEnumerable<(string From, string To)> criteria)
    {
        var lines = criteria.Select(c => (From: OneLine(c.From), To: OneLine(c.To))).Where(c => c.From.Length > 0 && c.To.Length > 0).Take(Max)
            .Select(c => "\n" + Bullet + c.From + Arrow + c.To);
        return subject.Trim() + string.Concat(lines);
    }

    /// <summary>The subject's own sentence, and the criteria written after it.</summary>
    public static (string Subject, List<(string From, string To)> Criteria) Split(string text)
    {
        var subject = new List<string>();
        var criteria = new List<(string, string)>();
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            var at = line.IndexOf(Arrow, StringComparison.Ordinal);
            if (line.StartsWith(Bullet, StringComparison.Ordinal) && at > Bullet.Length)
                criteria.Add((line[Bullet.Length..at].Trim(), line[(at + Arrow.Length)..].Trim()));
            else subject.Add(line);
        }
        return (string.Join("\n", subject).Trim(), criteria);
    }

    /// <summary>The same on one line, for a list: « sujet · de → à ».</summary>
    public static string Line(string text)
    {
        var (subject, criteria) = Split(text);
        return subject + string.Concat(criteria.Select(c => " · " + c.From + Arrow + c.To));
    }

    private static string OneLine(string s) => s.Replace('\r', ' ').Replace('\n', ' ').Replace('→', '-').Trim();
}
