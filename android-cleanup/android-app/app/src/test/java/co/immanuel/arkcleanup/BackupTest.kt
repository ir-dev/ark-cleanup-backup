package co.immanuel.arkcleanup

import co.immanuel.arkcleanup.core.AddedFolder
import co.immanuel.arkcleanup.core.Backup
import co.immanuel.arkcleanup.core.Dest
import co.immanuel.arkcleanup.core.DestWriter
import co.immanuel.arkcleanup.core.DriveCheck
import co.immanuel.arkcleanup.core.DriveFull
import co.immanuel.arkcleanup.core.DriveRec
import co.immanuel.arkcleanup.core.Drives
import co.immanuel.arkcleanup.core.FileFolder
import co.immanuel.arkcleanup.core.FileSources
import co.immanuel.arkcleanup.core.FolderDest
import co.immanuel.arkcleanup.core.MoveCore
import co.immanuel.arkcleanup.core.MovedList
import co.immanuel.arkcleanup.core.OwnFolders
import co.immanuel.arkcleanup.core.Mover
import co.immanuel.arkcleanup.core.Picked
import co.immanuel.arkcleanup.core.Refusal
import co.immanuel.arkcleanup.core.Restore
import co.immanuel.arkcleanup.core.Turn
import co.immanuel.arkcleanup.core.sha256
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Before
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import java.io.File
import java.io.InputStream
import java.util.Random
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import kotlin.concurrent.thread

/**
 * Back up by itself, Make room by itself and Bring everything back against a folder destination: the cases
 * move-spec/SPEC.md "What every port tests › Second round" lists.
 */
class BackupTest {
    @get:Rule val tmp = TemporaryFolder()

    private val device = "Test Phone"
    private val chunk = MoveCore.CHUNK
    private val day = MoveCore.DAY_MS
    private lateinit var phone: File
    private lateinit var drive: File
    private lateinit var state: File
    private lateinit var driveId: String
    private var clock = 0L            // added to the real time
    private var busy = false
    private var conditions = MoveCore.Auto(charging = true, battery = 80, online = true)
    private var space = Long.MAX_VALUE to 0L
    private val removed = ArrayList<String>()

    class Killed : Error("killed")

    /** A folder destination with a hook into every write and read. */
    inner class HookDest(root: File) : Dest {
        val inner = FolderDest(root)
        var onWrite: (rel: String) -> Unit = {}
        var onRead: (rel: String, offset: Long) -> Unit = { _, _ -> }
        override val kind get() = inner.kind
        override val randomWrite get() = inner.randomWrite
        override fun connect() = inner.connect()
        override fun free() = inner.free()
        override fun fs() = inner.fs()
        override fun size(rel: String) = inner.size(rel)
        override fun makedirs(rel: String) = inner.makedirs(rel)
        override fun openWriter(rel: String, offset: Long, truncate: Boolean): DestWriter {
            val w = inner.openWriter(rel, offset, truncate)
            return object : DestWriter by w { override fun write(b: ByteArray, off: Int, len: Int) { onWrite(rel); w.write(b, off, len) } }
        }
        override fun read(rel: String, offset: Long): InputStream { onRead(rel, offset); return inner.read(rel, offset) }
        override fun rename(src: String, dst: String) = inner.rename(src, dst)
        override fun delete(rel: String) = inner.delete(rel)
        override fun setMtime(rel: String, mtimeMs: Long) = inner.setMtime(rel, mtimeMs)
        override fun readText(rel: String) = inner.readText(rel)
        override fun writeText(rel: String, text: String) = inner.writeText(rel, text)
        override fun listDirs(rel: String) = inner.listDirs(rel)
        override fun close() = inner.close()
    }

    @Before fun setUp() {
        phone = tmp.newFolder("phone")
        drive = tmp.newFolder("drive")
        state = tmp.newFolder("state")
        driveId = DriveCheck.check(FolderDest(drive), device, measure = false).id
        Drives(File(state, "drives.json")).remember(DriveRec(id = driveId, kind = "folder", label = "Test drive", path = drive.path))
    }

    private fun file(name: String, size: Int, seed: Long = name.hashCode().toLong(), mtime: Long = 1_600_000_000_000L + size): File {
        val f = File(phone, name)
        f.parentFile!!.mkdirs()
        f.writeBytes(ByteArray(size).also { Random(seed).nextBytes(it) })
        f.setLastModified(mtime)
        return f
    }

    /** A memory card: a storage volume besides the phone's own, where a folder of the person's own may be. */
    private val card: File get() = File(tmp.root, "card")

    /** A file anywhere on the phone, on the card too. */
    private fun put(f: File, size: Int, seed: Long = f.path.hashCode().toLong()): File {
        f.parentFile!!.mkdirs()
        f.writeBytes(ByteArray(size).also { Random(seed).nextBytes(it) })
        f.setLastModified(1_600_000_000_000L + size)
        return f
    }

    private fun dir(f: File): String { f.mkdirs(); return f.path }

    private fun hash(f: File) = sha256(f.readBytes())
    private fun remoteOf(name: String, dev: String = device) = File(drive, MoveCore.remotePath(dev, name).replace('/', File.separatorChar))
    private fun parts() = drive.walk().filter { it.name.endsWith(MoveCore.PART_SUFFIX) }.toList()
    private fun indexFile(dev: String = device) = File(drive, "ARK Cleanup/$dev/.ark-index.json")
    private fun index(dev: String = device) = JSONObject(indexFile(dev).readText())
    private fun entries(dev: String = device): List<JSONObject> = index(dev).getJSONArray("files").let { a -> (0 until a.length()).mapNotNull { a.optJSONObject(it) } }
    private fun entry(remote: String) = entries().single { it.getString("remote") == remote }

    private fun backup(dest: () -> Dest = { FolderDest(drive) }, on: Boolean = true): Backup {
        val b = Backup(state, FileSources, { dest() }, Drives(File(state, "drives.json")), MovedList(File(state, "moved.json")), { device },
            { File(it).relativeTo(phone).path }, conditions = { conditions }, moveBusy = { busy }, space = { space }, onRemoved = { removed.add(it) },
            now = { System.currentTimeMillis() + clock }, defaultFolders = { listOf(File(phone, "DCIM").path, File(phone, "Pictures").path) }, saveEveryMs = 0,
            tops = { listOf(phone.path, card.path, drive.path) })
        if (on) b.store.change { it.on = true; it.driveId = driveId }
        return b
    }

    /** Makes the copies look as if they were checked `days` ago. */
    private fun age(days: Int, vararg remotes: String) {
        val idx = index()
        val a = idx.getJSONArray("files")
        val at = java.time.Instant.ofEpochMilli(System.currentTimeMillis() - days * day).toString().take(19) + "Z"
        for (i in 0 until a.length()) a.getJSONObject(i).let { if (remotes.isEmpty() || it.getString("remote") in remotes) it.put("moved", at) }
        indexFile().writeText(idx.toString())
    }

    // ---------------------------------------------------------------------------------------------- back up by itself

    @Test fun `a backup copies, checks and keeps every file, and a second run copies nothing`() {
        val a = file("DCIM/Camera/a.jpg", 5000)
        val v = file("DCIM/Camera/v.mp4", chunk * 2 + 77)
        val p = file("Pictures/p.png", 10)
        file("DCIM/notes.txt", 100)                      // not a photo or a video
        file("DCIM/.thumbnails/t.jpg", 100)              // hidden folder
        file("DCIM/.hidden.jpg", 100)                    // hidden file
        file("Movies/elsewhere.mp4", 100)                // not one of the folders
        file("DCIM/new.jpg", 100, mtime = System.currentTimeMillis() - 5000)   // may still be being written: next time
        val want = listOf(a, v, p).associate { it.relativeTo(phone).path to hash(it) }
        val b = backup()
        val t = b.turn("periodic")
        assertEquals("", t.wait); assertEquals(3, t.copied); assertFalse(t.more)
        for ((name, h) in want) {
            assertEquals(name, h, hash(remoteOf(name)))
            assertTrue(name, File(phone, name).exists())                        // the original stays
            assertEquals(name, File(phone, name).lastModified(), remoteOf(name).lastModified())
        }
        assertEquals(want.keys, entries().map { it.getString("remote") }.toSet())
        for (e in entries()) { assertTrue(e.getBoolean("kept")); assertEquals(want[e.getString("remote")], e.getString("sha256")); assertEquals(File(phone, e.getString("remote")).path, e.getString("source")) }
        assertTrue(parts().isEmpty())
        assertTrue(File(state, "moved.json").let { !it.exists() || MovedList(it).all().isEmpty() })   // nothing was removed, so nothing is "moved"
        assertTrue(File(state, "moves").listFiles()!!.isEmpty())
        assertFalse(File(drive, "ARK Cleanup/.ark-speedtest").exists())
        val s = b.store.load()
        assertTrue(s.lastOk > 0); assertEquals(0, s.failures); assertEquals(0, s.waiting); assertEquals(3, s.safe); assertEquals("", s.wait)
        assertEquals(3, b.status().safe)

        // Not due yet: the hourly look does nothing at all.
        assertFalse(b.turn("periodic").ran)
        // A second run copies nothing: no file is written but none either is read back. (The app's own small files on
        // the drive are read: the marker, the index, this phone's status file and the Read me.)
        var writes = 0
        var reads = 0
        val own = listOf(".ark-destination", ".ark-index.json", MoveCore.STATUS, MoveCore.README)
        val again = backup({ HookDest(drive).apply { onWrite = { writes++ }; onRead = { rel, _ -> if (own.none { rel.endsWith(it) }) reads++ } } })
        val t2 = again.turn("manual")
        assertEquals(0, t2.copied); assertEquals(0, writes); assertEquals(0, reads)
        assertEquals(3, entries().size)
    }

    @Test fun `only the chosen kinds go, and everything in the folders when asked`() {
        file("DCIM/a.jpg", 100); file("DCIM/doc.pdf", 100)
        val b = backup()
        assertEquals(1, b.turn("manual").copied)
        b.store.change { it.kinds = "all" }
        assertEquals(1, b.turn("manual").copied)
        assertTrue(remoteOf("DCIM/doc.pdf").isFile)
    }

    @Test fun `a changed file goes again and is stored as (2) next to the older version`() {
        val a = file("DCIM/a.jpg", 3000)
        val old = a.readBytes()
        val b = backup()
        assertEquals(1, b.turn("manual").copied)
        a.writeBytes(ByteArray(4000) { 9 }); a.setLastModified(1_650_000_000_000L)
        assertEquals(1, b.turn("manual").copied)
        assertEquals(old.toList(), remoteOf("DCIM/a.jpg").readBytes().toList())
        assertEquals(ByteArray(4000) { 9 }.toList(), remoteOf("DCIM/a (2).jpg").readBytes().toList())
        assertEquals(setOf("DCIM/a.jpg", "DCIM/a (2).jpg"), entries().map { it.getString("remote") }.toSet())
        assertTrue(a.exists())
        // A file whose date alone changed is the same file: its entry is brought up to date, and no "(3)" appears.
        a.setLastModified(1_660_000_000_000L)
        assertEquals(1, b.turn("manual").copied)
        assertEquals(2, entries().size)
        assertEquals(1_660_000_000_000L, entry("DCIM/a (2).jpg").getLong("mtime"))
        assertEquals(0, b.turn("manual").copied)
    }

    @Test fun `a run cut at a random chunk carries on by itself from the last checked chunk`() {
        val r = Random(11)
        repeat(3) { round ->
            val name = "DCIM/cut$round.mp4"
            val a = file(name, chunk * 5 + 321, seed = round.toLong())
            val want = hash(a)
            val cutAt = 1 + r.nextInt(5)
            var n = 0
            val b1 = backup({ HookDest(drive).apply { onWrite = { rel -> if (rel.endsWith(MoveCore.PART_SUFFIX) && ++n > cutAt) throw Killed() } } })
            try { b1.turn("new"); throw AssertionError("expected the cut") } catch (k: Killed) { /* the app was killed, or the phone restarted */ }
            assertEquals(1, parts().size)
            // The app's process starts again (WorkManager's next turn): nothing is tapped.
            var writes = 0
            val b2 = backup({ HookDest(drive).apply { onWrite = { rel -> if (rel.endsWith(MoveCore.PART_SUFFIX)) writes++ } } }, on = false)
            assertEquals(cutAt.toLong() * chunk, b2.mover.job!!.files[0].offset)
            val t = b2.turn("more")
            assertEquals("", t.wait); assertEquals(1, t.copied)
            assertEquals("only the chunks after the cut are sent", 6 - cutAt, writes)
            assertEquals(want, hash(remoteOf(name)))
            assertTrue(a.exists())
            assertTrue(parts().isEmpty())
            assertTrue(entry(name).getBoolean("kept"))
            assertNull(b2.mover.job)
        }
    }

    @Test fun `a turn that runs out of time leaves the rest for the next turn, queued at once`() {
        file("DCIM/one.mp4", chunk * 2); file("DCIM/two.mp4", chunk * 2, mtime = 1_500_000_000_000L)
        val b = backup()
        val t = b.turn("periodic", untilMs = System.nanoTime() / 1_000_000L)
        assertTrue(t.more); assertEquals("", t.wait)
        assertTrue(b.store.load().waiting > 0)
        val t2 = b.turn("more")
        assertFalse(t2.more); assertEquals(2, entries().size); assertEquals(0, b.store.load().waiting)
    }

    @Test fun `a move by hand takes over, and a backup waits while a move runs`() {
        val a = file("DCIM/big.mp4", chunk * 6)
        val other = file("Download/film.mkv", chunk + 5)
        val started = CountDownLatch(1)
        val b = backup({ HookDest(drive).apply { onWrite = { rel -> if (rel.endsWith(MoveCore.PART_SUFFIX)) { started.countDown(); Thread.sleep(40) } } } })
        var t: Turn? = null
        val th = thread { t = b.turn("periodic") }
        assertTrue(started.await(20, TimeUnit.SECONDS))
        b.takeOver()                                   // what MoveRunner does before a move starts
        th.join(20_000)
        assertFalse(b.isRunning)
        assertEquals("busy", t!!.wait); assertFalse(t!!.more)
        assertNotNull("the journal is kept", b.mover.job)
        assertTrue(b.mover.job!!.files[0].offset in chunk.toLong() until a.length())
        assertEquals(1, parts().size)

        // The move by hand, on the same drive and the same lists.
        val m = Mover(state, FileSources, { FolderDest(drive) }, retryMs = listOf(20), sharedDrives = b.drives)
        assertNull("a backup's journal is not a move left interrupted", m.job)
        val p = m.plan(listOf(Picked(other.path, 2, FileFolder(other.parentFile!!), FileFolder.entryOf(other)!!)), DriveRec(kind = "folder", label = "Test drive", path = drive.path), device,
            { folder, e -> folder.file(e)?.path }, { s, _ -> File(s).relativeTo(phone).path })
        m.begin(p.id)
        busy = true
        assertEquals("busy", b.turn("more").wait)      // while the move runs, the backup waits
        assertEquals("busy", b.store.load().wait)
        assertEquals("done", m.run())
        assertFalse(other.exists())
        busy = false

        // The next run carries on where the backup stopped.
        val want = hash(a)
        val t2 = b.turn("more")
        assertEquals("", t2.wait); assertEquals(1, t2.copied)
        assertEquals(want, hash(remoteOf("DCIM/big.mp4")))
        assertTrue(a.exists())
        // The move's entry and the backup's are both in the index; only the backup's says "kept".
        assertFalse(entry("Download/film.mkv").has("kept"))
        assertTrue(entry("DCIM/big.mp4").getBoolean("kept"))
    }

    @Test fun `why a backup waits, and Back up now skips that`() {
        file("DCIM/a.jpg", 100)
        val b = backup()
        conditions = MoveCore.Auto(charging = false, battery = 90, online = true)
        assertEquals("wait_charger", b.turn("periodic").wait)
        assertEquals(0, b.store.load().failures)
        b.store.change { it.onBattery = true }
        conditions = MoveCore.Auto(charging = false, battery = 30, online = true)
        assertEquals("wait_battery", b.turn("periodic").wait)
        conditions = MoveCore.Auto(charging = true, battery = 30, online = true, metered = true)
        assertEquals("a folder drive needs no network", "", b.turn("periodic").wait)
        assertEquals(1, entries().size)
        // Back up now: the conditions are not asked.
        file("DCIM/b.jpg", 100)
        conditions = MoveCore.Auto(charging = false, battery = 50, saver = true)
        assertEquals("wait_saver", b.turn("new").wait)
        assertEquals(1, b.turn("manual").copied)
        // Switched off: nothing runs by itself, and what is on the drive stays.
        file("DCIM/c.jpg", 100)
        b.store.change { it.on = false }
        conditions = MoveCore.Auto(charging = true)
        assertFalse(b.turn("periodic").ran)
        assertEquals(2, entries().size)
    }

    @Test fun `a full drive or a drive that is gone stops the run, and the next try waits`() {
        val a = file("DCIM/a.mp4", chunk * 2)
        var full = true
        val b = backup({ HookDest(drive).apply { onWrite = { rel -> if (full && rel.endsWith(MoveCore.PART_SUFFIX)) throw DriveFull() } } })
        assertEquals("full", b.turn("periodic").wait)
        assertEquals(1, b.store.load().failures)
        assertTrue(parts().isEmpty()); assertTrue(a.exists())
        assertFalse("15 minutes have to pass first", b.turn("new").ran)
        full = false
        clock = 16 * 60_000L
        assertEquals(1, b.turn("new").copied)
        assertEquals(0, b.store.load().failures)
        // Another drive at the same place: not the backup's drive.
        file("DCIM/b.jpg", 10)
        File(drive, "ARK Cleanup/.ark-destination").writeText("{\"app\":\"ARK Cleanup\",\"v\":1,\"id\":\"someone-else\"}")
        assertEquals("wait_drive", b.turn("manual").wait)
        assertFalse(remoteOf("DCIM/b.jpg").exists())
    }

    @Test fun `entries and keys of other apps stay in the index, and unknown settings stay in backup json`() {
        file("DCIM/a.jpg", 100)
        indexFile().apply { parentFile!!.mkdirs() }.writeText("""{"app":"ARK Cleanup","v":1,"device":"Test Phone","future":{"x":1},"files":[
            {"remote":"Old/x.bin","source":"/elsewhere/x.bin","size":3,"mtime":5,"sha256":"00","moved":"2026-01-01T00:00:00Z","extra":"keep me"}, "a string entry"]}""")
        File(state, "backup.json").writeText("""{"v":1,"on":true,"driveId":"$driveId","folders":["${File(phone, "DCIM").path}"],"later":"yes"}""")
        val b = backup(on = false)
        assertEquals(1, b.turn("manual").copied)
        val idx = index()
        assertEquals(1, idx.getJSONObject("future").getInt("x"))
        assertEquals(3, idx.getJSONArray("files").length())
        assertEquals("keep me", entry("Old/x.bin").getString("extra"))
        assertEquals("a string entry", idx.getJSONArray("files").getString(1))
        assertEquals("yes", JSONObject(File(state, "backup.json").readText()).getString("later"))
    }

    @Test fun `a file already on the drive under its name is checked, not sent again`() {
        val a = file("DCIM/a.mp4", chunk + 9)
        val b = backup()
        assertEquals(1, b.turn("manual").copied)
        indexFile().delete()                                  // the index entry was lost
        var writes = 0
        val again = backup({ HookDest(drive).apply { onWrite = { rel -> if (rel.endsWith(MoveCore.PART_SUFFIX) && !rel.endsWith(".ark-index.json.ark-part")) writes++ } } })
        assertEquals(1, again.turn("manual").copied)
        assertEquals(0, writes)
        assertTrue(entry("DCIM/a.mp4").getBoolean("kept"))
        // Another file of the same size under that name is not taken for it.
        indexFile().delete()
        remoteOf("DCIM/a.mp4").writeBytes(ByteArray(chunk + 9) { 3 })
        assertEquals(1, again.turn("manual").copied)
        assertEquals(hash(a), hash(remoteOf("DCIM/a (2).mp4")))
    }

    // ---------------------------------------------------------------------------------------------- make room

    @Test fun `make room by age removes only what has been safe for 30 days, and moves it to the Moved list`() {
        val old = file("DCIM/old.jpg", 5000); val recent = file("DCIM/recent.jpg", 6000); val third = file("DCIM/third.jpg", 7000)
        val want = hash(old)
        val b = backup()
        assertEquals(3, b.turn("manual").copied)
        b.store.change { it.room = "age" }
        assertEquals(0, b.turn("manual").room.count)          // safe for a few seconds only
        age(31, "DCIM/old.jpg"); age(29, "DCIM/recent.jpg"); age(30, "DCIM/third.jpg")
        val t = b.turn("manual")
        assertEquals(2, t.room.count); assertEquals(12000L, t.room.freed)
        assertFalse(old.exists()); assertTrue(recent.exists()); assertFalse(third.exists())
        assertEquals(setOf(old.path, third.path), removed.toSet())
        assertFalse(entry("DCIM/old.jpg").has("kept")); assertTrue(entry("DCIM/recent.jpg").getBoolean("kept"))
        val list = MovedList(File(state, "moved.json")).all()
        assertEquals(setOf("old.jpg", "third.jpg"), list.map { it.name }.toSet())
        // Bring back works on it like on any moved file.
        val m = Mover(state, FileSources, { FolderDest(drive) })
        val rec = m.moved.all().first { it.name == "old.jpg" }
        val back = m.bringBack(rec.id, FolderDest(drive), tmp.newFolder("fallback")) { it.usableSpace }
        assertEquals(old.path, back.path); assertEquals(want, hash(back))
        // What was removed is not copied again, and not removed twice.
        val t2 = b.turn("manual")
        assertEquals(0, t2.room.count)
    }

    @Test fun `make room when tight removes the oldest safe copies until there is room, and nothing when there is room`() {
        val a = file("DCIM/a.mp4", 3000); val bb = file("DCIM/b.mp4", 3000); val c = file("DCIM/c.mp4", 3000); val d = file("DCIM/d.mp4", 3000)
        val b = backup()
        assertEquals(4, b.turn("manual").copied)
        b.store.change { it.room = "tight" }
        age(5, "DCIM/a.mp4"); age(4, "DCIM/b.mp4"); age(3, "DCIM/c.mp4")      // d: safe for less than a day
        val gb = 1024L * 1024 * 1024
        space = 20 * gb to 64 * gb                                            // not tight: 10% of 64 GiB is 6.4
        assertEquals(0, b.turn("manual").room.count)
        // Tight: 6 GiB free of 64. The goal is 15% (9.6 GiB), so 3.6 GiB is wanted; each file "frees" 3000 bytes, so all that qualify go.
        space = 6 * gb to 64 * gb
        val t = b.turn("manual")
        assertEquals(3, t.room.count)
        assertFalse(a.exists()); assertFalse(bb.exists()); assertFalse(c.exists()); assertTrue(d.exists())
        // Switched back to "Keep everything on this phone": nothing more goes, however tight.
        age(9, "DCIM/d.mp4")
        b.store.change { it.room = "never" }
        assertEquals(0, b.turn("manual").room.count)
        assertTrue(d.exists())
    }

    @Test fun `make room moved removes each original in the turn that copied it, and keeps one whose copy went bad`() {
        val a = file("DCIM/a.jpg", 5000)
        val want = hash(a)
        val b = backup()
        b.store.change { it.room = "moved" }
        assertEquals("moved", b.store.load().room)            // kept, not read back as "never"
        // No 30 days and no "almost full": copied, checked again, and removed in one turn.
        val t = b.turn("manual")
        assertEquals(1, t.copied); assertEquals(1, t.room.count); assertEquals(5000L, t.room.freed)
        assertFalse(a.exists())
        assertEquals(want, hash(remoteOf("DCIM/a.jpg")))
        assertFalse(entry("DCIM/a.jpg").has("kept"))
        assertEquals(listOf("a.jpg"), MovedList(File(state, "moved.json")).all().map { it.name })
        // A copy that no longer reads back the same keeps its original; the next turn copies it again, and only that
        // good copy lets the original go.
        val c = file("DCIM/c.jpg", 6000)
        val wantC = hash(c)
        b.store.change { it.room = "never" }
        assertEquals(1, b.turn("manual").copied)
        remoteOf("DCIM/c.jpg").writeBytes(ByteArray(6000) { 7 })   // same size, other content
        b.store.change { it.room = "moved" }
        assertEquals(0, b.turn("manual").room.count)
        assertTrue(c.exists())
        val again = b.turn("manual")
        assertEquals(1, again.copied); assertEquals(1, again.room.count)
        assertFalse(c.exists())
        assertEquals(wantC, hash(remoteOf("DCIM/c (2).jpg")))
    }

    @Test fun `make room removes nothing whose copy is gone or changed, or whose original changed`() {
        val gone = file("DCIM/gone.jpg", 4000); val changed = file("DCIM/changed.jpg", 4100); val touched = file("DCIM/touched.jpg", 4200); val fine = file("DCIM/fine.jpg", 4300)
        val b = backup()
        assertEquals(4, b.turn("manual").copied)
        age(40)
        remoteOf("DCIM/gone.jpg").delete()
        remoteOf("DCIM/changed.jpg").writeBytes(ByteArray(10))
        touched.setLastModified(touched.lastModified() + 60_000)   // changed on the phone: it is checked again in this run, so it is "safe" only since now
        b.store.change { it.room = "age" }
        val t = b.turn("manual")
        assertEquals(1, t.room.count)
        assertTrue(gone.exists()); assertTrue(changed.exists()); assertTrue(touched.exists()); assertFalse(fine.exists())
        // Their entries left the index, so the next run copies them again.
        assertEquals(setOf("DCIM/touched.jpg", "DCIM/fine.jpg"), entries().map { it.getString("remote") }.toSet())
        b.store.change { it.room = "never" }
        assertEquals(2, b.turn("manual").copied)
        assertEquals(hash(gone), hash(remoteOf("DCIM/gone.jpg")))
        assertEquals(hash(changed), hash(remoteOf("DCIM/changed (2).jpg")))
    }

    @Test fun `make room now says what it would free and frees it`() {
        val a = file("DCIM/a.jpg", 1000); val c = file("Pictures/c.png", 2000)
        val b = backup()
        b.turn("manual")
        assertEquals(2 to 3000L, b.roomPreview())
        a.writeBytes(ByteArray(5))                              // changed since: not a candidate any more
        assertEquals(1 to 2000L, b.roomPreview())
        val r = b.makeRoomNow()
        assertEquals(1, r.count); assertEquals(2000L, r.freed)
        assertTrue(a.exists()); assertFalse(c.exists())
        assertEquals(0 to 0L, b.roomPreview())
    }

    @Test fun `a copy with the same size but other content keeps the original`() {
        val a = file("DCIM/a.jpg", 5000); val big = file("DCIM/big.mp4", chunk + 900); val fine = file("DCIM/fine.jpg", 700)
        val b = backup()
        assertEquals(3, b.turn("manual").copied)
        // The drive went bad (or someone swapped the files): same names, same sizes, same dates, other bytes.
        for (f in listOf("DCIM/a.jpg", "DCIM/big.mp4")) remoteOf(f).let { r -> val t = r.lastModified(); val bytes = r.readBytes(); bytes[bytes.size - 1] = (bytes[bytes.size - 1] + 1).toByte(); r.writeBytes(bytes); r.setLastModified(t) }
        var read = 0
        val r = backup({ HookDest(drive).apply { onRead = { rel, _ -> if (rel.endsWith(".jpg") || rel.endsWith(".mp4")) read++ } } }, on = false).makeRoomNow()
        assertEquals("every copy was read back from the drive", 3, read)
        assertEquals(1, r.count)
        assertTrue(a.exists()); assertTrue(big.exists()); assertFalse(fine.exists())
        assertEquals("the entries of the bad copies left the index", listOf("DCIM/fine.jpg"), entries().map { it.getString("remote") })
        assertFalse(entry("DCIM/fine.jpg").has("kept"))
        // The next run copies them again, next to the bad copies.
        assertEquals(2, b.turn("manual").copied)
        assertEquals(hash(a), hash(remoteOf("DCIM/a (2).jpg"))); assertEquals(hash(big), hash(remoteOf("DCIM/big (2).mp4")))
    }

    @Test fun `the drive's index cannot choose what is removed`() {
        val real = file("DCIM/real.jpg", 1000)
        val b = backup()
        assertEquals(1, b.turn("manual").copied)
        // Files the backup would never copy, each with an identical copy on the drive and an index entry that says "kept".
        val elsewhere = file("Download/tax.jpg", 1100)                       // not in a chosen folder
        val hidden = file("DCIM/.secret/key.jpg", 1200)                      // hidden
        val doc = file("DCIM/letter.pdf", 1300)                              // not a photo or a video
        val target = file("Documents/diary.jpg", 1400)
        val link = File(phone, "DCIM/link.jpg").also { java.nio.file.Files.createSymbolicLink(it.toPath(), target.toPath()) }
        val linkedDir = File(phone, "DCIM/docs").also { java.nio.file.Files.createSymbolicLink(it.toPath(), File(phone, "Documents").toPath()) }
        val onDrive = File(drive, "ARK Cleanup/Test Phone/DCIM/real.jpg")     // the drive's own copy, named as an "original"
        val idx = index()
        val files = idx.getJSONArray("files")
        fun plant(source: File, remote: String = "Planted/" + source.name) {
            val to = File(drive, "ARK Cleanup/Test Phone/" + remote.split('/').filter { it != ".." }.joinToString("/"))
            if (to.canonicalPath != source.canonicalPath) { to.parentFile!!.mkdirs(); to.writeBytes(source.readBytes()) }
            files.put(JSONObject().put("remote", remote).put("source", source.path).put("size", source.length()).put("mtime", source.lastModified())
                .put("sha256", hash(source)).put("moved", "2026-01-01T00:00:00Z").put("kept", true))
        }
        plant(elsewhere); plant(hidden); plant(doc); plant(link); plant(File(linkedDir, "diary.jpg"), "Planted/diary2.jpg"); plant(onDrive, "DCIM/real.jpg")
        plant(File(phone, "DCIM/../Download/tax.jpg"), "Planted/tax2.jpg")
        files.put(JSONObject().put("remote", "../real.jpg").put("source", real.path).put("size", real.length()).put("mtime", real.lastModified()).put("sha256", hash(real)).put("kept", true))
        indexFile().writeText(idx.toString())
        b.turn("manual")                                                      // reads the index as it now is
        assertEquals("only the file the backup itself copied counts", 1 to 1000L, b.roomPreview())
        val r = b.makeRoomNow()
        assertEquals(1, r.count)
        assertFalse(real.exists())
        for (f in listOf(elsewhere, hidden, doc, target, link, onDrive)) assertTrue(f.path, f.exists())
        assertEquals(1, MovedList(File(state, "moved.json")).all().size)
        // With "Everything in these folders" the document is the backup's own business; the others still are not.
        b.store.change { it.kinds = "all" }
        assertEquals(1, b.makeRoomNow().count)
        assertFalse(doc.exists())
        for (f in listOf(elsewhere, hidden, target, link, onDrive)) assertTrue(f.path, f.exists())
    }

    @Test fun `make room now works in the background, reports, and stops between files when a move asks for the drive`() {
        for (i in 1..6) file("DCIM/f$i.jpg", 2000 + i)
        backup().turn("manual")
        val reading = CountDownLatch(2)
        val b = backup({ HookDest(drive).apply { onRead = { rel, _ -> if (rel.endsWith(".jpg")) { reading.countDown(); Thread.sleep(60) } } } }, on = false)
        var result: co.immanuel.arkcleanup.core.RoomResult? = null
        val th = thread { result = b.makeRoomNow() }
        assertTrue(reading.await(20, TimeUnit.SECONDS))
        val st = b.status()
        assertTrue(st.rooming); assertEquals(6, st.roomTotal); assertTrue(st.roomDone in 1..5)
        b.takeOver()                                   // a move asks for the drive
        th.join(20_000)
        val first = result!!
        assertTrue("stopped between files (${first.count})", first.count in 1..5)
        assertFalse(b.status().rooming)
        assertEquals(6 - first.count, File(phone, "DCIM").list()!!.size)
        // Doing it again simply continues.
        val rest = b.makeRoomNow()
        assertEquals(6, first.count + rest.count)
        assertEquals(rest.count, b.lastRoom!!.count)
        assertTrue(File(phone, "DCIM").list()!!.isEmpty())
        assertEquals(6, entries().count { !it.has("kept") })
    }

    // ---------------------------------------------------------------------------------------------- bring everything back

    private fun tree(root: File): Map<String, Pair<String, Long>> = root.walk().filter { it.isFile }.associate { it.relativeTo(root).path to (hash(it) to it.lastModified()) }

    @Test fun `bring everything back gives the same bytes and dates, and running it twice changes nothing`() {
        file("DCIM/Camera/a.jpg", 5000); file("DCIM/Camera/v.mp4", chunk * 2 + 3); file("Pictures/p.png", 0)
        val b = backup()
        assertEquals(3, b.turn("manual").copied)
        val before = tree(phone)
        phone.deleteRecursively(); phone.mkdirs()               // the phone was lost; this is the new one, with the same name
        val folder = Restore.list(FolderDest(drive), device).single()
        assertTrue(folder.own); assertEquals("Test Phone", folder.name); assertEquals(3, folder.files); assertEquals(5000L + chunk * 2 + 3, folder.size)
        val seen = ArrayList<String>()
        val r = Restore.run(FolderDest(drive), folder, phone, { it.usableSpace }, onProgress = { d, n -> seen.add("$d/$n") })
        assertEquals(3, r.brought); assertEquals(0, r.already); assertEquals(0, r.failed)
        assertEquals(before, tree(phone))
        assertEquals("3/3", seen.last())
        val again = Restore.run(FolderDest(drive), Restore.list(FolderDest(drive), device).single(), phone, { it.usableSpace })
        assertEquals(0, again.brought); assertEquals(3, again.already)
        assertEquals(before, tree(phone))
        assertTrue(remoteOf("DCIM/Camera/a.jpg").exists())      // the copies on the drive stay
    }

    @Test fun `index entries that point out of the folder, or are not sound, are ignored and not counted`() {
        file("DCIM/a.jpg", 3000)
        backup().turn("manual")
        val outside = File(drive, "ARK Cleanup/secret.bin").apply { writeBytes(ByteArray(40) { 7 }) }
        File(drive, "outside.bin").writeBytes(ByteArray(40) { 7 })
        val h = sha256(outside.readBytes())
        val idx = index()
        val files = idx.getJSONArray("files")
        fun bad(remote: Any?, size: Any? = 40, mtime: Any? = 1_600_000_000_000L) =
            files.put(JSONObject().put("remote", remote ?: JSONObject.NULL).put("source", "/x/y").put("size", size ?: JSONObject.NULL).put("mtime", mtime ?: JSONObject.NULL).put("sha256", h).put("moved", "2026-12-01T10:00:00Z"))
        for (r in listOf("../secret.bin", "../../outside.bin", "/etc/passwd", "DCIM/../../secret.bin", "DCIM//b.jpg", "./b.jpg", "DCIM/.", "DCIM\\b.jpg", "DCIM/b\u0000.jpg", "", "DCIM/")) bad(r)
        bad(42); bad(null); bad(JSONObject()); bad(true)
        bad("DCIM/s1.jpg", size = -1); bad("DCIM/s2.jpg", size = "40"); bad("DCIM/s3.jpg", size = 40.5); bad("DCIM/s4.jpg", size = null)
        bad("DCIM/m1.jpg", mtime = "yesterday"); bad("DCIM/m2.jpg", mtime = 1.5); bad("DCIM/m3.jpg", mtime = null)
        files.put("not an entry at all"); files.put(7)
        indexFile().writeText(idx.toString())
        val folder = Restore.list(FolderDest(drive), device).single()
        assertEquals("only the sound entry is offered", 1, folder.files); assertEquals(3000L, folder.size)
        val fresh = tmp.newFolder("fresh")
        val r = Restore.run(FolderDest(drive), folder, fresh, { Long.MAX_VALUE })
        assertEquals(1, r.brought); assertEquals(0, r.failed)
        assertEquals(listOf("DCIM/a.jpg"), fresh.walk().filter { it.isFile }.map { it.relativeTo(fresh).path }.toList())
        // A folder whose every entry is unsound is not offered at all.
        File(drive, "ARK Cleanup/Other Phone").mkdirs()
        File(drive, "ARK Cleanup/Other Phone/.ark-index.json").writeText(JSONObject().put("app", "ARK Cleanup").put("v", 1).put("device", "Other Phone")
            .put("files", org.json.JSONArray().put(JSONObject().put("remote", "../Test Phone/DCIM/a.jpg").put("size", 3000).put("mtime", 1))).toString())
        assertEquals(1, Restore.list(FolderDest(drive), device).size)
    }

    @Test fun `a copy longer than the index says is refused as soon as the extra bytes arrive`() {
        val a = file("DCIM/a.mp4", chunk + 100)
        file("DCIM/b.jpg", 2000)
        backup().turn("manual")
        // The drive now holds something much longer under that name, and the index still says the old size.
        remoteOf("DCIM/a.mp4").writeBytes(ByteArray(chunk * 6) { 3 })
        phone.deleteRecursively(); phone.mkdirs()
        var readFar = 0L
        val d = HookDest(drive).apply { onRead = { _, _ -> } }
        val counting = object : Dest by d {
            override fun read(rel: String, offset: Long): InputStream {
                val ins = d.read(rel, offset)
                return object : InputStream() {
                    override fun read(): Int = ins.read().also { if (it >= 0 && rel.endsWith("a.mp4")) readFar++ }
                    override fun read(b: ByteArray, off: Int, len: Int): Int = ins.read(b, off, len).also { if (it > 0 && rel.endsWith("a.mp4")) readFar += it }
                    override fun close() = ins.close()
                }
            }
        }
        val folder = Restore.list(counting, device).single()
        val r = Restore.run(counting, folder, phone, { Long.MAX_VALUE })
        assertEquals(1, r.brought); assertEquals(1, r.failed)
        assertFalse(a.exists())
        assertTrue("its part file is deleted", phone.walk().none { it.name.endsWith(MoveCore.PART_SUFFIX) })
        assertTrue("it stopped reading soon after the size the index gave ($readFar)", readFar <= chunk * 3L)
        assertTrue(File(phone, "DCIM/b.jpg").isFile)
    }

    @Test fun `bring back never writes over a file, and brings the newest version of each`() {
        val a = file("DCIM/a.jpg", 3000)
        val b = backup()
        b.turn("manual")
        a.writeBytes(ByteArray(3500) { 4 }); a.setLastModified(1_700_000_000_000L)
        b.turn("manual")                                        // the drive now has a.jpg and a (2).jpg
        a.writeBytes(ByteArray(10) { 1 }); a.setLastModified(1_710_000_000_000L)   // something else is in the way
        val folder = Restore.list(FolderDest(drive), device).single()
        assertEquals(1, folder.files)
        val r = Restore.run(FolderDest(drive), folder, phone, { it.usableSpace })
        assertEquals(1, r.brought)
        assertEquals(10L, a.length())
        assertEquals(ByteArray(3500) { 4 }.toList(), File(phone, "DCIM/a (2).jpg").readBytes().toList())
        val again = Restore.run(FolderDest(drive), folder, phone, { it.usableSpace })
        assertEquals(0, again.brought); assertEquals(1, again.already)
        assertEquals(setOf("a.jpg", "a (2).jpg"), File(phone, "DCIM").list()!!.toSet())
    }

    @Test fun `another device's folder is brought back below this phone's storage, and the index cannot choose any place it likes`() {
        // What a Mac wrote, plus entries someone tampered with.
        val dev = "Old Mac"
        val files = mapOf("Movies/holiday.mov" to ByteArray(9000) { 5 }, "Other/Volumes/X/clip.mp4" to ByteArray(100) { 6 }, "../../escape.txt" to ByteArray(20) { 7 },
            ".ssh/authorized_keys" to ByteArray(30) { 8 }, "Android/data/x.bin" to ByteArray(40) { 9 })
        val root = File(drive, "ARK Cleanup/$dev").apply { mkdirs() }
        val arr = org.json.JSONArray()
        for ((remote, bytes) in files) {
            val onDrive = remote.split('/').filter { it != ".." }.joinToString("/")
            File(root, onDrive).apply { parentFile!!.mkdirs(); writeBytes(bytes); setLastModified(1_640_000_000_000L) }
            arr.put(JSONObject().put("remote", remote).put("source", if (remote.startsWith("Movies")) "/Users/me/$remote" else phone.path + "/../" + remote).put("size", bytes.size)
                .put("mtime", 1_640_000_000_000L).put("sha256", sha256(bytes)).put("moved", "2026-12-01T00:00:00Z"))
        }
        File(root, ".ark-index.json").writeText(JSONObject().put("app", "ARK Cleanup").put("v", 1).put("device", dev).put("files", arr).toString())
        file("DCIM/a.jpg", 10); backup().turn("manual")          // this phone's own folder is offered first
        val list = Restore.list(FolderDest(drive), device)
        assertEquals(listOf("Test Phone", "Old Mac"), list.map { it.name })
        val mac = list[1]
        assertFalse(mac.own); assertEquals("the entry that climbs out of the folder is not counted", 4, mac.files)
        val fresh = tmp.newFolder("new-phone")
        val r = Restore.run(FolderDest(drive), mac, fresh, { it.usableSpace })
        assertEquals(4, r.brought)
        assertEquals(setOf("Movies/holiday.mov", "ARK Cleanup restored/Other/Volumes/X/clip.mp4", "ARK Cleanup restored/.ssh/authorized_keys",
            "ARK Cleanup restored/Android/data/x.bin"), tree(fresh).keys)
        assertEquals(sha256(files.getValue("Movies/holiday.mov")) to 1_640_000_000_000L, tree(fresh).getValue("Movies/holiday.mov"))
        assertTrue(tmp.root.walk().none { it.name == "escape.txt" && !it.path.startsWith(drive.path) })
        // The same name on this phone's own folder: a source outside the storage, or in a hidden place, is not followed either.
        val own = Restore.list(FolderDest(drive), dev).first { it.name == dev }
        assertTrue(own.own)
        assertEquals(File(fresh, "Movies/holiday.mov"), Restore.target(own, own.entries.first { it.getString("remote") == "Movies/holiday.mov" }, fresh))
        assertEquals(File(fresh, "ARK Cleanup restored/.ssh/authorized_keys"), Restore.target(own, own.entries.first { it.getString("remote").startsWith(".ssh") }, fresh))
        // A source below the storage is used as it is; one in a system or hidden place is not.
        assertEquals(File(fresh, "DCIM/y.jpg"), Restore.target(own, JSONObject().put("remote", "Elsewhere/y.jpg").put("source", fresh.path + "/DCIM/y.jpg"), fresh))
        assertEquals(File(fresh, "Pictures/x.jpg"), Restore.target(own, JSONObject().put("remote", "Pictures/x.jpg").put("source", fresh.path + "/Android/data/app/x.jpg"), fresh))
        assertEquals(File(fresh, "Pictures/x.jpg"), Restore.target(own, JSONObject().put("remote", "Pictures/x.jpg").put("source", fresh.path + "/Pictures/.hidden/x.jpg"), fresh))
        assertEquals(File(fresh, "Pictures/x.jpg"), Restore.target(own, JSONObject().put("remote", "Pictures/x.jpg").put("source", fresh.path + "/../x.jpg"), fresh))
    }

    @Test fun `bring back checks the room first, refuses a copy that does not match, and carries on from a part file`() {
        val a = file("DCIM/a.mp4", chunk * 2 + 500); val bad = file("DCIM/bad.jpg", 800)
        val want = hash(a)
        backup().turn("manual")
        phone.deleteRecursively(); phone.mkdirs()
        val folder = Restore.list(FolderDest(drive), device).single()
        val none = Restore.run(FolderDest(drive), folder, phone, { 1000L })
        assertEquals(0, none.brought); assertEquals(1000L, none.free); assertTrue(none.needed > chunk * 2)
        assertTrue(phone.walk().none { it.isFile })
        // An earlier try left the first chunk and a bit: it is hashed and continued from the chunk's end.
        File(phone, "DCIM").mkdirs()
        File(phone, "DCIM/.a.mp4.ark-part").writeBytes(remoteOf("DCIM/a.mp4").readBytes().copyOf(chunk + 100))
        remoteOf("DCIM/bad.jpg").writeBytes(ByteArray(800) { 1 })              // the drive's copy went bad
        val offsets = ArrayList<Long>()
        val r = Restore.run(HookDest(drive).apply { onRead = { rel, off -> if (rel.endsWith("a.mp4")) offsets.add(off) } }, folder, phone, { it.usableSpace })
        assertEquals(1, r.brought); assertEquals(1, r.failed)
        assertEquals(listOf(chunk.toLong()), offsets)
        assertEquals(want, hash(a))
        assertFalse(bad.exists())
        assertTrue(phone.walk().none { it.name.endsWith(MoveCore.PART_SUFFIX) })
    }

    // ---------------------------------------------------------------------------------------------- folders of your own

    @Test fun `an added folder goes to the folder named for it, and the innermost ticked one decides`() {
        val scans = File(card, "Scans")
        val a = put(File(scans, "2026/a.jpg"), 3000)
        val bf = file("Pictures/Holidays/b.jpg", 2000)
        val c = file("Pictures/c.jpg", 1000)
        val holidays = bf.parentFile!!.path
        val b = backup()
        assertEquals("Scans", b.defaultTarget(scans.path))                     // on the card: its own name
        assertEquals("Pictures/Holidays", b.defaultTarget(holidays))           // on the phone: where a move would put it
        assertNull(b.addFolder(scans.path, " Work / Client X/ "))
        assertNull(b.addFolder(holidays, "Trips"))
        val s = b.store.load()
        assertEquals(listOf("Work/Client X", "Trips"), s.added.map { it.target })
        assertTrue(scans.path in s.folders && holidays in s.folders)           // ticked at once

        val t = b.turn("manual")
        assertEquals("", t.wait); assertEquals(3, t.copied)
        assertEquals(hash(a), hash(remoteOf("Work/Client X/2026/a.jpg")))
        assertEquals(hash(bf), hash(remoteOf("Trips/b.jpg")))                  // the innermost ticked folder decides
        assertEquals(hash(c), hash(remoteOf("Pictures/c.jpg")))                // everything else keeps its usual place
        assertEquals(a.path, entry("Work/Client X/2026/a.jpg").getString("source"))

        // Unticked, Holidays goes with Pictures again. What is on the drive stays, and is not copied a second time.
        b.store.change { it.folders = it.folders - holidays }
        file("Pictures/Holidays/d.jpg", 500)
        assertEquals(1, b.turn("manual").copied)
        assertTrue(remoteOf("Pictures/Holidays/d.jpg").isFile)
        assertTrue(remoteOf("Trips/b.jpg").isFile)
        assertEquals(2, b.store.load().added.size)                             // still in the list, unticked
    }

    @Test fun `folders that cannot be added and names that cannot be used are refused in plain words`() {
        val b = backup()
        assertEquals("gone", b.checkFolder(File(phone, "nowhere").path))
        assertEquals("gone", b.checkFolder("relative/folder"))
        assertEquals("too_big", b.checkFolder(dir(phone)))                     // the whole of the phone's storage
        assertEquals("too_big", b.checkFolder(dir(card)))                      // the whole card
        assertEquals("too_big", b.checkFolder(tmp.root.path))                  // a folder above them
        assertEquals("too_big", b.checkFolder("/"))
        assertEquals("system", b.checkFolder(dir(File(phone, "Android"))))
        assertEquals("system", b.checkFolder(dir(File(phone, "Android/data/com.example"))))
        assertEquals("system", b.checkFolder(dir(File(phone, "Android/obb"))))
        assertEquals("", b.checkFolder(dir(File(phone, "Android/media/com.whatsapp/WhatsApp/Media"))))   // the photos people send
        assertEquals("system", b.checkFolder(dir(File(tmp.root, "elsewhere"))))                       // outside every storage volume
        assertEquals("hidden", b.checkFolder(dir(File(phone, ".secret"))))
        assertEquals("hidden", b.checkFolder(dir(File(phone, "Documents/.git/objects"))))
        val link = File(phone, "Shortcut")
        java.nio.file.Files.createSymbolicLink(link.toPath(), File(dir(File(card, "Real"))).toPath())
        assertEquals("hidden", b.checkFolder(link.path))
        assertEquals("listed", b.checkFolder(dir(File(phone, "Pictures"))))   // ticked
        assertEquals("listed", b.checkFolder(dir(File(phone, "Music"))))      // a usual folder, not ticked
        assertEquals("on_drive", b.checkFolder(dir(File(drive, "Photos"))))   // a USB drive the backup goes to
        assertEquals("", b.checkFolder(dir(File(phone, "Projects/client-x"))))

        val scans = dir(File(card, "Scans"))
        assertEquals("system", b.addFolder(dir(File(phone, "Android/data/x")), "Apps")?.code)
        var r = b.addFolder(scans, "  / ")
        assertEquals("no_target", r?.code)
        assertEquals("Type the name of a folder on Test drive.", r?.text("Test drive"))
        r = b.addFolder(scans, "Work/a:b")
        assertEquals("bad_target", r?.code)
        assertEquals("Use names without \\ : * ? \" < > | that do not start or end with a dot.", r?.text("Test drive"))
        assertEquals("own_target", b.addFolder(scans, "x/ark cleanup")?.code)
        assertEquals("bad_target", b.addFolder(scans, "con")?.code)           // a name Windows keeps for itself
        r = b.addFolder(scans, "pictures")                                     // the usual folders keep their own
        assertEquals("taken_target", r?.code)
        assertEquals("Pictures already goes to Pictures. Choose another name.", r?.text("Test drive"))
        assertEquals("taken_target", b.addFolder(scans, "MUSIC")?.code)       // ticked or not
        assertTrue(b.store.load().added.isEmpty())                             // nothing was saved

        assertNull(b.addFolder(scans, "Work"))
        r = b.addFolder(File(phone, "Projects/client-x").path, "WORK")
        assertEquals("taken_target" to "Work", r?.code to r?.target)
        assertEquals("listed", b.addFolder("$scans/", "Other")?.code)
        assertEquals("That folder is already in the list.", Refusal("listed").text(null))
        assertEquals("ARK Cleanup does not back up the folders of Android or of your apps.", OwnFolders.text("system", "Test drive"))
        assertEquals("That folder is on the drive, where the backup goes.", OwnFolders.text("on_drive", null))
    }

    @Test fun `another name keeps what is on the drive, and removing a folder keeps its copies and its originals`() {
        val scans = File(card, "Scans")
        val a = put(File(scans, "a.jpg"), 3000)
        val b = backup()
        assertNull(b.addFolder(scans.path, "Work"))
        assertEquals(1, b.turn("manual").copied)
        assertTrue(remoteOf("Work/a.jpg").isFile)

        assertNull(b.retarget(scans.path, "Archive/2026"))
        assertEquals("not_added", b.retarget(File(card, "Other").path, "x")?.code)
        val b2 = put(File(scans, "b.jpg"), 2000)
        assertEquals(1, b.turn("manual").copied)                               // a.jpg is safe already: not copied again
        assertTrue(remoteOf("Work/a.jpg").isFile)                              // and stays where it is
        assertEquals(hash(b2), hash(remoteOf("Archive/2026/b.jpg")))
        assertTrue(b.wouldBackUp(a.path, b.store.load(), null))

        // Removed: its copies stay on the drive and in the index, and Make room never touches its originals again.
        b.removeFolder("${scans.path}/")
        b.store.change { it.room = "moved" }
        val s = b.store.load()
        assertTrue(s.added.isEmpty())
        assertFalse(s.folders.any { it.startsWith(scans.path) })
        assertFalse(b.wouldBackUp(a.path, s, null))
        put(File(scans, "c.jpg"), 1000)
        assertEquals(0, b.turn("manual").copied)
        assertTrue(a.isFile && b2.isFile)                                      // Make room ("moved") left them alone
        assertEquals(2, entries().size)
        assertFalse(drive.walk().any { it.name == "c.jpg" })
    }

    @Test fun `bring everything back puts an added folder from the card below the phone's storage`() {
        val scans = File(card, "Scans")
        val a = put(File(scans, "x/a.jpg"), 3000)
        val bf = file("Pictures/Holidays/b.jpg", 2000)
        val b = backup()
        assertNull(b.addFolder(scans.path, "Work/Client X"))
        assertNull(b.addFolder(bf.parentFile!!.path, "Trips"))
        assertEquals(2, b.turn("manual").copied)
        val ha = hash(a)
        val hb = hash(bf)
        a.delete(); bf.delete()

        val folder = Restore.list(FolderDest(drive), device).single()
        val r = Restore.run(FolderDest(drive), folder, phone, { Long.MAX_VALUE })
        assertEquals(2, r.brought)
        assertEquals(hb, hash(bf))                                             // on the phone: where it was
        assertEquals(ha, hash(File(phone, "Work/Client X/x/a.jpg")))          // from the card: below the phone's storage
        assertFalse(a.exists())
    }

    @Test fun `added folders that are not sound are dropped, never the whole of backup json`() {
        val good = File(card, "Scans").path
        File(state, "backup.json").writeText("""{"v":1,"on":true,"driveId":"d1","folders":["$good"],"added":[{"path":"relative","target":"x"},
            {"path":"$good","target":"a:b"},{"path":"$good"},{"path":"$good","target":"Work"},{"path":"$good/","target":"Again"},{"target":"NoPath"},5]}""")
        val s = backup(on = false).store.load()
        assertTrue(s.on)
        assertEquals(listOf(AddedFolder(good, "Work")), s.added)
        assertEquals("Work/a.jpg", OwnFolders.relativeIn("$good/a.jpg", s))
        s.folders = emptyList()
        assertNull(OwnFolders.relativeIn("$good/a.jpg", s))                   // unticked: the usual place
    }
}
