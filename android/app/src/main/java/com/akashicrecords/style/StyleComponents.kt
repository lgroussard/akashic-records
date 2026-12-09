package com.akashicrecords.style

import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.text.selection.LocalTextSelectionColors
import androidx.compose.foundation.text.selection.TextSelectionColors
import androidx.compose.foundation.clickable
import androidx.compose.foundation.combinedClickable
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ColumnScope
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.RowScope
import androidx.compose.foundation.layout.defaultMinSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.sizeIn
import androidx.compose.foundation.layout.BoxScope
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.indication
import androidx.compose.material3.ripple
import androidx.compose.runtime.remember
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.BasicTextField
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.shadow
import androidx.compose.ui.graphics.Shape
import androidx.compose.ui.graphics.SolidColor
import androidx.compose.ui.graphics.luminance
import androidx.compose.ui.graphics.toArgb
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.KeyboardCapitalization
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.TextUnit
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.em

// The building blocks of the new look, all drawn from LocalSectionStyle. Colours are always passed explicitly
// (never through LocalContentColor). The Material pieces left in a redesigned screen (its dialogs, text fields,
// switches) take the section's colours from the Material scheme ProvideSectionStyle builds ([sectionColorScheme]).

/**
 * Hands the set of [styles] for the current « Thème » (light or dark) down to the redesigned screen in [content];
 * switching the theme recomposes it with the other set. The screen paints its own paper ([SectionStyle.page]).
 */
@Composable
fun ProvideSectionStyle(styles: SectionStyles, content: @Composable () -> Unit) {
    // The section's « Personnalisation » scope, for the elements with a look of their own (LookElements.kt).
    CompositionLocalProvider(LocalLookScope provides LookScopes.scopeOf(styles)) {
        ProvideSectionStyle(rememberSectionStyle(styles), content)
    }
}

/**
 * The section style handed down by the nearest [ProvideSectionStyle], or null outside one (a classic screen). Shared
 * screens opened from both looks (picture editor, book finder) read it to take the caller's tokens.
 */
val LocalProvidedSectionStyle = androidx.compose.runtime.compositionLocalOf<SectionStyle?> { null }

/**
 * A Material scheme built from the section's tokens, so the dialogs and Material controls of a redesigned screen
 * read in its paper and accent (light or dark) instead of the classic dark scheme. Like ProvideMusicLook.
 */
fun sectionColorScheme(s: SectionStyle): androidx.compose.material3.ColorScheme {
    val dark = s.page.luminance() < 0.5f
    val base = if (dark) androidx.compose.material3.darkColorScheme() else androidx.compose.material3.lightColorScheme()
    return base.copy(
        primary = s.accentInk,
        onPrimary = s.onAccent,
        primaryContainer = s.accentSoft,
        onPrimaryContainer = s.ink,
        secondary = s.accentInk,
        onSecondary = s.onAccent,
        secondaryContainer = s.chip,
        onSecondaryContainer = s.chipInk,
        background = s.page,
        onBackground = s.ink,
        surface = s.card,
        onSurface = s.ink,
        surfaceVariant = s.chip,
        onSurfaceVariant = s.inkMuted,
        surfaceContainerLowest = s.card,
        surfaceContainerLow = s.card,
        surfaceContainer = s.card,
        surfaceContainerHigh = s.card,
        surfaceContainerHighest = s.chip,
        inverseSurface = s.ink,
        inverseOnSurface = s.page,
        outline = s.inkFaint,
        outlineVariant = s.divider,
    )
}

/** Hands one resolved [style] down to [content] (text selection in its accent, and its Material scheme, as well). */
@Composable
fun ProvideSectionStyle(style: SectionStyle, content: @Composable () -> Unit) {
    // The app's typography carries the classic text colour (Theme.kt): cleared here, so dialog titles and texts take
    // the colours the scheme gives them.
    val typography = androidx.compose.material3.MaterialTheme.typography.let { t ->
        t.copy(
            titleMedium = t.titleMedium.copy(color = androidx.compose.ui.graphics.Color.Unspecified),
            bodyMedium = t.bodyMedium.copy(color = androidx.compose.ui.graphics.Color.Unspecified),
        )
    }
    // « Personnalisation »'s text size: the font scale of the phone × the section's, from the density outside the first
    // section provider (nested providers — a dialog inside a section — don't multiply it twice).
    val outer = LocalLookBaseDensity.current ?: androidx.compose.ui.platform.LocalDensity.current
    val density = if (style.textScale == 1f) outer
    else androidx.compose.ui.unit.Density(outer.density, outer.fontScale * style.textScale)
    androidx.compose.material3.MaterialTheme(colorScheme = sectionColorScheme(style), typography = typography) {
        CompositionLocalProvider(
            LocalSectionStyle provides style,
            LocalProvidedSectionStyle provides style,
            LocalTextSelectionColors provides TextSelectionColors(handleColor = style.accentInk, backgroundColor = style.accentInk.copy(alpha = 0.3f)),
            LocalLookBaseDensity provides outer,
            androidx.compose.ui.platform.LocalDensity provides density,
            content = content,
        )
    }
}

/** The density outside the outermost [ProvideSectionStyle] (null outside one): the base of the section's text size. */
private val LocalLookBaseDensity = androidx.compose.runtime.compositionLocalOf<androidx.compose.ui.unit.Density?> { null }

/** The faint border that stands in for a shadow in the dark sets (nothing when [SectionStyle.outline] is transparent). */
fun Modifier.styleOutline(s: SectionStyle, shape: Shape): Modifier =
    if (s.outline.alpha > 0f) border(s.base.outlineWidth, s.outline, shape) else this

val SectionStyle.cardShape: Shape get() = RoundedCornerShape(base.cardRadius)
val SectionStyle.photoShape: Shape get() = RoundedCornerShape(base.photoRadius)
/** Buttons and chips: fully round, or the corner « Personnalisation » chose ([SectionStyle.buttonCorner]). */
val SectionStyle.pillShape: Shape get() = buttonCorner?.let { RoundedCornerShape(it) } ?: RoundedCornerShape(percent = 50)

fun SectionStyle.bodyText(color: androidx.compose.ui.graphics.Color = ink) =
    TextStyle(fontFamily = base.body, fontSize = base.bodySize, lineHeight = base.bodyLineHeight, color = color)

fun SectionStyle.displayText(size: TextUnit, italic: Boolean = false, color: androidx.compose.ui.graphics.Color = ink) =
    TextStyle(fontFamily = display, fontSize = size, fontStyle = if (italic) FontStyle.Italic else FontStyle.Normal, color = color)

/** The section title: same place, size and font role on every redesigned screen. */
@Composable
fun SectionTitle(text: String, modifier: Modifier = Modifier, onClick: (() -> Unit)? = null, maxLines: Int = 2) {
    val s = LocalSectionStyle.current
    // « Personnalisation »: this title's own font, colour and size (LookElements.kt); a tap selects it while editing.
    val el = rememberElementLook(LookElements.TITLE, text)
    var style = s.displayText(s.base.titleSize * (el.size ?: 1f), italic = s.displayItalic)
    el.font?.let { style = style.copy(fontFamily = it) }
    el.colour("color")?.let { style = style.copy(color = it) }
    val click = if (el.editing) el.click {} else onClick
    Text(
        text,
        style = style,
        maxLines = maxLines,
        overflow = TextOverflow.Ellipsis,
        modifier = modifier.then(el.outline(RoundedCornerShape(4.dp))).then(if (click != null) Modifier.clickable(onClick = click) else Modifier),
    )
}

@Composable
fun SectionHeading(text: String, modifier: Modifier = Modifier) {
    val s = LocalSectionStyle.current
    Text(text, style = s.displayText(s.base.headingSize), modifier = modifier)
}

/** Small uppercase line above a title (« Libanais · Entrée »). */
@Composable
fun Kicker(text: String, modifier: Modifier = Modifier, color: androidx.compose.ui.graphics.Color = LocalSectionStyle.current.accentInk) {
    val s = LocalSectionStyle.current
    Text(
        text.uppercase(),
        style = TextStyle(fontFamily = s.base.body, fontSize = s.base.smallSize, letterSpacing = 0.12.em, color = color),
        modifier = modifier,
    )
}

/** Pill button, 44 high: primary = filled with the section accent, secondary = tinted. */
@Composable
fun PillButton(text: String, onClick: () -> Unit, modifier: Modifier = Modifier, primary: Boolean = true, enabled: Boolean = true) {
    val s = LocalSectionStyle.current
    // « Personnalisation »: this button's own fill, shape and icon (LookElements.kt); a tap selects it while editing.
    val el = rememberElementLook(LookElements.BUTTON, text)
    val own = el.colour("bg")?.toArgb()
    val bg = when {
        own == null -> if (primary) s.accent else s.accentSoft
        primary -> androidx.compose.ui.graphics.Color(own)
        else -> androidx.compose.ui.graphics.Color(LookColors.mix(s.page.toArgb(), own, 0.14))
    }
    val fg = when {
        own == null -> if (primary) s.onAccent else s.accentInk
        primary -> androidx.compose.ui.graphics.Color(LookColors.onAccent(own))
        else -> androidx.compose.ui.graphics.Color(LookColors.accentText(own, s.ink.toArgb(), s.page.toArgb()))
    }
    val shape = el.shape ?: s.pillShape
    val icon = el.icon
    Box(
        modifier
            .height(s.base.buttonHeight)
            .then(el.outline(shape))
            .clip(shape)
            .background(if (enabled) bg else s.chip)
            .clickable(enabled = enabled || el.editing, onClick = el.click(onClick))
            .padding(horizontal = s.base.grid * 2.5f),
        contentAlignment = Alignment.Center,
    ) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            if (icon != null) {
                LookIcon(icon, if (enabled) fg else s.inkFaint, 18.dp)
                androidx.compose.foundation.layout.Spacer(Modifier.padding(start = 8.dp))
            }
            Text(
                if (icon != null) el.label ?: text else text,
                style = TextStyle(fontFamily = s.base.body, fontSize = s.base.buttonText, fontWeight = FontWeight.SemiBold, color = if (enabled) fg else s.inkFaint),
                maxLines = 1,
            )
        }
    }
}

/** Filter chip / tag: pill, 13 sp. */
@Composable
fun PillChip(
    text: String, selected: Boolean = false, modifier: Modifier = Modifier, onLongClick: (() -> Unit)? = null, onClick: (() -> Unit)? = null,
    /** « Personnalisation »'s kind: a filter chip, or one of [StyleTabs]. */
    kind: String = LookElements.CHIP,
) {
    val s = LocalSectionStyle.current
    // This chip's own fill (when chosen) and shape (LookElements.kt); a tap selects it while editing.
    val el = rememberElementLook(kind, text)
    val own = el.colour("bg")?.toArgb()
    val bg = when {
        own == null -> if (selected) s.accent else s.chip
        selected -> androidx.compose.ui.graphics.Color(own)
        else -> androidx.compose.ui.graphics.Color(LookColors.mix(s.page.toArgb(), own, 0.14))
    }
    val fg = when {
        own == null -> if (selected) s.onAccent else s.chipInk
        selected -> androidx.compose.ui.graphics.Color(LookColors.onAccent(own))
        else -> s.chipInk
    }
    val shape = el.shape ?: s.pillShape
    val tap = if (el.editing) el.click {} else onClick
    if (tap != null) {
        // Tappable: the chip keeps its look, the touch area is 48 dp high.
        TapTarget(tap, modifier, shape = shape, onLongClick = if (el.editing) null else onLongClick, visual = Modifier.then(el.outline(shape)).clip(shape).background(bg).padding(horizontal = s.base.grid * 1.5f, vertical = s.base.grid * 0.75f)) {
            Text(
                text,
                style = TextStyle(fontFamily = s.base.body, fontSize = s.base.chipText, color = fg),
                maxLines = 1,
            )
        }
        return
    }
    Box(
        modifier
            .clip(shape)
            .background(bg)
            .padding(horizontal = s.base.grid * 1.5f, vertical = s.base.grid * 0.75f),
    ) {
        Text(
            text,
            style = TextStyle(fontFamily = s.base.body, fontSize = s.base.chipText, color = fg),
            maxLines = 1,
        )
    }
}

/** A quiet link-like action in text (« Changer la photo », « Supprimer… »). */
@Composable
fun TextAction(
    text: String,
    onClick: () -> Unit,
    modifier: Modifier = Modifier,
    enabled: Boolean = true,
    color: androidx.compose.ui.graphics.Color = LocalSectionStyle.current.accentInk,
    size: TextUnit = LocalSectionStyle.current.base.buttonText,
) {
    val s = LocalSectionStyle.current
    // At least 48 dp high to touch (the text keeps its size, centred in it).
    Box(
        modifier
            .heightIn(min = MIN_TOUCH)
            .clip(s.pillShape)
            .clickable(enabled = enabled, onClick = onClick)
            .padding(horizontal = s.base.grid),
        contentAlignment = Alignment.Center,
    ) {
        Text(
            text,
            style = TextStyle(fontFamily = s.base.body, fontSize = size, fontWeight = FontWeight.SemiBold, color = if (enabled) color else s.inkFaint.copy(alpha = 0.5f)),
            maxLines = 1,
        )
    }
}

/** Card: radius 14, no border, soft shadow (in the dark: no shadow, a faint outline). */
@Composable
fun StyleCard(modifier: Modifier = Modifier, content: @Composable ColumnScope.() -> Unit) {
    val s = LocalSectionStyle.current
    Column(
        modifier
            .fillMaxWidth()
            .shadow(s.base.cardShadow, s.cardShape, clip = false)
            .styleOutline(s, s.cardShape)
            .clip(s.cardShape)
            .background(s.card)
            .padding(s.base.grid * 2),
        content = content,
    )
}

/** The action bar at the foot of a screen (in the layout, below the content: never over it). */
@Composable
fun ActionBar(modifier: Modifier = Modifier, content: @Composable RowScope.() -> Unit) {
    val s = LocalSectionStyle.current
    Row(
        modifier
            .fillMaxWidth()
            .padding(horizontal = s.base.grid * 2, vertical = s.base.grid)
            .height(s.base.barHeight)
            .clip(RoundedCornerShape(s.base.barRadius))
            .background(s.bar),
        horizontalArrangement = Arrangement.SpaceAround,
        verticalAlignment = Alignment.CenterVertically,
        content = content,
    )
}

@Composable
fun RowScope.BarItem(text: String, onClick: () -> Unit, active: Boolean = false) {
    val s = LocalSectionStyle.current
    Box(
        Modifier.weight(1f).height(s.base.barHeight).clickable(onClick = onClick),
        contentAlignment = Alignment.Center,
    ) {
        Text(
            text,
            style = TextStyle(
                fontFamily = s.base.body, fontSize = s.base.buttonText,
                fontWeight = if (active) FontWeight.SemiBold else FontWeight.Normal,
                color = if (active) s.ink else s.inkMuted,
            ),
            maxLines = 1,
        )
    }
}

/**
 * A text field of the new look: no outline, a tinted rounded box ([filled]) or bare on the paper. [label] sits
 * above, small.
 */
@Composable
fun TokenTextField(
    value: String,
    onValueChange: (String) -> Unit,
    modifier: Modifier = Modifier,
    label: String? = null,
    placeholder: String = "",
    textStyle: TextStyle = LocalSectionStyle.current.bodyText(),
    singleLine: Boolean = false,
    minLines: Int = 1,
    filled: Boolean = true,
) {
    val s = LocalSectionStyle.current
    Column(modifier.fillMaxWidth()) {
        if (label != null) {
            Text(
                label,
                style = TextStyle(fontFamily = s.base.body, fontSize = s.base.smallSize, fontWeight = FontWeight.SemiBold, color = s.inkMuted),
                modifier = Modifier.padding(bottom = s.base.grid / 2),
            )
        }
        BasicTextField(
            value = value,
            onValueChange = onValueChange,
            textStyle = textStyle,
            singleLine = singleLine,
            minLines = minLines,
            cursorBrush = SolidColor(s.accentInk),
            keyboardOptions = KeyboardOptions(capitalization = KeyboardCapitalization.Sentences),
            modifier = Modifier.fillMaxWidth(),
            decorationBox = { inner ->
                Box(
                    (if (filled) Modifier.clip(s.cardShape).background(s.card).padding(horizontal = s.base.grid * 1.5f, vertical = s.base.grid * 1.25f) else Modifier)
                        .fillMaxWidth()
                        .defaultMinSize(minHeight = if (filled && singleLine) s.base.buttonHeight - s.base.grid * 2.5f else 0.dp),
                    contentAlignment = Alignment.CenterStart,
                ) {
                    if (value.isEmpty()) Text(placeholder, style = textStyle.copy(color = s.inkFaint), maxLines = if (singleLine) 1 else Int.MAX_VALUE)
                    inner()
                }
            },
        )
    }
}

/**
 * Sub-tabs of a section in the new look: pills of the current tokens on the page's own paper, so no strip of the
 * app's background sits between them and the page below.
 */
@Composable
fun StyleTabs(options: List<Pair<String, String>>, active: String, onSelect: (String) -> Unit) {
    val s = LocalSectionStyle.current
    val chipRow = rememberChipRowState()
    Row(
        Modifier.fillMaxWidth().background(s.page).chipRowScroll(chipRow)
            .padding(horizontal = s.base.grid * 2, vertical = s.base.grid),
        horizontalArrangement = Arrangement.spacedBy(s.base.grid * 0.75f),
    ) {
        options.forEach { (label, tag) -> PillChip(label, selected = tag == active, modifier = Modifier.keepInView(chipRow, tag == active), onClick = { onSelect(tag) }, kind = LookElements.TAB) }
    }
}

/** The smallest touch area of anything tappable on the phone (Material's 48 dp). */
val MIN_TOUCH = 48.dp

/**
 * A tap target at least [MIN_TOUCH] square around a smaller [visual] (a 32 dp stepper circle, a ✕ in a field): the
 * visual keeps its size and look, the finger gets the whole 48 dp; the press ripple stays on the visual ([shape]).
 */
@Composable
@OptIn(androidx.compose.foundation.ExperimentalFoundationApi::class)
fun TapTarget(
    onClick: () -> Unit,
    modifier: Modifier = Modifier,
    enabled: Boolean = true,
    shape: Shape = androidx.compose.foundation.shape.CircleShape,
    visual: Modifier = Modifier,
    onLongClick: (() -> Unit)? = null, // a long press (an album chip: its actions)
    content: @Composable BoxScope.() -> Unit,
) {
    val presses = remember { MutableInteractionSource() }
    Box(
        modifier.sizeIn(minWidth = MIN_TOUCH, minHeight = MIN_TOUCH)
            .then(
                if (onLongClick == null) Modifier.clickable(interactionSource = presses, indication = null, enabled = enabled, onClick = onClick)
                else Modifier.combinedClickable(interactionSource = presses, indication = null, enabled = enabled, onLongClick = onLongClick, onClick = onClick),
            ),
        contentAlignment = Alignment.Center,
    ) {
        Box(Modifier.clip(shape).indication(presses, ripple()).then(visual), contentAlignment = Alignment.Center, content = content)
    }
}
