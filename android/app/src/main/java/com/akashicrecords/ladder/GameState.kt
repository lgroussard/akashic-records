package com.akashicrecords.ladder

import com.akashicrecords.data.LadderGame
import com.akashicrecords.data.LadderShot
import org.json.JSONException
import org.json.JSONObject

/**
 * What the games beside the 15 floors have in common (the desktop's GameState.cs): LadderGame.State as JSON that starts with
 * {"kind":"name", then "coins" (what this game brought to the common purse, negative: spent there), "won" (the stages 1..15
 * whose picture was won), "found" (the ImagePath of pictures of other games never won there, bought in this one) and "gone" (the ImagePath of pictures it took out of the collection: sold, stolen). The purse and
 * the collection are always counted from every game, never stored apart.
 */
object GameState {
    const val START = "{\"kind\":\""

    /** « conquest »…, or "" for the 15 floors and older games. */
    fun kind(json: String?): String = if (json == null || !json.startsWith(START)) "" else json.substring(START.length).substringBefore('"', "")

    fun coins(json: String?): Int = read(json, 0) { it.optInt("coins") }

    fun won(json: String?): List<Int> = read(json, emptyList()) { r -> r.optJSONArray("won")?.let { a -> (0 until a.length()).map { a.getInt(it) } } ?: emptyList() }

    fun gone(json: String?): List<String> = read(json, emptyList()) { r -> r.optJSONArray("gone")?.let { a -> (0 until a.length()).map { a.getString(it) } } ?: emptyList() }

    fun found(json: String?): List<String> = read(json, emptyList()) { r -> r.optJSONArray("found")?.let { a -> (0 until a.length()).map { a.getString(it) } } ?: emptyList() }

    private fun <T> read(json: String?, none: T, read: (JSONObject) -> T): T {
        if (kind(json).isEmpty()) return none
        return try { read(JSONObject(json!!)) } catch (e: JSONException) { none }
    }
}

/** A picture of the common collection: the game it was won in, and its rank (D, C, B, A, S). */
class CollectedPicture(val game: LadderGame, val shot: LadderShot, val rank: String)
