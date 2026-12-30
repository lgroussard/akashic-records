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
    public static string Join(string subject, IEnumerable<(string From, string To)> criteria, params string[] people)
    {
        var lines = criteria.Select(c => (From: OneLine(c.From), To: OneLine(c.To))).Where(c => c.From.Length > 0 && c.To.Length > 0).Take(Max)
            .Select(c => "\n" + Bullet + c.From + Arrow + c.To);
        return subject.Trim() + string.Concat(people.Select(OneLine).Where(p => p.Length > 0).Take(MaxPeople).Select(p => "\n" + PersonMark + p)) + string.Concat(lines);
    }

    /// <summary>The subject's own sentence, and the criteria written after it.</summary>
    public static (string Subject, List<(string From, string To)> Criteria) Split(string text)
    {
        var subject = new List<string>();
        var criteria = new List<(string, string)>();
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith(PersonMark, StringComparison.Ordinal) || line.StartsWith(PlaceMark, StringComparison.Ordinal) || line.StartsWith(FixedMark, StringComparison.Ordinal)) continue; // see People, PlaceOf, FixedOf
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
        return subject + (PlaceOf(text) is { Length: > 0 } place ? " · lieu : " + place : "") + (FixedOf(text) is { Length: > 0 } kept ? " · ne change pas : " + kept : "") + string.Concat(People(text).Select(p => " · " + p)) + string.Concat(criteria.Select(c => " · " + c.From + Arrow + c.To));
    }

    // ---- « Le lieu » : where every picture happens, kept as one more line; without it the AI finds a place for each picture.

    private const string PlaceMark = Bullet + "Le lieu : ";

    /// <summary>The place written in a subject's text, "" without one.</summary>
    public static string PlaceOf(string text) => Marked(text, PlaceMark);

    /// <summary>The same text with this place ("" = none), whatever it had before.</summary>
    public static string WithPlace(string text, string place) => WithMarked(text, PlaceMark, place);

    // ---- « Ce qui ne change pas » : what keeps the same look in every picture (the trunk of a tree that grows leafier), one more line too.

    private const string FixedMark = Bullet + "Ce qui ne change pas : ";

    /// <summary>What never changes, as written in a subject's text, "" without any.</summary>
    public static string FixedOf(string text) => Marked(text, FixedMark);

    /// <summary>The same text with this never changing ("" = nothing), whatever it had before.</summary>
    public static string WithFixed(string text, string kept) => WithMarked(text, FixedMark, kept);

    /// <summary>The same text with the place and what never changes of another one: said again when its lines are written anew.</summary>
    public static string WithSame(string text, string from) => WithFixed(WithPlace(text, PlaceOf(from)), FixedOf(from));

    private static string Marked(string text, string mark) =>
        text.Split('\n').Select(l => l.Trim()).Where(l => l.StartsWith(mark, StringComparison.Ordinal)).Select(l => l[mark.Length..].Trim()).FirstOrDefault(p => p.Length > 0) ?? "";

    private static string WithMarked(string text, string mark, string said)
    {
        var rest = string.Join("\n", text.Split('\n').Where(l => !l.Trim().StartsWith(mark, StringComparison.Ordinal)));
        return OneLine(said) is { Length: > 0 } one ? rest + "\n" + mark + one : rest;
    }

    // ---- « La personne » : what the player wants the subject to look like, the same at every floor. Nothing is ever
    // invented: without it, no picture says a word about a face or a body (a style may decide alone).

    public const int MaxPeople = 3;
    private const string PersonMark = Bullet + "La personne : ";

    /// <summary>The traits offered ready-made, at most one of each kind, all off at first; kept as plain words.</summary>
    public static readonly (string Name, string[] Choices)[] PersonKinds =
    [
        ("Genre", ["une femme", "un homme", "une personne androgyne"]),
        ("Âge", ["25 ans", "35 ans", "45 ans", "55 ans", "65 ans"]),
        ("Origine", ["origine européenne", "origine méditerranéenne", "origine africaine", "origine nord-africaine", "origine moyen-orientale", "origine indienne", "origine est-asiatique", "origine latino-américaine"]),
        ("Couleur des cheveux", ["cheveux noirs", "cheveux bruns", "cheveux roux", "cheveux blonds", "cheveux gris"]),
        ("Coiffure", ["cheveux courts", "coupe au carré", "cheveux longs et lisses", "cheveux longs et ondulés", "cheveux bouclés", "cheveux crépus", "longue tresse", "chignon"]),
        ("Visage", ["visage ovale", "visage rond", "visage carré", "visage anguleux"]),
        ("Yeux", ["yeux marron", "yeux noirs", "yeux verts", "yeux bleus"]),
        ("Peau", ["peau claire", "peau claire à taches de rousseur", "peau mate", "peau brune", "peau noire"]),
        ("Taille", ["petite taille", "taille moyenne", "grande taille"]),
        ("Silhouette", ["silhouette mince", "silhouette athlétique", "silhouette ronde", "silhouette carrée"]),
    ];

    /// <summary>The people written in a subject's text (none to MaxPeople), one line each.</summary>
    public static List<string> People(string text) =>
        text.Split('\n').Select(l => l.Trim()).Where(l => l.StartsWith(PersonMark, StringComparison.Ordinal)).Select(l => Grown(l[PersonMark.Length..]))
            .Where(p => p.Length > 0).Take(MaxPeople).ToList();

    // Everyone in the pictures is an adult: an age under 18 is left out.
    private static string Grown(string person) =>
        string.Join(", ", person.Split(',').Select(p => p.Trim()).Where(p => p.Length > 0 && !System.Text.RegularExpressions.Regex.IsMatch(p, @"(?<![0-9])(0?[0-9]|1[0-7])\s*ans(?![a-z])")));

    // A known character or person, said to be one by the player (« Tracer d'Overwatch »): first in the person's text.
    private const string CharacterMark = "personnage : ";

    /// <summary>The person as one text: the known character they are ("" = none), the traits turned on ("" = off, in
    /// PersonKinds' order), then the player's own words.</summary>
    public static string PersonOf(IEnumerable<string> traits, string own, string character = "")
    {
        var name = string.Join(' ', OneLine(character).Split([',', ' '], StringSplitOptions.RemoveEmptyEntries));
        return string.Join(", ", traits.Prepend(name.Length > 0 ? CharacterMark + name : "").Append(OneLine(own)).Where(t => t.Length > 0));
    }

    /// <summary>The known character a person's text names, "" when it is only a description.</summary>
    public static string CharacterOf(string person) =>
        person.Split(',')[0].Trim() is var first && first.StartsWith(CharacterMark, StringComparison.Ordinal) ? first[CharacterMark.Length..].Trim() : "";

    /// <summary>Back from <see cref="PersonOf"/>: the trait turned on in each kind ("" = none) and the rest, the
    /// player's own words (the character apart: <see cref="CharacterOf"/>).</summary>
    public static (string[] Traits, string Own) PersonParts(string person)
    {
        var traits = PersonKinds.Select(_ => "").ToArray();
        var own = new List<string>();
        foreach (var part in person.Split(',').Select(p => p.Trim()).Where(p => p.Length > 0).Skip(CharacterOf(person).Length > 0 ? 1 : 0))
        {
            var kind = Array.FindIndex(PersonKinds, k => k.Choices.Contains(part));
            if (kind >= 0 && traits[kind].Length == 0) traits[kind] = part; else own.Add(part);
        }
        return (traits, string.Join(", ", own));
    }

    /// <summary>The words that may name a style: the subject's sentence and the people.</summary>
    public static string Named(string text) => string.Join(" ", People(text).Prepend(Split(text).Subject));

    private static string OneLine(string s) => s.Replace('\r', ' ').Replace('\n', ' ').Replace('→', '-').Trim();
}
