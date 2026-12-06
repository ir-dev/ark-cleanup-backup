import test from "node:test";
import assert from "node:assert/strict";
import { GRID, PCT, MIN_BYTES, WINDOWS, greyOf, phash, distance, limitBits, pctOf, clampPct, groupSimilar, isCandidate, isBurstCover, spanText } from "../app/js/similar.js";
import { scan } from "../app/js/scanner.js";
import { removeItems } from "../app/js/actions.js";
import { tree, root, NOW } from "./fakefs.mjs";

const KB = 1024;
const N = GRID * GRID;

/** A grey picture from a function of (x, y) giving 0..255. */
function picture(f) {
  const g = new Int32Array(N);
  for (let y = 0; y < GRID; y++) for (let x = 0; x < GRID; x++) g[y * GRID + x] = Math.max(0, Math.min(255, Math.round(f(x, y))));
  return g;
}
const ones = (hash) => distance(hash, "0000000000000000");
/** Flip the given bit numbers (0 = first bit of the first row) of a fingerprint. */
function flip(hash, bits) {
  let hi = parseInt(hash.slice(0, 8), 16), lo = parseInt(hash.slice(8), 16);
  for (const k of bits) { if (k < 32) hi ^= 1 << (31 - k); else lo ^= 1 << (63 - k); }
  return (hi >>> 0).toString(16).padStart(8, "0") + (lo >>> 0).toString(16).padStart(8, "0");
}
const BASE = "9c3a5ef01b7d2486";
const photo = (id, hash, extra) => Object.assign({ id, hash, size: 100000, mtime: NOW, rank: 4 }, extra || {});
const ids = (groups) => groups.map((g) => g.members.map((m) => m.photo.id));

test("grey levels use the usual weights, rounded to whole levels", () => {
  const g = greyOf(new Uint8ClampedArray([255, 0, 0, 255, 0, 255, 0, 255, 0, 0, 255, 255, 10, 20, 30, 255, 255, 255, 255, 0]), 5);
  assert.deepEqual(Array.from(g), [76, 150, 29, 18, 255]);
});

test("a fingerprint follows the picture's patterns, not its brightness", () => {
  const scene = (x, y) => 120 + 70 * Math.sin(x / 3) * Math.cos(y / 4) + (x > 18 && y < 10 ? 50 : 0);
  const h = phash(picture(scene));
  assert.match(h, /^[0-9a-f]{16}$/);
  assert.equal(ones(h), 32, "half the bits are set: each says whether a pattern is above the middle one");
  assert.ok(distance(phash(picture((x, y) => scene(x, y) * 0.8 + 20)), h) <= 2, "a darker, flatter exposure of the same scene");
  assert.ok(distance(phash(picture((x, y) => scene(x + 1, y))), h) <= 10, "the camera moved a little");
  assert.ok(distance(phash(picture((x, y) => 128 + 100 * Math.cos(y / 2 + x / 5))), h) >= 16, "another scene");
  assert.throws(() => phash(new Int32Array(10)), /32 x 32/);
});

test("a sky or a gradient that many photos share does not make them alike", () => {
  // Two different scenes under the same strong light-to-dark gradient: the trap a difference hash falls into.
  const lit = (f) => picture((x, y) => 200 - 4 * (x + y) + f(x, y));
  const a = phash(lit((x, y) => (Math.hypot(x - 8, y - 9) < 5 ? 40 : 0) + (Math.hypot(x - 24, y - 20) < 6 ? -30 : 0)));
  const b = phash(lit((x, y) => (Math.hypot(x - 20, y - 6) < 4 ? 45 : 0) + (Math.hypot(x - 6, y - 25) < 7 ? 35 : 0)));
  assert.ok(distance(a, b) > limitBits(PCT.standard), "two scenes under one light are not look-alikes at the standard 10%: " + distance(a, b) + " bits");
});

test("a flat picture has only its overall brightness, the first pattern", () => {
  assert.equal(phash(picture(() => 128)), "8000000000000000");
  assert.equal(phash(picture(() => 0)), "0000000000000000");
});

test("difference in bits and in percent", () => {
  assert.equal(distance(BASE, BASE), 0);
  assert.equal(distance("0000000000000000", "ffffffffffffffff"), 64);
  assert.equal(distance(BASE, flip(BASE, [0, 31, 32, 63])), 4);
  assert.equal(distance(flip(BASE, [5]), BASE), 1);
  assert.equal(limitBits(10), 6, "10% allows 6 of 64 bits");
  assert.equal(limitBits(1), 0);
  assert.equal(limitBits(30), 19);
  assert.equal(pctOf(6), 9);
  assert.equal(pctOf(8), 13, "12.5 rounds up");
  assert.equal(pctOf(0), 0);
  assert.equal(pctOf(64), 100);
  assert.equal(clampPct(0), PCT.min);
  assert.equal(clampPct(99), PCT.max);
  assert.equal(clampPct("12"), 12);
  assert.equal(clampPct("nonsense"), PCT.standard);
  assert.equal(limitBits(500), 19, "out of range percentages are held to the range");
  for (let p = PCT.min; p <= PCT.max; p++) assert.ok(pctOf(limitBits(p)) <= p, p + "% never lets in a pair shown as more different");
});

test("look-alikes are grouped, the rest are not", () => {
  const groups = groupSimilar([
    photo("a", BASE), photo("b", flip(BASE, [1, 9])), photo("c", flip(BASE, [3, 17, 40])),
    photo("far", flip(BASE, [0, 2, 4, 6, 8, 10, 12, 14, 16, 18, 20, 22])), photo("other", "0123456789abcdef"),
  ], { pct: 10 });
  assert.deepEqual(ids(groups).map((g) => g.slice().sort()), [["a", "b", "c"]]);
  const g = groups[0];
  assert.equal(g.members[0].bits, 0);
  assert.equal(g.bits, 5, "b and c are 5 bits apart");
  assert.equal(g.alike, 100 - pctOf(5));
  assert.equal(g.spare, 200000);
  assert.equal(g.span, 0);
  assert.deepEqual(groupSimilar([photo("a", BASE), photo("far", flip(BASE, [0, 2, 4, 6, 8, 10, 12, 14, 16, 18, 20, 22]))], { pct: 20 }).length, 1, "a looser limit takes in the far one");
});

test("everyone in a group is within the limit of everyone else", () => {
  // a-b 5 bits, b-c 5 bits, but a-c 10 bits: at 6 bits they cannot all be one group.
  const a = BASE, b = flip(BASE, [0, 1, 2, 3, 4]), c = flip(b, [10, 11, 12, 13, 14]);
  const groups = groupSimilar([photo("a", a), photo("b", b), photo("c", c)], { pct: 10 });
  assert.equal(groups.length, 1);
  assert.equal(groups[0].members.length, 2);
  for (let p = PCT.min; p <= PCT.max; p++) {
    for (const grp of groupSimilar([photo("a", a), photo("b", b), photo("c", c), photo("d", flip(a, [20, 21])), photo("e", flip(c, [30]))], { pct: p })) {
      for (const x of grp.members) for (const y of grp.members) assert.ok(distance(x.photo.hash, y.photo.hash) <= limitBits(p), p + "%: " + x.photo.id + "-" + y.photo.id);
      assert.ok(grp.members.every((m) => m.pct <= p));
    }
  }
});

test("nobody is in two groups, and the photo with most look-alikes leads", () => {
  const list = [];
  for (let i = 0; i < 6; i++) list.push(photo("s" + i, flip(BASE, i ? [i] : [])));
  for (let i = 0; i < 3; i++) list.push(photo("t" + i, flip("f0f0f0f0f0f0f0f0", i ? [40 + i] : [])));
  const groups = groupSimilar(list, { pct: 10 });
  assert.equal(groups.length, 2);
  const seen = groups.flatMap((g) => g.members.map((m) => m.photo.id));
  assert.equal(new Set(seen).size, seen.length);
  assert.equal(seen.length, 9);
});

test("the best shot is a burst's cover, then the biggest file, then the person's own folder, then the oldest", () => {
  const best = (list) => groupSimilar(list, { pct: 10 })[0].members[0].photo.id;
  assert.equal(best([photo("frame", BASE, { name: "IMG_1_BURST002.jpg", size: 99000 }), photo("cover", flip(BASE, [2]), { name: "IMG_1_BURST001_COVER.jpg", size: 90000 })]), "cover");
  assert.equal(best([photo("small", BASE, { size: 90000 }), photo("big", flip(BASE, [2]), { size: 120000 })]), "big");
  assert.equal(best([photo("chat", BASE, { rank: 7 }), photo("camera", flip(BASE, [2]), { rank: 0 })]), "camera");
  assert.equal(best([photo("new", BASE, { mtime: NOW }), photo("old", flip(BASE, [2]), { mtime: NOW - 5000 })]), "old");
  assert.equal(best([photo("b", BASE), photo("a", flip(BASE, [2]))]), "a", "then by id, so the answer never depends on order");
  const g = groupSimilar([photo("best", BASE, { size: 300000 }), photo("x4", flip(BASE, [1, 2, 3, 4])), photo("x1", flip(BASE, [9]))], { pct: 10 })[0];
  assert.deepEqual(g.members.map((m) => [m.photo.id, m.bits]), [["best", 0], ["x1", 1], ["x4", 4]], "the others by how far they are from the best");
});

test("a time window keeps apart photos that only look alike", () => {
  const list = [photo("mon", BASE, { mtime: NOW }), photo("mon2", flip(BASE, [1]), { mtime: NOW + 20000 }), photo("tue", flip(BASE, [2]), { mtime: NOW + 86400000 })];
  assert.equal(groupSimilar(list, { pct: 10 })[0].members.length, 3, "any time");
  const within = groupSimilar(list, { pct: 10, windowMs: 60000 });
  assert.deepEqual(ids(within).map((g) => g.slice().sort()), [["mon", "mon2"]]);
  assert.equal(within[0].span, 20000);
  assert.equal(spanText(within[0].span), "taken within 20 seconds");
  assert.deepEqual(WINDOWS.map((w) => w[0]), [0, 60000, 600000, 3600000, 86400000]);
});

test("most alike first, then the most space", () => {
  const groups = groupSimilar([
    photo("a1", BASE), photo("a2", flip(BASE, [1, 2, 3, 4])),
    photo("b1", "00ff00ff00ff00ff"), photo("b2", flip("00ff00ff00ff00ff", [7])),
    photo("c1", "ff00ff00ff00ff00", { size: 900000 }), photo("c2", flip("ff00ff00ff00ff00", [7]), { size: 500000 }),
  ], { pct: 10 });
  assert.deepEqual(groups.map((g) => g.key), ["c1", "b1", "a1"]);
});

test("the same photos in any order give the same groups; photos without a fingerprint are left out", () => {
  const list = [];
  for (let i = 0; i < 40; i++) list.push(photo("p" + String(i).padStart(2, "0"), flip(i % 2 ? BASE : "13579bdf02468ace", [i % 7, (i * 3) % 11, 20 + (i % 5)]), { size: 50000 + (i % 4) * 1000, mtime: NOW + i * 1000 }));
  const want = JSON.stringify(groupSimilar(list, { pct: 12 }));
  const shuffled = list.slice().reverse();
  shuffled.push(photo("nohash", ""), photo("badhash", "xyz"), { id: "nothing" });
  assert.equal(JSON.stringify(groupSimilar(shuffled, { pct: 12 })), want);
  assert.deepEqual(groupSimilar([], { pct: 10 }), []);
});

test("a burst's cover is recognised the way the rules recognise it", () => {
  assert.equal(isBurstCover("IMG_20250101_120000_BURST001_COVER.jpg"), true);
  assert.equal(isBurstCover("00001.burst_cover.heic"), true);
  assert.equal(isBurstCover("IMG_20250101_120000_BURST002.jpg"), false);
  assert.equal(isBurstCover("cover.jpg"), false);
  assert.equal(isBurstCover(undefined), false);
});

test("which files take part", () => {
  const base = { name: "IMG_1.jpg", size: 200 * KB, protected: false, leave: false, alias: false, dup: "", hit: null };
  const ok = (over) => isCandidate(Object.assign({}, base, over));
  assert.equal(ok({}), true);
  assert.equal(ok({ name: "IMG_1.HEIC" }), true);
  assert.equal(ok({ name: "clip.mp4" }), false, "not a picture");
  assert.equal(ok({ name: "IMG_1.dng" }), false, "RAW files are not pictures a browser can draw");
  assert.equal(ok({ size: MIN_BYTES - 1 }), false, "an icon or a sticker");
  assert.equal(ok({ protected: true }), false);
  assert.equal(ok({ leave: true }), false);
  assert.equal(ok({ alias: true }), false, "the same file reached twice");
  assert.equal(ok({ dup: "123:f:abc" }), false, "the spare copy of an exact duplicate");
  assert.equal(ok({ hit: { category: "bin-leftover" } }), false, "scraps go anyway");
  assert.equal(ok({ hit: { category: "burst" } }), true, "a burst frame is exactly what this is for");
  assert.equal(ok({ hit: { category: "old-chat-media" } }), true);
});

test("the scan hands back the photos that may be compared, one per exact duplicate group", async () => {
  const dcim = tree("DCIM", {
    "Camera/IMG_1.jpg": { kb: 180, age: 10, seed: 1 },
    "Camera/IMG_2.jpg": { kb: 90, age: 9, seed: 2 },
    "Camera/VID_1.mp4": { kb: 300, age: 9, seed: 3 },
    "Camera/tiny.png": { kb: 4, age: 9, seed: 4 },
    "Camera/.trashed-1767225600-IMG_0.jpg": { kb: 150, age: 12, seed: 5 },
    ".thumbnails/1.jpg": { kb: 30, age: 3, seed: 6 },
  });
  const pics = tree("Pictures", { "copy of IMG_1.jpg": { kb: 180, age: 2, seed: 1 }, "Holiday/beach.jpg": { kb: 60, age: 400, seed: 7 } });
  const res = await scan([root("r1", dcim), root("r2", pics, { readonly: true })], { now: NOW, dupMinBytes: 8 * KB });
  assert.deepEqual(res.photos.map((p) => p.path), ["DCIM/Camera/IMG_1.jpg", "DCIM/Camera/IMG_2.jpg", "Pictures/Holiday/beach.jpg"]);
  const beach = res.photos[2];
  assert.equal(beach.readonly, true);
  assert.equal(beach.media, "image");
  assert.equal(beach.kind, "file");
  assert.equal(beach.ageDays, 400);
  assert.equal(beach.owner, "Pictures › Holiday");
  assert.equal(res.photos[0].rank, 0, "camera folder");
  assert.equal(beach.rank, 1, "pictures folder");
  assert.ok(beach.ref.handle && beach.ref.parent && beach.ref.realMtime);

  const [gkey] = Object.keys(res.groups);
  const members = res.groups[gkey];
  assert.deepEqual(members.map((m) => [m.path, m.rootId, m.readonly, m.protected, m.media]), [
    ["DCIM/Camera/IMG_1.jpg", "r1", false, false, "image"], ["Pictures/copy of IMG_1.jpg", "r2", true, false, "image"]]);
  assert.equal(members[1].mtime, NOW - 2 * 86400000);
});

test("removing similar photos keeps one of each group, and says so in its own words", async () => {
  const dcim = tree("DCIM", { "Camera/a.jpg": { kb: 80, age: 3, seed: 1 }, "Camera/b.jpg": { kb: 70, age: 3, seed: 2 } });
  const res = await scan([root("r1", dcim)], { now: NOW });
  const [a, b] = res.photos;
  const item = (p) => Object.assign({}, p, { tier: 3, category: "similar", label: "Similar photos" });
  const guard = { g1: [a, b].map((p) => ({ id: p.id, name: p.name, size: p.size, realMtime: p.ref.realMtime, parent: p.ref.parent, file: null })) };
  const out = await removeItems([item(a), item(b)], guard, { keptNote: "Kept: one photo of each group always stays." });
  assert.equal(out.removed, 1);
  assert.equal(out.kept, 1);
  const kept = out.results.find((r) => r.kept);
  assert.equal(kept.id, a.id, "the first member, the best shot, is the one kept");
  assert.equal(kept.error, "Kept: one photo of each group always stays.");
  assert.deepEqual(dcim.at("Camera").removed, ["b.jpg"]);
});
