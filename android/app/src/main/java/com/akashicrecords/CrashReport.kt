package com.akashicrecords

import android.app.Activity
import android.app.AlertDialog
import android.content.ClipData
import android.content.ClipboardManager
import android.content.Context
import android.widget.ScrollView
import android.widget.TextView
import android.widget.Toast
import java.io.File
import java.io.PrintWriter
import java.io.StringWriter
import java.time.LocalDateTime

// The app closing on an error leaves nothing to read without a cable (the phone's log stays on the phone). The error
// that closed it is written to a file of the app, and the next opening shows it once, with « Copier », so it can be
// sent as text or a screenshot.
object CrashReport {
    private const val FILE = "last-crash.txt"

    fun install(context: Context) {
        val app = context.applicationContext
        val previous = Thread.getDefaultUncaughtExceptionHandler()
        Thread.setDefaultUncaughtExceptionHandler { thread, error ->
            runCatching {
                val trace = StringWriter().also { error.printStackTrace(PrintWriter(it)) }.toString()
                val version = runCatching { app.packageManager.getPackageInfo(app.packageName, 0).versionName }.getOrNull()
                File(app.filesDir, FILE).writeText("${LocalDateTime.now()} · version $version · fil ${thread.name}\n\n${trace.take(12000)}")
            }
            previous?.uncaughtException(thread, error)
        }
    }

    /** Shows the error of the last crash, if any, then forgets it. */
    fun showIfAny(activity: Activity) {
        val file = File(activity.filesDir, FILE)
        if (!file.exists()) return
        val text = runCatching { file.readText() }.getOrDefault("")
        file.delete()
        if (text.isBlank()) return
        val body = TextView(activity).apply {
            this.text = text
            setTextIsSelectable(true)
            textSize = 11f
            setPadding(40, 24, 40, 24)
        }
        AlertDialog.Builder(activity)
            .setTitle("L'application s'est fermée sur une erreur")
            .setView(ScrollView(activity).apply { addView(body) })
            .setPositiveButton("Copier") { _, _ ->
                val clipboard = activity.getSystemService(Context.CLIPBOARD_SERVICE) as ClipboardManager
                clipboard.setPrimaryClip(ClipData.newPlainText("Erreur Akashic", text))
                Toast.makeText(activity, "Erreur copiée", Toast.LENGTH_SHORT).show()
            }
            .setNegativeButton("Fermer", null)
            .show()
    }
}
