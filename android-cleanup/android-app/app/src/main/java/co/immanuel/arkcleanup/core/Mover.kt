/* ARK Cleanup for Android: Move to a drive. Copy the chosen files to a drive, check every copy, and only then remove
 * the originals, for good (move-spec/SPEC.md "The move"; the reference is mac-cleanup/ark_cleanup/mover.py).
 *
 * Files go biggest first in 4 MiB chunks, each chunk hashed and recorded in a journal (filesDir/moves/<id>.json), so a
 * move carries on where it stopped after a pause, a lost Wi-Fi, the app being closed or the phone restarting. A copy is
 * read back and compared chunk by chunk; only a copy that passed is kept, and only then is the original removed. A bin
 * would keep the space taken: the drive holds the copy.
 *
 * Pure Kotlin: no Android here, so the JVM tests run it against a temp folder. The phone supplies the files (Sources),
 * the destinations (net/, FolderDest), the battery, the heat and the Wi-Fi figures.
 */
package co.immanuel.arkcleanup.core

import org.json.JSONArray
import org.json.JSONObject
import java.io.File
import java.io.FileNotFoundException
import java.io.IOException
import java.io.InputStream
import java.nio.file.NoSuchFileException
import java.security.MessageDigest
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale
import java.util.TimeZone
import java.util.UUID
import kotlin.math.sqrt

// ------------------------------------------------------------------------------------------------ records

fun nowIso(): String = SimpleDateFormat("yyyy-MM-dd'T'HH:mm:ss'Z'", Locale.US).apply { timeZone = TimeZone.getTimeZone("UTC") }.format(Date())

private fun hex(b: ByteArray): String = b.joinToString("") { "%02x".format(it) }
fun sha256(b: ByteArray, len: Int = b.size): String = hex(MessageDigest.getInstance("SHA-256").apply { update(b, 0, len) }.digest())
fun fileId(source: String): String = hex(MessageDigest.getInstance("SHA-1").digest(source.toByteArray(Charsets.UTF_8))).take(16)

private fun JSONObject.str(k: String, d: String = ""): String = if (has(k) && !isNull(k)) optString(k, d) else d
private fun JSONObject.strOrNull(k: String): String? = if (has(k) && !isNull(k)) optString(k) else null
private fun JSONObject.boolOrNull(k: String): Boolean? = if (has(k) && !isNull(k)) optBoolean(k) else null
private fun Any?.orNull(): Any = this ?: JSONObject.NULL

/** How fast a drive is (SPEC.md "The check before a move"). */
data class Speed(val writeBps: Double, val readBps: Double, val perFileS: Double, val measured: String) {
    fun json(): JSONObject = JSONObject().put("writeBps", writeBps).put("readBps", readBps).put("perFileS", perFileS).put("measured", measured)
    companion object {
        fun of(o: JSONObject?): Speed? = o?.let { Speed(it.optDouble("writeBps", 0.0), it.optDouble("readBps", 0.0), it.optDouble("perFileS", 0.0), it.str("measured")) }
    }
}

/** A drive ARK Cleanup has checked, known by the id in its marker. No passwords here: they are kept apart, encrypted. */
data class DriveRec(
    val id: String = "",
    /** "folder" (a USB drive on the phone), "smb" or "ftp". */
    val kind: String,
    val label: String,
    val path: String = "",
    /** A USB drive's volume id, to find it again when Android mounts it under another path. */
    val volume: String = "",
    val host: String = "",
    val port: Int = 0,
    val share: String = "",
    val base: String = "/",
    val user: String = "",
    val guest: Boolean = false,
    /** FTP: null until the first connection says whether the server took AUTH TLS. */
    val tls: Boolean? = null,
    /** FTPS: the SHA-256 of the server's certificate the first time, so a different one later is refused. */
    val pin: String = "",
    val fs: String? = null,
    val speed: Speed? = null,
    val lastSeen: String = "",
    /** FTP: a server the person typed that is not on the home network (SPEC.md "Servers beyond home"). Only such a drive may leave it. */
    val beyond: Boolean = false,
    /** A server beyond home that does not encrypt, used because the person agreed. */
    val plainOk: Boolean = false,
) {
    val network: Boolean get() = kind != "folder"
    /** OneDrive or Dropbox, signed in from the phone. */
    val cloud: Boolean get() = kind == "onedrive" || kind == "dropbox"
    /** A drive on the home network: reached over the home Wi-Fi only, through the guard. */
    val home: Boolean get() = (kind == "smb" || kind == "ftp") && !beyond
    /** A cloud, or a server beyond home: reached over the internet. */
    val internet: Boolean get() = cloud || (kind == "ftp" && beyond)
    /** The address in the form the person can type again. */
    val address: String get() = when (kind) {
        "ftp" -> "ftp://" + host + (if (port != 21 && port > 0) ":$port" else "") + (base.takeIf { it != "/" } ?: "")
        "smb" -> host + (if (port != 445 && port > 0) ":$port" else "") + (if (share.isNotEmpty()) "/$share" else "")
        "onedrive", "dropbox" -> label
        else -> path
    }

    fun json(): JSONObject = JSONObject().put("id", id).put("kind", kind).put("label", label).put("path", path).put("volume", volume)
        .put("host", host).put("port", port).put("share", share).put("base", base).put("user", user).put("guest", guest)
        .put("tls", tls.orNull()).put("pin", pin).put("fs", fs.orNull()).put("speed", speed?.json().orNull()).put("lastSeen", lastSeen)
        .put("beyond", beyond).put("plainOk", plainOk)

    companion object {
        fun of(o: JSONObject): DriveRec = DriveRec(o.str("id"), o.str("kind", "folder"), o.str("label"), o.str("path"), o.str("volume"), o.str("host"),
            o.optInt("port", 0), o.str("share"), o.str("base", "/"), o.str("user"), o.optBoolean("guest", false), o.boolOrNull("tls"), o.str("pin"),
            o.strOrNull("fs"), Speed.of(o.optJSONObject("speed")), o.str("lastSeen"), o.optBoolean("beyond", false), o.optBoolean("plainOk", false))
    }
}

/** One file in the Moved list, for Bring back. */
data class MovedRec(
    val id: String, val name: String, val source: String, val remote: String, val driveId: String, val driveLabel: String,
    val size: Long, val mtime: Long, val sha256: String, val moved: String, val broughtBack: String? = null, val broughtTo: String? = null,
) {
    fun json(): JSONObject = JSONObject().put("id", id).put("name", name).put("source", source).put("remote", remote).put("driveId", driveId)
        .put("driveLabel", driveLabel).put("size", size).put("mtime", mtime).put("sha256", sha256).put("moved", moved)
        .put("broughtBack", broughtBack.orNull()).put("broughtTo", broughtTo.orNull())
    companion object {
        fun of(o: JSONObject) = MovedRec(o.str("id"), o.str("name"), o.str("source"), o.str("remote"), o.str("driveId"), o.str("driveLabel"),
            o.optLong("size"), o.optLong("mtime"), o.str("sha256"), o.str("moved"), o.strOrNull("broughtBack"), o.strOrNull("broughtTo"))
    }
}

/**
 * JSON text for a file: as org.json writes it, but with a lone surrogate (half of a UTF-16 pair, as in a name from a
 * drive's index that no path can hold) written as a \u escape. org.json writes one as it is and UTF-8 has no bytes for
 * it, so the file would hold "?" in its place. Writing the index, a status file or a file of the app's own therefore
 * never changes such a name, and never fails on one (as the Mac reference's json_text falls back to \u escapes).
 */
internal fun jsonText(o: JSONObject, indent: Int = 0): String {
    val text = if (indent > 0) o.toString(indent) else o.toString()
    var out: StringBuilder? = null
    var i = 0
    while (i < text.length) {
        val c = text[i]
        if (Character.isHighSurrogate(c) && i + 1 < text.length && Character.isLowSurrogate(text[i + 1])) {
            out?.append(c)?.append(text[i + 1])
            i += 2
            continue
        }
        if (Character.isSurrogate(c)) {
            if (out == null) out = StringBuilder(text.length + 16).append(text, 0, i)
            out.append(String.format(Locale.ROOT, "\\u%04x", c.code))
        } else out?.append(c)
        i++
    }
    return out?.toString() ?: text
}

internal fun writeJson(f: File, o: JSONObject) {
    f.parentFile?.mkdirs()
    val tmp = File(f.parentFile, f.name + ".tmp")
    java.io.FileOutputStream(tmp).use { out -> out.write(jsonText(o).toByteArray(Charsets.UTF_8)); out.flush(); out.fd.sync() }
    if (!tmp.renameTo(f)) { f.delete(); if (!tmp.renameTo(f)) throw IOException("could not save ${f.name}") }
}

internal fun readJson(f: File): JSONObject? = try { if (f.isFile) JSONObject(f.readText(Charsets.UTF_8)) else null } catch (e: Exception) { null }

/** drives.json: every drive ARK Cleanup has checked. */
class Drives(private val file: File) {
    @Synchronized fun all(): List<DriveRec> {
        val a = readJson(file)?.optJSONArray("drives") ?: return emptyList()
        return (0 until a.length()).mapNotNull { a.optJSONObject(it)?.let(DriveRec::of) }.filter { it.id.isNotEmpty() }
    }
    fun get(id: String): DriveRec? = all().firstOrNull { it.id == id }
    @Synchronized fun remember(rec: DriveRec): DriveRec {
        val list = listOf(rec) + all().filter { it.id != rec.id }
        writeJson(file, JSONObject().put("v", 1).put("drives", JSONArray(list.map { it.json() })))
        return rec
    }
    @Synchronized fun forget(id: String): DriveRec? {
        val list = all()
        writeJson(file, JSONObject().put("v", 1).put("drives", JSONArray(list.filter { it.id != id }.map { it.json() })))
        return list.firstOrNull { it.id == id }
    }
}

/** moved.json: every file moved to a drive. */
class MovedList(private val file: File) {
    @Synchronized fun all(): List<MovedRec> {
        val a = readJson(file)?.optJSONArray("moved") ?: return emptyList()
        return (0 until a.length()).mapNotNull { a.optJSONObject(it)?.let(MovedRec::of) }
    }
    fun get(id: String): MovedRec? = all().firstOrNull { it.id == id }
    @Synchronized fun add(rec: MovedRec) {
        val list = listOf(rec) + all().filterNot { it.source == rec.source && it.remote == rec.remote && it.driveId == rec.driveId && it.broughtBack == null }
        save(list.take(20000))
    }
    @Synchronized fun update(id: String, change: (MovedRec) -> MovedRec): MovedRec? {
        var hit: MovedRec? = null
        save(all().map { if (it.id == id) change(it).also { c -> hit = c } else it })
        return hit
    }
    private fun save(list: List<MovedRec>) = writeJson(file, JSONObject().put("v", 1).put("moved", JSONArray(list.map { it.json() })))
}

// ------------------------------------------------------------------------------------------------ the phone's files

/** The files being moved, on the phone. A source is an absolute path, or (picked through Android) a content:// address. */
interface Sources {
    /** Size and date now, or null when it is no longer there. */
    fun stat(source: String): Stat?
    fun open(source: String): InputStream
    /** Removes it for good. Returns the bytes that came back. */
    fun remove(source: String): Long
}

/** Plain files, reached by path. */
object FileSources : Sources {
    override fun stat(source: String): Stat? = FileFolder.entryOf(File(source))?.takeIf { !it.isDir }?.let { Stat(it.size, it.mtime) }
    override fun open(source: String): InputStream = java.io.FileInputStream(source)
    override fun remove(source: String): Long {
        val f = File(source)
        val n = f.length()
        if (!f.delete() && f.exists()) throw IOException("Android did not remove it.")
        return n
    }
}

// ------------------------------------------------------------------------------------------------ the job

/** One file of a move, as the journal keeps it. */
class MoveFile(
    val id: String, val item: String, val source: String, val name: String,
    var size: Long, var mtime: Long, var remote: String,
    @Volatile var state: String = "waiting", @Volatile var offset: Long = 0,
    val chunks: MutableList<String> = ArrayList(), var sha256: String = "", var reason: String = "", var freed: Long = 0,
    var gone: Int = 0, var goneAt: Long = -1,
    /** A cloud's upload session (OneDrive: its address; Dropbox: its id), in place of a part file. */
    var session: String = "",
    /** OneDrive's quickXorHash of the whole file, kept beside the SHA-256 while copying there. */
    var qx: String = "",
    /** How often a copy checked by the cloud's own hash has been sent again (once at most). */
    var tries: Int = 0,
    /** The file found under this name on the drive was another one: do not take it for this file again. */
    var skipFinal: Boolean = false,
    /** What the cloud said the copy holds when it was checked ("kind:value"), for Make room's later look. */
    var cloudHash: String = "",
) {
    fun json(): JSONObject = JSONObject().put("id", id).put("item", item).put("source", source).put("name", name).put("size", size).put("mtime", mtime)
        .put("remote", remote).put("state", state).put("offset", offset).put("chunks", JSONArray(chunks)).put("sha256", sha256).put("reason", reason)
        .put("freed", freed).put("gone", gone).put("goneAt", goneAt).put("session", session).put("qx", qx).put("tries", tries).put("skipFinal", skipFinal)
        .put("cloudHash", cloudHash)
    companion object {
        fun of(o: JSONObject): MoveFile {
            val c = o.optJSONArray("chunks") ?: JSONArray()
            return MoveFile(o.str("id"), o.str("item"), o.str("source"), o.str("name"), o.optLong("size"), o.optLong("mtime"), o.str("remote"),
                o.str("state", "waiting"), o.optLong("offset"), (0 until c.length()).mapTo(ArrayList()) { c.getString(it) }, o.str("sha256"),
                o.str("reason"), o.optLong("freed"), o.optInt("gone"), o.optLong("goneAt", -1), o.str("session"), o.str("qx"), o.optInt("tries"),
                o.optBoolean("skipFinal"), o.str("cloudHash"))
        }
    }
}

/** A thing the person chose: one file, or a folder whose files all go. */
class ItemRec(val path: String, val dir: Boolean, val files: List<String>) {
    fun json(): JSONObject = JSONObject().put("path", path).put("dir", dir).put("files", JSONArray(files))
    companion object {
        fun of(o: JSONObject): ItemRec { val a = o.optJSONArray("files") ?: JSONArray(); return ItemRec(o.str("path"), o.optBoolean("dir"), (0 until a.length()).map { a.getString(it) }) }
    }
}

class Job(
    val id: String, val created: String, @Volatile var status: String, var interrupted: Boolean, var drive: DriveRec, val device: String,
    val probe: Speed?, val files: List<MoveFile>, val items: Map<String, ItemRec>,
    var error: String = "", var closed: Boolean = false, var pausedBattery: Boolean = false,
    /** The person tapped Pause: nothing carries it on by itself. */
    var held: Boolean = false,
    /** The drive no longer took the password: the move waits, paused, until the person signs in again at Carry on. */
    var signIn: Boolean = false,
    /** "move", or "backup": the originals stay (SPEC.md "Back up by itself"). */
    val mode: String = "move",
) {
    fun json(): JSONObject = JSONObject().put("v", 1).put("id", id).put("created", created).put("status", status).put("interrupted", interrupted)
        .put("drive", drive.json()).put("device", device).put("probe", probe?.json().orNull()).put("files", JSONArray(files.map { it.json() }))
        .put("items", JSONObject().apply { items.forEach { (k, v) -> put(k, v.json()) } }).put("error", error).put("closed", closed)
        .put("pausedBattery", pausedBattery).put("held", held).put("signIn", signIn).put("mode", mode)
    companion object {
        fun of(o: JSONObject): Job? {
            if (o.optInt("v") != 1) return null
            val fa = o.optJSONArray("files") ?: return null
            val io = o.optJSONObject("items") ?: JSONObject()
            return Job(o.str("id"), o.str("created"), o.str("status"), o.optBoolean("interrupted"), DriveRec.of(o.optJSONObject("drive") ?: return null),
                o.str("device"), Speed.of(o.optJSONObject("probe")), (0 until fa.length()).map { MoveFile.of(fa.getJSONObject(it)) },
                io.keys().asSequence().associateWith { ItemRec.of(io.getJSONObject(it)) }, o.str("error"), o.optBoolean("closed"),
                o.optBoolean("pausedBattery"), o.optBoolean("held"), o.optBoolean("signIn"), o.str("mode", "move"))
        }
    }
}

/** A thing the person picked, as the screens know it. */
class Picked(val id: String, val tier: Int, val folder: Folder, val entry: Entry)

class LeftOut(var scraps: Int = 0, var gone: Int = 0, var unreadable: Int = 0) { val total: Int get() = scraps + gone + unreadable }

/** What the check found, and what would go. Nothing is moved yet. */
class Plan(
    val id: String, val drive: DriveRec, val device: String, val files: List<MoveFile>, val items: Map<String, ItemRec>, val leftOut: LeftOut,
    val free: Long, val fs: String?, val fit: MoveCore.Fit, val speed: Speed, val estimate: MoveCore.Estimate?,
) { val bytes: Long get() = files.sumOf { it.size } }

/** What the drive check returns. */
class CheckResult(val id: String, val free: Long, val fs: String?, val speed: Speed?)

class FileRow(val id: String, val name: String, val size: Long, val state: String, val text: String)

/** Everything the moving and done screens show. */
class MoveState(
    val status: String, val interrupted: Boolean, val held: Boolean, val id: String, val drive: DriveRec, val folder: String,
    val files: List<FileRow>, val count: Int, val moved: Int, val stayed: Int, val reasons: List<String>, val bytes: Long, val movedBytes: Long,
    val freed: Long, val progress: Double, val speed: Double, val eta: String?, val advice: List<String>, val error: String,
    /** Paused until the person signs in to the drive again (SPEC.md: a password that no longer works never fails the move). */
    val signIn: Boolean = false,
) {
    val finished: Boolean get() = status == "done" || status == "stopped" || status == "failed"
    val active: Boolean get() = status == "starting" || status == "running" || status == "waiting"
}

// ------------------------------------------------------------------------------------------------ the check before a move

object DriveCheck {
    const val PROBE_BYTES = 32 * 1024 * 1024
    const val PROBE_SECONDS = 8.0

    fun readMarker(dest: Dest): String? = try {
        dest.readText(MoveCore.ROOT + "/" + MoveCore.MARKER)?.let { JSONObject(it).optString("id").takeIf { id -> id.isNotEmpty() } }
    } catch (e: org.json.JSONException) { null }

    /** Write speed, read speed and the cost of one file (SPEC.md). */
    fun probe(dest: Dest): Speed {
        val rel = MoveCore.ROOT + "/.ark-speedtest"
        val block = ByteArray(1024 * 1024).also { java.util.Random().nextBytes(it) }
        var t0 = System.nanoTime()
        var n = 0L
        dest.openWriter(rel, 0).use { w ->
            while (n < PROBE_BYTES && (System.nanoTime() - t0) / 1e9 < PROBE_SECONDS) { w.write(block, 0, block.size); n += block.size }
            w.commit()
        }
        val writeS = maxOf((System.nanoTime() - t0) / 1e9, 1e-3)
        t0 = System.nanoTime()
        var m = 0L
        dest.read(rel).use { ins ->
            val buf = ByteArray(1024 * 1024)
            while (true) {
                val r = ins.read(buf)
                if (r < 0) break
                m += r
                if ((System.nanoTime() - t0) / 1e9 > PROBE_SECONDS) break
            }
        }
        val readS = maxOf((System.nanoTime() - t0) / 1e9, 1e-3)
        dest.delete(rel)
        t0 = System.nanoTime()
        val names = (0 until 5).map { MoveCore.ROOT + "/.ark-probe-$it" }
        for (name in names) dest.openWriter(name, 0).use { it.write(byteArrayOf('x'.code.toByte()), 0, 1); it.commit() }
        val perFile = (System.nanoTime() - t0) / 1e9 / 5
        for (name in names) dest.delete(name)
        return Speed(n / writeS, if (m > 0) m / readS else 0.0, perFile, nowIso())
    }

    /**
     * Do two drive records name the same place (SPEC.md "The backup's id at another place")? The same kind and, for a
     * drive plugged in or a folder, the same volume when both records have one, else the same path; for SMB, the same
     * host (letter case aside), port, share (letter case aside) and folder; for FTP, the same host (letter case aside),
     * port and folder; for a cloud, the same folder.
     */
    fun samePlace(a: DriveRec, b: DriveRec): Boolean {
        if (a.kind != b.kind) return false
        fun folder(s: String) = s.trimEnd('/').ifEmpty { "/" }
        return when (a.kind) {
            "folder" -> if (a.volume.isNotEmpty() && b.volume.isNotEmpty()) a.volume == b.volume else a.path.trimEnd('/') == b.path.trimEnd('/')
            "smb" -> a.host.equals(b.host, ignoreCase = true) && a.port == b.port && a.share.equals(b.share, ignoreCase = true) && folder(a.base) == folder(b.base)
            "ftp" -> a.host.equals(b.host, ignoreCase = true) && a.port == b.port && folder(a.base) == folder(b.base)
            else -> folder(a.base) == folder(b.base) && a.path.trimEnd('/') == b.path.trimEnd('/')
        }
    }

    /**
     * [check]'s `vet` for a drive chosen for `purpose` ("move", "backup" or "restore"): a drive that carries the
     * backup's id (`backupId`) at another place than the remembered drive throws [HoldsBackup] before anything is
     * written there, unless it was chosen for the backup itself (setting it up, or Change, which may move the backup to
     * a copy of its folder). A drive whose id is not the backup's passes. SPEC.md "The backup's id at another place".
     */
    fun holdsBackup(rec: DriveRec, purpose: String, backupId: String, drives: Drives): (String) -> Unit = { found ->
        if (purpose != "backup" && backupId.isNotEmpty() && found == backupId) {
            val known = drives.get(found)
            if (known != null && !samePlace(known, rec)) throw HoldsBackup(rec.label, known.label)
        }
    }

    /**
     * Connect, make sure ARK Cleanup's folders and the marker are there, and measure the drive.
     *
     * `expect`: signing in again to the backup's drive (SPEC.md "Signing in again proves the drive"). Its marker must
     * be that id: another one, or none, throws [NotThisDrive] (`label`: the drive's name, for the words) before
     * anything is written, so no marker is ever made on whatever answered at the drive's address. `vet`: called with
     * the marker's id when the drive has one, before anything is written ([holdsBackup]); it throws to refuse the drive.
     */
    fun check(dest: Dest, device: String, measure: Boolean = true, expect: String? = null, label: String = "", vet: ((String) -> Unit)? = null): CheckResult {
        dest.connect()
        val found = readMarker(dest)
        if (expect != null && found != expect) throw NotThisDrive(label)
        if (found != null) vet?.invoke(found)
        dest.makedirs(MoveCore.ROOT)
        var id = found ?: readMarker(dest)
        if (id == null) {
            id = UUID.randomUUID().toString()
            dest.writeText(MoveCore.ROOT + "/" + MoveCore.MARKER, JSONObject().put("app", "ARK Cleanup").put("v", 1).put("id", id).put("created", nowIso()).toString())
        }
        dest.makedirs(MoveCore.ROOT + "/" + MoveCore.deviceFolder(device))
        ensureReadme(dest)
        return CheckResult(id, dest.free(), dest.fs(), if (measure) probe(dest) else null)
    }
}

/**
 * A small text file on a drive, read whole only when it is no longer than `max` bytes and sound UTF-8. Null: it is
 * longer, or not text. Never more than max + 1 bytes are taken from the drive, whatever the drive says its size is.
 * Throws MoveError when the drive cannot be asked (or the place is a link, which is never read through).
 */
internal fun readSmall(dest: Dest, rel: String, max: Int): String? {
    val buf = ByteArray(max + 1)
    val n = dest.read(rel, 0).use { it.readChunk(buf) }
    if (n > max) return null
    return try {
        Charsets.UTF_8.newDecoder().onMalformedInput(java.nio.charset.CodingErrorAction.REPORT).onUnmappableCharacter(java.nio.charset.CodingErrorAction.REPORT)
            .decode(java.nio.ByteBuffer.wrap(buf, 0, n)).toString()
    } catch (e: java.nio.charset.CharacterCodingException) { null }
}

/** A Read me longer than this is not the app's own, and is not read. */
private const val README_MAX = 64 * 1024

/**
 * Make sure the drive explains itself (SPEC.md "The drive explains itself"): write MoveCore.readmeText() into ARK
 * Cleanup's folder when MoveCore.readmeDue says so, from the SHA-256 of the file's own bytes: when there is none, or
 * the file there is exactly a text an earlier version wrote (`old`, MoveCore.README_OLD). Anything else of that name
 * is left as it is: the current text, a file the family made or wrote notes in, one longer than 64 KiB (never read
 * past that), a folder, or a link (never written through). True when it was written. Never fails a check or a run: a
 * drive that refuses it simply has no Read me.
 */
fun ensureReadme(dest: Dest, old: Collection<String> = MoveCore.README_OLD): Boolean {
    val rel = MoveCore.ROOT + "/" + MoveCore.README
    return try {
        val size = dest.size(rel)
        var digest: String? = null
        if (size >= 0) {
            if (size > README_MAX) return false
            val buf = ByteArray(README_MAX + 1)
            val n = dest.read(rel, 0).use { it.readChunk(buf) }
            if (n > README_MAX) return false
            digest = sha256(buf, n)
        } else if (MoveCore.README in dest.listDirs(MoveCore.ROOT)) {
            return false                // a folder of that name: every destination says -1 for a folder, and it is left alone
        }
        if (!MoveCore.readmeDue(digest, old)) return false
        dest.writeText(rel, MoveCore.readmeText())
        true
    } catch (e: IOException) {          // MoveError is one: the drive refused, went away, or a link sits in that place
        false
    }
}

// ------------------------------------------------------------------------------------------------ the engine

/** Wi-Fi figures for "what's slowing this down", read without location (data/Discovery.kt). */
class WifiFigures(val rssi: Int?, val linkMbps: Int?, val band: String?)

/**
 * One move at a time. run() works in the caller's thread until the move is done, stopped, failed, or (with a
 * deadline) paused at the end of a step; the screens read state() from any thread.
 */
class Mover(
    private val dir: File,
    private val sources: Sources,
    private val makeDest: (DriveRec) -> Dest,
    private val battery: () -> Pair<Int?, Boolean?> = { null to null },
    private val hot: () -> Boolean = { false },
    private val wifi: () -> WifiFigures? = { null },
    /** A USB drive Android mounted again under another path: find it by its marker. */
    private val relocate: (DriveRec) -> File? = { null },
    /** Tells the phone's media index that a file is gone. */
    private val onRemoved: (String) -> Unit = {},
    /** Every file of a picked thing is moved: the screens drop it from their lists. */
    private val onItemMoved: (String) -> Unit = {},
    private val retryMs: List<Long> = listOf(2000, 4000, 8000, 15000, 30000),
    /** The journal is written at most this often while copying, and at every change of state (SPEC.md: 2 s). */
    private val saveEveryMs: Long = 2000,
    /**
     * "move", or "backup": the same journal, chunks and check, but the original stays and the index entry says "kept".
     * A backup never waits inside a run: a drive that is gone or full, a sign-in that no longer works or a low battery
     * ends the run, paused, with the reason in job.error (wait_drive, full, sign_in, paused_battery).
     */
    private val mode: String = "move",
    sharedDrives: Drives? = null,
    sharedMoved: MovedList? = null,
    /** Asked between chunks: true ends the run at the end of the current step (a backup making way, or its conditions gone). */
    private val yieldNow: () -> Boolean = { false },
) {
    val drives = sharedDrives ?: Drives(File(dir, "drives.json"))
    val moved = sharedMoved ?: MovedList(File(dir, "moved.json"))
    private val backup = mode == "backup"
    private val movesDir = File(dir, "moves")
    private val lock = Object()

    @Volatile var job: Job? = null
        private set
    private var dest: Dest? = null
    private var plans = HashMap<String, Plan>()
    @Volatile private var pauseFlag = false
    @Volatile private var stopFlag = false
    @Volatile private var running = false
    @Volatile private var deadline = Long.MAX_VALUE
    private var lastSave = 0L
    private var index: JSONObject? = null
    private var indexDirty = 0
    private var indexAt = 0L

    // speed
    private val samples = mapOf("write" to ArrayDeque<Long>(), "read" to ArrayDeque<Long>())
    private val curSec = hashMapOf("write" to -1L, "read" to -1L)
    private val curBytes = hashMapOf("write" to 0L, "read" to 0L)
    @Volatile private var phase = "write"
    @Volatile private var lastProgress = System.nanoTime()
    private var batteryNow: Pair<Int?, Boolean?> = null to null
    private var batteryAt = 0L
    private var hotNow = false
    private var hotAt = 0L
    private val verified = HashMap<String, Long>()

    private class PauseSignal : RuntimeException()
    private class StopSignal : RuntimeException()
    private class StepOver : RuntimeException()
    private class Leave(val code: String) : RuntimeException()

    init { loadInterrupted() }

    private fun secs(): Long = System.nanoTime() / 1_000_000_000L
    private fun mono(): Long = System.nanoTime() / 1_000_000L

    private fun resetSpeed() {
        samples.values.forEach { it.clear() }
        curSec.keys.forEach { curSec[it] = -1L; curBytes[it] = 0L }
        phase = "write"; lastProgress = System.nanoTime(); batteryAt = 0; hotAt = 0
        synchronized(verified) { verified.clear() }
    }

    private fun progress(n: Long, ph: String) {
        val sec = secs()
        synchronized(samples) {
            val q = samples.getValue(ph)
            if (curSec[ph] == sec) curBytes[ph] = curBytes.getValue(ph) + n
            else {
                if (curSec.getValue(ph) >= 0) {
                    q.addLast(curBytes.getValue(ph))
                    val gap = sec - curSec.getValue(ph) - 1
                    if (gap in 1..3) repeat(gap.toInt()) { q.addLast(0) }
                    while (q.size > 30) q.removeFirst()
                }
                curSec[ph] = sec; curBytes[ph] = n
            }
        }
        phase = ph
        lastProgress = System.nanoTime()
    }

    private fun speedOf(ph: String): Double {
        synchronized(samples) {
            val q = samples.getValue(ph)
            if (q.isNotEmpty()) return q.sum().toDouble() / q.size
        }
        val p = job?.probe ?: return 0.0
        return if (ph == "write") p.writeBps else p.readBps
    }

    private fun hasSamples(ph: String): Boolean = synchronized(samples) { samples.getValue(ph).isNotEmpty() }

    private fun cv(): Double {
        val s = synchronized(samples) { samples.getValue(phase).toList() }
        if (s.size < 3) return 0.0
        val mean = s.sum().toDouble() / s.size
        if (mean <= 0) return 0.6
        val sd = sqrt(s.sumOf { (it - mean) * (it - mean) } / s.size)
        return sd / mean
    }

    // -- the journal
    private fun journal(j: Job) = File(movesDir, j.id + ".json")

    private fun save(force: Boolean = false) {
        val j = job ?: return
        val t = mono()
        if (force || t - lastSave >= saveEveryMs) {
            synchronized(lock) { writeJson(journal(j), j.json()) }
            lastSave = t
        }
    }

    private fun loadInterrupted() {
        val list = movesDir.listFiles { f -> f.name.endsWith(".json") }?.mapNotNull { readJson(it)?.let(Job::of) }?.filter { it.mode == mode } ?: return
        for (j in list.sortedByDescending { it.created }) {
            if (backup && (job != null || j.status in setOf("done", "stopped", "failed"))) { journal(j).delete(); continue }   // a backup shows no result to close
            if (backup) { j.status = "paused"; job = j; continue }
            if (j.status in setOf("running", "waiting", "paused", "starting")) {
                if (j.status != "paused") j.interrupted = true
                j.status = "paused"
                job = j
                return
            }
            if (j.status in setOf("done", "stopped", "failed") && !j.closed) { job = j; return }
        }
    }

    // -- planning and starting
    fun busy(): Boolean = running || job?.status in setOf("starting", "running", "waiting", "paused")

    /**
     * Turn what the person picked into the files to move, biggest first. Safe-to-clean scraps are left out (there is
     * nothing to keep), and folders become the files inside them. `relative` gives a file's path for remote_path.
     */
    fun planFiles(items: List<Picked>, device: String, sourceOf: (Folder, Entry) -> String?, relative: (String, String) -> String): Triple<List<MoveFile>, Map<String, ItemRec>, LeftOut> {
        val files = ArrayList<MoveFile>()
        val itemRecs = LinkedHashMap<String, ItemRec>()
        val left = LeftOut()
        val seen = HashSet<String>()
        fun add(folder: Folder, e: Entry, display: String, itemId: String, ids: MutableList<String>) {
            val src = sourceOf(folder, e) ?: run { left.unreadable++; return }
            if (!seen.add(src)) return
            val st = try { folder.stat(e) } catch (x: Exception) { null } ?: run { left.gone++; return }
            files.add(MoveFile(fileId(src), itemId, src, e.name, st.size, st.mtime, MoveCore.remotePath(device, relative(src, display))))
            ids.add(fileId(src))
        }
        fun walk(folder: Folder, display: String, itemId: String, ids: MutableList<String>, depth: Int) {
            if (depth > 64) return
            val list = try { folder.list() } catch (x: IOException) { left.unreadable++; return }
            for (e in list) if (e.isDir) walk(folder.folder(e), "$display/${e.name}", itemId, ids, depth + 1) else add(folder, e, "$display/${e.name}", itemId, ids)
        }
        for (it in items) {
            if (it.tier == 1) { left.scraps++; continue }
            val ids = ArrayList<String>()
            val root = sourceOf(it.folder, it.entry) ?: it.folder.location + "/" + it.entry.name
            val display = (it.folder.file(it.entry)?.path) ?: (it.folder.location.trimEnd('/') + "/" + it.entry.name)
            if (it.entry.isDir) walk(it.folder.folder(it.entry), display, it.id, ids, 0) else add(it.folder, it.entry, display, it.id, ids)
            if (ids.isNotEmpty()) itemRecs[it.id] = ItemRec(root, it.entry.isDir, ids)
        }
        files.sortWith(compareByDescending<MoveFile> { it.size }.thenBy { it.source })
        return Triple(files, itemRecs, left)
    }

    /** Check the drive and work out what goes, with room and time. Nothing is moved yet. `vet`: as [DriveCheck.check]'s. */
    fun plan(items: List<Picked>, rec: DriveRec, device: String, sourceOf: (Folder, Entry) -> String?, relative: (String, String) -> String,
             vet: ((String) -> Unit)? = null): Plan {
        if (busy() && job?.status !in setOf("done", "stopped", "failed")) throw MoveError("a move is already running")
        val d = makeDest(rec)
        val info = try { DriveCheck.check(d, device, d.measured, vet = vet) } finally { try { d.close() } catch (e: Exception) { } }
        val speed = info.speed ?: Speed(0.0, 0.0, 0.0, nowIso())
        val tls = (d as? TlsAware)?.tls ?: rec.tls
        val pin = (d as? TlsAware)?.pin ?: rec.pin
        val drive = drives.remember(rec.copy(id = info.id, fs = info.fs, speed = speed, lastSeen = nowIso(), tls = tls, pin = pin))
        val (files, itemRecs, left) = planFiles(items, device, sourceOf, relative)
        val fit = MoveCore.fitCheck(info.free, files.map { MoveCore.FitItem(it.id, it.size) }, info.fs)
        val est = MoveCore.estimate(files.sumOf { it.size }, files.size.toLong(), speed.writeBps, speed.readBps, speed.perFileS, true, 0.0)
        val p = Plan(UUID.randomUUID().toString().take(12), drive, device, files, itemRecs, left, info.free, info.fs, fit, speed, est)
        synchronized(lock) { plans = hashMapOf(p.id to p) }
        return p
    }

    /**
     * Check a drive and remember it without planning a move: for Back up by itself and Bring everything back (the Mac's
     * /api/drives/check). The same check as before a move (the marker, this phone's folder, the Read me), without the
     * speed test. Answers the drive as it is remembered, and its free room (-1: it does not say). `expect`: signing in
     * again to the backup's drive, whose marker must be there ([DriveCheck.check]); refused, nothing is remembered.
     * `vet`: as [DriveCheck.check]'s ([DriveCheck.holdsBackup]); refused, nothing is remembered either.
     */
    fun checkDrive(rec: DriveRec, device: String, expect: String? = null, vet: ((String) -> Unit)? = null): Pair<DriveRec, Long> {
        val d = makeDest(rec)
        val info = try { DriveCheck.check(d, device, measure = false, expect = expect, label = rec.label, vet = vet) } finally { try { d.close() } catch (e: Exception) { } }
        val tls = (d as? TlsAware)?.tls ?: rec.tls
        val pin = (d as? TlsAware)?.pin ?: rec.pin
        // The speed measured before an earlier move stays; a drive seen for the first time has none yet.
        val speed = rec.speed ?: drives.get(info.id)?.speed
        return drives.remember(rec.copy(id = info.id, fs = info.fs, speed = speed, lastSeen = nowIso(), tls = tls, pin = pin)) to info.free
    }

    /** Make the move from a plan (only the files in `only`, when given). run() then does it. */
    fun begin(planId: String, only: Collection<String>? = null): Job {
        synchronized(lock) {
            if (job?.status in setOf("done", "stopped", "failed")) close()
            if (busy()) throw MoveError("a move is already running")
            val p = plans.remove(planId) ?: throw MoveError("that check is out of date; choose the drive again")
            val keep = only?.toSet()
            val files = if (keep == null) p.files else p.files.filter { it.id in keep }
            if (files.isEmpty()) throw MoveError("nothing to move")
            val ids = files.map { it.id }.toSet()
            val items = p.items.mapValues { (_, v) -> ItemRec(v.path, v.dir, v.files.filter { it in ids }) }.filterValues { it.files.isNotEmpty() }
            val j = Job(UUID.randomUUID().toString().replace("-", ""), nowIso(), "starting", false, p.drive, p.device, p.drive.speed, files, items)
            job = j
            save(force = true)
            return j
        }
    }

    /** Backup: the next files to copy to the drive. The originals stay. runWith() then does it. */
    fun beginBackup(drive: DriveRec, device: String, files: List<MoveFile>): Job {
        synchronized(lock) {
            if (!backup) throw MoveError("not a backup")
            if (running) throw MoveError("a backup is already running")
            job?.let { journal(it).delete() }
            val j = Job(UUID.randomUUID().toString().replace("-", ""), nowIso(), "starting", false, drive, device, null, files, emptyMap(), mode = "backup")
            job = j
            save(force = true)
            return j
        }
    }

    /** Backup: forget the journal (the batch is done, or its drive is no longer the backup's). */
    fun dropJob() { synchronized(lock) { if (!running) { job?.let { journal(it).delete() }; job = null } } }

    fun pause() { pauseFlag = true; synchronized(lock) { job?.held = true; wakeUp() } }

    /** End the run at the end of the current step and leave the move paused, to be carried on later. */
    fun endStep() { deadline = 0; synchronized(lock) { wakeUp() } }

    /** Carry on after Pause (or after the app was closed). The caller then calls run() again if nothing is running. */
    fun carryOn() {
        synchronized(lock) {
            pauseFlag = false
            job?.let { it.held = false; it.interrupted = false; it.pausedBattery = false; it.signIn = false }
            wakeUp()
        }
        if (!running) save(force = true)
    }

    fun stop() {
        stopFlag = true
        synchronized(lock) { wakeUp() }
        if (!running) {
            val j = job ?: return
            if (j.status == "paused" || j.status == "starting") {
                dest = try { makeDest(j.drive).also { it.connect() } } catch (e: Exception) { null }
                finishStop()
                try { dest?.close() } catch (e: Exception) { }
                dest = null
            }
        }
    }

    /** The person has seen the result: forget the finished move. */
    fun close() {
        synchronized(lock) {
            val j = job ?: return
            if (j.status in setOf("done", "stopped", "failed")) {
                j.closed = true
                journal(j).delete()
                job = null
            }
        }
    }

    val isRunning: Boolean get() = running

    private fun wakeUp() = lock.notifyAll()

    private fun sleep(ms: Long) {
        synchronized(lock) { if (!stopFlag) lock.wait(ms.coerceAtLeast(1)) }
    }

    // -- the run
    private fun gate() {
        if (stopFlag) throw StopSignal()
        if (pauseFlag || job?.held == true) throw PauseSignal()
        if (mono() >= deadline) throw StepOver()
        if (yieldNow()) throw StepOver()
        val now = mono()
        if (now - batteryAt > 30_000) {
            batteryAt = now
            batteryNow = try { battery() } catch (e: Exception) { null to null }
            if (MoveCore.shouldPause(batteryNow.first, batteryNow.second)) { job?.pausedBattery = true; throw PauseSignal() }
        }
        if (now - hotAt > 10_000) { hotAt = now; hotNow = try { hot() } catch (e: Exception) { false } }
        if (hotNow) sleep(250)   // let the phone cool a little between chunks
    }

    /**
     * Do the move until it is finished, stopped or failed. With `untilMs` (a System.nanoTime()/1e6 time), stop at the
     * end of the current step when it passes and leave the move paused, to be carried on later (WorkManager steps).
     * Returns the status it ended with.
     */
    fun run(untilMs: Long = Long.MAX_VALUE): String = work(untilMs, null, null)

    /**
     * Backup: one turn on the caller's drive, already connected and checked by its marker, with the index the caller
     * has read. The drive is left open. Returns "done", or "paused" with the reason (or "") in job.error.
     */
    fun runWith(d: Dest, idx: JSONObject, untilMs: Long): String = work(untilMs, d, idx)

    private fun work(untilMs: Long, given: Dest?, idx: JSONObject?): String {
        val j: Job
        synchronized(lock) {
            j = job ?: return "idle"
            if (running) return j.status
            if (j.status in setOf("done", "stopped", "failed")) return j.status
            running = true
            stopFlag = false
            pauseFlag = j.held
            deadline = untilMs
        }
        resetSpeed()
        index = idx
        indexDirty = 0
        indexAt = mono()
        try {
            j.status = "running"; j.error = ""; j.interrupted = false
            save(force = true)
            if (given != null) dest = given else { dest = makeDest(j.drive); connectDest() }
            while (true) {
                val f = j.files.firstOrNull { it.state !in setOf("done", "failed", "skipped") } ?: break
                try {
                    gate()
                    doFile(f)
                } catch (e: PauseSignal) {
                    if (backup) throw Leave(if (j.pausedBattery) "paused_battery" else "")
                    j.status = "paused"
                    save(force = true)
                    waitPaused()
                    j.status = "running"
                    j.pausedBattery = false
                    save(force = true)
                } catch (e: SignIn) {
                    throw e   // the whole move waits for the person; this file is not to blame
                } catch (e: DriveGone) {
                    if (backup) throw Leave("wait_drive")
                    if (f.goneAt == f.offset) f.gone++ else { f.goneAt = f.offset; f.gone = 1 }
                    if (f.gone >= 4) {   // the drive answers again but keeps failing at the same place
                        deletePart(f)
                        f.state = "failed"; f.reason = Reasons.DRIVE_GONE
                        save(force = true)
                        continue
                    }
                    waitForDrive()
                } catch (e: DriveFull) {
                    deletePart(f)
                    if (backup) { f.state = "waiting"; f.offset = 0; f.chunks.clear(); throw Leave("full") }
                    f.state = "failed"; f.reason = Reasons.FULL; f.offset = 0; f.chunks.clear()
                    for (g in j.files) if (g.state in setOf("waiting", "copying", "copied", "checking")) {
                        if (g.state != "waiting") deletePart(g)
                        g.state = "skipped"; g.reason = Reasons.FULL
                    }
                    j.error = Reasons.FULL
                    save(force = true)
                } catch (e: MoveError) {
                    deletePart(f)
                    f.state = "failed"; f.reason = e.reason
                    save(force = true)
                } catch (e: FileNotFoundException) {
                    localFailed(f)
                } catch (e: NoSuchFileException) {
                    localFailed(f)
                } catch (e: SecurityException) {
                    deletePart(f)
                    f.state = "failed"; f.reason = Reasons.NOT_ALLOWED
                    save(force = true)
                } catch (e: IOException) {
                    localFailed(f)
                }
            }
            flushIndex(force = true)
            j.status = if (j.error.isNotEmpty()) "failed" else "done"
            save(force = true)
        } catch (e: StopSignal) {
            finishStop()
        } catch (e: StepOver) {
            flushIndexQuietly()
            j.status = "paused"
            save(force = true)
        } catch (e: Leave) {
            if (e.code != "wait_drive") flushIndexQuietly()
            j.status = "paused"; j.error = e.code
            save(force = true)
        } catch (e: SignIn) {
            // SPEC.md: a password that no longer works asks again at Carry on; it never fails the move.
            // A backup never asks from the background: it waits, and says so on its screen.
            if (backup) { j.status = "paused"; j.error = "sign_in" } else { j.status = "paused"; j.held = true; j.signIn = true }
            save(force = true)
        } catch (e: Exception) {   // the screen must never be left with a move that silently died
            if (backup) { j.status = "paused"; j.error = if (e is DriveGone) "wait_drive" else "failed" }
            else { j.status = "failed"; j.error = (e as? MoveError)?.reason ?: e.message ?: e.javaClass.simpleName }
            save(force = true)
        } finally {
            if (given == null) try { dest?.close() } catch (e: Exception) { }
            dest = null
            running = false
            synchronized(lock) { wakeUp() }
        }
        return j.status
    }

    private fun localFailed(f: MoveFile) {
        deletePart(f)
        val there = try { sources.stat(f.source) != null } catch (e: Exception) { false }
        if (there) { f.state = "failed"; f.reason = Reasons.NOT_ALLOWED } else { f.state = "skipped"; f.reason = Reasons.GONE }
        save(force = true)
    }

    private fun finishStop() {
        val j = job ?: return
        for (f in j.files) if (f.state in setOf("copying", "copied", "checking")) {
            deletePart(f)
            f.state = "waiting"; f.offset = 0; f.chunks.clear()
        }
        flushIndexQuietly()
        j.status = "stopped"
        save(force = true)
    }

    private fun waitPaused() {
        val j = job ?: return
        while (pauseFlag || j.held || j.pausedBattery) {
            if (stopFlag) throw StopSignal()
            if (mono() >= deadline) throw StepOver()
            sleep(2000)
            if (j.pausedBattery) {
                val (pct, charging) = try { battery() } catch (e: Exception) { null to null }
                if (charging == true || (pct != null && pct > 15)) j.pausedBattery = false
            }
        }
        batteryAt = mono()
    }

    private fun connectDest() {
        val j = job!!
        val mid = try {
            dest!!.connect()
            DriveCheck.readMarker(dest!!)
        } catch (e: DriveGone) {
            waitForDrive()
            return
        }
        if (mid != j.drive.id) throw MoveError("this is not the drive the move started on")
    }

    private fun waitForDrive() {
        val j = job!!
        j.status = "waiting"
        save(force = true)
        var i = 0
        while (true) {
            val delay = retryMs[minOf(i, retryMs.size - 1)]
            i++
            val end = mono() + delay
            while (mono() < end) {
                if (stopFlag) throw StopSignal()
                if (mono() >= deadline) throw StepOver()
                sleep(minOf(1000L, end - mono()))
            }
            try {
                try { dest?.close() } catch (e: Exception) { }
                if (j.drive.kind == "folder") relocate(j.drive)?.let { root ->
                    j.drive = j.drive.copy(path = root.path)
                    dest = makeDest(j.drive)
                }
                dest!!.connect()
                if (DriveCheck.readMarker(dest!!) == j.drive.id) {
                    j.status = "running"
                    index = null
                    save(force = true)
                    return
                }
            } catch (e: SignIn) {
                throw e
            } catch (e: IOException) {
                continue
            }
        }
    }

    // -- one file
    private fun paths(f: MoveFile): Triple<String, String, String> {
        val d = f.remote.substringBeforeLast('/', "")
        val name = f.remote.substringAfterLast('/')
        return Triple(d, f.remote, if (d.isEmpty()) MoveCore.partName(name) else d + "/" + MoveCore.partName(name))
    }

    private fun deletePart(f: MoveFile) {
        try { dest?.delete(paths(f).third) } catch (e: Exception) { }
        dropSession(f)
    }

    private fun dropSession(f: MoveFile) {
        if (f.session.isEmpty()) return
        try { (dest as? UploadSessions)?.dropSession(f.session) } catch (e: Exception) { }
        f.session = ""
    }

    private fun doFile(f: MoveFile) {
        if (f.state == "waiting" || f.state == "copying") copy(f)
        if (f.state == "copied" || f.state == "checking") check(f)
        if (f.state == "safe") { if (backup) record(f, kept = true) else remove(f) }
        if (f.state == "removed") record(f, kept = false)
    }

    /** Reads the phone's file once, keeping each chunk's hash and the whole file's: nothing is sent. */
    private fun hashLocal(f: MoveFile) {
        val whole = MessageDigest.getInstance("SHA-256")
        val qx = if (dest!!.wantsQuickXor) MoveCore.QuickXor() else null
        val buf = ByteArray(MoveCore.CHUNK)
        f.chunks.clear()
        var total = 0L
        sources.open(f.source).use { ins ->
            while (true) {
                gate()
                val n = ins.readChunk(buf)
                if (n <= 0) break
                f.chunks.add(sha256(buf, n)); whole.update(buf, 0, n); qx?.update(buf, 0, n)
                total += n
            }
        }
        if (total != f.size) throw MoveError(Reasons.CHANGED)
        f.offset = total
        f.sha256 = hex(whole.digest())
        f.qx = qx?.base64() ?: ""
    }

    private fun copy(f: MoveFile) {
        val d = dest!!
        val up = d as? UploadSessions
        val (dirRel, final, part) = paths(f)
        val st = sources.stat(f.source) ?: throw FileNotFoundException(f.source)
        val fresh = f.state == "waiting" || st.size != f.size || st.mtime != f.mtime
        if (fresh) { dropSession(f); f.size = st.size; f.mtime = st.mtime; f.offset = 0; f.chunks.clear() }
        if (MoveCore.isFat(d.fs()) && f.size > MoveCore.FAT_LIMIT) {
            f.state = "skipped"; f.reason = Reasons.FAT
            save(force = true)
            return
        }
        // SPEC.md: if the final file is already there with the right size, go straight to the check. (A cloud's
        // finished upload is there under the part name.)
        val complete = f.chunks.size.toLong() == MoveCore.chunkCount(f.size) && f.sha256.isNotEmpty()
        if (!fresh && complete && ((d.size(part) < 0 && d.size(final) == f.size) || (up != null && d.size(part) == f.size))) {
            f.state = "copied"
            save(force = true)
            return
        }
        // A backup that finds the file on the drive already (its index entry was lost before it was written, or
        // ARK Cleanup was installed again): work out the hashes here and go to the check. Nothing is sent twice.
        if (backup && fresh && !f.skipFinal && d.size(final) == f.size) {
            try { d.delete(part) } catch (e: MoveError) { }
            hashLocal(f)
            f.state = "copied"
            save(force = true)
            return
        }
        d.makedirs(dirRel)
        val held = if (fresh) -1L else if (up != null) (if (f.session.isEmpty()) -1L else up.sessionSize(f.session)) else d.size(part)
        var start = if (fresh) 0L else MoveCore.resumeFrom(f.offset, held)
        val whole = MessageDigest.getInstance("SHA-256")
        var qx = if (d.wantsQuickXor) MoveCore.QuickXor() else null
        val buf = ByteArray(MoveCore.CHUNK)
        sources.open(f.source).use { ins ->
            var keep = (start / MoveCore.CHUNK).toInt()
            var reopened: InputStream? = null
            for (i in 0 until keep) {
                val n = ins.readChunk(buf)
                if (i >= f.chunks.size || sha256(buf, n) != f.chunks[i]) {
                    start = 0; keep = 0; whole.reset()
                    if (qx != null) qx = MoveCore.QuickXor()
                    reopened = sources.open(f.source)
                    break
                }
                whole.update(buf, 0, n)
                qx?.update(buf, 0, n)
            }
            val src = reopened ?: ins
            try {
                while (f.chunks.size > keep) f.chunks.removeAt(f.chunks.size - 1)
                if (start == 0L) dropSession(f)
                f.offset = start
                f.state = "copying"
                save(force = true)
                // A session that is started afresh holds nothing, whatever the one before it held.
                val writer = if (up != null) up.openSession(part, f.session, start, if (f.session.isEmpty()) start else maxOf(held, start), f.size, f.mtime) else d.openWriter(part, start, truncate = true)
                writer.use { w ->
                    if (w is SessionWriter && w.session != f.session) { f.session = w.session; save(force = true) }
                    while (true) {
                        gate()
                        val n = src.readChunk(buf)
                        if (n <= 0) break
                        if (f.offset + n > f.size) throw MoveError(Reasons.CHANGED)   // it grew while it was being read
                        w.write(buf, 0, n)
                        w.commit()
                        f.chunks.add(sha256(buf, n))
                        whole.update(buf, 0, n)
                        qx?.update(buf, 0, n)
                        f.offset += n
                        progress(n.toLong(), "write")
                        save()
                    }
                    if (f.offset == f.size) (w as? SessionWriter)?.finish()
                }
            } finally {
                if (reopened != null) try { reopened.close() } catch (e: IOException) { }
            }
        }
        if (f.offset != f.size) throw MoveError(Reasons.CHANGED)
        f.sha256 = hex(whole.digest())
        f.qx = qx?.base64() ?: ""
        f.session = ""
        f.state = "copied"
        save(force = true)
    }

    private fun verify(rel: String, f: MoveFile): Pair<List<Int>, Long> {
        val bad = ArrayList<Int>()
        var total = 0L
        var i = 0
        synchronized(verified) { verified[f.id] = 0 }
        val buf = ByteArray(MoveCore.CHUNK)
        dest!!.read(rel, 0).use { ins ->
            while (true) {
                gate()
                val n = ins.readChunk(buf)
                if (n <= 0) break
                if (i >= f.chunks.size || sha256(buf, n) != f.chunks[i]) bad.add(i)
                total += n
                i++
                synchronized(verified) { verified[f.id] = total }
                progress(n.toLong(), "read")
            }
        }
        for (k in i until f.chunks.size) bad.add(k)
        return bad to total
    }

    private fun repair(part: String, f: MoveFile, bad: List<Int>, size: Long) {
        val d = dest!!
        val buf = ByteArray(MoveCore.CHUNK)
        if (d.randomWrite) {
            for (i in bad) {
                if (i >= f.chunks.size) continue
                sources.open(f.source).use { ins ->
                    skipFully(ins, i.toLong() * MoveCore.CHUNK)
                    val n = ins.readChunk(buf)
                    d.openWriter(part, i.toLong() * MoveCore.CHUNK, truncate = false).use { w -> w.write(buf, 0, n); w.commit() }
                }
            }
            if (size > f.size) d.openWriter(part, f.size, truncate = true).close()
        } else {
            val first = bad.minOrNull() ?: f.chunks.size
            sources.open(f.source).use { ins ->
                skipFully(ins, first.toLong() * MoveCore.CHUNK)
                d.openWriter(part, first.toLong() * MoveCore.CHUNK).use { w ->
                    while (true) {
                        val n = ins.readChunk(buf)
                        if (n <= 0) break
                        w.write(buf, 0, n)
                        progress(n.toLong(), "write")
                    }
                }
            }
        }
    }

    private fun skipFully(ins: InputStream, n: Long) {
        var left = n
        while (left > 0) {
            val s = ins.skip(left)
            if (s <= 0) { if (ins.read() < 0) throw MoveError(Reasons.CHANGED); left-- } else left -= s
        }
    }

    /** What the cloud's own hash of this file should be, from what the journal keeps; null when it cannot be told. */
    private fun expected(h: RemoteHash, f: MoveFile): String? = when (h.kind) {
        "sha256" -> f.sha256
        "dropbox" -> if (f.chunks.size.toLong() == MoveCore.chunkCount(f.size)) MoveCore.dropboxContentHash(f.chunks) else null
        "quickxor" -> f.qx
        else -> null
    }?.takeIf { it.isNotEmpty() }

    private fun same(h: RemoteHash, want: String): Boolean = if (h.kind == "quickxor") h.value == want else h.value.equals(want, ignoreCase = true)

    private fun check(f: MoveFile) {
        val d = dest!!
        val (dirRel, final0, part) = paths(f)
        var final = final0
        val alreadyFinal = d.size(part) < 0 && d.size(final) == f.size
        f.state = "checking"
        save(force = true)
        val target = if (alreadyFinal) final else part
        // SPEC.md "Cloud folders": the check asks the cloud for the file's hash instead of reading it back.
        val cloud = d.remoteHash(target)
        val want = cloud?.let { expected(it, f) }
        if (cloud != null && want != null) {
            if (!(same(cloud, want) && cloud.size == f.size)) {
                if (!alreadyFinal) d.delete(part)
                f.offset = 0; f.chunks.clear(); f.session = ""
                if (alreadyFinal) f.skipFinal = true   // not this file after all: copy it; the finish then picks a free name
                else if (f.tries >= 1) throw MoveError(Reasons.MISMATCH)
                else f.tries++                         // a cloud cannot be told which chunk: the whole file goes once more
                f.state = "waiting"
                save(force = true)
                return
            }
            f.cloudHash = cloud.kind + ":" + cloud.value
            synchronized(verified) { verified[f.id] = f.size }
        } else for (attempt in 1..2) {
            val (bad, size) = verify(target, f)
            if (bad.isEmpty() && size == f.size) break
            if (alreadyFinal) {
                // Not this file after all: copy it again from the start; the finish then picks a free name.
                f.state = "waiting"; f.offset = 0; f.chunks.clear(); f.skipFinal = true
                save(force = true)
                return
            }
            if (attempt == 2) {
                d.delete(part)
                f.offset = 0; f.chunks.clear()
                throw MoveError(Reasons.MISMATCH)
            }
            repair(part, f, bad, size)
        }
        if (!alreadyFinal) {
            // Finish: the real name, unless something else already has it.
            val existing = d.size(final)
            if (existing >= 0) {
                if (existing == f.size && sameContent(final, f)) d.delete(part)
                else {
                    // The first "name (n)" that is free; or one that already holds this very content (an earlier
                    // version of the file took the plain name), which then counts as done.
                    val name = final.substringAfterLast('/')
                    var n = 2
                    var twin = false
                    while (true) {
                        val cand = join(dirRel, MoveCore.collisionName(name, n))
                        val there = d.size(cand)
                        if (there < 0) break
                        if (there == f.size && sameContent(cand, f)) { twin = true; break }
                        n++
                    }
                    final = join(dirRel, MoveCore.collisionName(name, n))
                    f.remote = final
                    if (twin) d.delete(part) else d.rename(part, final)
                }
            } else d.rename(part, final)
        }
        d.setMtime(final, f.mtime)
        f.state = "safe"
        save(force = true)
    }

    private fun sameContent(rel: String, f: MoveFile): Boolean {
        val h = dest!!.remoteHash(rel)
        val want = h?.let { expected(it, f) }
        return if (h != null && want != null) same(h, want) else remoteHash(rel) == f.sha256
    }

    private fun join(dirRel: String, name: String) = if (dirRel.isEmpty()) name else "$dirRel/$name"

    private fun remoteHash(rel: String): String {
        val md = MessageDigest.getInstance("SHA-256")
        val buf = ByteArray(1024 * 1024)
        dest!!.read(rel).use { ins -> while (true) { val n = ins.read(buf); if (n < 0) break; md.update(buf, 0, n) } }
        return hex(md.digest())
    }

    private fun remove(f: MoveFile) {
        val st = sources.stat(f.source)
        if (st == null) {
            f.state = "removed"; f.freed = 0
            save(force = true)
            return
        }
        if (st.size != f.size || st.mtime != f.mtime) {
            f.state = "skipped"; f.reason = Reasons.CHANGED
            save(force = true)
            return
        }
        if (dest!!.size(f.remote) != f.size) throw MoveError(Reasons.MISMATCH)
        f.freed = sources.remove(f.source)
        f.state = "removed"
        save(force = true)
        try { onRemoved(f.source) } catch (e: Exception) { }
    }

    private fun indexRel(): String = MoveCore.ROOT + "/" + MoveCore.deviceFolder(job!!.device) + "/" + MoveCore.INDEX

    private fun record(f: MoveFile, kept: Boolean) {
        val j = job!!
        val devdir = MoveCore.ROOT + "/" + MoveCore.deviceFolder(j.device)
        if (index == null) index = readIndex(dest!!, j.device)
        val below = if (f.remote.startsWith("$devdir/")) f.remote.substring(devdir.length + 1) else f.remote
        val movedAt = nowIso()
        // SPEC.md: an app must keep entries and keys it does not know. Only this file's own entry is touched.
        val files = index!!.getJSONArray("files")
        var e: JSONObject? = null
        for (k in 0 until files.length()) { val o = files.optJSONObject(k) ?: continue; if (o.optString("remote") == below && o.optString("source") == f.source) { e = o; break } }
        if (e == null) e = JSONObject().also { files.put(it) }
        e.put("remote", below).put("source", f.source).put("size", f.size).put("mtime", f.mtime).put("sha256", f.sha256).put("moved", movedAt)
        if (kept) e.put("kept", true) else e.remove("kept")
        // A new copy: what Check my backup said of the one before (damaged, or when it was found right) is not about it.
        e.remove("damaged")
        e.remove("checked")
        indexDirty++
        // After every file whose original was removed; for kept files at least every 20 files or 60 s (and at the
        // end of the run): an entry lost there only costs a second check.
        flushIndex(force = !kept)
        if (!kept) moved.add(MovedRec(UUID.randomUUID().toString().replace("-", "").take(16), f.name, f.source, f.remote, j.drive.id, j.drive.label, f.size, f.mtime, f.sha256, movedAt))
        f.state = "done"
        save(force = true)
        if (!kept) itemCheck(f.item)
    }

    private fun flushIndex(force: Boolean) {
        val idx = index ?: return
        if (indexDirty == 0 || !(force || indexDirty >= 20 || mono() - indexAt >= 60_000)) return
        dest!!.writeText(indexRel(), jsonText(idx, 1))
        indexDirty = 0
        indexAt = mono()
    }

    private fun flushIndexQuietly() { try { if (dest != null) flushIndex(force = true) } catch (e: Exception) { /* an entry lost here only costs a second check */ } }

    private fun itemCheck(itemId: String) {
        val j = job!!
        val entry = j.items[itemId] ?: return
        val ids = entry.files.toSet()
        val files = j.files.filter { it.id in ids }
        if (files.isEmpty() || files.any { it.state != "done" }) return
        if (entry.dir && entry.path.startsWith("/")) {
            // A folder item: take away the folders inside it that its files left empty, then the folder itself. Never
            // anything above it.
            val root = File(entry.path)
            if (root.isDirectory) root.walkBottomUp().filter { it.isDirectory }.forEach { d -> if (d.list()?.isEmpty() == true) d.delete() }
        }
        try { onItemMoved(itemId) } catch (e: Exception) { }
    }

    // -- what the screen shows
    fun state(): MoveState? {
        val j = job ?: return null
        val rows = ArrayList<FileRow>(j.files.size)
        var bytesLeftWrite = 0L
        var filesLeft = 0L
        var doneBytes = 0L
        var prog = 0.0
        val total = j.files.sumOf { it.size }.coerceAtLeast(1)
        for (f in j.files) {
            val s = f.state
            val off = f.offset
            when (s) {
                "done", "removed", "safe" -> { prog += 2.0 * f.size; doneBytes += f.size }
                "copied", "checking" -> prog += f.size + (synchronized(verified) { verified[f.id] } ?: 0L)
                "copying" -> prog += off
            }
            if (s == "waiting" || s == "copying") { bytesLeftWrite += f.size - off; filesLeft++ }
            val text = when (s) {
                "waiting" -> "Waiting"
                "copying" -> "Copying ${if (f.size > 0) (100 * off / f.size) else 0}%"
                "copied", "checking" -> "Checking"
                "safe", "removed", "done" -> "Moved"
                "failed" -> "Couldn't move: ${f.reason}"
                "skipped" -> "Skipped: ${f.reason}"
                else -> ""
            }
            rows.add(FileRow(f.id, f.name, f.size, s, text))
        }
        val status = j.status
        val w = speedOf("write")
        val r = speedOf("read")
        val est = MoveCore.estimate(bytesLeftWrite, filesLeft, w, r, j.probe?.perFileS ?: 0.0, true, cv())
        var advice = emptyList<String>()
        if (status == "running") {
            val fig = if (j.drive.home) try { wifi() } catch (e: Exception) { null } else null
            val ph = phase
            val codes = MoveCore.diagnose(MoveCore.Sample(fig?.rssi, fig?.linkMbps, fig?.band, if (hasSamples(ph)) speedOf(ph) else null,
                (System.nanoTime() - lastProgress) / 1e9, batteryNow.first, batteryNow.second, hotNow))
            advice = codes.mapNotNull { MoveCore.ADVICE[it] }
        }
        if (status == "paused" && j.pausedBattery) advice = listOfNotNull(MoveCore.ADVICE["paused_battery"])
        val stayed = j.files.filter { it.state == "failed" || it.state == "skipped" }
        return MoveState(status, j.interrupted, j.held, j.id, j.drive, MoveCore.deviceFolder(j.device), rows, j.files.size,
            j.files.count { it.state == "done" }, stayed.size, stayed.map { it.reason }.distinct().sorted(), j.files.sumOf { it.size }, doneBytes,
            j.files.sumOf { it.freed }, prog / (2.0 * total), if (status == "running") speedOf(phase) else 0.0,
            if (est == null || status !in setOf("running", "waiting")) null else MoveCore.etaText(est.low, est.high), advice, j.error, j.signIn)
    }

    // -- bring back
    /**
     * Copy a moved file back to where it was (or, when that is not a plain path, into `fallback`), check its SHA-256,
     * set its date and mark it brought back. The copy on the drive stays. `free` tells the room in a folder.
     */
    fun bringBack(movedId: String, dest: Dest, fallback: File, free: (File) -> Long): File {
        val rec = moved.get(movedId) ?: throw MoveError("that file is not in the Moved list")
        try {
            dest.connect()
            if (DriveCheck.readMarker(dest) != rec.driveId) throw MoveError("this is not the drive the file was moved to")
            var target = if (rec.source.startsWith("/")) File(rec.source) else File(fallback, rec.name)
            val folder = target.parentFile ?: fallback
            folder.mkdirs()
            if (free(folder) < rec.size + 50L * 1024 * 1024) throw MoveError("there is not enough room on this phone to bring it back")
            val name = target.name
            var n = 2
            while (target.exists()) target = File(folder, MoveCore.collisionName(name, n++))
            val tmp = File(folder, MoveCore.partName(target.name))
            val md = MessageDigest.getInstance("SHA-256")
            try {
                java.io.FileOutputStream(tmp).use { out ->
                    dest.read(rec.remote).use { ins ->
                        val buf = ByteArray(1024 * 1024)
                        while (true) { val k = ins.read(buf); if (k < 0) break; out.write(buf, 0, k); md.update(buf, 0, k) }
                    }
                    out.flush(); out.fd.sync()
                }
                if (hex(md.digest()) != rec.sha256) throw MoveError(Reasons.MISMATCH)
                if (!tmp.renameTo(target)) throw IOException("Android did not allow it.")
            } finally {
                tmp.delete()
            }
            target.setLastModified(rec.mtime)
            moved.update(movedId) { it.copy(broughtBack = nowIso(), broughtTo = target.path) }
            return target
        } finally {
            try { dest.close() } catch (e: Exception) { }
        }
    }
}

/** The index of this device's files on a drive (SPEC.md "Index"), or a new one. Entries and keys of other apps stay as they are. */
fun readIndex(dest: Dest, device: String): JSONObject = loadIndex(dest, device).first

/**
 * [readIndex], and whether the index could be read: false when something is there that is not an index (not JSON, or
 * not an object with a "files" list; an empty file too) or that the drive would not let be read. Nothing there at all is
 * no index yet, and reads as true (SPEC.md "Check my backup", what it says).
 */
fun loadIndex(dest: Dest, device: String): Pair<JSONObject, Boolean> {
    val rel = MoveCore.ROOT + "/" + MoveCore.deviceFolder(device) + "/" + MoveCore.INDEX
    val text = dest.readText(rel)
    val idx = try { text?.let { JSONObject(it) } } catch (e: org.json.JSONException) { null } catch (e: StackOverflowError) { null }
    if (idx?.optJSONArray("files") != null) return idx to true
    // readText answers null both for nothing there and for a read the drive refused: its size tells them apart.
    val readable = text == null && try { dest.size(rel) < 0 } catch (e: Exception) { false }
    return JSONObject().put("app", "ARK Cleanup").put("v", 1).put("device", device).put("files", JSONArray()) to readable
}

/** "2026-12-03T10:00:00Z" as milliseconds since 1970; 0 when it cannot be read. */
fun isoMs(iso: String): Long = try { java.time.Instant.parse(iso).toEpochMilli() } catch (e: Exception) { 0L }

/** A destination that settles TLS while connecting (FTP): the plan keeps what it found. */
interface TlsAware {
    val tls: Boolean?
    val pin: String
}
