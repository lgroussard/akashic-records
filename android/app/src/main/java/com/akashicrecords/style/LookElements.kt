package com.akashicrecords.style

import androidx.compose.foundation.border
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.runtime.compositionLocalOf
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.Shape
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.unit.dp
import java.text.Normalizer

/**
 * « Personnalisation », part 2 (docs/look-tweaks/SPEC.md §7.1): one button, title, tab or chip with a look of its own.
 * An element is named by its kind and its label (the text it shows), so the PC and the phone find the same one; its
 * rows are « el|<kind>|<label>|<prop> » in the section's scope. The shared components (PillButton, PillChip,
 * SectionTitle, StyleTabs) read them through [rememberElementLook]; while the section is edited, a tap on one selects it
 * ([selected]) instead of acting.
 */
object LookElements {
    const val BUTTON = "button"
    const val TITLE = "title"
    const val TAB = "tab"
    const val CHIP = "chip"
    const val MAX_LABEL = 40
    const val MIN_SIZE = 0.8
    const val MAX_SIZE = 1.6

    /** The element « Cet élément » is setting (null = none). */
    var selected by mutableStateOf<Element?>(null)

    data class Element(val kind: String, val label: String)

    /** One element's rows: its label as written, prop → value. */
    data class Look(val label: String, val props: Map<String, String>)

    fun isElementKey(key: String) = key.startsWith("el|")
    fun isNavKey(key: String) = key.startsWith("nav|")
    fun navIconKey(section: String) = "nav|$section|icon"
    fun key(kind: String, label: String, prop: String) = "el|$kind|$label|$prop"

    /** The colour props are written per theme (light / dark), the others with mode "". */
    fun modeOf(prop: String, dark: Boolean) = if (prop == "bg" || prop == "color") LookKeys.mode(dark) else ""

    /** (kind, label, prop) of an element key, null when it is not one. */
    fun parse(key: String): Triple<String, String, String>? {
        if (!isElementKey(key)) return null
        val parts = key.split('|')
        return if (parts.size == 4 && parts[2].isNotEmpty()) Triple(parts[1], parts[2], parts[3]) else null
    }

    /** §7.1: leading symbols off, spaces collapsed, no « | », 40 at most; null when nothing is left. */
    fun label(text: String?): String? {
        if (text.isNullOrBlank()) return null
        var s = text.replace('|', ' ').trim()
        var start = 0
        while (start < s.length && !Character.isLetterOrDigit(s.codePointAt(start))) start += Character.charCount(s.codePointAt(start))
        s = s.substring(start).split(Regex("\\s+")).filter { it.isNotEmpty() }.joinToString(" ")
        if (s.length > MAX_LABEL) s = s.substring(0, MAX_LABEL).trimEnd()
        return s.ifEmpty { null }
    }

    /** Lower case, accents off: two labels name the same element when these are equal. */
    fun fold(label: String): String =
        Normalizer.normalize(label.lowercase(), Normalizer.Form.NFD).replace(Regex("\\p{Mn}+"), "")

    fun kindName(kind: String) = when (kind) {
        BUTTON -> "Bouton"
        TITLE -> "Titre"
        TAB -> "Onglet"
        else -> "Pastille"
    }

    /** The elements of [scope] with rows, in [dark]'s theme: (kind, folded label) → its look. */
    fun group(rows: List<TweakRow>, scope: String, dark: Boolean): Map<Pair<String, String>, Look> {
        val mode = LookKeys.mode(dark)
        val out = LinkedHashMap<Pair<String, String>, Look>()
        for (r in rows) {
            if (r.scope != scope || (r.mode != "" && r.mode != mode)) continue
            val (kind, label, prop) = parse(r.key) ?: continue
            val id = kind to fold(label)
            val look = out[id] ?: Look(label, emptyMap())
            out[id] = look.copy(props = look.props + (prop to r.value))
        }
        return out
    }

    /** A section icon (« nav|<Section>|icon » in « * »), null = the origin. */
    fun navIcon(rows: List<TweakRow>, section: String): String? =
        rows.firstOrNull { it.scope == LookKeys.ALL && it.key == navIconKey(section) }?.value?.takeIf { LookIcons.valid(it) }

    fun radius(shape: String) = when (shape) {
        "pill" -> null
        "round" -> 10.dp
        "square" -> 3.dp
        else -> null
    }
}

/** The look scope (§2 name) of the section around: set by ProvideSectionStyle(styles); null outside a section. */
val LocalLookScope = compositionLocalOf<String?> { null }

/** What one element looks like on its own (§7.1), and whether edit mode is pointing at it. */
class ElementLook(
    val kind: String,
    val label: String?,
    private val props: Map<String, String>,
    /** The section is being edited: a tap selects instead of acting. */
    val editing: Boolean,
    val selected: Boolean,
) {
    fun colour(prop: String): Color? = props[prop]?.let { LookColors.parse(it) }?.let { Color(it) }
    val shape: Shape? get() = props["shape"]?.takeIf { it in LookKeys.SHAPES }?.let { s -> LookElements.radius(s)?.let { androidx.compose.foundation.shape.RoundedCornerShape(it) } ?: androidx.compose.foundation.shape.RoundedCornerShape(percent = 50) }
    val icon: String? get() = props["icon"]?.takeIf { LookIcons.valid(it) }
    val font: FontFamily? get() = props["font"]?.takeIf { it in LookKeys.FONTS }?.let { LookFonts.family(it) }
    val size: Float? get() = props["size"]?.toDoubleOrNull()?.coerceIn(LookElements.MIN_SIZE, LookElements.MAX_SIZE)?.toFloat()

    /** The click to use: in edit mode, selecting this element. */
    fun click(onClick: () -> Unit): () -> Unit =
        if (editing && label != null) ({ LookElements.selected = LookElements.Element(kind, label) }) else onClick

    /** The purple outline of the selected element. */
    fun outline(shape: Shape): Modifier = if (selected) Modifier.border(2.dp, EDIT_PURPLE, shape) else Modifier

    companion object {
        val EDIT_PURPLE = Color(0xFF6D4AFF)
    }
}

/** [kind] « [text] » in the section around: its own rows (stored + draft), and the edit-mode state. */
@Composable
fun rememberElementLook(kind: String, text: String): ElementLook {
    val scope = LocalLookScope.current
    val label = LookElements.label(text)
    if (scope == null || label == null) return ElementLook(kind, label, emptyMap(), editing = false, selected = false)
    val dark = isDarkStyle()
    val rows = LookTweaks.effectiveRows()
    val look = remember(rows, scope, dark) { LookElements.group(rows, scope, dark) }[kind to LookElements.fold(label)]
    val editing = LookTweaks.editing == scope
    val sel = LookElements.selected
    val selected = editing && sel != null && sel.kind == kind && LookElements.fold(sel.label) == LookElements.fold(label)
    return ElementLook(kind, label, look?.props ?: emptyMap(), editing, selected)
}
