package com.akashicrecords.music

// The matching of desktop RelinkMovedFiles (MusicLibraryScanner), for the phone's MusicLibrary.scanAndSync: a new
// file and a row whose file is gone are the same track when their file name is the same and unique on both sides,
// and, where both are known, the size (as the sync last saw the file) and the duration (within 2 s) agree.
object MusicRelink {
    /** A new file (id unused) or a vanished row (id = its MusicTrack.Id). Size 0 / duration null = not known. */
    data class Candidate(val path: String, val size: Long, val durationSeconds: Double?, val id: Int = 0)

    /** Row id -> path of the new file that row moves onto. */
    fun pairs(newFiles: List<Candidate>, vanished: List<Candidate>): Map<Int, String> {
        fun nameOf(path: String) = path.replace('\\', '/').substringAfterLast('/').lowercase()
        val newByName = newFiles.groupBy { nameOf(it.path) }.filterValues { it.size == 1 }.mapValues { it.value.first() }
        val goneByName = vanished.groupBy { nameOf(it.path) }.filterValues { it.size == 1 }.mapValues { it.value.first() }
        val out = HashMap<Int, String>()
        for ((name, file) in newByName) {
            val row = goneByName[name] ?: continue
            if (row.size > 0 && file.size > 0 && row.size != file.size) continue
            val a = row.durationSeconds
            val b = file.durationSeconds
            if (a != null && b != null && a > 0 && b > 0 && kotlin.math.abs(a - b) > 2.0) continue
            out[row.id] = file.path
        }
        return out
    }
}
