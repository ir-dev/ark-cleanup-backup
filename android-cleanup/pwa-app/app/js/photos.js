/* Fingerprints of photos for "Similar photos" (similar.js), drawn on the phone and remembered.
 *
 * Drawing a 12-megapixel photo takes a phone about a tenth of a second, so each file is drawn once:
 * its fingerprint is kept in the browser's storage under its place, path, size and date, and drawn
 * again only when one of those changes. Nothing leaves the phone.
 */
import { GRID, greyOf, phash } from "./similar.js";
import * as store from "./store.js";

const KEY = "fingerprints-1";   // a new number whenever similar.js makes fingerprints differently
const KEEP_AT_MOST = 40000;

export const printKey = (p) => p.rootId + "\n" + p.path + "\n" + p.size + "\n" + p.ref.realMtime;

function canvas(w, h) {
  if (typeof OffscreenCanvas === "function") return new OffscreenCanvas(w, h);
  const c = document.createElement("canvas");
  c.width = w;
  c.height = h;
  return c;
}

/** The fingerprint of one picture file. Throws when the browser cannot draw it (HEIC on most phones). */
export async function fingerprint(file) {
  // Two steps down: the browser's own scaler to four times the grid, then a smooth draw to the grid.
  const bmp = await createImageBitmap(file, { resizeWidth: GRID * 4, resizeHeight: GRID * 4, resizeQuality: "high" });
  try {
    const c = canvas(GRID, GRID);
    const g = c.getContext("2d", { willReadFrequently: true });
    g.imageSmoothingEnabled = true;
    g.imageSmoothingQuality = "high";
    g.drawImage(bmp, 0, 0, GRID, GRID);
    return phash(greyOf(g.getImageData(0, 0, GRID, GRID).data, GRID * GRID));
  } finally {
    if (bmp.close) bmp.close();
  }
}

export class SearchStopped extends Error {
  constructor() { super("The search was stopped."); this.name = "SearchStopped"; }
}

/** The file behind a photo, only if it is still the one the check saw. */
async function fileOf(p) {
  const f = p.ref.file || (p.ref.handle ? await p.ref.handle.getFile() : await (await p.ref.parent.getFileHandle(p.name)).getFile());
  if (f.size !== p.size || f.lastModified !== p.ref.realMtime) throw new Error("changed since the check");
  return f;
}

/**
 * Fingerprints for these photos: remembered ones at once, the others drawn a few at a time.
 * opts: { signal: {aborted}, concurrency, onProgress(done, total, photo) }
 * Returns { prints: Map(photo id -> fingerprint), failed: [photo], made, reused }.
 * Stopping keeps what was drawn so far, so the next search carries on from there.
 */
export async function fingerprintAll(photos, opts) {
  const o = opts || {};
  const signal = o.signal || { aborted: false };
  const saved = (await store.get(KEY, null)) || {};
  const prints = new Map();
  const fresh = {};
  const todo = [];
  for (const p of photos) {
    const k = printKey(p);
    if (typeof saved[k] === "string") { prints.set(p.id, saved[k]); fresh[k] = saved[k]; } else todo.push(p);
  }
  const reused = prints.size;
  const failed = [];
  let done = reused, next = 0, made = 0;
  if (o.onProgress) o.onProgress(done, photos.length, null);
  const worker = async () => {
    while (next < todo.length && !signal.aborted) {
      const p = todo[next++];
      try {
        const h = await fingerprint(await fileOf(p));
        prints.set(p.id, h);
        fresh[printKey(p)] = h;
        made++;
      } catch (e) {
        failed.push(p);
      }
      done++;
      if (o.onProgress) o.onProgress(done, photos.length, p);
    }
  };
  await Promise.all(Array.from({ length: Math.max(1, Math.min(o.concurrency || 2, todo.length || 1)) }, worker));

  // Keep what this search used, then older entries (other folders) up to the limit.
  const keep = Object.assign({}, fresh);
  let count = Object.keys(keep).length;
  for (const k of Object.keys(saved)) { if (count >= KEEP_AT_MOST) break; if (!(k in keep)) { keep[k] = saved[k]; count++; } }
  await store.set(KEY, keep);
  if (signal.aborted) { const e = new SearchStopped(); e.partial = { prints, failed, made, reused }; throw e; }
  return { prints, failed, made, reused };
}
