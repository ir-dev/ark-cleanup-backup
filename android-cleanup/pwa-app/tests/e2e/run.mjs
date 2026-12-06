#!/usr/bin/env node
/* End-to-end check of ARK Cleanup for Android in a real (headless) Chrome, sized like a phone.
 *
 *   node tests/e2e/run.mjs [--shots DIR] [--chrome PATH] [--keep]
 *
 * No dependencies: it serves app/ itself and talks to Chrome over the DevTools protocol.
 * It cannot open Android's own folder picker, so real folders are stood in for by folders in the
 * browser's private storage: the same handles, the same scanner, the same remover. What it proves:
 * the app loads and installs its service worker, finds what it should in the sample, removes for
 * real and never the protected files, keeps one copy of every duplicate, lets the person choose
 * which copy stays, groups look-alike photos at the variation they pick, remembers folders and
 * hidden items across a reload, works offline and in dark mode, and that the Care and Access
 * screens ask the browser the way they claim to.
 */
import assert from "node:assert/strict";
import { spawn } from "node:child_process";
import fs from "node:fs";
import http from "node:http";
import os from "node:os";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { VERSION } from "../../app/js/version.js";   // so a version bump needs no edit here

const HERE = path.dirname(fileURLToPath(import.meta.url));
const APP = path.resolve(HERE, "..", "..", "app");
const args = process.argv.slice(2);
const opt = (name, fallback) => { const i = args.indexOf(name); return i >= 0 ? args[i + 1] : fallback; };
const SHOTS = path.resolve(opt("--shots", path.join(os.tmpdir(), "ark-cleanup-e2e-shots")));
const CHROME = opt("--chrome", process.env.CHROME || "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome");
const KEEP = args.includes("--keep");

const TYPES = { ".html": "text/html; charset=utf-8", ".js": "text/javascript", ".css": "text/css", ".png": "image/png", ".svg": "image/svg+xml", ".webmanifest": "application/manifest+json" };

function serve() {
  const server = http.createServer((req, res) => {
    let p = decodeURIComponent(new URL(req.url, "http://x").pathname);
    if (p.endsWith("/")) p += "index.html";
    const file = path.join(APP, p);
    if (!file.startsWith(APP) || !fs.existsSync(file) || fs.statSync(file).isDirectory()) { res.writeHead(404); res.end("not found"); return; }
    res.writeHead(200, { "Content-Type": TYPES[path.extname(file)] || "application/octet-stream", "Cache-Control": "no-cache" });
    fs.createReadStream(file).pipe(res);
  });
  return new Promise((resolve) => server.listen(0, "127.0.0.1", () => resolve(server)));
}

class Cdp {
  constructor(ws) {
    this.ws = ws; this.id = 0; this.pending = new Map(); this.handlers = [];
    ws.addEventListener("message", (m) => {
      const msg = JSON.parse(m.data);
      if (msg.id && this.pending.has(msg.id)) {
        const { resolve, reject } = this.pending.get(msg.id);
        this.pending.delete(msg.id);
        if (msg.error) reject(new Error(msg.error.message)); else resolve(msg.result);
      } else if (msg.method) for (const h of this.handlers) h(msg);
    });
  }
  send(method, params, sessionId) {
    const id = ++this.id;
    return new Promise((resolve, reject) => {
      this.pending.set(id, { resolve, reject });
      this.ws.send(JSON.stringify({ id, method, params: params || {}, sessionId }));
    });
  }
}

const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

async function main() {
  fs.mkdirSync(SHOTS, { recursive: true });
  const profile = fs.mkdtempSync(path.join(os.tmpdir(), "ark-cleanup-e2e-profile-"));
  const scratch = fs.mkdtempSync(path.join(os.tmpdir(), "ark-cleanup-e2e-files-"));
  const server = await serve();
  const origin = "http://localhost:" + server.address().port;
  const chrome = spawn(CHROME, ["--headless=new", "--remote-debugging-port=0", "--user-data-dir=" + profile, "--no-first-run", "--no-default-browser-check",
    "--use-fake-device-for-media-stream", "--use-fake-ui-for-media-stream", "--autoplay-policy=no-user-gesture-required", "--mute-audio", "about:blank"], { stdio: "ignore" });
  const problems = [];
  let passed = 0;
  const ok = (name) => { passed++; console.log("  ok  " + name); };

  try {
    let portFile = path.join(profile, "DevToolsActivePort");
    for (let i = 0; i < 100 && !fs.existsSync(portFile); i++) await sleep(100);
    const [port, wsPath] = fs.readFileSync(portFile, "utf8").trim().split("\n");
    const ws = new WebSocket("ws://127.0.0.1:" + port + wsPath);
    await new Promise((resolve, reject) => { ws.addEventListener("open", resolve); ws.addEventListener("error", reject); });
    const cdp = new Cdp(ws);
    const { targetId } = await cdp.send("Target.createTarget", { url: "about:blank" });
    const { sessionId } = await cdp.send("Target.attachToTarget", { targetId, flatten: true });
    const S = (method, params) => cdp.send(method, params, sessionId);

    cdp.handlers.push((msg) => {
      if (msg.method === "Runtime.exceptionThrown") problems.push("exception: " + (msg.params.exceptionDetails.exception && msg.params.exceptionDetails.exception.description || msg.params.exceptionDetails.text));
      if (msg.method === "Log.entryAdded" && msg.params.entry.level === "error") problems.push("log: " + msg.params.entry.text + " " + (msg.params.entry.url || ""));
      if (msg.method === "Runtime.consoleAPICalled" && msg.params.type === "error") problems.push("console: " + msg.params.args.map((a) => a.value || a.description).join(" "));
    });
    await S("Page.enable"); await S("Runtime.enable"); await S("Log.enable"); await S("Network.enable"); await S("DOM.enable");
    await S("Emulation.setDeviceMetricsOverride", { width: 412, height: 915, deviceScaleFactor: 2.625, mobile: true });
    await S("Emulation.setTouchEmulationEnabled", { enabled: true, maxTouchPoints: 5 });
    const scheme = (value) => S("Emulation.setEmulatedMedia", { features: [{ name: "prefers-color-scheme", value }] });
    await scheme("light");   // the computer's own setting must not decide what the screenshots show
    await S("Emulation.setUserAgentOverride", {
      userAgent: "Mozilla/5.0 (Linux; Android 15; Pixel 8) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/140.0.0.0 Mobile Safari/537.36",
      userAgentMetadata: { platform: "Android", platformVersion: "15.0.0", architecture: "", model: "Pixel 8", mobile: true,
        brands: [{ brand: "Chromium", version: "140" }, { brand: "Google Chrome", version: "140" }] },
    });
    await cdp.send("Browser.grantPermissions", { origin, permissions: ["geolocation", "notifications", "audioCapture", "videoCapture", "clipboardReadWrite", "clipboardSanitizedWrite", "sensors"] });
    await S("Emulation.setGeolocationOverride", { latitude: 13.0827, longitude: 80.2707, accuracy: 12 });
    // Stand-in for Android's folder picker: hands back a folder from the browser's private storage.
    await S("Page.addScriptToEvaluateOnNewDocument", { source: `
      window.__pick = null;
      window.showDirectoryPicker = async () => {
        if (!window.__pick) { const e = new Error("cancelled"); e.name = "AbortError"; throw e; }
        let dir = await navigator.storage.getDirectory();
        for (const part of window.__pick.split("/")) dir = await dir.getDirectoryHandle(part);
        return dir;
      };` });

    const ev = async (expression, gesture) => {
      const r = await S("Runtime.evaluate", { expression, awaitPromise: true, returnByValue: true, userGesture: !!gesture });
      if (r.exceptionDetails) throw new Error("in page: " + (r.exceptionDetails.exception && r.exceptionDetails.exception.description || r.exceptionDetails.text) + "\n  " + expression.slice(0, 200));
      return r.result.value;
    };
    const waitFor = async (expression, what, ms) => {
      const until = Date.now() + (ms || 15000);
      while (Date.now() < until) { if (await ev(expression)) return; await sleep(100); }
      throw new Error("timed out waiting for " + (what || expression));
    };
    const tap = (selector) => ev(`(() => { const el = document.querySelector(${JSON.stringify(selector)}); if (!el) throw new Error("no element: ${selector.replace(/"/g, "'")}"); el.click(); return true; })()`, true);
    const text = (selector) => ev(`(document.querySelector(${JSON.stringify(selector)}) || {}).textContent || ""`);
    const visible = (selector) => ev(`(() => { const el = document.querySelector(${JSON.stringify(selector)}); return !!el && !el.hidden && el.getClientRects().length > 0; })()`);
    const shot = async (name, full) => {
      await sleep(350);
      let params = { format: "png" };
      if (full) {
        const m = await S("Page.getLayoutMetrics");
        params = { format: "png", captureBeyondViewport: true, clip: { x: 0, y: 0, width: 412, height: Math.min(6000, Math.ceil(m.cssContentSize.height)), scale: 1 } };
      }
      const { data } = await S("Page.captureScreenshot", params);
      fs.writeFileSync(path.join(SHOTS, name + ".png"), Buffer.from(data, "base64"));
    };
    const load = async (url) => { await S("Page.navigate", { url }); await waitFor("!!window.__arkCleanup", "the app to start"); };
    const scanDone = () => waitFor("window.__arkCleanup.state.scan.status === 'done'", "the check to finish", 30000);
    const items = () => ev("window.__arkCleanup.state.items.map((it) => ({ path: it.path, category: it.category, tier: it.tier, size: it.size, status: it.status, keep: it.keep, readonly: it.readonly, owner: it.owner }))");
    const exists = (p) => ev(`(async () => { try { let d = await navigator.storage.getDirectory(); const parts = ${JSON.stringify(p)}.split("/"); for (const part of parts.slice(0, -1)) d = await d.getDirectoryHandle(part); const last = parts[parts.length - 1]; try { await d.getFileHandle(last); return true; } catch (e) { await d.getDirectoryHandle(last); return true; } } catch (e) { return false; } })()`);
    const SAMPLE = "ark-cleanup-sample/";

    // ---------------------------------------------------------------- first visit
    console.log("first visit");
    // An install from before the rename (Reclaim, up to 1.1.0) left its database and offline copy under the old names.
    await S("Page.navigate", { url: origin + "/privacy.html" });
    await waitFor("document.readyState === 'complete'", "the privacy page");
    await ev(`new Promise((res, rej) => { const r = indexedDB.open("reclaim-android", 1);
      r.onupgradeneeded = () => { r.result.createObjectStore("kv"); r.result.createObjectStore("roots", { keyPath: "id" }); };
      r.onsuccess = () => { const tx = r.result.transaction("kv", "readwrite"); tx.objectStore("kv").put("kept", "e2e-before-rename");
        tx.oncomplete = () => { r.result.close(); res(true); }; };
      r.onerror = () => rej(r.error); })`);
    await ev("caches.open('reclaim-android-1.1.0').then((c) => c.put('/old', new Response('old'))).then(() => true)");
    await load(origin + "/");
    assert.equal(await text("#heroTitle"), "Let's find space on Pixel 8");
    assert.ok(await visible('#heroActions [data-act="pick"]'));
    assert.ok(await visible('#heroActions [data-act="sample"]'));
    assert.equal(await text("#tierTitle1"), "Safe to clean");
    assert.equal(await ev("document.querySelectorAll('#hintGrid .hintCard').length"), 8);
    assert.equal(await text("#footVersion"), "ARK Cleanup v" + VERSION);
    ok("welcome screen names the phone and offers a folder or the sample");
    await shot("01-welcome");

    const swScope = await ev("navigator.serviceWorker.ready.then((r) => r.scope)");
    assert.equal(swScope, origin + "/");
    await waitFor("caches.keys().then((k) => k.includes('ark-cleanup-android-" + VERSION + "'))", "the offline copy");
    const cached = await ev("caches.open('ark-cleanup-android-" + VERSION + "').then((c) => c.keys()).then((k) => k.length)");
    assert.ok(cached >= 24, "offline copy holds the whole app, got " + cached);
    ok("service worker installed and saved " + cached + " files for offline use");
    await waitFor(`new Promise((res) => { const r = indexedDB.open("ark-cleanup-android"); r.onerror = () => res(false);
      r.onsuccess = () => { try { const g = r.result.transaction("kv").objectStore("kv").get("e2e-before-rename");
        g.onsuccess = () => { r.result.close(); res(g.result === "kept"); }; } catch (e) { r.result.close(); res(false); } }; })`, "the old database to be copied");
    await waitFor("indexedDB.databases().then((d) => !d.some((x) => x.name === 'reclaim-android'))", "the old database to be deleted");
    await waitFor("caches.keys().then((k) => !k.includes('reclaim-android-1.1.0'))", "the old offline copy to be dropped");
    ok("an install from before the rename keeps what it remembered, and its old database and offline copy are gone");

    const manifest = await ev("fetch('manifest.webmanifest').then((r) => r.json())");
    assert.equal(manifest.display, "standalone");
    for (const icon of manifest.icons) assert.equal(await ev(`fetch(${JSON.stringify(icon.src)}).then((r) => r.status)`), 200, icon.src);
    ok("manifest is valid and its icons load");

    // ---------------------------------------------------------------- the sample: find
    console.log("sample files");
    await tap('#heroActions [data-act="sample"]');
    await scanDone();
    let list = await items();
    const cats = new Set(list.map((it) => it.category));
    for (const c of ["thumb-cache", "bin-leftover", "unfinished", "status-cache", "app-cache", "computer-junk", "installer", "duplicate", "cloud-media", "old-backup",
      "archive", "large-media", "sent-copy", "screenshots", "raw-copy", "burst", "old-chat-media", "stale-download"]) assert.ok(cats.has(c), "the sample should produce " + c);
    assert.ok(!list.some((it) => /msgstore\.db\.crypt14$|\.nomedia$/.test(it.path)), "protected files are never listed");
    assert.ok(!list.some((it) => /IMG_20260301_101500\.jpg$/.test(it.path) && it.path.includes("DCIM/Camera")), "the original photo is not offered");
    assert.equal(list.filter((it) => it.category === "duplicate").length, 3);
    assert.match(await text("#heroTitle"), /^You could free up to [\d.]+ (KB|MB)$/);
    assert.match(await text("#ringPct"), /^\d+%$/);
    assert.match(await text("#heroSub"), /^Checked [\d.]+ MB in 49 files, in \d+ seconds?\.$/);
    ok("found " + list.length + " items across " + cats.size + " kinds; protected files and originals left out");
    await shot("02-result");
    await shot("02-result-full", true);

    // ---------------------------------------------------------------- copies and look-alikes
    console.log("duplicate files and similar photos");
    assert.equal(await text("#dupMeta"), "2 files saved more than once · 3 extra copies");
    assert.equal(await text("#simSize"), "17 photos");
    assert.equal(await text("#simMeta"), "not compared yet");
    await tap('#extraCards [data-act="duplicates"]');
    assert.equal(await ev("location.hash"), "#duplicates");
    await waitFor("document.querySelectorAll('#dupGroups .dupSet').length === 2", "two duplicate groups");
    const dupRows = (n) => ev(`Array.from(document.querySelectorAll('#dupGroups .dupSet')[${n}].querySelectorAll('.dupRow')).map((r) => r.querySelector('.dupWhere b').textContent + ' ' + r.querySelector('.pill').textContent)`);
    assert.deepEqual(await dupRows(0), ["Sample phone/DCIM/Camera stays", "Sample phone/Pictures/Instagram goes", "Sample phone/Download goes"], "the camera copy is suggested to stay");
    assert.ok(await visible("#bar"));
    assert.equal(await text("#barGo"), "Remove all extras");
    await shot("03a-duplicates");
    await ev("(() => { const r = document.querySelectorAll('#dupGroups .dupSet')[0].querySelectorAll('.dupRow input')[1]; r.click(); return true; })()", true);
    assert.deepEqual(await dupRows(0), ["Sample phone/DCIM/Camera goes", "Sample phone/Pictures/Instagram stays", "Sample phone/Download goes"], "another copy can be chosen to stay");
    await ev("(() => { document.querySelectorAll('#dupGroups .dupSet')[0].querySelectorAll('.dupRow input')[0].click(); return true; })()", true);
    await tap('#dupKinds [data-kind="video"]');
    assert.match(await text("#dupGroups"), /Nothing matches/);
    await tap('#dupKinds [data-kind="image"]');
    assert.equal(await ev("document.querySelectorAll('#dupGroups .dupSet').length"), 2, "both duplicates are pictures");
    await ev("(() => { const el = document.getElementById('dupSearch'); el.value = 'WhatsApp'; el.dispatchEvent(new Event('input')); return true; })()");
    assert.equal(await ev("document.querySelectorAll('#dupGroups .dupSet').length"), 1, "search narrows to the group with a WhatsApp copy");
    await tap('#dupGroups .dupSet [data-act="dupGo"]');
    assert.match(await text("#sheetCard h2"), /^Free up 175 KB\?$/);
    assert.equal(await ev("!!document.getElementById('ack')"), false, "an exact copy needs no acknowledgement");
    await tap('#sheetCard [data-act="go"]');
    await waitFor("/ freed$/.test((document.querySelector('#sheetCard h2') || {}).textContent || '')", "the copy to be removed");
    await tap('#sheetCard [data-act="close"]');
    await waitFor("document.getElementById('sheet').hidden", "the sheet to close");
    assert.equal(await exists(SAMPLE + "Android/media/com.whatsapp/WhatsApp/Media/WhatsApp Documents/IMG_20260301_101622.jpg"), false, "the extra copy is gone");
    assert.equal(await exists(SAMPLE + "DCIM/Camera/IMG_20260301_101622.jpg"), true, "the copy that stays is still there");
    await ev("(() => { const el = document.getElementById('dupSearch'); el.value = ''; el.dispatchEvent(new Event('input')); return true; })()");
    assert.equal(await ev("document.querySelectorAll('#dupGroups .dupSet').length"), 1, "a group with one copy left is no longer a duplicate");
    assert.equal((await items()).find((it) => it.path.endsWith("WhatsApp Documents/IMG_20260301_101622.jpg")).status, "removed", "the same file's suggestion in its card is marked removed too");
    ok("duplicates are listed group by group; the copy that stays can be chosen; removing an extra copy keeps the other");

    await tap("#viewDups .back");
    assert.equal(await text("#dupMeta"), "1 file saved more than once · 2 extra copies");
    await tap('#extraCards [data-act="similar"]');
    assert.equal(await ev("location.hash"), "#similar");
    await waitFor("window.__arkCleanup.state.sim.status === 'done'", "the photos to be compared", 30000);
    const simGroups = () => ev("window.__arkCleanup.state.sim.groups.map((g) => g.members.map((m) => m.photo.name + ' ' + m.pct))");
    const found = await simGroups();
    const names = found.map((g) => g.map((m) => m.split(" ")[0]));
    console.log("      groups at 10%: " + JSON.stringify(found));
    assert.deepEqual(names.map((g) => g.slice().sort()).sort(), [
      ["IMG_20250101_120000_BURST001_COVER.jpg", "IMG_20250101_120000_BURST002.jpg", "IMG_20250101_120000_BURST003.jpg"],
      ["IMG_20260301_101500.jpg", "IMG_20260301_101622.jpg"]], "the burst and the two shots of 1 March");
    const burst = names.find((g) => g.length === 3);
    assert.equal(burst[0], "IMG_20250101_120000_BURST001_COVER.jpg", "the burst's cover is its best shot");
    assert.equal(names.find((g) => g.length === 2)[0], "IMG_20260301_101500.jpg", "the bigger shot is the best one");
    assert.equal(await ev("document.querySelectorAll('#simGroups .simSet').length"), 2);
    await waitFor("document.querySelectorAll('#simGroups .simTile .thumb img').length >= 5", "previews of the photos", 8000);
    assert.match(await text("#simStatus"), /^17 photos compared/);
    await shot("03b-similar");

    await ev("(() => { const r = document.getElementById('simPct'); r.value = '1'; r.dispatchEvent(new Event('input', { bubbles: true })); return true; })()");
    await waitFor("window.__arkCleanup.state.sim.pct === 1 && document.getElementById('simPctText').textContent === 'Up to 1% different'", "the slider to move");
    await sleep(300);
    const strict = await simGroups();
    assert.ok(strict.every((g) => g.every((m) => Number(m.split(" ")[1]) <= 1)), "at 1% only near-identical photos stay together: " + JSON.stringify(strict));
    await ev("(() => { const r = document.getElementById('simPct'); r.value = '30'; r.dispatchEvent(new Event('input', { bubbles: true })); return true; })()");
    await waitFor("window.__arkCleanup.state.sim.pct === 30", "the slider to move");
    await sleep(300);
    const wide = await simGroups();
    assert.ok(wide.flat().length >= found.flat().length, "a looser limit never finds fewer look-alikes");
    assert.ok(wide.every((g) => g.every((m) => Number(m.split(" ")[1]) <= 30)));
    ok("the variation slider regroups at once without drawing again: 1% → " + strict.length + " groups, 10% → 2, 30% → " + wide.length);
    await ev("(() => { const r = document.getElementById('simPct'); r.value = '10'; r.dispatchEvent(new Event('input', { bubbles: true })); return true; })()");
    await waitFor("window.__arkCleanup.state.sim.pct === 10", "the slider to move back");
    await sleep(300);
    assert.deepEqual(await simGroups(), found);

    await ev("(() => { const s = document.getElementById('simWindow'); s.value = '60000'; s.dispatchEvent(new Event('change')); return true; })()");
    assert.equal(await ev("window.__arkCleanup.state.sim.groups.length"), 2, "each group was taken within a minute");
    await ev("(() => { const s = document.getElementById('simWindow'); s.value = '0'; s.dispatchEvent(new Event('change')); return true; })()");
    await ev("(() => { const el = document.getElementById('simSearch'); el.value = 'burst'; el.dispatchEvent(new Event('input')); return true; })()");
    assert.equal(await ev("document.querySelectorAll('#simGroups .simSet').length"), 1, "search narrows the groups");
    ok("a time window and a search narrow the groups");

    await tap('#simGroups .simSet [data-act="simOthers"]');
    assert.equal(await ev("window.__arkCleanup.state.sim.picked.size"), 2);
    assert.ok(await visible("#bar"));
    assert.match(await text("#barCount"), /^2 photos · best shots stay$/);
    await ev("(() => { const i = document.querySelector('#simGroups .simTile.best input'); i.click(); return true; })()", true);
    await waitFor("/One photo of each group always stays/.test(document.getElementById('toast').textContent)", "the last photo of a group to be refused");
    assert.equal(await ev("window.__arkCleanup.state.sim.picked.size"), 2);
    await tap('#simGroups .simTile [data-act="simShow"]');
    assert.ok(await ev("!!document.querySelector('#sheetCard .pvMedia')"), "a photo opens big");
    await tap('#sheetCard [data-act="close"]');
    await waitFor("document.getElementById('sheet').hidden", "the preview to close");
    await shot("03c-similar-picked");
    await tap("#barGo");
    assert.match(await text("#ackBox"), /2 photos are look-alikes of a photo that stays/);
    assert.equal(await ev("document.getElementById('shGo').disabled"), true, "look-alikes need an acknowledgement");
    await tap("#ack");
    await tap("#shGo");
    await waitFor("/ freed$/.test((document.querySelector('#sheetCard h2') || {}).textContent || '')", "the photos to be removed");
    await tap('#sheetCard [data-act="close"]');
    await waitFor("document.getElementById('sheet').hidden", "the sheet to close");
    assert.equal(await exists(SAMPLE + "DCIM/Camera/IMG_20250101_120000_BURST002.jpg"), false);
    assert.equal(await exists(SAMPLE + "DCIM/Camera/IMG_20250101_120000_BURST003.jpg"), false);
    assert.equal(await exists(SAMPLE + "DCIM/Camera/IMG_20250101_120000_BURST001_COVER.jpg"), true, "the best shot stays");
    await ev("(() => { const el = document.getElementById('simSearch'); el.value = ''; el.dispatchEvent(new Event('input')); return true; })()");
    assert.deepEqual((await simGroups()).map((g) => g.map((m) => m.split(" ")[0])), [["IMG_20260301_101500.jpg", "IMG_20260301_101622.jpg"]], "the burst is no longer a group");
    ok("look-alikes are picked group by group, one photo of each always stays, and removing them needs a tick");
    await tap("#viewSimilar .back");
    assert.equal(await ev("location.hash"), "");

    // ---------------------------------------------------------------- tier 1: clean all
    console.log("safe to clean");
    const t1 = list.filter((it) => it.tier === 1);
    await tap("#tierCta1");
    assert.ok(await visible("#sheet"));
    assert.match(await text("#sheetCard h2"), /^Free up /);
    assert.equal(await ev("document.querySelector('input[name=mode]:checked').value"), "remove");
    assert.equal(await ev("!!document.getElementById('ack')"), false, "no acknowledgement needed for scraps");
    await shot("03-confirm");
    await tap('#sheetCard [data-act="go"]');
    await waitFor("/ freed$/.test((document.querySelector('#sheetCard h2') || {}).textContent || '')", "the removal to finish");
    await shot("04-done");
    for (const gone of ["DCIM/.thumbnails", "Pictures/.thumbnails", "DCIM/Camera/.trashed-1767225600-IMG_20251201_083000.jpg", "DCIM/Camera/.pending-1767225600-VID_20251130.mp4",
      "Download/movie.mkv.crdownload", "Documents/.DS_Store", "Documents/Thumbs.db", "Android/media/com.whatsapp/WhatsApp/Media/.Statuses", "Android/media/com.whatsapp/WhatsApp/.Shared"]) {
      assert.equal(await exists(SAMPLE + gone), false, gone + " should be gone");
    }
    for (const kept of ["DCIM/Camera/IMG_20260301_101500.jpg", "Documents/notes.txt", "Android/media/com.whatsapp/WhatsApp/Databases/msgstore.db.crypt14", "Download/setup-game-v2.apk"]) {
      assert.equal(await exists(SAMPLE + kept), true, kept + " must still be there");
    }
    list = await items();
    assert.equal(list.filter((it) => it.tier === 1 && it.status !== "removed").length, 0);
    ok("removed all " + t1.length + " tier-1 items from storage and nothing else");
    await tap('#sheetCard [data-act="close"]');
    await waitFor("document.getElementById('sheet').hidden", "the sheet to close");
    assert.equal(await text("#tierSize1"), "0 B");

    // ---------------------------------------------------------------- tier 2: grouped list, previews, duplicates
    console.log("easy to get back");
    await tap('#tierCards [data-tier="2"][data-act="cta"]');
    assert.ok(await visible("#viewTier"));
    assert.equal(await ev("location.hash"), "#tier-2");
    const owners = await ev("Array.from(document.querySelectorAll('#groups .group')).map((g) => g.dataset.owner)");
    assert.ok(owners.includes("WhatsApp") && owners.includes("Telegram") && owners.includes("Downloads"), "grouped by app: " + owners.join(", "));
    await shot("05-tier2");
    await tap('#groups .group[data-owner="Downloads"] .groupHead');
    await waitFor("document.querySelectorAll('#groups .group.open .item').length > 0", "the group to open");
    await waitFor("document.querySelectorAll('#groups .thumb img').length > 0", "a picture preview to be drawn", 8000);
    ok("items are grouped by app (" + owners.join(", ") + ") and pictures get previews");
    await shot("06-tier2-open");

    await tap('#groups .group.open .item [data-act="show"]');
    assert.ok(await visible("#sheet"));
    assert.ok(await ev("!!document.querySelector('#sheetCard .facts')"));
    await shot("07-show-me");
    await tap('#sheetCard [data-act="close"]');
    await waitFor("document.getElementById('sheet').hidden", "the preview to close");
    ok("“Show me” opens a preview with where, why and what happens");

    await tap("#selAll");
    assert.ok(await visible("#bar"));
    assert.match(await text("#barSize"), /selected$/);
    await shot("08-selected");
    await tap("#barGo");
    await tap('#sheetCard [data-act="go"]');
    await waitFor("/ freed$/.test((document.querySelector('#sheetCard h2') || {}).textContent || '')", "the removal to finish");
    for (const gone of ["Pictures/Instagram/IMG_20260301_101500.jpg", "Download/IMG_20260301_101500 (1).jpg", "Android/media/com.whatsapp/WhatsApp/Media/WhatsApp Documents/IMG_20260301_101622.jpg",
      "Download/setup-game-v2.apk", "Download/holiday-pack.zip", "Android/media/com.whatsapp/WhatsApp/Databases/msgstore-2026-11-10.1.db.crypt14",
      "Android/media/org.telegram.messenger/Telegram/Telegram Images/1_5123456789.jpg"]) assert.equal(await exists(SAMPLE + gone), false, gone + " should be gone");
    for (const kept of ["DCIM/Camera/IMG_20260301_101500.jpg", "DCIM/Camera/IMG_20260301_101622.jpg", "Android/media/com.whatsapp/WhatsApp/Databases/msgstore.db.crypt14"]) {
      assert.equal(await exists(SAMPLE + kept), true, kept + " must still be there");
    }
    ok("duplicates, installers, old backups and chat downloads removed; one copy of each photo and the live backup remain");
    await tap('#sheetCard [data-act="close"]');
    await waitFor("document.getElementById('sheet').hidden", "the sheet to close");

    // ---------------------------------------------------------------- tier 3: hide, acknowledge, checklist
    console.log("worth a look");
    await tap("#back");
    await tap('#tierCards [data-tier="3"][data-act="cta"]');
    await tap("#groups .group .groupHead");
    await waitFor("document.querySelectorAll('#groups .group.open .item').length > 0", "the group to open");
    const before = (await items()).filter((it) => it.tier === 3 && !it.keep && it.status !== "removed").length;
    const hiddenPath = await ev("window.__arkCleanup.state.items.find((it) => it.id === document.querySelector('#groups .group.open .item').dataset.id).path");
    await tap('#groups .group.open .item [data-act="keep"]');
    await waitFor(`window.__arkCleanup.state.items.find((it) => it.path === ${JSON.stringify(hiddenPath)}).keep === true`, "the item to be hidden");
    assert.equal((await items()).filter((it) => it.tier === 3 && !it.keep && it.status !== "removed").length, before - 1);
    ok("“Hide this” takes an item out of the suggestions (" + hiddenPath.split("/").pop() + ")");

    await tap("#selAll");
    await tap("#barGo");
    assert.equal(await ev("document.getElementById('shGo').disabled"), true, "must acknowledge before removing things only the owner can judge");
    await shot("09-confirm-judged");
    await tap('#sheetCard input[value="list"]');
    assert.equal(await ev("document.getElementById('shGo').disabled"), false);
    assert.equal(await text("#shGo"), "Make the checklist");
    await tap("#shGo");
    assert.match(await text("#sheetCard .pre"), /ARK Cleanup checklist: \d+ items/);
    assert.match(await text("#sheetCard .pre"), /\[ \] VID-20240505-WA0003\.mp4/);
    await shot("10-checklist");
    assert.equal(await exists(SAMPLE + "Android/media/com.whatsapp/WhatsApp/Media/WhatsApp Video/VID-20240505-WA0003.mp4"), true, "a checklist removes nothing");
    ok("tier 3 needs an acknowledgement; the checklist lists everything and removes nothing");
    await tap('#sheetCard [data-act="close"]');
    await waitFor("document.getElementById('sheet').hidden", "the sheet to close");

    await tap("#barGo");
    await tap("#ack");
    assert.equal(await ev("document.getElementById('shGo').disabled"), false);
    await tap("#shGo");
    await waitFor("/ freed$/.test((document.querySelector('#sheetCard h2') || {}).textContent || '')", "the removal to finish");
    assert.equal(await exists(SAMPLE + "Android/media/com.whatsapp/WhatsApp/Media/WhatsApp Video/VID-20240505-WA0003.mp4"), false);
    assert.equal(await exists(SAMPLE + hiddenPath.replace(/^Sample phone\//, "")), true, "the hidden item was not removed");
    ok("after acknowledging, tier 3 items are removed; the hidden one stays");
    await tap('#sheetCard [data-act="close"]');
    await waitFor("document.getElementById('sheet').hidden", "the sheet to close");

    // ---------------------------------------------------------------- back gesture
    await ev("history.back()");
    await waitFor("!document.getElementById('viewHome').hidden", "Back to return to the overview");
    ok("Back returns from a tier to the overview");
    await shot("11-after-cleaning");

    // ---------------------------------------------------------------- real folders (stand-in picker), reload, reconnect
    console.log("granted folders");
    await ev(`(async () => {
      const top = await navigator.storage.getDirectory();
      const put = async (p, bytes, fill) => { const parts = p.split("/"); let d = top; for (const part of parts.slice(0, -1)) d = await d.getDirectoryHandle(part, { create: true });
        const fh = await d.getFileHandle(parts[parts.length - 1], { create: true }); const w = await fh.createWritable(); await w.write(new Uint8Array(bytes).fill(fill)); await w.close(); };
      await put("DCIM/Camera/IMG_1.jpg", 90000, 7);
      await put("DCIM/Camera/IMG_2.jpg", 80000, 8);
      await put("DCIM/.thumbnails/1.jpg", 9000, 1);
      await put("Movies/copy of IMG_1.jpg", 90000, 7);
      await put("Movies/setup.apk", 50000, 3);
      return true; })()`);
    await ev("window.__pick = 'DCIM'");
    await tap("#addFolder");
    await waitFor("/^Added “DCIM”/.test(document.getElementById('toast').textContent)", "DCIM to be added");
    await tap("#addFolder");
    await waitFor("/already on the list/.test(document.getElementById('toast').textContent)", "the same folder to be refused");
    await ev("window.__pick = 'DCIM/Camera'");
    await tap("#addFolder");
    await waitFor("/is inside “DCIM”/.test(document.getElementById('toast').textContent)", "a folder inside a granted folder to be refused");
    await ev("window.__pick = 'Movies'");
    await tap("#addFolder");
    await waitFor("/^Added “Movies”/.test(document.getElementById('toast').textContent)", "Movies to be added");
    assert.equal(await ev("window.__arkCleanup.state.roots.filter((r) => r.kind === 'folder').length"), 2);
    ok("folders are added once; the same folder and a folder inside one are refused");

    await tap('#placeList .place[data-root="sample"] [data-act="remove"]');
    await waitFor("!window.__arkCleanup.state.roots.some((r) => r.kind === 'sample')", "the sample to be removed");
    {
      const until = Date.now() + 5000;   // the files go a moment after the row does
      while (Date.now() < until && await exists("ark-cleanup-sample")) await sleep(100);
      assert.equal(await exists("ark-cleanup-sample"), false, "removing the sample deletes its files");
    }
    await tap('#heroActions [data-act="scan"]');
    await scanDone();
    list = await items();
    const dup = list.find((it) => it.category === "duplicate");
    assert.equal(dup.path, "Movies/copy of IMG_1.jpg", "the copy outside the camera folder is the one offered");
    assert.ok(list.some((it) => it.path === "DCIM/.thumbnails"));
    assert.ok(list.some((it) => it.path === "Movies/setup.apk"));
    ok("two granted folders are checked together; duplicates are found across them");
    await shot("12-two-folders");

    await tap('#extraCards [data-act="duplicates"]');
    await waitFor("document.querySelectorAll('#dupGroups .dupSet').length === 1", "the duplicate group");
    await ev("(() => { document.querySelectorAll('#dupGroups .dupRow input')[1].click(); return true; })()", true);
    assert.match(await text("#dupGroups .dupRow.stays .dupWhere b"), /^Movies$/, "the copy in Movies is chosen to stay");
    await tap('#dupGroups [data-act="dupGo"]');
    await tap('#sheetCard [data-act="go"]');
    await waitFor("/ freed$/.test((document.querySelector('#sheetCard h2') || {}).textContent || '')", "the other copy to be removed");
    await tap('#sheetCard [data-act="close"]');
    await waitFor("document.getElementById('sheet').hidden", "the sheet to close");
    assert.equal(await exists("DCIM/Camera/IMG_1.jpg"), false, "the copy that was not chosen is gone");
    assert.equal(await exists("Movies/copy of IMG_1.jpg"), true, "the chosen copy stays");
    await tap("#viewDups .back");
    await tap('#tierCards [data-tier="2"][data-act="cta"]');
    await ev("(() => { document.querySelectorAll('#groups .group:not(.open) .groupHead').forEach((h) => h.click()); return true; })()", true);
    await waitFor("document.querySelectorAll('#groups .group.open').length === document.querySelectorAll('#groups .group').length", "every group to open");
    assert.ok(await ev("document.querySelectorAll('#groups .item').length > 0"), "tier 2 still lists the installer");
    assert.equal(await ev("Array.from(document.querySelectorAll('#groups .item')).some((el) => el.dataset.id.endsWith('Movies/copy of IMG_1.jpg'))"), false,
      "the copy that now stands alone is no longer offered as a duplicate");
    await tap("#back");
    ok("choosing another copy to stay removes the one the scan suggested keeping, and the lone copy left is no longer called a duplicate");

    await load(origin + "/?do=scan");
    await scanDone();
    assert.deepEqual(await ev("window.__arkCleanup.state.roots.map((r) => r.name)"), ["DCIM", "Movies"]);
    assert.ok(await ev("window.__arkCleanup.state.keep.size") >= 1, "hidden items are remembered");
    ok("after a reload the folders and hidden items are still there, and ?do=scan starts a check");

    // ---------------------------------------------------------------- loose files: look only
    console.log("loose files");
    const a = path.join(scratch, "holiday.jpg"), b = path.join(scratch, "holiday (1).jpg"), c = path.join(scratch, "old-game.apk");
    fs.writeFileSync(a, Buffer.alloc(60000, 5)); fs.writeFileSync(b, Buffer.alloc(60000, 5)); fs.writeFileSync(c, Buffer.alloc(40000, 9));
    const doc = await S("DOM.getDocument");
    const input = await S("DOM.querySelector", { nodeId: doc.root.nodeId, selector: "#pickFiles" });
    await S("DOM.setFileInputFiles", { nodeId: input.nodeId, files: [a, b, c] });
    await waitFor("window.__arkCleanup.state.roots.some((r) => r.kind === 'files')", "the picked files to arrive");
    await scanDone();
    list = await items();
    const loose = list.filter((it) => it.path.startsWith("Picked files/"));
    assert.equal(loose.length, 2);
    assert.ok(loose.every((it) => it.readonly));
    assert.deepEqual(loose.map((it) => it.category).sort(), ["duplicate", "installer"]);
    await ev("(() => { const s = window.__arkCleanup.state; s.selected = new Set(s.items.filter((it) => it.readonly).map((it) => it.id)); return true; })()");
    await tap("#rescan"); await scanDone();
    await ev("(() => { const s = window.__arkCleanup.state; s.selected = new Set(s.items.filter((it) => it.readonly).map((it) => it.id)); document.getElementById('showKept').dispatchEvent(new Event('change')); return true; })()");
    await waitFor("!document.getElementById('bar').hidden", "the selection bar");
    await tap("#barGo");
    assert.equal(await ev("document.querySelector('input[value=remove]').disabled"), true, "picked files cannot be removed");
    assert.equal(await ev("document.querySelector('input[name=mode]:checked').value"), "list");
    await shot("13-loose-files");
    ok("picked files are judged and compared, and only a checklist is offered for them");
    await tap('#sheetCard [data-act="cancel"]');
    await waitFor("document.getElementById('sheet').hidden", "the sheet to close");

    // ---------------------------------------------------------------- care
    console.log("care");
    await tap('#tabs [data-view="care"]');
    assert.ok(await visible("#viewCare"));
    assert.equal(await ev("document.querySelectorAll('#toolGrid .tool').length"), 5);
    await waitFor("!/^…$/.test(document.getElementById('chk-screen').textContent)", "the screen facts");
    assert.match(await text("#chk-screen"), /1082 × 2402 pixels|1081 × 2402 pixels|\d+ × \d+ pixels/);
    assert.match(await text("#chk-touch"), /5 fingers/);
    await shot("14-care");
    await shot("14-care-full", true);
    ok("care screen lists 5 tools and a " + (await ev("document.querySelectorAll('#checkRows .row').length")) + "-part check-up");

    await tap('#toolGrid [data-act="speaker"]');
    assert.ok(await visible("#sheet"));
    await tap("#spGo");
    await waitFor("Number(document.getElementById('spCount').textContent) < 30", "the speaker clean countdown to move", 6000);
    assert.equal(await text("#spGo"), "Stop");
    await shot("15-speaker");
    await tap("#spGo");
    await waitFor("document.getElementById('spGo').textContent === 'Run again'", "the speaker clean to stop");
    await tap('#sheetCard [data-act="close"]');
    await waitFor("document.getElementById('sheet').hidden", "the sheet to close");
    ok("speaker clean starts, counts down and stops");

    await tap('#toolGrid [data-act="wipe-light"]');
    assert.ok(await visible("#stage"));
    await shot("16-wipe");
    await ev("document.getElementById('stage').dispatchEvent(new PointerEvent('pointerdown', { clientX: 200, clientY: 400, bubbles: true }))");
    await sleep(700);
    assert.ok(await visible("#stage"), "a short press does not unlock");
    await ev("document.getElementById('stage').dispatchEvent(new PointerEvent('pointerup', { bubbles: true }))");
    await ev("document.getElementById('stage').dispatchEvent(new PointerEvent('pointerdown', { clientX: 200, clientY: 400, bubbles: true }))");
    await waitFor("document.getElementById('stage').hidden", "a two-second hold to unlock the screen", 5000);
    ok("screen wipe locks touch and only a two-second hold ends it");

    await tap('#checkRows .row[data-check="touch"] [data-act="test"]');
    assert.ok(await visible("#ttGrid"));
    await ev("(() => { const st = document.getElementById('stage'); st.dispatchEvent(new PointerEvent('pointerdown', { pointerId: 1, clientX: 30, clientY: 40, bubbles: true })); st.dispatchEvent(new PointerEvent('pointermove', { pointerId: 1, clientX: 380, clientY: 880, bubbles: true })); return true; })()");
    assert.match(await text("#ttCount"), /^2 of 91 areas/);
    await tap("#ttDone");
    await waitFor("document.getElementById('stage').hidden", "the touch test to close");
    ok("touch test marks the areas a finger reached");

    await ev("navigator.clipboard.writeText('secret-123456')", true);
    await tap('#toolGrid [data-act="clip-wipe"]');
    await waitFor("/Clipboard cleared/.test(document.getElementById('toast').textContent)", "the clipboard to be cleared");
    assert.equal((await ev("navigator.clipboard.readText()", true)).trim(), "");
    ok("clipboard wipe really empties the clipboard");

    await tap('#checkRows .row[data-check="gps"] [data-act="test"]');
    await waitFor("/Location works/.test((document.querySelector('#sheetCard h2') || {}).textContent || '')", "a position fix");
    assert.match(await text("#sheetCard .sub"), /about 12 m/);
    await tap('#sheetCard [data-act="close"]');
    await waitFor("document.getElementById('sheet').hidden", "the sheet to close");
    await tap('#checkRows .row[data-check="camera"] [data-act="test"]');
    await waitFor("/camera · \\d+×\\d+/.test(document.getElementById('camText').textContent)", "the camera preview");
    await shot("17-camera");
    await tap('#sheetCard [data-act="close"]');
    await waitFor("document.getElementById('sheet').hidden", "the sheet to close");
    await tap('#checkRows .row[data-check="mic"] [data-act="test"]');
    await waitFor("!document.getElementById('micTone').disabled", "the microphone to open");
    await tap('#sheetCard [data-act="close"]');
    await waitFor("document.getElementById('sheet').hidden", "the sheet to close");
    ok("location, camera and microphone tests open the real device APIs");

    // ---------------------------------------------------------------- access
    console.log("access");
    await tap('#tabs [data-view="access"]');
    await waitFor("document.querySelectorAll('#capGroups .cap').length > 20", "the access list");
    const states = await ev("Object.fromEntries(Array.from(document.querySelectorAll('#capGroups .cap')).map((c) => [c.dataset.cap, c.querySelector('.state').textContent]))");
    assert.equal(Object.keys(states).length, 24);
    assert.equal(states.folders, "Allowed");
    assert.equal(states.notifications, "Allowed");
    assert.equal(states.camera, "Allowed");
    assert.equal(states.location, "Allowed");
    assert.equal(states.nfc, "Not offered here", "desktop Chrome has no NFC: must say so instead of offering a button");
    assert.equal(await ev("!!document.querySelector('#capGroups .cap[data-cap=nfc] button')"), false);
    await shot("18-access");
    await shot("18-access-full", true);
    ok("access screen shows all 24 capabilities with honest states: " + JSON.stringify(Object.values(states).reduce((m, s) => { m[s] = (m[s] || 0) + 1; return m; }, {})));

    await tap('#capGroups .cap[data-cap="persist"] [data-act="ask"]');
    await waitFor("/Allowed|Not asked yet/.test(document.querySelector('#capGroups .cap[data-cap=persist] .state').textContent)", "the storage answer");
    await tap("#allowAll");
    assert.ok(await visible("#sheet"));
    assert.ok(await ev("document.querySelectorAll('#sheetCard .stepDots i').length") >= 3);
    await shot("19-walkthrough");
    const firstStep = await text("#sheetCard h2");
    await tap('#sheetCard [data-act="allow"]');
    await waitFor("!!document.querySelector('#sheetCard [data-act=next]')", "the first answer", 20000);
    await tap('#sheetCard [data-act="next"]');
    assert.notEqual(await text("#sheetCard h2"), firstStep);
    await tap('#sheetCard [data-act="skip"]');
    await ev("history.back()");
    await waitFor("document.getElementById('sheet').hidden", "Back to close the walkthrough");
    ok("the walkthrough asks one thing per tap, can be skipped, and Back closes it");

    // ---------------------------------------------------------------- dark mode and offline
    console.log("dark and offline");
    await scheme("dark");
    await tap('#tabs [data-view="home"]');
    await shot("20-dark-home");
    await tap('#tierCards [data-tier="2"][data-act="cta"]');
    await shot("21-dark-tier");
    await tap('#tabs [data-view="access"]');
    await shot("22-dark-access");
    await scheme("light");

    await S("Network.emulateNetworkConditions", { offline: true, latency: 0, downloadThroughput: 0, uploadThroughput: 0 });
    await load(origin + "/");
    assert.match(await text("#heroTitle"), /Ready to check/);
    assert.equal(await ev("document.querySelectorAll('#tabs button svg').length"), 3);
    await S("Network.emulateNetworkConditions", { offline: false, latency: 0, downloadThroughput: -1, uploadThroughput: -1 });
    ok("opens with no connection, from the saved copy");

    const real = problems.filter((p) => !/favicon|net::ERR_INTERNET_DISCONNECTED|Failed to load resource/.test(p));
    assert.deepEqual(real, [], "no errors in the page");
    ok("no errors were logged by the page");

    console.log("\n" + passed + " checks passed. Screenshots: " + SHOTS);
  } finally {
    chrome.kill();
    server.close();
    await sleep(300);
    if (!KEEP) { fs.rmSync(profile, { recursive: true, force: true }); fs.rmSync(scratch, { recursive: true, force: true }); }
  }
}

main().catch((e) => { console.error("\nFAILED: " + (e && e.stack || e)); process.exit(1); });
