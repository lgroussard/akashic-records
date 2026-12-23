using AkashicRecords.Domain;

namespace AkashicRecords.Infrastructure.Persistence;

// Picks the "plats de la semaine" from the recipe journal: two recipes that stay the same from Monday to Sunday, so the
// "what do I cook?" decision is already made. The rule is WeekDishes, shared with the phone: both devices suggest the
// same dishes the same week, favouring what has not been cooked lately. « Autres idées » moves on to the next pair on
// this device only (shift). Computed on demand, like FilmOfTheDayService.
public sealed class RecipeOfTheWeekService
{
    public const int PicksPerWeek = WeekDishes.Count;

    private readonly RecipeRepository _recipeRepository;
    private readonly CookLogRepository _cookLog;

    public RecipeOfTheWeekService(RecipeRepository recipeRepository, CookLogRepository cookLog)
    {
        _recipeRepository = recipeRepository;
        _cookLog = cookLog;
    }

    // Monday of the week the day falls in.
    public static DateTime WeekStart(DateTime day) =>
        day.Date.AddDays(-(((int)day.DayOfWeek + 6) % 7));

    /// <summary>This week's dishes; <paramref name="shift"/> 0 is the pair the phone shows too.</summary>
    public IReadOnlyList<Recipe> PickForWeek(int shift)
    {
        var monday = DateOnly.FromDateTime(WeekStart(DateTime.Today));
        var cooked = _cookLog.ByRecipe();
        DateOnly? Last(Recipe r) => cooked.TryGetValue(r.Id, out var dates)
            ? dates.Select(DateOnly.FromDateTime).Where(d => d < monday).Cast<DateOnly?>().FirstOrDefault()
            : null;
        return WeekDishes.Pick(RecipeVersions.OnePerDish(_recipeRepository.GetAll()), r => r.Title, r => r.Ingredients, r => r.Category, Last, monday, shift);
    }
}
