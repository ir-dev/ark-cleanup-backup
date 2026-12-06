/* "Try it with sample files": a pretend phone built in the browser's private storage.
 *
 * It exists so anyone can see what ARK Cleanup finds and what removing feels like before trusting it
 * with a real folder. The files are real (the scanner and the remover treat them like any other
 * folder) but tiny, so the sample uses a lower "big file" threshold. Ages are kept in a side table
 * because a freshly written file is always dated today.
 */
import * as store from "./store.js";

export const SAMPLE_ID = "sample";
export const SAMPLE_NAME = "Sample phone";
const DIR = "ark-cleanup-sample";
const KB = 1024;
const DAY = 86400000;

/** Thresholds scaled down to the sample's small files. */
export const SAMPLE_OPTS = Object.freeze({ largeBytes: 300 * KB, dupMinBytes: 8 * KB });

/** [path, size in KB, age in days, content seed]. Two files with the same seed and size are identical. */
export const SAMPLE_FILES = Object.freeze([
  ["DCIM/Camera/IMG_20260301_101500.jpg", 180, 250, 1],
  ["DCIM/Camera/IMG_20260301_101622.jpg", 175, 250, 2],
  ["DCIM/Camera/IMG_20261020_174400.jpg", 190, 22, 3],
  ["DCIM/Camera/VID_20250712_184500.mp4", 520, 480, 4],
  ["DCIM/Camera/IMG_20250101_120000_BURST001_COVER.jpg", 96, 310, 5],
  ["DCIM/Camera/IMG_20250101_120000_BURST002.jpg", 95, 310, 6],
  ["DCIM/Camera/IMG_20250101_120000_BURST003.jpg", 97, 310, 7],
  ["DCIM/Camera/IMG_20260210_090000.dng", 280, 270, 8],
  ["DCIM/Camera/IMG_20260210_090000.jpg", 120, 270, 9],
  ["DCIM/Camera/.trashed-1767225600-IMG_20251201_083000.jpg", 150, 12, 10],
  ["DCIM/Camera/.pending-1767225600-VID_20251130.mp4", 90, 20, 11],
  ["DCIM/.thumbnails/.thumbdata3--1967290299", 260, 300, 12],
  ["DCIM/.thumbnails/1700000001.jpg", 9, 300, 13],
  ["DCIM/.thumbnails/1700000002.jpg", 9, 200, 14],
  ["DCIM/.thumbnails/1700000003.jpg", 8, 40, 15],
  ["DCIM/Screenshots/Screenshot_20250301-101010.png", 64, 620, 16],
  ["DCIM/Screenshots/Screenshot_20250614-221530.png", 58, 515, 17],
  ["DCIM/Screenshots/Screenshot_20261103-081200.png", 61, 8, 18],
  ["Pictures/Instagram/IMG_20260301_101500.jpg", 180, 240, 1],
  ["Pictures/.thumbnails/1700000101.jpg", 10, 100, 19],
  ["Pictures/Holiday/beach.jpg", 140, 400, 20],
  ["Movies/Screen recordings/screen-20250220-193000.mp4", 210, 630, 21],
  ["Download/setup-game-v2.apk", 260, 40, 22],
  ["Download/holiday-pack.zip", 120, 200, 23],
  ["Download/bank-statement-2024.pdf", 40, 400, 24],
  ["Download/movie.mkv.crdownload", 200, 30, 25],
  ["Download/IMG_20260301_101500 (1).jpg", 180, 100, 1],
  ["Download/ticket.pdf", 30, 5, 26],
  ["Android/media/com.whatsapp/WhatsApp/Media/.Statuses/a1b2c3.jpg", 45, 0, 27],
  ["Android/media/com.whatsapp/WhatsApp/Media/.Statuses/d4e5f6.jpg", 48, 0, 28],
  ["Android/media/com.whatsapp/WhatsApp/Media/.Statuses/0a9b8c.mp4", 110, 0, 29],
  ["Android/media/com.whatsapp/WhatsApp/Media/WhatsApp Images/IMG-20240102-WA0001.jpg", 90, 600, 30],
  ["Android/media/com.whatsapp/WhatsApp/Media/WhatsApp Images/IMG-20240214-WA0019.jpg", 85, 560, 31],
  ["Android/media/com.whatsapp/WhatsApp/Media/WhatsApp Images/IMG-20261028-WA0004.jpg", 92, 14, 32],
  ["Android/media/com.whatsapp/WhatsApp/Media/WhatsApp Images/Sent/IMG-20250102-WA0007.jpg", 88, 300, 33],
  ["Android/media/com.whatsapp/WhatsApp/Media/WhatsApp Video/VID-20240505-WA0003.mp4", 360, 550, 34],
  ["Android/media/com.whatsapp/WhatsApp/Media/WhatsApp Documents/IMG_20260301_101622.jpg", 175, 60, 2],
  ["Android/media/com.whatsapp/WhatsApp/Databases/msgstore.db.crypt14", 240, 0, 35],
  ["Android/media/com.whatsapp/WhatsApp/Databases/msgstore-2026-11-10.1.db.crypt14", 238, 1, 36],
  ["Android/media/com.whatsapp/WhatsApp/Databases/msgstore-2026-11-09.1.db.crypt14", 237, 2, 37],
  ["Android/media/com.whatsapp/WhatsApp/Databases/msgstore-2026-11-08.1.db.crypt14", 236, 3, 38],
  ["Android/media/com.whatsapp/WhatsApp/.Shared/share-tmp-1", 22, 2, 39],
  ["Android/media/org.telegram.messenger/Telegram/Telegram Images/1_5123456789.jpg", 70, 90, 40],
  ["Android/media/org.telegram.messenger/Telegram/Telegram Images/1_5123456790.jpg", 72, 80, 41],
  ["Android/media/org.telegram.messenger/Telegram/Telegram Video/4_5123456791.mp4", 190, 75, 42],
  ["Documents/notes.txt", 2, 3, 43],
  ["Documents/.DS_Store", 6, 150, 44],
  ["Documents/Thumbs.db", 14, 150, 45],
  ["Music/favourite-song.mp3", 150, 700, 46],
]);

/**
 * Photos that show the scene of another photo, a little changed, so "Similar photos" has a retake and
 * a burst to find: seed -> [scene seed, pixels the subject moved right, pixels down, how much lighter].
 * Copies with the same seed stay identical.
 */
export const SAMPLE_SCENES = Object.freeze({ 2: [1, 2, 1, 0.03], 6: [5, 1, 0, 0], 7: [5, 2, 0, 0] });

function xorshift(seed) {
  let x = (Math.imul(seed + 1, 2654435761) >>> 0) || 1;
  return () => { x ^= x << 13; x >>>= 0; x ^= x >>> 17; x ^= x << 5; x >>>= 0; return x; };
}

function filler(seed, n) {
  const out = new Uint8Array(n);
  const next = xorshift(seed);
  for (let i = 0; i < n; i++) out[i] = next() & 255;
  return out;
}

/** A small real picture, so the sample shows thumbnails and previews. Same seed, same picture. */
async function picture(seed, type) {
  const [scene, dx, dy, lighter] = SAMPLE_SCENES[seed] || [seed, 0, 0, 0];
  try {
    const c = document.createElement("canvas");
    c.width = 160; c.height = 120;
    const g = c.getContext("2d");
    const next = xorshift(scene);
    const h = next() % 360;
    const grad = g.createLinearGradient(0, 0, 160, 120);
    grad.addColorStop(0, "hsl(" + h + " 70% 62%)");
    grad.addColorStop(1, "hsl(" + ((h + 70) % 360) + " 65% 38%)");
    g.fillStyle = grad;
    g.fillRect(0, 0, 160, 120);
    for (let i = 0; i < 4; i++) {
      g.fillStyle = "hsla(" + ((h + 150 + i * 40) % 360) + " 80% 80% / .55)";
      g.beginPath();
      g.arc(next() % 160 + dx, next() % 120 + dy, 10 + (next() % 26), 0, Math.PI * 2);
      g.fill();
    }
    if (lighter) { g.fillStyle = "rgba(255, 255, 255, " + lighter + ")"; g.fillRect(0, 0, 160, 120); }
    const blob = await new Promise((resolve) => c.toBlob(resolve, type, 0.8));
    return blob ? new Uint8Array(await blob.arrayBuffer()) : null;
  } catch (e) {
    return null;
  }
}

async function content(path, kb, seed) {
  const size = Math.round(kb * KB);
  const body = filler(seed, size);
  const name = path.slice(path.lastIndexOf("/") + 1);
  if (name.startsWith(".thumbdata")) return body;
  const type = /\.jpe?g$/i.test(path) ? "image/jpeg" : /\.png$/i.test(path) ? "image/png" : "";
  if (type) {
    // A picture followed by filler still opens as a picture, and stays byte-identical per seed.
    const pic = await picture(seed, type);
    if (pic && pic.length < size) body.set(pic, 0);
  }
  return body;
}

function asRoot(handle, mtimes) {
  return { id: SAMPLE_ID, name: SAMPLE_NAME, kind: "sample", handle, state: "granted", readonly: false,
    mtimes: new Map(Object.entries(mtimes)), opts: SAMPLE_OPTS };
}

export function sampleSupported() {
  return !!(navigator.storage && navigator.storage.getDirectory);
}

/** Build (or rebuild) the pretend phone and return it as a folder the scanner can read. */
export async function buildSample(now) {
  const base = now == null ? Date.now() : now;
  const top = await navigator.storage.getDirectory();
  try { await top.removeEntry(DIR, { recursive: true }); } catch (e) { /* first time */ }
  const root = await top.getDirectoryHandle(DIR, { create: true });
  const mtimes = {};
  for (const [path, kb, age, seed] of SAMPLE_FILES) {
    const parts = path.split("/");
    let dir = root;
    for (const p of parts.slice(0, -1)) dir = await dir.getDirectoryHandle(p, { create: true });
    const fh = await dir.getFileHandle(parts[parts.length - 1], { create: true });
    const w = await fh.createWritable();
    await w.write(await content(path, kb, seed));
    await w.close();
    mtimes[path] = base - age * DAY;
  }
  await store.set("sampleMtimes", mtimes);
  return asRoot(root, mtimes);
}

/** The sample from an earlier visit, if it is still there. */
export async function loadSample() {
  if (!sampleSupported()) return null;
  try {
    const top = await navigator.storage.getDirectory();
    const root = await top.getDirectoryHandle(DIR);
    return asRoot(root, (await store.get("sampleMtimes", {})) || {});
  } catch (e) {
    return null;
  }
}

export async function removeSample() {
  try {
    const top = await navigator.storage.getDirectory();
    await top.removeEntry(DIR, { recursive: true });
  } catch (e) { /* nothing to remove */ }
  await store.set("sampleMtimes", {});
}
