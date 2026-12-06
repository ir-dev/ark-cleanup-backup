package co.immanuel.arkcleanup

import co.immanuel.arkcleanup.core.*
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertThrows
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import java.io.File
import java.io.IOException

/** What the native app adds to the web app's core: the file index, sealed folders, empty folders, the bin. */
class CoreTest {
    @get:Rule val tmp = TemporaryFolder()

    private val now = 1_800_000_000_000L
    private val small = Thresholds(largeBytes = 300 * KB, dupMinBytes = 8 * KB)

    private fun write(root: File, path: String, bytes: Int, seed: Int = path.hashCode(), ageDays: Int = 10): File {
        val f = File(root, path)
        f.parentFile!!.mkdirs()
        f.writeBytes(sampleBytes(seed, bytes))
        f.setLastModified(now - ageDays * DAY_MS)
        return f
    }

    private fun phone(): File {
        val root = File(tmp.newFolder(), "storage")
        write(root, "DCIM/Camera/a.jpg", 90_000, seed = 1)
        write(root, "Pictures/a-copy.jpg", 90_000, seed = 1)
        write(root, "Download/a.jpg", 90_000, seed = 1, ageDays = 3)
        write(root, "Download/setup.apk", 50_000, seed = 2)
        write(root, "Download/video.mp4", 400_000, seed = 3)
        write(root, "DCIM/.thumbnails/1.jpg", 4_000, seed = 4)
        write(root, "DCIM/.thumbnails/deep/2.jpg", 6_000, seed = 5)
        write(root, "Documents/notes.txt", 100, seed = 6)
        write(root, "Android/data/com.other.app/files/secret.bin", 500_000, seed = 7)
        write(root, "Android/obb/com.other.app/main.obb", 500_000, seed = 8)
        write(root, "Android/media/com.whatsapp/WhatsApp/Databases/msgstore.db.crypt14", 9_000, seed = 9)
        File(root, "Empty/inner/innermost").mkdirs()
        File(root, "Music").mkdirs()
        File(root, "Projects/old/empty-here").mkdirs()
        write(root, "Projects/keep.txt", 10, seed = 10)
        return root
    }

    private fun rootOf(dir: File, id: String = "r1") = Root(id, "Internal storage", FileFolder(dir, "Internal storage"))
    private fun scanOf(dir: File, excluded: Set<String> = emptySet()) = scan(listOf(rootOf(dir)), ScanOptions(thresholds = small, now = now, excluded = excluded))

    // ------------------------------------------------------------------ scanner

    @Test fun `other apps' private folders are never walked`() {
        val res = scanOf(phone())
        assertTrue(res.files.none { it.path.contains("/Android/data/") || it.path.contains("/Android/obb/") })
        assertTrue(res.items.none { it.path.contains("com.other.app") })
        assertTrue(isSealed(listOf("Internal storage", "Android"), "data"))
        assertTrue(isSealed(listOf("SD card", "android"), "OBB"))
        assertFalse(isSealed(listOf("Internal storage", "Android"), "media"))
        assertFalse(isSealed(listOf("Internal storage", "Projects"), "data"))
        assertFalse(isSealed(emptyList(), "data"))
    }

    @Test fun `the index holds every file once, in path order, with folder sizes that add up`() {
        val dir = phone()
        val res = scanOf(dir)
        val paths = res.files.map { it.path }
        assertEquals(paths.sorted(), paths)
        assertEquals(paths.size, paths.toSet().size)
        val top = res.dirs.first()
        assertNull(top.parent)
        // Everything seen is under the top folder, the folders taken whole included.
        assertEquals(res.stats.bytes, top.bytes)
        assertEquals(res.stats.files, top.files)
        val dcim = res.dirs.first { it.path == "Internal storage/DCIM" }
        assertEquals(90_000L + 4_000 + 6_000, dcim.bytes)
        assertEquals(3, dcim.files)
        val download = res.dirs.first { it.path == "Internal storage/Download" }
        assertEquals(540_000L, download.bytes)
    }

    @Test fun `a folder the person excluded is not looked into`() {
        val dir = phone()
        val res = scanOf(dir, excluded = setOf(File(dir, "Download").absolutePath))
        assertTrue(res.files.none { it.path.startsWith("Internal storage/Download/") })
        assertTrue(res.items.none { it.category == "installer" })
        // With Download out of the picture, only two copies of the photo remain.
        assertEquals(1, res.items.count { it.category == "duplicate" })
    }

    @Test fun `only truly empty folders are offered, and only the top of each empty branch`() {
        val res = scanOf(phone())
        assertEquals(listOf("Internal storage/Empty", "Internal storage/Music", "Internal storage/Projects/old"), res.hollow.map { it.path }.sorted())
        // Android's own folders come back by themselves, so they are not worth offering.
        assertEquals(listOf("Internal storage/Empty", "Internal storage/Projects/old"), res.hollow.filter(::offerHollow).map { it.path }.sorted())
        // A folder that holds something that was skipped is not empty: Android/ holds the sealed data folder.
        assertTrue(res.hollow.none { it.path.contains("Android") })
    }

    @Test fun `a scan can be stopped`() {
        val dir = phone()
        var calls = 0
        assertThrows(ScanStopped::class.java) {
            scan(listOf(rootOf(dir)), ScanOptions(now = now, check = { if (++calls > 5) throw ScanStopped() }))
        }
    }

    @Test fun `a place that cannot be opened is reported, not fatal`() {
        val res = scan(listOf(rootOf(File(tmp.root, "does-not-exist")), rootOf(phone(), "r2")), ScanOptions(thresholds = small, now = now))
        assertTrue(res.stats.roots[0].error.isNotEmpty())
        assertTrue(res.items.isNotEmpty())
    }

    @Test fun `file kinds for the storage breakdown`() {
        assertEquals(FileKind.IMAGE, fileKind("a.JPG")); assertEquals(FileKind.IMAGE, fileKind("a.dng")); assertEquals(FileKind.VIDEO, fileKind("a.mkv"))
        assertEquals(FileKind.AUDIO, fileKind("a.opus")); assertEquals(FileKind.DOCUMENT, fileKind("a.pdf")); assertEquals(FileKind.ARCHIVE, fileKind("a.tar.gz"))
        assertEquals(FileKind.INSTALLER, fileKind("a.apk")); assertEquals(FileKind.OTHER, fileKind("noext")); assertEquals(FileKind.OTHER, fileKind(".nomedia"))
    }

    // ------------------------------------------------------------------ removing

    private fun binFor(storage: File): Bin {
        val index = File(tmp.root, "bin-index-" + storage.parentFile!!.name + ".json")
        return Bin(index) { listOf(BinArea(storage, File(storage, "Android/media/arkcleanup/.bin"))) }
    }

    @Test fun `scraps go for good, the rest goes to the bin and comes back unchanged`() {
        val dir = phone()
        val bin = binFor(dir)
        val res = scanOf(dir)
        val thumbs = res.items.first { it.category == "thumb-cache" }
        val apk = res.items.first { it.category == "installer" }
        val before = File(dir, "Download/setup.apk").readBytes()
        val out = removeItems(listOf(thumbs.request(), apk.request()), res.groups, bin, { if (it.tier == 1) How.FOREVER else How.BIN }, now)
        assertEquals(2, out.removed); assertEquals(0, out.failed)
        assertEquals(10_000L, out.freed); assertEquals(50_000L, out.binned); assertEquals(1, out.toBin)
        assertFalse(File(dir, "DCIM/.thumbnails").exists())
        assertFalse(File(dir, "Download/setup.apk").exists())
        val entry = bin.entries().single()
        assertEquals("setup.apk", entry.name); assertEquals("Internal storage/Download/setup.apk", entry.shown); assertEquals(50_000L, entry.size)
        assertTrue(File(dir, "Android/media/arkcleanup/.bin/.nomedia").exists())
        // A second scan must not offer what is in the bin.
        val again = scan(listOf(rootOf(dir)), ScanOptions(thresholds = small, now = now, excluded = setOf(File(dir, "Android/media/arkcleanup/.bin").absolutePath)))
        assertTrue(again.files.none { it.path.contains(".bin") })
        val back = bin.restore(entry.id)
        assertEquals(File(dir, "Download/setup.apk").absolutePath, back.absolutePath)
        assertTrue(before.contentEquals(back.readBytes()))
        assertEquals(now - 10 * DAY_MS, back.lastModified())
        assertTrue(bin.entries().isEmpty())
    }

    @Test fun `a file that changed since the check is left alone`() {
        val dir = phone()
        val res = scanOf(dir)
        val apk = res.items.first { it.category == "installer" }
        File(dir, "Download/setup.apk").appendBytes(byteArrayOf(1, 2, 3))
        val out = removeItems(listOf(apk.request()), res.groups, binFor(dir), { How.BIN }, now)
        assertEquals(0, out.removed); assertEquals(1, out.failed)
        assertTrue(out.results.single().error.contains("changed since the check"))
        assertTrue(File(dir, "Download/setup.apk").exists())
    }

    @Test fun `a touched file with the same size is also left alone`() {
        val dir = phone()
        val res = scanOf(dir)
        val video = res.items.first { it.category == "large-media" }
        File(dir, "Download/video.mp4").setLastModified(now)
        val out = removeItems(listOf(video.request()), res.groups, null, { How.FOREVER }, now)
        assertEquals(1, out.failed)
        assertTrue(File(dir, "Download/video.mp4").exists())
    }

    @Test fun `the last copy of a duplicate always stays`() {
        val dir = phone()
        val res = scanOf(dir)
        val group = res.groups.values.single()
        assertEquals("Internal storage/DCIM/Camera/a.jpg", group[0].path)   // the camera copy is the keeper
        // Select every copy, the keeper included: the best one must survive.
        val out = removeItems(group.map { it.request() }, res.groups, null, { How.FOREVER }, now)
        assertEquals(2, out.removed); assertEquals(1, out.kept)
        assertTrue(File(dir, "DCIM/Camera/a.jpg").exists())
        assertFalse(File(dir, "Pictures/a-copy.jpg").exists()); assertFalse(File(dir, "Download/a.jpg").exists())
    }

    // ------------------------------------------------------------------ similar photos

    @Test fun `similar photos take one copy of each exact duplicate, pictures only, never scraps`() {
        val dir = phone()
        write(dir, "DCIM/Camera/b.jpg", 70_000, seed = 11)
        write(dir, "DCIM/Camera/tiny.png", 2_000, seed = 12)
        write(dir, "DCIM/Camera/.trashed-1767225600-c.jpg", 60_000, seed = 13)
        val res = scanOf(dir)
        assertEquals(listOf("Internal storage/DCIM/Camera/a.jpg", "Internal storage/DCIM/Camera/b.jpg"), similarCandidates(res).map { it.path })
        res.files.first { it.name == "b.jpg" }.gone = true
        assertEquals("a removed photo takes no part", listOf("Internal storage/DCIM/Camera/a.jpg"), similarCandidates(res).map { it.path })
    }

    @Test fun `removing look-alikes keeps the best shot of each group, and says so`() {
        val dir = phone()
        write(dir, "DCIM/Camera/b.jpg", 70_000, seed = 11)
        val res = scanOf(dir)
        val (a, b) = similarCandidates(res)
        val guard = mapOf("similar:" + a.id to listOf(a, b).map { Member(it.id, it.path, it.name, it.size, it.mtime, it.dir.folder, it.entry, it) })
        val out = removeItems(listOf(a, b).map { it.similarRequest() }, res.groups + guard, null, { How.FOREVER }, now,
            keptNote = { if (it.startsWith("similar:")) KEPT_PHOTO else KEPT_COPY })
        assertEquals(1, out.removed); assertEquals(1, out.kept)
        assertEquals(KEPT_PHOTO, out.results.single { it.kept }.error)
        assertTrue(File(dir, "DCIM/Camera/a.jpg").exists()); assertFalse(File(dir, "DCIM/Camera/b.jpg").exists())
        assertEquals(3, b.similarRequest().tier)
        assertEquals(SimilarPlain.LABEL, b.similarRequest().label)
    }

    @Test fun `a photo is turned upright the way its EXIF orientation says`() {
        // A grid whose value says where it was: x + 100 y.
        val g = IntArray(GRID * GRID) { (it % GRID) + 100 * (it / GRID) }
        val n = GRID - 1
        fun at(out: IntArray, x: Int, y: Int) = out[y * GRID + x]
        assertTrue(g === upright(g, 1)); assertTrue(g === upright(g, 0)); assertTrue(g === upright(g, 9))
        assertEquals(n, at(upright(g, 2), 0, 0))                 // mirrored: the top-left was the top-right
        assertEquals(n + 100 * n, at(upright(g, 3), 0, 0))       // upside down
        assertEquals(100 * n, at(upright(g, 4), 0, 0))           // mirrored upside down
        assertEquals(5 + 100 * 7, at(upright(g, 5), 7, 5))       // on its side, mirrored: x and y swap
        assertEquals(100 * n, at(upright(g, 6), 0, 0))           // turned right: the top-left was the bottom-left
        assertEquals(0, at(upright(g, 6), n, 0))                 //   and the top-right was the top-left
        assertEquals(n + 100 * n, at(upright(g, 7), 0, 0))
        assertEquals(n, at(upright(g, 8), 0, 0))                 // turned left: the top-left was the top-right
        for (o in 2..8) assertEquals(g.sorted(), upright(g, o).sorted())   // nothing lost, nothing doubled
        // The same picture stored on its side and drawn upright has the fingerprint of the upright one.
        val scene = IntArray(GRID * GRID) { val x = it % GRID; val y = it / GRID; (120 + 70 * Math.sin(x / 3.0) * Math.cos(y / 4.0) + (if (x > 18 && y < 10) 50 else 0)).toInt().coerceIn(0, 255) }
        val stored = IntArray(GRID * GRID) { val x = it % GRID; val y = it / GRID; scene[x * GRID + (n - y)] }   // the scene turned left, as a camera held sideways stores it
        assertEquals(phash(scene), phash(upright(stored, 6)))
    }

    @Test fun `copies picked by hand in the file screens are the person's to remove, all of them`() {
        val dir = phone()
        val res = scanOf(dir)
        val recs = res.files.filter { it.name.endsWith("a.jpg") || it.name == "a-copy.jpg" }
        assertEquals(3, recs.size)
        val out = removeItems(recs.map { it.request() }, res.groups, null, { How.FOREVER }, now)   // tier 0: no last-copy guard
        assertEquals(3, out.removed); assertEquals(0, out.kept)
        assertFalse(File(dir, "DCIM/Camera/a.jpg").exists())
    }

    @Test fun `a hand-picked copy does not count as the copy that stays`() {
        val dir = phone()
        val res = scanOf(dir)
        val group = res.groups.values.single()
        // The keeper is picked by hand (tier 0) and both suggested duplicates are in the same batch: one of those must stay.
        val batch = listOf(group[0].rec.request()) + group.drop(1).map { it.request() }
        val out = removeItems(batch, res.groups, null, { How.FOREVER }, now)
        assertEquals(2, out.removed); assertEquals(1, out.kept)
        assertEquals(1, listOf("DCIM/Camera/a.jpg", "Pictures/a-copy.jpg", "Download/a.jpg").count { File(dir, it).exists() })
    }

    @Test fun `what went to the bin can be undone by its entry`() {
        val dir = phone()
        val bin = binFor(dir)
        val res = scanOf(dir)
        val video = res.items.first { it.category == "large-media" }
        val out = removeItems(listOf(video.request()), res.groups, bin, { How.BIN }, now)
        val id = out.results.single().binId
        assertTrue(id.isNotEmpty())
        bin.restore(id)
        assertTrue(File(dir, "Download/video.mp4").exists())
        // Unchanged, so it can be removed again straight away.
        assertEquals(1, removeItems(listOf(video.request()), res.groups, bin, { How.BIN }, now).removed)
    }

    @Test fun `a duplicate is not removed when its other copies have gone meanwhile`() {
        val dir = phone()
        val res = scanOf(dir)
        val dups = res.items.filter { it.category == "duplicate" }
        assertEquals(2, dups.size)
        File(dir, "DCIM/Camera/a.jpg").delete()   // the keeper vanished after the check
        val out = removeItems(dups.map { it.request() }, res.groups, null, { How.FOREVER }, now)
        assertEquals(1, out.removed); assertEquals(1, out.kept)
        assertEquals(1, listOf("Pictures/a-copy.jpg", "Download/a.jpg").count { File(dir, it).exists() })
    }

    @Test fun `something already gone counts as removed, with nothing freed`() {
        val dir = phone()
        val res = scanOf(dir)
        val apk = res.items.first { it.category == "installer" }
        File(dir, "Download/setup.apk").delete()
        val out = removeItems(listOf(apk.request()), res.groups, null, { How.FOREVER }, now)
        assertEquals(1, out.removed); assertEquals(0L, out.freed); assertEquals("Already gone", out.results.single().note)
    }

    @Test fun `view-only places are never removed from`() {
        val dir = phone()
        val res = scan(listOf(Root("r1", "Internal storage", FileFolder(dir, "Internal storage", readOnly = true))), ScanOptions(thresholds = small, now = now))
        assertTrue(res.items.all { it.readonly })
        val out = removeItems(res.items.map { it.request() }, res.groups, null, { How.FOREVER }, now)
        assertEquals(0, out.removed)
        assertTrue(File(dir, "Download/setup.apk").exists()); assertTrue(File(dir, "DCIM/.thumbnails/1.jpg").exists())
    }

    @Test fun `an empty folder is checked again before it goes`() {
        val dir = phone()
        val res = scanOf(dir)
        val empty = res.hollow.first { it.path == "Internal storage/Empty" }
        val old = res.hollow.first { it.path == "Internal storage/Projects/old" }
        write(dir, "Projects/old/empty-here/surprise.txt", 5)
        val out = removeItems(listOf(empty.hollowRequest(), old.hollowRequest()), res.groups, null, { How.FOREVER }, now)
        assertEquals(1, out.removed); assertEquals(1, out.failed)
        assertFalse(File(dir, "Empty").exists())
        assertTrue(File(dir, "Projects/old/empty-here/surprise.txt").exists())
    }

    @Test fun `removal can be stopped part way and reports only what it reached`() {
        val dir = phone()
        val res = scanOf(dir)
        var n = 0
        val out = removeItems(res.items.map { it.request() }, res.groups, null, { How.FOREVER }, now, check = { n++ < 1 })
        assertEquals(1, out.results.size)
    }

    // ------------------------------------------------------------------ the bin

    @Test fun `restoring next to a newer file of the same name keeps both`() {
        val dir = phone()
        val bin = binFor(dir)
        val f = File(dir, "Documents/notes.txt")
        val e = bin.put(f, "Internal storage/Documents/notes.txt", "", f.length(), 1, now)
        write(dir, "Documents/notes.txt", 7, seed = 99)
        val back = bin.restore(e.id)
        assertEquals("notes (2).txt", back.name)
        assertEquals(7L, File(dir, "Documents/notes.txt").length()); assertEquals(100L, back.length())
    }

    @Test fun `restoring makes the old folder again when it is gone`() {
        val dir = phone()
        val bin = binFor(dir)
        val f = File(dir, "Projects/keep.txt")
        val e = bin.put(f, "x", "", f.length(), 1, now)
        FileFolder.deleteTree(File(dir, "Projects"))
        assertTrue(bin.restore(e.id).exists())
        assertTrue(File(dir, "Projects/keep.txt").exists())
    }

    @Test fun `a whole folder can be binned and restored`() {
        val dir = phone()
        val bin = binFor(dir)
        val e = bin.put(File(dir, "DCIM"), "Internal storage/DCIM", "", 100_000, 3, now)
        assertFalse(File(dir, "DCIM").exists()); assertTrue(e.isDir)
        bin.restore(e.id)
        assertTrue(File(dir, "DCIM/Camera/a.jpg").exists()); assertTrue(File(dir, "DCIM/.thumbnails/deep/2.jpg").exists())
    }

    @Test fun `old things are purged, newer ones stay, and emptying frees everything`() {
        val dir = phone()
        val bin = binFor(dir)
        val old = bin.put(File(dir, "Download/setup.apk"), "a", "", 50_000, 1, now - 31 * DAY_MS)
        val fresh = bin.put(File(dir, "Download/video.mp4"), "b", "", 400_000, 1, now - 2 * DAY_MS)
        assertEquals(450_000L, bin.totalBytes())
        assertEquals(50_000L, bin.purgeOlderThan(now - 30 * DAY_MS))
        assertEquals(listOf(fresh.id), bin.entries().map { it.id })
        assertFalse(File(old.stored).exists())
        assertEquals(400_000L, bin.empty())
        assertTrue(bin.entries().isEmpty())
        assertEquals(listOf(".nomedia"), File(dir, "Android/media/arkcleanup/.bin").list()!!.toList())
    }

    @Test fun `the list survives a restart and heals itself`() {
        val dir = phone()
        val e = binFor(dir).put(File(dir, "Download/setup.apk"), "Internal storage/Download/setup.apk", "Used app installers", 50_000, 1, now)
        val reopened = binFor(dir)
        assertEquals(listOf(e.id), reopened.entries().map { it.id })
        assertEquals("Used app installers", reopened.entries().single().label)
        // The list is lost (app data cleared) but the binned file is still there: it must not be stranded.
        File(tmp.root, "bin-index-" + dir.parentFile!!.name + ".json").delete()
        val fresh = binFor(dir)
        assertTrue(fresh.entries().isEmpty())
        fresh.reconcile(now)
        val adopted = fresh.entries().single()
        assertEquals("setup.apk", adopted.name); assertEquals(50_000L, adopted.size)
        val back = fresh.restore(adopted.id)
        assertEquals(File(dir, "Restored by ARK Cleanup/setup.apk").absolutePath, back.absolutePath)
        // And an entry whose file was deleted behind ARK Cleanup's back is dropped.
        val gone = fresh.put(File(dir, "Download/video.mp4"), "v", "", 400_000, 1, now)
        FileFolder.deleteTree(File(gone.stored).parentFile!!)
        fresh.reconcile(now)
        assertTrue(fresh.entries().isEmpty())
    }

    @Test fun `only files on a volume with a bin can be binned`() {
        val dir = phone()
        val bin = binFor(dir)
        assertTrue(bin.canHold(File(dir, "Download/setup.apk")))
        assertFalse(bin.canHold(File(tmp.root, "elsewhere.txt")))
        assertTrue(bin.owns(File(dir, "Android/media/arkcleanup/.bin").absolutePath)); assertTrue(bin.owns(File(dir, "Android/media/arkcleanup/.bin/x/y").absolutePath))
        assertFalse(bin.owns(File(dir, "Android/media/arkcleanup/.binary").absolutePath))
        assertThrows(IOException::class.java) { bin.put(File(tmp.root, "elsewhere.txt"), "x", "", 1, 1, now) }
    }

    // ------------------------------------------------------------------ files

    @Test fun `moving and copying keep content and never overwrite`() {
        val dir = phone()
        val src = File(dir, "DCIM")
        val copy = File(dir, "DCIM copy")
        copyTree(src, copy)
        assertTrue(File(copy, "Camera/a.jpg").readBytes().contentEquals(File(src, "Camera/a.jpg").readBytes()))
        assertEquals(File(src, "Camera/a.jpg").lastModified(), File(copy, "Camera/a.jpg").lastModified())
        assertThrows(IOException::class.java) { moveTree(src, copy) }
        assertTrue(src.exists())
        moveTree(src, File(dir, "Moved"))
        assertFalse(src.exists()); assertTrue(File(dir, "Moved/Camera/a.jpg").exists())
    }

    @Test fun `free names and valid names`() {
        val dir = tmp.newFolder()
        assertEquals("a.txt", freeName(dir, "a.txt"))
        File(dir, "a.txt").writeText("1"); File(dir, "a (2).txt").writeText("2"); File(dir, "noext").writeText("3"); File(dir, ".hidden").writeText("4")
        assertEquals("a (3).txt", freeName(dir, "a.txt")); assertEquals("noext (2)", freeName(dir, "noext")); assertEquals(".hidden (2)", freeName(dir, ".hidden"))
        assertTrue(validName("Holiday 2026.jpg")); assertTrue(validName(".nomedia"))
        for (bad in listOf("", "  ", ".", "..", "a/b", "a\\b", "a:b", "what?", "x".repeat(201))) assertFalse(bad, validName(bad))
    }

    @Test fun `listing a folder never follows links`() {
        val dir = phone()
        try { java.nio.file.Files.createSymbolicLink(File(dir, "link-to-dcim").toPath(), File(dir, "DCIM").toPath()) } catch (e: Exception) { return }
        val names = FileFolder(dir).list().map { it.name }
        assertFalse("link-to-dcim" in names)
        assertNotNull(FileFolder.entryOf(File(dir, "DCIM")))
        // Removing a folder that holds a link removes the link, not what it points to.
        File(dir, "Holder").mkdirs()
        java.nio.file.Files.createSymbolicLink(File(dir, "Holder/inner-link").toPath(), File(dir, "Documents").toPath())
        assertTrue(FileFolder.deleteTree(File(dir, "Holder")))
        assertTrue(File(dir, "Documents/notes.txt").exists())
    }
}
