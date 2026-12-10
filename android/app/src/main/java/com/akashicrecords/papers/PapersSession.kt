package com.akashicrecords.papers

import android.app.Activity
import android.content.Context
import android.hardware.biometrics.BiometricManager
import android.hardware.biometrics.BiometricPrompt
import android.os.Build
import android.os.CancellationSignal
import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyPermanentlyInvalidatedException
import android.security.keystore.KeyProperties
import com.akashicrecords.slot.CacheClient
import com.akashicrecords.slot.CacheKeys
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.suspendCancellableCoroutine
import kotlinx.coroutines.withContext
import java.io.File
import java.security.KeyStore
import java.security.MessageDigest
import javax.crypto.Cipher
import javax.crypto.KeyGenerator
import javax.crypto.SecretKey
import javax.crypto.spec.GCMParameterSpec
import kotlin.coroutines.resume

/**
 * The « Documents » lock on this phone. The phrase is typed once here; its derived key is then kept in
 * files/papers/device.bin, sealed by an Android Keystore key that only works after a fingerprint, face or the
 * phone's own code (BiometricPrompt). Before Android 9 the phrase is asked each time. The documents themselves sit
 * sealed in files/papers/<store>/ (PapersStore), left out of Android's backups (res/xml/backup_rules.xml).
 * Locked again when the screen is left or the app goes to the background.
 */
object PapersSession {
    private const val ALIAS = "akashic_papers_device"

    @Volatile var store: PapersStore? = null
        private set

    private fun folder(context: Context) = File(context.applicationContext.filesDir, "papers")
    private fun keyFile(context: Context) = File(folder(context), "device.bin")

    fun hasDeviceKey(context: Context) = keyFile(context).exists()

    /** True once the phrase was given on this phone (with or without the fingerprint). */
    fun hasPhrase(context: Context) = File(folder(context), "device.check").exists()

    /** The phone can open with a fingerprint, face or its code (Android 9+, something enrolled). */
    fun biometricAvailable(context: Context): Boolean {
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.P) return false
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
            val bm = context.getSystemService(BiometricManager::class.java) ?: return false
            return bm.canAuthenticate(BiometricManager.Authenticators.BIOMETRIC_STRONG or BiometricManager.Authenticators.DEVICE_CREDENTIAL) ==
                BiometricManager.BIOMETRIC_SUCCESS
        }
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
            val bm = context.getSystemService(BiometricManager::class.java) ?: return false
            @Suppress("DEPRECATION")
            return bm.canAuthenticate() == BiometricManager.BIOMETRIC_SUCCESS
        }
        return context.packageManager.hasSystemFeature("android.hardware.fingerprint")
    }

    private fun keystoreKey(create: Boolean): SecretKey? {
        val ks = KeyStore.getInstance("AndroidKeyStore").apply { load(null) }
        (ks.getKey(ALIAS, null) as? SecretKey)?.let { return it }
        if (!create || Build.VERSION.SDK_INT < Build.VERSION_CODES.P) return null
        val spec = KeyGenParameterSpec.Builder(ALIAS, KeyProperties.PURPOSE_ENCRYPT or KeyProperties.PURPOSE_DECRYPT)
            .setBlockModes(KeyProperties.BLOCK_MODE_GCM)
            .setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE)
            .setKeySize(256)
            .setUserAuthenticationRequired(true)
            .apply {
                if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R)
                    setUserAuthenticationParameters(0, KeyProperties.AUTH_BIOMETRIC_STRONG or KeyProperties.AUTH_DEVICE_CREDENTIAL)
            }
            .build()
        return KeyGenerator.getInstance(KeyProperties.KEY_ALGORITHM_AES, "AndroidKeyStore").apply { init(spec) }.generateKey()
    }

    private fun deleteKeystoreKey() = runCatching { KeyStore.getInstance("AndroidKeyStore").apply { load(null) }.deleteEntry(ALIAS) }

    /** Shows the system prompt with [cipher]; the cipher back when the person was recognised, else null. */
    private suspend fun prompt(activity: Activity, cipher: Cipher, title: String): Cipher? = suspendCancellableCoroutine { cont ->
        val cancel = CancellationSignal()
        cont.invokeOnCancellation { cancel.cancel() }
        val builder = BiometricPrompt.Builder(activity).setTitle(title)
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
            builder.setAllowedAuthenticators(BiometricManager.Authenticators.BIOMETRIC_STRONG or BiometricManager.Authenticators.DEVICE_CREDENTIAL)
        } else {
            builder.setNegativeButton("Annuler", activity.mainExecutor) { _, _ -> if (cont.isActive) cont.resume(null) }
        }
        builder.build().authenticate(BiometricPrompt.CryptoObject(cipher), cancel, activity.mainExecutor, object : BiometricPrompt.AuthenticationCallback() {
            override fun onAuthenticationSucceeded(result: BiometricPrompt.AuthenticationResult?) {
                if (cont.isActive) cont.resume(result?.cryptoObject?.cipher)
            }
            override fun onAuthenticationError(errorCode: Int, errString: CharSequence?) {
                if (cont.isActive) cont.resume(null)
            }
        })
    }

    /** Fingerprint, face or code, then the key kept here. Null when open, else why not ("" when cancelled). */
    suspend fun unlockWithBiometric(activity: Activity): String? {
        val file = keyFile(activity)
        if (!file.exists()) return "La phrase n'a pas encore été donnée sur ce téléphone."
        val data = withContext(Dispatchers.IO) { file.readBytes() }
        if (data.size < 13) return "La clé de ce téléphone est abîmée : redonne la phrase."
        val cipher = try {
            val key = keystoreKey(create = false) ?: return "La clé de ce téléphone a disparu : redonne la phrase."
            Cipher.getInstance("AES/GCM/NoPadding").apply { init(Cipher.DECRYPT_MODE, key, GCMParameterSpec(128, data, 0, 12)) }
        } catch (e: KeyPermanentlyInvalidatedException) {
            deleteKeystoreKey()
            file.delete()
            return "Les empreintes du téléphone ont changé : redonne la phrase une fois."
        }
        val ok = prompt(activity, cipher, "Ouvrir les documents") ?: return ""
        val master = runCatching { ok.doFinal(data, 12, data.size - 12) }.getOrNull() ?: return "La clé de ce téléphone ne s'ouvre plus : redonne la phrase."
        open(activity, master)
        return null
    }

    /**
     * The phrase. The first time it is kept for the fingerprint (one prompt, to seal it); after that it must be the
     * same phrase. Null when open, else why not.
     */
    suspend fun unlockWithPhrase(activity: Activity, phrase: String): String? {
        val master = withContext(Dispatchers.Default) { PapersKey.derive(phrase) }
        // Once given here, the phrase must be the same one: checked against a one-way digest kept beside it.
        val digest = File(folder(activity), "device.check")
        if (digest.exists() && !MessageDigest.isEqual(digest.readBytes(), check(master))) {
            master.fill(0)
            return "Ce n'est pas la phrase des documents de ce téléphone."
        }
        if (!hasDeviceKey(activity) && biometricAvailable(activity)) {
            runCatching {
                deleteKeystoreKey()
                val key = keystoreKey(create = true) ?: error("no key")
                val cipher = Cipher.getInstance("AES/GCM/NoPadding").apply { init(Cipher.ENCRYPT_MODE, key) }
                val ok = prompt(activity, cipher, "Garder la phrase pour l'empreinte") ?: error("cancelled")
                val sealed = ok.iv + ok.doFinal(master)
                withContext(Dispatchers.IO) {
                    folder(activity).mkdirs()
                    keyFile(activity).writeBytes(sealed)
                }
            }
        }
        withContext(Dispatchers.IO) {
            folder(activity).mkdirs()
            File(folder(activity), "device.check").writeBytes(check(master))
        }
        open(activity, master)
        return null
    }

    /** A one-way check of the phrase (not the key itself): HMAC of a fixed word under the derived key. */
    private fun check(master: ByteArray): ByteArray =
        javax.crypto.Mac.getInstance("HmacSHA256").apply { init(javax.crypto.spec.SecretKeySpec(master, "HmacSHA256")) }
            .doFinal("akashic papers check".toByteArray(Charsets.UTF_8))

    /** Whether the hub already holds documents for this phrase (asked before keeping a first phrase); it may not be able to tell. */
    suspend fun phraseOnHub(context: Context, phrase: String): HubPresence {
        val master = withContext(Dispatchers.Default) { PapersKey.derive(phrase) }
        val keys = CacheKeys(master)
        master.fill(0)
        val client = hub(context, keys) ?: return HubPresence.ABSENT
        val probe = File(folder(context), "probe")
        return try { PapersStore(probe, keys) { client }.existsOnHub() } finally { probe.deleteRecursively() }
    }

    private fun hub(context: Context, keys: CacheKeys): CacheClient? {
        val p = context.applicationContext.getSharedPreferences("sync", Context.MODE_PRIVATE)
        val url = p.getString("hubUrl", "").orEmpty()
        val token = p.getString("token", "").orEmpty()
        return if (url.isNotEmpty() && token.isNotEmpty()) CacheClient(url, token, keys, "Téléphone ${Build.MODEL}") else null
    }

    private fun open(context: Context, master: ByteArray) {
        val keys = CacheKeys(master)
        master.fill(0)
        val client = hub(context, keys)
        store = PapersStore(File(folder(context), keys.storeId), keys) { client }
    }

    fun lock() { store = null; stepOutUntil = 0L }

    // Handing over to the camera or the file picker stops Akashic like putting it away would, and locking then would
    // drop what comes back. [stepOut] marks such a handover: a stop within [STEP_OUT_MS] keeps the documents open;
    // later (or any other stop) locks as before.
    private const val STEP_OUT_MS = 3 * 60_000L
    @Volatile private var stepOutUntil = 0L
    private val lockLater = android.os.Handler(android.os.Looper.getMainLooper())

    /** Just before launching the camera or the picker. */
    fun stepOut() { stepOutUntil = System.currentTimeMillis() + STEP_OUT_MS }

    /** ON_STOP: locks, unless a handover is under way (then locks when its time is up, if still away). */
    fun onAppStopped() {
        val left = stepOutUntil - System.currentTimeMillis()
        if (left <= 0) { lock(); return }
        lockLater.removeCallbacksAndMessages(null)
        lockLater.postDelayed({ if (stepOutUntil != 0L && System.currentTimeMillis() >= stepOutUntil) lock() }, left)
    }

    /** ON_START: back from the handover (too late: locked). */
    fun onAppStarted() {
        lockLater.removeCallbacksAndMessages(null)
        if (stepOutUntil != 0L && System.currentTimeMillis() > stepOutUntil) lock()
        stepOutUntil = 0L
    }

    /** « Oublier sur ce téléphone »: the kept key and the sealed copies here go; the hub keeps its copy. */
    fun forget(context: Context) {
        lock()
        deleteKeystoreKey()
        folder(context).deleteRecursively()
    }
}
