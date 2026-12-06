package co.immanuel.arkcleanup

import co.immanuel.arkcleanup.core.AskCert
import co.immanuel.arkcleanup.core.AskPlain
import co.immanuel.arkcleanup.core.CertChanged
import co.immanuel.arkcleanup.core.DriveCheck
import co.immanuel.arkcleanup.core.DriveRec
import co.immanuel.arkcleanup.core.FileFolder
import co.immanuel.arkcleanup.core.FileSources
import co.immanuel.arkcleanup.core.MoveCore
import co.immanuel.arkcleanup.core.Mover
import co.immanuel.arkcleanup.core.NotHome
import co.immanuel.arkcleanup.core.Picked
import co.immanuel.arkcleanup.core.Restore
import co.immanuel.arkcleanup.core.SignIn
import co.immanuel.arkcleanup.core.sha256
import co.immanuel.arkcleanup.net.FtpDest
import co.immanuel.arkcleanup.net.LanGuard
import co.immanuel.arkcleanup.net.certNames
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Assert.fail
import org.junit.BeforeClass
import org.junit.ClassRule
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import java.io.File
import java.net.InetAddress
import java.net.InetSocketAddress
import java.security.cert.CertificateException
import java.security.cert.X509Certificate
import java.util.Random

/**
 * move-spec/SPEC.md "Servers beyond home", against an FTP server on this computer that the guard is told to treat as
 * a server on the internet: an unchecked certificate asks, the accepted pin passes, another certificate is refused;
 * a server that does not encrypt asks; and nothing but a drive marked `beyond` may leave the home network.
 */
class ServerTrustTest {
    @get:Rule val tmp = TemporaryFolder()

    companion object {
        @ClassRule @JvmField val certs = TemporaryFolder()
        lateinit var mine: TestCert
        lateinit var other: TestCert

        @BeforeClass @JvmStatic fun makeCerts() {
            mine = TestCert(certs.root, "files.example.com", "dns:files.example.com,dns:*.cloud.example.com,ip:127.0.0.1")
            other = TestCert(certs.root, "someone.else", "dns:someone.else")
        }
    }

    private val names = mapOf("files.example.com" to "127.0.0.1", "other.example.com" to "127.0.0.1", "far.example.com" to "93.184.216.34", "nas.local" to "127.0.0.1")

    /** A guard for which this computer is not "home", so the server here stands in for one on the internet. */
    private fun farGuard() = LanGuard(
        resolve = { name -> listOf(InetAddress.getByAddress(name, InetAddress.getByName(names[name] ?: throw java.net.UnknownHostException(name)).address)) },
        resolveAny = { name -> listOf(InetAddress.getByAddress(name, InetAddress.getByName(names[name] ?: throw java.net.UnknownHostException(name)).address)) },
        isHome = { false },
    )

    private fun homeGuard() = LanGuard(resolve = { name -> listOf(InetAddress.getByName(names[name] ?: throw java.net.UnknownHostException(name))) })

    private val nobodyVouches: (Array<out X509Certificate>, String) -> Unit = { _, _ -> throw CertificateException("not signed by anyone the phone trusts") }
    private fun vouchesFor(c: TestCert): (Array<out X509Certificate>, String) -> Unit = { chain, _ -> if (!chain[0].encoded.contentEquals(c.cert.encoded)) throw CertificateException("not that one") }

    private fun signedIn(s: FakeFtp) = s.commands.any { it.startsWith("USER") || it.startsWith("PASS") }

    @Test fun `an unchecked certificate asks, the accepted pin passes, another certificate is refused`() {
        val g = farGuard()
        FakeFtp(mine.context).use { s ->
            // 1. The certificate cannot be checked: the person is asked, and nothing of the sign-in has been sent.
            val fp = try { FtpDest(g, "127.0.0.1", s.port, "ark", "pw", "/", beyond = true, systemTrust = nobodyVouches).connect(); fail("should ask"); "" }
                catch (e: AskCert) { assertEquals("127.0.0.1:${s.port}", e.address); e.fingerprint }
            assertEquals(sha256(mine.cert.encoded), fp)
            assertFalse("no user name or password before the person agreed", signedIn(s))

            // 2. "Use it anyway" keeps the pin: the same certificate now passes, encrypted.
            val d = FtpDest(g, "127.0.0.1", s.port, "ark", "pw", "/", pin = fp, beyond = true, systemTrust = nobodyVouches)
            d.connect()
            assertEquals(true, d.tls); assertEquals(fp, d.pin)
            val bytes = ByteArray(300_000).also { Random(1).nextBytes(it) }
            d.makedirs("ARK Cleanup")
            d.openWriter("ARK Cleanup/a.bin.ark-part", 0).use { w -> w.write(bytes, 0, bytes.size) }
            d.rename("ARK Cleanup/a.bin.ark-part", "ARK Cleanup/a.bin")
            assertEquals(bytes.size.toLong(), d.size("ARK Cleanup/a.bin"))
            assertEquals(sha256(bytes), sha256(d.read("ARK Cleanup/a.bin", 0).use { it.readBytes() }))
            assertEquals(sha256(bytes.copyOfRange(1000, bytes.size)), sha256(d.read("ARK Cleanup/a.bin", 1000).use { it.readBytes() }))
            assertEquals(listOf("ARK Cleanup"), d.listDirs(""))
            // The data connections took up the control connection's TLS session again, as many servers demand.
            assertEquals(true, s.dataResumed); assertEquals(true, d.lastDataResumed)
            assertTrue("EPSV first", s.commands.any { it == "EPSV" })
            d.close()

            // 3. A wrong password is a wrong password, not a certificate question.
            try { FtpDest(g, "127.0.0.1", s.port, "ark", "nope", "/", pin = fp, beyond = true, systemTrust = nobodyVouches).connect(); fail("signed in") } catch (e: SignIn) { /* right */ }
        }
        // 4. Later the server shows another certificate: ARK Cleanup stops, before the sign-in is sent, whoever vouches for it.
        FakeFtp(other.context).use { s ->
            val pinned = sha256(mine.cert.encoded)
            try { FtpDest(g, "127.0.0.1", s.port, "ark", "pw", "/", tls = true, pin = pinned, beyond = true, systemTrust = nobodyVouches).connect(); fail("took another certificate") }
            catch (e: CertChanged) { assertEquals("127.0.0.1:${s.port}", e.address) }
            assertFalse(signedIn(s))
        }
    }

    @Test fun `a certificate the phone can check, made out to the server's name, needs no question`() {
        val g = farGuard()
        FakeFtp(mine.context).use { s ->
            val d = FtpDest(g, "files.example.com", s.port, "ark", "pw", "/", beyond = true, systemTrust = vouchesFor(mine))
            d.connect()
            assertEquals(true, d.tls); assertEquals("nothing is pinned: such a certificate may be renewed", "", d.pin)
            d.close()
            // By its number too, since the certificate names it.
            FtpDest(g, "127.0.0.1", s.port, "ark", "pw", "/", beyond = true, systemTrust = vouchesFor(mine)).apply { connect(); close() }
            // Vouched for, but made out to another name: asked.
            s.commands.clear()
            try { FtpDest(g, "other.example.com", s.port, "ark", "pw", "/", beyond = true, systemTrust = vouchesFor(mine)).connect(); fail("wrong name") } catch (e: AskCert) { /* right */ }
            assertFalse(signedIn(s))
        }
    }

    @Test fun `the names on a certificate are matched strictly`() {
        val lit = LanGuard()::literal
        assertTrue(certNames(mine.cert, "files.example.com", lit))
        assertTrue(certNames(mine.cert, "FILES.example.com.", lit))
        assertTrue(certNames(mine.cert, "a.cloud.example.com", lit))
        assertFalse(certNames(mine.cert, "a.b.cloud.example.com", lit))
        assertFalse(certNames(mine.cert, "cloud.example.com", lit))
        assertFalse(certNames(mine.cert, "example.com", lit))
        assertFalse(certNames(mine.cert, "xfiles.example.com", lit))
        assertTrue(certNames(mine.cert, "127.0.0.1", lit))
        assertFalse(certNames(mine.cert, "127.0.0.2", lit))
        assertFalse(certNames(other.cert, "files.example.com", lit))
    }

    @Test fun `a server that does not encrypt asks first, and is used only after Use it anyway`() {
        val g = farGuard()
        FakeFtp(null).use { s ->
            try { FtpDest(g, "127.0.0.1", s.port, "ark", "pw", "/", beyond = true).connect(); fail("should ask") } catch (e: AskPlain) { assertEquals("127.0.0.1:${s.port}", e.address) }
            assertFalse("no user name or password before the person agreed", signedIn(s))
            val d = FtpDest(g, "127.0.0.1", s.port, "ark", "pw", "/", beyond = true, plainOk = true)
            d.connect()
            assertEquals(false, d.tls)
            d.writeText("x.txt", "hello")
            assertEquals("hello", d.readText("x.txt"))
            d.close()
            // The PASV reply named 8.8.8.8: the data went to the server itself all the same.
            assertEquals("hello", s.files["/x.txt"]!!.toString(Charsets.UTF_8))
        }
        // A server once used encrypted is never quietly used without it, agreed or not.
        FakeFtp(null).use { s ->
            try { FtpDest(g, "127.0.0.1", s.port, "ark", "pw", "/", tls = true, beyond = true, plainOk = true).connect(); fail("went plain") } catch (e: co.immanuel.arkcleanup.core.DriveGone) { /* right */ }
            assertFalse(signedIn(s))
        }
    }

    @Test fun `only a drive marked beyond may leave the home network, and only for its own server`() {
        // A remembered home drive whose name now points off the home network is refused before any packet.
        val look = { name: String -> listOf(InetAddress.getByName(names[name] ?: throw java.net.UnknownHostException(name))) }
        val g = LanGuard(resolve = look, bind = { fail("a socket was about to connect") }, resolveAny = look)
        try { FtpDest(g, "far.example.com", 21, "ark", "pw", "/").connect(); fail("left home") } catch (e: NotHome) { assertEquals("far.example.com", e.address) }
        try { FtpDest(g, "93.184.216.34", 21, "ark", "pw", "/").connect(); fail("left home") } catch (e: NotHome) { /* right */ }
        // What a typed address is.
        assertEquals(true, g.atHome("192.168.1.1")); assertEquals(true, g.atHome("nas.local"))
        assertEquals(false, g.atHome("far.example.com")); assertEquals(false, g.atHome("8.8.8.8"))
        assertNull(g.atHome("no.such.name")); assertNull(g.atHome(" "))
        // The gate of a server beyond home lets a socket go to that server, and to nothing else.
        val gate = g.beyond("far.example.com")
        assertEquals(listOf("93.184.216.34"), gate.addresses().map { it.hostAddress })
        for (attempt in listOf<() -> Any>(
            { gate.factory.createSocket(InetAddress.getByName("8.8.8.8"), 21) },
            { gate.factory.createSocket("far.example.com", 21) },
            { gate.factory.createSocket().connect(InetSocketAddress(InetAddress.getByName("192.168.1.1"), 21), 1000) },
            { gate.factory.createSocket().connect(InetSocketAddress.createUnresolved("far.example.com", 21), 1000) },
            { g.beyond("8.8.4.4").factory.createSocket(InetAddress.getByName("8.8.4.4"), 21) },   // addresses() was never asked: nothing is allowed yet
        )) try { attempt(); fail("should be refused") } catch (e: NotHome) { /* refused before any packet */ }
    }

    @Test fun `a drive at home is asked nothing, whatever its certificate`() {
        FakeFtp(other.context).use { s ->
            val d = FtpDest(homeGuard(), "nas.local", s.port, "ark", "pw", "/")
            d.connect()
            assertEquals(true, d.tls)
            assertEquals("the first certificate seen at home is remembered", sha256(other.cert.encoded), d.pin)
            d.close()
        }
    }

    @Test fun `a big file sent over TLS 1_3 to a slow server arrives whole`() {
        // A TLS 1.3 server sends session tickets after the handshake, which an upload never reads. Closing a connection
        // with unread bytes in it resets it, and the reset threw away the end of the file still on its way: the test
        // drive's vsftpd answered 426 and every big copy over FTPS failed.
        FakeFtp(mine.context).use { s ->
            s.protocols = arrayOf("TLSv1.3")
            s.readPauseMs = 2
            val d = FtpDest(homeGuard(), "nas.local", s.port, "ark", "pw", "/")
            d.connect()
            assertEquals(true, d.tls)
            val bytes = ByteArray(6 * 1024 * 1024 + 123).also { Random(9).nextBytes(it) }
            for (i in 0 until 2) {
                d.openWriter("big$i.bin", 0).use { w -> var at = 0; while (at < bytes.size) { val n = minOf(1 shl 20, bytes.size - at); w.write(bytes, at, n); at += n } }
                assertEquals(emptyList<String>(), s.brokenUploads)
                assertEquals(sha256(bytes), sha256(s.files.getValue("/big$i.bin")))
            }
            assertEquals(sha256(bytes), sha256(d.read("big0.bin", 0).use { it.readBytes() }))
            assertEquals(sha256(bytes.copyOfRange(5000, bytes.size)), sha256(d.read("big1.bin", 5000).use { it.readBytes() }))
            d.close()
        }
    }

    @Test fun `a move to a server beyond home that demands TLS session reuse, cut and carried on, and brought back`() {
        val g = farGuard()
        val phone = tmp.newFolder("phone")
        val state = tmp.newFolder("state")
        val big = File(phone, "DCIM/film.mp4").apply { parentFile!!.mkdirs(); writeBytes(ByteArray(MoveCore.CHUNK * 2 + 4321).also { Random(5).nextBytes(it) }) }
        val small = File(phone, "DCIM/a.jpg").apply { writeBytes(ByteArray(7000).also { Random(6).nextBytes(it) }) }
        val want = mapOf("DCIM/film.mp4" to sha256(big.readBytes()), "DCIM/a.jpg" to sha256(small.readBytes()))
        FakeFtp(mine.context).use { s ->
            s.requireReuse = true
            val rec = DriveRec(kind = "ftp", label = "My server", host = "127.0.0.1", port = s.port, user = "ark", base = "/", beyond = true, pin = sha256(mine.cert.encoded))
            val make = { r: DriveRec -> FtpDest(g, r.host, r.port, r.user, "pw", r.base, r.tls, r.pin, r.beyond, r.plainOk, nobodyVouches) }
            val m = Mover(state, FileSources, make, retryMs = listOf(50L), saveEveryMs = 0)
            val folder = FileFolder(File(phone, "DCIM"))
            val picked = folder.list().map { Picked(it.name, 2, folder, it) }
            val plan = m.plan(picked, rec, "Test Phone", { f, e -> f.file(e)?.path }, { src, _ -> File(src).relativeTo(phone).path })
            assertTrue(plan.drive.beyond); assertEquals(true, plan.drive.tls)
            m.begin(plan.id)
            s.cutAfter = MoveCore.CHUNK + 100L                       // the connection drops inside the second chunk
            assertEquals("done", m.run())
            assertFalse(big.exists()); assertFalse(small.exists())
            for ((name, h) in want) assertEquals(name, h, sha256(s.files.getValue("/ARK Cleanup/Test Phone/$name")))
            assertTrue(s.files.keys.none { it.endsWith(MoveCore.PART_SUFFIX) })
            assertEquals(true, s.dataResumed)
            assertEquals(plan.drive.id, DriveCheck.readMarker(make(plan.drive).apply { connect() }))

            // Bring everything back from that server into an empty phone.
            val fresh = tmp.newFolder("fresh")
            val d = make(plan.drive).apply { connect() }
            val folders = Restore.list(d, "Test Phone")
            assertEquals(1, folders.size); assertEquals(2, folders[0].files)
            val r = Restore.run(d, folders[0], fresh, { Long.MAX_VALUE })
            d.close()
            assertEquals(2, r.brought)
            for ((name, h) in want) assertEquals(name, h, sha256(File(fresh, "ARK Cleanup restored/$name").let { if (it.exists()) it else File(fresh, name) }.readBytes()))
        }
    }
}
