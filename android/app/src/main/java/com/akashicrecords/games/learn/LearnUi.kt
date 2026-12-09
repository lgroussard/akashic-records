package com.akashicrecords.games.learn

import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.Shape
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.akashicrecords.Palette
import com.akashicrecords.style.SectionStyles
import com.akashicrecords.style.cardShape
import com.akashicrecords.style.isNewLook
import com.akashicrecords.style.pillShape
import com.akashicrecords.style.rememberSectionStyle

/**
 * The colours and fonts of a learning game: Nouveau = a section's tokens ([styles]: Mots croisés' paper for Mots,
 * Recettes for Cuisine, Collections for the observations), Classique = the app's Palette. Every text sits on [page] or
 * [card] in [ink] / [muted] (≥ 4.5:1 in both looks); right and wrong are said with ✓ / ✗ and a border, never with
 * coloured text alone.
 */
internal data class LearnLook(
    val page: Color, val card: Color, val ink: Color, val muted: Color,
    val accent: Color, val onAccent: Color, val mark: Color,
    val display: FontFamily, val body: FontFamily, val italic: Boolean,
    val buttonShape: Shape, val cardShape: Shape,
)

@Composable
internal fun rememberLearnLook(styles: SectionStyles): LearnLook =
    if (isNewLook()) {
        val s = rememberSectionStyle(styles)
        LearnLook(
            page = s.page, card = s.card, ink = s.ink, muted = s.inkMuted,
            accent = s.accent, onAccent = s.onAccent, mark = s.accentInk,
            display = s.display, body = s.base.body, italic = s.displayItalic,
            buttonShape = s.pillShape, cardShape = s.cardShape,
        )
    } else LearnLook(
        page = Palette.AppBg, card = Palette.Surface2, ink = Palette.Text, muted = Palette.TextMuted,
        // White on the blue accent is under 4.5:1: the dark page colour reads on it instead (as « Vers manquant »).
        accent = Palette.Accent, onAccent = Palette.AppBg, mark = Palette.Accent,
        display = FontFamily.Serif, body = FontFamily.Default, italic = false,
        buttonShape = RoundedCornerShape(12.dp), cardShape = RoundedCornerShape(12.dp),
    )

internal fun LearnLook.bodyStyle(color: Color = ink) = TextStyle(fontFamily = body, fontSize = 15.sp, lineHeight = 22.sp, color = color)

@Composable
internal fun LearnTitle(text: String, look: LearnLook) {
    Text(text, style = TextStyle(fontFamily = look.display, fontSize = 30.sp, fontStyle = if (look.italic) FontStyle.Italic else FontStyle.Normal,
        fontWeight = FontWeight.SemiBold, color = look.ink))
}

/** A text action of a top bar, 48 dp high to touch. */
@Composable
internal fun LearnBarText(text: String, look: LearnLook, selected: Boolean = false, onClick: () -> Unit) {
    Box(
        Modifier.heightIn(min = 48.dp).clip(look.buttonShape).then(if (selected) Modifier.background(look.card) else Modifier)
            .clickable(role = Role.Button, onClick = onClick).padding(horizontal = 12.dp),
        contentAlignment = Alignment.Center,
    ) {
        Text(text, style = TextStyle(fontFamily = look.body, fontSize = 15.sp, fontWeight = FontWeight.SemiBold, color = if (selected) look.ink else look.muted))
    }
}

internal enum class ChoiceState { Open, Right, Wrong, Other }

/** A choice: full width, at least 56 dp high. After the answer: ✓ / ✗ and a border. [leading]: a cover. */
@Composable
internal fun LearnChoice(text: String, look: LearnLook, state: ChoiceState, leading: (@Composable () -> Unit)? = null, onClick: () -> Unit) {
    val border = when (state) {
        ChoiceState.Right -> look.accent
        ChoiceState.Wrong -> look.muted
        else -> Color.Transparent
    }
    val prefix = when (state) {
        ChoiceState.Right -> "✓  "
        ChoiceState.Wrong -> "✗  "
        else -> ""
    }
    Row(
        Modifier.fillMaxWidth().heightIn(min = 56.dp).clip(look.cardShape).background(look.card)
            .border(if (border == Color.Transparent) 0.dp else 2.dp, border, look.cardShape)
            .clickable(enabled = state == ChoiceState.Open, role = Role.Button, onClick = onClick)
            .padding(horizontal = 16.dp, vertical = 10.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        leading?.let { it(); Spacer(Modifier.width(12.dp)) }
        Text(prefix + text, style = look.bodyStyle().copy(fontSize = 16.sp, fontWeight = if (state == ChoiceState.Right) FontWeight.SemiBold else FontWeight.Normal))
    }
}

/** A full-width button in the flow (« Suivant », « Voir »…), 56 dp high. */
@Composable
internal fun LearnButton(text: String, look: LearnLook, primary: Boolean, modifier: Modifier = Modifier.fillMaxWidth(), onClick: () -> Unit) {
    Box(
        modifier.heightIn(min = 56.dp).clip(look.buttonShape)
            .background(if (primary) look.accent else look.card)
            .clickable(role = Role.Button, onClick = onClick).padding(horizontal = 16.dp, vertical = 12.dp),
        contentAlignment = Alignment.Center,
    ) {
        Text(text, textAlign = TextAlign.Center,
            style = TextStyle(fontFamily = look.body, fontSize = 16.sp, fontWeight = FontWeight.SemiBold, color = if (primary) look.onAccent else look.ink))
    }
}

/** A card of text in the flow (the question's body, the answer). */
@Composable
internal fun LearnCardText(text: String, look: LearnLook, large: Boolean = false) {
    Box(Modifier.fillMaxWidth().clip(look.cardShape).background(look.card).padding(16.dp)) {
        Text(text, style = if (large) TextStyle(fontFamily = look.display, fontSize = 20.sp, lineHeight = 28.sp, color = look.ink) else look.bodyStyle())
    }
}
