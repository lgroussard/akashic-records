using System.Text.RegularExpressions;

namespace AkashicRecords.Domain;

/// <summary>A recipe read from pasted text: what « Coller une recette » puts in the form.</summary>
public sealed record PastedRecipe(string Title, string Ingredients, string Instructions, string Notes);

/// <summary>
/// « Coller une recette » (PC): text copied from a page or a message turned into the recipe's fields. The first line is
/// the title; « Ingrédients », « Préparation » / « Étapes » / « Instructions », « Notes » / « Conseils » headers (with or
/// without « : ») open their part. Without headers, the short lines that start with an amount, a bullet or « Pour 4 »
/// before the first step are the ingredients (bullets dropped), the rest the steps, one per line (the page numbers them
/// itself, see RecipeReadModel.Steps). « Temps de cuisson : 20 min » lines go to the notes.
/// </summary>
public static partial class RecipePaste
{
    private enum Part { None, Ingredients, Steps, Notes }

    [GeneratedRegex(@"^(?:[-•*–·]\s*)")]
    private static partial Regex Bullet();

    // An amount first (« 200 g », « 1/2 », « ½ », « 2-3 ») but not a numbered step (« 1. », « 2) »).
    [GeneratedRegex(@"^(?:\d+(?:[.,]\d+)?(?:\s*/\s*\d+)?|[½¼¾])(?!\s*[.)]\s)")]
    private static partial Regex Amount();

    [GeneratedRegex(@"^pour\s+\d+", RegexOptions.IgnoreCase)]
    private static partial Regex Servings();

    [GeneratedRegex(@"^(?:temps|duree|cuisson|repos|preparation|portions?|difficulte|cout|niveau)\b[^:]*:\s*\S")]
    private static partial Regex Meta();

    public static PastedRecipe Parse(string? text)
    {
        string? title = null;
        var ingredients = new List<string>();
        var steps = new List<string>();
        var notes = new List<string>();
        var part = Part.None;

        foreach (var raw in (text ?? string.Empty).Replace("\r", string.Empty).Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            if (HeaderOf(line) is { } header) { part = header; continue; }
            if (title is null && part == Part.None) { title = Bullet().Replace(line, string.Empty).Trim(); continue; }
            if (Meta().IsMatch(TextFold.Fold(line))) { notes.Add(line); continue; }
            switch (part)
            {
                case Part.Ingredients: ingredients.Add(Bullet().Replace(line, string.Empty)); break;
                case Part.Steps: steps.Add(line); break;
                case Part.Notes: notes.Add(line); break;
                default:
                    if (steps.Count == 0 && LooksLikeIngredient(line)) ingredients.Add(Bullet().Replace(line, string.Empty));
                    else steps.Add(line);
                    break;
            }
        }

        return new PastedRecipe(
            string.IsNullOrWhiteSpace(title) ? "Recette collée" : title,
            string.Join("\n", ingredients),
            string.Join("\n", steps),
            string.Join("\n", notes));
    }

    private static bool LooksLikeIngredient(string line) =>
        line.Length <= 80 && (Bullet().IsMatch(line) || Amount().IsMatch(line) || Servings().IsMatch(line)) && !line.EndsWith('.');

    // A header line: one of the known words, alone (a « : » after it allowed), compared without case or accents.
    private static Part? HeaderOf(string line)
    {
        var word = TextFold.Fold(line.TrimEnd(':', ' ', '\t')).Trim();
        if (word.Length > 30) return null;
        return word switch
        {
            "ingredient" or "ingredients" or "les ingredients" or "liste des ingredients" => Part.Ingredients,
            "preparation" or "la preparation" or "instructions" or "etapes" or "les etapes" or "etapes de preparation"
                or "methode" or "deroule" or "recette" => Part.Steps,
            "notes" or "note" or "conseil" or "conseils" or "astuce" or "astuces" or "remarque" or "remarques" => Part.Notes,
            _ => null,
        };
    }
}
