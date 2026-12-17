package co.immanuel.arkcleanup

import co.immanuel.arkcleanup.core.Backup
import co.immanuel.arkcleanup.core.Dest
import co.immanuel.arkcleanup.core.DriveCheck
import co.immanuel.arkcleanup.core.DriveGone
import co.immanuel.arkcleanup.core.DriveRec
import co.immanuel.arkcleanup.core.Drives
import co.immanuel.arkcleanup.core.FileSources
import co.immanuel.arkcleanup.core.FolderDest
import co.immanuel.arkcleanup.core.HoldsBackup
import co.immanuel.arkcleanup.core.MoveCore
import co.immanuel.arkcleanup.core.MoveError
import co.immanuel.arkcleanup.core.MovedList
import co.immanuel.arkcleanup.core.Mover
import co.immanuel.arkcleanup.core.NotThisDrive
import co.immanuel.arkcleanup.core.Refused
import co.immanuel.arkcleanup.core.Restore
import co.immanuel.arkcleanup.core.ensureReadme
import co.immanuel.arkcleanup.core.human
import co.immanuel.arkcleanup.core.isoOf
import co.immanuel.arkcleanup.core.saidWhen
import co.immanuel.arkcleanup.core.sha256
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Assert.fail
import org.junit.Assume.assumeFalse
import org.junit.Before
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import java.io.File
import java.io.FilterInputStream
import java.io.InputStream
import java.io.RandomAccessFile
import java.nio.file.Files
import java.nio.file.attribute.PosixFilePermissions
import java.time.LocalDateTime
import java.time.ZoneId
import java.time.ZoneOffset
import java.util.Locale
import java.util.Random
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import kotlin.concurrent.thread

/**
 * A backup a family can live with, against a folder destination: the cases move-spec/SPEC.md "What every port tests ›
 * Third round" lists that are not about the screen. They mirror mac-cleanup/tests/test_backup.py (classes Family and
 * SaidWhen), with the phone's own additions: the reminder, and a check that must fit into short turns.
 */
class BackupFamilyTest {
    @get:Rule val tmp = TemporaryFolder()

    private val device = "Test phone"
    private val day = MoveCore.DAY_MS
    private val hour = MoveCore.AUTO_EVERY * 1000
    private val size = 5000
    private lateinit var phone: File
    private lateinit var drive: File
    private lateinit var state: File
    private lateinit var driveId: String
    private var clock = 0L            // added to the real time
    private var busy = false
    private var conditions = MoveCore.Auto(charging = true, battery = 80, online = true)
    private val onBattery = MoveCore.Auto(charging = false, battery = 80, online = true)

    @Before fun setUp() {
        phone = tmp.newFolder("phone")
        drive = tmp.newFolder("drive")
        state = tmp.newFolder("state")
        driveId = choose(drive)
    }

    /** What choosing a drive on the screen does: check it, remember it. */
    private fun choose(root: File): String {
        val id = DriveCheck.check(FolderDest(root), device, measure = false).id
        Drives(File(state, "drives.json")).remember(DriveRec(id = id, kind = "folder", label = "Test drive", path = root.path))
        return id
    }

    private fun nowMs() = System.currentTimeMillis() + clock
    private fun nowS() = nowMs() / 1000

    /** A photo made an hour ago, as the test's clock has it. */
    private fun file(name: String, bytes: Int = size, seed: Long = name.hashCode().toLong(), mtime: Long = nowMs() - hour): File {
        val f = File(phone, name)
        f.parentFile!!.mkdirs()
        f.writeBytes(ByteArray(bytes).also { Random(seed).nextBytes(it) })
        f.setLastModified(mtime)
        return f
    }

    private fun backup(on: Boolean = true, fairGoMs: Long = 60_000, dest: (DriveRec) -> Dest = { FolderDest(File(it.path)) }): Backup {
        val b = Backup(state, FileSources, dest, Drives(File(state, "drives.json")), MovedList(File(state, "moved.json")), { device },
            { File(it).relativeTo(phone).path }, conditions = { conditions }, moveBusy = { busy }, now = ::nowMs,
            defaultFolders = { listOf("DCIM", "Pictures", "Movies").map { File(phone, it).path } }, saveEveryMs = 0, tops = { listOf(phone.path, drive.path) },
            zone = { ZoneId.of("UTC") }, hour24 = { true }, fairGoMs = fairGoMs)
        if (on) b.store.change { it.on = true; it.driveId = driveId }
        return b
    }

    /** A backup that has copied these photos, by itself. */
    private fun backedUp(vararg names: String, b: Backup = backup()): Pair<Backup, List<File>> {
        val files = names.map { file("Pictures/$it") }
        assertEquals(names.size, b.turn("periodic").copied)
        return b to files
    }

    private fun root(d: File = drive) = File(d, MoveCore.ROOT)
    private fun remote(name: String, d: File = drive) = File(d, MoveCore.remotePath(device, name))
    private fun statusFile(dev: String = device) = File(root(), MoveCore.deviceFolder(dev) + "/" + MoveCore.STATUS)
    private fun indexFile() = File(root(), "$device/" + MoveCore.INDEX)
    private fun index() = JSONObject(indexFile().readText())
    private fun entries(): List<JSONObject> = index().getJSONArray("files").let { a -> (0 until a.length()).mapNotNull { a.optJSONObject(it) } }
    private fun entry(remote: String) = entries().single { it.getString("remote") == remote }
    private fun hash(f: File) = sha256(f.readBytes())
    private fun parts() = drive.walk().filter { it.name.endsWith(MoveCore.PART_SUFFIX) }.toList()
    private fun dates(d: File = drive) = d.walk().filter { it.isFile }.associate { it.path to (it.lastModified() to it.length()) }

    /** One byte goes bad on the drive: the same length, other content. */
    private fun spoil(name: String): ByteArray {
        val copy = remote(name)
        val data = copy.readBytes()
        data[data.size / 2] = (data[data.size / 2].toInt() xor 0xff).toByte()
        val at = copy.lastModified()
        copy.writeBytes(data)
        copy.setLastModified(at)
        return data
    }

    /** A folder destination whose reads the test can slow down, spoil or cut. */
    private class Hook(private val inner: FolderDest, private val onRead: (rel: String) -> InputStream?) : Dest by inner {
        override fun read(rel: String, offset: Long): InputStream = onRead(rel) ?: inner.read(rel, offset)
    }

    /** A folder destination the test can hook before it connects, and before it answers what size a file is. */
    private class Hooked(private val inner: FolderDest, private val onConnect: () -> Unit = {}, private val onSize: (rel: String) -> Unit = {}) : Dest by inner {
        override fun connect() { onConnect(); inner.connect() }
        override fun size(rel: String): Long { onSize(rel); return inner.size(rel) }
    }

    /** The index on the drive with this change, written back as JSON text (a lone surrogate as JSON's own \u escape). */
    private fun changeIndex(change: (List<JSONObject>, org.json.JSONArray) -> Unit) {
        val idx = index()
        val files = idx.getJSONArray("files")
        change((0 until files.length()).mapNotNull { files.optJSONObject(it) }, files)
        indexFile().writeText(idx.toString().replace("\ud800", "\\ud800"))
    }

    // ------------------------------------------------------------------------- the security review of 2026-12-17 (SPEC.md)

    @Test fun `signing in again must find the backup's own drive, and writes nothing on another`() {
        val m = Mover(state, FileSources, { FolderDest(File(it.path)) })
        val rec = m.drives.get(driveId)!!
        assertEquals(driveId, m.checkDrive(rec, device, expect = driveId).first.id)

        val marker = File(drive, MoveCore.ROOT + "/" + MoveCore.MARKER)
        val other = JSONObject().put("app", "ARK Cleanup").put("v", 1).put("id", "someone-elses-drive").toString()
        marker.writeText(other)                                   // another drive answers at the same address
        fun onDrive() = drive.walkTopDown().map { it.relativeTo(drive).path to it.lastModified() }.toList()
        val before = onDrive()
        try { m.checkDrive(rec, device, expect = driveId); fail("another drive is not the backup's") } catch (e: NotThisDrive) {
            assertEquals("This is not Test drive. Another drive answers at its address. ARK Cleanup backs up only to the drive it was " +
                "set up with. If you replaced Test drive, choose the new one with Change.", e.reason)
        }
        assertEquals(other, marker.readText())
        assertEquals(before, onDrive())                           // nothing written, the Read me included
        assertEquals(listOf(driveId), m.drives.all().map { it.id })   // and the other drive is not remembered

        File(drive, MoveCore.ROOT).deleteRecursively()            // a new disk in its place: no marker at all
        try { m.checkDrive(rec, device, expect = driveId); fail("a drive with no marker is not the backup's") } catch (e: NotThisDrive) { }
        assertEquals(emptyList<String>(), drive.list()!!.toList())   // no marker, folder or Read me made on it
        assertEquals(listOf(driveId), m.drives.all().map { it.id })

        val fresh = m.checkDrive(rec, device).first                // Change: the usual check makes it a drive of its own
        assertFalse(fresh.id == driveId)
        assertTrue(marker.isFile)
    }

    // ---------------------------------------------------------------------------------------------- the drive explains itself

    @Test fun `the drive explains itself`() {
        val readme = File(root(), MoveCore.README)
        val want = MoveCore.readmeText().toByteArray(Charsets.US_ASCII)
        assertEquals("written when the drive is first checked", want.toList(), readme.readBytes().toList())
        val (b, _) = backedUp("a.jpg")
        val before = readme.lastModified()
        readme.setLastModified(before - 5000)
        clock += hour
        b.turn("periodic")
        assertEquals("it is not written again while it says the same", before - 5000, readme.lastModified())

        val noted = want + "Granny: the blue drive is the backup, the red one is the spare.\r\n".toByteArray(Charsets.US_ASCII)
        readme.writeBytes(noted)
        clock += hour
        b.turn("periodic")
        assertEquals("notes the family added to it are kept", noted.toList(), readme.readBytes().toList())

        val older = (MoveCore.README_FIRST + "\r\nAn older text of the app's own.\r\n").toByteArray(Charsets.US_ASCII)
        readme.writeBytes(older)
        clock += hour
        b.turn("periodic")
        assertEquals("a text no version of the app wrote is left alone", older.toList(), readme.readBytes().toList())
        assertTrue(ensureReadme(FolderDest(drive), listOf(sha256(older))))
        assertEquals("exactly a text an earlier version wrote (MoveCore.README_OLD): renewed", want.toList(), readme.readBytes().toList())

        // The same words with other line ends are another text: left as they are.
        val plain = MoveCore.readmeText().replace("\r\n", "\n")
        readme.writeText(plain)
        clock += hour
        b.turn("periodic")
        assertEquals(plain, readme.readText())

        readme.writeText("Granny's notes about this disk.\n")
        clock += hour
        b.turn("periodic")
        assertEquals("someone's own file is left alone", "Granny's notes about this disk.\n", readme.readText())

        val long = MoveCore.README_FIRST + "\r\n" + "x".repeat(64 * 1024)
        readme.writeText(long)
        clock += hour
        b.turn("periodic")
        assertEquals("and so is one too long to be the app's own", long.length.toLong(), readme.length())

        readme.delete()
        clock += hour
        b.turn("periodic")
        assertEquals("a drive without one gets it back at the next run", want.toList(), readme.readBytes().toList())
        assertTrue(parts().isEmpty())
    }

    @Test fun `a link where the Read me goes is never written through`() {
        val readme = File(root(), MoveCore.README)
        // Whatever the link points at: someone's own text, or a text that begins like the app's own and so would be renewed.
        for (text in listOf("mine", MoveCore.README_FIRST + "\r\nan older text\r\n")) {
            val victim = File(phone, "victim.txt").apply { writeText(text) }
            readme.delete()
            Files.createSymbolicLink(readme.toPath(), victim.toPath())
            assertFalse(co.immanuel.arkcleanup.core.ensureReadme(FolderDest(drive)))
            DriveCheck.check(FolderDest(drive), device, measure = false)
            val b = backup()
            file("Pictures/${text.length}.jpg")
            val t = b.turn("manual")
            assertEquals("and the run does not mind", "" to 1, t.wait to t.copied)
            assertEquals(text, victim.readText())
            assertTrue("the link is still the link", Files.isSymbolicLink(readme.toPath()))
        }
        // A link planted where the part file would be written is not written through either.
        val victim = File(phone, "victim2.txt").apply { writeText("mine too") }
        readme.delete()
        Files.createSymbolicLink(File(root(), MoveCore.README + MoveCore.PART_SUFFIX).toPath(), victim.toPath())
        assertFalse(co.immanuel.arkcleanup.core.ensureReadme(FolderDest(drive)))
        assertEquals("mine too", victim.readText())
        assertFalse(readme.exists())
    }

    // ---------------------------------------------------------------------------------------------- this phone's status, and everyone on the drive

    @Test fun `a run leaves this phone's status file and reads the others`() {
        val (b, _) = backedUp("a.jpg", "b.jpg")
        val mine = JSONObject(statusFile().readText())
        assertEquals(listOf("ARK Cleanup", 1, device, "Android"), listOf(mine.getString("app"), mine.getInt("v"), mine.getString("device"), mine.getString("system")))
        assertEquals(listOf(2L, 2L * size, 2L * size), listOf(mine.getLong("files"), mine.getLong("bytes"), mine.getLong("recent")))
        assertEquals(b.store.load().lastOk, MoveCore.isoSeconds(mine.getString("lastOk")))
        assertTrue(MoveCore.isoSeconds(mine.getString("written")) > 0)
        assertEquals(setOf("app", "v", "device", "system", "files", "bytes", "recent", "lastOk", "written"), mine.keys().asSequence().toSet())

        val now = nowS()
        fun st(vararg kv: Pair<String, Any>) = JSONObject().put("app", "ARK Cleanup").put("v", 1).apply { kv.forEach { put(it.first, it.second) } }.toString()
        val others = listOf(
            "Pixel 8" to st("device" to "Pixel 8", "system" to "Android", "files" to 4212, "bytes" to 38_000_000_000L, "recent" to 3_000_000_000L, "lastOk" to isoOf(now - 3600)),
            "Home PC" to st("device" to "HOME-PC", "system" to "Windows", "files" to 880, "bytes" to 9_000_000_000L, "recent" to 0, "lastOk" to isoOf(now - 23 * MoveCore.DAY_S)),
            "Old phone" to null,
            "Liar" to "[".repeat(5000),
            "Deep" to "{\"a\":".repeat(3000) + "1" + "}".repeat(3000),
            "List" to "[1, 2]",
            "Huge" to " ".repeat(MoveCore.STATUS_MAX_BYTES + 1),
            "Empty" to "",
            "Script" to st("device" to "<img src=x onerror=alert(1)>", "files" to "many", "lastOk" to "soon"))
        for ((folder, status) in others) {
            File(root(), folder).mkdirs()
            if (status != null) File(root(), "$folder/" + MoveCore.STATUS).writeText(status)
        }
        File(root(), ".hidden").mkdirs()
        // A status file that is a link, and a device folder that is one: neither is read through.
        val secret = File(phone, "secret.json").apply { writeText(st("device" to "Read from the phone", "files" to 7)) }
        File(root(), "Linked file").mkdirs()
        Files.createSymbolicLink(File(root(), "Linked file/" + MoveCore.STATUS).toPath(), secret.toPath())
        Files.createSymbolicLink(File(root(), "Linked folder").toPath(), File(root(), "Pixel 8").toPath())
        clock += hour
        b.turn("periodic")
        val s = b.status()
        val rows = s.family.associateBy { it.row.folder }
        assertEquals("this phone's own row comes first", device, s.family[0].row.folder)
        assertEquals(listOf("Deep", "Empty", "Home PC", "Huge", "Liar", "Linked file", "List", "Old phone", "Pixel 8", "Script", device), rows.keys.sorted())
        assertEquals("Everyone on Test drive", s.familyTitle)
        val own = rows.getValue(device)
        assertTrue(own.row.own)
        assertEquals("Test phone (this phone) · 2 files · " + human(2L * size) + " · safe as of " + saidWhen(b.store.load().lastOk, now, ZoneId.of("UTC"), true), own.line)
        assertTrue(own.line, " · safe as of today at " in own.line)
        val pixel = rows.getValue("Pixel 8").row
        assertEquals(listOf<Any>(4212L, false, "Android", "Pixel 8"), listOf(pixel.files, pixel.late, pixel.system, pixel.device))
        assertTrue(rows.getValue("Home PC").row.late)
        assertEquals("HOME-PC · 880 files · " + human(9_000_000_000L) + " · not backed up for 23 days", rows.getValue("Home PC").line)
        for (name in listOf("Old phone", "Liar", "Deep", "List", "Huge", "Empty", "Linked file")) {
            val r = rows.getValue(name)
            assertEquals(name, listOf<Any>(name, -1L, 0L), listOf(r.row.device, r.row.files, r.row.lastOk))
            assertEquals("$name · no backup date yet", r.line)
        }
        val script = rows.getValue("Script")
        assertEquals("kept as text; the screen must show it as text", "<img src=x onerror=alert(1)>", script.row.device)
        assertEquals(listOf(-1L, 0L), listOf(script.row.files, script.row.lastOk))
        assertEquals("<img src=x onerror=alert(1)> · no backup date yet", script.line)
        assertEquals(b.store.load().lastOk, s.familyAt)
        assertEquals("As of " + saidWhen(s.familyAt, nowS(), ZoneId.of("UTC"), true) + ".", s.familyNote)
        assertTrue(parts().isEmpty())
        // The phone keeps only what it shows of a status file.
        val kept = JSONObject(File(state, "family.json").readText()).getJSONArray("folders")
        for (i in 0 until kept.length()) kept.getJSONObject(i).optJSONObject("status")?.let { o ->
            assertTrue(o.toString(), o.keys().asSequence().all { it in setOf("device", "system", "files", "bytes", "recent", "lastOk") })
        }
    }

    @Test fun `everyone on the drive belongs to that drive only, and alone it says others can join`() {
        val (b, _) = backedUp("a.jpg")
        val s = b.status()
        assertEquals(1, s.family.size)
        assertTrue(s.familyNote, s.familyNote.endsWith(". Other phones and computers at home can back up to Test drive too. Each gets its own folder and shows up here."))
        assertTrue(s.familyNote.startsWith("As of today at "))
        val second = tmp.newFolder("second")
        val id2 = DriveCheck.check(FolderDest(second), device, measure = false).id
        Drives(File(state, "drives.json")).remember(DriveRec(id = id2, kind = "folder", label = "Second drive", path = second.path))
        assertTrue("another drive while it is on: a run starts at once", b.configure { it.driveId = id2 })
        val t = b.status()
        assertEquals("nothing is known of the new drive yet", listOf<Any>(0, "", 0L, "", ""), listOf(t.family.size, t.familyTitle, t.familyAt, t.familyNote, t.runway.text))
        assertTrue(t.since > 0)
        val st = b.store.load()
        assertEquals("what was known belonged to the old drive", listOf<Any>(0L, 0L, 0, 0, emptyList<String>(), 0), listOf(st.lastOk, st.checkedAt, st.damaged, st.lost, st.lostNames, st.safe))
        assertEquals("first", t.health)
    }

    @Test fun `an idle run an hour later writes nothing to the drive, and a day later says it is still safe`() {
        val (b, _) = backedUp("a.jpg")
        val first = JSONObject(statusFile().readText())
        for (f in drive.walk().filter { it.isFile }) f.setLastModified(f.lastModified() - 10_000)      // so a rewrite would show
        val before = dates()
        clock += hour
        val t = b.turn("periodic")
        assertEquals(true to 0, t.ran to t.copied)
        assertEquals(before, dates())
        clock += day
        assertEquals(0, b.turn("periodic").copied)
        val later = JSONObject(statusFile().readText())
        assertTrue(MoveCore.isoSeconds(later.getString("lastOk")) - MoveCore.isoSeconds(first.getString("lastOk")) >= MoveCore.DAY_S)
        assertEquals(first.getLong("files") to first.getLong("bytes"), later.getLong("files") to later.getLong("bytes"))
        assertEquals("only the status file was written", before.keys.filter { before[it] != dates()[it] }, listOf(statusFile().path))
    }

    @Test fun `room on the drive - the line, the caution, and no line for a drive that does not say`() {
        val (b, _) = backedUp("a.jpg")
        val s = b.status()
        assertTrue("a folder says how much room it has, and a file was just made", s.runway.days >= 0)
        assertTrue(s.runway.text, s.runway.text.startsWith("Test drive "))
        val file = File(state, "family.json")
        val note = JSONObject(file.readText())
        file.writeText(note.put("free", size / 4).toString())                    // a quarter of what the last 90 days added
        assertEquals(MoveCore.runway(size / 4L, size.toLong(), "Test drive"), b.status().runway)
        assertEquals("Test drive is filling up: room for about 3 more weeks of new files.", b.status().runway.text)
        assertTrue(b.status().runway.tight)
        file.writeText(note.put("free", -1).toString())                           // a drive that does not say (FTP)
        assertEquals("", b.status().runway.text)
        file.writeText(note.put("free", "plenty").toString())                     // family.json is only ever shown, and only what is sound in it
        assertEquals(MoveCore.Runway(-1, false, ""), b.status().runway)
        // Whatever the note holds, it is shown as text or not at all.
        file.writeText(JSONObject().put("v", 1).put("driveId", driveId).put("at", -5).put("free", true).put("folders", org.json.JSONArray().put(7)
            .put(JSONObject().put("folder", 9)).put(JSONObject().put("folder", "../../x").put("status", "text"))).toString())
        val odd = b.status()
        assertEquals(listOf<Any>(0L, "", false), listOf(odd.familyAt, odd.runway.text, "As of" in odd.familyNote))
        assertTrue(odd.family.any { it.row.folder == "../../x" && it.line == "../../x · no backup date yet" })
        file.writeText(note.put("driveId", "another-drive").toString())
        assertEquals("a note about another drive is not this drive's", 0, b.status().family.size)
        file.writeText("not json")
        assertEquals(0, b.status().family.size)
    }

    @Test fun `a bigger drive - the ARK Cleanup folder copied to it carries on, copying only what is new`() {
        val (b, _) = backedUp("a.jpg", "b.jpg")
        val bigger = tmp.newFolder("bigger")
        root().copyRecursively(root(bigger))                                      // what the Read me tells people to do
        assertEquals("the marker came along, so it is the same drive to the app", driveId, choose(bigger))
        file("Pictures/new.jpg")
        clock += hour
        val t = b.turn("periodic")
        assertEquals("only what is new is copied", "" to 1, t.wait to t.copied)
        assertTrue(remote("Pictures/new.jpg", bigger).isFile)
        assertFalse(remote("Pictures/new.jpg").exists())
        assertEquals(3, b.status().safe)
    }

    // ---------------------------------------------------------------------------------------------- is everything safe?

    @Test fun `the one plain answer - off, first, safe, waiting, late on battery, and back to safe`() {
        file("Pictures/a.jpg")
        val b = backup(on = false)
        var s = b.status()
        assertEquals(listOf("off", "Not backed up yet", "Set up backup"), listOf(s.health, s.headline, s.button))
        assertEquals("Choose a drive once. ARK Cleanup then keeps your photos and videos copied there by itself.", s.sentence)

        assertTrue(b.configure { it.driveId = driveId; it.on = true })
        s = b.status()
        assertEquals(listOf("first", "The first backup is not finished yet", ""), listOf(s.health, s.headline, s.button))
        assertTrue(s.since > 0)
        assertEquals(1, b.turn("first").copied)
        s = b.status()
        assertEquals(listOf("safe", "Everything is safe", ""), listOf(s.health, s.headline, s.button))
        assertTrue(s.sentence, s.sentence.startsWith("1 file is on Test drive. Last backed up today at "))
        assertFalse(s.needsPerson)

        conditions = onBattery
        file("Pictures/b.jpg")
        clock += hour
        assertEquals("wait_charger", b.turn("periodic").wait)
        s = b.status()
        assertEquals("waiting" to "Waiting for the charger.", s.health to s.sentence)
        assertTrue(s.headline, s.headline.startsWith("Safe as of today at "))

        clock += 8 * day                                                           // a week on battery, away from home
        b.turn("periodic")
        s = b.status()
        assertEquals(listOf<Any>("late", 8L, "Back up now", "Not backed up for 8 days"), listOf(s.health, s.days, s.button, s.headline))
        assertEquals("Waiting for the charger. Anything new since then is only on this phone.", s.sentence)
        assertTrue(s.needsPerson)

        conditions = MoveCore.Auto(charging = true, battery = 80, online = true)
        assertEquals(1, b.turn("periodic").copied)
        assertEquals("safe", b.status().health)
    }

    @Test fun `a backup that was set up and never ran says so after a week`() {
        conditions = onBattery
        val b = backup(on = false)
        b.configure { it.driveId = driveId; it.on = true }
        assertEquals("first", b.status().health)
        clock += 7 * day
        val s = b.status()
        assertEquals(listOf("late", "Not backed up for 7 days", "Waiting for the charger. Anything new since then is only on this phone."), listOf(s.health, s.headline, s.sentence))
    }

    @Test fun `a drive that stays away is said plainly`() {
        val (b, _) = backedUp("a.jpg")
        drive.deleteRecursively()
        clock += 9 * day
        assertEquals("wait_drive", b.turn("periodic").wait)
        val s = b.status()
        assertEquals("late" to "Not backed up for 9 days", s.health to s.headline)
        assertEquals("Waiting for Test drive. Check that it is plugged in and switched on. Anything new since then is only on this phone.", s.sentence)
        assertEquals("what the last run saw of the drive is still shown", 1, s.family.size)
    }

    @Test fun `a full drive and a sign-in are for the person to settle`() {
        val (b, _) = backedUp("a.jpg")
        b.store.change { it.wait = "full" }
        var s = b.status()
        assertEquals(listOf("act", "Test drive is full", ""), listOf(s.health, s.headline, s.button))
        b.store.change { it.wait = "sign_in" }
        s = b.status()
        assertEquals(listOf("act", "Test drive needs you to sign in again", "Sign in", "The backup carries on as soon as you have signed in."), listOf(s.health, s.headline, s.button, s.sentence))
    }

    @Test fun `photos only with a folder of papers is pointed out`() {
        File(phone, "Pictures").mkdirs(); File(phone, "Documents").mkdirs(); File(phone, "Pictures/Trips").mkdirs()
        val b = backup()
        b.store.change { it.folders = listOf(File(phone, "Pictures").path, File(phone, "Pictures/Trips").path) }
        assertFalse(b.status().mixed)
        b.store.change { it.folders = it.folders + File(phone, "Documents").path }
        assertTrue("papers in Documents are not being copied: the screen says so", b.status().mixed)
        b.store.change { it.kinds = "all" }
        assertFalse(b.status().mixed)
    }

    // ---------------------------------------------------------------------------------------------- check my backup

    @Test fun `check my backup leaves fresh copies alone, and a month on reads them back and dates them`() {
        val (b, _) = backedUp("a.jpg", "b.jpg", "c.jpg")
        var out = b.checkNow()
        assertEquals(0 to "Every copy on Test drive was checked in the last 30 days.", out.checked to out.text)
        clock += 31 * day
        out = b.checkNow()
        assertEquals(listOf(3, 0, 0), listOf(out.checked, out.damaged, out.lost))
        assertEquals("Checked 3 copies on Test drive. All of them are intact.", out.text)
        val now = nowS()
        assertTrue(entries().all { kotlin.math.abs(MoveCore.isoSeconds(it.getString("checked")) - now) < 60 })
        assertTrue(entries().all { it.getBoolean("kept") && !it.has("damaged") })
        assertEquals(now / 60, b.store.load().checkedAt / 60)
        assertEquals("found right just now: left alone for 30 days", 0, b.checkNow().checked)
        val s = b.status()
        assertEquals("(the clock ran a month on without a backup)", "late", s.health)
        assertEquals("Last checked " + saidWhen(b.store.load().checkedAt, nowS(), ZoneId.of("UTC"), true) + ".", s.checkLine)
        assertFalse(s.checkBad)
    }

    @Test fun `a helping at a time`() {
        val (b, _) = backedUp("a.jpg", "b.jpg", "c.jpg", "d.jpg")
        clock += 31 * day
        assertEquals(3, b.checkNow(maxFiles = 3).checked)
        assertEquals("the next helping takes what is left", 1, b.checkNow(maxFiles = 3).checked)
        clock += 31 * day
        assertEquals("the copy that crosses the line is included", 2, b.checkNow(maxBytes = size + 1L).checked)
    }

    @Test fun `a damaged copy is put aside as (damaged), leaves the index and is copied again under its own name`() {
        val (b, files) = backedUp("a.jpg", "c.jpg")
        val (a, c) = files
        val bad = spoil("Pictures/a.jpg")
        clock += 31 * day
        val out = b.checkNow()
        assertEquals(listOf(2, 1, 0), listOf(out.checked, out.damaged, out.lost))
        assertEquals("Checked 2 copies on Test drive. 1 could not be read back correctly.", out.text)
        val folder = remote("Pictures/a.jpg").parentFile!!
        assertFalse("out of the way of the good copy to come", File(folder, "a.jpg").exists())
        assertEquals("kept, not deleted", bad.toList(), File(folder, "a (damaged).jpg").readBytes().toList())
        assertEquals(listOf("Pictures/c.jpg"), entries().map { it.getString("remote") })
        assertTrue("a check never removes an original", a.isFile && c.isFile)

        var s = b.status()
        assertEquals(listOf("damaged", "Some copies on Test drive are damaged", "OK"), listOf(s.health, s.headline, s.button))
        assertEquals("1 copy could not be read back correctly. The original is still on this phone, so nothing is lost. If it happens again, the drive may be wearing out.", s.sentence)
        assertEquals(1, b.turn("manual").copied)
        assertEquals("the good copy has its own name again", hash(a), hash(File(folder, "a.jpg")))
        assertEquals(listOf("Pictures/a.jpg", "Pictures/c.jpg"), entries().map { it.getString("remote") }.sorted())
        assertEquals("it stays said until the person has seen it", "damaged", b.status().health)
        b.acknowledge()
        val st = b.store.load()
        assertEquals(listOf<Any>(0, 0, emptyList<String>()), listOf(st.damaged, st.lost, st.lostNames))
        s = b.status()
        assertEquals("safe", s.health)
        assertEquals("the copy that was put aside is still there", bad.toList(), File(folder, "a (damaged).jpg").readBytes().toList())

        // It goes bad once more: the next free name is taken, and nothing is written over.
        val worse = spoil("Pictures/a.jpg")
        clock += 31 * day
        assertEquals(1, b.checkNow().damaged)
        assertEquals(bad.toList(), File(folder, "a (damaged).jpg").readBytes().toList())
        assertEquals(worse.toList(), File(folder, "a (damaged 2).jpg").readBytes().toList())
    }

    @Test fun `a copy that went missing is copied again`() {
        val (b, files) = backedUp("a.jpg")
        remote("Pictures/a.jpg").delete()
        clock += 31 * day
        val out = b.checkNow()
        assertEquals(listOf(1, 1, 0), listOf(out.checked, out.damaged, out.lost))
        assertEquals(1, b.turn("manual").copied)
        assertEquals(hash(files[0]), hash(remote("Pictures/a.jpg")))
        assertFalse(File(remote("Pictures/a.jpg").parentFile, "a (damaged).jpg").exists())
    }

    @Test fun `a damaged copy whose original is gone stays untouched, is marked, named and counted once`() {
        val (b, files) = backedUp("a.jpg", "c.jpg")
        val bad = spoil("Pictures/a.jpg")
        files[0].delete()                                                           // as after Make room: the drive has the only copy
        clock += 31 * day
        val out = b.checkNow()
        assertEquals(listOf<Any>(2, 0, 1, listOf("a.jpg")), listOf(out.checked, out.damaged, out.lost, out.names))
        assertEquals("what is left of it is not touched", bad.toList(), remote("Pictures/a.jpg").readBytes().toList())
        val marked = entry("Pictures/a.jpg")
        assertTrue(MoveCore.isoSeconds(marked.getString("damaged")) > 0)
        assertFalse(marked.has("checked"))
        val s = b.status()
        assertEquals("damaged" to 1, s.health to s.lost)
        assertEquals("1 file could not be read back correctly, and it is no longer on this phone: a.jpg. The drive may be wearing out. Copy your ARK Cleanup folder to a new drive soon.", s.sentence)
        clock += 31 * day
        val again = b.checkNow()
        assertEquals("a month on only the sound copy is read again; the damaged one is not counted twice", listOf(1, 0, 0), listOf(again.checked, again.damaged, again.lost))
        assertEquals(marked.getString("damaged"), entry("Pictures/a.jpg").getString("damaged"))
        assertEquals(1, b.store.load().lost)
        assertEquals(listOf("a.jpg"), b.store.load().lostNames)
        assertEquals(bad.toList(), remote("Pictures/a.jpg").readBytes().toList())
        assertFalse(drive.walk().any { "(damaged" in it.name })
    }

    @Test fun `a damaged copy of an edited file gives way to the version on this phone`() {
        val (b, files) = backedUp("a.jpg")
        val bad = spoil("Pictures/a.jpg")
        file("Pictures/a.jpg", seed = 77)                                           // edited since: the file here is newer than its copy
        clock += 31 * day
        val out = b.checkNow()
        assertEquals("the file is still on this phone", listOf(1, 1, 0), listOf(out.checked, out.damaged, out.lost))
        val folder = remote("Pictures/a.jpg").parentFile!!
        assertEquals("put aside, not deleted", bad.toList(), File(folder, "a (damaged).jpg").readBytes().toList())
        assertEquals(1, b.turn("manual").copied)
        assertEquals("the version on this phone has the copy's name", hash(files[0]), hash(File(folder, "a.jpg")))
    }

    @Test fun `a drive that stops answering damages nothing`() {
        val (_, _) = backedUp("a.jpg")
        clock += 31 * day
        val b = backup { rec -> Hook(FolderDest(File(rec.path))) { rel -> if (rel.endsWith("a.jpg")) throw DriveGone() else null } }
        val out = b.checkNow()
        assertEquals(listOf(0, 0, 0), listOf(out.checked, out.damaged, out.lost))
        assertEquals(listOf<Any>(1, false, true), listOf(out.skipped, out.complete, out.gone))
        assertEquals("Could not check the copies on Test drive just now. ARK Cleanup tries again later.", out.text)
        assertFalse(entry("Pictures/a.jpg").has("checked"))
        assertEquals(0, b.status().damaged)
        assertTrue(remote("Pictures/a.jpg").isFile)
    }

    @Test fun `a drive that goes away during a check calls nothing damaged`() {
        val (b0, _) = backedUp("a.jpg", "c.jpg")
        val before = index().toString()
        val checkedAt = b0.store.load().checkedAt
        val away = File(drive.path + ".away")
        val b = backup { rec -> Hooked(FolderDest(File(rec.path)), onSize = { rel -> if (rel.endsWith(".jpg") && drive.isDirectory) assertTrue(drive.renameTo(away)) }) }
        clock += 31 * day
        val out = try { b.checkNow() } finally { away.renameTo(drive) }       // unplugged in the middle of the check
        assertEquals(listOf<Any>(0, 0, 0, 1, true), listOf(out.checked, out.damaged, out.lost, out.skipped, out.gone))
        assertEquals("Could not check the copies on Test drive just now. ARK Cleanup tries again later.", out.text)
        assertEquals("nothing marked, nothing put aside", before, index().toString())
        val st = b.store.load()
        assertEquals("and a check cut short is not dated", listOf<Any>(0, 0, checkedAt), listOf(st.damaged, st.lost, st.checkedAt))
    }

    @Test fun `another drive in its place calls nothing damaged`() {
        backedUp("a.jpg")
        remote("Pictures/a.jpg").delete()
        val marker = File(root(), MoveCore.MARKER)
        val kept = marker.readBytes()
        val other = JSONObject().put("app", "ARK Cleanup").put("v", 1).put("id", "someone-elses-drive").toString()
        val b = backup { rec -> Hooked(FolderDest(File(rec.path)), onSize = { rel -> if (rel.endsWith(".jpg")) marker.writeText(other) }) }   // another drive answers at the same place
        clock += 31 * day
        val out = try { b.checkNow() } finally { marker.writeBytes(kept) }
        assertEquals(listOf<Any>(0, 0, 0, true), listOf(out.checked, out.damaged, out.lost, out.gone))
        assertFalse(entry("Pictures/a.jpg").has("damaged"))
    }

    @Test fun `an original this phone cannot look at leaves the copy for next time`() {
        val (b, files) = backedUp("a.jpg")
        spoil("Pictures/a.jpg")
        clock += 31 * day
        val pictures = files[0].parentFile!!
        Files.setPosixFilePermissions(pictures.toPath(), emptySet())               // Pictures cannot be looked into just now
        val out = try {
            assumeFalse("this account reads every folder", pictures.canRead())
            b.checkNow()
        } finally {
            Files.setPosixFilePermissions(pictures.toPath(), PosixFilePermissions.fromString("rwxr-xr-x"))
        }
        assertEquals(listOf(0, 0, 0, 1), listOf(out.checked, out.damaged, out.lost, out.skipped))
        assertEquals("Could not check the copies on Test drive just now. ARK Cleanup tries again later.", out.text)
        assertFalse(entry("Pictures/a.jpg").has("damaged"))
        val again = b.checkNow()
        assertEquals("it comes first again, and is found", listOf(1, 1, 0), listOf(again.checked, again.damaged, again.lost))
    }

    @Test fun `an original the app may not read is never called lost`() {
        val (b, files) = backedUp("a.jpg")
        val a = files[0]
        spoil("Pictures/a.jpg")
        clock += 31 * day
        Files.setPosixFilePermissions(a.toPath(), emptySet())
        try {
            assumeFalse("this account reads every file", a.canRead())
            val out = b.checkNow()
            assertEquals("it is still on this phone", listOf(1, 1, 0), listOf(out.checked, out.damaged, out.lost))
            assertEquals("put aside, so the next backup copies it again", 0, entries().size)
            clock += hour
            assertEquals(0, b.turn("manual").copied)
            val st = b.store.load()
            assertEquals("not a failure: a file that cannot be backed up", listOf<Any>(0, 1, "denied", listOf("a.jpg")), listOf(st.failures, st.cannot, st.cannotWhy, st.cannotNames))
            b.acknowledge()
            val s = b.status()
            assertEquals(listOf("cannot", "1 file cannot be backed up", ""), listOf(s.health, s.headline, s.button))
            assertTrue(s.sentence, s.sentence.startsWith("ARK Cleanup is not allowed to read a.jpg. Everything else is safe. Last backed up today at "))
        } finally {
            Files.setPosixFilePermissions(a.toPath(), PosixFilePermissions.fromString("rw-r--r--"))
        }
        clock += hour
        assertEquals(1, b.turn("periodic").copied)
        assertEquals("safe" to 0, b.status().health to b.store.load().cannot)
        assertEquals(hash(a), hash(remote("Pictures/a.jpg")))
    }

    @Test fun `an added folder on storage that is not connected`() {
        val disk = File(phone, "PhotoDisk")
        val t = file("PhotoDisk/Trips/t.jpg")
        val b = backup()
        assertNull(b.addFolder(File(disk, "Trips").path, "Trips"))
        assertEquals(1, b.turn("manual").copied)
        val copy = remote("Trips/t.jpg")
        val data = copy.readBytes()
        data[10] = (data[10].toInt() xor 0xff).toByte()
        copy.writeBytes(data)
        val away = File(phone, "PhotoDisk.unplugged")
        assertTrue(disk.renameTo(away))
        clock += 31 * day
        val out = try { b.checkNow() } finally { away.renameTo(disk) }
        assertEquals("not lost: not here", listOf(0, 0, 0, 1), listOf(out.checked, out.damaged, out.lost, out.skipped))
        val back = b.checkNow()
        assertEquals("the card is back", listOf(1, 1, 0), listOf(back.checked, back.damaged, back.lost))
        clock += hour
        assertEquals(1, b.turn("manual").copied)
        assertEquals(hash(t), hash(copy))
    }

    @Test fun `a storage volume that is not mounted cannot tell a file gone`() {
        val b = backup()
        val storage = tmp.newFolder("storage")
        File(storage, "emulated/0/DCIM").mkdirs()
        val s = b.store.load()
        assertFalse(b.unplugged(storage.path + "/emulated/0/DCIM/a.jpg", s, storage.path))
        assertTrue("an SD card that is out", b.unplugged(storage.path + "/1234-ABCD/DCIM/a.jpg", s, storage.path))
        assertFalse(b.unplugged(storage.path + "/1234-ABCD", s, storage.path))
        assertFalse("not below the storage", b.unplugged(phone.path + "/DCIM/a.jpg", s, storage.path))
    }

    @Test fun `a copy marked damaged no longer counts as one`() {
        val (b, files) = backedUp("a.jpg", "c.jpg")
        val bad = spoil("Pictures/a.jpg")
        changeIndex { list, _ -> list.filter { it.getString("remote") == "Pictures/a.jpg" }.forEach { it.put("damaged", "2026-12-01T00:00:00Z") } }   // as a check leaves it while the original is away
        clock += hour
        assertEquals("its original is here: a good copy is made again", 1, b.turn("periodic").copied)
        val folder = remote("Pictures/a.jpg").parentFile!!
        assertEquals(hash(files[0]), hash(File(folder, "a (2).jpg")))
        assertEquals("what is left of the damaged one is not touched", bad.toList(), File(folder, "a.jpg").readBytes().toList())
        assertEquals("the damaged copy is not counted as safe", 2, b.store.load().safe)
        val mine = JSONObject(statusFile().readText())
        assertEquals(2L to 2L * size, mine.getLong("files") to mine.getLong("bytes"))
        assertEquals("Make room never counts on a damaged copy", 2 to 2L * size, b.roomPreview())
        // A copy made again under the old name is a new copy: the old marks go with the old one.
        File(folder, "a (2).jpg").delete()
        File(folder, "a.jpg").delete()
        changeIndex { list, arr -> for (k in arr.length() - 1 downTo 0) if (list.getOrNull(k)?.getString("remote") == "Pictures/a (2).jpg") arr.remove(k) }
        clock += hour
        assertEquals(1, b.turn("periodic").copied)
        assertFalse(entry("Pictures/a.jpg").has("damaged") || entry("Pictures/a.jpg").has("checked"))
        assertEquals(2, b.store.load().safe)
    }

    @Test fun `a busy check or make room says so and stops`() {
        backedUp("a.jpg")
        val inside = CountDownLatch(1)
        val go = CountDownLatch(1)
        var first = true
        val b = backup { rec -> Hooked(FolderDest(File(rec.path)), onConnect = { if (first) { first = false; inside.countDown(); go.await(20, TimeUnit.SECONDS) } }) }
        val run = thread { b.turn("manual") }                                      // the backup has the drive
        try {
            assertTrue(inside.await(20, TimeUnit.SECONDS))
            assertFalse(b.startCheck())
            try { b.makeRoomNow(); fail("made room while the backup ran") } catch (e: MoveError) { assertEquals(Backup.BUSY, e.reason) }
            val s = b.status()
            assertEquals("Could not check your backup: ARK Cleanup is busy with the backup; try again in a moment." to true, s.checkLine to s.checkBad)
        } finally {
            go.countDown()
            run.join(20_000)
        }
        assertEquals(Backup.BUSY, b.lastCheck?.error)
        val s = b.status()
        assertFalse(s.checking || s.rooming || s.running || s.busy)
        assertEquals("safe", s.health)
        busy = true                                                                // a move by hand has the drive
        try { b.makeRoomNow(); fail("made room while a move ran") } catch (e: MoveError) { assertEquals(Backup.MOVE_BUSY, e.reason) }
        assertFalse(b.startCheck())
        assertEquals(Backup.MOVE_BUSY, b.lastCheck?.error)
        busy = false
    }

    @Test fun `bringing everything back holds the drive like make room now`() {
        backedUp("a.jpg")
        val b = backup()
        b.holding {                                                                // Bring everything back has the drive
            assertFalse(b.startCheck())
            assertEquals(Backup.BUSY, b.lastCheck?.error)
            try { b.makeRoomNow(); fail("made room while everything was being brought back") } catch (e: MoveError) { assertEquals(Backup.BUSY, e.reason) }
            try { b.holding { }; fail("two at once") } catch (e: MoveError) { assertEquals(Backup.BUSY, e.reason) }
        }
        val s = b.status()
        assertFalse(s.checking || s.rooming || s.running || s.busy)
        busy = true                                                                // a move by hand has the drive
        try { b.holding { }; fail("brought back while a move ran") } catch (e: MoveError) { assertEquals(Backup.MOVE_BUSY, e.reason) }
        busy = false
    }

    @Test fun `a move that asks for the drive stops the check within a file`() {
        file("Movies/long.mov", 3 * MoveCore.CHUNK, 5)
        val b0 = backup()
        assertEquals(1, b0.turn("manual").copied)
        clock += 31 * day
        val before = b0.store.load().checkedAt
        var got = 0L
        var b: Backup? = null
        b = backup { rec ->
            val fd = FolderDest(File(rec.path))
            Hook(fd) { rel ->
                object : FilterInputStream(fd.read(rel, 0)) {
                    override fun read(buf: ByteArray, off: Int, len: Int): Int = super.read(buf, off, len).also { n -> if (n > 0) { got += n; b!!.takeOver(0) } }
                }
            }
        }
        val out = b.checkNow()
        assertEquals("it steps aside within the file: one chunk of three", MoveCore.CHUNK.toLong(), got)
        assertEquals(listOf<Any>(0, 0, false), listOf(out.checked, out.skipped, out.complete))
        assertEquals("a check cut short is not dated", before, b.store.load().checkedAt)
        assertTrue(entries().none { it.has("checked") })
    }

    @Test fun `an automatic check that is stopped is not dated`() {
        backedUp("a.jpg")
        clock += 31 * day
        var b: Backup? = null
        var stopping = true
        b = backup { rec -> Hook(FolderDest(File(rec.path))) { rel -> if (stopping && rel.endsWith(".jpg")) b!!.halt(); null } }
        val before = b.store.load().checkedAt
        b.turn("periodic")
        assertEquals(before, b.store.load().checkedAt)
        assertTrue(entries().none { it.has("checked") })
        stopping = false
        clock += hour
        b.turn("periodic")
        assertEquals(nowS() / 60, b.store.load().checkedAt / 60)
        assertTrue(entries().all { it.has("checked") })
    }

    @Test fun `everyone on the drive is this phone and at most 49 others`() {
        val (b, _) = backedUp("a.jpg")
        for (i in 0 until MoveCore.FAMILY_MAX + 5) File(root(), String.format(Locale.ROOT, "A%03d", i)).mkdirs()
        clock += hour
        b.turn("periodic")
        val kept = JSONObject(File(state, "family.json").readText()).getJSONArray("folders")
        val names = (0 until kept.length()).map { kept.getJSONObject(it).getString("folder") }
        assertEquals(listOf<Any>(MoveCore.FAMILY_MAX, MoveCore.deviceFolder(device), listOf("A000", "A001")), listOf(names.size, names[0], names.subList(1, 3)))
        assertEquals(MoveCore.FAMILY_MAX, b.status().family.size)
    }

    @Test fun `a name that cannot be written stops nothing`() {
        val (b, _) = backedUp("a.jpg")
        changeIndex { list, arr -> arr.put(JSONObject(list[0].toString()).put("remote", "Pictures/\ud800.jpg").put("source", "/nowhere/\ud800.jpg").put("moved", "2020-01-01T00:00:00Z")) }
        File(root(), MoveCore.README).delete()
        statusFile().delete()
        file("Pictures/b.jpg")
        clock += 2 * day
        val t = b.turn("periodic")
        assertEquals("" to 1, t.wait to t.copied)
        assertEquals(0, b.store.load().failures)
        assertTrue(statusFile().isFile && File(root(), MoveCore.README).isFile)
        assertEquals("the index still reads, odd entry and all", 3, entries().size)
        assertTrue("and the odd name is kept as it was", entries().any { it.getString("remote") == "Pictures/\ud800.jpg" })
        assertTrue(File(state, "family.json").isFile)
        assertTrue(b.startCheck())
        assertEquals("", b.waitCheck(30_000)!!.error)
        // Bring everything back: that entry is one that could not come back; the others do.
        val mine = Restore.list(FolderDest(drive), device).single { it.own }
        val r = Restore.run(FolderDest(drive), mine, tmp.newFolder("back"), { Long.MAX_VALUE })
        assertEquals(listOf(2, 1), listOf(r.brought, r.failed))
    }

    @Test fun `a check that could read nothing says so`() {
        backedUp("a.jpg", "b.jpg")
        clock += 31 * day
        val b = backup { rec -> Hook(FolderDest(File(rec.path))) { rel -> if (rel.endsWith(".jpg")) throw Refused() else null } }
        val out = b.checkNow()
        assertEquals(listOf<Any>(0, 2, true), listOf(out.checked, out.skipped, out.complete))
        assertEquals("Could not check the copies on Test drive just now. ARK Cleanup tries again later.", out.text)
    }

    @Test fun `a file too big for the drive is said and the backup is not late`() {
        file("Pictures/a.jpg")
        val big = File(phone, "Movies/long.mov").apply { parentFile!!.mkdirs() }
        RandomAccessFile(big, "rw").use { it.setLength(MoveCore.FAT_LIMIT + 1) }   // sparse: takes no room here
        big.setLastModified(nowMs() - hour)
        val b = backup { rec -> FolderDest(File(rec.path), "fat32") }
        b.store.change { it.since = nowS() }
        fun run(why: String) {
            val t = b.turn("periodic")
            val st = b.store.load()
            assertEquals(why, listOf<Any>(1, 0, 1, "fat32"), listOf(t.copied, st.failures, st.cannot, st.cannotWhy))
        }
        run("the first run")
        for (d in 0 until 8) {                                                     // a week and a day of new photos
            file("Pictures/day$d.jpg", mtime = nowMs())
            clock += day
            run("day $d")
        }
        val s = b.status()
        assertEquals(listOf("cannot", "1 file cannot be backed up", ""), listOf(s.health, s.headline, s.button))
        assertTrue(s.sentence, s.sentence.startsWith("long.mov is over 4 GB. The format of Test drive (FAT32) cannot hold files that big. Everything else is safe. Last backed up today at "))
        val own = s.family.first { it.row.own }
        assertTrue(own.line, " · safe as of today at " in own.line)
        big.delete()
        clock += hour
        b.turn("periodic")
        assertEquals("safe" to 0, b.status().health to b.store.load().cannot)
    }

    @Test fun `a folder named by the index is never renamed`() {
        val (b, _) = backedUp("a.jpg", "c.jpg")
        val known = File(phone, "Movies/known.mov").apply { parentFile!!.mkdirs(); writeBytes(ByteArray(1000) { 'x'.code.toByte() }) }   // a file whose bytes and date are known
        changeIndex { _, arr -> arr.put(JSONObject().put("remote", "Pictures").put("source", known.path).put("size", 1000).put("mtime", known.lastModified())
            .put("sha256", hash(known)).put("moved", "2020-01-01T00:00:00Z").put("kept", true)) }
        clock += 2 * day
        val out = b.checkNow()
        assertEquals("a folder is no copy: put aside, it would be the folder", 1 to 1, out.checked to out.damaged)
        val dev = File(root(), MoveCore.deviceFolder(device))
        assertEquals(listOf("Pictures"), dev.list()!!.filter { !it.startsWith(".") }.sorted())
        assertTrue(File(dev, "Pictures/a.jpg").isFile && File(dev, "Pictures/c.jpg").isFile)
    }

    @Test fun `a drive changed during a check keeps its findings to itself`() {
        val (_, files) = backedUp("a.jpg")
        files[0].delete()
        spoil("Pictures/a.jpg")
        val id2 = choose(tmp.newFolder("second"))
        var b: Backup? = null
        var switched = false
        b = backup { rec -> Hook(FolderDest(File(rec.path))) { rel -> if (!switched && rel.endsWith("a.jpg")) { switched = true; b!!.configure { it.driveId = id2 } }; null } }   // the person chooses another drive meanwhile
        clock += 31 * day
        val out = b.checkNow()
        assertEquals("what it found on the first drive is said", 1, out.lost)
        val st = b.store.load()
        assertEquals(listOf<Any>(id2, 0, 0, 0L), listOf(st.driveId, st.damaged, st.lost, st.checkedAt))
        assertEquals("first", b.status().health)
    }

    @Test fun `an automatic check in the app says it is checking`() {
        backedUp("a.jpg")
        clock += 31 * day
        val seen = ArrayList<co.immanuel.arkcleanup.core.BackupStatus>()
        var b: Backup? = null
        b = backup { rec -> Hook(FolderDest(File(rec.path))) { rel -> if (rel.endsWith("a.jpg")) seen.add(b!!.status()); null } }
        b.turn("periodic")
        assertEquals(listOf("working", "Checking your backup", "Checking: 0 of 1"), seen[0].let { listOf(it.health, it.headline, it.sentence) })
        assertFalse(b.status().checking)
        assertTrue(entry("Pictures/a.jpg").has("checked"))
    }

    @Test fun `one bad read is not enough`() {
        backedUp("a.jpg")
        clock += 31 * day
        var calls = 0
        val b = backup { rec -> Hook(FolderDest(File(rec.path))) { rel -> if (rel.endsWith("a.jpg") && ++calls == 1) ByteArray(size).inputStream() else null } }   // the right length, the wrong bytes, once
        val out = b.checkNow()
        assertEquals(listOf(1, 0, 0, 2), listOf(out.checked, out.damaged, out.lost, calls))
        assertTrue(entry("Pictures/a.jpg").has("checked"))
    }

    @Test fun `an index that points outside the device folder is ignored`() {
        val (b, files) = backedUp("a.jpg")
        val outside = File(drive, "keep.txt").apply { writeText("not ours") }
        val idx = index()
        val good = idx.getJSONArray("files").getJSONObject(0)
        fun like(change: (JSONObject) -> Unit) = JSONObject(good.toString()).also(change)
        idx.getJSONArray("files").put(like { it.put("remote", "../../keep.txt") }).put(like { it.put("remote", "/etc/hosts") }).put(like { it.put("remote", "Pictures\\a.jpg") })
            .put(like { it.put("remote", "") }).put(like { it.put("remote", "Pictures/./a.jpg") }).put(like { it.put("remote", 7) }).put(like { it.put("sha256", "short") })
            .put(like { it.put("size", size.toString()) }).put(like { it.put("size", -1) }).put("not an entry")
        indexFile().writeText(idx.toString())
        clock += 31 * day
        val out = b.checkNow()
        assertEquals("only the sound entry is looked at", listOf(1, 0, 0), listOf(out.checked, out.damaged, out.lost))
        assertEquals("not ours", outside.readText())
        assertTrue(files[0].isFile)
        assertEquals("entries this check does not use are kept as they are", 11, index().getJSONArray("files").length())
        assertEquals("not an entry", index().getJSONArray("files").get(10))
        assertFalse(drive.walk().any { "(damaged" in it.name })
    }

    @Test fun `a link in the device folder is never read through, whatever the index says`() {
        val (b, files) = backedUp("a.jpg", "b.jpg")
        // Someone with the drive in hand replaces a copy by a link to the original, and a folder by a link to the phone's.
        remote("Pictures/a.jpg").delete()
        Files.createSymbolicLink(remote("Pictures/a.jpg").toPath(), files[0].toPath())
        clock += 31 * day
        var out = b.checkNow()
        assertEquals("the copy behind a link is left unjudged", listOf(1, 0, 0), listOf(out.checked, out.damaged, out.lost))
        assertFalse(entry("Pictures/a.jpg").has("checked") || entry("Pictures/a.jpg").has("damaged"))
        val pictures = remote("Pictures/a.jpg").parentFile!!
        pictures.deleteRecursively()
        Files.createSymbolicLink(pictures.toPath(), File(phone, "Pictures").toPath())
        clock += 31 * day
        out = b.checkNow()
        assertEquals(listOf(0, 0, 0), listOf(out.checked, out.damaged, out.lost))
        assertTrue(files.all { it.isFile })
        assertEquals(setOf("a.jpg", "b.jpg"), File(phone, "Pictures").list()!!.toSet())
        assertEquals(2, entries().size)
    }

    @Test fun `OK clears the counts and nothing else`() {
        val (b, files) = backedUp("a.jpg", "b.jpg", "c.jpg", "d.jpg", "e.jpg")
        for (f in files.drop(1)) { spoil("Pictures/" + f.name); f.delete() }
        spoil("Pictures/a.jpg")
        clock += 31 * day
        val out = b.checkNow()
        assertEquals(listOf(5, 1, 4), listOf(out.checked, out.damaged, out.lost))
        val st = b.store.load()
        assertEquals(listOf<Any>(1, 4, 3), listOf(st.damaged, st.lost, st.lostNames.size))
        val s = b.status()
        assertEquals("damaged", s.health)
        assertTrue(s.sentence, s.sentence.startsWith("4 files could not be read back correctly, and they are no longer on this phone: ") && " and 1 more. " in s.sentence)
        assertTrue(s.needsPerson)
        val before = index().toString()
        b.acknowledge()
        assertEquals(listOf<Any>(0, 0, emptyList<String>()), b.store.load().let { listOf(it.damaged, it.lost, it.lostNames) })
        assertEquals("the index keeps its marks", before, index().toString())
        assertEquals(4, entries().count { it.has("damaged") })
        assertTrue(b.store.load().checkedAt > 0)
    }

    @Test fun `an automatic run checks a little at most once a day, and Back up now does not check`() {
        val (b, _) = backedUp("a.jpg", "b.jpg")
        assertTrue("the first run looked, and found nothing old enough", b.store.load().checkedAt > 0)
        clock += 31 * day
        assertEquals(0, b.turn("manual").copied)
        assertTrue("Back up now copies and is done; the check has its own button", entries().none { it.has("checked") })
        clock += hour
        assertEquals(0, b.turn("periodic").copied)
        assertTrue("an automatic run read both back", entries().all { it.has("checked") })
        val first = b.store.load().checkedAt
        // An hour later a copy has gone bad: this run does not look again within the day, the run a day later does.
        spoil("Pictures/a.jpg")
        indexFile().writeText(index().apply { getJSONArray("files").let { a -> (0 until a.length()).forEach { a.getJSONObject(it).remove("checked") } } }.toString())
        clock += hour
        b.turn("periodic")
        assertEquals("not again within the day", first, b.store.load().checkedAt)
        assertEquals(0, b.store.load().damaged)
        clock += 31 * day
        b.turn("periodic")
        assertEquals(1, b.store.load().damaged)
        assertTrue(File(remote("Pictures/a.jpg").parentFile, "a (damaged).jpg").isFile)
        assertEquals("damaged", b.status().health)
        clock += hour
        assertEquals("the next run copies it again", 1, b.turn("periodic").copied)
    }

    @Test fun `an automatic check stops when its conditions no longer hold or a move asks for the drive`() {
        backedUp("a.jpg", "b.jpg", "c.jpg", "d.jpg")
        clock += 31 * day
        var b: Backup? = null
        var reads = 0
        b = backup { rec -> Hook(FolderDest(File(rec.path))) { rel -> if (rel.endsWith(".jpg") && ++reads == 2) b!!.takeOver(0); null } }
        b.turn("periodic")
        assertEquals("it stopped after the copy it was reading when the move asked", 2, reads)
        assertTrue(entries().count { it.has("checked") } in 1..2)
        assertEquals("nothing was called damaged", 0, b.store.load().damaged + b.store.load().lost)
    }

    @Test fun `a copy too big for one turn is left to the check by hand and does not hold up the others`() {
        backedUp("a-big.jpg", "b.jpg", "c.jpg")
        // The copies were made 40 days ago, the big one first.
        fun aged() { indexFile().writeText(index().apply { getJSONArray("files").let { a -> (0 until a.length()).forEach { val e = a.getJSONObject(it); e.put("moved", isoOf(nowS() - (if ("big" in e.getString("remote")) 41 else 40) * MoveCore.DAY_S)) } } }.toString()) }
        aged()
        var until = Long.MAX_VALUE
        val slow = backup(fairGoMs = 0) { rec -> Hook(FolderDest(File(rec.path))) { rel -> if (rel.endsWith("a-big.jpg")) while (System.nanoTime() / 1_000_000L < until) Thread.sleep(20); null } }
        clock += day + hour                                                        // a day after the first run looked: a check is due
        until = System.nanoTime() / 1_000_000L + 3000
        slow.turn("periodic", until)                                               // the turn's time runs out while the big copy is being read
        assertEquals(listOf("Pictures/a-big.jpg"), slow.store.load().checkLater)
        assertTrue("nothing was judged", entries().none { it.has("checked") || it.has("damaged") })
        until = 0
        clock += day + hour
        slow.turn("periodic")
        assertEquals("the next automatic check reads the others", setOf("Pictures/b.jpg", "Pictures/c.jpg"), entries().filter { it.has("checked") }.map { it.getString("remote") }.toSet())
        val out = slow.checkNow()
        assertEquals("Check my backup from the screen has no such limit", 1, out.checked)
        assertTrue(entry("Pictures/a-big.jpg").has("checked"))
        assertEquals(emptyList<String>(), slow.store.load().checkLater)
    }

    @Test fun `check my backup from the screen works in the background, shows how far it is, and copies again`() {
        val (_, files) = backedUp("a.jpg")
        spoil("Pictures/a.jpg")
        clock += 31 * day
        val reading = CountDownLatch(1)
        val go = CountDownLatch(1)
        val b = backup { rec -> Hook(FolderDest(File(rec.path))) { rel -> if (rel.endsWith("a.jpg")) { reading.countDown(); go.await(20, TimeUnit.SECONDS) }; null } }
        var told: co.immanuel.arkcleanup.core.CheckFound? = null
        assertTrue(b.startCheck { told = it })
        assertTrue(reading.await(20, TimeUnit.SECONDS))
        var s = b.status()
        assertTrue(s.busy && s.checking)
        assertEquals(listOf("working", "Checking your backup", "Checking: 0 of 1", ""), listOf(s.health, s.headline, s.sentence, s.button))
        assertEquals("Checking: 0 of 1" to "", s.progress to s.checkLine)
        assertNull(s.checked)
        assertFalse("one at a time", b.startCheck())
        assertFalse(b.turn("manual").ran)
        go.countDown()
        val found = b.waitCheck(30_000)!!
        assertEquals(listOf<Any>(1, 1, 0, ""), listOf(found.checked, found.damaged, found.lost, found.error))
        assertEquals("the copy was made again straight away", hash(files[0]), hash(remote("Pictures/a.jpg")))
        s = b.status()
        assertFalse(s.busy || s.checking || s.running)
        assertEquals("Checked 1 copy on Test drive. 1 could not be read back correctly.", s.checked!!.text)
        assertEquals("Checked 1 copy on Test drive. 1 could not be read back correctly." to true, s.checkLine to s.checkBad)
        for (i in 1..100) { if (told != null) break; Thread.sleep(20) }
        assertEquals(1, told!!.damaged)
        assertEquals("damaged", s.health)
    }

    @Test fun `a check that cannot reach the drive says why and damages nothing`() {
        val (b, _) = backedUp("a.jpg")
        clock += 31 * day
        val before = dates()
        root().renameTo(File(drive, "elsewhere"))
        assertTrue(b.startCheck())
        val found = b.waitCheck(30_000)!!
        assertEquals(listOf<Any>(0, 0, 0, "", "the drive stopped answering"), listOf(found.checked, found.damaged, found.lost, found.text, found.error))
        val s = b.status()
        assertEquals("Could not check your backup: the drive stopped answering." to true, s.checkLine to s.checkBad)
        assertFalse(s.busy)
        File(drive, "elsewhere").renameTo(root())
        assertEquals(before, dates())
        // With a move at work nothing is started.
        busy = true
        assertFalse(b.startCheck())
        try { b.checkNow(); org.junit.Assert.fail("checked while a move was running") } catch (e: co.immanuel.arkcleanup.core.MoveError) { }
        busy = false
        // No drive chosen.
        val none = backup(on = false)
        none.store.change { it.driveId = "" }
        try { none.checkNow(); org.junit.Assert.fail("checked without a drive") } catch (e: co.immanuel.arkcleanup.core.MoveError) { assertEquals("choose a drive first", e.reason) }
    }

    @Test fun `a check makes way for a move by hand`() {
        backedUp("a.jpg", "b.jpg", "c.jpg", "d.jpg", "e.jpg", "f.jpg")
        clock += 31 * day
        val second = CountDownLatch(1)
        val go = CountDownLatch(1)
        var reads = 0
        val b = backup { rec -> Hook(FolderDest(File(rec.path))) { rel -> if (rel.endsWith(".jpg") && ++reads == 2) { second.countDown(); go.await(20, TimeUnit.SECONDS) }; null } }
        assertTrue(b.startCheck())
        assertTrue(second.await(20, TimeUnit.SECONDS))
        b.takeOver(0)                                                              // a move asks for the drive while the second copy is being read
        go.countDown()
        val found = b.waitCheck(20_000)!!
        assertEquals("the copy it was reading stays unjudged, and no other is begun", listOf<Any>(1, 0, 0, 2, ""), listOf(found.checked, found.damaged, found.lost, reads, found.error))
        assertEquals(1, entries().count { it.has("checked") })
        assertFalse(b.status().busy)
    }

    // ---------------------------------------------------------------------------------------------- settings, the reminder, and {when}

    @Test fun `settings from before the third round read as they were`() {
        val b = backup()
        b.store.change { it.kinds = "all"; it.onBattery = true; it.lastOk = 1_700_000_000; it.safe = 12 }
        val file = File(state, "backup.json")
        val old = JSONObject(file.readText())
        for (k in listOf("since", "checkedAt", "damaged", "lost", "lostNames", "nudged", "checkLater", "cannot", "cannotWhy", "cannotNames")) old.remove(k)
        file.writeText(old.toString())
        var st = b.store.load()
        assertEquals(listOf<Any>(0L, 0L, 0, 0, emptyList<String>(), 0L, emptyList<String>()), listOf(st.since, st.checkedAt, st.damaged, st.lost, st.lostNames, st.nudged, st.checkLater))
        assertEquals(listOf<Any>(0, "", emptyList<String>()), listOf(st.cannot, st.cannotWhy, st.cannotNames))
        assertEquals(listOf<Any>(true, driveId, "all", true, 1_700_000_000L, 12), listOf(st.on, st.driveId, st.kinds, st.onBattery, st.lastOk, st.safe))
        file.writeText(JSONObject(old.toString()).put("since", "x").put("damaged", -3).put("lost", true).put("checkedAt", 2.5)
            .put("lostNames", org.json.JSONArray(listOf("a", 7, "b", "c", "d"))).put("nudged", JSONObject.NULL)
            .put("cannot", -1).put("cannotWhy", "gone").put("cannotNames", org.json.JSONArray(listOf(1, "x.mov", "y.mov", "z.mov", "w.mov"))).toString())
        st = b.store.load()
        assertEquals(listOf<Any>(0L, 0L, 0, 0, listOf("a", "b", "c"), 0L), listOf(st.since, st.checkedAt, st.damaged, st.lost, st.lostNames, st.nudged))
        assertEquals(listOf<Any>(0, "", listOf("x.mov", "y.mov", "z.mov")), listOf(st.cannot, st.cannotWhy, st.cannotNames))
        assertTrue(b.status().health in setOf("safe", "late"))
        old.put("lastOk", 0)
        file.writeText(old.toString())
        assertEquals("on, with a drive, and no backup known to have finished", "first", b.status().health)
    }

    @Test fun `a reminder is due once for a late backup and not again within a week`() {
        val (b, _) = backedUp("a.jpg")
        assertNull("everything is safe: nothing to say", b.reminderDue())
        assertEquals(0L, b.store.load().nudged)
        conditions = onBattery
        clock += 8 * day
        b.turn("periodic")
        val r = b.reminderDue()
        assertNotNull(r)
        assertEquals("Not backed up for 8 days" to "Waiting for the charger. Anything new since then is only on this phone.", r!!.headline to r.sentence)
        assertEquals(nowS() / 60, b.store.load().nudged / 60)
        assertNull("not again at once", b.reminderDue())
        clock += 6 * day
        assertNull("nor six days later", b.reminderDue())
        clock += day
        assertEquals("a week later, once more", "Not backed up for 15 days", b.reminderDue()?.headline)
        assertNull(b.reminderDue())
        // Back at the charger the backup runs: the answer no longer needs the person, and no reminder is due however long ago the last was.
        conditions = MoveCore.Auto(charging = true, battery = 80, online = true)
        b.turn("periodic")
        clock += 6 * day
        assertFalse(b.status().needsPerson)
        assertNull(b.reminderDue())
    }

    // ---------------------------------------------------------------- what the security review of 2026-12-17 found

    @Test fun `a drive that holds the backup at another place is taken only for the backup`() {
        // SPEC.md "The backup's id at another place": a copy of the drive's ARK Cleanup folder carries its id. Chosen for
        // Bring everything back or a move, it is refused before anything is written, and the backup keeps its drive (and
        // so its password, kept under that drive's id); chosen for the backup (Change), it takes the drive's place.
        val m = Mover(state, FileSources, { FolderDest(File(it.path)) })
        val b = backup()
        val rec = m.drives.get(driveId)!!
        val bigger = tmp.newFolder("bigger")
        root().copyRecursively(File(bigger, MoveCore.ROOT))
        val copy = DriveRec(kind = "folder", label = "Big Disk", path = bigger.path)
        fun vet(r: DriveRec, purpose: String) = DriveCheck.holdsBackup(r, purpose, b.store.load().driveId, m.drives)
        fun onDrive() = bigger.walkTopDown().map { it.relativeTo(bigger).path to it.lastModified() }.toList()
        fun known() = m.drives.all().map { it.id to it.path }
        val words = "Big Disk holds your backup. It has the same ARK Cleanup folder as Test drive, the drive your backup uses. To use it " +
            "here, choose it for the backup with Change first."
        val before = onDrive()
        for (purpose in listOf("restore", "move")) {
            try { m.checkDrive(copy, device, vet = vet(copy, purpose)); fail(purpose) } catch (e: HoldsBackup) { assertEquals(words, e.reason) }
            assertEquals(purpose, before, onDrive())                                   // nothing written, the Read me included
            assertEquals(purpose, listOf(driveId to drive.path), known())              // nothing remembered: the backup keeps its drive
        }
        try {
            m.plan(emptyList(), copy, device, { _, _ -> null }, { src, _ -> src }, vet = vet(copy, "move")); fail("a move to it")
        } catch (e: HoldsBackup) { }
        assertEquals(before, onDrive())
        assertEquals(listOf(driveId to drive.path), known())
        assertEquals("the backup's own drive, at its own place, is used as before", driveId, m.checkDrive(rec, device, vet = vet(rec, "restore")).first.id)

        assertEquals(driveId, m.checkDrive(copy, device, vet = vet(copy, "backup")).first.id)   // Change: the bigger drive takes over
        assertEquals(listOf(driveId to bigger.path), known())
        try { m.checkDrive(rec, device, vet = vet(rec, "restore")); fail("now the old one is elsewhere") } catch (e: HoldsBackup) {
            assertTrue(e.reason, "same ARK Cleanup folder as Big Disk," in e.reason)
        }
        b.store.change { it.driveId = "" }                                             // no backup: a copy is remembered as before
        m.checkDrive(rec, device, vet = vet(rec, "restore"))
        assertEquals(listOf(driveId to drive.path), known())

        val smb = DriveRec(kind = "smb", label = "x", host = "NAS", port = 445, share = "Public", base = "/photos/")
        assertTrue(DriveCheck.samePlace(smb, smb.copy(host = "nas", share = "public", base = "/photos", user = "other", label = "y")))
        for (o in listOf(smb.copy(host = "nas2"), smb.copy(port = 139), smb.copy(share = "Other"), smb.copy(base = "/"), smb.copy(kind = "ftp")))
            assertFalse(o.toString(), DriveCheck.samePlace(smb, o))
        val ftp = DriveRec(kind = "ftp", label = "x", host = "NAS.local", port = 21, base = "/usb1/")
        assertTrue(DriveCheck.samePlace(ftp, ftp.copy(host = "nas.local", base = "/usb1")))
        for (o in listOf(ftp.copy(port = 2121), ftp.copy(base = "/usb2"), ftp.copy(host = "other.local"))) assertFalse(o.toString(), DriveCheck.samePlace(ftp, o))
        val usb = DriveRec(kind = "folder", label = "x", path = "/storage/AAAA-1111", volume = "AAAA-1111")
        assertTrue("the same volume under another path", DriveCheck.samePlace(usb, usb.copy(path = "/mnt/media_rw/AAAA-1111")))
        assertFalse(DriveCheck.samePlace(usb, usb.copy(volume = "BBBB-2222")))
        assertFalse("without a volume on both, by path", DriveCheck.samePlace(usb, usb.copy(volume = "", path = "/storage/BBBB-2222")))
    }

    @Test fun `a check with no copies or an index it cannot read says so and is not dated`() {
        val b = backup()
        var out = b.checkNow()                                                         // nothing backed up yet: no index on the drive
        assertEquals(listOf<Any>(0, 0, "ARK Cleanup found no copies on Test drive to check."), listOf(out.copies, out.checked, out.text))
        assertEquals("a check of nothing is not dated", 0L, b.store.load().checkedAt)
        b.turn("periodic")                                                             // nothing to copy: its own check is not dated either
        assertEquals(0L, b.store.load().checkedAt)

        clock += hour
        backedUp("a.jpg", "b.jpg", b = b)
        val dated = b.store.load().checkedAt                                           // the run's own check, of copies it had
        clock += 31 * day
        val cannot = "ARK Cleanup could not read the list of copies on Test drive, so nothing was checked."
        for (bad in listOf("", "{not json", """{"files": 3}""", "[1, 2]", "{\"files\": " + "[".repeat(100000))) {
            indexFile().writeText(bad)
            out = b.checkNow()
            assertEquals(bad.take(20), listOf<Any>(-1, 0, cannot), listOf(out.copies, out.checked, out.text))
            assertEquals(bad.take(20), dated, b.store.load().checkedAt)
        }
        val elsewhere = File(drive, "elsewhere.json").apply { writeText("""{"files": []}""") }
        indexFile().delete()
        Files.createSymbolicLink(indexFile().toPath(), elsewhere.toPath())             // a link is never read through: no index read
        assertEquals(-1, b.checkNow().copies)
        indexFile().delete()
        indexFile().writeText("""{"files": [{"remote": "Pictures/a.jpg", "size": 1}]}""")   // no hash: no copy to check
        out = b.checkNow()
        assertEquals(0 to "ARK Cleanup found no copies on Test drive to check.", out.copies to out.text)
    }

    @Test fun `make room removes nothing while copies are damaged`() {
        val (b, files) = backedUp("a.jpg", "c.jpg")
        val (a, c) = files
        b.store.change { it.room = "moved" }
        spoil("Pictures/c.jpg")
        clock += 31 * day
        assertEquals(1, b.checkNow().damaged)
        val t = b.turn("manual")                                                       // c is copied again; nothing is removed
        assertEquals(1 to 0, t.copied to t.room.count)
        assertTrue(a.isFile && c.isFile)
        try { b.makeRoomNow(); fail("Make room now while copies are damaged") } catch (e: MoveError) {
            assertEquals("some copies on Test drive are damaged; press OK first", e.reason)
        }
        assertTrue(a.isFile && c.isFile)

        b.acknowledge()                                                                // the person has seen it: Make room goes on
        clock += hour
        assertTrue(b.turn("manual").room.count > 0)
        assertFalse(a.exists() || c.exists())
    }

    @Test fun `a folder this phone will not open cannot be backed up`() {
        file("Pictures/a.jpg")
        file("Movies/clip.mp4")
        val locked = File(phone, "Movies")
        assertTrue(locked.setReadable(false, false))
        val b = backup()
        try {
            assumeFalse("this account reads every folder", locked.list() != null)
            val t = b.turn("periodic")
            val st = b.store.load()
            assertEquals(listOf<Any>(1, 0, 1, "denied", listOf("Movies")), listOf(t.copied, st.failures, st.cannot, st.cannotWhy, st.cannotNames))
            val s = b.status()
            assertEquals(listOf("cannot", "1 file cannot be backed up"), listOf(s.health, s.headline))
            assertTrue(s.sentence, s.sentence.startsWith("ARK Cleanup is not allowed to read Movies. Everything else is safe. Last backed up today at "))
            clock += hour
            assertEquals("nothing new to copy: still said", 0 to 1, b.turn("periodic").copied to b.store.load().cannot)
        } finally {
            locked.setReadable(true, false)
        }
        clock += hour
        assertEquals("once it may be read, its files are copied", 1, b.turn("periodic").copied)
        assertEquals("safe" to 0, b.status().health to b.store.load().cannot)
    }

    @Test fun `when is said as today, yesterday or a date, in the phone's zone and its 12 or 24 hours`() {
        val utc = ZoneId.of("UTC")
        fun at(y: Int, mo: Int, d: Int, h: Int, mi: Int, zone: ZoneId = utc) = LocalDateTime.of(y, mo, d, h, mi).atZone(zone).toEpochSecond()
        val now = at(2026, 12, 15, 9, 30)
        assertEquals("today at 7:42", saidWhen(at(2026, 12, 15, 7, 42), now, utc, true))
        assertEquals("yesterday at 21:05", saidWhen(at(2026, 12, 14, 21, 5), now, utc, true))
        assertEquals("on 1 December", saidWhen(at(2026, 12, 1, 8, 0), now, utc, true))
        assertEquals("on 31 December 2025", saidWhen(at(2025, 12, 31, 8, 0), now, utc, true))
        assertEquals("on 13 December", saidWhen(at(2026, 12, 13, 23, 59), now, utc, true))
        assertEquals("", saidWhen(0, now, utc, true))
        // The phone's own 12-hour setting.
        assertEquals("today at 7:42 AM", saidWhen(at(2026, 12, 15, 7, 42), now, utc, false))
        assertEquals("yesterday at 9:05 PM", saidWhen(at(2026, 12, 14, 21, 5), now, utc, false))
        assertEquals("today at 12:05 AM", saidWhen(at(2026, 12, 15, 0, 5), now, utc, false))
        assertEquals("yesterday at 12:00 PM", saidWhen(at(2026, 12, 14, 12, 0), now, utc, false))
        assertEquals("today at 7:42 PM", saidWhen(at(2026, 12, 15, 19, 42), now, utc, false))
        assertEquals("yesterday at 12:05 AM", saidWhen(at(2026, 12, 14, 0, 5), now, utc, false))
        assertEquals("yesterday at 12:30 PM", saidWhen(at(2026, 12, 14, 12, 30), now, utc, false))
        assertEquals("Safe as of 1 December", "1 December", MoveCore.asOf(saidWhen(at(2026, 12, 1, 8, 0), now, utc, true)))
        // The phone's own time zone decides what "today" is, never the computer's default.
        val east = ZoneOffset.ofHoursMinutes(5, 30)
        assertEquals("today at 1:12", saidWhen(at(2026, 12, 14, 19, 42), now, east, true))
        assertEquals("yesterday at 23:30", saidWhen(at(2026, 12, 14, 18, 0), now, east, true))
        val saved = java.util.Locale.getDefault()
        val zoneSaved = java.util.TimeZone.getDefault()
        try {
            java.util.Locale.setDefault(java.util.Locale.forLanguageTag("ar-EG"))
            java.util.TimeZone.setDefault(java.util.TimeZone.getTimeZone("Pacific/Auckland"))
            assertEquals("today at 7:42", saidWhen(at(2026, 12, 15, 7, 42), now, utc, true))
            assertEquals("on 1 December", saidWhen(at(2026, 12, 1, 8, 0), now, utc, true))
            assertEquals("2027-01-15T08:00:00Z", isoOf(1_800_000_000))
        } finally {
            java.util.Locale.setDefault(saved)
            java.util.TimeZone.setDefault(zoneSaved)
        }
        assertEquals("", isoOf(0))
        assertEquals(1_800_000_000L, MoveCore.isoSeconds(isoOf(1_800_000_000)))
        assertEquals("1970-01-01T00:00:01Z", isoOf(1))
    }
}
