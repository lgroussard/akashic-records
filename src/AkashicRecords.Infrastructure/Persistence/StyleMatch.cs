using System.Globalization;
using System.Text;
using AkashicRecords.Domain;

namespace AkashicRecords.Infrastructure.Persistence;

/// <summary>
/// Which styles an edit sentence calls, and the sentence as sent: a style is called when its name is in the sentence
/// as a whole word, ignoring case and accents ("Alyssa" in "alyssa à la plage", not in "Alyssandra"). The phone does
/// the same matching (data/Styles.kt) to show its chip.
/// </summary>
public static class StyleMatch
{
    public static List<ImageStyle> Called(string? prompt, IEnumerable<ImageStyle> styles)
    {
        var result = new List<ImageStyle>();
        if (string.IsNullOrWhiteSpace(prompt)) return result;
        var folded = Fold(prompt);
        foreach (var style in styles)
            if (!string.IsNullOrWhiteSpace(style.Name) && Find(folded, Fold(style.Name.Trim()), 0) >= 0) result.Add(style);
        return result;
    }

    /// <summary>The sentence with each called style's name replaced by its trigger, and its words added at the end.</summary>
    public static string Rewrite(string prompt, IReadOnlyList<ImageStyle> called)
    {
        var text = prompt;
        foreach (var style in called)
        {
            var name = Fold(style.Name.Trim());
            if (name.Length == 0) continue;
            // Folding keeps one character per character (accents are dropped from precomposed letters), so positions
            // found in the folded text are positions in the sentence.
            for (var at = Find(Fold(text), name, 0); at >= 0; at = Find(Fold(text), name, at + style.Trigger.Length))
                text = text[..at] + style.Trigger + text[(at + name.Length)..];
        }
        var words = called.Select(s => s.Words.Trim()).Where(w => w.Length > 0).ToList();
        return words.Count == 0 ? text : text.TrimEnd().TrimEnd(',', '.') + ", " + string.Join(", ", words);
    }

    // A whole-word occurrence of `word` in `text` from `start`, or -1.
    private static int Find(string text, string word, int start)
    {
        for (var at = text.IndexOf(word, Math.Min(start, text.Length), StringComparison.Ordinal); at >= 0;
             at = at + 1 < text.Length ? text.IndexOf(word, at + 1, StringComparison.Ordinal) : -1)
        {
            var before = at == 0 || !char.IsLetterOrDigit(text[at - 1]);
            var after = at + word.Length >= text.Length || !char.IsLetterOrDigit(text[at + word.Length]);
            if (before && after) return at;
        }
        return -1;
    }

    // Lower case without accents, one character for one character.
    private static string Fold(string s)
    {
        var chars = new char[s.Length];
        for (var i = 0; i < s.Length; i++)
        {
            var d = s[i].ToString().Normalize(NormalizationForm.FormD);
            var c = d.FirstOrDefault(ch => CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark);
            chars[i] = char.ToLowerInvariant(c == default ? s[i] : c);
        }
        return new string(chars);
    }
}
