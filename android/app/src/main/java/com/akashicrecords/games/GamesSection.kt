package com.akashicrecords.games

import android.widget.Toast
import androidx.activity.compose.BackHandler
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.ui.graphics.Color
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.akashicrecords.HomeIcons
import com.akashicrecords.Palette
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.data.Modules

// A game of the Jeux section. [key] = its tab key ("Jeux.<key>" in the modules, the tab of its home-screen icon).
// [pinRes]: its home-screen icon (HomeIcons builds the icon from this entry: label, colour, glyph).
data class Game(val key: String, val label: String, val description: String, val glyphRes: Int, val color: Long, val homeIconId: String, val pinRes: Int = 0)

// Profile slot only (never listed, switched or pinned elsewhere): the Ladder (ladder/LadderScreen.kt).
private val SLOT_GAMES = listOf(
    Game("Ladder", "Échelle", "Une image qui évolue, palier après palier", com.akashicrecords.R.drawable.g_white_art, 0xFFF0A35E, ""),
)

val GAMES = listOf(
    Game("Crosswords", "Mots croisés", "Grilles de 7 à 9 cases, ou importées (.ipuz)", com.akashicrecords.R.drawable.g_white_crossword, 0xFF3CB6C9, "pin_crossword",
        com.akashicrecords.R.drawable.pin_crossword),
    // Phone only, never in a profile slot (Modules.SLOT_OFF): rereading your own poems (games/vers). No home icon yet.
    Game("Vers", "Vers manquant", "Retrouve le vers caché de tes poèmes", com.akashicrecords.R.drawable.g_white_poetry, 0xFF6F7FC8, ""),
    // The learning games (games/learn), on one spaced-repetition engine; phone only, never in a profile slot either.
    Game("Mots", "Mots", "Tes mots et leurs définitions, à retenir", com.akashicrecords.R.drawable.g_white_book, 0xFF4F8A5B, ""),
    Game("Cuisine", "Cuisine", "Le vocabulaire de la cuisine, végétale et libanaise", com.akashicrecords.R.drawable.g_white_recipes, 0xFFC25621, ""),
    Game("Observations", "Mes observations", "De quelle œuvre parlais-tu ?", com.akashicrecords.R.drawable.g_white_search, 0xFFB0475A, ""),
)

// Plus → Jeux: every game in one place, each with a button to put its own icon on the home screen.
// [openGame]: the game to open at once (from its home-screen icon or widget); [openItem]: the grid to open in it.
@Composable
fun GamesSection(db: AkashicDatabase, disabled: Set<String>, openGame: String? = null, openItem: Int? = null) {
    var open by remember(openGame) { mutableStateOf(openGame?.takeIf { key -> GAMES.any { it.key == key } }) }
    when (open) {
        "Crosswords" -> com.akashicrecords.crossword.CrosswordSection(db, onExit = { open = null }, initialOpen = openItem.takeIf { openGame == "Crosswords" })
        "Vers" -> com.akashicrecords.games.vers.VersSection(db, onExit = { open = null })
        "Mots" -> com.akashicrecords.games.learn.MotsSection(db, onExit = { open = null })
        "Cuisine" -> com.akashicrecords.games.learn.CuisineSection(db, onExit = { open = null })
        "Observations" -> com.akashicrecords.games.learn.ObservationsSection(db, onExit = { open = null })
        "Ladder" -> if (com.akashicrecords.slot.ProfileSlot.active) com.akashicrecords.ladder.LadderSection(onExit = { open = null }) else GameList(disabled, onOpen = { open = it })
        else -> GameList(disabled, onOpen = { open = it })
    }
}

// The menu's colours: Nouveau = the games' own paper (CrosswordStyles, light or dark after « Thème »; the bottom bar
// follows, MainActivity.sectionBarStyles); Classique = the app's navy.
private class GameColors(val page: Color, val card: Color, val ink: Color, val muted: Color, val accent: Color)

@Composable
private fun gameColors(): GameColors {
    if (!com.akashicrecords.style.isNewLook()) return GameColors(Color.Transparent, Palette.Surface1, Palette.Text, Palette.TextMuted, Palette.Accent)
    val s = com.akashicrecords.style.rememberSectionStyle(com.akashicrecords.style.CrosswordStyles)
    return GameColors(s.page, s.card, s.ink, s.inkMuted, s.accentInk)
}

@Composable
private fun GameList(disabled: Set<String>, onOpen: (String) -> Unit) {
    val context = LocalContext.current
    val c = gameColors()
    val games = GAMES.filter { Modules.isEnabled(disabled, "Jeux", it.key) } +
        (if (com.akashicrecords.slot.ProfileSlot.active) SLOT_GAMES else emptyList())
    Column(Modifier.fillMaxSize().background(c.page).padding(16.dp)) {
        if (games.isEmpty()) Text("Tous les jeux sont désactivés dans les réglages.", color = c.muted)
        games.forEach { game ->
            Row(
                Modifier.fillMaxWidth().padding(bottom = 10.dp).clip(RoundedCornerShape(12.dp)).background(c.card)
                    .clickable { onOpen(game.key) }.padding(12.dp),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                // Same look as its home-screen icon: the white glyph on a colored circle (the pin_* layer-list itself
                // cannot be drawn by Compose).
                Box(Modifier.size(48.dp).clip(CircleShape).background(Color(game.color)), contentAlignment = Alignment.Center) {
                    Image(painterResource(game.glyphRes), contentDescription = null, modifier = Modifier.size(24.dp))
                }
                Spacer(Modifier.width(12.dp))
                Column(Modifier.weight(1f)) {
                    Text(game.label, fontSize = 17.sp, color = c.ink)
                    Text(game.description, fontSize = 12.sp, color = c.muted)
                }
                // Its own icon on the home screen (the launcher asks to confirm).
                HomeIcons.all.firstOrNull { it.id == game.homeIconId }?.let { icon ->
                    TextButton(onClick = {
                        if (!HomeIcons.pin(context, icon)) Toast.makeText(context, "Ce lanceur ne permet pas d'ajouter d'icône.", Toast.LENGTH_LONG).show()
                    }, modifier = Modifier.heightIn(min = 48.dp)) { Text("+ Icône", fontSize = 12.sp, color = c.accent) }
                }
            }
        }
    }
}
