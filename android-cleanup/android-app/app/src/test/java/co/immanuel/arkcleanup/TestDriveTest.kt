package co.immanuel.arkcleanup

import co.immanuel.arkcleanup.core.Dest
import co.immanuel.arkcleanup.core.DestWriter
import co.immanuel.arkcleanup.core.DriveCheck
import co.immanuel.arkcleanup.core.DriveGone
import co.immanuel.arkcleanup.core.DriveRec
import co.immanuel.arkcleanup.core.FileFolder
import co.immanuel.arkcleanup.core.FileSources
import co.immanuel.arkcleanup.core.MoveCore
import co.immanuel.arkcleanup.core.MoveError
import co.immanuel.arkcleanup.core.Mover
import co.immanuel.arkcleanup.core.Picked
import co.immanuel.arkcleanup.core.Reasons
import co.immanuel.arkcleanup.core.Refused
import co.immanuel.arkcleanup.core.SignIn
import co.immanuel.arkcleanup.core.Smb1Only
import co.immanuel.arkcleanup.core.sha256
import co.immanuel.arkcleanup.net.FtpDest
import co.immanuel.arkcleanup.net.LanGuard
import co.immanuel.arkcleanup.net.NoFolder
import co.immanuel.arkcleanup.net.NotTheDrive
import co.immanuel.arkcleanup.net.Smb
import co.immanuel.arkcleanup.net.SmbDest
import co.immanuel.arkcleanup.net.SmbServer
import org.apache.commons.net.ftp.FTP
import org.apache.commons.net.ftp.FTPClient
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotEquals
import org.junit.Assert.assertTrue
import org.junit.Assert.fail
import org.junit.Assume.assumeTrue
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import java.io.File
import java.util.Random
import java.util.UUID

/**
 * Against the test drive (move-spec/test-drive, `./rig.sh up`): Samba on 127.0.0.1:1445, an SMB1-only Samba on 1446,
 * vsftpd with TLS on 2121. Skipped when it is not running. Each run writes under its own device folder
 * ("ARK Cleanup/android-<random>") and removes it afterwards; other apps' tests share the rig. Interruptions are made
 * here in the test (never with rig.sh), so nobody else's test is cut.
 */
class TestDriveTest {
    @get:Rule val tmp = TemporaryFolder()

    private val host = "127.0.0.1"
    private val user = "ark"
    private val pw = "ark-test-1"
    private val device = "android-" + UUID.randomUUID().toString().take(8)
    private val guard = LanGuard()

    private fun up(port: Int) = guard.open(host, port, 1000)

    private fun smb(share: String = "drive", guest: Boolean = false, password: String = pw) = SmbDest(guard, host, 1445, share, if (guest) "" else user, password, guest)
    private fun ftp(base: String = "/drive", password: String = pw, tls: Boolean? = null, pin: String = "") = FtpDest(guard, host, 2121, user, password, base, tls, pin)

    /** Cuts the connection once, in the middle of the given chunk of a part file. */
    private class Cut(val inner: Dest, val atChunk: Int, val armed: BooleanArray) : Dest by inner, co.immanuel.arkcleanup.core.TlsAware {
        override val tls: Boolean? get() = (inner as? co.immanuel.arkcleanup.core.TlsAware)?.tls
        override val pin: String get() = (inner as? co.immanuel.arkcleanup.core.TlsAware)?.pin ?: ""
        var n = 0
        override fun openWriter(rel: String, offset: Long, truncate: Boolean): DestWriter {
            val w = inner.openWriter(rel, offset, truncate)
            return object : DestWriter by w {
                override fun write(b: ByteArray, off: Int, len: Int) {
                    if (armed[0] && rel.endsWith(MoveCore.PART_SUFFIX) && ++n == atChunk) {
                        armed[0] = false
                        w.write(b, off, len / 2)   // half a chunk reaches the drive, then the Wi-Fi drops
                        try { inner.close() } catch (e: Exception) { }
                        throw DriveGone()
                    }
                    w.write(b, off, len)
                }
            }
        }
    }

    private fun files(vararg sizes: Int): List<File> {
        val dir = tmp.newFolder("phone-" + UUID.randomUUID())
        return sizes.mapIndexed { i, size -> File(dir, "f$i.bin").apply { writeBytes(ByteArray(size).also { Random(i * 31L + size).nextBytes(it) }); setLastModified(1_650_000_000_000L + i * 1000) } }
    }

    private fun move(rec: DriveRec, make: () -> Dest, list: List<File>): Mover {
        val m = Mover(tmp.newFolder("state-" + UUID.randomUUID()), FileSources, { make() }, retryMs = listOf(200))
        val p = m.plan(list.map { Picked(it.path, 2, FileFolder(it.parentFile!!), FileFolder.entryOf(it)!!) }, rec, device, { f, e -> f.file(e)?.path }, { s, _ -> File(s).name })
        m.begin(p.id)
        m.run()
        return m
    }

    private fun remoteHash(d: Dest, rel: String): String = d.read(rel, 0).use { sha256(it.readBytes()) }

    private fun cleanUp(d: Dest, m: Mover) {
        try {
            d.connect()
            val dev = MoveCore.ROOT + "/" + MoveCore.deviceFolder(device)
            for (f in m.job?.files.orEmpty()) { d.delete(f.remote); d.delete(f.remote.substringBeforeLast('/') + "/" + MoveCore.partName(f.remote.substringAfterLast('/'))) }
            d.delete("$dev/${MoveCore.INDEX}")
            when (d) { is SmbDest -> d.removeDir(dev); is FtpDest -> d.removeDir(dev) }
        } catch (e: Exception) { /* best effort */ } finally { d.close() }
    }

    // ---------------------------------------------------------------------------------------------- SMB

    @Test fun `SMB move with sign-in, cut halfway and carried on`() {
        assumeTrue("test drive not running", up(1445))
        val list = files(MoveCore.CHUNK * 3 + 1234, 5000)
        val want = list.map { sha256(it.readBytes()) }
        val armed = booleanArrayOf(true)
        val rec = DriveRec(kind = "smb", label = "Test SMB", host = host, port = 1445, share = "drive", user = user)
        val m = move(rec, { Cut(smb(), 2, armed) }, list)
        assertEquals(m.state()!!.files.joinToString { it.text }, "done", m.job!!.status)
        assertFalse(armed[0])
        val d = smb().apply { connect() }
        try {
            for ((i, f) in m.job!!.files.sortedBy { it.name }.withIndex()) assertEquals(want[i], remoteHash(d, f.remote))
            assertTrue(list.none { it.exists() })
            val index = JSONObject(d.readText(MoveCore.ROOT + "/" + device + "/" + MoveCore.INDEX)!!)
            assertEquals(2, index.getJSONArray("files").length())
            assertEquals(MoveCore.CHUNK * 3L + 1234, d.size(m.job!!.files[0].remote))
            println("SMB: the server says the drive's format is ${d.fs()}; free ${d.free()}")
        } finally { cleanUp(d, m) }
    }

    @Test fun `SMB guest share is checked and measured`() {
        assumeTrue("test drive not running", up(1445))
        val d = smb("guest", guest = true)
        try {
            val r = DriveCheck.check(d, device)
            assertTrue(r.id.isNotEmpty())
            assertTrue(r.speed!!.writeBps > 0)
            assertTrue(r.speed!!.readBps > 0)
            assertEquals(r.id, DriveCheck.readMarker(d))
            d.removeDir(MoveCore.ROOT + "/" + device)
        } finally { d.close() }
    }

    @Test fun `SMB wrong password asks to sign in again`() {
        assumeTrue("test drive not running", up(1445))
        try { smb(password = "not-the-password").connect(); fail("signed in with a wrong password") } catch (e: SignIn) { /* right */ }
    }

    @Test fun `SMB1-only server gets the SMB1 outcome`() {
        assumeTrue("test drive not running", up(1446))
        assertTrue(Smb.smb1Only(guard, host, 1446))
        assertFalse(Smb.smb1Only(guard, host, 1445))
        try {
            SmbDest(guard, host, 1446, "drive", user, pw, false).connect()
            fail("used SMB1")
        } catch (e: Smb1Only) {
            assertEquals(host, e.address)
            assertTrue(Smb1Only.text(host).contains("ftp://$host"))
        }
    }

    @Test fun `SMB share listing through DCE-RPC`() {
        assumeTrue("test drive not running", up(1445))
        SmbServer.open(guard, host, 1445, user, pw, false).use { s ->
            val shares = s.shares()
            println("SMB shares: $shares")
            assertTrue(shares.toString(), shares.containsAll(listOf("drive", "guest", "small")))
            assertTrue(shares.none { it.endsWith("$") })
        }
    }

    @Test fun `SMB full drive stops cleanly`() {
        assumeTrue("test drive not running", up(1445))
        val list = files(70 * 1024 * 1024, 1000)
        val rec = DriveRec(kind = "smb", label = "Small", host = host, port = 1445, share = "small", user = user)
        val m = try { move(rec, { smb("small") }, list) } catch (e: co.immanuel.arkcleanup.core.DriveFull) {
            println("SMB small share: full already at the check"); return
        }
        val d = smb("small")
        try {
            val big = m.job!!.files.first { it.size > 1_000_000 }
            assertEquals(m.state()!!.files.joinToString { it.text }, "failed", big.state)
            assertEquals(Reasons.FULL, big.reason)
            assertTrue(list[0].exists())
            d.connect()
            assertEquals(-1L, d.size(big.remote.substringBeforeLast('/') + "/" + MoveCore.partName(big.remote.substringAfterLast('/'))))
        } finally { cleanUp(d, m) }
    }

    // ---------------------------------------------------------------------------------------------- FTP

    @Test fun `FTP move over TLS, cut halfway and carried on with REST`() {
        assumeTrue("test drive not running", up(2121))
        val list = files(MoveCore.CHUNK * 3 + 999, 10)
        val want = list.map { sha256(it.readBytes()) }
        val armed = booleanArrayOf(true)
        val rec = DriveRec(kind = "ftp", label = "Test FTP", host = host, port = 2121, base = "/drive", user = user)
        val m = move(rec, { Cut(ftp(), 3, armed) }, list)
        assertEquals(m.state()!!.files.joinToString { it.text }, "done", m.job!!.status)
        assertFalse(armed[0])
        val saved = m.drives.all().single()
        assertEquals(true, saved.tls)
        assertTrue(saved.pin.length == 64)
        val d = ftp(tls = true, pin = saved.pin).apply { connect() }
        try {
            for ((i, f) in m.job!!.files.sortedBy { it.name }.withIndex()) assertEquals(want[i], remoteHash(d, f.remote))
            assertTrue(list.none { it.exists() })
            assertTrue(JSONObject(d.readText(MoveCore.ROOT + "/" + device + "/" + MoveCore.INDEX)!!).getJSONArray("files").length() == 2)
        } finally { cleanUp(d, m) }
    }

    @Test fun `FTP wrong password, and a changed certificate, are refused`() {
        assumeTrue("test drive not running", up(2121))
        try { ftp(password = "nope").connect(); fail("signed in with a wrong password") } catch (e: SignIn) { /* right */ }
        val first = ftp().apply { connect() }
        assertEquals(true, first.tls)
        val pin = first.pin
        first.close()
        assertNotEquals("", pin)
        try { ftp(tls = true, pin = "0".repeat(64)).connect(); fail("took a different certificate") } catch (e: NotTheDrive) { /* right */ }
        ftp(tls = true, pin = pin).apply { connect(); close() }
    }

    @Test fun `FTP full drive stops cleanly`() {
        assumeTrue("test drive not running", up(2121))
        val list = files(70 * 1024 * 1024, 1000)
        val rec = DriveRec(kind = "ftp", label = "Small", host = host, port = 2121, base = "/small", user = user)
        val m = try { move(rec, { ftp("/small") }, list) } catch (e: co.immanuel.arkcleanup.core.DriveFull) {
            println("FTP small folder: full already at the check"); return
        }
        val d = ftp("/small")
        try {
            val big = m.job!!.files.first { it.size > 1_000_000 }
            assertEquals(m.state()!!.files.joinToString { it.text }, "failed", big.state)
            assertEquals(Reasons.FULL, big.reason)
            assertTrue(list[0].exists())
        } finally { cleanUp(d, m) }
    }

    // ---------------------------------------------------------------------------------------------- FTP: choosing the folder
    // SPEC.md "The person chooses the folder" and "What every port tests". vsftpd offers no MLSD, so the LIST path is the
    // one tested here; FtpDest reaches it over FTPS, as it would a router that takes AUTH TLS.

    /** A plain FTP client of the test's own, to lay out folders and clear them away behind FtpDest's back. */
    private fun raw(): FTPClient = FTPClient().apply {
        controlEncoding = "UTF-8"
        connect(host, 2121)
        check(login(user, pw)) { "the test drive refused its own sign-in" }
        enterLocalPassiveMode()
        setFileType(FTP.BINARY_FILE_TYPE)
        setListHiddenFiles(true)      // LIST -a: the dot names too, so nothing is left behind
    }

    private fun rmTree(f: FTPClient, path: String) {
        if (!f.changeWorkingDirectory(path)) return
        for (x in f.listFiles()) {
            if (x.name == "." || x.name == "..") continue
            if (x.isDirectory) rmTree(f, "$path/${x.name}") else f.deleteFile("$path/${x.name}")
        }
        f.removeDirectory(path)
    }

    private val shownFolders = listOf("b-second", "Photos", "two  spaces", "Älbum")   // sorted by name ignoring case

    /** A folder of the test's own under /drive/, laid out as the Mac's test lays it out, and FtpDest signed in at the top. */
    private fun folderTest(block: (top: String, d: FtpDest, r: FTPClient) -> Unit) {
        assumeTrue("test drive not running", up(2121))
        val top = "/drive/android-folders-" + UUID.randomUUID().toString().take(8)
        val r = raw()
        try {
            for (sub in listOf("", "/Photos", "/b-second", "/.hidden", "/" + MoveCore.ROOT, "/Älbum", "/two  spaces")) assertTrue(sub, r.makeDirectory(top + sub))
            assertTrue(r.storeFile("$top/a-file.txt", "not a folder".byteInputStream()))
            val d = ftp("/")
            try { d.connect(); block(top, d, r) } finally { d.close() }
        } finally {
            try { rmTree(r, top) } finally { try { r.logout(); r.disconnect() } catch (e: Exception) { } }
        }
    }

    @Test fun `FTP folder list hides dot names and ARK Cleanup, and says ARK Cleanup is there`() = folderTest { top, d, _ ->
        val l = d.folders(top, "Rig")
        assertEquals(shownFolders, l.names)
        assertTrue(l.here)
        d.folders("$top/Photos").let { assertEquals(emptyList<String>(), it.names); assertFalse(it.here) }
        try { d.folders("$top/not-here", "Rig"); fail("listed a folder that is not there") } catch (e: NoFolder) { assertEquals("That folder is not on Rig any more.", e.reason) }
    }

    @Test fun `FTP folder opens at the typed folder when it is there, else where the server put the person`() = folderTest { top, d, _ ->
        assertEquals("/", d.where())                          // vsftpd puts the person at the top of its home folder
        assertEquals(top, d.startAt(top))
        assertEquals(top, d.startAt("$top/"))
        assertEquals("/", d.startAt("$top/no/such/folder"))
        assertEquals("/", d.startAt("/"))
        assertEquals(-1L, d.free())
    }

    @Test fun `FTP folder Up one folder stops at the top`() = folderTest { top, d, _ ->
        val seen = ArrayList<String>()
        var at = top
        repeat(4) { at = MoveCore.ftpFolder(at, "..")!!; d.folders(at); seen += at }
        assertEquals(listOf("/drive", "/", "/", "/"), seen)
        assertTrue(d.folders("/").names.contains("drive"))
        val name = top.substringAfterLast('/')
        assertTrue(d.folders("/drive").names.contains(name))
        assertEquals(shownFolders, d.folders(MoveCore.ftpFolder("/drive", name)!!).names)   // and back down by name
    }

    @Test fun `FTP New folder makes and opens it, and a bad name is refused`() = folderTest { top, d, _ ->
        val made = d.makeFolder("$top/Photos", "Holiday 2026")
        assertEquals("$top/Photos/Holiday 2026", made)
        assertEquals(emptyList<String>(), d.folders(made).names)                 // the screen opens it next
        assertEquals(listOf("Holiday 2026"), d.folders("$top/Photos").names)
        assertEquals(made, d.makeFolder("$top/Photos", "Holiday 2026"))          // there already: opened all the same
        for (bad in listOf("", ".x", "a/b", "a\\b", MoveCore.ROOT, "ark cleanup", "end.", " lead", "trail ")) {
            try { d.makeFolder(top, bad); fail("made \"$bad\"") } catch (e: MoveError) { assertEquals(bad, FtpDest.BAD_NAME, e.reason) }
        }
        assertEquals(shownFolders, d.folders(top).names)
    }

    @Test fun `FTP Use this folder makes ARK Cleanup there or finds it, and it becomes the base`() = folderTest { top, d, r ->
        val folder = "$top/b-second"
        assertEquals(folder, d.useFolder(folder))
        assertEquals(folder, d.base)
        d.folders(folder).let { assertEquals(emptyList<String>(), it.names); assertTrue(it.here) }
        assertEquals(folder, d.useFolder("$folder/"))                     // the second time: found, not made again
        assertEquals(top, d.useFolder(top))                                // ARK Cleanup was there already
        assertEquals(top, d.base)
        // The check and a move then write inside the folder used, and the drive is remembered with it as its base.
        val list = files(5000)
        val m = move(DriveRec(kind = "ftp", label = "Rig", host = host, port = 2121, base = folder, user = user), { ftp(folder) }, list)
        assertEquals(m.state()!!.files.joinToString { it.text }, "done", m.job!!.status)
        assertEquals(folder, m.drives.all().single().base)
        val remote = m.job!!.files.single().remote
        assertTrue(remote, remote.startsWith(MoveCore.ROOT + "/"))
        assertEquals("5000", r.getSize("$folder/$remote")?.trim())
        assertTrue(r.getSize("$folder/${MoveCore.ROOT}/${MoveCore.MARKER}") != null)
        assertFalse(list[0].exists())
    }

    @Test fun `FTP Use this folder where nothing may be written keeps the person there`() = folderTest { top, d, r ->
        val locked = "$top/Photos"
        assumeTrue("this FTP server does not allow SITE CHMOD", r.sendSiteCommand("CHMOD 555 $locked"))
        try {
            val before = d.base
            try { d.useFolder(locked); fail("used a folder that takes no new files") } catch (e: Refused) { assertEquals(FtpDest.NOT_HERE, e.reason) }
            assertEquals(before, d.base)
            try { d.makeFolder(locked, "Inside"); fail("made a folder where none may be made") } catch (e: Refused) { assertEquals(FtpDest.NOT_HERE, e.reason) }
            d.folders(locked).let { assertEquals("nothing was made", emptyList<String>(), it.names); assertFalse(it.here) }
        } finally { r.sendSiteCommand("CHMOD 755 $locked") }
    }
}
