/* ARK Cleanup for Android: Back up by itself, Make room by itself and Bring everything back (move-spec/SPEC.md, the
 * sections of those names).
 *
 * A backup is a move whose originals stay: the same journal, 4 MiB chunks and check (Mover.kt, mode "backup"), with each
 * file recorded in the drive's index as "kept". It works in short turns. A turn that is cut (the time is up, the app is
 * closed, the phone restarts, the drive or the Wi-Fi goes) leaves its journal, and the next turn carries on from the
 * last checked chunk with no tap. A move started by hand takes over at once; while a move runs, a backup waits.
 *
 * Make room removes an original only after looking at its copy on the drive again. Bring everything back needs only the
 * drive: it reads each device folder's index and copies the files back, checked by SHA-256, never over anything.
 *
 * Pure Kotlin: the JVM tests run all of it against a temp folder. The phone supplies the conditions (charger, battery,
 * Wi-Fi), the destinations and the schedule (data/BackupWork.kt).
 */
package co.immanuel.arkcleanup.core

import org.json.JSONArray
import org.json.JSONObject
import java.io.File
import java.io.FileOutputStream
import java.io.IOException
import java.io.RandomAccessFile
import java.security.MessageDigest
import java.util.UUID

// ------------------------------------------------------------------------------------------------ backup.json

/** backup.json: the settings and the last result. Keys this app does not know stay as they are. */
class BackupSettings(val o: JSONObject) {
    var on: Boolean get() = o.optBoolean("on", false); set(v) { o.put("on", v) }
    var driveId: String get() = o.optString("driveId", ""); set(v) { o.put("driveId", v) }
    var folders: List<String>
        get() = o.optJSONArray("folders")?.let { a -> (0 until a.length()).map { a.optString(it) }.filter { it.isNotEmpty() } } ?: emptyList()
        set(v) { o.put("folders", JSONArray(v)) }
    /**
     * Folders of your own (SPEC.md "Folders of your own"): each is also in `folders` while it is ticked. Entries that
     * are not sound (no absolute path, a target that cannot be used, a path twice) are left out.
     */
    var added: List<AddedFolder>
        get() {
            val a = o.optJSONArray("added") ?: return emptyList()
            val seen = HashSet<String>()
            return (0 until a.length()).mapNotNull { a.optJSONObject(it) }.mapNotNull { j ->
                val path = j.opt("path") as? String
                val target = j.opt("target") as? String
                if (path == null || !path.startsWith("/") || target == null || MoveCore.targetProblem(target).isNotEmpty() || !seen.add(path.trimEnd('/'))) null
                else AddedFolder(path, target)
            }
        }
        set(v) { o.put("added", JSONArray(v.map { JSONObject().put("path", it.path).put("target", it.target) })) }
    /** "memories" (photos and videos) or "all". */
    var kinds: String get() = o.optString("kinds", "memories").let { if (it == "all") "all" else "memories" }; set(v) { o.put("kinds", v) }
    var onBattery: Boolean get() = o.optBoolean("onBattery", false); set(v) { o.put("onBattery", v) }
    var onMetered: Boolean get() = o.optBoolean("onMetered", false); set(v) { o.put("onMetered", v) }
    /** "never", "age", "tight" or "moved". */
    var room: String get() = o.optString("room", "never").let { if (it == "age" || it == "tight" || it == "moved") it else "never" }; set(v) { o.put("room", v) }
    /** Seconds since 1970; 0: never. */
    var lastTry: Long get() = o.optLong("lastTry", 0); set(v) { o.put("lastTry", v) }
    var lastOk: Long get() = o.optLong("lastOk", 0); set(v) { o.put("lastOk", v) }
    var failures: Int get() = o.optInt("failures", 0); set(v) { o.put("failures", v) }
    var wait: String get() = o.optString("wait", ""); set(v) { o.put("wait", v) }
    var safe: Int get() = o.optInt("safe", 0); set(v) { o.put("safe", v) }
    var waiting: Int get() = o.optInt("waiting", 0); set(v) { o.put("waiting", v) }
}

class BackupStore(private val file: File, private val defaultFolders: () -> List<String>) {
    @Synchronized fun load(): BackupSettings {
        val o = readJson(file) ?: JSONObject()
        if (!o.has("v")) o.put("v", 1)
        for ((k, d) in listOf("on" to false, "driveId" to "", "kinds" to "memories", "onBattery" to false, "onMetered" to false, "room" to "never",
            "lastTry" to 0, "lastOk" to 0, "failures" to 0, "wait" to "", "safe" to 0, "waiting" to 0)) if (!o.has(k)) o.put(k, d)
        if (o.optJSONArray("folders") == null) o.put("folders", JSONArray(defaultFolders()))
        return BackupSettings(o)
    }

    @Synchronized fun change(block: (BackupSettings) -> Unit): BackupSettings {
        val s = load()
        block(s)
        writeJson(file, s.o)
        return s
    }
}

// ------------------------------------------------------------------------------------------------ the index, read

private fun JSONObject.entries(): List<JSONObject> = optJSONArray("files")?.let { a -> (0 until a.length()).mapNotNull { a.optJSONObject(it) } } ?: emptyList()
private fun JSONObject.longOrNull(k: String): Long? = if (has(k) && !isNull(k)) optLong(k) else null
private fun JSONObject.stringOrNull(k: String): String? = if (has(k) && !isNull(k)) optString(k) else null
private fun hexOf(b: ByteArray): String = b.joinToString("") { "%02x".format(it) }

/** What one turn did. */
class Turn(
    /** Why it waits ("" when it does not): a code of MoveCore.autoText. */
    val wait: String = "",
    val copied: Int = 0,
    /** Files are still waiting and nothing stands in the way: the next turn can start at once. */
    val more: Boolean = false,
    val room: RoomResult = RoomResult(0, 0),
    /** False when another turn was running, or there was nothing to look at yet. */
    val ran: Boolean = true,
)

class RoomResult(val freed: Long, val count: Int)

/** What the backup screen shows. */
class BackupStatus(
    val running: Boolean, val done: Int, val total: Int, val wait: String, val safe: Int, val waiting: Int, val lastOk: Long,
    /** Making room: {roomDone} of {roomTotal}. */
    val rooming: Boolean = false, val roomDone: Int = 0, val roomTotal: Int = 0,
)

// ------------------------------------------------------------------------------------------------ back up by itself

class Backup(
    private val dir: File,
    private val sources: Sources,
    private val makeDest: (DriveRec) -> Dest,
    val drives: Drives,
    private val moved: MovedList,
    private val device: () -> String,
    /** A file's place below the storage volume, for remote_path (SPEC.md "relative"). */
    private val relative: (String) -> String,
    /** What the phone says now: charging, battery, saver, hot, online, metered. What the person allowed is added here. */
    private val conditions: (DriveRec) -> MoveCore.Auto = { MoveCore.Auto() },
    private val battery: () -> Pair<Int?, Boolean?> = { null to null },
    private val hot: () -> Boolean = { false },
    /** A move started by hand is running: a backup waits. */
    private val moveBusy: () -> Boolean = { false },
    /** Free and total bytes of the phone's storage. */
    private val space: () -> Pair<Long, Long> = { Long.MAX_VALUE to 0L },
    /** The tops of the storage volumes, the phone's own storage first: where a folder of the person's own may be. */
    private val tops: () -> List<String> = { emptyList() },
    /** Tells the phone's media index that a file is gone. */
    private val onRemoved: (String) -> Unit = {},
    private val now: () -> Long = System::currentTimeMillis,
    defaultFolders: () -> List<String> = { emptyList() },
    saveEveryMs: Long = 2000,
    /** Files per journal: a journal is rewritten every two seconds, so it stays small however many photos wait. */
    private val batch: Int = 100,
) {
    val store = BackupStore(File(dir, "backup.json"), defaultFolders)
    /** This device's index as the last turn left it, kept on the phone so Make room now can say what it would free. */
    private val cache = File(dir, "backup-index.json")
    private val lock = Object()
    @Volatile private var running = false
    @Volatile private var takeover = false
    @Volatile private var halted = false
    @Volatile private var manualNow = false
    @Volatile private var auto: Pair<DriveRec, BackupSettings>? = null
    @Volatile private var mayAt = 0L
    @Volatile private var mayNow = ""
    @Volatile private var doneNow = 0
    @Volatile private var totalNow = 0
    @Volatile private var rooming = false
    @Volatile private var roomDone = 0
    @Volatile private var roomTotal = 0
    /** What the last Make room freed (by itself or now), for the screen to say once. */
    @Volatile var lastRoom: RoomResult? = null

    val mover = Mover(dir, sources, makeDest, battery = battery, hot = hot, saveEveryMs = saveEveryMs, mode = "backup", sharedDrives = drives, sharedMoved = moved, yieldNow = ::mustYield)

    val isRunning: Boolean get() = running

    private fun mono(): Long = System.nanoTime() / 1_000_000L

    private fun may(drive: DriveRec, s: BackupSettings): String {
        val c = try { conditions(drive) } catch (e: Exception) { MoveCore.Auto() }
        return MoveCore.autoMayRun(MoveCore.Auto(c.charging, c.battery, c.saver, c.hot, c.online, c.metered, !drive.network, s.onBattery, s.onMetered))
    }

    /** SPEC.md: the app asks again at least every 30 s, and stops the run cleanly when the answer changes. */
    private fun mustYield(): Boolean {
        if (takeover || halted) return true
        val a = auto ?: return false
        if (manualNow) return false
        val t = mono()
        if (t - mayAt >= 30_000) { mayAt = t; mayNow = may(a.first, a.second) }
        return mayNow.isNotEmpty()
    }

    /** A move started by hand takes over: the backup stops after its current chunk, keeps its journal, and carries on at the next run. */
    fun takeOver(waitMs: Long = 20_000) {
        takeover = true
        mover.endStep()
        val end = mono() + waitMs
        synchronized(lock) { while (running && mono() < end) lock.wait(200) }
    }

    /** The schedule ends this turn (the charger was pulled, the Wi-Fi went, the app is closing): stop after the current chunk, keep the journal. */
    fun halt() {
        halted = true
        mover.endStep()
    }

    /**
     * Why an automatic run would wait right now ("" when nothing stands in its way), without touching the drive. The
     * screen shows this, so its status is never empty and never out of date.
     */
    fun look(): String {
        val s = store.load()
        if (!s.on) return ""
        val drive = drives.get(s.driveId) ?: return "wait_drive"
        if (moveBusy()) return "busy"
        return may(drive, s)
    }

    /**
     * Turn it on, off, or give it another drive. Turning it on (or another drive while it is on) starts afresh: the
     * caller queues a run at once, and until that run reports, the status says why it waits, never nothing.
     */
    fun configure(change: (BackupSettings) -> Unit): Boolean {
        val before = store.load()
        val after = store.change(change)
        val first = after.on && after.driveId.isNotEmpty() && (!before.on || before.driveId != after.driveId)
        if (first) {
            store.change { it.lastTry = 0; it.failures = 0; it.wait = "" }
            store.change { it.wait = look() }
        }
        return first
    }

    // -------------------------------------------------------------------------------------------- folders of your own

    /**
     * "" when the person may add this folder, else the code (OwnFolders.text has the words): OwnFolders.folderProblem,
     * a folder the list already has (the usual folders count, ticked or not), or a folder on the backup's own drive.
     */
    fun checkFolder(path: String, s: BackupSettings = store.load()): String {
        val p = OwnFolders.norm(path)
        val code = OwnFolders.folderProblem(p, tops())
        if (code.isNotEmpty()) return code
        val listed = OwnFolders.usual(tops().firstOrNull()) + s.folders + s.added.map { it.path }
        if (listed.any { OwnFolders.norm(it) == p }) return "listed"
        val root = driveRoot(null, drives.get(s.driveId))
        if (root != null) {
            val real = try { File(p).canonicalPath } catch (e: IOException) { p }
            if (real == root || real.startsWith(root.trimEnd('/') + "/")) return "on_drive"
        }
        return ""
    }

    /** Where an added folder goes unless the person types another name. */
    fun defaultTarget(path: String): String = OwnFolders.defaultTarget(path, relative)

    /** Adds a folder of the person's own, ticked at once, with the folder on the drive its files go to. Null: done. */
    fun addFolder(path: String, target: String?): Refusal? {
        synchronized(store) {
            val s = store.load()
            val p = OwnFolders.norm(path)
            val code = checkFolder(p, s)
            if (code.isNotEmpty()) return Refusal(code)
            val (t, no) = usable(target, p, s)
            if (no != null) return no
            store.change { it.added = it.added + AddedFolder(p, t); it.folders = it.folders.filter { f -> f != p } + p }
            return null
        }
    }

    /** Another folder on the drive for an added folder. What is already on the drive stays where it is. Null: done. */
    fun retarget(path: String, target: String?): Refusal? {
        synchronized(store) {
            val s = store.load()
            val p = OwnFolders.norm(path)
            if (s.added.none { it.path == p }) return Refusal("not_added")
            val (t, no) = usable(target, p, s)
            if (no != null) return no
            store.change { it.added = it.added.map { a -> if (a.path == p) a.copy(target = t) else a } }
            return null
        }
    }

    /** No longer backed up. Its copies stay on the drive, and Make room never touches its files again. */
    fun removeFolder(path: String) {
        val p = OwnFolders.norm(path)
        store.change { s -> s.added = s.added.filter { it.path != p }; s.folders = s.folders.filter { OwnFolders.norm(it) != p } }
    }

    private fun usable(text: String?, path: String, s: BackupSettings): Pair<String, Refusal?> {
        val target = MoveCore.cleanTarget(text)
        val code = MoveCore.targetProblem(target)
        if (code.isNotEmpty()) return "" to Refusal(code)
        val other = targetsInUse(s, path)[target.lowercase(java.util.Locale.ROOT)]
        if (other != null) return "" to Refusal("taken_target", relative(other.first), other.second)
        return target to null
    }

    /**
     * The folders on the drive that other folders of this backup already go to, ignoring case: target → (folder,
     * target). The usual folders keep their own (DCIM goes to DCIM), ticked or not.
     */
    private fun targetsInUse(s: BackupSettings, skip: String): Map<String, Pair<String, String>> {
        val mine = s.added.associate { it.path to it.target }
        val used = LinkedHashMap<String, Pair<String, String>>()
        for (f in OwnFolders.usual(tops().firstOrNull()) + s.folders) {
            if (f == skip || f in mine) continue
            val t = try { relative(f) } catch (e: Exception) { continue }
            used.putIfAbsent(t.lowercase(java.util.Locale.ROOT), f to t)
        }
        for ((f, t) in mine) if (f != skip) used.putIfAbsent(t.lowercase(java.util.Locale.ROOT), f to t)
        return used
    }

    fun status(): BackupStatus {
        val s = store.load()
        val j = mover.job
        val live = running && j != null
        return BackupStatus(live, if (live) doneNow + j!!.files.count { it.state == "done" } else 0, if (live) totalNow else 0, s.wait, s.safe, s.waiting, s.lastOk,
            rooming, roomDone, roomTotal)
    }

    /**
     * One turn (SPEC.md "A run"). `reason`: "periodic" (the hourly look), "new" (new photos or videos), "more" (the turn
     * before left files waiting), "first" (it was just turned on, or given another drive) or "manual" (Back up now: the
     * conditions are not asked, the battery pause still is).
     */
    fun turn(reason: String, untilMs: Long = Long.MAX_VALUE): Turn {
        synchronized(lock) {
            if (running) return Turn(ran = false)
            running = true
            takeover = false
            halted = false
        }
        try { return doTurn(reason, untilMs) } finally {
            auto = null
            running = false
            synchronized(lock) { lock.notifyAll() }
        }
    }

    private fun waits(code: String, failed: Boolean = false): Turn {
        val nowS = now() / 1000
        store.change { it.wait = code; if (failed) { it.failures = it.failures + 1; it.lastTry = nowS } }
        return Turn(wait = code)
    }

    private fun doTurn(reason: String, untilMs: Long): Turn {
        val manual = reason == "manual"
        val s = store.load()
        if (!manual && !s.on) return Turn(ran = false)
        val nowS = now() / 1000
        // The hourly look waits its hour; after a run that could not finish, every automatic turn waits out the back-off.
        if (!manual && reason != "first" && (reason == "periodic" || s.failures > 0) && !MoveCore.autoDue(nowS, s.lastTry.takeIf { it > 0 }, s.failures)) return Turn(wait = s.wait, ran = false)
        val drive = drives.get(s.driveId) ?: return waits("wait_drive")
        if (moveBusy()) return waits("busy")
        val why = if (manual) { val (pct, charging) = try { battery() } catch (e: Exception) { null to null }; if (MoveCore.shouldPause(pct, charging)) "paused_battery" else "" } else may(drive, s)
        if (why.isNotEmpty()) return waits(why)
        manualNow = manual
        mayAt = mono(); mayNow = ""
        auto = drive to s
        doneNow = 0; totalNow = 0

        val dev = device()
        val dest = makeDest(drive)
        var code = ""
        var failed = false
        var copied = 0
        var waiting = 0
        var room = RoomResult(0, 0)
        var idx: JSONObject? = null
        try {
            dest.connect()
            if (DriveCheck.readMarker(dest) != drive.id) return waits("wait_drive", failed = true)   // another drive at that place
            idx = readIndex(dest, dev)
            mover.job?.let { j -> if (j.drive.id != drive.id || j.device != dev) mover.dropJob() }
            val bad = HashSet<String>()
            while (true) {
                if (mover.job == null) {
                    val pick = pick(s, idx, dev, dest).filter { it.source !in bad }
                    waiting = pick.size
                    if (pick.isEmpty()) break
                    mover.beginBackup(drive, dev, pick.take(batch))
                } else waiting = maxOf(waiting, mover.job!!.files.count { it.state != "done" })
                val j = mover.job!!
                if (totalNow == 0) totalNow = waiting + j.files.count { it.state == "done" }
                val before = j.files.count { it.state == "done" }
                val status = mover.runWith(dest, idx, untilMs)
                val done = j.files.count { it.state == "done" }
                copied += done - before
                waiting = (waiting - (done - before)).coerceAtLeast(0)
                if (status != "done") {
                    code = j.error
                    if (code == "wait_drive" || code == "full" || code == "failed") failed = true
                    if (code == "failed") { code = ""; mover.dropJob() }
                    break
                }
                for (f in j.files) if (f.state != "done") { bad.add(f.source); if (f.state == "failed") failed = true }
                doneNow += done
                mover.dropJob()
            }
            // SPEC.md step 6: then Make room by itself, when it is on. Not from a turn that was cut short.
            if (code.isEmpty() && mover.job == null && !takeover && mono() < untilMs && s.room != "never") {
                room = makeRoom(dest, idx, dev, drive, s, s.room, untilMs) { mustYield() }
                if (room.count > 0) lastRoom = room
            }
        } catch (e: SignIn) {
            code = "sign_in"
        } catch (e: MoveError) {      // gone, not at home any more, a certificate that changed: all "Waiting for {drive}."
            code = "wait_drive"; failed = true
        } catch (e: IOException) {
            code = "wait_drive"; failed = true
        } finally {
            if (idx != null) try { writeJson(cache, idx) } catch (e: Exception) { }
            try { dest.close() } catch (e: Exception) { }
        }
        val cut = code.isEmpty() && mover.job != null          // the time was up, or the turn made way
        if (cut && takeover) code = "busy"
        else if (cut && halted) code = if (manual) "" else may(drive, s)       // the schedule ended the turn: say why, if there is a why
        else if (cut && mayNow.isNotEmpty()) code = mayNow
        val safe = idx?.entries()?.size
        val left = if (cut) maxOf(waiting, 1) else waiting
        store.change {
            it.lastTry = nowS
            if (failed) it.failures = it.failures + 1 else if (!cut && code.isEmpty()) { it.failures = 0; it.lastOk = nowS }
            it.wait = code
            if (safe != null) it.safe = safe
            it.waiting = left
        }
        return Turn(code, copied, more = cut && code.isEmpty() && !failed, room = room)
    }

    /** The files that still need a copy, newest first (backup_pick), as the journal wants them. */
    private fun pick(s: BackupSettings, idx: JSONObject, dev: String, dest: Dest): List<MoveFile> {
        val held = idx.entries().mapTo(HashSet()) { MoveCore.Held(it.stringOrNull("source"), it.longOrNull("size"), it.longOrNull("mtime")) }
        val own = (dest as? FolderDest)?.let { try { File(it.root, MoveCore.ROOT).canonicalPath } catch (e: IOException) { null } }
        val locals = LinkedHashMap<String, MoveCore.Local>()
        fun walk(d: File, depth: Int) {
            if (depth > 64) return
            if (own != null && try { d.canonicalPath == own } catch (e: IOException) { false }) return   // never the destination itself
            for (name in d.list() ?: return) {
                if (name.startsWith(".")) continue                       // hidden files and folders are never followed or copied
                val f = File(d, name)
                val e = FileFolder.entryOf(f) ?: continue                // a link is never followed
                if (e.isDir) walk(f, depth + 1) else locals[f.path] = MoveCore.Local(f.path, f.path, name, e.size, e.mtime)
            }
        }
        for (folder in s.folders) walk(File(folder), 0)
        return MoveCore.backupPick(locals.values.toList(), held, now(), s.kinds).map { id ->
            val l = locals.getValue(id)
            // A file in a ticked folder of the person's own goes to that folder's target (SPEC.md "relative").
            MoveFile(fileId(l.source), "", l.source, l.name, l.size, l.mtime, MoveCore.remotePath(dev, OwnFolders.relativeIn(l.source, s) ?: relative(l.source)))
        }
    }

    // -------------------------------------------------------------------------------------------- make room

    private class Cand(val key: String, val e: JSONObject, val source: String, val size: Long, val mtime: Long, val safe: Long)
    private class RoomStop : RuntimeException()

    /** The top of the drive when it is a folder on this phone (a USB drive): nothing on the drive itself is ever a candidate. */
    private fun driveRoot(dest: Dest?, drive: DriveRec?): String? =
        ((dest as? FolderDest)?.root ?: drive?.takeIf { it.kind == "folder" && it.path.isNotEmpty() }?.let { File(it.path) })?.let { try { it.canonicalPath } catch (e: IOException) { null } }

    /**
     * Is this a file the backup itself would copy today (SPEC.md "Make room by itself")? Inside a folder chosen for the
     * backup, of the chosen kinds, not hidden, not a link nor reached through one, not on the drive. Make room removes
     * nothing else, whatever the drive's index says.
     */
    internal fun wouldBackUp(source: String, s: BackupSettings, avoid: String?): Boolean {
        if (!source.startsWith("/") || source.split('/').drop(1).any { it.isEmpty() || it == "." || it == ".." }) return false
        val f = File(source)
        val e = FileFolder.entryOf(f) ?: return false
        if (e.isDir || java.nio.file.Files.isSymbolicLink(f.toPath())) return false
        if (s.kinds != "all" && !MoveCore.isMemory(f.name)) return false
        if (avoid != null) {
            val real = try { f.canonicalPath } catch (x: IOException) { return false }
            if (real == avoid || real.startsWith(avoid.trimEnd('/') + "/")) return false
        }
        for (folder in s.folders) {
            val top = folder.trimEnd('/')
            if (top.isEmpty() || !source.startsWith("$top/") || java.nio.file.Files.isSymbolicLink(File(top).toPath())) continue
            var at = File(top)
            val parts = source.substring(top.length + 1).split('/')
            var ok = true
            for ((k, part) in parts.withIndex()) {
                at = File(at, part)
                if (part.startsWith(".") || (k < parts.size - 1 && java.nio.file.Files.isSymbolicLink(at.toPath()))) { ok = false; break }
            }
            if (ok) return true
        }
        return false
    }

    /**
     * The candidates: index entries marked kept, with a sound `remote`, whose original is still on the phone with the
     * recorded size and date and is a file the backup would copy today. The index is a file on the drive: it may
     * point at such files, and can never choose anything else to remove.
     */
    private fun candidates(idx: JSONObject, s: BackupSettings, avoid: String?): List<Cand> = idx.entries().mapNotNull { e ->
        if (!e.optBoolean("kept", false) || !Restore.sound(e)) return@mapNotNull null
        val source = e.opt("source") as? String ?: return@mapNotNull null
        val st = try { if (source.startsWith("/")) sources.stat(source) else null } catch (x: Exception) { null } ?: return@mapNotNull null
        if (st.size != e.optLong("size", -1) || st.mtime != e.optLong("mtime", -1)) return@mapNotNull null
        if (!wouldBackUp(source, s, avoid)) return@mapNotNull null
        Cand(e.optString("remote") + "\u0000" + source, e, source, st.size, st.mtime, isoMs(e.optString("moved")))
    }

    /** What Make room now would free, as far as the last look at the drive's index knows: how many files, how many bytes. */
    fun roomPreview(): Pair<Int, Long> {
        val s = store.load()
        val list = candidates(readJson(cache) ?: return 0 to 0L, s, driveRoot(null, drives.get(s.driveId)))
        return list.size to list.sumOf { it.size }
    }

    /**
     * Is the copy on the drive, right now, the same file as the original? Nothing recorded is trusted for this.
     *  - A drive (plugged in, a shared folder, FTP): SHA-256 of the original, read now, against SHA-256 of the copy,
     *    read back whole from the drive; the lengths must match too.
     *  - A cloud: the cloud's own hash of the stored file (no download) against the same hash worked out now from the
     *    original. A cloud that gives no hash for the file is read back like a drive.
     */
    private fun sameCopy(dest: Dest, rel: String, c: Cand, stop: () -> Boolean): Boolean {
        val told = dest.remoteHash(rel)
        if (told != null) { if (told.size != c.size) return false } else if (dest.size(rel) != c.size) return false
        val whole = MessageDigest.getInstance("SHA-256")
        val qx = if (told?.kind == "quickxor") MoveCore.QuickXor() else null
        val chunks = if (told?.kind == "dropbox") ArrayList<String>() else null
        val buf = ByteArray(MoveCore.CHUNK)
        var n = 0L
        sources.open(c.source).use { ins ->
            while (true) {
                if (stop()) throw RoomStop()
                val k = ins.readChunk(buf)
                if (k <= 0) break
                whole.update(buf, 0, k); qx?.update(buf, 0, k); chunks?.add(sha256(buf, k))
                n += k
                if (n > c.size) return false
            }
        }
        if (n != c.size) return false
        val mine = hexOf(whole.digest())
        if (told != null) return when (told.kind) {
            "sha256" -> told.value.equals(mine, ignoreCase = true)
            "dropbox" -> told.value.equals(MoveCore.dropboxContentHash(chunks!!), ignoreCase = true)
            "quickxor" -> told.value == qx!!.base64()
            else -> false
        }
        val theirs = MessageDigest.getInstance("SHA-256")
        var got = 0L
        dest.read(rel, 0).use { ins ->
            while (true) {
                if (stop()) throw RoomStop()
                val k = ins.readChunk(buf)
                if (k <= 0) break
                theirs.update(buf, 0, k)
                got += k
                if (got > c.size) return false
            }
        }
        return got == c.size && hexOf(theirs.digest()) == mine
    }

    /**
     * rule: "age", "tight", "moved" (free_up_pick), or "all" (Make room now: everything safely backed up). Stops between files
     * when `stop` says so (a move asks for the drive, the app is closing, or the conditions of an automatic run no
     * longer hold); doing it again simply continues.
     */
    private fun makeRoom(dest: Dest, idx: JSONObject, dev: String, drive: DriveRec, s: BackupSettings, rule: String, untilMs: Long, stop: () -> Boolean): RoomResult {
        val cands = candidates(idx, s, driveRoot(dest, drive))
        if (cands.isEmpty()) return RoomResult(0, 0)
        val byKey = cands.associateBy { it.key }
        val (free, total) = space()
        val entries = cands.map { MoveCore.Safe(it.key, it.size, it.safe) }
        val ids = if (rule == "all") entries.sortedWith(compareBy<MoveCore.Safe> { it.safe }.thenBy { it.id }).map { it.id } else MoveCore.freeUpPick(entries, rule, now(), free, total)
        if (ids.isEmpty()) return RoomResult(0, 0)
        val devdir = MoveCore.ROOT + "/" + MoveCore.deviceFolder(dev)
        val indexRel = devdir + "/" + MoveCore.INDEX
        var freed = 0L
        var count = 0
        var dirty = 0
        roomDone = 0; roomTotal = ids.size; rooming = true
        try {
            for (id in ids) {
                if (stop() || mono() >= untilMs) break
                val c = byKey.getValue(id)
                val below = c.e.optString("remote")
                val same = try { sameCopy(dest, "$devdir/$below", c, stop) }
                    catch (x: RoomStop) { break }
                    catch (x: MoveError) { throw x }                         // the drive is gone: stop here, nothing is removed
                    catch (x: IOException) { roomDone++; continue }          // the original could not be read just now: leave both alone
                    catch (x: SecurityException) { roomDone++; continue }
                if (!same) {
                    // SPEC.md: the original stays, and its entry leaves the index so the next run copies it again.
                    val files = idx.getJSONArray("files")
                    for (k in 0 until files.length()) if (files.opt(k) === c.e) { files.remove(k); break }
                    dirty++; roomDone++
                    continue
                }
                // Looked at once more after the comparison, immediately before the removal: it must still be what was compared.
                val st = try { sources.stat(c.source) } catch (x: Exception) { null }
                if (st == null || st.size != c.size || st.mtime != c.mtime) { roomDone++; continue }
                val got = try { sources.remove(c.source) } catch (x: Exception) { roomDone++; continue }
                try { onRemoved(c.source) } catch (x: Exception) { }
                c.e.remove("kept")
                moved.add(MovedRec(UUID.randomUUID().toString().replace("-", "").take(16), c.source.substringAfterLast('/'), c.source, "$devdir/$below", drive.id, drive.label,
                    c.size, c.mtime, c.e.optString("sha256"), c.e.optString("moved").ifEmpty { nowIso() }))
                freed += got
                count++; roomDone++
                // SPEC.md: here the index may be rewritten once per 20 removals and at the end (a stale "kept" is harmless).
                if (++dirty >= 20) { dest.writeText(indexRel, idx.toString(1)); dirty = 0 }
            }
        } finally {
            rooming = false
            if (dirty > 0) try { dest.writeText(indexRel, idx.toString(1)) } catch (e: MoveError) { /* a stale "kept" is harmless: the original is gone, so nothing picks it */ }
        }
        return RoomResult(freed, count)
    }

    /**
     * Make room now: removes every original that is safely backed up, each only after its copy on the drive has been
     * read again and found the same. Long: call it from a background thread; status() says "Making room: {done} of {n}".
     * Throws MoveError when the drive cannot be reached (SignIn: sign in again first).
     */
    fun makeRoomNow(): RoomResult {
        val s = store.load()
        val drive = drives.get(s.driveId) ?: throw DriveGone()
        if (moveBusy()) throw MoveError("a move is running")
        synchronized(lock) {
            if (running) throw MoveError("the backup is running")
            running = true
            takeover = false
            halted = false
        }
        val dest = makeDest(drive)
        var idx: JSONObject? = null
        try {
            dest.connect()
            if (DriveCheck.readMarker(dest) != drive.id) throw DriveGone()
            val dev = device()
            idx = readIndex(dest, dev)
            return makeRoom(dest, idx, dev, drive, s, "all", Long.MAX_VALUE) { takeover || halted }.also { lastRoom = it }
        } finally {
            if (idx != null) try { writeJson(cache, idx) } catch (e: Exception) { }
            try { dest.close() } catch (e: Exception) { }
            running = false
            synchronized(lock) { lock.notifyAll() }
        }
    }
}

// ------------------------------------------------------------------------------------------------ bring everything back

/** One device's folder on a drive, as Bring everything back offers it: "{device folder} · {n} files · {size}". */
class RestoreFolder(val name: String, val device: String, val own: Boolean, val files: Int, val size: Long, internal val entries: List<JSONObject>)

class RestoreResult(
    val brought: Int, val already: Int, val failed: Int, val bytes: Long,
    /** More than 0: nothing was done, the phone has `free` and these files need `needed`. */
    val needed: Long = 0, val free: Long = 0,
)

object Restore {
    /** How far two dates may be apart and still be the same (a FAT card keeps even seconds only). */
    private const val SAME_MS = 2000L

    /** Every device folder on the drive with a readable index, this device's own first. */
    fun list(dest: Dest, thisDevice: String): List<RestoreFolder> {
        val mine = MoveCore.deviceFolder(thisDevice)
        val out = ArrayList<RestoreFolder>()
        for (name in dest.listDirs(MoveCore.ROOT)) {
            val idx = try { dest.readText(MoveCore.ROOT + "/" + name + "/" + MoveCore.INDEX)?.let { JSONObject(it) } } catch (e: org.json.JSONException) { null } ?: continue
            val all = idx.entries().filter(::sound)
            val byRemote = HashMap<String, JSONObject>()
            for (e in all) byRemote[e.optString("remote")] = e
            val pick = MoveCore.restorePick(all.map { MoveCore.Version(it.optString("remote"), it.stringOrNull("source"), it.optLong("mtime", 0), it.optString("moved", "")) })
            val entries = pick.mapNotNull { byRemote[it] }
            if (entries.isEmpty()) continue
            out.add(RestoreFolder(name, idx.optString("device", name), name == mine && idx.optString("device") == thisDevice, entries.size, entries.sumOf { it.optLong("size", 0) }, entries))
        }
        return out.sortedWith(compareByDescending<RestoreFolder> { it.own }.thenBy { it.name })
    }

    /**
     * Is an index entry fit to use (SPEC.md "Bring everything back")? Its `remote` must be text naming a file inside
     * the device folder (no way up or out of it), and its `size` and `mtime` whole numbers. Anything else is ignored.
     */
    internal fun sound(e: JSONObject): Boolean {
        val r = e.opt("remote") as? String ?: return false
        fun whole(k: String): Long? = when (val v = e.opt(k)) { is Int -> v.toLong(); is Long -> v; else -> null }
        if ((whole("size") ?: return false) < 0 || whole("mtime") == null) return false
        return r.isNotEmpty() && '\\' !in r && '\u0000' !in r && r.split('/').none { it.isEmpty() || it == "." || it == ".." }
    }

    /**
     * Where an entry goes (SPEC.md "Where each goes"). The index is a file on a drive and is not trusted to choose any
     * place it likes: to `source` only for this device's own folder, when it lies below the phone's storage and
     * restore_relative leaves that path as it is; otherwise below the storage at restore_relative(remote).
     */
    fun target(folder: RestoreFolder, e: JSONObject, base: File): File {
        val root = base.path.trimEnd('/') + "/"
        val source = e.optString("source", "")
        if (folder.own && source.startsWith(root)) {
            val below = source.substring(root.length)
            if (MoveCore.restoreRelative(below) == below) return File(base, below)
        }
        return File(base, MoveCore.restoreRelative(e.optString("remote")))
    }

    /** The name the file takes: its own; or, with a different file in the way, "name (2)". True when it is already here. */
    private fun place(target: File, size: Long, mtime: Long): Pair<File, Boolean> {
        var cand = target
        var n = 1
        while (true) {
            val e = FileFolder.entryOf(cand)
            if (e == null && !cand.exists()) return cand to false
            if (e != null && !e.isDir && e.size == size && kotlin.math.abs(e.mtime - mtime) <= SAME_MS) return cand to true
            n++
            cand = File(target.parentFile, MoveCore.collisionName(target.name, n))
        }
    }

    /**
     * Bring one device folder back below `base` (the phone's storage). Files already here are left alone; nothing is
     * ever written over. Running it again is the resume. The copies on the drive stay.
     */
    fun run(dest: Dest, folder: RestoreFolder, base: File, free: (File) -> Long, cancel: () -> Boolean = { false },
            onProgress: (done: Int, n: Int) -> Unit = { _, _ -> }, onFile: (File) -> Unit = {}): RestoreResult {
        class Todo(val e: JSONObject, val to: File)
        val todo = ArrayList<Todo>()
        var already = 0
        val taken = HashSet<String>()
        val basePath = base.canonicalPath
        var failed = 0
        for (e in folder.entries) {
            val t = target(folder, e, base)
            if (!(t.canonicalPath.startsWith(basePath + File.separator))) { failed++; continue }   // never outside the storage
            var (to, here) = place(t, e.optLong("size", -1), e.optLong("mtime", 0))
            if (here) { already++; continue }
            var n = 2
            while (!taken.add(to.path)) to = File(t.parentFile, MoveCore.collisionName(t.name, n++))   // two entries, one name: side by side
            todo.add(Todo(e, to))
        }
        val bytes = todo.sumOf { it.e.optLong("size", 0) }
        val needed = bytes + (bytes + 99) / 100
        val room = free(base)
        if (todo.isNotEmpty() && needed > room) return RestoreResult(0, already, failed, 0, needed, room)
        var brought = 0
        var got = 0L
        onProgress(0, todo.size)
        for (item in todo) {
            if (cancel()) break
            val rel = MoveCore.ROOT + "/" + folder.name + "/" + item.e.optString("remote")
            val ok = try { one(dest, rel, item.to, item.e.optLong("size", -1), item.e.optString("sha256"), item.e.optLong("mtime", 0), cancel) }
                catch (x: DriveGone) { throw x } catch (x: SignIn) { throw x } catch (x: IOException) { false }
            if (ok) { brought++; got += item.to.length(); try { onFile(item.to) } catch (x: Exception) { } } else if (!cancel()) failed++
            onProgress(brought, todo.size)
        }
        return RestoreResult(brought, already, failed, got)
    }

    /**
     * One file: copied to the part name next to its place, in chunks; SHA-256 against the index; renamed; its date set.
     * A part file left by an earlier try is hashed and continued from its end; a wrong hash deletes it and the file is
     * started once more. A copy that turns out longer than the index says is not the file it describes: it is dropped
     * the moment the extra bytes arrive, so a drive cannot fill the phone.
     */
    private fun one(dest: Dest, rel: String, to: File, size: Long, sha: String, mtime: Long, cancel: () -> Boolean): Boolean {
        if (sha.length != 64 || size < 0) return false
        val dirFile = to.parentFile ?: return false
        dirFile.mkdirs()
        val part = File(dirFile, MoveCore.partName(to.name))
        val buf = ByteArray(MoveCore.CHUNK)
        for (attempt in 1..2) {
            val md = MessageDigest.getInstance("SHA-256")
            var at = 0L
            var over = false
            if (part.isFile && part.length() in 1..size) {
                at = MoveCore.resumeFrom(part.length(), part.length())
                RandomAccessFile(part, "rw").use { raf ->
                    raf.setLength(at)
                    var left = at
                    while (left > 0) { val n = raf.read(buf, 0, minOf(buf.size.toLong(), left).toInt()); if (n <= 0) break; md.update(buf, 0, n); left -= n }
                }
            } else if (part.exists()) part.delete()
            FileOutputStream(part, at > 0).use { out ->
                dest.read(rel, at).use { ins ->
                    while (true) {
                        if (cancel()) return false          // the part file stays: the next run carries on from it
                        val n = ins.readChunk(buf)
                        if (n <= 0) break
                        if (at + n > size) { over = true; break }
                        out.write(buf, 0, n); md.update(buf, 0, n)
                        at += n
                    }
                }
                out.flush(); out.fd.sync()
            }
            if (over) { part.delete(); return false }
            if (at == size && hexOf(md.digest()).equals(sha, ignoreCase = true)) {
                if (to.exists() || !part.renameTo(to)) { part.delete(); return false }
                to.setLastModified(mtime)
                return true
            }
            part.delete()
        }
        return false
    }
}
