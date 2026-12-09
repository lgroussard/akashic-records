package com.akashicrecords.journaux

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test

// Lines typed by hand on the shopping list, and the aisle each line goes in.
class ShoppingAislesTest {

    @Test
    fun typedLinesReadTheirAmount() {
        assertEquals(ShoppingParser.Line("farine", 200.0, "g"), ShoppingParser.typed("200 g farine"))
        assertEquals(ShoppingParser.Line("lait d'avoine", 1500.0, "ml"), ShoppingParser.typed("1,5 l de lait d'avoine"))
        assertEquals(ShoppingParser.Line("citrons", 2.0, ""), ShoppingParser.typed("2 citrons"))
        // Nothing dropped after the name, unlike a recipe's remarks.
        assertEquals("tomates, bien mûres", ShoppingParser.typed("3 tomates, bien mûres").name)
    }

    @Test
    fun typedLinesWithoutAmountStayWhole() {
        val sel = ShoppingParser.typed("Sel, poivre (gros sel)")
        assertEquals("Sel, poivre (gros sel)", sel.name)
        assertNull(sel.quantity)
        assertEquals("5 à 6 pommes", ShoppingParser.typed("5 à 6 pommes").name) // a range: as typed
    }

    @Test
    fun aislesFromTheFirstKnownWord() {
        assertEquals(ShoppingAisles.FRUITS, ShoppingAisles.of("oignons jaunes"))
        assertEquals(ShoppingAisles.FRUITS, ShoppingAisles.of("Pommes de terre"))
        assertEquals(ShoppingAisles.SAVOURY, ShoppingAisles.of("sauce tomate"))
        assertEquals(ShoppingAisles.SAVOURY, ShoppingAisles.of("huile d'olive"))
        assertEquals(ShoppingAisles.SAVOURY, ShoppingAisles.of("Pois chiches"))
        assertEquals(ShoppingAisles.FRESH, ShoppingAisles.of("Tofu fumé"))
        assertEquals(ShoppingAisles.FRESH, ShoppingAisles.of("œufs"))
        assertEquals(ShoppingAisles.SWEET, ShoppingAisles.of("flocons d'avoine"))
        assertEquals(ShoppingAisles.DRINKS, ShoppingAisles.of("Thé vert"))
        assertEquals(ShoppingAisles.SAVOURY, ShoppingAisles.of("vinaigre de cidre")) // not « vin »
        assertEquals(ShoppingAisles.HOME, ShoppingAisles.of("Liquide vaisselle"))
        assertEquals(ShoppingAisles.OTHER, ShoppingAisles.of("Cadeau pour Léa"))
    }

    @Test
    fun groupsInShopOrder() {
        val groups = ShoppingAisles.group(listOf("riz", "carottes", "piles", "pain", "lentilles")) { it }
        assertEquals(listOf(ShoppingAisles.FRUITS, ShoppingAisles.BAKERY, ShoppingAisles.SAVOURY, ShoppingAisles.OTHER), groups.map { it.first })
        assertEquals(listOf("riz", "lentilles"), groups.first { it.first == ShoppingAisles.SAVOURY }.second)
    }
}
