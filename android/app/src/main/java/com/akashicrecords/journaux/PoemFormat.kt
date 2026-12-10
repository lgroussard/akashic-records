package com.akashicrecords.journaux

import androidx.room.withTransaction
import com.akashicrecords.data.Poem
import com.akashicrecords.data.moveLearnCard

// Formatting the phone shows for a poem: the phone's own columns when set (schema v2), else the
// PC's. The phone only ever writes the Mobile* columns, so the PC layout is never touched.
data class PoemLook(val align: String, val fontSize: Double, val bold: Boolean, val italic: Boolean, val ownLayout: Boolean)

fun Poem.look() = PoemLook(
    align = MobileTextAlignment ?: TextAlignment,
    fontSize = MobileFontSize ?: FontSize,
    bold = MobileBold ?: Bold,
    italic = MobileItalic ?: Italic,
    ownLayout = MobileTextAlignment != null || MobileFontSize != null || MobileBold != null || MobileItalic != null,
)

// Copies the PC layout into the phone columns once, so the first phone tweak keeps the rest.
private fun Poem.seeded() = if (look().ownLayout) this else copy(
    MobileTextAlignment = TextAlignment, MobileFontSize = FontSize, MobileBold = Bold, MobileItalic = Italic,
)

fun Poem.withMobileAlign(a: String) = seeded().copy(MobileTextAlignment = a)
fun Poem.withMobileSize(s: Double) = seeded().copy(MobileFontSize = s)
fun Poem.withMobileBold(b: Boolean) = seeded().copy(MobileBold = b)
fun Poem.withMobileItalic(i: Boolean) = seeded().copy(MobileItalic = i)
fun Poem.withPcLayout() = copy(MobileTextAlignment = null, MobileFontSize = null, MobileBold = null, MobileItalic = null)

// ---- Recueils and the date a poem was written (both looks) ----

/** The PC's catch-all recueil for unfiled poems (JournauxView.Poetry: its oldest row of that title). */
internal const val UNCLASSIFIED_RECUEIL = "Sans classement"

internal fun unclassifiedRecueil(recueils: List<com.akashicrecords.data.Recueil>): com.akashicrecords.data.Recueil? =
    recueils.filter { it.Title == UNCLASSIFIED_RECUEIL }.minByOrNull { it.Id }

/**
 * What a poem's recueil menu offers: every recueil, « Sans classement » first. No « Aucun »: an unfiled poem belongs to
 * « Sans classement »; when that recueil is not on this phone yet, the choice is kept as « no recueil » (null), which
 * the PC files there.
 */
internal fun recueilChoices(recueils: List<com.akashicrecords.data.Recueil>): List<Pair<Int?, String>> {
    val catchAll = unclassifiedRecueil(recueils)
    val first: Pair<Int?, String> = (catchAll?.Id) to UNCLASSIFIED_RECUEIL
    return listOf(first) + recueils.filter { it.Id != catchAll?.Id }.map { it.Id to it.Title }
}

/** The recueil a poem shows: its recueil's title, « Sans classement » when it has none. */
internal fun recueilName(recueils: List<com.akashicrecords.data.Recueil>, id: Int?): String =
    recueils.firstOrNull { it.Id == id }?.Title ?: UNCLASSIFIED_RECUEIL

/** The recueil a new poem lands in: the one open in the list, else « Sans classement » when it is on this phone. */
internal fun recueilForNewPoem(recueils: List<com.akashicrecords.data.Recueil>, open: Int?): Int? = open ?: unclassifiedRecueil(recueils)?.Id

/** The poems in list order: as given (by title, French order) or by the day they were written, the oldest first. */
internal fun orderPoems(poems: List<com.akashicrecords.data.Poem>, byDate: Boolean): List<com.akashicrecords.data.Poem> =
    if (!byDate) poems else poems.sortedWith(compareBy<com.akashicrecords.data.Poem>({ datePart(it.CreatedAt) }, { it.CreatedAt }, { it.Id }))

/** CreatedAt with its day changed to [day] (« écrit le »), its time and offset kept. */
internal fun withWrittenDay(createdAt: String, day: java.time.LocalDate): String =
    if (datePart(createdAt) != null) day.toString() + createdAt.drop(10) else dateIso(day)

/**
 * « écrit le » changed: [poem] (with its new CreatedAt) saved at once, and its « Vers manquant » card (keyed on the
 * CreatedAt) moved from [oldCreatedAt] with it, in one transaction, so the game keeps what it knew of the poem.
 */
internal suspend fun saveWrittenDay(db: com.akashicrecords.data.AkashicDatabase, poem: Poem, oldCreatedAt: String) =
    kotlinx.coroutines.withContext(kotlinx.coroutines.Dispatchers.IO) {
        db.withTransaction {
            // Only the day, onto the row as it is now (what a sync brought in stays; never DeletedAt).
            val current = db.poemDao().getById(poem.Id) ?: return@withTransaction
            db.poemDao().update(current.copy(CreatedAt = poem.CreatedAt))
            db.moveLearnCard(com.akashicrecords.games.learn.LearnGame.VERS, oldCreatedAt, poem.CreatedAt, nowIso())
        }
    }

/** « écrit le … »: the system date picker on the poem's day; [onPick] gets the new CreatedAt. */
internal fun pickWrittenDay(context: android.content.Context, createdAt: String, onPick: (String) -> Unit) {
    val d = datePart(createdAt) ?: java.time.LocalDate.now()
    android.app.DatePickerDialog(context, { _, y, m, day -> onPick(withWrittenDay(createdAt, java.time.LocalDate.of(y, m + 1, day))) }, d.year, d.monthValue - 1, d.dayOfMonth).show()
}
