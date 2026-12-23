using System.Globalization;
using System.Text.RegularExpressions;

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
        "a line « Notes », then the times, tips and remarks if there are any\n" +
        "last line, always: « Photo: N [x1, y1, x2, y2] », where N is the number of the picture (1 for the first) that shows " +
        "a photograph of the finished dish and the box is that photograph alone, tightly, without any text or button around it, " +
        "in coordinates from 0 to 1000 relative to that picture; « Photo: none » if there is no photograph of the dish.";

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

    /// <summary>Where the photograph of the dish is: the picture's index (from 0) and its box, as fractions of it.</summary>
    public sealed record PhotoBox(int Picture, double Left, double Top, double Right, double Bottom);

    // The box is right within about 2 % of the picture: cut a little inside it rather than keep a strip of the page.
    private const double PhotoInset = 0.015;

    /// <summary>
    /// The recipe's answer without its « Photo: » line, and the photograph it points to: null when there is none, or when
    /// the box makes no sense (unknown picture, upside down, too small to be the dish).
    /// </summary>
    public static (string Text, PhotoBox? Photo) TakePhoto(string text, int pictureCount)
    {
        PhotoBox? photo = null;
        var lines = new List<string>();
        foreach (var line in text.Split('\n'))
        {
            var m = PhotoLine.Match(line);
            if (!m.Success) { lines.Add(line); continue; }
            if (photo is not null || !m.Groups["n"].Success) continue;
            double At(string g) => Math.Clamp(double.Parse(m.Groups[g].Value, CultureInfo.InvariantCulture) / 1000, 0, 1);
            var (left, top, right, bottom) = (At("x1"), At("y1"), At("x2"), At("y2"));
            if (!int.TryParse(m.Groups["n"].Value, out var n) || n < 1 || n > pictureCount) continue;
            if (right - left < 0.15 || bottom - top < 0.06) continue;
            // An edge of the screen is the photograph's own edge.
            photo = new PhotoBox(n - 1, left <= 0.005 ? 0 : left + PhotoInset, top <= 0.005 ? 0 : top + PhotoInset,
                right >= 0.995 ? 1 : right - PhotoInset, bottom >= 0.995 ? 1 : bottom - PhotoInset);
        }
        return (string.Join("\n", lines).Trim(), photo);
    }

    private static readonly Regex PhotoLine = new(
        @"^\W*photo\s*:\s*(?:none|aucune|(?:picture\s*)?(?<n>\d{1,2})\s*:?\s*\[\s*(?<x1>\d+(?:\.\d+)?)\s*,\s*(?<y1>\d+(?:\.\d+)?)\s*,\s*(?<x2>\d+(?:\.\d+)?)\s*,\s*(?<y2>\d+(?:\.\d+)?)\s*\])\W*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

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
