/* The full-screen tools: they take over the whole display, system bars included.
 *
 *   screen wipe   touch is locked so the glass can be wiped; press and hold two seconds to leave
 *   pixel check   one colour at a time; tap for the next, hold to leave
 *   touch test    a grid that lights up where a finger was felt
 */
package co.immanuel.arkcleanup.ui

import android.app.Activity
import androidx.activity.compose.BackHandler
import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.animation.core.tween
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.gestures.awaitEachGesture
import androidx.compose.foundation.gestures.awaitFirstDown
import androidx.compose.foundation.gestures.waitForUpOrCancellation
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.alpha
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.platform.LocalView
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.core.view.WindowCompat
import androidx.core.view.WindowInsetsCompat
import androidx.core.view.WindowInsetsControllerCompat
import kotlinx.coroutines.delay

private val PIXEL_COLOURS = listOf(Color.Red to "Red", Color.Green to "Green", Color.Blue to "Blue", Color.White to "White", Color.Black to "Black")

@Composable
fun StageOverlay(state: AppState, stage: Stage) {
    val view = LocalView.current
    val close = { state.stage = null }
    // The whole display: hide the status and navigation bars while the tool is up.
    DisposableEffect(Unit) {
        val window = (view.context as? Activity)?.window
        val bars = window?.let { WindowCompat.getInsetsController(it, view) }
        bars?.systemBarsBehavior = WindowInsetsControllerCompat.BEHAVIOR_SHOW_TRANSIENT_BARS_BY_SWIPE
        bars?.hide(WindowInsetsCompat.Type.systemBars())
        onDispose { bars?.show(WindowInsetsCompat.Type.systemBars()) }
    }
    KeepScreenOn(true)
    when (stage) {
        is Stage.Wipe -> {
            // Back is swallowed on purpose: a wiping hand must not be able to leave by accident.
            BackHandler { }
            HoldStage(if (stage.light) Color.White else Color.Black, stage.light, "Touch is locked. Wipe the screen.\n\nPress and hold anywhere for two seconds to finish.", 3500,
                onTap = {}, onHeld = { close(); state.say("Screen unlocked.") })
        }
        Stage.Pixels -> {
            var i by remember { mutableIntStateOf(0) }
            BackHandler { close() }
            val (colour, name) = PIXEL_COLOURS[i]
            HoldStage(colour, name == "White" || name == "Green", name + " · " + (i + 1) + " of " + PIXEL_COLOURS.size +
                "\n\nLook for a dot that stays dark or the wrong colour. Tap for the next colour, hold to finish.", 2500, key = i,
                onTap = { i = (i + 1) % PIXEL_COLOURS.size }, onHeld = close)
        }
        Stage.Touch -> {
            BackHandler { close() }
            TouchStage(state, close)
        }
    }
}

/** A plain colour that reacts to a tap and to a two-second hold. The note fades after a moment so it does not hide a pixel. */
@Composable
private fun HoldStage(colour: Color, light: Boolean, note: String, fadeAfterMs: Int, key: Int = 0, onTap: () -> Unit, onHeld: () -> Unit) {
    var holdAt by remember { mutableStateOf<Offset?>(null) }
    var faded by remember(key) { mutableStateOf(false) }
    LaunchedEffect(key) { delay(fadeAfterMs.toLong()); faded = true }
    val noteAlpha by animateFloatAsState(if (faded) 0f else 1f, tween(600), label = "note")
    val grow by animateFloatAsState(if (holdAt != null) 1f else 0f, tween(if (holdAt != null) 2000 else 0), label = "hold")
    val ink = if (light) Color.Black else Color.White
    Box(Modifier.fillMaxSize().background(colour).semantics { contentDescription = note }.pointerInput(key) {
        awaitEachGesture {
            val down = awaitFirstDown(requireUnconsumed = false)
            val startedAt = System.currentTimeMillis()
            holdAt = down.position
            var released = false
            val timedOut = withTimeoutOrNull(2000L) { waitForUpOrCancellation(); released = true; true } == null
            holdAt = null
            if (timedOut && !released) onHeld() else if (System.currentTimeMillis() - startedAt < 600) onTap()
        }
    }, contentAlignment = Alignment.Center) {
        Text(note, color = ink.copy(alpha = 0.75f), textAlign = TextAlign.Center, fontSize = 17.sp, modifier = Modifier.padding(32.dp).alpha(noteAlpha))
        val at = holdAt
        if (at != null) Canvas(Modifier.fillMaxSize()) {
            drawCircle(ink.copy(alpha = 0.25f), 44.dp.toPx(), at, style = Stroke(4.dp.toPx()))
            drawArc(ink.copy(alpha = 0.8f), -90f, 360f * grow, false, Offset(at.x - 44.dp.toPx(), at.y - 44.dp.toPx()), Size(88.dp.toPx(), 88.dp.toPx()), style = Stroke(4.dp.toPx()))
        }
    }
}

private const val COLS = 7
private const val ROWS = 13

@Composable
private fun TouchStage(state: AppState, close: () -> Unit) {
    val hit = remember { BooleanArray(COLS * ROWS) }
    var count by remember { mutableIntStateOf(0) }
    var fingers by remember { mutableIntStateOf(0) }
    Box(Modifier.fillMaxSize().background(Color(0xFF0B0D10))) {
        Canvas(Modifier.fillMaxSize().pointerInput(Unit) {
            awaitPointerEventScope {
                while (true) {
                    val ev = awaitPointerEvent()
                    val down = ev.changes.filter { it.pressed }
                    if (down.size > fingers) fingers = down.size
                    for (c in down) {
                        val cx = (c.position.x / size.width * COLS).toInt().coerceIn(0, COLS - 1)
                        val cy = (c.position.y / size.height * ROWS).toInt().coerceIn(0, ROWS - 1)
                        if (!hit[cy * COLS + cx]) { hit[cy * COLS + cx] = true; count++; if (count == COLS * ROWS) state.say("Every part of the screen responds.") }
                    }
                }
            }
        }) {
            val cw = size.width / COLS; val ch = size.height / ROWS
            @Suppress("UNUSED_EXPRESSION") count   // redraw when a new cell is hit
            for (y in 0 until ROWS) for (x in 0 until COLS) {
                drawRect(if (hit[y * COLS + x]) DarkTones.green else DarkTones.card,   // Harbour Night: the stage is always dark
                     Offset(x * cw + 1.5f, y * ch + 1.5f), Size(cw - 3f, ch - 3f))
            }
        }
        Text("$count of ${COLS * ROWS} areas felt your finger · most fingers at once: $fingers", color = Color.White, textAlign = TextAlign.Center, fontSize = 14.sp,
            modifier = Modifier.align(Alignment.TopCenter).statusBarsPadding().padding(16.dp).background(Color(0xAA000000)).padding(horizontal = 10.dp, vertical = 6.dp))
        Box(Modifier.align(Alignment.BottomCenter).navigationBarsPadding().padding(24.dp)) { MainButton("Finish", close) }
    }
}
