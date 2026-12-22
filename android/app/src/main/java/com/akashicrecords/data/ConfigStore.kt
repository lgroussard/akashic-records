package com.akashicrecords.data

import android.content.Context
import android.content.SharedPreferences
import com.akashicrecords.games.learn.LearnPicker

// Device-local settings, 1:1 keys with the desktop config.json (§ Configuration).
// Secrets (TMDB/Pinterest) stay on-device — the hub never carries them (D1).
class ConfigStore(context: Context) {
    // In a profile slot: the slot's own settings, kept in it (slot.SlotPrefs).
    private val prefs: SharedPreferences =
        if (com.akashicrecords.slot.ProfileSlot.active) com.akashicrecords.slot.SlotPrefs.get(context)
        else context.applicationContext.getSharedPreferences("akashic_config", Context.MODE_PRIVATE)

    fun load(): AppConfig = AppConfig(
        lastActiveSection = prefs.getString(ConfigKeys.LAST_ACTIVE_SECTION, null),
        journauxActiveTab = prefs.getString(ConfigKeys.JOURNAUX_ACTIVE_TAB, null),
        journauxActiveItem = prefs.getString(ConfigKeys.JOURNAUX_ACTIVE_ITEM, null),
        organisationActiveTab = prefs.getString(ConfigKeys.ORG_ACTIVE_TAB, null),
        organisationActiveProjectId = prefs.getIntOr(null, ConfigKeys.ORG_ACTIVE_PROJECT_ID),
        organisationActiveTransitionId = prefs.getIntOr(null, ConfigKeys.ORG_ACTIVE_TRANSITION_ID),
        archivesActiveTab = prefs.getString(ConfigKeys.ARCHIVES_ACTIVE_TAB, null),
        archivesAlbumFilterId = prefs.getIntOr(null, ConfigKeys.ARCHIVES_ALBUM_FILTER_ID),
        archivesFavoritesOnly = prefs.getBoolean(ConfigKeys.ARCHIVES_FAVORITES_ONLY, false),
        archivesActivePhotoId = prefs.getIntOr(null, ConfigKeys.ARCHIVES_ACTIVE_PHOTO_ID),
        collectionsActiveCategory = prefs.getString(ConfigKeys.COLLECTIONS_ACTIVE_CATEGORY, null),
        collectionsActiveFilmId = prefs.getIntOr(null, ConfigKeys.COLLECTIONS_ACTIVE_FILM_ID),
        budgetActiveTab = prefs.getString(ConfigKeys.BUDGET_ACTIVE_TAB, null),
        budgetActivePeriod = prefs.getString(ConfigKeys.BUDGET_ACTIVE_PERIOD, null),
        tmdbApiKey = prefs.getString(ConfigKeys.TMDB_API_KEY, null),
        pinterestToken = prefs.getString(ConfigKeys.PINTEREST_TOKEN, null),
        showFilmOfTheDay = prefs.getBoolean(ConfigKeys.SHOW_FILM_OF_THE_DAY, true),
        showDesktopReminders = prefs.getBoolean(ConfigKeys.SHOW_DESKTOP_REMINDERS, true),
        filmOfTheDayArtworkId = prefs.getIntOr(null, ConfigKeys.FILM_OF_THE_DAY_ARTWORK_ID),
        filmOfTheDayFilmId = prefs.getIntOr(null, ConfigKeys.FILM_OF_THE_DAY_FILM_ID),
        filmOfTheDayAnimationId = prefs.getIntOr(null, ConfigKeys.FILM_OF_THE_DAY_ANIMATION_ID),
        filmOfTheDayDate = prefs.getString(ConfigKeys.FILM_OF_THE_DAY_DATE, null),
        downloaderToolPath = prefs.getString(ConfigKeys.DOWNLOADER_TOOL_PATH, null),
        downloaderArguments = prefs.getString(ConfigKeys.DOWNLOADER_ARGUMENTS, null),
        downloaderAutoMode = prefs.getBoolean(ConfigKeys.DOWNLOADER_AUTO_MODE, false),
    )

    fun saveSection(section: String?) = putString(ConfigKeys.LAST_ACTIVE_SECTION, section)
    // Phone only: the mini-player shrunk to its bubble (⌄), kept across launches.
    fun miniPlayerCollapsed() = prefs.getBoolean("mini_player_collapsed", false)
    fun saveMiniPlayerCollapsed(v: Boolean) = prefs.edit().putBoolean("mini_player_collapsed", v).apply()
    // Where the bubble was dragged, in px from its starting spot.

    fun saveJournauxTab(tab: String?) = putString(ConfigKeys.JOURNAUX_ACTIVE_TAB, tab)
    // "Art" (split out of Journaux): its own last tab.
    fun artTab(): String? = prefs.getString("art_active_tab", null)
    fun saveArtTab(tab: String?) = putString("art_active_tab", tab)

    // Phone only: the sections shown in the bottom bar (in this order, 4 at most); the others go in "Plus".
    // Null = the default bar.
    fun barSections(): List<String>? = prefs.getString("bar_sections", null)?.split(',')?.filter { it.isNotBlank() }
    fun saveBarSections(sections: List<String>?) = prefs.edit().apply { if (sections == null) remove("bar_sections") else putString("bar_sections", sections.joinToString(",")) }.apply()
    fun saveJournauxItem(item: String?) = putString(ConfigKeys.JOURNAUX_ACTIVE_ITEM, item)
    fun saveOrganisationTab(tab: String?) = putString(ConfigKeys.ORG_ACTIVE_TAB, tab)
    fun saveArchivesTab(tab: String?) = putString(ConfigKeys.ARCHIVES_ACTIVE_TAB, tab)
    fun saveCollectionsCategory(c: String?) = putString(ConfigKeys.COLLECTIONS_ACTIVE_CATEGORY, c)

    // Modules switched off on THIS phone (see Modules.catalog). Same key as the desktop config, but never synced.
    // A profile slot always goes without Musique (downloads and the shared Music folder are outside it).
    fun disabledModules(): Set<String> = (prefs.getStringSet(DISABLED_MODULES, null)?.toSet() ?: emptySet())
        .let { if (com.akashicrecords.slot.ProfileSlot.active) it + Modules.SLOT_OFF else it }
    fun setModuleEnabled(key: String, enabled: Boolean): Set<String> {
        val next = disabledModules().let { if (enabled) it - key else it + key }
        prefs.edit().putStringSet(DISABLED_MODULES, next).apply()
        return next
    }

    // Learning-game preferences stay on this phone; the widget reads the same values as the full game screens.
    fun learnNewPerDay(game: String): Int =
        prefs.getInt("LearnNewPerDay.$game", LearnPicker.NEW_PER_DAY).coerceIn(0, LearnPicker.MAX_NEW_PER_DAY)
    fun saveLearnNewPerDay(game: String, value: Int) =
        prefs.edit().putInt("LearnNewPerDay.$game", value.coerceIn(0, LearnPicker.MAX_NEW_PER_DAY)).apply()
    fun learnRepeatCorrect(game: String): Boolean = prefs.getBoolean("LearnRepeatCorrect.$game", false)
    fun saveLearnRepeatCorrect(game: String, value: Boolean) =
        prefs.edit().putBoolean("LearnRepeatCorrect.$game", value).apply()

    // Lecture (phone only): the book left open (reopened on return, like the other sections) and the reader look.
    fun lectureOpenBook(): Int? = if (prefs.contains(LECTURE_OPEN_BOOK)) prefs.getInt(LECTURE_OPEN_BOOK, 0) else null
    fun saveLectureOpenBook(id: Int?) = prefs.edit().apply { if (id == null) remove(LECTURE_OPEN_BOOK) else putInt(LECTURE_OPEN_BOOK, id) }.apply()
    fun readerLook(): Triple<Int, String, String> = Triple(
        prefs.getInt(READER_FONT_SCALE, 100), prefs.getString(READER_FONT, null) ?: "serif", prefs.getString(READER_THEME, null) ?: "dark",
    )
    // Books whose « Livre terminé : quel tier ? » was answered or put off (reading/FinishedTier.kt): asked once.
    fun tierAskedBooks(): Set<String> = prefs.getStringSet("reading_tier_asked", null) ?: emptySet()
    fun markTierAsked(bookId: Int) = prefs.edit().putStringSet("reading_tier_asked", tierAskedBooks() + bookId.toString()).apply()
    fun saveReaderLook(scale: Int, font: String, theme: String) =
        prefs.edit().putInt(READER_FONT_SCALE, scale).putString(READER_FONT, font).putString(READER_THEME, theme).apply()

    // Lecture → "Trouver des livres": the user's own OPDS catalogues (name + address, in order) and the sources
    // switched off in the search. Stored as JSON.
    fun lectureCatalogs(): List<Pair<String, String>> = runCatching {
        val a = org.json.JSONArray(prefs.getString(LECTURE_CATALOGS, null) ?: "[]")
        (0 until a.length()).map { a.getJSONObject(it).let { o -> o.getString("name") to o.getString("url") } }
    }.getOrDefault(emptyList())
    fun saveLectureCatalogs(list: List<Pair<String, String>>) = putString(
        LECTURE_CATALOGS,
        org.json.JSONArray(list.map { (n, u) -> org.json.JSONObject().put("name", n).put("url", u) }).toString(),
    )
    fun lectureSourcesOff(): Set<String> = prefs.getStringSet(LECTURE_SOURCES_OFF, null)?.toSet() ?: emptySet()
    fun saveLectureSourcesOff(off: Set<String>) = prefs.edit().putStringSet(LECTURE_SOURCES_OFF, off).apply()

    // Mobile-only: folder (relative to the shared storage root) scanned as the music library.
    // Mirrors the desktop <exe>/music/ folder: top-level subfolders are albums.
    fun musicFolder(): String = prefs.getString(MUSIC_FOLDER, null) ?: DEFAULT_MUSIC_FOLDER
    fun saveMusicFolder(folder: String) = putString(MUSIC_FOLDER, folder.trim().trim('/'))

    // Mobile-only: when the playback service may chain suggestions after the queue (SuggestionChain).
    // Each one is a whole track downloaded, hence the "unmetered network only" choice.
    fun suggestionChain(): String = prefs.getString(SUGGESTION_CHAIN, null) ?: CHAIN_ALWAYS
    fun saveSuggestionChain(mode: String) = putString(SUGGESTION_CHAIN, mode)

    // Last.fm API key (free): similar songs for the suggestions and the chain (music/LastFm). Empty = iTunes + MusicBrainz.
    // Same setting name as the desktop's (AppConfig.LastFmApiKey), entered on each device.
    fun lastFmKey(): String = prefs.getString(LAST_FM_KEY, null).orEmpty()
    fun saveLastFmKey(key: String) = putString(LAST_FM_KEY, key.trim())

    // Phone only: « Autres idées » of « Cette semaine » (recipes), with the Monday it was pressed in; another week
    // starts again from the shared pick (journaux.WeekShift).
    fun weekDishesShift(): Pair<String?, Int> = prefs.getString(WEEK_DISHES_MONDAY, null) to prefs.getInt(WEEK_DISHES_SHIFT, 0)
    fun saveWeekDishesShift(monday: String, shift: Int) = prefs.edit().putString(WEEK_DISHES_MONDAY, monday).putInt(WEEK_DISHES_SHIFT, shift).apply()

    companion object {
        const val MUSIC_FOLDER = "MobileMusicFolder"
        const val SUGGESTION_CHAIN = "MobileSuggestionChain"
        const val LAST_FM_KEY = "LastFmApiKey"
        const val CHAIN_ALWAYS = "Always"
        const val CHAIN_WIFI = "Wifi"
        const val CHAIN_NEVER = "Never"
        const val DISABLED_MODULES = "DisabledModules"
        const val LECTURE_OPEN_BOOK = "LectureOpenBook"
        const val READER_FONT_SCALE = "ReaderFontScale"
        const val READER_FONT = "ReaderFont"
        const val READER_THEME = "ReaderTheme"
        const val LECTURE_CATALOGS = "LectureCatalogs"
        const val LECTURE_SOURCES_OFF = "LectureSourcesOff"
        const val DEFAULT_MUSIC_FOLDER = "Music/Akashic"
        const val WIDGET_STYLE = "WidgetStyle"
        const val WIDGET_STYLE_OBJECTS = "Objects"
        const val WIDGET_STYLE_CLASSIC = "Classic"
        const val WEEK_DISHES_MONDAY = "WeekDishesMonday"
        const val WEEK_DISHES_SHIFT = "WeekDishesShift"

        /** The « Autres idées » of the phone's own data (not a profile slot's): what the « Plat de la semaine » widget follows. */
        fun weekDishesShiftDefault(context: Context): Pair<String?, Int> =
            devicePrefs(context).let { it.getString(WEEK_DISHES_MONDAY, null) to it.getInt(WEEK_DISHES_SHIFT, 0) }

        // Phone only: the look of every home-screen widget, « Objets » (default) or « Classique ». Never synced, and
        // kept in the phone's own settings even from a profile slot: the widgets belong to the phone.
        private fun devicePrefs(context: Context) = context.applicationContext.getSharedPreferences("akashic_config", Context.MODE_PRIVATE)
        fun widgetStyle(context: Context): String = devicePrefs(context).getString(WIDGET_STYLE, null) ?: WIDGET_STYLE_OBJECTS
        fun saveWidgetStyle(context: Context, style: String) = devicePrefs(context).edit().putString(WIDGET_STYLE, style).apply()

        // Phone only: « Style de l'app », « Nouveau » (default: the redesigned sections) or « Classique » (the
        // screens as they were). Never synced; in the phone's own settings, as the widget style. Read through
        // style.AppStyle, which keeps it as observable state.
        const val APP_STYLE = "AppStyle"
        const val APP_STYLE_NEW = "New"
        const val APP_STYLE_CLASSIC = "Classic"
        fun appStyle(context: Context): String = devicePrefs(context).getString(APP_STYLE, null) ?: APP_STYLE_NEW
        fun saveAppStyle(context: Context, style: String) = devicePrefs(context).edit().putString(APP_STYLE, style).apply()

        // Phone only: « Thème » of the Nouveau style, « Comme le système » (default), « Clair » or « Sombre ». Never
        // synced; in the phone's own settings, as the app style. Read through style.AppTheme (observable state).
        const val APP_THEME = "AppTheme"
        const val APP_THEME_SYSTEM = "System"
        const val APP_THEME_LIGHT = "Light"
        const val APP_THEME_DARK = "Dark"
        fun appTheme(context: Context): String = devicePrefs(context).getString(APP_THEME, null) ?: APP_THEME_SYSTEM
        fun saveAppTheme(context: Context, theme: String) = devicePrefs(context).edit().putString(APP_THEME, theme).apply()

        // Phone only: the calendar (Nouveau) left on « Semaine » (default) or « Mois », reopened as it was left. Never
        // synced; in the phone's own settings, as the app style.
        const val CALENDAR_VIEW = "CalendarView"
        const val CALENDAR_VIEW_WEEK = "Week"
        const val CALENDAR_VIEW_MONTH = "Month"
        fun calendarView(context: Context): String = devicePrefs(context).getString(CALENDAR_VIEW, null) ?: CALENDAR_VIEW_WEEK
        fun saveCalendarView(context: Context, view: String) = devicePrefs(context).edit().putString(CALENDAR_VIEW, view).apply()
    }

    private fun putString(key: String, value: String?) {
        prefs.edit().apply {
            if (value == null) remove(key) else putString(key, value)
        }.apply()
    }

    private fun SharedPreferences.getIntOr(default: Int?, key: String): Int? =
        if (contains(key)) getInt(key, 0) else default
}
