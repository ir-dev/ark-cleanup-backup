/* ARK Cleanup for Android: similar photos, the pictures of one scene taken more than once.
 *
 * Pure functions: no DOM, no storage, no clock. The native app ports them line for line
 * (core/Similar.kt) and a test holds the two to the same answers.
 *
 *   fingerprint  the photo squeezed to 32 x 32 grey pixels, turned into its 8 x 8 coarsest patterns
 *                of light and dark (a cosine transform, as JPEG uses), and each of the 64 bits set when
 *                that pattern is stronger than the middle one (a "perceptual hash"). Half the bits are
 *                always set, so a sky or a shadow that many photos share does not make them alike.
 *                Size, exposure and JPEG quality hardly move it; another scene changes about half.
 *   difference   how many of the 64 bits two photos disagree on, as a percentage
 *   groups       photos that are all within the chosen difference of one another (and, if asked,
 *                taken within a time window of one another), gathered around the photo with the most
 *                look-alikes. The best shot of each group comes first and is the one that stays.
 *
 * Exact copies are not this module's business: the scanner finds those byte for byte, and only the
 * copy that stays of each is offered here.
 */
import { PLAIN, mediaKind } from "./rules.js";

export const GRID = 32;            // the photo is squeezed to GRID x GRID grey pixels
const LOW = 8;                     // and keeps the LOW x LOW coarsest patterns of its cosine transform
export const BITS = 64;

/** The variation the person may choose, in percent of the fingerprint. */
export const PCT = Object.freeze({ min: 1, max: 30, standard: 10 });

/** Photos smaller than this are icons, stickers and previews rather than photos. */
export const MIN_BYTES = 16 * 1024;

/** "Taken within": how far apart in time two photos of one group may be. 0 is any time. */
export const WINDOWS = Object.freeze([
  [0, "Any time"], [60000, "Within a minute"], [600000, "Within 10 minutes"], [3600000, "Within an hour"], [86400000, "Within a day"],
]);

export const SIMILAR_PLAIN = Object.freeze({
  label: "Similar photos",
  what: "A photo of the same scene as another one that stays: a retake, a burst frame or a near copy.",
  after: "The best shot of the group stays. Look before you remove: only you can tell which one you like.",
});

// ------------------------------------------------------------------ which files take part

/**
 * Can this file from the scan take part? r: { name, size, protected, leave, alias, dup, hit }.
 * A picture, big enough to be a photo, not something an app needs, not a scrap that goes anyway,
 * and not the spare copy of an exact duplicate (the copy that stays stands for the group).
 */
export function isCandidate(r) {
  if (mediaKind(r.name) !== "image") return false;
  if (r.size < MIN_BYTES || r.protected || r.leave || r.alias || r.dup) return false;
  if (r.hit && PLAIN[r.hit.category] && PLAIN[r.hit.category].tier === 1) return false;
  return true;
}

// ------------------------------------------------------------------ fingerprint

/** Grey level 0..255 of each pixel from RGBA bytes: 0.299 R + 0.587 G + 0.114 B, rounded, in whole numbers. */
export function greyOf(rgba, count) {
  const out = new Int32Array(count);
  for (let i = 0, p = 0; i < count; i++, p += 4) out[i] = Math.floor((299 * rgba[p] + 587 * rgba[p + 1] + 114 * rgba[p + 2] + 500) / 1000);
  return out;
}

/**
 * The cosine table, in whole numbers (times 4096), so that every sum below is exact: the native app
 * gets the same bits from the same pixels, with no rounding that could differ between the two.
 */
const COS = [];
for (let k = 0; k < LOW; k++) {
  const row = [];
  for (let n = 0; n < GRID; n++) row.push(Math.round(4096 * Math.cos((Math.PI * (2 * n + 1) * k) / (2 * GRID))));
  COS.push(row);
}

const hex8 = (n) => (n >>> 0).toString(16).padStart(8, "0");

/** The 64-bit perceptual hash of a GRID x GRID grey picture, as 16 hex digits, coarsest pattern first. */
export function phash(grey) {
  if (!grey || grey.length !== GRID * GRID) throw new Error("a fingerprint needs " + GRID + " x " + GRID + " grey pixels");
  // Rows first: for each row, how strongly each horizontal pattern is in it.
  const rows = [];
  for (let y = 0; y < GRID; y++) {
    const r = [];
    for (let u = 0; u < LOW; u++) {
      let sum = 0;
      for (let x = 0; x < GRID; x++) sum += grey[y * GRID + x] * COS[u][x];
      r.push(sum);
    }
    rows.push(r);
  }
  // Then down the columns: the strength of each of the 8 x 8 patterns, coarsest first.
  const coef = [];
  for (let v = 0; v < LOW; v++) {
    for (let u = 0; u < LOW; u++) {
      let sum = 0;
      for (let y = 0; y < GRID; y++) sum += COS[v][y] * rows[y][u];
      coef.push(sum);
    }
  }
  const sorted = coef.slice().sort((a, b) => a - b);
  const twiceMedian = sorted[31] + sorted[32];
  let hi = 0, lo = 0;
  for (let k = 0; k < BITS; k++) {
    if (2 * coef[k] > twiceMedian) {
      if (k < 32) hi |= 1 << (31 - k); else lo |= 1 << (63 - k);
    }
  }
  return hex8(hi) + hex8(lo);
}

// ------------------------------------------------------------------ difference

const POP = new Uint8Array(65536);
for (let i = 1; i < 65536; i++) POP[i] = POP[i >> 1] + (i & 1);
const pop32 = (v) => POP[v & 0xffff] + POP[v >>> 16];
const HEX16 = /^[0-9a-f]{16}$/;

/** How many of the 64 bits two fingerprints disagree on. */
export function distance(a, b) {
  return pop32((parseInt(a.slice(0, 8), 16) ^ parseInt(b.slice(0, 8), 16)) >>> 0) + pop32((parseInt(a.slice(8), 16) ^ parseInt(b.slice(8), 16)) >>> 0);
}

export function clampPct(pct) {
  const n = Math.round(Number(pct));
  return Number.isFinite(n) ? Math.min(PCT.max, Math.max(PCT.min, n)) : PCT.standard;
}

/** The most bits two photos may disagree on at this percentage. 10% allows 6 of 64. */
export function limitBits(pct) { return Math.floor((clampPct(pct) * BITS) / 100); }

/** Bits as a whole percentage, rounded half up: 6 bits is 9%. */
export function pctOf(bits) { return Math.floor((bits * 100 + BITS / 2) / BITS); }

// ------------------------------------------------------------------ groups

const cmp = (a, b) => (a < b ? -1 : a > b ? 1 : 0);

/** The frame the camera picked as the cover of a burst: the rules keep it, so it is the best shot here too. */
export function isBurstCover(name) { return !!name && /burst/i.test(name) && /cover/i.test(name); }

/**
 * photos: [{ id, name, hash, size, mtime, rank }]   hash: 16 hex digits; rank: rules.keeperRank of its place (lower is better)
 * opts:   { pct, windowMs }
 * Returns the groups, most alike first:
 *   [{ key, members: [{ photo, bits, pct }], bits, alike, spare, span }]
 *   members  the best shot first (bits 0), then the others by how far they are from it
 *   bits     the largest difference between any two members; alike is 100 minus it in percent
 *   spare    bytes of every member but the best; span: milliseconds from the first to the last taken
 * Photos without a fingerprint are left out.
 */
export function groupSimilar(photos, opts) {
  const o = opts || {};
  const limit = limitBits(o.pct == null ? PCT.standard : o.pct);
  const win = Math.max(0, Number(o.windowMs) || 0);
  const list = photos.filter((p) => p && typeof p.hash === "string" && HEX16.test(p.hash)).slice().sort((a, b) => cmp(a.id, b.id));
  const n = list.length;
  const hi = new Uint32Array(n), lo = new Uint32Array(n);
  for (let i = 0; i < n; i++) { hi[i] = parseInt(list[i].hash.slice(0, 8), 16); lo[i] = parseInt(list[i].hash.slice(8), 16); }
  const dist = (i, j) => pop32((hi[i] ^ hi[j]) >>> 0) + pop32((lo[i] ^ lo[j]) >>> 0);
  const near = (i, j) => win === 0 || Math.abs(list[i].mtime - list[j].mtime) <= win;

  // Every pair close enough. With a time window only photos close in time are compared.
  const nb = Array.from({ length: n }, () => []);
  const link = (i, j) => { const d = dist(i, j); if (d <= limit) { nb[i].push([j, d]); nb[j].push([i, d]); } };
  if (win > 0) {
    const byTime = Array.from({ length: n }, (_, i) => i).sort((a, b) => (list[a].mtime - list[b].mtime) || cmp(list[a].id, list[b].id));
    for (let a = 0; a < n; a++) for (let b = a + 1; b < n && list[byTime[b]].mtime - list[byTime[a]].mtime <= win; b++) link(byTime[a], byTime[b]);
  } else {
    for (let i = 0; i < n; i++) for (let j = i + 1; j < n; j++) link(i, j);
  }

  // The photo with the most look-alikes starts a group; the closest look-alikes join while they stay
  // within the limit of everyone already in it. Nobody is in two groups.
  const deg = nb.map((l) => l.length);
  const sum = nb.map((l) => l.reduce((a, e) => a + e[1], 0));
  const order = Array.from({ length: n }, (_, i) => i).filter((i) => deg[i] > 0)
    .sort((a, b) => (deg[b] - deg[a]) || (sum[a] - sum[b]) || cmp(list[a].id, list[b].id));
  const taken = new Uint8Array(n);
  const out = [];
  for (const c of order) {
    if (taken[c]) continue;
    const members = [c];
    const cands = nb[c].filter(([j]) => !taken[j]).sort((x, y) => (x[1] - y[1]) || cmp(list[x[0]].id, list[y[0]].id));
    for (const [j] of cands) {
      if (members.every((m) => dist(m, j) <= limit && near(m, j))) members.push(j);
    }
    if (members.length < 2) continue;
    for (const m of members) taken[m] = 1;

    // The best shot: a burst's cover, then the biggest file (more detail survives in it), then the
    // person's own folders, then the oldest.
    const cover = (i) => (isBurstCover(list[i].name) ? 1 : 0);
    members.sort((a, b) => (cover(b) - cover(a)) || (list[b].size - list[a].size) || (list[a].rank - list[b].rank) || (list[a].mtime - list[b].mtime) || cmp(list[a].id, list[b].id));
    const best = members[0];
    const rest = members.slice(1).sort((a, b) => (dist(best, a) - dist(best, b)) || cmp(list[a].id, list[b].id));
    const ordered = [best].concat(rest);
    let worst = 0, first = Infinity, last = -Infinity, spare = 0;
    for (let x = 0; x < ordered.length; x++) {
      const p = list[ordered[x]];
      first = Math.min(first, p.mtime); last = Math.max(last, p.mtime);
      if (x > 0) spare += p.size;
      for (let y = x + 1; y < ordered.length; y++) worst = Math.max(worst, dist(ordered[x], ordered[y]));
    }
    out.push({
      key: list[best].id,
      members: ordered.map((i) => { const bits = i === best ? 0 : dist(best, i); return { photo: list[i], bits, pct: pctOf(bits) }; }),
      bits: worst, alike: 100 - pctOf(worst), spare, span: last - first,
    });
  }
  return out.sort((a, b) => (a.bits - b.bits) || (b.spare - a.spare) || cmp(a.key, b.key));
}

/** Plain words for how far apart in time a group was taken. */
export function spanText(ms) {
  if (ms < 1000) return "taken at the same moment";
  const say = (n, word) => n + " " + word + (n === 1 ? "" : "s");
  if (ms < 60000) return "taken within " + say(Math.ceil(ms / 1000), "second");
  if (ms < 3600000) return "taken within " + say(Math.ceil(ms / 60000), "minute");
  if (ms < 86400000) return "taken within " + say(Math.ceil(ms / 3600000), "hour");
  return "taken " + say(Math.ceil(ms / 86400000), "day") + " apart";
}
