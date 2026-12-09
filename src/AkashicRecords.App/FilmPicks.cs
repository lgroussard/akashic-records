using AkashicRecords.Domain;
using AkashicRecords.Infrastructure.Configuration;
using AkashicRecords.Infrastructure.Persistence;

namespace AkashicRecords.App;

/// <summary>
/// The day's film picks, one rule for the Film du jour widget and Collections' « Ce soir »: TonightPick with ONE shift
/// per PC and day (« Autre chose » in the app and ↻ on the widget both move it), shown Film first, then Animation.
/// <see cref="Changed"/> fires when « À voir » or the shift changed, so the widget and the open screen follow at once.
/// </summary>
internal static class FilmPicks
{
    public static event Action? Changed;

    public static void NotifyChanged() => Changed?.Invoke();

    private static string Today => DateTime.Today.ToString("yyyy-MM-dd");

    public static int Shift(AppConfig config) => TonightPick.ShiftFor(config.FilmPickShiftDay, config.FilmPickShift, Today);

    /// <summary>« Autre chose » / ↻: the next picks for today, on this PC.</summary>
    public static void Next(AppConfig config)
    {
        config.FilmPickShift = Shift(config) + 1;
        config.FilmPickShiftDay = Today;
        NotifyChanged();
    }

    public static WatchlistItem? Pick(WatchlistItemRepository repository, WatchlistCategory category, AppConfig config) =>
        TonightPick.Pick(repository.GetByCategory(category), DateOnly.FromDateTime(DateTime.Today), Shift(config));

    /// <summary>The « À voir » tab's own « Ce soir »: any kind (films, series, animes). The widget stays films-only (Pick).</summary>
    public static WatchlistItem? PickAny(WatchlistItemRepository repository, AppConfig config) =>
        TonightPick.Pick(repository.GetAll(), DateOnly.FromDateTime(DateTime.Today), Shift(config));
}
