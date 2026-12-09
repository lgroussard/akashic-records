namespace AkashicRecords.Domain;

/// <summary>
/// Art › Inspirations: text kept for later (quotes, memories, ideas, poem sources…). One synced table (Inspiration), key
/// CreatedAt. Body is kept exactly as typed (line breaks too). Tags: free words separated by commas. Kind is one of the
/// codes of <see cref="Inspirations.Kinds"/>, the same on the phone (data/Wishes.kt).
/// </summary>
public sealed class Inspiration
{
    public int Id { get; set; }
    public string Kind { get; set; } = Inspirations.Idea;
    public string Title { get; set; } = string.Empty;
    public string Body { get; set; } = string.Empty;
    public string? Author { get; set; }
    public string Tags { get; set; } = string.Empty;
    public string CreatedAt { get; set; } = string.Empty;
    public string UpdatedAt { get; set; } = string.Empty;
}

public static class Inspirations
{
    public const string Quote = "Citation", Memory = "Souvenir", Idea = "Idee", PoemSource = "SourcePoeme",
        Expression = "Expression", Artists = "Artistes", Activities = "Activites", Reminder = "Rappel";

    /// <summary>The fixed list, in the order of the left column.</summary>
    public static readonly IReadOnlyList<string> Kinds = [Quote, Memory, Idea, PoemSource, Expression, Artists, Activities, Reminder];

    public static string Label(string kind) => kind switch
    {
        Quote => "Citation", Memory => "Souvenir", Idea => "Idée", PoemSource => "Source de poème", Expression => "Mon expression",
        Artists => "Artistes à découvrir", Activities => "Activités", Reminder => "Rappel", _ => kind,
    };

    /// <summary>The left column's name of a kind: « Citations », « Sources de poèmes »…</summary>
    public static string PluralLabel(string kind) => kind switch
    {
        Quote => "Citations", Memory => "Souvenirs", Idea => "Idées", PoemSource => "Sources de poèmes", Expression => "Mon expression",
        Artists => "Artistes à découvrir", Activities => "Activités", Reminder => "Rappels", _ => kind,
    };

    public static IReadOnlyList<string> TagList(string? tags) =>
        (tags ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Whether every word of <paramref name="query"/> is in its title, text, author or tags (accents and case
    /// ignored). Same on the phone; tests/collections-rules.tsv « inspmatch ».</summary>
    public static bool Matches(string? query, string title, string body, string? author, string tags)
    {
        var words = TextFold.Fold(query).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return true;
        var hay = TextFold.Fold($"{title}\n{body}\n{author}\n{tags}");
        return words.All(hay.Contains);
    }
}
