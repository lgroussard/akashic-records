package com.akashicrecords

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class SearchFoldTest {

    @Test
    fun foldDropsCaseAndAccents() {
        assertEquals("creme brulee", searchFold("Crème Brûlée"))
        assertEquals("oeuf coeur aelig", searchFold("Œuf cœur ælig"))
        assertEquals("ecole", searchFold("ÉCOLE"))
    }

    @Test
    fun searchesIgnoreAccentsBothWays() {
        assertTrue("Crème de marrons".containsFolded("creme"))
        assertTrue("creme de marrons".containsFolded("Crème"))
        assertTrue("Œufs brouillés".containsFolded("oeufs"))
        assertTrue("Taboulé libanais".containsFolded("TABOULE"))
        assertFalse("Houmous".containsFolded("crème"))
    }
}
