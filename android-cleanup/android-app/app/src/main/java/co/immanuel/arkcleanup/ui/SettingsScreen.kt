/* Settings and the pages behind it: what counts as clutter, how things are removed, reminders,
 * the look, and the lists a person builds up over time (hidden items, folders never looked in,
 * the clean-up history). Plus what ARK Cleanup is and what it does with what it sees.
 */
package co.immanuel.arkcleanup.ui

import android.content.Intent
import android.os.Build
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
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Switch
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalResources
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.core.net.toUri
import co.immanuel.arkcleanup.BuildConfig
import co.immanuel.arkcleanup.R
import co.immanuel.arkcleanup.core.dateText
import co.immanuel.arkcleanup.core.human
import co.immanuel.arkcleanup.core.plural
import co.immanuel.arkcleanup.data.Notify

@Composable
private fun Group(title: String, content: @Composable () -> Unit) {
    Column(verticalArrangement = Arrangement.spacedBy(6.dp)) {
        Text(title, style = MaterialTheme.typography.titleSmall, color = LocalTones.current.muted, modifier = Modifier.padding(start = 6.dp, top = 6.dp).semantics { heading() })
        Panel(pad = 6.dp) { content() }
    }
}

/** A setting with a handful of values to pick from. */
@Composable
private fun <T> Pick(title: String, sub: String?, value: T, options: List<Pair<T, String>>, onPick: (T) -> Unit) {
    val t = LocalTones.current
    var open by remember { mutableStateOf(false) }
    Box {
        Row(Modifier.fillMaxWidth().clip(RoundedCornerShape(12.dp)).clickable(role = Role.DropdownList) { open = true }.heightIn(min = 60.dp).padding(horizontal = 10.dp, vertical = 8.dp),
            verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(10.dp)) {
            Column(Modifier.weight(1f)) {
                Text(title, fontWeight = FontWeight.SemiBold)
                if (sub != null) Muted(sub, small = true)
            }
            Text(options.firstOrNull { it.first == value }?.second ?: value.toString(), color = t.accent, fontWeight = FontWeight.SemiBold)
            Ic("down", 18.dp, t.muted)
        }
        DropdownMenu(open, { open = false }, containerColor = t.card) {
            for ((v, label) in options) DropdownMenuItem(text = { Text(label, fontWeight = if (v == value) FontWeight.Bold else FontWeight.Normal) }, onClick = { open = false; onPick(v) },
                leadingIcon = { if (v == value) Ic("check", 18.dp, t.accent) })
        }
    }
}

@Composable
private fun Toggle(title: String, sub: String?, on: Boolean, enabled: Boolean = true, onChange: (Boolean) -> Unit) {
    Row(Modifier.fillMaxWidth().clip(RoundedCornerShape(12.dp)).clickable(enabled = enabled, role = Role.Switch) { onChange(!on) }.heightIn(min = 60.dp).padding(horizontal = 10.dp, vertical = 8.dp),
        verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(10.dp)) {
        Column(Modifier.weight(1f)) {
            Text(title, fontWeight = FontWeight.SemiBold, color = if (enabled) LocalTones.current.ink else LocalTones.current.muted)
            if (sub != null) Muted(sub, small = true)
        }
        Switch(on, null, enabled = enabled)
    }
}

@Composable
private fun Go(title: String, sub: String?, onClick: () -> Unit) {
    Row(Modifier.fillMaxWidth().clip(RoundedCornerShape(12.dp)).clickable(role = Role.Button, onClick = onClick).heightIn(min = 60.dp).padding(horizontal = 10.dp, vertical = 8.dp),
        verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(10.dp)) {
        Column(Modifier.weight(1f)) {
            Text(title, fontWeight = FontWeight.SemiBold)
            if (sub != null) Muted(sub, small = true)
        }
        Ic("right", 18.dp, LocalTones.current.muted)
    }
}

@Composable
fun SettingsScreen(state: AppState) {
    val t = LocalTones.current
    val ctx = LocalContext.current
    val p = state.prefs
    var reset by remember { mutableStateOf(false) }
    val months = { d: Int -> if (d < 30) plural(d / 7, "week") else if (d < 365) plural(d / 30, "month") else plural(d / 365, "year") }
    Column(Modifier.fillMaxSize()) {
        TitleBar(state, "Settings")
        LazyColumn(Modifier.fillMaxSize(), contentPadding = PaddingValues(start = 16.dp, end = 16.dp, bottom = 24.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
            item("clutter") {
                Group("What counts as clutter") {
                    Pick("A file is “big” from", "Lands in Worth a look", p.largeMb, listOf(50 to "50 MB", 100 to "100 MB", 250 to "250 MB", 500 to "500 MB", 1024 to "1 GB")) { p.largeMb = it }
                    Pick("A download is forgotten after", "Untouched in Downloads", p.staleDays, listOf(90, 180, 365).map { it to months(it) }) { p.staleDays = it }
                    Pick("A screenshot is old after", "Screenshots and screen recordings", p.screenshotDays, listOf(30, 90, 180, 365).map { it to months(it) }) { p.screenshotDays = it }
                    Pick("A downloaded archive is old after", "Zip files are usually unpacked already", p.archiveDays, listOf(7, 30, 90).map { it to months(it) }) { p.archiveDays = it }
                    Pick("Chat media is old after", "Pictures and videos you received", p.chatMediaDays, listOf(180, 365, 730).map { it to months(it) }) { p.chatMediaDays = it }
                    Pick("Compare for duplicates from", "Smaller files are skipped; it keeps a check quick", p.dupMinKb, listOf(32 to "32 KB", 1024 to "1 MB", 10240 to "10 MB")) { p.dupMinKb = it }
                    Muted("These apply from the next check. The rules themselves do not change: scraps stay scraps, and nothing only you can judge is ever selected for you.", Modifier.padding(10.dp), small = true)
                }
            }
            item("removing") {
                Group("Removing") {
                    Toggle("Use ARK Cleanup's bin", "What you remove waits there and can be put back", p.useBin) { p.useBin = it }
                    Toggle("Scraps skip the bin", "Preview pictures, caches and leftovers go at once", p.scrapsSkipBin, enabled = p.useBin) { p.scrapsSkipBin = it }
                    Pick("Keep things in the bin for", null, p.binDays, listOf(7, 14, 30, 60).map { it to "$it days" }) { p.binDays = it }
                    HorizontalDivider(color = t.line, modifier = Modifier.padding(horizontal = 8.dp))
                    Go("Hidden items", if (p.keep.isEmpty()) "Nothing is hidden" else plural(p.keep.size, "item") + " ARK Cleanup no longer suggests") { state.go(Screen.Hidden) }
                    Go("Folders ARK Cleanup never looks in", if (p.excluded.isEmpty()) "None" else plural(p.excluded.size, "folder")) { state.go(Screen.Excluded) }
                }
            }
            item("reminders") {
                Group("Reminders") {
                    Pick("Remind me to clean up", null, p.remindDays, listOf(0 to "Never", 14 to "Every 2 weeks", 30 to "Every month", 90 to "Every 3 months")) { p.remindDays = it }
                    Toggle("Warn me when the phone is nearly full", "Below 5% free, at most once a week", p.lowSpaceAlert) { p.lowSpaceAlert = it }
                    Toggle("Tell me when a check finishes", "Only when ARK Cleanup is not on screen", p.notifyWhenDone) { p.notifyWhenDone = it }
                    if (!Notify.allowed(ctx)) Box(Modifier.padding(8.dp)) {
                        Note("Notifications are off for ARK Cleanup, so none of these can reach you.", "warn") { LinkButton("Go to Access to allow them", { state.tab(Screen.Access) }) }
                    }
                }
            }
            item("look") {
                Group("Look") {
                    Pick("Colours", null, p.theme, listOf("system" to "Follow the phone", "light" to "Light", "dark" to "Dark")) { p.theme = it }
                    if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) Toggle("Use my wallpaper's colour", "For buttons and highlights", p.dynamicColor) { p.dynamicColor = it }
                    Toggle("Show hidden files in the file browser", "Names that start with a dot", p.showDotFiles) { p.showDotFiles = it }
                }
            }
            item("about") {
                Group("About") {
                    Go("Clean-up history", if (p.history.isEmpty()) "Nothing removed yet" else human(p.history.sumOf { it.freed + it.binned }) + " in " + plural(p.history.size, "clean-up")) { state.go(Screen.History) }
                    Go("About ARK Cleanup and your privacy", "Version " + BuildConfig.VERSION_NAME) { state.go(Screen.About) }
                    Go("Put the settings back", "As they were when ARK Cleanup was first opened") { reset = true }
                }
            }
        }
    }
    if (reset) AlertDialog(onDismissRequest = { reset = false }, containerColor = t.card, title = { Text("Put the settings back?") },
        text = { Text("Thresholds, the bin, reminders and the look go back to how they started. Your folders, hidden items, history and the bin's contents stay.") },
        confirmButton = { MainButton("Put them back", { reset = false; p.resetSettings(); state.say("Settings are back to how they started.") }) },
        dismissButton = { LinkButton("Not now", { reset = false }, color = t.muted) })
}

@Composable
fun AboutScreen(state: AppState) {
    val ask = LocalAsk.current
    val t = LocalTones.current
    val res = LocalResources.current
    var notices by remember { mutableStateOf<String?>(null) }
    Column(Modifier.fillMaxSize()) {
        TitleBar(state, "About ARK Cleanup")
        LazyColumn(Modifier.fillMaxSize(), contentPadding = PaddingValues(start = 16.dp, end = 16.dp, bottom = 24.dp), verticalArrangement = Arrangement.spacedBy(12.dp)) {
            item("what") {
                Panel {
                    Text("ARK Cleanup " + BuildConfig.VERSION_NAME, style = MaterialTheme.typography.titleMedium)
                    Muted("Finds what is filling up your phone, says in plain words why each item is safe to remove (or not), and removes what you pick. It also lets you go through your files by hand, and test the phone's hardware.", Modifier.padding(top = 4.dp))
                }
            }
            item("privacy") {
                Panel {
                    Text("Your privacy", style = MaterialTheme.typography.titleMedium, modifier = Modifier.semantics { heading() })
                    Column(Modifier.padding(top = 6.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                        Muted("ARK Cleanup does not go online: no account, no analytics, no advertising, no crash reports, no update checks. Android's internet permission is there for one thing only, Move to a drive, and ARK Cleanup refuses any address that is not on your home network.")
                        Muted("Move to a drive sends only the files you pick, only to the drive you choose on your home Wi-Fi (SMB or FTP, encrypted when the drive offers it). It remembers the drive's address and user name, the password only when you ask (encrypted on this phone), and the list of moved files for Bring back. Forget this drive deletes the password.")
                        Muted("File names, sizes and dates are read to decide what to suggest. File contents are only read to compare two files byte for byte when they have the same size, and to draw a preview on screen.")
                        Muted("Contacts are read only when you start “Duplicate contacts”, compared in memory, and forgotten when you close the result.")
                        Muted("The microphone, camera, location, Bluetooth and NFC are only switched on while their test is on screen. Nothing is recorded, and no position, picture or sound is kept.")
                        Muted("What ARK Cleanup remembers, on this phone only: your settings, the folders you added, items you chose to hide, how much each clean-up freed, and the contents of its bin. Uninstalling ARK Cleanup removes all of it, the bin included.")
                    }
                    LinkButton("Read the privacy policy on the web", { ask.open(Intent(Intent.ACTION_VIEW, BuildConfig.PRIVACY_URL.toUri()), null) })
                }
            }
            item("access") {
                Panel {
                    if (state.storage.canAskAllFiles) {
                        Text("Why it asks for storage access", style = MaterialTheme.typography.titleMedium, modifier = Modifier.semantics { heading() })
                        Muted("Finding clutter means looking at every folder on shared storage, and managing files means being able to move, rename and remove them. Android offers one access for that, “All files access”. ARK Cleanup works without it too, on folders you add one by one.", Modifier.padding(top = 6.dp))
                    } else {
                        Text("How it reaches your files", style = MaterialTheme.typography.titleMedium, modifier = Modifier.semantics { heading() })
                        Muted("Through folders you add with Android's own folder picker, and single files you pick. ARK Cleanup sees those and nothing else. A removal in a picked folder is final: Android offers no bin there.", Modifier.padding(top = 6.dp))
                    }
                    Muted("No app, ARK Cleanup included, can open other apps' private folders (Android › data and Android › obb).", Modifier.padding(top = 8.dp))
                }
            }
            item("bin") {
                Panel {
                    Text("How the bin works", style = MaterialTheme.typography.titleMedium, modifier = Modifier.semantics { heading() })
                    Muted("Removed things are moved to a hidden folder of ARK Cleanup's on the same storage, which takes no time and no extra space. They can be put back exactly where they were until the bin's time is up or you empty it. Plain scraps skip the bin unless you change that in Settings.", Modifier.padding(top = 6.dp))
                }
            }
            item("legal") {
                Panel {
                    Text("Software in this app", style = MaterialTheme.typography.titleMedium, modifier = Modifier.semantics { heading() })
                    Muted("Built with Kotlin and the Android Jetpack libraries (Compose, Activity, Lifecycle, WorkManager, Core), all under the Apache License 2.0: apache.org/licenses/LICENSE-2.0. Move to a drive uses smbj, Apache Commons Net, dcerpc, Bouncy Castle and a few smaller libraries, under the Apache, BSD and MIT licences.", Modifier.padding(top = 6.dp))
                    Row { LinkButton("Show the licences", { notices = res.openRawResource(R.raw.third_party_notices).bufferedReader().use { it.readText() } }) }
                }
            }
        }
    }
    notices?.let { text ->
        AlertDialog(onDismissRequest = { notices = null }, containerColor = t.card, title = { Text("Licences") },
            text = { LazyColumn(Modifier.heightIn(max = 420.dp)) { item { Text(text, style = MaterialTheme.typography.bodySmall) } } },
            confirmButton = { LinkButton("Close", { notices = null }) })
    }
}

@Composable
fun HistoryScreen(state: AppState) {
    val list = state.prefs.history.asReversed()
    Column(Modifier.fillMaxSize()) {
        TitleBar(state, "Clean-up history", if (list.isEmpty()) null else human(list.sumOf { it.freed + it.binned }) + " in " + plural(list.size, "clean-up"))
        if (list.isEmpty()) { EmptyNote("Nothing has been removed with ARK Cleanup yet."); return@Column }
        LazyColumn(Modifier.fillMaxSize(), contentPadding = PaddingValues(start = 16.dp, end = 16.dp, bottom = 24.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
            items(list) { h ->
                Panel(pad = 12.dp) {
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        Column(Modifier.weight(1f)) {
                            Text(dateText(h.at), fontWeight = FontWeight.SemiBold)
                            Muted(plural(h.count, "item") + (if (h.binned > 0) " · " + human(h.binned) + " went to the bin" else ""), small = true)
                        }
                        Text(human(h.freed + h.binned), fontWeight = FontWeight.Bold)
                    }
                }
            }
            item("clear") { LinkButton("Forget this history", { state.prefs.history = emptyList() }, color = LocalTones.current.muted) }
        }
    }
}

@Composable
fun HiddenScreen(state: AppState) {
    val keys = state.prefs.keep.sorted()
    Column(Modifier.fillMaxSize()) {
        TitleBar(state, "Hidden items", if (keys.isEmpty()) null else plural(keys.size, "item"))
        if (keys.isEmpty()) { EmptyNote("Nothing is hidden.\n\n“Hide this” on a suggestion keeps it out of the lists from then on."); return@Column }
        LazyColumn(Modifier.fillMaxSize(), contentPadding = PaddingValues(start = 16.dp, end = 16.dp, bottom = 24.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
            item("all") { LinkButton("Suggest all of them again", { for (k in keys) state.unhide(k) }) }
            items(keys, key = { it }) { k ->
                Panel(pad = 10.dp) {
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        Column(Modifier.weight(1f)) {
                            Text(k.substringAfterLast('/'), fontWeight = FontWeight.SemiBold, maxLines = 1, overflow = TextOverflow.Ellipsis)
                            Muted(k.substringBeforeLast('/', ""), small = true, maxLines = 2)
                        }
                        LinkButton("Suggest again", { state.unhide(k) })
                    }
                }
            }
        }
    }
}

@Composable
fun ExcludedScreen(state: AppState) {
    val list = state.prefs.excluded.entries.sortedBy { it.value }
    Column(Modifier.fillMaxSize()) {
        TitleBar(state, "Never looked in", if (list.isEmpty()) null else plural(list.size, "folder"))
        if (list.isEmpty()) { EmptyNote("ARK Cleanup looks everywhere it is allowed to.\n\nTo keep it out of a folder, find the folder under Manage › Browse, tap ⋮ and choose “Never look in here”."); return@Column }
        LazyColumn(Modifier.fillMaxSize(), contentPadding = PaddingValues(start = 16.dp, end = 16.dp, bottom = 24.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
            items(list, key = { it.key }) { e ->
                Panel(pad = 10.dp) {
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        Column(Modifier.weight(1f)) {
                            Text(e.value.substringAfterLast('/'), fontWeight = FontWeight.SemiBold, maxLines = 1, overflow = TextOverflow.Ellipsis)
                            Muted(e.value, small = true, maxLines = 2)
                        }
                        LinkButton("Look here again", { state.prefs.excluded = state.prefs.excluded - e.key; state.say("From the next check on, ARK Cleanup looks there again.") })
                    }
                }
            }
        }
    }
}
