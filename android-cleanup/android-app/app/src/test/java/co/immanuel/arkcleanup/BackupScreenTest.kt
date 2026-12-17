package co.immanuel.arkcleanup

import co.immanuel.arkcleanup.core.AddedFolder
import co.immanuel.arkcleanup.core.Backup
import co.immanuel.arkcleanup.core.BackupDesk
import co.immanuel.arkcleanup.core.BackupHands
import co.immanuel.arkcleanup.core.BackupPlan
import co.immanuel.arkcleanup.core.BackupReminder
import co.immanuel.arkcleanup.core.BackupSettings
import co.immanuel.arkcleanup.core.BackupStatus
import co.immanuel.arkcleanup.core.BackupView
import co.immanuel.arkcleanup.core.Dest
import co.immanuel.arkcleanup.core.DriveCheck
import co.immanuel.arkcleanup.core.DriveRec
import co.immanuel.arkcleanup.core.Drives
import co.immanuel.arkcleanup.core.FileSources
import co.immanuel.arkcleanup.core.FolderDest
import co.immanuel.arkcleanup.core.MoveCore
import co.immanuel.arkcleanup.core.MovedList
import co.immanuel.arkcleanup.core.OwnFolders
import co.immanuel.arkcleanup.core.RoomResult
import co.immanuel.arkcleanup.core.human
import co.immanuel.arkcleanup.core.isoOf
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
import java.time.ZoneId
import java.util.Random
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicBoolean

/**
 * The Back up by itself screen and its card, without a screen (move-spec/SPEC.md "The screen in every app", and "What
 * every port tests › Third round": the answer and its button for each code, the list of everyone, a name shown as text,
 * and on Android a reminder posted once for a late backup and not again within a week). Every tap goes through
 * core/BackupView.kt's BackupDesk to the real engine, with a folder as the drive; the phone's side (the schedule and the
 * runs, data/MoveRunner.kt on a phone) is a BackupHands that records what it was asked.
 */
class BackupScreenTest {
    @get:Rule val tmp = TemporaryFolder()

    private val device = "Test phone"
    private val day = MoveCore.DAY_MS
    private val defaults = listOf("DCIM", "Pictures", "Movies")
    private lateinit var phone: File
    private lateinit var drive: File
    private lateinit var state: File
    private lateinit var driveId: String
    private var clock = 0L            // added to the real time
    private val charging = MoveCore.Auto(charging = true, battery = 80, online = true)
    private val onBattery = MoveCore.Auto(charging = false, battery = 80, online = true)
    private var conditions = charging

    @Before fun setUp() {
        phone = tmp.newFolder("phone")
        drive = tmp.newFolder("drive")
        state = tmp.newFolder("state")
        for (f in defaults) File(phone, f).mkdirs()
        // What the drive picker's check leaves behind: the drive, checked and remembered.
        driveId = DriveCheck.check(FolderDest(drive), device, measure = false).id
        Drives(File(state, "drives.json")).remember(DriveRec(id = driveId, kind = "folder", label = "Test drive", path = drive.path))
    }

    private fun nowMs() = System.currentTimeMillis() + clock

    private fun backup(dest: (DriveRec) -> Dest = { FolderDest(File(it.path)) }) =
        Backup(state, FileSources, dest, Drives(File(state, "drives.json")), MovedList(File(state, "moved.json")), { device },
            { File(it).relativeTo(phone).path }, conditions = { conditions }, now = ::nowMs, defaultFolders = { defaults.map { File(phone, it).path } },
            saveEveryMs = 0, tops = { listOf(phone.path, drive.path) }, zone = { ZoneId.of("UTC") }, hour24 = { true })

    /** The phone's side, as data/MoveRunner.kt is on a phone: the schedule and the runs, recorded instead of done. */
    private class Hands(override val backup: Backup, private val top: File, private val device: String) : BackupHands {
        /** The schedule set afresh (BackupWork.sync), the first run queued with it, everything stopped (BackupWork.off). */
        var resyncs = 0; var firsts = 0; var offs = 0
        /** Back up now, and a run by itself as soon as its conditions hold. */
        var now = 0; var soon = 0
        override fun backupChanged(change: (BackupSettings) -> Unit) {
            val wasOn = backup.store.load().on
            val first = backup.configure(change)
            if (wasOn && !backup.store.load().on) offs++ else { resyncs++; if (first) firsts++ }
        }
        override fun backUpNow() { now++ }
        override fun backUpSoon() { soon++ }
        override fun backupCheck(): Boolean = backup.startCheck()
        override fun makeRoomNow(): RoomResult = backup.makeRoomNow()
        override fun phoneTopPath(): String = top.path
        override fun shownFolder(path: String): String = File(path).relativeTo(top).path
        override fun deviceName(): String = device
    }

    private fun hands(b: Backup = backup()) = Hands(b, phone, device)
    private fun rec(): DriveRec = Drives(File(state, "drives.json")).get(driveId)!!

    /** A photo made an hour ago, as the test's clock has it. */
    private fun photo(name: String, bytes: Int = 4000): File {
        val f = File(phone, name)
        f.parentFile!!.mkdirs()
        f.writeBytes(ByteArray(bytes).also { Random(name.hashCode().toLong()).nextBytes(it) })
        f.setLastModified(nowMs() - MoveCore.AUTO_EVERY * 1000)
        return f
    }

    // ---------------------------------------------------------------------------------------------- setting it up

    @Test fun `set up is one choice - the answer's button opens the picker, and the drive that passed its check turns it on`() {
        val h = hands()
        val desk = BackupDesk(h)
        var a = BackupView.answer(desk.status())
        assertEquals(listOf("off", "Not backed up yet", "Set up backup", "quiet"), listOf(a.code, a.headline, a.button, a.tone))
        assertEquals(BackupView.Press.CHOOSE_DRIVE, a.press)
        assertEquals(BackupDesk.Next.ChooseDrive(thenOn = true), desk.press())
        assertEquals("nothing changes before a drive is chosen", 0, h.resyncs)

        assertEquals(BackupDesk.Next.TurnedOn, desk.driveChosen(rec(), thenOn = true))
        val s = desk.settings()
        assertEquals(listOf<Any>(true, driveId, "memories"), listOf(s.on, s.driveId, s.kinds))
        assertEquals("on with what is ticked: the default folders", defaults.map { File(phone, it).path }, s.folders)
        assertEquals("the first run is queued at once", 1, h.firsts)
        a = BackupView.answer(desk.status())
        assertEquals(listOf("first", "The first backup is not finished yet", "", "going"), listOf(a.code, a.headline, a.button, a.tone))
        assertEquals("already on: no second first run, and no question about notifications", BackupDesk.Next.Done, desk.driveChosen(rec(), thenOn = true))
        assertEquals(1, h.firsts)
    }

    @Test fun `a drive ARK Cleanup does not know changes nothing`() {
        val h = hands()
        val desk = BackupDesk(h)
        assertEquals(BackupDesk.Next.Done, desk.driveChosen(DriveRec(id = "elsewhere", kind = "folder", label = "Other", path = drive.path), thenOn = true))
        assertEquals(BackupDesk.Next.Done, desk.driveChosen(DriveRec(kind = "folder", label = "Unchecked", path = drive.path), thenOn = true))
        assertFalse(desk.settings().on)
        assertEquals(0, h.resyncs + h.now)
    }

    @Test fun `the switch - on with no drive opens the picker, off stops everything, and on again needs no picker`() {
        val h = hands()
        val desk = BackupDesk(h)
        assertEquals(BackupDesk.Next.ChooseDrive(thenOn = true), desk.switch(true))
        assertFalse(desk.settings().on)
        desk.driveChosen(rec())                                                     // Where › Choose a drive, while it is off: the drive only
        assertEquals(listOf<Any>(false, driveId, 0), listOf(desk.settings().on, desk.settings().driveId, h.firsts))
        assertEquals("Where shows the drive (and Change)", rec(), desk.status().drive)
        assertEquals(BackupDesk.Next.TurnedOn, desk.switch(true))
        assertEquals(1, h.firsts)
        assertEquals(BackupDesk.Next.Done, desk.switch(true))
        assertEquals(BackupDesk.Next.Done, desk.switch(false))
        assertEquals(listOf(false, true), listOf(desk.settings().on, h.offs == 1))
        assertNull("off: nothing is scheduled", BackupPlan.of(desk.settings(), rec()))
        // Set up backup with the drive already chosen simply switches it on again.
        val a = BackupView.answer(desk.status())
        assertEquals("Set up backup" to BackupView.Press.TURN_ON, a.button to a.press)
        assertEquals(BackupDesk.Next.TurnedOn, desk.press())
        assertTrue(desk.settings().on)
        assertEquals(2, h.firsts)
    }

    // ---------------------------------------------------------------------------------------------- what and when

    @Test fun `at least one folder stays ticked, and photos only with a folder of papers is pointed out`() {
        val desk = BackupDesk(hands())
        File(phone, "Documents").mkdirs()
        val rows = desk.folders()
        assertEquals(listOf("DCIM", "Pictures", "Movies", "Documents"), rows.map { it.shown })
        assertEquals(listOf(true, true, true, false), rows.map { it.on })
        assertTrue(rows.none { it.added })
        val docs = File(phone, "Documents").path
        assertEquals("", desk.tick(docs, true))
        for (f in defaults) assertEquals("", desk.tick(File(phone, f).path, false))
        assertEquals(BackupView.KEEP_ONE, desk.tick(docs, false))
        assertEquals("Keep at least one folder ticked.", BackupView.KEEP_ONE)
        assertEquals("the last one stayed ticked", listOf(docs), desk.settings().folders)
        assertTrue("its papers are not being copied: the kinds hint", desk.status().mixed)
        desk.kinds("all")
        assertEquals("all", desk.settings().kinds)
        assertFalse(desk.status().mixed)
        desk.kinds("everything")
        assertEquals("a kind there is none of changes nothing", "all", desk.settings().kinds)
    }

    @Test fun `kinds, ticks and make room's choice leave the schedule alone, the When switches set it afresh`() {
        val h = hands()
        val desk = BackupDesk(h)
        desk.driveChosen(rec(), thenOn = true)
        val before = h.resyncs
        desk.kinds("all")
        desk.tick(File(phone, "DCIM").path, false)
        desk.room("age")
        assertEquals("what is queued stays queued", before, h.resyncs)
        assertEquals("age", desk.settings().room)
        desk.room("sometimes")
        assertEquals("age", desk.settings().room)
        desk.onBattery(true)
        desk.onMetered(true)
        assertEquals(before + 2, h.resyncs)
        val s = desk.settings()
        assertTrue(s.onBattery && s.onMetered)
        assertEquals(BackupPlan(charging = false, network = "none", unmetered = false), BackupPlan.of(s, rec()))
        assertEquals(listOf("never", "age", "tight", "moved"), BackupView.ROOM_CHOICES.map { it.first })
    }

    @Test fun `what Android waits for - the charger, and the network the drive needs`() {
        val s = BackupSettings(JSONObject())
        val usb = DriveRec(id = "x", kind = "folder", label = "USB")
        assertNull("off: nothing is scheduled", BackupPlan.of(s, usb))
        s.on = true
        assertNull("no drive chosen: nothing is scheduled", BackupPlan.of(s, usb))
        s.driveId = "x"
        assertEquals(BackupPlan(true, "none", true), BackupPlan.of(s, usb))
        assertEquals(BackupPlan(true, "home", true), BackupPlan.of(s, DriveRec(id = "x", kind = "smb", label = "Router")))
        assertEquals(BackupPlan(true, "home", true), BackupPlan.of(s, DriveRec(id = "x", kind = "ftp", label = "Router")))
        assertEquals(BackupPlan(true, "internet", true), BackupPlan.of(s, DriveRec(id = "x", kind = "ftp", label = "Far", beyond = true)))
        assertEquals(BackupPlan(true, "internet", true), BackupPlan.of(s, DriveRec(id = "x", kind = "onedrive", label = "OneDrive")))
        s.onBattery = true
        s.onMetered = true
        assertEquals(BackupPlan(false, "home", false), BackupPlan.of(s, DriveRec(id = "x", kind = "smb", label = "Router")))
        assertEquals(BackupPlan(false, "internet", false), BackupPlan.of(s, DriveRec(id = "x", kind = "dropbox", label = "Dropbox")))
    }

    @Test fun `a folder of your own - picked, named and added, then changed and removed`() {
        val h = hands()
        val desk = BackupDesk(h)
        val trips = File(phone, "Trips/2026").apply { mkdirs() }
        val (m, said) = desk.picked(trips.path)
        assertEquals("", said)
        assertNotNull(m)
        assertEquals(listOf<Any>(trips.path, "Trips/2026", "Trips/2026", false), listOf(m!!.path, m.shown, m.target, m.change))
        assertEquals("no drive chosen yet: Add only saves", BackupView.ADD, desk.mapButton(m))
        assertEquals("the drive › ARK Cleanup › Test phone › Trips › 2026", desk.where(m.target))
        assertEquals("the drive › ARK Cleanup › Test phone › …", desk.where(" "))
        assertEquals("", desk.save(m, "Trips"))
        assertEquals(0, h.now)
        val row = desk.folders().single { it.added }
        assertEquals(listOf<Any>("Trips/2026 → Trips", true, true), listOf(row.text, row.on, row.here))
        assertTrue("ticked at once", trips.path in desk.settings().folders)
        assertEquals("That folder is already in the list.", desk.picked(trips.path).second)

        desk.driveChosen(rec())
        val work = File(phone, "Work").apply { mkdirs() }
        val w = desk.picked(work.path).first!!
        assertEquals(BackupView.ADD_AND_RUN, desk.mapButton(w))
        assertEquals("Test drive › ARK Cleanup › Test phone › Work", desk.where(w.target))
        assertEquals("Trips/2026 already goes to Trips. Choose another name.", desk.save(w, "trips"))
        assertEquals("Type the name of a folder on Test drive.", desk.save(w, " / "))
        assertEquals("ARK Cleanup is the name of its own folder there. Choose another name.", desk.save(w, "ARK Cleanup"))
        assertEquals(0, h.now)
        assertEquals("", desk.save(w, "Work"))
        assertEquals("Add and back up now: Back up now has started", 1, h.now)

        val change = desk.mapOf(desk.folders().single { it.path == work.path })
        assertEquals(listOf<Any>(true, "Work", BackupView.SAVE), listOf(change.change, change.target, desk.mapButton(change)))
        assertEquals("Files already on Test drive stay where they are. New ones go to the new folder.", BackupView.staysNote(rec().label))
        assertEquals("", desk.save(change, "Office"))
        assertEquals("Office", desk.folders().single { it.path == work.path }.target)
        assertEquals("a change starts nothing", 1, h.now)

        assertEquals("Stop backing up Work? What is already on Test drive stays there.", BackupView.stopFolder("Work", rec().label))
        desk.remove(work.path)
        assertTrue(desk.folders().none { it.path == work.path })
        assertFalse(work.path in desk.settings().folders)

        trips.deleteRecursively()
        assertFalse("its disk is not there just now", desk.folders().single { it.added }.here)
        assertEquals("Not on this phone just now", BackupView.NOT_HERE)
    }

    @Test fun `a folder is refused in the shared words`() {
        val desk = BackupDesk(hands())
        desk.driveChosen(rec())
        assertEquals("ARK Cleanup does not back up the folders of Android or of your apps.", desk.picked(File(phone, "Android/data/x").apply { mkdirs() }.path).second)
        assertEquals("That folder holds too much to back up as one. Choose a folder inside it.", desk.picked(phone.path).second)
        assertEquals("That folder is already in the list.", desk.picked(File(phone, "DCIM").path).second)
        assertEquals("That folder is on Test drive, where the backup goes.", desk.picked(File(drive, "photos").apply { mkdirs() }.path).second)
        assertEquals("ARK Cleanup does not back up hidden folders, links or app packages.", desk.picked(File(phone, ".secret").apply { mkdirs() }.path).second)
        assertEquals("a folder Android's window gave no path for", OwnFolders.text("system", "Test drive"), desk.picked(null).second)
        assertTrue(desk.settings().added.isEmpty())
    }

    @Test fun `the WhatsApp folders are offered when they are there, never added unasked, and Add backs them up`() {
        val h = hands()
        val desk = BackupDesk(h)
        assertTrue(desk.chatOffers().isEmpty())
        val media = File(phone, "Android/media/com.whatsapp/WhatsApp/Media").apply { mkdirs() }
        val offers = desk.chatOffers()
        assertEquals(listOf("WhatsApp photos and videos"), offers.map { it.label })
        assertEquals(media.path to "WhatsApp", offers[0].path to offers[0].target)
        assertTrue("nothing is added unasked", desk.settings().added.isEmpty())
        assertEquals("", desk.addChat(offers[0]))
        assertEquals("a run by itself as soon as its conditions hold", 1, h.soon)
        assertEquals(AddedFolder(media.path, "WhatsApp"), desk.settings().added.single())
        assertTrue(media.path in desk.settings().folders)
        assertTrue("in the list now: no longer offered", desk.chatOffers().isEmpty())
        File(phone, "Android/media/com.whatsapp.w4b/WhatsApp Business/Media").mkdirs()
        assertEquals(listOf("WhatsApp Business photos and videos" to "WhatsApp Business"), desk.chatOffers().map { it.label to it.target })
    }

    // ---------------------------------------------------------------------------------------------- the answer and the card

    /** A status with the engine's own words for `code` (MoveCore.healthWords). */
    private fun said(code: String, wait: String = "", busy: Boolean = false, drive: DriveRec? = null): BackupStatus {
        val w = MoveCore.healthWords(code, MoveCore.Facts(device = "phone", drive = "Test drive", days = 8, waiting = 2, safe = 10, whenSaid = "today at 7:42",
            wait = wait, damaged = 1, cannot = 1))
        return BackupStatus(false, 0, 0, wait, 10, 2, 0, on = code != "off", drive = drive, busy = busy, health = code, headline = w.headline, sentence = w.sentence, button = w.button)
    }

    @Test fun `the answer and its button for every code`() {
        val usb = DriveRec(id = "d", kind = "folder", label = "Test drive")
        val cases = listOf(
            Triple(said("off"), "quiet", BackupView.Press.CHOOSE_DRIVE) to "Set up backup",       // no drive: the picker
            Triple(said("off", drive = usb), "quiet", BackupView.Press.TURN_ON) to "Set up backup",
            Triple(said("safe", drive = usb), "good", BackupView.Press.NONE) to "",
            Triple(said("waiting", drive = usb), "going", BackupView.Press.NONE) to "",
            Triple(said("first", drive = usb), "going", BackupView.Press.NONE) to "",
            Triple(said("working", busy = true, drive = usb), "going", BackupView.Press.NONE) to "",
            Triple(said("late", drive = usb), "warn", BackupView.Press.BACK_UP_NOW) to "Back up now",
            Triple(said("act", "sign_in", drive = usb), "warn", BackupView.Press.SIGN_IN) to "Sign in",
            Triple(said("act", "full", drive = usb), "warn", BackupView.Press.NONE) to "",
            Triple(said("cannot", drive = usb), "warn", BackupView.Press.NONE) to "",
            Triple(said("damaged", drive = usb), "bad", BackupView.Press.OK) to "OK",
        )
        for ((c, button) in cases) {
            val (s, tone, press) = c
            val a = BackupView.answer(s)
            val what = s.health + "/" + s.wait
            assertEquals(what, listOf(tone, press, button), listOf(a.tone, a.press, a.button))
            assertEquals(what, s.headline, a.headline)
            assertTrue(what, a.headline.isNotEmpty())
            val card = BackupView.card(s)
            assertEquals("the card: the same answer and the same button", listOf("Back up by itself", a.headline, a.sentence, a.button, a.tone),
                listOf(card.title, card.answer.headline, card.answer.sentence, card.answer.button, card.answer.tone))
        }
        // A button nothing stands behind is not shown.
        assertEquals("", BackupView.answer(BackupStatus(false, 0, 0, "full", 0, 0, 0, health = "act", headline = "x", button = "Sign in")).button)
    }

    @Test fun `while a run, a check or make room works, the answer shows how far and its button is not for pressing`() {
        val run = BackupView.answer(BackupStatus(true, 3, 12, "", 0, 0, 0, health = "late", headline = "h", button = "Back up now", busy = true))
        assertFalse(run.enabled)
        assertEquals(0.25f, run.fraction!!, 0.001f)
        val check = BackupView.answer(BackupStatus(false, 0, 0, "", 0, 0, 0, health = "working", busy = true, checking = true, checkDone = 1, checkTotal = 4))
        assertEquals(0.25f, check.fraction!!, 0.001f)
        val room = BackupView.answer(BackupStatus(false, 0, 0, "", 0, 0, 0, rooming = true, roomDone = 3, roomTotal = 4, health = "working", busy = true))
        assertEquals(0.75f, room.fraction!!, 0.001f)
        assertNull("not counted yet", BackupView.answer(BackupStatus(false, 0, 0, "", 0, 0, 0, health = "working", busy = true)).fraction)
        assertNull(BackupView.answer(BackupStatus(false, 0, 0, "", 0, 0, 0, health = "safe")).fraction)
    }

    @Test fun `OK clears damaged and lost, Sign in leads to the drive's sign-in and a run, Back up now runs`() {
        val h = hands()
        val desk = BackupDesk(h)
        desk.driveChosen(rec(), thenOn = true)
        photo("Pictures/a.jpg")
        assertEquals(1, h.backup.turn("first").copied)
        h.backup.store.change { it.damaged = 2; it.lost = 1; it.lostNames = listOf("a.jpg") }
        var a = BackupView.answer(desk.status())
        assertEquals(listOf("damaged", "OK", "bad"), listOf(a.code, a.button, a.tone))
        assertEquals(BackupDesk.Next.Done, desk.press())
        val s = desk.settings()
        assertEquals(listOf<Any>(0, 0, emptyList<String>()), listOf(s.damaged, s.lost, s.lostNames))

        h.backup.store.change { it.wait = "sign_in" }
        a = BackupView.answer(desk.status())
        assertEquals(listOf("act", "Sign in", "warn"), listOf(a.code, a.button, a.tone))
        assertEquals(BackupDesk.Next.SignIn(rec()), desk.press())
        assertEquals("signed in, the same drive: a run follows", BackupDesk.Next.Done, desk.driveChosen(rec(), thenRun = true))
        assertEquals(1, h.now)
        assertEquals(driveId, desk.settings().driveId)

        h.backup.store.change { it.wait = "" }
        conditions = onBattery
        clock += 8 * day
        h.backup.turn("periodic")
        a = BackupView.answer(desk.status())
        assertEquals(listOf("late", "Back up now", "warn"), listOf(a.code, a.button, a.tone))
        assertEquals(BackupDesk.Next.Done, desk.press())
        assertEquals(2, h.now)
    }

    // ---------------------------------------------------------------------------------------------- everyone, and text from a drive

    @Test fun `everyone on the drive, this phone first, and a name from the drive is shown as text`() {
        val h = hands()
        val desk = BackupDesk(h)
        desk.driveChosen(rec(), thenOn = true)
        assertTrue("hidden until a run has reached the drive", BackupView.everyone(desk.status()).isEmpty())
        photo("Pictures/a.jpg")
        h.backup.turn("first")
        val root = File(drive, MoveCore.ROOT)
        fun status(vararg kv: Pair<String, Any>) = JSONObject().put("app", "ARK Cleanup").put("v", 1).apply { kv.forEach { put(it.first, it.second) } }.toString()
        val nowS = nowMs() / 1000
        val rows = mapOf(
            "Home PC" to status("device" to "HOME-PC", "system" to "Windows", "files" to 880, "bytes" to 9_000_000L, "lastOk" to isoOf(nowS - 23 * MoveCore.DAY_S)),
            "Mum" to status("device" to "<b>Mum</b>\u202Egnp.exe", "files" to 3, "lastOk" to isoOf(nowS - 3600)),
            "Old phone" to null,
        )
        for ((folder, text) in rows) {
            File(root, folder).mkdirs()
            if (text != null) File(root, "$folder/" + MoveCore.STATUS).writeText(text)
        }
        clock += MoveCore.AUTO_EVERY * 1000
        h.backup.turn("periodic")
        val st = desk.status()
        val people = BackupView.everyone(st)
        assertEquals("Everyone on Test drive", st.familyTitle)
        assertEquals(4, people.size)
        assertTrue(people[0].own)
        assertTrue(people[0].text, people[0].text.startsWith("Test phone (this phone) · 1 file · "))
        assertEquals("good", people[0].tone)
        val byText = people.drop(1).associateBy { it.text.substringBefore(" · ") }
        assertEquals("late", byText.getValue("HOME-PC").tone)
        assertEquals("unknown", byText.getValue("Old phone").tone)
        assertEquals("Old phone · no backup date yet", byText.getValue("Old phone").text)
        val mum = byText.getValue("<b>Mum</b>gnp.exe")
        assertTrue("markup stays the letters it is, and the mark that turns the reading direction is gone", mum.text.startsWith("<b>Mum</b>gnp.exe · 3 files · "))
        assertEquals("good", mum.tone)
        assertTrue(st.familyNote, st.familyNote.startsWith("As of today at "))
    }

    @Test fun `plain text - one line, no reading-direction marks, a sane length, markup as letters`() {
        assertEquals("a b c d", BackupView.plain("a\nb\tc\u0000d"))
        assertEquals("abcd", BackupView.plain("a\u202Eb\u2066c\u200Fd"))
        assertEquals("<script>alert(1)</script>", BackupView.plain("<script>alert(1)</script>"))
        assertEquals("x".repeat(10) + "…", BackupView.plain("x".repeat(50), 10))
        assertEquals("a pair of surrogates is never cut in half", "x".repeat(9) + "…", BackupView.plain("x".repeat(9) + "😀yyy", 10))
        assertEquals("", BackupView.plain(null))
        assertEquals("Mum’s · 3 files · " + human(3000) + " · from this phone", BackupView.restoreRow("Mum’s", 3, 3000, own = true))
        assertEquals("A B · 1 file · " + human(5), BackupView.restoreRow("A\nB", 1, 5))
    }

    // ---------------------------------------------------------------------------------------------- the buttons

    /** A folder destination whose reads wait for the test. */
    private class Slow(private val inner: FolderDest, private val onRead: () -> Unit) : Dest by inner {
        override fun read(rel: String, offset: Long): InputStream { onRead(); return inner.read(rel, offset) }
    }

    @Test fun `check my backup - a tap during a check gets the busy words, the check carries on and then says what it found`() {
        val inside = CountDownLatch(1)
        val go = CountDownLatch(1)
        val hold = AtomicBoolean(false)
        val h = hands(backup { rec -> Slow(FolderDest(File(rec.path))) { if (hold.get()) { inside.countDown(); go.await(20, TimeUnit.SECONDS) } } })
        val desk = BackupDesk(h)
        desk.driveChosen(rec(), thenOn = true)
        photo("Pictures/a.jpg")
        assertEquals(1, h.backup.turn("first").copied)
        clock += 31 * day                                                           // past the copies' rest: they are read back
        hold.set(true)
        try {
            assertEquals("", desk.check())
            assertTrue(inside.await(20, TimeUnit.SECONDS))
            val st = desk.status()
            assertTrue(st.checking)
            assertEquals("while it checks, the line under the buttons is empty", "", BackupView.checkLine(st).first)
            assertEquals(BackupView.CHECK_BUSY, desk.check())
            assertEquals("ARK Cleanup is busy with the backup; try again in a moment.", BackupView.CHECK_BUSY)
            val a = BackupView.answer(desk.status())
            assertEquals(listOf("working", "Checking your backup", "going"), listOf(a.code, a.headline, a.tone))
            assertTrue("that check is still the one at work", desk.status().checking)
        } finally {
            hold.set(false)
            go.countDown()
        }
        val found = h.backup.waitCheck(20_000)
        assertNotNull(found)
        assertEquals("", found!!.error)
        val (line, bad) = BackupView.checkLine(desk.status())
        assertEquals(found.text, line)
        assertTrue(line, line.isNotEmpty())
        assertFalse(bad)
    }

    @Test fun `make room now says what it would free, asks once, frees it, and says why it could not`() {
        val h = hands()
        val desk = BackupDesk(h)
        desk.driveChosen(rec(), thenOn = true)
        assertNull("nothing on the drive yet: no button", desk.roomOffer())
        val a = photo("DCIM/a.jpg", 1000)
        val c = photo("Pictures/c.png", 2000)
        assertEquals(2, h.backup.turn("first").copied)
        val offer = desk.roomOffer()
        assertNotNull(offer)
        assertEquals(2 to 3000L, offer!!.files to offer.bytes)
        assertEquals("Make room now (" + human(3000) + ")", offer.button)
        assertEquals("Remove 2 files (" + human(3000) + ") from this phone? Each one is safe on Test drive, and ARK Cleanup checks its copy again first. " +
            "You can bring any of them back.", offer.question)
        assertEquals("Made " + human(3000) + " of room. Those files are safe on Test drive." to 2, desk.roomNow())
        assertFalse(a.exists() || c.exists())
        assertNull("nothing more to remove: no button", desk.roomOffer())
        assertEquals(BackupView.ROOM_NOTHING to 0, desk.roomNow())
        h.backupChanged { it.on = false; it.driveId = "" }
        assertEquals("Could not make room: choose a drive first." to 0, desk.roomNow())
    }

    // ---------------------------------------------------------------------------------------------- the reminder and the question before it

    @Test fun `a reminder is posted once for a late backup, not again within a week, and taken down when it is not needed`() {
        val h = hands()
        val desk = BackupDesk(h)
        desk.driveChosen(rec(), thenOn = true)
        photo("Pictures/a.jpg")
        assertEquals(1, h.backup.turn("first").copied)
        val posted = ArrayList<Pair<String, String>>()
        var down = 0
        fun look(allowed: Boolean = true) = BackupReminder.look(h.backup, allowed, { title, text -> posted.add(title to text) }, { down++ })
        assertFalse(look())
        assertEquals("safe: nothing to say, and nothing left up", 1, down)
        conditions = onBattery
        clock += 8 * day
        h.backup.turn("periodic")
        assertTrue(desk.status().needsPerson)
        assertFalse("notifications declined: nothing posted", look(allowed = false))
        assertEquals("and nothing noted, so the person can still be told later", 0L, h.backup.store.load().nudged)
        assertTrue(look())
        assertEquals(listOf("Not backed up for 8 days" to "Waiting for the charger. Anything new since then is only on this phone."), posted)
        assertFalse("not again at once", look())
        clock += 6 * day
        assertFalse("nor six days later", look())
        clock += day
        assertTrue("a week later, once more", look())
        assertEquals(2, posted.size)
        assertEquals("the title is the answer's headline", BackupView.answer(desk.status()).headline, posted[1].first)
        conditions = charging
        h.backup.turn("periodic")
        assertFalse(desk.status().needsPerson)
        val downs = down
        assertFalse(look())
        assertEquals("the answer no longer needs the person: the reminder comes down", downs + 1, down)
        assertEquals(2, posted.size)
    }

    @Test fun `notifications are asked for once, on Android 13 and later, while they are not allowed`() {
        assertFalse("Android 12 and earlier need no question", BackupView.askNotifications(32, allowed = false, askedBefore = false))
        assertTrue(BackupView.askNotifications(33, allowed = false, askedBefore = false))
        assertFalse("already allowed", BackupView.askNotifications(34, allowed = true, askedBefore = false))
        assertFalse("asked before: never again, whatever the answer was", BackupView.askNotifications(36, allowed = false, askedBefore = true))
        assertEquals("Allow notifications, so ARK Cleanup can tell you when the backup needs you.", BackupView.NOTIFY_ASK)
        assertEquals(listOf("Allow", "Not now"), listOf(BackupView.ALLOW, BackupView.NOT_NOW))
    }
}
