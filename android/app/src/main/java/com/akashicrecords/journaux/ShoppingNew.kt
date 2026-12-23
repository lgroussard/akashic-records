package com.akashicrecords.journaux

import androidx.activity.compose.BackHandler
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.combinedClickable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.BasicTextField
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.Text
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.shadow
import androidx.compose.ui.graphics.Shape
import androidx.compose.ui.graphics.SolidColor
import androidx.compose.ui.text.SpanStyle
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.buildAnnotatedString
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.KeyboardCapitalization
import androidx.compose.ui.text.style.TextDecoration
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.text.withStyle
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.em
import androidx.compose.ui.unit.sp
import com.akashicrecords.data.Recipe
import com.akashicrecords.data.ShoppingItem
import com.akashicrecords.style.*
import kotlin.math.roundToInt

// The shopping list in the new look (« Style de l'app » = Nouveau; Classique = the screens in ShoppingList.kt), the
// « Marché » personality (CoursesStyles.kt): a market slate at the head with the title in chalk and the tomato
// « ＋ Depuis des recettes », the add field under it, « À prendre » and « Dans le panier » as two cards of lines
// (amount in tomato, the recipe(s) it comes from underneath; a touch anywhere on the line ticks it), « Retirer les
// cochés », « Vider la liste » (confirmed by the caller). Same state and actions as the classic list: ShoppingList
// owns them and hands them here.

@Composable
internal fun ShoppingListNew(
    todo: List<ShoppingItem>,
    done: List<ShoppingItem>,
    manual: String,
    onManual: (String) -> Unit,
    onAddManual: () -> Unit,
    onToggle: (ShoppingItem) -> Unit,
    onEdit: (ShoppingItem) -> Unit,
    onPick: () -> Unit,
    onBack: () -> Unit,
    onRemoveDone: () -> Unit,
    onClear: () -> Unit,
) = ProvideSectionStyle(CoursesStyles) {
    com.akashicrecords.TintBottomBar(CoursesStyles)
    val s = LocalSectionStyle.current
    val g = s.base.grid
    Column(Modifier.fillMaxSize().background(s.page)) {
        Slate(
            back = "‹ Recettes",
            onBack = onBack,
            title = "Courses",
            subtitle = "${todo.size} à prendre · ${done.size} dans le panier",
        ) { PillButton("＋ Depuis des recettes", onPick) }
        Row(
            Modifier.fillMaxWidth().padding(start = g * 2, end = g * 2, top = g * 1.75f, bottom = g / 4),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            AddArticleField(manual, onManual, onAddManual, Modifier.weight(1f))
            Spacer(Modifier.width(g))
            Box(
                Modifier.size(s.base.buttonHeight).clip(CircleShape).background(s.chip)
                    .clickable(enabled = manual.isNotBlank(), onClick = onAddManual),
                contentAlignment = Alignment.Center,
            ) {
                Text("+", style = TextStyle(fontFamily = s.base.body, fontSize = 22.sp, color = if (manual.isNotBlank()) s.accentInk else s.chipInk))
            }
        }
        // No item keys on purpose (as the classic list): a ticked line moves to the other card, and a keyed list would
        // scroll after it. Without keys the view stays where the user was reading.
        LazyColumn(Modifier.fillMaxWidth().weight(1f), contentPadding = PaddingValues(bottom = g * 2)) {
            if (todo.isEmpty() && done.isEmpty()) item {
                Text(
                    "Liste vide. « ＋ Depuis des recettes » la remplit avec les ingrédients des recettes choisies.",
                    style = s.bodyText(s.inkMuted),
                    modifier = Modifier.padding(horizontal = s.base.gutter, vertical = g * 2),
                )
            }
            if (todo.isNotEmpty()) {
                // By aisle, as the shop is walked: one card per aisle once there are two.
                val aisles = ShoppingAisles.group(todo) { it.Name }
                for ((aisle, lines) in aisles) {
                    item { GroupHeader(if (aisles.size > 1) aisle else "À prendre") }
                    itemsIndexed(lines) { i, it -> CardSegment(i, lines.size) { ItemLine(it, onEdit = { onEdit(it) }) { onToggle(it) } } }
                }
            }
            if (done.isNotEmpty()) {
                item {
                    GroupHeader("Dans le panier (${done.size})") {
                        TextAction("Retirer les cochés", onRemoveDone, size = s.base.chipText)
                    }
                }
                itemsIndexed(done) { i, it -> CardSegment(i, done.size) { ItemLine(it, onEdit = { onEdit(it) }) { onToggle(it) } } }
            }
            if (todo.isNotEmpty() || done.isNotEmpty()) item { Column {
                Text(
                    SHOPPING_EDIT_HINT, style = TextStyle(fontFamily = s.base.body, fontSize = s.base.smallSize, color = s.inkMuted),
                    modifier = Modifier.padding(start = s.base.gutter, end = s.base.gutter, top = g * 1.5f),
                )
                TextAction(
                    "🗑 Vider la liste", onClear, color = s.inkMuted, size = s.base.chipText,
                    modifier = Modifier.padding(start = s.base.gutter - g, top = g),
                )
            } }
        }
    }
}

/** The market slate at the head: a small way back, the title in chalk with a line under it, the main action. */
@Composable
private fun Slate(back: String, onBack: () -> Unit, title: String, subtitle: String, action: @Composable () -> Unit) {
    val s = LocalSectionStyle.current
    val g = s.base.grid
    Column(
        Modifier.fillMaxWidth().background(s.deep)
            .padding(start = s.base.gutter, end = g * 2.5f, top = g * 1.75f, bottom = g * 2.25f),
    ) {
        Text(
            back,
            style = TextStyle(fontFamily = s.base.body, fontSize = s.base.chipText, color = s.deepMuted),
            modifier = Modifier.heightIn(min = MIN_TOUCH).clip(s.pillShape).clickable(onClick = onBack).wrapContentHeight().padding(horizontal = 2.dp),
        )
        Row(verticalAlignment = Alignment.Bottom) {
            Column(Modifier.weight(1f).padding(end = g * 1.25f)) {
                Text(title, style = s.displayText(s.base.titleSize, color = s.deepInk).copy(lineHeight = 34.sp))
                Text(
                    subtitle,
                    style = TextStyle(fontFamily = s.base.body, fontSize = s.base.chipText, color = s.deepMuted),
                    modifier = Modifier.padding(top = g / 2),
                )
            }
            action()
        }
    }
}

@Composable
private fun GroupHeader(text: String, trailing: @Composable () -> Unit = {}) {
    val s = LocalSectionStyle.current
    val g = s.base.grid
    Row(
        Modifier.fillMaxWidth().padding(start = s.base.gutter, end = s.base.gutter - g, top = g * 2, bottom = g),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Text(
            text.uppercase(),
            style = TextStyle(fontFamily = s.base.body, fontSize = 12.sp, fontWeight = FontWeight.Bold, letterSpacing = 0.12.em, color = s.inkMuted),
            modifier = Modifier.weight(1f),
        )
        trailing()
    }
}

/**
 * One line of a card made of several list items: the first rounds the top corners, the last the bottom ones, a
 * divider between lines (one card on screen, while each line stays its own lazy item).
 */
@Composable
private fun CardSegment(index: Int, count: Int, content: @Composable () -> Unit) {
    val s = LocalSectionStyle.current
    val r = s.base.cardRadius
    val shape: Shape = RoundedCornerShape(
        topStart = if (index == 0) r else 0.dp, topEnd = if (index == 0) r else 0.dp,
        bottomStart = if (index == count - 1) r else 0.dp, bottomEnd = if (index == count - 1) r else 0.dp,
    )
    Column(
        Modifier.fillMaxWidth().padding(horizontal = s.base.grid * 2)
            .shadow(if (count == 1) s.base.cardShadow else 0.dp, shape, clip = false)
            .clip(shape).background(s.card),
    ) {
        if (index > 0) Box(Modifier.fillMaxWidth().height(1.dp).background(s.divider))
        content()
    }
}

/** The round tick: an empty ring, or filled leaf green with a ✓. */
@Composable
private fun Tick(on: Boolean) {
    val s = LocalSectionStyle.current
    Box(
        Modifier.size(24.dp).clip(CircleShape)
            .then(if (on) Modifier.background(s.mark) else Modifier.border(2.dp, s.inkFaint, CircleShape)),
        contentAlignment = Alignment.Center,
    ) {
        if (on) Text("✓", style = TextStyle(fontFamily = s.base.body, fontSize = 14.sp, fontWeight = FontWeight.Bold, color = s.deepLight))
    }
}

/** "400 g" of « 400 g de lentilles vertes »: the amount alone (the « de » dropped), or null for a bare name. */
private fun amountOf(item: ShoppingItem): String? {
    if (item.Quantity == null) return null
    val full = ShoppingParser.display(item.Name, item.Quantity, item.Unit)
    if (!full.endsWith(item.Name)) return null
    return full.removeSuffix(item.Name).trimEnd().removeSuffix("d'").removeSuffix(" de").trim().ifEmpty { null }
}

@OptIn(androidx.compose.foundation.ExperimentalFoundationApi::class)
@Composable
private fun ItemLine(item: ShoppingItem, onEdit: () -> Unit, onToggle: () -> Unit) {
    val s = LocalSectionStyle.current
    val g = s.base.grid
    Row(
        // A touch ticks; a long press opens the line (change it, take it off).
        Modifier.fillMaxWidth().combinedClickable(onClick = onToggle, onLongClick = onEdit).padding(horizontal = g * 2, vertical = g * 1.25f),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Tick(item.IsDone)
        Spacer(Modifier.width(g * 1.75f))
        Column(Modifier.weight(1f)) {
            val amount = amountOf(item)
            val lineColor = if (item.IsDone) s.inkFaint else s.ink
            Text(
                buildAnnotatedString {
                    if (amount != null) {
                        withStyle(SpanStyle(fontWeight = FontWeight.SemiBold, color = if (item.IsDone) s.inkFaint else s.accentInk)) { append(amount) }
                        append(" ")
                        append(item.Name)
                    } else {
                        append(ShoppingParser.display(item.Name, item.Quantity, item.Unit))
                    }
                },
                style = TextStyle(
                    fontFamily = s.base.body, fontSize = 16.sp, color = lineColor,
                    textDecoration = if (item.IsDone) TextDecoration.LineThrough else null,
                ),
            )
            if (item.Source.isNotBlank()) {
                Text(
                    item.Source,
                    style = TextStyle(fontFamily = s.base.body, fontSize = s.base.smallSize, color = s.inkFaint),
                    maxLines = 1, overflow = TextOverflow.Ellipsis,
                    modifier = Modifier.padding(top = 1.dp),
                )
            }
        }
    }
}

@Composable
private fun AddArticleField(value: String, onValueChange: (String) -> Unit, onDone: () -> Unit, modifier: Modifier) {
    val s = LocalSectionStyle.current
    BasicTextField(
        value = value,
        onValueChange = onValueChange,
        singleLine = true,
        textStyle = s.bodyText(),
        cursorBrush = SolidColor(s.accentInk),
        keyboardOptions = KeyboardOptions(capitalization = KeyboardCapitalization.Sentences, imeAction = ImeAction.Done),
        keyboardActions = KeyboardActions(onDone = { onDone() }),
        modifier = modifier,
        decorationBox = { inner ->
            Box(
                Modifier.fillMaxWidth().height(s.base.buttonHeight)
                    .shadow(s.base.cardShadow, s.pillShape, clip = false)
                    .styleOutline(s, s.pillShape)
                    .clip(s.pillShape).background(s.card)
                    .padding(horizontal = s.base.grid * 2),
                contentAlignment = Alignment.CenterStart,
            ) {
                if (value.isEmpty()) Text("Ajouter un article… (ex. « 2 citrons »)", style = s.bodyText(s.inkFaint), maxLines = 1, overflow = TextOverflow.Ellipsis)
                inner()
            }
        },
    )
}

/** − value + with round tinted buttons. */
@Composable
private fun RoundStepper(value: Int, min: Int, onChange: (Int) -> Unit) {
    val s = LocalSectionStyle.current
    val g = s.base.grid
    @Composable
    fun button(label: String, enabled: Boolean, onClick: () -> Unit) = TapTarget(onClick, enabled = enabled, visual = Modifier.size(g * 4).background(s.chip)) {
        Text(label, style = TextStyle(fontFamily = s.base.body, fontSize = 16.sp, fontWeight = FontWeight.SemiBold, color = if (enabled) s.ink else s.inkFaint))
    }
    Row(verticalAlignment = Alignment.CenterVertically) {
        button("−", value > min) { onChange(value - 1) }
        Text(
            value.toString(),
            style = TextStyle(fontFamily = s.base.body, fontSize = 16.sp, fontWeight = FontWeight.Bold, color = s.ink),
            modifier = Modifier.widthIn(min = g * 3.5f).padding(horizontal = g / 2),
            textAlign = androidx.compose.ui.text.style.TextAlign.Center,
        )
        button("+", value < 99) { onChange(value + 1) }
    }
}

// Pick the recipes to shop for (same rules as the classic picker): « Personnes » for all of them, « Repas » per ticked
// recipe, starting at one (quantities × people × meals ÷ portions); the factor is shown. A recipe that does not say its portions
// goes in unchanged.
@Composable
internal fun RecipePickerNew(recipes: List<Recipe>, onBack: () -> Unit, onAdd: (List<Pair<Recipe, Double>>) -> Unit) {
    BackHandler(onBack = onBack)
    var people by rememberSaveable { mutableStateOf(1) }
    // Recipe id -> meals wanted, for the ticked recipes.
    var meals by remember { mutableStateOf<Map<Int, Int>>(emptyMap()) }

    fun factorOf(r: Recipe): Double {
        val servings = servingsOf(r) ?: return 1.0
        // Applied once: the people to feed, times the meals, over the portions the recipe gives as written.
        return (meals[r.Id] ?: 1) * people / servings.toDouble()
    }

    com.akashicrecords.TintBottomBar(CoursesStyles)
    ProvideSectionStyle(CoursesStyles) {
        val s = LocalSectionStyle.current
        val g = s.base.grid
        Column(Modifier.fillMaxSize().background(s.page)) {
            Slate(
                back = "‹ Liste",
                onBack = onBack,
                title = "Depuis des recettes",
                subtitle = when (meals.size) {
                    0 -> "Aucune recette choisie"
                    1 -> "1 recette choisie"
                    else -> "${meals.size} recettes choisies"
                },
            ) {
                PillButton(
                    "Ajouter à la liste",
                    onClick = { onAdd(recipes.filter { it.Id in meals }.map { it to factorOf(it) }) },
                    enabled = meals.isNotEmpty(),
                )
            }
            LazyColumn(Modifier.fillMaxWidth().weight(1f), contentPadding = PaddingValues(top = g * 1.75f, bottom = g * 2)) {
                item {
                    Row(
                        Modifier.fillMaxWidth().padding(horizontal = g * 2).shadow(s.base.cardShadow, s.cardShape, clip = false)
                            .styleOutline(s, s.cardShape).clip(s.cardShape).background(s.card)
                            .padding(start = g * 2, end = g, top = g, bottom = g),
                        verticalAlignment = Alignment.CenterVertically,
                    ) {
                        Text("Personnes", style = s.bodyText(), modifier = Modifier.weight(1f))
                        RoundStepper(people, min = 1) { people = it }
                    }
                    Spacer(Modifier.height(g * 1.5f))
                }
                if (recipes.isEmpty()) item {
                    Text("Aucune recette dans le journal.", style = s.bodyText(s.inkMuted), modifier = Modifier.padding(horizontal = s.base.gutter, vertical = g))
                }
                itemsIndexed(recipes, key = { _, r -> r.Id }) { i, r ->
                    val servings = servingsOf(r)
                    val chosen = r.Id in meals
                    fun toggle() {
                        // One meal to start with, whatever « Personnes » says (it used to start at portions ÷ people, so the
                        // quantities depended on whether « Personnes » was set before or after ticking: counted twice).
                        meals = if (chosen) meals - r.Id else meals + (r.Id to 1)
                    }
                    CardSegment(i, recipes.size) {
                        Row(
                            Modifier.fillMaxWidth().clickable { toggle() }.padding(start = g * 2, end = g, top = g * 1.5f, bottom = g * 1.5f),
                            verticalAlignment = Alignment.CenterVertically,
                        ) {
                            Tick(chosen)
                            Spacer(Modifier.width(g * 1.75f))
                            Column(Modifier.weight(1f)) {
                                Text(RecipeVersions.fullTitle(r), style = s.displayText(18.sp), maxLines = 2, overflow = TextOverflow.Ellipsis)
                                Text(
                                    when {
                                        servings == null -> "Portions non indiquées : quantités de la recette, sans ajustement"
                                        chosen -> "Recette pour $servings portions · quantités × ${factorText(factorOf(r))}"
                                        else -> "Recette pour $servings portions"
                                    },
                                    style = TextStyle(fontFamily = s.base.body, fontSize = s.base.smallSize, color = s.inkMuted),
                                    modifier = Modifier.padding(top = 2.dp),
                                )
                            }
                            if (chosen && servings != null) {
                                Column(horizontalAlignment = Alignment.CenterHorizontally, modifier = Modifier.padding(start = g)) {
                                    Text("Repas", style = TextStyle(fontFamily = s.base.body, fontSize = 12.sp, color = s.inkFaint))
                                    RoundStepper(meals[r.Id] ?: 1, min = 1) { meals = meals + (r.Id to it) }
                                }
                            }
                        }
                    }
                }
            }
        }
    }
}
