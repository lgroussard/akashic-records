using System.Text.RegularExpressions;

namespace AkashicRecords.App.Views;

/// <summary>One line of the redesigned recipe page's ingredient list: « 400 g » + « pois chiches », or a sub-title.</summary>
public sealed record RecipeIngredientLine(string Quantity, string Name, bool IsHeader);

/// <summary>One numbered step of the redesigned recipe page.</summary>
public sealed record RecipeStepLine(int Number, string Text);

/// <summary>
/// Reads a recipe's free text (as typed on the PC or the phone) into the lines the redesigned page shows. Display
/// only: the text itself is never rewritten, it is still edited as typed behind « Modifier ».
/// </summary>
public static partial class RecipeReadModel
{
    // The phone's rules (RecipeText.kt), so both sides read a recipe the same way: a leading amount — a number,
    // a fraction « 1/2 », ½ ¼ ¾ — maybe a range « 5 à 6 » / « 2-3 », then a unit kept as written; « de » / « d' »
    // after it is dropped (« 200 g de farine » → « 200 g » + « farine »).
    private const string Num = @"\d+(?:[.,]\d+)?(?:\s*/\s*\d+)?|[½¼¾]";

    [GeneratedRegex(@"^(" + Num + @")(\s*(?:à|-|–)\s*(?:" + Num + @"))?\s*" +
        @"(kg|g|mg|ml|cl|dl|l|c\.?\s*à\s*(?:soupe|café|s\.?|c\.?)|cuillères?\s+à\s+(?:soupe|café)|" +
        @"pincées?|gousses?|tranches?|bottes?|brins?|verres?|sachets?|boîtes?|tasses?)?(?=\s|$)\s*", RegexOptions.IgnoreCase)]
    private static partial Regex AmountPattern();

    [GeneratedRegex(Num)]
    private static partial Regex NumberPattern();

    [GeneratedRegex(@"^(?:de\s+|d['’]\s*)", RegexOptions.IgnoreCase)]
    private static partial Regex OfPattern();

    [GeneratedRegex(@"^pour\s+\d+", RegexOptions.IgnoreCase)]
    private static partial Regex ServingsPattern();

    [GeneratedRegex(@"^pour\s+(\d+)\b", RegexOptions.IgnoreCase)]
    private static partial Regex ServingsCountPattern();

    // « 1. », « 2) », « - », « • » typed in front of a step: the page numbers the steps itself.
    [GeneratedRegex(@"^(?:\d+\s*[.)]|[-•*])\s*")]
    private static partial Regex StepPrefixPattern();

    /// <summary>
    /// The portions the recipe gives: its « Portions » field, else a « Pour 6 personnes » line in the ingredients
    /// (as the phone's servingsOf); null when neither says.
    /// </summary>
    public static int? ServingsOf(AkashicRecords.Domain.Recipe? recipe)
    {
        if (recipe is null) return null;
        if (recipe.Servings > 0) return recipe.Servings;
        foreach (var line in (recipe.Ingredients ?? string.Empty).Split('\n'))
        {
            var m = ServingsCountPattern().Match(line.Trim());
            if (m.Success && int.TryParse(m.Groups[1].Value, out var n) && n > 0) return n;
        }
        return null;
    }

    /// <summary>
    /// The ingredient lines, amount apart, the amounts scaled by <paramref name="factor"/> (1 = exactly as written).
    /// Display only: the recipe's text is never rewritten.
    /// </summary>
    public static List<RecipeIngredientLine> Ingredients(string? text, double factor = 1.0)
    {
        var lines = (text ?? string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        // A single line is an old comma-separated list (same rule as RecipeSubtitleConverter).
        if (lines.Count == 1) lines = lines[0].Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

        var result = new List<RecipeIngredientLine>();
        foreach (var raw in lines)
        {
            var line = raw.Trim().TrimStart('-', '•', '*').Trim();
            if (line.Length == 0) continue;
            // « Pour 4 personnes » / « Pour 3 repas » is the portions, not an ingredient (the page shows them itself).
            if (ServingsPattern().IsMatch(line)) continue;
            if (line.EndsWith(':')) { result.Add(new RecipeIngredientLine(string.Empty, line.TrimEnd(':').Trim(), true)); continue; }
            var m = AmountPattern().Match(line);
            var name = m.Success ? OfPattern().Replace(line[(m.Index + m.Length)..].Trim(), string.Empty, 1) : string.Empty;
            if (!m.Success || name.Length == 0) { result.Add(new RecipeIngredientLine(string.Empty, line, false)); continue; }
            string? range = null;
            if (m.Groups[2].Value.Trim().Length > 0)
            {
                var r = m.Groups[2].Value;
                var n = NumberPattern().Match(r);
                range = (n.Success ? r[..n.Index] + Scale(n.Value, factor) + r[(n.Index + n.Length)..] : r).TrimEnd(); // spacing as typed: « 5 à 6 », « 2-3 »
            }
            var unit = m.Groups[3].Value.Trim().Length > 0 ? m.Groups[3].Value : null;
            var amount = Scale(m.Groups[1].Value, factor) + range + (unit is null ? string.Empty : " " + unit);
            result.Add(new RecipeIngredientLine(amount, name, false));
        }
        return result;
    }

    // One written amount times the factor, rounded as a cook would (the phone's RecipeText.scale): from 50 to the
    // nearest 5, from 10 to the unit, below to the half (never under ½); a decimal comma.
    internal static string Scale(string written, double factor)
    {
        if (factor == 1.0) return written;
        double v;
        switch (written.Trim())
        {
            case "½": v = 0.5; break;
            case "¼": v = 0.25; break;
            case "¾": v = 0.75; break;
            default:
                var parts = written.Replace(',', '.').Split('/');
                var numbers = new List<double>();
                foreach (var p in parts)
                {
                    if (!double.TryParse(p.Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d)) return written;
                    numbers.Add(d);
                }
                v = numbers.Count == 2 && numbers[1] != 0 ? numbers[0] / numbers[1] : numbers[0];
                break;
        }
        v *= factor;
        double rounded = v >= 50 ? Math.Round(v / 5, MidpointRounding.AwayFromZero) * 5
            : v >= 10 ? Math.Round(v, MidpointRounding.AwayFromZero)
            : Math.Max(Math.Round(v * 2, MidpointRounding.AwayFromZero) / 2.0, 0.5);
        return Math.Abs(rounded - Math.Round(rounded)) < 0.005
            ? ((long)Math.Round(rounded)).ToString(System.Globalization.CultureInfo.InvariantCulture)
            : rounded.ToString(System.Globalization.CultureInfo.InvariantCulture).Replace('.', ',');
    }

    public static List<RecipeStepLine> Steps(string? text)
    {
        var steps = (text ?? string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => StepPrefixPattern().Replace(line, string.Empty))
            .Where(line => line.Length > 0)
            .ToList();
        return steps.Select((step, i) => new RecipeStepLine(i + 1, step)).ToList();
    }
}
