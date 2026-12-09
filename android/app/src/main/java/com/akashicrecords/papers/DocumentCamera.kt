package com.akashicrecords.papers

import android.content.ActivityNotFoundException
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.graphics.Matrix
import android.media.ExifInterface
import android.widget.Toast
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.runtime.Composable
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.ui.platform.LocalContext
import androidx.core.content.FileProvider
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.io.ByteArrayOutputStream
import java.io.File

/**
 * « Photographier » (Documents): the phone's camera app takes a picture of a paper into one file in Akashic's cache;
 * it is read back upright (the camera's rotation applied, so the PC and the phone show it the right way up), the file
 * is deleted, and [onShot] gets the JPEG bytes to seal like an added picture. The vault stays open meanwhile
 * ([PapersSession.stepOut]). Returns the function that opens the camera.
 */
@Composable
fun rememberDocumentCamera(onShot: (ByteArray) -> Unit): () -> Unit {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    val file = File(context.cacheDir, "vault-camera/shot.jpg")
    val take = rememberLauncherForActivityResult(ActivityResultContracts.TakePicture()) { ok ->
        scope.launch {
            val bytes = withContext(Dispatchers.IO) {
                try { if (ok && file.length() > 0) upright(file) else null } finally { file.delete() }
            }
            if (bytes != null) onShot(bytes)
            else if (ok) Toast.makeText(context, "La photo n'a pas pu être lue.", Toast.LENGTH_LONG).show()
        }
    }
    return {
        file.parentFile?.mkdirs()
        file.delete()
        val uri = FileProvider.getUriForFile(context, "${context.packageName}.vaultcamera", file)
        PapersSession.stepOut()
        try { take.launch(uri) } catch (_: ActivityNotFoundException) {
            Toast.makeText(context, "Aucune appli d'appareil photo sur ce téléphone.", Toast.LENGTH_LONG).show()
        }
    }
}

// The shot turned as the camera says (EXIF orientation), re-encoded at quality 92; as it came if it does not decode.
private fun upright(file: File): ByteArray {
    val raw = file.readBytes()
    val degrees = runCatching {
        when (ExifInterface(file.path).getAttributeInt(ExifInterface.TAG_ORIENTATION, ExifInterface.ORIENTATION_NORMAL)) {
            ExifInterface.ORIENTATION_ROTATE_90 -> 90f
            ExifInterface.ORIENTATION_ROTATE_180 -> 180f
            ExifInterface.ORIENTATION_ROTATE_270 -> 270f
            else -> 0f
        }
    }.getOrDefault(0f)
    if (degrees == 0f) return raw
    val bitmap = BitmapFactory.decodeByteArray(raw, 0, raw.size) ?: return raw
    val turned = Bitmap.createBitmap(bitmap, 0, 0, bitmap.width, bitmap.height, Matrix().apply { postRotate(degrees) }, true)
    if (turned !== bitmap) bitmap.recycle()
    return ByteArrayOutputStream().use { out -> turned.compress(Bitmap.CompressFormat.JPEG, 92, out); turned.recycle(); out.toByteArray() }
}
