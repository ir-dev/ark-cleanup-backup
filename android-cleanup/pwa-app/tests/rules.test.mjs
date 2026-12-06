import test from "node:test";
import assert from "node:assert/strict";
import { DEFAULTS, PLAIN, TIER_CARDS, MORE_WAYS, LEAVE, MB, classifyDir, classifyFile, isProtected, ownerOf, keeperRank, mediaKind, extOf } from "../app/js/rules.js";

const file = (path, extra) => {
  const segs = path.split("/");
  const name = segs.pop();
  return Object.assign({ segs, name, size: 200 * 1024, ageDays: 0, siblings: new Set() }, extra || {});
};
const cat = (path, extra) => { const r = classifyFile(file(path, extra), DEFAULTS); return r === LEAVE ? "LEAVE" : r && r.category; };
const dir = (path) => { const segs = path.split("/"); const name = segs.pop(); const r = classifyDir(segs, name); return r && r.category; };

test("every category has a tier, a label and plain words", () => {
  for (const [id, p] of Object.entries(PLAIN)) {
    assert.ok([1, 2, 3].includes(p.tier), id);
    assert.ok(p.label && p.what && p.after, id);
  }
  assert.deepEqual(Object.keys(TIER_CARDS), ["1", "2", "3"]);
  assert.ok(MORE_WAYS.length >= 6);
});

test("scraps are tier 1", () => {
  assert.equal(cat("DCIM/Camera/.trashed-1767225600-IMG_1.jpg"), "bin-leftover");
  assert.equal(cat("Download/movie.mkv.crdownload", { ageDays: 3 }), "unfinished");
  assert.equal(cat("DCIM/Camera/.pending-1767225600-VID.mp4", { ageDays: 2 }), "unfinished");
  assert.equal(cat("Documents/.DS_Store"), "computer-junk");
  assert.equal(cat("Documents/Thumbs.db"), "computer-junk");
  assert.equal(cat("Documents/._report.pdf"), "computer-junk");
  assert.equal(cat("DCIM/.thumbdata3--1967290299"), "thumb-cache");
  assert.equal(cat("Documents/draft.tmp", { ageDays: 5 }), "temp-file");
  assert.equal(cat("Android/media/com.example.app/run.log"), "logs");
  for (const c of ["bin-leftover", "unfinished", "computer-junk", "thumb-cache", "temp-file", "logs"]) assert.equal(PLAIN[c].tier, 1);
});

test("a download that may still be running is left alone, whatever its size", () => {
  assert.equal(cat("Download/movie.mkv.crdownload", { ageDays: 0, size: 900 * MB }), "LEAVE");
  assert.equal(cat("DCIM/Camera/.pending-1-VID.mp4", { ageDays: 0 }), "LEAVE");
  assert.equal(cat("Documents/draft.tmp", { ageDays: 0 }), "LEAVE");
});

test("a .log file in the person's own folders is not touched", () => {
  assert.equal(cat("Documents/server.log", { ageDays: 400 }), null);
});

test("ambiguous half-download names only count inside Downloads", () => {
  assert.equal(cat("Download/video.mp4.part", { ageDays: 9 }), "unfinished");
  assert.equal(cat("Music/Scores/violin.part", { ageDays: 900 }), null, "a .part file elsewhere may be the person's own");
  assert.equal(cat("Documents/page.download", { ageDays: 900 }), null);
  assert.equal(cat("Documents/big.iso.crdownload", { ageDays: 9 }), "unfinished", "Chrome's own extension is unmistakable anywhere");
});

test("redundant things are tier 2", () => {
  assert.equal(cat("Download/game.apk"), "installer");
  assert.equal(cat("Download/bundle.xapk"), "installer");
  assert.equal(cat("WhatsApp/Databases/msgstore-2026-11-03.1.db.crypt14"), "old-backup");
  assert.equal(cat("Telegram/Telegram Images/1_5123.jpg"), "cloud-media");
  assert.equal(cat("Download/pack.zip", { ageDays: 45 }), "archive");
  assert.equal(cat("Download/pack.zip", { ageDays: 5 }), null);
  assert.equal(cat("Documents/pack.zip", { ageDays: 400 }), null, "archives outside Downloads are the person's own");
  for (const c of ["installer", "old-backup", "cloud-media", "archive", "duplicate"]) assert.equal(PLAIN[c].tier, 2);
});

test("pictures saved from Telegram on purpose are not treated as its cache", () => {
  assert.equal(cat("Pictures/Telegram/IMG_1.jpg", { ageDays: 500 }), null);
});

test("big and old things are tier 3", () => {
  assert.equal(cat("DCIM/Camera/VID_1.mp4", { size: 150 * MB }), "large-media");
  assert.equal(cat("Music/album.flac", { size: 150 * MB }), "large-media");
  assert.equal(cat("Documents/disk.iso", { size: 150 * MB }), "large-file");
  assert.equal(cat("WhatsApp/Media/WhatsApp Images/Sent/IMG-1.jpg"), "sent-copy");
  assert.equal(cat("DCIM/Screenshots/Screenshot_20250101-101010.png", { ageDays: 120 }), "screenshots");
  assert.equal(cat("DCIM/Screenshots/Screenshot_20261101-101010.png", { ageDays: 10 }), null);
  assert.equal(cat("Pictures/Screenshot_2025.png", { ageDays: 120 }), "screenshots", "recognised by name outside a Screenshots folder");
  assert.equal(cat("Movies/Screen recordings/rec.mp4", { ageDays: 120 }), "screenshots");
  assert.equal(cat("WhatsApp/Media/WhatsApp Images/IMG-1.jpg", { ageDays: 400 }), "old-chat-media");
  assert.equal(cat("WhatsApp/Media/WhatsApp Images/IMG-1.jpg", { ageDays: 40 }), null);
  assert.equal(cat("Download/statement.pdf", { ageDays: 200 }), "stale-download");
  assert.equal(cat("Bluetooth/song.mp3", { ageDays: 200 }), "stale-download");
  assert.equal(cat("DCIM/Camera/IMG_1_BURST002.jpg"), "burst");
  assert.equal(cat("DCIM/Camera/IMG_1_BURST001_COVER.jpg"), null, "the cover shot of a burst stays");
  for (const c of ["large-media", "large-file", "sent-copy", "screenshots", "old-chat-media", "stale-download", "burst", "raw-copy", "recovered"]) assert.equal(PLAIN[c].tier, 3);
});

test("a RAW file is offered only when the normal picture sits next to it", () => {
  assert.equal(cat("DCIM/Camera/IMG_7.dng", { siblings: new Set(["img_7.dng", "img_7.jpg"]) }), "raw-copy");
  assert.equal(cat("DCIM/Camera/IMG_7.dng", { siblings: new Set(["img_7.dng"]) }), null);
});

test("a large backup-looking file says so", () => {
  const r = classifyFile(file("Signal/signal-2026-01-01.backup", { size: 300 * MB }), DEFAULTS);
  assert.equal(r.category, "large-file");
  assert.match(r.reason, /backup/);
});

test("protected files are never suggested", () => {
  assert.ok(isProtected(["DCIM", "Private"], ".nomedia"));
  assert.ok(isProtected(["WhatsApp", "Databases"], "msgstore.db.crypt14"));
  assert.ok(isProtected(["Anywhere"], "msgstore.db.crypt15"));
  assert.ok(isProtected(["WhatsApp", "Backups"], "wa.db.crypt1"));
  assert.ok(isProtected(["WhatsApp", "Databases"], "wa.db"));
  assert.ok(!isProtected(["WhatsApp", "Databases"], "msgstore-2026-11-03.1.db.crypt14"));
  assert.ok(!isProtected(["DCIM", "Camera"], "IMG_1.jpg"));
  assert.equal(cat("WhatsApp/Databases/msgstore.db.crypt14", { size: 900 * MB }), "LEAVE", "not even as a big file");
});

test("folders that go as one item", () => {
  assert.equal(dir("DCIM/.thumbnails"), "thumb-cache");
  assert.equal(dir("Android/media/com.whatsapp/WhatsApp/.Thumbs"), "thumb-cache");
  assert.equal(dir("Android/media/com.whatsapp/WhatsApp/Media/.Statuses"), "status-cache");
  assert.equal(dir("WhatsApp/.Shared"), "app-cache");
  assert.equal(dir("Android/media/com.example.app/cache"), "app-cache");
  assert.equal(dir("Pictures/.gallery_cache"), "app-cache");
  assert.equal(dir("Android/media/com.example.app/logs"), "logs");
  assert.equal(dir("Storage/MiPushLog"), "logs");
  assert.equal(dir("Storage/.UTSystemConfig"), "sdk-junk");
  assert.equal(dir("SD card/LOST.DIR"), "recovered");
});

test("folders the person may have made themselves are walked, not taken whole", () => {
  assert.equal(dir("Documents/temp"), null);
  assert.equal(dir("Documents/logs"), null);
  assert.equal(dir("Download/tmp"), null);
  assert.equal(dir("DCIM/Camera"), null);
  assert.equal(dir("Pictures/.Statuses"), null, ".Statuses only means something inside WhatsApp");
  assert.equal(dir("Pictures/geo_cache"), null, "a visible folder named like a cache may be the person's own");
  assert.equal(dir("Documents/cache"), null);
  assert.equal(dir("Download/cache"), null);
  assert.equal(dir("Documents/.cache"), "app-cache", "a hidden cache folder is an app's doing wherever it sits");
  assert.equal(dir("Android/media/com.example.app/image_cache"), "app-cache");
  assert.equal(dir("WhatsApp/.Links"), null, "not known to be scrap, so it is walked like any folder");
  assert.equal(dir("Android/media/com.example.app/temp"), "app-cache", "inside an app's folder temp is the app's");
});

test("items are grouped under the name people know", () => {
  assert.equal(ownerOf(["Android", "media", "com.whatsapp", "WhatsApp", "Media", "WhatsApp Images"], "a.jpg", "old-chat-media"), "WhatsApp");
  assert.equal(ownerOf(["Android", "media", "com.whatsapp.w4b", "WhatsApp Business", "Media"], "a.jpg", "old-chat-media"), "WhatsApp Business");
  assert.equal(ownerOf(["WhatsApp Images"], "a.jpg", "old-chat-media"), "WhatsApp");
  assert.equal(ownerOf(["Telegram", "Telegram Video"], "a.mp4", "cloud-media"), "Telegram");
  assert.equal(ownerOf(["Android", "media", "com.instagram.android"], "a.jpg", "large-file"), "Instagram");
  assert.equal(ownerOf(["Android", "media", "com.acme.notes"], "a.bin", "large-file"), "Notes");
  assert.equal(ownerOf(["DCIM", "Camera"], "VID.mp4", "large-media"), "Camera");
  assert.equal(ownerOf(["DCIM"], ".thumbnails", "thumb-cache"), "Gallery previews");
  assert.equal(ownerOf(["DCIM", "Screenshots"], "Screenshot_1.png", "screenshots"), "Screenshots");
  assert.equal(ownerOf(["Movies", "Screen recordings"], "rec.mp4", "screenshots"), "Screen recordings");
  assert.equal(ownerOf(["Pictures", "Instagram"], "a.jpg", "duplicate"), "Instagram");
  assert.equal(ownerOf(["Pictures", "Holiday 2024"], "a.jpg", "duplicate"), "Pictures › Holiday 2024");
  assert.equal(ownerOf(["Download"], "x.apk", "installer"), "Downloads");
  assert.equal(ownerOf(["Download", "Bluetooth"], "x.mp3", "stale-download"), "Bluetooth transfers");
  assert.equal(ownerOf(["Documents"], "x.pdf", "large-file"), "Documents");
  assert.equal(ownerOf(["Stuff", "Old"], "x.bin", "large-file"), "Stuff › Old");
});

test("the copy that stays is the one in the person's own folders", () => {
  const order = [["DCIM", "Camera"], ["Pictures"], ["Documents"], ["Music"], ["Stuff"], ["DCIM", "Screenshots"], ["Download"],
    ["Android", "media", "com.whatsapp", "WhatsApp", "Media", "WhatsApp Images"], ["WhatsApp", "Media", "WhatsApp Images", "Sent"]];
  const ranks = order.map((segs) => keeperRank(segs, "a.jpg"));
  for (let i = 1; i < ranks.length; i++) assert.ok(ranks[i] > ranks[i - 1], order[i].join("/") + " should rank after " + order[i - 1].join("/"));
});

test("names and extensions", () => {
  assert.equal(extOf("a.tar.gz"), "gz");
  assert.equal(extOf(".nomedia"), "");
  assert.equal(extOf("msgstore-2026-11-03.1.db.crypt14"), "crypt14");
  assert.equal(mediaKind("a.JPG"), "image");
  assert.equal(mediaKind("a.mkv"), "video");
  assert.equal(mediaKind("a.opus"), "audio");
  assert.equal(mediaKind("a.pdf"), "");
});
