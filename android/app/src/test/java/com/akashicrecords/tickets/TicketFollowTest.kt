package com.akashicrecords.tickets

import org.junit.Assert.assertEquals
import org.junit.Test
import java.time.LocalDate

// A ticket's day when its event is moved.
class TicketFollowTest {

    private fun d(m: Int, day: Int) = LocalDate.of(2026, m, day)

    @Test
    fun movesByTheSameNumberOfDays() {
        // Trip 10-14 May moved to 17-21 May: the return ticket (14) lands on 21.
        assertEquals(d(5, 21), TicketStore.followedDate(d(5, 14), d(5, 17), d(5, 21), oldStart = d(5, 10)))
        assertEquals(d(5, 17), TicketStore.followedDate(d(5, 10), d(5, 17), d(5, 21), oldStart = d(5, 10)))
    }

    @Test
    fun staysInsideTheEventDays() {
        // Trip shortened and moved: a ticket past its new end goes to the first day.
        assertEquals(d(5, 17), TicketStore.followedDate(d(5, 14), d(5, 17), d(5, 18), oldStart = d(5, 10)))
    }

    @Test
    fun movedElsewhereWithoutOldStart() {
        assertEquals(d(6, 2), TicketStore.followedDate(d(5, 10), d(6, 2), null))
        assertEquals(d(6, 3), TicketStore.followedDate(d(6, 3), d(6, 2), d(6, 4)))
    }
}
