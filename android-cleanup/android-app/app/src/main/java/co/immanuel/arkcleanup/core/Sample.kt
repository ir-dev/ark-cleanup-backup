/* "Try it with sample files": a pretend phone built in ARK Cleanup's own private storage.
 *
 * It exists so anyone can see what ARK Cleanup finds and what removing feels like before trusting it
 * with real storage. The files are real (the scanner and the remover treat them like any other
 * folder) but tiny, so the sample uses a lower "big file" threshold. The list is the web app's
 * (pwa-app/app/js/sample.js): the two apps must find the same things in it.
 */
package co.immanuel.arkcleanup.core

import java.io.File

const val SAMPLE_ID = "sample"
const val SAMPLE_NAME = "Sample phone"

/** Thresholds scaled down to the sample's small files. */
fun sampleThresholds(base: Thresholds = Thresholds()) = base.copy(largeBytes = 300 * KB, dupMinBytes = 8 * KB)

/** path, size in KB, age in days, content seed. Two files with the same seed and size are identical. */
class SampleFile(val path: String, val kb: Int, val age: Int, val seed: Int)

val SAMPLE_FILES = listOf(
    SampleFile("DCIM/Camera/IMG_20260301_101500.jpg", 180, 250, 1),
    SampleFile("DCIM/Camera/IMG_20260301_101622.jpg", 175, 250, 2),
    SampleFile("DCIM/Camera/IMG_20261020_174400.jpg", 190, 22, 3),
    SampleFile("DCIM/Camera/VID_20250712_184500.mp4", 520, 480, 4),
    SampleFile("DCIM/Camera/IMG_20250101_120000_BURST001_COVER.jpg", 96, 310, 5),
    SampleFile("DCIM/Camera/IMG_20250101_120000_BURST002.jpg", 95, 310, 6),
    SampleFile("DCIM/Camera/IMG_20250101_120000_BURST003.jpg", 97, 310, 7),
    SampleFile("DCIM/Camera/IMG_20260210_090000.dng", 280, 270, 8),
    SampleFile("DCIM/Camera/IMG_20260210_090000.jpg", 120, 270, 9),
    SampleFile("DCIM/Camera/.trashed-1767225600-IMG_20251201_083000.jpg", 150, 12, 10),
    SampleFile("DCIM/Camera/.pending-1767225600-VID_20251130.mp4", 90, 20, 11),
    SampleFile("DCIM/.thumbnails/.thumbdata3--1967290299", 260, 300, 12),
    SampleFile("DCIM/.thumbnails/1700000001.jpg", 9, 300, 13),
    SampleFile("DCIM/.thumbnails/1700000002.jpg", 9, 200, 14),
    SampleFile("DCIM/.thumbnails/1700000003.jpg", 8, 40, 15),
    SampleFile("DCIM/Screenshots/Screenshot_20250301-101010.png", 64, 620, 16),
    SampleFile("DCIM/Screenshots/Screenshot_20250614-221530.png", 58, 515, 17),
    SampleFile("DCIM/Screenshots/Screenshot_20261103-081200.png", 61, 8, 18),
    SampleFile("Pictures/Instagram/IMG_20260301_101500.jpg", 180, 240, 1),
    SampleFile("Pictures/.thumbnails/1700000101.jpg", 10, 100, 19),
    SampleFile("Pictures/Holiday/beach.jpg", 140, 400, 20),
    SampleFile("Movies/Screen recordings/screen-20250220-193000.mp4", 210, 630, 21),
    SampleFile("Download/setup-game-v2.apk", 260, 40, 22),
    SampleFile("Download/holiday-pack.zip", 120, 200, 23),
    SampleFile("Download/bank-statement-2024.pdf", 40, 400, 24),
    SampleFile("Download/movie.mkv.crdownload", 200, 30, 25),
    SampleFile("Download/IMG_20260301_101500 (1).jpg", 180, 100, 1),
    SampleFile("Download/ticket.pdf", 30, 5, 26),
    SampleFile("Android/media/com.whatsapp/WhatsApp/Media/.Statuses/a1b2c3.jpg", 45, 0, 27),
    SampleFile("Android/media/com.whatsapp/WhatsApp/Media/.Statuses/d4e5f6.jpg", 48, 0, 28),
    SampleFile("Android/media/com.whatsapp/WhatsApp/Media/.Statuses/0a9b8c.mp4", 110, 0, 29),
    SampleFile("Android/media/com.whatsapp/WhatsApp/Media/WhatsApp Images/IMG-20240102-WA0001.jpg", 90, 600, 30),
    SampleFile("Android/media/com.whatsapp/WhatsApp/Media/WhatsApp Images/IMG-20240214-WA0019.jpg", 85, 560, 31),
    SampleFile("Android/media/com.whatsapp/WhatsApp/Media/WhatsApp Images/IMG-20261028-WA0004.jpg", 92, 14, 32),
    SampleFile("Android/media/com.whatsapp/WhatsApp/Media/WhatsApp Images/Sent/IMG-20250102-WA0007.jpg", 88, 300, 33),
    SampleFile("Android/media/com.whatsapp/WhatsApp/Media/WhatsApp Video/VID-20240505-WA0003.mp4", 360, 550, 34),
    SampleFile("Android/media/com.whatsapp/WhatsApp/Media/WhatsApp Documents/IMG_20260301_101622.jpg", 175, 60, 2),
    SampleFile("Android/media/com.whatsapp/WhatsApp/Databases/msgstore.db.crypt14", 240, 0, 35),
    SampleFile("Android/media/com.whatsapp/WhatsApp/Databases/msgstore-2026-11-10.1.db.crypt14", 238, 1, 36),
    SampleFile("Android/media/com.whatsapp/WhatsApp/Databases/msgstore-2026-11-09.1.db.crypt14", 237, 2, 37),
    SampleFile("Android/media/com.whatsapp/WhatsApp/Databases/msgstore-2026-11-08.1.db.crypt14", 236, 3, 38),
    SampleFile("Android/media/com.whatsapp/WhatsApp/.Shared/share-tmp-1", 22, 2, 39),
    SampleFile("Android/media/org.telegram.messenger/Telegram/Telegram Images/1_5123456789.jpg", 70, 90, 40),
    SampleFile("Android/media/org.telegram.messenger/Telegram/Telegram Images/1_5123456790.jpg", 72, 80, 41),
    SampleFile("Android/media/org.telegram.messenger/Telegram/Telegram Video/4_5123456791.mp4", 190, 75, 42),
    SampleFile("Documents/notes.txt", 2, 3, 43),
    SampleFile("Documents/.DS_Store", 6, 150, 44),
    SampleFile("Documents/Thumbs.db", 14, 150, 45),
    SampleFile("Music/favourite-song.mp3", 150, 700, 46),
)

/**
 * Photos that show the scene of another photo, a little changed, so "Similar photos" has a retake and
 * a burst to find (the web app's SAMPLE_SCENES): seed -> the scene's seed, pixels the subject moved
 * right and down, and how much lighter. Copies with the same seed stay identical.
 */
class SampleScene(val scene: Int, val dx: Int, val dy: Int, val lighter: Float)
val SAMPLE_SCENES = mapOf(2 to SampleScene(1, 2, 1, 0.03f), 6 to SampleScene(5, 1, 0, 0f), 7 to SampleScene(5, 2, 0, 0f))

/** Deterministic bytes: the same seed always gives the same content (xorshift, as in the web app). */
fun sampleBytes(seed: Int, n: Int): ByteArray {
    val out = ByteArray(n)
    var x = (seed + 1) * -1640531535   // 2654435761 as a 32-bit integer
    if (x == 0) x = 1
    for (i in 0 until n) {
        x = x xor (x shl 13)
        x = x xor (x ushr 17)
        x = x xor (x shl 5)
        out[i] = (x and 255).toByte()
    }
    return out
}

/**
 * Builds (or rebuilds) the pretend phone under `dir`. `picture(seed, isPng)` may supply a small real
 * image to put at the start of each photo, so the sample shows thumbnails; the same seed must give
 * the same bytes, or the duplicates stop being duplicates.
 */
fun buildSample(dir: File, now: Long, picture: ((seed: Int, png: Boolean) -> ByteArray?)? = null) {
    FileFolder.deleteTree(dir)
    for (s in SAMPLE_FILES) {
        val f = File(dir, s.path)
        f.parentFile?.mkdirs()
        val body = sampleBytes(s.seed, s.kb * 1024)
        val name = f.name
        val isJpg = name.endsWith(".jpg", true) || name.endsWith(".jpeg", true)
        val isPng = name.endsWith(".png", true)
        if (picture != null && (isJpg || isPng) && !name.startsWith(".thumbdata")) {
            // A picture followed by filler still opens as a picture, and stays byte-identical per seed.
            val pic = picture(s.seed, isPng)
            if (pic != null && pic.size < body.size) System.arraycopy(pic, 0, body, 0, pic.size)
        }
        f.writeBytes(body)
        f.setLastModified(now - s.age * DAY_MS)
    }
}
