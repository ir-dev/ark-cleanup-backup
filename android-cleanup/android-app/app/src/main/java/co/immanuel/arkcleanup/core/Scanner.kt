/* ARK Cleanup for Android: the scanner. A port of pwa-app/app/js/scanner.js.
 *
 * Works on anything shaped like a Folder (Fs.kt), so the same code runs on the phone's storage, on
 * a folder granted through Android's picker, on the sample files and on the unit tests' temp
 * directory.
 *
 * Six fixed phases, no sampling, sorted traversal: the same folders always give the same list.
 *   0 open        list the top of every place; the same folder given twice is taken once
 *   1 walk        visit every folder in name order; cache-like folders become one item, unvisited
 *   2 measure     size up those folder items
 *   3 classify    one rule per file, first match wins (Rules.kt)
 *   4 duplicates  same size -> same first/last 64 KB -> same whole content; one copy always stays
 *   5 finalize    hidden items, friendly names, totals, order (tier, then size, then path)
 *
 * Unlike the web app, the walk also keeps every file it saw (ScanResult.files) and the size of
 * every folder (ScanResult.dirs). The Manage screens are built on that index.
 */
package co.immanuel.arkcleanup.core

import java.io.IOException

const val DAY_MS = 86400000L

class ScanStopped : RuntimeException("The check was stopped.")

/** One place to look in. `thresholds` overrides the person's settings (the sample's files are tiny). */
class Root(val id: String, val name: String, val folder: Folder, val thresholds: Thresholds? = null, val sample: Boolean = false)

class Progress(var phase: String = "Opening folders", var files: Int = 0, var dirs: Int = 0, var bytes: Long = 0, var current: String = "") {
    fun copy() = Progress(phase, files, dirs, bytes, current)
}

/** A folder that was walked. After the scan, `bytes` and `files` cover everything below it. */
class DirRec(val root: Root, val folder: Folder, val segs: List<String>, val parent: DirRec?, val entry: Entry?) {
    val path: String = segs.joinToString("/")
    val name: String get() = segs.last()
    var bytes = 0L
    var files = 0
    /** Something below could not be read or was deliberately not looked into, so "empty" cannot be claimed. */
    var opaque = false
    /** Lower-case names of everything in this folder. Only kept where a RAW photo needs to find its JPEG. */
    var siblings: Set<String>? = null
    var gone = false
    val id: String get() = root.id + ":" + path
}

/** A file that was seen. */
class FileRec(val dir: DirRec, val entry: Entry) {
    val name: String get() = entry.name
    val size: Long get() = entry.size
    val mtime: Long get() = entry.mtime
    val path: String get() = dir.path + "/" + entry.name
    val id: String get() = dir.root.id + ":" + path
    var ageDays = 0
    var isProtected = false
    var leave = false
    var hit: Hit? = null
    var dup = ""
    var alias = false
    var gone = false
}

/** Something the scan suggests. */
class Item(
    val id: String, val rootId: String, val path: String, val name: String, val isDir: Boolean,
    val size: Long, val files: Int, val mtime: Long, val ageDays: Int,
    val tier: Int, val category: String, val label: String, val what: String, val after: String, val reason: String,
    val owner: String, var keep: Boolean, val readonly: Boolean, val dup: String, val media: String,
    /** The folder it sits in and its entry there: the only way it can be removed. */
    val folder: Folder, val entry: Entry, val sample: Boolean,
) {
    /** The key "Hide this" is remembered under. */
    val key: String get() = path
    var copies = 0
    /** "", "removed", "binned" or "error: ..." */
    var status = ""
    var note = ""
    val parentPath: String get() { val cut = path.lastIndexOf('/'); return if (cut > 0) path.substring(0, cut) else path }
}

/** One copy in a group of identical files, kept copies included. Listed best copy first. */
class Member(val id: String, val path: String, val name: String, val size: Long, val mtime: Long, val folder: Folder, val entry: Entry, val rec: FileRec)

class Tot(var size: Long = 0, var count: Int = 0)
class Totals(val all: Tot = Tot(), val byTier: Map<Int, Tot> = mapOf(1 to Tot(), 2 to Tot(), 3 to Tot()))

class RootStat(val id: String, val name: String) { var files = 0; var bytes = 0L; var error = ""; var skipped = "" }
class ScanError(val path: String, val error: String)
class Stats(val files: Int, val dirs: Int, val bytes: Long, val elapsedMs: Long, val roots: List<RootStat>, val overlaps: Int, val aliases: Int, val errors: List<ScanError>)

class ScanResult(
    val items: List<Item>,
    val groups: Map<String, List<Member>>,
    val stats: Stats,
    /** Every file seen outside the folders taken whole, in path order. */
    val files: List<FileRec>,
    /** Every folder walked, parents before children. */
    val dirs: List<DirRec>,
    /** Folders with nothing in them at all (the topmost one of each empty branch). */
    val hollow: List<DirRec>,
) {
    val totals: Totals get() = totalsOf(items)
}

class ScanOptions(
    val thresholds: Thresholds = Thresholds(),
    val now: Long = System.currentTimeMillis(),
    /** Paths the person chose to hide. */
    val keep: Set<String> = emptySet(),
    /** Folder locations (Folder.location) the person said never to look in. */
    val excluded: Set<String> = emptySet(),
    /** Throws ScanStopped (or a coroutine cancellation) to stop the scan. */
    val check: () -> Unit = {},
    val onProgress: ((Progress) -> Unit)? = null,
)

/** An item can still be acted on unless it was removed (a failed removal can be retried). */
fun live(it: Item): Boolean = it.status.isEmpty() || it.status.startsWith("error")

fun totalsOf(items: List<Item>): Totals {
    val t = Totals()
    for (it in items) {
        if (it.keep || !live(it)) continue
        t.all.size += it.size; t.all.count++
        val tier = t.byTier.getValue(it.tier)
        tier.size += it.size; tier.count++
    }
    return t
}

/**
 * Android keeps other apps' private folders (Android/data, Android/obb) to itself since Android 11,
 * and on older phones what is in there belongs to those apps. ARK Cleanup never walks into them.
 */
fun isSealed(segs: List<String>, name: String): Boolean {
    val n = lc(name)
    return (n == "data" || n == "obb") && segs.isNotEmpty() && lc(segs.last()) == "android"
}

private fun message(e: Throwable): String = e.message ?: e.toString()

private fun listDir(folder: Folder): List<Entry> = folder.list().sortedBy { it.name }

/** Names and kinds of what a folder holds: enough to recognise the same folder reached twice. */
private fun signature(entries: List<Entry>): String = entries.joinToString("\n") { (if (it.isDir) "d:" else "f:") + it.name }

/** Compares "dirA/nameA" with "dirB/nameB" the way the joined strings would compare, without building them. */
private fun comparePaths(a: FileRec, b: FileRec): Int {
    val da = a.dir.path; val db = b.dir.path
    if (da == db) return a.name.compareTo(b.name)
    val la = da.length + 1 + a.name.length; val lb = db.length + 1 + b.name.length
    val n = minOf(la, lb)
    for (i in 0 until n) {
        val ca = if (i < da.length) da[i] else if (i == da.length) '/' else a.name[i - da.length - 1]
        val cb = if (i < db.length) db[i] else if (i == db.length) '/' else b.name[i - db.length - 1]
        if (ca != cb) return ca.compareTo(cb)
    }
    return la.compareTo(lb)
}

private class FolderHit(val dir: DirRec, val entry: Entry, val hit: Hit) {
    var size = 0L
    var files = 0
    var mtime = 0L
    val path: String get() = dir.path + "/" + entry.name
}

private class Opened(val root: Root, val rs: RootStat, val entries: List<Entry>, val sig: String) { var skip = false }

fun scan(roots: List<Root>, options: ScanOptions = ScanOptions()): ScanResult {
    val now = options.now
    val check = options.check
    val started = System.currentTimeMillis()
    val st = Progress()
    val emit = { options.onProgress?.invoke(st.copy()) }

    val records = ArrayList<FileRec>()     // every file seen, outside the folder items
    val dirs = ArrayList<DirRec>()         // every folder walked
    val folders = ArrayList<FolderHit>()   // folders taken whole
    val errors = ArrayList<ScanError>()
    val rootStats = ArrayList<RootStat>()
    var overlaps = 0
    var aliases = 0

    // ---------------------------------------------------------------- phase 0: open
    val opened = ArrayList<Opened>()
    for (root in roots) {
        check()
        val rs = RootStat(root.id, root.name)
        rootStats.add(rs)
        try {
            val entries = listDir(root.folder)
            opened.add(Opened(root, rs, entries, signature(entries)))
        } catch (e: IOException) {
            rs.error = message(e)
        } catch (e: SecurityException) {
            rs.error = message(e)
        }
    }
    // The same folder given twice would make every file look like its own duplicate.
    val firstWith = HashMap<String, String>()
    val sigsByName = HashMap<String, MutableList<Pair<String, String>>>()
    for (op in opened) {
        val key = lc(op.root.name) + "\n" + op.sig
        val first = firstWith[key]
        if (first != null) { op.skip = true; op.rs.skipped = "Same folder as “$first”"; continue }
        firstWith[key] = op.root.name
        sigsByName.getOrPut(lc(op.root.name)) { ArrayList() }.add(op.root.id to op.sig)
    }

    // ---------------------------------------------------------------- phase 1: walk
    st.phase = "Looking through folders"
    emit()
    class Pending(val folder: Folder, val segs: List<String>, val parent: DirRec?, val entry: Entry?, val entries: List<Entry>?)
    for (op in opened) {
        check()
        if (op.skip) continue
        val root = op.root
        val rs = op.rs
        val stack = ArrayDeque<Pending>()
        stack.addLast(Pending(root.folder, listOf(root.name), null, null, op.entries))
        while (stack.isNotEmpty()) {
            check()
            val p = stack.removeLast()
            var entries = p.entries
            if (entries == null) {
                if (p.folder.location in options.excluded) { p.parent?.opaque = true; continue }
                try { entries = listDir(p.folder) }
                catch (e: IOException) { errors.add(ScanError(p.segs.joinToString("/"), message(e))); p.parent?.opaque = true; continue }
                catch (e: SecurityException) { errors.add(ScanError(p.segs.joinToString("/"), message(e))); p.parent?.opaque = true; continue }
                // A folder that is also on the list on its own is left to that entry.
                val same = sigsByName[lc(p.segs.last())]
                if (same != null) {
                    val sig = signature(entries)
                    if (same.any { it.first != root.id && it.second == sig }) { overlaps++; p.parent?.opaque = true; continue }
                }
            }
            val dir = DirRec(root, p.folder, p.segs, p.parent, p.entry)
            dirs.add(dir)
            st.dirs++
            st.current = dir.path
            if (entries.any { !it.isDir && extOf(it.name) in RAW_EXT }) dir.siblings = entries.mapTo(HashSet()) { lc(it.name) }
            val subs = ArrayList<Pending>()
            for (e in entries) {
                if (e.isDir) {
                    if (isSealed(p.segs, e.name)) { dir.opaque = true; continue }
                    val found = classifyDir(p.segs, e.name)
                    if (found != null) folders.add(FolderHit(dir, e, found))
                    else subs.add(Pending(p.folder.folder(e), p.segs + e.name, dir, e, null))
                } else {
                    records.add(FileRec(dir, e))
                    st.files++; st.bytes += e.size; rs.files++; rs.bytes += e.size
                    if (st.files % 200 == 0) emit()
                }
            }
            for (i in subs.indices.reversed()) stack.addLast(subs[i])
            emit()
        }
    }

    // ---------------------------------------------------------------- phase 2: measure folder items
    st.phase = "Measuring temporary folders"
    emit()
    fun measure(folder: Folder, fo: FolderHit, rs: RootStat) {
        val entries = try { listDir(folder) } catch (e: IOException) { return } catch (e: SecurityException) { return }
        for (e in entries) {
            if (e.isDir) continue
            check()
            fo.size += e.size; fo.files++; fo.mtime = maxOf(fo.mtime, e.mtime)
            st.files++; st.bytes += e.size; rs.files++; rs.bytes += e.size
        }
        for (e in entries) if (e.isDir) { check(); measure(folder.folder(e), fo, rs) }
    }
    val statOf = rootStats.associateBy { it.id }
    for (fo in folders) {
        check()
        st.current = fo.path
        measure(fo.dir.folder.folder(fo.entry), fo, statOf.getValue(fo.dir.root.id))
        if (fo.mtime == 0L) fo.mtime = now
        emit()
    }

    // ---------------------------------------------------------------- phase 3: classify
    st.phase = "Sorting what was found"
    st.current = ""
    emit()
    records.sortWith { a, b -> comparePaths(a, b).let { if (it != 0) it else a.dir.root.id.compareTo(b.dir.root.id) } }
    val base = options.thresholds
    for (r in records) {
        r.ageDays = ageDays(now, r.mtime)
        r.isProtected = isProtected(r.dir.segs, r.name)
        if (r.isProtected || r.size == 0L) continue
        val found = classifyFile(r.dir.segs, r.name, r.size, r.ageDays, r.dir.siblings ?: emptySet(), r.dir.root.thresholds ?: base)
        if (found === LEAVE) r.leave = true else r.hit = found
    }

    // ---------------------------------------------------------------- phase 4: duplicates
    st.phase = "Looking for duplicate copies"
    emit()
    val groups = LinkedHashMap<String, List<FileRec>>()
    val bySize = HashMap<Long, MutableList<FileRec>>()
    for (r in records) {
        val ro = r.dir.root.thresholds ?: base
        if (r.leave || r.size < ro.dupMinBytes || r.size > ro.dupFullMaxBytes) continue
        if (r.hit != null && PLAIN.getValue(r.hit!!.category).tier == 1) continue   // scraps go anyway and must never be the copy that stays
        bySize.getOrPut(r.size) { ArrayList() }.add(r)
    }
    /** Opens the file only if it is still the size the walk saw. */
    fun <T> reading(r: FileRec, use: (java.io.InputStream) -> T): T {
        val s = r.dir.folder.stat(r.entry) ?: throw IOException("no longer there")
        if (s.size != r.size) throw IOException("changed during the check")
        return r.dir.folder.open(r.entry).use(use)
    }
    val keeperOrder = Comparator<FileRec> { a, b ->
        var c = b.isProtected.compareTo(a.isProtected)
        if (c == 0) c = keeperRank(a.dir.segs, a.name).compareTo(keeperRank(b.dir.segs, b.name))
        if (c == 0) c = a.mtime.compareTo(b.mtime)
        if (c == 0) c = comparePaths(a, b)
        if (c == 0) c = a.dir.root.id.compareTo(b.dir.root.id)
        c
    }
    for (size in bySize.keys.sortedDescending()) {
        check()
        // One file reached through two places on the list has the same name and timestamp in both.
        // It is one file, not two, so only the first sighting counts and the other is not offered at all.
        val first = HashMap<String, FileRec>()
        val members = ArrayList<FileRec>()
        for (r in bySize.getValue(size)) {
            val k = r.name + "\n" + r.mtime
            val prev = first[k]
            if (prev != null && prev.dir.root !== r.dir.root) { r.alias = true; r.hit = null; aliases++; continue }
            if (prev == null) first[k] = r
            members.add(r)
        }
        if (members.size < 2) continue

        val sampled = LinkedHashMap<String, MutableList<FileRec>>()
        for (r in members) {
            check()
            st.current = r.path
            try { sampled.getOrPut(reading(r) { Hasher.sampleKey(it, r.size) }) { ArrayList() }.add(r) }
            catch (e: IOException) { /* unreadable: cannot be proven a duplicate */ }
            catch (e: SecurityException) { /* the same */ }
        }
        emit()
        for ((skey, some) in sampled) {
            if (some.size < 2) continue
            val finals: Map<String, List<FileRec>>
            if (skey.startsWith("w:")) {
                finals = mapOf(skey to some)
            } else {
                val full = LinkedHashMap<String, MutableList<FileRec>>()
                for (r in some) {
                    check()
                    st.current = r.path
                    try { full.getOrPut(reading(r) { Hasher.fullKey(it, r.size, check) }) { ArrayList() }.add(r) }
                    catch (e: IOException) { /* unreadable: cannot be proven a duplicate */ }
                    catch (e: SecurityException) { /* the same */ }
                    emit()
                }
                finals = full
            }
            for ((fkey, sameList) in finals) {
                if (sameList.size < 2) continue
                val same = sameList.sortedWith(keeperOrder)
                val keeper = same[0]
                val gkey = "$size:$fkey"
                groups[gkey] = same
                for (r in same.drop(1)) {
                    if (r.isProtected) continue
                    r.hit = Hit("duplicate", "Exactly the same as " + keeper.path + ", which stays")
                    r.dup = gkey
                }
            }
        }
    }

    // ---------------------------------------------------------------- phase 5: finalize
    st.phase = "Finishing"
    st.current = ""
    emit()
    val items = ArrayList<Item>()
    for (fo in folders) {
        if (fo.size <= 0 && fo.files <= 0) continue
        val plain = PLAIN.getValue(fo.hit.category)
        val root = fo.dir.root
        items.add(Item(
            id = root.id + ":" + fo.path, rootId = root.id, path = fo.path, name = fo.entry.name, isDir = true,
            size = fo.size, files = fo.files, mtime = fo.mtime, ageDays = ageDays(now, fo.mtime),
            tier = plain.tier, category = fo.hit.category, label = plain.label, what = plain.what, after = plain.after, reason = fo.hit.reason,
            owner = ownerOf(fo.dir.segs, fo.entry.name, fo.hit.category), keep = fo.path in options.keep, readonly = !fo.dir.folder.writable,
            dup = "", media = "", folder = fo.dir.folder, entry = fo.entry, sample = root.sample,
        ))
    }
    for (r in records) {
        val hit = r.hit ?: continue
        val plain = PLAIN.getValue(hit.category)
        val root = r.dir.root
        val path = r.path
        items.add(Item(
            id = root.id + ":" + path, rootId = root.id, path = path, name = r.name, isDir = false,
            size = r.size, files = 1, mtime = r.mtime, ageDays = r.ageDays,
            tier = plain.tier, category = hit.category, label = plain.label, what = plain.what, after = plain.after, reason = hit.reason,
            owner = ownerOf(r.dir.segs, r.name, hit.category), keep = path in options.keep, readonly = !r.dir.folder.writable,
            dup = r.dup, media = mediaKind(r.name), folder = r.dir.folder, entry = r.entry, sample = root.sample,
        ))
    }
    items.sortWith { a, b ->
        var c = a.tier.compareTo(b.tier)
        if (c == 0) c = b.size.compareTo(a.size)
        if (c == 0) c = a.path.compareTo(b.path)
        if (c == 0) c = a.id.compareTo(b.id)
        c
    }

    // Every member of every duplicate group, kept copies included, for the last-copy guard.
    val outGroups = LinkedHashMap<String, List<Member>>()
    val byId = items.associateBy { it.id }
    for ((gkey, same) in groups) {
        outGroups[gkey] = same.map { Member(it.id, it.path, it.name, it.size, it.mtime, it.dir.folder, it.entry, it) }
        byId[same[0].id]?.let { it.copies = same.size - 1 }
    }

    // Folder sizes for the Manage screens: own files first, then everything below, children before parents.
    for (r in records) { r.dir.bytes += r.size; r.dir.files++ }
    for (fo in folders) { fo.dir.bytes += fo.size; fo.dir.files += fo.files; if (fo.size <= 0 && fo.files <= 0) fo.dir.opaque = true }
    for (i in dirs.indices.reversed()) {
        val d = dirs[i]
        val p = d.parent ?: continue
        p.bytes += d.bytes; p.files += d.files
        if (d.opaque) p.opaque = true
    }
    for (d in dirs) d.siblings = null   // only needed while classifying
    val hollow = dirs.filter { it.parent != null && it.files == 0 && !it.opaque && (it.parent.parent == null || it.parent.files > 0 || it.parent.opaque) }

    return ScanResult(
        items = items, groups = outGroups,
        stats = Stats(st.files, st.dirs, st.bytes, System.currentTimeMillis() - started, rootStats, overlaps, aliases, errors),
        files = records, dirs = dirs, hollow = hollow,
    )
}

private val STANDARD_DIRS = setOf("dcim", "pictures", "movies", "music", "download", "downloads", "documents", "alarms", "notifications",
    "ringtones", "podcasts", "audiobooks", "recordings", "android")

/**
 * Is this empty folder worth offering? Not Android's own top-level folders (it puts them back),
 * and nothing inside Android/, where an app expects its folders to exist.
 */
fun offerHollow(d: DirRec): Boolean {
    if (d.segs.size == 2 && lc(d.segs[1]) in STANDARD_DIRS) return false
    if (d.segs.size > 2 && lc(d.segs[1]) == "android") return false
    return d.folder.writable
}
