/* The pieces every screen is built from: cards, buttons, the ring, pills, previews, sheets. */
package co.immanuel.arkcleanup.ui

import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.core.LinearEasing
import androidx.compose.animation.core.RepeatMode
import androidx.compose.animation.core.animateFloat
import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.animation.core.infiniteRepeatable
import androidx.compose.animation.core.rememberInfiniteTransition
import androidx.compose.animation.core.tween
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ColumnScope
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.RowScope
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.Checkbox
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.LocalContentColor
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.ModalBottomSheetProperties
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.SheetValue
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.rememberModalBottomSheetState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.rotate
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalView
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import co.immanuel.arkcleanup.core.Entry
import co.immanuel.arkcleanup.core.FileKind
import co.immanuel.arkcleanup.core.Folder
import co.immanuel.arkcleanup.core.fileKind
import co.immanuel.arkcleanup.core.hue
import co.immanuel.arkcleanup.core.mediaKind
import co.immanuel.arkcleanup.data.Thumbs

val CardShape = RoundedCornerShape(18.dp)
val ButtonShape = RoundedCornerShape(12.dp)

@Composable
fun Ic(name: String, size: Dp = 22.dp, tint: Color = LocalContentColor.current, desc: String? = null) {
    Icon(icon(name), contentDescription = desc, tint = tint, modifier = Modifier.size(size))
}

@Composable
fun IconBtn(name: String, desc: String, onClick: () -> Unit, tint: Color = LocalContentColor.current, enabled: Boolean = true) {
    IconButton(onClick = onClick, enabled = enabled) { Ic(name, 22.dp, if (enabled) tint else tint.copy(alpha = 0.4f), desc) }
}

/** A white (or dark) rounded card. */
@Composable
fun Panel(modifier: Modifier = Modifier, onClick: (() -> Unit)? = null, pad: Dp = 16.dp, content: @Composable ColumnScope.() -> Unit) {
    val t = LocalTones.current
    val base = modifier.fillMaxWidth()
    Surface(
        modifier = if (onClick != null) base.clip(CardShape).clickable(onClick = onClick) else base,
        shape = CardShape, color = t.card, contentColor = t.ink, shadowElevation = if (t.dark) 0.dp else 1.dp,
        border = if (t.dark) androidx.compose.foundation.BorderStroke(1.dp, t.line) else null,
    ) { Column(Modifier.padding(pad), content = content) }
}

@Composable
fun MainButton(text: String, onClick: () -> Unit, modifier: Modifier = Modifier, enabled: Boolean = true, big: Boolean = false, danger: Boolean = false) {
    val t = LocalTones.current
    Button(
        onClick = onClick, enabled = enabled, shape = if (big) RoundedCornerShape(14.dp) else ButtonShape,
        modifier = modifier.heightIn(min = if (big) 52.dp else 48.dp),
        colors = ButtonDefaults.buttonColors(containerColor = if (danger) t.red else t.accent, contentColor = if (danger) t.onTone else t.accentInk),
        contentPadding = PaddingValues(horizontal = if (big) 22.dp else 16.dp, vertical = 10.dp),
    ) { Text(text, fontWeight = FontWeight.SemiBold, fontSize = if (big) 17.sp else 15.sp, textAlign = TextAlign.Center) }
}

/** An outlined button for the second choice. */
@Composable
fun SoftButton(text: String, onClick: () -> Unit, modifier: Modifier = Modifier, enabled: Boolean = true, small: Boolean = false, iconName: String? = null, desc: String? = null) {
    val t = LocalTones.current
    OutlinedButton(
        onClick = onClick, enabled = enabled, shape = if (small) RoundedCornerShape(10.dp) else ButtonShape,
        // `desc` is what a screen reader says when the visible word alone ("Test", "Allow") would not say what for.
        modifier = (if (desc != null) modifier.semantics { contentDescription = desc } else modifier).heightIn(min = if (small) 40.dp else 48.dp),
        border = androidx.compose.foundation.BorderStroke(1.dp, t.line),
        colors = ButtonDefaults.outlinedButtonColors(contentColor = t.ink, containerColor = t.card),
        contentPadding = PaddingValues(horizontal = if (small) 12.dp else 16.dp, vertical = if (small) 6.dp else 10.dp),
    ) {
        if (iconName != null) { Ic(iconName, 18.dp); Spacer(Modifier.width(6.dp)) }
        Text(text, fontWeight = FontWeight.SemiBold, fontSize = if (small) 14.sp else 15.sp, textAlign = TextAlign.Center)
    }
}

/** A text-only button for the quiet choice. */
@Composable
fun LinkButton(text: String, onClick: () -> Unit, modifier: Modifier = Modifier, enabled: Boolean = true, color: Color = LocalTones.current.accent) {
    TextButton(onClick = onClick, enabled = enabled, modifier = modifier.heightIn(min = 44.dp), contentPadding = PaddingValues(horizontal = 8.dp, vertical = 6.dp)) {
        Text(text, color = if (enabled) color else color.copy(alpha = 0.45f), fontWeight = FontWeight.SemiBold, fontSize = 15.sp)
    }
}

@Composable
fun Pill(text: String, bg: Color = LocalTones.current.soft, fg: Color = LocalTones.current.muted) {
    Text(text, color = fg, style = MaterialTheme.typography.labelMedium, maxLines = 1, overflow = TextOverflow.Ellipsis,
        modifier = Modifier.clip(RoundedCornerShape(999.dp)).background(bg).padding(horizontal = 9.dp, vertical = 3.dp))
}

@Composable
fun Muted(text: String, modifier: Modifier = Modifier, small: Boolean = false, maxLines: Int = Int.MAX_VALUE) {
    Text(text, color = LocalTones.current.muted, style = if (small) MaterialTheme.typography.bodySmall else MaterialTheme.typography.bodyMedium, modifier = modifier,
        maxLines = maxLines, overflow = TextOverflow.Ellipsis)
}

@Composable
fun SectionTitle(title: String, sub: String? = null) {
    Column(Modifier.padding(top = 10.dp, bottom = 2.dp, start = 4.dp, end = 4.dp)) {
        Text(title, style = MaterialTheme.typography.titleMedium, modifier = Modifier.semantics { heading() })
        if (sub != null) Muted(sub)
    }
}

/**
 * The ring. `fraction` is how much of it is filled (0..1); while `busy` a short arc circles
 * instead. The track is a lighter step of the fill's own colour, so the state reads across the
 * whole ring.
 */
@Composable
fun Ring(fraction: Float, text: String, label: String, busy: Boolean, color: Color, modifier: Modifier = Modifier, size: Dp = 132.dp, stroke: Dp = 12.dp) {
    val sweep by animateFloatAsState(fraction.coerceIn(0f, 1f), tween(700), label = "ring")
    // The circling arc only exists while something is running: an idle screen must not keep redrawing.
    val angle = if (busy) rememberInfiniteTransition(label = "spin").animateFloat(0f, 360f, infiniteRepeatable(tween(1400, easing = LinearEasing), RepeatMode.Restart), label = "spin").value else 0f
    Box(modifier.size(size).clearAndSetSemantics { if (text.isNotEmpty()) contentDescription = "$text $label" }, contentAlignment = Alignment.Center) {
        Canvas(Modifier.size(size).rotate(angle)) {
            val w = stroke.toPx()
            val inset = w / 2
            val arc = Size(this.size.width - w, this.size.height - w)
            drawArc(color.copy(alpha = 0.18f), 0f, 360f, false, Offset(inset, inset), arc, style = Stroke(w))
            if (busy) drawArc(color, -90f, 80f, false, Offset(inset, inset), arc, style = Stroke(w, cap = StrokeCap.Round))
            else if (sweep > 0.004f) drawArc(color, -90f, 360f * sweep, false, Offset(inset, inset), arc, style = Stroke(w, cap = StrokeCap.Round))
        }
        if (text.isNotEmpty()) Column(horizontalAlignment = Alignment.CenterHorizontally) {
            Text(text, fontSize = 27.sp, fontWeight = FontWeight.ExtraBold, letterSpacing = (-0.5).sp)
            Muted(label, small = true)
        }
    }
}

/** One whole split into parts: a thin bar with a gap in the surface colour between the parts. */
@Composable
fun SegBar(parts: List<Pair<Color, Long>>, modifier: Modifier = Modifier, height: Dp = 10.dp) {
    val track = LocalTones.current.soft
    Canvas(modifier.fillMaxWidth().height(height).clip(RoundedCornerShape(999.dp)).background(track)) {
        val total = parts.sumOf { it.second }.toFloat()
        if (total <= 0f) return@Canvas
        val gap = 2.dp.toPx()
        var x = 0f
        for ((c, v) in parts) {
            if (v <= 0) continue
            val w = size.width * (v / total)
            drawRect(c, Offset(x, 0f), Size((w - gap).coerceAtLeast(1f), size.height))
            x += w
        }
    }
}

/** A thin determinate progress line. */
@Composable
fun ProgressLine(fraction: Float, modifier: Modifier = Modifier, color: Color = LocalTones.current.accent) {
    val f by animateFloatAsState(fraction.coerceIn(0f, 1f), label = "progress")
    Canvas(modifier.fillMaxWidth().height(6.dp).clip(RoundedCornerShape(999.dp)).background(LocalTones.current.soft)) {
        drawRect(color, Offset.Zero, Size(size.width * f, size.height))
    }
}

/** A coloured circle with the first letter: the same app always gets the same colour. */
@Composable
fun Avatar(name: String, size: Dp = 40.dp) {
    val c = remember(name) { Color.hsl(hue(name).toFloat(), 0.55f, 0.42f) }
    Box(Modifier.size(size).clip(CircleShape).background(c), contentAlignment = Alignment.Center) {
        Text(name.take(1).uppercase(), color = Color.White, fontWeight = FontWeight.Bold, fontSize = (size.value * 0.42f).sp)
    }
}

fun iconFor(name: String, isDir: Boolean): String = if (isDir) "folder" else when (fileKind(name)) {
    FileKind.IMAGE -> "image"; FileKind.VIDEO -> "play"; FileKind.AUDIO -> "note"; FileKind.ARCHIVE -> "box"; FileKind.INSTALLER -> "download"; else -> "files"
}

/** A small preview of a photo or video; an icon for everything else. */
@Composable
fun Thumb(folder: Folder, entry: Entry, isDir: Boolean, size: Dp = 46.dp) {
    val t = LocalTones.current
    val ctx = LocalContext.current
    val px = with(LocalDensity.current) { size.roundToPx() }.coerceAtMost(512)
    val wants = !isDir && mediaKind(entry.name).isNotEmpty()
    var bmp by remember(folder.location, entry.name, entry.mtime) { mutableStateOf(if (wants) Thumbs.cached(folder, entry, px) else null) }
    if (wants && bmp == null) LaunchedEffect(folder.location, entry.name, entry.mtime) { bmp = Thumbs.load(ctx, folder, entry, px) }
    Box(Modifier.size(size).clip(RoundedCornerShape(10.dp)).background(t.soft), contentAlignment = Alignment.Center) {
        val b = bmp
        if (b != null) Image(b.asImageBitmap(), null, Modifier.size(size), contentScale = ContentScale.Crop)
        else Ic(iconFor(entry.name, isDir), (size.value * 0.5f).dp, t.muted)
    }
}

/** A line that opens to show more, like <details> on the web. */
@Composable
fun Expand(title: String, modifier: Modifier = Modifier, startOpen: Boolean = false, content: @Composable ColumnScope.() -> Unit) {
    var open by rememberSaveable(title) { mutableStateOf(startOpen) }
    Column(modifier) {
        Row(Modifier.fillMaxWidth().clip(RoundedCornerShape(10.dp)).clickable(role = Role.Button) { open = !open }.heightIn(min = 48.dp).padding(vertical = 8.dp),
            verticalAlignment = Alignment.CenterVertically) {
            Text(title, style = MaterialTheme.typography.titleSmall, modifier = Modifier.weight(1f))
            Ic(if (open) "up" else "down", 20.dp, LocalTones.current.muted, if (open) "Close" else "Open")
        }
        AnimatedVisibility(open) { Column(Modifier.padding(bottom = 6.dp), verticalArrangement = Arrangement.spacedBy(8.dp), content = content) }
    }
}

@Composable
fun CheckRow(checked: Boolean, onChange: (Boolean) -> Unit, text: String, modifier: Modifier = Modifier, enabled: Boolean = true) {
    Row(modifier.clip(RoundedCornerShape(10.dp)).clickable(enabled = enabled, role = Role.Checkbox) { onChange(!checked) }.heightIn(min = 48.dp).padding(end = 8.dp),
        verticalAlignment = Alignment.CenterVertically) {
        Checkbox(checked, null, enabled = enabled, modifier = Modifier.padding(horizontal = 10.dp))
        Text(text, style = MaterialTheme.typography.bodyMedium)
    }
}

/** A note on a tinted background: plain information, a warning, or an error. */
@Composable
fun Note(text: String, tone: String = "info", content: (@Composable ColumnScope.() -> Unit)? = null) {
    val t = LocalTones.current
    val (bg, fg, ic) = when (tone) {
        "warn" -> Triple(t.amberSoft, t.amber, "warn")
        "error" -> Triple(t.redSoft, t.red, "warn")
        "good" -> Triple(t.greenSoft, t.green, "check")
        else -> Triple(t.soft, t.muted, "info")
    }
    Row(Modifier.fillMaxWidth().clip(RoundedCornerShape(12.dp)).background(bg).padding(12.dp), horizontalArrangement = Arrangement.spacedBy(10.dp)) {
        Ic(ic, 20.dp, fg)
        Column(Modifier.weight(1f)) {
            Text(text, style = MaterialTheme.typography.bodyMedium, color = t.ink)
            if (content != null) content()
        }
    }
}

@Composable
fun EmptyNote(text: String, modifier: Modifier = Modifier) {
    Text(text, color = LocalTones.current.muted, textAlign = TextAlign.Center, modifier = modifier.fillMaxWidth().padding(horizontal = 24.dp, vertical = 40.dp))
}

/** "Where — Internal storage/Download" pairs. */
@Composable
fun Facts(rows: List<Pair<String, String>>, modifier: Modifier = Modifier) {
    Column(modifier, verticalArrangement = Arrangement.spacedBy(8.dp)) {
        for ((k, v) in rows) Row(horizontalArrangement = Arrangement.spacedBy(12.dp)) {
            Muted(k, Modifier.width(92.dp))
            Text(v, style = MaterialTheme.typography.bodyMedium, modifier = Modifier.weight(1f))
        }
    }
}

/** Text that keeps its line breaks and spacing: a checklist, a list of names. */
@Composable
fun Pre(text: String, modifier: Modifier = Modifier) {
    val t = LocalTones.current
    Text(text, fontFamily = FontFamily.Monospace, fontSize = 12.5.sp, lineHeight = 18.sp, color = t.ink,
        modifier = modifier.fillMaxWidth().clip(RoundedCornerShape(12.dp)).background(t.soft).border(1.dp, t.line, RoundedCornerShape(12.dp)).padding(12.dp))
}

/** A bottom sheet. While `locked` (work in progress) it cannot be swiped or backed away. */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun Sheet(onClose: () -> Unit, locked: Boolean = false, content: @Composable ColumnScope.() -> Unit) {
    val t = LocalTones.current
    val lockNow by androidx.compose.runtime.rememberUpdatedState(locked)
    val app = LocalState.current
    DisposableEffect(Unit) { app.sheets++; onDispose { app.sheets-- } }
    val state = rememberModalBottomSheetState(skipPartiallyExpanded = true, confirmValueChange = { !(lockNow && it == SheetValue.Hidden) })
    ModalBottomSheet(
        onDismissRequest = { if (!locked) onClose() }, sheetState = state, containerColor = t.card, contentColor = t.ink,
        shape = RoundedCornerShape(topStart = 24.dp, topEnd = 24.dp), sheetMaxWidth = 640.dp,
        properties = ModalBottomSheetProperties(shouldDismissOnBackPress = !locked),
    ) {
        Column(Modifier.fillMaxWidth().verticalScroll(rememberScrollState()).padding(start = 20.dp, end = 20.dp, bottom = 20.dp).navigationBarsPadding(),
            verticalArrangement = Arrangement.spacedBy(12.dp), content = content)
    }
}

@Composable
fun SheetTitle(title: String, sub: String? = null) {
    Column {
        Text(title, style = MaterialTheme.typography.headlineSmall, modifier = Modifier.semantics { heading() })
        if (sub != null) Muted(sub, Modifier.padding(top = 4.dp))
    }
}

/** The buttons at the foot of a sheet: the main one last, so it sits under the thumb. */
@Composable
fun SheetActions(content: @Composable RowScope.() -> Unit) {
    Row(Modifier.fillMaxWidth().padding(top = 6.dp), horizontalArrangement = Arrangement.spacedBy(10.dp, Alignment.End), verticalAlignment = Alignment.CenterVertically, content = content)
}

/** Keeps the screen from going dark while something long is running. */
@Composable
fun KeepScreenOn(active: Boolean) {
    val view = LocalView.current
    DisposableEffect(active) {
        if (active) view.keepScreenOn = true
        onDispose { if (active) view.keepScreenOn = false }
    }
}

/** Content never grows wider than a comfortable reading width on tablets and unfolded phones. */
fun Modifier.readable(): Modifier = this.fillMaxWidth().widthIn(max = 760.dp)
