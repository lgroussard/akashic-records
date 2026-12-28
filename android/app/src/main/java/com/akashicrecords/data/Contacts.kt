package com.akashicrecords.data

import androidx.room.Dao
import androidx.room.Entity
import androidx.room.Insert
import androidx.room.PrimaryKey
import androidx.room.Query
import androidx.room.Update
import com.akashicrecords.search.SearchCore

// ---- « Carnet » (Calendrier): the address book ----
// Same table on the PC (SchemaInitializer, ContactRepository), synced; a deleted card goes to the Akashic bin.
@Entity(tableName = "Contact")
data class Contact(
    @PrimaryKey(autoGenerate = true) val Id: Int = 0,
    val Name: String,
    /** As written on an envelope, on several lines if need be. */
    val Address: String = "",
    val Phone: String = "",
    val Email: String = "",
    /** Door code, floor… */
    val Notes: String = "",
    /** The sync key: two friends can share a first name. */
    val CreatedAt: String,
    val DeletedAt: String? = null,
) {
    /** What the search field keeps: every word typed is somewhere in the card (case and accents aside). Same rule on the PC. */
    fun matches(query: String): Boolean {
        val text = SearchCore.fold(listOf(Name, Address, Phone, Email, Notes).joinToString("\n"))
        val digits = Phone.filter { it.isDigit() }
        return SearchCore.fold(query).split(Regex("\\s+")).filter { it.isNotEmpty() }
            .all { word -> word in text || (word.all { it.isDigit() } && word in digits) }
    }
}

@Dao
interface ContactDao {
    @Insert
    suspend fun add(e: Contact): Long

    @Update
    suspend fun update(e: Contact)

    @Query("SELECT * FROM Contact WHERE DeletedAt IS NULL")
    suspend fun getAll(): List<Contact>

    @Query("SELECT * FROM Contact WHERE Id = :id AND DeletedAt IS NULL")
    suspend fun getById(id: Int): Contact?
}
