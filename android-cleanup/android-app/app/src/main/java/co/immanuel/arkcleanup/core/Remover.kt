/* ARK Cleanup for Android: removing things, and the lists that leave the app.
 * A port of pwa-app/app/js/actions.js with one addition: the bin.
 *
 * The same guards as the web app:
 *   1. only things a scan or a folder listing produced can be removed, through the folder they were read from
 *   2. a file whose size or date changed since it was looked at is left alone
 *   3. a duplicate is only removed while another copy is known to remain; if the whole group was
 *      selected, the best copy is kept and reported. Groups of similar photos are guarded the same
 *      way: one photo of each group always stays.
 * and, new here, anything that is not plain scrap can go to ARK Cleanup's own bin first (Bin.kt).
 */
package co.immanuel.arkcleanup.core

import java.io.IOException

/** One thing to remove. Built from a scan item, an indexed file, a duplicate copy or a row in the file browser. */
class Request(
    val id: String, val path: String, val name: String, val isDir: Boolean, val size: Long, val mtime: Long,
    /** 1, 2 or 3 for something the scan suggested; 0 for something the person picked by hand. */
    val tier: Int, val label: String, val files: Int, val folder: Folder, val entry: Entry,
    /** A folder offered because it is empty: it is checked again before it goes. */
    val hollow: Boolean = false,
)

fun Item.request() = Request(id, path, name, isDir, size, mtime, tier, label, files, folder, entry)
fun FileRec.request(label: String = "") = Request(id, path, name, false, size, mtime, 0, label, 1, dir.folder, entry)
fun Member.request() = Request(id, path, name, false, size, mtime, 2, "Duplicate copies", 1, folder, entry)
/** A look-alike photo: something only the person can judge, so it is tier 3 and needs their tick. */
fun FileRec.similarRequest() = Request(id, path, name, false, size, mtime, 3, SimilarPlain.LABEL, 1, dir.folder, entry)

const val KEPT_COPY = "Kept: this is the last copy of a file you were also removing as a duplicate."
const val KEPT_PHOTO = "Kept: one photo of each group always stays."
fun DirRec.hollowRequest() = Request(id, path, name, true, 0, entry?.mtime ?: 0, 0, "Empty folders", 0, parent!!.folder, entry!!, hollow = true)

enum class How { BIN, FOREVER }

class Outcome(val id: String, val ok: Boolean, val freed: Long = 0, val binned: Long = 0, val error: String = "", val kept: Boolean = false, val note: String = "",
    /** The bin entry it became, when it went to the bin: what "Undo" restores. */
    val binId: String = "")

class RemoveResult(val results: List<Outcome>) {
    /** Bytes that are free right now. */
    val freed: Long = results.sumOf { it.freed }
    /** Bytes waiting in the bin: free once the bin is emptied. */
    val binned: Long = results.sumOf { it.binned }
    val removed: Int = results.count { it.ok }
    val kept: Int = results.count { !it.ok && it.kept }
    val failed: Int = results.count { !it.ok && !it.kept }
    val toBin: Int = results.count { it.ok && it.binned > 0 }
}

/** What went wrong, in words for a person. */
fun friendly(e: Throwable): String = when (e) {
    is SecurityException -> "Android did not allow it. Check ARK Cleanup's access and try again."
    is java.nio.file.NoSuchFileException, is java.io.FileNotFoundException -> "It is no longer there."
    else -> e.message?.takeIf { it.isNotBlank() } ?: "It is read-only or in use right now."
}

/** Is this member of a duplicate group still on the phone, unchanged? */
private fun stillThere(m: Member): Boolean = try {
    val s = m.folder.stat(m.entry)
    s != null && s.size == m.size && s.mtime == m.mtime
} catch (e: Exception) { false }

/** True when the folder really holds no file at any depth. */
private fun reallyEmpty(folder: Folder): Boolean {
    for (e in folder.list()) {
        if (!e.isDir) return false
        if (!reallyEmpty(folder.folder(e))) return false
    }
    return true
}

/**
 * batch:  what the person chose
 * groups: ScanResult.groups (empty when there was no scan)
 * bin:    where things go that are not removed for good; null when there is none
 * how:    for each request, bin or forever
 * keptNote: what to say about the member of a group that was kept back, by group key
 */
fun removeItems(
    batch: List<Request>, groups: Map<String, List<Member>>, bin: Bin?, how: (Request) -> How,
    now: Long = System.currentTimeMillis(), check: () -> Boolean = { true }, onProgress: ((done: Int, total: Int, r: Request) -> Unit)? = null,
    keptNote: (String) -> String = { KEPT_COPY },
): RemoveResult {
    val results = LinkedHashMap<String, Outcome>()
    val order = batch.distinctBy { it.id }.sortedWith(compareBy<Request> { it.tier }.thenBy { it.path })
    val inBatch = order.mapTo(HashSet()) { it.id }

    // Guard 3: never remove the last copy.
    val memberOf = HashMap<String, String>()
    for ((gkey, members) in groups) for (m in members) memberOf[m.id] = gkey
    // It protects what ARK Cleanup suggested (tier 1-3). A file the person picked by hand in the file
    // screens (tier 0) is theirs to remove, even when it is the last copy.
    val suggested = order.filter { it.tier > 0 }.mapTo(HashSet()) { it.id }
    val touched = LinkedHashSet<String>()
    for (r in order) if (r.id in suggested) memberOf[r.id]?.let { touched.add(it) }
    for (gkey in touched) {
        val members = groups.getValue(gkey)
        if (members.any { it.id !in inBatch && stillThere(it) }) continue
        val spare = members.firstOrNull { it.id in suggested && it.id in inBatch } ?: continue   // members are listed best copy first
        inBatch.remove(spare.id)
        results[spare.id] = Outcome(spare.id, false, error = keptNote(gkey), kept = true)
    }

    var done = 0
    for (r in order) {
        if (!check()) break
        onProgress?.invoke(done, order.size, r)
        done++
        if (results.containsKey(r.id)) continue
        if (!r.folder.writable) { results[r.id] = Outcome(r.id, false, error = "ARK Cleanup can only look at this one, not remove it."); continue }
        try {
            if (r.isDir) {
                if (r.hollow && !reallyEmpty(r.folder.folder(r.entry))) { results[r.id] = Outcome(r.id, false, error = "It is no longer empty, so it was left alone."); continue }
            } else {
                val s = r.folder.stat(r.entry)
                if (s == null) { results[r.id] = Outcome(r.id, true, note = "Already gone"); continue }
                // Guard 2: it must still be the file that was judged.
                if (s.size != r.size || s.mtime != r.mtime) { results[r.id] = Outcome(r.id, false, error = "It changed since the check, so it was left alone."); continue }
            }
            val file = r.folder.file(r.entry)
            if (how(r) == How.BIN && bin != null && file != null && bin.canHold(file)) {
                val entry = bin.put(file, r.path, r.label, r.size, r.files, now)
                results[r.id] = Outcome(r.id, true, binned = maxOf(r.size, 1), binId = entry.id)
            } else {
                val was = r.folder.remove(r.entry)
                results[r.id] = if (was) Outcome(r.id, true, freed = r.size) else Outcome(r.id, true, note = "Already gone")
            }
        } catch (e: IOException) {
            results[r.id] = Outcome(r.id, false, error = friendly(e))
        } catch (e: SecurityException) {
            results[r.id] = Outcome(r.id, false, error = friendly(e))
        }
    }
    return RemoveResult(order.mapNotNull { results[it.id] })   // a request the loop never reached has no outcome
}

// ------------------------------------------------------------------ lists that leave the app

private fun csvCell(v: Any?): String {
    val s = v?.toString() ?: ""
    return if (s.any { it == '"' || it == ',' || it == '\n' }) "\"" + s.replace("\"", "\"\"") + "\"" else s
}

/** The full list as CSV: tier, group, kind, size, age, path, why. The same columns as the web app. */
fun toCsv(items: List<Item>): String {
    val rows = ArrayList<List<Any?>>()
    rows.add(listOf("tier", "belongs_to", "kind", "size_bytes", "age_days", "files", "path", "why", "after_removing", "hidden"))
    for (it in items) rows.add(listOf(it.tier, it.owner, it.label, it.size, it.ageDays, it.files, it.path, it.reason, it.after, if (it.keep) "yes" else ""))
    return rows.joinToString("\r\n") { r -> r.joinToString(",") { csvCell(it) } } + "\r\n"
}

/** A plain-text list to work through in the Files or Gallery app, grouped by folder. */
fun checklist(items: List<Request>): String {
    val byFolder = java.util.TreeMap<String, MutableList<Request>>()
    var total = 0L
    for (it in items) {
        val cut = it.path.lastIndexOf('/')
        val folder = if (cut > 0) it.path.substring(0, cut) else "(top folder)"
        byFolder.getOrPut(folder) { ArrayList() }.add(it)
        total += it.size
    }
    val lines = ArrayList<String>()
    lines.add("ARK Cleanup checklist: " + items.size + (if (items.size == 1) " item, " else " items, ") + human(total))
    lines.add("Remove these in your Files or Gallery app. They go to its bin for 30 days.")
    lines.add("")
    for ((folder, list) in byFolder) {
        lines.add(folder)
        for (it in list) lines.add("  [ ] " + it.name + (if (it.isDir) "/" else "") + "  (" + human(it.size) + (if (it.label.isNotEmpty()) ", " + it.label.lowercase() else "") + ")")
        lines.add("")
    }
    return lines.joinToString("\n")
}
