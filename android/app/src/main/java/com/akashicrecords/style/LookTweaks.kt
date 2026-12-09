package com.akashicrecords.style

import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.toArgb
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.unit.dp
import androidx.room.withTransaction
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.data.LookTweak

/**
 * « Personnalisation » of the Nouveau look on this phone (docs/look-tweaks/SPEC.md): the stored LookTweak rows as
 * observable state, and the editor's draft while it is open. [rememberSectionStyle] reads both, so every redesigned
 * screen follows a change at once — the draft live while editing, the rows once kept (and when the PC's arrive).
 * Never loaded in a profile slot (its screens keep their origin look). The maths is in LookColors.kt.
 */
object LookTweaks {
    /** The stored rows (empty until [observe] runs, and always in a profile slot). */
    var rows by mutableStateOf<List<TweakRow>>(emptyList())
        private set

    /** The editor's unsaved changes; null = not editing. */
    var draft by mutableStateOf<LookDraft?>(null)

    /** The section being edited (null = not editing). */
    val editing: String? get() = draft?.scope

    /** Keeps [rows] in step with the table, for as long as the caller's coroutine lives. */
    suspend fun observe(db: AkashicDatabase) {
        if (com.akashicrecords.slot.ProfileSlot.active) { rows = emptyList(); return }
        db.lookTweakDao().observeAll().collect { list -> rows = list.map(::rowOf) }
    }

    /** Reads the table again (after a sync, whose writes don't go through Room's change tracking). */
    suspend fun reload(db: AkashicDatabase) {
        if (com.akashicrecords.slot.ProfileSlot.active) return
        rows = db.lookTweakDao().all().map(::rowOf)
    }

    private fun rowOf(t: LookTweak) = TweakRow(t.Scope, t.Mode, t.Key, t.Value)

    fun start(scope: String) { draft = LookDraft(scope); LookElements.selected = null }

    fun cancel() { draft = null; LookElements.selected = null }

    /** « Garder »: the draft written to the table, then closed. */
    suspend fun keep(db: AkashicDatabase) {
        val d = draft ?: return
        val dao = db.lookTweakDao()
        db.withTransaction {
            for (op in d.ops()) when (op) {
                is LookDraft.Op.DeleteScope -> dao.deleteScope(op.scope)
                is LookDraft.Op.Delete -> dao.delete(op.scope, op.mode, op.key)
                is LookDraft.Op.Put -> dao.upsert(op.scope, op.mode, op.key, op.value)
            }
        }
        reload(db)
        draft = null
        LookElements.selected = null
    }

    /** « Tout remettre à l'origine »: every row deleted. */
    suspend fun resetAll(db: AkashicDatabase) {
        db.lookTweakDao().deleteAll()
        reload(db)
    }

    /** How many sections have values of their own (the whole app's "*" not counted; elements and icons apart). */
    fun changedSections(): Int =
        rows.filter { !LookElements.isElementKey(it.key) && !LookElements.isNavKey(it.key) }.map { it.scope }.filter { it != LookKeys.ALL }.distinct().size

    /** True when values for the whole app are stored (section icons not counted). */
    fun hasAppWide(): Boolean = rows.any { it.scope == LookKeys.ALL && !LookElements.isNavKey(it.key) }

    /** How many elements have a look of their own (§7.1), and how many icons are set (§7.2). */
    fun changedCounts(): Pair<Int, Int> {
        val elements = rows.mapNotNull { r -> LookElements.parse(r.key)?.let { Triple(r.scope, it.first, LookElements.fold(it.second)) } }.distinct().size
        val icons = rows.count { LookElements.isNavKey(it.key) || LookElements.parse(it.key)?.third == "icon" }
        return elements to icons
    }

    /** A section icon of the bottom bar (§7.2), null = its own. */
    fun navIcon(section: String): String? = LookElements.navIcon(rows, section)

    /** A section icon, written at once (outside the draft, §7.3); null = back to the origin. */
    suspend fun saveNavIcon(db: AkashicDatabase, section: String, value: String?) {
        val dao = db.lookTweakDao()
        if (value == null) dao.delete(LookKeys.ALL, "", LookElements.navIconKey(section))
        else dao.upsert(LookKeys.ALL, "", LookElements.navIconKey(section), value)
        reload(db)
    }

    /** The rows as the screen shows them now: the stored ones with the draft on top. */
    fun effectiveRows(): List<TweakRow> = draft?.applyTo(rows) ?: rows

    /** [origin] (the set of [styles] for the theme) with the rows and the draft of its scope applied. */
    @Composable
    fun styleFor(styles: SectionStyles, origin: SectionStyle, dark: Boolean): SectionStyle {
        val scope = LookScopes.scopeOf(styles) ?: return origin
        val stored = rows
        val d = draft
        return remember(origin, scope, dark, stored, d) {
            val v = LookValues.resolve(d?.applyTo(stored) ?: stored, scope, dark)
            if (v.isEmpty) origin else origin.tweaked(v)
        }
    }

    /** The values of [scope] in the current mode, the draft included (what the editor shows). */
    fun valuesFor(scope: String, dark: Boolean): LookValues = LookValues.resolve(effectiveRows(), scope, dark)
}

/** [this] with [v] applied: colours and their derived tones (§4), title font, card corners, button shape, text size. */
fun SectionStyle.tweaked(v: LookValues): SectionStyle {
    var s = this
    if (v.page != null || v.ink != null || v.accent != null || v.card != null) {
        val d = LookDerive.derive(originColours(), v)
        s = s.copy(
            page = Color(d.page), pageAlt = Color(d.pageAlt), bar = Color(d.bar), divider = Color(d.divider),
            card = Color(d.card), outline = d.outline?.let { Color(it) } ?: outline,
            ink = Color(d.ink), inkSoft = Color(d.inkSoft), inkMuted = Color(d.inkMuted), inkFaint = Color(d.inkFaint),
            accent = Color(d.accent), onAccent = Color(d.onAccent), accentInk = Color(d.accentInk),
            accentSoft = Color(d.accentSoft), chip = Color(d.chip), chipInk = Color(d.chipInk),
        )
    }
    v.titleFont?.let { s = s.copy(display = LookFonts.family(it)) }
    v.cardRadius?.let { s = s.copy(base = s.base.copy(cardRadius = it.dp)) }
    v.buttonShape?.let { s = s.copy(buttonCorner = LookFonts.corner(it)) }
    v.textScale?.let { s = s.copy(textScale = it.toFloat()) }
    return s
}

/** The colours of a set, for the maths of LookColors.kt. */
fun SectionStyle.originColours() = OriginColours(
    page = page.toArgb(), pageAlt = pageAlt.toArgb(), bar = bar.toArgb(), divider = divider.toArgb(), card = card.toArgb(),
    outline = outline.takeIf { it.alpha > 0f }?.toArgb(),
    ink = ink.toArgb(), inkSoft = inkSoft.toArgb(), inkMuted = inkMuted.toArgb(), inkFaint = inkFaint.toArgb(),
    accent = accent.toArgb(), onAccent = onAccent.toArgb(), accentInk = accentInk.toArgb(), accentSoft = accentSoft.toArgb(),
    chip = chip.toArgb(), chipInk = chipInk.toArgb(),
)

/** The five title fonts and three button shapes of §3. */
object LookFonts {
    fun family(name: String): FontFamily = when (name) {
        "YoungSerif" -> StyleFonts.youngSerif
        "Fraunces" -> StyleFonts.fraunces
        "Cormorant" -> StyleFonts.cormorant
        "Caveat" -> StyleFonts.caveat
        else -> ExtraFonts.interBold // the sections' Inter titles are set heavy
    }

    /** The §3 name of a set's own title font (Inter in any weight → "Inter"). */
    fun nameOf(family: FontFamily): String = when (family) {
        StyleFonts.youngSerif -> "YoungSerif"
        StyleFonts.fraunces -> "Fraunces"
        StyleFonts.cormorant -> "Cormorant"
        StyleFonts.caveat -> "Caveat"
        else -> "Inter"
    }

    fun label(name: String): String = when (name) {
        "YoungSerif" -> "Young Serif"
        else -> name
    }

    fun corner(shape: String) = when (shape) {
        "round" -> 10.dp
        "square" -> 3.dp
        else -> null
    }

    fun shapeLabel(shape: String) = when (shape) {
        "round" -> "Arrondis"
        "square" -> "Carrés"
        else -> "Pilule"
    }
}

/**
 * The scopes of §2 the phone knows: each token set and the place to open under the editor ([section] / [tab] of
 * MainActivity; null = no screen to open under it, e.g. the tickets, a window of their own). [hint]: said in the panel
 * when the screen is one step further in.
 */
data class LookScope(
    val name: String,
    val label: String,
    val styles: SectionStyles,
    val section: String?,
    val tab: String? = null,
    val hint: String? = null,
    /** The word the title fonts are shown with (the section's title). */
    val title: String = label,
)

object LookScopes {
    val all: List<LookScope> by lazy {
        listOf(
            LookScope("Journal", "Journal personnel", JournalStyles, "Journaux", "Personal", title = "Journal"),
            LookScope("Recettes", "Journal de recettes", RecipesStyles, "Journaux", "Recipes", title = "Recettes"),
            LookScope("Courses", "Liste de courses", CoursesStyles, "Journaux", "Recipes", title = "Courses", hint = "Ouvre la liste de courses depuis Recettes pour voir le résultat."),
            LookScope("Notes", "Notes", NotesStyles, "Journaux", "Notes"),
            LookScope("Poesie", "Poésie", PoetryStyles, "Art", "Poetry"),
            LookScope("ArchiveArt", "Archive artistique", ArtStyles, "Art", "Artistic"),
            LookScope("References", "Références", ReferencesStyles, "Art", "References"),
            LookScope("Musique", "Musique", MusicStyles, "Musique"),
            LookScope("Calendrier", "Calendrier", CalendarStyles, "Calendrier"),
            LookScope("Tickets", "Billets", TicketsStyles, null),
            LookScope("Lecture", "Lecture", LectureStyles, "Lecture"),
            LookScope("Organisation", "Organisation", OrganisationStyles, "Organisation"),
            LookScope("Collections", "Collections", CollectionsStyles, "Collections"),
            LookScope("Photos", "Photos", PhotosStyles, "Archives", "Photos"),
            LookScope("Documents", "Documents", DocumentsStyles, "Archives", "Documents"),
            LookScope("MotsCroises", "Mots croisés", CrosswordStyles, "Jeux", "Crosswords"),
        )
    }

    /** The scope of a token set (by identity: two sections may share look-alike sets), null = none. */
    fun scopeOf(styles: SectionStyles): String? = all.firstOrNull { it.styles === styles }?.name

    fun byName(name: String): LookScope? = all.firstOrNull { it.name == name }
}
