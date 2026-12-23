namespace AkashicRecords.Domain;

/// <summary>
/// Several versions of one recipe (« Vegan », « Classique »): each is a recipe of its own — its ingredients, steps, notes,
/// carnet — linked to the first one by Recipe.VersionOfId. The lists show one line per dish; its page switches between them.
/// The phone has the same rules in android/.../journaux/RecipeVersions.kt: change both together.
/// </summary>
public static class RecipeVersions
{
    /// <summary>What the versions of one dish share: the id of the first one (kept even while that one is in the bin).</summary>
    public static int GroupOf(Recipe r) => r.VersionOfId ?? r.Id;

    /// <summary>The versions of this recipe's dish, itself included: the first one, then the others as they were made.</summary>
    public static List<Recipe> Of(IEnumerable<Recipe> all, Recipe recipe) =>
        all.Where(r => GroupOf(r) == GroupOf(recipe)).OrderBy(r => r.VersionOfId is null ? 0 : 1).ThenBy(r => r.CreatedAt).ToList();

    /// <summary>One recipe per dish, in the order given: the open one if it is there, else the first version, else the oldest there.</summary>
    public static List<Recipe> OnePerDish(IReadOnlyList<Recipe> shown, int? openId = null)
    {
        var kept = shown.GroupBy(GroupOf)
            .Select(g => (g.FirstOrDefault(r => r.Id == openId) ?? Of(g, g.First())[0]).Id)
            .ToHashSet();
        return shown.Where(r => kept.Contains(r.Id)).ToList();
    }

    /// <summary>What a version is called on its button; `index` is its place in <see cref="Of"/>.</summary>
    public static string Label(string name, int index) =>
        name.Trim() is { Length: > 0 } given ? given : index == 0 ? "Originale" : $"Version {index + 1}";
}
