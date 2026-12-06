/* One card opened: items grouped by the app they belong to, a tick per group and per item. */
package co.immanuel.arkcleanup.ui

import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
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
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.Checkbox
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.material3.TriStateCheckbox
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateMapOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.mutableStateSetOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.state.ToggleableState
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import co.immanuel.arkcleanup.core.Item
import co.immanuel.arkcleanup.core.TIER_CARDS
import co.immanuel.arkcleanup.core.ago
import co.immanuel.arkcleanup.core.dateText
import co.immanuel.arkcleanup.core.human
import co.immanuel.arkcleanup.core.live
import co.immanuel.arkcleanup.core.plural
import co.immanuel.arkcleanup.data.Thumbs

private const val PAGE = 150   // rows drawn per group before "Show more"

private class Group(val owner: String, val items: List<Item>, val size: Long, val labels: String)

private fun groupsFor(items: List<Item>, search: String): List<Group> {
    val q = search.trim().lowercase()
    val map = LinkedHashMap<String, MutableList<Item>>()
    for (it in items) {
        if (q.isNotEmpty() && !(it.owner.lowercase().contains(q) || it.path.lowercase().contains(q) || it.label.lowercase().contains(q))) continue
        map.getOrPut(it.owner) { ArrayList() }.add(it)
    }
    return map.map { (owner, list) ->
        val labels = list.groupBy { it.label }.mapValues { e -> e.value.sumOf { it.size } }.entries.sortedByDescending { it.value }.take(2).joinToString(" · ") { it.key }
        Group(owner, list.sortedWith(compareByDescending<Item> { it.size }.thenBy { it.path }), list.sumOf { it.size }, labels)
    }.sortedWith(compareByDescending<Group> { it.size }.thenBy { it.owner })
}

@Composable
fun TierScreen(state: AppState, tier: Int) {
    val t = LocalTones.current
    val card = TIER_CARDS.getValue(tier)
    var search by rememberSaveable { mutableStateOf("") }
    var showHidden by rememberSaveable { mutableStateOf(false) }
    val open = remember { mutableStateSetOf<String>() }
    val limits = remember { mutableStateMapOf<String, Int>() }
    var detail by remember { mutableStateOf<Item?>(null) }
    val rev = state.rev
    val shown = remember(rev, tier, showHidden, state.result) { state.tierItems(tier, showHidden) }
    val groups = remember(shown, search) { groupsFor(shown, search) }
    val hidden = remember(rev, tier, state.result) { state.items.count { it.tier == tier && it.keep && live(it) } }
    LaunchedEffect(tier, state.result) { if (groups.size == 1) open.add(groups[0].owner) }

    Column(Modifier.fillMaxSize()) {
        TitleBar(state, card.title + " · " + human(state.totals().byTier.getValue(tier).size))
        LazyColumn(Modifier.fillMaxSize(), contentPadding = PaddingValues(start = 16.dp, end = 16.dp, bottom = 24.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
            item("tag") { Muted(card.tagline) }
            item("tools") {
                Column(verticalArrangement = Arrangement.spacedBy(4.dp)) {
                    OutlinedTextField(search, { search = it }, Modifier.fillMaxWidth(), singleLine = true, shape = ButtonShape,
                        placeholder = { Text("Search apps or file names…") }, leadingIcon = { Ic("search", 20.dp, t.muted) },
                        keyboardOptions = KeyboardOptions(imeAction = ImeAction.Search))
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        LinkButton("Select all", { for (g in groups) for (it in g.items) if (!it.keep) state.selected.add(it.id) })
                        LinkButton("Select none", { for (it in shown) state.selected.remove(it.id) }, color = t.muted)
                        if (hidden > 0) CheckRow(showHidden, { showHidden = it }, "show hidden ($hidden)")
                    }
                }
            }
            if (groups.isEmpty()) item("empty") {
                EmptyNote(when {
                    search.isNotBlank() -> "Nothing matches your search."
                    state.scan.status == "running" -> "Still looking…"
                    state.scan.status == "done" -> "Nothing here right now." + (if (hidden > 0 && !showHidden) "\n" + plural(hidden, "hidden item") + ": tick “show hidden” to see them." else "")
                    else -> "Nothing has been checked yet."
                })
            }
            for (g in groups) {
                val isOpen = g.owner in open
                item("g:" + g.owner) {
                    val selectable = g.items.filter { !it.keep }
                    val sel = selectable.count { it.id in state.selected }
                    Panel(pad = 10.dp, onClick = { if (isOpen) open.remove(g.owner) else open.add(g.owner) }) {
                        Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                            TriStateCheckbox(
                                state = if (sel == 0) ToggleableState.Off else if (sel == selectable.size) ToggleableState.On else ToggleableState.Indeterminate,
                                onClick = { val turnOn = sel < selectable.size; for (it in selectable) if (turnOn) state.selected.add(it.id) else state.selected.remove(it.id) },
                                enabled = selectable.isNotEmpty(), modifier = Modifier.semantics { contentDescription = "Select everything from " + g.owner })
                            Avatar(g.owner)
                            Column(Modifier.weight(1f)) {
                                Text(g.owner, fontWeight = FontWeight.SemiBold, maxLines = 1, overflow = TextOverflow.Ellipsis)
                                Muted(plural(g.items.size, "item") + " · " + g.labels, small = true, maxLines = 1)
                            }
                            Text(human(g.size), fontWeight = FontWeight.Bold)
                            Ic(if (isOpen) "up" else "down", 20.dp, t.muted, if (isOpen) "Close" else "Open")
                        }
                    }
                }
                if (isOpen) {
                    val limit = limits[g.owner] ?: PAGE
                    items(g.items.take(limit), key = { it.id }) { it -> ItemCard(state, it, { detail = it }) }
                    if (g.items.size > limit) item("more:" + g.owner) {
                        Box(Modifier.fillMaxWidth(), contentAlignment = Alignment.Center) {
                            SoftButton("Show " + minOf(PAGE, g.items.size - limit) + " more", { limits[g.owner] = limit + PAGE }, small = true)
                        }
                    }
                }
            }
        }
    }
    detail?.let { ItemSheet(state, it) { detail = null } }
}

/** One suggestion. Top line: tick, preview, name, size. Underneath, at full width: what it is and what to do. */
@OptIn(ExperimentalLayoutApi::class)
@Composable
private fun ItemCard(state: AppState, it: Item, onShow: () -> Unit) {
    val t = LocalTones.current
    val on = it.id in state.selected && !it.keep
    Panel(Modifier.padding(start = 12.dp), pad = 10.dp) {
        Row(Modifier.clip(RoundedCornerShape(10.dp)).clickable(enabled = !it.keep, role = Role.Checkbox) { if (on) state.selected.remove(it.id) else state.selected.add(it.id) },
            verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            Checkbox(on, null, enabled = !it.keep, modifier = Modifier.padding(horizontal = 10.dp).semantics { contentDescription = "Select " + it.name })
            Thumb(it.folder, it.entry, it.isDir)
            Column(Modifier.weight(1f)) {
                Text(it.name + (if (it.isDir) "/" else ""), fontWeight = FontWeight.SemiBold, maxLines = 2, overflow = TextOverflow.Ellipsis, color = if (it.keep) t.muted else t.ink)
                Muted((if (it.files > 1) plural(it.files, "file") + " · " else "") + ago(it.ageDays), small = true)
            }
            Text(human(it.size), fontWeight = FontWeight.Bold)
        }
        FlowRow(Modifier.padding(top = 8.dp), horizontalArrangement = Arrangement.spacedBy(6.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
            Pill(it.label, t.tierSoft(it.tier), t.tier(it.tier))
            if (it.readonly) Pill("look only", t.amberSoft, t.amber)
            if (it.copies > 0) Pill(if (it.copies == 1) "1 identical copy elsewhere" else "${it.copies} identical copies elsewhere")
            if (it.keep) Pill("hidden")
        }
        Text(it.reason + ". " + it.after, style = MaterialTheme.typography.bodyMedium, modifier = Modifier.padding(top = 6.dp))
        Muted(it.parentPath, small = true, maxLines = 2)
        if (it.status.startsWith("error")) Text("Not removed: " + it.status.removePrefix("error: "), color = t.red, style = MaterialTheme.typography.bodySmall)
        if (it.note.isNotEmpty()) Text(it.note, color = t.red, style = MaterialTheme.typography.bodySmall)
        Row {
            LinkButton("Show me", onShow)
            LinkButton(if (it.keep) "Suggest again" else "Hide this", { state.setKeep(it, !it.keep) }, color = t.muted)
        }
    }
}

/** A larger preview, when the file is a picture or a video. */
@Composable
fun BigPreview(state: AppState, folder: co.immanuel.arkcleanup.core.Folder, entry: co.immanuel.arkcleanup.core.Entry) {
    val ctx = LocalContext.current
    var bmp by remember(folder.location, entry.name) { mutableStateOf<android.graphics.Bitmap?>(null) }
    LaunchedEffect(folder.location, entry.name) { bmp = Thumbs.load(ctx, folder, entry, 720) }
    val b = bmp ?: return
    Image(b.asImageBitmap(), "A preview of " + entry.name, Modifier.fillMaxWidth().heightIn(max = 260.dp).clip(RoundedCornerShape(12.dp)).background(LocalTones.current.soft), contentScale = ContentScale.Fit)
}

@Composable
private fun ItemSheet(state: AppState, it: Item, onClose: () -> Unit) {
    val ask = LocalAsk.current
    val on = it.id in state.selected
    var names by remember(it.id) { mutableStateOf<String?>(null) }
    if (it.isDir) LaunchedEffect(it.id) {
        names = kotlinx.coroutines.withContext(kotlinx.coroutines.Dispatchers.IO) {
            try {
                val all = it.folder.folder(it.entry).list().map { e -> e.name }.sorted()
                all.take(12).joinToString("\n") + (if (it.files > 12) "\n… and " + (it.files - minOf(12, all.size)) + " more" else "")
            } catch (e: Exception) { null }
        }
    }
    Sheet(onClose) {
        SheetTitle(it.name + (if (it.isDir) "/" else ""), it.label + " · " + human(it.size) + (if (it.files > 1) " · " + plural(it.files, "file") else ""))
        if (!it.isDir && it.media.isNotEmpty()) BigPreview(state, it.folder, it.entry)
        names?.let { Pre(it) }
        Facts(listOf(
            "Where" to it.parentPath, "Belongs to" to it.owner, "Dated" to dateText(it.mtime) + " · " + ago(it.ageDays),
            "Why" to it.reason + ". " + it.what, "If removed" to it.after,
        ))
        SheetActions {
            LinkButton("Close", onClose, color = LocalTones.current.muted)
            if (!it.isDir) SoftButton("Open", { openEntry(state, ask, it.folder, it.entry) }, iconName = "open")
            if (!it.keep) MainButton(if (on) "Take it off my list" else "Add to my list", { if (on) state.selected.remove(it.id) else state.selected.add(it.id); onClose() })
        }
    }
}
