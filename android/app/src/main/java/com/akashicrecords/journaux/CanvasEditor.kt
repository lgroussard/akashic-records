package com.akashicrecords.journaux

import android.graphics.BitmapFactory
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.PickVisualMediaRequest
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.gestures.detectDragGestures
import androidx.compose.foundation.gestures.detectTapGestures
import androidx.compose.foundation.gestures.detectTransformGestures
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.grid.GridCells
import androidx.compose.foundation.lazy.grid.LazyVerticalGrid
import androidx.compose.foundation.lazy.grid.items
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.clipToBounds
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.Path
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontStyle
import androidx.compose.ui.unit.TextUnit
import androidx.compose.ui.graphics.TransformOrigin
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.layout.onSizeChanged
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.IntOffset
import androidx.compose.ui.unit.IntSize
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
import com.akashicrecords.Palette
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.data.ArtisticProject
import com.akashicrecords.data.CanvasConnector
import com.akashicrecords.data.CanvasElement
import com.akashicrecords.data.Observation
import com.akashicrecords.data.RefImage
import com.akashicrecords.data.Reference
import com.akashicrecords.media.LocalImage
import com.akashicrecords.media.MediaFiles
import com.akashicrecords.references.ReferenceStore
import com.akashicrecords.slot.DataFiles
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.util.UUID
import kotlin.math.abs
import kotlin.math.atan2
import kotlin.math.cos
import kotlin.math.hypot
import kotlin.math.max
import kotlin.math.min
import kotlin.math.roundToInt
import kotlin.math.sin

// The canvas of an artistic project, editable on the phone as on the PC (JournauxView): notes, images (from the
// phone's gallery or from Références), observation references, and arrows between them.
//
// Touch rules, all controls in the bar above the canvas (nothing floats over it):
// - one finger moves around the canvas, two fingers zoom;
// - a tap selects an element (or an arrow, by tapping near its line); a selected element follows the finger and
//   has a corner handle to resize it; the bar then offers what fits it (edit the text, view, open, delete…);
// - « Flèche »: tap the start, then the end;
// - « Annuler » takes back the last change.
// Canvas units are the PC's (1 unit = 1 dp here), so both apps show the same layout.

private sealed interface CanvasSelection {
    data class Element(val id: Int) : CanvasSelection
    data class Arrow(val id: Int) : CanvasSelection
}

private const val NOTE = 0
private const val IMAGE = 1
private const val OBSERVATION = 2

/**
 * The colours the canvas is drawn with. The defaults are the classic screen's (Classique); the new look passes
 * its section tokens (CanvasViewerNew). Unspecified = the surrounding content colour, as before.
 */
internal data class CanvasLook(
    val canvas: Color = Palette.AppBg,
    val element: Color = Palette.Surface1,
    val note: Color = Palette.Surface1,
    val noteInk: Color = Color.Unspecified,
    val noteFont: FontFamily? = null,
    val noteStyle: FontStyle? = null,
    val noteSize: TextUnit = 13.sp,
    val elementInk: Color = Color.Unspecified,
    val border: Color = Palette.BorderStrong,
    val accent: Color = Palette.Accent,
    val accent2: Color = Palette.Accent2,
    val muted: Color = Palette.TextMuted,
    val handleInk: Color = Palette.Text,
    val tool: Color = Color.Unspecified,
    val toolDisabled: Color = Color.Unspecified,
)

// The PC's sizes for an element whose size was never set (JournauxView), also the sizes of new elements.
internal fun canvasSizeOf(e: CanvasElement): Pair<Float, Float> {
    val (w, h) = when (e.Type) {
        NOTE -> 200.0 to 110.0
        IMAGE -> 220.0 to 160.0
        else -> 180.0 to 90.0
    }
    return (e.Width ?: w).toFloat() to (e.Height ?: h).toFloat()
}

private data class Box2(val x: Float, val y: Float, val w: Float, val h: Float) {
    val cx get() = x + w / 2
    val cy get() = y + h / 2
}

// Where the line from the centre of [r] towards [tx, ty] leaves [r] (so arrows start and end on the edges).
private fun edgePoint(r: Box2, tx: Float, ty: Float): Offset {
    val dx = tx - r.cx
    val dy = ty - r.cy
    if (dx == 0f && dy == 0f) return Offset(r.cx, r.cy)
    val sx = if (dx != 0f) (r.w / 2) / abs(dx) else Float.POSITIVE_INFINITY
    val sy = if (dy != 0f) (r.h / 2) / abs(dy) else Float.POSITIVE_INFINITY
    val k = min(sx, sy)
    return Offset(r.cx + dx * k, r.cy + dy * k)
}

private fun distanceToSegment(p: Offset, a: Offset, b: Offset): Float {
    val abx = b.x - a.x
    val aby = b.y - a.y
    val len2 = abx * abx + aby * aby
    val t = if (len2 == 0f) 0f else (((p.x - a.x) * abx + (p.y - a.y) * aby) / len2).coerceIn(0f, 1f)
    return hypot(p.x - (a.x + t * abx), p.y - (a.y + t * aby))
}

// Width / height of a stored picture (0 when unreadable).
private fun aspectOf(context: android.content.Context, relative: String): Double {
    val file = MediaFiles.resolve(context, relative) ?: return 0.0
    val o = BitmapFactory.Options().apply { inJustDecodeBounds = true }
    runCatching { DataFiles.openRead(file).use { BitmapFactory.decodeStream(it, null, o) } }
    return if (o.outWidth > 0 && o.outHeight > 0) o.outWidth.toDouble() / o.outHeight else 0.0
}

// A Références image copied among the canvas pictures (media/artwork): the canvas keeps its picture even when the
// reference image goes to the bin and is removed for good.
private fun copyRefImage(context: android.content.Context, img: RefImage): String {
    val ext = img.ImagePath.substringAfterLast('.', "jpg").lowercase().take(5)
    val relative = "media\\artwork\\" + UUID.randomUUID().toString().replace("-", "") + "." + ext
    MediaFiles.store(context, relative) { out -> DataFiles.openRead(ReferenceStore.fileOf(context, img)).use { it.copyTo(out) } }
    return relative
}

@Composable
internal fun CanvasEditor(db: AkashicDatabase, project: ArtisticProject, onOpenItem: (String, Int, Int?) -> Unit, look: CanvasLook = CanvasLook()) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    val density = LocalDensity.current
    val dens = density.density

    var elements by remember { mutableStateOf<List<CanvasElement>>(emptyList()) }
    var connectors by remember { mutableStateOf<List<CanvasConnector>>(emptyList()) }
    var observations by remember { mutableStateOf<Map<Int, Observation>>(emptyMap()) }
    var owners by remember { mutableStateOf<Map<Int, ObservationOwner>>(emptyMap()) }
    var loaded by remember { mutableStateOf(false) }

    var selection by remember { mutableStateOf<CanvasSelection?>(null) }
    var arrowMode by remember { mutableStateOf(false) }
    var arrowFrom by remember { mutableStateOf<Int?>(null) }
    // Live move / resize of the selected element, written to the database when the finger lifts.
    var dragMove by remember { mutableStateOf(Offset.Zero) }
    var dragSize by remember { mutableStateOf(Offset.Zero) }
    val undo = remember { mutableStateListOf<suspend () -> Unit>() }

    var editing by remember { mutableStateOf<CanvasElement?>(null) }
    var picking by remember { mutableStateOf(false) }
    var pickingRef by remember { mutableStateOf(false) }
    var imageMenu by remember { mutableStateOf(false) }
    var confirmDelete by remember { mutableStateOf<CanvasElement?>(null) }
    var viewing by remember { mutableStateOf<Int?>(null) }
    var message by remember { mutableStateOf<String?>(null) }

    suspend fun reload() = withContext(Dispatchers.IO) {
        val els = db.canvasElementDao().forProject(project.Id)
        val obs = els.mapNotNull { it.ObservationId }.distinct().mapNotNull { db.observationDao().getById(it) }.associateBy { it.Id }
        val own = obs.mapValues { (_, o) -> ownerOf(db, o) }
        val cons = db.canvasConnectorDao().forProject(project.Id)
        withContext(Dispatchers.Main) {
            elements = els; observations = obs; owners = own; connectors = cons; loaded = true
            if (selection is CanvasSelection.Element && els.none { it.Id == (selection as CanvasSelection.Element).id }) selection = null
            if (selection is CanvasSelection.Arrow && cons.none { it.Id == (selection as CanvasSelection.Arrow).id }) selection = null
        }
    }
    LaunchedEffect(project.Id) { reload() }
    // Something came in from another device: the canvas again, once nothing is being typed and no element is held.
    val synced = rememberSyncedWhenIdle()
    LaunchedEffect(synced) {
        if (synced == 0 || !loaded) return@LaunchedEffect
        androidx.compose.runtime.snapshotFlow { dragMove == Offset.Zero && dragSize == Offset.Zero }.first { it }
        reload()
    }

    // One change: done off the main thread, its reverse kept for « Annuler », then the canvas reloads.
    fun change(work: suspend () -> (suspend () -> Unit)?) {
        scope.launch {
            val back = runCatching { withContext(Dispatchers.IO) { work() } }
                .onFailure { message = "Échec : ${it.message ?: it.javaClass.simpleName}" }.getOrNull()
            if (back != null) {
                undo.add(back)
                if (undo.size > 60) undo.removeAt(0)
            }
            reload()
        }
    }

    // ---- The view: scale and offset (pixels) of the canvas, whose units are dp ----
    var viewport by remember { mutableStateOf(IntSize.Zero) }
    var scale by remember { mutableStateOf<Float?>(null) }
    var offset by remember { mutableStateOf(Offset.Zero) }
    fun fit() {
        if (viewport.width == 0) return
        if (elements.isEmpty()) { scale = 1f; offset = Offset.Zero; return }
        val minX = elements.minOf { it.X.toFloat() }
        val minY = elements.minOf { it.Y.toFloat() }
        val maxX = elements.maxOf { it.X.toFloat() + canvasSizeOf(it).first }
        val maxY = elements.maxOf { it.Y.toFloat() + canvasSizeOf(it).second }
        val margin = 16f
        val s = min(viewport.width / ((maxX - minX + 2 * margin) * dens), viewport.height / ((maxY - minY + 2 * margin) * dens)).coerceIn(0.15f, 1f)
        scale = s
        offset = Offset((margin - minX) * dens * s, (margin - minY) * dens * s)
    }
    LaunchedEffect(viewport, loaded) { if (scale == null && loaded && viewport.width > 0) fit() }

    fun toUnits(p: Offset): Offset {
        val s = scale ?: 1f
        return Offset((p.x - offset.x) / s / dens, (p.y - offset.y) / s / dens)
    }

    // Where a new element goes: the middle of what is on screen.
    fun newPlace(w: Float, h: Float): Pair<Double, Double> {
        val c = toUnits(Offset(viewport.width / 2f, viewport.height / 2f))
        return (c.x - w / 2).coerceAtLeast(0f).roundToInt().toDouble() to (c.y - h / 2).coerceAtLeast(0f).roundToInt().toDouble()
    }

    fun addElement(make: () -> CanvasElement) = change {
        val e = make()
        val id = db.canvasElementDao().add(e).toInt()
        var linked: Long? = null
        val obsId = e.ObservationId
        if (e.Type == OBSERVATION && obsId != null && db.referenceDao().forProject(project.Id).none { it.ObservationId == obsId })
            linked = db.referenceDao().add(Reference(ObservationId = obsId, ProjectId = project.Id))
        withContext(Dispatchers.Main) { selection = CanvasSelection.Element(id) }
        suspend {
            db.canvasConnectorDao().forProject(project.Id).filter { it.FromElementId == id || it.ToElementId == id }
                .forEach { db.canvasConnectorDao().deleteById(it.Id) }
            db.canvasElementDao().deleteById(id)
            linked?.let { db.referenceDao().deleteById(it.toInt()) }
            Unit
        }
    }

    suspend fun addImage(relative: String) {
        val aspect = withContext(Dispatchers.IO) { aspectOf(context, relative) }
        val w = 220.0
        val h = if (aspect > 0) (w / aspect).coerceIn(60.0, 600.0) else 160.0
        val (x, y) = newPlace(w.toFloat(), h.toFloat())
        addElement { CanvasElement(ProjectId = project.Id, Type = IMAGE, X = x, Y = y, TextContent = null, ImagePath = relative, ObservationId = null, Width = w, Height = h) }
    }

    fun deleteElement(e: CanvasElement) = change {
        // Its arrows go with it, and come back with it.
        val attached = db.canvasConnectorDao().forProject(project.Id).filter { it.FromElementId == e.Id || it.ToElementId == e.Id }
        attached.forEach { db.canvasConnectorDao().deleteById(it.Id) }
        db.canvasElementDao().deleteById(e.Id)
        suspend {
            db.canvasElementDao().add(e)
            attached.forEach { db.canvasConnectorDao().add(it) }
        }
    }

    fun connect(from: Int, to: Int) {
        if (from == to) return
        if (connectors.any { (it.FromElementId == from && it.ToElementId == to) }) { message = "Cette flèche existe déjà."; return }
        change {
            val id = db.canvasConnectorDao().add(CanvasConnector(ProjectId = project.Id, FromElementId = from, ToElementId = to)).toInt()
            withContext(Dispatchers.Main) { selection = CanvasSelection.Arrow(id) }
            suspend { db.canvasConnectorDao().deleteById(id) }
        }
    }

    fun tapElement(e: CanvasElement) {
        message = null
        if (arrowMode) {
            val from = arrowFrom
            if (from == null) arrowFrom = e.Id
            else { connect(from, e.Id); arrowMode = false; arrowFrom = null }
            return
        }
        selection = if (selection == CanvasSelection.Element(e.Id)) null else CanvasSelection.Element(e.Id)
    }

    fun tapBackground(p: Offset) {
        if (arrowMode) return
        message = null
        val u = toUnits(p)
        val byId = elements.associateBy { it.Id }
        val tolerance = 16f / (scale ?: 1f)
        val hit = connectors.mapNotNull { c ->
            val a = byId[c.FromElementId]?.let(::boxOf) ?: return@mapNotNull null
            val b = byId[c.ToElementId]?.let(::boxOf) ?: return@mapNotNull null
            c to distanceToSegment(u, edgePoint(a, b.cx, b.cy), edgePoint(b, a.cx, a.cy))
        }.filter { it.second <= tolerance }.minByOrNull { it.second }?.first
        selection = hit?.let { CanvasSelection.Arrow(it.Id) }
    }

    val pickImage = rememberLauncherForActivityResult(ActivityResultContracts.PickVisualMedia()) { uri ->
        if (uri != null) scope.launch {
            val rel = runCatching { withContext(Dispatchers.IO) { MediaFiles.import(context, uri, "artwork") } }
                .onFailure { message = "Image illisible." }.getOrNull() ?: return@launch
            addImage(rel)
        }
    }

    val images = elements.filter { it.Type == IMAGE && !it.ImagePath.isNullOrBlank() }
    viewing?.let { i ->
        PhotoViewer(
            images.map { it.ImagePath!! }, i, onDismiss = { viewing = null }, table = "CanvasElement", ids = images.map { it.Id },
            onChanged = { scope.launch { reload() } },
        )
        return
    }

    val selected = (selection as? CanvasSelection.Element)?.let { s -> elements.firstOrNull { it.Id == s.id } }
    val selectedArrow = (selection as? CanvasSelection.Arrow)?.let { s -> connectors.firstOrNull { it.Id == s.id } }

    Column(Modifier.fillMaxSize()) {
        // ---- The bar: what can be done now ----
        Row(
            Modifier.fillMaxWidth().horizontalScroll(rememberScrollState()).padding(horizontal = 8.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            @Composable
            fun Tool(label: String, enabled: Boolean = true, onClick: () -> Unit) =
                TextButton(onClick = onClick, enabled = enabled, contentPadding = PaddingValues(horizontal = 8.dp)) { Text(label, fontSize = 13.sp, color = if (enabled) look.tool else look.toolDisabled) }

            when {
                arrowMode -> {
                    Text(
                        if (arrowFrom == null) "Flèche : touche le départ" else "Flèche : touche l'arrivée",
                        fontSize = 13.sp, color = look.accent2, modifier = Modifier.padding(horizontal = 8.dp),
                    )
                    Tool("Annuler la flèche") { arrowMode = false; arrowFrom = null }
                }
                selected != null -> {
                    when (selected.Type) {
                        NOTE -> Tool("Modifier le texte") { editing = selected }
                        IMAGE -> Tool("Voir") { viewing = images.indexOfFirst { it.Id == selected.Id }.takeIf { it >= 0 } }
                        else -> owners[selected.ObservationId]?.let { o -> Tool("Ouvrir") { onOpenItem(o.kind, o.id, o.category) } }
                    }
                    Tool("Flèche d'ici") { arrowMode = true; arrowFrom = selected.Id; selection = null }
                    Tool("Supprimer") { confirmDelete = selected }
                    Tool("↶ Annuler", enabled = undo.isNotEmpty()) { val u = undo.removeAt(undo.lastIndex); change { u(); null } }
                    Tool("✕") { selection = null }
                }
                selectedArrow != null -> {
                    Tool("Inverser") {
                        val c = selectedArrow
                        change {
                            db.canvasConnectorDao().update(c.copy(FromElementId = c.ToElementId, ToElementId = c.FromElementId))
                            suspend { db.canvasConnectorDao().update(c) }
                        }
                    }
                    Tool("Supprimer la flèche") {
                        val c = selectedArrow
                        selection = null
                        change { db.canvasConnectorDao().deleteById(c.Id); suspend { db.canvasConnectorDao().add(c); Unit } }
                    }
                    Tool("↶ Annuler", enabled = undo.isNotEmpty()) { val u = undo.removeAt(undo.lastIndex); change { u(); null } }
                    Tool("✕") { selection = null }
                }
                else -> {
                    Tool("+ Note") {
                        val (x, y) = newPlace(200f, 110f)
                        addElement { CanvasElement(ProjectId = project.Id, Type = NOTE, X = x, Y = y, TextContent = "Nouvelle note", ImagePath = null, ObservationId = null, Width = 200.0, Height = 110.0) }
                    }
                    Box {
                        Tool("+ Image") { imageMenu = true }
                        DropdownMenu(expanded = imageMenu, onDismissRequest = { imageMenu = false }) {
                            DropdownMenuItem(text = { Text("Depuis le téléphone") }, onClick = {
                                imageMenu = false
                                pickImage.launch(PickVisualMediaRequest(ActivityResultContracts.PickVisualMedia.ImageOnly))
                            })
                            DropdownMenuItem(text = { Text("Depuis Références") }, onClick = { imageMenu = false; pickingRef = true })
                        }
                    }
                    Tool("+ Référence") { picking = true }
                    Tool("Flèche", enabled = elements.size >= 2) { arrowMode = true; arrowFrom = null }
                    Tool("↶ Annuler", enabled = undo.isNotEmpty()) { val u = undo.removeAt(undo.lastIndex); change { u(); null } }
                    Tool("Recentrer") { fit() }
                }
            }
        }
        message?.let { Text(it, fontSize = 12.sp, color = look.muted, modifier = Modifier.padding(horizontal = 16.dp)) }

        // ---- The canvas ----
        Box(
            Modifier.fillMaxSize().clipToBounds().background(look.canvas).onSizeChanged { viewport = it }
                .pointerInput(Unit) {
                    detectTransformGestures { centroid, pan, zoom, _ ->
                        val old = scale ?: 1f
                        val s = (old * zoom).coerceIn(0.1f, 4f)
                        val k = s / old
                        offset = centroid - (centroid - offset) * k + pan
                        scale = s
                    }
                }
                .pointerInput(Unit) { detectTapGestures { tapBackground(it) } },
        ) {
            if (!loaded) return@Box
            if (elements.isEmpty()) {
                Text("Toile vide : ajoute une note, une image ou une référence.", color = look.muted, modifier = Modifier.padding(16.dp))
            }
            val s = scale ?: return@Box
            val boxes = elements.associate { e ->
                var b = boxOf(e)
                if (selected?.Id == e.Id) b = Box2(
                    (b.x + dragMove.x).coerceAtLeast(0f), (b.y + dragMove.y).coerceAtLeast(0f),
                    (b.w + dragSize.x).coerceAtLeast(60f), (b.h + dragSize.y).coerceAtLeast(40f),
                )
                e.Id to b
            }
            val contentW = (boxes.values.maxOfOrNull { it.x + it.w } ?: 0f) + 2000f
            val contentH = (boxes.values.maxOfOrNull { it.y + it.h } ?: 0f) + 2000f
            Box(
                Modifier.wrapContentSize(Alignment.TopStart, unbounded = true).size(contentW.dp, contentH.dp)
                    .graphicsLayer {
                        transformOrigin = TransformOrigin(0f, 0f)
                        scaleX = s; scaleY = s
                        translationX = offset.x; translationY = offset.y
                    },
            ) {
                // Arrows, edge to edge, with their heads.
                Canvas(Modifier.fillMaxSize()) {
                    connectors.forEach { c ->
                        val a = boxes[c.FromElementId] ?: return@forEach
                        val b = boxes[c.ToElementId] ?: return@forEach
                        val start = edgePoint(a, b.cx, b.cy)
                        val end = edgePoint(b, a.cx, a.cy)
                        val chosen = selectedArrow?.Id == c.Id
                        val color = if (chosen) look.accent2 else look.accent.copy(alpha = 0.75f)
                        val p0 = Offset(start.x.dp.toPx(), start.y.dp.toPx())
                        val p1 = Offset(end.x.dp.toPx(), end.y.dp.toPx())
                        drawLine(color, p0, p1, strokeWidth = (if (chosen) 3.5f else 2f).dp.toPx())
                        val angle = atan2(p1.y - p0.y, p1.x - p0.x)
                        val len = 12.dp.toPx()
                        val half = 7.dp.toPx()
                        val base = Offset(p1.x - len * cos(angle), p1.y - len * sin(angle))
                        val head = Path().apply {
                            moveTo(p1.x, p1.y)
                            lineTo(base.x - half * sin(angle), base.y + half * cos(angle))
                            lineTo(base.x + half * sin(angle), base.y - half * cos(angle))
                            close()
                        }
                        drawPath(head, color)
                    }
                }
                elements.forEach { e ->
                    val b = boxes.getValue(e.Id)
                    val isSelected = selected?.Id == e.Id
                    val isStart = arrowMode && arrowFrom == e.Id
                    val shape = RoundedCornerShape(8.dp)
                    Box(
                        Modifier.offset { IntOffset((b.x * dens).roundToInt(), (b.y * dens).roundToInt()) }
                            .size(b.w.dp, b.h.dp).clip(shape).background(if (e.Type == NOTE) look.note else look.element)
                            .border(if (isSelected || isStart) 2.dp else 1.dp, when {
                                isStart -> look.accent2
                                isSelected -> look.accent
                                else -> look.border
                            }, shape)
                            .pointerInput(e.Id) { detectTapGestures(onTap = { tapElement(e) }) }
                            .then(
                                if (isSelected && !arrowMode) Modifier.pointerInput(e, "move") {
                                    detectDragGestures(
                                        onDragEnd = {
                                            val d = dragMove
                                            dragMove = Offset.Zero
                                            if (d != Offset.Zero) {
                                                val nx = (e.X + d.x).coerceAtLeast(0.0).roundToInt().toDouble()
                                                val ny = (e.Y + d.y).coerceAtLeast(0.0).roundToInt().toDouble()
                                                elements = elements.map { if (it.Id == e.Id) it.copy(X = nx, Y = ny) else it }
                                                change {
                                                    db.canvasElementDao().updatePosition(e.Id, nx, ny)
                                                    suspend { db.canvasElementDao().updatePosition(e.Id, e.X, e.Y) }
                                                }
                                            }
                                        },
                                        onDragCancel = { dragMove = Offset.Zero },
                                    ) { change, amount ->
                                        change.consume()
                                        dragMove += Offset(amount.x / dens, amount.y / dens)
                                    }
                                } else Modifier,
                            ),
                    ) {
                        when (e.Type) {
                            IMAGE -> LocalImage(e.ImagePath, Modifier.fillMaxSize(), maxSide = 800, crop = false)
                            OBSERVATION -> {
                                val o = e.ObservationId?.let { observations[it] }
                                Column(Modifier.padding(8.dp)) {
                                    Text(o?.let { owners[it.Id]?.title } ?: "Observation", fontSize = 9.sp, color = look.accent, maxLines = 1, overflow = TextOverflow.Ellipsis)
                                    if (o != null) {
                                        if (o.Subject.isNotBlank()) Text(o.Subject, fontSize = 12.sp, fontWeight = FontWeight.SemiBold, color = look.elementInk, maxLines = 2, overflow = TextOverflow.Ellipsis)
                                        Text(o.Content, fontSize = 11.sp, color = look.muted, overflow = TextOverflow.Ellipsis)
                                    } else Text(e.TextContent.orEmpty(), fontSize = 11.sp, color = look.muted)
                                }
                            }
                            else -> Text(e.TextContent.orEmpty(), fontSize = look.noteSize, color = look.noteInk, fontFamily = look.noteFont, fontStyle = look.noteStyle, modifier = Modifier.padding(8.dp), overflow = TextOverflow.Ellipsis)
                        }
                        if (isSelected && !arrowMode) {
                            // The corner handle: drag to resize.
                            Box(
                                Modifier.align(Alignment.BottomEnd).size(26.dp)
                                    .background(look.accent, RoundedCornerShape(topStart = 10.dp))
                                    .pointerInput(e, "resize") {
                                        detectDragGestures(
                                            onDragEnd = {
                                                val d = dragSize
                                                dragSize = Offset.Zero
                                                if (d != Offset.Zero) {
                                                    val (w0, h0) = canvasSizeOf(e)
                                                    val nw = (w0 + d.x).coerceAtLeast(60f).roundToInt().toDouble()
                                                    val nh = (h0 + d.y).coerceAtLeast(40f).roundToInt().toDouble()
                                                    elements = elements.map { if (it.Id == e.Id) it.copy(Width = nw, Height = nh) else it }
                                                    change {
                                                        db.canvasElementDao().updateSize(e.Id, nw, nh)
                                                        suspend { db.canvasElementDao().updateSize(e.Id, e.Width, e.Height) }
                                                    }
                                                }
                                            },
                                            onDragCancel = { dragSize = Offset.Zero },
                                        ) { change, amount ->
                                            change.consume()
                                            dragSize += Offset(amount.x / dens, amount.y / dens)
                                        }
                                    },
                                contentAlignment = Alignment.Center,
                            ) { Text("⤡", fontSize = 14.sp, color = look.handleInk) }
                        }
                    }
                }
            }
        }
    }

    editing?.let { e ->
        var text by remember(e.Id) { mutableStateOf(e.TextContent.orEmpty()) }
        AlertDialog(
            onDismissRequest = { editing = null },
            title = { Text("Note") },
            text = { OutlinedTextField(value = text, onValueChange = { text = it }, minLines = 4, modifier = Modifier.fillMaxWidth()) },
            confirmButton = {
                TextButton(onClick = {
                    editing = null
                    if (text != e.TextContent) change {
                        db.canvasElementDao().updateText(e.Id, text)
                        suspend { db.canvasElementDao().updateText(e.Id, e.TextContent) }
                    }
                }) { Text("Enregistrer") }
            },
            dismissButton = { TextButton(onClick = { editing = null }) { Text("Annuler") } },
        )
    }

    confirmDelete?.let { e ->
        val what = when (e.Type) { NOTE -> "cette note"; IMAGE -> "cette image"; else -> "cette référence" }
        AlertDialog(
            onDismissRequest = { confirmDelete = null },
            title = { Text("Retirer $what de la toile ?") },
            text = { Text("Ses flèches partent avec. « Annuler » la remet.") },
            confirmButton = { TextButton(onClick = { confirmDelete = null; selection = null; deleteElement(e) }) { Text("Retirer") } },
            dismissButton = { TextButton(onClick = { confirmDelete = null }) { Text("Garder") } },
        )
    }

    if (picking) ObservationPicker(db, onDismiss = { picking = false }) { o ->
        picking = false
        val (x, y) = newPlace(180f, 90f)
        addElement { CanvasElement(ProjectId = project.Id, Type = OBSERVATION, X = x, Y = y, TextContent = null, ImagePath = null, ObservationId = o.Id, Width = 180.0, Height = 90.0) }
    }

    if (pickingRef) RefImagePicker(db, onDismiss = { pickingRef = false }) { img ->
        pickingRef = false
        scope.launch {
            val rel = runCatching { withContext(Dispatchers.IO) { copyRefImage(context, img) } }
                .onFailure { message = "Image illisible." }.getOrNull() ?: return@launch
            addImage(rel)
        }
    }
}

private fun boxOf(e: CanvasElement): Box2 {
    val (w, h) = canvasSizeOf(e)
    return Box2(e.X.toFloat(), e.Y.toFloat(), w, h)
}

private data class PickRow(val observation: Observation, val owner: ObservationOwner)

// Every observation, on any item, newest first, with a search on its words and its item's title.
@Composable
internal fun ObservationPicker(db: AkashicDatabase, exclude: Set<Int> = emptySet(), onDismiss: () -> Unit, onPick: (Observation) -> Unit) = com.akashicrecords.ClassicMaterial {
    var rows by remember { mutableStateOf<List<PickRow>?>(null) }
    var query by remember { mutableStateOf("") }
    LaunchedEffect(Unit) {
        rows = withContext(Dispatchers.IO) {
            db.observationDao().getAll().filter { it.Id !in exclude }
                .sortedWith(compareByDescending<Observation> { it.CreatedAt }.thenByDescending { it.Id })
                .map { PickRow(it, ownerOf(db, it)) }
        }
    }
    Dialog(onDismissRequest = onDismiss, properties = DialogProperties(usePlatformDefaultWidth = false)) {
        Surface(Modifier.fillMaxWidth(0.94f).fillMaxHeight(0.85f), shape = RoundedCornerShape(14.dp), color = Palette.Surface2) {
            Column(Modifier.padding(12.dp)) {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Text("Choisir une observation", fontWeight = FontWeight.SemiBold, modifier = Modifier.weight(1f))
                    TextButton(onClick = onDismiss) { Text("Fermer") }
                }
                OutlinedTextField(value = query, onValueChange = { query = it }, placeholder = { Text("Rechercher") }, singleLine = true, modifier = Modifier.fillMaxWidth())
                val all = rows
                if (all == null) { Text("…", color = Palette.TextMuted, modifier = Modifier.padding(12.dp)); return@Column }
                val q = query.trim().lowercase()
                val shown = if (q.isEmpty()) all else all.filter { r ->
                    r.owner.title.lowercase().contains(q) || r.observation.Subject.lowercase().contains(q) || r.observation.Content.lowercase().contains(q)
                }
                if (shown.isEmpty()) Text(if (all.isEmpty()) "Aucune observation à relier." else "Rien ne correspond.", color = Palette.TextMuted, modifier = Modifier.padding(12.dp))
                LazyColumn(Modifier.fillMaxSize().padding(top = 6.dp)) {
                    items(shown, key = { it.observation.Id }) { r ->
                        Column(
                            Modifier.fillMaxWidth().padding(vertical = 3.dp).clip(RoundedCornerShape(10.dp)).background(Palette.Surface1)
                                .clickable { onPick(r.observation) }.padding(10.dp),
                        ) {
                            Text(r.owner.title, fontSize = 12.sp, color = Palette.Accent, maxLines = 1, overflow = TextOverflow.Ellipsis)
                            if (r.observation.Subject.isNotBlank()) Text(r.observation.Subject, fontWeight = FontWeight.SemiBold, maxLines = 1, overflow = TextOverflow.Ellipsis)
                            Text(r.observation.Content, fontSize = 13.sp, color = Palette.TextMuted, maxLines = 3, overflow = TextOverflow.Ellipsis)
                        }
                    }
                }
            }
        }
    }
}

// The images saved in Références (this phone's), newest first.
@Composable
private fun RefImagePicker(db: AkashicDatabase, onDismiss: () -> Unit, onPick: (RefImage) -> Unit) {
    var images by remember { mutableStateOf<List<RefImage>?>(null) }
    LaunchedEffect(Unit) { images = withContext(Dispatchers.IO) { db.refImageDao().getAll().sortedByDescending { it.Id } } }
    Dialog(onDismissRequest = onDismiss, properties = DialogProperties(usePlatformDefaultWidth = false)) {
        Surface(Modifier.fillMaxWidth(0.94f).fillMaxHeight(0.85f), shape = RoundedCornerShape(14.dp), color = Palette.Surface2) {
            Column(Modifier.padding(12.dp)) {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Text("Choisir dans Références", fontWeight = FontWeight.SemiBold, modifier = Modifier.weight(1f))
                    TextButton(onClick = onDismiss) { Text("Fermer") }
                }
                val all = images
                when {
                    all == null -> Text("…", color = Palette.TextMuted, modifier = Modifier.padding(12.dp))
                    all.isEmpty() -> Text("Aucune image dans Références.", color = Palette.TextMuted, modifier = Modifier.padding(12.dp))
                    else -> LazyVerticalGrid(GridCells.Adaptive(104.dp), Modifier.fillMaxSize()) {
                        items(all, key = { it.Id }) { img ->
                            LocalImage(
                                img.ImagePath,
                                Modifier.padding(3.dp).aspectRatio(1f).clip(RoundedCornerShape(8.dp)).clickable { onPick(img) },
                                maxSide = 300,
                            )
                        }
                    }
                }
            }
        }
    }
}
