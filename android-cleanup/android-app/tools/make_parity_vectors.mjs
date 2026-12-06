#!/usr/bin/env node
/* Writes app/src/test/resources/parity.json: what the web app's JavaScript answers for a large set
 * of inputs. ParityTest.kt feeds the same inputs to the Kotlin port and expects the same answers,
 * so the two apps cannot drift apart unnoticed.
 *
 *     node tools/make_parity_vectors.mjs
 *
 * Run it again after changing anything in pwa-app/app/js/{rules,format,scanner,hash,actions,care,sample,similar}.js,
 * then make the Kotlin side match and run ./gradlew testDebugUnitTest.
 */
process.env.TZ = "UTC";
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";

const HERE = path.dirname(fileURLToPath(import.meta.url));
const PWA = path.join(HERE, "..", "..", "pwa-app");
const js = (f) => import(path.join(PWA, "app", "js", f));
const R = await js("rules.js");
const F = await js("format.js");
const { scan } = await js("scanner.js");
const { sampleKey, fullKey } = await js("hash.js");
const { toCsv, checklist } = await js("actions.js");
const C = await js("care.js");
const SIM = await js("similar.js");
const { SAMPLE_FILES, SAMPLE_OPTS } = await js("sample.js");
const { tree, NOW, bytes } = await import(path.join(PWA, "tests", "fakefs.mjs"));

// ------------------------------------------------------------------ rules

const FOLDERS = [
  "Internal storage", "Internal storage/DCIM/Camera", "Internal storage/DCIM/100ANDRO", "Internal storage/DCIM/Screenshots", "Internal storage/DCIM/Facebook",
  "Internal storage/Pictures", "Internal storage/Pictures/Screenshots", "Internal storage/Pictures/Instagram", "Internal storage/Pictures/My Trip",
  "Internal storage/Movies", "Internal storage/Movies/Screen recordings", "Internal storage/Movies/Instagram", "Internal storage/Music", "Internal storage/Recordings/Call",
  "Internal storage/Documents", "Internal storage/Documents/Work/2024", "Internal storage/Download", "Internal storage/Downloads", "Internal storage/Download/Bluetooth",
  "Internal storage/bluetooth", "Internal storage/Download/Telegram", "Internal storage/Android/media/com.whatsapp/WhatsApp/Media/WhatsApp Images",
  "Internal storage/Android/media/com.whatsapp/WhatsApp/Media/WhatsApp Images/Sent", "Internal storage/Android/media/com.whatsapp/WhatsApp/Media/WhatsApp Video",
  "Internal storage/Android/media/com.whatsapp/WhatsApp/Databases", "Internal storage/Android/media/com.whatsapp/WhatsApp/Backups",
  "Internal storage/Android/media/com.whatsapp.w4b/WhatsApp Business/Media/WhatsApp Business Images", "Internal storage/WhatsApp/Media/WhatsApp Audio",
  "Internal storage/Android/media/org.telegram.messenger/Telegram/Telegram Images", "Internal storage/Telegram/Telegram Documents", "Internal storage/Telegram/Telegram Stories",
  "Internal storage/Android/media/com.example.app", "Internal storage/Android/media/com.example.app/files/export", "Internal storage/Android/media",
  "Internal storage/com.foo.bar_baz/stuff", "Internal storage/MyStuff", "Internal storage/MyStuff/cache", "Internal storage/Snapseed", "Internal storage/LOST.DIR",
  "SD card", "SD card/DCIM", "DCIM", "Camera", "WhatsApp", "Download", "com.whatsapp", "Sent", "Media", "Databases", "Screenshots", "Some Folder/Deeper/Still",
  "Internal storage/Pictures/.thumbnails", "Internal storage/DCIM/Camera/Burst", "Internal storage/io.github.project/data", "Internal storage/Signal/Backups",
];
const NAMES = [
  "IMG_20260301_101500.jpg", "IMG_20260301_101500.JPG", "photo.heic", "IMG_0001.dng", "IMG_0001.jpg", "RAW_0002.CR2", "raw_0002.jpeg", "IMG_0003.nef",
  ".trashed-1767225600-IMG.jpg", ".TRASHED-1-x.png", ".pending-1767225600-VID.mp4", "movie.mkv.crdownload", "file.tmpdownload", "a.part", "b.partial", "c.download",
  ".DS_Store", "._resource", "Thumbs.db", "ehthumbs.db", "desktop.ini", ".thumbdata3--1967290299", ".thumbdata4", "x.tmp", "y.TEMP", "run.log", "crash.LOG",
  "app.apk", "bundle.xapk", "split.apks", "mirror.apkm", "pack.zip", "pack.RAR", "a.7z", "b.tar", "c.tar.gz", "d.tgz", "e.bz2", "f.xz",
  "msgstore.db.crypt14", "msgstore.db.crypt15", "MSGSTORE.DB.CRYPT12", "msgstore-2026-11-10.1.db.crypt14", "msgstore-2026-11-10.db.crypt14", "msgstore_old.db", "wa.db", "chatsettingsbackup.db.crypt1",
  "big.mp4", "big.MKV", "talk.mp3", "voice.opus", "disk.img", "data.bak", "save.backup", "old.ab", "x.crypt", "x.crypt9",
  "Screenshot_20250301-101010.png", "screenshot-1.jpg", "Screenshots.txt", "screen_record_1.mp4", "ScreenRecord-2.mp4", "screenrecorder_3.mp4", "screen-20250220.mp4", "Screen Recording 1.mov",
  "IMG_20250101_BURST001.jpg", "IMG_20250101_BURST001_COVER.jpg", "burst_cover.png", "Burst.txt", "00001.BURST.heic",
  ".nomedia", ".NOMEDIA", "noext", ".hidden", "trailing.", "a.b.c.d", "ticket.pdf", "notes.txt", "song.flac", "clip.3gp", "pic.avif", "anim.gif", "doc.docx", "über.jpg", "写真.png", "name with spaces.webp",
];
const SIZES = [5000, 250 * 1024 * 1024];
const AGES = [0, 1, 45, 100, 200, 400];
const DIR_NAMES = [".thumbnails", ".Thumbnails", ".thumbs", ".thumb", ".thumbnail", ".thumbcache", ".stickerthumbs", ".Statuses", ".Shared", ".trash", ".cache", ".image_cache", ".gallery_cache", ".diskcache",
  "cache", "Cache", "caches", "code_cache", "image_cache", "imagecache", "diskcache", "webcache", "picasso-cache", "image_manager_disk_cache", "geo_cache", "my_cache", "_cache",
  "tmp", "temp", ".tmp", ".temp", "logs", "log", ".logs", "crash", "crashes", "MiPushLog", "msflogs", "tbslog", "xlog", ".UTSystemConfig", ".DataStorage", ".um", ".umeng", ".tbs", ".systemconfig",
  "LOST.DIR", "lost.dir", "Camera", "Sent", "Media", "Private", "data", "obb", "Screenshots", "Telegram Images"];
const PRETTY = ["com.whatsapp", "com.example.app", "org.videolan.vlc", "com.lenovo.anyshare.gps", "io.github.project", "com.android", "app.lite", "DCIM", "Download", "My Folder", "net.osmand.plus", "com.mxtech.videoplayer.ad",
  "co.uk.thing", "com.Foo.Bar", "air.com.game.mobile", "LOST.DIR", "Voice Recorder", "x"];

const dict = new Map();
const code = (v) => { const k = JSON.stringify(v); if (!dict.has(k)) dict.set(k, dict.size); return dict.get(k); };
const allNames = new Set(NAMES.map((n) => n.toLowerCase()));
const fileCodes = [];
const ownerCodes = [];
for (const folder of FOLDERS) {
  const segs = folder.split("/");
  for (const name of NAMES) {
    for (const size of SIZES) for (const age of AGES) {
      const v = R.classifyFile({ segs, name, size, ageDays: age, siblings: allNames });
      fileCodes.push(code(v === R.LEAVE ? "LEAVE" : v ? [v.category, v.reason] : null));
    }
    const noSiblings = R.classifyFile({ segs, name, size: 5000, ageDays: 400, siblings: null });
    const cat = noSiblings && noSiblings !== R.LEAVE ? noSiblings.category : "";
    ownerCodes.push(code([cat, R.ownerOf(segs, name, cat), R.ownerOf(segs, name, "thumb-cache"), R.ownerOf(segs, name, "recovered"), R.keeperRank(segs, name), R.isProtected(segs, name),
      noSiblings === R.LEAVE ? "LEAVE" : noSiblings ? noSiblings.reason : null]));
  }
}
const dirCodes = [];
for (const folder of FOLDERS) for (const name of DIR_NAMES) { const v = R.classifyDir(folder.split("/"), name); dirCodes.push(code(v ? [v.category, v.reason] : null)); }
const custom = { largeBytes: 4000, staleDays: 40, screenshotDays: 2, archiveDays: 300, chatMediaDays: 50, unfinishedDays: 30, dupMinBytes: 1, dupFullMaxBytes: 2 };
const customCodes = [];
for (const folder of FOLDERS) for (const name of NAMES) {
  const v = R.classifyFile({ segs: folder.split("/"), name, size: 5000, ageDays: 45, siblings: allNames }, custom);
  customCodes.push(code(v === R.LEAVE ? "LEAVE" : v ? [v.category, v.reason] : null));
}

const rules = {
  folders: FOLDERS, names: NAMES, sizes: SIZES, ages: AGES, dirNames: DIR_NAMES, custom,
  dict: Array.from(dict.keys()).map((k) => JSON.parse(k)), files: fileCodes, owners: ownerCodes, dirs: dirCodes, customFiles: customCodes,
  pretty: PRETTY.map((p) => [p, R.pretty(p)]),
  names2: NAMES.map((n) => [n, R.extOf(n), R.stemOf(n), R.mediaKind(n)]),
  plain: Object.keys(R.PLAIN).map((k) => [k, R.PLAIN[k].tier, R.PLAIN[k].label, R.PLAIN[k].what, R.PLAIN[k].after]),
  cards: [1, 2, 3].map((t) => [t, R.TIER_CARDS[t].title, R.TIER_CARDS[t].tone, R.TIER_CARDS[t].cta, R.TIER_CARDS[t].tagline]),
  defaults: R.DEFAULTS,
};

// ------------------------------------------------------------------ format

const NUMS = [0, 1, 512, 1023, 1024, 1025, 1536, 10240, 104857, 1048575, 1048576, 1572864, 104857600, 104805172, 1073741824, 1610612736, 5368709120, 107374182400, 1099511627776, 5497558138880, 123456789, 999999999999];
const DAYS = [0, 0.5, 1, 1.9, 2, 14, 30, 31, 44, 45, 46, 75, 200, 364, 365, 366, 400, 547, 548, 700, 730, 1000, 3650];
const SPANS = [0, 59e3, 119e3, 120e3, 10 * 60e3, 59 * 60e3, 60 * 60e3, 89 * 60e3, 91 * 60e3, 23 * 3600e3, 24 * 3600e3, 36 * 3600e3, 5 * 86400e3, 30 * 86400e3, 31 * 86400e3, 45 * 86400e3, 400 * 86400e3];
const COUNTS = [0, 1, 2, 999, 1000, 1049, 1050, 9999, 10000, 48211, 999499, 999500, 1000000, 1250000, 12345678];
const WORDS = ["", "a", "WhatsApp", "Telegram", "Camera", "Downloads", "Gallery previews", "Screenshots", "über", "写真", "Camera › Trip", "x".repeat(200)];
const format = {
  human: NUMS.map((n) => [n, F.human(n)]),
  plural: COUNTS.map((n) => [n, F.plural(n, "file")]),
  ago: DAYS.map((d) => [d, F.ago(d)]),
  when: SPANS.map((s) => [s, F.when(NOW - s, NOW)]),
  compact: COUNTS.map((n) => [n, F.compact(n)]),
  hue: WORDS.map((w) => [w, F.hue(w)]),
  date: [0, 86399999, 86400000, NOW, 1709164800000, 1735689599000].map((ms) => [ms, F.dateText(ms)]),
};

// ------------------------------------------------------------------ fingerprints

const hashes = [];
for (const [seed, n] of [[1, 0], [1, 1], [2, 100], [3, 65536], [4, 131071], [5, 131072], [6, 131073], [7, 200000], [8, 4194304], [9, 4194305], [10, 9000000]]) {
  const f = new File([bytes(seed, n)], "x");
  hashes.push([seed, n, await sampleKey(f), await fullKey(f)]);
}

// ------------------------------------------------------------------ whole scans

function itemOut(it) {
  return [it.id, it.path, it.name, it.kind, it.size, it.files, it.ageDays, it.tier, it.category, it.label, it.reason, it.owner, it.dup, it.copies, it.keep, it.media, it.what, it.after];
}

async function scenario(name, trees, roots, opts, extra) {
  const built = trees.map((t) => { const spec = {}; for (const [p, b, age, seed] of t.files) spec[p] = { bytes: b, age, seed }; return tree(t.name, spec); });
  const jsRoots = roots.map((r) => {
    const top = built[r.tree];
    const handle = r.sub ? top.at(r.sub) : top;
    return Object.assign({ id: r.id, name: handle.name, handle }, r.sample ? { opts: SAMPLE_OPTS } : {});
  });
  const res = await scan(jsRoots, Object.assign({ now: NOW, concurrency: 1 }, opts, { keep: new Set((opts && opts.keep) || []) }));
  const out = {
    name, now: NOW, trees, roots, opts: opts || {},
    items: res.items.map(itemOut),
    groups: Object.keys(res.groups).sort().map((k) => [k, res.groups[k].map((m) => m.id)]),
    totals: [res.totals.all.size, res.totals.all.count, res.totals.byTier[1].size, res.totals.byTier[1].count, res.totals.byTier[2].size, res.totals.byTier[2].count, res.totals.byTier[3].size, res.totals.byTier[3].count],
    stats: [res.stats.files, res.stats.dirs, res.stats.bytes, res.stats.overlaps, res.stats.aliases],
    rootStats: res.stats.roots.map((r) => [r.id, r.files, r.bytes, r.skipped]),
    photos: res.photos.map((p) => p.id),
  };
  if (extra) Object.assign(out, extra(res));
  return out;
}

const KBs = 1024;
const sampleTree = { name: "Sample phone", files: SAMPLE_FILES.map(([p, kb, age, seed]) => [p, kb * KBs, age, seed]) };
const messy = { name: "Internal storage", files: [
  ["DCIM/Camera/a.jpg", 90000, 10, 1], ["DCIM/Camera/a (1).jpg", 90000, 10, 1], ["Pictures/a-copy.jpg", 90000, 5, 1], ["Download/a.jpg", 90000, 400, 1],
  ["DCIM/Camera/IMG_1.dng", 70000, 30, 2], ["DCIM/Camera/img_1.JPG", 50000, 30, 3], ["DCIM/Camera/IMG_2.dng", 70000, 30, 4],
  ["DCIM/Camera/empty.jpg", 0, 500, 5], ["DCIM/Camera/.nomedia", 0, 500, 6], ["Download/big-video.mp4", 400000, 3, 7], ["Download/big-video (1).mp4", 400000, 2, 7],
  ["Download/half.zip.part", 5000, 5, 8], ["Download/fresh.crdownload", 5000, 0, 9], ["Download/old.zip", 40000, 31, 10], ["Download/new.zip", 40000, 29, 11],
  ["Download/Bluetooth/card.vcf", 2000, 181, 12], ["Download/sub/deeper/thing.bin", 300000, 10, 13], ["Android/media/com.whatsapp/WhatsApp/Media/WhatsApp Images/x.jpg", 60000, 366, 14],
  ["Android/media/com.whatsapp/WhatsApp/Media/WhatsApp Images/Sent/x.jpg", 60000, 3, 14], ["Android/media/com.whatsapp/WhatsApp/Databases/msgstore.db.crypt14", 80000, 0, 15],
  ["Android/media/com.whatsapp/WhatsApp/Backups/msgstore.db.crypt14", 80000, 0, 15], ["Android/media/com.whatsapp/WhatsApp/Databases/msgstore-2026-11-09.1.db.crypt14", 80000, 2, 15],
  ["Android/media/com.example.app/cache/a/b/c.bin", 12345, 9, 16], ["Android/media/com.example.app/cache/d.bin", 54321, 7, 17], ["Android/media/com.example.app/logs/1.log", 100, 1, 18],
  ["Android/media/com.example.app/files/run.log", 200, 1, 19], ["Android/media/com.example.app/files/keep.dat", 40000, 1, 20], ["MyStuff/cache/mine.dat", 40000, 1, 21],
  ["MyStuff/.cache/theirs.dat", 40000, 1, 22], ["LOST.DIR/0001", 9000, 900, 23], ["Movies/clip.mp4", 90000, 10, 24], ["Music/clip-backup.mp4", 90000, 10, 24],
  ["Documents/a.txt", 100, 1, 25], ["Documents/b.txt", 100, 1, 25], ["Documents/Thumbs.db", 700, 1, 26], ["Pictures/.thumbnails/1.jpg", 3000, 1, 27], ["Pictures/.thumbnails/deep/2.jpg", 4000, 2, 28],
  ["Pictures/Screenshots/Screenshot_1.png", 30000, 91, 29], ["Pictures/Screenshots/Screenshot_2.png", 30000, 89, 30], ["Telegram/Telegram Video/v.mp4", 50000, 1, 31],
  ["z-last/same-a.bin", 77777, 4, 32], ["a-first/same-a.bin", 77777, 4, 32], ["a-first/same-b.bin", 77777, 4, 32],
] };
const small = { largeBytes: 300 * KBs, dupMinBytes: 8 * KBs };
const scans = [
  await scenario("the sample phone", [sampleTree], [{ id: "sample", tree: 0, sample: true }], {}, (res) => ({
    csv: toCsv(res.items),
    checklist: checklist(res.items.filter((it) => it.tier >= 2), F.human),
  })),
  await scenario("a messy phone, one place", [messy], [{ id: "r1", tree: 0 }], small),
  await scenario("the same folder given twice", [messy], [{ id: "r1", tree: 0 }, { id: "r2", tree: 0 }], small),
  await scenario("a folder that is also on the list on its own", [messy], [{ id: "r1", tree: 0 }, { id: "r2", tree: 0, sub: "DCIM" }], small),
  await scenario("two overlapping places, inner one first", [messy], [{ id: "r1", tree: 0, sub: "Download" }, { id: "r2", tree: 0 }], small),
  await scenario("two separate places", [messy, sampleTree], [{ id: "r1", tree: 0 }, { id: "r2", tree: 1 }], small),
  await scenario("hidden items and custom thresholds", [messy], [{ id: "r1", tree: 0 }],
    { largeBytes: 80000, staleDays: 4, screenshotDays: 90, archiveDays: 30, chatMediaDays: 2, unfinishedDays: 6, dupMinBytes: 50, dupFullMaxBytes: 100000, keep: ["Internal storage/Download/old.zip", "Internal storage/LOST.DIR"] }),
];

// ------------------------------------------------------------------ contacts and care

const CONTACT_SETS = [
  [],
  [{ name: ["Asha"], tel: ["+91 98765 43210"], email: [] }, { name: ["Asha R"], tel: ["09876543210"], email: ["Asha@Example.com"] }, { name: ["asha  r"], tel: ["12345"], email: [] },
    { name: ["Ben"], tel: ["555 0100"], email: ["ben@x.org"] }, { name: ["Benjamin"], tel: [], email: [" BEN@x.org "] }, { name: [""], tel: ["98765 43210"], email: [] }, { name: ["Cara"], tel: ["1234567"], email: [] },
    { name: ["Cara"], tel: ["7654321"], email: [] }, { name: ["Zed"], tel: ["1234567", "1234567 "], email: [] }, { name: [], tel: [], email: [] }],
  [{ name: ["A"], tel: ["1111111"], email: [] }, { name: ["B"], tel: ["2222222"], email: [] }],
];
const contacts = CONTACT_SETS.map((set) => { const r = C.findDuplicateContacts(set); return { input: set.map((c) => [(c.name || [])[0] || "", c.tel || [], c.email || []]), checked: r.checked, groups: r.groups.map((g) => [g.reason, g.members.map((m) => [m.name, m.tels, m.emails])]) }; });
const care = {
  program: C.SPEAKER_PROGRAM, seconds: C.SPEAKER_SECONDS,
  mask: ["", "123", "1234", "+91 98765 43210", "555-0100"].map((t) => [t, C.maskNumber(t)]),
  level: [[0, 0, 0], [1, -1, 1, -1], [0.5, 0.5], [0.001, -0.002, 0.0005]].map((a) => [a, C.levelDb(Float32Array.from(a))]),
  heard: [[-60, -45], [-60, -50], [-60, -50.4], [-30, -29]].map(([q, t]) => [q, t, C.heardTone(q, t).heard, C.heardTone(q, t).gain]),
};

// ------------------------------------------------------------------ similar photos

function rng(seed) {
  let x = (Math.imul(seed + 1, 2654435761) >>> 0) || 1;
  return () => { x ^= x << 13; x >>>= 0; x ^= x >>> 17; x ^= x << 5; x >>>= 0; return x; };
}
const greys = [];
{
  const next = rng(77);
  for (const c of [[0, 0, 0], [255, 255, 255], [255, 0, 0], [0, 255, 0], [0, 0, 255], [1, 1, 1], [254, 253, 252], [128, 128, 128]]) greys.push([...c, SIM.greyOf(Uint8ClampedArray.from([...c, 255]), 1)[0]]);
  for (let i = 0; i < 300; i++) { const c = [next() & 255, next() & 255, next() & 255]; greys.push([...c, SIM.greyOf(Uint8ClampedArray.from([...c, 255]), 1)[0]]); }
}
// Pictures: flat, a gradient, patterns, noise, and small changes of each, as whole grey levels.
const pictures = [];
{
  const G = SIM.GRID;
  const make = (f) => { const g = new Int32Array(G * G); for (let y = 0; y < G; y++) for (let x = 0; x < G; x++) g[y * G + x] = Math.max(0, Math.min(255, Math.round(f(x, y)))); return g; };
  const shapes = [() => 128, () => 0, (x, y) => 255 - 4 * (x + y), (x, y) => 120 + 70 * Math.sin(x / 3) * Math.cos(y / 4), (x, y) => (x > 12 && x < 20 && y > 5 && y < 27 ? 230 : 30),
    (x, y) => 128 + 100 * Math.cos(y / 2 + x / 5), (x, y) => (((x >> 2) + (y >> 2)) % 2 ? 200 : 60), (x, y) => 200 - 4 * (x + y) + (Math.hypot(x - 8, y - 9) < 5 ? 40 : 0)];
  for (let i = 0; i < shapes.length; i++) {
    const noise = rng(100 + i);
    for (const [dx, light, jitter] of [[0, 0, 0], [1, 0, 0], [0, 15, 0], [0, 0, 6]]) {
      const g = make((x, y) => shapes[i](x + dx, y) + light + (jitter ? (noise() % (2 * jitter + 1)) - jitter : 0));
      pictures.push([Array.from(g), SIM.phash(g)]);
    }
  }
}
const hexOf = (hi, lo) => (hi >>> 0).toString(16).padStart(8, "0") + (lo >>> 0).toString(16).padStart(8, "0");
const flipBits = (hash, next, count) => {
  let hi = parseInt(hash.slice(0, 8), 16), lo = parseInt(hash.slice(8), 16);
  for (let i = 0; i < count; i++) { const k = next() % 64; if (k < 32) hi ^= 1 << (31 - k); else lo ^= 1 << (63 - k); }
  return hexOf(hi, lo);
};
const photoSets = [];
for (const seed of [1, 2, 3]) {
  const next = rng(500 + seed);
  const bases = Array.from({ length: 6 }, () => hexOf(next(), next()));
  const set = [];
  for (let i = 0; i < 70; i++) {
    const base = bases[next() % bases.length];
    const id = "r" + (next() % 3) + ":Phone/DCIM/" + String(i).padStart(3, "0") + ".jpg";
    const name = i % 13 === 0 ? "IMG_" + i + "_BURST001_COVER.jpg" : i % 7 === 0 ? "IMG_" + i + "_BURST002.jpg" : "IMG_" + i + ".jpg";
    set.push({ id, name, hash: i % 17 === 5 ? "" : flipBits(base, next, next() % 14), size: 40000 + (next() % 8) * 5000, mtime: NOW - (next() % 40) * 30000 - (i % 5) * 86400000, rank: next() % 9 });
  }
  photoSets.push(set);
}
const groupings = [];
for (let s2 = 0; s2 < photoSets.length; s2++) {
  for (const pct of [1, 5, 10, 17, 30]) for (const windowMs of [0, 60000, 3600000]) {
    const groups = SIM.groupSimilar(photoSets[s2], { pct, windowMs });
    groupings.push([s2, pct, windowMs, groups.map((g) => [g.key, g.members.map((m) => [m.photo.id, m.bits, m.pct]), g.bits, g.alike, g.spare, g.span])]);
  }
}
const pairs = [];
{
  const next = rng(9);
  for (let i = 0; i < 200; i++) { const a = hexOf(next(), next()), b = i % 3 ? flipBits(a, next, next() % 40) : hexOf(next(), next()); pairs.push([a, b, SIM.distance(a, b)]); }
}
const similar = {
  grid: SIM.GRID, bits: SIM.BITS, pct: [SIM.PCT.min, SIM.PCT.max, SIM.PCT.standard], minBytes: SIM.MIN_BYTES, windows: SIM.WINDOWS, plain: [SIM.SIMILAR_PLAIN.label, SIM.SIMILAR_PLAIN.what, SIM.SIMILAR_PLAIN.after],
  greys, pictures, pairs,
  limits: Array.from({ length: 41 }, (_, i) => [i, SIM.limitBits(i)]),
  pcts: Array.from({ length: 65 }, (_, i) => [i, SIM.pctOf(i)]),
  spans: [0, 999, 1000, 1001, 20000, 59999, 60000, 61000, 3599999, 3600000, 7200001, 86399999, 86400000, 86400001, 400 * 86400000].map((ms) => [ms, SIM.spanText(ms)]),
  covers: ["IMG_20250101_120000_BURST001_COVER.jpg", "00001.burst_cover.heic", "IMG_BURST002.jpg", "cover.jpg", "Burst.txt", "COVERBURST.png", ""].map((n) => [n, SIM.isBurstCover(n)]),
  photoSets: photoSets.map((set) => set.map((p) => [p.id, p.name, p.hash, p.size, p.mtime, p.rank])),
  groupings,
};

const out = path.join(HERE, "..", "app", "src", "test", "resources", "parity.json");
fs.mkdirSync(path.dirname(out), { recursive: true });
fs.writeFileSync(out, JSON.stringify({ rules, format, hashes, scans, contacts, care, similar }));
console.log("wrote", path.relative(process.cwd(), out), Math.round(fs.statSync(out).size / 1024) + " KB:",
  fileCodes.length, "file verdicts,", dirCodes.length, "folder verdicts,", scans.length, "whole scans,", scans.reduce((a, s) => a + s.items.length, 0), "items,",
  pictures.length, "fingerprints,", groupings.length, "groupings of look-alikes");
