/* The Manage tools that work on the index of the last check: find files by kind, size and age;
 * duplicate copies group by group (also reached from the Clean tab); empty folders; and the bin.
 */
package co.immanuel.arkcleanup.ui

import androidx.compose.foundation.clickable
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Checkbox
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.FilterChip
import androidx.compose.material3.FilterChipDefaults
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.RadioButton
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableLongStateOf
import androidx.compose.runtime.mutableStateMapOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.mutableStateSetOf
import androidx.compose.runtime.produceState
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import co.immanuel.arkcleanup.core.BinEntry
import co.immanuel.arkcleanup.core.DAY_MS
import co.immanuel.arkcleanup.core.FileKind
import co.immanuel.arkcleanup.core.FileRec
import co.immanuel.arkcleanup.core.GB
import co.immanuel.arkcleanup.core.MB
import co.immanuel.arkcleanup.core.Member
import co.immanuel.arkcleanup.core.ago
import co.immanuel.arkcleanup.core.dateText
import co.immanuel.arkcleanup.core.fileKind
import co.immanuel.arkcleanup.core.hollowRequest
import co.immanuel.arkcleanup.core.human
import co.immanuel.arkcleanup.core.lc
import co.immanuel.arkcleanup.core.mediaKind
import co.immanuel.arkcleanup.core.offerHollow
import co.immanuel.arkcleanup.core.plural
import co.immanuel.arkcleanup.core.request
import co.immanuel.arkcleanup.core.whenText
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext

// ------------------------------------------------------------------ find files

private const val SHOWN = 2000   // rows listed; the totals always cover every match

private class Found(val list: List<FileRec>, val count: Int, val bytes: Long)

private val SIZES = listOf(0L to "Any size", 10 * MB to "10 MB +", 100 * MB to "100 MB +", GB to "1 GB +")
private val AGES = listOf(0 to "Any age", 30 to "Over a month", 180 to "Over 6 months", 365 to "Over a year", 730 to "Over 2 years")
private val WHERES = listOf("any" to "Everywhere", "downloads" to "Downloads", "camera" to "Camera", "chats" to "Chat apps")
private val SORTS = listOf("size" to "Largest first", "old" to "Oldest first", "new" to "Newest first", "name" to "By name")

private fun inPlace(r: FileRec, where: String): Boolean {
    if (where == "any") return true
    val low = r.dir.segs.map(::lc)
    return when (where) {
        "downloads" -> low.any { it == "download" || it == "downloads" }
        "camera" -> "dcim" in low
        else -> low.any { it.startsWith("whatsapp") || it == "com.whatsapp" || it == "com.whatsapp.w4b" || it == "telegram" || it.startsWith("org.telegram.") || it == "signal" || it == "org.thoughtcrime.securesms" }
    }
}

@Composable
internal fun <T> ChipMenu(label: String, options: List<Pair<T, String>>, onPick: (T) -> Unit, active: Boolean) {
    val t = LocalTones.current
    var open by remember { mutableStateOf(false) }
    Box {
        FilterChip(selected = active, onClick = { open = true }, label = { Text(label, maxLines = 1) }, trailingIcon = { Ic("down", 16.dp) },
            colors = FilterChipDefaults.filterChipColors(selectedContainerColor = t.accentSoft, selectedLabelColor = t.ink, selectedTrailingIconColor = t.ink))
        DropdownMenu(open, { open = false }, containerColor = t.card) {
            for ((value, text) in options) DropdownMenuItem(text = { Text(text) }, onClick = { open = false; onPick(value) })
        }
    }
}

@Composable
fun FindScreen(state: AppState, preset: String) {
    val t = LocalTones.current
    val ask = LocalAsk.current
    val res = state.result
    var kind by rememberSaveable { mutableStateOf(if (preset.startsWith("kind:")) preset.substring(5) else "any") }
    var minSize by rememberSaveable { mutableLongStateOf(if (preset == "large") 100 * MB else 0L) }
    var minAge by rememberSaveable { mutableIntStateOf(if (preset == "old") 365 else 0) }
    var where by rememberSaveable { mutableStateOf(if (preset == "downloads") "downloads" else "any") }
    var sort by rememberSaveable { mutableStateOf(if (preset == "old") "old" else "size") }
    var query by rememberSaveable { mutableStateOf("") }
    val picked = remember { mutableStateSetOf<String>() }
    var detail by remember { mutableStateOf<FileRec?>(null) }
    val rev = state.rev
    val title = when (preset) { "large" -> "Large files"; "old" -> "Old files"; "downloads" -> "Downloads"; "all" -> "Find files"; else -> FileKind.entries.firstOrNull { it.name == kind }?.label ?: "Find files" }

    val found by produceState<Found?>(null, res, rev, kind, minSize, minAge, where, sort, query) {
        value = if (res == null) null else withContext(Dispatchers.Default) {
            val q = query.trim().lowercase()
            val k = FileKind.entries.firstOrNull { it.name == kind }
            val all = res.files.filter { r ->
                !r.gone && !r.alias && r.size >= minSize && r.ageDays >= minAge && (k == null || fileKind(r.name) == k) && inPlace(r, where) &&
                    (q.isEmpty() || r.name.lowercase().contains(q) || r.dir.path.lowercase().contains(q))
            }
            val sorted = when (sort) {
                "old" -> all.sortedBy { it.mtime }
                "new" -> all.sortedByDescending { it.mtime }
                "name" -> all.sortedBy { it.name.lowercase() }
                else -> all.sortedByDescending { it.size }
            }
            Found(sorted.take(SHOWN), all.size, all.sumOf { it.size })
        }
    }
    val chosen = found?.list?.filter { it.id in picked } ?: emptyList()

    Column(Modifier.fillMaxSize()) {
        TitleBar(state, title, found?.let { plural(it.count, "file") + " · " + human(it.bytes) })
        if (res == null) {
            EmptyNote("These lists are made from a check of the phone.")
            Box(Modifier.fillMaxWidth(), contentAlignment = Alignment.Center) { MainButton("Go to the Clean tab", { state.tab(Screen.Clean) }) }
            return@Column
        }
        Column(Modifier.padding(horizontal = 16.dp), verticalArrangement = Arrangement.spacedBy(4.dp)) {
            OutlinedTextField(query, { query = it }, Modifier.fillMaxWidth(), singleLine = true, shape = ButtonShape, placeholder = { Text("Search by name or folder…") },
                leadingIcon = { Ic("search", 20.dp, t.muted) }, keyboardOptions = KeyboardOptions(imeAction = ImeAction.Search))
            Row(Modifier.horizontalScroll(rememberScrollState()), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                ChipMenu(FileKind.entries.firstOrNull { it.name == kind }?.label ?: "Any kind", listOf("any" to "Any kind") + FileKind.entries.map { it.name to it.label }, { kind = it }, kind != "any")
                ChipMenu(SIZES.first { it.first == minSize }.second, SIZES, { minSize = it }, minSize > 0)
                ChipMenu(AGES.first { it.first == minAge }.second, AGES, { minAge = it }, minAge > 0)
                ChipMenu(WHERES.first { it.first == where }.second, WHERES, { where = it }, where != "any")
                ChipMenu(SORTS.first { it.first == sort }.second, SORTS, { sort = it }, false)
            }
        }
        val f = found
        if (f == null) { EmptyNote("Looking…"); return@Column }
        if (f.list.isEmpty()) { EmptyNote("Nothing matches. Loosen a filter above."); return@Column }
        LazyColumn(Modifier.weight(1f).fillMaxWidth(), contentPadding = PaddingValues(start = 16.dp, end = 16.dp, top = 8.dp, bottom = 16.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
            item("bar") {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    LinkButton("Select all", { for (r in f.list) if (!r.isProtected && !r.leave && r.dir.folder.writable) picked.add(r.id) })
                    LinkButton("Select none", { picked.clear() }, color = t.muted)
                }
            }
            items(f.list, key = { it.id }) { r ->
                val on = r.id in picked
                Panel(pad = 8.dp) {
                    Row(Modifier.clip(RoundedCornerShape(10.dp)).clickable(role = Role.Checkbox) { if (on) picked.remove(r.id) else picked.add(r.id) },
                        verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                        Checkbox(on, null, modifier = Modifier.padding(horizontal = 8.dp).semantics { contentDescription = "Select " + r.name })
                        Thumb(r.dir.folder, r.entry, false)
                        // The size sits under the name, not beside it: long camera file names need the width.
                        Column(Modifier.weight(1f)) {
                            Text(r.name, fontWeight = FontWeight.SemiBold, maxLines = 2, overflow = TextOverflow.Ellipsis)
                            Row(horizontalArrangement = Arrangement.spacedBy(6.dp), verticalAlignment = Alignment.CenterVertically) {
                                Text(human(r.size), fontWeight = FontWeight.Bold, style = MaterialTheme.typography.bodyMedium)
                                Muted("· " + ago(r.ageDays), small = true, maxLines = 1)
                            }
                            Muted(r.dir.path, small = true, maxLines = 1)
                            if (r.isProtected) Pill("an app needs this", t.amberSoft, t.amber)
                            else if (r.leave) Pill("may still be in use", t.amberSoft, t.amber)
                            else if (!r.dir.folder.writable) Pill("look only", t.amberSoft, t.amber)
                        }
                        IconBtn("info", "About " + r.name, { detail = r }, t.muted)
                    }
                }
            }
            if (f.count > f.list.size) item("cap") { Muted("Showing the first " + plural(f.list.size, "file") + " of " + plural(f.count, "file") + ". Narrow the filters to see the rest.", Modifier.padding(8.dp)) }
        }
        if (chosen.isNotEmpty()) ActionBar(human(chosen.sumOf { it.size }) + " selected", plural(chosen.size, "file")) {
            IconBtn("share", "Share", { shareEntries(state, ask, chosen.map { it.dir.folder to it.entry }) })
            if (chosen.all { it.dir.folder.writable }) SoftButton("Move to a drive", { state.askMove(chosen.map { it.request() }); picked.clear() }, small = true, iconName = "disk")
            MainButton("Remove", {
                val risky = chosen.count { it.isProtected || it.leave }
                state.askRemove(chosen.map { it.request() }, fromSuggestions = false,
                    warning = if (risky > 0) plural(risky, "file") + " of these " + (if (risky == 1) "is one" else "are ones") + " ARK Cleanup never suggests removing: an app's live backup, a marker file, or a download that may still be running." else "")
                picked.clear()
            })
        }
    }
    detail?.let { r ->
        Sheet({ detail = null }) {
            SheetTitle(r.name, fileKind(r.name).label + " · " + human(r.size))
            BigPreview(state, r.dir.folder, r.entry)
            Facts(listOf("Where" to r.dir.path, "Dated" to dateText(r.mtime) + " · " + ago(r.ageDays), "Size" to human(r.size) + " (" + plural(r.size, "byte") + ")"))
            if (r.isProtected) Note("An app needs this file: WhatsApp restores from its newest backup, and a .nomedia file keeps a folder out of the gallery. ARK Cleanup never suggests removing it.", "warn")
            SheetActions {
                LinkButton("Close", { detail = null }, color = t.muted)
                SoftButton("Show in folder", { detail = null; state.go(Screen.Browse(r.dir.root.id, r.dir.segs.drop(1))) })
                MainButton("Open", { openEntry(state, ask, r.dir.folder, r.entry) })
            }
        }
    }
}

/** A bar across the bottom of a list: what is selected, and what can be done with it. */
@Composable
fun ActionBar(title: String, sub: String, actions: @Composable () -> Unit) {
    val t = LocalTones.current
    Surface(color = t.card, shadowElevation = 12.dp, modifier = Modifier.fillMaxWidth()) {
        Row(Modifier.padding(horizontal = 16.dp, vertical = 10.dp), verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            Column(Modifier.weight(1f)) {
                Text(title, fontWeight = FontWeight.Bold, maxLines = 1, overflow = TextOverflow.Ellipsis)
                Muted(sub, small = true, maxLines = 1)
            }
            actions()
        }
    }
}

// ------------------------------------------------------------------ duplicate copies

private val DUP_KINDS = listOf("all" to "All", "image" to "Pictures", "video" to "Videos", "other" to "Other files")

@Composable
fun DuplicatesScreen(state: AppState) {
    val t = LocalTones.current
    val res = state.result
    val rev = state.rev
    var kind by rememberSaveable { mutableStateOf("all") }
    var query by rememberSaveable { mutableStateOf("") }
    val every = remember(res, rev) {
        (res?.groups?.entries?.map { it.key to it.value.filter { m -> !m.rec.gone } }?.filter { it.second.size > 1 } ?: emptyList()).sortedByDescending { it.second[0].size * (it.second.size - 1) }
    }
    val groups = remember(every, kind, query) {
        val q = query.trim().lowercase()
        every.filter { (_, m) ->
            val media = mediaKind(m[0].name)
            (kind == "all" || (kind == "other" && media != "image" && media != "video") || media == kind) && (q.isEmpty() || m.any { it.path.lowercase().contains(q) })
        }
    }
    val keep = remember { mutableStateMapOf<String, String>() }   // group -> the copy that stays
    fun keeper(key: String, members: List<Member>): String = keep[key]?.takeIf { id -> members.any { it.id == id } } ?: members[0].id
    fun others(key: String, members: List<Member>): List<Member> { val k = keeper(key, members); return members.filter { it.id != k && !it.rec.isProtected && it.folder.writable } }
    val spare = groups.sumOf { (k, m) -> others(k, m).sumOf { it.size } }

    Column(Modifier.fillMaxSize()) {
        TitleBar(state, "Duplicate copies", if (groups.isEmpty()) null else plural(groups.size, "group") + " · " + human(spare) + " could be freed")
        if (res == null) { EmptyNote("Duplicates are found during a check of the phone. Start one on the Clean tab."); return@Column }
        if (every.isEmpty()) { EmptyNote("No two files here are byte for byte the same."); return@Column }
        LazyColumn(Modifier.weight(1f).fillMaxWidth(), contentPadding = PaddingValues(start = 16.dp, end = 16.dp, bottom = 16.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
            item("intro") { Muted("Each group is one file saved more than once: every byte matches. Choose the copy that stays; ARK Cleanup suggests the one in your own folders.") }
            item("filters") {
                Column(verticalArrangement = Arrangement.spacedBy(6.dp)) {
                    OutlinedTextField(query, { query = it }, Modifier.fillMaxWidth(), singleLine = true, shape = ButtonShape, placeholder = { Text("Search file names or folders…") },
                        leadingIcon = { Ic("search", 20.dp, t.muted) }, keyboardOptions = KeyboardOptions(imeAction = ImeAction.Search))
                    Row(Modifier.horizontalScroll(rememberScrollState()), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                        for ((k, label) in DUP_KINDS) FilterChip(selected = kind == k, onClick = { kind = k }, label = { Text(label) },
                            colors = FilterChipDefaults.filterChipColors(selectedContainerColor = t.accentSoft, selectedLabelColor = t.ink))
                    }
                }
            }
            if (groups.isEmpty()) item("none") { EmptyNote("Nothing matches.") }
            items(groups, key = { it.first }) { (key, members) ->
                val kept = keeper(key, members)
                Panel(pad = 12.dp) {
                    Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                        Thumb(members[0].folder, members[0].entry, false)
                        Column(Modifier.weight(1f)) {
                            Text(members[0].name, fontWeight = FontWeight.SemiBold, maxLines = 1, overflow = TextOverflow.Ellipsis)
                            Muted(members.size.toString() + " copies · " + human(members[0].size) + " each", small = true)
                        }
                    }
                    for (m in members) {
                        val stays = m.id == kept
                        Row(Modifier.fillMaxWidth().clip(RoundedCornerShape(10.dp)).clickable(role = Role.RadioButton) { keep[key] = m.id }.heightIn(min = 48.dp),
                            verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(4.dp)) {
                            RadioButton(stays, null, modifier = Modifier.padding(horizontal = 10.dp).semantics { contentDescription = "Keep the copy in " + m.path })
                            Column(Modifier.weight(1f)) {
                                Text(m.path.substringBeforeLast('/'), style = MaterialTheme.typography.bodyMedium, maxLines = 2, overflow = TextOverflow.Ellipsis)
                                Muted(m.name + " · " + dateText(m.mtime), small = true, maxLines = 1)
                            }
                            if (stays) Pill("stays", t.greenSoft, t.green) else if (m.rec.isProtected || !m.folder.writable) Pill("always kept") else Pill("goes", t.amberSoft, t.amber)
                        }
                    }
                    val go = others(key, members)
                    if (go.isNotEmpty()) SoftButton("Remove the other " + (if (go.size == 1) "copy" else "${go.size} copies") + " · " + human(go.sumOf { it.size }),
                        { state.askRemove(go.map { it.request() }, fromSuggestions = false) }, Modifier.padding(top = 6.dp), small = true)
                }
            }
        }
        if (spare > 0) ActionBar(human(spare) + " extra", if (groups.size < every.size) plural(groups.size, "group") + " shown · one copy of each stays" else "One copy of each stays") {
            MainButton("Remove all extras", { state.askRemove(groups.flatMap { (k, m) -> others(k, m) }.map { it.request() }, fromSuggestions = false) })
        }
    }
}

// ------------------------------------------------------------------ empty folders

@Composable
fun HollowScreen(state: AppState) {
    val res = state.result
    val rev = state.rev
    val list = remember(res, rev) { res?.hollow?.filter { !it.gone && offerHollow(it) }?.sortedBy { it.path } ?: emptyList() }
    val picked = remember { mutableStateSetOf<String>() }
    val chosen = list.filter { it.id in picked }
    Column(Modifier.fillMaxSize()) {
        TitleBar(state, "Empty folders", if (list.isEmpty()) null else plural(list.size, "folder"))
        if (res == null) { EmptyNote("Empty folders are found during a check of the phone. Start one on the Clean tab."); return@Column }
        if (list.isEmpty()) { EmptyNote("No empty folders."); return@Column }
        LazyColumn(Modifier.weight(1f).fillMaxWidth(), contentPadding = PaddingValues(start = 16.dp, end = 16.dp, bottom = 16.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
            item("intro") {
                Column {
                    Muted("Folders with nothing in them at any depth. They take almost no space; removing them only tidies up. Android's own folders (DCIM, Download…) and apps' folders are left out.")
                    Row { LinkButton("Select all", { for (d in list) picked.add(d.id) }); LinkButton("Select none", { picked.clear() }, color = LocalTones.current.muted) }
                }
            }
            items(list, key = { it.id }) { d ->
                val on = d.id in picked
                Panel(pad = 4.dp) {
                    Row(Modifier.clip(RoundedCornerShape(10.dp)).clickable(role = Role.Checkbox) { if (on) picked.remove(d.id) else picked.add(d.id) }.heightIn(min = 52.dp),
                        verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                        Checkbox(on, null, modifier = Modifier.padding(horizontal = 10.dp))
                        Column(Modifier.weight(1f)) {
                            Text(d.name, fontWeight = FontWeight.SemiBold, maxLines = 1, overflow = TextOverflow.Ellipsis)
                            Muted(d.path.substringBeforeLast('/'), small = true, maxLines = 1)
                        }
                    }
                }
            }
        }
        if (chosen.isNotEmpty()) ActionBar(plural(chosen.size, "folder") + " selected", "Each is checked again before it goes") {
            MainButton("Remove", { state.askRemove(chosen.map { it.hollowRequest() }, fromSuggestions = false); picked.clear() })
        }
    }
}

// ------------------------------------------------------------------ the bin

@Composable
fun BinScreen(state: AppState) {
    val t = LocalTones.current
    val binRev = state.binRev
    val entries = remember(binRev) { state.bin.entries() }
    val days = state.prefs.binDays
    var confirm by remember { mutableStateOf<BinEntry?>(null) }
    var confirmAll by remember { mutableStateOf(false) }
    val working = state.binBusy
    val now = System.currentTimeMillis()
    fun restore(e: BinEntry) = state.binRestore(e)
    fun purge(list: List<BinEntry>) = state.binPurge(list)

    Column(Modifier.fillMaxSize()) {
        TitleBar(state, "Bin", if (entries.isEmpty()) null else plural(entries.size, "item") + " · " + human(entries.sumOf { it.size }))
        if (entries.isEmpty()) {
            EmptyNote("The bin is empty.\n\nThings you remove wait here for $days days, so a mistake can be put back. Plain scraps skip the bin.")
            return@Column
        }
        LazyColumn(Modifier.weight(1f).fillMaxWidth(), contentPadding = PaddingValues(start = 16.dp, end = 16.dp, bottom = 16.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
            item("intro") { Muted("Kept for $days days, then deleted for good. Things in the bin still take space until then.") }
            items(entries, key = { it.id }) { e ->
                val left = ((e.binnedAt + days * DAY_MS - now) / DAY_MS).toInt().coerceAtLeast(0)
                Panel(pad = 12.dp) {
                    Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                        Ic(iconFor(e.name, e.isDir), 26.dp, t.muted)
                        Column(Modifier.weight(1f)) {
                            Text(e.name + (if (e.isDir) "/" else ""), fontWeight = FontWeight.SemiBold, maxLines = 2, overflow = TextOverflow.Ellipsis)
                            Muted("From " + e.shown.substringBeforeLast('/', e.shown), small = true, maxLines = 2)
                            Muted("Removed " + whenText(e.binnedAt, now) + " · " + (if (left == 0) "goes for good today" else "goes for good in " + plural(left, "day")), small = true)
                        }
                        Text(human(e.size), fontWeight = FontWeight.Bold)
                    }
                    Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.End) {
                        LinkButton("Delete for good", { confirm = e }, enabled = !working, color = t.red)
                        LinkButton("Put back", { restore(e) }, enabled = !working)
                    }
                }
            }
        }
        ActionBar(human(entries.sumOf { it.size }) + " in the bin", "Emptying it frees that space now") {
            MainButton("Empty the bin", { confirmAll = true }, enabled = !working, danger = true)
        }
    }
    if (confirmAll) AlertDialog(onDismissRequest = { confirmAll = false }, containerColor = t.card,
        title = { Text("Empty the bin?") }, text = { Text(plural(entries.size, "item") + " will be deleted for good. This cannot be undone.") },
        confirmButton = { MainButton("Empty the bin", { confirmAll = false; purge(entries) }, danger = true) }, dismissButton = { LinkButton("Not now", { confirmAll = false }, color = t.muted) })
    confirm?.let { e ->
        AlertDialog(onDismissRequest = { confirm = null }, containerColor = t.card,
            title = { Text("Delete for good?") }, text = { Text("“" + e.name + "” (" + human(e.size) + ") cannot be put back afterwards.") },
            confirmButton = { MainButton("Delete", { confirm = null; purge(listOf(e)) }, danger = true) }, dismissButton = { LinkButton("Not now", { confirm = null }, color = t.muted) })
    }
}
