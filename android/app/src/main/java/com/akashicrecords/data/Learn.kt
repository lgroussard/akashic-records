package com.akashicrecords.data

import androidx.room.Dao
import androidx.room.Entity
import androidx.room.Index
import androidx.room.Insert
import androidx.room.PrimaryKey
import androidx.room.Query
import androidx.room.Update
import androidx.room.withTransaction

// ---- Jeux d'apprentissage (schema v22). Same two tables in the desktop SchemaInitializer, synced (AkashicCatalog).
//
// LearnWord: a word to learn, with its definition (from Samsung Notes, a book being read, the dictionary...). Goes to
// the « Corbeille Akashic » as « Mot ». Two devices adding the same word are matched by CreatedAt (written once).
@Entity(tableName = "LearnWord")
data class LearnWord(
    @PrimaryKey(autoGenerate = true) val Id: Int = 0,
    val Word: String,
    val Definition: String,
    val Example: String? = null,
    /** Where it came from: « Samsung Notes », « Lecture : <titre> », « Dictionnaire »... */
    val Source: String? = null,
    val CreatedAt: String,
    val UpdatedAt: String,
    val DeletedAt: String? = null,
)

// LearnCard: the spaced-repetition state of one item in one game (one row per Game + ItemKey, matched on both by the
// sync; the latest edit wins). Game: « mots », « cuisine », « observations », « vers ». ItemKey must be the same on
// every device, so never a row id (ids differ per device): a word's or an observation's or a poem's CreatedAt, a
// cooking term's own key. Due = the day it is next asked (yyyy-MM-dd), null = new.
@Entity(tableName = "LearnCard", indices = [Index(value = ["Game", "ItemKey"], unique = true)])
data class LearnCard(
    @PrimaryKey(autoGenerate = true) val Id: Int = 0,
    val Game: String,
    val ItemKey: String,
    val Due: String? = null,
    val IntervalDays: Double = 0.0,
    val Ease: Double = 2.5,
    val Reps: Int = 0,
    val Lapses: Int = 0,
    val LastSeen: String? = null,
    val UpdatedAt: String,
)

@Dao
interface LearnWordDao {
    @Insert
    suspend fun add(w: LearnWord): Long

    @Update
    suspend fun update(w: LearnWord)

    /** The words in use (not in the bin), alphabetical. */
    @Query("SELECT * FROM LearnWord WHERE DeletedAt IS NULL ORDER BY Word COLLATE NOCASE")
    suspend fun getAll(): List<LearnWord>

    @Query("SELECT * FROM LearnWord WHERE Id = :id AND DeletedAt IS NULL")
    suspend fun getById(id: Int): LearnWord?
}

@Dao
interface LearnCardDao {
    @Insert
    suspend fun add(c: LearnCard): Long

    @Update
    suspend fun update(c: LearnCard)

    @Query("SELECT * FROM LearnCard WHERE Game = :game AND ItemKey = :itemKey")
    suspend fun get(game: String, itemKey: String): LearnCard?

    /** The cards of [game] to ask on [today] (yyyy-MM-dd) or before, new ones (no Due) last. */
    @Query("SELECT * FROM LearnCard WHERE Game = :game AND (Due IS NULL OR Due <= :today) ORDER BY Due IS NULL, Due, Id")
    suspend fun due(game: String, today: String): List<LearnCard>

    /** Every card of [game] (the learning games read them all to pick the next item: games/learn/LearnEngine). */
    @Query("SELECT * FROM LearnCard WHERE Game = :game")
    suspend fun forGame(game: String): List<LearnCard>
}

/** Soft delete: the word goes to the « Corbeille Akashic » (restored from there; its cards go with it at the purge). */
suspend fun AkashicDatabase.deleteLearnWord(id: Int) = AkashicBin.put(this, "LearnWord", id)

/** Writes [card] as the state of its Game + ItemKey: updates the row that holds it, or adds one. */
suspend fun AkashicDatabase.upsertLearnCard(card: LearnCard): LearnCard = withTransaction {
    val dao = learnCardDao()
    val existing = dao.get(card.Game, card.ItemKey)
    if (existing != null) card.copy(Id = existing.Id).also { dao.update(it) }
    else card.copy(Id = dao.add(card.copy(Id = 0)).toInt())
}

/**
 * An item's key changed (a poem's « écrit le » rewrites its CreatedAt, its « Vers manquant » key): its card follows,
 * the same row, so the sync sends an edit of that card, not a new one (rows already linked are matched by their sync
 * id, not by Game + ItemKey). Nothing when there is no card under [oldKey], or [newKey] already has one.
 */
suspend fun AkashicDatabase.moveLearnCard(game: String, oldKey: String, newKey: String, now: String) = withTransaction {
    if (oldKey == newKey || oldKey.isBlank() || newKey.isBlank()) return@withTransaction
    val dao = learnCardDao()
    val card = dao.get(game, oldKey) ?: return@withTransaction
    if (dao.get(game, newKey) != null) return@withTransaction
    dao.update(card.copy(ItemKey = newKey, UpdatedAt = now))
}
