package com.akashicrecords.crossword

import androidx.activity.compose.BackHandler
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextDecoration
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.em
import androidx.compose.ui.unit.sp

/** « Définitions »: every clue on its own full screen (it replaces the grid, nothing is drawn over it), Horizontal then
 *  Vertical; the finished ones greyed, the current one in bold; a tap goes back to the grid on that word. Both looks
 *  draw it, in their own colours. */
@Composable
internal fun ClueListScreen(
    state: CrosswordState, page: Color, ink: Color, muted: Color, onClose: () -> Unit,
    font: FontFamily = FontFamily.Default,
) {
    BackHandler(onBack = onClose)
    val current = state.clue
    Column(Modifier.fillMaxSize().background(page)) {
        Row(Modifier.fillMaxWidth().padding(horizontal = 4.dp), verticalAlignment = Alignment.CenterVertically) {
            Box(Modifier.heightIn(min = 48.dp).clickable(onClick = onClose).padding(horizontal = 12.dp), contentAlignment = Alignment.Center) {
                Text("‹ Grille", style = TextStyle(fontFamily = font, fontSize = 15.sp, fontWeight = FontWeight.SemiBold, color = muted))
            }
            Text("Définitions", style = TextStyle(fontFamily = font, fontSize = 18.sp, fontWeight = FontWeight.SemiBold, color = ink))
        }
        LazyColumn(Modifier.weight(1f).fillMaxWidth(), contentPadding = PaddingValues(horizontal = 16.dp, vertical = 4.dp)) {
            for ((label, across) in listOf("HORIZONTAL" to true, "VERTICAL" to false)) {
                item(key = label) {
                    Text(
                        label, style = TextStyle(fontFamily = font, fontSize = 13.sp, fontWeight = FontWeight.Black, letterSpacing = 0.12.em, color = ink),
                        modifier = Modifier.padding(top = 14.dp, bottom = 4.dp),
                    )
                }
                items(state.ordered.filter { it.across == across }, key = { "${it.across}-${it.number}-${it.row}-${it.col}" }) { c ->
                    val done = state.isDone(c)
                    Row(
                        Modifier.fillMaxWidth().heightIn(min = 48.dp).clickable { state.goTo(c); onClose() }.padding(vertical = 6.dp),
                        verticalAlignment = Alignment.CenterVertically,
                    ) {
                        Text(
                            "${c.number}", style = TextStyle(fontFamily = font, fontSize = 15.sp, fontWeight = FontWeight.Bold, color = if (done) muted else ink),
                            modifier = Modifier.width(34.dp),
                        )
                        Text(
                            "${c.text.ifBlank { "(sans définition)" }} (${c.length})",
                            style = TextStyle(
                                fontFamily = font, fontSize = 15.sp, lineHeight = 20.sp, color = if (done) muted else ink,
                                fontWeight = if (c == current) FontWeight.Bold else FontWeight.Normal,
                                textDecoration = if (done) TextDecoration.LineThrough else null,
                            ),
                            modifier = Modifier.weight(1f),
                        )
                    }
                }
            }
        }
    }
}
