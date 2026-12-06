/* The Manage tab: what takes the space, and the tools to go through files by hand.
 * Everything here is built on the index the last check made (ScanResult.files / dirs).
 */
package co.immanuel.arkcleanup.ui

import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.produceState
import androidx.compose.runtime.remember
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import co.immanuel.arkcleanup.core.FileKind
import co.immanuel.arkcleanup.core.ScanResult
import co.immanuel.arkcleanup.core.fileKind
import co.immanuel.arkcleanup.core.human
import co.immanuel.arkcleanup.core.offerHollow
import co.immanuel.arkcleanup.core.percent
import co.immanuel.arkcleanup.core.plural
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext

class KindShare(val kind: FileKind, val bytes: Long, val files: Int)

private fun breakdown(res: ScanResult): List<KindShare> {
    val bytes = LongArray(FileKind.entries.size)
    val count = IntArray(FileKind.entries.size)
    for (r in res.files) {
        if (r.gone) continue
        val k = fileKind(r.name).ordinal
        bytes[k] += r.size; count[k]++
    }
    // Folders taken whole (caches, previews) are not in the file list; they count as "other".
    val listed = bytes.sum()
    val all = res.dirs.filter { it.parent == null }.sumOf { it.bytes }
    if (all > listed) bytes[FileKind.OTHER.ordinal] += all - listed
    return FileKind.entries.map { KindShare(it, bytes[it.ordinal], count[it.ordinal]) }
}

@Composable
fun ManageScreen(state: AppState) {
    val t = LocalTones.current
    val res = state.result
    val rev = state.rev
    val binRev = state.binRev
    val shares by produceState(state.keptShares(res), res, rev) {
        value = if (res == null) null else state.keptShares(res) ?: withContext(Dispatchers.Default) { breakdown(res) }.also { state.keepShares(res, rev, it) }
    }
    val binBytes = remember(binRev) { state.bin.totalBytes() }
    val binCount = remember(binRev) { state.bin.entries().size }
    val movedRev = state.movedRev
    val movedNow = remember(movedRev) { state.runner.mover.moved.all().filter { it.broughtBack == null } }
    val movedCount = movedNow.size
    val movedBytes = movedNow.sumOf { it.size }
    val dupGroups = remember(res, rev) { res?.groups?.values?.map { g -> g.filter { !it.rec.gone } }?.filter { it.size > 1 } ?: emptyList() }
    val hollow = remember(res, rev) { res?.hollow?.count { !it.gone && offerHollow(it) } ?: 0 }
    val needsCheck = "Check the phone first"

    Column(Modifier.fillMaxSize()) {
        BrandBar(state)
        LazyColumn(Modifier.fillMaxSize(), contentPadding = PaddingValues(start = 16.dp, end = 16.dp, bottom = 24.dp), verticalArrangement = Arrangement.spacedBy(14.dp)) {
            item("space") { SpaceCard(state, shares) }
            if (state.stale) item("stale") { Note("Files were changed since the last check, so these lists may be out of date.", "warn") { LinkButton("Check again", { state.tab(Screen.Clean); state.startScan() }) } }
            item("browse") {
                Panel(pad = 6.dp) {
                    val ready = state.places.filter { it.ready }
                    if (ready.isEmpty()) ToolRow("folder", "Browse files", if (state.storage.canAskAllFiles) "Allow storage access or add a folder on the Clean tab first" else "Add a folder on the Clean tab first", enabled = false) {}
                    for (p in ready) ToolRow(if (p.kind == PlaceKind.VOLUME && p.volume?.primary == false) "sd" else "folder", "Browse " + p.name,
                        "Open, share, move, copy, rename and remove, folder by folder") { state.go(Screen.Browse(p.id)) }
                }
            }
            item("tools") {
                Panel(pad = 6.dp) {
                    ToolRow("chart", "Large files", if (res == null) needsCheck else "Everything of 100 MB or more, largest first", res != null) { state.go(Screen.Find("large")) }
                    ToolRow("clock", "Old files", if (res == null) needsCheck else "Not changed for a year or more", res != null) { state.go(Screen.Find("old")) }
                    ToolRow("download", "Downloads", if (res == null) needsCheck else "Everything in Download, with filters", res != null) { state.go(Screen.Find("downloads")) }
                    ToolRow("search", "Find files", if (res == null) needsCheck else "By name, kind, size and age", res != null) { state.go(Screen.Find("all")) }
                    ToolRow("layers", "Duplicate copies", if (res == null) needsCheck else if (dupGroups.isEmpty()) "None found"
                        else plural(dupGroups.size, "group") + " · " + human(dupGroups.sumOf { g -> g[0].size * (g.size - 1) }) + " could be freed", res != null) { state.go(Screen.Duplicates) }
                    ToolRow("image", "Similar photos", if (res == null) needsCheck else when (state.simRun.status) {
                        "done" -> if (state.simGroups.isEmpty()) "No look-alikes at " + state.prefs.similarPct + "%" else plural(state.simGroups.size, "group") + " · " + human(state.simGroups.sumOf { it.spare }) + " could be freed"
                        "running" -> "Looking… " + state.simRun.done + " of " + state.simRun.total
                        else -> "Retakes and bursts of one scene, as alike as you choose"
                    }, res != null) { state.go(Screen.Similar) }
                    ToolRow("folder", "Empty folders", if (res == null) needsCheck else if (hollow == 0) "None found" else plural(hollow, "folder") + " with nothing inside", res != null) { state.go(Screen.Hollow) }
                }
            }
            item("more") {
                Panel(pad = 6.dp) {
                    ToolRow("trash", "Bin", if (binCount == 0) "Empty" else plural(binCount, "item") + " · " + human(binBytes) + " waiting", true) { state.go(Screen.BinView) }
                    val mv = state.moveState
                    if (mv != null && !mv.finished) ToolRow("moveto", "Moving to " + mv.drive.label, listOfNotNull(mv.moved.toString() + " of " + mv.count + " moved", mv.eta).joinToString(" · "), true) { state.openMove() }
                    ToolRow("disk", "Moved to a drive", if (movedCount == 0) "Files you move to a drive, with Bring back" else plural(movedCount, "file") + " · " + human(movedBytes) + " on your drives", true) { state.go(Screen.Moved) }
                    ToolRow("apps", "Apps", "By size and by when you last opened them", true) { state.go(Screen.Apps) }
                }
            }
            if (res != null) {
                val top = res.dirs.filter { it.segs.size == 2 && !it.gone && it.bytes > 0 }.sortedByDescending { it.bytes }.take(8)
                if (top.isNotEmpty()) item("folders") {
                    Panel {
                        Text("Biggest folders", style = MaterialTheme.typography.titleMedium, modifier = Modifier.semantics { heading() })
                        val max = top.first().bytes.toFloat()
                        for (d in top) {
                            Column(Modifier.fillMaxWidth().clip(RoundedCornerShape(10.dp)).clickable(role = Role.Button) { state.go(Screen.Browse(d.root.id, d.segs.drop(1))) }.padding(vertical = 8.dp)) {
                                Row(verticalAlignment = Alignment.CenterVertically) {
                                    Text(d.name, fontWeight = FontWeight.SemiBold, maxLines = 1, overflow = TextOverflow.Ellipsis, modifier = Modifier.weight(1f))
                                    Text(human(d.bytes), fontWeight = FontWeight.Bold)
                                }
                                Muted(plural(d.files, "file") + (if (state.places.size > 1) " · " + d.root.name else ""), small = true)
                                ProgressLine(d.bytes / max, Modifier.padding(top = 4.dp), t.accent)
                            }
                        }
                    }
                }
            }
        }
    }
}

@Composable
private fun SpaceCard(state: AppState, shares: List<KindShare>?) {
    val t = LocalTones.current
    val space = state.space
    val scan = state.scan
    Panel {
        Text("What takes the space", style = MaterialTheme.typography.titleMedium, modifier = Modifier.semantics { heading() })
        if (space.total > 0) {
            val full = percent(space.used, space.total)
            val meter = when { full >= 92 -> t.red; full >= 80 -> t.amber; else -> t.accent }
            Row(Modifier.padding(top = 8.dp), verticalAlignment = Alignment.Bottom) {
                Text(human(space.free) + " free", style = BigNumber, modifier = Modifier.weight(1f))
                Muted("$full% full")
            }
            Muted(human(space.used) + " used of " + human(space.total) + " on this phone", small = true)
            ProgressLine(full / 100f, Modifier.padding(top = 8.dp), meter)
        }
        if (shares == null) {
            // A check exists but its split is still being worked out: say so, rather than asking for a check that has been done.
            val working = state.result != null
            Muted(if (working) "Working out how the space splits…" else if (scan.status == "running") "Checking… the split by kind of file appears when the check is done."
                else "Check the phone to see how the space splits between photos, videos, documents and the rest.", Modifier.padding(top = 12.dp))
            if (!working && scan.status != "running") Box(Modifier.padding(top = 10.dp)) {
                if (state.readyPlaces.isNotEmpty()) MainButton("Check the phone", { state.tab(Screen.Clean); state.startScan() })
                else SoftButton("Go to the Clean tab to give access", { state.tab(Screen.Clean) })
            }
            return@Panel
        }
        val total = shares.sumOf { it.bytes }
        Muted("In the " + human(total) + " ARK Cleanup checked" + (if (scan.sampleOnly) " (the sample files)" else "") + ":", Modifier.padding(top = 14.dp, bottom = 6.dp))
        SegBar(shares.map { t.kind(it.kind) to it.bytes })
        Column(Modifier.padding(top = 8.dp)) {
            for (s in shares) {
                if (s.bytes <= 0) continue
                Row(Modifier.fillMaxWidth().clip(RoundedCornerShape(10.dp)).clickable(role = Role.Button) { state.go(Screen.Find("kind:" + s.kind.name)) }.heightIn(min = 48.dp).padding(horizontal = 4.dp),
                    verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                    Box(Modifier.size(12.dp).clip(CircleShape).background(t.kind(s.kind)))
                    Column(Modifier.weight(1f)) {
                        Text(s.kind.label, fontWeight = FontWeight.SemiBold)
                        if (s.files > 0) Muted(plural(s.files, "file"), small = true)
                    }
                    Text(human(s.bytes), fontWeight = FontWeight.SemiBold)
                    Muted(percent(s.bytes, total).toString() + "%", Modifier.padding(start = 2.dp))
                    Ic("right", 18.dp, t.muted)
                }
            }
        }
    }
}

@Composable
fun ToolRow(ic: String, title: String, sub: String, enabled: Boolean = true, onClick: () -> Unit) {
    val t = LocalTones.current
    Row(Modifier.fillMaxWidth().clip(RoundedCornerShape(12.dp)).clickable(enabled = enabled, role = Role.Button, onClick = onClick).heightIn(min = 60.dp).padding(horizontal = 10.dp, vertical = 8.dp),
        verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(12.dp)) {
        Box(Modifier.size(40.dp).clip(CircleShape).background(if (enabled) t.accentSoft else t.soft), contentAlignment = Alignment.Center) { Ic(ic, 22.dp, if (enabled) t.accent else t.muted) }
        Column(Modifier.weight(1f)) {
            Text(title, fontWeight = FontWeight.SemiBold, color = if (enabled) t.ink else t.muted)
            Muted(sub, small = true)
        }
        if (enabled) Ic("right", 18.dp, t.muted)
    }
}
