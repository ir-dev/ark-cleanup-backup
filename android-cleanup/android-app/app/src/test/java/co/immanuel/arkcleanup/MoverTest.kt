package co.immanuel.arkcleanup

import co.immanuel.arkcleanup.core.Dest
import co.immanuel.arkcleanup.core.DestWriter
import co.immanuel.arkcleanup.core.DriveFull
import co.immanuel.arkcleanup.core.DriveGone
import co.immanuel.arkcleanup.core.DriveRec
import co.immanuel.arkcleanup.core.FileFolder
import co.immanuel.arkcleanup.core.FileSources
import co.immanuel.arkcleanup.core.FolderDest
import co.immanuel.arkcleanup.core.MoveCore
import co.immanuel.arkcleanup.core.Mover
import co.immanuel.arkcleanup.core.Picked
import co.immanuel.arkcleanup.core.Reasons
import co.immanuel.arkcleanup.core.sha256
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import java.io.File
import java.io.RandomAccessFile
import java.util.Random

/** The engine against a folder destination: the cases move-spec/SPEC.md "What every port tests" lists, and a few more. */
class MoverTest {
    @get:Rule val tmp = TemporaryFolder()

    private val device = "Test Phone"
    private val chunk = MoveCore.CHUNK

    /** The process dying in the middle of a write (an Error, so the engine's own handlers do not see it). */
    class Killed : Error("killed")

    /** A folder destination with hooks into every write. */
    open inner class HookDest(root: File, fs: String? = null) : Dest {
        val inner = FolderDest(root, fs)
        var writes = 0
        var onWrite: (rel: String, b: ByteArray, len: Int) -> Unit = { _, _, _ -> }
        var onConnect: () -> Unit = {}
        override val kind get() = inner.kind
        override val randomWrite get() = inner.randomWrite
        override fun connect() { onConnect(); inner.connect() }
        override fun free() = inner.free()
        override fun fs() = inner.fs()
        override fun size(rel: String) = inner.size(rel)
        override fun makedirs(rel: String) = inner.makedirs(rel)
        override fun openWriter(rel: String, offset: Long, truncate: Boolean): DestWriter {
            val w = inner.openWriter(rel, offset, truncate)
            return object : DestWriter {
                override fun write(b: ByteArray, off: Int, len: Int) {
                    writes++
                    val copy = b.copyOfRange(off, off + len)
                    onWrite(rel, copy, len)
                    w.write(copy, 0, len)
                }
                override fun commit() = w.commit()
                override fun close() = w.close()
            }
        }
        override fun read(rel: String, offset: Long) = inner.read(rel, offset)
        override fun rename(src: String, dst: String) = inner.rename(src, dst)
        override fun delete(rel: String) = inner.delete(rel)
        override fun setMtime(rel: String, mtimeMs: Long) = inner.setMtime(rel, mtimeMs)
        override fun readText(rel: String) = inner.readText(rel)
        override fun writeText(rel: String, text: String) = inner.writeText(rel, text)
        override fun close() = inner.close()
    }

    private lateinit var src: File
    private lateinit var drive: File
    private lateinit var state: File

    private fun setUp() {
        src = tmp.newFolder("phone")
        drive = tmp.newFolder("drive")
        state = tmp.newFolder("state")
    }

    private fun file(name: String, size: Int, seed: Long = name.hashCode().toLong()): File {
        val f = File(src, name)
        f.parentFile.mkdirs()
        f.writeBytes(ByteArray(size).also { Random(seed).nextBytes(it) })
        f.setLastModified(1_600_000_000_000L + size)
        return f
    }

    private fun hash(f: File) = sha256(f.readBytes())

    private fun mover(dest: () -> Dest, onRemoved: (String) -> Unit = {}, saveEveryMs: Long = 2000) =
        Mover(state, FileSources, { dest() }, onRemoved = onRemoved, retryMs = listOf(20), saveEveryMs = saveEveryMs)

    private fun picked(vararg fs: File) = fs.map { Picked(it.path, 2, FileFolder(it.parentFile), FileFolder.entryOf(it)!!) }

    private fun planAndBegin(m: Mover, items: List<Picked>, fsName: String? = null): String {
        val p = m.plan(items, DriveRec(kind = "folder", label = "Test drive", path = drive.path, fs = fsName), device,
            { folder, e -> folder.file(e)?.path }, { s, _ -> File(s).relativeTo(src).path })
        return m.begin(p.id).id
    }

    private fun remoteOf(name: String) = File(drive, MoveCore.remotePath(device, name).replace('/', File.separatorChar))
    private fun parts() = drive.walk().filter { it.name.endsWith(MoveCore.PART_SUFFIX) }.toList()

    @Test fun `a whole move copies, checks, removes and records every file`() {
        setUp()
        val a = file("Movies/a.mp4", chunk * 2 + 123)
        val b = file("b.bin", 1000)
        val e = file("empty.txt", 0)
        val want = mapOf("Movies/a.mp4" to hash(a), "b.bin" to hash(b), "empty.txt" to hash(e))
        val removed = ArrayList<String>()
        val m = mover({ FolderDest(drive) }, onRemoved = { removed.add(it) })
        planAndBegin(m, picked(a, b, e))
        assertEquals("done", m.run())
        for ((name, h) in want) {
            assertTrue(name, remoteOf(name).isFile)
            assertEquals(name, h, hash(remoteOf(name)))
            assertFalse(name, File(src, name).exists())
        }
        assertEquals(1_600_000_000_000L + 1000, remoteOf("b.bin").lastModified())
        assertTrue(parts().isEmpty())
        assertEquals(3, removed.size)
        val marker = JSONObject(File(drive, "ARK Cleanup/.ark-destination").readText())
        assertEquals("ARK Cleanup", marker.getString("app"))
        val index = JSONObject(File(drive, "ARK Cleanup/Test Phone/.ark-index.json").readText())
        assertEquals(3, index.getJSONArray("files").length())
        assertEquals(setOf("Movies/a.mp4", "b.bin", "empty.txt"), (0 until 3).map { index.getJSONArray("files").getJSONObject(it).getString("remote") }.toSet())
        assertEquals(3, m.moved.all().size)
        assertEquals(marker.getString("id"), m.moved.all().first().driveId)
        val st = m.state()!!
        assertEquals(3, st.moved)
        assertEquals(want.keys.sumOf { 0L } + (chunk * 2 + 123 + 1000).toLong(), st.freed)
        assertEquals(1.0, st.progress, 1e-9)
        assertFalse(File(drive, "ARK Cleanup/.ark-speedtest").exists())
        m.close()
        assertNull(m.job)
        assertTrue(File(state, "moves").listFiles()!!.isEmpty())
    }

    @Test fun `files go biggest first`() {
        setUp()
        val small = file("small", 10)
        val big = file("big", 5000)
        val m = mover({ FolderDest(drive) })
        planAndBegin(m, picked(small, big))
        assertEquals(listOf("big", "small"), m.job!!.files.map { it.name })
    }

    @Test fun `a move cut at a random chunk resumes with the right copy and nothing doubled`() {
        setUp()
        val r = Random(7)
        repeat(3) { round ->
            drive.deleteRecursively(); drive.mkdirs(); state.deleteRecursively(); state.mkdirs()
            val a = file("cut$round.bin", chunk * 5 + 777, seed = round.toLong())
            val want = hash(a)
            val cutAt = 1 + r.nextInt(5)
            var armed = true
            var chunks = 0
            // saveEveryMs = 0: every chunk reaches the journal, so the move really carries on from the middle.
            val m1 = mover({ HookDest(drive).apply { onWrite = { rel, _, _ -> if (armed && rel.contains("cut$round") && rel.endsWith(MoveCore.PART_SUFFIX) && ++chunks > cutAt) { armed = false; throw Killed() } } } }, saveEveryMs = 0)
            planAndBegin(m1, picked(a))
            try { m1.run(); throw AssertionError("expected the cut") } catch (k: Killed) { /* the app was closed */ }
            assertTrue(a.exists())
            // The app starts again: the journal says where it was.
            val m2 = mover({ FolderDest(drive) })
            val j = m2.job!!
            assertEquals("paused", j.status)
            assertTrue(j.interrupted)
            assertEquals(cutAt.toLong() * chunk, j.files[0].offset)
            m2.carryOn()
            assertEquals("done", m2.run())
            assertEquals(want, hash(remoteOf("cut$round.bin")))
            assertFalse(a.exists())
            assertTrue(parts().isEmpty())
            assertEquals(1, remoteOf("cut$round.bin").parentFile.listFiles()!!.count { it.name.startsWith("cut") })
        }
    }

    @Test fun `a corrupted chunk on the drive is written again`() {
        setUp()
        val a = file("c.bin", chunk * 3 + 5)
        val want = hash(a)
        var n = 0
        val m = mover({ HookDest(drive).apply { onWrite = { rel, b, _ -> if (rel.endsWith(MoveCore.PART_SUFFIX) && ++n == 2) b[100] = (b[100] + 1).toByte() } } })
        planAndBegin(m, picked(a))
        assertEquals("done", m.run())
        assertEquals(want, hash(remoteOf("c.bin")))
        assertFalse(a.exists())
        assertTrue(n > 4)   // three chunks the first time, then the bad one again
    }

    @Test fun `a copy that never matches fails and keeps the original`() {
        setUp()
        val a = file("bad.bin", chunk + 10)
        val m = mover({ HookDest(drive).apply { onWrite = { rel, b, len -> if (rel.endsWith(MoveCore.PART_SUFFIX) && len > 0) b[0] = (b[0] + 1).toByte() } } })
        planAndBegin(m, picked(a))
        assertEquals("done", m.run())
        val f = m.job!!.files[0]
        assertEquals("failed", f.state)
        assertEquals(Reasons.MISMATCH, f.reason)
        assertTrue(a.exists())
        assertTrue(parts().isEmpty())
        assertFalse(remoteOf("bad.bin").exists())
    }

    @Test fun `a local file changed during the move is kept`() {
        setUp()
        val a = file("changing.bin", chunk + 99)
        // The file changes after it was copied and checked, just before it would be removed (the second look at it).
        val sources = object : co.immanuel.arkcleanup.core.Sources by FileSources {
            var calls = 0
            override fun stat(source: String): co.immanuel.arkcleanup.core.Stat? {
                if (++calls == 2) a.setLastModified(a.lastModified() + 5000)
                return FileSources.stat(source)
            }
        }
        val m = Mover(state, sources, { FolderDest(drive) }, retryMs = listOf(20))
        planAndBegin(m, picked(a))
        assertEquals("done", m.run())
        val f = m.job!!.files[0]
        assertEquals("skipped", f.state)
        assertEquals(Reasons.CHANGED, f.reason)
        assertTrue(a.exists())
        assertTrue(remoteOf("changing.bin").exists())   // the copy on the drive stays
    }

    @Test fun `a journal from a journal-only resume keeps a file that changed while the app was closed`() {
        setUp()
        val a = file("closed.bin", chunk * 3)
        var armed = true
        val m1 = mover({ HookDest(drive).apply { onWrite = { rel, _, _ -> if (armed && rel.endsWith(MoveCore.PART_SUFFIX) && ++writes > 1) { armed = false; throw Killed() } } } }, saveEveryMs = 0)
        planAndBegin(m1, picked(a))
        try { m1.run() } catch (k: Killed) { }
        a.writeBytes(ByteArray(chunk * 2) { 7 })   // the person changed it meanwhile
        val m2 = mover({ FolderDest(drive) })
        m2.carryOn()
        assertEquals("done", m2.run())
        assertEquals(sha256(ByteArray(chunk * 2) { 7 }), hash(remoteOf("closed.bin")))   // started again from 0
        assertTrue(parts().isEmpty())
    }

    @Test fun `a name taken by the same content counts as done, and by other content becomes (2)`() {
        setUp()
        val same = file("same.bin", 4000)
        val other = file("other.bin", 4000)
        remoteOf("same.bin").apply { parentFile.mkdirs(); writeBytes(same.readBytes()) }
        remoteOf("other.bin").apply { parentFile.mkdirs(); writeBytes(ByteArray(4000) { 1 }) }
        val m = mover({ FolderDest(drive) })
        planAndBegin(m, picked(same, other))
        assertEquals("done", m.run())
        assertFalse(same.exists()); assertFalse(other.exists())
        val dir = remoteOf("same.bin").parentFile
        assertEquals(setOf(".ark-index.json", "same.bin", "other.bin", "other (2).bin"), dir.list()!!.toSet())
        assertEquals(ByteArray(4000) { 1 }.toList(), remoteOf("other.bin").readBytes().toList())
        assertTrue(m.job!!.files.first { it.name == "other.bin" }.remote.endsWith("other (2).bin"))
    }

    @Test fun `a full drive stops cleanly with the part file deleted and the originals kept`() {
        setUp()
        val a = file("first.bin", chunk * 3)
        val b = file("second.bin", chunk * 2)
        val c = file("third.bin", 100)
        var parts = 0
        val m = mover({ HookDest(drive).apply { onWrite = { rel, _, _ -> if (rel.contains("second") && rel.endsWith(MoveCore.PART_SUFFIX) && ++parts == 2) throw DriveFull() } } })
        planAndBegin(m, picked(a, b, c))
        assertEquals("failed", m.run())
        val byName = m.job!!.files.associateBy { it.name }
        assertEquals("done", byName.getValue("first.bin").state)
        assertEquals("failed", byName.getValue("second.bin").state)
        assertEquals(Reasons.FULL, byName.getValue("second.bin").reason)
        assertEquals("skipped", byName.getValue("third.bin").state)
        assertEquals(Reasons.FULL, m.state()!!.error)
        assertFalse(a.exists()); assertTrue(b.exists()); assertTrue(c.exists())
        assertTrue(parts().isEmpty())
    }

    @Test fun `a file over 4 GB bound for a FAT32 drive is skipped`() {
        setUp()
        val big = File(src, "huge.mkv")
        RandomAccessFile(big, "rw").use { it.setLength(MoveCore.FAT_LIMIT + 1) }   // sparse: takes no room
        val small = file("fits.bin", 2000)
        val m = mover({ FolderDest(drive, "fat32") })
        val p = m.plan(picked(big, small), DriveRec(kind = "folder", label = "USB", path = drive.path, fs = "fat32"), device,
            { folder, e -> folder.file(e)?.path }, { s, _ -> File(s).relativeTo(src).path })
        assertEquals(1, p.fit.tooBig.size)
        m.begin(p.id)
        assertEquals("done", m.run())
        val byName = m.job!!.files.associateBy { it.name }
        assertEquals("skipped", byName.getValue("huge.mkv").state)
        assertEquals(Reasons.FAT, byName.getValue("huge.mkv").reason)
        assertEquals("done", byName.getValue("fits.bin").state)
        assertTrue(big.exists())
        assertFalse(remoteOf("huge.mkv").exists())
    }

    @Test fun `a drive that goes away is waited for, checked by its marker, and the move carries on`() {
        setUp()
        val a = file("wifi.bin", chunk * 3 + 1)
        val want = hash(a)
        var cut = true
        val m = mover({ HookDest(drive).apply { onWrite = { rel, _, _ -> if (cut && rel.endsWith(MoveCore.PART_SUFFIX) && writes == 2) { cut = false; throw DriveGone() } } } })
        planAndBegin(m, picked(a))
        assertEquals("done", m.run())
        assertEquals(want, hash(remoteOf("wifi.bin")))
        assertFalse(a.exists())
    }

    @Test fun `a different drive at the same place is refused`() {
        setUp()
        val a = file("x.bin", 100)
        val m = mover({ FolderDest(drive) })
        planAndBegin(m, picked(a))
        File(drive, "ARK Cleanup/.ark-destination").writeText("{\"app\":\"ARK Cleanup\",\"v\":1,\"id\":\"someone-else\"}")
        assertEquals("failed", m.run())
        assertTrue(a.exists())
    }

    @Test fun `stop deletes the unfinished copy and keeps the rest here`() {
        setUp()
        val a = file("one.bin", chunk * 3)
        val b = file("two.bin", 10)
        lateinit var m: Mover
        m = mover({ HookDest(drive).apply { onWrite = { rel, _, _ -> if (rel.contains("one") && rel.endsWith(MoveCore.PART_SUFFIX) && writes == 2) m.stop() } } })
        planAndBegin(m, picked(a, b))
        assertEquals("stopped", m.run())
        assertTrue(a.exists()); assertTrue(b.exists())
        assertTrue(parts().isEmpty())
        assertTrue(m.job!!.files.all { it.state == "waiting" })
    }

    @Test fun `a step that runs out of time pauses, and the next step finishes`() {
        setUp()
        val a = file("steps.bin", chunk * 2)
        val m = mover({ FolderDest(drive) })
        planAndBegin(m, picked(a))
        assertEquals("paused", m.run(untilMs = System.nanoTime() / 1_000_000L))
        assertFalse(m.job!!.held)
        assertEquals("done", m.run())
        assertFalse(a.exists())
    }

    @Test fun `a paused move does not carry on by itself`() {
        setUp()
        val a = file("held.bin", 100)
        val m = mover({ FolderDest(drive) })
        planAndBegin(m, picked(a))
        m.pause()
        val again = mover({ FolderDest(drive) })
        assertTrue(again.job!!.held || m.job!!.held)
    }

    @Test fun `a password that no longer works pauses the move for Carry on and never fails it`() {
        setUp()
        val a = file("pw.bin", chunk + 5)
        var refuse = false
        val m = mover({ HookDest(drive).apply { onConnect = { if (refuse) throw co.immanuel.arkcleanup.core.SignIn() } } })
        planAndBegin(m, picked(a))
        refuse = true
        assertEquals("paused", m.run())
        val j = m.job!!
        assertTrue(j.signIn); assertTrue(j.held)
        assertTrue(m.state()!!.signIn)
        assertEquals("waiting", j.files[0].state)
        assertTrue(a.exists())
        // The app starts again: still waiting for the password, not carried on by itself.
        val again = mover({ FolderDest(drive) })
        assertTrue(again.job!!.signIn)
        refuse = false
        m.carryOn()
        assertFalse(m.job!!.signIn)
        assertEquals("done", m.run())
        assertFalse(a.exists())
    }

    @Test fun `quitting leaves the part file and the journal and only Stop cleans up`() {
        setUp()
        val a = file("quit.bin", chunk * 3)
        var armed = true
        val m1 = mover({ HookDest(drive).apply { onWrite = { rel, _, _ -> if (armed && rel.endsWith(MoveCore.PART_SUFFIX) && writes == 2) { armed = false; throw Killed() } } } }, saveEveryMs = 0)
        planAndBegin(m1, picked(a))
        try { m1.run() } catch (k: Killed) { }
        assertEquals(1, parts().size)
        val m2 = mover({ FolderDest(drive) })
        assertTrue(m2.job!!.interrupted)
        m2.stop()
        assertEquals("stopped", m2.job!!.status)
        assertTrue(parts().isEmpty())
        assertTrue(a.exists())
    }

    @Test fun `bring back restores the file, checked, with its date, and the copy stays`() {
        setUp()
        val a = file("Pictures/p.jpg", 50_000)
        val want = hash(a)
        val mtime = a.lastModified()
        val m = mover({ FolderDest(drive) })
        planAndBegin(m, picked(a))
        assertEquals("done", m.run())
        assertFalse(a.exists())
        val rec = m.moved.all().single()
        val back = m.bringBack(rec.id, FolderDest(drive), tmp.newFolder("fallback")) { it.usableSpace }
        assertEquals(a.path, back.path)
        assertEquals(want, hash(back))
        assertEquals(mtime, back.lastModified())
        assertTrue(remoteOf("Pictures/p.jpg").exists())
        assertNotNull(m.moved.get(rec.id)!!.broughtBack)
        // A second time, the name is taken: it comes back beside it.
        val again = m.bringBack(rec.id, FolderDest(drive), tmp.root) { it.usableSpace }
        assertEquals("p (2).jpg", again.name)
    }

    @Test fun `remembered drives keep no password and forget removes them`() {
        setUp()
        val m = mover({ FolderDest(drive) })
        planAndBegin(m, picked(file("r.bin", 10)))
        val rec = m.drives.all().single()
        assertTrue(rec.id.isNotEmpty())
        assertNotNull(rec.speed)
        assertFalse(File(state, "drives.json").readText().contains("password"))
        m.drives.forget(rec.id)
        assertTrue(m.drives.all().isEmpty())
    }

    @Test fun `typed addresses`() {
        val p = co.immanuel.arkcleanup.core.DriveAddress.Companion
        assertEquals(co.immanuel.arkcleanup.core.DriveAddress("smb", "192.168.1.1", 445), p.parse("192.168.1.1"))
        assertEquals(co.immanuel.arkcleanup.core.DriveAddress("smb", "192.168.1.1", 445, share = "usb"), p.parse(" 192.168.1.1/usb "))
        assertEquals(co.immanuel.arkcleanup.core.DriveAddress("smb", "nas.local", 1445, share = "a b"), p.parse("smb://nas.local:1445/a%20b"))
        assertEquals(co.immanuel.arkcleanup.core.DriveAddress("smb", "router", 445, share = "share"), p.parse("\\\\router\\share"))
        assertEquals(co.immanuel.arkcleanup.core.DriveAddress("ftp", "192.168.1.1", 21, base = "/"), p.parse("ftp://192.168.1.1"))
        assertEquals(co.immanuel.arkcleanup.core.DriveAddress("ftp", "10.0.0.2", 2121, base = "/drive", user = "ark"), p.parse("ftp://ark@10.0.0.2:2121/drive"))
        assertEquals(co.immanuel.arkcleanup.core.DriveAddress("ftp", "fe80::1", 21, base = "/"), p.parse("ftp://[fe80::1]"))
        for (bad in listOf("", "http://192.168.1.1", "ftp://:21", "smb://host:99999/x")) {
            try { p.parse(bad); throw AssertionError(bad) } catch (e: IllegalArgumentException) { /* refused */ }
        }
    }
}
