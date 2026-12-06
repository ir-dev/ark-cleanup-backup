/* The parts that only fail on a phone, long after anyone looked: a file missing from the offline
 * copy, a version bumped in one place, an icon the manifest points at but nobody drew. */
import test from "node:test";
import assert from "node:assert/strict";
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { VERSION } from "../app/js/version.js";
import { SAMPLE_FILES, SAMPLE_OPTS } from "../app/js/sample.js";
import { scan } from "../app/js/scanner.js";
import { tree, root, NOW } from "./fakefs.mjs";

const ROOT = path.resolve(path.dirname(fileURLToPath(import.meta.url)), "..");
const APP = path.join(ROOT, "app");
const read = (rel) => fs.readFileSync(path.join(APP, rel), "utf8");
const sw = read("sw.js");
const html = read("index.html");

function walk(dir, base) {
  const out = [];
  for (const name of fs.readdirSync(dir)) {
    if (name === ".DS_Store") continue;
    const full = path.join(dir, name);
    const rel = base ? base + "/" + name : name;
    if (fs.statSync(full).isDirectory()) out.push(...walk(full, rel)); else out.push(rel);
  }
  return out;
}

test("one version everywhere", () => {
  assert.match(VERSION, /^\d+\.\d+\.\d+$/);
  assert.equal(/const VERSION = "([^"]+)"/.exec(sw)[1], VERSION, "sw.js");
  assert.equal(JSON.parse(fs.readFileSync(path.join(ROOT, "package.json"), "utf8")).version, VERSION, "package.json");
});

test("the offline copy lists every file the app ships, and nothing that is not there", () => {
  const shell = JSON.parse("[" + /const SHELL = \[([\s\S]*?)\];/.exec(sw)[1].replace(/,\s*$/, "") + "]");
  const shipped = walk(APP, "").filter((f) => f !== "sw.js" && f !== "web.config").sort();
  const listed = shell.filter((f) => f !== "./").sort();
  assert.deepEqual(listed, shipped);
  assert.ok(shell.includes("./"), "the start page itself");
});

test("the Windows host is told about the manifest, and its settings file stays out of the offline copy", () => {
  const config = read("web.config");
  // IIS answers 404 for .webmanifest unless told its type, and then the app cannot be installed.
  assert.match(config, /<remove fileExtension="\.webmanifest" \/>\s*<mimeMap fileExtension="\.webmanifest" mimeType="application\/manifest\+json" \/>/);
  // Every <add> has a <remove> before it: a host that already sets the header would answer 500.
  for (const m of config.matchAll(/<add name="([^"]+)"/g)) assert.ok(config.includes('<remove name="' + m[1] + '" />'), m[1]);
  // Nothing here may need a module a shared host might lack or lock (one unknown section = 500 for every file).
  assert.ok(!/<(rewrite|handlers|modules|aspNetCore)\b/.test(config), "static settings only");
  // IIS never serves web.config, and cache.addAll() fails as a whole when one file does.
  assert.ok(!/const SHELL = \[[\s\S]*?web\.config[\s\S]*?\];/.test(sw), "web.config must not be in SHELL");
});

test("every module import resolves to a shipped file", () => {
  for (const file of walk(path.join(APP, "js"), "js")) {
    const src = read(file);
    for (const m of src.matchAll(/from "(\.\/[^"]+)"/g)) assert.ok(fs.existsSync(path.join(APP, "js", m[1])), file + " imports " + m[1]);
  }
});

test("the page's own references exist, and it loads nothing from elsewhere", () => {
  for (const m of html.matchAll(/(?:href|src)="([^"#]+)"/g)) {
    assert.ok(!/^https?:|^\/\//.test(m[1]), "no outside resources: " + m[1]);
    assert.ok(fs.existsSync(path.join(APP, m[1])), "index.html refers to " + m[1]);
  }
  assert.match(html, /connect-src 'self'/, "the page may only talk to its own origin");
  assert.ok(!/<script(?![^>]*src=)[^>]*>/.test(html), "no inline scripts, so the content policy can forbid them");
});

test("the privacy policy shows only its own pictures, and keeps the sections the apps link to", () => {
  const page = read("privacy.html");
  for (const m of page.matchAll(/\b(?:src|srcset)="([^"#]+)"|<link\b[^>]*\bhref="([^"#]+)"/g)) {
    const ref = m[1] || m[2];
    assert.ok(!/^https?:|^\/\//.test(ref), "no outside resources: " + ref);
    assert.ok(fs.existsSync(path.join(APP, ref)), "privacy.html refers to " + ref);
  }
  assert.match(page, /img-src 'self'/, "its pictures may only come from this address");
  assert.ok(!/<script\b/.test(page), "no scripts at all");
  // The Android app opens the page itself, the Windows app #windows, the landing page one link per app.
  for (const id of ["windows", "macos", "android", "web-app", "contact"]) assert.ok(page.includes('<section id="' + id + '"'), "section #" + id);
  // IIS answers 404 for a .webp it has no type for, and the pictures would be missing.
  assert.match(read("web.config"), /<remove fileExtension="\.webp" \/>\s*<mimeMap fileExtension="\.webp" mimeType="image\/webp" \/>/);
});

test("every id the scripts look up is in the page", () => {
  const ids = new Set(Array.from(html.matchAll(/\bid="([^"]+)"/g), (m) => m[1]));
  const made = new Set();   // ids created by the scripts themselves inside sheets and lists
  const sources = walk(path.join(APP, "js"), "js").map(read).join("\n");
  for (const m of sources.matchAll(/\bid=\\?"([A-Za-z][\w-]*)\\?"/g)) made.add(m[1]);
  for (const m of sources.matchAll(/id="' \+ [^+]+ \+ '"/g)) made.add("*");
  for (const m of sources.matchAll(/\$\("([A-Za-z][\w-]*)"\)/g)) {
    assert.ok(ids.has(m[1]) || made.has(m[1]), 'a script looks up "' + m[1] + '" but nothing has that id');
  }
});

test("the manifest is installable and its icons are real PNGs of the stated size", () => {
  const m = JSON.parse(read("manifest.webmanifest"));
  assert.equal(m.display, "standalone");
  assert.ok(m.name && m.short_name && m.start_url && m.scope);
  assert.ok(m.icons.some((i) => i.sizes === "192x192") && m.icons.some((i) => i.sizes === "512x512"), "Chrome needs 192 and 512");
  assert.ok(m.icons.some((i) => i.purpose === "maskable"));
  for (const icon of m.icons.concat(m.shortcuts.flatMap((s) => s.icons))) {
    const buf = fs.readFileSync(path.join(APP, icon.src));
    assert.equal(buf.subarray(1, 4).toString(), "PNG", icon.src);
    assert.equal(buf.readUInt32BE(16) + "x" + buf.readUInt32BE(20), icon.sizes, icon.src);
  }
  for (const s of m.shortcuts) assert.ok(s.url.startsWith("./"), "shortcuts stay inside the app");
});

test("the service worker never holds a response until it is saved", () => {
  const fetchHandler = /addEventListener\("fetch"[\s\S]*?\n}\);/.exec(sw)[0];
  assert.ok(!/await\s+(cache|caches)[^;]*\.put\(/.test(fetchHandler), "a saved copy must be written on the side, not awaited before answering");
  assert.match(fetchHandler, /event\.waitUntil\(/);
  assert.match(sw, /"ark-cleanup-nudge"/);
});

test("the sample exercises every tier and never offers what must stay", async () => {
  const spec = {};
  const mtimes = new Map();
  for (const [p, kb, age, seed] of SAMPLE_FILES) { spec[p] = { kb, seed, age: 0 }; mtimes.set(p, NOW - age * 86400000); }
  const res = await scan([root("sample", tree("Sample phone", spec), { mtimes, opts: SAMPLE_OPTS })], { now: NOW });
  assert.equal(res.stats.files, SAMPLE_FILES.length);
  for (const t of [1, 2, 3]) assert.ok(res.totals.byTier[t].count >= 5, "tier " + t + " has something to show");
  const offered = new Set(res.items.map((it) => it.path.replace("Sample phone/", "")));
  for (const keep of ["DCIM/Camera/IMG_20260301_101500.jpg", "DCIM/Camera/IMG_20260301_101622.jpg", "DCIM/Camera/IMG_20261020_174400.jpg", "DCIM/Camera/IMG_20260210_090000.jpg",
    "DCIM/Camera/IMG_20250101_120000_BURST001_COVER.jpg", "Android/media/com.whatsapp/WhatsApp/Databases/msgstore.db.crypt14", "Documents/notes.txt", "Music/favourite-song.mp3",
    "Download/ticket.pdf", "DCIM/Screenshots/Screenshot_20261103-081200.png", "Pictures/Holiday/beach.jpg"]) {
    assert.ok(!offered.has(keep), keep + " must not be offered");
  }
  assert.equal(res.items.filter((it) => it.category === "duplicate").length, 3);
});

test("the Python helpers stay runnable on the system Python (3.9)", () => {
  for (const file of ["serve.py"]) {
    const src = fs.readFileSync(path.join(ROOT, file), "utf8");
    assert.ok(!/^\s*match\s+\w+.*:\s*$/m.test(src), file + ": no match statement");
    assert.ok(!/def \w+\([^)]*:\s*\w+\s*\|\s*\w+/.test(src), file + ": no X | Y annotations");
    assert.ok(!/^(import|from) (flask|requests|PIL|numpy)/m.test(src), file + ": standard library only");
  }
});
