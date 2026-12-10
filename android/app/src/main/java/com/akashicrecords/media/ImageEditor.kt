package com.akashicrecords.media

import android.graphics.Bitmap
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.PickVisualMediaRequest
import androidx.activity.result.contract.ActivityResultContracts
import android.graphics.Matrix
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.gestures.awaitEachGesture
import androidx.compose.foundation.gestures.awaitFirstDown
import androidx.compose.foundation.gestures.calculateCentroid
import androidx.compose.foundation.gestures.calculatePan
import androidx.compose.foundation.gestures.calculateZoom
import androidx.compose.foundation.gestures.detectDragGestures
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.systemGestureExclusion
import androidx.compose.foundation.verticalScroll
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.safeDrawingPadding
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Checkbox
import androidx.compose.material3.CheckboxDefaults
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Slider
import androidx.compose.material3.SliderDefaults
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.staticCompositionLocalOf
import com.akashicrecords.ClassicMaterial
import com.akashicrecords.style.LocalProvidedSectionStyle
import com.akashicrecords.style.ProvideSectionStyle
import com.akashicrecords.style.SectionStyle
import com.akashicrecords.style.isNewLook
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateListOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clipToBounds
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.ColorFilter
import androidx.compose.ui.graphics.ImageBitmap
import androidx.compose.ui.graphics.Path
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.StrokeJoin
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.IntOffset
import androidx.compose.ui.unit.IntSize
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
import com.akashicrecords.Palette
import com.akashicrecords.archives.AlbumPickerDialog
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.slot.ProfileSlot
import com.akashicrecords.sync.HubCompute
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.io.File
import kotlin.math.abs
import kotlin.math.hypot
import kotlin.math.max
import kotlin.math.min
import kotlin.math.roundToInt

/** The crop, as fractions (0..1) of the rotated picture. */
private data class Crop(val l: Float, val t: Float, val r: Float, val b: Float) {
    val full get() = l <= 0f && t <= 0f && r >= 1f && b >= 1f
    fun turnedRight() = Crop(1f - b, l, 1f - t, r)
    fun turnedLeft() = Crop(t, 1f - r, b, 1f - l)
}

private val FULL = Crop(0f, 0f, 1f, 1f)
private const val MIN_CROP = 0.05f

/** A brush stroke of the AI zone: points as fractions (0..1) of the unturned picture, width as a fraction of its width. */
private data class ZoneStroke(val points: List<Offset>, val width: Float, val hide: Boolean = false)

/**
 * Full-screen editor of a picture already in the app: ⟲ ⟳ quarter turns, a crop frame drawn on the picture
 * (drag its corners, or inside it to move it), Contraste and Saturation. The controls are in the bars above and
 * under the picture, never over it. The preview is a small copy; « Enregistrer » redoes it all on the full
 * picture, writes the new file next to the current one and points [table] row [id] at it (see [ImageEdits]).
 *
 * [source] finds the full picture (a local file, or the hub's copy for an Archives photo). [onChanged] gets the
 * row's new path, after a save or « Revenir à l'original ».
 *
 * When the phone is paired, « IA » turns the bars into the AI request (done by a PC with ComfyUI through the hub,
 * never on the phone): a sentence, a zone painted on the picture with the finger and/or named in a few words, erase
 * first or not, or « Restaurer ». The result comes back later as an edit of the picture.
 */
@Composable
fun ImageEditor(
    table: String,
    id: Int,
    currentPath: String,
    source: suspend () -> File?,
    onClose: () -> Unit,
    onChanged: (String) -> Unit,
    // An Archives photo only: « Garder comme photo à part » in « Versions » (the text says what was done, and the new
    // photo's id).
    onKeptApart: ((String, Int) -> Unit)? = null,
    // The calling screen's section style: opened from a redesigned screen (Nouveau), the editor takes its paper, ink
    // and accent; from a classic one (none provided), the classic Palette.
    look: SectionStyle? = LocalProvidedSectionStyle.current,
) {
    val s = look?.takeIf { isNewLook() }
    if (s != null) ProvideSectionStyle(s) {
        CompositionLocalProvider(LocalEditorInk provides EditorInk(s.page, s.card, s.chip, s.ink, s.inkMuted, s.inkFaint, s.accentInk)) {
            ImageEditorBody(table, id, currentPath, source, onClose, onChanged, onKeptApart)
        }
    } else ClassicMaterial { ImageEditorBody(table, id, currentPath, source, onClose, onChanged, onKeptApart) }
}

/** The editor's colours: the classic [Palette], or the calling section's tokens in the Nouveau style. */
private data class EditorInk(
    val page: Color, val panel: Color, val track: Color,
    val text: Color, val muted: Color, val faint: Color, val accent: Color,
)

private val ClassicInk = EditorInk(Palette.AppBg, Palette.Surface1, Palette.Surface3, Palette.Text, Palette.TextMuted, Palette.TextFaint, Palette.Accent)

private val LocalEditorInk = staticCompositionLocalOf { ClassicInk }

@Composable
private fun ImageEditorBody(
    table: String,
    id: Int,
    currentPath: String,
    source: suspend () -> File?,
    onClose: () -> Unit,
    onChanged: (String) -> Unit,
    // An Archives photo only: « Garder comme photo à part » in « Versions » (the text says what was done, and the new
    // photo's id).
    onKeptApart: ((String, Int) -> Unit)? = null,
) {
    val context = LocalContext.current
    val ink = LocalEditorInk.current
    val scope = rememberCoroutineScope()
    var file by remember { mutableStateOf<File?>(null) }
    var preview by remember { mutableStateOf<Bitmap?>(null) }
    var message by remember { mutableStateOf<String?>("Chargement…") }
    var busy by remember { mutableStateOf(false) }
    var turns by remember { mutableIntStateOf(0) }
    var crop by remember { mutableStateOf(FULL) }
    var cropping by remember { mutableStateOf(false) }
    var contrast by remember { mutableFloatStateOf(0f) }
    var saturation by remember { mutableFloatStateOf(0f) }
    val edited = ImageEdits.isEdited(currentPath)
    // AI edits exist in a profile slot only (the PC works for it blind); upscaling stays everywhere, outside this editor.
    val aiAvailable = remember { ProfileSlot.active && HubCompute.canAsk(context) }
    var aiMode by remember { mutableStateOf(false) }
    var prompt by remember { mutableStateOf("") }
    var zoneWords by remember { mutableStateOf("") }
    var eraseFirst by remember { mutableStateOf(false) }
    // Off (the default): the PC puts the picture's own pixels back where the AI changed nothing and removes its colour cast.
    var keepColors by remember { mutableStateOf(false) }
    var brushing by remember { mutableIntStateOf(0) } // 0 off, 1 the zone, 2 what to hide from the AI
    val painting = brushing != 0
    var brush by remember { mutableFloatStateOf(0.06f) }
    val strokes = remember { mutableStateListOf<ZoneStroke>() }
    var tries by remember { mutableIntStateOf(1) }
    var engine by remember { mutableStateOf("kontext") }
    // The profile's styles (data/Styles.kt), read once; a Qwen prompt that calls one goes to the PC opened on the profile.
    var styles by remember { mutableStateOf<List<com.akashicrecords.data.Style>>(emptyList()) }
    LaunchedEffect(Unit) {
        if (ProfileSlot.active) styles = withContext(Dispatchers.IO) {
            runCatching { com.akashicrecords.data.AkashicDatabase.get(context).styleDao().getAll() }.getOrDefault(emptyList())
        }
    }
    val calledStyles = if (ProfileSlot.active && engine == "qwen") com.akashicrecords.data.matchingStyles(prompt, styles) else emptyList()
    // The view's zoom (1 = whole picture) and shift: two fingers zoom and move, one finger paints (or moves when not
    // painting). Back to the whole picture for cropping and turning.
    var zoom by remember { mutableFloatStateOf(1f) }
    var pan by remember { mutableStateOf(Offset.Zero) }
    fun wholeView() { zoom = 1f; pan = Offset.Zero }

    LaunchedEffect(currentPath) {
        val (f, bmp) = withContext(Dispatchers.IO) {
            val f = runCatching { source() }.getOrNull()?.takeIf { com.akashicrecords.slot.DataFiles.exists(it) }
            f to f?.let { runCatching { ImageEdits.decodeUpright(it, 1600) }.getOrNull() }
        }
        file = f
        preview = bmp
        message = when {
            f == null -> "Image introuvable sur ce téléphone (hors ligne ?)."
            bmp == null -> "Image illisible."
            else -> null
        }
    }

    val shown: ImageBitmap? = remember(preview, turns) {
        preview?.let { b ->
            if (turns == 0) b.asImageBitmap()
            else Bitmap.createBitmap(b, 0, 0, b.width, b.height, Matrix().apply { postRotate(90f * turns) }, true).asImageBitmap()
        }
    }
    val c = contrast.roundToInt()
    val s = saturation.roundToInt()
    val filter = remember(c, s) {
        if (c == 0 && s == 0) null else ColorFilter.colorMatrix(androidx.compose.ui.graphics.ColorMatrix(ImageEdits.colorMatrix(c, s).array))
    }

    fun save() {
        val f = file ?: return
        busy = true
        message = "Enregistrement…"
        scope.launch {
            // The new file and the row pointing at it go together, even if the screen closes meanwhile (no file left
            // without its row, no edit lost).
            withContext(kotlinx.coroutines.NonCancellable) {
                runCatching {
                    val saved = ImageEdits.save(context, f, currentPath, ImageEdits.Params(turns, crop.l, crop.t, crop.r, crop.b, c, s))
                    ImageEdits.apply(context, table, id, saved)
                    saved.path
                }
            }.onSuccess { onChanged(it); onClose() }
                .onFailure { message = "Échec : ${it.message ?: it.javaClass.simpleName}"; busy = false }
        }
    }

    // The zone (or what is hidden from the AI) as a mask at the preview's size: white where painted (the PC scales it
    // to the full picture).
    fun zoneMask(hide: Boolean = false): Bitmap? {
        val p = preview ?: return null
        if (strokes.none { it.hide == hide }) return null
        val mask = Bitmap.createBitmap(p.width, p.height, Bitmap.Config.ARGB_8888)
        val canvas = android.graphics.Canvas(mask)
        canvas.drawColor(android.graphics.Color.BLACK)
        val paint = android.graphics.Paint().apply {
            color = android.graphics.Color.WHITE; style = android.graphics.Paint.Style.STROKE; isAntiAlias = true
            strokeCap = android.graphics.Paint.Cap.ROUND; strokeJoin = android.graphics.Paint.Join.ROUND
        }
        for (s in strokes.filter { it.hide == hide }) {
            paint.strokeWidth = s.width * p.width
            val path = android.graphics.Path()
            path.moveTo(s.points[0].x * p.width, s.points[0].y * p.height)
            for (pt in s.points.drop(1)) path.lineTo(pt.x * p.width, pt.y * p.height)
            if (s.points.size == 1) path.lineTo(s.points[0].x * p.width + 0.5f, s.points[0].y * p.height)
            canvas.drawPath(path, paint)
        }
        return mask
    }


    fun sendToAi(kind: String) {
        if (kind == "edit" && prompt.isBlank()) { message = "Écris d'abord ce qu'il faut changer."; return }
        if (kind == "edit" && engine == "sdxl" && strokes.none { !it.hide } && zoneWords.isBlank()) { message = "RealVisXL redessine seulement une zone : peins-la ou nomme-la."; return }
        brushing = 0
        busy = true
        message = "Envoi…"
        scope.launch {
            if (ProfileSlot.active) {
                // Left sealed in the slot's own store for the PC (SlotJobs); the result comes back through the slot's sync.
                val sent = com.akashicrecords.slot.SlotJobs.request(
                    context, kind, table, id.toLong(), if (kind == "edit") prompt.trim() else null,
                    if (kind == "edit") zoneMask() else null, zoneWords.trim().ifEmpty { null }.takeIf { kind == "edit" }, eraseFirst && kind == "edit",
                    if (kind == "edit") engine else "kontext", if (kind == "edit") zoneMask(hide = true) else null,
                    keepColors = keepColors && kind == "edit",
                    styles = if (kind == "edit") calledStyles.map { it.Name } else emptyList(),
                )
                busy = false
                message = sent.failure ?: if (sent.viaProfile)
                    "Envoyée, en attente : le PC n'a pas encore ce style (ouvre une fois le profil sur le PC, ou mets Akashic à jour). L'image modifiée arrivera ensuite d'elle-même (Revenir à l'original restera possible)."
                else "Envoyée au PC : l'image modifiée arrivera dans quelques minutes, dès qu'Akashic y tourne (Revenir à l'original restera possible)."
                return@launch
            }
            val failure = HubCompute.requestEdit(
                context, table, id.toLong(), kind, if (kind == "edit") prompt.trim() else null,
                if (kind == "edit") zoneMask() else null, zoneWords.trim().ifEmpty { null }.takeIf { kind == "edit" }, eraseFirst && kind == "edit",
                tries, if (kind == "edit") engine else "kontext", if (kind == "edit") zoneMask(hide = true) else null,
                keepColors = keepColors && kind == "edit",
            )
            busy = false
            message = failure ?: if (tries > 1) "Envoyée : $tries versions à choisir d'ici quelques minutes dans Plus → Agrandir et IA."
                else "Envoyée : l'image modifiée arrivera d'ici quelques minutes (Revenir à l'original restera possible)."
        }
    }

    // « Rattraper les couleurs »: for a picture edited by the AI before the PC corrected every edit (EditColorFix).
    // With an original (« Avec mon original… »): a picture of Akashic ([file]) or of the phone's gallery ([original]),
    // read, never copied.
    fun fixColors(original: android.net.Uri? = null, file: File? = null) {
        busy = true
        message = "Comparaison avec l'original…"
        scope.launch {
            val outcome = runCatching {
                when {
                    file != null -> EditColorFix.runWithFile(context, currentPath, file)
                    original != null -> EditColorFix.runWith(context, currentPath, original)
                    else -> EditColorFix.run(context, currentPath)
                }
            }
                .getOrElse { EditColorFix.Outcome(null, "Échec : ${it.message ?: it.javaClass.simpleName}") }
            val saved = outcome.saved
            if (saved == null) {
                message = outcome.why
                busy = false
                return@launch
            }
            withContext(kotlinx.coroutines.NonCancellable) { ImageEdits.apply(context, table, id, saved) } // the new file never left without its row
            if (outcome.approximate) android.widget.Toast.makeText(context,
                "L'image ne se superpose plus à l'original : seules les couleurs d'ensemble ont été reprises. Étape précédente pour revenir.",
                android.widget.Toast.LENGTH_LONG).show()
            onChanged(saved.path)
            onClose()
        }
    }

    val pickOriginal = rememberLauncherForActivityResult(ActivityResultContracts.PickVisualMedia()) { uri -> if (uri != null) fixColors(uri) }
    var choosingOriginal by remember { mutableStateOf(false) }
    if (choosingOriginal) OriginalPicker(
        currentPath,
        onDismiss = { choosingOriginal = false },
        onGallery = { choosingOriginal = false; pickOriginal.launch(PickVisualMediaRequest(ActivityResultContracts.PickVisualMedia.ImageOnly)) },
        onPick = { f -> choosingOriginal = false; fixColors(file = f) },
    )

    // « Versions »: every version kept of this picture (ImageEdits.versions); a tap makes one the current picture.
    var versions by remember { mutableStateOf<List<ImageEdits.Version>>(emptyList()) }
    var showVersions by remember { mutableStateOf(false) }
    // « Garder à part… » under the strip: the chosen version becomes a photo of its own (ImageEdits.keepApart).
    val canKeepApart = table == "Photo" && onKeptApart != null
    var selectedVersion by remember { mutableStateOf<String?>(null) } // the version chosen in the strip (null = the current one)
    var keepingApart by remember { mutableStateOf<String?>(null) } // the version waiting for its album
    var photoAlbum by remember { mutableStateOf<Int?>(null) }
    LaunchedEffect(id, canKeepApart) {
        if (canKeepApart) photoAlbum = withContext(Dispatchers.IO) { AkashicDatabase.get(context).photoDao().getById(id)?.AlbumId }
    }
    LaunchedEffect(currentPath) { versions = runCatching { ImageEdits.versions(context, currentPath) }.getOrDefault(emptyList()) }

    fun useVersion(path: String) {
        busy = true
        scope.launch {
            ImageEdits.useVersion(context, table, id, path)
                .onSuccess { onChanged(it); onClose() }
                .onFailure { message = it.message; busy = false }
        }
    }

    keepingApart?.let { version ->
        AlbumPickerDialog(
            AkashicDatabase.get(context), title = ImageEdits.KEEP_APART, current = photoAlbum, confirm = "Garder",
            question = "La version choisie devient une photo à part (une copie), dans l'album choisi. La photo actuelle ne change pas.",
            onPicked = { choice ->
                keepingApart = null
                busy = true
                message = "Copie de la version…"
                scope.launch {
                    ImageEdits.keepApart(context, id, version, choice.id)
                        .onSuccess { newId ->
                            val where = if (choice.id == null) "sans album" else "dans « ${choice.name} »"
                            onKeptApart?.invoke("Version gardée comme photo à part, $where.", newId)
                            onClose()
                        }
                        .onFailure { message = it.message; busy = false }
                }
            },
            onDismiss = { keepingApart = null },
        )
    }

    fun undo() {
        busy = true
        scope.launch {
            ImageEdits.undo(context, table, id, currentPath)
                .onSuccess { onChanged(it); onClose() }
                .onFailure { message = it.message; busy = false }
        }
    }

    fun revert() {
        busy = true
        scope.launch {
            ImageEdits.revert(context, table, id, currentPath)
                .onSuccess { onChanged(it); onClose() }
                .onFailure { message = it.message; busy = false }
        }
    }

    var confirmFinal by remember { mutableStateOf(false) }
    if (confirmFinal) ConfirmMakeFinal(
        onConfirm = {
            confirmFinal = false
            busy = true
            message = "Finalisation…"
            scope.launch {
                ImageEdits.makeFinal(context, table, id)
                    .onSuccess { onChanged(it); onClose() }
                    .onFailure { message = it.message; busy = false }
            }
        },
        onDismiss = { confirmFinal = false },
    )

    Dialog(onDismissRequest = { if (!busy) onClose() }, properties = DialogProperties(usePlatformDefaultWidth = false)) {
        // Kept inside the system bars (3-button navigation must not cover the sliders), and the bottom panel scrolls
        // when it is taller than half the screen, so « Saturation » and « Versions » stay reachable.
        BoxWithConstraints(Modifier.fillMaxSize().background(ink.page).safeDrawingPadding()) {
        val panelMax = maxHeight * 0.5f
        Column(Modifier.fillMaxSize()) {
            // Top bar: leave, what is going on, save.
            Row(Modifier.fillMaxWidth().padding(horizontal = 4.dp), verticalAlignment = Alignment.CenterVertically) {
                TextButton(enabled = !busy, onClick = onClose) { Text("Annuler") }
                Text(
                    message ?: "Modifier l'image",
                    fontSize = 13.sp,
                    color = ink.muted,
                    textAlign = TextAlign.Center,
                    maxLines = 2,
                    overflow = TextOverflow.Ellipsis,
                    modifier = Modifier.weight(1f),
                )
                TextButton(enabled = !busy && shown != null, onClick = { save() }) { Text("Enregistrer") }
            }

            // The picture, with the crop frame drawn on it (the tool itself).
            // Inset from the screen sides (32 dp) and kept out of the system back gesture, so dragging a crop handle
            // near an edge does not close the editor.
            BoxWithConstraints(
                Modifier.weight(1f).fillMaxWidth().padding(horizontal = 32.dp, vertical = 12.dp).systemGestureExclusion(),
                contentAlignment = Alignment.Center,
            ) {
                val img = shown
                if (img == null) {
                    if (message == "Chargement…") CircularProgressIndicator(color = ink.accent)
                    return@BoxWithConstraints
                }
                val boxW = constraints.maxWidth.toFloat()
                val boxH = constraints.maxHeight.toFloat()
                val scale = min(boxW / img.width, boxH / img.height)
                val fitW = img.width * scale
                val fitH = img.height * scale
                // Where the picture is drawn: fitted and centred, then zoomed around the centre and shifted.
                val dw = fitW * zoom
                val dh = fitH * zoom
                val ox = (boxW - dw) / 2f + pan.x
                val oy = (boxH - dh) / 2f + pan.y
                // How far it may be shifted: up to its edges when it is larger than the box, not at all otherwise.
                fun limited(p: Offset, z: Float) = Offset(
                    p.x.coerceIn(-max(0f, (fitW * z - boxW) / 2f), max(0f, (fitW * z - boxW) / 2f)),
                    p.y.coerceIn(-max(0f, (fitH * z - boxH) / 2f), max(0f, (fitH * z - boxH) / 2f)),
                )
                val touch = with(LocalDensity.current) { 32.dp.toPx() }
                val handle = with(LocalDensity.current) { 7.dp.toPx() }
                val line = with(LocalDensity.current) { 2.dp.toPx() }
                val zoneColor = Color(0xFFFF3030).copy(alpha = 0.45f)
                val hideColor = Color(0xFF14141A).copy(alpha = 0.85f) // hidden from the AI: nearly black
                Canvas(
                    Modifier.fillMaxSize().clipToBounds().pointerInput(painting, cropping, brushing, brush, boxW, boxH, fitW, fitH) {
                        // Two fingers zoom and move the view; one finger paints the AI zone (on the unturned picture
                        // only), or moves the zoomed view when not painting. Cropping has its own handles below.
                        if (cropping) return@pointerInput
                        val slop = viewConfiguration.touchSlop
                        awaitEachGesture {
                            val down = awaitFirstDown(requireUnconsumed = false)
                            var stroke = false
                            var moved = false
                            var twoFingers = false
                            while (true) {
                                val event = awaitPointerEvent()
                                val pressed = event.changes.filter { it.pressed }
                                if (pressed.isEmpty()) break
                                // Read at each event: the view changes during the gesture.
                                fun frac(p: Offset): Offset {
                                    val w = fitW * zoom
                                    val h = fitH * zoom
                                    val left = (boxW - w) / 2f + pan.x
                                    val top = (boxH - h) / 2f + pan.y
                                    return Offset(((p.x - left) / w).coerceIn(0f, 1f), ((p.y - top) / h).coerceIn(0f, 1f))
                                }
                                if (pressed.size >= 2) {
                                    // A second finger: the stroke the first one began was not meant, it goes.
                                    if (stroke) { strokes.removeAt(strokes.lastIndex); stroke = false }
                                    twoFingers = true
                                    val centre = event.calculateCentroid() - Offset(boxW / 2f, boxH / 2f)
                                    val z = (zoom * event.calculateZoom()).coerceIn(1f, 8f)
                                    // The point under the fingers stays under them, then follows them.
                                    val p = centre - (centre - pan) * (z / zoom) + event.calculatePan()
                                    zoom = z
                                    pan = limited(p, z)
                                    event.changes.forEach { it.consume() }
                                } else if (!twoFingers) {
                                    val change = pressed[0]
                                    if (!moved && (change.position - down.position).getDistance() > slop) moved = true
                                    if (moved && painting) {
                                        if (!stroke) {
                                            strokes.add(ZoneStroke(listOf(frac(down.position)), brush, hide = brushing == 2))
                                            stroke = true
                                        }
                                        val last = strokes.removeAt(strokes.lastIndex)
                                        strokes.add(last.copy(points = last.points + frac(change.position)))
                                        change.consume()
                                    } else if (moved && zoom > 1f) {
                                        pan = limited(pan + (change.position - change.previousPosition), zoom)
                                        change.consume()
                                    }
                                }
                            }
                            // A tap while painting leaves a dot.
                            if (painting && !moved && !twoFingers) {
                                val w = fitW * zoom
                                val h = fitH * zoom
                                val left = (boxW - w) / 2f + pan.x
                                val top = (boxH - h) / 2f + pan.y
                                val f = Offset(((down.position.x - left) / w).coerceIn(0f, 1f), ((down.position.y - top) / h).coerceIn(0f, 1f))
                                strokes.add(ZoneStroke(listOf(f), brush, hide = brushing == 2))
                            }
                        }
                    }.pointerInput(cropping, ox, oy, dw, dh) {
                        if (!cropping) return@pointerInput
                        var grab = -1 // 0 TL, 1 TR, 2 BR, 3 BL, 4 inside (move)
                        detectDragGestures(
                            onDragStart = { pos ->
                                val k = crop
                                val corners = listOf(
                                    Offset(ox + k.l * dw, oy + k.t * dh), Offset(ox + k.r * dw, oy + k.t * dh),
                                    Offset(ox + k.r * dw, oy + k.b * dh), Offset(ox + k.l * dw, oy + k.b * dh),
                                )
                                val near = corners.withIndex().minBy { (_, p) -> hypot(p.x - pos.x, p.y - pos.y) }
                                grab = when {
                                    hypot(near.value.x - pos.x, near.value.y - pos.y) <= touch -> near.index
                                    pos.x in corners[0].x..corners[2].x && pos.y in corners[0].y..corners[2].y -> 4
                                    else -> -1
                                }
                            },
                            onDragEnd = { grab = -1 },
                            onDragCancel = { grab = -1 },
                            onDrag = { change, drag ->
                                if (grab < 0) return@detectDragGestures
                                change.consume()
                                val dx = drag.x / dw
                                val dy = drag.y / dh
                                val k = crop
                                crop = when (grab) {
                                    0 -> k.copy(l = (k.l + dx).coerceIn(0f, k.r - MIN_CROP), t = (k.t + dy).coerceIn(0f, k.b - MIN_CROP))
                                    1 -> k.copy(r = (k.r + dx).coerceIn(k.l + MIN_CROP, 1f), t = (k.t + dy).coerceIn(0f, k.b - MIN_CROP))
                                    2 -> k.copy(r = (k.r + dx).coerceIn(k.l + MIN_CROP, 1f), b = (k.b + dy).coerceIn(k.t + MIN_CROP, 1f))
                                    3 -> k.copy(l = (k.l + dx).coerceIn(0f, k.r - MIN_CROP), b = (k.b + dy).coerceIn(k.t + MIN_CROP, 1f))
                                    else -> {
                                        val mx = dx.coerceIn(-k.l, 1f - k.r)
                                        val my = dy.coerceIn(-k.t, 1f - k.b)
                                        Crop(k.l + mx, k.t + my, k.r + mx, k.b + my)
                                    }
                                }
                            },
                        )
                    },
                ) {
                    drawImage(
                        img,
                        dstOffset = IntOffset(ox.roundToInt(), oy.roundToInt()),
                        dstSize = IntSize(dw.roundToInt().coerceAtLeast(1), dh.roundToInt().coerceAtLeast(1)),
                        colorFilter = filter,
                    )
                    for (s in strokes) {
                        val path = Path()
                        path.moveTo(ox + s.points[0].x * dw, oy + s.points[0].y * dh)
                        for (pt in s.points.drop(1)) path.lineTo(ox + pt.x * dw, oy + pt.y * dh)
                        if (s.points.size == 1) path.lineTo(ox + s.points[0].x * dw + 0.5f, oy + s.points[0].y * dh)
                        drawPath(path, if (s.hide) hideColor else zoneColor, style = Stroke(width = s.width * dw, cap = StrokeCap.Round, join = StrokeJoin.Round))
                    }
                    if (cropping || !crop.full) {
                        val l = ox + crop.l * dw
                        val t = oy + crop.t * dh
                        val r = ox + crop.r * dw
                        val b = oy + crop.b * dh
                        // What the crop leaves out, darkened (fully hidden once the frame is no longer being edited).
                        val shade = Color.Black.copy(alpha = if (cropping) 0.55f else 0.85f)
                        drawRect(shade, Offset(ox, oy), Size(dw, t - oy))
                        drawRect(shade, Offset(ox, b), Size(dw, oy + dh - b))
                        drawRect(shade, Offset(ox, t), Size(l - ox, b - t))
                        drawRect(shade, Offset(r, t), Size(ox + dw - r, b - t))
                        if (cropping) {
                            drawRect(ink.accent, Offset(l, t), Size(r - l, b - t), style = Stroke(line))
                            for (p in listOf(Offset(l, t), Offset(r, t), Offset(r, b), Offset(l, b))) {
                                drawCircle(ink.accent, handle, p)
                                drawCircle(ink.page, handle - line, p)
                            }
                        }
                    }
                }
            }

            // Bottom bars: turning and cropping, then the two sliders; or, in « IA » mode, the AI request.
            if (aiMode) Column(Modifier.fillMaxWidth().heightIn(max = panelMax).background(ink.panel).verticalScroll(rememberScrollState()).padding(horizontal = 8.dp, vertical = 4.dp)) {
                if (painting) {
                    // Painting: only the brush, so the picture gets the screen (two fingers zoom in on it).
                    Row(Modifier.fillMaxWidth().horizontalScroll(rememberScrollState()), verticalAlignment = Alignment.CenterVertically) {
                        TextButton(onClick = { brushing = 0 }) { Text("✓ Terminé", color = ink.accent) }
                        TextButton(enabled = strokes.any { it.hide == (brushing == 2) }, onClick = { strokes.removeAt(strokes.indexOfLast { it.hide == (brushing == 2) }) }) { Text("Annuler le trait") }
                        if (brushing == 1) TextButton(enabled = strokes.any { !it.hide }, onClick = { strokes.removeAll { !it.hide } }) { Text("Effacer la zone") }
                        else TextButton(enabled = strokes.any { it.hide }, onClick = { strokes.removeAll { it.hide } }) { Text("Tout montrer") }
                        TextButton(enabled = zoom > 1f, onClick = { wholeView() }) { Text("Image entière") }
                    }
                    Row(Modifier.fillMaxWidth().padding(horizontal = 8.dp), verticalAlignment = Alignment.CenterVertically) {
                        Text("Pinceau", fontSize = 13.sp, color = ink.muted, modifier = Modifier.width(72.dp))
                        Slider(
                            value = brush, onValueChange = { brush = it }, valueRange = 0.01f..0.2f,
                            colors = SliderDefaults.colors(thumbColor = ink.accent, activeTrackColor = ink.accent, inactiveTrackColor = ink.track),
                            modifier = Modifier.weight(1f),
                        )
                    }
                    Text(
                        if (brushing == 2) "Noircis ce que l'IA ne doit pas voir. Deux doigts pour zoomer et te déplacer."
                        else "Peins la zone à changer. Deux doigts pour zoomer et te déplacer.",
                        fontSize = 12.sp, color = ink.muted, modifier = Modifier.padding(horizontal = 8.dp, vertical = 2.dp),
                    )
                } else {
                Row(Modifier.fillMaxWidth().horizontalScroll(rememberScrollState()), verticalAlignment = Alignment.CenterVertically) {
                    TextButton(enabled = !busy, onClick = { aiMode = false; brushing = 0 }) { Text("← Retouches") }
                    TextButton(enabled = !busy && turns == 0, onClick = { brushing = 1; cropping = false }) {
                        Text(if (strokes.any { !it.hide }) "Peindre la zone ✓" else "Peindre la zone")
                    }
                    TextButton(enabled = !busy && turns == 0, onClick = { brushing = 2; cropping = false }) {
                        Text(if (strokes.any { it.hide }) "Cacher à l'IA ✓" else "Cacher à l'IA")
                    }
                    TextButton(enabled = !busy && shown != null, onClick = { sendToAi("restore") }) { Text("Restaurer") }
                    if (zoom > 1f) TextButton(onClick = { wholeView() }) { Text("Image entière") }
                }
                if (strokes.any { it.hide }) Text(
                    "Les parties noircies sont cachées à l'IA : elle ne voit que le reste, et elles reviennent telles quelles.",
                    fontSize = 12.sp, color = ink.muted, modifier = Modifier.padding(horizontal = 8.dp),
                )
                OutlinedTextField(
                    prompt, { prompt = it }, enabled = !busy, minLines = 2, maxLines = 3,
                    label = { Text("Ce qu'il faut changer, précisément (l'IA ne voit pas ta peinture)") },
                    placeholder = { Text("remove the woman with short black hair on the right edge") },
                    modifier = Modifier.fillMaxWidth().padding(horizontal = 8.dp),
                )
                // The profile's styles this prompt calls (Qwen only): their files go with the request (SlotJobs.StyleCopies).
                if (calledStyles.isNotEmpty()) {
                    Row(
                        Modifier.fillMaxWidth().horizontalScroll(rememberScrollState()).padding(start = 8.dp, end = 8.dp, top = 6.dp),
                        verticalAlignment = Alignment.CenterVertically,
                    ) {
                        for (s in calledStyles) Text(
                            "✓ ${s.Name}", fontSize = 13.sp, color = ink.accent,
                            modifier = Modifier.padding(end = 6.dp)
                                .background(ink.accent.copy(alpha = 0.12f), androidx.compose.foundation.shape.RoundedCornerShape(10.dp))
                                .padding(horizontal = 8.dp, vertical = 3.dp),
                        )
                    }
                }
                OutlinedTextField(
                    zoneWords, { zoneWords = it }, enabled = !busy, singleLine = true,
                    label = { Text("Ou la zone en quelques mots (« blue ball »)") },
                    modifier = Modifier.fillMaxWidth().padding(horizontal = 8.dp),
                )
                // How many versions (kept one in the computing screen), and which engine.
                Row(Modifier.fillMaxWidth().horizontalScroll(rememberScrollState()), verticalAlignment = Alignment.CenterVertically) {
                    // In a profile slot the PC does one version, put in place by itself: no choosing.
                    if (!ProfileSlot.active) Text("Essais", fontSize = 13.sp, color = ink.muted, modifier = Modifier.padding(start = 8.dp))
                    if (!ProfileSlot.active) for (n in listOf(1, 2, 4)) TextButton(enabled = !busy, onClick = { tries = n }) {
                        Text(if (tries == n) "✓$n" else "$n", color = if (tries == n) ink.accent else ink.text)
                    }
                    // A tap goes to the next engine: FLUX Kontext → RealVisXL → Qwen Image 2.1.
                    TextButton(enabled = !busy, onClick = { engine = when (engine) { "kontext" -> "sdxl"; "sdxl" -> "qwen"; else -> "kontext" } }) {
                        Text(when (engine) { "sdxl" -> "Moteur : RealVisXL (zone)"; "qwen" -> "Moteur : Qwen Image 2.1"; else -> "Moteur : FLUX Kontext" })
                    }
                    TextButton(enabled = !busy, onClick = { keepColors = !keepColors }) {
                        Text(if (keepColors) "Couleurs : celles de l'IA" else "Couleurs : corrigées", color = if (keepColors) ink.accent else ink.text)
                    }
                }
                Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                    Checkbox(eraseFirst, { eraseFirst = it }, enabled = !busy, colors = CheckboxDefaults.colors(checkedColor = ink.accent))
                    Text("Effacer d'abord la zone", fontSize = 13.sp, color = ink.text, modifier = Modifier.weight(1f))
                    TextButton(enabled = !busy && shown != null, onClick = { sendToAi("edit") }) { Text("Envoyer à l'IA") }
                }
                }
            } else Column(Modifier.fillMaxWidth().heightIn(max = panelMax).background(ink.panel).verticalScroll(rememberScrollState()).padding(horizontal = 8.dp, vertical = 4.dp)) {
                Row(Modifier.fillMaxWidth().horizontalScroll(rememberScrollState()), verticalAlignment = Alignment.CenterVertically) {
                    if (aiAvailable) TextButton(enabled = shown != null && !busy, onClick = { aiMode = true; cropping = false }) { Text("IA") }
                    // A turn drops the AI zone: it is painted on the stored picture's orientation.
                    TextButton(enabled = shown != null && !busy, onClick = { crop = crop.turnedLeft(); turns = (turns + 3) % 4; strokes.clear(); wholeView() }) { Text("⟲", fontSize = 20.sp) }
                    TextButton(enabled = shown != null && !busy, onClick = { crop = crop.turnedRight(); turns = (turns + 1) % 4; strokes.clear(); wholeView() }) { Text("⟳", fontSize = 20.sp) }
                    TextButton(enabled = shown != null && !busy, onClick = { cropping = !cropping; wholeView() }) {
                        Text(if (cropping) "✓ Recadrer" else "Recadrer", color = if (cropping) ink.accent else ink.text)
                    }
                    TextButton(enabled = !crop.full && !busy, onClick = { crop = FULL }) { Text("Sans recadrage") }
                    TextButton(enabled = !busy, onClick = {
                        turns = 0; crop = FULL; contrast = 0f; saturation = 0f; cropping = false; wholeView()
                    }) { Text("Réinitialiser") }
                }
                AdjustRow("Contraste", contrast, enabled = shown != null && !busy) { contrast = it }
                AdjustRow("Saturation", saturation, enabled = shown != null && !busy) { saturation = it }
                if (edited) Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                    Text("Image déjà modifiée", fontSize = 12.sp, color = ink.faint, modifier = Modifier.weight(1f).padding(start = 8.dp))
                    if (ImageEdits.hasPreviousStep(currentPath)) TextButton(enabled = !busy, onClick = { undo() }) { Text("Étape précédente") }
                    TextButton(enabled = !busy, onClick = { revert() }) { Text("Revenir à l'original") }
                    TextButton(enabled = !busy, onClick = { confirmFinal = true }) { Text("Rendre définitif") }
                }
                if (ProfileSlot.active) Row(Modifier.fillMaxWidth().horizontalScroll(rememberScrollState()), verticalAlignment = Alignment.CenterVertically) {
                    Text("Couleurs abîmées par l'IA ?", fontSize = 12.sp, color = ink.faint, modifier = Modifier.padding(start = 8.dp))
                    if (edited) TextButton(enabled = !busy, onClick = { fixColors() }) { Text("Rattraper les couleurs") }
                    TextButton(enabled = !busy, onClick = { choosingOriginal = true }) { Text("Avec mon original…") }
                }
                if (versions.size > 1) Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                    Text("${versions.size} versions gardées", fontSize = 12.sp, color = ink.faint, modifier = Modifier.weight(1f).padding(start = 8.dp))
                    TextButton(enabled = !busy, onClick = { showVersions = !showVersions }) {
                        Text(if (showVersions) "✓ Versions" else "Versions", color = if (showVersions) ink.accent else ink.text)
                    }
                }
                if (showVersions && versions.size > 1) {
                    Text(
                        if (canKeepApart) "Touche une version pour la choisir, puis « Reprendre cette version » ou « Garder à part… » (une nouvelle photo, une copie, dans l'album de ton choix)."
                        else "Touche une version pour la reprendre.",
                        fontSize = 12.sp, color = ink.faint, modifier = Modifier.padding(horizontal = 8.dp),
                    )
                    // An Archives photo: a tap selects (the bordered one, the current one at first); the actions under the strip act on it.
                    val chosen = versions.firstOrNull { it.path == selectedVersion } ?: versions.firstOrNull { it.current }
                    VersionStrip(
                        versions, enabled = !busy, allowCurrent = canKeepApart, selected = if (canKeepApart) chosen?.path else null,
                        // Classique keeps the strip's own Palette colours; Nouveau takes the section's ink.
                        colors = if (ink == ClassicInk) VersionStripColors()
                        else VersionStripColors(accent = ink.accent, tile = ink.track, muted = ink.muted, faint = ink.faint),
                    ) { v ->
                        if (canKeepApart) selectedVersion = v.path else useVersion(v.path)
                    }
                    if (canKeepApart) Row(Modifier.fillMaxWidth().padding(horizontal = 4.dp), verticalAlignment = Alignment.CenterVertically) {
                        TextButton(enabled = !busy && chosen != null && !chosen.current, onClick = { chosen?.let { useVersion(it.path) } }) {
                            Text("Reprendre cette version")
                        }
                        TextButton(enabled = !busy && chosen != null, onClick = { keepingApart = chosen?.path }) { Text("Garder à part…") }
                    }
                }
            }
        }
        }
    }
}

/** The confirmation before « Rendre définitif » ([ImageEdits.makeFinal]), shared by every entry point. */
@Composable
fun ConfirmMakeFinal(onConfirm: () -> Unit, onDismiss: () -> Unit) {
    AlertDialog(
        onDismissRequest = onDismiss,
        text = { Text(ImageEdits.FINAL_QUESTION) },
        confirmButton = { TextButton(onClick = onConfirm) { Text("Oui") } },
        dismissButton = { TextButton(onClick = onDismiss) { Text("Annuler") } },
    )
}

@Composable
private fun AdjustRow(label: String, value: Float, enabled: Boolean, onChange: (Float) -> Unit) {
    val ink = LocalEditorInk.current
    Row(Modifier.fillMaxWidth().padding(horizontal = 8.dp), verticalAlignment = Alignment.CenterVertically) {
        Text(label, fontSize = 13.sp, color = ink.muted, modifier = Modifier.width(84.dp))
        Slider(
            value = value,
            onValueChange = { onChange(if (abs(it) < 2f) 0f else it) }, // a little stickiness at 0 (unchanged)
            valueRange = -100f..100f,
            enabled = enabled,
            colors = SliderDefaults.colors(thumbColor = ink.accent, activeTrackColor = ink.accent, inactiveTrackColor = ink.track),
            modifier = Modifier.weight(1f),
        )
        Box(Modifier.width(44.dp), contentAlignment = Alignment.CenterEnd) {
            Text(value.roundToInt().let { if (it > 0) "+$it" else "$it" }, fontSize = 12.sp, color = ink.text)
        }
    }
}
