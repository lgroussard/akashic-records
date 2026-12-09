using AkashicRecords.Domain;

namespace AkashicRecords.Infrastructure.Persistence;

// Picks the "film du jour" from the to-watch list (kept separate from the watched Collections).
// One pick per category (film / animated film), weighted by priority (Need=3 > Want=2 > Should=1).
// The pick is TonightPick's rule (date + synced values only), the same as the phone's « Ce soir », so both
// show the same film on the same evening; [shift] is this device's « Autre chose » / ↻ of the day (TonightPick.ShiftFor).
// No timer (per §45) — computed on demand.
public sealed class FilmOfTheDayService
{
    private readonly WatchlistItemRepository _watchlistRepository;

    public FilmOfTheDayService(WatchlistItemRepository watchlistRepository)
    {
        _watchlistRepository = watchlistRepository;
    }

    public WatchlistItem? PickForDay(WatchlistCategory category, DateTime? day = null, int shift = 0) =>
        TonightPick.Pick(_watchlistRepository.GetByCategory(category), DateOnly.FromDateTime(day ?? DateTime.Today), shift);
}
