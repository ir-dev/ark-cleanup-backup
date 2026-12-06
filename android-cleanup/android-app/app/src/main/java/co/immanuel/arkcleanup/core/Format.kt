/* Small text helpers shared by every screen. A port of pwa-app/app/js/format.js: the two apps
 * must word a size or an age the same way. No Android classes. */
package co.immanuel.arkcleanup.core

import java.time.Instant
import java.time.ZoneId
import java.util.Locale
import kotlin.math.floor
import kotlin.math.max
import kotlin.math.roundToLong

private val UNITS = arrayOf("B", "KB", "MB", "GB", "TB")

/** 1536 -> "1.5 KB". */
fun human(bytes: Long): String {
    var n = max(0L, bytes).toDouble()
    var i = 0
    while (n >= 1024 && i < UNITS.size - 1) { n /= 1024; i++ }
    val text = if (i == 0) String.format(Locale.ROOT, "%.0f", n)
    else String.format(Locale.ROOT, if (n >= 100) "%.0f" else "%.1f", n).removeSuffix(".0")
    return text + " " + UNITS[i]
}

/** 1 -> "1 file", 1200 -> "1,200 files". */
fun plural(n: Long, word: String): String = String.format(Locale.US, "%,d", n) + " " + word + (if (n == 1L) "" else "s")
fun plural(n: Int, word: String): String = plural(n.toLong(), word)

/** How old a file is, from its last-changed date. */
fun ago(days: Int): String {
    if (days < 1) return "from today"
    if (days < 2) return "from yesterday"
    if (days < 31) return "$days days old"
    if (days < 365) { val m = max(1L, (days / 30.0).roundToLong()); return "$m" + (if (m == 1L) " month old" else " months old") }
    val y = String.format(Locale.ROOT, "%.1f", days / 365.0).removeSuffix(".0")
    return y + (if (y == "1") " year old" else " years old")
}

/** "3 days ago" for a moment in the past. */
fun whenText(ms: Long, now: Long = System.currentTimeMillis()): String {
    val mins = max(0L, ((now - ms) / 60000.0).roundToLong())
    if (mins < 2) return "just now"
    if (mins < 60) return "$mins minutes ago"
    val hours = (mins / 60.0).roundToLong()
    if (hours < 24) return "$hours" + (if (hours == 1L) " hour ago" else " hours ago")
    val days = (hours / 24.0).roundToLong()
    if (days < 31) return "$days" + (if (days == 1L) " day ago" else " days ago")
    val months = (days / 30.0).roundToLong()
    return "$months" + (if (months == 1L) " month ago" else " months ago")
}

/** 48211 -> "48k". */
fun compact(n: Long): String {
    if (n < 1000) return n.toString()
    if (n < 10000) return String.format(Locale.ROOT, "%.1f", n / 1000.0).removeSuffix(".0") + "k"
    if (n < 1000000) return (n / 1000.0).roundToLong().toString() + "k"
    return String.format(Locale.ROOT, "%.1f", n / 1000000.0).removeSuffix(".0") + "M"
}

/** A stable colour (hue, 0..359) for a name, so the same app always gets the same avatar. */
fun hue(str: String): Int {
    var h = 0x811c9dc5.toInt()   // FNV-1a, then a final mix: similar names must not land on the same colour
    for (c in str) { h = h xor c.code; h *= 0x01000193 }
    h = h xor (h ushr 15)
    h *= 0x2c1b3c6d
    h = h xor (h ushr 12)
    return ((h.toLong() and 0xffffffffL) % 360).toInt()
}

/** 2026-11-11, in the phone's own time zone. */
fun dateText(ms: Long, zone: ZoneId = ZoneId.systemDefault()): String = Instant.ofEpochMilli(ms).atZone(zone).toLocalDate().toString()

/** Whole days between a file's date and now, never negative. */
fun ageDays(now: Long, mtime: Long): Int = max(0.0, floor((now - mtime) / 86400000.0)).toInt()

/** "12 %" style share of a whole, 0..100. */
fun percent(part: Long, whole: Long): Int = if (whole <= 0) 0 else ((100.0 * part) / whole).roundToLong().coerceIn(0, 100).toInt()
