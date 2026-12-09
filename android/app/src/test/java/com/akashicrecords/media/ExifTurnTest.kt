package com.akashicrecords.media

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class ExifTurnTest {
    @Test fun orientationSixIsAQuarterTurnClockwise() {
        val t = ExifTurn.of(6)!!
        assertEquals(90, t.degrees)
        assertEquals(false, t.mirror)
        assertTrue(t.quarter)
    }

    @Test fun normalAndUnknownNeedNoTurn() {
        assertNull(ExifTurn.of(1))
        assertNull(ExifTurn.of(0))
        assertNull(ExifTurn.of(9))
    }

    @Test fun everyTagMapsLikeTheEditor() {
        assertEquals(ExifTurn(0, true), ExifTurn.of(2))
        assertEquals(ExifTurn(180, false), ExifTurn.of(3))
        assertEquals(ExifTurn(180, true), ExifTurn.of(4))
        assertEquals(ExifTurn(90, true), ExifTurn.of(5))
        assertEquals(ExifTurn(270, true), ExifTurn.of(7))
        assertEquals(ExifTurn(270, false), ExifTurn.of(8))
        assertEquals(false, ExifTurn.of(3)!!.quarter)
    }
}
