package com.akashicrecords.slot

import android.content.Context
import android.content.SharedPreferences
import org.json.JSONArray
import org.json.JSONObject
import java.io.File

/**
 * The settings of a profile slot (what ConfigStore keeps in SharedPreferences by default), as one keyed file of
 * the slot ("config\phone.json" in the default layout's terms, so stored under a keyed name, in the SlotFile
 * format). One instance per process; written at every apply/commit.
 */
internal class SlotPrefs private constructor(private val file: File) : SharedPreferences {
    private val values = HashMap<String, Any>()

    init {
        runCatching {
            if (file.isFile) {
                val o = JSONObject(String(DataFiles.readBytes(file), Charsets.UTF_8))
                for (k in o.keys()) {
                    val e = o.getJSONObject(k)
                    values[k] = when (e.getString("t")) {
                        "s" -> e.getString("v")
                        "b" -> e.getBoolean("v")
                        "i" -> e.getInt("v")
                        "l" -> e.getLong("v")
                        "f" -> e.getDouble("v").toFloat()
                        else -> e.getJSONArray("v").let { a -> (0 until a.length()).map { a.getString(it) }.toSet() }
                    }
                }
            }
        }
    }

    private fun store() {
        val o = JSONObject()
        synchronized(values) {
            for ((k, v) in values) {
                o.put(k, when (v) {
                    is String -> JSONObject().put("t", "s").put("v", v)
                    is Boolean -> JSONObject().put("t", "b").put("v", v)
                    is Int -> JSONObject().put("t", "i").put("v", v)
                    is Long -> JSONObject().put("t", "l").put("v", v)
                    is Float -> JSONObject().put("t", "f").put("v", v.toDouble())
                    else -> JSONObject().put("t", "ss").put("v", JSONArray((v as Set<*>).toList()))
                })
            }
        }
        DataFiles.writeBytes(file, o.toString().toByteArray(Charsets.UTF_8))
    }

    private inline fun <reified T> read(key: String?, default: T): T = synchronized(values) { values[key] as? T ?: default }

    override fun getAll(): MutableMap<String, *> = synchronized(values) { HashMap(values) }
    override fun getString(key: String?, defValue: String?): String? = synchronized(values) { values[key] as? String ?: defValue }
    @Suppress("UNCHECKED_CAST")
    override fun getStringSet(key: String?, defValues: MutableSet<String>?): MutableSet<String>? =
        synchronized(values) { (values[key] as? Set<String>)?.toMutableSet() ?: defValues }
    override fun getInt(key: String?, defValue: Int): Int = read(key, defValue)
    override fun getLong(key: String?, defValue: Long): Long = read(key, defValue)
    override fun getFloat(key: String?, defValue: Float): Float = read(key, defValue)
    override fun getBoolean(key: String?, defValue: Boolean): Boolean = read(key, defValue)
    override fun contains(key: String?): Boolean = synchronized(values) { values.containsKey(key) }
    override fun registerOnSharedPreferenceChangeListener(listener: SharedPreferences.OnSharedPreferenceChangeListener?) {}
    override fun unregisterOnSharedPreferenceChangeListener(listener: SharedPreferences.OnSharedPreferenceChangeListener?) {}

    override fun edit(): SharedPreferences.Editor = object : SharedPreferences.Editor {
        private val changes = LinkedHashMap<String, Any?>()
        private var clear = false
        override fun putString(key: String, value: String?) = apply { changes[key] = value }
        override fun putStringSet(key: String, values: MutableSet<String>?) = apply { changes[key] = values?.toSet() }
        override fun putInt(key: String, value: Int) = apply { changes[key] = value }
        override fun putLong(key: String, value: Long) = apply { changes[key] = value }
        override fun putFloat(key: String, value: Float) = apply { changes[key] = value }
        override fun putBoolean(key: String, value: Boolean) = apply { changes[key] = value }
        override fun remove(key: String) = apply { changes[key] = null }
        override fun clear() = apply { clear = true }
        override fun commit(): Boolean {
            synchronized(values) {
                if (clear) values.clear()
                for ((k, v) in changes) if (v == null) values.remove(k) else values[k] = v
            }
            return runCatching { store() }.isSuccess
        }
        override fun apply() { commit() }
    }

    companion object {
        @Volatile
        private var instance: SlotPrefs? = null

        fun get(context: Context): SharedPreferences =
            instance ?: synchronized(this) { instance ?: SlotPrefs(ProfileSlot.file(context, "config\\phone.json")).also { instance = it } }
    }
}
