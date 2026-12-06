package com.akashicrecords.look

import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.net.Uri
import androidx.activity.compose.BackHandler
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.PickVisualMediaRequest
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.navigationBars
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.statusBars
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.windowInsetsPadding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.RadioButton
import androidx.compose.material3.RadioButtonDefaults
import androidx.compose.material3.Slider
import androidx.compose.material3.SliderDefaults
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.toArgb
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.TextUnit
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.akashicrecords.Palette
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.data.Modules
import com.akashicrecords.style.LookColors
import com.akashicrecords.style.LookFonts
import com.akashicrecords.style.LookKeys
import com.akashicrecords.style.LookScope
import com.akashicrecords.style.LookScopes
import com.akashicrecords.style.LookTweaks
import com.akashicrecords.style.SectionStyle
import com.akashicrecords.style.isDarkStyle
import com.akashicrecords.style.isNewLook
import com.akashicrecords.style.tweaked
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

// « Personnalisation », the phone's editor (docs/look-tweaks/SPEC.md §6): entered from Réglages only (a list of
// sections, then that section with this panel docked in place of the bottom bar — the page above stays usable and shows
// the draft live). Tabs Couleurs (in the theme in use: « en clair » / « en sombre »), Écriture (title font, text size),
// Formes (buttons, card corners); « Appliquer à », Annuler / Garder, « Revenir à l'origine pour cette section ».

/** The editor's own colours: neutral, the same whatever section is being changed (purple = edit mode). */
private class EditorColors(dark: Boolean) {
    val bg = if (dark) Color(0xFF1E1B26) else Color(0xFFFFFFFF)
    val ink = if (dark) Color(0xFFEEEAF6) else Color(0xFF1F1B2E)
    val muted = if (dark) Color(0xFFB4AEC4) else Color(0xFF5C5670)
    val line = if (dark) Color(0xFF3A3448) else Color(0xFFE4E0EE)
    val purple = if (dark) Color(0xFFB7A6FF) else Color(0xFF5B3FD9)
    val onPurple = if (dark) Color(0xFF1E1B26) else Color(0xFFFFFFFF)
    val purpleSoft = if (dark) Color(0xFF2E2842) else Color(0xFFEEEAFD)
}

/** The section's set for the theme in use, with the stored rows and the draft applied (what the page shows now). */
private fun effectiveStyle(scope: LookScope, dark: Boolean): Pair<SectionStyle, SectionStyle> {
    val origin = if (dark) scope.styles.dark else scope.styles.light
    val v = LookTweaks.valuesFor(scope.name, dark)
    return origin to (if (v.isEmpty) origin else origin.tweaked(v))
}

/** The slim strip above the page while editing: « ✎ Édition » on the edited section's paper. */
@Composable
fun LookEditBadge(scopeName: String) {
    val scope = LookScopes.byName(scopeName) ?: return
    val dark = isDarkStyle()
    val c = EditorColors(dark)
    val page = effectiveStyle(scope, dark).second.page
    Row(
        Modifier.fillMaxWidth().background(page).windowInsetsPadding(WindowInsets.statusBars).padding(horizontal = 16.dp, vertical = 6.dp),
        horizontalArrangement = Arrangement.End,
    ) {
        Text(
            "✎ Édition",
            color = c.onPurple,
            fontSize = 13.sp,
            fontWeight = FontWeight.SemiBold,
            modifier = Modifier.clip(CircleShape).background(c.purple).padding(horizontal = 12.dp, vertical = 4.dp),
        )
    }
}

private enum class EditorTab(val label: String) { Couleurs("Couleurs"), Ecriture("Écriture"), Formes("Formes") }

/** The panel, docked at the bottom while [scopeName] is edited. */
@Composable
fun LookEditorPanel(db: AkashicDatabase, scopeName: String) {
    val scope = LookScopes.byName(scopeName) ?: run { LookTweaks.cancel(); return }
    val dark = isDarkStyle()
    val c = remember(dark) { EditorColors(dark) }
    val context = LocalContext.current
    val launcher = rememberCoroutineScope()
    var tab by remember { mutableStateOf(EditorTab.Couleurs) }
    var refusal by remember { mutableStateOf<String?>(null) }
    var picking by remember { mutableStateOf<String?>(null) } // the colour key whose free picker is open
    var saving by remember { mutableStateOf(false) }
    val draft = LookTweaks.draft ?: return
    val (origin, current) = effectiveStyle(scope, dark)
    val values = LookTweaks.valuesFor(scope.name, dark)
    val mode = LookKeys.mode(dark)
    val target = if (draft.toAll) LookKeys.ALL else scope.name
    val effective = LookTweaks.effectiveRows()
    val appWide = effective.filter { it.scope == LookKeys.ALL }

    BackHandler { LookTweaks.cancel() }

    fun setValue(key: String, value: String?) {
        val d = LookTweaks.draft ?: return
        LookTweaks.draft = d.copy(values = d.values + ((LookKeys.modeOf(key, dark) to key) to value))
    }

    /** A non-colour value: equal to the origin and nothing app-wide in the way → back to the origin (no row). */
    fun setPlain(key: String, value: String, originValue: String) {
        val inTheWay = !draft.toAll && appWide.any { it.key == key && it.mode == "" }
        setValue(key, if (value == originValue && !inTheWay) null else value)
    }

    /** True when [key] has a value at the level being written (what ↺ takes away). */
    fun isSet(key: String) = effective.any { it.scope == target && it.mode == LookKeys.modeOf(key, dark) && it.key == key }

    /** A colour, unless it breaks the refusal rule (§4): then the message, and the previous value stays. */
    fun tryColour(key: String, colour: Int) {
        val o = origin
        val page = if (key == LookKeys.PAGE) colour else (values.page ?: o.page.toArgb())
        val ink = if (key == LookKeys.INK) colour else (values.ink ?: o.ink.toArgb())
        val card = if (key == LookKeys.CARD) colour else (values.card ?: o.card.toArgb())
        val word = when (key) {
            LookKeys.PAGE -> if (!LookColors.inkPageOk(ink, page)) (if (LookColors.luminance(page) > LookColors.luminance(ink)) "plus claire" else "plus foncée") else null
            LookKeys.INK -> if (!LookColors.inkPageOk(ink, page) || LookColors.contrast(ink, card) < 4.5)
                (if (LookColors.luminance(ink) < LookColors.luminance(page)) "plus foncée" else "plus claire") else null
            LookKeys.CARD -> if (LookColors.contrast(ink, card) < 4.5) (if (LookColors.luminance(card) > LookColors.luminance(ink)) "plus claire" else "plus foncée") else null
            LookKeys.ACCENT -> if (!LookColors.accentOk(colour)) (if (LookColors.luminance(colour) > 0.18) "plus foncée" else "plus claire") else null
            else -> null
        }
        if (word != null) {
            refusal = "Pas assez lisible : choisis une couleur $word."
            return
        }
        refusal = null
        setValue(key, LookColors.hex(colour))
    }

    // « Prendre les couleurs d'une photo… »: the system photo picker, then §5 on a 64 px copy.
    val photo = rememberLauncherForActivityResult(ActivityResultContracts.PickVisualMedia()) { uri ->
        if (uri != null) launcher.launch {
            val colours = withContext(Dispatchers.Default) { photoPixels(context, uri)?.let { LookColors.fromPhoto(it, dark) } }
            if (colours == null) { refusal = "Cette image n'a pas pu être lue."; return@launch }
            val d = LookTweaks.draft ?: return@launch
            var map = d.values + ((mode to LookKeys.PAGE) to LookColors.hex(colours.page)) + ((mode to LookKeys.INK) to LookColors.hex(colours.ink))
            colours.accent?.let { map = map + ((mode to LookKeys.ACCENT) to LookColors.hex(it)) }
            // The cards stay readable under the new ink: back to the origin if they no longer are.
            val card = values.card ?: origin.card.toArgb()
            if (LookColors.contrast(colours.ink, card) < 4.5) map = map + ((mode to LookKeys.CARD) to LookColors.hex(colours.page))
            LookTweaks.draft = d.copy(values = map)
            refusal = null
        }
    }

    val maxHeight = (LocalConfiguration.current.screenHeightDp * 0.58f).dp
    Column(
        Modifier.fillMaxWidth()
            .clip(RoundedCornerShape(topStart = 20.dp, topEnd = 20.dp))
            .background(c.bg)
            .windowInsetsPadding(WindowInsets.navigationBars)
            .heightIn(max = maxHeight)
            .padding(horizontal = 16.dp),
    ) {
        Box(Modifier.align(Alignment.CenterHorizontally).padding(top = 8.dp).size(width = 36.dp, height = 4.dp).clip(CircleShape).background(c.line))
        Row(Modifier.fillMaxWidth().padding(top = 8.dp), verticalAlignment = Alignment.CenterVertically) {
            Column(Modifier.weight(1f)) {
                T("Tu personnalises", c.muted, 12.sp)
                T(scope.label, c.ink, 18.sp, FontWeight.Bold)
            }
            if (tab == EditorTab.Couleurs) T(if (dark) "en sombre" else "en clair", c.muted, 12.sp)
        }
        scope.hint?.let { T(it, c.muted, 12.sp, modifier = Modifier.padding(top = 2.dp)) }
        Row(Modifier.fillMaxWidth().padding(vertical = 8.dp), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
            EditorTab.entries.forEach { t ->
                val on = t == tab
                Box(
                    Modifier.heightIn(min = 40.dp).clip(RoundedCornerShape(10.dp)).background(if (on) c.purpleSoft else Color.Transparent)
                        .clickable { tab = t; picking = null }.padding(horizontal = 14.dp),
                    contentAlignment = Alignment.Center,
                ) { T(t.label, if (on) c.purple else c.ink, 14.sp, if (on) FontWeight.SemiBold else FontWeight.Normal) }
            }
        }
        refusal?.let { T("⚠ $it", c.ink, 13.sp, FontWeight.SemiBold, Modifier.padding(bottom = 6.dp)) }

        Column(Modifier.weight(1f, fill = false).verticalScroll(rememberScrollState())) {
            when (tab) {
                EditorTab.Couleurs -> {
                    Label("Couleurs de la section", c)
                    ColourRow("Fond de page", "le papier de la section", current.page, isSet(LookKeys.PAGE), picking == LookKeys.PAGE, c,
                        onOpen = { picking = if (picking == LookKeys.PAGE) null else LookKeys.PAGE }, onReset = { setValue(LookKeys.PAGE, null); refusal = null })
                    if (picking == LookKeys.PAGE) FreePicker(current.page, c) { tryColour(LookKeys.PAGE, it) }
                    ColourRow("Couleur principale", "boutons, puce choisie", current.accent, isSet(LookKeys.ACCENT), picking == LookKeys.ACCENT, c,
                        onOpen = { picking = if (picking == LookKeys.ACCENT) null else LookKeys.ACCENT }, onReset = { setValue(LookKeys.ACCENT, null); refusal = null })
                    Row(Modifier.padding(start = 4.dp, bottom = 8.dp), horizontalArrangement = Arrangement.spacedBy(8.dp), verticalAlignment = Alignment.CenterVertically) {
                        (if (dark) SUGGESTED_DARK else SUGGESTED_LIGHT).forEach { a ->
                            val chosen = current.accent.toArgb() == a
                            Box(
                                Modifier.size(40.dp).clip(CircleShape).border(if (chosen) 3.dp else 1.dp, if (chosen) c.purple else c.line, CircleShape)
                                    .padding(4.dp).clip(CircleShape).background(Color(a)).clickable { tryColour(LookKeys.ACCENT, a) },
                            )
                        }
                        Box(
                            Modifier.size(40.dp).clip(CircleShape).border(1.dp, c.purple, CircleShape).clickable { picking = LookKeys.ACCENT },
                            contentAlignment = Alignment.Center,
                        ) { T("+", c.purple, 18.sp, FontWeight.SemiBold) }
                    }
                    if (picking == LookKeys.ACCENT) FreePicker(current.accent, c) { tryColour(LookKeys.ACCENT, it) }
                    ColourRow("Encre (texte)", "reste lisible : l'app refuse un contraste trop faible", current.ink, isSet(LookKeys.INK), picking == LookKeys.INK, c,
                        onOpen = { picking = if (picking == LookKeys.INK) null else LookKeys.INK }, onReset = { setValue(LookKeys.INK, null); refusal = null })
                    if (picking == LookKeys.INK) FreePicker(current.ink, c) { tryColour(LookKeys.INK, it) }
                    ColourRow("Cartes", "cartes et champs", current.card, isSet(LookKeys.CARD), picking == LookKeys.CARD, c,
                        onOpen = { picking = if (picking == LookKeys.CARD) null else LookKeys.CARD }, onReset = { setValue(LookKeys.CARD, null); refusal = null })
                    if (picking == LookKeys.CARD) FreePicker(current.card, c) { tryColour(LookKeys.CARD, it) }
                    Box(
                        Modifier.fillMaxWidth().padding(vertical = 8.dp).heightIn(min = 48.dp).clip(RoundedCornerShape(12.dp))
                            .border(1.dp, c.purple, RoundedCornerShape(12.dp))
                            .clickable { photo.launch(PickVisualMediaRequest(ActivityResultContracts.PickVisualMedia.ImageOnly)) }
                            .padding(horizontal = 14.dp),
                        contentAlignment = Alignment.CenterStart,
                    ) { T("Prendre les couleurs d'une photo…", c.purple, 14.sp, FontWeight.SemiBold) }
                }
                EditorTab.Ecriture -> {
                    Label("Titres", c)
                    val originFont = LookFonts.nameOf(origin.display)
                    val currentFont = values.titleFont ?: originFont
                    LookKeys.FONTS.forEach { f ->
                        val on = f == currentFont
                        Row(
                            Modifier.fillMaxWidth().padding(vertical = 4.dp).heightIn(min = 56.dp).clip(RoundedCornerShape(12.dp))
                                .border(if (on) 2.dp else 1.dp, if (on) c.purple else c.line, RoundedCornerShape(12.dp))
                                .clickable { setPlain(LookKeys.TITLE_FONT, f, originFont) }
                                .padding(horizontal = 14.dp),
                            verticalAlignment = Alignment.CenterVertically,
                        ) {
                            Text(scope.title, color = c.ink, fontSize = 24.sp, fontFamily = LookFonts.family(f), maxLines = 1, overflow = TextOverflow.Ellipsis, modifier = Modifier.weight(1f))
                            Column(horizontalAlignment = Alignment.End) {
                                T(LookFonts.label(f), c.muted, 12.sp)
                                if (f == originFont) T("origine", c.muted, 12.sp)
                            }
                            if (on) T("  ✓", c.purple, 16.sp, FontWeight.Bold)
                        }
                    }
                    Spacer(Modifier.height(8.dp))
                    Label("Texte", c)
                    val scale = (values.textScale ?: 1.0).toFloat()
                    var live by remember(scale) { mutableStateOf(scale) }
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        T("A", c.ink, 13.sp)
                        Slider(
                            value = live, onValueChange = { live = it }, valueRange = 0.9f..1.3f, steps = 7,
                            onValueChangeFinished = { setPlain(LookKeys.TEXT_SCALE, LookKeys.scaleText(live.toDouble()), LookKeys.scaleText(1.0)) },
                            colors = sliderColors(c), modifier = Modifier.weight(1f).padding(horizontal = 8.dp),
                        )
                        T("A", c.ink, 22.sp)
                    }
                    T("${(live * 100).toInt()} %", c.muted, 12.sp)
                }
                EditorTab.Formes -> {
                    Label("Boutons et puces", c)
                    val currentShape = values.buttonShape ?: "pill"
                    Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                        LookKeys.SHAPES.forEach { sh ->
                            val on = sh == currentShape
                            val shape = LookFonts.corner(sh)?.let { RoundedCornerShape(it) } ?: CircleShape
                            Column(
                                Modifier.weight(1f).clip(RoundedCornerShape(12.dp))
                                    .border(if (on) 2.dp else 1.dp, if (on) c.purple else c.line, RoundedCornerShape(12.dp))
                                    .clickable { setPlain(LookKeys.BUTTON_SHAPE, sh, "pill") }.padding(10.dp),
                                horizontalAlignment = Alignment.CenterHorizontally,
                            ) {
                                Box(Modifier.fillMaxWidth().height(36.dp).clip(shape).background(current.accent), contentAlignment = Alignment.Center) {
                                    T("Ajouter", current.onAccent, 13.sp, FontWeight.SemiBold)
                                }
                                Spacer(Modifier.height(6.dp))
                                T(LookFonts.shapeLabel(sh), if (on) c.purple else c.ink, 13.sp)
                            }
                        }
                    }
                    Spacer(Modifier.height(12.dp))
                    Label("Coins des cartes", c)
                    val radius = values.cardRadius ?: origin.base.cardRadius.value.toInt()
                    var live by remember(radius) { mutableStateOf(radius.toFloat()) }
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        Box(Modifier.size(48.dp).clip(RoundedCornerShape(live.dp)).background(current.card).border(1.dp, c.line, RoundedCornerShape(live.dp)))
                        Slider(
                            value = live, onValueChange = { live = it }, valueRange = 0f..24f, steps = 23,
                            onValueChangeFinished = {
                                setPlain(LookKeys.CARD_RADIUS, live.toInt().toString(), origin.base.cardRadius.value.toInt().coerceIn(0, 24).toString())
                            },
                            colors = sliderColors(c), modifier = Modifier.weight(1f).padding(horizontal = 8.dp),
                        )
                        T("${live.toInt()} dp", c.muted, 12.sp)
                    }
                }
            }
        }

        // Apply to, and the way out.
        T("Appliquer à", c.muted, 12.sp, modifier = Modifier.padding(top = 8.dp))
        listOf(false to "${scope.label} seulement", true to "Toute l'app").forEach { (all, label) ->
            Row(
                Modifier.fillMaxWidth().heightIn(min = 40.dp).clickable { LookTweaks.draft = draft.copy(toAll = all) },
                verticalAlignment = Alignment.CenterVertically,
            ) {
                RadioButton(selected = draft.toAll == all, onClick = null, colors = RadioButtonDefaults.colors(selectedColor = c.purple, unselectedColor = c.muted))
                Spacer(Modifier.width(8.dp))
                T(label, c.ink, 14.sp)
            }
        }
        Row(Modifier.fillMaxWidth().padding(top = 6.dp), horizontalArrangement = Arrangement.spacedBy(10.dp)) {
            Box(
                Modifier.weight(1f).heightIn(min = 48.dp).clip(RoundedCornerShape(12.dp)).border(1.dp, c.line, RoundedCornerShape(12.dp))
                    .clickable(enabled = !saving) { LookTweaks.cancel() },
                contentAlignment = Alignment.Center,
            ) { T("Annuler", c.ink, 15.sp, FontWeight.SemiBold) }
            Box(
                Modifier.weight(1f).heightIn(min = 48.dp).clip(RoundedCornerShape(12.dp)).background(c.purple)
                    .clickable(enabled = !saving) {
                        saving = true
                        // Room's suspend calls leave the main thread by themselves.
                        launcher.launch(NonCancellable) {
                            runCatching { LookTweaks.keep(db) }.onFailure { refusal = "Pas pu enregistrer : ${it.message}" }
                            saving = false
                        }
                    },
                contentAlignment = Alignment.Center,
            ) { T("Garder", c.onPurple, 15.sp, FontWeight.SemiBold) }
        }
        Box(
            Modifier.fillMaxWidth().heightIn(min = 44.dp).clickable {
                LookTweaks.draft = draft.copy(values = emptyMap(), resetSection = true)
                refusal = null
                picking = null
            },
            contentAlignment = Alignment.Center,
        ) { T("Revenir à l'origine pour cette section", c.muted, 13.sp) }
    }
}

private val SUGGESTED_LIGHT = listOf(0xFFC25621, 0xFF5E6B2E, 0xFF8E3B5A, 0xFF2F6690, 0xFF8A5A2B).map { it.toInt() }
private val SUGGESTED_DARK = listOf(0xFFEE8E5E, 0xFFA8B86A, 0xFFD88AA8, 0xFF7FB2D9, 0xFFD2A26E).map { it.toInt() }

@Composable
private fun T(text: String, color: Color, size: TextUnit, weight: FontWeight = FontWeight.Normal, modifier: Modifier = Modifier) =
    Text(text, color = color, fontSize = size, fontWeight = weight, fontFamily = FontFamily.Default, modifier = modifier)

@Composable
private fun Label(text: String, c: EditorColors) =
    T(text.uppercase(), c.muted, 12.sp, FontWeight.SemiBold, Modifier.padding(top = 4.dp, bottom = 6.dp))

@Composable
private fun sliderColors(c: EditorColors) = SliderDefaults.colors(
    thumbColor = c.purple, activeTrackColor = c.purple, inactiveTrackColor = c.line,
    activeTickColor = c.onPurple, inactiveTickColor = c.muted,
)

@Composable
private fun ColourRow(
    title: String, subtitle: String, colour: Color, set: Boolean, open: Boolean, c: EditorColors,
    onOpen: () -> Unit, onReset: () -> Unit,
) {
    Row(Modifier.fillMaxWidth().heightIn(min = 56.dp).clickable(onClick = onOpen).padding(vertical = 4.dp), verticalAlignment = Alignment.CenterVertically) {
        Box(Modifier.size(36.dp).clip(RoundedCornerShape(10.dp)).background(colour).border(if (open) 2.dp else 1.dp, if (open) c.purple else c.line, RoundedCornerShape(10.dp)))
        Spacer(Modifier.width(12.dp))
        Column(Modifier.weight(1f)) {
            T(title, c.ink, 14.sp)
            T(if (set) "$subtitle · changée (${LookColors.hex(colour.toArgb())})" else "$subtitle · origine", c.muted, 12.sp)
        }
        // ↺: back to the origin for this colour.
        Box(
            Modifier.size(48.dp).clip(CircleShape).clickable(enabled = set, onClick = onReset),
            contentAlignment = Alignment.Center,
        ) { T("↺", if (set) c.purple else c.line, 20.sp, FontWeight.Bold) }
    }
}

/** A simple free colour picker: hue, saturation, lightness, a preview, « Prendre cette couleur ». */
@Composable
private fun FreePicker(start: Color, c: EditorColors, onPick: (Int) -> Unit) {
    val hsl = remember(start) { LookColors.toHsl(start.toArgb()) }
    var h by remember(start) { mutableStateOf(hsl.first.toFloat()) }
    var s by remember(start) { mutableStateOf(hsl.second.toFloat()) }
    var l by remember(start) { mutableStateOf(hsl.third.toFloat()) }
    val colour = LookColors.hsl(h.toDouble(), s.toDouble(), l.toDouble())
    Column(Modifier.fillMaxWidth().padding(start = 8.dp, bottom = 8.dp).clip(RoundedCornerShape(12.dp)).background(c.purpleSoft).padding(10.dp)) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            Box(Modifier.size(40.dp).clip(RoundedCornerShape(10.dp)).background(Color(colour)).border(1.dp, c.line, RoundedCornerShape(10.dp)))
            Spacer(Modifier.width(10.dp))
            T(LookColors.hex(colour), c.ink, 14.sp, modifier = Modifier.weight(1f))
            Box(
                Modifier.heightIn(min = 40.dp).clip(RoundedCornerShape(10.dp)).background(c.purple).clickable { onPick(colour) }.padding(horizontal = 12.dp),
                contentAlignment = Alignment.Center,
            ) { T("Prendre cette couleur", c.onPurple, 13.sp, FontWeight.SemiBold) }
        }
        PickerSlider("Teinte", h, 0f..359f, c) { h = it }
        PickerSlider("Couleur", s, 0f..1f, c) { s = it }
        PickerSlider("Clarté", l, 0f..1f, c) { l = it }
    }
}

@Composable
private fun PickerSlider(label: String, value: Float, range: ClosedFloatingPointRange<Float>, c: EditorColors, onChange: (Float) -> Unit) {
    Row(verticalAlignment = Alignment.CenterVertically) {
        T(label, c.ink, 12.sp, modifier = Modifier.width(64.dp))
        Slider(value = value, onValueChange = onChange, valueRange = range, colors = sliderColors(c), modifier = Modifier.weight(1f))
    }
}

/** The picked image as ~64 px wide ARGB pixels (§5), or null if it can't be read. */
private fun photoPixels(context: android.content.Context, uri: Uri): IntArray? = runCatching {
    val bounds = BitmapFactory.Options().apply { inJustDecodeBounds = true }
    context.contentResolver.openInputStream(uri)?.use { BitmapFactory.decodeStream(it, null, bounds) }
    if (bounds.outWidth <= 0 || bounds.outHeight <= 0) return null
    var sample = 1
    while (bounds.outWidth / (sample * 2) >= 128) sample *= 2
    val opts = BitmapFactory.Options().apply { inSampleSize = sample }
    val full = context.contentResolver.openInputStream(uri)?.use { BitmapFactory.decodeStream(it, null, opts) } ?: return null
    val w = 64
    val h = (full.height * w / full.width).coerceAtLeast(1)
    val small = Bitmap.createScaledBitmap(full, w, h, true)
    val px = IntArray(w * h)
    small.getPixels(px, 0, w, 0, 0, w, h)
    if (small !== full) small.recycle()
    full.recycle()
    px
}.getOrNull()

// ---- Réglages

/**
 * The « Personnalisation » block of Réglages (Nouveau only; never in a profile slot): « N sections changées ·
 * Modifier… » → the list of sections → [onEdit] with the chosen scope; « Tout remettre à l'origine » after a confirm.
 */
@Composable
fun LookSettingsBlock(db: AkashicDatabase, disabled: Set<String>, onEdit: (String) -> Unit) {
    if (!isNewLook() || com.akashicrecords.slot.ProfileSlot.active) return
    val scope = rememberCoroutineScope()
    var choosing by remember { mutableStateOf(false) }
    var confirmReset by remember { mutableStateOf(false) }
    val rows = LookTweaks.rows
    val n = LookTweaks.changedSections()
    val summary = buildString {
        append(when (n) { 0 -> "Aucune section changée"; 1 -> "1 section changée"; else -> "$n sections changées" })
        if (LookTweaks.hasAppWide()) append(" + toute l'app")
    }
    Text("Personnalisation", fontSize = 15.sp, color = Palette.Text)
    Text("Couleurs, écriture et formes du style Nouveau, pour une section ou toute l'app.", fontSize = 12.sp, color = Palette.TextMuted)
    Row(
        Modifier.fillMaxWidth().heightIn(min = 48.dp).clickable { choosing = true },
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Text("$summary · ", fontSize = 14.sp, color = Palette.Text)
        Text("Modifier…", fontSize = 14.sp, color = Palette.Accent, fontWeight = FontWeight.SemiBold)
    }
    if (rows.isNotEmpty()) TextButton(onClick = { confirmReset = true }) { Text("Tout remettre à l'origine") }

    if (choosing) {
        val shown = LookScopes.all.filter { s ->
            s.section != null && Modules.isEnabled(disabled, s.section) && (s.tab == null || Modules.isEnabled(disabled, s.section, s.tab))
        }
        AlertDialog(
            onDismissRequest = { choosing = false },
            title = { Text("Personnaliser une section") },
            text = {
                Column(Modifier.verticalScroll(rememberScrollState())) {
                    shown.forEach { s ->
                        val changed = rows.any { it.scope == s.name }
                        Row(
                            Modifier.fillMaxWidth().heightIn(min = 48.dp).clickable { choosing = false; onEdit(s.name) },
                            verticalAlignment = Alignment.CenterVertically,
                        ) {
                            Text(s.label, fontSize = 15.sp, color = Palette.Text, modifier = Modifier.weight(1f))
                            if (changed) Text("changée", fontSize = 12.sp, color = Palette.TextMuted)
                        }
                    }
                }
            },
            confirmButton = { TextButton(onClick = { choosing = false }) { Text("Fermer") } },
        )
    }
    if (confirmReset) {
        AlertDialog(
            onDismissRequest = { confirmReset = false },
            title = { Text("Tout remettre à l'origine ?") },
            text = {
                Text(
                    "Toutes les sections reprennent leurs couleurs, écritures et formes d'origine, ici et sur le PC " +
                        "(la personnalisation est synchronisée).",
                )
            },
            confirmButton = {
                TextButton(onClick = {
                    confirmReset = false
                    scope.launch(NonCancellable) { runCatching { LookTweaks.resetAll(db) } }
                }) { Text("Tout remettre") }
            },
            dismissButton = { TextButton(onClick = { confirmReset = false }) { Text("Annuler") } },
        )
    }
}
