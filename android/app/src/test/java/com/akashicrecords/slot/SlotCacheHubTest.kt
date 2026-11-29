package com.akashicrecords.slot

import com.akashicrecords.sync.HubClient
import org.json.JSONArray
import org.json.JSONObject
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

/**
 * The phone's CacheClient against a real hub (the hub's ComputeCache.cs). Runs only when a throw-away local hub is
 * given: AKASHIC_SLOT_TEST_HUB = its address, AKASHIC_SLOT_TEST_CODE = a pairing code from `AkashicRecords.Hub pair`.
 */
class SlotCacheHubTest {
    @Test
    fun objectsAndRowsThroughARealHub() {
        val url = System.getenv("AKASHIC_SLOT_TEST_HUB") ?: return
        val code = System.getenv("AKASHIC_SLOT_TEST_CODE") ?: return
        val (_, token) = HubClient(url).pair(code, "slot-test-" + System.nanoTime(), "test")
        val keys = ProfileSlotKey.derive("slot hub test " + System.nanoTime()).cacheKeys
        val c = CacheClient(url, token, keys, "test")

        val name = keys.keyed("media/x.jpg")
        val bytes = ByteArray(100_000) { (it % 251).toByte() }
        c.put(name, bytes, "media/x.jpg")
        assertEquals(bytes.size.toLong() to CacheClient.sha256(bytes), c.head(name))
        assertArrayEquals(bytes, c.get(name))
        val listed = c.list()
        assertEquals(1, listed.size)
        assertEquals("media/x.jpg", listed[0].label)

        val payload = JSONObject().put("Title", "t")
        val m = JSONArray().put(JSONObject().put("mutation_id", "m1").put("entity_type", "Recipe").put("entity_id", "s1")
            .put("base_rev", 0).put("deleted", false).put("payload", payload))
        assertEquals("accepted", c.push(m).getJSONArray("results").getJSONObject(0).getString("status"))
        val stale = JSONArray().put(JSONObject().put("mutation_id", "m2").put("entity_type", "Recipe").put("entity_id", "s1")
            .put("base_rev", 0).put("deleted", false).put("payload", JSONObject().put("Title", "u")))
        val conflict = c.push(stale).getJSONArray("results").getJSONObject(0)
        assertEquals("conflict", conflict.getString("status"))
        assertEquals("t", conflict.getJSONObject("current").getJSONObject("payload").getString("Title"))
        val del = JSONArray().put(JSONObject().put("mutation_id", "m3").put("entity_type", "Recipe").put("entity_id", "s1")
            .put("base_rev", 1).put("deleted", true).put("payload", JSONObject.NULL))
        assertEquals("accepted", c.push(del).getJSONArray("results").getJSONObject(0).getString("status"))

        val pulled = c.pull(0, 100)
        val rows = pulled.getJSONArray("rows")
        assertEquals(2, rows.length())
        assertEquals("Recipe", rows.getJSONObject(0).getString("entity_type"))
        assertEquals("s1", rows.getJSONObject(0).getString("entity_id"))
        assertEquals("t", rows.getJSONObject(0).getJSONObject("payload").getString("Title"))
        assertTrue(rows.getJSONObject(1).getBoolean("deleted") && rows.getJSONObject(1).isNull("payload"))
        assertEquals(2L, pulled.getLong("head_seq"))

        val wrong = CacheClient(url, token, ProfileSlotKey.derive("other " + System.nanoTime()).cacheKeys, "test")
        assertNull("another store does not see it", wrong.get(keys.keyed("media/x.jpg")))
        c.delete(name)
        assertNull(c.head(name))
    }
}
