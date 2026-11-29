package com.akashicrecords.slot

import java.security.MessageDigest
import javax.crypto.Mac
import javax.crypto.spec.SecretKeySpec

/**
 * The keys of one profile slot, all derived from its passphrase. Byte-identical to the PC's ProfileSlotKey
 * (AkashicRecords.Infrastructure/Storage/ProfileSlotKey.cs), so both apps open the same slot:
 * ```
 * master  = PBKDF2-HMAC-SHA256(password = UTF-8(passphrase), salt = UTF-8("akashic.ps.v1"), iterations = 600000, length = 32)
 * dbKey   = HKDF-Expand-SHA256(prk = master, info = UTF-8("db"),   length = 32)   raw SQLCipher key
 * fileKey = HKDF-Expand-SHA256(prk = master, info = UTF-8("file"), length = 32)   AES-256-GCM key of SlotFile
 * idKey   = HKDF-Expand-SHA256(prk = master, info = UTF-8("id"),   length = 32)
 * nameKey = HKDF-Expand-SHA256(prk = master, info = UTF-8("name"), length = 32)   HMAC key of stored file names
 * slotId  = lowercase hex of idKey[0..12]  (24 characters)
 * and, for the copy of the slot kept on the hub (SlotCache.kt, the PC's CacheKeys): infos "store", "auth", "rows", "rowid"
 * ```
 * The passphrase is used as given (no trimming, no normalisation). HKDF-Expand is RFC 5869 step 2 only.
 * PBKDF2 is computed here with HMAC-SHA256 directly (SecretKeyFactory's PBKDF2WithHmacSHA256 is missing before
 * Android 8, and its char-to-byte conversion is provider dependent).
 */
class ProfileSlotKey private constructor(master: ByteArray) {
    /** The PBKDF2 output; the only thing handed to a restarted process (the rest is expanded from it). */
    val master: ByteArray = master.copyOf()
    val dbKey: ByteArray = expand(master, "db")
    val fileKey: ByteArray = expand(master, "file")
    val nameKey: ByteArray = expand(master, "name")
    val slotId: String = hex(expand(master, "id"), 12)

    /** The keys of the slot's store on the hub (rows and files kept there), expanded from the same master. */
    val cacheKeys: CacheKeys by lazy { CacheKeys(this.master) }

    /** 64 lowercase hex digits of [dbKey], as in the PC's `PRAGMA key = "x'…'"`. */
    val dbKeyHex: String get() = hex(dbKey, dbKey.size)

    /** 64 lowercase hex: HMAC-SHA256(nameKey, normalised relative path), as the PC's AppPaths.KeyedName. */
    fun keyedName(relative: String): String = keyedName(nameKey, relative)

    fun sameAs(other: ProfileSlotKey): Boolean = MessageDigest.isEqual(master, other.master)

    /** Overwrites the key bytes (the object is unusable afterwards). */
    fun wipe() {
        master.fill(0); dbKey.fill(0); fileKey.fill(0); nameKey.fill(0)
    }

    companion object {
        const val SALT = "akashic.ps.v1"
        const val ITERATIONS = 600_000
        const val KEY_SIZE = 32

        /** Slow on purpose (600 000 PBKDF2 rounds): never on the main thread. */
        fun derive(passphrase: String): ProfileSlotKey {
            val master = pbkdf2Sha256(passphrase.toByteArray(Charsets.UTF_8), SALT.toByteArray(Charsets.UTF_8), ITERATIONS)
            return ProfileSlotKey(master).also { master.fill(0) }
        }

        fun fromMaster(master: ByteArray): ProfileSlotKey {
            require(master.size == KEY_SIZE) { "bad key length" }
            return ProfileSlotKey(master)
        }

        /** Paths compared as on the PC: '/' separators, no leading '/', lowercase. */
        fun normalise(relative: String): String = relative.replace('\\', '/').trimStart('/').lowercase(java.util.Locale.ROOT)

        fun keyedName(nameKey: ByteArray, relative: String): String {
            val mac = Mac.getInstance("HmacSHA256").apply { init(SecretKeySpec(nameKey, "HmacSHA256")) }
            val h = mac.doFinal(normalise(relative).toByteArray(Charsets.UTF_8))
            return hex(h, h.size)
        }

        /** PBKDF2 (RFC 8018) with HMAC-SHA256, one 32-byte block. */
        internal fun pbkdf2Sha256(password: ByteArray, salt: ByteArray, iterations: Int): ByteArray {
            // An empty HMAC key is refused by SecretKeySpec; HMAC pads short keys with zeros, so one zero byte is the same key.
            val macKey = if (password.isEmpty()) byteArrayOf(0) else password
            val mac = Mac.getInstance("HmacSHA256").apply { init(SecretKeySpec(macKey, "HmacSHA256")) }
            mac.update(salt)
            mac.update(byteArrayOf(0, 0, 0, 1))
            val u = mac.doFinal()
            val t = u.copyOf()
            for (i in 1 until iterations) {
                mac.update(u)
                mac.doFinal(u, 0)
                for (j in t.indices) t[j] = (t[j].toInt() xor u[j].toInt()).toByte()
            }
            u.fill(0)
            return t
        }

        /** HKDF-Expand (RFC 5869 §2.3) with SHA-256 for a 32-byte output: T(1) = HMAC(prk, info || 0x01). */
        internal fun expand(prk: ByteArray, info: String): ByteArray {
            val mac = Mac.getInstance("HmacSHA256").apply { init(SecretKeySpec(prk, "HmacSHA256")) }
            mac.update(info.toByteArray(Charsets.UTF_8))
            mac.update(1.toByte())
            return mac.doFinal()
        }

        internal fun hex(bytes: ByteArray, count: Int): String {
            val digits = "0123456789abcdef"
            val sb = StringBuilder(count * 2)
            for (i in 0 until count) {
                val b = bytes[i].toInt() and 0xff
                sb.append(digits[b ushr 4]).append(digits[b and 15])
            }
            return sb.toString()
        }
    }
}
