/* The file browser: go through any place folder by folder and open, share, rename, move, copy or
 * remove what is there. Removal goes through the same sheet (and the same bin) as everything else.
 *
 * Moving, copying, renaming and new folders need real files, so they are offered where ARK Cleanup has
 * storage access; a folder reached only through Android's picker can be browsed, opened, shared
 * and removed from.
 */
package co.immanuel.arkcleanup.ui

import androidx.activity.compose.BackHandler
import androidx.compose.foundation.ExperimentalFoundationApi
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.combinedClickable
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
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Checkbox
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateListOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.mutableStateSetOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import co.immanuel.arkcleanup.core.Entry
import co.immanuel.arkcleanup.core.FileFolder
import co.immanuel.arkcleanup.core.Folder
import co.immanuel.arkcleanup.core.Request
import co.immanuel.arkcleanup.core.ageDays
import co.immanuel.arkcleanup.core.ago
import co.immanuel.arkcleanup.core.dateText
import co.immanuel.arkcleanup.core.extOf
import co.immanuel.arkcleanup.core.fileKind
import co.immanuel.arkcleanup.core.human
import co.immanuel.arkcleanup.core.isProtected
import co.immanuel.arkcleanup.core.isSealed
import co.immanuel.arkcleanup.core.plural
import co.immanuel.arkcleanup.core.validName
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import java.io.File

private class Crumb(val name: String, val folder: Folder)

private val SORT_NAMES = listOf("name" to "Name", "size" to "Largest first", "new" to "Newest first", "old" to "Oldest first", "kind" to "Kind")

@OptIn(ExperimentalFoundationApi::class)
@Composable
fun BrowserScreen(state: AppState, screen: Screen.Browse) {
    val t = LocalTones.current
    val ask = LocalAsk.current
    val place = state.place(screen.placeId)
    if (place?.folder == null) {
        Column(Modifier.fillMaxSize()) { TitleBar(state, "Files"); EmptyNote("That place is not on the list any more, or ARK Cleanup is no longer allowed in.") }
        return
    }

    val crumbs = remember(screen) { mutableStateListOf(Crumb(place.name, place.folder)) }
    var entries by remember { mutableStateOf<List<Entry>?>(null) }
    var error by remember { mutableStateOf("") }
    var reload by remember { mutableIntStateOf(0) }
    val picked = remember { mutableStateSetOf<String>() }
    var menuFor by remember { mutableStateOf<Entry?>(null) }
    var sortOpen by remember { mutableStateOf(false) }
    var renaming by remember { mutableStateOf<Entry?>(null) }
    var newFolder by remember { mutableStateOf(false) }
    var details by remember { mutableStateOf<Entry?>(null) }
    val working = state.pasting
    val here = crumbs.last().folder
    val segs = crumbs.map { it.name }
    val shownPath = segs.joinToString("/")
    val realDir = (here as? FileFolder)?.dir
    val sort = state.prefs.browserSort
    val dots = state.prefs.showDotFiles
    val rev = state.rev

    // Walk down to the folder the screen was opened on ("Biggest folders", "Show in folder").
    LaunchedEffect(screen) {
        if (screen.path.isEmpty() || crumbs.size > 1) return@LaunchedEffect
        val walked = withContext(Dispatchers.IO) {
            val out = ArrayList<Crumb>()
            var f: Folder = place.folder
            for (name in screen.path) {
                val e = try { f.list().firstOrNull { it.isDir && it.name == name } } catch (x: Exception) { null } ?: break
                f = f.folder(e)
                out.add(Crumb(name, f))
            }
            out
        }
        crumbs.addAll(walked)
    }

    LaunchedEffect(here.location, reload, rev) {
        error = ""
        val got = withContext(Dispatchers.IO) { try { here.list() } catch (x: Exception) { error = x.message ?: "This folder could not be opened."; null } }
        entries = got
        picked.retainAll((got ?: emptyList()).mapTo(HashSet()) { it.name })
    }

    val shown = remember(entries, sort, dots) {
        val list = (entries ?: emptyList()).filter { dots || !it.name.startsWith(".") }
        val by: Comparator<Entry> = when (sort) {
            "size" -> compareByDescending<Entry> { if (it.isDir) (state.dir(place.id + ":" + shownPath + "/" + it.name)?.bytes ?: 0L) else it.size }
            "new" -> compareByDescending { it.mtime }
            "old" -> compareBy { it.mtime }
            "kind" -> compareBy<Entry> { extOf(it.name) }.thenBy { it.name.lowercase() }
            else -> compareBy { it.name.lowercase() }
        }
        list.sortedWith(compareByDescending<Entry> { it.isDir }.then(by))
    }
    val chosen = shown.filter { it.name in picked }

    fun idOf(e: Entry) = place.id + ":" + shownPath + "/" + e.name
    fun requestOf(e: Entry): Request {
        val d = if (e.isDir) state.dir(idOf(e)) else null
        return Request(idOf(e), shownPath + "/" + e.name, e.name, e.isDir, if (e.isDir) d?.bytes ?: 0L else e.size, e.mtime, 0, "", if (e.isDir) d?.files ?: 0 else 1, here, e)
    }
    fun remove(list: List<Entry>) {
        val risky = list.count { !it.isDir && isProtected(segs, it.name) }
        state.askRemove(list.map(::requestOf), fromSuggestions = false,
            warning = if (risky > 0) plural(risky, "file") + " here " + (if (risky == 1) "is one an app needs" else "are ones an app needs") + ": WhatsApp's live backup, or a .nomedia marker that keeps a folder out of the gallery." else "")
        picked.clear()
    }
    fun carry(list: List<Entry>, move: Boolean) {
        val files = list.mapNotNull { here.file(it) }
        if (files.isEmpty()) { state.say("Moving and copying need storage access; this folder was added through Android's picker."); return }
        state.clip = Clip(files, move)
        picked.clear()
        state.say((if (move) "Ready to move " else "Ready to copy ") + plural(files.size, "item") + ". Go to the folder it should land in.")
    }
    BackHandler(enabled = picked.isNotEmpty() || crumbs.size > 1) { if (picked.isNotEmpty()) picked.clear() else crumbs.removeAt(crumbs.lastIndex) }

    Column(Modifier.fillMaxSize()) {
        TitleBar(state, crumbs.last().name, entries?.let { plural(shown.size, "item") + (if (shown.size < it.size) " · " + (it.size - shown.size) + " hidden" else "") }) {
            if (realDir != null && here.writable) IconBtn("newfolder", "New folder", { newFolder = true })
            Box {
                IconBtn("sort", "Sort and show", { sortOpen = true })
                DropdownMenu(sortOpen, { sortOpen = false }, containerColor = t.card) {
                    for ((key, label) in SORT_NAMES) DropdownMenuItem(text = { Text(label, fontWeight = if (key == sort) FontWeight.Bold else FontWeight.Normal) }, onClick = { state.prefs.browserSort = key; sortOpen = false },
                        leadingIcon = { if (key == sort) Ic("check", 18.dp, t.accent) })
                    HorizontalDivider(color = t.line)
                    DropdownMenuItem(text = { Text(if (dots) "Hide hidden files" else "Show hidden files") }, onClick = { state.prefs.showDotFiles = !dots; sortOpen = false }, leadingIcon = { Ic(if (dots) "eyeoff" else "eye", 18.dp) })
                    if (shown.isNotEmpty()) DropdownMenuItem(text = { Text("Select all") }, onClick = { for (e in shown) picked.add(e.name); sortOpen = false }, leadingIcon = { Ic("selectall", 18.dp) })
                }
            }
        }
        Row(Modifier.fillMaxWidth().horizontalScroll(rememberScrollState()).padding(horizontal = 12.dp), verticalAlignment = Alignment.CenterVertically) {
            for ((i, c) in crumbs.withIndex()) {
                if (i > 0) Ic("right", 14.dp, t.muted)
                Text(c.name, color = if (i == crumbs.lastIndex) t.ink else t.accent, fontWeight = FontWeight.SemiBold, maxLines = 1,
                    modifier = Modifier.clip(RoundedCornerShape(8.dp)).clickable(enabled = i < crumbs.lastIndex, role = Role.Button) { while (crumbs.size > i + 1) crumbs.removeAt(crumbs.lastIndex); picked.clear() }
                        .heightIn(min = 40.dp).padding(horizontal = 6.dp, vertical = 10.dp))
            }
        }
        val list = entries
        Box(Modifier.weight(1f).fillMaxWidth()) {
            when {
                error.isNotEmpty() -> EmptyNote(if (segs.size >= 2 && isSealed(segs.dropLast(1), segs.last())) "Android keeps this folder to itself: it holds other apps' private files, and no app is let in." else error)
                list == null -> EmptyNote("Opening…")
                shown.isEmpty() -> EmptyNote(if (list.isEmpty()) "This folder is empty." else "Only hidden files here. Use the sort button to show them.")
                else -> LazyColumn(Modifier.fillMaxSize(), contentPadding = PaddingValues(start = 12.dp, end = 12.dp, bottom = 16.dp)) {
                    items(shown, key = { it.name }) { e ->
                        val on = e.name in picked
                        val d = if (e.isDir) state.dir(idOf(e)) else null
                        Row(Modifier.fillMaxWidth().clip(RoundedCornerShape(12.dp)).background(if (on) t.accentSoft else androidx.compose.ui.graphics.Color.Transparent)
                            .combinedClickable(
                                onClick = {
                                    if (picked.isNotEmpty()) { if (on) picked.remove(e.name) else picked.add(e.name) }
                                    else if (e.isDir) { crumbs.add(Crumb(e.name, here.folder(e))); entries = null }
                                    else openEntry(state, ask, here, e)
                                },
                                onLongClick = { if (on) picked.remove(e.name) else picked.add(e.name) }, onLongClickLabel = "Select")
                            .heightIn(min = 60.dp).padding(start = 6.dp, top = 6.dp, bottom = 6.dp),
                            verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                            if (picked.isNotEmpty()) Checkbox(on, null, modifier = Modifier.padding(horizontal = 6.dp))
                            Thumb(here, e, e.isDir, 44.dp)
                            Column(Modifier.weight(1f)) {
                                Text(e.name, fontWeight = FontWeight.SemiBold, maxLines = 2, overflow = TextOverflow.Ellipsis)
                                Muted(if (e.isDir) (if (d != null) human(d.bytes) + " · " + plural(d.files, "file") else "Folder") + (if (e.mtime > 0) " · " + dateText(e.mtime) else "")
                                    else human(e.size) + (if (e.mtime > 0) " · " + dateText(e.mtime) else ""), small = true, maxLines = 1)
                            }
                            Box {
                                IconBtn("more", "More for " + e.name, { menuFor = e }, t.muted)
                                DropdownMenu(menuFor === e, { menuFor = null }, containerColor = t.card) {
                                    @Composable fun entry(label: String, ic: String, run: () -> Unit) = DropdownMenuItem(text = { Text(label) }, leadingIcon = { Ic(ic, 18.dp) }, onClick = { menuFor = null; run() })
                                    if (!e.isDir) entry("Open", "open") { openEntry(state, ask, here, e) }
                                    if (!e.isDir) entry("Share", "share") { shareEntries(state, ask, listOf(here to e)) }
                                    entry("Select", "selectall") { picked.add(e.name) }
                                    if (realDir != null && here.writable) {
                                        entry("Rename", "edit") { renaming = e }
                                        entry("Move to…", "moveto") { carry(listOf(e), true) }
                                    }
                                    if (realDir != null) entry("Copy to…", "copy") { carry(listOf(e), false) }
                                    entry("Details", "info") { details = e }
                                    if (e.isDir) entry("Never look in here", "eyeoff") { state.exclude(here.folder(e), shownPath + "/" + e.name) }
                                    if (here.writable) entry("Remove", "trash") { remove(listOf(e)) }
                                }
                            }
                        }
                    }
                }
            }
        }
        val clip = state.clip
        when {
            working.isNotEmpty() -> ActionBar(working, "Keep ARK Cleanup open") {}
            chosen.isNotEmpty() -> ActionBar(plural(chosen.size, "item") + " selected", human(chosen.sumOf { e -> if (e.isDir) state.dir(idOf(e))?.bytes ?: 0L else e.size })) {
                IconBtn("share", "Share", { shareEntries(state, ask, chosen.map { here to it }) })
                if (realDir != null) IconBtn("copy", "Copy to another folder", { carry(chosen, false) })
                if (realDir != null && here.writable) IconBtn("moveto", "Move to another folder", { carry(chosen, true) })
                if (here.writable) IconBtn("disk", "Move to a drive", { state.askMove(chosen.map(::requestOf)); picked.clear() })
                if (here.writable) MainButton("Remove", { remove(chosen) })
            }
            clip != null -> ActionBar((if (clip.move) "Move " else "Copy ") + plural(clip.files.size, "item") + " here?", if (realDir == null || !here.writable) "This folder cannot be written to" else shownPath) {
                LinkButton("Cancel", { state.clip = null }, color = t.muted)
                MainButton(if (clip.move) "Move here" else "Copy here", { realDir?.let(state::paste) }, enabled = realDir != null && here.writable)
            }
        }
    }

    renaming?.let { e ->
        NameDialog("Rename", e.name, "Rename", { renaming = null }) { name ->
            val dir = realDir ?: return@NameDialog "This folder cannot be changed."
            if (!validName(name)) return@NameDialog "That name cannot be used. Avoid / \\ : * ? \" < > |"
            if (name == e.name) { renaming = null; return@NameDialog null }
            val target = File(dir, name)
            if (target.exists() && !target.name.equals(e.name, ignoreCase = true)) return@NameDialog "Something here already has that name."
            if (!File(dir, e.name).renameTo(target)) return@NameDialog "Android did not allow the new name."
            renaming = null
            state.filesChanged(listOf(File(dir, e.name).absolutePath, target.absolutePath))
            reload++
            null
        }
    }
    if (newFolder) NameDialog("New folder", "", "Create", { newFolder = false }) { name ->
        val dir = realDir ?: return@NameDialog "This folder cannot be changed."
        if (!validName(name)) return@NameDialog "That name cannot be used. Avoid / \\ : * ? \" < > |"
        val target = File(dir, name)
        if (target.exists()) return@NameDialog "Something here already has that name."
        if (!target.mkdir()) return@NameDialog "Android did not allow a folder here."
        newFolder = false
        reload++
        null
    }
    details?.let { e ->
        var size by remember(e) { mutableStateOf<Pair<Long, Int>?>(if (e.isDir) null else e.size to 1) }
        if (e.isDir) LaunchedEffect(e) { size = withContext(Dispatchers.IO) { measure(here.folder(e)) } }
        Sheet({ details = null }) {
            SheetTitle(e.name + (if (e.isDir) "/" else ""), if (e.isDir) "Folder" else fileKind(e.name).label)
            if (!e.isDir) BigPreview(state, here, e)
            Facts(listOfNotNull(
                "Where" to shownPath,
                "Size" to (size?.let { human(it.first) + (if (e.isDir) " in " + plural(it.second, "file") else " (" + plural(it.first, "byte") + ")") } ?: "Measuring…"),
                if (e.mtime > 0) "Changed" to dateText(e.mtime) + " · " + ago(ageDays(System.currentTimeMillis(), e.mtime)) else null,
                here.file(e)?.let { "Full path" to it.absolutePath },
            ))
            if (!e.isDir && isProtected(segs, e.name)) Note("An app needs this file. ARK Cleanup never suggests removing it.", "warn")
            SheetActions {
                LinkButton("Close", { details = null }, color = t.muted)
                if (!e.isDir) MainButton("Open", { openEntry(state, ask, here, e) })
            }
        }
    }
}

private fun measure(folder: Folder): Pair<Long, Int> {
    var bytes = 0L; var files = 0
    val list = try { folder.list() } catch (e: Exception) { return 0L to 0 }
    for (e in list) {
        if (e.isDir) { val (b, n) = measure(folder.folder(e)); bytes += b; files += n } else { bytes += e.size; files++ }
    }
    return bytes to files
}

/** Asks for a name. `onOk` returns what is wrong with it, or null when it was used. */
@Composable
private fun NameDialog(title: String, initial: String, ok: String, onClose: () -> Unit, onOk: (String) -> String?) {
    val t = LocalTones.current
    var name by remember { mutableStateOf(initial) }
    var problem by remember { mutableStateOf("") }
    AlertDialog(onDismissRequest = onClose, containerColor = t.card, title = { Text(title) },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(6.dp)) {
                OutlinedTextField(name, { name = it; problem = "" }, singleLine = true, isError = problem.isNotEmpty(), shape = ButtonShape, label = { Text("Name") })
                if (problem.isNotEmpty()) Text(problem, color = t.red)
            }
        },
        confirmButton = { MainButton(ok, { problem = onOk(name.trim()) ?: "" }, enabled = name.isNotBlank()) },
        dismissButton = { LinkButton("Cancel", onClose, color = t.muted) })
}
