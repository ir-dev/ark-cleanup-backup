/* ARK Cleanup for Android: similar photos, the pictures of one scene taken more than once.
 * A port of pwa-app/app/js/similar.js; ParityTest holds the two to the same answers.
 *
 *   fingerprint  the photo squeezed to 32 x 32 grey pixels, turned into its 8 x 8 coarsest patterns
 *                of light and dark (a cosine transform, as JPEG uses), and each of the 64 bits set when
 *                that pattern is stronger than the middle one (a "perceptual hash"). Half the bits are
 *                always set, so a sky or a shadow that many photos share does not make them alike.
 *   difference   how many of the 64 bits two photos disagree on, as a percentage
 *   groups       photos that are all within the chosen difference of one another (and, if asked,
 *                taken within a time window of one another), gathered around the photo with the most
 *                look-alikes. The best shot of each group comes first and is the one that stays.
 *
 * Exact copies are not this file's business: the scanner finds those byte for byte, and only the
 * copy that stays of each takes part here.
 */
package co.immanuel.arkcleanup.core

const val GRID = 32            // the photo is squeezed to GRID x GRID grey pixels
private const val LOW = 8      // and keeps the LOW x LOW coarsest patterns of its cosine transform
const val BITS = 64

/** The variation the person may choose, in percent of the fingerprint. */
object Pct { const val MIN = 1; const val MAX = 30; const val STANDARD = 10 }

/** Photos smaller than this are icons, stickers and previews rather than photos. */
const val SIMILAR_MIN_BYTES = 16 * 1024L

/** "Taken within": how far apart in time two photos of one group may be. 0 is any time. */
val WINDOWS = listOf(0L to "Any time", 60_000L to "Within a minute", 600_000L to "Within 10 minutes", 3_600_000L to "Within an hour", 86_400_000L to "Within a day")

object SimilarPlain {
    const val LABEL = "Similar photos"
    const val WHAT = "A photo of the same scene as another one that stays: a retake, a burst frame or a near copy."
    const val AFTER = "The best shot of the group stays. Look before you remove: only you can tell which one you like."
}

// ------------------------------------------------------------------ which files take part

/**
 * Can this file from the scan take part? A picture, big enough to be a photo, not something an app
 * needs, not a scrap that goes anyway, and not the spare copy of an exact duplicate.
 */
fun isCandidate(name: String, size: Long, isProtected: Boolean, leave: Boolean, alias: Boolean, dup: String, hit: Hit?): Boolean {
    if (mediaKind(name) != "image") return false
    if (size < SIMILAR_MIN_BYTES || isProtected || leave || alias || dup.isNotEmpty()) return false
    if (hit != null && hit !== LEAVE && PLAIN[hit.category]?.tier == 1) return false
    return true
}

fun FileRec.isCandidate(): Boolean = isCandidate(name, size, isProtected, leave, alias, dup, hit)

/** The photos of a check that a search may compare, in path order (the order the web app hands them back in). */
fun similarCandidates(res: ScanResult): List<FileRec> = res.files.filter { !it.gone && it.isCandidate() }

// ------------------------------------------------------------------ fingerprint

/** Grey level 0..255 of one pixel: 0.299 R + 0.587 G + 0.114 B, rounded, in whole numbers. */
fun grey(r: Int, g: Int, b: Int): Int = (299 * r + 587 * g + 114 * b + 500) / 1000

/** Grey levels of ARGB pixels, as Bitmap.getPixels gives them. */
fun greyOfArgb(px: IntArray): IntArray = IntArray(px.size) { val c = px[it]; grey((c ushr 16) and 255, (c ushr 8) and 255, c and 255) }

/**
 * The cosine table, in whole numbers (times 4096), so that every sum below is exact and the same as
 * the web app's. StrictMath is the same fdlibm the browser's Math.cos is built on.
 */
private val COS: Array<LongArray> = Array(LOW) { k -> LongArray(GRID) { n -> Math.round(4096 * StrictMath.cos(Math.PI * (2 * n + 1) * k / (2 * GRID))) } }

private const val HEX = "0123456789abcdef"

/** The 64-bit perceptual hash of a GRID x GRID grey picture, as 16 hex digits, coarsest pattern first. */
fun phash(grey: IntArray): String {
    require(grey.size == GRID * GRID) { "a fingerprint needs $GRID x $GRID grey pixels" }
    // Rows first: for each row, how strongly each horizontal pattern is in it.
    val rows = Array(GRID) { y -> LongArray(LOW) { u -> var sum = 0L; for (x in 0 until GRID) sum += grey[y * GRID + x] * COS[u][x]; sum } }
    // Then down the columns: the strength of each of the 8 x 8 patterns, coarsest first.
    val coef = LongArray(BITS)
    for (v in 0 until LOW) for (u in 0 until LOW) {
        var sum = 0L
        for (y in 0 until GRID) sum += COS[v][y] * rows[y][u]
        coef[v * LOW + u] = sum
    }
    val sorted = coef.sortedArray()
    val twiceMedian = sorted[31] + sorted[32]
    var bits = 0L
    for (k in 0 until BITS) if (2 * coef[k] > twiceMedian) bits = bits or (1L shl (63 - k))
    val sb = StringBuilder(16)
    for (i in 15 downTo 0) sb.append(HEX[((bits ushr (i * 4)) and 15).toInt()])
    return sb.toString()
}

/** The grid turned the way the photo is meant to be seen (EXIF orientation 1-8), as browsers draw it. */
fun upright(g: IntArray, orientation: Int): IntArray {
    if (orientation !in 2..8) return g
    val n = GRID
    val out = IntArray(n * n)
    for (y in 0 until n) for (x in 0 until n) {
        val sx: Int; val sy: Int
        when (orientation) {
            2 -> { sx = n - 1 - x; sy = y }            // mirrored
            3 -> { sx = n - 1 - x; sy = n - 1 - y }    // upside down
            4 -> { sx = x; sy = n - 1 - y }            // mirrored upside down
            5 -> { sx = y; sy = x }                    // mirrored, on its side
            6 -> { sx = y; sy = n - 1 - x }            // on its side: turn right
            7 -> { sx = n - 1 - y; sy = n - 1 - x }    // mirrored, on its other side
            else -> { sx = n - 1 - y; sy = x }         // 8, on its other side: turn left
        }
        out[y * n + x] = g[sy * n + sx]
    }
    return out
}

// ------------------------------------------------------------------ difference

private val HEX16 = Regex("^[0-9a-f]{16}$")

fun hashBits(h: String): Long = java.lang.Long.parseUnsignedLong(h, 16)

/** How many of the 64 bits two fingerprints disagree on. */
fun distance(a: String, b: String): Int = java.lang.Long.bitCount(hashBits(a) xor hashBits(b))

fun clampPct(pct: Int): Int = pct.coerceIn(Pct.MIN, Pct.MAX)

/** The most bits two photos may disagree on at this percentage. 10% allows 6 of 64. */
fun limitBits(pct: Int): Int = clampPct(pct) * BITS / 100

/** Bits as a whole percentage, rounded half up: 6 bits is 9%. */
fun pctOf(bits: Int): Int = (bits * 100 + BITS / 2) / BITS

/** The frame the camera picked as the cover of a burst: the rules keep it, so it is the best shot here too. */
fun isBurstCover(name: String?): Boolean = name != null && name.contains("burst", ignoreCase = true) && name.contains("cover", ignoreCase = true)

// ------------------------------------------------------------------ groups

/** One photo with its fingerprint. `rank` is keeperRank of its place (lower is better); `rec` is the file, when there is one. */
class SimPhoto(val id: String, val name: String, val hash: String, val size: Long, val mtime: Long, val rank: Int, val rec: FileRec? = null)

/** A photo in a group: how far it is from the group's best shot. */
class SimMember(val photo: SimPhoto, val bits: Int, val pct: Int)

/**
 * members  the best shot first (bits 0), then the others by how far they are from it
 * bits     the largest difference between any two members; alike is 100 minus it in percent
 * spare    bytes of every member but the best; span: milliseconds from the first to the last taken
 */
class SimGroup(val key: String, val members: List<SimMember>, val bits: Int, val alike: Int, val spare: Long, val span: Long)

/** Groups of look-alikes, most alike first. Photos without a fingerprint are left out. */
fun groupSimilar(photos: List<SimPhoto>, pct: Int, windowMs: Long = 0): List<SimGroup> {
    val limit = limitBits(pct)
    val win = maxOf(0L, windowMs)
    val list = photos.filter { HEX16.matches(it.hash) }.sortedWith { a, b -> a.id.compareTo(b.id) }
    val n = list.size
    val h = LongArray(n) { hashBits(list[it].hash) }
    fun dist(i: Int, j: Int) = java.lang.Long.bitCount(h[i] xor h[j])
    fun near(i: Int, j: Int) = win == 0L || Math.abs(list[i].mtime - list[j].mtime) <= win

    // Every pair close enough. With a time window only photos close in time are compared.
    val nb = Array(n) { ArrayList<IntArray>() }
    fun link(i: Int, j: Int) { val d = dist(i, j); if (d <= limit) { nb[i].add(intArrayOf(j, d)); nb[j].add(intArrayOf(i, d)) } }
    if (win > 0) {
        val byTime = (0 until n).sortedWith { a, b -> list[a].mtime.compareTo(list[b].mtime).let { if (it != 0) it else list[a].id.compareTo(list[b].id) } }
        for (a in 0 until n) {
            var b = a + 1
            while (b < n && list[byTime[b]].mtime - list[byTime[a]].mtime <= win) { link(byTime[a], byTime[b]); b++ }
        }
    } else {
        for (i in 0 until n) for (j in i + 1 until n) link(i, j)
    }

    // The photo with the most look-alikes starts a group; the closest look-alikes join while they stay
    // within the limit of everyone already in it. Nobody is in two groups.
    val deg = IntArray(n) { nb[it].size }
    val sum = IntArray(n) { nb[it].sumOf { e -> e[1] } }
    val order = (0 until n).filter { deg[it] > 0 }.sortedWith { a, b ->
        var c = deg[b].compareTo(deg[a])
        if (c == 0) c = sum[a].compareTo(sum[b])
        if (c == 0) c = list[a].id.compareTo(list[b].id)
        c
    }
    val taken = BooleanArray(n)
    val out = ArrayList<SimGroup>()
    for (c in order) {
        if (taken[c]) continue
        val members = arrayListOf(c)
        val cands = nb[c].filter { !taken[it[0]] }.sortedWith { x, y -> x[1].compareTo(y[1]).let { if (it != 0) it else list[x[0]].id.compareTo(list[y[0]].id) } }
        for (e in cands) {
            val j = e[0]
            if (members.all { m -> dist(m, j) <= limit && near(m, j) }) members.add(j)
        }
        if (members.size < 2) continue
        for (m in members) taken[m] = true

        // The best shot: a burst's cover, then the biggest file (more detail survives in it), then the
        // person's own folders, then the oldest.
        val best = members.sortedWith { a, b ->
            var r = (if (isBurstCover(list[b].name)) 1 else 0).compareTo(if (isBurstCover(list[a].name)) 1 else 0)
            if (r == 0) r = list[b].size.compareTo(list[a].size)
            if (r == 0) r = list[a].rank.compareTo(list[b].rank)
            if (r == 0) r = list[a].mtime.compareTo(list[b].mtime)
            if (r == 0) r = list[a].id.compareTo(list[b].id)
            r
        }[0]
        val rest = members.filter { it != best }.sortedWith { a, b -> dist(best, a).compareTo(dist(best, b)).let { if (it != 0) it else list[a].id.compareTo(list[b].id) } }
        val ordered = listOf(best) + rest
        var worst = 0; var first = Long.MAX_VALUE; var last = Long.MIN_VALUE; var spare = 0L
        for (x in ordered.indices) {
            val p = list[ordered[x]]
            first = minOf(first, p.mtime); last = maxOf(last, p.mtime)
            if (x > 0) spare += p.size
            for (y in x + 1 until ordered.size) worst = maxOf(worst, dist(ordered[x], ordered[y]))
        }
        out.add(SimGroup(list[best].id, ordered.map { i -> val bits = if (i == best) 0 else dist(best, i); SimMember(list[i], bits, pctOf(bits)) }, worst, 100 - pctOf(worst), spare, last - first))
    }
    return out.sortedWith { a, b ->
        var c = a.bits.compareTo(b.bits)
        if (c == 0) c = b.spare.compareTo(a.spare)
        if (c == 0) c = a.key.compareTo(b.key)
        c
    }
}

/** Plain words for how far apart in time a group was taken. */
fun spanText(ms: Long): String {
    fun say(n: Long, word: String) = "$n $word" + if (n == 1L) "" else "s"
    fun up(a: Long, b: Long) = (a + b - 1) / b
    return when {
        ms < 1000 -> "taken at the same moment"
        ms < 60_000 -> "taken within " + say(up(ms, 1000), "second")
        ms < 3_600_000 -> "taken within " + say(up(ms, 60_000), "minute")
        ms < 86_400_000 -> "taken within " + say(up(ms, 3_600_000), "hour")
        else -> "taken " + say(up(ms, 86_400_000), "day") + " apart"
    }
}
