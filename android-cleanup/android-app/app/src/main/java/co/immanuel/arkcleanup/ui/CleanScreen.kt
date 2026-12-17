/* The Clean tab: the same guided screen as the web app.
 *
 *   hero       a ring, one sentence, the next step
 *   places     where ARK Cleanup looks
 *   cards      Safe to clean / Easy to get back / Worth a look
 *   backup     Back up by itself: its answer and button (ui/BackupScreen.kt, BackupCard)
 *   copies     Duplicate files and Similar photos, each a screen of its own
 *   more ways  clean-ups only Android or another app can do, each one tap away
 */
package co.immanuel.arkcleanup.ui

import android.content.Intent
import android.os.Build
import android.os.storage.StorageManager
import android.provider.Settings
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.LinearProgressIndicator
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
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import co.immanuel.arkcleanup.BuildConfig
import co.immanuel.arkcleanup.core.TIER_CARDS
import co.immanuel.arkcleanup.core.compact
import co.immanuel.arkcleanup.core.human
import co.immanuel.arkcleanup.core.percent
import co.immanuel.arkcleanup.core.plural
import co.immanuel.arkcleanup.core.request
import co.immanuel.arkcleanup.core.toCsv
import co.immanuel.arkcleanup.core.whenText
import co.immanuel.arkcleanup.data.isInstalled
import kotlin.math.roundToInt

@Composable
fun CleanScreen(state: AppState) {
    val scan = state.scan
    Column(Modifier.fillMaxSize()) {
        BrandBar(state) {
            if (scan.status == "running") LinkButton("Stop", { state.stopScan() }, color = LocalTones.current.muted)
            if (scan.status == "done") LinkButton("Check again", { state.startScan() })
        }
        LazyColumn(Modifier.fillMaxSize(), contentPadding = PaddingValues(start = 16.dp, end = 16.dp, bottom = 24.dp), verticalArrangement = Arrangement.spacedBy(14.dp)) {
            item("hero") { Hero(state) }
            if (state.stale) item("stale") { Note("Files were changed since this check. Check again to bring the lists up to date.", "warn") { LinkButton("Check again", { state.startScan() }) } }
            item("places") { Places(state) }
            for (tier in 1..3) item("tier$tier") { TierCardView(state, tier) }
            item("backup") { BackupCard(state) }
            item("copies") { CopiesAndLookAlikes(state) }
            item("more") { MoreWays(state) }
            item("how") { HowItDecides() }
            item("foot") { Foot(state) }
        }
    }
}

// ------------------------------------------------------------------ hero

@Composable
private fun Hero(state: AppState) {
    val t = LocalTones.current
    val ask = LocalAsk.current
    val scan = state.scan
    val ready = state.readyPlaces
    val space = state.space
    val running = scan.status == "running"
    val full = if (space.total > 0) percent(space.used, space.total) else 0
    val meter = when { full >= 92 -> t.red; full >= 80 -> t.amber; else -> t.accent }

    var title: String; var sub: String; var hint = ""
    var ringFraction = full / 100f; var ringText = if (space.total > 0) "$full%" else "–"; var ringLabel = "full"; var ringColor = meter
    val actions = ArrayList<Triple<String, String, () -> Unit>>()   // kind, label, what it does

    if (state.busy.isNotEmpty()) {
        title = state.busy; sub = ""
    } else if (running) {
        title = "Looking through your files…"
        sub = "Keep ARK Cleanup open. A phone full of photos can take a few minutes."
        ringText = compact(scan.files.toLong()); ringLabel = "checked"; ringColor = t.accent
    } else if (scan.status == "done") {
        val tot = state.totals()
        if (scan.sampleOnly) {
            // The sample is not the phone: show how much of what was checked can go, as the web app does.
            val pct = percent(tot.all.size, scan.bytes)
            ringFraction = pct / 100f; ringText = "$pct%"; ringLabel = "can go"; ringColor = t.accent
        }
        title = if (tot.all.size > 0) "You could free up to " + human(tot.all.size) else if (state.prefs.history.isNotEmpty()) "All clean for now" else "Nothing obvious to clean up"
        sub = "Checked " + human(scan.bytes) + " in " + plural(scan.files, "file") + (if (scan.seconds > 0) ", in " + plural(maxOf(1, scan.seconds.roundToInt()), "second") + "." else ".") +
            (if (!scan.sampleOnly && space.total > 0) " " + human(space.free) + " of " + human(space.total) + " is free." else "")
        if (tot.byTier.getValue(1).count > 0) hint = "Start with the green card: it only removes scraps the phone rebuilds or no longer needs."
        else if (tot.all.count > 0) hint = "Nothing here is selected for you. Open a card and pick what can go."
        if (scan.problems > 0) hint += (if (hint.isNotEmpty()) " " else "") + plural(scan.problems, "folder") + " could not be read and " + (if (scan.problems == 1) "was" else "were") + " skipped."
    } else if (scan.status == "error") {
        title = "The check ran into a problem"; sub = scan.error
        actions.add(Triple("primary", "Try again") { state.startScan() })
    } else if (ready.isEmpty()) {
        title = "Let's find space on " + state.device.model
        if (state.places.any { it.ready }) {
            sub = "Every place on the list is switched off. Switch one on below, or add a folder."
        } else if (state.storage.canAskAllFiles) {
            sub = "Allow ARK Cleanup to look through this phone's storage, or choose single folders. Nothing leaves your phone, unless you move it to your own drive at home."
            actions.add(Triple("big", "Allow storage access") { ask.allFiles() })
            actions.add(Triple("soft", "Choose a folder instead") { ask.pickFolder() })
        } else {
            // The build without "All files access": folders and single files are the ways in.
            sub = "Choose the folders ARK Cleanup may look in: Camera, Pictures, Documents, WhatsApp. Nothing leaves your phone, unless you move it to your own drive at home."
            actions.add(Triple("big", "Choose a folder") { ask.pickFolder() })
            actions.add(Triple("soft", "Check single files") { ask.pickFiles() })
        }
        if (state.places.none { it.kind == PlaceKind.SAMPLE }) actions.add(Triple("link", "Try it with sample files") { state.addSample() })
    } else {
        title = "Ready to check " + (if (ready.size == 1) "“" + ready[0].name + "”" else plural(ready.size, "place"))
        val last = state.prefs.last
        sub = when {
            last != null && ready.any { it.kind != PlaceKind.SAMPLE } -> "Last check " + whenText(last.at) + ": " + human(last.total) + " could be freed."
            space.total > 0 -> human(space.free) + " of " + human(space.total) + " is free."
            else -> "Add more places below, or start now."
        }
        actions.add(Triple("big", "Start checking") { state.startScan() })
    }

    Panel(pad = 20.dp) {
        Column(Modifier.fillMaxWidth(), horizontalAlignment = Alignment.CenterHorizontally, verticalArrangement = Arrangement.spacedBy(14.dp)) {
            Ring(ringFraction, ringText, ringLabel, running || state.busy.isNotEmpty(), ringColor)
            Text(title, style = MaterialTheme.typography.headlineSmall, textAlign = TextAlign.Center, modifier = Modifier.semantics { heading() })
            if (sub.isNotEmpty()) Text(sub, color = t.muted, textAlign = TextAlign.Center)
            if (running) {
                LinearProgressIndicator(Modifier.fillMaxWidth().height(6.dp).clip(RoundedCornerShape(999.dp)), color = t.accent, trackColor = t.soft)
                Muted(scan.phase + (if (scan.current.isNotEmpty()) " · " + scan.current else ""), small = true, maxLines = 1)
            }
            if (hint.isNotEmpty()) Text(hint, color = t.muted, style = MaterialTheme.typography.bodyMedium, textAlign = TextAlign.Center)
            for ((kind, label, run) in actions) when (kind) {
                "big" -> MainButton(label, run, Modifier.fillMaxWidth(), big = true)
                "primary" -> MainButton(label, run)
                "soft" -> SoftButton(label, run, Modifier.fillMaxWidth())
                else -> LinkButton(label, run)
            }
        }
    }
}

// ------------------------------------------------------------------ where ARK Cleanup looks

@OptIn(ExperimentalLayoutApi::class)
@Composable
private fun Places(state: AppState) {
    val t = LocalTones.current
    val ask = LocalAsk.current
    val done = state.scan.status == "done"
    val stats = if (done) state.result?.stats?.roots?.associateBy { it.id } else null
    val locked = state.scan.status == "running"
    Panel {
        Row(verticalAlignment = Alignment.CenterVertically) {
            Text("Where ARK Cleanup looks", style = MaterialTheme.typography.titleMedium, modifier = Modifier.weight(1f).semantics { heading() })
            Muted(if (state.places.isEmpty()) "Nothing yet" else plural(state.places.size, "place"))
        }
        Spacer(Modifier.height(6.dp))
        for (p in state.places) {
            val stat = stats?.get(p.id)
            val warn = !p.ready || (stat != null && stat.error.isNotEmpty())
            val sub = when {
                stat != null && stat.error.isNotEmpty() -> "Could not be opened: " + stat.error
                stat != null && stat.skipped.isNotEmpty() -> stat.skipped
                stat != null && p.on -> plural(stat.files, "file") + " · " + human(stat.bytes)
                else -> p.note
            }
            Row(Modifier.fillMaxWidth().padding(vertical = 6.dp), verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(12.dp)) {
                Box(Modifier.size(40.dp).clip(CircleShape).background(if (warn) t.amberSoft else t.accentSoft), contentAlignment = Alignment.Center) {
                    Ic(when (p.kind) { PlaceKind.VOLUME -> if (p.volume?.primary == true) "phone" else "sd"; PlaceKind.PICKED -> "files"; PlaceKind.SAMPLE -> "sparkle"; else -> "folder" }, 22.dp, if (warn) t.amber else t.accent)
                }
                Column(Modifier.weight(1f)) {
                    Text(p.name, fontWeight = FontWeight.SemiBold, maxLines = 1, overflow = TextOverflow.Ellipsis)
                    Text(sub, color = if (warn) t.amber else t.muted, style = MaterialTheme.typography.bodySmall)
                }
                when {
                    p.kind == PlaceKind.VOLUME && !p.ready -> SoftButton("Allow", { ask.allFiles() }, small = true, desc = "Allow ARK Cleanup to look in " + p.name)
                    p.kind == PlaceKind.VOLUME -> Switch(p.on, { state.switchPlace(p.id, it) }, enabled = !locked, modifier = Modifier.semantics { contentDescription = "Look in " + p.name })
                    else -> IconBtn("close", "Take " + p.name + " off the list", { state.removePlace(p.id) }, t.muted, enabled = !locked)
                }
            }
        }
        FlowRow(Modifier.padding(top = 8.dp), horizontalArrangement = Arrangement.spacedBy(8.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
            SoftButton("Add a folder", { ask.pickFolder() }, small = true, enabled = !locked, iconName = "plus")
            SoftButton("Check single files", { ask.pickFiles() }, small = true, enabled = !locked)
            if (state.places.none { it.kind == PlaceKind.SAMPLE }) SoftButton("Try sample files", { state.addSample() }, small = true, enabled = !locked)
        }
        Expand("Which places should I use?", Modifier.padding(top = 4.dp)) {
            if (state.allFiles) Muted("With storage access switched on, “Internal storage” already covers the camera, downloads, WhatsApp and everything else. Add a single folder only when you want to check just that part: switch “Internal storage” off first.")
            else if (state.storage.canAskAllFiles) Muted("Allow storage access and ARK Cleanup checks everything in one go. If you would rather not, add folders one by one: Camera (the folder named DCIM), Pictures, Movies, Documents, and WhatsApp under Android › media › com.whatsapp.")
            else Muted("Add the folders you want checked, one by one: Camera (the folder named DCIM), Pictures, Movies, Documents, and WhatsApp under Android › media › com.whatsapp. Each stays on the list until you take it off.")
            Muted("Android keeps two places to itself, for every app: Android › data and Android › obb, where other apps hold their private files. Without storage access it also refuses the Download folder as a whole; use “Check single files” for downloads then.")
        }
    }
}

// ------------------------------------------------------------------ the three cards

@Composable
private fun TierCardView(state: AppState, tier: Int) {
    val t = LocalTones.current
    val card = TIER_CARDS.getValue(tier)
    val scan = state.scan
    val done = scan.status == "done"
    val tot = state.totals().byTier.getValue(tier)
    val color = t.tier(tier)
    Panel {
        Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            Box(Modifier.size(10.dp).clip(CircleShape).background(color))
            Text(card.title, style = MaterialTheme.typography.titleMedium, modifier = Modifier.semantics { heading() })
        }
        Text(if (done) human(tot.size) else if (scan.status == "running") "Counting…" else "–", style = BigNumber, color = if (done) color else t.muted, modifier = Modifier.padding(top = 6.dp))
        Muted(if (done) (if (tot.count > 0) plural(tot.count, "item") else "nothing found") else if (scan.status == "running") "" else "not checked yet", small = true)
        Text(card.tagline, color = t.muted, style = MaterialTheme.typography.bodyMedium, modifier = Modifier.padding(top = 8.dp, bottom = 10.dp))
        Row(horizontalArrangement = Arrangement.spacedBy(8.dp), verticalAlignment = Alignment.CenterVertically) {
            MainButton(card.cta, {
                if (tier == 1) {
                    // "Clean all of this": the one button that removes without a review, which is why the green card's rules are so narrow.
                    val all = state.tierItems(1, false)
                    for (it in all) state.selected.add(it.id)
                    state.askRemove(state.selectedItems().map { it.request() }, fromSuggestions = true)
                } else state.go(Screen.Tier(tier))
            }, enabled = done && tot.count > 0)
            if (tier == 1 && done && tot.count > 0) LinkButton("See what's inside", { state.go(Screen.Tier(1)) })
        }
    }
}

// ------------------------------------------------------------------ copies and look-alikes

@Composable
private fun CopiesAndLookAlikes(state: AppState) {
    val t = LocalTones.current
    val scan = state.scan
    val done = scan.status == "done"
    val running = scan.status == "running"
    val res = state.result
    val rev = state.rev
    val dups = remember(res, rev) { res?.groups?.values?.map { g -> g.filter { !it.rec.gone } }?.filter { it.size > 1 } ?: emptyList() }
    val extras = dups.sumOf { it.size - 1 }
    val run = state.simRun
    val photos = remember(res, rev) { state.simPhotos().size }
    Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
        SectionTitle("Copies and look-alikes", "Files saved more than once, and photos of the same scene taken more than once.")
        ExtraCard(t.accent, "Duplicate files",
            if (done) human(dups.sumOf { g -> g[0].size * (g.size - 1) }) else if (running) "Counting…" else "–",
            if (done) (if (dups.isEmpty()) "nothing saved twice" else plural(dups.size, "file") + " saved more than once · " + extras + (if (extras == 1) " extra copy" else " extra copies")) else if (running) "" else "not checked yet",
            "Photos, videos, documents, anything saved twice or more, every byte the same. You choose the copy that stays; one always does.",
            "Review duplicates", done && dups.isNotEmpty(), counting = !done) { state.go(Screen.Duplicates) }
        val (big, meta) = when {
            running -> "Counting…" to ""
            run.status == "running" -> "Looking…" to (run.done.toString() + " of " + plural(run.total, "photo") + " looked at")
            run.status == "done" -> human(state.simGroups.sumOf { it.spare }) to (if (state.simGroups.isEmpty()) "no look-alikes at " + state.prefs.similarPct + "%" else plural(state.simGroups.size, "group") + " of look-alikes · up to " + state.prefs.similarPct + "% different")
            done -> plural(photos, "photo") to (if (photos >= 2) "not compared yet" else "nothing to compare")
            else -> "–" to "not checked yet"
        }
        ExtraCard(t.fathom, "Similar photos", big, meta, "Retakes, bursts and near copies of one scene. You choose how alike they must be, and which shot stays.",
            when (run.status) { "done" -> "See the groups"; "running" -> "See how far it got"; else -> "Find similar photos" }, done && photos >= 2,
            counting = !done || run.status == "running") { state.go(Screen.Similar) }
    }
}

@Composable
private fun ExtraCard(color: androidx.compose.ui.graphics.Color, title: String, big: String, meta: String, tagline: String, action: String, enabled: Boolean, counting: Boolean, go: () -> Unit) {
    val t = LocalTones.current
    Panel {
        Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            Box(Modifier.size(10.dp).clip(CircleShape).background(color))
            Text(title, style = MaterialTheme.typography.titleMedium, modifier = Modifier.semantics { heading() })
        }
        Text(big, style = BigNumber, color = if (counting) t.muted else color, modifier = Modifier.padding(top = 6.dp))
        if (meta.isNotEmpty()) Muted(meta, small = true)
        Text(tagline, color = t.muted, style = MaterialTheme.typography.bodyMedium, modifier = Modifier.padding(top = 8.dp, bottom = 10.dp))
        MainButton(action, go, enabled = enabled)
    }
}

// ------------------------------------------------------------------ more ways to free space

@Composable
private fun MoreWays(state: AppState) {
    val ask = LocalAsk.current
    val ctx = LocalContext.current
    fun launch(pkg: String, missing: String) {
        val i = ctx.packageManager.getLaunchIntentForPackage(pkg)
        if (i != null) ask.open(i, null) else state.say(missing)
    }
    Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
        SectionTitle("More ways to free space", "Some clean-ups only Android or the app itself can do. Each is a tap or two.")
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R && state.allFiles) Way("Clear every app's cache folder",
            "Android clears the cache folders apps keep on shared storage, after asking you. Apps make new ones as they need them.",
            "Since Android 11 no cleaner can reach another app's cache itself, only Android can.", "Ask Android to clear them") {
            ask.open(Intent(StorageManager.ACTION_CLEAR_APP_CACHE)) { state.refreshPlaces() }
        }
        Way("See which apps take the most space", "Lists your apps by size and by when you last opened them, with a shortcut to uninstall or to clear an app's cache.",
            "An unused app takes space for itself, its data and its updates.", "Open the app list") { state.go(Screen.Apps) }
        Way("Android's own storage screen", "Settings › Storage shows the split between apps, photos, system and the rest, and has its own “Free up space”.",
            "", "Open storage settings") { ask.open(Intent(Settings.ACTION_INTERNAL_STORAGE_SETTINGS), null) }
        if (isInstalled(ctx, "com.google.android.apps.photos")) Way("Remove photos that are already backed up", "Google Photos › your picture (top right) › Free up space on this device.",
            "Only removes photos and videos that are safely in your Google account.", "Open Google Photos") { launch("com.google.android.apps.photos", "Google Photos is not on this phone.") }
        if (isInstalled(ctx, "com.whatsapp")) Way("Let WhatsApp sort its own media", "WhatsApp › Settings › Storage and data › Manage storage.",
            "Lists items larger than 5 MB and things forwarded many times, chat by chat.", "Open WhatsApp") { launch("com.whatsapp", "WhatsApp is not on this phone.") }
        Way("Offline videos, music and maps", "Netflix, YouTube and Spotify: Downloads. Google Maps: your picture › Offline maps.",
            "Streaming downloads live inside each app, out of reach of any cleaner.", null) {}
        Way("Clear the browser's saved pages", "Chrome › ⋮ › Delete browsing data › Cached images and files.",
            "You stay signed in as long as “Cookies and site data” is left unticked.", null) {}
    }
}

@Composable
private fun Way(title: String, steps: String, note: String, action: String?, run: () -> Unit) {
    Panel(pad = 14.dp) {
        Expand(title) {
            Text(steps, style = MaterialTheme.typography.bodyMedium)
            if (note.isNotEmpty()) Muted(note)
            if (action != null) SoftButton(action, run, small = true, iconName = "open")
        }
    }
}

@Composable
private fun HowItDecides() {
    Panel(pad = 14.dp) {
        Expand("How does ARK Cleanup decide what to suggest?") {
            Muted("It follows a fixed set of rules, so the same files always get the same answer. Nothing is guessed and nothing leaves your phone.")
            Muted("• Safe to clean are scraps the phone rebuilds or no longer needs: gallery preview pictures, things already in Android's bin, downloads that never finished, watched statuses.")
            Muted("• Easy to get back are things one download restores or that exist twice: app installers, exact duplicate copies, Telegram downloads, older WhatsApp backups.")
            Muted("• Worth a look are things only you can judge: big videos, old screenshots, forgotten downloads, old chat media. They are never selected for you.")
            Muted("A duplicate is only called one when every byte matches, and one copy always stays. A file that changed after the check is left alone. Anything you mark Hide stays out of the suggestions from then on.")
            Muted("Similar photos are compared by what they show, not by their bytes: each photo is shrunk to a tiny grey picture and reduced to 64 light-and-dark points. You choose how many of those may differ (10% is 6 of the 64). Every photo in a group is within that of every other one, and the best shot of each group always stays. Nothing there is selected for you.")
            Muted("What you remove goes to ARK Cleanup's bin first and can be put back for 30 days, apart from plain scraps. What ARK Cleanup cannot see: other apps' private folders, which Android keeps to itself.")
        }
    }
}

@Composable
private fun Foot(state: AppState) {
    val t = LocalTones.current
    val ask = LocalAsk.current
    val freed = state.prefs.history.sumOf { it.freed + it.binned }
    Column(Modifier.fillMaxWidth().padding(top = 4.dp), horizontalAlignment = Alignment.CenterHorizontally, verticalArrangement = Arrangement.spacedBy(2.dp)) {
        Muted("Runs only on " + state.device.model + ". Nothing is uploaded.", small = true)
        if (state.items.isNotEmpty()) LinkButton("Share the full list (CSV)", {
            val uri = state.storage.exportFile("ark-cleanup-list.csv", toCsv(state.items))
            ask.open(Intent.createChooser(Intent(Intent.ACTION_SEND).setType("text/csv").putExtra(Intent.EXTRA_STREAM, uri).addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION), "Share the list"), null)
        })
        if (freed > 0) LinkButton("Freed so far: " + human(freed), { state.go(Screen.History) }, color = t.muted)
        HorizontalDivider(Modifier.padding(vertical = 6.dp), color = t.line)
        Muted("ARK Cleanup v" + BuildConfig.VERSION_NAME, small = true)
    }
}
