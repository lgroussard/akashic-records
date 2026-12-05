package com.akashicrecords.music

import com.akashicrecords.style.*
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.text.BasicTextField
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.Button
import androidx.compose.material3.FilterChip
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.ReadOnlyComposable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.SolidColor
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.em
import androidx.compose.ui.unit.sp
import com.akashicrecords.style.LocalSectionStyle
import com.akashicrecords.style.MusicAlbumGradients
import com.akashicrecords.style.TapTarget

// The pieces of the panels shared by both music screens (Rechercher, Hors ligne, Téléchargements): in the Nouveau
// look (LocalMusicNewLook, Musique-Bibliotheque.dc.html) a pill search field, letter-spaced section labels, pink
// filter chips, white / outlined pill buttons, round gradient badges; in Classique the Material widgets as before.

internal val musicNewLook: Boolean @Composable @ReadOnlyComposable get() = LocalMusicNewLook.current

/** The side margin of a panel: the page gutter in Nouveau, 12 dp in Classique. */
internal val musicSide: Dp @Composable @ReadOnlyComposable get() = if (LocalMusicNewLook.current) LocalSectionStyle.current.base.grid * 2 else 12.dp

/** A search / entry field: a pill in Nouveau, an outlined Material field in Classique. */
@Composable
internal fun MusicSearchBox(
    value: String,
    onValueChange: (String) -> Unit,
    placeholder: String,
    modifier: Modifier = Modifier,
    search: Boolean = true,
    onDone: () -> Unit = {},
) {
    val ime = KeyboardOptions(imeAction = if (search) ImeAction.Search else ImeAction.Done)
    val actions = KeyboardActions(onSearch = { onDone() }, onDone = { onDone() })
    if (!musicNewLook) {
        OutlinedTextField(
            value, onValueChange,
            placeholder = { Text(placeholder) },
            singleLine = true,
            trailingIcon = if (search && value.isNotEmpty()) ({ TextButton(onClick = { onValueChange("") }) { Text("✕") } }) else null,
            keyboardOptions = ime, keyboardActions = actions,
            modifier = modifier,
        )
        return
    }
    val s = LocalSectionStyle.current
    val g = s.base.grid
    BasicTextField(
        value = value,
        onValueChange = onValueChange,
        singleLine = true,
        textStyle = s.bodyText(),
        cursorBrush = SolidColor(s.accentInk),
        keyboardOptions = ime, keyboardActions = actions,
        modifier = modifier,
        decorationBox = { inner ->
            Row(
                Modifier.fillMaxWidth().height(s.base.buttonHeight).clip(s.pillShape).background(s.card).padding(start = g * 2, end = if (value.isEmpty()) g * 2 else 0.dp),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                if (search) {
                    Text("⌕", style = s.bodyText(s.inkFaint))
                    Spacer(Modifier.width(g))
                }
                Box(Modifier.weight(1f)) {
                    if (value.isEmpty()) Text(placeholder, style = s.bodyText(s.inkFaint), maxLines = 1, overflow = TextOverflow.Ellipsis)
                    inner()
                }
                if (search && value.isNotEmpty()) TapTarget({ onValueChange("") }) { Text("✕", style = s.bodyText(s.inkFaint)) }
            }
        },
    )
}

/** A filter that is on or off: a pink chip in Nouveau, a Material FilterChip in Classique. */
@Composable
internal fun MusicFilter(label: String, selected: Boolean, onClick: () -> Unit) {
    if (musicNewLook) MusicChip(label, on = selected, onClick = onClick)
    else FilterChip(selected = selected, onClick = onClick, label = { Text(label, maxLines = 1) })
}

/**
 * A row's action (« Garder », « Retirer », « Ajouter »): in Nouveau a white pill ([primary]) or an outlined one; in
 * Classique a TextButton (a filled Button when [primary] and [classicFilled]).
 */
@Composable
internal fun MusicAction(label: String, onClick: () -> Unit, primary: Boolean = false, enabled: Boolean = true, classicFilled: Boolean = false) {
    if (!musicNewLook) {
        if (primary && classicFilled) Button(onClick = onClick, enabled = enabled) { Text(label) }
        else TextButton(onClick = onClick, enabled = enabled) { Text(label) }
        return
    }
    val s = LocalSectionStyle.current
    val g = s.base.grid
    val fg = when {
        !enabled -> s.inkFaint
        primary -> s.onAccent
        else -> s.ink
    }
    TapTarget(
        onClick, enabled = enabled, shape = s.pillShape,
        visual = Modifier.clip(s.pillShape)
            .then(if (primary && enabled) Modifier.background(s.accent) else Modifier.border(s.base.outlineWidth, s.outline, s.pillShape))
            .padding(horizontal = g * 1.5f, vertical = g * 0.75f),
    ) {
        Text(label, style = TextStyle(fontFamily = s.base.body, fontSize = s.base.chipText, fontWeight = FontWeight.SemiBold, color = fg), maxLines = 1)
    }
}

/** A quiet text action (« Tous les titres », « Vider », « ← Résultats »): accent text in both looks. */
@Composable
internal fun MusicTextAction(label: String, onClick: () -> Unit, modifier: Modifier = Modifier, enabled: Boolean = true) {
    if (!musicNewLook) {
        TextButton(onClick = onClick, enabled = enabled, modifier = modifier) { Text(label) }
        return
    }
    val s = LocalSectionStyle.current
    Text(
        label,
        style = TextStyle(fontFamily = s.base.body, fontSize = s.base.chipText, fontWeight = FontWeight.SemiBold, color = if (enabled) s.accentInk else s.inkFaint),
        modifier = modifier.heightIn(min = 48.dp).clip(s.pillShape).clickable(enabled = enabled, onClick = onClick).wrapContentHeight().padding(horizontal = s.base.grid),
    )
}

/** « MEILLEUR RÉSULTAT », « TITRES »: letter-spaced small capitals. */
@Composable
internal fun MusicKicker(text: String, modifier: Modifier = Modifier) {
    if (!musicNewLook) {
        Text(text, fontSize = 11.sp, fontWeight = FontWeight.Bold, color = MusicInk.textFaint, modifier = modifier.padding(start = 12.dp, top = 12.dp, bottom = 4.dp))
        return
    }
    val s = LocalSectionStyle.current
    val g = s.base.grid
    Text(
        text.uppercase(),
        style = TextStyle(fontFamily = s.base.body, fontSize = 12.sp, fontWeight = FontWeight.Bold, letterSpacing = 0.12.em, color = s.inkFaint),
        modifier = modifier.padding(start = g * 2, top = g * 2.5f, bottom = g),
    )
}

/** A line of explanation or state under a panel's header. */
@Composable
internal fun MusicNote(text: String, modifier: Modifier = Modifier, alert: Boolean = false) {
    if (!musicNewLook) {
        Text(text, fontSize = 12.sp, color = if (alert) MusicInk.accent else MusicInk.textMuted, modifier = modifier)
        return
    }
    val s = LocalSectionStyle.current
    Text(text, style = TextStyle(fontFamily = s.base.body, fontSize = s.base.smallSize, color = if (alert) s.accentInk else s.inkMuted), modifier = modifier)
}

/** A title + a small line under it, for rows (a track, an album, a zone). */
@Composable
internal fun MusicTwoLines(title: String, sub: String?, modifier: Modifier = Modifier, bold: Boolean = false, subAccent: Boolean = false, subLines: Int = 1) {
    if (!musicNewLook) {
        Column(modifier) {
            Text(title, maxLines = 1, overflow = TextOverflow.Ellipsis, fontWeight = if (bold) FontWeight.Bold else null)
            sub?.let { Text(it, fontSize = 11.sp, color = if (subAccent) MusicInk.accent else MusicInk.textMuted, maxLines = subLines, overflow = TextOverflow.Ellipsis) }
        }
        return
    }
    val s = LocalSectionStyle.current
    Column(modifier) {
        Text(
            title, maxLines = 1, overflow = TextOverflow.Ellipsis,
            style = TextStyle(fontFamily = s.base.body, fontSize = s.base.bodySize, fontWeight = if (bold) FontWeight.SemiBold else FontWeight.Normal, color = s.ink),
        )
        sub?.let {
            Text(
                it, maxLines = subLines, overflow = TextOverflow.Ellipsis,
                style = TextStyle(fontFamily = s.base.body, fontSize = s.base.smallSize, color = if (subAccent) s.accentInk else s.inkMuted),
            )
        }
    }
}

/** An artist without a picture: a round badge with the initial (a gradient picked by the name in Nouveau). */
@Composable
internal fun MusicArtistBadge(name: String, size: Dp) {
    if (!musicNewLook) {
        Box(Modifier.size(size).clip(CircleShape).background(MusicInk.surface3), contentAlignment = Alignment.Center) {
            Text(name.trim().take(1).uppercase(), fontSize = (size.value * 0.4f).sp, fontWeight = FontWeight.Bold, color = MusicInk.accent)
        }
        return
    }
    val colors = MusicAlbumGradients[Math.floorMod(name.hashCode(), MusicAlbumGradients.size)]
    Box(Modifier.size(size).clip(CircleShape).background(Brush.linearGradient(colors)), contentAlignment = Alignment.Center) {
        Text(name.trim().take(1).uppercase(), fontSize = (size.value * 0.4f).sp, fontWeight = FontWeight.Bold, color = androidx.compose.ui.graphics.Color.White)
    }
}
