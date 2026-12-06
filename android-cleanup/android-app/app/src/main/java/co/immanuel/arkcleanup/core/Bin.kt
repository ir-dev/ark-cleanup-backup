/* ARK Cleanup's own bin.
 *
 * Android gives a web app no bin, which is why the PWA's removals are final. A native app can keep
 * one: removed things are moved (a rename, so it takes no time and no extra space) into a hidden
 * folder on the same storage volume, listed here, and deleted for good after a number of days or
 * when the person empties the bin. Until then they can be put back exactly where they were.
 *
 * A bin "area" pairs a volume with the folder on it that holds binned things. The app supplies the
 * areas; this file knows nothing about Android.
 */
package co.immanuel.arkcleanup.core

import org.json.JSONArray
import org.json.JSONObject
import java.io.File
import java.io.IOException

/** Things under `root` are binned into `dir`, which sits on the same volume. */
class BinArea(val root: File, val dir: File)

class BinEntry(
    val id: String, val name: String,
    /** Where it was: the full path it goes back to. */
    val origin: String,
    /** The same place the way the person saw it ("Internal storage/Download/x.zip"). */
    val shown: String,
    val size: Long, val files: Int, val isDir: Boolean, val binnedAt: Long, val label: String,
    /** Where it is now. */
    val stored: String,
)

class Bin(private val indexFile: File, private val areas: () -> List<BinArea>) {
    private val lock = Any()
    private var loaded: MutableList<BinEntry>? = null

    private fun areaFor(file: File): BinArea? {
        val path = file.absolutePath
        return areas().filter { path.startsWith(it.root.absolutePath + File.separator) }.maxByOrNull { it.root.absolutePath.length }
    }

    /** Can this file go to the bin? Only real files on a volume that has a bin folder. */
    fun canHold(file: File): Boolean = areaFor(file) != null

    /** True for the bin's own folders, which a scan must never walk into. */
    fun owns(location: String): Boolean = areas().any { location == it.dir.absolutePath || location.startsWith(it.dir.absolutePath + File.separator) }

    fun entries(): List<BinEntry> = synchronized(lock) { load().sortedByDescending { it.binnedAt } }

    fun totalBytes(): Long = synchronized(lock) { load().sumOf { it.size } }

    /** Moves a file or folder into the bin. Throws IOException when it cannot be moved; nothing is lost then. */
    fun put(file: File, shown: String, label: String, size: Long, files: Int, now: Long): BinEntry = synchronized(lock) {
        val area = areaFor(file) ?: throw IOException("There is no bin on that storage.")
        prepare(area.dir)
        val list = load()
        var id: String
        do { id = java.lang.Long.toString(now, 36) + "-" + java.lang.Long.toString((Math.random() * 1e9).toLong(), 36) } while (File(area.dir, id).exists())
        val slot = File(area.dir, id)
        if (!slot.mkdirs()) throw IOException("The bin could not be written to.")
        val target = File(slot, file.name)
        try {
            moveTree(file, target)
        } catch (e: IOException) {
            FileFolder.deleteTree(slot)
            throw e
        }
        val entry = BinEntry(id, file.name, file.absolutePath, shown, size, files, target.isDirectory, now, label, target.absolutePath)
        list.add(entry)
        save(list)
        entry
    }

    /** Puts one thing back where it was. If something else has taken its name, it comes back as "name (2)". Returns where it went. */
    fun restore(id: String): File = synchronized(lock) {
        val list = load()
        val e = list.firstOrNull { it.id == id } ?: throw IOException("It is no longer in the bin.")
        val stored = File(e.stored)
        if (!stored.exists()) { list.remove(e); save(list); throw IOException("It is no longer in the bin.") }
        val home = File(e.origin).parentFile ?: throw IOException("Its old folder is unknown.")
        if (!home.isDirectory && !home.mkdirs()) throw IOException("Its old folder could not be made again.")
        val target = File(home, freeName(home, e.name))
        moveTree(stored, target)
        stored.parentFile?.delete()
        list.remove(e)
        save(list)
        target
    }

    /** Deletes one thing for good. Returns the bytes that came free. */
    fun purge(id: String): Long = synchronized(lock) {
        val list = load()
        val e = list.firstOrNull { it.id == id } ?: return 0L
        val slot = File(e.stored).parentFile
        if (slot != null && slot.exists() && !FileFolder.deleteTree(slot)) throw IOException("It could not be deleted.")
        list.remove(e)
        save(list)
        e.size
    }

    /** Deletes everything binned before `cutoff` for good. Returns the bytes that came free. */
    fun purgeOlderThan(cutoff: Long): Long {
        var freed = 0L
        for (e in entries()) if (e.binnedAt < cutoff) freed += try { purge(e.id) } catch (x: IOException) { 0L }
        return freed
    }

    fun empty(): Long = purgeOlderThan(Long.MAX_VALUE)

    /**
     * Makes the list match what is really in the bin folders: entries whose file is gone are
     * dropped, and anything found there without an entry (the list was lost) is taken back in, so
     * it can still be restored or emptied.
     */
    fun reconcile(now: Long) = synchronized(lock) {
        val list = load()
        var changed = list.removeAll { !File(it.stored).exists() }
        val known = list.mapTo(HashSet()) { File(it.stored).parentFile?.absolutePath }
        for (area in areas()) {
            for (slot in area.dir.listFiles() ?: continue) {
                if (!slot.isDirectory || slot.absolutePath in known) continue
                val inside = slot.listFiles()?.firstOrNull()
                if (inside == null) { slot.delete(); continue }
                val (bytes, count) = measure(inside)
                val home = File(area.root, "Restored by ARK Cleanup")
                list.add(BinEntry(slot.name, inside.name, File(home, inside.name).absolutePath, home.name + "/" + inside.name, bytes, count, inside.isDirectory,
                    slot.lastModified().takeIf { it > 0 } ?: now, "", inside.absolutePath))
                changed = true
            }
        }
        if (changed) save(list)
    }

    // ---------------------------------------------------------------- inside

    private fun prepare(dir: File) {
        if (!dir.isDirectory && !dir.mkdirs()) throw IOException("The bin could not be made.")
        val marker = File(dir, ".nomedia")   // keeps binned photos out of the gallery
        if (!marker.exists()) try { marker.createNewFile() } catch (e: IOException) { /* the bin still works */ }
    }

    private fun measure(f: File): Pair<Long, Int> {
        if (!f.isDirectory) return f.length() to 1
        var bytes = 0L; var count = 0
        for (c in f.listFiles() ?: emptyArray()) { val (b, n) = measure(c); bytes += b; count += n }
        return bytes to count
    }

    private fun load(): MutableList<BinEntry> {
        loaded?.let { return it }
        val list = ArrayList<BinEntry>()
        try {
            if (indexFile.exists()) {
                val arr = JSONArray(indexFile.readText())
                for (i in 0 until arr.length()) {
                    val o = arr.getJSONObject(i)
                    list.add(BinEntry(o.getString("id"), o.getString("name"), o.getString("origin"), o.optString("shown"), o.optLong("size"), o.optInt("files", 1),
                        o.optBoolean("isDir"), o.optLong("binnedAt"), o.optString("label"), o.getString("stored")))
                }
            }
        } catch (e: Exception) {
            // An unreadable list is rebuilt from the bin folders by reconcile().
        }
        loaded = list
        return list
    }

    private fun save(list: List<BinEntry>) {
        val arr = JSONArray()
        for (e in list) arr.put(JSONObject().put("id", e.id).put("name", e.name).put("origin", e.origin).put("shown", e.shown).put("size", e.size)
            .put("files", e.files).put("isDir", e.isDir).put("binnedAt", e.binnedAt).put("label", e.label).put("stored", e.stored))
        indexFile.parentFile?.mkdirs()
        val tmp = File(indexFile.parentFile, indexFile.name + ".tmp")
        tmp.writeText(arr.toString())
        if (!tmp.renameTo(indexFile)) { indexFile.delete(); if (!tmp.renameTo(indexFile)) throw IOException("The bin's list could not be saved.") }
    }
}

/**
 * Moves a file or a folder. A rename when both ends are on the same volume (instant); otherwise a
 * copy followed by removing the original. If the copy fails, the half-made copy is removed and the
 * original is untouched.
 */
@Throws(IOException::class)
fun moveTree(src: File, dst: File) {
    if (dst.exists()) throw IOException("Something with that name is already there.")
    if (src.renameTo(dst)) return
    try {
        copyTree(src, dst)
    } catch (e: IOException) {
        FileFolder.deleteTree(dst)
        throw e
    }
    if (!FileFolder.deleteTree(src)) {
        // The copy is complete but the original would not go: undo the copy rather than leave two.
        FileFolder.deleteTree(dst)
        throw IOException("It is read-only or in use right now.")
    }
}

@Throws(IOException::class)
fun copyTree(src: File, dst: File, check: () -> Unit = {}) {
    if (src.isDirectory) {
        if (!dst.mkdirs() && !dst.isDirectory) throw IOException("A folder could not be made.")
        for (c in src.listFiles() ?: throw IOException("A folder could not be read.")) copyTree(c, File(dst, c.name), check)
    } else {
        src.inputStream().use { input ->
            dst.outputStream().use { out ->
                val buf = ByteArray(256 * 1024)
                while (true) { check(); val n = input.read(buf); if (n < 0) break; out.write(buf, 0, n) }
            }
        }
        dst.setLastModified(src.lastModified())
    }
}
