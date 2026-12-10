package com.akashicrecords.sync

import android.content.Context
import android.content.SharedPreferences
import org.json.JSONArray
import org.json.JSONObject
import java.security.MessageDigest

/**
 * This phone's settings kept on the hub, so a reinstalled phone takes them back with « Reprendre les réglages de… »
 * (GUIDE-REPRISE risk 10; the PC's twin is App/Sync/SettingsBackup.cs). Per device: never merged into another device's
 * settings, never sent from a profile slot (its settings live in the slot). Keys included (the user's choice,
 * 2026-12-09). Left out: where the user was in each section, the open book, and day-to-day state.
 */
object SettingsBackup {
    const val KIND = "phone"

    /** The preference files that hold settings, and which of their keys go. */
    private val FILES: Map<String, (String) -> Boolean> = mapOf(
        "akashic_config" to { key -> key !in SKIPPED && SKIPPED_PREFIXES.none { key.startsWith(it) } },
        "akashic_reminders" to { key -> key.startsWith("lead_") }, // the rest is what already rang
        "akashic_upscale" to { _ -> true },
    )

    /** Whether [key] of the preference file [file] is kept on the hub (and taken back). */
    fun keeps(file: String, key: String): Boolean = FILES[file]?.invoke(key) ?: false

    // Per-book reading state is keyed by the book's local id, which a reinstalled phone gives to other books: taken
    // back, bookmarks and « quel tier ? » answers would land on the wrong books.
    private val SKIPPED_PREFIXES = listOf("reading_bookmarks_", "reading_tier_asked")

    private val SKIPPED = setOf(
        "LastActiveSection", "JournauxActiveTab", "JournauxActiveItem", "OrganisationActiveTab", "OrganisationActiveProjectId",
        "OrganisationActiveTransitionId", "ArchivesActiveTab", "ArchivesAlbumFilterId", "ArchivesFavoritesOnly",
        "ArchivesActivePhotoId", "CollectionsActiveCategory", "CollectionsActiveFilmId", "BudgetActiveTab", "BudgetActivePeriod",
        "FilmOfTheDayArtworkId", "FilmOfTheDayFilmId", "FilmOfTheDayAnimationId", "FilmOfTheDayDate",
        "art_active_tab", "mini_player_collapsed", "LectureOpenBook",
    )

    /** What is sent: { "<file>": { "<key>": { "t": type, "v": value } } }, keys sorted (a stable fingerprint). */
    fun collect(context: Context): JSONObject {
        val app = context.applicationContext
        val out = JSONObject()
        for ((file, keep) in FILES) {
            val values = JSONObject()
            app.getSharedPreferences(file, Context.MODE_PRIVATE).all.toSortedMap().forEach { (key, value) ->
                if (keep(key)) encode(value)?.let { values.put(key, it) }
            }
            out.put(file, values)
        }
        return out
    }

    fun fingerprint(settings: JSONObject): String =
        MessageDigest.getInstance("SHA-256").digest(settings.toString().toByteArray()).joinToString("") { "%02x".format(it) }.take(16)

    private fun encode(value: Any?): JSONObject? = when (value) {
        is String -> JSONObject().put("t", "s").put("v", value)
        is Boolean -> JSONObject().put("t", "b").put("v", value)
        is Int -> JSONObject().put("t", "i").put("v", value)
        is Long -> JSONObject().put("t", "l").put("v", value)
        is Float -> JSONObject().put("t", "f").put("v", value.toDouble())
        is Set<*> -> JSONObject().put("t", "set").put("v", JSONArray(value.filterIsInstance<String>().sorted()))
        else -> null
    }

    /**
     * Puts the saved settings over this phone's, file by file: every saved key that this version keeps is written
     * (others untouched), the skipped ones aside so this phone keeps its own place. Written at once (commit): the
     * caller restarts the app right after.
     */
    fun apply(context: Context, saved: JSONObject) {
        val app = context.applicationContext
        for ((file, keep) in FILES) {
            val values = saved.optJSONObject(file) ?: continue
            val edit = app.getSharedPreferences(file, Context.MODE_PRIVATE).edit()
            for (key in values.keys()) {
                if (!keep(key)) continue
                decode(edit, key, values.optJSONObject(key) ?: continue)
            }
            edit.commit()
        }
    }

    private fun decode(edit: SharedPreferences.Editor, key: String, o: JSONObject) {
        when (o.optString("t")) {
            "s" -> edit.putString(key, o.optString("v"))
            "b" -> edit.putBoolean(key, o.optBoolean("v"))
            "i" -> edit.putInt(key, o.optInt("v"))
            "l" -> edit.putLong(key, o.optLong("v"))
            "f" -> edit.putFloat(key, o.optDouble("v").toFloat())
            "set" -> o.optJSONArray("v")?.let { a -> edit.putStringSet(key, (0 until a.length()).map { a.getString(it) }.toSet()) }
        }
    }
}
