package com.akashicrecords.tickets

import org.junit.Assert.assertEquals
import org.junit.Test
import java.time.LocalDate

// A ticket's day when its event is moved.
class TicketFollowTest {

    private fun d(m: Int, day: Int) = LocalDate.of(2026, m, day)
    private fun span(a: LocalDate, b: LocalDate) = TicketStore.Span(a, b)

    @Test
    fun movesByTheSameNumberOfDays() {
        // Trip 10-14 May moved to 17-21 May here: the return ticket (14) lands on 21.
        val old = span(d(5, 10), d(5, 14))
        assertEquals(d(5, 21), TicketStore.followedDate(d(5, 14), d(5, 17), d(5, 21), old, edited = true))
        assertEquals(d(5, 17), TicketStore.followedDate(d(5, 10), d(5, 17), d(5, 21), old, edited = true))
    }

    @Test
    fun staysInsideTheEventDays() {
        // Trip shortened and moved: a ticket past its new end goes to the first day.
        assertEquals(d(5, 17), TicketStore.followedDate(d(5, 14), d(5, 17), d(5, 18), span(d(5, 10), d(5, 14)), edited = true))
    }

    @Test
    fun aTicketOutsideTheEventStaysOutside() {
        // A train the day before a festival (10-12 May): left alone when nothing moved (the calendar opening)…
        val old = span(d(5, 10), d(5, 12))
        assertEquals(d(5, 9), TicketStore.followedDate(d(5, 9), d(5, 10), d(5, 12), old))
        assertEquals(d(5, 9), TicketStore.followedDate(d(5, 9), d(5, 10), d(5, 12), old, edited = true))
        assertEquals(d(5, 9), TicketStore.followedDate(d(5, 9), d(5, 10), d(5, 12), null))
        // …still the day before when the festival is moved here…
        assertEquals(d(5, 16), TicketStore.followedDate(d(5, 9), d(5, 17), d(5, 19), old, edited = true))
        // …and not dragged onto its first day by a move from the PC.
        assertEquals(d(5, 9), TicketStore.followedDate(d(5, 9), d(5, 17), d(5, 19), old))
    }

    @Test
    fun movedOnThePc() {
        // Its old days known (seen last time): the tickets inside them follow.
        val old = span(d(5, 10), d(5, 12))
        assertEquals(d(6, 2), TicketStore.followedDate(d(5, 10), d(6, 2), null, old))
        assertEquals(d(6, 4), TicketStore.followedDate(d(5, 12), d(6, 2), d(6, 4), old))
        // Already moved by the server (a booking moved by mail): not moved twice.
        assertEquals(d(5, 13), TicketStore.followedDate(d(5, 13), d(5, 11), d(5, 13), old))
        // Old days unknown: nothing moves.
        assertEquals(d(5, 10), TicketStore.followedDate(d(5, 10), d(6, 2), null, null))
    }

    @Test
    fun spansRoundTrip() {
        val spans = mapOf(3 to span(d(5, 10), d(5, 12)), 7 to span(d(6, 1), d(6, 1)))
        assertEquals(spans, TicketStore.decodeSpans(TicketStore.encodeSpans(spans)))
        assertEquals(emptyMap<Int, TicketStore.Span>(), TicketStore.decodeSpans(null))
        assertEquals(emptyMap<Int, TicketStore.Span>(), TicketStore.decodeSpans("x=bad;"))
    }

    @Test
    fun neverSeenEventUsesTheTicketsOwnDay() {
        // The event moved on the PC before the phone ever saw it with its ticket: the ticket's own day stands for the
        // old days, so it joins the event's new days (it was left behind) and one already inside them stays.
        assertEquals(d(6, 2), TicketStore.followedDate(d(5, 10), d(6, 2), d(6, 4), span(d(5, 10), d(5, 10))))
        assertEquals(d(6, 3), TicketStore.followedDate(d(6, 3), d(6, 2), d(6, 4), span(d(6, 3), d(6, 3))))
    }

    @Test
    fun aTicketAtTheOldDepartureTimeTakesTheNewOne() {
        val old = TicketStore.Span(d(5, 10), d(5, 10), 7, 15)
        assertEquals(9 to 30, TicketStore.followedTime(7, 15, old, 9, 30))
        // Another time (the return train) keeps its own; no time change, or the old time unknown: nothing moves.
        assertEquals(18 to 0, TicketStore.followedTime(18, 0, old, 9, 30))
        assertEquals(7 to 15, TicketStore.followedTime(7, 15, old, 7, 15))
        assertEquals(7 to 15, TicketStore.followedTime(7, 15, span(d(5, 10), d(5, 10)), 9, 30))
        assertEquals(null to null, TicketStore.followedTime(null, null, old, 9, 30))
    }

    @Test
    fun spansKeepTheStartTime() {
        val spans = mapOf(3 to TicketStore.Span(d(5, 10), d(5, 12), 7, 5), 4 to span(d(6, 1), d(6, 1)))
        assertEquals(spans, TicketStore.decodeSpans(TicketStore.encodeSpans(spans)))
        assertEquals(mapOf(3 to span(d(5, 10), d(5, 12))), TicketStore.decodeSpans("3=2026-05-10/2026-05-12")) // saved before
    }
}
