/* Everything the screens share: where ARK Cleanup looks, the running check and its result, what is
 * selected, and the one guarded way things get removed. Survives rotation; nothing here outlives
 * the app being closed except what Prefs and the bin write down.
 */
package co.immanuel.arkcleanup.ui

import android.app.Application
import android.net.Uri
import android.os.Build
import android.os.SystemClock
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateListOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.mutableStateSetOf
import androidx.compose.runtime.setValue
import androidx.core.content.pm.ShortcutManagerCompat
import androidx.core.net.toUri
import androidx.lifecycle.AndroidViewModel
import androidx.lifecycle.viewModelScope
import co.immanuel.arkcleanup.ArkCleanupApp
import co.immanuel.arkcleanup.core.BinEntry
import co.immanuel.arkcleanup.core.DirRec
import co.immanuel.arkcleanup.core.FileFolder
import co.immanuel.arkcleanup.core.FileRec
import co.immanuel.arkcleanup.core.Folder
import co.immanuel.arkcleanup.core.How
import co.immanuel.arkcleanup.core.Item
import co.immanuel.arkcleanup.core.KEPT_COPY
import co.immanuel.arkcleanup.core.KEPT_PHOTO
import co.immanuel.arkcleanup.core.Member
import co.immanuel.arkcleanup.core.MoveState
import co.immanuel.arkcleanup.core.SimGroup
import co.immanuel.arkcleanup.core.SimPhoto
import co.immanuel.arkcleanup.core.clampPct
import co.immanuel.arkcleanup.core.groupSimilar
import co.immanuel.arkcleanup.core.keeperRank
import co.immanuel.arkcleanup.core.similarCandidates
import co.immanuel.arkcleanup.core.RemoveResult
import co.immanuel.arkcleanup.core.Request
import co.immanuel.arkcleanup.core.Root
import co.immanuel.arkcleanup.core.SAMPLE_ID
import co.immanuel.arkcleanup.core.SAMPLE_NAME
import co.immanuel.arkcleanup.core.ScanOptions
import co.immanuel.arkcleanup.core.ScanResult
import co.immanuel.arkcleanup.core.Thresholds
import co.immanuel.arkcleanup.core.Totals
import co.immanuel.arkcleanup.core.buildSample
import co.immanuel.arkcleanup.core.copyTree
import co.immanuel.arkcleanup.core.freeName
import co.immanuel.arkcleanup.core.moveTree
import co.immanuel.arkcleanup.core.human
import co.immanuel.arkcleanup.core.live
import co.immanuel.arkcleanup.core.plural
import co.immanuel.arkcleanup.core.removeItems
import co.immanuel.arkcleanup.core.sampleThresholds
import co.immanuel.arkcleanup.core.scan
import co.immanuel.arkcleanup.core.totalsOf
import co.immanuel.arkcleanup.data.Device
import co.immanuel.arkcleanup.data.Fingerprints
import co.immanuel.arkcleanup.data.HistoryEntry
import co.immanuel.arkcleanup.data.LastCheck
import co.immanuel.arkcleanup.data.Notify
import co.immanuel.arkcleanup.data.PickedFolder
import co.immanuel.arkcleanup.data.SavedFolder
import co.immanuel.arkcleanup.data.Space
import co.immanuel.arkcleanup.data.Thumbs
import co.immanuel.arkcleanup.data.Volume
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.isActive
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.io.File
import java.io.IOException

sealed interface Screen {
    data object Clean : Screen
    data object Manage : Screen
    data object Care : Screen
    data object Access : Screen
    data class Tier(val tier: Int) : Screen
    data class Browse(val placeId: String, val path: List<String> = emptyList()) : Screen
    data class Find(val preset: String = "all") : Screen
    data object Duplicates : Screen
    data object Similar : Screen
    data object BinView : Screen
    data object Apps : Screen
    data object Hollow : Screen
    data object Settings : Screen
    data object About : Screen
    data object History : Screen
    data object Hidden : Screen
    data object Excluded : Screen
    data object Moved : Screen
    /** Back up by itself (ui/BackupScreen.kt), from its card on the first screen or its reminder. */
    data object Backup : Screen
}

enum class PlaceKind { VOLUME, FOLDER, PICKED, SAMPLE }

/** One line under "Where ARK Cleanup looks". */
class Place(
    val id: String, val name: String, val kind: PlaceKind,
    /** Null while ARK Cleanup is not allowed in. */
    val folder: Folder?, val on: Boolean, val note: String, val volume: Volume? = null, val thresholds: Thresholds? = null,
) {
    val ready: Boolean get() = folder != null
}

class ScanState(
    /** idle, running, done or error */
    val status: String = "idle", val phase: String = "", val files: Int = 0, val dirs: Int = 0, val bytes: Long = 0, val current: String = "",
    val seconds: Double = 0.0, val problems: Int = 0, val error: String = "", val sampleOnly: Boolean = false,
)

/** The search for similar photos: idle, running, done or error, and how far it got. */
class SimilarRun(val status: String = "idle", val done: Int = 0, val total: Int = 0, val failed: Int = 0, val current: String = "", val error: String = "")

/** Something waiting for the person's yes in the removal sheet. */
class RemovePlan(val requests: List<Request>, val fromSuggestions: Boolean, val warning: String = "")

class Message(val text: String, val action: String? = null, val onAction: (() -> Unit)? = null, val id: Long = System.nanoTime())

/**
 * A removal that is running or has just finished. It lives in the app's state rather than in the
 * sheet that shows it, so turning the phone or leaving the screen cannot cut it short half-way.
 */
class RemoveWork(val requests: List<Request>) {
    var done by mutableIntStateOf(0)
    var total by mutableIntStateOf(1)
    var name by mutableStateOf("")
    var out by mutableStateOf<RemoveResult?>(null)
    var failure by mutableStateOf("")
}

/** What the file browser is carrying: real files, and whether they move or are copied. */
class Clip(val files: List<File>, val move: Boolean)

sealed interface Stage {
    data class Wipe(val light: Boolean) : Stage
    data object Pixels : Stage
    data object Touch : Stage
}

class AppState(app: Application) : AndroidViewModel(app) {
    private val ctx: ArkCleanupApp get() = getApplication()
    val prefs = ctx.prefs
    val storage = ctx.storage
    val bin = ctx.bin
    val device = Device(ctx)

    // ------------------------------------------------------------------ moving between screens

    val stack = mutableStateListOf<Screen>(Screen.Clean)
    val screen: Screen get() = stack.last()
    val tab: Screen get() = stack.first()

    fun tab(s: Screen) { stack.clear(); stack.add(s) }
    fun go(s: Screen) { if (stack.last() != s) stack.add(s) }
    val canGoBack: Boolean get() = stack.size > 1 || stack.first() != Screen.Clean
    fun back() { if (stack.size > 1) stack.removeAt(stack.lastIndex) else if (stack.first() != Screen.Clean) tab(Screen.Clean) }

    var message by mutableStateOf<Message?>(null)
    fun say(text: String, action: String? = null, onAction: (() -> Unit)? = null) { message = Message(text, action, onAction) }

    var stage by mutableStateOf<Stage?>(null)
    /** How many bottom sheets are open. A message said meanwhile must appear above them. */
    var sheets by mutableIntStateOf(0)
    /** True while ARK Cleanup is the app on screen; a finished check only notifies when it is not. */
    var foreground = true

    // ------------------------------------------------------------------ the places ARK Cleanup looks

    var places by mutableStateOf(emptyList<Place>())
        private set
    var space by mutableStateOf(Space(0, 0))
        private set
    var allFiles by mutableStateOf(false)
        private set
    var busy by mutableStateOf("")
        private set
    private var picked: PickedFolder? = null

    fun refreshPlaces() {
        allFiles = storage.hasAllFiles()
        space = storage.phoneSpace()
        val off = prefs.offPlaces
        val list = ArrayList<Place>()
        for (v in storage.volumes()) {
            if (!allFiles && !storage.canAskAllFiles) continue   // a place this build can never be let into is not offered
            val readable = allFiles && v.dir.canRead()
            val note = if (!readable) "ARK Cleanup is not allowed in yet" else human(v.total - v.free) + " used of " + human(v.total)
            list.add(Place(v.id, v.name, PlaceKind.VOLUME, if (readable) FileFolder(v.dir, v.name) else null, v.id !in off, note, v))
        }
        for (f in prefs.folders) {
            val uri = f.uri.toUri()
            val folder = if (storage.stillGranted(uri)) try { storage.folderOf(uri, f.name) } catch (e: Exception) { null } else null
            val note = when {
                folder == null -> "Android no longer lets ARK Cleanup in. Take it off the list and add it again."
                !folder.writable -> "Look only: Android gave view access"
                folder is FileFolder -> "A folder you added"
                else -> "A folder you added · removals here are final"
            }
            list.add(Place(f.id, f.name, PlaceKind.FOLDER, folder, f.id !in off, note))
        }
        picked?.let { list.add(Place("picked", "Picked files", PlaceKind.PICKED, it, true, plural(it.count, "file") + " you picked")) }
        val sampleDir = File(ctx.filesDir, "sample")
        if (sampleDir.isDirectory) {
            list.add(Place(SAMPLE_ID, SAMPLE_NAME, PlaceKind.SAMPLE, FileFolder(sampleDir, SAMPLE_NAME), SAMPLE_ID !in off, "Pretend files for trying things out", thresholds = sampleThresholds(prefs.thresholds())))
        }
        places = list
    }

    fun place(id: String): Place? = places.firstOrNull { it.id == id }
    val readyPlaces: List<Place> get() = places.filter { it.ready && it.on }

    fun addFolder(uri: Uri) {
        try { storage.keepGrant(uri) } catch (e: Exception) { say("Android did not keep that folder open for ARK Cleanup."); return }
        if (prefs.folders.any { it.uri == uri.toString() }) { say("That folder is already on the list."); return }
        val name = storage.nameOf(uri)
        prefs.folders = prefs.folders + SavedFolder("f" + java.lang.Long.toString(System.currentTimeMillis(), 36), uri.toString(), name)
        resetScan()
        refreshPlaces()
        say("Added “$name”. Add another, or start checking.")
    }

    fun addPicked(uris: List<Uri>) {
        if (uris.isEmpty()) return
        val folder = PickedFolder(ctx, uris)
        if (folder.count == 0) { say("Those files could not be read."); return }
        picked = folder
        resetScan()
        refreshPlaces()
        startScan()
    }

    fun addSample() {
        if (busy.isNotEmpty()) return
        busy = "Making the sample files…"
        viewModelScope.launch {
            try {
                withContext(Dispatchers.IO) { buildSample(File(ctx.filesDir, "sample"), System.currentTimeMillis()) { seed, png -> Thumbs.samplePicture(seed, png) } }
                prefs.offPlaces = prefs.offPlaces - SAMPLE_ID
                resetScan()
                refreshPlaces()
                busy = ""
                startScan()
            } catch (e: Exception) {
                busy = ""
                say("The sample files could not be made: " + (e.message ?: e.toString()))
            }
        }
    }

    fun removePlace(id: String) {
        val p = place(id) ?: return
        when (p.kind) {
            PlaceKind.FOLDER -> { prefs.folders.firstOrNull { it.id == id }?.let { storage.dropGrant(it.uri.toUri()) }; prefs.folders = prefs.folders.filter { it.id != id } }
            PlaceKind.SAMPLE -> FileFolder.deleteTree(File(ctx.filesDir, "sample"))
            PlaceKind.PICKED -> picked = null
            PlaceKind.VOLUME -> return
        }
        prefs.offPlaces = prefs.offPlaces - id
        resetScan()
        refreshPlaces()
        say(if (p.kind == PlaceKind.SAMPLE) "Sample files removed." else "Taken off the list. Nothing on the phone was touched.")
    }

    fun switchPlace(id: String, on: Boolean) {
        prefs.offPlaces = if (on) prefs.offPlaces - id else prefs.offPlaces + id
        resetScan()
        refreshPlaces()
    }

    // ------------------------------------------------------------------ checking

    var scan by mutableStateOf(ScanState())
        private set
    var result by mutableStateOf<ScanResult?>(null)
        private set
    /** Bumped whenever an item's state changes (removed, hidden, restored), so lists redraw. */
    var rev by mutableIntStateOf(0)
        private set
    /** Files were changed through the file browser since the check, so its lists may be out of date. */
    var stale by mutableStateOf(false)
    val selected = mutableStateSetOf<String>()
    private var job: Job? = null
    /** Identifies the check that is allowed to report progress; a stopped check's late reports are dropped. */
    private var scanToken: Any? = null
    private var itemsById: Map<String, Item> = emptyMap()
    private var dirsById: Map<String, DirRec> = emptyMap()

    val items: List<Item> get() = result?.items ?: emptyList()
    fun item(id: String): Item? = itemsById[id]
    fun totals(): Totals { rev; return totalsOf(items) }
    fun tierItems(tier: Int, withHidden: Boolean): List<Item> { rev; return items.filter { it.tier == tier && live(it) && (withHidden || !it.keep) } }
    fun selectedItems(): List<Item> { rev; return items.filter { it.id in selected && live(it) && !it.keep } }
    fun dir(id: String): DirRec? = dirsById[id]

    // The storage split of the current check. Kept here so that opening the Manage tab again shows it at
    // once, instead of drawing the card empty and then growing it under the person's finger.
    private var sharesFor: Pair<ScanResult, Int>? = null
    private var sharesKept: List<KindShare>? = null
    fun keptShares(res: ScanResult?): List<KindShare>? = if (res != null && sharesFor == (res to rev)) sharesKept else null
    fun keepShares(res: ScanResult, atRev: Int, value: List<KindShare>) { sharesFor = res to atRev; sharesKept = value }

    fun resetScan() {
        sharesFor = null
        sharesKept = null
        simToken = null
        simJob?.cancel()
        simJob = null
        regroupJob?.cancel()
        simRun = SimilarRun()
        simGroups = emptyList()
        simPicked.clear()
        simPrints = null
        scanToken = null
        job?.cancel()
        job = null
        scan = ScanState()
        result = null
        itemsById = emptyMap()
        dirsById = emptyMap()
        selected.clear()
        stale = false
        rev++
    }

    fun startScan() {
        if (scan.status == "running") return
        refreshPlaces()
        val ready = readyPlaces
        if (ready.isEmpty()) return
        resetScan()
        val roots = ready.map { Root(it.id, it.name, it.folder!!, it.thresholds, it.kind == PlaceKind.SAMPLE) }
        val options = Triple(prefs.thresholds(), prefs.keep, prefs.excluded.keys + storage.ownFolders())
        val sampleOnly = ready.all { it.kind == PlaceKind.SAMPLE }
        val token = Any()
        scanToken = token
        scan = ScanState("running", "Opening folders")
        val t0 = SystemClock.elapsedRealtime()
        val mine = viewModelScope.launch {
            try {
                var last = 0L
                val res = withContext(Dispatchers.IO) {
                    scan(roots, ScanOptions(options.first, System.currentTimeMillis(), options.second, options.third, check = { ensureActive() }, onProgress = { p ->
                        val now = SystemClock.elapsedRealtime()
                        if (now - last > 120 && scanToken === token) { last = now; scan = ScanState("running", p.phase, p.files, p.dirs, p.bytes, p.current) }
                    }))
                }
                ensureActive()
                if (scanToken !== token) return@launch
                itemsById = res.items.associateBy { it.id }
                dirsById = res.dirs.associateBy { it.id }
                result = res
                val t = res.totals
                scan = ScanState("done", files = res.stats.files, dirs = res.stats.dirs, bytes = res.stats.bytes, seconds = (SystemClock.elapsedRealtime() - t0) / 1000.0,
                    problems = res.stats.errors.size + res.stats.roots.count { it.error.isNotEmpty() }, sampleOnly = sampleOnly)
                if (!sampleOnly) prefs.last = LastCheck(System.currentTimeMillis(), t.all.size, t.all.count, res.stats.bytes, res.stats.files)
                rev++
                if (prefs.notifyWhenDone && !foreground) Notify.checkDone(ctx, t.all.size)
            } catch (e: CancellationException) {
                throw e
            } catch (e: OutOfMemoryError) {
                if (scanToken === token) scan = ScanState("error", error = "There are more files here than ARK Cleanup can hold in memory at once. Switch a place off under “Where ARK Cleanup looks” and check again.")
            } catch (e: Exception) {
                if (scanToken === token) scan = ScanState("error", error = e.message ?: e.toString())
            }
        }
        job = mine
    }

    fun stopScan() {
        scanToken = null
        job?.cancel()
        job = null
        scan = ScanState()
        say("Stopped. Nothing was changed.")
    }

    fun setKeep(it: Item, keep: Boolean) {
        it.keep = keep
        if (keep) { prefs.keep = prefs.keep + it.key; selected.remove(it.id) } else prefs.keep = prefs.keep - it.key
        rev++
        say(if (keep) "Hidden. ARK Cleanup will not suggest it again." else "Back in the list.")
    }

    fun unhide(key: String) {
        prefs.keep = prefs.keep - key
        items.filter { it.key == key }.forEach { it.keep = false }
        rev++
    }

    // ------------------------------------------------------------------ similar photos

    var simRun by mutableStateOf(SimilarRun())
        private set
    /** Groups of look-alikes at the person's chosen variation, most alike first. */
    var simGroups by mutableStateOf<List<SimGroup>>(emptyList())
        private set
    /** Photos picked to go, by FileRec id. */
    val simPicked = mutableStateSetOf<String>()
    private var simPrints: Map<String, String>? = null
    private var simJob: Job? = null
    private var simToken: Any? = null
    private var regroupJob: Job? = null

    /** The photos of the check a search compares: pictures, one per exact duplicate group, not removed since. */
    fun simPhotos(): List<FileRec> { rev; return result?.let { similarCandidates(it) } ?: emptyList() }

    /** Draws a fingerprint of every photo not seen before (the rest are remembered), then groups them. */
    fun searchSimilar() {
        val res = result ?: return
        if (simRun.status == "running" || scan.status != "done") return
        val photos = similarCandidates(res)
        if (photos.size < 2) return
        val token = Any()
        simToken = token
        simRun = SimilarRun("running", 0, photos.size)
        simJob = viewModelScope.launch {
            try {
                var last = 0L
                val out = Fingerprints.all(ctx, photos) { done, total, current ->
                    val now = SystemClock.elapsedRealtime()
                    if (simToken === token && (now - last > 120 || done == total)) { last = now; simRun = SimilarRun("running", done, total, current = current) }
                }
                if (simToken !== token) return@launch
                simPrints = out.prints
                simRun = SimilarRun("done", photos.size, photos.size, failed = out.failed)
                regroupNow()
            } catch (e: CancellationException) {
                throw e
            } catch (e: Exception) {
                if (simToken === token) simRun = SimilarRun("error", error = e.message ?: e.toString())
            }
        }
    }

    fun stopSimilar() {
        simToken = null
        simJob?.cancel()
        simJob = null
        simRun = SimilarRun()
        say("Stopped. The photos looked at so far are remembered for next time.")
    }

    /** Groups again from the fingerprints already made: moving the slider costs no drawing. */
    private fun regroupNow() {
        val res = result ?: return
        val prints = simPrints ?: return
        val pct = prefs.similarPct
        val window = prefs.similarWindow
        regroupJob?.cancel()
        regroupJob = viewModelScope.launch {
            val groups = withContext(Dispatchers.Default) {
                val photos = similarCandidates(res).mapNotNull { r -> prints[r.id]?.let { SimPhoto(r.id, r.name, it, r.size, r.mtime, keeperRank(r.dir.segs, r.name), r) } }
                groupSimilar(photos, pct, window)
            }
            if (result !== res) return@launch
            simGroups = groups
            // A pick lasts while its photo is in a group, and never for every photo of one.
            val inGroups = groups.flatMapTo(HashSet()) { g -> g.members.map { it.photo.id } }
            simPicked.retainAll(inGroups)
            for (g in groups) if (g.members.all { it.photo.id in simPicked }) simPicked.remove(g.members[0].photo.id)
        }
    }

    fun setSimilarPct(pct: Int) {
        val p = clampPct(pct)
        if (p == prefs.similarPct) return
        prefs.similarPct = p
        if (simRun.status == "done") regroupNow()
    }

    fun setSimilarWindow(ms: Long) {
        prefs.similarWindow = ms
        if (simRun.status == "done") regroupNow()
    }

    /** Picks or unpicks a photo, but never every photo of one group. False when it was refused. */
    fun simPick(id: String, on: Boolean): Boolean {
        val g = simGroups.firstOrNull { gr -> gr.members.any { it.photo.id == id } } ?: return false
        if (!on) { simPicked.remove(id); return true }
        if (g.members.all { it.photo.id == id || it.photo.id in simPicked }) { say("One photo of each group always stays. Untick another one first."); return false }
        simPicked.add(id)
        return true
    }

    /** Picks every photo of the group but its best shot (and none ARK Cleanup may only look at). */
    fun simPickOthers(g: SimGroup) {
        simPicked.remove(g.members[0].photo.id)
        for (m in g.members.drop(1)) if (m.photo.rec?.dir?.folder?.writable == true) simPicked.add(m.photo.id)
    }

    /** Every look-alike group keeps one photo, whatever is picked: the remover is told the groups, best shot first. */
    private fun similarGuard(): Map<String, List<Member>> = simGroups.associate { g ->
        "similar:" + g.key to g.members.mapNotNull { m -> m.photo.rec?.let { r -> Member(r.id, r.path, r.name, r.size, r.mtime, r.dir.folder, r.entry, r) } }
    }

    fun exclude(folder: Folder, shown: String) {
        prefs.excluded = prefs.excluded + (folder.location to shown)
        if (result != null) stale = true
        say("ARK Cleanup will not look in “$shown” from the next check on.")
    }

    // ------------------------------------------------------------------ removing

    var plan by mutableStateOf<RemovePlan?>(null)
    var work by mutableStateOf<RemoveWork?>(null)
        private set
    /** Files cut or copied in the file browser, waiting to be pasted. */
    var clip by mutableStateOf<Clip?>(null)
    var binRev by mutableIntStateOf(0)

    fun askRemove(requests: List<Request>, fromSuggestions: Boolean, warning: String = "") {
        if (requests.isNotEmpty()) plan = RemovePlan(requests, fromSuggestions, warning)
    }

    /** Starts the removal the person just confirmed. The sheet shows `work` as it goes. */
    fun startRemove(requests: List<Request>, forever: Boolean) {
        if (work?.let { it.out == null && it.failure.isEmpty() } == true) return   // one at a time
        val w = RemoveWork(requests)
        work = w
        viewModelScope.launch {
            try { w.out = remove(requests, forever) { done, total, name -> w.done = done; w.total = total; w.name = name } }
            catch (e: CancellationException) { throw e }
            catch (e: Exception) { w.failure = e.message ?: e.toString() }
        }
    }

    /** Closes the removal sheet. Not possible while a removal is running. */
    fun closePlan() {
        if (work?.let { it.out == null && it.failure.isEmpty() } == true) return
        plan = null
        work = null
    }

    // ------------------------------------------------------------------ moving to a drive (MoveSheet.kt)

    val runner = ctx.runner
    /** The move sheet, while it is open: setting up a move, or watching the one under way. */
    var moveFlow by mutableStateOf<MoveFlow?>(null)
    /** The move under way or just finished, read from the engine a few times a second while the sheet is open. */
    var moveState by mutableStateOf<MoveState?>(null)
        private set
    /** The things in the move under way, by id. They stay out of the lists until it ends (SPEC.md). */
    private val moving = HashMap<String, Request>()
    private val movedIds = HashSet<String>()
    var movedRev by mutableIntStateOf(0)

    /** "Move to a drive" for the things the person picked. With a move already under way, shows that one instead. */
    fun askMove(requests: List<Request>) {
        if (requests.isEmpty()) return
        plan = null
        val busy = runner.mover.job?.let { !it.closed && it.status !in setOf("done", "stopped", "failed") } == true
        moveFlow = MoveFlow(this, if (busy) null else requests)
        if (busy) say("A move is already under way. It finishes first.")
    }

    /** Shows the move under way (from the notification, or from Manage). */
    fun openMove() { if (runner.mover.job != null) moveFlow = MoveFlow(this, null) }

    fun closeMove() {
        val was = moveFlow
        moveFlow = null
        // A finished move is put away when its own sheet closes; the sheet that chose a drive for the backup or for
        // Bring everything back leaves it for the person to see.
        if ((was == null || was.purpose == "move") && moveState?.finished == true) { runner.mover.close(); moveState = null; moving.clear() }
    }

    /** Back up by itself: the screen, its card on the first screen, and what they do (ui/BackupScreen.kt). */
    val backupUi: BackupUi by lazy { BackupUi(this) }

    /** While a move runs its items leave the lists and the totals, so nobody removes them twice (SPEC.md). */
    internal fun moveStarted(requests: List<Request>) {
        moving.clear()
        movedIds.clear()
        for (r in requests) {
            moving[r.id] = r
            itemsById[r.id]?.let { if (live(it)) it.status = "moving" }
            markGone(r, true)
        }
        selected.removeAll(requests.map { it.id }.toSet())
        rev++
        runner.start()
    }

    /** Every file of one picked thing is on the drive and gone from the phone. */
    private fun itemMoved(id: String) {
        val r = moving[id] ?: return
        movedIds.add(id)
        itemsById[id]?.let { it.status = "removed"; it.note = "" }
        if (result != null && r.isDir) stale = true
        space = storage.phoneSpace()
        rev++
        movedRev++
    }

    /** The move ended: what stayed on the phone (failed, skipped, stopped) comes back into the lists. */
    private fun moveEnded() {
        for ((id, r) in moving) if (id !in movedIds) {
            itemsById[id]?.let { if (it.status == "moving") it.status = "" }
            markGone(r, false)
        }
        moving.clear()
        movedIds.clear()
        filesChanged()
        movedRev++
    }

    init {
        runner.onItemMoved = { id -> viewModelScope.launch { itemMoved(id) } }
        // A move left interrupted (ARK Cleanup was closed, or the drive wants its password again): offer Carry on or Stop.
        runner.mover.job?.let { if (it.status == "paused" && (it.interrupted || it.signIn)) moveFlow = MoveFlow(this, null) }
        viewModelScope.launch {
            var wasOpen = false
            while (true) {
                delay(if (moveFlow != null || wasOpen) 500 else 3000)
                val st = runner.state()
                moveState = st
                val open = st != null && !st.finished
                if (wasOpen && !open) moveEnded()
                wasOpen = open
            }
        }
    }

    /** Removes what was asked, behind the guards in Remover.kt. Scraps skip the bin when the setting says so. */
    private suspend fun remove(requests: List<Request>, forever: Boolean, onProgress: (done: Int, total: Int, name: String) -> Unit): RemoveResult {
        val skipScraps = prefs.scrapsSkipBin
        val groups = (result?.groups ?: emptyMap()) + similarGuard()
        val out = withContext(Dispatchers.IO) {
            removeItems(requests, groups, bin, { r -> if (forever || r.hollow || (skipScraps && r.tier == 1)) How.FOREVER else How.BIN },
                check = { isActive }, onProgress = { done, total, r -> onProgress(done, total, r.name) },
                keptNote = { gkey -> if (gkey.startsWith("similar:")) KEPT_PHOTO else KEPT_COPY })
        }
        apply(requests, out)
        return out
    }

    private fun apply(requests: List<Request>, out: RemoveResult) {
        val byId = requests.associateBy { it.id }
        val changed = ArrayList<String>()
        for (o in out.results) {
            val r = byId[o.id] ?: continue
            val item = itemsById[o.id]
            selected.remove(o.id)
            if (o.ok) simPicked.remove(o.id)
            if (item != null) {
                item.note = ""
                if (o.ok) item.status = if (o.binId.isNotEmpty()) "binned" else "removed"
                else if (o.kept) item.note = o.error
                else item.status = "error: " + o.error
            }
            if (!o.ok) continue
            markGone(r, true)
            r.folder.file(r.entry)?.let { changed.add(it.absolutePath) }
        }
        if (out.removed > 0 && requests.any { !it.id.startsWith("$SAMPLE_ID:") }) {
            prefs.history = prefs.history + HistoryEntry(System.currentTimeMillis(), out.freed, out.binned, out.removed)
        }
        // A whole folder removed by hand takes files with it that the index still lists.
        if (result != null && out.results.any { o -> o.ok && byId[o.id]?.let { it.isDir && it.tier == 0 && !it.hollow } == true }) stale = true
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.R) storage.rescan(changed)
        space = storage.phoneSpace()
        rev++
        binRev++
        if (simRun.status == "done") regroupNow()
    }

    /** Keeps the index behind the Manage screens in step with what was just removed or put back. */
    private fun markGone(r: Request, gone: Boolean) {
        val res = result ?: return
        val cut = r.id.lastIndexOf('/')
        if (r.hollow) { dirsById[r.id]?.gone = gone; return }
        val rec = findRec(res, r)
        if (rec != null && rec.gone != gone) rec.gone = gone
        var d: DirRec? = if (cut > 0) dirsById[r.id.substring(0, cut)] else null
        val sign = if (gone) -1 else 1
        while (d != null) { d.bytes = (d.bytes + sign * r.size).coerceAtLeast(0); d.files = (d.files + sign * r.files).coerceAtLeast(0); d = d.parent }
    }

    private fun findRec(res: ScanResult, r: Request): FileRec? {
        if (r.isDir) return null
        val files = res.files
        var lo = 0; var hi = files.size - 1
        while (lo <= hi) {
            val mid = (lo + hi) ushr 1
            val c = files[mid].path.compareTo(r.path)
            if (c < 0) lo = mid + 1 else if (c > 0) hi = mid - 1 else {
                // The same path can appear once per place; step to the one this request came from.
                var i = mid
                while (i > 0 && files[i - 1].path == r.path) i--
                while (i < files.size && files[i].path == r.path) { if (files[i].id == r.id) return files[i]; i++ }
                return null
            }
        }
        return null
    }

    /** Puts back what a removal just sent to the bin. */
    fun undo(requests: List<Request>, out: RemoveResult) {
        viewModelScope.launch {
            val byId = requests.associateBy { it.id }
            var back = 0
            val paths = ArrayList<String>()
            withContext(Dispatchers.IO) {
                for (o in out.results) {
                    if (o.binId.isEmpty()) continue
                    try { paths.add(bin.restore(o.binId).absolutePath); back++ } catch (e: Exception) { continue }
                    val r = byId[o.id] ?: continue
                    itemsById[o.id]?.let { it.status = ""; it.note = "" }
                    markGone(r, false)
                }
            }
            storage.rescan(paths)
            space = storage.phoneSpace()
            rev++
            binRev++
            if (simRun.status == "done") regroupNow()
            say(if (back > 0) plural(back, "item") + " put back where " + (if (back == 1) "it was." else "they were.") else "Nothing could be put back.")
        }
    }

    /** After something left the bin again: an item of the current check that matches comes back into its list. */
    fun restored(shown: String, file: File) {
        storage.rescan(listOf(file.absolutePath))
        val hit = items.firstOrNull { it.path == shown && it.status == "binned" }
        if (hit != null && file.name == hit.name) { hit.status = ""; markGone(Request(hit.id, hit.path, hit.name, hit.isDir, hit.size, hit.mtime, hit.tier, hit.label, hit.files, hit.folder, hit.entry), false) }
        else if (result != null) stale = true
        space = storage.phoneSpace()
        rev++
        binRev++
        if (simRun.status == "done") regroupNow()
    }

    var binBusy by mutableStateOf(false)
        private set

    fun binRestore(e: BinEntry) {
        if (binBusy) return
        binBusy = true
        viewModelScope.launch {
            try {
                val f = withContext(Dispatchers.IO) { bin.restore(e.id) }
                restored(e.shown, f)
                say("Put back: " + f.name)
            } catch (x: Exception) {
                say("It could not be put back: " + (x.message ?: x.toString()))
                binRev++
            }
            binBusy = false
        }
    }

    fun binPurge(list: List<BinEntry>) {
        if (binBusy) return
        binBusy = true
        viewModelScope.launch {
            var freed = 0L
            withContext(Dispatchers.IO) { for (e in list) try { freed += bin.purge(e.id) } catch (x: Exception) { /* stays in the bin */ } }
            space = storage.phoneSpace()
            binRev++
            binBusy = false
            say(if (freed > 0) human(freed) + " freed." else "Nothing was deleted.")
        }
    }

    // ------------------------------------------------------------------ moving and copying (the file browser)

    /** "Moving…" or "Copying…" while a paste runs. */
    var pasting by mutableStateOf("")
        private set

    fun paste(dest: File) {
        val c = clip ?: return
        if (pasting.isNotEmpty()) return
        pasting = if (c.move) "Moving…" else "Copying…"
        viewModelScope.launch {
            var ok = 0
            val problems = ArrayList<String>()
            val touched = ArrayList<String>()
            withContext(Dispatchers.IO) {
                for (src in c.files) {
                    try {
                        if (!src.exists()) throw IOException("it is no longer there")
                        if (dest.absolutePath == src.absolutePath || dest.absolutePath.startsWith(src.absolutePath + File.separator)) throw IOException("a folder cannot go inside itself")
                        if (c.move && src.parentFile?.absolutePath == dest.absolutePath) throw IOException("it is already here")
                        val target = File(dest, freeName(dest, src.name))
                        if (c.move) moveTree(src, target) else copyTree(src, target)
                        touched.add(src.absolutePath); touched.add(target.absolutePath)
                        ok++
                    } catch (x: Exception) { problems.add(src.name + ": " + (x.message ?: "it could not be " + (if (c.move) "moved" else "copied"))) }
                }
            }
            pasting = ""
            clip = null
            filesChanged(touched)
            say(if (problems.isEmpty()) plural(ok, "item") + (if (c.move) " moved here." else " copied here.") else plural(ok, "item") + " done; " + problems.first())
        }
    }

    /** Files changed outside the suggestion lists (the file browser). */
    fun filesChanged(paths: List<String> = emptyList()) {
        if (result != null) stale = true
        storage.rescan(paths)
        space = storage.phoneSpace()
        rev++
    }

    // ------------------------------------------------------------------ shortcuts and notifications

    fun handle(go: String?) {
        if (go == "scan" || go == "manage" || go == "care") ShortcutManagerCompat.reportShortcutUsed(ctx, go)   // lets the launcher rank the shortcuts by use
        when (go) {
            "scan" -> { tab(Screen.Clean); if (scan.status != "running" && readyPlaces.isNotEmpty()) startScan() }
            "clean" -> tab(Screen.Clean)
            "manage" -> tab(Screen.Manage)
            "care" -> tab(Screen.Care)
            "access" -> tab(Screen.Access)
            "move" -> openMove()
            // The backup's reminder and its notification while it copies: the backup screen, above the first screen with its card.
            "backup" -> { tab(Screen.Clean); go(Screen.Backup) }
        }
        Notify.cancelDone(ctx)
    }

    // Last on purpose: this starts work on another thread, and every field above must exist before it does.
    init {
        refreshPlaces()
        viewModelScope.launch {
            withContext(Dispatchers.IO) {
                try { bin.reconcile(System.currentTimeMillis()); bin.purgeOlderThan(System.currentTimeMillis() - prefs.binDays * 86400000L) } catch (e: Exception) { /* the daily visit tries again */ }
            }
            binRev++
        }
    }
}
