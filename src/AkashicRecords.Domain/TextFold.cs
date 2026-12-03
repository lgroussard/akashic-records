using System.Globalization;
using System.Text;

namespace AkashicRecords.Domain;

// Accent- and case-insensitive text comparison shared by every search and matcher of the app: lowercases,
// removes the accents through Unicode decomposition (é, ô, á, ó, ú, ñ, ç... down to their base letter) and spells
// out the ligatures that have no decomposition (œ -> oe, æ -> ae, ß -> ss). "Crème", "CREME" and "crème" all
// fold to "creme"; "BŒUF" to "boeuf". Everything else (digits, punctuation, emoji) is kept as it is.
public static class TextFold
{
    public static string Fold(string? text) => FoldWithMap(text, out _);

    // Same as Fold, and map[i] = index in the original text of the folded character i (a ligature gives two
    // folded characters that point at the same original one), to find back where a match sits in the original.
    public static string FoldWithMap(string? text, out int[] map)
    {
        text ??= string.Empty;
        var sb = new StringBuilder(text.Length);
        var indices = new List<int>(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (ch < 128)
            {
                sb.Append(char.ToLowerInvariant(ch));
                indices.Add(i);
                continue;
            }
            if (char.IsSurrogate(ch))
            {
                // Emoji and other characters outside the basic plane: kept untouched (Normalize rejects a lone half).
                sb.Append(ch);
                indices.Add(i);
                continue;
            }
            var lower = char.ToLowerInvariant(ch);
            var spelled = lower switch
            {
                'œ' => "oe",
                'æ' => "ae",
                'ß' => "ss",
                _ => null,
            };
            if (spelled is not null)
            {
                foreach (var c in spelled) { sb.Append(c); indices.Add(i); }
                continue;
            }
            foreach (var c in lower.ToString().Normalize(NormalizationForm.FormD))
            {
                if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
                sb.Append(c);
                indices.Add(i);
            }
        }
        map = indices.ToArray();
        return sb.ToString();
    }

    // Does the text contain the query, ignoring case and accents?
    public static bool Contains(string? text, string? query)
    {
        var q = Fold(query);
        return q.Length == 0 || Fold(text).Contains(q, StringComparison.Ordinal);
    }

    // Index in the original text where the query first appears (case and accents ignored), or -1.
    public static int IndexOf(string? text, string? query)
    {
        var q = Fold(query);
        if (q.Length == 0) return -1;
        var folded = FoldWithMap(text, out var map);
        var at = folded.IndexOf(q, StringComparison.Ordinal);
        return at < 0 ? -1 : map[at];
    }
}
