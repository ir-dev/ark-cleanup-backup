/* Fingerprints of photos for "Similar photos" (core/Similar.kt), drawn on the phone and remembered.
 * The same steps as the web app's photos.js: the photo is drawn small, squeezed to 32 x 32 grey
 * pixels the right way up, and turned into a 64-bit fingerprint.
 *
 * Each file is drawn once. Its fingerprint is kept in ARK Cleanup's own storage under the file's place,
 * name, size and date, and drawn again only when one of those changes. Nothing leaves the phone.
 */
package co.immanuel.arkcleanup.data

import android.content.Context
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import androidx.core.graphics.scale
import androidx.exifinterface.media.ExifInterface
import co.immanuel.arkcleanup.core.Entry
import co.immanuel.arkcleanup.core.FileRec
import co.immanuel.arkcleanup.core.Folder
import co.immanuel.arkcleanup.core.GRID
import co.immanuel.arkcleanup.core.extOf
import co.immanuel.arkcleanup.core.greyOfArgb
import co.immanuel.arkcleanup.core.phash
import co.immanuel.arkcleanup.core.upright
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.async
import kotlinx.coroutines.awaitAll
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.withContext
import java.io.File
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.atomic.AtomicInteger

object Fingerprints {
    /** A new number whenever Similar.kt makes fingerprints differently. */
    private const val FILE = "fingerprints-1.tsv"
    private const val KEEP_AT_MOST = 40000
    private val EXIF_EXT = setOf("jpg", "jpeg", "heic", "heif", "webp", "png")

    class Outcome(val prints: Map<String, String>, val failed: Int, val made: Int, val reused: Int)

    /** The key a fingerprint is remembered under; null for a name a line of text cannot hold. */
    private fun key(r: FileRec): String? {
        val k = r.dir.folder.location + "/" + r.name + "|" + r.size + "|" + r.mtime
        return if (k.any { it == '\t' || it == '\n' || it == '\r' }) null else k
    }

    private fun load(ctx: Context): HashMap<String, String> {
        val out = LinkedHashMap<String, String>()
        try {
            File(ctx.filesDir, FILE).takeIf { it.isFile }?.forEachLine { line ->
                val cut = line.lastIndexOf('\t')
                if (cut > 0 && line.length - cut == 17) out[line.substring(0, cut)] = line.substring(cut + 1)
            }
        } catch (e: Exception) { /* a damaged list is drawn again */ }
        return out
    }

    private fun save(ctx: Context, map: Map<String, String>) {
        try {
            val tmp = File(ctx.filesDir, "$FILE.tmp")
            tmp.bufferedWriter().use { w -> for ((k, v) in map) { w.write(k); w.write("\t"); w.write(v); w.write("\n") } }
            tmp.renameTo(File(ctx.filesDir, FILE))
        } catch (e: Exception) { /* next time they are drawn again */ }
    }

    /**
     * Fingerprints for these photos, by FileRec id: remembered ones at once, the others drawn three at a time.
     * Stopping (cancelling the coroutine) keeps what was drawn so far for next time.
     */
    suspend fun all(ctx: Context, photos: List<FileRec>, onProgress: (done: Int, total: Int, current: String) -> Unit): Outcome = withContext(Dispatchers.IO) {
        val saved = load(ctx)
        val prints = ConcurrentHashMap<String, String>()
        val fresh = ConcurrentHashMap<String, String>()
        val todo = ArrayList<FileRec>()
        for (r in photos) {
            val k = key(r)
            val h = if (k != null) saved[k] else null
            if (h != null) { prints[r.id] = h; fresh[k!!] = h } else todo.add(r)
        }
        val reused = prints.size
        val done = AtomicInteger(reused)
        val failed = AtomicInteger(0)
        val made = AtomicInteger(0)
        val next = AtomicInteger(0)
        onProgress(done.get(), photos.size, "")
        try {
            coroutineScope {
                (0 until minOf(3, maxOf(1, todo.size))).map {
                    async {
                        while (true) {
                            ensureActive()
                            val i = next.getAndIncrement()
                            if (i >= todo.size) break
                            val r = todo[i]
                            val h = try { make(r.dir.folder, r.entry, r.size) } catch (e: Exception) { null } catch (e: OutOfMemoryError) { null }
                            if (h != null) { prints[r.id] = h; key(r)?.let { fresh[it] = h }; made.incrementAndGet() } else failed.incrementAndGet()
                            onProgress(done.incrementAndGet(), photos.size, r.path)
                        }
                    }
                }.awaitAll()
            }
        } finally {
            withContext(NonCancellable) {
                // Keep what this search used, then older entries (other places) up to the limit.
                val keep = LinkedHashMap<String, String>(fresh)
                for ((k, v) in saved) { if (keep.size >= KEEP_AT_MOST) break; keep.putIfAbsent(k, v) }
                save(ctx, keep)
            }
        }
        Outcome(HashMap(prints), failed.get(), made.get(), reused)
    }

    /** The fingerprint of one picture, or null when Android cannot draw it. Only while it is still the size the check saw. */
    fun make(folder: Folder, e: Entry, size: Long): String? {
        val st = folder.stat(e) ?: return null
        if (st.size != size) return null
        val bounds = BitmapFactory.Options().apply { inJustDecodeBounds = true }
        folder.open(e).use { BitmapFactory.decodeStream(it, null, bounds) }
        if (bounds.outWidth <= 0 || bounds.outHeight <= 0) return null
        var sample = 1
        while (bounds.outWidth / (sample * 2) >= GRID * 4 && bounds.outHeight / (sample * 2) >= GRID * 4) sample *= 2
        val opts = BitmapFactory.Options().apply { inSampleSize = sample; inPreferredConfig = Bitmap.Config.ARGB_8888 }
        val big = folder.open(e).use { BitmapFactory.decodeStream(it, null, opts) } ?: return null
        val small = smallDown(big)
        val px = IntArray(GRID * GRID)
        small.getPixels(px, 0, GRID, 0, 0, GRID, GRID)
        small.recycle()
        val orientation = if (extOf(e.name) in EXIF_EXT) try {
            folder.open(e).use { ExifInterface(it).getAttributeInt(ExifInterface.TAG_ORIENTATION, ExifInterface.ORIENTATION_NORMAL) }
        } catch (x: Exception) { ExifInterface.ORIENTATION_NORMAL } else ExifInterface.ORIENTATION_NORMAL
        return phash(upright(greyOfArgb(px), orientation))
    }

    /** Down to the grid in halving steps, each averaging neighbours, as the browser's smooth scaling does. */
    private fun smallDown(src: Bitmap): Bitmap {
        var cur = src
        for (side in intArrayOf(GRID * 4, GRID * 2, GRID)) {
            val next = cur.scale(side, side)
            if (next !== cur) cur.recycle()
            cur = next
        }
        return cur
    }
}
