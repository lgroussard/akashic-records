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
    public static string Join(string subject, IEnumerable<(string From, string To)> criteria, string person = "")
    {
        var lines = criteria.Select(c => (From: OneLine(c.From), To: OneLine(c.To))).Where(c => c.From.Length > 0 && c.To.Length > 0).Take(Max)
            .Select(c => "\n" + Bullet + c.From + Arrow + c.To);
        person = OneLine(person);
        return subject.Trim() + (person.Length > 0 ? "\n" + PersonMark + person : "") + string.Concat(lines);
    }

    /// <summary>The subject's own sentence, and the criteria written after it.</summary>
    public static (string Subject, List<(string From, string To)> Criteria) Split(string text)
    {
        var subject = new List<string>();
        var criteria = new List<(string, string)>();
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith(PersonMark, StringComparison.Ordinal)) continue; // see Person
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
        var person = Person(text);
        return subject + (person.Length > 0 ? " · " + person : "") + string.Concat(criteria.Select(c => " · " + c.From + Arrow + c.To));
    }

    // ---- « La personne » : what the player wants the subject to look like, the same at every floor. Nothing is ever
    // invented: without it, no picture says a word about a face or a body (a style may decide alone).

    private const string PersonMark = Bullet + "La personne : ";

    /// <summary>The traits offered ready-made, at most one of each kind, all off at first; kept as plain words.</summary>
    public static readonly (string Name, string[] Choices)[] PersonKinds =
    [
        ("Âge", ["25 ans", "35 ans", "45 ans", "55 ans", "65 ans"]),
        ("Couleur des cheveux", ["cheveux noirs", "cheveux bruns", "cheveux roux", "cheveux blonds", "cheveux gris"]),
        ("Coiffure", ["cheveux courts", "coupe au carré", "cheveux longs et lisses", "cheveux longs et ondulés", "cheveux bouclés", "cheveux crépus", "longue tresse", "chignon"]),
        ("Visage", ["visage ovale", "visage rond", "visage carré", "visage anguleux"]),
        ("Yeux", ["yeux marron", "yeux noirs", "yeux verts", "yeux bleus"]),
        ("Peau", ["peau claire", "peau claire à taches de rousseur", "peau mate", "peau brune", "peau noire"]),
        ("Taille", ["petite taille", "taille moyenne", "grande taille"]),
        ("Silhouette", ["silhouette mince", "silhouette athlétique", "silhouette ronde", "silhouette carrée"]),
    ];

    /// <summary>The person written in a subject's text; "" when the player left it empty.</summary>
    public static string Person(string text) =>
        text.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith(PersonMark, StringComparison.Ordinal))?[PersonMark.Length..].Trim() ?? "";

    /// <summary>The person as one text: the traits turned on ("" = off, in PersonKinds' order), then the player's own words.</summary>
    public static string PersonOf(IEnumerable<string> traits, string own) =>
        string.Join(", ", traits.Append(OneLine(own)).Where(t => t.Length > 0));

    /// <summary>Back from <see cref="PersonOf"/>: the trait turned on in each kind ("" = none) and the rest, the player's own words.</summary>
    public static (string[] Traits, string Own) PersonParts(string person)
    {
        var traits = PersonKinds.Select(_ => "").ToArray();
        var own = new List<string>();
        foreach (var part in person.Split(',').Select(p => p.Trim()).Where(p => p.Length > 0))
        {
            var kind = Array.FindIndex(PersonKinds, k => k.Choices.Contains(part));
            if (kind >= 0 && traits[kind].Length == 0) traits[kind] = part; else own.Add(part);
        }
        return (traits, string.Join(", ", own));
    }

    /// <summary>The words that may name a style: the subject's sentence and the person.</summary>
    public static string Named(string text) => (Split(text).Subject + " " + Person(text)).Trim();

    private static string OneLine(string s) => s.Replace('\r', ' ').Replace('\n', ' ').Replace('→', '-').Trim();
}
