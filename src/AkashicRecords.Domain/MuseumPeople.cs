using System.Globalization;
using System.Text;
using System.Text.Json;

namespace AkashicRecords.Domain;

/// <summary>A picture of the collection as the museum's people see it: who is in it (<see cref="MuseumPeople.KeyOf"/> → the name as
/// written) and the words of its title.</summary>
public sealed record Portrait(CollectedPicture Picture, IReadOnlyDictionary<string, string> Who, string Title);

/// <summary>
/// The characters who step out of their frames (docs/base/RULES.md): who a picture shows, which room's theme its title shares a word
/// with, what they say. Pure; the phone's MuseumPeople.kt is the same: change both.
/// </summary>
public static class MuseumPeople
{
    /// <summary>Added when an answer could not be read, the second time.</summary>
    public const string RetrySuffix = "\nReply with one valid JSON object only, nothing before or after it.";
    public const int ThemeWords = 4, LineLength = 160, AboutLength = 400, AnswerLength = 700;

    // Words of a title or a theme that say nothing.
    private static readonly HashSet<string> Small = new(StringComparer.Ordinal)
    {
        "les", "des", "une", "aux", "sur", "sou", "dan", "par", "pour", "avec", "san", "son", "ses", "sa", "mes", "tes", "nos", "vos", "leur", "que", "qui", "est", "elle", "ell", "ils",
        "the", "and", "for", "with", "vers", "ver", "chez", "entre", "tout", "toute", "tou", "plu", "pas", "cette", "cet", "ces", "ce", "son", "mon", "ton", "der", "di", "se", "ne", "le", "la", "de", "du", "un",
    };

    /// <summary>The words that count: small letters, no accents, no plural, three letters at least.</summary>
    public static List<string> Words(string text)
    {
        var plain = new StringBuilder();
        foreach (var c in text.Replace("œ", "oe").Replace("Œ", "oe").Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            var small = char.ToLowerInvariant(c);
            plain.Append(small is >= 'a' and <= 'z' or >= '0' and <= '9' ? small : ' ');
        }
        return plain.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => w.Length > 2 && !Small.Contains(w))
            .Select(w => w.Length > 3 && w[^1] is 's' or 'x' ? w[..^1] : w).Where(w => !Small.Contains(w)).Distinct().ToList();
    }

    /// <summary>A theme as it is kept: its first words, one space between them; "" when none of them counts.</summary>
    public static string Theme(string text)
    {
        var words = text.Split([' ', ',', ';', '\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries).Where(w => Words(w).Count > 0).Take(ThemeWords).ToList();
        var theme = string.Join(' ', words);
        return theme.Length > 60 ? theme[..60].Trim() : theme;
    }

    public static bool Shares(string title, string theme) => Words(theme) is { Count: > 0 } wanted && Words(title).Any(wanted.Contains);

    /// <summary>« Tracer d'Overwatch », « Tracer from Overwatch » and « tracer » are the same one.</summary>
    public static string KeyOf(string name)
    {
        var known = System.Text.RegularExpressions.Regex.Match(name.Trim(), @"^(.+?) (?:from |de la |de l['’]|du |des |de |d['’])(.+)$") is { Success: true } m ? m.Groups[1].Value : name;
        var plain = new StringBuilder();
        foreach (var c in known.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            plain.Append(char.IsLetterOrDigit(c) ? char.ToLowerInvariant(c) : ' ');
        }
        return string.Join(' ', plain.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>Who the pictures of a game show, from its text (LadderCriteria): key → name as written.</summary>
    public static Dictionary<string, string> WhoIn(string subject)
    {
        var who = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var name in LadderCriteria.People(subject).Select(LadderCriteria.CharacterOf))
            if (KeyOf(name) is { Length: > 0 } key) who.TryAdd(key, name);
        return who;
    }

    /// <summary>The game's text once the player said who is in its pictures: the first person described gets the name, or a new one.</summary>
    public static string WithCharacter(string subject, string name)
    {
        var (sentence, criteria) = LadderCriteria.Split(subject);
        var people = LadderCriteria.People(subject);
        if (people.Count == 0) people.Add("");
        var (traits, own) = LadderCriteria.PersonParts(people[0]);
        people[0] = LadderCriteria.PersonOf(traits, own, name);
        return LadderCriteria.WithPlace(LadderCriteria.Join(sentence, criteria, [.. people]), LadderCriteria.PlaceOf(subject));
    }

    // ------------------------------------------------------------------ what they say

    // By rank, D to S: {0} is the theme of the room. Written for this game; said as they are until the AI gives them the character's voice.
    private static readonly string[][] Lines =
    [
        [
            "Ah, te voilà ! Je sors à peine du cadre, j'ai encore des fourmis dans les jambes.",
            "« {0} », c'est donc le nom de la salle ? Laisse-moi deux minutes pour m'y faire.",
            "Celui-là, c'est mon tout premier portrait ici. On voit que je ne savais pas où mettre les mains.",
            "Chut, le gardien dort. J'ai compté ses ronflements : quarante-deux.",
            "Tu tombes bien, quelqu'un a laissé la fenêtre ouverte et mon cadre penche.",
            "J'ai croisé une visiteuse tout à l'heure. Elle a cru que je faisais partie du mobilier.",
        ],
        [
            "Regarde ce portrait-là : je suis presque de profil. C'est mon bon côté, enfin l'un des deux.",
            "J'ai fait le tour de la salle « {0} ». Il y a exactement onze pas d'un mur à l'autre.",
            "Tu as remarqué ? J'ai changé de pose pendant que tu regardais ailleurs.",
            "On m'a demandé un autographe ce matin. J'ai signé sur le mur, ne le dis à personne.",
            "J'échangerais bien ma place avec le tableau d'en face, il a la meilleure lumière.",
            "Le vernis me gratte un peu, mais ne le répète pas à la personne qui m'a encadré.",
        ],
        [
            "Là, on commence à parler. Celui-ci, les visiteurs s'arrêtent devant, je les ai chronométrés.",
            "« {0} », ça me va plutôt bien, non ? Réponds oui, j'ai déjà choisi mon mur.",
            "Un visiteur m'a fait un signe hier. J'ai répondu. Il en parle encore.",
            "Si tu achètes la salle d'à côté, je veux être près de la porte. Je m'ennuie vite.",
            "J'ai essayé d'entrer dans le tableau voisin. On m'a dit de frapper avant.",
            "Tu reviens souvent ici. Je commence à reconnaître tes pas dans le couloir.",
        ],
        [
            "Celui-ci, je l'ai gardé pour les grands jours. Aujourd'hui, ça compte.",
            "Toute la salle « {0} » tourne autour de ce portrait. Je ne dis pas ça pour me vanter. Enfin, si.",
            "Un collectionneur voulait m'acheter. Je lui ai tiré la langue dès qu'il a tourné le dos.",
            "Reste encore un peu, la nuit les autres portraits ne parlent que du temps qu'il fait.",
            "Je t'ai gardé la meilleure place, juste là, sur le banc. Il grince, mais on s'y fait.",
            "Si les voleurs reviennent, je crie. J'ai répété, ça résonne jusque dans la réserve.",
        ],
        [
            "Voilà, c'est mon plus beau. Tu l'as cherché longtemps, je t'ai vu tourner en rond.",
            "Maintenant tu m'as vraiment vu sous tous les angles. À toi : c'est quoi, ton meilleur profil ?",
            "Quand on éteint dans la salle « {0} », c'est celui-ci qui brille encore un peu. J'ai vérifié.",
            "Ce portrait-là, promets-moi de ne jamais le vendre. Même très cher. Bon, demande-moi d'abord.",
            "Je pourrais aller dans n'importe quelle salle du musée. Je suis ici, et ce n'est pas un hasard.",
            "On devrait nous peindre ensemble, un jour. Tu tiendrais le cadre et moi la pose.",
        ],
    ];

    /// <summary>The five lines (D to S) someone starts with in a room.</summary>
    public static string[] FirstLines(string theme, ulong seed)
    {
        var said = new string[5];
        for (var rank = 0; rank < 5; rank++)
        {
            var bank = Lines[rank];
            said[rank] = bank[(int)(ChessBoard.Mix(ref seed) % (ulong)bank.Length)].Replace("{0}", theme);
        }
        return said;
    }

    public static string Line(string text)
    {
        var line = string.Join(' ', text.Split([' ', '\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries)).Trim('«', '»', '"', '“', '”', ' ', '\u00A0');
        return line.Length > LineLength ? line[..LineLength].TrimEnd() + "…" : line;
    }

    /// <summary>Asks for the five lines in the character's own voice: the ideas are given, only the voice is the AI's (left to invent
    /// everything, it wrote lines anybody could say).</summary>
    public static string LinesQuestion(string name, string about, string theme, IReadOnlyList<string> ideas) =>
        "Tu es dialoguiste de jeu vidéo. Un personnage est sorti de ses portraits et se promène dans le musée du joueur, dans la salle « " + theme + " ».\n"
        + "Personnage : " + name + ", adulte." + (about.Trim().Length > 0 ? "\nCe qu'on sait de lui ou d'elle : " + about.Trim() : "") + "\n"
        + "Réécris chacune des cinq répliques avec sa voix, en français parlé, 22 mots au plus. Garde l'idée et son détail concret ; change la façon de le dire, et ajoute un détail propre à ce personnage "
        + "dans deux répliques au plus. Le personnage parle toujours au joueur, qu'il tutoie. Pas de devise, pas d'explication de ses sentiments, aucun geste entre parenthèses.\n"
        + string.Join("\n", ideas.Select((idea, i) => $"{i + 1}. {idea}"))
        + "\nRéponds seulement avec le JSON, dans le même ordre : {\"lines\":[\"…\",\"…\",\"…\",\"…\",\"…\"]}";

    /// <summary>The five lines of an answer, or null.</summary>
    public static string[]? ParseLines(string answer)
    {
        var (from, to) = (answer.IndexOf('{'), answer.LastIndexOf('}'));
        if (from < 0 || to <= from) return null;
        try
        {
            using var doc = JsonDocument.Parse(answer[from..(to + 1)]);
            if (!doc.RootElement.TryGetProperty("lines", out var list) || list.ValueKind != JsonValueKind.Array) return null;
            var lines = list.EnumerateArray().Select(e => e.ValueKind == JsonValueKind.String ? Line(e.GetString() ?? "") : "").ToArray();
            return lines.Length == 5 && lines.All(l => l.Length > 0) ? lines : null;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException) { return null; }
    }
}
