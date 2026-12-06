/* ARK Cleanup for Android: the catalogue.
 *
 * A line-for-line port of pwa-app/app/js/rules.js. Pure data and pure functions: no Android
 * classes, no storage, no clock, so the same folder listing always gets the same answer and the
 * unit tests can compare every verdict with the JavaScript original (RulesParityTest).
 *
 * Paths are lists of folder names ("segments"), starting with the name of the place being looked
 * at ("Internal storage", or a folder the person added). Every rule works on names alone and
 * matches at any depth.
 *
 * A new kind of clutter is one entry in PLAIN plus one line in classifyDir or classifyFile, here
 * and in rules.js.
 */
package co.immanuel.arkcleanup.core

import kotlin.math.roundToInt

const val KB = 1024L
const val MB = 1024L * KB
const val GB = 1024L * MB

/** Thresholds a person can change in Settings. The defaults are the PWA's. */
data class Thresholds(
    val largeBytes: Long = 100 * MB,      // a file this big lands in "Worth a look"
    val staleDays: Int = 180,             // a download untouched this long is forgotten
    val screenshotDays: Int = 90,         // a screenshot or screen recording this old is offered
    val archiveDays: Int = 30,            // a zip in Downloads this old is usually unpacked already
    val chatMediaDays: Int = 365,         // received chat media this old is offered
    val unfinishedDays: Int = 1,          // a half-finished download younger than this may still be running
    val dupMinBytes: Long = 32 * KB,      // smaller files are not compared for duplicates
    val dupFullMaxBytes: Long = 2 * GB,   // larger files are not compared (hashing them would take too long)
)

class TierCard(val title: String, val tone: String, val cta: String, val tagline: String)

val TIER_CARDS: Map<Int, TierCard> = mapOf(
    1 to TierCard("Safe to clean", "green", "Clean all of this",
        "Preview pictures, leftovers of deleted or half-finished files and other scraps. The phone rebuilds what it needs, so there is nothing to lose."),
    2 to TierCard("Easy to get back", "amber", "Choose what to remove",
        "App installers you already used, exact duplicate copies and chat downloads that are still in the cloud. Anything here can be fetched again."),
    3 to TierCard("Worth a look", "plum", "Have a look",
        "Big videos, old screenshots, forgotten downloads and old chat media. Only you can judge these, so nothing goes unless you pick it."),
)

/** How a non-technical person should read one category. */
class Plain(val tier: Int, val label: String, val what: String, val after: String)

val PLAIN: Map<String, Plain> = linkedMapOf(
    // tier 1: comes back on its own, or is pure scrap
    "thumb-cache" to Plain(1, "Preview pictures", "Small previews the gallery keeps so it scrolls quickly.", "The gallery draws them again when it needs them."),
    "bin-leftover" to Plain(1, "Already in the bin", "Things you deleted that Android is holding for 30 days.", "Gone for good, which is what the bin would do anyway."),
    "unfinished" to Plain(1, "Unfinished downloads", "A download or save that stopped half-way.", "Nothing to lose. Start it again if you still want it."),
    "temp-file" to Plain(1, "Temporary files", "Scratch files an app forgot to tidy away.", "Nothing to lose."),
    "computer-junk" to Plain(1, "Leftovers from a computer", "Hidden helper files a Mac or Windows PC added when folders were copied over.", "Nothing to lose."),
    "app-cache" to Plain(1, "Temporary app files", "Copies an app keeps so it opens faster.", "The app makes new ones when it needs them."),
    "status-cache" to Plain(1, "Watched statuses", "Status updates you already viewed.", "WhatsApp clears these itself after a day anyway."),
    "logs" to Plain(1, "Activity logs", "Notes apps write about what they did, for troubleshooting.", "Nothing to lose."),
    "sdk-junk" to Plain(1, "Tracking leftovers", "Files that advertising and analytics kits drop in shared storage.", "Nothing to lose. An app may write them again."),
    // tier 2: redundant, or one download away
    "installer" to Plain(2, "Used app installers", "APK files for apps you have most likely installed already.", "The installed app keeps working. Download the file again if you ever need it."),
    "duplicate" to Plain(2, "Duplicate copies", "Byte for byte the same as another file that stays.", "The other copy remains."),
    "cloud-media" to Plain(2, "Chat downloads kept in the cloud", "Pictures and files Telegram downloaded so you could view them.", "Open the chat and Telegram downloads it again. Secret chats are the exception."),
    "old-backup" to Plain(2, "Older chat backups", "WhatsApp keeps a week of daily backups next to the newest one.", "The newest backup stays, so your chats can still be restored."),
    "archive" to Plain(2, "Old downloaded archives", "Zip and similar files in Downloads, usually unpacked already.", "Download it again if needed."),
    // tier 3: only the owner can judge
    "large-media" to Plain(3, "Big videos and audio", "Large videos, recordings or music.", "Up to you. Back it up to a computer or the cloud first if it matters."),
    "large-file" to Plain(3, "Big files", "Large files only you can judge.", "Up to you."),
    "sent-copy" to Plain(3, "Copies of what you sent", "A copy WhatsApp made when you sent this.", "The original is usually still in your gallery, but a photo taken inside WhatsApp exists only here. The chat stops showing it."),
    "screenshots" to Plain(3, "Old screenshots and recordings", "Screen captures older than three months.", "Nothing to lose unless you still need what they show."),
    "raw-copy" to Plain(3, "RAW copies of photos", "The unprocessed version of a photo you also have as a normal picture.", "The normal picture stays. Editing headroom is lost."),
    "burst" to Plain(3, "Burst shots", "One frame of a rapid series.", "The cover shot of the series stays."),
    "old-chat-media" to Plain(3, "Old chat media", "Pictures, videos and voice notes you received more than a year ago.", "The chat stops showing it. The sender may still have it."),
    "stale-download" to Plain(3, "Forgotten downloads", "Files in Downloads you have not touched in months.", "Up to you."),
    "recovered" to Plain(3, "Recovered fragments", "Pieces of files Android saved after a memory-card error.", "Almost always unreadable, but look first if you lost something recently."),
)

val IMAGE_EXT = setOf("jpg", "jpeg", "png", "webp", "gif", "heic", "heif", "bmp", "avif")
val RAW_EXT = setOf("dng", "arw", "cr2", "cr3", "nef", "orf", "rw2", "raw")
val VIDEO_EXT = setOf("mp4", "mkv", "mov", "avi", "webm", "3gp", "m4v", "ts", "flv", "wmv", "mpg", "mpeg")
val AUDIO_EXT = setOf("mp3", "m4a", "aac", "ogg", "opus", "wav", "flac", "amr", "wma")
val INSTALLER_EXT = setOf("apk", "xapk", "apks", "apkm")
val ARCHIVE_EXT = setOf("zip", "rar", "7z", "tar", "gz", "tgz", "bz2", "xz")
private val PARTIAL_EXT = setOf("crdownload", "tmpdownload")              // unmistakably a browser's half-finished download
private val PARTIAL_EXT_IN_DOWNLOADS = setOf("part", "partial", "download")   // only mean that inside Downloads
private val BACKUP_EXT = Regex("^(backup|bak|db|ab|crypt\\d*)\\z")
private val COMPUTER_JUNK = setOf(".ds_store", "thumbs.db", "ehthumbs.db", "desktop.ini")
private val THUMB_DIRS = setOf(".thumbnails", ".thumbnail", ".thumbs", ".thumb", ".thumbcache", ".stickerthumbs")
// A hidden cache folder is an app's doing wherever it sits. A visible one is only taken whole inside
// an app's own folder: someone may well keep a folder called "cache" or "geo_cache" of their own.
private val HIDDEN_CACHE_DIRS = setOf(".cache", ".image_cache", ".gallery_cache", ".diskcache")
private val CACHE_DIRS = setOf("cache", "caches", "code_cache", "image_cache", "imagecache", "diskcache", "webcache",
    "picasso-cache", "image_manager_disk_cache")
private val TEMP_DIRS = setOf("tmp", "temp", ".tmp", ".temp")
private val LOG_DIRS = setOf("logs", "log", ".logs", "crash", "crashes")
private val LOG_DIRS_ANYWHERE = setOf("mipushlog", "msflogs", "tbslog", "xlog")
private val SDK_JUNK = setOf(".utsystemconfig", ".datastorage", ".um", ".umeng", ".tbs", ".systemconfig")
private val WHATSAPP_SCRAP = setOf(".shared", ".trash")
private val SCREEN_DIRS = setOf("screenshots", "screenshot", "screen recordings", "screen recorder", "screenrecorder",
    "screenrecords", "screenrecord", "screen_recordings")
private val WHATSAPP_DATED_BACKUP = Regex("^msgstore-\\d{4}-\\d{2}-\\d{2}\\.\\d+\\.db\\.crypt\\d+\\z")
private val WHATSAPP_LIVE_BACKUP = Regex("^msgstore\\.db\\.crypt\\d+\\z")
private val TELEGRAM_CACHE = Regex("^telegram (images|video|documents|audio|files|stories)\\z")
private val PACKAGE = Regex("^(com|org|net|io|in|app|me|tv|co|de|cn|ru|us|air)\\.[a-z0-9_]+(\\.[a-z0-9_]+)*\\z")
private val SCREENSHOT_NAME = Regex("^screenshot[_-]")
private val SCREEN_RECORD_NAME = Regex("^screen[_-]?record")
private val SCREEN_RECORDER_NAME = Regex("^screenrecorder[_-]")
private val CAMERA_SUB = Regex("^(camera|\\d{3}[a-z_]+|100andro)\\z")
private val PRETTY_DROP = setOf("android", "app", "apps", "mobile", "client", "lite", "gps", "ad")

/** A verdict on one file or folder. */
class Hit(val category: String, val reason: String)

/** Returned by classifyFile for a file that must be left completely alone (it may still be in use). */
val LEAVE = Hit("", "")

/** JavaScript's toLowerCase(): the same for every phone language. */
fun lc(s: String): String = s.lowercase()

private fun lower(segs: List<String>): List<String> = segs.map(::lc)

fun extOf(name: String): String {
    val i = name.lastIndexOf('.')
    return if (i > 0) lc(name.substring(i + 1)) else ""
}

fun stemOf(name: String): String {
    val i = name.lastIndexOf('.')
    return lc(if (i > 0) name.substring(0, i) else name)
}

/** "image", "video", "audio" or "". */
fun mediaKind(name: String): String {
    val ext = extOf(name)
    return when {
        ext in IMAGE_EXT -> "image"
        ext in VIDEO_EXT -> "video"
        ext in AUDIO_EXT -> "audio"
        else -> ""
    }
}

private fun isWhatsApp(low: List<String>) = low.any { it == "com.whatsapp" || it == "com.whatsapp.w4b" || it.startsWith("whatsapp") }
private fun isTelegram(low: List<String>) = low.any { it == "telegram" || it.startsWith("org.telegram.") || it == "org.thunderdog.challegram" }
private fun isTelegramCache(low: List<String>) = low.any { TELEGRAM_CACHE.containsMatchIn(it) }
private fun inDownloads(low: List<String>) = low.any { it == "download" || it == "downloads" || it == "bluetooth" }
private fun isScreenCapture(low: List<String>, name: String) = low.any { it in SCREEN_DIRS } || SCREENSHOT_NAME.containsMatchIn(name) ||
    SCREEN_RECORD_NAME.containsMatchIn(name) || SCREEN_RECORDER_NAME.containsMatchIn(name)

/** True inside a folder that belongs to an app rather than to the person (Android/media/<package>, WhatsApp, ...). */
private fun inAppArea(low: List<String>): Boolean {
    for (i in 0 until low.size - 1) if (low[i] == "android" && low[i + 1] == "media") return true
    return isWhatsApp(low) || isTelegram(low) || low.any { PACKAGE.containsMatchIn(it) }
}

/**
 * Files that are never suggested and never removed, whatever else matches:
 *   .nomedia                 an empty marker that keeps a folder out of the gallery
 *   msgstore.db.crypt14      the WhatsApp backup a restore actually reads
 *   WhatsApp Databases/Backups, apart from the dated daily copies
 */
fun isProtected(segs: List<String>, name: String): Boolean {
    val n = lc(name)
    if (n == ".nomedia") return true
    if (WHATSAPP_LIVE_BACKUP.containsMatchIn(n)) return true
    val low = lower(segs)
    if (isWhatsApp(low) && ("databases" in low || "backups" in low)) return !WHATSAPP_DATED_BACKUP.containsMatchIn(n)
    return false
}

/**
 * A whole folder that can go as one item. `segs` are the folders above it, `name` is its own name.
 * Returns a Hit or null (null means: walk into it and judge the files one by one).
 */
fun classifyDir(segs: List<String>, name: String): Hit? {
    val n = lc(name)
    val low = lower(segs)
    if (n in THUMB_DIRS) return Hit("thumb-cache", "A folder of small preview pictures")
    if (isWhatsApp(low)) {
        if (n == ".statuses") return Hit("status-cache", "Status updates you already watched")
        if (n in WHATSAPP_SCRAP) return Hit("app-cache", "A scratch folder WhatsApp fills while sharing")
    }
    if (n in HIDDEN_CACHE_DIRS) return Hit("app-cache", "A cache folder an app refills by itself")
    if ((n in CACHE_DIRS || n.endsWith("_cache")) && inAppArea(low)) return Hit("app-cache", "A cache folder the app refills by itself")
    if (n in TEMP_DIRS && inAppArea(low)) return Hit("app-cache", "An app's scratch folder")
    if (n in LOG_DIRS_ANYWHERE || (n in LOG_DIRS && inAppArea(low))) return Hit("logs", "A folder of troubleshooting notes")
    if (n in SDK_JUNK) return Hit("sdk-junk", "Dropped here by an advertising or analytics kit")
    if (n == "lost.dir") return Hit("recovered", "Fragments saved after a memory-card error")
    return null
}

/**
 * One file. `siblings` is the set of lower-case names in the same folder (null when unknown).
 * Returns a Hit, LEAVE, or null. The first match wins and the order is fixed: scraps, then
 * redundant things, then big or old things.
 */
fun classifyFile(segs: List<String>, name: String, size: Long, ageDays: Int, siblings: Set<String>?, o: Thresholds = Thresholds()): Hit? {
    val n = lc(name)
    val low = lower(segs)
    val ext = extOf(n)
    val age = ageDays

    if (isProtected(segs, name)) return LEAVE

    // ---- tier 1
    if (n.startsWith(".trashed-")) return Hit("bin-leftover", "Deleted already; Android is holding it for 30 days")
    if (n.startsWith(".pending-") || ext in PARTIAL_EXT || (ext in PARTIAL_EXT_IN_DOWNLOADS && inDownloads(low))) {
        return if (age >= o.unfinishedDays) Hit("unfinished", "A download or save that never finished") else LEAVE
    }
    if (n in COMPUTER_JUNK || n.startsWith("._")) return Hit("computer-junk", "A helper file a computer left behind")
    if (n.startsWith(".thumbdata")) return Hit("thumb-cache", "A bundle of preview pictures")
    if (ext == "tmp" || ext == "temp") return if (age >= o.unfinishedDays) Hit("temp-file", "A scratch file nobody cleaned up") else LEAVE
    if (ext == "log" && inAppArea(low)) return Hit("logs", "A troubleshooting note from an app")

    // ---- tier 2
    if (ext in INSTALLER_EXT) return Hit("installer", "An app installer")
    if (WHATSAPP_DATED_BACKUP.containsMatchIn(n)) return Hit("old-backup", "An older daily backup; the newest one stays")
    if (isTelegramCache(low)) return Hit("cloud-media", "Telegram keeps the original in its cloud")
    if (ext in ARCHIVE_EXT && inDownloads(low) && age >= o.archiveDays) return Hit("archive", "A downloaded archive more than " + o.archiveDays + " days old")

    // ---- tier 3
    if (size >= o.largeBytes) {
        if (ext in VIDEO_EXT || ext in AUDIO_EXT) return Hit("large-media", if (ext in VIDEO_EXT) "A large video" else "A large audio file")
        return Hit("large-file", if (BACKUP_EXT.containsMatchIn(ext)) "A large file that looks like an app backup, so check before removing it" else "A large file")
    }
    if (isWhatsApp(low) && "sent" in low) return Hit("sent-copy", "A copy made when you sent this")
    if (isScreenCapture(low, n) && age >= o.screenshotDays) {
        return Hit("screenshots", if (ext in VIDEO_EXT) "A screen recording more than " + o.screenshotDays + " days old" else "A screenshot more than " + o.screenshotDays + " days old")
    }
    if (ext in RAW_EXT && siblings != null) {
        val stem = stemOf(n)
        for (e in listOf("jpg", "jpeg", "heic", "heif")) if ("$stem.$e" in siblings) return Hit("raw-copy", "The RAW version of $stem.$e")
    }
    if (n.contains("burst") && ext in IMAGE_EXT && !n.contains("cover")) return Hit("burst", "One frame of a burst")
    if (isWhatsApp(low) && "media" in low && age >= o.chatMediaDays) return Hit("old-chat-media", "Received more than a year ago")
    if (inDownloads(low) && age >= o.staleDays) return Hit("stale-download", "In Downloads, untouched for more than " + (o.staleDays / 30.0).roundToInt() + " months")
    return null
}

/**
 * Which copy of a duplicate should stay. Lower is better: the person's own folders beat download
 * and chat folders, so the copy that survives is the one they would look for first.
 */
fun keeperRank(segs: List<String>, name: String): Int {
    val low = lower(segs)
    if (isWhatsApp(low) && "sent" in low) return 8
    if (inAppArea(low)) return 7
    if (inDownloads(low)) return 6
    if (isScreenCapture(low, lc(name))) return 5
    if ("dcim" in low) return 0
    if ("pictures" in low) return 1
    if ("documents" in low) return 2
    if ("movies" in low || "music" in low || "recordings" in low) return 3
    return 4
}

// ------------------------------------------------------------------ whose is it?

private val KNOWN: Map<String, String> = mapOf(
    "com.whatsapp" to "WhatsApp", "com.whatsapp.w4b" to "WhatsApp Business", "org.telegram.messenger" to "Telegram",
    "org.telegram.messenger.web" to "Telegram", "org.thunderdog.challegram" to "Telegram X", "org.thoughtcrime.securesms" to "Signal",
    "com.instagram.android" to "Instagram", "com.facebook.katana" to "Facebook", "com.facebook.orca" to "Messenger",
    "com.snapchat.android" to "Snapchat", "com.twitter.android" to "X (Twitter)", "com.zhiliaoapp.musically" to "TikTok",
    "com.viber.voip" to "Viber", "com.discord" to "Discord", "com.spotify.music" to "Spotify", "com.netflix.mediaclient" to "Netflix",
    "com.google.android.youtube" to "YouTube", "com.google.android.apps.photos" to "Google Photos", "com.google.android.apps.maps" to "Google Maps",
    "com.linkedin.android" to "LinkedIn", "com.pinterest" to "Pinterest", "com.reddit.frontpage" to "Reddit", "com.microsoft.teams" to "Microsoft Teams",
    "us.zoom.videomeetings" to "Zoom", "com.truecaller" to "Truecaller", "in.mohalla.sharechat" to "ShareChat", "com.lenovo.anyshare.gps" to "SHAREit",
    "cn.xender" to "Xender", "com.mxtech.videoplayer.ad" to "MX Player", "org.videolan.vlc" to "VLC",
    "instagram" to "Instagram", "facebook" to "Facebook", "messenger" to "Messenger", "snapchat" to "Snapchat", "twitter" to "X (Twitter)",
    "tiktok" to "TikTok", "telegram" to "Telegram", "viber" to "Viber", "signal" to "Signal", "shareit" to "SHAREit", "xender" to "Xender",
    "zedge" to "Zedge", "snapseed" to "Snapseed", "picsart" to "Picsart", "capcut" to "CapCut", "inshot" to "InShot", "canva" to "Canva",
    "bluetooth" to "Bluetooth transfers", "download" to "Downloads", "downloads" to "Downloads", "documents" to "Documents", "music" to "Music",
    "movies" to "Movies", "pictures" to "Pictures", "dcim" to "Camera", "camera" to "Camera", "recordings" to "Recordings",
    "voice recorder" to "Recordings", "call recordings" to "Recordings", "lost.dir" to "Memory card", "podcasts" to "Podcasts",
    "ringtones" to "Ringtones", "notifications" to "Notification sounds", "alarms" to "Alarm sounds", "audiobooks" to "Audiobooks",
)

/** A friendly name for a folder or an app's package name. */
fun pretty(name: String): String {
    val low = lc(name)
    KNOWN[low]?.let { return it }
    if (PACKAGE.containsMatchIn(low)) {
        val parts = low.split(".").filter { it !in PRETTY_DROP }
        val last = parts.lastOrNull()?.takeIf { it.isNotEmpty() } ?: low
        return last.substring(0, 1).uppercase() + last.substring(1)
    }
    return name
}

/** The app or folder a person would say this belongs to. */
fun ownerOf(segs: List<String>, name: String, category: String): String {
    val low = lower(segs)
    if (low.any { it == "com.whatsapp.w4b" || it == "whatsapp business" }) return "WhatsApp Business"
    if (isWhatsApp(low)) return "WhatsApp"
    if (isTelegram(low) || isTelegramCache(low)) return "Telegram"
    for (i in 0 until low.size - 2) {
        if (low[i] == "android" && low[i + 1] == "media" && segs[i + 2].isNotEmpty()) return pretty(segs[i + 2])
    }
    segs.firstOrNull { PACKAGE.containsMatchIn(lc(it)) }?.let { return pretty(it) }
    val n = lc(name)
    if (category == "thumb-cache") return "Gallery previews"
    if (category == "recovered") return "Memory card"
    if (isScreenCapture(low, n)) return if ((low.joinToString("/") + "/" + n).contains("record")) "Screen recordings" else "Screenshots"
    for (folder in listOf("dcim", "pictures", "movies")) {
        val i = low.indexOf(folder)
        if (i < 0) continue
        val sub = segs.getOrNull(i + 1)
        if (sub.isNullOrEmpty() || CAMERA_SUB.containsMatchIn(lc(sub))) return KNOWN.getValue(folder)
        return KNOWN[lc(sub)] ?: (KNOWN.getValue(folder) + " › " + sub)
    }
    if (inDownloads(low)) return if ("bluetooth" in low) "Bluetooth transfers" else "Downloads"
    for (s in low) KNOWN[s]?.let { return it }
    return if (segs.size > 1) segs[0] + " › " + segs[1] else segs.getOrNull(0)?.takeIf { it.isNotEmpty() } ?: "This phone"
}

// ------------------------------------------------------------------ kinds of file, for the Manage screens

/** A coarse kind for the storage breakdown and the file filters. The order is the order shown. */
enum class FileKind(val label: String) {
    IMAGE("Photos"), VIDEO("Videos"), AUDIO("Audio"), DOCUMENT("Documents"), ARCHIVE("Archives"), INSTALLER("App installers"), OTHER("Other files")
}

private val DOCUMENT_EXT = setOf("pdf", "doc", "docx", "xls", "xlsx", "ppt", "pptx", "odt", "ods", "odp", "txt", "rtf", "csv", "md",
    "epub", "mobi", "html", "htm", "xml", "json", "pages", "numbers", "key", "vcf", "ics")

fun fileKind(name: String): FileKind {
    val ext = extOf(name)
    return when {
        ext in IMAGE_EXT || ext in RAW_EXT -> FileKind.IMAGE
        ext in VIDEO_EXT -> FileKind.VIDEO
        ext in AUDIO_EXT -> FileKind.AUDIO
        ext in DOCUMENT_EXT -> FileKind.DOCUMENT
        ext in ARCHIVE_EXT -> FileKind.ARCHIVE
        ext in INSTALLER_EXT -> FileKind.INSTALLER
        else -> FileKind.OTHER
    }
}
