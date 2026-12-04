package com.akashicrecords.ladder

import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.TextUnit
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.akashicrecords.style.LocalSectionStyle
import com.akashicrecords.style.SectionStyle
import kotlin.math.ceil
import kotlin.math.roundToInt

// The roguelike's shared look on the phone (the « Nouveau » Photos colours of the game, dark): bars, chips, colours
// and the French texts of skills, numbers and passives. Every text colour here keeps 4.5:1 or more on the page and the
// cards (#151311 / #221E1A).

/** Colours of the game beyond the section's own (bars are not text; the text ones are checked for contrast). */
internal object RogueColors {
    val enemy = Color(0xFFC94A55)        // enemy health bar
    val life = Color(0xFF4CAF72)         // your life bar
    val pink = Color(0xFFFF4FA3)         // the pink weak point, crit numbers (7:1 on the page)
    val pinkFill = Color(0x55FF4FA3)
    val pinkChip = Color(0xFFC2185B)     // white text on it: 5.6:1
    val green = Color(0xFF4CAF72)
    val orange = Color(0xFFE39B2F)
    val red = Color(0xFFD9534F)
    val greenText = Color(0xFF7FD3A0)    // on the page/cards: > 8:1
    val orangeText = Color(0xFFF0B45E)
    val redText = Color(0xFFF08A86)
    val hurt = Color(0xFFF08A86)
    val locked = Color(0xFF0B0A09)
    val rarity = arrayOf(Color(0xFFCDBEA8), Color(0xFF8FB8F0), Color(0xFFC59CF0), Color(0xFFF2C14E))
    val tags = arrayOf(
        Color(0xFFB9A7F5), Color(0xFFFF8AC2), Color(0xFF7FD3A0), Color(0xFF9FC4E8),
        Color(0xFFE8B07F), Color(0xFFF0C46A), Color(0xFFF08A86), Color(0xFF8FD8E0),
    )
}

internal object RogueTexts {
    val SKILL_NAMES = arrayOf(
        "Coup puissant", "Bouclier", "Second souffle", "Frénésie", "Emballement", "Point faible", "Contre-coup", "Butin", "Ordre d'attaque",
    )

    fun skillEffect(s: Int): String = when (s) {
        RogueMath.SKILL_POWER_STRIKE -> "Ton prochain coup ×${number(RogueMath.POWER_STRIKE_TIMES)} (ou le critique s'il est plus fort)"
        RogueMath.SKILL_SHIELD -> "Bloque les ${RogueMath.SHIELD_HITS} prochains coups"
        RogueMath.SKILL_SECOND_WIND -> "Rend ${percent(RogueMath.SECOND_WIND_HEAL)} de ta vie"
        RogueMath.SKILL_FRENZY -> "Alliés ×${number(RogueMath.FRENZY_TIMES)} pendant ${number(RogueMath.FRENZY_LASTS)} s"
        RogueMath.SKILL_OVERDRIVE -> "L'auto-clic ×${number(RogueMath.OVERDRIVE_TIMES)} plus vite pendant ${number(RogueMath.OVERDRIVE_LASTS)} s"
        RogueMath.SKILL_EXPOSE -> "Un point faible s'allume tout de suite, au moins ${number(RogueMath.EXPOSE_LASTS)} s"
        RogueMath.SKILL_COUNTER -> "Sans bouton : tous les ${RogueMath.COUNTER_HITS} coups reçus, ton coup suivant ×${number(RogueMath.COUNTER_TIMES)} (+${number(RogueMath.COUNTER_PER_LEVEL)} par niveau)"
        RogueMath.SKILL_LOOT -> "Ton prochain ennemi vaincu donne ×${number(RogueMath.LOOT_TIMES)} d'or"
        else -> "Pendant ${number(RogueMath.COMMAND_LASTS)} s, chaque coup (et l'auto-clic) fait aussi frapper tes alliés (${percent(RogueMath.COMMAND_SHARE)} de leurs dégâts par seconde)"
    }

    fun skillCooldownText(s: Int, level: Int): String =
        if (s == RogueMath.SKILL_COUNTER) "×${number(RogueMath.counterAt(maxOf(1, level)))}"
        else "recharge ${LadderNumbers.fixed(RogueMath.skillCooldown(RogueMath.skillBaseCooldown(s), maxOf(1, level)), 1)} s"

    /** A whole or decimal number, French ("20", "1,5"). */
    fun number(v: Double): String = LadderNumbers.fixed(v, 2)

    /** A share as a French percentage ("8 %", "0,8 %"). */
    fun percent(share: Double): String = LadderNumbers.fixed(share * 100, 1) + " %"

    /** Gold, life and damage as shown (LadderMath.format: "1 234", "12,35 k"). */
    fun amount(v: Double): String = LadderMath.format(v)

    fun seconds(v: Double): String = "${ceil(maxOf(0.0, v)).toInt()} s"

    fun traitList(mask: Int): String {
        val names = (0 until RoguePassives.TRAITS).filter { RoguePassives.has(mask, it) }.map { RoguePassives.TRAIT_NAMES[it] }
        return if (names.isEmpty()) "aucun trait" else names.joinToString(" · ")
    }

    fun tagCounts(passives: List<Int>): IntArray {
        val counts = IntArray(RoguePassives.TAGS)
        for (id in passives) counts[RoguePassives.ALL[id].tag]++
        return counts
    }

    fun ordinal(n: Int): String = if (n == 1) "1er" else "${n}e"
}

/** A labelled bar: a line of text above (left / right) and a filled track. */
@Composable
internal fun RogueBar(left: String, right: String, share: Double, color: Color, modifier: Modifier = Modifier, height: Int = 10) {
    val s = LocalSectionStyle.current
    Column(modifier.fillMaxWidth()) {
        Row(Modifier.fillMaxWidth().padding(bottom = 4.dp), verticalAlignment = Alignment.CenterVertically) {
            Text(left, style = small(s, s.ink).copy(fontWeight = FontWeight.SemiBold), maxLines = 1, overflow = TextOverflow.Ellipsis, modifier = Modifier.weight(1f))
            Text(right, style = small(s, s.inkSoft), maxLines = 1)
        }
        Box(Modifier.fillMaxWidth().height(height.dp).clip(RoundedCornerShape(height.dp / 2)).background(s.deepTrack)) {
            Box(Modifier.fillMaxWidth(share.coerceIn(0.0, 1.0).toFloat()).height(height.dp).background(color))
        }
    }
}

/** A small rounded label ("Précision 2", "Rare"). */
@Composable
internal fun RogueChip(text: String, color: Color, modifier: Modifier = Modifier, onClick: (() -> Unit)? = null) {
    val s = LocalSectionStyle.current
    Box(
        modifier.clip(RoundedCornerShape(8.dp)).background(s.pageAlt).border(1.dp, color.copy(alpha = 0.6f), RoundedCornerShape(8.dp))
            .let { if (onClick != null) it.clickable(onClick = onClick) else it }
            .padding(horizontal = 8.dp, vertical = 3.dp),
    ) {
        Text(text, style = TextStyle(fontFamily = s.base.body, fontSize = 12.sp, fontWeight = FontWeight.SemiBold, color = color), maxLines = 1)
    }
}

/** A price button of the shop: accent when affordable, quiet otherwise. */
@Composable
internal fun PriceButton(text: String, enabled: Boolean, onClick: () -> Unit) {
    val s = LocalSectionStyle.current
    Box(
        Modifier.heightIn(min = 40.dp).clip(RoundedCornerShape(10.dp)).background(if (enabled) s.accent else s.pageAlt)
            .clickable(enabled = enabled, onClick = onClick).padding(horizontal = 12.dp),
        contentAlignment = Alignment.Center,
    ) {
        Text(text, style = TextStyle(fontFamily = s.base.body, fontSize = 14.sp, fontWeight = FontWeight.SemiBold, color = if (enabled) s.onAccent else s.inkMuted),
            textAlign = TextAlign.Center, maxLines = 1)
    }
}

internal fun small(s: SectionStyle, color: Color, size: TextUnit = 13.sp) =
    TextStyle(fontFamily = s.base.body, fontSize = size, color = color, lineHeight = (size.value * 1.4f).roundToInt().sp)
