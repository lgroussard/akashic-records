package com.akashicrecords.games

import android.widget.Toast
import androidx.activity.compose.BackHandler
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.ui.graphics.Color
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.akashicrecords.HomeIcons
import com.akashicrecords.Palette
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.data.ConfigStore
import com.akashicrecords.data.Modules
import com.akashicrecords.games.learn.LearnGameInfo
import com.akashicrecords.games.learn.LearnPicker

// A game of the Jeux section. [key] = its tab key ("Jeux.<key>" in the modules, the tab of its home-screen icon).
// [pinRes]: its home-screen icon (HomeIcons builds the icon from this entry: label, colour, glyph).
data class Game(val key: String, val label: String, val description: String, val glyphRes: Int, val color: Long, val homeIconId: String, val pinRes: Int = 0)

private const val DEVINETTES_KEY = "Devinettes"
private val DEVINETTES_GAME_KEYS = LearnGameInfo.values().map { it.moduleKey }.toSet()
private val DEVINETTES_GAME = Game(
    DEVINETTES_KEY,
    "Devinettes",
    "Mots, cuisine, observations et vers manquant",
    com.akashicrecords.R.drawable.g_white_search,
    0xFFB0475A,
    "",
)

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
    var open by remember(openGame) {
        mutableStateOf(openGame?.takeIf { key -> key == DEVINETTES_KEY || GAMES.any { it.key == key } })
    }
    var returnToDevinettes by remember(openGame) { mutableStateOf(false) }
    fun exitGame() {
        open = if (returnToDevinettes) DEVINETTES_KEY else null
        returnToDevinettes = false
    }
    when (open) {
        DEVINETTES_KEY -> DevinettesMenu(
            disabled = disabled,
            onExit = { open = null },
            onOpen = { key -> returnToDevinettes = true; open = key },
        )
        "Crosswords" -> com.akashicrecords.crossword.CrosswordSection(db, onExit = ::exitGame, initialOpen = openItem.takeIf { openGame == "Crosswords" })
        "Vers" -> com.akashicrecords.games.vers.VersSection(db, onExit = ::exitGame)
        "Mots" -> com.akashicrecords.games.learn.MotsSection(db, onExit = ::exitGame)
        "Cuisine" -> com.akashicrecords.games.learn.CuisineSection(db, onExit = ::exitGame)
        "Observations" -> com.akashicrecords.games.learn.ObservationsSection(db, onExit = ::exitGame)
        "Ladder" -> if (com.akashicrecords.slot.ProfileSlot.active) com.akashicrecords.ladder.LadderSection(onExit = ::exitGame) else GameList(disabled, onOpen = { open = it })
        else -> GameList(disabled, onOpen = { key ->
            returnToDevinettes = false
            open = key
        })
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
    val available = GAMES.filter { Modules.isEnabled(disabled, "Jeux", it.key) }
    val games = available.filterNot { it.key in DEVINETTES_GAME_KEYS } +
        (if (available.any { it.key in DEVINETTES_GAME_KEYS }) listOf(DEVINETTES_GAME) else emptyList()) +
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

@Composable
private fun DevinettesMenu(disabled: Set<String>, onExit: () -> Unit, onOpen: (String) -> Unit) {
        val c = gameColors()
        var editGame by remember { mutableStateOf<LearnGameInfo?>(null) }
        val games = GAMES.filter {
            it.key in DEVINETTES_GAME_KEYS && Modules.isEnabled(disabled, "Jeux", it.key)
        }
        Column(Modifier.fillMaxSize().background(c.page).padding(16.dp)) {
            TextButton(onClick = onExit) { Text("‹ Jeux", color = c.accent) }
            Text("Devinettes", fontSize = 26.sp, color = c.ink)
            Text("Choisis un jeu ou modifie ses réglages.", fontSize = 13.sp, color = c.muted)
            Spacer(Modifier.height(12.dp))
            games.forEach { game ->
                Row(
                    Modifier.fillMaxWidth().padding(bottom = 10.dp).clip(RoundedCornerShape(12.dp))
                        .background(c.card).padding(12.dp),
                    verticalAlignment = Alignment.CenterVertically,
                ) {
                    Row(
                        Modifier.weight(1f).clickable { onOpen(game.key) }.padding(end = 8.dp),
                        verticalAlignment = Alignment.CenterVertically,
                    ) {
                        Box(Modifier.size(44.dp).clip(CircleShape).background(Color(game.color)), contentAlignment = Alignment.Center) {
                            Image(painterResource(game.glyphRes), contentDescription = null, modifier = Modifier.size(22.dp))
                        }
                        Spacer(Modifier.width(10.dp))
                        Column {
                            Text(game.label, fontSize = 16.sp, color = c.ink)
                            Text(game.description, fontSize = 11.sp, color = c.muted)
                        }
                    }
                    val info = LearnGameInfo.values().first { it.moduleKey == game.key }
                    TextButton(onClick = { editGame = info }, modifier = Modifier.heightIn(min = 48.dp)) {
                        Text("Réglages", fontSize = 12.sp, color = c.accent)
                    }
                }
            }
        }
        editGame?.let { game ->
            LearnGameQuickSettings(game = game, onDismiss = { editGame = null })
        }
}

@Composable
private fun LearnGameQuickSettings(game: LearnGameInfo, onDismiss: () -> Unit) {
    val context = LocalContext.current
    val config = remember { ConfigStore(context) }
    var amount by remember(game.game) { mutableStateOf(config.learnNewPerDay(game.game).toString()) }
    var repeatCorrect by remember(game.game) { mutableStateOf(config.learnRepeatCorrect(game.game)) }
    val amountValue = amount.toIntOrNull()?.takeIf { it in 0..LearnPicker.MAX_NEW_PER_DAY }

    AlertDialog(
        onDismissRequest = onDismiss,
        title = { Text("Réglages · ${game.label}") },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                Text("Nouveaux éléments par jour")
                OutlinedTextField(
                    value = amount,
                    onValueChange = { value ->
                        if (value.length <= LearnPicker.MAX_NEW_PER_DAY.toString().length && value.all(Char::isDigit)) {
                            amount = value
                        }
                    },
                    label = { Text("De 0 à ${LearnPicker.MAX_NEW_PER_DAY}") },
                    singleLine = true,
                    keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Number),
                )
                Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                    Text("Revoir les réussis", modifier = Modifier.weight(1f))
                    Switch(checked = repeatCorrect, onCheckedChange = { repeatCorrect = it })
                }
            }
        },
        confirmButton = {
            TextButton(
                enabled = amountValue != null,
                onClick = {
                    amountValue?.let { config.saveLearnNewPerDay(game.game, it) }
                    config.saveLearnRepeatCorrect(game.game, repeatCorrect)
                    onDismiss()
                },
            ) { Text("Enregistrer") }
        },
        dismissButton = { TextButton(onClick = onDismiss) { Text("Annuler") } },
    )
}
