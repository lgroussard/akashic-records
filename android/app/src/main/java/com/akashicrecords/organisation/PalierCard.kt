package com.akashicrecords.organisation

import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.material3.Text
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.lifecycle.compose.LocalLifecycleOwner
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.data.TransitionStep
import com.akashicrecords.journaux.nowIso
import com.akashicrecords.style.OrganisationStyles
import com.akashicrecords.style.ProvideSectionStyle
import com.akashicrecords.style.isNewLook
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.time.LocalDate

/** The one question of Organisation, above the page open when the app starts (« Vegan · au travail : tu dois encore y
 * penser ? »). When it may show is decided by [Paliers]; looked at once a day, so nothing makes a new one appear while the
 * app is in use. In the layout, never over a page. The desktop has the same card (PalierCard.cs). */
internal object PalierCard {
    data class Shown(val step: TransitionStep, val transition: String, val next: String?, val offer: Paliers.Offer)

    var shown by mutableStateOf<Shown?>(null)
        private set
    private var lookedOn: LocalDate? = null

    private suspend fun stepsOf(db: AkashicDatabase, transitionId: Int) = withContext(Dispatchers.IO) {
        db.transitionStepDao().forTransition(transitionId).sortedWith(compareBy({ it.SortOrder }, { it.Id }))
    }

    /** At the first page of a day: today's question, if there is one. */
    suspend fun look(db: AkashicDatabase) {
        val today = LocalDate.now()
        if (lookedOn == today) return
        lookedOn = today
        shown = null // yesterday's, left unanswered
        val transitions = withContext(Dispatchers.IO) { db.transitionDao().getAll() }
        val ask = Paliers.toAsk(transitions.map { stepsOf(db, it.Id) }, today) ?: return
        if (!ask.alreadyShown) editStep(db, ask.step) { Paliers.asked(it, nowIso()) }
        val title = transitions.first { it.Id == ask.step.TransitionId }.Title
        shown = Shown(ask.step, title, null, Paliers.Offer.None)
    }

    /** The level moved or was answered elsewhere (its page, the PC): the card goes when it has nothing left to ask. */
    suspend fun refresh(db: AkashicDatabase) {
        val now = shown ?: return
        val steps = stepsOf(db, now.step.TransitionId)
        val step = steps.firstOrNull { it.Id == now.step.Id }
        val offer = step?.let { Paliers.offer(it, LocalDate.now()) } ?: Paliers.Offer.None
        shown = if (step == null || step.IsDone || step.IsFact || (!step.AskOpen && offer == Paliers.Offer.None)) null
        else now.copy(step = step, offer = if (step.AskOpen) Paliers.Offer.None else offer, next = steps.dropWhile { it.Id != step.Id }.drop(1).firstOrNull { !it.IsDone }?.Text)
    }

    /** ✕: nothing more today; still « not answered ». */
    suspend fun dismiss(db: AkashicDatabase) {
        shown?.let { s -> editStep(db, s.step) { it.copy(AskOpen = false) } }
        shown = null
    }
}

@OptIn(ExperimentalLayoutApi::class)
@Composable
internal fun PalierCardRow(db: AkashicDatabase, onOpen: () -> Unit) {
    val scope = rememberCoroutineScope()
    val owner = LocalLifecycleOwner.current
    LaunchedEffect(Unit) { PalierCard.look(db) }
    DisposableEffect(owner) {
        val observer = androidx.lifecycle.LifecycleEventObserver { _, e -> if (e == androidx.lifecycle.Lifecycle.Event.ON_RESUME) scope.launch { PalierCard.look(db) } }
        owner.lifecycle.addObserver(observer)
        onDispose { owner.lifecycle.removeObserver(observer) }
    }
    val synced = com.akashicrecords.LocalShownSync.current
    LaunchedEffect(synced) { PalierCard.refresh(db) }
    val card = PalierCard.shown ?: return

    @Composable
    fun Body(skin: OrgSkin) {
        fun act(block: suspend () -> Unit) { scope.launch { block(); PalierCard.refresh(db) } }
        Column(Modifier.fillMaxWidth().padding(horizontal = 14.dp, vertical = 8.dp).clip(skin.shape).background(skin.tint).border(1.dp, skin.tintLine, skin.shape).padding(start = 16.dp, bottom = 8.dp)) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                Text("${card.transition} · ${card.step.Text}".uppercase(), style = skin.caps(skin.tintInk), maxLines = 2, overflow = TextOverflow.Ellipsis, modifier = Modifier.weight(1f))
                Box(Modifier.size(48.dp).clip(CircleShape).clickable(onClickLabel = "Fermer", role = Role.Button) { scope.launch { PalierCard.dismiss(db) } }, contentAlignment = Alignment.Center) {
                    Text("✕", style = skin.text(16, skin.tintInk))
                }
            }
            Text(
                when (card.offer) {
                    Paliers.Offer.None -> "Tu dois encore y penser ?"
                    Paliers.Offer.Next -> if (card.next == null) "Il est tenu ?" else "On passe à « ${card.next} » ?"
                    Paliers.Offer.Split -> "Deux mois d'effort. Le couper en plus petit ?"
                },
                style = skin.text(17, bold = true), modifier = Modifier.padding(end = 16.dp),
            )
            FlowRow(Modifier.padding(top = 4.dp, end = 12.dp), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                when (card.offer) {
                    Paliers.Offer.None -> Paliers.ANSWERS.forEachIndexed { i, label -> OrgPill(label, skin) { act { answerStep(db, card.step, i) } } }
                    Paliers.Offer.Next -> {
                        OrgPill("Oui", skin) { act { setStepDone(db, card.step, true) } }
                        OrgPill("Pas encore", skin) { act { editStep(db, card.step) { Paliers.declined(it, nowIso()) } } }
                    }
                    Paliers.Offer.Split -> {
                        OrgPill("Voir les transitions", skin) { scope.launch { PalierCard.dismiss(db); onOpen() } }
                        OrgPill("Le garder comme ça", skin) { act { editStep(db, card.step) { Paliers.declined(it, nowIso()) } } }
                    }
                }
            }
        }
    }
    if (isNewLook()) ProvideSectionStyle(OrganisationStyles) { Body(newOrgSkin()) } else Body(ClassicOrgSkin)
}
