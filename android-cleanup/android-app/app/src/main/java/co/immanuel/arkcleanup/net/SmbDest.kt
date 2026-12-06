/* ARK Cleanup for Android: a shared folder on the router or a NAS, over SMB 2 or 3 (smbj, Apache 2.0).
 *
 * Never SMB1: a server that speaks only SMB1 gets the SMB1 message (Smb1Only) and the app suggests its FTP. Every
 * socket goes through LanGuard. Guest is tried only when the person taps Try as guest; passwords are never guessed.
 */
package co.immanuel.arkcleanup.net

import co.immanuel.arkcleanup.core.Dest
import co.immanuel.arkcleanup.core.DestInput
import co.immanuel.arkcleanup.core.DestWriter
import co.immanuel.arkcleanup.core.DriveFull
import co.immanuel.arkcleanup.core.DriveGone
import co.immanuel.arkcleanup.core.MoveCore
import co.immanuel.arkcleanup.core.MoveError
import co.immanuel.arkcleanup.core.Refused
import co.immanuel.arkcleanup.core.SignIn
import co.immanuel.arkcleanup.core.Smb1Only
import com.hierynomus.msdtyp.AccessMask
import com.hierynomus.msdtyp.FileTime
import com.hierynomus.mserref.NtStatus
import com.hierynomus.msfscc.FileAttributes
import com.hierynomus.msfscc.FileSystemInformationClass
import com.hierynomus.msfscc.fileinformation.FileBasicInformation
import com.hierynomus.msfscc.fileinformation.FileStandardInformation
import com.hierynomus.mssmb2.SMB2CreateDisposition
import com.hierynomus.mssmb2.SMB2CreateOptions
import com.hierynomus.mssmb2.SMB2Dialect
import com.hierynomus.mssmb2.SMB2ShareAccess
import com.hierynomus.mssmb2.SMBApiException
import com.hierynomus.mssmb2.messages.SMB2QueryInfoRequest
import com.hierynomus.smbj.SMBClient
import com.hierynomus.smbj.SmbConfig
import com.hierynomus.smbj.auth.AuthenticationContext
import com.hierynomus.smbj.common.SMBRuntimeException
import com.hierynomus.smbj.connection.Connection
import com.hierynomus.smbj.session.Session
import com.hierynomus.smbj.share.DiskShare
import com.hierynomus.smbj.share.File as SmbFile
import com.rapid7.client.dcerpc.mssrvs.ServerService
import com.rapid7.client.dcerpc.transport.SMBTransportFactories
import java.io.IOException
import java.io.InputStream
import java.nio.ByteBuffer
import java.nio.ByteOrder
import java.util.EnumSet
import java.util.concurrent.TimeUnit

/** A signed-in connection to one SMB server, before a share is chosen: for listing its shares. */
class SmbServer private constructor(private val client: SMBClient, private val conn: Connection, val session: Session) : AutoCloseable {
    /** The server's shared folders, without the hidden ones (C$, IPC$, …). Needs DCE/RPC (dcerpc, BSD-3-Clause). */
    fun shares(): List<String> = Smb.io {
        val transport = SMBTransportFactories.SRVSVC.getTransport(session)
        ServerService(transport).shares1.filter { (it.type and 0x0fffffff) == 0 && !it.netName.endsWith("$") }.map { it.netName }.sorted()
    }

    override fun close() {
        try { session.close() } catch (e: Exception) { }
        try { conn.close() } catch (e: Exception) { }
        try { client.close() } catch (e: Exception) { }
    }

    companion object {
        fun open(guard: LanGuard, host: String, port: Int, user: String, password: String, guest: Boolean): SmbServer {
            val (client, conn) = Smb.connect(guard, host, port)
            try {
                val session = Smb.io { conn.authenticate(Smb.auth(user, password, guest)) }
                return SmbServer(client, conn, session)
            } catch (e: Exception) {
                try { conn.close() } catch (x: Exception) { }
                client.close()
                throw e
            }
        }
    }
}

object Smb {
    private val DIALECTS = listOf(SMB2Dialect.SMB_3_1_1, SMB2Dialect.SMB_3_0_2, SMB2Dialect.SMB_3_0, SMB2Dialect.SMB_2_1, SMB2Dialect.SMB_2_0_2)

    fun config(guard: LanGuard): SmbConfig = SmbConfig.builder()
        .withDialects(DIALECTS)
        .withSocketFactory(guard.factory)
        .withDfsEnabled(false)
        .withTimeout(30, TimeUnit.SECONDS)
        .withSoTimeout(60, TimeUnit.SECONDS)
        .build()

    fun auth(user: String, password: String, guest: Boolean): AuthenticationContext =
        if (guest || user.isEmpty()) AuthenticationContext.guest()
        else {
            // "DOMAIN\\user" or "user@domain" as typed; most routers want the plain name.
            val dom = if ('\\' in user) user.substringBefore('\\') else ""
            AuthenticationContext(user.substringAfter('\\'), password.toCharArray(), dom)
        }

    /** Connect to the server, after the guard. A server that speaks only SMB1 gives Smb1Only. */
    fun connect(guard: LanGuard, host: String, port: Int): Pair<SMBClient, Connection> {
        val addr = guard.check(host).first().hostAddress ?: throw DriveGone()
        val client = SMBClient(config(guard))
        try {
            return client to client.connect(addr, port)
        } catch (e: Exception) {
            client.close()
            if (e is MoveError) throw e
            if (smb1Only(guard, addr, port)) throw Smb1Only(host)
            throw DriveGone(e)
        }
    }

    /**
     * Asks the server, with an old-style (SMB1) hello offering both SMB1 and SMB2, which it speaks. True when it answers
     * in SMB1 only. A server that knows SMB2 answers with an SMB2 header (0xFE 'S' 'M' 'B').
     */
    fun smb1Only(guard: LanGuard, host: String, port: Int): Boolean = try {
        guard.connect(host, port, 3000).use { s ->
            s.soTimeout = 3000
            val dialects = listOf("NT LM 0.12", "SMB 2.002", "SMB 2.???")
            val body = java.io.ByteArrayOutputStream().apply { for (d in dialects) { write(2); write(d.toByteArray(Charsets.US_ASCII)); write(0) } }.toByteArray()
            val smb = ByteBuffer.allocate(32 + 3 + body.size).order(ByteOrder.LITTLE_ENDIAN)
            smb.put(byteArrayOf(0xFF.toByte(), 'S'.code.toByte(), 'M'.code.toByte(), 'B'.code.toByte(), 0x72))   // SMB_COM_NEGOTIATE
            smb.putInt(0)                  // status
            smb.put(0x18)                  // flags
            smb.putShort(0xC853.toShort()) // flags2: unicode, NT status, extended security, long names
            smb.put(ByteArray(12))         // PID high, signature, reserved
            smb.putShort(0xFFFF.toShort()) // TID
            smb.putShort(0xFEFF.toShort()) // PID
            smb.putShort(0)                // UID
            smb.putShort(0)                // MID
            smb.put(0)                     // word count
            smb.putShort(body.size.toShort())
            smb.put(body)
            val packet = smb.array()
            val out = s.getOutputStream()
            out.write(byteArrayOf(0, (packet.size shr 16).toByte(), (packet.size shr 8).toByte(), packet.size.toByte()))
            out.write(packet)
            out.flush()
            val head = ByteArray(8)
            val ins = s.getInputStream()
            var n = 0
            while (n < 8) { val r = ins.read(head, n, 8 - n); if (r < 0) break; n += r }
            n == 8 && head[4] == 0xFF.toByte() && head[5] == 'S'.code.toByte() && head[6] == 'M'.code.toByte() && head[7] == 'B'.code.toByte()
        }
    } catch (e: Exception) { false }

    fun error(e: Throwable): MoveError = when (e) {
        is MoveError -> e
        is SMBApiException -> when (e.status) {
            NtStatus.STATUS_DISK_FULL -> DriveFull(e)
            NtStatus.STATUS_LOGON_FAILURE -> SignIn(e)
            NtStatus.STATUS_ACCESS_DENIED -> Refused(cause = e)
            NtStatus.STATUS_BAD_NETWORK_NAME -> Refused("there is no shared folder by that name", e)
            else -> if (e.statusCode == STATUS_FILE_TOO_LARGE || e.statusCode == STATUS_QUOTA_EXCEEDED) DriveFull(e)
                else if (e.statusCode == STATUS_ACCOUNT_DISABLED || e.statusCode == STATUS_PASSWORD_EXPIRED) SignIn(e) else Refused(cause = e)
        }
        is SMBRuntimeException, is IOException -> DriveGone(e)
        else -> DriveGone(e)
    }

    private const val STATUS_FILE_TOO_LARGE = 0xC0000904L
    private const val STATUS_QUOTA_EXCEEDED = 0xC0000044L
    private const val STATUS_ACCOUNT_DISABLED = 0xC0000072L
    private const val STATUS_PASSWORD_EXPIRED = 0xC0000071L

    inline fun <T> io(block: () -> T): T = try { block() } catch (e: MoveError) { throw e } catch (e: Exception) { throw error(e) }
}

/** One share as a destination. Paths below the share's top folder. */
class SmbDest(
    private val guard: LanGuard, val host: String, val port: Int, val share: String,
    private val user: String, private val password: String, private val guest: Boolean,
) : Dest {
    override val kind = "smb"
    override val randomWrite = true
    private var client: SMBClient? = null
    private var conn: Connection? = null
    private var session: Session? = null
    private var disk: DiskShare? = null
    private var fsName: String? = null

    private fun p(rel: String): String = rel.split('/').filter { it.isNotEmpty() && it != "." && it != ".." }.joinToString("\\")

    private fun d(): DiskShare = disk ?: throw DriveGone()

    override fun connect() {
        close()
        val (c, k) = Smb.connect(guard, host, port)
        client = c; conn = k
        try {
            session = Smb.io { k.authenticate(Smb.auth(user, password, guest)) }
            disk = Smb.io { session!!.connectShare(share) as? DiskShare ?: throw Refused("that is not a shared folder for files") }
            fsName = try { queryFsName() } catch (e: Exception) { null }
        } catch (e: Exception) {
            close()
            throw e
        }
    }

    /** The drive's format, from the server (FileFsAttributeInformation): "NTFS", "FAT32", "exFAT", … */
    private fun queryFsName(): String? {
        val dir = d().openDirectory("", EnumSet.of(AccessMask.FILE_READ_ATTRIBUTES), null, SMB2ShareAccess.ALL, SMB2CreateDisposition.FILE_OPEN, null)
        dir.use {
            val r = d().queryInfo(it.fileId, SMB2QueryInfoRequest.SMB2QueryInfoType.SMB2_0_INFO_FILESYSTEM, null, null, FileSystemInformationClass.FileFsAttributeInformation)
            val b = ByteBuffer.wrap(r.outputBuffer).order(ByteOrder.LITTLE_ENDIAN)
            if (b.remaining() < 12) return null
            b.getInt(); b.getInt()
            val len = b.getInt()
            if (len <= 0 || len > b.remaining()) return null
            val name = ByteArray(len).also { a -> b.get(a) }
            return String(name, Charsets.UTF_16LE).trim().takeIf { n -> n.isNotEmpty() }
        }
    }

    override fun close() {
        try { disk?.close() } catch (e: Exception) { }
        try { session?.close() } catch (e: Exception) { }
        try { conn?.close() } catch (e: Exception) { }
        try { client?.close() } catch (e: Exception) { }
        disk = null; session = null; conn = null; client = null
    }

    override fun free(): Long = try { Smb.io { d().shareInformation.callerFreeSpace } } catch (e: DriveGone) { throw e } catch (e: MoveError) { -1 }

    /** What the server says the drive's format is. Samba reports the format of the disk it shares. */
    override fun fs(): String? = fsName

    override fun size(rel: String): Long = try {
        Smb.io { d().getFileInformation(p(rel), FileStandardInformation::class.java).let { if (it.isDirectory) -1 else it.endOfFile } }
    } catch (e: MoveError) {
        val st = (e.cause as? SMBApiException)?.status
        if (st == NtStatus.STATUS_OBJECT_NAME_NOT_FOUND || st == NtStatus.STATUS_OBJECT_PATH_NOT_FOUND || st == NtStatus.STATUS_NO_SUCH_FILE) -1 else throw e
    }

    override fun makedirs(rel: String) {
        var path = ""
        for (part in rel.split('/').filter { it.isNotEmpty() && it != "." && it != ".." }) {
            path = if (path.isEmpty()) part else "$path\\$part"
            Smb.io {
                if (!d().folderExists(path)) try { d().mkdir(path) } catch (e: SMBApiException) { if (e.status != NtStatus.STATUS_OBJECT_NAME_COLLISION) throw e }
            }
        }
    }

    private fun openFile(rel: String, write: Boolean): SmbFile = Smb.io {
        d().openFile(p(rel),
            if (write) EnumSet.of(AccessMask.GENERIC_READ, AccessMask.GENERIC_WRITE) else EnumSet.of(AccessMask.GENERIC_READ),
            EnumSet.of(FileAttributes.FILE_ATTRIBUTE_NORMAL),
            EnumSet.of(SMB2ShareAccess.FILE_SHARE_READ),
            if (write) SMB2CreateDisposition.FILE_OPEN_IF else SMB2CreateDisposition.FILE_OPEN,
            EnumSet.of(SMB2CreateOptions.FILE_NON_DIRECTORY_FILE))
    }

    override fun openWriter(rel: String, offset: Long, truncate: Boolean): DestWriter {
        val f = openFile(rel, true)
        try { if (truncate) Smb.io { f.setLength(offset) } } catch (e: Exception) { f.closeSilently(); throw e }
        return object : DestWriter {
            var pos = offset
            /** smbj waits for the server's answer to every write: an acknowledged write (SPEC.md). */
            override fun write(b: ByteArray, off: Int, len: Int) { Smb.io { f.write(b, pos, off, len) }; pos += len }
            override fun commit(): Boolean { Smb.io { f.flush() }; return true }
            override fun close() { Smb.io { f.close() } }
        }
    }

    override fun read(rel: String, offset: Long): InputStream {
        val f = openFile(rel, false)
        val ins = object : InputStream() {
            var pos = offset
            override fun read(): Int { val one = ByteArray(1); return if (read(one, 0, 1) <= 0) -1 else one[0].toInt() and 0xff }
            override fun read(b: ByteArray, off: Int, len: Int): Int {
                if (len == 0) return 0
                val n = Smb.io { f.read(b, pos, off, minOf(len, 1024 * 1024)) }
                if (n <= 0) return -1
                pos += n
                return n
            }
            override fun close() = f.closeSilently()
        }
        return DestInput(ins) { Smb.error(it) }
    }

    override fun rename(src: String, dst: String) {
        Smb.io {
            d().open(p(src), EnumSet.of(AccessMask.DELETE, AccessMask.GENERIC_READ), null, SMB2ShareAccess.ALL, SMB2CreateDisposition.FILE_OPEN, null).use { it.rename(p(dst), true) }
        }
    }

    override fun delete(rel: String) {
        try { Smb.io { d().rm(p(rel)) } } catch (e: MoveError) {
            val st = (e.cause as? SMBApiException)?.status
            if (st != NtStatus.STATUS_OBJECT_NAME_NOT_FOUND && st != NtStatus.STATUS_OBJECT_PATH_NOT_FOUND && st != NtStatus.STATUS_NO_SUCH_FILE) throw e
        }
    }

    override fun setMtime(rel: String, mtimeMs: Long) {
        try {
            d().open(p(rel), EnumSet.of(AccessMask.FILE_WRITE_ATTRIBUTES), null, SMB2ShareAccess.ALL, SMB2CreateDisposition.FILE_OPEN, null).use {
                it.setFileInformation(FileBasicInformation(FileBasicInformation.DONT_SET, FileBasicInformation.DONT_SET, FileTime.ofEpochMillis(mtimeMs), FileBasicInformation.DONT_SET, 0))
            }
        } catch (e: Exception) { /* the date stays as the copy's */ }
    }

    override fun readText(rel: String): String? {
        if (size(rel) < 0) return null
        return try { read(rel, 0).use { it.readBytes().toString(Charsets.UTF_8) } } catch (e: DriveGone) { throw e } catch (e: MoveError) { null }
    }

    override fun writeText(rel: String, text: String) {
        val tmp = rel + MoveCore.PART_SUFFIX
        val b = text.toByteArray(Charsets.UTF_8)
        openWriter(tmp, 0, true).use { it.write(b, 0, b.size); it.commit() }
        rename(tmp, rel)
    }

    override fun listDirs(rel: String): List<String> = try {
        Smb.io { d().list(p(rel)).filter { it.fileName != "." && it.fileName != ".." && (it.fileAttributes and FileAttributes.FILE_ATTRIBUTE_DIRECTORY.value) != 0L }.map { it.fileName } }
    } catch (e: DriveGone) { throw e } catch (e: MoveError) { emptyList() }

    /** Removes a folder ARK Cleanup made, with what is inside it. */
    fun removeDir(rel: String) { try { Smb.io { d().rmdir(p(rel), true) } } catch (e: MoveError) { /* already gone */ } }
}
