/* Content fingerprints for duplicate detection. The same construction as pwa-app/app/js/hash.js,
 * so a file gets the same fingerprint in both apps.
 *
 * A phone cannot hold a 2 GB video in memory, so a large file is hashed in 4 MB pieces and the
 * fingerprint is the hash of the piece hashes. Equal bytes always give equal fingerprints, and it
 * stays collision-resistant.
 */
package co.immanuel.arkcleanup.core

import java.io.EOFException
import java.io.IOException
import java.io.InputStream
import java.security.MessageDigest

object Hasher {
    const val SAMPLE = 64 * 1024
    const val CHUNK = 4 * 1024 * 1024

    private fun sha() = MessageDigest.getInstance("SHA-256")

    private fun hex(b: ByteArray): String {
        val sb = StringBuilder(b.size * 2)
        for (x in b) { val v = x.toInt() and 0xff; sb.append(HEX[v ushr 4]).append(HEX[v and 15]) }
        return sb.toString()
    }
    private const val HEX = "0123456789abcdef"

    /** Fills `buf[0 until len]` or throws: a file that ends early changed while it was being read. */
    private fun readFully(input: InputStream, buf: ByteArray, len: Int) {
        var off = 0
        while (off < len) {
            val n = input.read(buf, off, len - off)
            if (n < 0) throw EOFException("changed during the check")
            off += n
        }
    }

    private fun skipFully(input: InputStream, count: Long) {
        var left = count
        while (left > 0) {
            val n = input.skip(left)
            if (n > 0) { left -= n; continue }
            if (input.read() < 0) throw EOFException("changed during the check")
            left--
        }
    }

    /**
     * A cheap first pass: the first and last 64 KB. Files that differ here cannot be duplicates.
     * A file small enough to fit entirely gets a "w:" (whole) key, which is already final.
     */
    @Throws(IOException::class)
    fun sampleKey(input: InputStream, size: Long): String {
        if (size <= 2L * SAMPLE) {
            val all = ByteArray(size.toInt())
            readFully(input, all, all.size)
            if (input.read() >= 0) throw IOException("changed during the check")
            return "w:" + hex(sha().digest(all))
        }
        val both = ByteArray(2 * SAMPLE)
        readFully(input, both, SAMPLE)
        skipFully(input, size - 2L * SAMPLE)
        val tail = ByteArray(SAMPLE)
        readFully(input, tail, SAMPLE)
        System.arraycopy(tail, 0, both, SAMPLE, SAMPLE)
        return "s:" + hex(sha().digest(both))
    }

    /** The whole file, piece by piece. `check` may throw to stop early. */
    @Throws(IOException::class)
    fun fullKey(input: InputStream, size: Long, check: () -> Unit = {}): String {
        val outer = sha()
        val buf = ByteArray(minOf(CHUNK.toLong(), maxOf(size, 1L)).toInt())
        var off = 0L
        while (off < size) {
            check()
            val len = minOf(CHUNK.toLong(), size - off).toInt()
            readFully(input, buf, len)
            val piece = sha()
            piece.update(buf, 0, len)
            outer.update(piece.digest())
            off += len
        }
        return "f:" + hex(outer.digest())
    }
}
