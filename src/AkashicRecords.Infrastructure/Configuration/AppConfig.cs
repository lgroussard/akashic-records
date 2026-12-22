namespace AkashicRecords.Infrastructure.Configuration;

public sealed class AppConfig
{
    public string? LastActiveSection { get; set; }

    // Modules (sections or "Section.SubTab") switched off on THIS device — see Modules.Catalog. Never synced:
    // the phone keeps its own list.
    public List<string> DisabledModules { get; set; } = new();

    // « Style de l'app » on THIS computer (never synced): "Nouveau" (the redesigned Recettes and Journal personnel,
    // the default) or "Classique" (the screens as they were). Only those two sections differ for now.
    public string AppStyle { get; set; } = "Nouveau";

    public const string ClassicAppStyle = "Classique";

    // « Style des widgets » on THIS computer (never synced): "Nouveau" (each desktop widget and toast in its section's
    // colours, light or dark after « Thème », the default) or "Classique" (the dark cards as they were). Independent of
    // « Style de l'app », like the phone's setting.
    public string WidgetStyle { get; set; } = "Nouveau";

    // « Thème » of the Nouveau style on THIS computer (never synced): "Système" (follows Windows' light/dark setting for
    // apps, the default), "Clair" or "Sombre". Classique is not concerned.
    public string AppTheme { get; set; } = SystemAppTheme;

    public const string SystemAppTheme = "Système";
    public const string LightAppTheme = "Clair";
    public const string DarkAppTheme = "Sombre";

    // Last sub-tab visited in either Journaux section. Kept for older settings files and deep links.
    public string? JournauxActiveTab { get; set; }

    // Journaux was split in two sections (2026-11): "Quotidien" (Personal, Recipes) and "Art" (Poetry, Artistic,
    // References). Each remembers its own last tab.
    public string? QuotidienActiveTab { get; set; }
    public string? ArtActiveTab { get; set; }

    // The specific journaux item the user last viewed, so reopening Journaux returns them
    // to the exact page (not just the tab). Serialized as "<tab>:<kind>:<id>" where id is
    // optional (personal diary uses a date, stored as an ISO string).
    //   kind values: Personal, Recipe, Poem, Project
    public string? JournauxActiveItem { get; set; }

    // Organisation: last sub-tab (Projets/Transitions) + the specific project/transition id.
    public string? OrganisationActiveTab { get; set; }
    public int? OrganisationActiveProjectId { get; set; }
    public int? OrganisationActiveTransitionId { get; set; }

    // Archives: last sub-tab (Photos) + the album/favorites filters + the photo id
    // currently shown in the viewer.
    public string? ArchivesActiveTab { get; set; }
    public int? ArchivesAlbumFilterId { get; set; }
    public bool ArchivesFavoritesOnly { get; set; }
    public int? ArchivesActivePhotoId { get; set; }
    // The viewer's slideshow: seconds per picture (2, 3, 5 or 10); a video plays to its end.
    public int ArchivesSlideshowSeconds { get; set; } = 3;

    // Collections: last category tab + the specific fiche (film) id currently open.
    public string? CollectionsActiveCategory { get; set; }
    public int? CollectionsActiveFilmId { get; set; }

    // Budget: last sub-tab (Overview/Transactions/Plans) and the month period last shown (yyyy-MM).
    public string? BudgetActiveTab { get; set; }
    public string? BudgetActivePeriod { get; set; }
    public int? BudgetActivePlanId { get; set; }

    // Optional TMDB API key (v3, free) for movie/anime/series poster lookup. TMDB has no
    // regional restriction like the Custom Search JSON API, so it's the reliable source for
    // film covers. Leave it null/empty to use the no-key Wikipedia fallback. Video games
    // never needed a key: Steam's public store search replaced RAWG (poor coverage).
    public string? TmdbApiKey { get; set; }

    // Optional Last.fm API key (free): similar songs for the music suggestions and « Enchaîner ». Null = iTunes + MusicBrainz.
    public string? LastFmApiKey { get; set; }

    // Optional Pinterest developer token (v5, free "trial" tier = 1000 req/day) used as the
    // artistic image bank: search results + the account's own boards. Null = Wikipedia fallback.
    public string? PinterestToken { get; set; }

    // Ambient desktop widgets (§45): whether each is currently shown, plus the persisted
    // daily film pick and last-known widget positions.
    public bool ShowFilmOfTheDay { get; set; } = true;
    // « Personnalisation »: the section icons chosen by the user also show in the header bar (docs/look-tweaks/SPEC.md §7.2).
    public bool LookHeaderIcons { get; set; } = true;
    public bool ShowDesktopReminders { get; set; } = true;
    public int? FilmOfTheDayArtworkId { get; set; }
    // FilmOfTheDayFilmId / AnimationId / Date: no longer read or written (the pick is TonightPick's rule, shared with
    // the phone); kept so older settings files and older app versions still load.
    public int? FilmOfTheDayFilmId { get; set; }
    public int? FilmOfTheDayAnimationId { get; set; }
    public DateTime? FilmOfTheDayDate { get; set; }
    // « Autre chose » (Collections) and the widget's ↻: the day's shift of the film pick on this PC, counted only on
    // FilmPickShiftDay (yyyy-MM-dd; TonightPick.ShiftFor).
    public int FilmPickShift { get; set; }
    public string? FilmPickShiftDay { get; set; }
    // « Autre chose » on the À lire / À jouer / À acheter picks: this PC's shift of the day per list (« Lire »…), counted
    // only on WishPickShiftDay, like FilmPickShift.
    public Dictionary<string, int> WishPickShifts { get; set; } = new();
    public string? WishPickShiftDay { get; set; }
    public double? FilmWidgetLeft { get; set; }
    public double? FilmWidgetTop { get; set; }
    public double? RemindersWidgetLeft { get; set; }
    public double? RemindersWidgetTop { get; set; }

    // "Plats de la semaine" widget: the recipes drawn for the week starting RecipeOfTheWeekStart (a Monday).
    public bool ShowRecipeOfTheWeek { get; set; } = true;
    public List<int> RecipeOfTheWeekIds { get; set; } = new();
    public DateTime? RecipeOfTheWeekStart { get; set; }
    // « Autres idées » on this PC this week (WeekDishes shift; 0 = the pair the phone shows too). Reset each Monday.
    public int RecipeWeekShift { get; set; }

    // Music player (PC), as last left: volume, « Aléatoire », the queue (library files) with its song and position.
    public double MusicVolume { get; set; } = 0.5;
    public bool MusicShuffle { get; set; }
    // Library order: false = A → Z, true = most recently added first (albums: their tracks in arrival order).
    public bool MusicSortRecent { get; set; }
    public List<string> MusicQueuePaths { get; set; } = new();
    public int MusicQueueIndex { get; set; } = -1;
    public double MusicQueuePosition { get; set; }
    // With « Aléatoire » on: the same queue in its order before shuffling, so turning it off after a restart still works.
    public List<string> MusicQueueUnshuffledPaths { get; set; } = new();
    public double? RecipeWidgetLeft { get; set; }
    public double? RecipeWidgetTop { get; set; }

    // Floating "add to library" button, shown while a suggestion not in the library plays.
    public bool ShowMusicSaveWidget { get; set; } = true;
    public double? MusicSaveWidgetLeft { get; set; }
    public double? MusicSaveWidgetTop { get; set; }

    // Downloader: path to a user-installed command-line tool (yt-dlp) + its arguments.
    // Empty path means "auto-detect" (tools/ folder next to the exe, then PATH).
    public string? DownloaderToolPath { get; set; }
    public string DownloaderArguments { get; set; } = "-x --audio-format mp3 --embed-thumbnail --add-metadata";
    public bool DownloaderAutoMode { get; set; }

    // Calendrier (§57): notifications paramétrables à la Samsung Calendar. Each kind carries its
    // own lead time in minutes, measured back from a reference moment — 09:00 on the item's day
    // for all-day rows (birthdays, deadlines, all-day events), the event's clock time for timed
    // ones. 0 = notified at the reference moment itself; a negative-effect very large value =
    // effectively "the day before/at N days". A kind the user sets to -1 is never notified.
    public bool CalendarNotificationsEnabled { get; set; } = true;
    public bool CalendarDailyToastEnabled { get; set; } = true;
    // Date of the last shown startup toast, so it appears once per day and not on every relaunch.
    public DateTime? CalendarDailyToastDate { get; set; }
    // Day of the last check of the hub's nightly backup (MainWindow.BackupWatch): its warning card shows once a day.
    public DateTime? ServerBackupCheckDate { get; set; }
    // The monthly disk check (BackupAlert.CheckWarning) whose problem was already shown: once per check, not every day.
    public string? ServerBackupCheckShown { get; set; }
    // The server disk health warning (BackupAlert.HealthWarning) already shown: once per reading, not every day.
    public string? ServerDiskHealthShown { get; set; }
    public int CalendarBirthdayLeadMinutes { get; set; } = 0;
    public int CalendarDeadlineLeadMinutes { get; set; } = 2880; // 2 jours avant une échéance
    public int CalendarLeadMinutesSortie { get; set; } = 120;
    public int CalendarLeadMinutesPlan { get; set; } = 1440;
    public int CalendarLeadMinutesVoyage { get; set; } = 10080; // 1 semaine avant
    public int CalendarLeadMinutesRendezvous { get; set; } = 60;
    public int CalendarLeadMinutesAutre { get; set; } = 1440;
    // Keys ("Source:RefId:date") already notified — kept so a lead-time reminder fires once.
    // Pruned of stale keys on each notification pass.
    public List<string> CalendarNotifiedKeys { get; set; } = new();
}

