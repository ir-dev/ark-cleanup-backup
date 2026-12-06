/* ARK Cleanup for Android: an FTP server, usually the router's own share of its USB drive at home (Apache Commons Net,
 * Apache 2.0). move-spec/SPEC.md "FTP" and "Servers beyond home".
 *
 *  - Passive mode only, binary. EPSV first (it carries no address); PASV after that with its address ignored: the
 *    data connection always goes to the control connection's host, through the same gate as the control connection.
 *  - AUTH TLS first, and FTPS when the server takes it. A drive once reached over TLS is never quietly reached
 *    without it.
 *  - At home, a router's certificate is one it made itself, so nobody can vouch for it: the first one seen is
 *    remembered (`pin`) and a different one later is refused. Otherwise plain FTP, with the plain-FTP note on screen.
 *  - Beyond home (a server the person typed, `beyond`): the certificate is checked against the server's name and the
 *    phone's trusted roots, and MoveCore.serverTrust decides. A certificate that cannot be checked, or a server that
 *    does not encrypt, stops here with AskCert / AskPlain BEFORE the user name or password is sent; the screen asks,
 *    and only "Use it anyway" (a `pin`, or `plainOk`) lets the next try through. A pinned certificate that changed is
 *    refused (CertChanged), with no way on.
 *  - FTPS data connections are made from the control connection's SSLContext and told its host and port
 *    (TlsEngineSocket.kt), so the platform offers the control connection's TLS session again (many servers refuse
 *    the data connection otherwise).
 *  - Resume with SIZE + REST + STOR, rename with RNFR/RNTO. Free space is unknown (-1).
 *  - The person chooses the folder (SPEC.md "The person chooses the folder"): the screen looks around with where(),
 *    folders() and startAt(), which write nothing; only makeFolder() (New folder) and useFolder() (Use this folder) do.
 *    The app never picks a folder by itself.
 *  - Names travel in UTF-8, as the Mac's (Python's ftplib) do and RFC 2640 asks; Commons Net's default, ISO-8859-1,
 *    would garble every name outside Western Europe, both in the folder list and in the files written.
 */
package co.immanuel.arkcleanup.net

import android.annotation.SuppressLint
import co.immanuel.arkcleanup.core.AskCert
import co.immanuel.arkcleanup.core.AskPlain
import co.immanuel.arkcleanup.core.CertChanged
import co.immanuel.arkcleanup.core.Dest
import co.immanuel.arkcleanup.core.DestInput
import co.immanuel.arkcleanup.core.DestWriter
import co.immanuel.arkcleanup.core.DriveFull
import co.immanuel.arkcleanup.core.DriveGone
import co.immanuel.arkcleanup.core.MoveCore
import co.immanuel.arkcleanup.core.MoveError
import co.immanuel.arkcleanup.core.Refused
import co.immanuel.arkcleanup.core.SignIn
import co.immanuel.arkcleanup.core.TlsAware
import co.immanuel.arkcleanup.core.sha256
import org.apache.commons.net.ftp.FTP
import org.apache.commons.net.ftp.FTPClient
import org.apache.commons.net.ftp.FTPReply
import org.apache.commons.net.ftp.FTPSClient
import org.apache.commons.net.io.CRLFLineReader
import java.io.BufferedWriter
import java.io.IOException
import java.io.InputStream
import java.io.InputStreamReader
import java.io.OutputStream
import java.io.OutputStreamWriter
import java.net.Inet6Address
import java.net.InetAddress
import java.net.InetSocketAddress
import java.net.Socket
import java.security.KeyStore
import java.security.cert.CertificateException
import java.security.cert.X509Certificate
import java.text.SimpleDateFormat
import java.time.Duration
import java.util.Date
import java.util.Locale
import java.util.TimeZone
import javax.net.SocketFactory
import javax.net.ssl.SSLContext
import javax.net.ssl.SSLException
import javax.net.ssl.SSLSocket
import javax.net.ssl.TrustManagerFactory
import javax.net.ssl.X509TrustManager

/** The certificate is not the one this drive showed before. */
class NotTheDrive : MoveError("this is not the drive ARK Cleanup used before: its certificate changed. Forget this drive and add it again if you changed the router.")

/** Choose a folder: the folder asked for is not (or no longer) on the server. SPEC.md "Wording", FTP folder: gone. */
class NoFolder(drive: String) : MoveError("That folder is not on $drive any more.")

/** The phone's own trusted roots. */
private val platformTrust: X509TrustManager by lazy {
    TrustManagerFactory.getInstance(TrustManagerFactory.getDefaultAlgorithm()).apply { init(null as KeyStore?) }.trustManagers.filterIsInstance<X509TrustManager>().first()
}

/**
 * Is this certificate made out to this server? Only the names the certificate lists (subjectAltName) count: a DNS name,
 * where "*" may stand for the whole first label and nothing else, or an IP address when an address was typed.
 */
internal fun certNames(cert: X509Certificate, host: String, literal: (String) -> InetAddress?): Boolean {
    val h = host.trim().removePrefix("[").removeSuffix("]").lowercase().trimEnd('.')
    val sans = try { cert.subjectAlternativeNames } catch (e: CertificateException) { null } ?: return false
    val ip = literal(h)
    for (san in sans) {
        val type = san.getOrNull(0) as? Int ?: continue
        val value = (san.getOrNull(1) as? String ?: continue).lowercase().trimEnd('.')
        if (ip != null) {
            if (type == 7 && literal(value)?.address?.contentEquals(ip.address) == true) return true
        } else if (type == 2) {
            if (!value.startsWith("*.")) { if (value == h) return true; continue }
            val rest = value.substring(1)                       // ".example.com"
            if (rest.count { it == '.' } >= 2 && h.endsWith(rest) && h.length > rest.length && '.' !in h.substring(0, h.length - rest.length)) return true
        }
    }
    return false
}

class FtpDest(
    private val guard: LanGuard, val host: String, val port: Int, user: String, private val password: String, base: String,
    /** null: try TLS, fall back to plain. After connect(): true or false. */
    override var tls: Boolean? = null,
    /** At home: the certificate first seen. Beyond home: the certificate the person accepted with "Use it anyway". */
    override var pin: String = "",
    /** A server the person typed that is not on the home network. Without this, an address off the home network is refused. */
    val beyond: Boolean = false,
    /** Beyond home: the person agreed to use this server although it does not encrypt. */
    val plainOk: Boolean = false,
    /** Checks a certificate chain against the phone's trusted roots; throws when they do not vouch for it. Only the tests change this. */
    private val systemTrust: (Array<out X509Certificate>, String) -> Unit = { chain, authType -> platformTrust.checkServerTrusted(chain, authType) },
) : Dest, TlsAware {
    override val kind = "ftp"
    override val randomWrite = false
    private val user = user.ifEmpty { "anonymous" }
    var base: String = normBase(base)
        private set
    private var c: FTPClient? = null
    private var feat: List<String> = emptyList()
    private var pinRefused = false
    /** Beyond home: what MoveCore.serverTrust said about the certificate last shown ("" before any), and that certificate's SHA-256. */
    private var verdict = ""
    private var seen = ""
    /** Where the server put the person after sign-in (PWD), tidied by MoveCore.ftpFolder; "/" when it did not say. */
    private var home = "/"

    /** True when the last data connection took up the control connection's TLS session again (for the tests). */
    @Volatile var lastDataResumed: Boolean? = null
        private set

    private val shown: String get() = host + (if (port != 21 && port > 0) ":$port" else "")

    // -- connection
    @SuppressLint("CustomX509TrustManager")
    private inner class Trust : X509TrustManager {
        override fun checkServerTrusted(chain: Array<out X509Certificate>?, authType: String?) {
            val leaf = chain?.firstOrNull() ?: throw CertificateException("no certificate")
            val fp = sha256(leaf.encoded)
            if (!beyond) {
                // At home: takes the first certificate it sees for this drive, and after that only the same one.
                if (pin.isEmpty()) pin = fp
                else if (pin != fp) { pinRefused = true; throw CertificateException("not the certificate this drive showed before") }
                return
            }
            val certOk = try { systemTrust(chain, authType ?: "RSA"); certNames(leaf, host, guard::literal) } catch (e: Exception) { false }
            seen = fp
            verdict = MoveCore.serverTrust(false, true, certOk, fp, pin.ifEmpty { null }, plainOk)
            if (verdict != "ok") throw CertificateException(verdict)
        }
        override fun checkClientTrusted(chain: Array<out X509Certificate>?, authType: String?) = throw CertificateException("not a server")
        override fun getAcceptedIssuers(): Array<X509Certificate> = emptyArray()
    }

    /**
     * FTPS whose every socket goes through the gate, and whose data connections offer the control connection's TLS
     * session again: both are made by the same SSLContext for the same host and port, which is how the platform's
     * session cache finds it. No hidden API is used.
     */
    private inner class Ftps(private val ctx: SSLContext, private val gate: SocketFactory) : FTPSClient(false, ctx) {
        var authRefused = false
        private var raw: Socket? = null
        private var private_ = false
        private var controlSession: ByteArray? = null

        override fun execAUTH() { try { super.execAUTH() } catch (e: SSLException) { authRefused = true; throw e } }

        override fun sslNegotiation() {
            val plain = _socket_
            raw = plain
            val s = ctx.socketFactory.createSocket(plain, host, plain.port, false) as SSLSocket
            s.useClientMode = true
            s.startHandshake()
            controlSession = s.session.id
            _socket_ = s
            _controlInput_ = CRLFLineReader(InputStreamReader(s.inputStream, controlEncoding))
            _controlOutput_ = BufferedWriter(OutputStreamWriter(s.outputStream, controlEncoding))
        }

        override fun execPROT(prot: String?) { super.execPROT(prot); private_ = prot == "P" }

        override fun _openDataConnection_(command: String?, arg: String?): Socket? {
            val control = _socket_ ?: return null
            val to = control.inetAddress
            val v6 = to is Inet6Address
            if ((v6 || isUseEPSVwithIPv4) && epsv() == FTPReply.ENTERING_EPSV_MODE) _parseExtendedPassiveModeReply(_replyLines[0])
            else {
                if (v6 || pasv() != FTPReply.ENTERING_PASSIVE_MODE) return null
                _parsePassiveModeReply(_replyLines[0])
            }
            val plain = gate.createSocket()
            var out: Socket = plain
            try {
                plain.soTimeout = 30_000
                plain.connect(InetSocketAddress(to, passivePort), connectTimeout)   // the reply's address is never used
                // Told the control connection's host and port, the platform offers that connection's TLS session again.
                if (private_) out = TlsEngineSocket(plain, ctx.createSSLEngine(host, control.port).apply { useClientMode = true })
                val at = restartOffset
                if (at > 0 && !restart(at)) { out.close(); return null }
                if (!FTPReply.isPositivePreliminary(sendCommand(command, arg))) { out.close(); return null }
                (out as? TlsEngineSocket)?.let { s ->
                    s.handshake()
                    lastDataResumed = controlSession?.let { it.isNotEmpty() && it.contentEquals(s.sessionId) }
                }
                return out
            } catch (e: IOException) {
                try { out.close() } catch (x: IOException) { }
                try { plain.close() } catch (x: IOException) { }
                throw e
            }
        }

        override fun disconnect() {
            try { super.disconnect() } finally { try { raw?.close() } catch (e: IOException) { }; raw = null }
        }
    }

    private fun open(addr: InetAddress, gate: SocketFactory, useTls: Boolean, made: (FTPClient) -> Unit = {}): FTPClient {
        val f: FTPClient = if (useTls) Ftps(SSLContext.getInstance("TLS").apply { init(null, arrayOf(Trust()), null) }, gate) else FTPClient()
        made(f)
        f.controlEncoding = "UTF-8"   // before connect: the control connection's reader and writer are made with it
        f.setSocketFactory(gate)
        f.connectTimeout = 10_000
        f.defaultTimeout = 20_000
        f.setDataTimeout(Duration.ofSeconds(30))
        f.isUseEPSVwithIPv4 = true
        f.setPassiveNatWorkaroundStrategy { addr.hostAddress }   // a PASV reply's address is never used
        f.isRemoteVerificationEnabled = true
        try {
            f.connect(addr, port)
            if (!FTPReply.isPositiveCompletion(f.replyCode)) throw DriveGone()
            if (!f.login(user, password)) {
                if (f.replyCode == 530 || f.replyCode == 331 || f.replyCode == 332) throw SignIn() else throw Refused()
            }
            if (f is FTPSClient) { f.execPBSZ(0); f.execPROT("P") }
            f.enterLocalPassiveMode()
            if (!f.setFileType(FTP.BINARY_FILE_TYPE)) throw Refused()
            return f
        } catch (e: Exception) {
            try { f.disconnect() } catch (x: Exception) { }
            throw e
        }
    }

    override fun connect() {
        close()
        // Home: every address must be on the home network, or NotHome. Beyond home: this one server's own addresses.
        val far = if (beyond) guard.beyond(host) else null
        val addrs = far?.addresses() ?: guard.check(host)
        val gate = far?.factory ?: guard.factory
        var last: DriveGone? = null
        for (addr in addrs.take(4)) {
            try { connectTo(addr, gate); return } catch (e: DriveGone) { last = e }
        }
        throw last ?: DriveGone()
    }

    private fun connectTo(addr: InetAddress, gate: SocketFactory) {
        pinRefused = false; verdict = ""; seen = ""
        try {
            if (tls != false) {
                var ftps: Ftps? = null
                try {
                    c = open(addr, gate, true) { ftps = it as? Ftps }
                    tls = true
                } catch (e: MoveError) {
                    throw e
                } catch (e: IOException) {
                    if (pinRefused) throw NotTheDrive()
                    // Beyond home, thrown from inside the TLS handshake: no user name or password has been sent.
                    if (verdict == "ask_cert") throw AskCert(shown, seen)
                    if (verdict == "changed") throw CertChanged(shown)
                    if (tls == true) throw DriveGone(e)
                    // Beyond home only a server that itself says it has no TLS counts as "does not encrypt".
                    if (beyond && ftps?.authRefused != true) throw DriveGone(e)
                    c = null   // AUTH TLS refused (at home: or TLS failed): plain FTP
                }
            }
            if (c == null) {
                if (beyond && MoveCore.serverTrust(false, false, false, null, null, plainOk) != "plain") throw AskPlain(shown)   // asked before anything is sent
                c = open(addr, gate, false)
                tls = false
            }
            feat = try { if (c!!.features()) c!!.replyStrings.drop(1).dropLast(1).map { it.trim().uppercase() } else emptyList() } catch (e: IOException) { emptyList() }
            home = try { MoveCore.ftpFolder(c!!.printWorkingDirectory() ?: "/") ?: "/" } catch (e: IOException) { "/" }
        } catch (e: MoveError) {
            close(); throw e
        } catch (e: IOException) {
            close(); throw DriveGone(e)
        }
    }

    private fun ftp(): FTPClient = c ?: run { connect(); c!! }

    override fun close() {
        val f = c ?: return
        c = null
        // A server in the middle of a transfer answers nothing on the control connection: saying goodbye there must not
        // hold up a stop for the full timeout, twice (QUIT, then the TLS goodbye).
        try { f.soTimeout = 3_000 } catch (e: Exception) { }
        try { f.logout() } catch (e: Exception) { }
        try { f.disconnect() } catch (e: Exception) { }
    }

    private fun abs(rel: String): String {
        val parts = rel.split('/').filter { it.isNotEmpty() && it != "." && it != ".." }
        return if (parts.isEmpty()) base else (if (base == "/") "" else base) + "/" + parts.joinToString("/")
    }

    /** What the last reply means for the person. */
    private fun replyError(f: FTPClient?): MoveError {
        val code = f?.replyCode ?: 0
        val text = (f?.replyString ?: "").lowercase()
        return when {
            code == 552 || code == 452 || (code == 451 && ("writ" in text || "space" in text || "full" in text)) -> DriveFull()
            code == 530 -> SignIn()
            code in setOf(553, 550, 501, 504, 502) -> Refused()
            else -> DriveGone(f?.replyString?.trim()?.takeIf { it.isNotEmpty() }?.let { IOException("the server answered: $it") })
        }
    }

    private inline fun <T> io(block: (FTPClient) -> T): T {
        val f = ftp()
        return try { block(f) } catch (e: MoveError) { throw e } catch (e: IOException) { close(); throw DriveGone(e) }
    }

    // -- the interface
    override fun free(): Long = -1
    override fun fs(): String? = null

    override fun size(rel: String): Long = io { f ->
        val r = f.getSize(abs(rel))
        r?.trim()?.toLongOrNull() ?: if (f.replyCode in 500..599) -1 else throw DriveGone()
    }

    override fun makedirs(rel: String) {
        var path = ""
        for (seg in (base.split('/') + rel.split('/')).filter { it.isNotEmpty() && it != "." && it != ".." }) {
            path = "$path/$seg"
            io { it.makeDirectory(path) }   // false: it is there already (or refused: the next write says so)
        }
    }

    override fun openWriter(rel: String, offset: Long, truncate: Boolean): DestWriter {
        val f = ftp()
        val out: OutputStream = try {
            f.restartOffset = if (offset > 0) offset else 0
            f.storeFileStream(abs(rel)) ?: throw replyError(f)
        } catch (e: MoveError) { throw e } catch (e: IOException) { close(); throw DriveGone(e) }
        return object : DestWriter {
            var open = true
            override fun write(b: ByteArray, off: Int, len: Int) {
                try { out.write(b, off, len) } catch (e: IOException) {
                    // A full drive usually shows as the data connection closing; the control connection says why.
                    open = false
                    try { out.close() } catch (x: IOException) { }
                    val err = try { f.completePendingCommand(); replyError(f) } catch (x: IOException) { DriveGone(e) }
                    close()
                    throw if (err is DriveFull) err else DriveGone(e)
                }
            }
            /** FTP cannot confirm a chunk: resuming asks the server for the part file's size instead (SPEC.md). */
            override fun commit(): Boolean { try { out.flush() } catch (e: IOException) { throw DriveGone(e) }; return false }
            override fun close() {
                if (!open) return
                open = false
                try {
                    out.close()
                    if (!f.completePendingCommand()) throw replyError(f)
                } catch (e: MoveError) { throw e } catch (e: IOException) { this@FtpDest.close(); throw DriveGone(e) }
            }
        }
    }

    override fun read(rel: String, offset: Long): InputStream {
        val f = ftp()
        val ins: InputStream = try {
            f.restartOffset = if (offset > 0) offset else 0
            f.retrieveFileStream(abs(rel)) ?: throw replyError(f)
        } catch (e: MoveError) { throw e } catch (e: IOException) { close(); throw DriveGone(e) }
        val wrapped = object : InputStream() {
            var closed = false
            override fun read(): Int = ins.read()
            override fun read(b: ByteArray, off: Int, len: Int): Int = ins.read(b, off, len)
            override fun close() {
                if (closed) return
                closed = true
                try { ins.close(); f.completePendingCommand() } catch (e: IOException) { this@FtpDest.close() }
            }
        }
        return DestInput(wrapped) { DriveGone(it) }
    }

    override fun rename(src: String, dst: String) = io { f -> if (!f.rename(abs(src), abs(dst))) throw replyError(f).let { if (it is DriveGone) it else Refused() } }

    override fun delete(rel: String) { io { it.deleteFile(abs(rel)) } }

    override fun setMtime(rel: String, mtimeMs: Long) {
        val stamp = SimpleDateFormat("yyyyMMddHHmmss", Locale.US).apply { timeZone = TimeZone.getTimeZone("UTC") }.format(Date(mtimeMs))
        try {
            if (feat.any { it.startsWith("MFMT") } && io { it.setModificationTime(abs(rel), stamp) }) return
            if (feat.any { it.startsWith("MDTM") }) io { it.sendCommand("MDTM", "$stamp ${abs(rel)}") }
        } catch (e: Exception) { /* the date stays as the copy's */ }
    }

    override fun readText(rel: String): String? {
        if (size(rel) < 0) return null
        return try { read(rel, 0).use { it.readBytes().toString(Charsets.UTF_8) } } catch (e: DriveGone) { throw e } catch (e: MoveError) { null }
    }

    override fun writeText(rel: String, text: String) {
        val tmp = rel + MoveCore.PART_SUFFIX
        val b = text.toByteArray(Charsets.UTF_8)
        openWriter(tmp, 0).use { it.write(b, 0, b.size) }
        try { rename(tmp, rel) } catch (e: Refused) { delete(rel); rename(tmp, rel) }
    }

    /** Removes a folder ARK Cleanup made, with the files inside it (one level). */
    fun removeDir(rel: String) {
        try {
            io { f ->
                for (x in f.listFiles(abs(rel)).orEmpty()) if (x.isFile) f.deleteFile(abs(rel) + "/" + x.name) else if (x.isDirectory && x.name != "." && x.name != "..") removeDir("$rel/${x.name}")
                f.removeDirectory(abs(rel))
            }
        } catch (e: MoveError) { /* already gone */ }
    }

    /** Folders directly inside rel, below the base (Bring everything back reads the device folders this way). */
    override fun listDirs(rel: String): List<String> = try {
        io { f -> f.listDirectories(abs(rel)).map { it.name }.filter { it != "." && it != ".." } }
    } catch (e: MoveError) { emptyList() }

    // -- choosing the folder (SPEC.md "The person chooses the folder"). Paths here are absolute on the server, not below
    //    the base. Nothing is written while the person looks around.

    /** What one folder holds that a person may open, and whether ARK Cleanup already has a folder there. */
    class Folders(val names: List<String>, val here: Boolean)

    /** The folder the server put the person in when they signed in (PWD), tidied; "/" when it did not say. */
    fun where(): String { ftp(); return home }

    /** Is path a folder on the server? CWD, so a listing that follows reads the folder just entered. */
    fun isFolder(path: String): Boolean = io { f ->
        when {
            f.changeWorkingDirectory(path) -> true
            f.replyCode in 500..599 -> false
            else -> throw DriveGone(IOException("the server answered: " + (f.replyString ?: "").trim()))
        }
    }

    /**
     * Where Choose a folder opens: the folder typed in the address when it is there, else where the server put the person
     * after sign-in (PWD), else "/". A remembered drive never comes here: it keeps its folder.
     */
    fun startAt(typed: String): String {
        val want = MoveCore.ftpFolder(typed) ?: "/"
        return if (want != "/" && isFolder(want)) want else where()
    }

    /**
     * The folders a person may open in path, sorted by name ignoring case, without hidden ones and without ARK Cleanup
     * itself, which is said instead ([Folders.here]). NoFolder (with the drive's name) when path is not a folder.
     */
    fun folders(path: String, drive: String = shown): Folders {
        if (!isFolder(path)) throw NoFolder(drive)
        val names = io { f ->
            // The folder just entered, so neither command carries a path: MLSD where the server offers it (it says so as
            // MLST in FEAT, RFC 3659; tried too when FEAT said nothing), else a plain LIST, as the Mac does. A router's
            // LIST names a link to a folder "l", not "d": it is left out, there as on the Mac.
            val ml = if (feat.isEmpty() || feat.any { it.startsWith("MLST") }) f.mlistDir().takeIf { FTPReply.isPositiveCompletion(f.replyCode) } else null
            ml?.filter { mlsdType(it.rawListing) == "dir" }?.map { it.name } ?: f.listDirectories().map { it.name }
        }
        val here = names.any { it.equals(MoveCore.ROOT, ignoreCase = true) }
        val open = names.filter { MoveCore.ftpFolder(path, it) != null }.distinct().sortedWith(compareBy<String> { it.lowercase() }.thenBy { it })
        return Folders(open, here)
    }

    /**
     * An MLSD entry's type fact: "dir" is a folder inside; "cdir" (the folder itself) and "pdir" (the one above) are not,
     * nor a link. Commons Net calls all three directories, so the raw line is read, as the Mac reads type == "dir".
     */
    private fun mlsdType(raw: String?): String =
        raw.orEmpty().substringBefore(' ').split(';').firstOrNull { it.startsWith("type=", ignoreCase = true) }?.substringAfter('=')?.lowercase() ?: ""

    /** A MKD that was not taken: fine when the folder is there already, refused with the screen's words when it is not. */
    private fun madeOrThere(f: FTPClient, path: String) {
        if (f.makeDirectory(path)) return
        if (f.replyCode !in 500..599) throw replyError(f)       // 452 (no room) says so; anything else is the drive going
        if (!isFolder(path)) throw Refused(NOT_HERE)
    }

    /**
     * New folder: name must pass MoveCore.folderNameOk. The folder is made in cwd (or is there already) and its path
     * returned, for the screen to open.
     */
    fun makeFolder(cwd: String, name: String): String {
        val path = (if (MoveCore.folderNameOk(name)) MoveCore.ftpFolder(cwd, name) else null) ?: throw MoveError(BAD_NAME)
        io { f -> madeOrThere(f, path) }
        return path
    }

    /**
     * Use this folder: tested before it is kept. ARK Cleanup's folder is made in it (MKD <folder>/ARK Cleanup), or found
     * there already (CWD). Refused, with the screen's words, when the folder takes no new folder: a router's FTP top
     * often lists the drive's partitions and refuses files there. Nothing else is written. It becomes the base.
     */
    fun useFolder(path: String): String {
        val at = MoveCore.ftpFolder(path) ?: "/"
        io { f -> madeOrThere(f, (if (at == "/") "" else at) + "/" + MoveCore.ROOT) }
        base = at
        return at
    }

    companion object {
        fun normBase(b: String): String = b.trim().trim('/').let { if (it.isEmpty()) "/" else "/$it" }

        // SPEC.md "Wording", FTP folder: refused, and bad name.
        const val NOT_HERE = "This folder does not take new files. Open a folder inside it, or choose another."
        const val BAD_NAME = "Use a name without / or \\ that does not start with a dot."
    }
}
