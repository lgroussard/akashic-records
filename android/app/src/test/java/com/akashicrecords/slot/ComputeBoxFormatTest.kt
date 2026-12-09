package com.akashicrecords.slot

import org.json.JSONObject
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Test
import java.io.File
import java.security.KeyFactory
import java.security.KeyPairGenerator
import java.security.MessageDigest
import java.security.spec.PKCS8EncodedKeySpec
import java.util.Base64

/**
 * The "blind" work box against the PC's (src/AkashicRecords.Sync.SmokeTest, scenario « Boite de travail », writes
 * src/test/resources/slot/box-vector.json with AKASHIC_BOX_VECTOR): same box keys and names, a job and a result
 * sealed by the PC open here, and what this side seals opens with the same rules. The test also writes
 * build/box-from-phone.json, which the PC's test opens (AKASHIC_BOX_FROM_PHONE).
 */
class ComputeBoxFormatTest {
    private val vector: JSONObject by lazy {
        JSONObject(javaClass.classLoader!!.getResource("slot/box-vector.json")!!.readText())
    }

    private fun b64(s: String) = Base64.getDecoder().decode(s)
    private fun sha(b: ByteArray) = MessageDigest.getInstance("SHA-256").digest(b).let { ProfileSlotKey.hex(it, it.size) }
    private fun privateKey() = KeyFactory.getInstance("RSA").generatePrivate(PKCS8EncodedKeySpec(b64(vector.getString("private_key"))))

    @Test
    fun boxKeysAndNamesMatchThePc() {
        assertEquals(vector.getString("store_id"), ComputeBox.keys.storeId)
        assertEquals(vector.getString("proof"), ComputeBox.keys.proof)
        assertEquals(vector.getString("offer_name"), ComputeBox.offerName)
        assertEquals(vector.getString("result_name"), ComputeBox.resultName(vector.getString("job_name")))
    }

    @Test
    fun opensTheJobAndResultThePcSealed() {
        val name = vector.getString("job_name")
        val opened = ComputeBox.openJob(privateKey(), name, b64(vector.getString("job")))
        assertNotNull(opened)
        val (json, picture) = ComputeBox.unpack(opened!!.first)
        assertEquals("un ciel rose", json.getString("prompt"))
        assertEquals(vector.getString("picture_sha256"), sha(picture))
        assertArrayEquals(b64(vector.getString("one_time_key")), opened.second)

        val result = ComputeBox.openResult(opened.second, name, b64(vector.getString("result")))
        assertNotNull(result)
        val (rjson, data) = ComputeBox.unpack(result!!)
        assert(rjson.isNull("error"))
        assertEquals(vector.getString("result_sha256"), sha(data))
        assertNull("another job's name does not open it", ComputeBox.openResult(opened.second, ComputeBox.newJobName(), b64(vector.getString("result"))))
    }

    @Test
    fun sealsJobsThePcRulesOpen() {
        val pair = KeyPairGenerator.getInstance("RSA").apply { initialize(3072) }.generateKeyPair()
        val name = ComputeBox.newJobName()
        val picture = ByteArray(40_000).also { java.security.SecureRandom().nextBytes(it) }
        val request = JSONObject().put("kind", "upscale").put("prompt", "rien")
        val (bytes, key) = ComputeBox.sealJob(pair.public.encoded, name, ComputeBox.pack(request, picture))
        val opened = ComputeBox.openJob(pair.private, name, bytes)!!
        assertArrayEquals(key, opened.second)
        assertArrayEquals(picture, ComputeBox.unpack(opened.first).second)
        val other = KeyPairGenerator.getInstance("RSA").apply { initialize(3072) }.generateKeyPair()
        assertNull("locked for one computer only", ComputeBox.openJob(other.private, name, bytes))

        // For the PC's test: a job sealed here with the vector's public key, and a result sealed with its one-time key.
        val pub = b64(vector.getString("public_key"))
        val n2 = ComputeBox.newJobName()
        val (b2, k2) = ComputeBox.sealJob(pub, n2, ComputeBox.pack(JSONObject().put("kind", "edit").put("prompt", "du telephone"), picture))
        val r2 = ComputeBox.sealResult(k2, n2, ComputeBox.pack(JSONObject().put("error", JSONObject.NULL), picture))
        File("build").mkdirs()
        File("build/box-from-phone.json").writeText(
            JSONObject().put("private_key", vector.getString("private_key")).put("job_name", n2)
                .put("job", Base64.getEncoder().encodeToString(b2)).put("prompt", "du telephone")
                .put("one_time_key", Base64.getEncoder().encodeToString(k2)).put("result", Base64.getEncoder().encodeToString(r2)).toString(),
        )
    }

    @Test
    fun destroyFindsTheRecordsThatPointIntoTheBox() {
        // The labels the slot's store gives its records (SlotJobs, LadderJobs, StyleCopies) and their aad, as the PC's
        // ComputeBox.LeftoversAsync reads them.
        assertEquals("job\n", ComputeBox.leftoverAad("wait/0a"))
        assertEquals("job\n", ComputeBox.leftoverAad("jobs/0a"))
        assertEquals("ladder\n", ComputeBox.leftoverAad("ladder/0a"))
        assertEquals("style\n", ComputeBox.leftoverAad("style/"))
        assertNull(ComputeBox.leftoverAad("media/archive/x.jpg"))
        assertNull(ComputeBox.leftoverAad(null))
        assertEquals(true, ComputeBox.isName("a".repeat(64)))
        assertEquals(false, ComputeBox.isName("A".repeat(64)))
        assertEquals(false, ComputeBox.isName("a".repeat(63)))
    }
}
