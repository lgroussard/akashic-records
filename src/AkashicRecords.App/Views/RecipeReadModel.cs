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
    // A leading quantity: a number (or ½ ¼ ¾) and an optional unit (« 400 g », « 4 c. à s. », « 1 pincée »).
    [GeneratedRegex(@"^((?:\d+(?:[.,/]\d+)?|½|¼|¾)(?:\s*(?:kg|g|mg|ml|cl|dl|l|c\.\s?à\s?s\.?|c\.\s?à\s?c\.?|cs|cc|pincées?|gousses?|bottes?|tranches?|verres?|tasses?|sachets?|boîtes?)(?![\p{L}]))?)\s+(.+)$",
        RegexOptions.IgnoreCase)]
    private static partial Regex QuantityPattern();

    [GeneratedRegex(@"^pour\s+\d+", RegexOptions.IgnoreCase)]
    private static partial Regex ServingsPattern();

    // « 1. », « 2) », « - », « • » typed in front of a step: the page numbers the steps itself.
    [GeneratedRegex(@"^(?:\d+\s*[.)]|[-•*])\s*")]
    private static partial Regex StepPrefixPattern();

    public static List<RecipeIngredientLine> Ingredients(string? text)
    {
        var lines = (text ?? string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        // A single line is an old comma-separated list (same rule as RecipeSubtitleConverter).
        if (lines.Count == 1) lines = lines[0].Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

        var result = new List<RecipeIngredientLine>();
        foreach (var raw in lines)
        {
            var line = raw.TrimStart('-', '•', '*', ' ');
            if (line.Length == 0) continue;
            // « Pour 4 personnes » / « Pour 3 repas » is the portions, not an ingredient (the page shows them itself).
            if (ServingsPattern().IsMatch(line)) continue;
            if (line.EndsWith(':')) { result.Add(new RecipeIngredientLine(string.Empty, line.TrimEnd(':').Trim(), true)); continue; }
            var match = QuantityPattern().Match(line);
            result.Add(match.Success
                ? new RecipeIngredientLine(match.Groups[1].Value, match.Groups[2].Value, false)
                : new RecipeIngredientLine(string.Empty, line, false));
        }
        return result;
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
