package co.immanuel.arkcleanup

import co.immanuel.arkcleanup.core.Backup
import co.immanuel.arkcleanup.core.Dest
import co.immanuel.arkcleanup.core.DriveCheck
import co.immanuel.arkcleanup.core.DriveRec
import co.immanuel.arkcleanup.core.Drives
import co.immanuel.arkcleanup.core.FileFolder
import co.immanuel.arkcleanup.core.FileSources
import co.immanuel.arkcleanup.core.MoveCore
import co.immanuel.arkcleanup.core.MovedList
import co.immanuel.arkcleanup.core.Mover
import co.immanuel.arkcleanup.core.NotHome
import co.immanuel.arkcleanup.core.Picked
import co.immanuel.arkcleanup.core.Reasons
import co.immanuel.arkcleanup.core.Restore
import co.immanuel.arkcleanup.core.SignIn
import co.immanuel.arkcleanup.core.sha256
import co.immanuel.arkcleanup.net.CloudAuth
import co.immanuel.arkcleanup.net.CloudEndpoints
import co.immanuel.arkcleanup.net.CloudHttp
import co.immanuel.arkcleanup.net.CloudSession
import co.immanuel.arkcleanup.net.DropboxDest
import co.immanuel.arkcleanup.net.OneDriveDest
import org.json.JSONObject
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Assert.fail
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import java.io.File
import java.util.Random

/**
 * OneDrive and Dropbox against a fake of their APIs on this computer (move-spec/SPEC.md "What every port tests"):
 * the sign-in and its refresh, an upload cut and carried on, the check by the cloud's own hash, rename, download.
 * A real sign-in to either cloud has not been run from here.
 */
class CloudTest {
    @get:Rule val tmp = TemporaryFolder()
    private val device = "Test Phone"
    private val chunk = MoveCore.CHUNK
    private val open = ArrayList<FakeCloud>()

    @After fun closeAll() { open.forEach { it.close() } }

    inner class Cloud(val fake: FakeCloud) {
        val http = CloudHttp(fake.app.endpoints)
        val auth = CloudAuth(fake.app, http)
        val kept = ArrayList<String>()
        lateinit var session: CloudSession
        val kind get() = fake.app.kind

        fun signIn(): CloudSession {
            val start = auth.begin()
            val back = fake.browser(start.url)
            val t = auth.finish(start.state, start.verifier, back["state"], back["code"])
            session = CloudSession(auth, t.refresh!!) { kept.add(it) }.apply { adopt(t) }
            return session
        }

        fun dest(): Dest = if (fake is FakeOneDrive) OneDriveDest(fake.app, http, session) else DropboxDest(fake.app, http, session)
        val rec get() = DriveRec(kind = kind, label = fake.app.name)
        fun bytes(below: String): ByteArray = fake.files.getValue(below).bytes
    }

    private fun oneDrive(hashes: String = "sha256") = Cloud(FakeOneDrive().also { it.hashes = hashes; open.add(it) })
    private fun dropbox() = Cloud(FakeDropbox().also { open.add(it) })

    private fun file(root: File, name: String, size: Int, seed: Long = name.hashCode().toLong(), mtime: Long = 1_600_000_000_000L): File =
        File(root, name).apply { parentFile!!.mkdirs(); writeBytes(ByteArray(size).also { Random(seed).nextBytes(it) }); setLastModified(mtime) }

    private fun mover(c: Cloud, state: File) = Mover(state, FileSources, { c.dest() }, retryMs = listOf(30L), saveEveryMs = 0)

    private fun move(c: Cloud, m: Mover, phone: File, dir: String = "DCIM"): String {
        val folder = FileFolder(File(phone, dir))
        val plan = m.plan(folder.list().map { Picked(it.name, 2, folder, it) }, c.rec, device, { f, e -> f.file(e)?.path }, { src, _ -> File(src).relativeTo(phone).path })
        assertNull("no speed test is written to a cloud", plan.drive.speed?.takeIf { it.writeBps > 0 })
        m.begin(plan.id)
        return m.run()
    }

    // ------------------------------------------------------------------------------------------------ signing in

    private fun signIn(c: Cloud) {
        val start = c.auth.begin()
        assertTrue(start.url.startsWith(c.fake.app.endpoints.authorize + "?"))
        assertTrue("PKCE", "code_challenge=" + CloudAuth.challenge(start.verifier) in start.url)
        assertFalse("the verifier never leaves the phone before the exchange", start.verifier in start.url)
        val back = c.fake.browser(start.url)
        if (c.kind == "onedrive") assertEquals("Files.ReadWrite.AppFolder offline_access", back["scope"]) else assertEquals("offline", back["token_access_type"])
        // An answer with another `state` is dropped, and nothing is asked of the cloud.
        val before = c.fake.seen.size
        try { c.auth.finish(start.state, start.verifier, "someone-elses-state", back["code"]); fail("took a foreign state") } catch (e: SignIn) { }
        try { c.auth.finish(start.state, start.verifier, null, back["code"]); fail("took no state") } catch (e: SignIn) { }
        assertEquals(before, c.fake.seen.size)
        // The wrong verifier (another app that caught the code) gets nothing.
        val other = c.fake.browser(start.url)
        try { c.auth.finish(start.state, "x".repeat(64), other["state"], other["code"]); fail("exchanged without the verifier") } catch (e: SignIn) { }
        // The real one.
        val t = c.auth.finish(start.state, start.verifier, back["state"], back["code"])
        assertEquals(c.fake.access, t.access); assertEquals(c.fake.refresh, t.refresh)
        // A code works once.
        try { c.auth.finish(start.state, start.verifier, back["state"], back["code"]); fail("a code was used twice") } catch (e: SignIn) { }

        // Later, in a new process: only the refresh token is left. The access token is asked for, and asked for again when it runs out.
        val first = c.fake.refresh
        val s = CloudSession(c.auth, first) { c.kept.add(it) }
        c.session = s
        val d = c.dest()
        d.connect()
        val a1 = c.fake.access
        c.fake.access = "expired-at-the-cloud"               // the cloud no longer takes the access token
        assertTrue(d.free() > 0)                               // 401, a new access token, and the call again
        assertNotEquals(a1, c.fake.access)
        if (c.fake.rotates) { assertEquals("a refresh token the cloud replaces is kept", c.fake.refresh, c.kept.last()); assertNotEquals(first, c.kept.last()) }
        else assertTrue(c.kept.isEmpty())
        // Signed out at the cloud: the person is asked to sign in again, never anything else.
        c.fake.refresh = ""; c.fake.access = ""
        try { d.size("ARK Cleanup/x"); fail("still signed in") } catch (e: SignIn) { }
        try { CloudSession(c.auth, "").token(); fail("signed in with nothing") } catch (e: SignIn) { }
        assertTrue(c.fake.problems.toString(), c.fake.problems.isEmpty())
    }

    @Test fun `OneDrive sign-in with PKCE, state checked, token exchange and refresh`() = signIn(oneDrive())
    @Test fun `Dropbox sign-in with PKCE, state checked, token exchange and refresh`() = signIn(dropbox())

    @Test fun `Dropbox forget revokes the sign-in at the cloud`() {
        val c = dropbox(); c.signIn()
        assertTrue(c.auth.revoke(c.session))
        assertEquals("", c.fake.refresh)
        val o = oneDrive(); o.signIn()
        assertFalse("Microsoft offers no such call", o.auth.revoke(o.session))
    }

    @Test fun `nothing leaves for a host that is not the cloud's own`() {
        val c = oneDrive(); c.signIn()
        MiniHttp().use { stranger ->
            try { c.http.call("GET", stranger.base + "/x", mapOf("Authorization" to "Bearer " + c.session.token())); fail("left for a stranger") } catch (e: NotHome) { }
            assertTrue("not one request reached it", stranger.seen.isEmpty())
        }
        // The real clouds: an address Graph hands out must be HTTPS, and only Graph's own origin gets the sign-in.
        val real = CloudHttp(CloudEndpoints.ONEDRIVE, mayUse = { false })
        try { real.call("GET", "http://graph.microsoft.com/v1.0/me", handedOut = true); fail("plain http") } catch (e: NotHome) { }
        try { real.call("GET", "https://example.com/v1.0/me"); fail("not Microsoft") } catch (e: NotHome) { }
        assertTrue(real.isOwn("https://graph.microsoft.com/v1.0/me/drive")); assertTrue(real.isOwn("https://login.microsoftonline.com/common/oauth2/v2.0/token"))
        assertFalse(real.isOwn("https://graph.microsoft.com.evil.example/v1.0")); assertFalse(real.isOwn("https://api.dropboxapi.com/2/x"))
        val dbx = CloudHttp(CloudEndpoints.DROPBOX)
        assertTrue(dbx.isOwn("https://api.dropboxapi.com/2/files/get_metadata")); assertTrue(dbx.isOwn("https://content.dropboxapi.com/2/files/download"))
        assertFalse(dbx.isOwn("https://www.dropbox.com/x")); assertFalse(dbx.isOwn("https://graph.microsoft.com/v1.0"))
        // On mobile data without leave: nothing is sent (the drive is "gone" until Wi-Fi is back).
        try { real.call("GET", "https://graph.microsoft.com/v1.0/me/drive"); fail("used mobile data") } catch (e: co.immanuel.arkcleanup.core.DriveGone) { }
    }

    // ------------------------------------------------------------------------------------------------ a move

    private fun wholeMove(c: Cloud) {
        c.signIn()
        val phone = tmp.newFolder(); val state = tmp.newFolder()
        val big = file(phone, "DCIM/Camera/film.mp4", chunk * 2 + 12345, mtime = 1_650_000_000_000L)
        val small = file(phone, "DCIM/a ü 日本.jpg", 7000)
        val empty = file(phone, "DCIM/empty.jpg", 0)
        val exact = file(phone, "DCIM/exact.mp4", OneDriveDest.PIECE)
        val want = listOf(big, small, empty, exact).associate { "/$device/" + it.relativeTo(phone).path to sha256(it.readBytes()) }
        val m = mover(c, state)
        assertEquals("done", move(c, m, phone))
        val st = m.state()!!
        assertEquals(4, st.moved); assertEquals(0, st.stayed)
        for ((path, h) in want) assertEquals(path, h, sha256(c.bytes(path)))
        for (f in listOf(big, small, empty, exact)) assertFalse(f.path, f.exists())
        assertTrue("no part file is left", c.fake.files.keys.none { it.endsWith(MoveCore.PART_SUFFIX) })
        assertTrue("the marker and the index are in the app folder itself", c.fake.files.containsKey("/.ark-destination") && c.fake.files.containsKey("/$device/.ark-index.json"))
        assertTrue("the file keeps its date", c.fake.files.getValue("/$device/DCIM/Camera/film.mp4").mtime.startsWith("2022-04-15T05:20:00"))
        val idx = JSONObject(c.bytes("/$device/.ark-index.json").toString(Charsets.UTF_8)).getJSONArray("files")
        assertEquals(4, idx.length())
        for (i in 0 until 4) assertEquals(setOf("remote", "source", "size", "mtime", "sha256", "moved"), idx.getJSONObject(i).keys().asSequence().toSet())
        // The copies were checked by the cloud's hash, not read back: the only downloads are the marker and the index.
        assertTrue(c.fake.seen.count { it.contains("/dl/") || it.endsWith("files/download") } <= 4)
        assertTrue(c.fake.problems.toString(), c.fake.problems.isEmpty())

        // Rename and download, with a range (Bring back and Bring everything back use them).
        val d = c.dest().apply { connect() }
        assertEquals(st.drive.id, DriveCheck.readMarker(d))
        val bytes = c.bytes("/$device/DCIM/Camera/film.mp4")
        assertEquals(sha256(bytes), sha256(d.read("ARK Cleanup/$device/DCIM/Camera/film.mp4", 0).use { it.readBytes() }))
        assertEquals(sha256(bytes.copyOfRange(chunk + 5, bytes.size)), sha256(d.read("ARK Cleanup/$device/DCIM/Camera/film.mp4", chunk + 5L).use { it.readBytes() }))
        d.rename("ARK Cleanup/$device/DCIM/exact.mp4", "ARK Cleanup/$device/DCIM/renamed.mp4")
        assertEquals(-1L, d.size("ARK Cleanup/$device/DCIM/exact.mp4")); assertEquals(OneDriveDest.PIECE.toLong(), d.size("ARK Cleanup/$device/DCIM/renamed.mp4"))
        try { d.rename("ARK Cleanup/$device/DCIM/renamed.mp4", "ARK Cleanup/$device/DCIM/empty.jpg"); fail("renamed over a file") } catch (e: co.immanuel.arkcleanup.core.Refused) { }
        d.rename("ARK Cleanup/$device/DCIM/renamed.mp4", "ARK Cleanup/$device/DCIM/exact.mp4")
        assertEquals(listOf(device), d.listDirs("ARK Cleanup")); assertEquals(listOf("Camera"), d.listDirs("ARK Cleanup/$device/DCIM"))
        assertTrue(d.free() > 0)
        d.delete("ARK Cleanup/nothing-there")                     // deleting what is not there is not an error
        assertNull(d.readText("ARK Cleanup/nothing-there"))

        // Bring back one file from the Moved list, then everything into a new phone.
        val rec = m.moved.all().first { it.name == "film.mp4" }
        val back = m.bringBack(rec.id, c.dest(), tmp.newFolder(), { Long.MAX_VALUE })
        assertEquals(want.getValue("/$device/DCIM/Camera/film.mp4"), sha256(back.readBytes())); assertEquals(1_650_000_000_000L, back.lastModified())
        val fresh = tmp.newFolder()
        val d2 = c.dest().apply { connect() }
        val folder = Restore.list(d2, device).single()
        assertEquals(4, folder.files)
        val r = Restore.run(d2, folder, fresh, { Long.MAX_VALUE })
        assertEquals(4, r.brought); assertEquals(0, r.failed)
        assertEquals(want.values.toSet(), fresh.walk().filter { it.isFile }.map { sha256(it.readBytes()) }.toSet())
        assertTrue(c.fake.problems.toString(), c.fake.problems.isEmpty())
    }

    @Test fun `OneDrive - a whole move, checked by sha256Hash, then rename, download and bring back`() = wholeMove(oneDrive())
    @Test fun `OneDrive - a whole move, checked by quickXorHash where that is all it gives`() = wholeMove(oneDrive("quickxor"))
    @Test fun `OneDrive - a whole move, read back and compared when it gives no hash at all`() {
        val c = oneDrive("none"); c.signIn()
        val phone = tmp.newFolder()
        val a = file(phone, "DCIM/a.mp4", chunk + 77)
        val h = sha256(a.readBytes())
        assertEquals("done", move(c, mover(c, tmp.newFolder()), phone))
        assertEquals(h, sha256(c.bytes("/$device/DCIM/a.mp4"))); assertFalse(a.exists())
        assertTrue("the copy was downloaded for the check", c.fake.seen.any { it.contains("/dl/") })
    }
    @Test fun `Dropbox - a whole move, checked by content_hash, then rename, download and bring back`() = wholeMove(dropbox())

    // ------------------------------------------------------------------------------------------------ cut and carried on

    private fun cutAndResume(c: Cloud, uploadPath: String) {
        c.signIn()
        val phone = tmp.newFolder(); val state = tmp.newFolder()
        val size = chunk * 5 + 999
        val a = file(phone, "DCIM/long.mp4", size)
        val h = sha256(a.readBytes())
        // The network goes away in the middle of the third body that carries file bytes, twice.
        var bodies = 0
        var cuts = 0
        c.fake.cut = { method, target, headers ->
            val len = headers["content-length"]?.toLongOrNull() ?: 0
            if (uploadPath in target && len > 100_000 && (method == "PUT" || method == "POST") && ++bodies in setOf(3, 5)) { cuts++; len / 2 } else null
        }
        val m = mover(c, state)
        assertEquals("done", move(c, m, phone))
        assertEquals(2, cuts)
        assertEquals(h, sha256(c.bytes("/$device/DCIM/long.mp4"))); assertFalse(a.exists())
        assertEquals("one upload session, carried on, not started again", 1, c.fake.sessionsMade)
        assertEquals("no byte the cloud already held was sent again", size.toLong(), c.fake.bytesTaken)
        assertTrue(c.fake.problems.toString(), c.fake.problems.isEmpty())
    }

    @Test fun `OneDrive - an upload cut twice carries on from what OneDrive holds`() = cutAndResume(oneDrive(), "/up/")
    @Test fun `Dropbox - an upload cut twice carries on from what Dropbox holds`() = cutAndResume(dropbox(), "upload_session/append_v2")

    private fun killedAndResumed(c: Cloud) {
        c.signIn()
        val phone = tmp.newFolder(); val state = tmp.newFolder()
        val a = file(phone, "DCIM/long.mp4", chunk * 4 + 5)
        val h = sha256(a.readBytes())
        // The app is killed while the third chunk goes: a new process finds the session in the journal and carries on.
        class Killed : Error()
        var writes = 0
        val killing = { object : Dest by c.dest(), co.immanuel.arkcleanup.core.UploadSessions {
            val inner = c.dest()
            override fun connect() = inner.connect()
            override val measured get() = false
            override val wantsQuickXor get() = inner.wantsQuickXor
            override fun remoteHash(rel: String) = inner.remoteHash(rel)
            override fun sessionSize(session: String) = (inner as co.immanuel.arkcleanup.core.UploadSessions).sessionSize(session)
            override fun dropSession(session: String) = (inner as co.immanuel.arkcleanup.core.UploadSessions).dropSession(session)
            override fun openSession(rel: String, session: String, offset: Long, held: Long, size: Long, mtimeMs: Long): co.immanuel.arkcleanup.core.SessionWriter {
                val w = (inner as co.immanuel.arkcleanup.core.UploadSessions).openSession(rel, session, offset, held, size, mtimeMs)
                return object : co.immanuel.arkcleanup.core.SessionWriter by w { override fun write(b: ByteArray, off: Int, len: Int) { if (++writes == 3) throw Killed(); w.write(b, off, len) } }
            }
        } as Dest }
        val m1 = Mover(state, FileSources, { killing() }, saveEveryMs = 0)
        try { move(c, m1, phone); fail("should have been killed") } catch (e: Killed) { }
        val m2 = mover(c, state)
        val f = m2.job!!.files.single()
        assertTrue("the session is in the journal", f.session.isNotEmpty()); assertEquals(2L * chunk, f.offset)
        m2.carryOn()
        assertEquals("done", m2.run())
        assertEquals(h, sha256(c.bytes("/$device/DCIM/long.mp4"))); assertFalse(a.exists())
        assertEquals(1, c.fake.sessionsMade)
        assertEquals(chunk * 4L + 5, c.fake.bytesTaken)
    }

    @Test fun `OneDrive - an app killed mid-upload carries on with the session from the journal`() = killedAndResumed(oneDrive())
    @Test fun `Dropbox - an app killed mid-upload carries on with the session from the journal`() = killedAndResumed(dropbox())

    // ------------------------------------------------------------------------------------------------ the hash check

    private fun hashCheck(c: Cloud) {
        c.signIn()
        val phone = tmp.newFolder()
        val a = file(phone, "DCIM/a.mp4", chunk + 4000)
        val h = sha256(a.readBytes())
        // The cloud stored something else once: the file goes whole once more, and then it is right.
        c.fake.spoil = 1
        assertEquals("done", move(c, mover(c, tmp.newFolder()), phone))
        assertEquals(h, sha256(c.bytes("/$device/DCIM/a.mp4"))); assertFalse(a.exists())
        assertEquals(2, c.fake.sessionsMade)
        // It keeps storing something else: the original stays, and the bad copy is taken away.
        val b = file(phone, "DCIM/b.mp4", chunk + 5000)
        c.fake.spoil = 5
        val m = mover(c, tmp.newFolder())
        move(c, m, phone)
        assertTrue("the original is kept", b.exists())
        assertEquals(listOf(Reasons.MISMATCH), m.state()!!.reasons)
        assertTrue(c.fake.files.keys.toString(), c.fake.files.keys.none { "b.mp4" in it })
    }

    @Test fun `OneDrive - a copy whose hash differs is sent again once, and never trusted`() = hashCheck(oneDrive())
    @Test fun `OneDrive (quickXor) - a copy whose hash differs is sent again once, and never trusted`() = hashCheck(oneDrive("quickxor"))
    @Test fun `Dropbox - a copy whose hash differs is sent again once, and never trusted`() = hashCheck(dropbox())

    private fun fullCloud(c: Cloud) {
        c.signIn()
        val phone = tmp.newFolder()
        val a = file(phone, "DCIM/a.mp4", chunk + 1); val b = file(phone, "DCIM/b.jpg", 500)
        c.fake.full = true
        val m = mover(c, tmp.newFolder())
        move(c, m, phone)
        assertTrue(a.exists()); assertTrue(b.exists())
        assertEquals(listOf(Reasons.FULL), m.state()!!.reasons)
        assertTrue(c.fake.files.keys.none { it.endsWith(".mp4") || it.endsWith(".jpg") || it.endsWith(MoveCore.PART_SUFFIX) })
    }

    @Test fun `OneDrive - a full cloud stops the move cleanly`() = fullCloud(oneDrive())
    @Test fun `Dropbox - a full cloud stops the move cleanly`() = fullCloud(dropbox())

    // ------------------------------------------------------------------------------------------------ backup and make room

    private fun backupAndRoom(c: Cloud) {
        c.signIn()
        val phone = tmp.newFolder(); val state = tmp.newFolder()
        val a = file(phone, "DCIM/a.jpg", 9000); val v = file(phone, "DCIM/v.mp4", chunk + 31); val x = file(phone, "DCIM/x.jpg", 4000)
        val id = DriveCheck.check(c.dest(), device, measure = false).id
        val drives = Drives(File(state, "drives.json")).apply { remember(c.rec.copy(id = id)) }
        val b = Backup(state, FileSources, { c.dest() }, drives, MovedList(File(state, "moved.json")), { device }, { File(it).relativeTo(phone).path },
            conditions = { MoveCore.Auto(charging = true, battery = 90, online = true) }, defaultFolders = { listOf(File(phone, "DCIM").path) }, saveEveryMs = 0)
        b.store.change { it.on = true; it.driveId = id }
        val t = b.turn("periodic")
        assertEquals("", t.wait); assertEquals(3, t.copied)
        for (f in listOf(a, v, x)) { assertTrue(f.exists()); assertEquals(sha256(f.readBytes()), sha256(c.bytes("/$device/DCIM/" + f.name))) }
        val before = c.fake.seen.size
        assertEquals(0, b.turn("manual").copied)
        assertTrue("a second run sends no file", c.fake.seen.drop(before).none { "upload" in it.lowercase() && "index" !in it || "/up/" in it })
        // Make room: the cloud's own hash of each copy against the same hash of the original, worked out now.
        c.fake.files["/$device/DCIM/x.jpg"] = FakeCloud.Stored(ByteArray(4000) { 1 }, "")       // same size, other content
        val downloads = c.fake.seen.count { "/dl/" in it || it.endsWith("files/download") }
        val r = b.makeRoomNow()
        assertEquals(2, r.count)
        assertFalse(a.exists()); assertFalse(v.exists()); assertTrue("its copy is not the same: it stays", x.exists())
        assertEquals("no file was downloaded for this (only the marker and the index were read)", downloads + 2, c.fake.seen.count { "/dl/" in it || it.endsWith("files/download") })
        // Signed out: the backup says so and waits; it never asks from the background.
        c.fake.refresh = ""; c.fake.access = ""
        assertEquals("sign_in", b.turn("manual").wait)
        assertEquals("OneDrive needs you to sign in again.".replace("OneDrive", c.fake.app.name), MoveCore.autoText("sign_in", c.fake.app.name))
        assertEquals(0, b.store.load().failures)
        assertTrue(c.fake.problems.toString(), c.fake.problems.isEmpty())
    }

    @Test fun `OneDrive - back up by itself, and make room only for copies whose hash is the same`() = backupAndRoom(oneDrive())
    @Test fun `OneDrive (quickXor) - back up by itself, and make room only for copies whose hash is the same`() = backupAndRoom(oneDrive("quickxor"))
    @Test fun `Dropbox - back up by itself, and make room only for copies whose hash is the same`() = backupAndRoom(dropbox())

    // ------------------------------------------------------------------------------------------------ check my backup

    /**
     * SPEC.md "A backup a family can live with": a cloud signed in from a phone is checked without downloading. The
     * copy is right when the cloud still holds it with the recorded size and, where the cloud gives a SHA-256 of the
     * stored file (`sha256`), the recorded hash.
     */
    private fun checkedWithoutDownloading(c: Cloud, givesSha: Boolean) {
        c.signIn()
        val phone = tmp.newFolder(); val state = tmp.newFolder()
        val a = file(phone, "DCIM/a.jpg", 9000); val v = file(phone, "DCIM/v.mp4", chunk + 31); val x = file(phone, "DCIM/x.jpg", 4000); val k = file(phone, "DCIM/k.jpg", 700)
        val id = DriveCheck.check(c.dest(), device, measure = false).id
        assertEquals("the cloud folder explains itself too", MoveCore.readmeText(), c.bytes("/" + MoveCore.README).toString(Charsets.US_ASCII))
        val drives = Drives(File(state, "drives.json")).apply { remember(c.rec.copy(id = id)) }
        var clock = 0L
        val b = Backup(state, FileSources, { c.dest() }, drives, MovedList(File(state, "moved.json")), { device }, { File(it).relativeTo(phone).path },
            conditions = { MoveCore.Auto(charging = true, battery = 90, online = true) }, now = { System.currentTimeMillis() + clock },
            defaultFolders = { listOf(File(phone, "DCIM").path) }, saveEveryMs = 0, zone = { java.time.ZoneId.of("UTC") })
        b.store.change { it.on = true; it.driveId = id }
        assertEquals(4, b.turn("periodic").copied)
        val status = JSONObject(c.bytes("/$device/" + MoveCore.STATUS).toString(Charsets.UTF_8))
        assertEquals(listOf<Any>(device, "Android", 4), listOf(status.getString("device"), status.getString("system"), status.getInt("files")))
        val s = b.status()
        assertEquals(listOf<Any>("safe", 1, true, "Everyone on " + c.fake.app.name), listOf(s.health, s.family.size, s.family[0].row.own, s.familyTitle))

        fun downloads() = c.fake.seen.count { "/dl/" in it || it.endsWith("files/download") }
        clock += 31 * MoveCore.DAY_MS
        var before = downloads()
        var out = b.checkNow()
        assertEquals(listOf(4, 0, 0), listOf(out.checked, out.damaged, out.lost))
        assertEquals("Checked 4 copies on ${c.fake.app.name}. All of them are intact.", out.text)
        assertEquals("nothing was downloaded for it (only the marker and the index were read)", before + 2, downloads())

        // A month on: one copy is shorter, one is gone, one has other content of the same length, and one is as it was.
        clock += 31 * MoveCore.DAY_MS
        val short = ByteArray(3999) { 1 }
        c.fake.files["/$device/DCIM/x.jpg"] = FakeCloud.Stored(short, "")
        c.fake.files.remove("/$device/DCIM/v.mp4")
        c.fake.files["/$device/DCIM/a.jpg"] = FakeCloud.Stored(ByteArray(9000) { 1 }, "")
        before = downloads()
        out = b.checkNow()
        assertEquals(listOf(4, if (givesSha) 3 else 2, 0), listOf(out.checked, out.damaged, out.lost))
        assertEquals("no copy was downloaded: only the index and the marker (again after each copy found wrong, SPEC.md)", before + 2 + out.damaged, downloads())
        assertEquals("the damaged copy was put aside, not deleted", short.toList(), c.bytes("/$device/DCIM/x (damaged).jpg").toList())
        assertFalse(c.fake.files.containsKey("/$device/DCIM/x.jpg"))
        assertTrue("a check never removes an original", listOf(a, v, x, k).all { it.isFile })
        assertEquals("damaged", b.status().health)
        assertEquals(if (givesSha) 3 else 2, b.turn("manual").copied)
        for (f in listOf(v, x, k) + (if (givesSha) listOf(a) else emptyList())) assertEquals(f.name, sha256(f.readBytes()), sha256(c.bytes("/$device/DCIM/" + f.name)))
        b.acknowledge()
        assertEquals("safe", b.status().health)

        // The original is gone (as after Make room) and the cloud's copy has shrunk: it stays where it is, named and counted.
        k.delete()
        c.fake.files["/$device/DCIM/k.jpg"] = FakeCloud.Stored(ByteArray(10) { 2 }, "")
        clock += 31 * MoveCore.DAY_MS
        out = b.checkNow()
        assertEquals(listOf<Any>(0, 1, listOf("k.jpg")), listOf(out.damaged, out.lost, out.names))
        assertEquals(10, c.bytes("/$device/DCIM/k.jpg").size)
        assertFalse(c.fake.files.keys.any { "k (damaged" in it })

        // A cloud that does not answer (or wants a sign-in) while a copy is asked about: that copy is skipped, never called
        // damaged, and the check stops there, undated (review: a cloud that does not answer is skip, never damaged).
        for (silence in listOf<() -> Exception>({ co.immanuel.arkcleanup.core.DriveGone() }, { SignIn() })) {
            clock += 31 * MoveCore.DAY_MS
            val quiet = Backup(state, FileSources, { Silent(c.dest(), silence) }, drives, MovedList(File(state, "moved.json")), { device }, { File(it).relativeTo(phone).path },
                now = { System.currentTimeMillis() + clock }, defaultFolders = { listOf(File(phone, "DCIM").path) }, saveEveryMs = 0)
            val checkedAt = quiet.store.load().checkedAt
            out = quiet.checkNow()
            assertEquals(listOf<Any>(0, 0, 0, 1, false, true), listOf(out.checked, out.damaged, out.lost, out.skipped, out.complete, out.gone))
            assertEquals("Could not check the copies on ${c.fake.app.name} just now. ARK Cleanup tries again later.", out.text)
            assertEquals(listOf<Any>(0, 1, checkedAt), quiet.store.load().let { listOf(it.damaged, it.lost, it.checkedAt) })
            assertTrue(listOf(a, v, x).all { c.fake.files.containsKey("/$device/DCIM/" + it.name) })
        }

        // Signed out: the check says so and judges nothing.
        clock += 31 * MoveCore.DAY_MS
        c.fake.refresh = ""; c.fake.access = ""
        try { b.checkNow(); fail("checked while signed out") } catch (e: SignIn) { }
        assertEquals(0 to 1, b.store.load().damaged to b.store.load().lost)
        assertTrue(c.fake.problems.toString(), c.fake.problems.isEmpty())
    }

    /** A cloud whose answers about the copies in DCIM stop coming: `silence` is what asking it throws. */
    private class Silent(private val inner: Dest, private val silence: () -> Exception) : Dest by inner {
        private fun ask(rel: String) { if ("/DCIM/" in rel) throw silence() }
        override fun remoteHash(rel: String): co.immanuel.arkcleanup.core.RemoteHash? { ask(rel); return inner.remoteHash(rel) }
        override fun size(rel: String): Long { ask(rel); return inner.size(rel) }
    }

    @Test fun `OneDrive - check my backup asks the cloud and downloads nothing`() = checkedWithoutDownloading(oneDrive(), givesSha = true)
    @Test fun `OneDrive (quickXor) - check my backup compares the size where no SHA-256 is given`() = checkedWithoutDownloading(oneDrive("quickxor"), givesSha = false)
    @Test fun `Dropbox - check my backup compares the size and downloads nothing`() = checkedWithoutDownloading(dropbox(), givesSha = false)
}
