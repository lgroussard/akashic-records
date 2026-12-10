package com.akashicrecords.journaux

import com.akashicrecords.data.Inspiration
import com.akashicrecords.data.Poem
import com.akashicrecords.data.Recipe
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test

// A page writes only what it changed onto the row as it is now (J1, J4): what a sync brought in stays, DeletedAt is
// never written.
class RowEditsTest {
    private fun poem() = Poem(
        Id = 7, RecueilId = 1, Title = "Loire", Text = "l'eau", Tags = "fleuve", ImagePath = null, CreatedAt = "2026-01-01T00:00:00",
        TextAlignment = "Left", Margin = 0.0, FontSize = 19.0, FontFamily = "Georgia", Bold = false, Italic = true,
        RichContent = "", EditorWidth = 900.0,
    )

    private fun recipe() = Recipe(
        Id = 3, Title = "Taboulé", Category = "Liban", Ingredients = "persil", Instructions = "hacher", Notes = "",
        Tags = "", CoverImagePath = "media\\recipes\\a.jpg", CreatedAt = "2026-01-01T00:00:00", Servings = 4,
    )

    @Test
    fun theFieldTypedHereGoesOntoWhatTheSyncBroughtIn() {
        val base = poem()
        val edited = base.copy(Text = "l'eau qui passe", RichContent = "<x/>")
        val current = base.copy(Title = "La Loire", Tags = "fleuve, hiver") // changed on the PC meanwhile
        val merged = mergeEdits(current, base, edited, POEM_FIELDS)
        assertEquals("La Loire", merged.Title)
        assertEquals("fleuve, hiver", merged.Tags)
        assertEquals("l'eau qui passe", merged.Text)
        assertEquals("<x/>", merged.RichContent)
    }

    @Test
    fun nothingChangedHereLeavesTheRowAsItIs() {
        val base = poem()
        val current = base.copy(Title = "La Loire", MobileFontSize = 22.0)
        assertEquals(current, mergeEdits(current, base, base, POEM_FIELDS))
    }

    @Test
    fun deletedAtIsNeverWritten() {
        val base = poem()
        val current = base.copy(DeletedAt = "2026-12-10T10:00:00")
        val merged = mergeEdits(current, base, base.copy(Title = "Autre"), POEM_FIELDS)
        assertEquals("2026-12-10T10:00:00", merged.DeletedAt)
        val back = mergeEdits(base, base.copy(DeletedAt = "x"), base, POEM_FIELDS)
        assertNull(back.DeletedAt)
    }

    @Test
    fun aRecipeKeepsThePcIngredientsWhenThePhoneTypedTheNotes() {
        val base = recipe()
        val current = base.copy(Ingredients = "persil\nboulgour", Servings = 6)
        val merged = mergeEdits(current, base, base.copy(Notes = "plus de citron"), RECIPE_FIELDS)
        assertEquals(current.copy(Notes = "plus de citron"), merged)
    }

    @Test
    fun aNewCoverIsTheOnlyFieldWritten() {
        val base = recipe()
        val current = base.copy(Title = "Taboulé libanais")
        val merged = mergeEdits(current, base, base.copy(CoverImagePath = "media\\recipes\\b.jpg"), RECIPE_FIELDS)
        assertEquals(current.copy(CoverImagePath = "media\\recipes\\b.jpg"), merged)
    }

    @Test
    fun anInspirationKeepsItsOtherFields() {
        val base = Inspiration(Id = 2, Kind = "Quote", Title = "", Body = "Le temps", Author = null, Tags = "", CreatedAt = "a", UpdatedAt = "a")
        val current = base.copy(Author = "Proust")
        val merged = mergeEdits(current, base, base.copy(Tags = "livre"), INSPIRATION_FIELDS)
        assertEquals(current.copy(Tags = "livre"), merged)
    }
}
