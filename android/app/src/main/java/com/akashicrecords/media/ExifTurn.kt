package com.akashicrecords.media

/**
 * The turn a picture's EXIF orientation tag (1..8) asks for to show it upright: a clockwise rotation in degrees,
 * then a horizontal mirror. Null for « normal » (1) or an unknown value. Pure, so it is unit-tested; the same
 * mapping as the editor's (ImageEdits.exifTurn), used by every grid, thumbnail and viewer (MediaFiles.decode).
 */
data class ExifTurn(val degrees: Int, val mirror: Boolean) {
    /** True when the turn swaps width and height (a quarter turn). */
    val quarter: Boolean get() = degrees == 90 || degrees == 270

    companion object {
        fun of(orientation: Int): ExifTurn? = when (orientation) {
            2 -> ExifTurn(0, true)     // FLIP_HORIZONTAL
            3 -> ExifTurn(180, false)  // ROTATE_180
            4 -> ExifTurn(180, true)   // FLIP_VERTICAL = rotate 180 then mirror
            5 -> ExifTurn(90, true)    // TRANSPOSE
            6 -> ExifTurn(90, false)   // ROTATE_90 (a phone held upright)
            7 -> ExifTurn(270, true)   // TRANSVERSE
            8 -> ExifTurn(270, false)  // ROTATE_270
            else -> null
        }
    }
}
