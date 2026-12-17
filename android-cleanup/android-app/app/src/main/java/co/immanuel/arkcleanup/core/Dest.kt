/* ARK Cleanup for Android: where "Move to a drive" writes (move-spec/SPEC.md).
 *
 * Every destination looks the same to the mover (Mover.kt): paths are "/"-separated and relative to the drive's top
 * folder (the share, the FTP folder, or the USB drive). A folder destination lives here, in pure Kotlin; the network
 * ones (SMB, FTP) live in net/, behind the home-network guard (net/LanGuard.kt).
 */
package co.immanuel.arkcleanup.core

import java.io.Closeable
import java.io.File
import java.io.FileNotFoundException
import java.io.FilterInputStream
import java.io.IOException
import java.io.InputStream
import java.io.RandomAccessFile
import java.nio.file.AtomicMoveNotSupportedException
import java.nio.file.Files
import java.nio.file.InvalidPathException
import java.nio.file.LinkOption
import java.nio.file.StandardCopyOption

/**
 * The reasons a file stays on the phone, in the words SPEC.md gives ("Couldn't move: …", "Skipped: …"). FAT and
 * NOT_ALLOWED are a file's own (MoveCore.cannotWhy): a backup counts such a file in `cannot`, not as a failure.
 */
object Reasons {
    const val FULL = "the drive is full"
    const val FAT = MoveCore.FAT32_REASON
    const val CHANGED = "the file changed while it was being moved"
    const val MISMATCH = "the copy on the drive did not match"
    const val DRIVE_GONE = "the drive stopped answering"
    const val REFUSED = "the drive would not accept it"
    const val NOT_ALLOWED = MoveCore.DENIED_REASON
    const val GONE = "it is no longer here"
}

/** A problem with plain words for the person. Every error a destination throws is one of these. */
open class MoveError(val reason: String = Reasons.REFUSED, cause: Throwable? = null) : IOException(reason, cause)
class DriveGone(cause: Throwable? = null) : MoveError(Reasons.DRIVE_GONE, cause)
class DriveFull(cause: Throwable? = null) : MoveError(Reasons.FULL, cause)
class Refused(reason: String = Reasons.REFUSED, cause: Throwable? = null) : MoveError(reason, cause)
class SignIn(cause: Throwable? = null) : MoveError("the user name or password was not accepted", cause)
class NotHome(val address: String) : MoveError("ARK Cleanup only looks for drives on your home network. $address is not on it.")
/**
 * Signing in again to the backup's drive found another drive at its address, or one with no marker (SPEC.md "Signing
 * in again proves the drive"): nothing was written there, and the backup keeps its drive. The words are the title and
 * the sentence under it, as one note.
 */
class NotThisDrive(drive: String) : MoveError(
    "This is not ${drive.ifEmpty { "your drive" }}. Another drive answers at its address. ARK Cleanup backs up only to the drive it " +
        "was set up with. If you replaced ${drive.ifEmpty { "the drive" }}, choose the new one with Change.")
/**
 * A drive chosen for a move or for Bring everything back carries the backup drive's id but is at another place: a copy
 * of its ARK Cleanup folder, or the same drive at another address (SPEC.md "The backup's id at another place"). Nothing
 * was written there, nothing is remembered, and the backup keeps its drive and its password. The words are the title
 * and the sentence under it, as one note.
 */
class HoldsBackup(drive: String, backup: String) : MoveError(
    "${drive.ifEmpty { "This drive" }} holds your backup. It has the same ARK Cleanup folder as ${backup.ifEmpty { "the drive" }}, the " +
        "drive your backup uses. To use it here, choose it for the backup with Change first.")
/** A server beyond home that does not encrypt, and the person has not agreed to that yet (SPEC.md "Servers beyond home"). Nothing was sent to it. */
class AskPlain(val address: String) : MoveError("this server does not encrypt")
/** A server beyond home whose certificate could not be checked, and the person has not accepted it yet. No user name or password was sent. */
class AskCert(val address: String, val fingerprint: String) : MoveError("its security certificate could not be checked")
/** The certificate is not the one the person accepted. ARK Cleanup stops; there is no way on from here but Forget this drive. */
class CertChanged(val address: String) : MoveError("this server's certificate has changed")
/** The server speaks only SMB1. ARK Cleanup never uses it (SPEC.md "SMB"). */
class Smb1Only(val address: String) : MoveError(SMB1_TITLE) {
    companion object {
        const val SMB1_TITLE = "This router only speaks an old, unsafe version of file sharing (SMB1)."
        fun text(address: String) = "ARK Cleanup will not use it. If your router also offers FTP, try ftp://$address. A firmware update or a NAS fixes it for good."
    }
}

interface DestWriter : Closeable {
    fun write(b: ByteArray, off: Int, len: Int)
    /** Make sure the drive has every byte written so far. True when that is confirmed (FTP cannot confirm). */
    fun commit(): Boolean
}

/** What a drive itself says a file holds, without a download (the clouds). kind: "sha256", "dropbox" (content_hash) or "quickxor". */
class RemoteHash(val kind: String, val value: String, val size: Long)

/** A cloud's own unfinished upload (SPEC.md "Cloud folders change three steps"). Bytes written before `held` are skipped: the cloud has them. */
interface SessionWriter : DestWriter {
    /** OneDrive: the session's address. Dropbox: its id. The journal keeps it before the first chunk goes. */
    val session: String
    /** Every byte was written: make the file. */
    fun finish()
}

/** A drive whose unfinished copy is an upload session, not a part file. */
interface UploadSessions {
    /** How many bytes the cloud holds for this session, or -1 when it no longer knows it. */
    fun sessionSize(session: String): Long
    /** Carries on `session` (or starts one when it is ""), for a file of `size` bytes that ends up at rel. The mover writes from `offset`; the cloud holds `held`. */
    fun openSession(rel: String, session: String, offset: Long, held: Long, size: Long, mtimeMs: Long): SessionWriter
    /** Forgets an unfinished upload; nothing happens when it is gone already. */
    fun dropSession(session: String)
}

interface Dest : Closeable {
    /** "folder", "smb", "ftp", "onedrive" or "dropbox". */
    val kind: String
    /** False where no speed test is written (a cloud): the time left appears once the first samples exist. */
    val measured: Boolean get() = true
    /** OneDrive may give only its quickXorHash: the mover then keeps that hash of what it sends, too. */
    val wantsQuickXor: Boolean get() = false
    /** The drive's own hash of a file, when it gives one without a download; null: the copy is read back and compared. */
    fun remoteHash(rel: String): RemoteHash? = null
    /** The folders directly inside rel (Bring everything back lists the devices on a drive). */
    fun listDirs(rel: String): List<String> = emptyList()
    /** True when part of a file can be written again in place (FTP can only carry on from an offset). */
    val randomWrite: Boolean
    fun connect()
    /** Free bytes, or -1 when the drive does not say. */
    fun free(): Long
    /** The drive's format ("fat32", "exfat", …), or null when unknown. */
    fun fs(): String?
    /** A file's size, or -1 when there is none. */
    fun size(rel: String): Long
    fun makedirs(rel: String)
    fun openWriter(rel: String, offset: Long, truncate: Boolean = true): DestWriter
    /** The file's bytes from offset on. Errors while reading come out as MoveError. */
    fun read(rel: String, offset: Long = 0): InputStream
    fun rename(src: String, dst: String)
    /** Deletes a file; nothing happens when it is not there. */
    fun delete(rel: String)
    /** Sets the file's date; quietly does nothing when the drive cannot. */
    fun setMtime(rel: String, mtimeMs: Long)
    fun readText(rel: String): String?
    /** Writes a small file safely: a part file first, then renamed over the old one. */
    fun writeText(rel: String, text: String)
    /**
     * True when rel on the drive is the file at `source` on this phone itself (the same file, reached another way):
     * then there is no copy, and that original proves nothing about one. A file on a server never is.
     */
    fun isOriginal(rel: String, source: String): Boolean = false
}

/** Reads from a drive, turning any I/O error into the drive's own MoveError. */
class DestInput(inner: InputStream, private val wrap: (IOException) -> MoveError) : FilterInputStream(inner) {
    override fun read(): Int = try { super.read() } catch (e: MoveError) { throw e } catch (e: IOException) { throw wrap(e) }
    override fun read(b: ByteArray, off: Int, len: Int): Int = try { super.read(b, off, len) } catch (e: MoveError) { throw e } catch (e: IOException) { throw wrap(e) }
    override fun close() { try { super.close() } catch (e: IOException) { /* nothing more to read */ } }
}

/** Reads up to b.size bytes, stopping early only at the end of the stream. */
fun InputStream.readChunk(b: ByteArray): Int {
    var n = 0
    while (n < b.size) {
        val r = read(b, n, b.size - n)
        if (r < 0) break
        n += r
    }
    return n
}

/** Path parts below the drive's top, with nothing that could climb out of it. */
internal fun relParts(rel: String): List<String> = rel.split('/').filter { it.isNotEmpty() && it != "." && it != ".." }

/** A folder the phone reaches directly: a USB drive plugged into the phone (and, in the tests, a temp folder). */
class FolderDest(root: File, private val fsName: String? = null) : Dest {
    var root: File = root
    override val kind = "folder"
    override val randomWrite = true

    /**
     * The full path of rel on the drive. A link anywhere below the drive's top folder is refused, never followed
     * (SPEC.md "On the drive", Links): one that pointed back into this phone would make an original its own "copy",
     * and nothing is read, written or listed through one. The top folder itself may be a link.
     */
    private fun p(rel: String): File {
        var f = root
        for (part in relParts(rel)) {
            f = File(f, part)
            if (try { Files.isSymbolicLink(f.toPath()) } catch (e: InvalidPathException) { true }) throw Refused()
        }
        return f
    }

    override fun isOriginal(rel: String, source: String): Boolean = try { Files.isSameFile(p(rel).toPath(), File(source).toPath()) } catch (e: IOException) { false }

    fun wrap(e: IOException): MoveError {
        if (e is MoveError) return e
        val m = (e.message ?: "").uppercase()
        return when {
            "ENOSPC" in m || "EDQUOT" in m || "NO SPACE" in m || "QUOTA" in m -> DriveFull(e)
            "EFBIG" in m || "FILE TOO LARGE" in m -> Refused(Reasons.FAT, e)
            !root.isDirectory -> DriveGone(e)
            "EIO" in m || "ENXIO" in m || "ENODEV" in m || "ESTALE" in m || "ENOTCONN" in m || "I/O ERROR" in m -> DriveGone(e)
            else -> Refused(cause = e)
        }
    }

    override fun connect() { if (!root.isDirectory) throw DriveGone() }
    override fun close() {}
    // A drive: Android has no app cache to clear there, so StorageManager's allocatable bytes add nothing.
    @Suppress("UsableSpace") override fun free(): Long = if (root.isDirectory) root.usableSpace else -1
    override fun fs(): String? = fsName

    override fun size(rel: String): Long {
        val f = p(rel)
        if (!root.isDirectory) throw DriveGone()
        return if (f.isFile) f.length() else -1
    }

    override fun makedirs(rel: String) {
        val d = p(rel)
        if (d.isDirectory) return
        try { Files.createDirectories(d.toPath()) } catch (e: IOException) { throw wrap(e) }
    }

    override fun openWriter(rel: String, offset: Long, truncate: Boolean): DestWriter = try { FolderWriter(p(rel), offset, truncate) } catch (e: IOException) { throw wrap(e) }

    private inner class FolderWriter(f: File, offset: Long, truncate: Boolean) : DestWriter {
        private val raf = RandomAccessFile(f, "rw")
        init {
            if (truncate) raf.setLength(offset)
            raf.seek(offset)
        }
        override fun write(b: ByteArray, off: Int, len: Int) = try { raf.write(b, off, len) } catch (e: IOException) { throw wrap(e) }
        override fun commit(): Boolean = try { raf.fd.sync(); true } catch (e: IOException) { throw wrap(e) }
        override fun close() = try { raf.close() } catch (e: IOException) { throw wrap(e) }
    }

    override fun read(rel: String, offset: Long): InputStream {
        val f = p(rel)
        val raf = try { RandomAccessFile(f, "r") } catch (e: FileNotFoundException) { throw if (!root.isDirectory) DriveGone(e) else Refused(cause = e) }
        raf.seek(offset)
        val ins = object : InputStream() {
            override fun read(): Int = raf.read()
            override fun read(b: ByteArray, off: Int, len: Int): Int = raf.read(b, off, len)
            override fun close() = raf.close()
        }
        return DestInput(ins, ::wrap)
    }

    override fun rename(src: String, dst: String) {
        try {
            try { Files.move(p(src).toPath(), p(dst).toPath(), StandardCopyOption.ATOMIC_MOVE, StandardCopyOption.REPLACE_EXISTING) }
            catch (e: AtomicMoveNotSupportedException) { Files.move(p(src).toPath(), p(dst).toPath(), StandardCopyOption.REPLACE_EXISTING) }
        } catch (e: IOException) { throw wrap(e) }
    }

    override fun delete(rel: String) {
        val f = p(rel)
        if (!f.exists()) return
        if (!f.delete() && f.exists()) throw if (!root.isDirectory) DriveGone() else Refused()
    }

    override fun setMtime(rel: String, mtimeMs: Long) { try { p(rel).setLastModified(mtimeMs) } catch (e: Exception) { /* the date stays as the copy's */ } }

    override fun readText(rel: String): String? = try { p(rel).takeIf { it.isFile }?.readText(Charsets.UTF_8) } catch (e: IOException) { null }

    override fun listDirs(rel: String): List<String> {
        if (!root.isDirectory) throw DriveGone()
        val dir = try { p(rel) } catch (e: Refused) { return emptyList() }
        return dir.listFiles()?.filter { Files.isDirectory(it.toPath(), LinkOption.NOFOLLOW_LINKS) }?.map { it.name }?.sorted() ?: emptyList()
    }

    override fun writeText(rel: String, text: String) {
        val tmp = rel + MoveCore.PART_SUFFIX
        openWriter(tmp, 0, true).use { w -> val b = text.toByteArray(Charsets.UTF_8); w.write(b, 0, b.size); w.commit() }
        rename(tmp, rel)
    }
}

/**
 * What the person typed, as something to connect to (SPEC.md "Finding" 4):
 * host · host/share · smb://host/share · ftp://[user@]host[:port]/path. Never resolves a name: the guard does that.
 */
data class DriveAddress(val kind: String, val host: String, val port: Int, val share: String = "", val base: String = "/", val user: String = "") {
    companion object {
        fun parse(text: String): DriveAddress {
            var t = text.trim()
            if (t.isEmpty()) throw IllegalArgumentException("Type an address.")
            if (t.startsWith("\\\\")) t = "smb://" + t.substring(2).replace('\\', '/')
            if ("://" !in t) t = "smb://$t"
            val scheme = t.substringBefore("://").lowercase()
            var rest = t.substringAfter("://")
            val path = if ('/' in rest) rest.substring(rest.indexOf('/')) else ""
            rest = rest.substringBefore('/')
            val user = if ('@' in rest) decode(rest.substringBeforeLast('@').substringBefore(':')) else ""
            val hostPort = rest.substringAfterLast('@')
            val host: String
            var port = -1
            if (hostPort.startsWith("[")) {
                host = hostPort.substring(1).substringBefore(']')
                val after = hostPort.substringAfter(']', "")
                if (after.startsWith(":")) port = after.substring(1).toIntOrNull() ?: throw IllegalArgumentException("That port is not a number.")
            } else if (hostPort.count { it == ':' } == 1) {
                host = hostPort.substringBefore(':')
                port = hostPort.substringAfter(':').toIntOrNull() ?: throw IllegalArgumentException("That port is not a number.")
            } else host = hostPort
            if (host.isBlank()) throw IllegalArgumentException("Type an address.")
            if (port != -1 && port !in 1..65535) throw IllegalArgumentException("That port is not a number.")
            return when (scheme) {
                "ftp", "ftps" -> DriveAddress("ftp", host, if (port > 0) port else 21, base = decode(path).ifEmpty { "/" }, user = user)
                "smb", "cifs" -> DriveAddress("smb", host, if (port > 0) port else 445, share = decode(path.trim('/')), user = user)
                else -> throw IllegalArgumentException("ARK Cleanup can use a shared drive (smb://) or FTP (ftp://).")
            }
        }

        private fun decode(s: String): String = try { java.net.URLDecoder.decode(s.replace("+", "%2B"), "UTF-8") } catch (e: Exception) { s }
    }
}
