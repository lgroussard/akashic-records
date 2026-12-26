package com.akashicrecords.organisation

import com.akashicrecords.data.TransitionStep
import com.akashicrecords.journaux.datePart
import java.time.LocalDate
import java.time.format.DateTimeFormatter
import java.time.temporal.ChronoUnit
import java.util.Locale

/**
 * A transition's levels (« paliers », its TransitionStep rows): held ones, the current one, those ahead; and the one
 * question the app may ask about the current one (« Tu dois encore y penser ? »).
 *
 * The question must never nag. For the whole app, over every device (its state travels with the row): at most one card
 * every [ASK_EVERY_DAYS] days; shown for that day only; left unanswered twice in a row, no more cards until the user
 * answers from the transition's page or moves a level. A fact (« un cours d'essai ») is never asked about: it is ticked
 * once it happened. Same rules as the desktop's Domain/Paliers.cs: change both together.
 */
internal object Paliers {
    const val OFTEN = 0
    const val SOMETIMES = 1
    const val NO_LONGER = 2
    val ANSWERS = listOf("Souvent", "Parfois", "Plus vraiment")

    const val ASK_EVERY_DAYS = 7L
    /** The same level is not asked about again before this long. */
    const val SAME_LEVEL_DAYS = 14L
    const val SILENT_AFTER = 2
    const val SPLIT_AFTER_DAYS = 60L

    enum class Offer { None, Next, Split }

    /** The level to ask about; [alreadyShown] when today's card is still waiting (nothing to mark then). */
    data class Ask(val step: TransitionStep, val alreadyShown: Boolean)

    private fun days(from: String?, to: LocalDate): Long? = from?.let(::datePart)?.let { ChronoUnit.DAYS.between(it, to) }

    fun current(steps: List<TransitionStep>): TransitionStep? = steps.firstOrNull { !it.IsDone }

    /** Since when the current level is being worked on: the day the one before was held, or the day it was added when that
     * is later. Null when unknown. */
    fun startedAt(steps: List<TransitionStep>, step: TransitionStep): LocalDate? {
        val before = steps.takeWhile { it.Id != step.Id }.filter { it.IsDone }.mapNotNull { it.DoneAt?.let(::datePart) }.maxOrNull()
        val added = step.CreatedAt?.let(::datePart)
        return listOfNotNull(before, added).maxOrNull()
    }

    /** « depuis 3 semaines », for the current level; null when unknown. */
    fun forHowLong(since: LocalDate?, today: LocalDate): String? {
        val days = since?.let { ChronoUnit.DAYS.between(it, today).coerceAtLeast(0) } ?: return null
        return when {
            days == 0L -> "depuis aujourd'hui"
            days == 1L -> "depuis hier"
            days < 14 -> "depuis $days jours"
            days < 60 -> "depuis ${days / 7} semaines"
            else -> "depuis ${days / 30} mois"
        }
    }

    private val MONTH = DateTimeFormatter.ofPattern("MMMM", Locale.FRENCH)
    private val MONTH_YEAR = DateTimeFormatter.ofPattern("MMMM yyyy", Locale.FRENCH)

    /** « depuis septembre », for a level that is held; null when unknown. */
    fun heldSince(doneAt: LocalDate?, today: LocalDate): String? {
        val d = doneAt ?: return null
        if (ChronoUnit.DAYS.between(d, today) < 31) return "depuis le ${if (d.dayOfMonth == 1) "1er" else d.dayOfMonth.toString()} ${d.format(MONTH)}"
        return "depuis " + d.format(if (d.year == today.year) MONTH else MONTH_YEAR)
    }

    fun effortLabel(effort: Int?): String? = when (effort) {
        OFTEN -> "tu dois encore y penser souvent"
        SOMETIMES -> "tu dois encore y penser de temps en temps"
        NO_LONGER -> "tu n'as plus vraiment besoin d'y penser"
        else -> null
    }

    fun toAsk(transitions: List<List<TransitionStep>>, today: LocalDate): Ask? {
        val current = transitions.mapNotNull { steps -> current(steps)?.takeIf { !it.IsFact }?.let { steps to it } }
        current.firstOrNull { (_, s) -> s.AskOpen && days(s.AskedAt, today) == 0L }?.let { return Ask(it.second, true) }
        val rows = transitions.flatten()
        if (rows.any { s -> days(s.AskedAt, today)?.let { it < ASK_EVERY_DAYS } == true }) return null
        if (rows.sumOf { it.AskMisses } >= SILENT_AFTER) return null
        return current
            .filter { (steps, s) -> startedAt(steps, s)?.let { ChronoUnit.DAYS.between(it, today) >= ASK_EVERY_DAYS } ?: true }
            .map { it.second }
            .filter { s -> days(s.AskedAt, today)?.let { it >= SAME_LEVEL_DAYS } ?: true }
            .filter { s -> days(s.EffortAt, today)?.let { it >= ASK_EVERY_DAYS } ?: true }
            .minWithOrNull(compareBy({ it.AskedAt?.let(::datePart) ?: LocalDate.MIN }, { it.Id }))
            ?.let { Ask(it, false) }
    }

    /** The card is on screen: it counts as left unanswered until it is answered. */
    fun asked(step: TransitionStep, now: String) = step.copy(AskedAt = now, AskOpen = true, AskMisses = step.AskMisses + 1)

    /** An answer, from the card or the page. The same one again counts once a week at most, so two taps on one day are not
     * « twice in a row ». (The caller also clears AskMisses on every row: the user is listening again.) */
    fun answered(step: TransitionStep, effort: Int, now: String): TransitionStep {
        val today = datePart(now) ?: LocalDate.now()
        val closed = step.copy(AskOpen = false)
        if (step.Effort != effort) return closed.copy(Effort = effort, EffortSince = now, EffortCount = 1, EffortAt = now)
        if (days(step.EffortAt, today)?.let { it < ASK_EVERY_DAYS } == true) return closed // the same answer the same week
        return closed.copy(EffortCount = step.EffortCount + 1, EffortAt = now)
    }

    /** « Plus vraiment » twice in a row: the next level. « Souvent » for two months: cut it smaller. */
    fun offer(step: TransitionStep, today: LocalDate): Offer = when {
        step.IsDone || step.IsFact -> Offer.None
        step.Effort == NO_LONGER && step.EffortCount >= 2 -> Offer.Next
        step.Effort == OFTEN && (days(step.EffortSince, today) ?: 0) >= SPLIT_AFTER_DAYS -> Offer.Split
        else -> Offer.None
    }

    /** « Pas encore »: the offer starts over from now. */
    fun declined(step: TransitionStep, now: String) = step.copy(EffortCount = 0, EffortSince = now)
}
