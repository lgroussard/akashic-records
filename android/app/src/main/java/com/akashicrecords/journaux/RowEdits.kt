package com.akashicrecords.journaux

import androidx.room.withTransaction
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.data.Inspiration
import com.akashicrecords.data.Poem
import com.akashicrecords.data.Recipe
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext

// A page saves only what it changed, onto the row as it is now in the database (as the PC's field updates, e.g.
// CanvasElementRepository.UpdatePosition): what a sync brought in meanwhile on the other fields stays, and DeletedAt
// is never written, so a row put in the bin on another device is not brought back by a page left open here.

/** One column of a row: how to read it, and how to copy it from one row ([from]) onto another ([to]). */
internal class RowField<T>(val get: (T) -> Any?, val put: (to: T, from: T) -> T)

/** [current] (fresh from the database) with every field that differs between [base] (what the page last saved or
 * loaded) and [edited] (what it shows now) taken from [edited]. The other fields keep [current]'s values. */
internal fun <T> mergeEdits(current: T, base: T, edited: T, fields: List<RowField<T>>): T =
    fields.fold(current) { acc, f -> if (f.get(edited) != f.get(base)) f.put(acc, edited) else acc }

internal val POEM_FIELDS: List<RowField<Poem>> = listOf(
    RowField({ it.RecueilId }) { t, f -> t.copy(RecueilId = f.RecueilId) },
    RowField({ it.Title }) { t, f -> t.copy(Title = f.Title) },
    // The text and its per-letter formatting go together (RichContent holds the same letters).
    RowField({ it.Text to it.RichContent }) { t, f -> t.copy(Text = f.Text, RichContent = f.RichContent) },
    RowField({ it.Tags }) { t, f -> t.copy(Tags = f.Tags) },
    RowField({ it.ImagePath }) { t, f -> t.copy(ImagePath = f.ImagePath) },
    RowField({ it.CreatedAt }) { t, f -> t.copy(CreatedAt = f.CreatedAt) },
    RowField({ it.TextAlignment }) { t, f -> t.copy(TextAlignment = f.TextAlignment) },
    RowField({ it.Margin }) { t, f -> t.copy(Margin = f.Margin) },
    RowField({ it.FontSize }) { t, f -> t.copy(FontSize = f.FontSize) },
    RowField({ it.FontFamily }) { t, f -> t.copy(FontFamily = f.FontFamily) },
    RowField({ it.Bold }) { t, f -> t.copy(Bold = f.Bold) },
    RowField({ it.Italic }) { t, f -> t.copy(Italic = f.Italic) },
    RowField({ it.EditorWidth }) { t, f -> t.copy(EditorWidth = f.EditorWidth) },
    RowField({ it.MobileTextAlignment }) { t, f -> t.copy(MobileTextAlignment = f.MobileTextAlignment) },
    RowField({ it.MobileFontSize }) { t, f -> t.copy(MobileFontSize = f.MobileFontSize) },
    RowField({ it.MobileBold }) { t, f -> t.copy(MobileBold = f.MobileBold) },
    RowField({ it.MobileItalic }) { t, f -> t.copy(MobileItalic = f.MobileItalic) },
    RowField({ it.MobileRichContent }) { t, f -> t.copy(MobileRichContent = f.MobileRichContent) },
)

internal val RECIPE_FIELDS: List<RowField<Recipe>> = listOf(
    RowField({ it.Title }) { t, f -> t.copy(Title = f.Title) },
    RowField({ it.Category }) { t, f -> t.copy(Category = f.Category) },
    RowField({ it.Ingredients }) { t, f -> t.copy(Ingredients = f.Ingredients) },
    RowField({ it.Instructions }) { t, f -> t.copy(Instructions = f.Instructions) },
    RowField({ it.Notes }) { t, f -> t.copy(Notes = f.Notes) },
    RowField({ it.Tags }) { t, f -> t.copy(Tags = f.Tags) },
    RowField({ it.CoverImagePath }) { t, f -> t.copy(CoverImagePath = f.CoverImagePath) },
    RowField({ it.CreatedAt }) { t, f -> t.copy(CreatedAt = f.CreatedAt) },
    RowField({ it.Servings }) { t, f -> t.copy(Servings = f.Servings) },
    RowField({ it.VersionName }) { t, f -> t.copy(VersionName = f.VersionName) },
)

internal val INSPIRATION_FIELDS: List<RowField<Inspiration>> = listOf(
    RowField({ it.Kind }) { t, f -> t.copy(Kind = f.Kind) },
    RowField({ it.Title }) { t, f -> t.copy(Title = f.Title) },
    RowField({ it.Body }) { t, f -> t.copy(Body = f.Body) },
    RowField({ it.Author }) { t, f -> t.copy(Author = f.Author) },
    RowField({ it.Tags }) { t, f -> t.copy(Tags = f.Tags) },
)

/** Re-reads the poem and writes what changed from [base] to [edited]. False when the row is gone or in the bin
 * (nothing is written: the page closes). */
internal suspend fun savePoemEdits(db: AkashicDatabase, base: Poem, edited: Poem): Boolean = withContext(Dispatchers.IO) {
    db.withTransaction {
        val current = db.poemDao().getById(edited.Id) ?: return@withTransaction false
        val merged = mergeEdits(current, base, edited, POEM_FIELDS)
        if (merged != current) db.poemDao().update(merged)
        true
    }
}

/** Same for a recipe. */
internal suspend fun saveRecipeEdits(db: AkashicDatabase, base: Recipe, edited: Recipe): Boolean = withContext(Dispatchers.IO) {
    db.withTransaction {
        val current = db.recipeDao().getById(edited.Id) ?: return@withTransaction false
        val merged = mergeEdits(current, base, edited, RECIPE_FIELDS)
        if (merged != current) db.recipeDao().update(merged)
        true
    }
}

/** Same for an inspiration card ([UpdatedAt][Inspiration.UpdatedAt] set to [now] when something changed). */
internal suspend fun saveInspirationEdits(db: AkashicDatabase, base: Inspiration, edited: Inspiration, now: String): Boolean = withContext(Dispatchers.IO) {
    db.withTransaction {
        val current = db.inspirationDao().getById(edited.Id) ?: return@withTransaction false
        val merged = mergeEdits(current, base, edited, INSPIRATION_FIELDS)
        if (merged != current) db.inspirationDao().update(merged.copy(UpdatedAt = now))
        true
    }
}
