package com.akashicrecords.archives

import java.time.LocalDate
import java.time.LocalDateTime
import java.time.YearMonth

/**
 * When a photo was taken, read from its original file name, for pictures that carry no date inside (screenshots,
 * pictures saved from a messaging app). The date inside the picture (EXIF) wins when there is one; this is the
 * fallback. Same rule as the PC (src/AkashicRecords.Domain/PhotoNameDate.cs); both pass tests/photo-name-dates.tsv.
 */
object PhotoNameDate {
    private val pattern = Regex(
        "(?<![A-Za-z0-9])((?:19|20)\\d{2})[-_.]?(0[1-9]|1[0-2])[-_.]?(0[1-9]|[12]\\d|3[01])" +
            "(?:[ _\\-T.]+(?:at\\s+|à\\s+)?([01]\\d|2[0-3])[-_.:h]?([0-5]\\d)[-_.:m]?([0-5]\\d)\\d{0,3})?(?![0-9])",
        RegexOption.IGNORE_CASE,
    )

    /** [fileName]: the original name, with or without its extension. */
    fun parse(fileName: String): LocalDateTime? {
        val name = fileName.substringAfterLast('/').let { n -> if (n.contains('.')) n.substringBeforeLast('.') else n }
        for (m in pattern.findAll(name)) {
            val g = m.groupValues
            val (y, mo, d) = Triple(g[1].toInt(), g[2].toInt(), g[3].toInt())
            if (y < 1990 || d > YearMonth.of(y, mo).lengthOfMonth()) continue
            return if (g[4].isNotEmpty()) LocalDateTime.of(y, mo, d, g[4].toInt(), g[5].toInt(), g[6].toInt())
            else LocalDate.of(y, mo, d).atStartOfDay()
        }
        return null
    }
}
