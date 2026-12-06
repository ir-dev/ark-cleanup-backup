import test from "node:test";
import assert from "node:assert/strict";
import { scan, totalsOf, ScanStopped } from "../app/js/scanner.js";
import { sampleKey, fullKey, SAMPLE, CHUNK } from "../app/js/hash.js";
import { tree, root, bytes, NOW, FakeDir } from "./fakefs.mjs";

const KB = 1024;
const OPTS = { now: NOW, largeBytes: 300 * KB, dupMinBytes: 8 * KB };

/** A small phone: camera, downloads, WhatsApp. */
function phone() {
  return {
    dcim: tree("DCIM", {
      "Camera/IMG_1.jpg": { kb: 180, age: 250, seed: 1 },
      "Camera/IMG_2.jpg": { kb: 175, age: 249, seed: 2 },
      "Camera/VID_1.mp4": { kb: 420, age: 480, seed: 3 },
      "Camera/IMG_9_BURST001_COVER.jpg": { kb: 60, age: 30, seed: 4 },
      "Camera/IMG_9_BURST002.jpg": { kb: 61, age: 30, seed: 5 },
      "Camera/IMG_7.dng": { kb: 250, age: 20, seed: 6 },
      "Camera/IMG_7.jpg": { kb: 70, age: 20, seed: 7 },
      "Camera/.trashed-1767225600-IMG_0.jpg": { kb: 150, age: 12, seed: 8 },
      "Camera/.nomedia": { bytes: 0 },
      ".thumbnails/.thumbdata3--1967290299": { kb: 220, age: 300, seed: 9 },
      ".thumbnails/17000001.jpg": { kb: 9, age: 300, seed: 10 },
      ".thumbnails/deep/17000002.jpg": { kb: 9, age: 2, seed: 11 },
      "Screenshots/Screenshot_20250301-101010.png": { kb: 60, age: 620, seed: 12 },
      "Screenshots/Screenshot_20261101-101010.png": { kb: 60, age: 10, seed: 13 },
    }),
    download: tree("Download", {
      "game.apk": { kb: 260, age: 40, seed: 20 },
      "pack.zip": { kb: 120, age: 200, seed: 21 },
      "statement.pdf": { kb: 40, age: 400, seed: 22 },
      "movie.mkv.crdownload": { kb: 200, age: 30, seed: 23 },
      "IMG_1 (1).jpg": { kb: 180, age: 100, seed: 1 },
    }),
    whatsapp: tree("WhatsApp", {
      "Media/.Statuses/a.jpg": { kb: 30, age: 0, seed: 30 },
      "Media/.Statuses/b.jpg": { kb: 31, age: 0, seed: 31 },
      "Media/WhatsApp Images/IMG-20240102-WA0001.jpg": { kb: 90, age: 600, seed: 32 },
      "Media/WhatsApp Images/IMG-20261001-WA0002.jpg": { kb: 91, age: 20, seed: 33 },
      "Media/WhatsApp Images/Sent/IMG-20250102-WA0007.jpg": { kb: 88, age: 300, seed: 34 },
      "Media/WhatsApp Documents/IMG_2.jpg": { kb: 175, age: 5, seed: 2 },
      "Databases/msgstore.db.crypt14": { kb: 400, age: 0, seed: 35 },
      "Databases/msgstore-2026-11-09.1.db.crypt14": { kb: 398, age: 2, seed: 36 },
      "Databases/msgstore-2026-11-08.1.db.crypt14": { kb: 397, age: 3, seed: 37 },
      ".Shared/tmp1": { kb: 12, age: 1, seed: 38 },
    }),
  };
}
const roots = (p) => [root("r1", p.dcim), root("r2", p.download), root("r3", p.whatsapp)];
const byPath = (res) => new Map(res.items.map((it) => [it.path, it]));

test("a phone is sorted into the three tiers", async () => {
  const res = await scan(roots(phone()), OPTS);
  const m = byPath(res);
  const is = (path, category) => assert.equal(m.get(path) && m.get(path).category, category, path);

  is("DCIM/.thumbnails", "thumb-cache");
  is("DCIM/Camera/.trashed-1767225600-IMG_0.jpg", "bin-leftover");
  is("Download/movie.mkv.crdownload", "unfinished");
  is("WhatsApp/Media/.Statuses", "status-cache");
  is("WhatsApp/.Shared", "app-cache");
  is("Download/game.apk", "installer");
  is("Download/pack.zip", "archive");
  is("WhatsApp/Databases/msgstore-2026-11-09.1.db.crypt14", "old-backup");
  is("WhatsApp/Databases/msgstore-2026-11-08.1.db.crypt14", "old-backup");
  is("DCIM/Camera/VID_1.mp4", "large-media");
  is("DCIM/Camera/IMG_9_BURST002.jpg", "burst");
  is("DCIM/Camera/IMG_7.dng", "raw-copy");
  is("DCIM/Screenshots/Screenshot_20250301-101010.png", "screenshots");
  is("WhatsApp/Media/WhatsApp Images/IMG-20240102-WA0001.jpg", "old-chat-media");
  is("WhatsApp/Media/WhatsApp Images/Sent/IMG-20250102-WA0007.jpg", "sent-copy");
  is("Download/statement.pdf", "stale-download");

  for (const untouched of ["DCIM/Camera/IMG_1.jpg", "DCIM/Camera/IMG_2.jpg", "DCIM/Camera/IMG_7.jpg", "DCIM/Camera/.nomedia",
    "DCIM/Camera/IMG_9_BURST001_COVER.jpg", "DCIM/Screenshots/Screenshot_20261101-101010.png",
    "WhatsApp/Databases/msgstore.db.crypt14", "WhatsApp/Media/WhatsApp Images/IMG-20261001-WA0002.jpg"]) {
    assert.ok(!m.has(untouched), untouched + " must not be suggested");
  }
  assert.ok(!res.items.some((it) => it.path.startsWith("DCIM/.thumbnails/")), "a folder item swallows what is inside it");
  assert.ok(!res.items.some((it) => it.path.startsWith("WhatsApp/Media/.Statuses/")));
});

test("a folder item is measured: size, file count, nested folders included", async () => {
  const res = await scan(roots(phone()), OPTS);
  const thumbs = byPath(res).get("DCIM/.thumbnails");
  assert.equal(thumbs.kind, "dir");
  assert.equal(thumbs.size, (220 + 9 + 9) * KB);
  assert.equal(thumbs.files, 3);
  assert.equal(thumbs.ageDays, 2, "age is that of the newest file inside");
});

test("duplicates: the copy in the person's own folder stays", async () => {
  const res = await scan(roots(phone()), OPTS);
  const m = byPath(res);
  const d1 = m.get("Download/IMG_1 (1).jpg");
  assert.equal(d1.category, "duplicate");
  assert.equal(d1.tier, 2);
  assert.match(d1.reason, /DCIM\/Camera\/IMG_1\.jpg, which stays/);
  const d2 = m.get("WhatsApp/Media/WhatsApp Documents/IMG_2.jpg");
  assert.equal(d2.category, "duplicate");
  assert.match(d2.reason, /DCIM\/Camera\/IMG_2\.jpg/);
  assert.ok(!m.has("DCIM/Camera/IMG_1.jpg"));
  const g = res.groups[d1.dup];
  assert.deepEqual(g.map((x) => x.path), ["DCIM/Camera/IMG_1.jpg", "Download/IMG_1 (1).jpg"], "group lists the kept copy first");
});

test("same size but different content is not a duplicate", async () => {
  const t = tree("Pictures", {
    "a.jpg": { kb: 300, seed: 1 }, "b.jpg": { kb: 300, seed: 2 },                   // differ from the first byte
    "c.bin": { bytes: 400 * KB, seed: 3 }, "d.bin": { bytes: 400 * KB, seed: 3 },   // identical
  });
  // e.bin shares head and tail with c.bin and differs only in the middle
  const e = bytes(3, 400 * KB);
  e[200 * KB] ^= 0xff;
  t.children.set("e.bin", new (t.children.get("c.bin").constructor)("e.bin", e, NOW));
  const res = await scan([root("r", t)], { now: NOW });
  const dups = res.items.filter((it) => it.category === "duplicate").map((it) => it.path);
  assert.deepEqual(dups, ["Pictures/d.bin"], "only the true copy; the middle-byte difference is caught by the full hash");
});

test("files under the duplicate size floor are not compared", async () => {
  const t = tree("Pictures", { "a.jpg": { kb: 4, seed: 1 }, "b.jpg": { kb: 4, seed: 1 } });
  const res = await scan([root("r", t)], { now: NOW });
  assert.equal(res.items.length, 0);
});

test("a scrap is never the copy that stays, and never hashed", async () => {
  const t = tree("DCIM", {
    "Camera/.trashed-1-IMG_1.jpg": { kb: 100, seed: 1, age: 5 },
    "Camera/IMG_1.jpg": { kb: 100, seed: 1, age: 5 },
  });
  const res = await scan([root("r", t)], { now: NOW });
  assert.deepEqual(res.items.map((it) => [it.path, it.category]), [["DCIM/Camera/.trashed-1-IMG_1.jpg", "bin-leftover"]]);
  assert.equal(Object.keys(res.groups).length, 0, "the real photo is not called a duplicate of something about to be removed");
});

test("the protected WhatsApp backup can be the kept copy but is never offered", async () => {
  const t = tree("WhatsApp", {
    "Databases/msgstore.db.crypt14": { kb: 100, seed: 5 },
    "copy of msgstore.bin": { kb: 100, seed: 5 },
  });
  const res = await scan([root("r", t)], { now: NOW });
  assert.deepEqual(res.items.map((it) => it.path), ["WhatsApp/copy of msgstore.bin"]);
  assert.match(res.items[0].reason, /msgstore\.db\.crypt14, which stays/);
});

test("deterministic: two runs give the same list in the same order", async () => {
  const a = await scan(roots(phone()), OPTS);
  const b = await scan(roots(phone()), Object.assign({ concurrency: 1 }, OPTS));
  const shape = (res) => res.items.map((it) => [it.id, it.tier, it.category, it.size, it.owner, it.reason]);
  assert.deepEqual(shape(a), shape(b));
  for (let i = 1; i < a.items.length; i++) {
    const p = a.items[i - 1], q = a.items[i];
    assert.ok(p.tier < q.tier || (p.tier === q.tier && (p.size > q.size || (p.size === q.size && p.path < q.path))), "ordered by tier, size, path");
  }
});

test("totals add up and leave hidden items out", async () => {
  const p = phone();
  const res = await scan(roots(p), OPTS);
  const sum = res.items.reduce((a, it) => a + it.size, 0);
  assert.equal(res.totals.all.size, sum);
  assert.equal(res.totals.byTier[1].size + res.totals.byTier[2].size + res.totals.byTier[3].size, sum);

  const hidden = await scan(roots(phone()), Object.assign({ keep: new Set(["Download/game.apk"]) }, OPTS));
  const apk = byPath(hidden).get("Download/game.apk");
  assert.equal(apk.keep, true);
  assert.equal(hidden.totals.all.size, sum - apk.size);
  assert.deepEqual(totalsOf(hidden.items), hidden.totals);
});

test("stats count every file, including those inside folder items", async () => {
  const p = phone();
  const res = await scan(roots(p), OPTS);
  assert.equal(res.stats.files, 14 + 5 + 10);
  assert.equal(res.stats.roots.length, 3);
  assert.equal(res.stats.roots[0].files, 14);
  assert.deepEqual(res.stats.errors, []);
});

test("the same folder granted twice is taken once", async () => {
  const p = phone();
  const res = await scan([root("r1", p.dcim), root("r2", p.dcim)], OPTS);
  assert.equal(res.items.filter((it) => it.category === "duplicate").length, 0);
  assert.match(res.stats.roots[1].skipped, /Same folder as “DCIM”/);
  assert.equal(res.stats.roots[1].files, 0);
});

test("a granted folder that sits inside another granted folder is not walked twice", async () => {
  const p = phone();
  const camera = p.dcim.children.get("Camera");
  const res = await scan([root("r1", p.dcim), root("r2", camera)], OPTS);
  assert.equal(res.stats.overlaps, 1);
  assert.equal(res.items.filter((it) => it.category === "duplicate").length, 0, "no file is its own duplicate");
  assert.equal(res.items.filter((it) => it.name === "VID_1.mp4").length, 1);
  assert.equal(res.items.find((it) => it.name === "VID_1.mp4").rootId, "r2");
});

test("one file reached through two differently-listed folders is still not its own duplicate", async () => {
  // Same file object under two roots whose listings differ, so the folder check cannot see the overlap.
  const a = tree("Pictures", { "holiday.jpg": { kb: 100, seed: 1, age: 3 }, "other.txt": { kb: 1 } });
  const b = new FakeDir("Pictures-again");
  b.children.set("holiday.jpg", a.children.get("holiday.jpg"));
  const res = await scan([root("r1", a), root("r2", b)], { now: NOW });
  assert.equal(res.items.length, 0);
  assert.equal(res.stats.aliases, 1);
});

test("loose files can be judged and compared, but are marked read-only", async () => {
  const p = phone();
  const picked = [
    new File([bytes(1, 180 * KB)], "IMG_1 copy.jpg", { lastModified: NOW - 86400000 }),
    new File([bytes(77, 400 * KB)], "holiday.mp4", { lastModified: NOW }),
    new File([bytes(78, 50 * KB)], "setup.apk", { lastModified: NOW }),
  ];
  const res = await scan([root("r1", p.dcim), { id: "loose", name: "Picked files", files: picked, readonly: true }], OPTS);
  const m = byPath(res);
  assert.equal(m.get("Picked files/IMG_1 copy.jpg").category, "duplicate");
  assert.equal(m.get("Picked files/IMG_1 copy.jpg").readonly, true);
  assert.equal(m.get("Picked files/holiday.mp4").category, "large-media");
  assert.equal(m.get("Picked files/setup.apk").category, "installer");
});

test("per-folder overrides: the sample uses its own thresholds and dates", async () => {
  const t = tree("Sample phone", { "DCIM/Screenshots/Screenshot_1.png": { kb: 20, age: 0 }, "Movies/clip.mp4": { kb: 50, age: 0 } });
  const mtimes = new Map([["DCIM/Screenshots/Screenshot_1.png", NOW - 200 * 86400000]]);
  const res = await scan([root("s", t, { mtimes, opts: { largeBytes: 40 * KB } })], { now: NOW });
  const m = byPath(res);
  assert.equal(m.get("Sample phone/DCIM/Screenshots/Screenshot_1.png").category, "screenshots");
  assert.equal(m.get("Sample phone/DCIM/Screenshots/Screenshot_1.png").ageDays, 200);
  assert.equal(m.get("Sample phone/Movies/clip.mp4").category, "large-media");
});

test("a folder that cannot be opened is reported, and the rest is still checked", async () => {
  const p = phone();
  const broken = { kind: "directory", name: "Broken", entries() { throw new Error("Android said no"); } };
  const res = await scan([root("r0", broken), root("r1", p.download)], OPTS);
  assert.match(res.stats.roots[0].error, /Android said no/);
  assert.ok(res.items.some((it) => it.path === "Download/game.apk"));
});

test("stopping a check throws ScanStopped", async () => {
  const signal = { aborted: false };
  const p = scan(roots(phone()), Object.assign({ signal, onProgress: () => { signal.aborted = true; } }, OPTS));
  await assert.rejects(p, ScanStopped);
});

test("progress reports phases and running counts", async () => {
  const seen = [];
  await scan(roots(phone()), Object.assign({ onProgress: (s) => seen.push(s) }, OPTS));
  assert.ok(seen.length > 5);
  assert.ok(seen.some((s) => s.phase === "Looking for duplicate copies"));
  assert.equal(seen[seen.length - 1].files, 29);
});

test("fingerprints: equal bytes agree, different bytes differ, large files are hashed in pieces", async () => {
  const small = new File([bytes(1, 10 * KB)], "a");
  assert.match(await sampleKey(small), /^w:[0-9a-f]{64}$/);
  const big1 = new File([bytes(2, 3 * SAMPLE)], "b");
  const big2 = new File([bytes(2, 3 * SAMPLE)], "c");
  assert.match(await sampleKey(big1), /^s:/);
  assert.equal(await sampleKey(big1), await sampleKey(big2));
  assert.equal(await fullKey(big1), await fullKey(big2));
  const multi = bytes(3, CHUNK + 5000);
  const other = multi.slice(); other[CHUNK + 10] ^= 1;
  let seenBytes = 0;
  const k1 = await fullKey(new File([multi], "m"), null, (n) => { seenBytes += n; });
  assert.equal(seenBytes, CHUNK + 5000);
  assert.notEqual(k1, await fullKey(new File([other], "o")));
  assert.equal(await sampleKey(new File([multi], "m")), await sampleKey(new File([other.slice().fill(0, CHUNK + 10, CHUNK + 11).map((v, i) => (i === CHUNK + 10 ? multi[i] : v))], "o2")));
});
