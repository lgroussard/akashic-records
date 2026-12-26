package com.akashicrecords.references

import android.os.SystemClock
import android.widget.Toast
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.PickVisualMediaRequest
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Close
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.drawBehind
import androidx.compose.ui.geometry.CornerRadius
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.PathEffect
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.graphics.painter.Painter
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.graphics.vector.rememberVectorPainter
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import com.akashicrecords.ClassicMaterial
import com.akashicrecords.Palette
import com.akashicrecords.R
import com.akashicrecords.corbeille.BinUndo
import com.akashicrecords.corbeille.ConfirmToBin
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.data.RefBoard
import com.akashicrecords.data.RefImage
import com.akashicrecords.data.SketchSession
import com.akashicrecords.data.SketchShot
import com.akashicrecords.journaux.nowIso
import com.akashicrecords.media.LocalImage
import com.akashicrecords.media.MediaFiles
import com.akashicrecords.media.VIEW_SIDE
import com.akashicrecords.media.ZoomableLocalImage
import com.akashicrecords.media.loadCachedImage
import com.akashicrecords.media.rememberZoomState
import com.akashicrecords.papers.rememberDocumentCamera
import com.akashicrecords.reading.KeepScreenOnWhileReading
import com.akashicrecords.slot.DataFiles
import com.akashicrecords.style.*
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.time.LocalDate
import java.time.format.DateTimeFormatter
import java.util.Locale
import java.util.UUID

// Références › « Séance de croquis » (mockups docs/seance-croquis): the choices (boards, time per picture, how many),
// the session itself (each picture over the whole screen for its time, the buttons in the bar under it, never on it),
// then its pictures and the photo of the sheet; and the past sessions. One set of screens for both looks: only the
// pieces at the bottom of this file differ. Same feature on the PC (Views/SketchPanel.cs, SketchLiveWindow).

private const val SETUP = 0
private const val LIVE = 1
private const val END = 2
private const val PAST = 3
private const val SESSION = 4

/** The whole feature over the app. [filter]: the board on screen, ticked at first. */
@Composable
internal fun SketchScreen(db: AkashicDatabase, boards: List<RefBoard>, images: List<RefImage>, filter: Int, onClose: () -> Unit) {
    if (isNewLook()) ProvideSectionStyle(ReferencesStyles) { SketchPages(db, boards, images, filter, onClose) }
    else ClassicMaterial { SketchPages(db, boards, images, filter, onClose) }
}

@Composable
private fun SketchPages(db: AkashicDatabase, boards: List<RefBoard>, images: List<RefImage>, filter: Int, onClose: () -> Unit) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    // Plain values, so that a rotation or a trip to the camera app comes back to the same place.
    var page by rememberSaveable { mutableIntStateOf(SETUP) }
    var chosen by rememberSaveable { mutableStateOf(intArrayOf(filter)) }
    var seconds by rememberSaveable { mutableIntStateOf(120) }
    var count by rememberSaveable { mutableIntStateOf(SketchDraw.DEFAULT_COUNT) }
    var drawn by rememberSaveable { mutableStateOf(intArrayOf()) } // the pictures of the running session
    var sessionId by rememberSaveable { mutableIntStateOf(0) } // running, ended or opened
    var version by remember { mutableIntStateOf(0) }

    fun setSheet(store: () -> String) {
        val id = sessionId
        scope.launch {
            runCatching {
                withContext(Dispatchers.IO) {
                    val old = db.sketchDao().getById(id)?.SheetPath
                    db.sketchDao().setSheet(id, store())
                    if (old != null) MediaFiles.delete(context, old)
                }
            }.onFailure { Toast.makeText(context, "La photo n'a pas pu être ajoutée.", Toast.LENGTH_LONG).show() }
            version++
        }
    }
    val camera = rememberDocumentCamera { bytes ->
        setSheet {
            val relative = "media\\sketches\\" + UUID.randomUUID().toString().replace("-", "") + ".jpg"
            MediaFiles.store(context, relative) { it.write(bytes) }
            relative
        }
    }
    val gallery = rememberLauncherForActivityResult(ActivityResultContracts.PickVisualMedia()) { uri ->
        if (uri != null) setSheet { MediaFiles.import(context, uri, "sketches") }
    }

    fun start(pool: List<RefImage>) = scope.launch {
        val seen = withContext(Dispatchers.IO) { db.sketchDao().lastSeen() }.associate { it.ImageId to it.SeenAt }
        drawn = SketchDraw.pick(pool, { seen[it.Id] }, count).map { it.Id }.toIntArray()
        sessionId = 0
        page = LIVE
    }

    val back = {
        when (page) {
            LIVE -> page = if (sessionId != 0) END else SETUP
            PAST -> page = SETUP
            SESSION -> page = PAST
            else -> onClose()
        }
    }
    Dialog(onDismissRequest = back, properties = DialogProperties(usePlatformDefaultWidth = false, dismissOnClickOutside = false)) {
        when (page) {
            SETUP -> SetupPage(
                boards, images, chosen, { chosen = it }, seconds, { seconds = it }, count, { count = it },
                onPast = { page = PAST }, onClose = onClose, onStart = { start(it) },
            )
            LIVE -> LivePage(
                db, remember(drawn, images) { val byId = images.associateBy { it.Id }; drawn.toList().mapNotNull(byId::get) }, seconds,
                boardNames(boards, chosen), sessionId, onSession = { sessionId = it }, onEnd = back,
            )
            PAST -> PastPage(db, version, onOpen = { sessionId = it; page = SESSION }, onBack = back, onClose = onClose)
            else -> SessionPage(
                db, sessionId, ended = page == END, version,
                onCamera = camera,
                onGallery = { gallery.launch(PickVisualMediaRequest(ActivityResultContracts.PickVisualMedia.ImageOnly)) },
                onRemoveSheet = { path ->
                    scope.launch {
                        withContext(Dispatchers.IO) { db.sketchDao().setSheet(sessionId, null); MediaFiles.delete(context, path) }
                        version++
                    }
                },
                onDelete = { BinUndo.putSoon(db, "SketchSession", sessionId) { version++ }; page = PAST },
                onNew = { page = SETUP }, onBack = back, onClose = onClose,
            )
        }
    }
}

private fun boardNames(boards: List<RefBoard>, chosen: IntArray): String =
    if (ALL in chosen) "Tout"
    else (listOfNotNull("À trier".takeIf { UNSORTED in chosen }) + boards.filter { it.Id in chosen }.map { it.Title }).joinToString(", ")

// ---- 1. The choices ----

@OptIn(ExperimentalLayoutApi::class)
@Composable
private fun SetupPage(
    boards: List<RefBoard>, images: List<RefImage>,
    chosen: IntArray, onChosen: (IntArray) -> Unit, seconds: Int, onSeconds: (Int) -> Unit, count: Int, onCount: (Int) -> Unit,
    onPast: () -> Unit, onClose: () -> Unit, onStart: (List<RefImage>) -> Unit,
) {
    val context = LocalContext.current
    val c = sketchColors()
    val picked = images.filter { ALL in chosen || (it.BoardId ?: UNSORTED) in chosen }
    // Only the pictures whose file is on this phone: a missing one would eat its time on an empty screen.
    var pool by remember { mutableStateOf<List<RefImage>?>(null) }
    LaunchedEffect(images, chosen) {
        pool = withContext(Dispatchers.IO) { picked.filter { i -> MediaFiles.resolve(context, i.ImagePath)?.let(DataFiles::exists) == true } }
    }
    fun toggle(id: Int) {
        val next = when {
            id == ALL -> intArrayOf(ALL)
            id in chosen -> chosen.filter { it != id && it != ALL }.toIntArray()
            else -> chosen.filter { it != ALL }.toIntArray() + id
        }
        onChosen(if (next.isEmpty()) intArrayOf(ALL) else next)
    }

    PageColumn {
        PageTitle("Séance de croquis", null, onClose)
        Column(Modifier.weight(1f).verticalScroll(rememberScrollState()).padding(horizontal = 20.dp)) {
            Row { QuietButton("Séances passées", onPast, Modifier.offset(x = flushLeft())) }
            SectionLabel("Tableaux")
            FlowRow(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                ChoiceChip("Tout · ${images.size}", ALL in chosen) { toggle(ALL) }
                ChoiceChip("À trier · ${images.count { it.BoardId == null }}", UNSORTED in chosen) { toggle(UNSORTED) }
                boards.forEach { b -> ChoiceChip("${b.Title} · ${images.count { it.BoardId == b.Id }}", b.Id in chosen) { toggle(b.Id) } }
            }
            SectionLabel("Temps par image")
            FlowRow(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                SketchDraw.DURATIONS.forEach { d -> ChoiceChip(SketchDraw.durationText(d), d == seconds) { onSeconds(d) } }
            }
            SectionLabel("Nombre d'images")
            Row(verticalAlignment = Alignment.CenterVertically) {
                StepButton("−", "Une image de moins", count > 1) { onCount(count - 1) }
                Text("$count", fontSize = 22.sp, fontWeight = FontWeight.SemiBold, color = c.ink, textAlign = TextAlign.Center, modifier = Modifier.width(64.dp))
                StepButton("+", "Une image de plus", count < SketchDraw.MAX_COUNT) { onCount(count + 1) }
            }
            pool?.let { p ->
                Text(SketchDraw.poolText(p.size, count), fontSize = 14.sp, lineHeight = 20.sp, color = c.muted, modifier = Modifier.padding(top = 16.dp))
                val away = images.count { ALL in chosen || (it.BoardId ?: UNSORTED) in chosen } - p.size
                if (away > 0) Text(
                    if (away == 1) "1 autre n'est pas sur ce téléphone." else "$away autres ne sont pas sur ce téléphone.",
                    fontSize = 14.sp, color = c.muted, modifier = Modifier.padding(top = 4.dp),
                )
            }
            Spacer(Modifier.height(16.dp))
        }
        Column(Modifier.fillMaxWidth().padding(horizontal = 20.dp, vertical = 12.dp), horizontalAlignment = Alignment.CenterHorizontally) {
            val p = pool.orEmpty()
            if (p.isNotEmpty()) Text(SketchDraw.planText(minOf(count, p.size), seconds), fontSize = 14.sp, color = c.muted, modifier = Modifier.padding(bottom = 8.dp))
            MainButton("Commencer", Modifier.fillMaxWidth(), enabled = p.isNotEmpty()) { onStart(p) }
        }
    }
}

// ---- 2. The session: dark in both looks, the picture stands out ----

private val DEEP = Color(0xFF0D0D0C)
private val DEEP_INK = Color(0xFFF3F3F1)
private val DEEP_MUTED = Color(0xFFC9C9C5)
private val DEEP_TRACK = Color(0xFF4A4A47)
private val DEEP_RAISED = Color(0xFF2A2A28)

@Composable
private fun LivePage(
    db: AkashicDatabase, images: List<RefImage>, seconds: Int, boards: String,
    sessionId: Int, onSession: (Int) -> Unit, onEnd: () -> Unit,
) {
    val context = LocalContext.current
    KeepScreenOnWhileReading()
    var index by rememberSaveable { mutableIntStateOf(0) }
    var written by rememberSaveable { mutableIntStateOf(0) } // pictures noted so far: their place in the session
    var notedIndex by rememberSaveable { mutableIntStateOf(-1) } // the one on screen is noted once, a rotation included
    var spent by rememberSaveable { mutableLongStateOf(0L) } // its time already gone when the screen is made again
    var paused by rememberSaveable { mutableStateOf(false) }
    var mirrored by rememberSaveable { mutableStateOf(false) }
    val timer = remember { SketchTimer(seconds, spent, SystemClock::elapsedRealtime).also { it.pause() } }
    var ready by remember { mutableStateOf(false) } // the picture is on screen: its time runs
    var fraction by remember { mutableFloatStateOf(timer.fraction) }
    var left by remember { mutableStateOf(timer.text) }
    val end by rememberUpdatedState(onEnd)
    val session by rememberUpdatedState(sessionId)

    fun next() {
        if (index + 1 >= images.size) { timer.pause(); end(); return }
        ready = false
        timer.pause()
        timer.restart()
        spent = 0
        mirrored = false
        index++
    }

    val image = images.getOrNull(index)
    if (image == null) { LaunchedEffect(Unit) { end() }; return }
    val zoom = rememberZoomState(index)

    LaunchedEffect(index) {
        val found = loadCachedImage(image.ImagePath, VIEW_SIDE) { MediaFiles.resolve(context, image.ImagePath) }
        if (found == null) { next(); return@LaunchedEffect } // unreadable: not worth its time
        if (notedIndex != index) {
            notedIndex = index
            val position = written++
            // Written even when « Suivante » comes at once: the picture was seen.
            val id = withContext(kotlinx.coroutines.NonCancellable + Dispatchers.IO) {
                val s = if (session != 0) session else db.sketchDao().start(SketchSession(CreatedAt = nowIso(), Seconds = seconds, Boards = boards)).toInt()
                db.sketchDao().seen(SketchShot(SessionId = s, ImageId = image.Id, Position = position, SeenAt = nowIso()))
                s
            }
            if (session == 0) onSession(id)
        }
        ready = true
    }
    LaunchedEffect(index, ready, paused) {
        if (!ready || paused) { timer.pause(); fraction = timer.fraction; left = timer.text; return@LaunchedEffect }
        timer.resume()
        while (!timer.done) {
            fraction = timer.fraction
            left = timer.text
            spent = timer.elapsed
            delay(100)
        }
        next()
    }
    // Put away (a call, another app): paused, and still so on the way back.
    val lifecycle = (context.findActivity() as? androidx.lifecycle.LifecycleOwner)?.lifecycle
    DisposableEffect(lifecycle) {
        val observer = LifecycleEventObserver { _, e ->
            if (e == Lifecycle.Event.ON_STOP && context.findActivity()?.isChangingConfigurations != true) paused = true
        }
        lifecycle?.addObserver(observer)
        onDispose { lifecycle?.removeObserver(observer) }
    }

    val barColor = if (isNewLook()) DEEP_INK else Palette.Accent
    Column(Modifier.fillMaxSize().background(DEEP)) {
        // The mirror goes around the zoomable picture: fingers and picture stay together.
        ZoomableLocalImage(
            image.ImagePath, zoom,
            Modifier.fillMaxWidth().weight(1f).padding(8.dp).graphicsLayer { scaleX = if (mirrored) -1f else 1f },
        )
        Box(Modifier.fillMaxWidth().height(4.dp).background(DEEP_TRACK)) {
            Box(Modifier.fillMaxHeight().fillMaxWidth(fraction.coerceIn(0f, 1f)).background(barColor))
        }
        Row(Modifier.fillMaxWidth().padding(start = 16.dp, end = 16.dp, top = 10.dp), verticalAlignment = Alignment.CenterVertically) {
            Text("Image ${index + 1} sur ${images.size}", fontSize = 14.sp, color = DEEP_MUTED, modifier = Modifier.weight(1f))
            Text(left, fontSize = 14.sp, fontWeight = FontWeight.SemiBold, color = DEEP_INK)
        }
        Row(Modifier.fillMaxWidth().padding(horizontal = 6.dp, vertical = 6.dp), horizontalArrangement = Arrangement.SpaceEvenly) {
            BarButton(rememberVectorPainter(Icons.Default.Close), "Arrêter", onClick = onEnd)
            BarButton(painterResource(R.drawable.ic_mirror), "Miroir", on = mirrored) { mirrored = !mirrored }
            BarButton(painterResource(if (paused) R.drawable.ic_play else R.drawable.ic_pause), if (paused) "Reprendre" else "Pause") { paused = !paused }
            BarButton(painterResource(R.drawable.ic_next), "Suivante") { next() }
        }
    }
}

private tailrec fun android.content.Context.findActivity(): android.app.Activity? = when (this) {
    is android.app.Activity -> this
    is android.content.ContextWrapper -> baseContext.findActivity()
    else -> null
}

@Composable
private fun RowScope.BarButton(icon: Painter, label: String, on: Boolean = false, onClick: () -> Unit) {
    Column(
        Modifier.weight(1f).clip(RoundedCornerShape(12.dp)).background(if (on) DEEP_RAISED else Color.Transparent)
            .clickable(onClick = onClick, role = androidx.compose.ui.semantics.Role.Button).heightIn(min = 56.dp).padding(vertical = 6.dp),
        horizontalAlignment = Alignment.CenterHorizontally, verticalArrangement = Arrangement.Center,
    ) {
        Icon(icon, contentDescription = null, tint = DEEP_INK, modifier = Modifier.size(24.dp))
        Text(label, fontSize = 12.sp, color = DEEP_INK, maxLines = 1, modifier = Modifier.padding(top = 3.dp))
    }
}

// ---- 3. The end, and a past session ----

private fun dayOf(iso: String): String {
    val day = runCatching { LocalDate.parse(iso.take(10)) }.getOrNull() ?: return iso.take(10)
    val today = LocalDate.now()
    return when (day) {
        today -> "aujourd'hui"
        today.minusDays(1) -> "hier"
        else -> day.format(DateTimeFormatter.ofPattern(if (day.year == today.year) "d MMMM" else "d MMMM yyyy", Locale.FRENCH))
    }
}

private fun meta(s: SketchSession, images: Int) =
    "${SketchDraw.countText(images)} de ${SketchDraw.durationText(s.Seconds)}" + if (s.Boards.isNotEmpty()) " · ${s.Boards}" else ""

@Composable
private fun SessionPage(
    db: AkashicDatabase, id: Int, ended: Boolean, version: Int,
    onCamera: () -> Unit, onGallery: () -> Unit, onRemoveSheet: (String) -> Unit, onDelete: () -> Unit,
    onNew: () -> Unit, onBack: () -> Unit, onClose: () -> Unit,
) {
    val c = sketchColors()
    var session by remember(id) { mutableStateOf<SketchSession?>(null) }
    var images by remember(id) { mutableStateOf<List<RefImage>>(emptyList()) }
    var large by rememberSaveable { mutableStateOf<String?>(null) }
    var deleting by remember { mutableStateOf(false) }
    var removing by remember { mutableStateOf(false) }
    LaunchedEffect(id, version) {
        withContext(Dispatchers.IO) {
            images = db.sketchDao().imagesOf(id)
            session = db.sketchDao().getById(id)
        }
    }
    large?.let { path -> LargePicture(path) { large = null }; return }
    val s = session

    PageColumn {
        PageTitle(
            if (ended) "Séance terminée" else "Séance de croquis",
            s?.let { meta(it, images.size) + " · " + dayOf(it.CreatedAt) },
            onClose = if (ended) null else onBack, close = "Retour",
        )
        Column(Modifier.weight(1f).verticalScroll(rememberScrollState()).padding(horizontal = 20.dp)) {
            images.chunked(3).forEach { row ->
                Row(Modifier.padding(bottom = 8.dp), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    row.forEach { i -> Thumb(i.ImagePath, Modifier.weight(1f).aspectRatio(1f), i.Title.ifBlank { "Image de la séance" }) { large = i.ImagePath } }
                    repeat(3 - row.size) { Spacer(Modifier.weight(1f)) }
                }
            }
            if (s != null) {
                val sheet = s.SheetPath
                if (sheet == null) SheetZone(onCamera, onGallery)
                else {
                    SectionLabel("Ta feuille")
                    LocalImage(
                        sheet, Modifier.fillMaxWidth().heightIn(min = 120.dp, max = 420.dp).clip(RoundedCornerShape(12.dp))
                            .clickable(onClickLabel = "Voir en grand") { large = sheet }, maxSide = 1400, crop = false,
                    )
                    QuietButton("Retirer la photo", { removing = true }, Modifier.offset(x = flushLeft()))
                }
            }
            if (!ended && s != null) QuietButton("Supprimer la séance", { deleting = true }, Modifier.offset(x = flushLeft()))
            Spacer(Modifier.height(12.dp))
        }
        if (ended) Row(Modifier.fillMaxWidth().padding(horizontal = 20.dp, vertical = 12.dp), horizontalArrangement = Arrangement.spacedBy(10.dp)) {
            SecondButton("Nouvelle séance", Modifier.weight(1f), onNew)
            MainButton("Terminer", Modifier.weight(1f), onClick = onClose)
        }
    }
    if (deleting) ConfirmToBin("cette séance", onConfirm = onDelete, onDismiss = { deleting = false })
    if (removing) AlertDialog(
        onDismissRequest = { removing = false },
        title = { Text("Retirer la photo de ta feuille ?") },
        text = { Text("Cette suppression est définitive.") },
        confirmButton = { TextButton(onClick = { removing = false; s?.SheetPath?.let(onRemoveSheet) }) { Text("Retirer") } },
        dismissButton = { TextButton(onClick = { removing = false }) { Text("Annuler") } },
        containerColor = c.card,
    )
}

@Composable
private fun SheetZone(onCamera: () -> Unit, onGallery: () -> Unit) {
    val c = sketchColors()
    Column(
        Modifier.fillMaxWidth().padding(top = 8.dp, bottom = 12.dp).drawBehind {
            drawRoundRect(c.muted, style = Stroke(1.5.dp.toPx(), pathEffect = PathEffect.dashPathEffect(floatArrayOf(6.dp.toPx(), 5.dp.toPx()))), cornerRadius = CornerRadius(12.dp.toPx()))
        }.padding(16.dp),
    ) {
        Text("Ajouter la photo de ta feuille", fontSize = 15.sp, fontWeight = FontWeight.SemiBold, color = c.ink)
        Text("Appareil photo ou galerie. Elle reste avec cette séance.", fontSize = 14.sp, color = c.muted, modifier = Modifier.padding(top = 2.dp, bottom = 10.dp))
        Row(horizontalArrangement = Arrangement.spacedBy(10.dp)) {
            SecondButton("Photographier", Modifier.weight(1f), onCamera)
            SecondButton("Galerie", Modifier.weight(1f), onGallery)
        }
    }
}

@Composable
private fun LargePicture(path: String, onClose: () -> Unit) {
    androidx.activity.compose.BackHandler(onBack = onClose)
    Column(Modifier.fillMaxSize().background(DEEP)) {
        ZoomableLocalImage(path, rememberZoomState(path), Modifier.fillMaxWidth().weight(1f))
        Row(Modifier.fillMaxWidth().padding(8.dp), horizontalArrangement = Arrangement.Center) {
            BarButton(rememberVectorPainter(Icons.Default.Close), "Fermer", onClick = onClose)
        }
    }
}

// ---- Past sessions ----

private class PastSession(val session: SketchSession, val images: List<RefImage>)

@Composable
private fun PastPage(db: AkashicDatabase, version: Int, onOpen: (Int) -> Unit, onBack: () -> Unit, onClose: () -> Unit) {
    val c = sketchColors()
    var all by remember { mutableStateOf<List<PastSession>?>(null) }
    LaunchedEffect(version) {
        all = withContext(Dispatchers.IO) { db.sketchDao().getAll().map { PastSession(it, db.sketchDao().imagesOf(it.Id)) } }
    }
    PageColumn {
        PageTitle("Séances passées", null, onBack, close = "Retour")
        val sessions = all ?: return@PageColumn
        if (sessions.isEmpty()) Text("Aucune séance pour l'instant.", fontSize = 14.sp, color = c.muted, modifier = Modifier.padding(horizontal = 20.dp, vertical = 8.dp))
        LazyColumn(Modifier.weight(1f)) {
            items(sessions, key = { it.session.Id }) { p ->
                Column(Modifier.fillMaxWidth().clickable { onOpen(p.session.Id) }.padding(horizontal = 20.dp, vertical = 10.dp)) {
                    Text(dayOf(p.session.CreatedAt).replaceFirstChar { it.uppercase() }, fontSize = 16.sp, fontWeight = FontWeight.SemiBold, color = c.ink)
                    Text(meta(p.session, p.images.size), fontSize = 14.sp, color = c.muted)
                    val paths = (listOfNotNull(p.session.SheetPath) + p.images.map { it.ImagePath }).take(5)
                    Row(Modifier.padding(top = 8.dp), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                        paths.forEach { Thumb(it, Modifier.weight(1f).aspectRatio(1f), null, null) }
                        repeat(5 - paths.size) { Spacer(Modifier.weight(1f)) }
                    }
                }
            }
        }
    }
}

// ---- The pieces, each in the two looks ----

private class SketchColors(val page: Color, val card: Color, val ink: Color, val muted: Color)

@Composable
private fun sketchColors(): SketchColors =
    if (isNewLook()) LocalSectionStyle.current.let { SketchColors(it.page, it.card, it.ink, it.inkMuted) }
    else SketchColors(Palette.AppBg, Palette.Surface1, Palette.Text, Palette.TextMuted)

@Composable
private fun PageColumn(content: @Composable ColumnScope.() -> Unit) {
    val text = if (isNewLook()) TextStyle(fontFamily = LocalSectionStyle.current.base.body) else LocalTextStyle.current
    CompositionLocalProvider(LocalTextStyle provides text) {
        Column(Modifier.fillMaxSize().background(sketchColors().page), content = content)
    }
}

@Composable
private fun PageTitle(title: String, under: String?, onClose: (() -> Unit)?, close: String = "Fermer") {
    val c = sketchColors()
    Row(Modifier.fillMaxWidth().padding(start = 20.dp, end = 8.dp, top = 12.dp, bottom = 8.dp), verticalAlignment = Alignment.Top) {
        Column(Modifier.weight(1f).padding(top = 8.dp)) {
            if (isNewLook()) Text(title, style = LocalSectionStyle.current.displayText(26.sp).copy(fontWeight = FontWeight.Bold))
            else Text(title, fontSize = 22.sp, fontWeight = FontWeight.Bold, color = c.ink)
            if (under != null) Text(under, fontSize = 14.sp, lineHeight = 20.sp, color = c.muted, modifier = Modifier.padding(top = 2.dp))
        }
        if (onClose != null) QuietButton(close, onClose)
    }
}

@Composable
private fun SectionLabel(text: String) =
    Text(text, fontSize = 14.sp, fontWeight = FontWeight.SemiBold, color = sketchColors().ink, modifier = Modifier.padding(top = 18.dp, bottom = 6.dp))

@Composable
private fun ChoiceChip(text: String, selected: Boolean, onClick: () -> Unit) {
    if (isNewLook()) PillChip(text, selected = selected, onClick = onClick)
    else FilterChip(selected = selected, onClick = onClick, label = { Text(text) })
}

@Composable
private fun StepButton(sign: String, name: String, enabled: Boolean, onClick: () -> Unit) {
    val c = sketchColors()
    Box(
        Modifier.size(48.dp).clip(RoundedCornerShape(24.dp)).background(if (isNewLook()) c.card else Palette.Surface2)
            .clickable(enabled = enabled, role = androidx.compose.ui.semantics.Role.Button, onClick = onClick).semantics { contentDescription = name },
        contentAlignment = Alignment.Center,
    ) { Text(sign, fontSize = 22.sp, color = if (enabled) c.ink else c.muted) }
}

@Composable
private fun MainButton(text: String, modifier: Modifier, enabled: Boolean = true, onClick: () -> Unit) {
    if (isNewLook()) PillButton(text, onClick, modifier, enabled = enabled)
    else Button(onClick, modifier.heightIn(min = 48.dp), enabled = enabled) { Text(text) }
}

@Composable
private fun SecondButton(text: String, modifier: Modifier, onClick: () -> Unit) {
    if (isNewLook()) PillButton(text, onClick, modifier, primary = false)
    else OutlinedButton(onClick, modifier.heightIn(min = 48.dp), contentPadding = PaddingValues(horizontal = 8.dp)) { Text(text, maxLines = 1) }
}

/** Brings a [QuietButton]'s text to the page's left edge: its own padding, in each look. */
@Composable
private fun flushLeft() = if (isNewLook()) (-8).dp else (-12).dp

@Composable
private fun QuietButton(text: String, onClick: () -> Unit, modifier: Modifier = Modifier) {
    if (isNewLook()) TextAction(text, onClick, modifier)
    else TextButton(onClick, modifier.heightIn(min = 48.dp)) { Text(text) }
}

@Composable
private fun Thumb(path: String, modifier: Modifier, name: String?, onClick: (() -> Unit)?) {
    val shaped = modifier.clip(RoundedCornerShape(if (isNewLook()) 12.dp else 8.dp))
    LocalImage(
        path,
        if (onClick == null) shaped else shaped.clickable(onClick = onClick).semantics { if (name != null) contentDescription = name },
        maxSide = 400,
    )
}
