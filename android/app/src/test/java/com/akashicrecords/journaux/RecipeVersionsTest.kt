package com.akashicrecords.journaux

import com.akashicrecords.data.Recipe
import org.junit.Assert.assertEquals
import org.junit.Test

/** Same cases as the PC's (Storage.SmokeTest, « versions »). */
class RecipeVersionsTest {
    private fun recipe(id: Int, of: Int? = null, name: String = "", at: String = "2026-12-0$id") = Recipe(
        Id = id, Title = "R$id", Category = "", Ingredients = "", Instructions = "", Notes = "", Tags = "", CoverImagePath = null,
        CreatedAt = at, VersionOfId = of, VersionName = name,
    )

    private val vegan = recipe(1, name = "Vegan")
    private val other = recipe(2)
    private val classic = recipe(3, of = 1)
    private val light = recipe(4, of = 1)
    private val all = listOf(light, vegan, other, classic)

    @Test
    fun `one line per dish, the open version standing for it`() {
        assertEquals(listOf(1, 2), RecipeVersions.onePerDish(all).map { it.Id })
        assertEquals(listOf(2, 3), RecipeVersions.onePerDish(all, openId = 3).map { it.Id })
    }

    @Test
    fun `the first version gone or filtered out, the oldest of the others stands`() {
        assertEquals(listOf(2, 3), RecipeVersions.onePerDish(all - vegan).map { it.Id })
        assertEquals(listOf(3, 4), RecipeVersions.of(all - vegan, light).map { it.Id })
    }

    @Test
    fun `versions in order, with their names`() {
        val versions = RecipeVersions.of(all, light)
        assertEquals(listOf("Vegan", "Version 2", "Version 3"), versions.mapIndexed { i, v -> RecipeVersions.label(v.VersionName, i) })
        assertEquals("Originale", RecipeVersions.label(" ", 0))
    }
}
