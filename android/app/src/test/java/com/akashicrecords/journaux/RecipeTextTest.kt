package com.akashicrecords.journaux

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test

class RecipeTextTest {

    @Test
    fun stepsDropTheirNumbering() {
        val text = "1. Égoutter les pois chiches.\n\n2) Écraser l'ail.\n- Mixer 3 min\n1,5 kg de farine à tamiser"
        assertEquals(
            listOf("Égoutter les pois chiches.", "Écraser l'ail.", "Mixer 3 min", "1,5 kg de farine à tamiser"),
            RecipeText.steps(text),
        )
    }

    @Test
    fun timers() {
        assertEquals(3, RecipeText.timerMinutes("Mixer pendant 3 min en ajoutant l'eau"))
        assertEquals(10, RecipeText.timerMinutes("Cuire 10 à 12 minutes"))
        assertEquals(90, RecipeText.timerMinutes("Laisser mijoter 1 h 30"))
        assertEquals(120, RecipeText.timerMinutes("Reposer 2 heures"))
        assertNull(RecipeText.timerMinutes("Ajouter 4 hachées"))
        assertNull(RecipeText.timerMinutes("Servir"))
        assertEquals("1 h 30", RecipeText.formatMinutes(90))
        assertEquals("3 min", RecipeText.formatMinutes(3))
    }

    @Test
    fun ingredientsSplitAndScale() {
        val text = "Pour 4 personnes\n400 g de pois chiches cuits\n4 c. à s. tahini\n1 citron\nSauce :\n1/2 gousse d'ail\nSel, cumin"
        assertEquals(
            listOf("400 g|pois chiches cuits", "4 c. à s.|tahini", "1|citron", "|Sauce", "1/2 gousse|ail", "|Sel, cumin"),
            RecipeText.ingredients(text).map { "${it.amount}|${it.name}" },
        )
        assertEquals(
            listOf("600 g", "6 c. à s.", "1,5", "", "1 gousse", ""),
            RecipeText.ingredients(text, 1.5).map { it.amount },
        )
    }

    @Test
    fun ingredientsOfAStep() {
        val items = RecipeText.ingredients("400 g de pois chiches\n4 c. à s. tahini\n1 citron\n1 gousse d'ail\nhuile d'olive")
        assertEquals(
            listOf("400 g pois chiches", "4 c. à s. tahini", "1 citron"),
            RecipeText.mentionedIn("Mixer les pois chiches avec le tahini et le jus de citron", items).map { it.label },
        )
        assertEquals(listOf("1 gousse ail"), RecipeText.mentionedIn("Écraser l'ail", items).map { it.label })
    }
}
