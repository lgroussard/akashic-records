package com.akashicrecords.reading

import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.layout.wrapContentHeight
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import com.akashicrecords.style.LocalSectionStyle
import com.akashicrecords.style.MIN_TOUCH

// Lecture → Jeux « Mots »: a word long-pressed in the book can be added to « Mes mots », its definition prefilled from
// the crossword's dictionary and its source « Lecture : <titre> » (games/learn). The action sits in the reader's bar
// (Nouveau: next to « Passages »; Classique: « + Mot » in the top bar), never over the text.

/** « Ajouter « mot » à mes mots », in the bottom bar of the new look, beside « Passages ». */
@Composable
internal fun ReaderAddWordChip(word: String, onClick: () -> Unit) {
    val s = LocalSectionStyle.current
    Text(
        "+ « $word » à mes mots",
        style = TextStyle(fontFamily = s.base.body, fontSize = s.base.chipText, fontWeight = FontWeight.SemiBold, color = s.ink),
        maxLines = 1, overflow = TextOverflow.Ellipsis,
        modifier = Modifier.padding(start = s.base.grid).widthIn(max = 220.dp).heightIn(min = MIN_TOUCH).clickable(onClick = onClick).wrapContentHeight()
            .clip(RoundedCornerShape(s.base.grid)).background(s.accentSoft).padding(horizontal = s.base.grid * 1.5f, vertical = s.base.grid * 0.875f),
    )
}

/** The word as it goes into « Mes mots »: a capital only at the start of a sentence goes; « l'… », « d'… » go too. */
internal fun wordToKeep(selected: String): String {
    val w = selected.trim().trim('’', '\'', '-')
    val bare = Regex("^(?:[lLdDjJmMnNsStTcCqQ]|[qQ]u)['’]").replace(w, "")
    return if (bare.length > 1 && bare[0].isUpperCase() && bare.drop(1).all { !it.isUpperCase() }) bare.replaceFirstChar { it.lowercase() } else bare
}
