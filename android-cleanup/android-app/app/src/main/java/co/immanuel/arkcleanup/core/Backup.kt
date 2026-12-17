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
 * The third round (SPEC.md "A backup a family can live with"): status() opens with one plain answer to "is everything
 * safe?"; a run that reached the drive ends by reading a few copies back (Check my backup), leaving this phone's status
 * file for the others, noting everyone who backs up to the drive, and making sure the drive has its Read me. None of
 * that removes an original, deletes anything on the drive or follows a link, and what a file on the drive says (the
 * index, a status file) is shown or compared, never obeyed.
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
import java.nio.file.AccessDeniedException
import java.nio.file.FileSystemException
import java.nio.file.Files
import java.nio.file.LinkOption
import java.nio.file.NoSuchFileException
import java.nio.file.attribute.BasicFileAttributes
import java.security.MessageDigest
import java.time.DateTimeException
import java.time.Instant
import java.time.LocalDateTime
import java.time.ZoneId
import java.time.ZoneOffset
import java.util.Locale
import java.util.UUID
import kotlin.concurrent.thread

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

    // The third round. A backup.json from before has none of these: they read as zeros and no names, and so does
    // anything in their place that is not a whole number of 0 or more.
    private fun wholeOf(k: String): Long = MoveCore.whole(o.opt(k))?.takeIf { it >= 0 } ?: 0
    private fun texts(k: String): List<String> = o.optJSONArray(k)?.let { a -> (0 until a.length()).mapNotNull { a.opt(it) as? String } } ?: emptyList()
    /** When the backup was turned on or given another drive (seconds since 1970; 0: not known). "Not backed up for {n} days" counts from the later of this and lastOk. */
    var since: Long get() = wholeOf("since"); set(v) { o.put("since", v) }
    /** When copies were last read back from the drive (Check my backup). */
    var checkedAt: Long get() = wholeOf("checkedAt"); set(v) { o.put("checkedAt", v) }
    /** Copies a check found wrong and whose originals were still good (they are copied again), since the person last pressed OK. */
    var damaged: Int get() = wholeOf("damaged").coerceAtMost(Int.MAX_VALUE.toLong()).toInt(); set(v) { o.put("damaged", v) }
    /** Copies a check found wrong with no good original left, since the person last pressed OK. */
    var lost: Int get() = wholeOf("lost").coerceAtMost(Int.MAX_VALUE.toLong()).toInt(); set(v) { o.put("lost", v) }
    /** Up to three file names of lost copies, the newest first, for the sentence. They come from the drive's index: text to show, nothing more. */
    var lostNames: List<String> get() = texts("lostNames").take(3); set(v) { o.put("lostNames", JSONArray(v.take(3))) }
    /**
     * Files the last run that tried every file it picked could not copy for a reason of their own (MoveCore.cannotWhy:
     * too big for the drive's format, or not allowed to be read). They do not make a run a failed one.
     */
    var cannot: Int get() = wholeOf("cannot").coerceAtMost(Int.MAX_VALUE.toLong()).toInt(); set(v) { o.put("cannot", v) }
    /** MoveCore.cannotWhy's code when every one of them has the same: "fat32" or "denied"; "" otherwise. */
    var cannotWhy: String get() = (o.opt("cannotWhy") as? String)?.takeIf { it == "fat32" || it == "denied" } ?: ""; set(v) { o.put("cannotWhy", v) }
    /** Up to three of their file names, for the sentence: text to show, nothing more. */
    var cannotNames: List<String> get() = texts("cannotNames").take(3); set(v) { o.put("cannotNames", JSONArray(v.take(3))) }
    /** Android: when the person was last reminded that the backup needs them (seconds since 1970). */
    var nudged: Long get() = wholeOf("nudged"); set(v) { o.put("nudged", v) }
    /**
     * Android: copies (their `remote`) that an automatic check could not read to the end within one turn. A turn lasts a
     * few minutes, so such a copy would otherwise be first in line every day and keep every other copy from its check.
     * They are left to Check my backup from the screen, which has no such limit. Only ever compared with the index's
     * own names; never a path. Not in SPEC.md: it changes neither what a check says nor when checkedAt is set.
     */
    var checkLater: List<String> get() = texts("checkLater").take(CHECK_LATER_MAX); set(v) { o.put("checkLater", JSONArray(v.take(CHECK_LATER_MAX))) }

    private companion object { const val CHECK_LATER_MAX = 20 }
}

class BackupStore(private val file: File, private val defaultFolders: () -> List<String>) {
    @Synchronized fun load(): BackupSettings {
        val o = readJson(file) ?: JSONObject()
        if (!o.has("v")) o.put("v", 1)
        for ((k, d) in listOf("on" to false, "driveId" to "", "kinds" to "memories", "onBattery" to false, "onMetered" to false, "room" to "never",
            "lastTry" to 0, "lastOk" to 0, "failures" to 0, "wait" to "", "safe" to 0, "waiting" to 0,
            "since" to 0, "checkedAt" to 0, "damaged" to 0, "lost" to 0, "cannot" to 0, "cannotWhy" to "")) if (!o.has(k)) o.put(k, d)
        if (o.optJSONArray("lostNames") == null) o.put("lostNames", JSONArray())
        if (o.optJSONArray("cannotNames") == null) o.put("cannotNames", JSONArray())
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

/** What Check my backup found (SPEC.md "Check my backup"). */
class CheckFound(
    /** Copies that were judged: read back (or, in a cloud, asked about) and found right or wrong. */
    val checked: Int = 0,
    /** Wrong, with the original still on this phone: put aside to be copied again, or (no longer backed up) marked. Nothing is lost. */
    val damaged: Int = 0,
    /** Wrong, with the original gone: marked in the index and left where they are. */
    val lost: Int = 0,
    /** The file names of the lost ones. Text from the drive's index: show as text. */
    val names: List<String> = emptyList(),
    /** MoveCore.checkText of the above, for the screen. "" when the check could not be done. */
    val text: String = "",
    /** Why the check could not be done ("" when it was): the screen says "Could not check your backup: {error}." */
    val error: String = "",
    /** Copies it picked but could not look at just now (a read the drive refused, an original that could not be told): they come first again next time. */
    val skipped: Int = 0,
    /** It went through everything it picked: only such a check is dated (checkedAt). */
    val complete: Boolean = false,
    /** The drive went away while it was read (or another drive answered in its place): nothing was judged after that. */
    val gone: Boolean = false,
    /** How many copies the index holds (MoveCore.checkCandidates); -1: the index is on the drive but could not be read. */
    val copies: Int = 0,
)

/** One row of Everyone on {drive}: what is known of a device folder, and the line to show (as text, never as markup). */
class FamilyShown(val row: MoveCore.FamilyRow, val line: String)

/** What the backup screen shows. */
class BackupStatus(
    /** A backup turn is copying right now: "Backing up: {done} of {total}". */
    val running: Boolean, val done: Int, val total: Int, val wait: String, val safe: Int, val waiting: Int, val lastOk: Long,
    /** Making room: {roomDone} of {roomTotal}. */
    val rooming: Boolean = false, val roomDone: Int = 0, val roomTotal: Int = 0,

    // -- the third round (SPEC.md "A backup a family can live with")
    val on: Boolean = false,
    /** The backup's drive, when ARK Cleanup still knows it. */
    val drive: DriveRec? = null,
    /** A backup turn, Make room or a check is at work in this app now: the answer's button is not for pressing. */
    val busy: Boolean = false,
    /** The answer the screen and the card open with: MoveCore.backupHealth's code and MoveCore.healthWords' words ("" where there is none). */
    val health: String = "off", val headline: String = "", val sentence: String = "", val button: String = "",
    /** MoveCore.healthDays: whole days since a backup last finished (or since it was turned on). */
    val days: Long = 0,
    /** The line the running job shows ("Backing up: 3 of 40", "Making room: 2 of 9", "Checking: 12 of 50"); "" when none runs or it has not counted yet. */
    val progress: String = "",
    /** Everyone on {drive}, this phone first, as the last run that reached the drive found them. Empty: hide the part. */
    val family: List<FamilyShown> = emptyList(),
    /** "Everyone on {drive}". */
    val familyTitle: String = "",
    /** When that was (seconds since 1970; 0: never). */
    val familyAt: Long = 0,
    /** Under the list: "As of {when}." and, with no other device there, the line that says others can join. */
    val familyNote: String = "",
    /** Room on the drive: its text goes under Where ("" for no line), as a caution when tight. */
    val runway: MoveCore.Runway = MoveCore.Runway(-1, false, ""),
    /** The kinds hint applies: only photos and videos are copied, and a ticked folder is not one for photos. */
    val mixed: Boolean = false,
    /** Check my backup is reading copies back now: "Checking: {checkDone} of {checkTotal}". */
    val checking: Boolean = false, val checkDone: Int = 0, val checkTotal: Int = 0,
    /** What the last Check my backup from the screen found; null before the first, and while one runs. */
    val checked: CheckFound? = null,
    /** When copies were last read back (seconds since 1970), by hand or by itself. */
    val checkedAt: Long = 0,
    /**
     * The one line under the buttons about the check: its result (MoveCore.checkText), or why it could not be done, or
     * "Last checked {when}."; "" while a check runs (the answer shows its progress) and when there is nothing to say.
     */
    val checkLine: String = "",
    /** That line reports trouble (damaged copies, or a check that could not be done). */
    val checkBad: Boolean = false,
    val since: Long = 0, val damaged: Int = 0, val lost: Int = 0,
    /** Files the last full run could not copy for a reason of their own (BackupSettings.cannot). */
    val cannot: Int = 0,
) {
    /** The answer is one a reminder is for (late, act or damaged). When it no longer is, the reminder is taken down. */
    val needsPerson: Boolean get() = health == "late" || health == "act" || health == "damaged"
}

/** A time as the drive's files write it ("2026-12-15T07:42:00Z"); "" for none. */
fun isoOf(seconds: Long): String {
    if (seconds == 0L) return ""
    val t = try { LocalDateTime.ofEpochSecond(seconds, 0, ZoneOffset.UTC) } catch (e: DateTimeException) { return "" }
    return String.format(Locale.ROOT, "%04d-%02d-%02dT%02d:%02d:%02dZ", t.year, t.monthValue, t.dayOfMonth, t.hour, t.minute, t.second)
}

private val MONTHS = arrayOf("January", "February", "March", "April", "May", "June", "July", "August", "September", "October", "November", "December")

/**
 * How the screen says when something happened ({when} in SPEC.md): "today at 7:42", "yesterday at 21:10", "on 12
 * December" (with the year when it is not this one). "" for never. `zone` is the phone's time zone and `hour24` its
 * own 12- or 24-hour setting (android.text.format.DateFormat.is24HourFormat): "7:42" and "19:42", or "7:42 AM" and
 * "7:42 PM". The month is always the English name, and nothing here depends on the default Locale.
 */
fun saidWhen(thenS: Long, nowS: Long, zone: ZoneId, hour24: Boolean): String {
    if (thenS == 0L) return ""
    try {
        val then = Instant.ofEpochSecond(thenS).atZone(zone)
        val now = Instant.ofEpochSecond(nowS).atZone(zone)
        val clock = if (hour24) String.format(Locale.ROOT, "%d:%02d", then.hour, then.minute)
            else String.format(Locale.ROOT, "%d:%02d %s", if (then.hour % 12 == 0) 12 else then.hour % 12, then.minute, if (then.hour < 12) "AM" else "PM")
        if (then.toLocalDate() == now.toLocalDate()) return "today at $clock"
        // As the Mac reference has it: the day that 24 hours ago fell on.
        if (then.toLocalDate() == Instant.ofEpochSecond(nowS - MoveCore.DAY_S).atZone(zone).toLocalDate()) return "yesterday at $clock"
        val day = "on ${then.dayOfMonth} ${MONTHS[then.monthValue - 1]}"
        return if (then.year == now.year) day else "$day ${then.year}"
    } catch (e: DateTimeException) {
        return ""
    }
}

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
    private val defaultFolders: () -> List<String> = { emptyList() },
    saveEveryMs: Long = 2000,
    /** Files per journal: a journal is rewritten every two seconds, so it stays small however many photos wait. */
    private val batch: Int = 100,
    /** The phone's time zone and its 12- or 24-hour setting, for {when} (saidWhen). */
    private val zone: () -> ZoneId = { ZoneId.systemDefault() },
    private val hour24: () -> Boolean = { true },
    /**
     * A turn lasts a few minutes. An automatic check that read one copy for this long and was still cut by the end of
     * its turn leaves that copy to Check my backup from the screen (BackupSettings.checkLater), so it does not stand
     * in the way of every other copy, day after day.
     */
    private val fairGoMs: Long = 60_000,
) {
    val store = BackupStore(File(dir, "backup.json"), defaultFolders)
    /** This device's index as the last turn left it, kept on the phone so Make room now can say what it would free. */
    private val cache = File(dir, "backup-index.json")
    /** Everyone on the drive as the last run that reached it found them, with the drive's free room (SPEC.md "After the copying" 3). Only ever shown. */
    private val familyFile = File(dir, "family.json")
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
    @Volatile private var checking = false
    @Volatile private var checkDone = 0
    @Volatile private var checkTotal = 0
    @Volatile private var checkThread: Thread? = null
    /** What the last Check my backup from the screen found; null before the first, and while one runs. */
    @Volatile var lastCheck: CheckFound? = null
        private set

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
        val nowS = now() / 1000
        val another = before.driveId != after.driveId
        val turnedOn = after.on && !before.on
        if (another) {
            // Another drive (or none): what was known belonged to the old one. "Not backed up for N days" counts from here.
            store.change {
                it.lastTry = 0; it.lastOk = 0; it.failures = 0; it.wait = ""; it.safe = 0; it.waiting = 0
                it.since = nowS; it.checkedAt = 0; it.damaged = 0; it.lost = 0; it.lostNames = emptyList(); it.checkLater = emptyList()
                it.cannot = 0; it.cannotWhy = ""; it.cannotNames = emptyList()
            }
            cache.delete()          // the old drive's index, as this phone remembered it
        } else if (turnedOn) {
            store.change { it.lastTry = 0; it.failures = 0; it.wait = ""; it.since = nowS }
        }
        val first = after.on && after.driveId.isNotEmpty() && (turnedOn || another)
        if (first) store.change { it.wait = look() }
        return first
    }

    /**
     * The person pressed OK on the damaged notice (SPEC.md "The answer's buttons"): the counts and the names are
     * cleared. Nothing on the drive changes: a copy marked damaged in the index stays marked.
     */
    fun acknowledge() { store.change { it.damaged = 0; it.lost = 0; it.lostNames = emptyList() } }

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

    /**
     * Everything the backup screen and the card on the first screen show (SPEC.md "The screen in every app"). It reads
     * only what is on the phone (backup.json, the remembered drives, family.json): the drive is not touched.
     */
    fun status(): BackupStatus {
        val s = store.load()
        val j = mover.job
        val busy = running
        val live = busy && j != null
        val done = if (live) doneNow + j!!.files.count { it.state == "done" } else 0
        val total = if (live) totalNow else 0
        val rec = drives.get(s.driveId)
        val label = rec?.label ?: ""
        val nowS = now() / 1000
        val tz = try { zone() } catch (e: Exception) { ZoneOffset.UTC }
        val h24 = try { hour24() } catch (e: Exception) { true }
        val isChecking = checking
        val isRooming = rooming
        val progress = when {
            !busy -> ""
            isChecking -> if (checkTotal > 0) "Checking: $checkDone of $checkTotal" else ""
            isRooming -> if (roomTotal > 0) "Making room: $roomDone of $roomTotal" else ""
            live && total > 0 -> "Backing up: $done of $total"
            else -> ""
        }
        // The one plain answer (SPEC.md "Is everything safe?"), in MoveCore's words.
        val code = MoveCore.backupHealth(MoveCore.Health(s.on, rec != null, busy, nowS, s.lastOk, s.since, s.waiting.toLong(), s.wait, s.damaged.toLong(), s.lost.toLong(),
            s.cannot.toLong()))
        val days = MoveCore.healthDays(nowS, s.lastOk, s.since)
        val words = MoveCore.healthWords(code, MoveCore.Facts(DEVICE_WORD, label, days, s.waiting.toLong(), s.safe.toLong(), saidWhen(s.lastOk, nowS, tz, h24),
            MoveCore.autoText(s.wait, label.ifEmpty { "the drive" }), s.wait, if (isChecking) "check" else if (isRooming) "room" else "backup", progress,
            s.damaged.toLong(), s.lost.toLong(), s.lostNames, s.cannot.toLong(), s.cannotWhy, s.cannotNames))

        // Everyone on the drive, and the room that is left: what the last run that reached this drive noted.
        var family = emptyList<FamilyShown>()
        var familyAt = 0L
        var runway = MoveCore.runway(-1, 0)
        val note = if (rec != null) readJson(familyFile) else null
        val list = note?.optJSONArray("folders")
        if (rec != null && note != null && list != null && note.opt("driveId") == rec.id) {
            val folders = (0 until list.length()).mapNotNull { list.optJSONObject(it) }.mapNotNull { f -> (f.opt("folder") as? String)?.let { MoveCore.FamilyFolder(it, f.optJSONObject("status")) } }
            val rows = MoveCore.familyRows(folders.take(MoveCore.FAMILY_MAX), MoveCore.deviceFolder(device()), nowS)
            family = rows.map { FamilyShown(it, MoveCore.familyLine(it, DEVICE_WORD, if (it.bytes >= 0) human(it.bytes) else "", saidWhen(it.lastOk, nowS, tz, h24))) }
            familyAt = MoveCore.whole(note.opt("at"))?.takeIf { it > 0 } ?: 0
            runway = MoveCore.runway(MoveCore.whole(note.opt("free")) ?: -1, rows.filter { it.recent > 0 }.sumOf { it.recent }, label)
        }
        val familyWhen = MoveCore.asOf(saidWhen(familyAt, nowS, tz, h24))
        val named = label.ifEmpty { "the drive" }
        val notes = ArrayList<String>()
        if (familyWhen.isNotEmpty()) notes.add("As of $familyWhen.")
        if (family.size == 1 && family[0].row.own) notes.add("Other phones and computers at home can back up to $named too. Each gets its own folder and shows up here.")

        // "Photos and videos" with a ticked folder that is neither a default folder nor inside one: its documents are not being copied.
        val media = try { defaultFolders() } catch (e: Exception) { emptyList() }.map { OwnFolders.norm(it) }
        val mixed = s.kinds == "memories" && s.folders.any { f -> val p = OwnFolders.norm(f); media.none { m -> p == m || p.startsWith(m.trimEnd('/') + "/") } }

        val found = lastCheck
        val checkedWhen = saidWhen(s.checkedAt, nowS, tz, h24)
        val checkLine = when {
            isChecking -> ""
            found != null && found.error.isNotEmpty() -> "Could not check your backup: ${found.error}."
            found != null && found.text.isNotEmpty() -> found.text
            checkedWhen.isNotEmpty() -> "Last checked $checkedWhen."
            else -> ""
        }
        val checkBad = !isChecking && found != null && (found.error.isNotEmpty() || found.damaged + found.lost > 0)
        return BackupStatus(live, done, total, s.wait, s.safe, s.waiting, s.lastOk, isRooming, roomDone, roomTotal,
            on = s.on, drive = rec, busy = busy, health = code, headline = words.headline, sentence = words.sentence, button = words.button, days = days,
            progress = progress, family = family, familyTitle = if (family.isEmpty()) "" else "Everyone on $named", familyAt = familyAt, familyNote = notes.joinToString(" "),
            runway = runway, mixed = mixed, checking = isChecking, checkDone = checkDone, checkTotal = checkTotal, checked = found, checkedAt = s.checkedAt,
            checkLine = checkLine, checkBad = checkBad, since = s.since, damaged = s.damaged, lost = s.lost, cannot = s.cannot)
    }

    /**
     * Android's reminder (SPEC.md "A reminder"). When the answer is one that needs the person (late, act or damaged)
     * and no reminder was shown in the last NUDGE_DAYS days, this returns the answer to show (title: its headline,
     * text: its sentence; a tap opens the backup screen) and notes the time, so the next is at least a week away.
     * Null: nothing to show now. Call it only when a notification can be shown, after every backup turn and at the
     * daily visit. Like status(), it reads only what is on the phone.
     */
    fun reminderDue(): BackupStatus? {
        synchronized(store) {
            val st = status()
            val nowS = now() / 1000
            if (!MoveCore.nudgeDue(nowS, store.load().nudged, st.health)) return null
            store.change { it.nudged = nowS }
            return st
        }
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
        // SPEC.md "A run" step 8. Of the files that ended without a copy: one that cannot be backed up for a reason of
        // its own (MoveCore.cannotWhy: too big for FAT32, not allowed to be read) is said in `cannot` and is no failure,
        // or "Not backed up for 8 days" would soon stand over a backup that copies everything else; one that is gone is
        // nothing to do; one that changed while it was copied waits for the next turn; any other failed.
        val lasting = ArrayList<MoveFile>()
        var stays = 0                                   // failed or changed: still waiting
        var tried = false                               // every file picked was tried: nothing stopped the turn
        val denied = ArrayList<String>()                // chosen folders (or folders in them) the phone would not let the app open
        var readable = true                             // the index on the drive could be read (loadIndex)
        try {
            dest.connect()
            if (DriveCheck.readMarker(dest) != drive.id) return waits("wait_drive", failed = true)   // another drive at that place
            idx = loadIndex(dest, dev).let { (i, r) -> readable = r; i }
            mover.job?.let { j -> if (j.drive.id != drive.id || j.device != dev) mover.dropJob() }
            val bad = HashSet<String>()
            while (true) {
                if (mover.job == null) {
                    denied.clear()
                    val pick = pick(s, idx, dev, dest, denied).filter { it.source !in bad }
                    waiting = pick.size + stays
                    if (pick.isEmpty()) { tried = true; break }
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
                for (f in j.files) if (f.state != "done") {
                    bad.add(f.source)
                    when {
                        MoveCore.cannotWhy(f.reason).isNotEmpty() -> lasting.add(f)
                        f.reason == Reasons.GONE -> {}
                        f.reason == Reasons.CHANGED -> stays++
                        else -> { stays++; failed = true }
                    }
                }
                doneNow += done
                mover.dropJob()
            }
            // SPEC.md step 6: then Make room by itself, when it is on. Not from a turn that was cut short, and not while a
            // check's damaged copies wait for OK: the drive may be wearing out ("Not while copies are damaged").
            if (code.isEmpty() && mover.job == null && !takeover && mono() < untilMs && s.room != "never" && s.damaged == 0 && s.lost == 0) {
                room = makeRoom(dest, idx, dev, drive, s, s.room, untilMs) { mustYield() }
                if (room.count > 0) lastRoom = room
            }
            // SPEC.md step 7, "After the copying": only a run that reached the drive and that nothing stopped. Failed files do not matter.
            if (code.isEmpty() && mover.job == null && !takeover && !halted && mono() < untilMs)
                afterRun(dest, idx, dev, drive, s, nowS, lastOk = if (failed) s.lastOk else nowS, readBack = !manual, untilMs = untilMs,
                    readable = readable || copied > 0)         // a turn that copied has written the index again
        } catch (e: SignIn) {
            code = "sign_in"
        } catch (e: MoveError) {      // gone, not at home any more, a certificate that changed: all "Waiting for {drive}."
            code = "wait_drive"; failed = true
        } catch (e: IOException) {
            code = "wait_drive"; failed = true
        } finally {
            remember(idx, drive)
            try { dest.close() } catch (e: Exception) { }
        }
        val cut = code.isEmpty() && mover.job != null          // the time was up, or the turn made way
        if (cut && takeover) code = "busy"
        else if (cut && halted) code = if (manual) "" else may(drive, s)       // the schedule ended the turn: say why, if there is a why
        else if (cut && mayNow.isNotEmpty()) code = mayNow
        // Safe: the copies the drive's index holds, less those Check my backup marked damaged (no copy at all).
        val safe = idx?.entries()?.count { !MoveCore.isDamaged(it) }
        val left = if (cut) maxOf(waiting, 1) else waiting
        store.change {
            it.lastTry = nowS
            if (failed) it.failures = it.failures + 1 else if (!cut && code.isEmpty()) { it.failures = 0; it.lastOk = nowS }
            it.wait = code
            if (safe != null) it.safe = safe
            it.waiting = left
            // Only a turn that tried every file it picked says which cannot be backed up; one cut short leaves that as it was.
            // The folders the phone would not let the app open come first, as "denied" (SPEC.md "A run", step 3).
            if (tried) {
                val whys = lasting.map { f -> MoveCore.cannotWhy(f.reason) }.toSet() + (if (denied.isNotEmpty()) setOf("denied") else emptySet())
                it.cannot = denied.size + lasting.size; it.cannotWhy = whys.singleOrNull() ?: ""
                it.cannotNames = (denied.map { d -> File(d).name.ifEmpty { d } } + lasting.map { f -> f.name.ifEmpty { f.source.substringAfterLast('/') } }).take(3)
            }
        }
        return Turn(code, copied, more = cut && code.isEmpty() && !failed, room = room)
    }

    /**
     * The files that still need a copy, newest first (backup_pick), as the journal wants them. An entry marked damaged is
     * no copy. `denied` gets every folder (a chosen one, or one inside it) that is there but that the phone would not let
     * the app open, so the turn can say it cannot be backed up instead of finding nothing to copy (SPEC.md "A run", step 3).
     */
    private fun pick(s: BackupSettings, idx: JSONObject, dev: String, dest: Dest, denied: MutableList<String>): List<MoveFile> {
        val held = idx.entries().mapTo(HashSet()) { MoveCore.Held(it.stringOrNull("source"), it.longOrNull("size"), it.longOrNull("mtime"), MoveCore.isDamaged(it)) }
        val own = (dest as? FolderDest)?.let { try { File(it.root, MoveCore.ROOT).canonicalPath } catch (e: IOException) { null } }
        val locals = LinkedHashMap<String, MoveCore.Local>()
        fun walk(d: File, depth: Int) {
            if (depth > 64) return
            if (own != null && try { d.canonicalPath == own } catch (e: IOException) { false }) return   // never the destination itself
            val names = d.list()
            if (names == null) { if (d.isDirectory) denied.add(d.path); return }      // there, but not to be opened: said, not skipped
            for (name in names) {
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

    // -------------------------------------------------------------------------------------------- after the copying

    /**
     * What a run that reached the drive does once the copying is done (SPEC.md "After the copying"), in this order:
     * it reads a few copies back when a check is due, leaves this phone's status for the others who back up to the
     * drive, notes who they are and how much room is left, and makes sure the drive explains itself. Each step is on its
     * own: whatever goes wrong in one is ignored, does not stop the next, and is simply tried again by the next run.
     * When the drive goes away while copies are read back, the rest wait for the next run. It makes way at once for a
     * move the person starts, and when the schedule ends the turn.
     */
    private fun afterRun(dest: Dest, idx: JSONObject, dev: String, drive: DriveRec, s: BackupSettings, nowS: Long, lastOk: Long, readBack: Boolean, untilMs: Long,
                         readable: Boolean = true) {
        // 1. A few copies are read back: not after Back up now, and at most once in CHECK_EVERY (or the clock went backwards).
        if (readBack && (nowS < s.checkedAt || nowS - s.checkedAt >= MoveCore.CHECK_EVERY)) {
            checkDone = 0; checkTotal = 0
            checking = true                     // the answer says "Checking your backup" meanwhile
            // The time of the check itself, not of the run's start: a copy this run made a second later is fresh too.
            val checkS = maxOf(nowS, now() / 1000)
            val found = try {
                checkCopies(dest, idx, dev, drive, checkS, MoveCore.CHECK_FILES, MoveCore.CHECK_BYTES, byItself = true, untilMs = untilMs, readable = readable) { mustYield() }
            } catch (e: Exception) {
                CheckFound()
            } finally {
                checking = false
                checkDone = 0; checkTotal = 0
            }
            if (found.gone) return              // the drive went away while it was read: nothing more to do there now
        }
        if (takeover || halted) return
        // 2. This phone's status file, from the index as the check left it: written only when it says something new, or
        //    once a day, so an idle run leaves the drive untouched.
        val own = MoveCore.deviceFolder(dev)
        val totals = MoveCore.indexTotals(idx.entries(), nowS * 1000)
        val mine = JSONObject().put("app", "ARK Cleanup").put("v", 1).put("device", dev).put("system", SYSTEM).put("files", totals.files)
            .put("bytes", totals.bytes).put("recent", totals.recent).put("lastOk", isoOf(lastOk)).put("written", isoOf(nowS))
        try {
            val old = readStatus(dest, own)
            if (old == null || old.opt("device") != dev || old.opt("system") != SYSTEM || MoveCore.count(old.opt("files")) != totals.files ||
                MoveCore.count(old.opt("bytes")) != totals.bytes || MoveCore.isoSeconds(isoOf(lastOk)) - MoveCore.isoSeconds(old.opt("lastOk")) >= MoveCore.DAY_S) {
                dest.makedirs(MoveCore.ROOT + "/" + own)
                dest.writeText(MoveCore.ROOT + "/" + own + "/" + MoveCore.STATUS, jsonText(mine))
            }
        } catch (e: Exception) { /* never the run's problem */ }
        // 3. Everyone on the drive, only while it is still the backup's drive: this phone first, then at most FAMILY_MAX - 1
        //    others in the order the screen lists them, each one's status file kept on the phone with the drive's free room.
        try {
            if (DriveCheck.readMarker(dest) == drive.id) {
                val others = dest.listDirs(MoveCore.ROOT).filter { folderName(it) && it != own }.sortedWith(MoveCore.folderOrder).take(MoveCore.FAMILY_MAX - 1)
                val folders = JSONArray().put(JSONObject().put("folder", own).put("status", shownOf(mine)))
                for (n in others) {
                    if (takeover || halted) return
                    folders.put(JSONObject().put("folder", n).put("status", shownOf(readStatus(dest, n)) ?: JSONObject.NULL))
                }
                writeJson(familyFile, JSONObject().put("v", 1).put("driveId", drive.id).put("at", nowS).put("free", dest.free()).put("folders", folders))
            }
        } catch (e: Exception) { /* never the run's problem */ }
        // 4. The drive explains itself (MoveCore.readmeDue).
        try { ensureReadme(dest) } catch (e: Exception) { /* never the run's problem */ }
    }

    /** A device folder's name as the drive listed it: one name, not hidden, and nothing that could be read as a path. */
    private fun folderName(n: String): Boolean = n.isNotEmpty() && !n.startsWith(".") && n.none { it == '/' || it == '\\' || it == '\u0000' }

    /** What MoveCore.familyRows looks at in a status file, and nothing else of it: that is all the phone keeps. */
    private fun shownOf(st: JSONObject?): JSONObject? {
        if (st == null) return null
        val out = JSONObject()
        for (k in STATUS_KEYS) st.opt(k)?.let { v -> try { out.put(k, v) } catch (e: org.json.JSONException) { } }
        return out
    }

    /**
     * A device's status file from the drive, when it is small enough to be one (at most STATUS_MAX_BYTES) and holds a
     * JSON object; null otherwise. It is a file on a drive, which anyone who can write to the drive can write: what it
     * says is shown (through MoveCore.familyRows) and never acted on. A drive that has gone is the caller's to know.
     */
    private fun readStatus(dest: Dest, folder: String): JSONObject? {
        val rel = MoveCore.ROOT + "/" + folder + "/" + MoveCore.STATUS
        return try {
            val size = dest.size(rel)
            if (size <= 0 || size > MoveCore.STATUS_MAX_BYTES) return null
            val text = readSmall(dest, rel, MoveCore.STATUS_MAX_BYTES) ?: return null
            if (nestedDeep(text)) null else JSONObject(text)
        } catch (e: DriveGone) { throw e } catch (e: SignIn) { throw e }
        catch (e: IOException) { null } catch (e: org.json.JSONException) { null } catch (e: StackOverflowError) { null }
    }

    /** A status file is flat. Text with brackets nested deeper than this is not one, and is not handed to the JSON reader (which reads nested text by calling itself). */
    private fun nestedDeep(text: String, max: Int = 16): Boolean {
        var depth = 0
        var quoted = false
        var i = 0
        while (i < text.length) {
            val c = text[i]
            if (quoted) { if (c == '\\') i++ else if (c == '"') quoted = false }
            else if (c == '"') quoted = true
            else if (c == '{' || c == '[') { if (++depth > max) return true }
            else if (c == '}' || c == ']') depth--
            i++
        }
        return false
    }

    // -------------------------------------------------------------------------------------------- check my backup

    private enum class CopyState { INTACT, DAMAGED, SKIP }
    private class CheckStop : RuntimeException()

    private fun dropEntry(idx: JSONObject, e: JSONObject) {
        val files = idx.getJSONArray("files")
        for (k in 0 until files.length()) if (files.opt(k) === e) { files.remove(k); return }
    }

    /**
     * One copy on the drive against what the index recorded when it was made: its length, then its SHA-256 read back
     * whole. Only a file counts as a copy: a folder in its place is none (a destination answers -1 for its size).
     * DAMAGED only when two looks in a row disagree with the record and the drive still answers with the marker of the
     * backup's drive: a drive that went away, or another drive in its place, shows no copies at all, so DriveGone is
     * thrown and nothing is called damaged. SKIP: it cannot be looked at just now (a read the drive refused); it stays
     * unjudged and comes first again next time. A cloud signed in from the phone is asked what it holds and nothing is
     * downloaded: the copy is right when the cloud still has a file there with the recorded size and, where the cloud
     * gives a SHA-256 of the stored file, that hash. SignIn (the cloud wants a sign-in) is thrown as it is. CheckStop:
     * `halt` said so, between looks or between the pieces of a file.
     */
    private fun copyState(dest: Dest, driveId: String, full: String, size: Long, sha: String, buf: ByteArray, halt: () -> Boolean): CopyState {
        val cloud = dest.kind == "onedrive" || dest.kind == "dropbox"
        for (look in 1..2) {
            try {
                if (halt()) throw CheckStop()
                if (cloud) {
                    val told = dest.remoteHash(full)
                    val holds = told?.size ?: dest.size(full)
                    if (holds == size && (told?.kind != "sha256" || told.value.equals(sha, ignoreCase = true))) return CopyState.INTACT
                    continue
                }
                if (dest.size(full) != size) continue
                val md = MessageDigest.getInstance("SHA-256")
                var got = 0L
                dest.read(full, 0).use { ins ->
                    while (true) {
                        if (halt()) throw CheckStop()
                        val k = ins.readChunk(buf)
                        if (k <= 0) break
                        md.update(buf, 0, k)
                        got += k
                        if (got > size) break
                    }
                }
                if (got == size && hexOf(md.digest()).equals(sha, ignoreCase = true)) return CopyState.INTACT
            } catch (e: DriveGone) { throw e } catch (e: SignIn) { throw e } catch (e: IOException) { return CopyState.SKIP }
        }
        val marker = try { DriveCheck.readMarker(dest) } catch (e: IOException) { throw DriveGone(e) }
        if (marker != driveId) throw DriveGone()
        return CopyState.DAMAGED
    }

    /**
     * Where the original of a damaged copy stands. "here": a file is at its place, so nothing is lost while the drive's
     * copy is made again. "gone": nothing is there, in a place that is (the drive had the only copy; also when the
     * index names no place, or the "copy" is the original itself). "unknown": it cannot be told just now (ARK Cleanup
     * may not look there, the name is one no path can hold, or it was on a storage volume or in a folder of the
     * person's own that is not there now): the copy is left for next time. It is only looked at, never read or opened,
     * and a link is never followed.
     */
    private fun original(dest: Dest, full: String, e: JSONObject, s: BackupSettings): String {
        val src = e.opt("source") as? String
        if (src == null || !src.startsWith("/")) return "gone"
        val st = try {
            Files.readAttributes(File(src).toPath(), BasicFileAttributes::class.java, LinkOption.NOFOLLOW_LINKS)
        } catch (x: NoSuchFileException) {
            return if (unplugged(src, s)) "unknown" else "gone"
        } catch (x: AccessDeniedException) {
            return "unknown"
        } catch (x: FileSystemException) {      // a file where a folder of the path should be: nothing can be there
            return if (x.reason?.contains("Not a directory") == true) { if (unplugged(src, s)) "unknown" else "gone" } else "unknown"
        } catch (x: IOException) {
            return "unknown"
        } catch (x: RuntimeException) {         // InvalidPathException, SecurityException
            return "unknown"
        }
        try {
            if (dest.isOriginal(full, src)) return "gone"
        } catch (x: IOException) { return "unknown" } catch (x: RuntimeException) { return "unknown" }
        return if (st.isRegularFile) "here" else "gone"
    }

    /**
     * Was this file on storage that is not there now: inside a folder of the person's own that is missing (an SD card
     * or a USB stick that is out), or on a storage volume (`storage`/{volume}/...) that is not mounted?
     */
    internal fun unplugged(src: String, s: BackupSettings, storage: String = STORAGE): Boolean {
        if (s.added.any { a -> val top = a.path.trimEnd('/'); (src == top || src.startsWith("$top/")) && !File(top).isDirectory }) return true
        val top = storage.trimEnd('/')
        if (top.isEmpty() || !src.startsWith("$top/")) return false
        val volume = src.substring(top.length + 1).substringBefore('/')
        return volume.isNotEmpty() && src.length > top.length + 1 + volume.length + 1 && !File("$top/$volume").isDirectory
    }

    /**
     * Moves a copy that reads wrong out of the way, under MoveCore.damagedName (the first of 1 to 9 that is free), so
     * the good copy the next backup makes can have its name. A rename, never a delete. A copy that is gone, or a drive
     * that refuses, leaves things as they are (the new copy then becomes "name (2)").
     */
    private fun putAside(dest: Dest, full: String) {
        val folder = full.substringBeforeLast('/')
        val name = full.substringAfterLast('/')
        try {
            if (dest.size(full) < 0) return
            for (n in 1..9) {
                val aside = folder + "/" + MoveCore.damagedName(name, n)
                if (dest.size(aside) < 0) { dest.rename(full, aside); return }
            }
        } catch (e: IOException) { /* it stays where it is */ }
    }

    /**
     * Read copies back from the drive, those left alone longest first (MoveCore.checkCandidates, then checkPick; the
     * entry a copy's name means is the first index entry naming it), and compare each with what the index recorded
     * (SPEC.md "Check my backup").
     *
     * An intact copy gets "checked". A damaged one: when its original is here and is a file the backup copies today, the
     * copy is put aside and leaves the index, so the next backup copies the original again (counted damaged); when its
     * original is here but no longer backed up, the entry is marked "damaged" and stays (also counted damaged: nothing is
     * lost); when its original is gone, the entry is marked "damaged" and the file is counted lost, by name. A marked
     * entry no longer counts as a copy anywhere (MoveCore.isDamaged). When the original cannot be told, the copy is
     * skipped, as are copies that cannot be read just now; they come first again next time. Nothing here removes an
     * original or deletes anything on the drive.
     *
     * It stops between files, and between the pieces of a file, when `stop` says so or the turn's time is up; a copy it
     * was reading then stays unjudged. When the drive goes away (or another drive answers in its place) it stops and
     * says gone. Its findings are kept only while the backup still has this drive, and checkedAt moves on only when it
     * went through everything it picked and the index held copies to check (`readable`: the index on the drive could be
     * read, loadIndex; else copies is -1). A check of nothing is no check, and is not dated.
     */
    private fun checkCopies(dest: Dest, idx: JSONObject, dev: String, drive: DriveRec, nowS: Long, maxFiles: Int, maxBytes: Long, byItself: Boolean,
                            untilMs: Long, readable: Boolean = true, stop: () -> Boolean): CheckFound {
        val devdir = MoveCore.ROOT + "/" + MoveCore.deviceFolder(dev)
        val s = store.load()
        val avoid = driveRoot(dest, drive)
        val all = idx.entries()
        val first = HashMap<String, JSONObject>()
        for (e in all) { val r = e.opt("remote"); if (r is String && r !in first) first[r] = e }
        val cands = MoveCore.checkCandidates(all)
        val copies = if (readable) cands.size else -1
        val sizes = cands.associate { it.id to it.size }
        // Android: a copy an automatic check could not read to its end within a turn is left to the check from the screen.
        val later = if (byItself) s.checkLater.toSet() else emptySet()
        val pick = MoveCore.checkPick(cands.filter { it.id !in later }, nowS * 1000, maxFiles, maxBytes)
        checkDone = 0; checkTotal = pick.size
        val stamp = isoOf(nowS)
        val indexRel = devdir + "/" + MoveCore.INDEX
        val names = ArrayList<String>()
        val judged = HashSet<String>()
        val cut = ArrayList<String>()
        val buf = ByteArray(MoveCore.CHUNK)
        var checked = 0; var damaged = 0; var lost = 0; var skipped = 0; var dirty = 0
        var stopped = false; var gone = false
        var timeUp = false
        val halt = { if (stop()) true else if (mono() >= untilMs) { timeUp = true; true } else false }
        for (remote in pick) {
            if (halt()) { stopped = true; break }
            val e = first.getValue(remote)
            val full = "$devdir/$remote"
            val began = mono()
            try {
                val state = copyState(dest, drive.id, full, sizes.getValue(remote), e.optString("sha256"), buf, halt)
                val where = if (state == CopyState.DAMAGED) original(dest, full, e, s) else ""
                when {
                    state == CopyState.SKIP || where == "unknown" -> skipped++
                    state == CopyState.INTACT -> { e.put("checked", stamp); checked++; dirty++; judged.add(remote) }
                    where == "here" && wouldBackUp(e.optString("source"), s, avoid) -> {
                        putAside(dest, full)
                        dropEntry(idx, e)
                        checked++; damaged++; dirty++; judged.add(remote)
                    }
                    else -> {
                        e.put("damaged", stamp)
                        checked++; dirty++; judged.add(remote)
                        if (where == "here") damaged++ else { lost++; names.add(remote.substringAfterLast('/')) }
                    }
                }
            } catch (x: CheckStop) {
                // Android: a turn is short. A copy that had a fair go and still could not be read to its end is left to the check by hand.
                if (byItself && timeUp && mono() - began >= fairGoMs) cut.add(remote)
                stopped = true
            } catch (x: DriveGone) {
                skipped++; stopped = true; gone = true
            } catch (x: SignIn) {               // a cloud that wants a sign-in answers no more today: as gone
                skipped++; stopped = true; gone = true
            } catch (x: Exception) {            // one entry the index got wrong never stops the check
                skipped++
            } finally {
                checkDone++
            }
            if (stopped) break
            // SPEC.md: the index is rewritten every 20 judged copies and at the end.
            if (dirty >= 20) { dest.writeText(indexRel, jsonText(idx, 1)); dirty = 0 }
        }
        if (dirty > 0) try { dest.writeText(indexRel, jsonText(idx, 1)) } catch (x: IOException) { /* what was found is still said; the copies are simply read again next time */ }
        val complete = !stopped
        store.change {
            if (it.driveId != drive.id) return@change          // another drive (or none) now: these findings are not its own
            if (damaged > 0 || lost > 0 || complete) {
                it.damaged = it.damaged + damaged; it.lost = it.lost + lost; it.lostNames = names + it.lostNames
                if (complete && copies > 0) it.checkedAt = nowS
            }
            val before = it.checkLater
            if (cut.isNotEmpty() || before.any { r -> r in judged }) it.checkLater = (cut + before.filter { r -> r !in judged }).distinct()
        }
        return CheckFound(checked, damaged, lost, names, skipped = skipped, complete = complete, gone = gone, copies = copies)
    }

    /** Takes the drive for work started from the screen, as Make room now does. Throws when a move or the backup has it. */
    private fun hold() {
        if (moveBusy()) throw MoveError(MOVE_BUSY)
        synchronized(lock) {
            if (running) throw MoveError(BUSY)
            running = true
            takeover = false
            halted = false
        }
    }

    private fun release() {
        auto = null
        running = false
        synchronized(lock) { lock.notifyAll() }
    }

    /**
     * Runs [block] holding the drive, as Make room now does: Bring everything back from the screen, so no backup turn,
     * check or Make room works on the drive meanwhile (the Mac holds its work lock for it). Throws the busy words
     * (BUSY, MOVE_BUSY) when the backup or a move has the drive.
     */
    fun <T> holding(block: () -> T): T {
        hold()
        try { return block() } finally { release() }
    }

    private fun checkHeld(maxFiles: Int, maxBytes: Long): CheckFound {
        val s = store.load()
        val drive = drives.get(s.driveId) ?: throw MoveError("choose a drive first")
        val dest = makeDest(drive)
        var idx: JSONObject? = null
        try {
            dest.connect()
            if (DriveCheck.readMarker(dest) != drive.id) throw DriveGone()
            val dev = device()
            val (read, readable) = loadIndex(dest, dev)
            idx = read
            val f = checkCopies(dest, read, dev, drive, now() / 1000, maxFiles, maxBytes, byItself = false, untilMs = Long.MAX_VALUE, readable = readable) { takeover || halted }
            return CheckFound(f.checked, f.damaged, f.lost, f.names,
                MoveCore.checkText(f.checked.toLong(), (f.damaged + f.lost).toLong(), drive.label, f.skipped.toLong(), f.copies.toLong()),
                skipped = f.skipped, complete = f.complete, gone = f.gone, copies = f.copies)
        } finally {
            remember(idx, drive)
            try { dest.close() } catch (e: Exception) { }
        }
    }

    /**
     * Check my backup, as the person asked for it: a bigger helping than an automatic run takes. Works in the caller's
     * thread and returns what it found, with the sentence that says so. Throws MoveError when the drive cannot be
     * reached (SignIn: sign in again first) or ARK Cleanup is busy with a move or the backup.
     */
    fun checkNow(maxFiles: Int = MoveCore.CHECK_NOW_FILES, maxBytes: Long = MoveCore.CHECK_NOW_BYTES): CheckFound {
        hold()
        try { return checkHeld(maxFiles, maxBytes) } finally { release() }
    }

    /**
     * Check my backup, from the screen: works in the background; status() shows how far it is ("Checking: {done} of
     * {n}") and, afterwards, what it found (lastCheck, status().checkLine). Copies that were put aside are made again
     * straight away, by a run like Back up now. False: nothing was started, because a move, the backup, Make room or
     * another check is at work; unless it is a check of its own, the check line then says why ("Could not check your
     * backup: ARK Cleanup is busy with the backup; try again in a moment."). `onDone` is called on the check's own
     * thread when all of it has ended.
     */
    fun startCheck(onDone: (CheckFound) -> Unit = {}): Boolean {
        try { hold() } catch (e: MoveError) {
            if (checkThread?.isAlive != true) lastCheck = CheckFound(error = e.reason)
            return false
        }
        lastCheck = null
        checkDone = 0; checkTotal = 0
        checking = true
        checkThread = thread(isDaemon = true, name = "ark-cleanup-check") {
            var found = CheckFound(error = "the check was stopped")
            try {
                found = checkHeld(MoveCore.CHECK_NOW_FILES, MoveCore.CHECK_NOW_BYTES)
                lastCheck = found
                checking = false
                if (found.damaged > 0 && !takeover && !halted) doTurn("manual", Long.MAX_VALUE)
            } catch (e: MoveError) {
                found = CheckFound(error = e.reason)
            } catch (e: Exception) {            // the screen must never wait on a job that silently died
                found = CheckFound(error = e.message?.takeIf { it.isNotEmpty() } ?: e.javaClass.simpleName)
            } finally {
                lastCheck = found
                checking = false
                checkDone = 0; checkTotal = 0
                release()
                try { onDone(found) } catch (e: Exception) { }
            }
        }
        return true
    }

    /** Waits for a check started with startCheck to end (at most `ms`), and returns what it found. */
    fun waitCheck(ms: Long): CheckFound? {
        checkThread?.join(ms)
        return lastCheck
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
     * The candidates: index entries marked kept, with a sound `remote` and not marked damaged (no copy at all), whose
     * original is still on the phone with the recorded size and date and is a file the backup would copy today. The
     * index is a file on the drive: it may point at such files, and can never choose anything else to remove.
     */
    private fun candidates(idx: JSONObject, s: BackupSettings, avoid: String?): List<Cand> = idx.entries().mapNotNull { e ->
        if (!e.optBoolean("kept", false) || !Restore.sound(e) || MoveCore.isDamaged(e)) return@mapNotNull null
        val source = e.opt("source") as? String ?: return@mapNotNull null
        val st = try { if (source.startsWith("/")) sources.stat(source) else null } catch (x: Exception) { null } ?: return@mapNotNull null
        if (st.size != e.optLong("size", -1) || st.mtime != e.optLong("mtime", -1)) return@mapNotNull null
        if (!wouldBackUp(source, s, avoid)) return@mapNotNull null
        Cand(e.optString("remote") + "\u0000" + source, e, source, st.size, st.mtime, isoMs(e.optString("moved")))
    }

    /**
     * Keeps this device's index on the phone, for roomPreview: only while the backup still has the drive it was read
     * from (the person may choose another drive while a run or a check is at work).
     */
    private fun remember(idx: JSONObject?, drive: DriveRec) {
        if (idx == null || store.load().driveId != drive.id) return
        try { writeJson(cache, idx) } catch (e: Exception) { }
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
                if (++dirty >= 20) { dest.writeText(indexRel, jsonText(idx, 1)); dirty = 0 }
            }
        } finally {
            rooming = false
            if (dirty > 0) try { dest.writeText(indexRel, jsonText(idx, 1)) } catch (e: MoveError) { /* a stale "kept" is harmless: the original is gone, so nothing picks it */ }
        }
        return RoomResult(freed, count)
    }

    /**
     * Make room now: removes every original that is safely backed up, each only after its copy on the drive has been
     * read again and found the same. Long: call it from a background thread; status() says "Making room: {done} of {n}".
     * Throws MoveError when the drive cannot be reached (SignIn: sign in again first), when no drive is chosen, when
     * ARK Cleanup is busy with a move, the backup or a check (BUSY, MOVE_BUSY), or while copies a check found damaged
     * wait for OK (roomDamaged).
     */
    fun makeRoomNow(): RoomResult {
        val s = store.load()
        val drive = drives.get(s.driveId) ?: throw MoveError("choose a drive first")
        if (s.damaged > 0 || s.lost > 0) throw MoveError(roomDamaged(drive.label))     // SPEC.md "Not while copies are damaged"
        hold()          // busy: "ARK Cleanup is busy with the backup; try again in a moment" (SPEC.md's wording)
        val dest = makeDest(drive)
        var idx: JSONObject? = null
        try {
            dest.connect()
            if (DriveCheck.readMarker(dest) != drive.id) throw DriveGone()
            val dev = device()
            idx = readIndex(dest, dev)
            return makeRoom(dest, idx, dev, drive, s, "all", Long.MAX_VALUE) { takeover || halted }.also { lastRoom = it }
        } finally {
            remember(idx, drive)
            try { dest.close() } catch (e: Exception) { }
            running = false
            synchronized(lock) { lock.notifyAll() }
        }
    }

    companion object {
        /** {device} in the shared wording. */
        const val DEVICE_WORD = "phone"
        /** {system}: what this app writes into its status file. */
        const val SYSTEM = "Android"
        /** All of a status file that the phone keeps: what MoveCore.familyRows shows. */
        private val STATUS_KEYS = listOf("device", "system", "files", "bytes", "recent", "lastOk")
        /** Check my backup or Make room now while the backup, Make room or a check is at work (SPEC.md's wording table). */
        const val BUSY = "ARK Cleanup is busy with the backup; try again in a moment"
        /** The same while a move started by hand has the drive. */
        const val MOVE_BUSY = "ARK Cleanup is busy with another move; try again in a moment"
        /**
         * Why Make room removes nothing while copies a check found damaged wait for OK (SPEC.md "Not while copies are
         * damaged"). The screen says "Could not make room: {this}.".
         */
        fun roomDamaged(drive: String): String = "some copies on ${drive.ifEmpty { "the drive" }} are damaged; press OK first"
        /** Where Android mounts its storage volumes: a file below one that is not mounted now cannot be told gone. */
        const val STORAGE = "/storage"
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

    /**
     * Every device folder on the drive with a readable index, this device's own first. An entry Check my backup marked
     * damaged is no copy to bring back (review-delta §2 H: Bring everything back never uses one).
     */
    fun list(dest: Dest, thisDevice: String): List<RestoreFolder> {
        val mine = MoveCore.deviceFolder(thisDevice)
        val out = ArrayList<RestoreFolder>()
        for (name in dest.listDirs(MoveCore.ROOT)) {
            val idx = try { dest.readText(MoveCore.ROOT + "/" + name + "/" + MoveCore.INDEX)?.let { JSONObject(it) } } catch (e: org.json.JSONException) { null } ?: continue
            val all = idx.entries().filter { sound(it) && !MoveCore.isDamaged(it) }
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
        return MoveCore.soundRemote(r)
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
            try {
                val t = target(folder, e, base)
                if (!(t.canonicalPath.startsWith(basePath + File.separator))) { failed++; continue }   // never outside the storage
                var (to, here) = place(t, e.optLong("size", -1), e.optLong("mtime", 0))
                if (here) { already++; continue }
                var n = 2
                while (!taken.add(to.path)) to = File(t.parentFile, MoveCore.collisionName(t.name, n++))   // two entries, one name: side by side
                todo.add(Todo(e, to))
            } catch (x: IOException) {
                failed++
            } catch (x: RuntimeException) {     // a name from the index that no path can hold (InvalidPathException): that entry only
                failed++
            }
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
