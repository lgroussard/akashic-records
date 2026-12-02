package com.akashicrecords.slot

import com.akashicrecords.data.Style
import com.akashicrecords.data.layerFiles
import com.akashicrecords.data.matchingStyles
import com.akashicrecords.data.rewriteWithStyles
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test

/**
 * The styles' box copies against the PC's (src/AkashicRecords.Storage.SmokeTest, section « Style copies », writes
 * src/test/resources/slot/style-vector.json with AKASHIC_STYLE_VECTOR): the record the PC sealed is found under the
 * same name and opened here, and the prompt is rewritten exactly as the PC does before it goes to the box.
 */
class StyleCopiesTest {
    private val vector: JSONObject by lazy {
        JSONObject(javaClass.classLoader!!.getResource("slot/style-vector.json")!!.readText())
    }

    private fun keys(): CacheKeys {
        val hex = vector.getString("master")
        return CacheKeys(ByteArray(hex.length / 2) { hex.substring(it * 2, it * 2 + 2).toInt(16).toByte() })
    }

    @Test
    fun opensTheRecordThePcSealed() {
        val keys = keys()
        val path = vector.getString("path")
        assertEquals(vector.getString("record_name"), SlotJobs.StyleCopies.nameOf(keys, path))
        val record = vector.getString("record").toByteArray(Charsets.UTF_8)
        assertEquals(vector.getString("box") to vector.getString("key"), SlotJobs.StyleCopies.open(keys, path, record))
        assertNull("another path", SlotJobs.StyleCopies.open(keys, path + "x", record))
        assertNull("other keys", SlotJobs.StyleCopies.open(CacheKeys(ByteArray(32) { 7 }), path, record))
    }

    @Test
    fun rewritesThePromptAsThePc() {
        val s = vector.getJSONObject("style")
        val style = Style(0, s.getString("name"), s.getString("trigger"), s.getString("words"), "", "", "")
        val prompts = vector.getJSONArray("prompts")
        val rewrites = vector.getJSONArray("rewrites")
        for (i in 0 until prompts.length()) {
            val prompt = prompts.getString(i)
            val called = matchingStyles(prompt, listOf(style))
            assertEquals(prompt, rewrites.getString(i), if (called.isEmpty()) prompt else rewriteWithStyles(prompt, called))
        }
    }

    @Test
    fun readsTheLayersAsThePc() {
        val style = Style(0, "a", "t", "w", " media\\styles\\a.safetensors \t0.75\tA\n\nmedia\\styles\\b.safetensors\t1\tB\nbroken", "", "")
        assertEquals(listOf("media\\styles\\a.safetensors" to 0.75, "media\\styles\\b.safetensors" to 1.0), style.layerFiles())
    }
}
