/* Move to a drive: the pure rules every ARK Cleanup app shares (move-spec/SPEC.md).
 *
 * A port of mac-cleanup/ark_cleanup/movecore.py, which is the reference. MoveVectorsTest checks every
 * answer against move-vectors.json, which move-spec/make_vectors.py writes from that Python. Change a
 * rule there first, regenerate, then change this file until the test passes. No Android classes (org.json
 * apart, which the third round reads a drive's own files with), and never InetAddress on text: a name must
 * never be looked up by accident here.
 */
package co.immanuel.arkcleanup.core

import org.json.JSONObject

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
    internal val byCodePoint = Comparator<String> { a, b ->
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
    /** One entry of the drive's index, as far as the picks need it. damaged: isDamaged said so. */
    data class Held(val source: String?, val size: Long?, val mtime: Long?, val damaged: Boolean = false)

    /**
     * An index entry Check my backup marked: its copy on the drive could not be read back correctly. Its "damaged" is the
     * time that was found, as text, and any text that is not empty counts; null, "", a number or true do not.
     */
    fun isDamaged(entry: Any?): Boolean {
        val d = (entry as? JSONObject)?.opt("damaged")
        return d is String && d.isNotEmpty()
    }

    /**
     * Which files still need a copy on the drive, newest first (same time: by source). The rules are in movecore.py's
     * backup_pick. A file is already safe when an entry has the same source, size and mtime and is not marked damaged:
     * a damaged copy is no copy, so the file is copied again.
     */
    fun backupPick(files: List<Local>, index: Collection<Held>, nowMs: Long, kinds: String = "memories"): List<String> {
        val have = index.filter { !it.damaged }.toHashSet()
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

    // ------------------------------------------------------------------ a backup a family can live with
    // The third round (2026-12-15, SPEC.md): one plain answer to "is everything safe?", everyone who backs up to the
    // same drive, a drive that explains itself, copies that are read again while their originals are still around,
    // and how long the drive's room will last. The words are rules too, so all three apps say exactly the same thing.

    /** Inside ROOT/<device>: how that device's backup stands (Everyone on the drive). */
    const val STATUS = ".ark-status.json"
    /** Inside ROOT: for whoever finds the drive. */
    const val README = "Read me first.txt"
    /** Its first line. */
    const val README_FIRST = "ARK Cleanup: your backup"
    /**
     * The SHA-256 (hex, lower case) of every README text an earlier version of the apps wrote. Only a file that is
     * exactly one of these is replaced by the current text (readmeDue). None yet: this text is the first.
     */
    val README_OLD: List<String> = emptyList()
    /** SPEC.md "Reasons": the two a file gives that are its own, which cannotWhy names. */
    const val FAT32_REASON = "it is over 4 GB and the drive's format (FAT32) cannot hold it"
    const val DENIED_REASON = "ARK Cleanup is not allowed to read it"
    /** This many days without a finished backup: say so. */
    const val STALE_DAYS = 7
    /** A copy that was read back and found right is left alone this long. */
    const val CHECK_REST_DAYS = 30
    /** Check my backup in an automatic run: at most this many copies or this much, and at most once in CHECK_EVERY seconds. */
    const val CHECK_FILES = 50
    const val CHECK_BYTES = 512L * 1024 * 1024
    /** The person pressed Check my backup. */
    const val CHECK_NOW_FILES = 200
    const val CHECK_NOW_BYTES = 2L * 1024 * 1024 * 1024
    const val CHECK_EVERY = 86_400L
    /** "The rate you add files": what was made in the last 90 days. */
    const val RECENT_DAYS = 90
    /** A reminder at most this often. */
    const val NUDGE_DAYS = 7
    const val DAY_S = 86_400L
    /** The largest count or size taken from a file on a drive (2^53). */
    const val MAX_COUNT = 1L shl 53
    /** A status file longer than this is not read at all. */
    const val STATUS_MAX_BYTES = 65_536
    /** At most this many device folders are looked at for Everyone on the drive. */
    const val FAMILY_MAX = 50
    val SYSTEMS = listOf("Android", "Windows", "macOS")

    private val MONTH_DAYS = intArrayOf(31, 28, 31, 30, 31, 30, 31, 31, 30, 31, 30, 31)

    /**
     * Seconds since 1970 for a time written as "2026-12-15T07:42:00Z", the one form every time on the drive has.
     * 0 for anything else: not text, another form (no "Z", a fraction, an offset, digits that are not 0-9), a date that
     * does not exist (30 February, hour 24, second 60) or a year before 1970. The days are counted by arithmetic, not
     * by a library, so every port can copy it exactly.
     */
    fun isoSeconds(text: Any?): Long {
        val s = text as? String ?: return 0
        if (s.length != 20) return 0
        for ((i, c) in s.withIndex()) {
            val ok = when (i) { 4, 7 -> c == '-'; 10 -> c == 'T'; 13, 16 -> c == ':'; 19 -> c == 'Z'; else -> c in '0'..'9' }
            if (!ok) return 0
        }
        fun num(from: Int, to: Int): Int { var n = 0; for (i in from until to) n = n * 10 + (s[i] - '0'); return n }
        val y = num(0, 4); val mo = num(5, 7); val d = num(8, 10); val h = num(11, 13); val mi = num(14, 16); val sec = num(17, 19)
        if (y < 1970 || mo !in 1..12 || h > 23 || mi > 59 || sec > 59) return 0
        val leap = y % 4 == 0 && (y % 100 != 0 || y % 400 == 0)
        if (d < 1 || d > (if (mo == 2 && leap) 29 else MONTH_DAYS[mo - 1])) return 0
        val y2 = if (mo <= 2) y - 1 else y              // the year as if it began in March, so the leap day comes last
        val era = y2 / 400
        val yoe = y2 - era * 400
        val doy = (153 * (if (mo > 2) mo - 3 else mo + 9) + 2) / 5 + d - 1
        val days = era * 146097L + yoe * 365L + yoe / 4 - yoe / 100 + doy - 719468L
        return days * DAY_S + h * 3600L + mi * 60L + sec
    }

    /** A whole number as a file on a drive gave it (JSON), else null. true and false are not numbers, and neither is a number with a fraction or text. */
    fun whole(v: Any?): Long? = when (v) { is Int -> v.toLong(); is Long -> v; else -> null }

    /** A whole number from 0 to MAX_COUNT as a file on a drive gave it, else -1 (not known). */
    fun count(v: Any?): Long = whole(v)?.takeIf { it in 0..MAX_COUNT } ?: -1

    /** What a JSON object holds under a key, null for none (and for JSON's own null). */
    private fun JSONObject.raw(k: String): Any? = opt(k).takeIf { it != JSONObject.NULL }

    data class Totals(val files: Long, val bytes: Long, val recent: Long)

    /**
     * What a device's index holds, for its status file. An entry counts when its "size" is a whole number from 0 to
     * MAX_COUNT and it is not marked damaged (isDamaged). recent adds up the sizes of the entries made in the last
     * RECENT_DAYS days by their own date ("mtime" a whole number, 0 <= now - mtime < RECENT_DAYS days): the rate this
     * device adds files, which a first backup of years of photos does not distort.
     */
    fun indexTotals(entries: Iterable<JSONObject>, nowMs: Long): Totals {
        var files = 0L; var size = 0L; var recent = 0L
        val span = RECENT_DAYS * DAY_MS
        for (e in entries) {
            val n = count(e.raw("size"))
            if (n < 0 || isDamaged(e)) continue
            files++
            size += n
            val m = whole(e.raw("mtime"))
            if (m != null && m <= nowMs && m > nowMs - span) recent += n
        }
        return Totals(files, size, recent)
    }

    /** One device folder under ROOT and what its STATUS file held (a JSON object), or null. */
    class FamilyFolder(val folder: String, val status: JSONObject?)

    /** One row of Everyone on the drive. files, bytes, recent: -1 when not known. lastOk: seconds, 0 when not known. days: -1 when lastOk is 0. */
    data class FamilyRow(
        val folder: String = "", val device: String = "", val system: String = "", val files: Long = -1, val bytes: Long = -1, val recent: Long = -1,
        val lastOk: Long = 0, val days: Long = -1, val late: Boolean = false, val own: Boolean = false,
    )

    /** Sorting device folders: A-Z read as a-z, then the name as written; both compared by UTF-16 code unit, as Kotlin compares text. */
    private fun lowAscii(name: String): String {
        val sb = StringBuilder(name.length)
        for (c in name) sb.append(if (c in 'A'..'Z') c + 32 else c)
        return sb.toString()
    }

    /** The order familyRows lists device folders in (movecore.py's _folder_order), for the after-run step that picks which to read. */
    internal val folderOrder: Comparator<String> = compareBy<String> { lowAscii(it) }.thenBy { it }

    /**
     * Everyone on the drive: one row per device folder, this device's own first, then by folder name. A status file
     * is a file on a drive, so it is only ever shown, never acted on, and only what is sound in it is used:
     *   device   its "device" when that is text with something other than spaces in it and no control character
     *            (below U+0020, or U+007F); else the folder name
     *   system   its "system" when it is one of SYSTEMS; else ""
     *   files, bytes, recent   whole numbers from 0 to MAX_COUNT; else -1 (not known)
     *   lastOk   isoSeconds of its "lastOk"; 0 when that is unknown or more than a day ahead of now
     *   days     whole days since lastOk; -1 when lastOk is 0
     *   late     days >= STALE_DAYS
     *   own      the folder is this device's
     */
    fun familyRows(folders: Iterable<FamilyFolder>, own: String, nowS: Long): List<FamilyRow> {
        val rows = ArrayList<FamilyRow>()
        for (f in folders) {
            val st = f.status
            var device = st?.raw("device") as? String
            if (device == null || device.all { it == ' ' } || device.any { it.code < 32 || it.code == 127 }) device = f.folder
            val system = (st?.raw("system") as? String)?.takeIf { it in SYSTEMS } ?: ""
            var last = isoSeconds(st?.raw("lastOk"))
            if (last > nowS + DAY_S) last = 0
            val days = if (last != 0L) maxOf(0L, nowS - last) / DAY_S else -1L
            rows.add(FamilyRow(f.folder, device, system, count(st?.raw("files")), count(st?.raw("bytes")), count(st?.raw("recent")), last, days,
                days >= STALE_DAYS, f.folder == own))
        }
        return rows.sortedWith(compareBy<FamilyRow> { !it.own }.thenComparing({ it.folder }, folderOrder))
    }

    /**
     * Whole days since a backup last finished, or, when none has since it was turned on or given another drive, since
     * then (the later of the two). 0 when neither is known, or the clock went backwards.
     */
    fun healthDays(nowS: Long, lastOkS: Long?, sinceS: Long?): Long {
        val base = maxOf(lastOkS ?: 0, sinceS ?: 0)
        if (base <= 0 || nowS <= base) return 0
        return (nowS - base) / DAY_S
    }

    /**
     * What backupHealth looks at. Any of them may be unknown (null). Times in seconds. cannot: files the last full run
     * could not copy for a reason of their own (cannotWhy).
     */
    class Health(
        val on: Boolean? = null, val drive: Boolean? = null, val running: Boolean? = null, val now: Long? = null, val lastOk: Long? = null,
        val since: Long? = null, val waiting: Long? = null, val wait: String? = null, val damaged: Long? = null, val lost: Long? = null,
        val cannot: Long? = null,
    )

    /**
     * The one answer the backup opens with: the first of these that applies. healthWords has the words.
     *   off      Back up by itself is off, or no drive is chosen
     *   damaged  copies on the drive could not be read back correctly
     *   act      only the person can get it going again: wait is sign_in or full
     *   working  a backup, Make room or a check is running now
     *   late     no backup has finished for STALE_DAYS days or more (healthDays)
     *   first    the first backup has not finished yet
     *   cannot   some files cannot be backed up (everything else may be safe)
     *   waiting  files are waiting, or the backup is waiting for something
     *   safe     everything is on the drive
     */
    fun backupHealth(s: Health): String {
        if (s.on != true || s.drive != true) return "off"
        if ((s.damaged ?: 0) > 0 || (s.lost ?: 0) > 0) return "damaged"
        val wait = s.wait ?: ""
        if (wait == "sign_in" || wait == "full") return "act"
        if (s.running == true) return "working"
        if (healthDays(s.now ?: 0, s.lastOk, s.since) >= STALE_DAYS) return "late"
        if ((s.lastOk ?: 0) == 0L) return "first"
        if ((s.cannot ?: 0) > 0) return "cannot"
        if ((s.waiting ?: 0) > 0 || wait.isNotEmpty()) return "waiting"
        return "safe"
    }

    private fun n(n: Long, one: String, many: String): String = if (n == 1L) one else many.replace("{n}", n.toString())

    /**
     * Up to three of n files by name, in plain English: "a.jpg", "a.jpg and b.jpg", "a.jpg, b.jpg and c.jpg", "a.jpg,
     * b.jpg, c.jpg and 2 more". With no names: one ("1 file") or many ("{n} files").
     */
    private fun which(n: Long, names: List<String>, one: String, many: String): String {
        val shown = names.take(maxOf(0L, minOf(3L, n)).toInt())
        if (shown.isEmpty()) return n(n, one, many)
        val more = n - shown.size
        if (more > 0) return shown.joinToString(", ") + if (more == 1L) " and 1 more" else " and $more more"
        return if (shown.size == 1) shown[0] else shown.dropLast(1).joinToString(", ") + " and " + shown.last()
    }

    /** {when} after "as of": "today at 7:42" stays as it is, "on 1 December" loses its "on". */
    fun asOf(whenSaid: String?): String {
        val w = whenSaid.orEmpty()
        return if (w.startsWith("on ")) w.substring(3) else w
    }

    /**
     * Why a file a backup run tried cannot be backed up, as a code, from the reason the run gave it (SPEC.md
     * "Reasons"): "fat32" (too big for the drive's format) or "denied" (the app may not read it). "" for every other
     * reason (the drive stopped answering or would not accept it, the copy did not match, the file changed or is gone,
     * the drive is full): those are the run's, and the next run tries again as usual.
     */
    fun cannotWhy(reason: Any?): String = when (reason) {
        FAT32_REASON -> "fat32"
        DENIED_REASON -> "denied"
        else -> ""
    }

    /**
     * What healthWords fills its sentences with, all optional: device ("phone", "PC" or "Mac"), drive (its name), days
     * (healthDays), waiting and safe (file counts), whenSaid (how the app says when a backup last finished, such as
     * "today at 7:42"; "" when none has), auto (the autoText sentence for the wait code, "" when there is none), wait
     * (the code itself), job ("backup", "room" or "check") and progress (the line the running job shows), damaged and
     * lost (counts), names (file names of lost copies, the first three are shown), cannot (a count), why (cannotWhy's
     * code when every one of them has the same, else "") and cannotNames (their file names, the first three are shown).
     */
    class Facts(
        val device: String? = null, val drive: String? = null, val days: Long = 0, val waiting: Long = 0, val safe: Long = 0, val whenSaid: String? = null,
        val auto: String? = null, val wait: String? = null, val job: String? = null, val progress: String? = null, val damaged: Long = 0, val lost: Long = 0,
        val names: List<String> = emptyList(), val cannot: Long = 0, val why: String? = null, val cannotNames: List<String> = emptyList(),
    )

    /** "" where there is none. */
    data class Words(val headline: String, val sentence: String, val button: String)

    /** The words for a backupHealth code. A name comes from a file on a drive: show it as text, never as markup. */
    fun healthWords(code: String, f: Facts): Words {
        val drive = f.drive.orEmpty().ifEmpty { "the drive" }
        val device = f.device.orEmpty().ifEmpty { "device" }
        val whenSaid = f.whenSaid.orEmpty()
        val auto = f.auto.orEmpty()
        val wait = f.wait.orEmpty()
        var head = ""; var text = ""; var button = ""
        when (code) {
            "off" -> {
                head = "Not backed up yet"
                text = "Choose a drive once. ARK Cleanup then keeps your photos and videos copied there by itself."
                button = "Set up backup"
            }
            "damaged" -> {
                head = "Some copies on $drive are damaged"
                if (f.lost > 0) {
                    val names = f.names.take(3)
                    var which = names.joinToString(", ")
                    val more = f.lost - names.size
                    if (names.isNotEmpty() && more > 0) which += if (more == 1L) " and 1 more" else " and $more more"
                    text = n(f.lost, "1 file could not be read back correctly, and it is no longer on this ",
                        "{n} files could not be read back correctly, and they are no longer on this ") + device
                    if (which.isNotEmpty()) text += ": $which"
                    text += ". The drive may be wearing out. Copy your ARK Cleanup folder to a new drive soon."
                } else {
                    text = n(f.damaged, "1 copy could not be read back correctly. The original is still on this ",
                        "{n} copies could not be read back correctly. The originals are still on this ") + device
                    text += ", so nothing is lost. If it happens again, the drive may be wearing out."
                }
                button = "OK"
            }
            "act" -> {
                val named = f.drive.orEmpty().ifEmpty { "The drive" }
                if (wait == "full") {
                    head = "$named is full"
                    text = "Free some room on it, or move to a bigger drive. The backup carries on from where it stopped."
                } else {
                    head = "$named needs you to sign in again"
                    text = "The backup carries on as soon as you have signed in."
                    button = "Sign in"
                }
            }
            "working" -> {
                val job = f.job.orEmpty().ifEmpty { "backup" }
                head = when (job) { "room" -> "Making room now"; "check" -> "Checking your backup"; else -> "Backing up now" }
                text = f.progress.orEmpty().ifEmpty {
                    when (job) { "room" -> "Making room…"; "check" -> "Reading copies back from $drive…"; else -> "Looking for new files…" }
                }
            }
            "late" -> {
                head = n(f.days, "Not backed up for 1 day", "Not backed up for {n} days")
                text = auto.ifEmpty { "The backup has not been able to run." }
                if (wait == "wait_drive") text += " Check that it is plugged in and switched on."
                text += " Anything new since then is only on this $device."
                button = "Back up now"
            }
            "first" -> {
                head = "The first backup is not finished yet"
                text = auto.ifEmpty { "It carries on by itself." }
            }
            "cannot" -> {
                val k = maxOf(1L, f.cannot)
                head = n(k, "1 file cannot be backed up", "{n} files cannot be backed up")
                val files = which(k, f.cannotNames, "1 file", "{n} files")
                text = when (f.why.orEmpty()) {
                    "fat32" -> files + (if (k == 1L) " is" else " are") + " over 4 GB. The format of $drive (FAT32) cannot hold files that big."
                    "denied" -> "ARK Cleanup is not allowed to read $files."
                    else -> "$files could not be copied."
                }
                if (f.waiting <= 0 && wait.isEmpty()) text += " Everything else is safe."
                if (whenSaid.isNotEmpty()) text += " Last backed up $whenSaid."
            }
            "waiting" -> {
                if (f.waiting > 0) {
                    head = n(f.waiting, "1 new file is waiting", "{n} new files are waiting")
                    text = auto.ifEmpty { if (f.waiting == 1L) "The next backup copies it." else "The next backup copies them." }
                    if (whenSaid.isNotEmpty()) text += " Last backed up $whenSaid."
                } else {
                    head = if (whenSaid.isNotEmpty()) "Safe as of " + asOf(whenSaid) else "Waiting"
                    text = auto
                }
            }
            "safe" -> {
                head = "Everything is safe"
                text = if (f.safe > 0) n(f.safe, "1 file is on ", "{n} files are on ") + drive + "." else "Nothing needed copying yet."
                if (whenSaid.isNotEmpty()) text += " Last backed up $whenSaid."
            }
        }
        return Words(head, text, button)
    }

    /**
     * One row of Everyone on the drive, from a familyRows row: "Pixel 8 (this phone) · 4212 files · 38 GB · safe as of
     * today at 7:42". deviceWord: "phone", "PC" or "Mac". size: the row's bytes as the app writes sizes ("" leaves it
     * out). whenSaid: how the app says the row's lastOk ("" gives just "safe"; "on 1 December" gives "safe as of 1
     * December", asOf). The dots are middle dots (U+00B7).
     */
    fun familyLine(row: FamilyRow, deviceWord: String, size: String = "", whenSaid: String = ""): String {
        var out = row.device.ifEmpty { row.folder }
        if (row.own) out += " (this $deviceWord)"
        if (row.files >= 0) {
            out += if (row.files == 1L) " · 1 file" else " · ${row.files} files"
            if (size.isNotEmpty()) out += " · $size"
        }
        out += when {
            row.lastOk == 0L -> " · no backup date yet"
            row.late -> " · " + n(row.days, "not backed up for 1 day", "not backed up for {n} days")
            whenSaid.isNotEmpty() -> " · safe as of " + asOf(whenSaid)
            else -> " · safe"
        }
        return out
    }

    /** A copy on the drive as Check my backup's pick sees it. checked: when (ms since 1970) it was last read back and found right, 0 when not known. */
    data class Copy(val id: String, val size: Long, val checked: Long)

    /**
     * An index entry's "remote" names a file inside its device folder: text, not empty, with no "\" or NUL character and
     * no empty, "." or ".." segment (so no leading or doubled "/"), so there is no way up or out of the folder.
     */
    fun soundRemote(r: Any?): Boolean =
        r is String && r.isNotEmpty() && '\\' !in r && '\u0000' !in r && r.split('/').none { it == "" || it == "." || it == ".." }

    private val HEX64 = Regex("[0-9a-fA-F]{64}")

    /**
     * The index entries Check my backup may read again, in index order, as checkPick takes them: Copy(the remote, size,
     * checked). entries: the index's "files" as the JSON holds them (any value). Left out: an entry that is not an
     * object; one whose remote is not sound (soundRemote) or was named by an earlier entry (any earlier entry, even one
     * left out); one whose size is not a whole number from 0 to MAX_COUNT; one whose sha256 is not 64 hex digits (0-9,
     * a-f, A-F); one marked damaged (isDamaged). checked: the later of isoSeconds of its "checked" and of its "moved",
     * in ms (0 when neither reads).
     */
    fun checkCandidates(entries: Iterable<Any?>): List<Copy> {
        val seen = HashSet<String>()
        val out = ArrayList<Copy>()
        for (e in entries) {
            if (e !is JSONObject) continue
            val r = e.raw("remote")
            if (r !is String || !soundRemote(r)) continue
            if (!seen.add(r)) continue
            val size = count(e.raw("size"))
            val digest = e.raw("sha256")
            if (size < 0 || !(digest is String && HEX64.matches(digest)) || isDamaged(e)) continue
            out.add(Copy(r, size, maxOf(isoSeconds(e.raw("checked")), isoSeconds(e.raw("moved"))) * 1000))
        }
        return out
    }

    /**
     * Which copies on the drive Check my backup reads again now: those left alone longest first (same time: by id).
     * Left out: a copy checked within the last CHECK_REST_DAYS days (0 <= now - checked < that). Taken until there are
     * maxFiles of them or their sizes add up to maxBytes (the entry that crosses that line is included, so a file
     * bigger than the line still gets its turn).
     */
    fun checkPick(entries: List<Copy>, nowMs: Long, maxFiles: Int = CHECK_FILES, maxBytes: Long = CHECK_BYTES): List<String> {
        val rest = CHECK_REST_DAYS * DAY_MS
        val order = entries.filter { !(it.checked <= nowMs && it.checked > nowMs - rest) }.sortedWith(compareBy<Copy> { it.checked }.thenComparing({ it.id }, byCodePoint))
        val out = ArrayList<String>()
        var got = 0L
        for (e in order) {
            if (out.size >= maxFiles || got >= maxBytes) break
            out.add(e.id)
            got += e.size
        }
        return out
    }

    /**
     * What Check my backup says when it has finished. checked: copies read back; bad: those that read wrong; skipped:
     * copies it picked but could not look at just now (they come first again next time); copies: how many copies the
     * index holds (checkCandidates), or -1 when the index is on the drive but cannot be read. "Every copy ... was
     * checked" is said only when there are copies and none was due: never for an index that is missing or unreadable.
     */
    fun checkText(checked: Long, bad: Long, drive: String?, skipped: Long, copies: Long): String {
        val d = drive.orEmpty().ifEmpty { "the drive" }
        if (checked <= 0) {
            if (skipped > 0) return "Could not check the copies on $d just now. ARK Cleanup tries again later."
            if (copies < 0) return "ARK Cleanup could not read the list of copies on $d, so nothing was checked."
            if (copies == 0L) return "ARK Cleanup found no copies on $d to check."
            return "Every copy on $d was checked in the last $CHECK_REST_DAYS days."
        }
        var out = n(checked, "Checked 1 copy on ", "Checked {n} copies on ") + d + "."
        out += if (bad <= 0) (if (checked == 1L) " It is intact." else " All of them are intact.")
            else n(bad, " 1 could not be read back correctly.", " {n} could not be read back correctly.")
        if (skipped > 0) out += n(skipped, " 1 more could not be checked just now.", " {n} more could not be checked just now.")
        return out
    }

    /**
     * Where a copy that reads wrong is put aside, next to its place, so a good copy can take its name: "clip.mp4" ->
     * "clip (damaged).mp4", then "clip (damaged 2).mp4"; "README" -> "README (damaged)"; a leading dot is no extension.
     */
    fun damagedName(name: String, n: Int = 1): String {
        val tag = if (n <= 1) " (damaged)" else " (damaged $n)"
        val dot = name.lastIndexOf('.')
        return if (dot > 0) name.substring(0, dot) + tag + name.substring(dot) else name + tag
    }

    /** days: -1 when it cannot be said. tight: under 60 days, which the apps show as a caution. text: "" for no line. */
    data class Runway(val days: Long, val tight: Boolean, val text: String)

    /**
     * How long the drive's room will last at the rate files were added lately. free: the drive's free bytes (below 0:
     * it does not say). recent: the bytes added in the last RECENT_DAYS days by everyone who backs up to it (the sum of
     * their status files' "recent"). days = free x RECENT_DAYS / recent, whole days, at most 36500.
     */
    fun runway(free: Long, recent: Long, drive: String? = ""): Runway {
        if (free < 0 || recent <= 0) return Runway(-1, false, "")
        val days = java.math.BigInteger.valueOf(free).multiply(java.math.BigInteger.valueOf(RECENT_DAYS.toLong())).divide(java.math.BigInteger.valueOf(recent))
            .min(java.math.BigInteger.valueOf(36500)).toLong()
        val d = drive.orEmpty().ifEmpty { "The drive" }
        val text = when {
            days < 1 -> "$d is almost full."
            days < 14 -> "$d is almost full: room for about " + n(days, "1 more day", "{n} more days") + " of new files."
            days < 60 -> "$d is filling up: room for about ${days / 7} more weeks of new files."
            days < 730 -> "$d has room for about ${days / 30} more months of new files."
            days < 3650 -> "$d has room for about ${days / 365} more years of new files."
            else -> "$d has room for more than 10 years of new files."
        }
        return Runway(days, days < 60, text)
    }

    /**
     * May the app remind the person now (a notification on a phone)? Only when the backup needs them (health late, act
     * or damaged), and at most once in NUDGE_DAYS days. Never reminded yet, or a clock that went backwards: yes.
     */
    fun nudgeDue(nowS: Long, lastNudgeS: Long?, health: String): Boolean {
        if (health != "late" && health != "act" && health != "damaged") return false
        if (lastNudgeS == null || lastNudgeS == 0L || nowS < lastNudgeS) return true
        return nowS - lastNudgeS >= NUDGE_DAYS * DAY_S
    }

    private val README_LINES = listOf(
        README_FIRST,
        "========================",
        "",
        "This folder holds the files that ARK Cleanup copied from your phones and",
        "computers. Please do not rename, move or delete anything inside it.",
        "",
        "What is in this folder",
        "----------------------",
        "Each phone or computer has a folder here with its own name. Inside it,",
        "every file keeps its name and its place: a photo from Pictures is in",
        "Pictures. (A few characters that drives cannot store are written as _.)",
        "They are ordinary files. You can open any photo, video or document",
        "straight from this drive, on any computer, without ARK Cleanup.",
        "",
        "To get your files back",
        "----------------------",
        "With ARK Cleanup: open the app on your phone or computer, choose Bring",
        "everything back, and choose this drive. Files go back where they were.",
        "Nothing that is already there is replaced.",
        "",
        "Without ARK Cleanup: copy the folders you want from this drive to your",
        "phone or computer.",
        "",
        "A new phone or computer",
        "-----------------------",
        "Install ARK Cleanup on it, choose Bring everything back, and choose this",
        "drive. Then turn on Back up by itself there too.",
        "",
        "A bigger drive",
        "--------------",
        "Copy this whole \"ARK Cleanup\" folder to the new drive. Then choose the",
        "new drive in the app. ARK Cleanup finds what is already there and copies",
        "only what is new.",
        "",
        "One drive is not enough for what you cannot replace",
        "---------------------------------------------------",
        "A drive can fail, get lost or be stolen. For photos and papers that",
        "matter, keep a second copy of this folder on another drive, in another",
        "place, and bring it up to date every few months.",
        "",
        "The hidden files",
        "----------------",
        "Files here whose names start with \".ark\" are the app's own notes: which",
        "files it copied, and when. Leave them where they are.",
        "",
        "ARK Cleanup is free: https://github.com/ir-dev/ark-cleanup-backup",
    )

    /**
     * What README says, the same from every app: plain ASCII with CR LF line ends, so the oldest Notepad shows it
     * right. readmeDue says when an app writes it.
     */
    fun readmeText(): String = README_LINES.joinToString("\r\n") + "\r\n"

    /**
     * Should the app write README now? sha256: the hex SHA-256 of the file the drive holds under that name, null when it
     * has none. Yes when it has none, or holds exactly a text an earlier version wrote (`old`, README_OLD; any case of
     * hex). Anything else is left alone: the current text, a text a newer version wrote, or a file the family made or
     * added notes to (one longer than 64 KiB is never read, and is left alone too).
     */
    fun readmeDue(sha256: String?, old: Collection<String> = README_OLD): Boolean = sha256 == null || sha256.lowercase() in old
}
