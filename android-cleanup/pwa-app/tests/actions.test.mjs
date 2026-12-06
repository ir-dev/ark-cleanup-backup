import test from "node:test";
import assert from "node:assert/strict";
import { scan } from "../app/js/scanner.js";
import { removeItems, toCsv, checklist, friendly } from "../app/js/actions.js";
import { human } from "../app/js/format.js";
import { tree, root, bytes, NOW, FakeFile } from "./fakefs.mjs";

const KB = 1024;
const OPTS = { now: NOW, largeBytes: 300 * KB, dupMinBytes: 8 * KB };

function phone() {
  const dcim = tree("DCIM", {
    "Camera/IMG_1.jpg": { kb: 180, age: 250, seed: 1 },
    "Camera/VID_1.mp4": { kb: 420, age: 480, seed: 3 },
    "Camera/.trashed-1-IMG_0.jpg": { kb: 150, age: 12, seed: 8 },
    ".thumbnails/a.jpg": { kb: 9, age: 300, seed: 10 },
    ".thumbnails/deep/b.jpg": { kb: 9, age: 2, seed: 11 },
  });
  const download = tree("Download", {
    "IMG_1 (1).jpg": { kb: 180, age: 100, seed: 1 },
    "IMG_1 (2).jpg": { kb: 180, age: 90, seed: 1 },
    "VID_1 copy.mp4": { kb: 420, age: 10, seed: 3 },
    "game.apk": { kb: 260, age: 40, seed: 20 },
  });
  return { dcim, download, roots: [root("r1", dcim), root("r2", download)] };
}
const pick = (res, ...paths) => paths.map((p) => { const it = res.items.find((x) => x.path === p); assert.ok(it, "expected an item for " + p); return it; });

test("tier 1 is removed: files singly, folders whole", async () => {
  const p = phone();
  const res = await scan(p.roots, OPTS);
  const tier1 = res.items.filter((it) => it.tier === 1);
  const out = await removeItems(tier1, res.groups);
  assert.equal(out.failed, 0);
  assert.equal(out.removed, 2);
  assert.equal(out.freed, (150 + 18) * KB);
  assert.ok(!p.dcim.has(".thumbnails"));
  assert.ok(!p.dcim.has("Camera/.trashed-1-IMG_0.jpg"));
  assert.ok(p.dcim.has("Camera/IMG_1.jpg"), "nothing else is touched");
  assert.ok(p.dcim.has("Camera/VID_1.mp4"));
});

test("duplicates go, the kept copy stays", async () => {
  const p = phone();
  const res = await scan(p.roots, OPTS);
  const dups = res.items.filter((it) => it.category === "duplicate");
  assert.equal(dups.length, 3);
  const out = await removeItems(dups, res.groups);
  assert.equal(out.removed, 3);
  assert.equal(out.kept, 0);
  assert.ok(p.dcim.has("Camera/IMG_1.jpg"));
  assert.ok(p.dcim.has("Camera/VID_1.mp4"));
  assert.ok(!p.download.has("IMG_1 (1).jpg"));
  assert.ok(!p.download.has("IMG_1 (2).jpg"));
  assert.ok(!p.download.has("VID_1 copy.mp4"));
});

test("selecting a duplicate together with the copy it relies on keeps one of them", async () => {
  const p = phone();
  const res = await scan(p.roots, OPTS);
  // VID_1.mp4 is offered as a big video (tier 3) and is also the copy that 'VID_1 copy.mp4' relies on.
  const batch = pick(res, "DCIM/Camera/VID_1.mp4", "Download/VID_1 copy.mp4");
  assert.equal(batch[0].category, "large-media");
  assert.equal(batch[0].copies, 1);
  assert.equal(batch[1].category, "duplicate");
  const out = await removeItems(batch, res.groups);
  assert.equal(out.removed, 1);
  assert.equal(out.kept, 1);
  assert.ok(p.dcim.has("Camera/VID_1.mp4"), "the best copy survives");
  assert.ok(!p.download.has("VID_1 copy.mp4"));
  const spared = out.results.find((r) => r.kept);
  assert.equal(spared.id, batch[0].id);
  assert.match(spared.error, /last copy/);
});

test("removing only the big original is allowed while a copy remains", async () => {
  const p = phone();
  const res = await scan(p.roots, OPTS);
  const out = await removeItems(pick(res, "DCIM/Camera/VID_1.mp4"), res.groups);
  assert.equal(out.removed, 1);
  assert.ok(!p.dcim.has("Camera/VID_1.mp4"));
  assert.ok(p.download.has("VID_1 copy.mp4"));
});

test("if the kept copy vanished after the check, the duplicate is not removed", async () => {
  const p = phone();
  const res = await scan(p.roots, OPTS);
  p.dcim.at("Camera").children.delete("VID_1.mp4");   // removed elsewhere, e.g. in the gallery
  const out = await removeItems(pick(res, "Download/VID_1 copy.mp4"), res.groups);
  assert.equal(out.removed, 0);
  assert.equal(out.kept, 1);
  assert.ok(p.download.has("VID_1 copy.mp4"));
});

test("if the kept copy changed after the check, it no longer counts as a copy", async () => {
  const p = phone();
  const res = await scan(p.roots, OPTS);
  p.dcim.at("Camera").children.set("IMG_1.jpg", new FakeFile("IMG_1.jpg", bytes(99, 180 * KB), NOW));   // edited in place
  const out = await removeItems(pick(res, "Download/IMG_1 (1).jpg", "Download/IMG_1 (2).jpg"), res.groups);
  assert.equal(out.removed, 1);
  assert.equal(out.kept, 1);
  assert.ok(p.download.has("IMG_1 (1).jpg"), "the better of the remaining copies stays");
  assert.ok(!p.download.has("IMG_1 (2).jpg"));
});

test("a file that changed since the check is left alone", async () => {
  const p = phone();
  const res = await scan(p.roots, OPTS);
  p.download.children.set("game.apk", new FakeFile("game.apk", bytes(5, 300 * KB), NOW));
  const out = await removeItems(pick(res, "Download/game.apk"), res.groups);
  assert.equal(out.removed, 0);
  assert.equal(out.failed, 1);
  assert.match(out.results[0].error, /changed since the check/);
  assert.ok(p.download.has("game.apk"));
});

test("something already gone counts as done, with nothing freed", async () => {
  const p = phone();
  const res = await scan(p.roots, OPTS);
  p.download.children.delete("game.apk");
  const out = await removeItems(pick(res, "Download/game.apk"), res.groups);
  assert.equal(out.removed, 1);
  assert.equal(out.freed, 0);
  assert.equal(out.results[0].note, "Already gone");
});

test("a refusal from Android is reported per item and the rest carries on", async () => {
  const p = phone();
  const res = await scan(p.roots, OPTS);
  p.download.failOn.set("game.apk", "NotAllowedError");
  const batch = pick(res, "Download/game.apk", "DCIM/Camera/.trashed-1-IMG_0.jpg");
  const out = await removeItems(batch, res.groups);
  assert.equal(out.removed, 1);
  assert.equal(out.failed, 1);
  assert.match(out.results.find((r) => !r.ok).error, /Reconnect the folder/);
  assert.ok(p.download.has("game.apk"));
});

test("read-only items are never removed", async () => {
  const picked = [new File([bytes(78, 50 * KB)], "setup.apk", { lastModified: NOW })];
  const res = await scan([{ id: "loose", name: "Picked files", files: picked, readonly: true }], OPTS);
  const out = await removeItems(res.items, res.groups);
  assert.equal(out.removed, 0);
  assert.match(out.results[0].error, /only look/);
});

test("progress is reported and removal can be stopped", async () => {
  const p = phone();
  const res = await scan(p.roots, OPTS);
  const signal = { aborted: false };
  const seen = [];
  const out = await removeItems(res.items, res.groups, { signal, onProgress: (done, total) => { seen.push([done, total]); if (done === 1) signal.aborted = true; } });
  assert.deepEqual(seen[0], [0, res.items.length]);
  assert.ok(out.results.length < res.items.length, "stopped part-way");
});

test("the exported list is valid CSV", async () => {
  const p = phone();
  const res = await scan(p.roots, OPTS);
  res.items[0].reason = 'has "quotes", and a comma';
  const csv = toCsv(res.items);
  const lines = csv.trim().split("\r\n");
  assert.equal(lines.length, res.items.length + 1);
  assert.equal(lines[0], "tier,belongs_to,kind,size_bytes,age_days,files,path,why,after_removing,hidden");
  assert.ok(lines[1].includes('"has ""quotes"", and a comma"'));
});

test("the checklist groups by folder and totals the size", async () => {
  const p = phone();
  const res = await scan(p.roots, OPTS);
  const text = checklist(res.items.filter((it) => it.rootId === "r2"), human);
  assert.match(text, /^ARK Cleanup checklist: 4 items, 1 MB/);
  assert.match(text, /\nDownload\n {2}\[ \] /);
  assert.match(text, /game\.apk {2}\(260 KB, used app installers\)/);
});

test("errors are put in plain words", () => {
  const e = (name) => Object.assign(new Error("raw"), { name });
  assert.match(friendly(e("NotAllowedError")), /Reconnect/);
  assert.match(friendly(e("NoModificationAllowedError")), /read-only or in use/);
  assert.equal(friendly(new Error("boom")), "boom");
});
