/* Small previews for the lists. Made on the phone from the file itself, kept in memory only. */
package co.immanuel.arkcleanup.data

import android.content.Context
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.graphics.Canvas
import android.graphics.LinearGradient
import android.graphics.Paint
import android.graphics.Point
import android.graphics.Shader
import android.media.ThumbnailUtils
import android.os.Build
import android.provider.DocumentsContract
import android.provider.MediaStore
import android.util.LruCache
import android.util.Size
import androidx.core.graphics.createBitmap
import androidx.core.net.toUri
import co.immanuel.arkcleanup.core.Entry
import co.immanuel.arkcleanup.core.Folder
import co.immanuel.arkcleanup.core.SAMPLE_SCENES
import co.immanuel.arkcleanup.core.SampleScene
import co.immanuel.arkcleanup.core.mediaKind
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.sync.Semaphore
import kotlinx.coroutines.sync.withPermit
import kotlinx.coroutines.withContext
import java.io.ByteArrayOutputStream
import java.io.File

object Thumbs {
    private val cache = object : LruCache<String, Bitmap>(12 * 1024 * 1024) {
        override fun sizeOf(key: String, value: Bitmap): Int = value.byteCount
    }
    private val missing = HashSet<String>()
    private val gate = Semaphore(3)

    fun cached(folder: Folder, e: Entry, px: Int): Bitmap? = cache.get(key(folder, e, px))
    private fun key(folder: Folder, e: Entry, px: Int) = folder.location + "/" + e.name + "@" + e.mtime + "@" + px

    /** A preview no larger than px on each side, or null when the file has none. */
    suspend fun load(ctx: Context, folder: Folder, e: Entry, px: Int): Bitmap? {
        val k = key(folder, e, px)
        cache.get(k)?.let { return it }
        if (synchronized(missing) { k in missing }) return null
        val kind = mediaKind(e.name)
        if (kind.isEmpty()) return null
        val bmp = gate.withPermit {
            withContext(Dispatchers.IO) {
                try { make(ctx, folder, e, kind, px) } catch (x: Exception) { null } catch (x: OutOfMemoryError) { null }
            }
        }
        if (bmp != null) cache.put(k, bmp) else synchronized(missing) { if (missing.size > 5000) missing.clear(); missing.add(k) }
        return bmp
    }

    private fun make(ctx: Context, folder: Folder, e: Entry, kind: String, px: Int): Bitmap? {
        val file = folder.file(e)
        if (file != null) {
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
                val size = Size(px, px)
                return when (kind) {
                    "image" -> ThumbnailUtils.createImageThumbnail(file, size, null)
                    "video" -> ThumbnailUtils.createVideoThumbnail(file, size, null)
                    else -> ThumbnailUtils.createAudioThumbnail(file, size, null)
                }
            }
            return when (kind) {
                "image" -> decodeSmall(file, px)
                "video" -> @Suppress("DEPRECATION") ThumbnailUtils.createVideoThumbnail(file.path, MediaStore.Video.Thumbnails.MINI_KIND)
                else -> null
            }
        }
        val uri = folder.uri(e)?.toUri() ?: return null
        return if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) ctx.contentResolver.loadThumbnail(uri, Size(px, px), null)
        else DocumentsContract.getDocumentThumbnail(ctx.contentResolver, uri, Point(px, px), null)
    }

    private fun decodeSmall(file: File, px: Int): Bitmap? {
        val bounds = BitmapFactory.Options().apply { inJustDecodeBounds = true }
        BitmapFactory.decodeFile(file.path, bounds)
        if (bounds.outWidth <= 0) return null
        var sample = 1
        while (bounds.outWidth / (sample * 2) >= px && bounds.outHeight / (sample * 2) >= px) sample *= 2
        return BitmapFactory.decodeFile(file.path, BitmapFactory.Options().apply { inSampleSize = sample })
    }

    /** A small real picture for the sample files, so the sample shows previews. The same seed always gives the same bytes. */
    fun samplePicture(seed: Int, png: Boolean): ByteArray? = try {
        val sc = SAMPLE_SCENES[seed] ?: SampleScene(seed, 0, 0, 0f)   // a retake or a burst frame draws its scene, a little changed
        var x = (sc.scene + 1) * -1640531535
        if (x == 0) x = 1
        fun next(): Int { x = x xor (x shl 13); x = x xor (x ushr 17); x = x xor (x shl 5); return x and 0x7fffffff }
        val bmp = createBitmap(160, 120)
        val canvas = Canvas(bmp)
        val h = (next() % 360).toFloat()
        val paint = Paint(Paint.ANTI_ALIAS_FLAG)
        paint.shader = LinearGradient(0f, 0f, 160f, 120f, android.graphics.Color.HSVToColor(floatArrayOf(h, 0.55f, 0.85f)),
            android.graphics.Color.HSVToColor(floatArrayOf((h + 70) % 360, 0.7f, 0.5f)), Shader.TileMode.CLAMP)
        canvas.drawRect(0f, 0f, 160f, 120f, paint)
        paint.shader = null
        for (i in 0 until 4) {
            paint.color = android.graphics.Color.HSVToColor(140, floatArrayOf((h + 150 + i * 40) % 360, 0.35f, 1f))
            canvas.drawCircle((next() % 160 + sc.dx).toFloat(), (next() % 120 + sc.dy).toFloat(), 10f + (next() % 26), paint)
        }
        if (sc.lighter > 0) { paint.color = android.graphics.Color.argb((255 * sc.lighter).toInt(), 255, 255, 255); canvas.drawRect(0f, 0f, 160f, 120f, paint) }
        val out = ByteArrayOutputStream()
        bmp.compress(if (png) Bitmap.CompressFormat.PNG else Bitmap.CompressFormat.JPEG, 80, out)
        bmp.recycle()
        out.toByteArray()
    } catch (e: Exception) { null }
}
