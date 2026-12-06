package co.immanuel.arkcleanup

import java.io.BufferedReader
import java.io.ByteArrayOutputStream
import java.io.Closeable
import java.io.File
import java.io.InputStream
import java.io.InputStreamReader
import java.io.OutputStream
import java.net.InetAddress
import java.net.ServerSocket
import java.net.Socket
import java.security.KeyStore
import java.security.cert.X509Certificate
import java.util.Collections
import java.util.concurrent.ConcurrentHashMap
import javax.net.ssl.KeyManagerFactory
import javax.net.ssl.SSLContext
import javax.net.ssl.SSLSocket
import kotlin.concurrent.thread

/** A server certificate made for one test run (the JDK's own keytool), with the names it is made out to. */
class TestCert(dir: File, name: String, san: String) {
    val context: SSLContext
    val cert: X509Certificate

    init {
        val store = File(dir, "$name.p12")
        val keytool = File(System.getProperty("java.home"), "bin/keytool").path
        val p = ProcessBuilder(keytool, "-genkeypair", "-alias", "k", "-keyalg", "RSA", "-keysize", "2048", "-validity", "30", "-dname", "CN=$name",
            "-ext", "san=$san", "-storetype", "PKCS12", "-keystore", store.path, "-storepass", PASS, "-keypass", PASS).redirectErrorStream(true).start()
        val said = p.inputStream.readBytes().toString(Charsets.UTF_8)
        check(p.waitFor() == 0) { "keytool: $said" }
        val ks = KeyStore.getInstance("PKCS12").apply { store.inputStream().use { load(it, PASS.toCharArray()) } }
        cert = ks.getCertificate("k") as X509Certificate
        val kmf = KeyManagerFactory.getInstance(KeyManagerFactory.getDefaultAlgorithm()).apply { init(ks, PASS.toCharArray()) }
        context = SSLContext.getInstance("TLS").apply { init(kmf.keyManagers, null, null) }
    }

    private companion object { const val PASS = "changeit" }
}

/**
 * A small FTP server on this computer, in memory, for the tests of "Servers beyond home": with a certificate it takes
 * AUTH TLS (TLS 1.2 unless [protocols] says otherwise, so a data connection that takes up the control connection's
 * session again shows the same session id), without one it refuses it. Passive mode only; a PASV reply carries a
 * public address, which must never be used. For Choose a folder (FtpFolderTest): it keeps a working folder (CWD, PWD,
 * starting at [home]), LIST with no argument lists it, and with [mlsd] it offers MLSD (and says so in FEAT).
 */
class FakeFtp(private val tls: SSLContext? = null, private val user: String = "ark", private val password: String = "pw") : Closeable {
    private val here = InetAddress.getByName("127.0.0.1")
    private val control = ServerSocket(0, 20, here)
    val port: Int get() = control.localPort
    val files = ConcurrentHashMap<String, ByteArray>()
    val dirs: MutableSet<String> = ConcurrentHashMap.newKeySet<String>().apply { add("/") }
    /** Links, which MLSD lists as "OS.unix=slink" and LIST as "l". */
    val links: MutableSet<String> = ConcurrentHashMap.newKeySet<String>()
    /** Where a session starts (PWD before any CWD). */
    @Volatile var home = "/"
    /** Offer MLSD, and list MLST in FEAT. Off: MLSD is an unknown command and FEAT names nothing. */
    @Volatile var mlsd = false
    val commands: MutableList<String> = Collections.synchronizedList(ArrayList<String>())
    /** Did the last encrypted data connection take up the control connection's TLS session again? */
    @Volatile var dataResumed: Boolean? = null
    /** Like vsftpd's require_ssl_reuse: a data connection with a session of its own is refused. */
    @Volatile var requireReuse = false
    /** Cut the next upload after this many bytes (the connection drops), once. */
    @Volatile var cutAfter = -1L
    /** The TLS versions it speaks. TLS 1.3 sends session tickets after the handshake, which an upload never reads. */
    @Volatile var protocols = arrayOf("TLSv1.2")
    /** A slow disk: a pause after each piece of an upload it reads, so the end of a big file is still on its way when the phone is done writing. */
    @Volatile var readPauseMs = 0L
    /** Uploads that ended without the client's TLS goodbye or with the connection reset: a file that may have lost its end. */
    val brokenUploads: MutableList<String> = Collections.synchronizedList(ArrayList<String>())

    init {
        thread(isDaemon = true) {
            while (true) {
                val s = try { control.accept() } catch (e: Exception) { break }
                thread(isDaemon = true) { try { session(s) } catch (e: Exception) { /* the client went away */ } finally { try { s.close() } catch (e: Exception) { } } }
            }
        }
    }

    override fun close() { try { control.close() } catch (e: Exception) { } }

    private fun server(s: Socket): SSLSocket = (tls!!.socketFactory.createSocket(s, "127.0.0.1", s.port, true) as SSLSocket).apply {
        useClientMode = false
        enabledProtocols = protocols
        startHandshake()
    }

    private fun session(plain: Socket) {
        var sock: Socket = plain
        var r = BufferedReader(InputStreamReader(sock.getInputStream(), Charsets.UTF_8))
        var w: OutputStream = sock.getOutputStream()
        fun say(line: String) { w.write("$line\r\n".toByteArray(Charsets.UTF_8)); w.flush() }
        var name = ""
        var signedIn = false
        var private = false
        var rest = 0L
        var from = ""
        var passive: ServerSocket? = null
        var cwd = home
        fun abs(p: String): String = (if (p.startsWith("/")) p else (if (cwd == "/") "/" else "$cwd/") + p).trimEnd('/').ifEmpty { "/" }
        fun send(ds: Socket, text: String) = ds.use { d -> d.getOutputStream().let { o -> o.write(text.toByteArray(Charsets.UTF_8)); o.flush() } }
        fun inside(at: String, p: String): String? { val pre = if (at == "/") "/" else "$at/"; return p.takeIf { it != at && it.startsWith(pre) && '/' !in it.substring(pre.length) }?.substring(pre.length) }
        fun data(): Socket? {
            val ds = passive?.accept() ?: return null
            passive?.close(); passive = null
            if (!private) return ds
            val ssl = server(ds)
            val resumed = (sock as SSLSocket).session.id.contentEquals(ssl.session.id)
            dataResumed = resumed
            if (requireReuse && !resumed) { ssl.close(); return null }
            return ssl
        }
        say("220 fake server")
        while (true) {
            val line = r.readLine() ?: break
            commands.add(if (line.startsWith("PASS")) "PASS ***" else line)
            val cmd = line.substringBefore(' ').uppercase()
            val arg = line.substringAfter(' ', "")
            if (!signedIn && cmd !in setOf("AUTH", "USER", "PASS", "PBSZ", "PROT", "FEAT", "QUIT", "SYST")) { say("530 sign in first"); continue }
            when (cmd) {
                "AUTH" -> if (tls == null) say("502 no TLS here") else {
                    say("234 go on")
                    sock = server(plain)
                    r = BufferedReader(InputStreamReader(sock.getInputStream(), Charsets.UTF_8))
                    w = sock.getOutputStream()
                }
                "USER" -> { name = arg; say("331 password") }
                "PASS" -> if (name == user && arg == password) { signedIn = true; say("230 in") } else say("530 no")
                "PBSZ" -> say("200 ok")
                "PROT" -> { private = arg == "P"; say("200 ok") }
                "TYPE", "MFMT", "MDTM" -> say("200 ok")
                "SYST" -> say("215 UNIX Type: L8")
                "FEAT" -> if (mlsd) { say("211-Features:"); say(" MLST type*;size*;modify*;"); say(" UTF8"); say("211 End") } else say("211 no features")
                "PWD" -> say("257 \"${cwd.replace("\"", "\"\"")}\" is the current directory")
                "EPSV" -> { passive?.close(); passive = ServerSocket(0, 1, here); say("229 Entering Extended Passive Mode (|||${passive!!.localPort}|)") }
                "PASV" -> { passive?.close(); passive = ServerSocket(0, 1, here); val p = passive!!.localPort; say("227 Entering Passive Mode (8,8,8,8,${p / 256},${p % 256})") }
                "SIZE" -> files[arg]?.let { say("213 ${it.size}") } ?: say("550 no such file")
                "REST" -> { rest = arg.toLongOrNull() ?: 0; say("350 ok") }
                "STOR" -> {
                    say("150 go")
                    val ds = data()
                    if (ds == null) { say("522 SSL connection failed: session reuse required"); rest = 0; continue }
                    val got = ByteArrayOutputStream()
                    val cut = cutAfter
                    var dropped = false
                    try {
                        ds.use { d ->
                            val ins: InputStream = d.getInputStream()
                            val buf = ByteArray(64 * 1024)
                            while (true) {
                                val n = ins.read(buf)
                                if (n < 0) break
                                got.write(buf, 0, n)
                                if (cut >= 0 && got.size() >= cut) { dropped = true; break }
                                if (readPauseMs > 0) Thread.sleep(readPauseMs)
                            }
                        }
                    } catch (e: java.io.IOException) {
                        // As vsftpd answers when the data connection was reset under it.
                        brokenUploads.add(arg); rest = 0; say("426 Failure reading network stream."); continue
                    }
                    val kept = (files[arg] ?: ByteArray(0)).let { it.copyOf(minOf(rest, it.size.toLong()).toInt()) }
                    files[arg] = kept + (if (dropped) got.toByteArray().copyOf(cut.toInt()) else got.toByteArray())
                    rest = 0
                    if (dropped) { cutAfter = -1; sock.close(); return }
                    say("226 done")
                }
                "RETR" -> {
                    val b = files[arg]
                    if (b == null) { say("550 no such file"); continue }
                    say("150 go")
                    val ds = data()
                    if (ds == null) { say("522 SSL connection failed: session reuse required"); rest = 0; continue }
                    ds.use { d -> d.getOutputStream().let { o -> o.write(b, minOf(rest, b.size.toLong()).toInt(), b.size - minOf(rest, b.size.toLong()).toInt()); o.flush() } }
                    rest = 0
                    say("226 done")
                }
                "LIST" -> {
                    say("150 go")
                    val ds = data()
                    if (ds == null) { say("522 SSL connection failed: session reuse required"); continue }
                    val at = if (arg.isEmpty()) cwd else arg.trimEnd('/').ifEmpty { "/" }
                    val out = StringBuilder()
                    for (d in dirs.sorted()) inside(at, d)?.let { out.append("drwxr-xr-x 2 ark ark 4096 Jan 01 2026 $it\r\n") }
                    for (l in links.sorted()) inside(at, l)?.let { out.append("lrwxrwxrwx 1 ark ark 9 Jan 01 2026 $it -> elsewhere\r\n") }
                    for ((f, b) in files.toSortedMap()) inside(at, f)?.let { out.append("-rw-r--r-- 1 ark ark ${b.size} Jan 01 2026 $it\r\n") }
                    send(ds, out.toString())
                    say("226 done")
                }
                "MLSD" -> {
                    if (!mlsd) { say("500 Unknown command."); continue }
                    val at = if (arg.isEmpty()) cwd else abs(arg)
                    if (at !in dirs) { say("550 no such folder"); continue }
                    say("150 go")
                    val ds = data()
                    if (ds == null) { say("522 SSL connection failed: session reuse required"); continue }
                    // The folder itself and the one above come first, as most servers send them; some name the folder itself.
                    val out = StringBuilder("type=cdir;modify=20260101000000; .\r\ntype=pdir;modify=20260101000000; ..\r\n")
                    out.append("type=cdir;modify=20260101000000; ${at.substringAfterLast('/').ifEmpty { "/" }}\r\n")
                    for (d in dirs.sorted()) inside(at, d)?.let { out.append("type=dir;modify=20260101000000; $it\r\n") }
                    for (l in links.sorted()) inside(at, l)?.let { out.append("type=OS.unix=slink:/elsewhere;modify=20260101000000; $it\r\n") }
                    for ((f, b) in files.toSortedMap()) inside(at, f)?.let { out.append("type=file;size=${b.size};modify=20260101000000; $it\r\n") }
                    send(ds, out.toString())
                    say("226 done")
                }
                "RNFR" -> if (files.containsKey(arg)) { from = arg; say("350 to?") } else say("550 no such file")
                "RNTO" -> if (files.containsKey(arg)) say("553 taken") else { files[arg] = files.remove(from)!!; say("250 ok") }
                "DELE" -> if (files.remove(arg) != null) say("250 ok") else say("550 no such file")
                "MKD" -> if (dirs.add(arg.trimEnd('/').ifEmpty { "/" })) say("257 made") else say("550 there already")
                "CWD" -> if (abs(arg) in dirs) { cwd = abs(arg); say("250 ok") } else say("550 no such folder")
                "QUIT" -> { say("221 bye"); break }
                else -> say("502 no")
            }
        }
    }
}
