/* Similar photos: pictures of one scene taken more than once, as alike as the person chooses.
 * The same screen as the web app's (pwa-app/app/js/main.js, "similar photos"), on core/Similar.kt.
 *
 *   controls  how alike (a slider, 1-30%), taken how close together, in which order, a search
 *   groups    the best shot of each group first; nothing is picked for the person
 *   bar       what is picked, and Remove (to the bin, through the one removal sheet)
 */
package co.immanuel.arkcleanup.ui

import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.selection.toggleable
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.Checkbox
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Slider
import androidx.compose.material3.SliderDefaults
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.stateDescription
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import co.immanuel.arkcleanup.core.Pct
import co.immanuel.arkcleanup.core.SimGroup
import co.immanuel.arkcleanup.core.SimMember
import co.immanuel.arkcleanup.core.SimilarPlain
import co.immanuel.arkcleanup.core.WINDOWS
import co.immanuel.arkcleanup.core.ago
import co.immanuel.arkcleanup.core.dateText
import co.immanuel.arkcleanup.core.human
import co.immanuel.arkcleanup.core.ownerOf
import co.immanuel.arkcleanup.core.plural
import co.immanuel.arkcleanup.core.similarRequest
import co.immanuel.arkcleanup.core.spanText
import kotlin.math.roundToInt

private const val PAGE = 40   // groups drawn before "Show more"
private val ORDERS = listOf("alike" to "Most alike first", "space" to "Most space first", "newest" to "Newest first")

@OptIn(ExperimentalLayoutApi::class)
@Composable
fun SimilarScreen(state: AppState) {
    val t = LocalTones.current
    val res = state.result
    val run = state.simRun
    val all = state.simGroups
    val prefs = state.prefs
    val pct = prefs.similarPct
    val window = prefs.similarWindow
    val order = prefs.similarSort
    var query by rememberSaveable { mutableStateOf("") }
    var limit by remember { mutableIntStateOf(PAGE) }
    var slider by remember { mutableFloatStateOf(pct.toFloat()) }
    var detail by remember { mutableStateOf<Pair<SimGroup, SimMember>?>(null) }
    val photos = remember(res, state.rev) { state.simPhotos().size }
    val done = state.scan.status == "done"

    // Opening the screen is asking for the search; the photos it has seen before are not drawn again.
    LaunchedEffect(res) { if (state.simRun.status == "idle") state.searchSimilar() }

    val shown = remember(all, query, order) {
        val q = query.trim().lowercase()
        val list = all.filter { g -> q.isEmpty() || g.members.any { it.photo.rec?.path?.lowercase()?.contains(q) == true } }
        when (order) {
            "space" -> list.sortedWith(compareByDescending<SimGroup> { it.spare }.thenBy { it.key })
            "newest" -> list.sortedWith(compareByDescending<SimGroup> { g -> g.members.maxOf { it.photo.mtime } }.thenBy { it.key })
            else -> list
        }
    }
    val chosen = all.flatMap { g -> g.members.filter { it.photo.id in state.simPicked && it.photo.rec?.gone == false } }
    val spare = all.sumOf { it.spare }

    Column(Modifier.fillMaxSize()) {
        TitleBar(state, "Similar photos", if (run.status == "done" && all.isNotEmpty()) plural(all.size, "group") + " · " + human(spare) + " could go" else null)
        if (res == null) {
            EmptyNote("Similar photos are found among the photos a check saw. Start one on the Clean tab.")
            Box(Modifier.fillMaxWidth(), contentAlignment = Alignment.Center) { MainButton("Go to the Clean tab", { state.tab(Screen.Clean) }) }
            return@Column
        }
        LazyColumn(Modifier.weight(1f).fillMaxWidth(), contentPadding = PaddingValues(start = 16.dp, end = 16.dp, bottom = 16.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
            item("intro") { Muted("Photos of the same scene taken more than once. ARK Cleanup compares what the pictures show, so retakes and burst frames end up together even when no two files are the same.") }
            item("controls") {
                Panel {
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        Text("How alike", style = MaterialTheme.typography.titleMedium, modifier = Modifier.weight(1f).semantics { heading() })
                        Text("Up to " + slider.roundToInt() + "% different", color = t.fathom, fontWeight = FontWeight.Bold)
                    }
                    Slider(slider, { slider = it.roundToInt().toFloat(); state.setSimilarPct(slider.roundToInt()) }, valueRange = Pct.MIN.toFloat()..Pct.MAX.toFloat(), steps = Pct.MAX - Pct.MIN - 1,
                        colors = SliderDefaults.colors(thumbColor = t.fathom, activeTrackColor = t.fathom, activeTickColor = Color.Transparent, inactiveTrackColor = t.soft, inactiveTickColor = Color.Transparent),
                        modifier = Modifier.semantics { contentDescription = "How alike the photos of a group must be"; stateDescription = "Up to " + slider.roundToInt() + " percent different" })
                    Row { Muted("1%: nearly identical", Modifier.weight(1f), small = true); Muted("30%: loosely alike", small = true) }
                    Row(Modifier.padding(top = 6.dp).horizontalScroll(rememberScrollState()), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                        ChipMenu(WINDOWS.first { it.first == window }.second, WINDOWS, { state.setSimilarWindow(it) }, window != 0L)
                        ChipMenu(ORDERS.firstOrNull { it.first == order }?.second ?: ORDERS[0].second, ORDERS, { prefs.similarSort = it }, false)
                    }
                    OutlinedTextField(query, { query = it; limit = PAGE }, Modifier.fillMaxWidth().padding(top = 4.dp), singleLine = true, shape = ButtonShape, placeholder = { Text("Search file names or folders…") },
                        leadingIcon = { Ic("search", 20.dp, t.muted) }, keyboardOptions = KeyboardOptions(imeAction = ImeAction.Search))
                    Row(Modifier.padding(top = 10.dp), verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(12.dp)) {
                        if (run.status == "running") SoftButton("Stop", { state.stopSimilar() })
                        else MainButton(if (run.status == "done") "Search again" else "Search photos", { state.searchSimilar() }, enabled = done && photos >= 2)
                        Muted(when {
                            !done -> "Check the phone on the Clean tab first."
                            run.status == "running" -> "Looking at each photo once, on the phone. Keep ARK Cleanup open."
                            run.status == "done" -> plural(run.total, "photo") + " compared" + (if (run.failed > 0) "; " + plural(run.failed, "picture") + " could not be drawn" else "") + ". Move the slider and the groups change at once."
                            run.status == "error" -> "The search ran into a problem: " + run.error
                            photos < 2 -> "There are fewer than two photos to compare."
                            else -> "ARK Cleanup looks at each of the " + plural(photos, "photo") + " once, on the phone, and remembers them for next time."
                        }, Modifier.weight(1f), small = true)
                    }
                    if (run.status == "running") {
                        ProgressLine(if (run.total > 0) run.done.toFloat() / run.total else 0f, Modifier.padding(top = 10.dp), t.fathom)
                        Muted(run.done.toString() + " of " + plural(run.total, "photo") + (if (run.current.isNotEmpty()) " · " + run.current else ""), Modifier.padding(top = 4.dp), small = true, maxLines = 1)
                    }
                }
            }
            if (run.status == "done") {
                if (shown.isEmpty()) {
                    item("none") { EmptyNote(if (all.isNotEmpty()) "Nothing matches your search." else "No photos are within $pct% of each other" + (if (window > 0) " and taken that close together" else "") + ". Move the slider to the right to allow more difference.") }
                } else {
                    item("tools") {
                        Row {
                            LinkButton("Select all but the best shots", { for (g in shown) state.simPickOthers(g) })
                            LinkButton("Select none", { state.simPicked.clear() }, color = t.muted)
                        }
                    }
                    items(shown.take(limit), key = { it.key }) { g -> GroupPanel(state, g) { m -> detail = g to m } }
                    if (shown.size > limit) item("more") {
                        Box(Modifier.fillMaxWidth(), contentAlignment = Alignment.Center) { SoftButton("Show " + minOf(PAGE, shown.size - limit) + " more groups", { limit += PAGE }, small = true) }
                    }
                }
            }
        }
        if (chosen.isNotEmpty()) ActionBar(human(chosen.sumOf { it.photo.size }) + " selected", plural(chosen.size, "photo") + " · best shots stay") {
            LinkButton("Clear", { state.simPicked.clear() }, color = t.muted)
            MainButton("Remove", { state.askRemove(chosen.mapNotNull { it.photo.rec?.similarRequest() }, fromSuggestions = false) })
        }
    }

    detail?.let { (g, m) ->
        val r = m.photo.rec ?: return@let
        val ask = LocalAsk.current
        val best = g.members[0]
        val on = r.id in state.simPicked
        Sheet({ detail = null }) {
            SheetTitle(r.name, SimilarPlain.LABEL + " · " + human(r.size))
            BigPreview(state, r.dir.folder, r.entry)
            Facts(listOf(
                "Where" to r.dir.path, "Dated" to dateText(r.mtime) + " · " + ago(r.ageDays),
                "Why" to (if (m === best) "The best shot of " + g.members.size + " look-alikes" else "Looks like " + best.photo.name + " (" + m.pct + "% different), which stays") + ". " + SimilarPlain.WHAT,
                "If removed" to SimilarPlain.AFTER,
            ))
            SheetActions {
                LinkButton("Close", { detail = null }, color = t.muted)
                SoftButton("Open", { openEntry(state, ask, r.dir.folder, r.entry) }, iconName = "open")
                if (r.dir.folder.writable) MainButton(if (on) "Take it off my list" else "Add to my list", { if (state.simPick(r.id, !on)) detail = null })
            }
        }
    }
}

@OptIn(ExperimentalLayoutApi::class)
@Composable
private fun GroupPanel(state: AppState, g: SimGroup, onLook: (SimMember) -> Unit) {
    val t = LocalTones.current
    val where = g.members.mapNotNull { it.photo.rec?.let { r -> ownerOf(r.dir.segs, r.name, "") } }.distinct().joinToString(", ")
    val others = g.members.drop(1).filter { it.photo.rec?.dir?.folder?.writable == true }
    Panel(pad = 12.dp) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            Column(Modifier.weight(1f)) {
                Text(g.members.size.toString() + " photos · " + g.alike + "% alike", fontWeight = FontWeight.SemiBold)
                Muted(spanText(g.span) + " · " + where, small = true)
            }
            Text(human(g.spare), fontWeight = FontWeight.Bold)
        }
        FlowRow(Modifier.padding(top = 10.dp), horizontalArrangement = Arrangement.spacedBy(8.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
            for ((i, m) in g.members.withIndex()) Tile(state, m, best = i == 0) { onLook(m) }
        }
        if (others.isNotEmpty()) LinkButton("Select the other " + (if (others.size == 1) "one" else others.size.toString()), { state.simPickOthers(g) }, Modifier.padding(top = 4.dp))
    }
}

@Composable
private fun Tile(state: AppState, m: SimMember, best: Boolean, onLook: () -> Unit) {
    val t = LocalTones.current
    val r = m.photo.rec ?: return
    val on = r.id in state.simPicked
    val writable = r.dir.folder.writable
    val shape = RoundedCornerShape(12.dp)
    Column(Modifier.width(104.dp).clip(shape).background(if (on) t.amberSoft else if (best) t.greenSoft else Color.Transparent)
        .border(2.dp, if (on) t.amber else Color.Transparent, shape).padding(4.dp)) {
        Box(Modifier.clip(RoundedCornerShape(10.dp)).clickable(role = Role.Button, onClickLabel = "Look at " + r.name, onClick = onLook)) { Thumb(r.dir.folder, r.entry, false, 96.dp) }
        Row(Modifier.fillMaxWidth().heightIn(min = 40.dp).toggleable(on, enabled = writable, role = Role.Checkbox) { state.simPick(r.id, it) }.semantics { contentDescription = "Remove " + r.name },
            verticalAlignment = Alignment.CenterVertically) {
            Checkbox(on, null, enabled = writable, modifier = Modifier.size(32.dp))
            Text(if (best) "Best shot" else m.pct.toString() + "% different", style = MaterialTheme.typography.labelMedium, color = if (best) t.green else t.ink, fontWeight = FontWeight.SemiBold, maxLines = 1)
        }
        Text(r.name, style = MaterialTheme.typography.bodySmall, maxLines = 1, overflow = TextOverflow.Ellipsis)
        Muted(human(r.size) + (if (writable) "" else " · look only"), small = true, maxLines = 1)
    }
}
