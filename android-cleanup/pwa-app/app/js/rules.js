/* ARK Cleanup for Android: the catalogue.
 *
 * Pure data and pure functions: no DOM, no storage, no clock. The same folder listing always gets
 * the same answer. A new kind of clutter is one entry in PLAIN plus one line in classifyDir or
 * classifyFile.
 *
 * Paths are arrays of folder names ("segments"), starting with the name of the folder the person
 * granted. Android never tells a web page where that folder sits, so every rule works on names
 * alone and matches at any depth.
 */

export const KB = 1024;
export const MB = 1024 * KB;
export const GB = 1024 * MB;

export const DEFAULTS = Object.freeze({
  largeBytes: 100 * MB,     // a file this big lands in "Worth a look"
  staleDays: 180,           // a download untouched this long is forgotten
  screenshotDays: 90,       // a screenshot or screen recording this old is offered
  archiveDays: 30,          // a zip in Downloads this old is usually unpacked already
  chatMediaDays: 365,       // received chat media this old is offered
  unfinishedDays: 1,        // a half-finished download younger than this may still be running
  dupMinBytes: 32 * KB,     // smaller files are not compared for duplicates
  dupFullMaxBytes: 2 * GB,  // larger files are not compared (hashing them would take too long)
});

export const TIER_CARDS = Object.freeze({
  1: { title: "Safe to clean", tone: "green", cta: "Clean all of this",
       tagline: "Preview pictures, leftovers of deleted or half-finished files and other scraps. The phone rebuilds what it needs, so there is nothing to lose." },
  2: { title: "Easy to get back", tone: "amber", cta: "Choose what to remove",
       tagline: "App installers you already used, exact duplicate copies and chat downloads that are still in the cloud. Anything here can be fetched again." },
  3: { title: "Worth a look", tone: "plum", cta: "Have a look",
       tagline: "Big videos, old screenshots, forgotten downloads and old chat media. Only you can judge these, so nothing goes unless you pick it." },
});

/** Category -> its tier and how a non-technical person should read it. */
export const PLAIN = Object.freeze({
  // tier 1: comes back on its own, or is pure scrap
  "thumb-cache":   { tier: 1, label: "Preview pictures", what: "Small previews the gallery keeps so it scrolls quickly.", after: "The gallery draws them again when it needs them." },
  "bin-leftover":  { tier: 1, label: "Already in the bin", what: "Things you deleted that Android is holding for 30 days.", after: "Gone for good, which is what the bin would do anyway." },
  "unfinished":    { tier: 1, label: "Unfinished downloads", what: "A download or save that stopped half-way.", after: "Nothing to lose. Start it again if you still want it." },
  "temp-file":     { tier: 1, label: "Temporary files", what: "Scratch files an app forgot to tidy away.", after: "Nothing to lose." },
  "computer-junk": { tier: 1, label: "Leftovers from a computer", what: "Hidden helper files a Mac or Windows PC added when folders were copied over.", after: "Nothing to lose." },
  "app-cache":     { tier: 1, label: "Temporary app files", what: "Copies an app keeps so it opens faster.", after: "The app makes new ones when it needs them." },
  "status-cache":  { tier: 1, label: "Watched statuses", what: "Status updates you already viewed.", after: "WhatsApp clears these itself after a day anyway." },
  "logs":          { tier: 1, label: "Activity logs", what: "Notes apps write about what they did, for troubleshooting.", after: "Nothing to lose." },
  "sdk-junk":      { tier: 1, label: "Tracking leftovers", what: "Files that advertising and analytics kits drop in shared storage.", after: "Nothing to lose. An app may write them again." },
  // tier 2: redundant, or one download away
  "installer":     { tier: 2, label: "Used app installers", what: "APK files for apps you have most likely installed already.", after: "The installed app keeps working. Download the file again if you ever need it." },
  "duplicate":     { tier: 2, label: "Duplicate copies", what: "Byte for byte the same as another file that stays.", after: "The other copy remains." },
  "cloud-media":   { tier: 2, label: "Chat downloads kept in the cloud", what: "Pictures and files Telegram downloaded so you could view them.", after: "Open the chat and Telegram downloads it again. Secret chats are the exception." },
  "old-backup":    { tier: 2, label: "Older chat backups", what: "WhatsApp keeps a week of daily backups next to the newest one.", after: "The newest backup stays, so your chats can still be restored." },
  "archive":       { tier: 2, label: "Old downloaded archives", what: "Zip and similar files in Downloads, usually unpacked already.", after: "Download it again if needed." },
  // tier 3: only the owner can judge
  "large-media":   { tier: 3, label: "Big videos and audio", what: "Large videos, recordings or music.", after: "Up to you. Back it up to a computer or the cloud first if it matters." },
  "large-file":    { tier: 3, label: "Big files", what: "Large files only you can judge.", after: "Up to you." },
  "sent-copy":     { tier: 3, label: "Copies of what you sent", what: "A copy WhatsApp made when you sent this.", after: "The original is usually still in your gallery, but a photo taken inside WhatsApp exists only here. The chat stops showing it." },
  "screenshots":   { tier: 3, label: "Old screenshots and recordings", what: "Screen captures older than three months.", after: "Nothing to lose unless you still need what they show." },
  "raw-copy":      { tier: 3, label: "RAW copies of photos", what: "The unprocessed version of a photo you also have as a normal picture.", after: "The normal picture stays. Editing headroom is lost." },
  "burst":         { tier: 3, label: "Burst shots", what: "One frame of a rapid series.", after: "The cover shot of the series stays." },
  "old-chat-media":{ tier: 3, label: "Old chat media", what: "Pictures, videos and voice notes you received more than a year ago.", after: "The chat stops showing it. The sender may still have it." },
  "stale-download":{ tier: 3, label: "Forgotten downloads", what: "Files in Downloads you have not touched in months.", after: "Up to you." },
  "recovered":     { tier: 3, label: "Recovered fragments", what: "Pieces of files Android saved after a memory-card error.", after: "Almost always unreadable, but look first if you lost something recently." },
});

export const IMAGE_EXT = new Set(["jpg", "jpeg", "png", "webp", "gif", "heic", "heif", "bmp", "avif"]);
export const RAW_EXT = new Set(["dng", "arw", "cr2", "cr3", "nef", "orf", "rw2", "raw"]);
export const VIDEO_EXT = new Set(["mp4", "mkv", "mov", "avi", "webm", "3gp", "m4v", "ts", "flv", "wmv", "mpg", "mpeg"]);
export const AUDIO_EXT = new Set(["mp3", "m4a", "aac", "ogg", "opus", "wav", "flac", "amr", "wma"]);
const INSTALLER_EXT = new Set(["apk", "xapk", "apks", "apkm"]);
const ARCHIVE_EXT = new Set(["zip", "rar", "7z", "tar", "gz", "tgz", "bz2", "xz"]);
const PARTIAL_EXT = new Set(["crdownload", "tmpdownload"]);          // unmistakably a browser's half-finished download
const PARTIAL_EXT_IN_DOWNLOADS = new Set(["part", "partial", "download"]);   // only mean that inside Downloads
const BACKUP_EXT = /^(backup|bak|db|ab|crypt\d*)$/;
const COMPUTER_JUNK = new Set([".ds_store", "thumbs.db", "ehthumbs.db", "desktop.ini"]);
const THUMB_DIRS = new Set([".thumbnails", ".thumbnail", ".thumbs", ".thumb", ".thumbcache", ".stickerthumbs"]);
// A hidden cache folder is an app's doing wherever it sits. A visible one is only taken whole inside
// an app's own folder: someone may well keep a folder called "cache" or "geo_cache" of their own.
const HIDDEN_CACHE_DIRS = new Set([".cache", ".image_cache", ".gallery_cache", ".diskcache"]);
const CACHE_DIRS = new Set(["cache", "caches", "code_cache", "image_cache", "imagecache", "diskcache", "webcache",
  "picasso-cache", "image_manager_disk_cache"]);
const TEMP_DIRS = new Set(["tmp", "temp", ".tmp", ".temp"]);
const LOG_DIRS = new Set(["logs", "log", ".logs", "crash", "crashes"]);
const LOG_DIRS_ANYWHERE = new Set(["mipushlog", "msflogs", "tbslog", "xlog"]);
const SDK_JUNK = new Set([".utsystemconfig", ".datastorage", ".um", ".umeng", ".tbs", ".systemconfig"]);
const WHATSAPP_SCRAP = new Set([".shared", ".trash"]);
const SCREEN_DIRS = new Set(["screenshots", "screenshot", "screen recordings", "screen recorder", "screenrecorder",
  "screenrecords", "screenrecord", "screen_recordings"]);
const WHATSAPP_DATED_BACKUP = /^msgstore-\d{4}-\d{2}-\d{2}\.\d+\.db\.crypt\d+$/i;
const WHATSAPP_LIVE_BACKUP = /^msgstore\.db\.crypt\d+$/i;
const TELEGRAM_CACHE = /^telegram (images|video|documents|audio|files|stories)$/;
const PACKAGE = /^(com|org|net|io|in|app|me|tv|co|de|cn|ru|us|air)\.[a-z0-9_]+(\.[a-z0-9_]+)*$/;
const BURST = /burst/i;

/** Returned by classifyFile for a file that must be left completely alone (it may still be in use). */
export const LEAVE = Object.freeze({ leave: true });

const lower = (segs) => segs.map((s) => s.toLowerCase());
const hit = (category, reason) => ({ category, reason });

export function extOf(name) {
  const i = name.lastIndexOf(".");
  return i > 0 ? name.slice(i + 1).toLowerCase() : "";
}

export function stemOf(name) {
  const i = name.lastIndexOf(".");
  return (i > 0 ? name.slice(0, i) : name).toLowerCase();
}

export function mediaKind(name) {
  const ext = extOf(name);
  if (IMAGE_EXT.has(ext)) return "image";
  if (VIDEO_EXT.has(ext)) return "video";
  if (AUDIO_EXT.has(ext)) return "audio";
  return "";
}

const isWhatsApp = (low) => low.some((s) => s === "com.whatsapp" || s === "com.whatsapp.w4b" || s.startsWith("whatsapp"));
const isTelegram = (low) => low.some((s) => s === "telegram" || s.startsWith("org.telegram.") || s === "org.thunderdog.challegram");
const isTelegramCache = (low) => low.some((s) => TELEGRAM_CACHE.test(s));
const inDownloads = (low) => low.some((s) => s === "download" || s === "downloads" || s === "bluetooth");
const isScreenCapture = (low, name) => low.some((s) => SCREEN_DIRS.has(s)) || /^screenshot[_-]/.test(name) ||
  /^screen[_-]?record/.test(name) || /^screenrecorder[_-]/.test(name);

/** True inside a folder that belongs to an app rather than to the person (Android/media/<package>, WhatsApp, ...). */
function inAppArea(low) {
  for (let i = 0; i + 1 < low.length; i++) if (low[i] === "android" && low[i + 1] === "media") return true;
  return isWhatsApp(low) || isTelegram(low) || low.some((s) => PACKAGE.test(s));
}

/**
 * Files that are never suggested and never removed, whatever else matches:
 *   .nomedia                 an empty marker that keeps a folder out of the gallery
 *   msgstore.db.crypt14      the WhatsApp backup a restore actually reads
 *   WhatsApp Databases/Backups, apart from the dated daily copies
 */
export function isProtected(segs, name) {
  const n = name.toLowerCase();
  if (n === ".nomedia") return true;
  if (WHATSAPP_LIVE_BACKUP.test(n)) return true;
  const low = lower(segs);
  if (isWhatsApp(low) && (low.includes("databases") || low.includes("backups"))) return !WHATSAPP_DATED_BACKUP.test(n);
  return false;
}

/**
 * A whole folder that can go as one item. `segs` are the folders above it, `name` is its own name.
 * Returns {category, reason} or null (null means: walk into it and judge the files one by one).
 */
export function classifyDir(segs, name) {
  const n = name.toLowerCase();
  const low = lower(segs);
  if (THUMB_DIRS.has(n)) return hit("thumb-cache", "A folder of small preview pictures");
  if (isWhatsApp(low)) {
    if (n === ".statuses") return hit("status-cache", "Status updates you already watched");
    if (WHATSAPP_SCRAP.has(n)) return hit("app-cache", "A scratch folder WhatsApp fills while sharing");
  }
  if (HIDDEN_CACHE_DIRS.has(n)) return hit("app-cache", "A cache folder an app refills by itself");
  if ((CACHE_DIRS.has(n) || n.endsWith("_cache")) && inAppArea(low)) return hit("app-cache", "A cache folder the app refills by itself");
  if (TEMP_DIRS.has(n) && inAppArea(low)) return hit("app-cache", "An app's scratch folder");
  if (LOG_DIRS_ANYWHERE.has(n) || (LOG_DIRS.has(n) && inAppArea(low))) return hit("logs", "A folder of troubleshooting notes");
  if (SDK_JUNK.has(n)) return hit("sdk-junk", "Dropped here by an advertising or analytics kit");
  if (n === "lost.dir") return hit("recovered", "Fragments saved after a memory-card error");
  return null;
}

/**
 * One file. `f` is {segs, name, size, ageDays, siblings} where `siblings` is the set of lower-case
 * names in the same folder. Returns {category, reason}, LEAVE, or null. The first match wins and
 * the order is fixed: scraps, then redundant things, then big or old things.
 */
export function classifyFile(f, opts) {
  const o = opts || DEFAULTS;
  const name = f.name;
  const n = name.toLowerCase();
  const low = lower(f.segs);
  const ext = extOf(n);
  const age = f.ageDays;

  if (isProtected(f.segs, name)) return LEAVE;

  // ---- tier 1
  if (n.startsWith(".trashed-")) return hit("bin-leftover", "Deleted already; Android is holding it for 30 days");
  if (n.startsWith(".pending-") || PARTIAL_EXT.has(ext) || (PARTIAL_EXT_IN_DOWNLOADS.has(ext) && inDownloads(low))) {
    return age >= o.unfinishedDays ? hit("unfinished", "A download or save that never finished") : LEAVE;
  }
  if (COMPUTER_JUNK.has(n) || n.startsWith("._")) return hit("computer-junk", "A helper file a computer left behind");
  if (n.startsWith(".thumbdata")) return hit("thumb-cache", "A bundle of preview pictures");
  if (ext === "tmp" || ext === "temp") return age >= o.unfinishedDays ? hit("temp-file", "A scratch file nobody cleaned up") : LEAVE;
  if (ext === "log" && inAppArea(low)) return hit("logs", "A troubleshooting note from an app");

  // ---- tier 2
  if (INSTALLER_EXT.has(ext)) return hit("installer", "An app installer");
  if (WHATSAPP_DATED_BACKUP.test(n)) return hit("old-backup", "An older daily backup; the newest one stays");
  if (isTelegramCache(low)) return hit("cloud-media", "Telegram keeps the original in its cloud");
  if (ARCHIVE_EXT.has(ext) && inDownloads(low) && age >= o.archiveDays) return hit("archive", "A downloaded archive more than " + o.archiveDays + " days old");

  // ---- tier 3
  if (f.size >= o.largeBytes) {
    if (VIDEO_EXT.has(ext) || AUDIO_EXT.has(ext)) return hit("large-media", VIDEO_EXT.has(ext) ? "A large video" : "A large audio file");
    return hit("large-file", BACKUP_EXT.test(ext) ? "A large file that looks like an app backup, so check before removing it" : "A large file");
  }
  if (isWhatsApp(low) && low.includes("sent")) return hit("sent-copy", "A copy made when you sent this");
  if (isScreenCapture(low, n) && age >= o.screenshotDays) {
    return hit("screenshots", VIDEO_EXT.has(ext) ? "A screen recording more than " + o.screenshotDays + " days old" : "A screenshot more than " + o.screenshotDays + " days old");
  }
  if (RAW_EXT.has(ext) && f.siblings) {
    const stem = stemOf(n);
    for (const e of ["jpg", "jpeg", "heic", "heif"]) if (f.siblings.has(stem + "." + e)) return hit("raw-copy", "The RAW version of " + stem + "." + e);
  }
  if (BURST.test(name) && IMAGE_EXT.has(ext) && !/cover/i.test(name)) return hit("burst", "One frame of a burst");
  if (isWhatsApp(low) && low.includes("media") && age >= o.chatMediaDays) return hit("old-chat-media", "Received more than a year ago");
  if (inDownloads(low) && age >= o.staleDays) return hit("stale-download", "In Downloads, untouched for more than " + Math.round(o.staleDays / 30) + " months");
  return null;
}

/**
 * Which copy of a duplicate should stay. Lower is better: the person's own folders beat download
 * and chat folders, so the copy that survives is the one they would look for first.
 */
export function keeperRank(segs, name) {
  const low = lower(segs);
  if (isWhatsApp(low) && low.includes("sent")) return 8;
  if (inAppArea(low)) return 7;
  if (inDownloads(low)) return 6;
  if (isScreenCapture(low, name.toLowerCase())) return 5;
  if (low.includes("dcim")) return 0;
  if (low.includes("pictures")) return 1;
  if (low.includes("documents")) return 2;
  if (low.includes("movies") || low.includes("music") || low.includes("recordings")) return 3;
  return 4;
}

// ------------------------------------------------------------------ whose is it?

const KNOWN = {
  "com.whatsapp": "WhatsApp", "com.whatsapp.w4b": "WhatsApp Business", "org.telegram.messenger": "Telegram",
  "org.telegram.messenger.web": "Telegram", "org.thunderdog.challegram": "Telegram X", "org.thoughtcrime.securesms": "Signal",
  "com.instagram.android": "Instagram", "com.facebook.katana": "Facebook", "com.facebook.orca": "Messenger",
  "com.snapchat.android": "Snapchat", "com.twitter.android": "X (Twitter)", "com.zhiliaoapp.musically": "TikTok",
  "com.viber.voip": "Viber", "com.discord": "Discord", "com.spotify.music": "Spotify", "com.netflix.mediaclient": "Netflix",
  "com.google.android.youtube": "YouTube", "com.google.android.apps.photos": "Google Photos", "com.google.android.apps.maps": "Google Maps",
  "com.linkedin.android": "LinkedIn", "com.pinterest": "Pinterest", "com.reddit.frontpage": "Reddit", "com.microsoft.teams": "Microsoft Teams",
  "us.zoom.videomeetings": "Zoom", "com.truecaller": "Truecaller", "in.mohalla.sharechat": "ShareChat", "com.lenovo.anyshare.gps": "SHAREit",
  "cn.xender": "Xender", "com.mxtech.videoplayer.ad": "MX Player", "org.videolan.vlc": "VLC",
  "instagram": "Instagram", "facebook": "Facebook", "messenger": "Messenger", "snapchat": "Snapchat", "twitter": "X (Twitter)",
  "tiktok": "TikTok", "telegram": "Telegram", "viber": "Viber", "signal": "Signal", "shareit": "SHAREit", "xender": "Xender",
  "zedge": "Zedge", "snapseed": "Snapseed", "picsart": "Picsart", "capcut": "CapCut", "inshot": "InShot", "canva": "Canva",
  "bluetooth": "Bluetooth transfers", "download": "Downloads", "downloads": "Downloads", "documents": "Documents", "music": "Music",
  "movies": "Movies", "pictures": "Pictures", "dcim": "Camera", "camera": "Camera", "recordings": "Recordings",
  "voice recorder": "Recordings", "call recordings": "Recordings", "lost.dir": "Memory card", "podcasts": "Podcasts",
  "ringtones": "Ringtones", "notifications": "Notification sounds", "alarms": "Alarm sounds", "audiobooks": "Audiobooks",
};

export function pretty(name) {
  const low = name.toLowerCase();
  if (KNOWN[low]) return KNOWN[low];
  if (PACKAGE.test(low)) {
    const parts = low.split(".").filter((p) => !["android", "app", "apps", "mobile", "client", "lite", "gps", "ad"].includes(p));
    const last = parts[parts.length - 1] || low;
    return last.charAt(0).toUpperCase() + last.slice(1);
  }
  return name;
}

/** The app or folder a person would say this belongs to. */
export function ownerOf(segs, name, category) {
  const low = lower(segs);
  if (low.some((s) => s === "com.whatsapp.w4b" || s === "whatsapp business")) return "WhatsApp Business";
  if (isWhatsApp(low)) return "WhatsApp";
  if (isTelegram(low) || isTelegramCache(low)) return "Telegram";
  for (let i = 0; i + 2 < low.length + 1; i++) {
    if (low[i] === "android" && low[i + 1] === "media" && segs[i + 2]) return pretty(segs[i + 2]);
  }
  const pkg = segs.find((s) => PACKAGE.test(s.toLowerCase()));
  if (pkg) return pretty(pkg);
  const n = name.toLowerCase();
  if (category === "thumb-cache") return "Gallery previews";
  if (category === "recovered") return "Memory card";
  if (isScreenCapture(low, n)) return /record/.test(low.join("/") + "/" + n) ? "Screen recordings" : "Screenshots";
  const at = (folder) => low.indexOf(folder);
  for (const folder of ["dcim", "pictures", "movies"]) {
    const i = at(folder);
    if (i < 0) continue;
    const sub = segs[i + 1];
    if (!sub || /^(camera|\d{3}[a-z_]+|100andro)$/i.test(sub)) return KNOWN[folder];
    return KNOWN[sub.toLowerCase()] || KNOWN[folder] + " › " + sub;
  }
  if (inDownloads(low)) return low.includes("bluetooth") ? "Bluetooth transfers" : "Downloads";
  for (const s of low) if (KNOWN[s]) return KNOWN[s];
  return segs.length > 1 ? segs[0] + " › " + segs[1] : segs[0] || "This phone";
}

// ------------------------------------------------------------------ what only Android itself can do

/** Clean-ups a web app cannot reach. Shown as plain steps; nothing here is run by ARK Cleanup. */
export const MORE_WAYS = Object.freeze([
  { id: "app-cache", title: "Clear app caches",
    steps: "Settings › Storage › Apps. Open a large app, then Storage & cache › Clear cache.",
    note: "Since Android 11 no cleaner can reach another app's cache, only Android itself. “Clear cache” is safe; “Clear storage” signs you out and erases that app's data." },
  { id: "photos", title: "Remove photos that are already backed up",
    steps: "Google Photos › your picture (top right) › Free up space on this device.",
    note: "Only removes photos and videos that are safely in your Google account." },
  { id: "bin", title: "Empty the bin",
    steps: "Gallery or Google Photos › Library › Bin › Empty. In Files by Google: menu › Trash.",
    note: "Deleted photos and files keep taking space for 30 days." },
  { id: "whatsapp", title: "Let WhatsApp sort its own media",
    steps: "WhatsApp › Settings › Storage and data › Manage storage.",
    note: "Lists items larger than 5 MB and things forwarded many times, chat by chat." },
  { id: "downloads", title: "Sort Downloads by size",
    steps: "Files by Google › Downloads › sort by Largest first.",
    note: "Android does not let any app open the Download folder as a whole. ARK Cleanup can check downloads you pick with “Check loose files”, or folders inside Download." },
  { id: "offline", title: "Offline videos, music and maps",
    steps: "Netflix, YouTube and Spotify: Downloads. Google Maps: your picture › Offline maps.",
    note: "Streaming downloads live inside each app, out of reach of any cleaner." },
  { id: "apps", title: "Uninstall apps you no longer open",
    steps: "Play Store › your picture › Manage apps and device › Manage › sort by Least used.",
    note: "An unused app takes space for itself, its data and its updates." },
  { id: "browser", title: "Clear the browser's saved pages",
    steps: "Chrome › ⋮ › Delete browsing data › Cached images and files.",
    note: "You stay signed in as long as “Cookies and site data” is left unticked." },
]);
