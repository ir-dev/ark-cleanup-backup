/* Move to a drive: the pure rules every ARK Cleanup app shares (move-spec/SPEC.md).
 *
 * A port of mac-cleanup/ark_cleanup/movecore.py, which is the reference. MoveVectorsTest checks every
 * answer against move-vectors.json, which move-spec/make_vectors.py writes from that Python. Change a
 * rule there first, regenerate, then change this file until the test passes. No Android classes, and
 * never InetAddress on text: a name must never be looked up by accident here.
 */
package co.immanuel.arkcleanup.core

object MoveCore {
    const val CHUNK = 4 * 1024 * 1024
    const val FAT_LIMIT = 4294967295L
    const val TIGHT_BYTES = 500L * 1024 * 1024
    const val ROOT = "ARK Cleanup"
    const val MARKER = ".ark-destination"
    const val INDEX = ".ark-index.json"
    const val PART_SUFFIX = ".ark-part"
    private const val MAX_NAME = 200
    private val FAT_NAMES = setOf("fat", "fat16", "fat32", "vfat", "msdos")
    private const val FORBIDDEN = "\\/:*?\"<>|"
    private val RESERVED = setOf("CON", "PRN", "AUX", "NUL") + (1..9).map { "COM$it" } + (1..9).map { "LPT$it" }

    // ------------------------------------------------------------------ the home network

    /** Four numbers 0-255, plain decimal, no leading zeros. Null for anything else. */
    fun parseV4(s: String): IntArray? {
        val parts = s.split('.')
        if (parts.size != 4) return null
        val out = IntArray(4)
        for ((i, p) in parts.withIndex()) {
            if (p.isEmpty() || p.length > 3 || p.any { it !in '0'..'9' }) return null
            if (p.length > 1 && p[0] == '0') return null
            val v = p.toInt()
            if (v > 255) return null
            out[i] = v
        }
        return out
    }

    /** Eight 16-bit groups, with "::" and a dotted IPv4 tail allowed. Null for anything else. */
    fun parseV6(s: String): IntArray? {
        if (s.isEmpty() || s.count { it == ':' } < 2) return null
        val dbl = s.indexOf("::")
        if (dbl >= 0 && s.indexOf("::", dbl + 1) >= 0) return null
        fun groups(part: String, allowV4Tail: Boolean): List<Int>? {
            if (part.isEmpty()) return emptyList()
            val pieces = part.split(':')
            val out = ArrayList<Int>()
            for ((i, p) in pieces.withIndex()) {
                if (i == pieces.lastIndex && allowV4Tail && p.contains('.')) {
                    val v4 = parseV4(p) ?: return null
                    out.add(v4[0] shl 8 or v4[1]); out.add(v4[2] shl 8 or v4[3])
                    continue
                }
                if (p.isEmpty() || p.length > 4 || p.any { it.lowercaseChar() !in "0123456789abcdef" }) return null
                out.add(p.toInt(16))
            }
            return out
        }
        val g: List<Int>
        if (dbl >= 0) {
            val head = groups(s.substring(0, dbl), false) ?: return null
            val tail = groups(s.substring(dbl + 2), true) ?: return null
            if (head.size + tail.size > 7) return null
            g = head + List(8 - head.size - tail.size) { 0 } + tail
        } else {
            g = groups(s, true) ?: return null
            if (g.size != 8) return null
        }
        return g.toIntArray()
    }

    private fun homeV4(a: IntArray): Boolean = a[0] == 10 || (a[0] == 172 && a[1] in 16..31) || (a[0] == 192 && a[1] == 168) ||
        (a[0] == 169 && a[1] == 254) || a[0] == 127

    /**
     * True for an address on the home network (or this device itself); false for everything else, names included.
     * Private IPv4, link-local, IPv6 unique-local and loopback. An IPv4-mapped IPv6 address counts as its IPv4 address;
     * an IPv6 zone ("%wlan0") is ignored. A host name is never accepted here: resolve it first and check every address.
     */
    fun isHomeAddress(text: String?): Boolean {
        if (text == null) return false
        var s = text.trim()
        if (s.startsWith("[") && s.endsWith("]")) s = s.substring(1, s.length - 1)
        s = s.substringBefore('%')
        parseV4(s)?.let { return homeV4(it) }
        val g = parseV6(s) ?: return false
        if (g.take(5).all { it == 0 } && g[5] == 0xffff) return homeV4(intArrayOf(g[6] shr 8, g[6] and 0xff, g[7] shr 8, g[7] and 0xff))
        if (g.take(7).all { it == 0 } && g[7] == 1) return true            // ::1
        if (g[0] and 0xffc0 == 0xfe80) return true                           // fe80::/10
        return g[0] and 0xfe00 == 0xfc00                                     // fc00::/7
    }

    // ------------------------------------------------------------------ names on the drive

    private fun cps(s: String): IntArray = s.codePoints().toArray()
    private fun str(cp: IntArray, from: Int = 0, to: Int = cp.size): String = String(cp, from, to - from)

    private fun trimEnd(name: String): String {
        var e = name.length
        while (e > 0 && (name[e - 1] == ' ' || name[e - 1] == '.')) e--
        return name.substring(0, e)
    }

    /** A file or folder name every drive accepts. The rules, step by step, are in movecore.py's safe_name. */
    fun safeName(name: String): String {
        val sb = StringBuilder()
        for (cp in cps(name)) if (cp < 0x20 || (cp < 0x80 && FORBIDDEN.indexOf(cp.toChar()) >= 0)) sb.append('_') else sb.appendCodePoint(cp)
        var out = trimEnd(sb.toString())
        val c = cps(out)
        if (c.size > MAX_NAME) {
            val dot = out.lastIndexOf('.')
            // positions in code points
            val dotCp = if (dot > 0) out.codePointCount(0, dot) else -1
            val extLen = if (dotCp > 0) c.size - dotCp else 0
            out = if (extLen in 1..20) str(c, 0, minOf(dotCp, MAX_NAME - extLen)) + str(c, dotCp) else str(c, 0, MAX_NAME)
            out = trimEnd(out)
        }
        if (out.isEmpty()) out = "_"
        if (out.substringBefore('.').uppercase() in RESERVED) out = "_$out"
        return out
    }

    fun deviceFolder(device: String?): String {
        val d = (device ?: "").trim()
        return if (d.isEmpty()) "This device" else safeName(d)
    }

    /** Where a file goes on the drive, "/"-separated from the drive's top folder. */
    fun remotePath(device: String?, relative: String): String {
        val parts = relative.replace('\\', '/').split('/').filter { it.isNotEmpty() }.map(::safeName).ifEmpty { listOf("_") }
        return (listOf(ROOT, deviceFolder(device)) + parts).joinToString("/")
    }

    fun partName(name: String): String = ".$name$PART_SUFFIX"

    fun collisionName(name: String, n: Int): String {
        val dot = name.lastIndexOf('.')
        return if (dot > 0) name.substring(0, dot) + " ($n)" + name.substring(dot) else "$name ($n)"
    }

    // ------------------------------------------------------------------ resuming

    fun resumeFrom(journalOffset: Long, partSize: Long, chunk: Long = CHUNK.toLong()): Long {
        if (partSize < 0 || journalOffset <= 0 || chunk <= 0) return 0
        val o = minOf(journalOffset, partSize)
        return (o / chunk) * chunk
    }

    fun chunkCount(size: Long, chunk: Long = CHUNK.toLong()): Long = if (size <= 0) 0 else (size + chunk - 1) / chunk

    // ------------------------------------------------------------------ room on the drive

    class FitItem(val id: String, val size: Long)
    data class Fit(val fits: Boolean, val unknown: Boolean, val needed: Long, val overBy: Long, val tooBig: List<String>, val pick: List<String>)

    private fun withSlack(total: Long): Long = total + (total + 99) / 100

    fun fitCheck(free: Long, items: List<FitItem>, fs: String?): Fit {
        val fat = isFat(fs)
        val tooBig = items.filter { fat && it.size > FAT_LIMIT }.map { it.id }
        val eligible = items.filter { !(fat && it.size > FAT_LIMIT) }
        val total = eligible.sumOf { it.size }
        val needed = withSlack(total)
        val unknown = free < 0
        val order = eligible.sortedWith(compareByDescending<FitItem> { it.size }.thenBy { it.id })
        val pick = if (unknown) order.map { it.id } else {
            val out = ArrayList<String>()
            var running = 0L
            for (it in order) { val s = running + it.size; if (withSlack(s) <= free) { out.add(it.id); running = s } }
            out
        }
        return Fit(tooBig.isEmpty() && (unknown || needed <= free), unknown, needed, if (unknown) 0 else maxOf(0, needed - free), tooBig, pick)
    }

    /** A drive format that cannot hold a file over FAT_LIMIT. */
    fun isFat(fs: String?): Boolean = (fs ?: "").trim().lowercase() in FAT_NAMES

    fun deviceSpaceTight(free: Long, total: Long): Boolean = free < TIGHT_BYTES || (total > 0 && free * 50 < total)

    // ------------------------------------------------------------------ time

    data class Estimate(val seconds: Long, val low: Long, val high: Long)

    private fun roundHalfUp(x: Double): Long = kotlin.math.floor(x + 0.5).toLong()

    fun estimate(bytesLeft: Long, filesLeft: Long, writeBps: Double, readBps: Double, perFileS: Double, verify: Boolean = true, cv: Double = 0.0): Estimate? {
        if (writeBps <= 0) return null
        val r = if (readBps > 0) readBps else writeBps
        var seconds = bytesLeft / writeBps
        if (verify) seconds += bytesLeft / r
        seconds += filesLeft * perFileS
        val spread = minOf(0.6, maxOf(0.1, cv))
        return Estimate(roundHalfUp(seconds), roundHalfUp(seconds * (1 - spread / 2)), roundHalfUp(seconds * (1 + spread)))
    }

    private fun minutes(x: Long): Long = maxOf(1, (x + 59) / 60)

    private fun hm(x: Long): String {
        val total = minutes(x)
        val h = total / 60; val m = total % 60
        return if (h == 0L) "$m min" else if (m == 0L) "$h h" else "$h h $m min"
    }

    fun etaText(low: Long, high: Long): String {
        if (high < 60) return "Less than a minute left"
        if (high < 3600) {
            val lo = minutes(low); val hi = minutes(high)
            return if (lo == hi) "About $lo min left" else "About $lo–$hi min left"
        }
        val a = hm(low); val b = hm(high)
        return if (a == b) "About $a left" else "About $a to $b left"
    }

    /** The time before a move starts: etaText without its trailing " left". */
    fun etaBefore(low: Long, high: Long): String = etaText(low, high).removeSuffix(" left")

    // ------------------------------------------------------------------ what is slowing it down

    class Sample(
        val rssi: Int? = null, val linkMbps: Int? = null, val band: String? = null, val throughputBps: Double? = null,
        val stalledSeconds: Double? = null, val battery: Int? = null, val charging: Boolean? = null, val hot: Boolean? = null,
    )

    fun diagnose(s: Sample): List<String> {
        val codes = ArrayList<String>()
        val stalled = (s.stalledSeconds ?: 0.0) >= 20
        val weak = s.rssi != null && s.rssi < -70
        if (stalled) codes.add("stalled")
        if (weak) codes.add("weak_wifi")
        if (s.band == "2.4" && !weak) codes.add("slow_band")
        if (!stalled && !weak && s.linkMbps != null && s.linkMbps > 0 && s.throughputBps != null && s.throughputBps * 8 < s.linkMbps * 150000.0) codes.add("slow_drive")
        if (s.battery != null && s.battery < 20 && s.charging != true) codes.add("low_battery")
        if (s.hot == true) codes.add("hot")
        return codes
    }

    fun shouldPause(battery: Int?, charging: Boolean?): Boolean = battery != null && battery <= 10 && charging != true

    /** The words for each advice code (SPEC.md), with {device} = "phone". */
    val ADVICE = mapOf(
        "stalled" to "The drive stopped answering. Is it still plugged in and powered?",
        "weak_wifi" to "The Wi-Fi signal is weak here. Moving closer to the router speeds this up.",
        "slow_band" to "You are on the slower 2.4 GHz Wi-Fi band. Your router's 5 GHz network, if it has one, is faster.",
        "slow_drive" to "Your Wi-Fi is fast; the drive is the slow part. A blue (USB 3) port on the router can help.",
        "low_battery" to "The battery is low. Plug in the charger so the move is not paused.",
        "hot" to "The phone is warm, so the move slows down to let it cool.",
        "paused_battery" to "Paused to save the battery. Plug in the charger to carry on.",
    )

    // ------------------------------------------------------------------ servers beyond home

    /**
     * May the app use this FTP server, and what must the person be told first? (SPEC.md "Servers beyond home")
     * ok · plain_home (the plain-FTP note) · plain (the person agreed) · ask_plain · ask_cert · changed (refuse).
     * At home a certificate is never checked (routers make their own), so TLS there is always "ok".
     */
    fun serverTrust(home: Boolean, tls: Boolean, certOk: Boolean, fingerprint: String? = null, pinned: String? = null, plainOk: Boolean = false): String {
        if (home) return if (tls) "ok" else "plain_home"
        if (!tls) return if (plainOk) "plain" else "ask_plain"
        if (certOk) return "ok"
        if (!pinned.isNullOrEmpty()) return if ((fingerprint ?: "").trim().lowercase() == pinned.trim().lowercase()) "ok" else "changed"
        return "ask_cert"
    }

    // ------------------------------------------------------------------ back up by itself

    const val AUTO_EVERY = 3600L
    const val AUTO_RETRY_FIRST = 900L
    const val AUTO_RETRY_MAX = 6 * 3600L
    const val AUTO_BATTERY = 40
    const val SETTLE_MS = 120_000L
    const val ROOM_DAYS = 30
    const val ROOM_FLOOR = 2L * 1024 * 1024 * 1024
    const val ROOM_GOAL = 4L * 1024 * 1024 * 1024
    const val DAY_MS = 86_400_000L

    private val MEMORY_EXT = setOf(
        "jpg", "jpeg", "png", "heic", "heif", "gif", "webp", "bmp", "tif", "tiff", "avif", "jxl",
        "dng", "cr2", "cr3", "nef", "arw", "orf", "rw2", "raf", "srw", "pef",
        "mp4", "mov", "m4v", "3gp", "3g2", "mkv", "avi", "webm", "mts", "m2ts", "wmv", "mpg", "mpeg",
    )

    /** Text in the order Python sorts it (by code point), so every app picks in the same order. */
    private val byCodePoint = Comparator<String> { a, b ->
        var i = 0; var j = 0
        while (i < a.length && j < b.length) {
            val x = a.codePointAt(i); val y = b.codePointAt(j)
            if (x != y) return@Comparator x.compareTo(y)
            i += Character.charCount(x); j += Character.charCount(y)
        }
        (a.length - i).compareTo(b.length - j)
    }

    /** A photo or a video, by its extension (any case). A name starting with a dot never is. */
    fun isMemory(name: String?): Boolean {
        if (name.isNullOrEmpty() || name.startsWith(".")) return false
        val dot = name.lastIndexOf('.')
        return dot > 0 && name.substring(dot + 1).lowercase() in MEMORY_EXT
    }

    /** What the device says now, and what the person allowed. Any of them may be unknown (null). */
    class Auto(
        val charging: Boolean? = null, val battery: Int? = null, val saver: Boolean? = null, val hot: Boolean? = null, val online: Boolean? = null,
        val metered: Boolean? = null, val local: Boolean? = null, val onBattery: Boolean? = null, val onMetered: Boolean? = null,
    )

    /** "" when an automatic backup may work now; otherwise why it waits (the first that applies). AUTO_TEXT has the words. */
    fun autoMayRun(s: Auto): String {
        if (s.hot == true) return "wait_cool"
        val onPower = s.charging == true || (s.charging == null && s.battery == null)
        if (!onPower) {
            if (s.saver == true) return "wait_saver"
            if (s.onBattery != true) return "wait_charger"
            if (s.battery != null && s.battery < AUTO_BATTERY) return "wait_battery"
        }
        if (s.local != true) {
            if (s.online == false) return "wait_wifi"
            if (s.metered == true && s.onMetered != true) return "wait_wifi"
        }
        return ""
    }

    /** How long to leave the drive alone after this many runs in a row that could not finish: 0, 15 min, doubling, up to 6 h. */
    fun autoRetrySeconds(failures: Int): Long = if (failures <= 0) 0 else minOf(AUTO_RETRY_FIRST shl minOf(failures - 1, 10), AUTO_RETRY_MAX)

    /** Is it time for the next automatic run? Never tried, or a clock that went backwards: yes. */
    fun autoDue(nowS: Long, lastTryS: Long?, failures: Int): Boolean {
        if (lastTryS == null || nowS < lastTryS) return true
        return nowS - lastTryS >= (if (failures > 0) autoRetrySeconds(failures) else AUTO_EVERY)
    }

    class Local(val id: String, val source: String, val name: String, val size: Long, val mtime: Long)
    /** One entry of the drive's index, as far as the picks need it. */
    data class Held(val source: String?, val size: Long?, val mtime: Long?)

    /** Which files still need a copy on the drive, newest first (same time: by source). The rules are in movecore.py's backup_pick. */
    fun backupPick(files: List<Local>, index: Collection<Held>, nowMs: Long, kinds: String = "memories"): List<String> {
        val have = index as? Set<Held> ?: index.toHashSet()
        return files.filter { f ->
            f.name.isNotEmpty() && !f.name.startsWith(".") && !(kinds == "memories" && !isMemory(f.name)) &&
                !(nowMs - f.mtime >= 0 && nowMs - f.mtime < SETTLE_MS) && Held(f.source, f.size, f.mtime) !in have
        }.sortedWith(compareByDescending<Local> { it.mtime }.thenComparing({ it.source }, byCodePoint)).map { it.id }
    }

    /** Below this much free space the phone is "almost full" for Make room by itself: 2 GiB, or 10% if that is more. */
    fun roomFloor(total: Long): Long = maxOf(ROOM_FLOOR, if (total > 0) total / 10 else 0)

    /** How much free space Make room by itself works towards: 4 GiB, or 15% if that is more. */
    fun roomGoal(total: Long): Long = maxOf(ROOM_GOAL, if (total > 0) total * 15 / 100 else 0)

    class Safe(val id: String, val size: Long, val safe: Long)

    /**
     * Which backed-up originals Make room by itself may remove now, oldest "safe" first (same time: by id). moved: all
     * of them, however recently they became safe. See movecore.free_up_pick.
     */
    fun freeUpPick(entries: List<Safe>, rule: String, nowMs: Long, free: Long, total: Long): List<String> {
        val order = entries.sortedWith(compareBy<Safe> { it.safe }.thenComparing({ it.id }, byCodePoint))
        if (rule == "moved") return order.map { it.id }
        if (rule == "age") return order.filter { nowMs - it.safe >= ROOM_DAYS * DAY_MS }.map { it.id }
        if (rule != "tight" || free >= roomFloor(total)) return emptyList()
        val need = roomGoal(total) - free
        val out = ArrayList<String>()
        var got = 0L
        for (e in order) {
            if (got >= need) break
            if (nowMs - e.safe < DAY_MS) continue
            out.add(e.id)
            got += e.size
        }
        return out
    }

    // ------------------------------------------------------------------ bringing everything back

    const val RESTORED = "ARK Cleanup restored"
    private val SYSTEM_TOPS = setOf("library", "appdata", "application data", "local settings", "android")

    /**
     * Where a file from the drive goes, below this phone's storage. The index is a file on a drive, so it is not trusted
     * to choose any place it likes: "..", "." and empty parts are dropped, and anything from outside the storage
     * ("Other/…"), in a system folder (Android, Library, AppData, …) or hidden (a part starting with a dot) goes under
     * "ARK Cleanup restored/" instead.
     */
    fun restoreRelative(below: String): String {
        var parts = below.replace('\\', '/').split('/').filter { it != "" && it != "." && it != ".." }
        if (parts.isEmpty()) parts = listOf("_")
        if (parts[0] == "Other" || parts[0].lowercase() in SYSTEM_TOPS || parts.any { it.startsWith(".") }) parts = listOf(RESTORED) + parts
        return parts.joinToString("/")
    }

    class Version(val remote: String, val source: String?, val mtime: Long, val moved: String)

    /** The entries to bring back: one per source, the newest version (highest mtime; same: latest "moved"; same: the later entry). Sorted. */
    fun restorePick(entries: List<Version>): List<String> {
        val best = LinkedHashMap<String, Version>()
        for (e in entries) {
            val src = e.source?.takeIf { it.isNotEmpty() } ?: e.remote
            val cur = best[src]
            if (cur == null || e.mtime > cur.mtime || (e.mtime == cur.mtime && byCodePoint.compare(e.moved, cur.moved) >= 0)) best[src] = e
        }
        return best.values.map { it.remote }.sortedWith(byCodePoint)
    }

    // ------------------------------------------------------------------ choosing the folder on an FTP server

    /** Python's str.isspace, which str.strip trims: Kotlin's trim() and isWhitespace() count other characters (and miss U+0085). */
    private fun pySpace(c: Int): Boolean = c in 0x09..0x0d || c in 0x1c..0x20 || c == 0x85 || c == 0xa0 || c == 0x1680 || c in 0x2000..0x200a ||
        c == 0x2028 || c == 0x2029 || c == 0x202f || c == 0x205f || c == 0x3000

    private fun badChar(c: Int): Boolean = c == '/'.code || c == '\\'.code || c < 32 || c == 127

    /**
     * A name the person may give a new folder on an FTP server (SPEC.md "The person chooses the folder"): not empty, at
     * most 120 characters, no / or \, no control character, not starting with a dot (hidden, and . and ..), not ending in
     * a space or a dot (a drive in NTFS or FAT format refuses those), and not ARK Cleanup itself (its folder would be
     * nested in itself).
     */
    fun folderNameOk(name: String): Boolean {
        val c = cps(name)
        if (c.isEmpty() || c.size > 120 || pySpace(c.first()) || pySpace(c.last())) return false
        if (c.any(::badChar)) return false
        return !name.startsWith(".") && !name.endsWith(".") && !name.equals(ROOT, ignoreCase = true)
    }

    /**
     * The folder reached on an FTP server from cwd by opening name, as an absolute path without a trailing slash ("/"
     * for the top). "" stays in cwd, ".." goes up one (never above "/"). Any other name is one the server listed: null
     * when it holds / or \ or a control character, starts with a dot (hidden, or .), or is ARK Cleanup itself; spaces and
     * a trailing dot are kept as they are. (A new folder's name must also pass folderNameOk.) cwd itself is tidied:
     * backslashes read as slashes, empty, . and .. segments resolved.
     */
    fun ftpFolder(cwd: String?, name: String = ""): String? {
        val parts = ArrayList<String>()
        for (seg in (cwd ?: "").replace('\\', '/').split('/')) when (seg) {
            "", "." -> {}
            ".." -> if (parts.isNotEmpty()) parts.removeAt(parts.lastIndex)
            else -> parts.add(seg)
        }
        if (name == "..") {
            if (parts.isNotEmpty()) parts.removeAt(parts.lastIndex)
        } else if (name.isNotEmpty()) {
            if (name.startsWith(".") || name.equals(ROOT, ignoreCase = true) || cps(name).any(::badChar)) return null
            parts.add(name)
        }
        return "/" + parts.joinToString("/")
    }

    // ------------------------------------------------------------------ folders of your own

    /** Python's str.strip(): whitespace as Python counts it, so every port drops the same characters. */
    private fun pyStrip(s: String): String {
        val c = cps(s)
        var a = 0
        var b = c.size
        while (a < b && pySpace(c[a])) a++
        while (b > a && pySpace(c[b - 1])) b--
        return str(c, a, b)
    }

    /**
     * What the person typed as the folder an added backup folder goes to, below the device folder on the drive: "/"
     * between names, whitespace around each name and empty names dropped (" Work / Client X/ " → "Work/Client X").
     * (SPEC.md "Folders of your own")
     */
    fun cleanTarget(text: String?): String = (text ?: "").split('/').map(::pyStrip).filter { it.isNotEmpty() }.joinToString("/")

    /**
     * "" when a cleanTarget can be that folder, else why not: "no_target" (nothing typed), "own_target" (a name is ARK
     * Cleanup, the app's own folder) or "bad_target". Each name must pass folderNameOk and come through safeName
     * unchanged, so the folder on the drive has exactly the name the person typed.
     */
    fun targetProblem(target: String?): String {
        if (target.isNullOrEmpty()) return "no_target"
        for (name in target.split('/')) {
            if (name.equals(ROOT, ignoreCase = true)) return "own_target"
            if (!folderNameOk(name) || safeName(name) != name) return "bad_target"
        }
        return ""
    }

    // ------------------------------------------------------------------ what a cloud says it holds

    private fun unhex(s: String): ByteArray = ByteArray(s.length / 2) { ((Character.digit(s[2 * it], 16) shl 4) or Character.digit(s[2 * it + 1], 16)).toByte() }

    /** Dropbox's content_hash from the SHA-256 of each 4 MiB chunk (hex), which the journal already keeps. */
    fun dropboxContentHash(chunkHashes: List<String>): String {
        val md = java.security.MessageDigest.getInstance("SHA-256")
        for (c in chunkHashes) md.update(unhex(c))
        return md.digest().joinToString("") { "%02x".format(it) }
    }

    /**
     * OneDrive's quickXorHash, fed in pieces: a 160-bit ring; byte i is XORed in at bit (i x 11) mod 160; at the end
     * the length (64 bits, little-endian) is XORed into the last 8 of the 20 bytes. The answer is Base64.
     */
    class QuickXor {
        private val ring = ByteArray(20)
        private var n = 0L
        private var bit = 0

        fun update(b: ByteArray, off: Int = 0, len: Int = b.size): QuickXor {
            var p = bit
            for (i in off until off + len) {
                val v = (b[i].toInt() and 0xff) shl (p and 7)
                val at = p ushr 3
                ring[at] = (ring[at].toInt() xor v).toByte()
                if (v > 0xff) { val next = if (at == 19) 0 else at + 1; ring[next] = (ring[next].toInt() xor (v ushr 8)).toByte() }
                p += 11
                if (p >= 160) p -= 160
            }
            bit = p
            n += len
            return this
        }

        fun digest(): ByteArray {
            val out = ring.copyOf()
            for (i in 0 until 8) out[12 + i] = (out[12 + i].toInt() xor ((n ushr (8 * i)).toInt() and 0xff)).toByte()
            return out
        }

        fun base64(): String = java.util.Base64.getEncoder().encodeToString(digest())
    }

    fun quickXorHash(data: ByteArray): String = QuickXor().update(data).base64()

    /** Why a backup waits (SPEC.md "Why a backup waits"), with {device} = "phone". {drive} is filled in by autoText. */
    private val AUTO_TEXT = mapOf(
        "wait_charger" to "Waiting for the charger.",
        "wait_battery" to "Waiting for the battery to reach 40%.",
        "wait_saver" to "Paused while battery saver is on.",
        "wait_cool" to "Waiting for this phone to cool down.",
        "wait_wifi" to "Waiting for Wi-Fi.",
        "wait_drive" to "Waiting for {drive}.",
        "sign_in" to "{drive} needs you to sign in again.",
        "full" to "{drive} is full. The backup starts again when there is room.",
        "busy" to "Waiting for the move to finish.",
        "paused_battery" to "Paused to save the battery. Plug in the charger to carry on.",
    )

    fun autoText(code: String, drive: String): String? = AUTO_TEXT[code]?.replace("{drive}", drive)
}
