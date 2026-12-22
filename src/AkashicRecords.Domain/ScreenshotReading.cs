namespace AkashicRecords.Domain;

/// <summary>
/// « Lire des captures »: screenshots of a recipe or of words read by Qwen3-VL (the text encoder of Qwen Image, already
/// in ComfyUI), on the PC. The model is asked for plain text in the formats the app already reads: a recipe the way
/// « Coller une recette » understands it (RecipePaste), words as « mot⇥définition⇥exemple » lines (the phone's
/// WordParser, tab format). The result always lands in an editable preview before anything is saved.
/// </summary>
public static class ScreenshotReading
{
    public const string Recipe = "recipe";
    public const string Words = "words";

    /// <summary>At most this many screenshots per reading (the model reads them all in one go).</summary>
    public const int MaxPictures = 8;

    /// <summary>Each screenshot is reduced to this many pixels at most (still readable, fewer tokens).</summary>
    public const int MaxPixels = 1_500_000;

    public const int AnswerLength = 3000;

    public static bool IsKind(string? kind) => kind is Recipe or Words;

    public static string Question(string kind) => kind == Words ? WordsQuestion : RecipeQuestion;

    private const string RecipeQuestion =
        "These screenshots show one cooking recipe, possibly spread over several pictures in order. " +
        "Copy the recipe exactly as written, in its own language, without inventing or translating anything, " +
        "and ignore everything that is not the recipe (menus, ads, comments, buttons, likes). " +
        "Answer in plain text only, no Markdown, with this layout:\n" +
        "first line: the recipe's title\n" +
        "a line « Pour N personnes » if the number of servings is shown\n" +
        "a line « Ingrédients », then one ingredient per line with its quantity\n" +
        "a line « Préparation », then one step per line\n" +
        "a line « Notes », then the times, tips and remarks if there are any.";

    private const string WordsQuestion =
        "These screenshots show words with their definitions (a word of the day, a vocabulary list or note). " +
        "List every word that is defined, exactly as written, in its own language, without inventing anything, " +
        "and ignore everything else (menus, ads, dates, buttons). " +
        "Answer in plain text only, no Markdown: one line per word, made of the word, a tab character, its definition, " +
        "and, when an example sentence is shown, another tab character and the example.";

    /// <summary>The model's answer without what it sometimes wraps around it (code fences, a reasoning block, bold).</summary>
    public static string Clean(string? answer)
    {
        var text = (answer ?? string.Empty).Replace("\r", string.Empty);
        var think = text.IndexOf("</think>", StringComparison.Ordinal);
        if (think >= 0) text = text[(think + "</think>".Length)..];
        var lines = text.Split('\n')
            .Where(l => !l.TrimStart().StartsWith("```", StringComparison.Ordinal))
            .Select(l => l.Replace("**", string.Empty).TrimEnd());
        return string.Join("\n", lines).Trim();
    }

    /// <summary>
    /// The words' answer as tab-separated lines: a line written « mot : définition » or « mot — définition » instead
    /// (models do it now and then) gets its tab; anything else is left as is, for the phone's preview to flag.
    /// </summary>
    public static string WordLines(string? answer)
    {
        var lines = new List<string>();
        foreach (var raw in Clean(answer).Split('\n'))
        {
            // Two tabs in a row (the model leaves an empty field now and then) are one separator.
            var line = System.Text.RegularExpressions.Regex.Replace(raw.Trim().TrimStart('-', '•', '*', ' '), "\t{2,}", "\t");
            if (line.Length == 0) continue;
            if (!line.Contains('\t'))
            {
                foreach (var sep in new[] { " : ", " — ", " – ", " - ", ": " })
                {
                    var at = line.IndexOf(sep, StringComparison.Ordinal);
                    if (at <= 0) continue;
                    line = line[..at].Trim() + "\t" + line[(at + sep.Length)..].Trim();
                    break;
                }
            }
            lines.Add(line);
        }
        return string.Join("\n", lines);
    }
}
