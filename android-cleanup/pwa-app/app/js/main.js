/* ARK Cleanup for Android: the Clean screens and the glue between everything else.
 *
 *   overview   ring, one sentence, where ARK Cleanup looks, three cards, more ways to free space
 *   one tier   items grouped by the app they belong to, a switch per group and per item
 *   bar        what you picked, and one button
 *   sheet      remove now or take a checklist; working; done
 *   duplicates every file saved more than once, group by group, with the copy that stays
 *   similar    photos of one scene taken more than once, as alike as the person chooses
 */
import { VERSION } from "./version.js";
import { human, ago, when, esc, plural, hue, compact, dateText } from "./format.js";
import { TIER_CARDS, MORE_WAYS, PLAIN } from "./rules.js";
import { scan, ScanStopped, totalsOf, live } from "./scanner.js";
import { removeItems, toCsv, checklist } from "./actions.js";
import * as store from "./store.js";
import { $, icon, toast, openSheet, setSheet, closeSheet, onBack, keepAwake, giveFile } from "./ui.js";
import { buildSample, loadSample, removeSample, sampleSupported, SAMPLE_ID } from "./sample.js";
import { thumbHtml, watchThumbs, forgetThumbs, fileOfItem } from "./thumbs.js";
import { groupSimilar, clampPct, WINDOWS, PCT, SIMILAR_PLAIN, spanText } from "./similar.js";
import { fingerprintAll, SearchStopped } from "./photos.js";
import { deviceName } from "./care.js";
import { initCare } from "./care-ui.js";
import { initAccess } from "./access-ui.js";

const CAN_PICK = typeof window.showDirectoryPicker === "function";
const PAGE = 150;   // rows drawn per group before "Show more"
const SET_PAGE = 40;   // duplicate or look-alike groups drawn before "Show more"
const CLEAN_VIEWS = new Set(["home", "tier", "dups", "similar"]);
const SORTS = ["alike", "space", "newest"];

function freshSim(prev) {
  const p = prev || { pct: PCT.standard, windowMs: 0, sort: "alike" };
  return { status: "idle", pct: p.pct, windowMs: p.windowMs, sort: p.sort, search: "", prints: null, groups: [], picked: new Set(),
    done: 0, total: 0, failed: 0, current: "", error: "", abort: null, limit: SET_PAGE };
}

const S = {
  roots: [],            // { id, name, kind: folder | files | sample, handle | files, state, readonly }
  scan: { status: "idle" },
  result: null,
  items: [],
  selected: new Set(),
  view: "home", tier: 1, search: "", showKept: false, open: new Set(), limit: new Map(),
  gone: new Set(),      // ids removed from any screen, so every list leaves them out
  notes: new Map(),     // id -> why it was not removed, for the screens that have no item of their own
  dupKind: "all", dupSearch: "", dupKeep: new Map(), dupLimit: SET_PAGE,   // duplicate group -> the copy that stays
  sim: freshSim(),
  keep: new Set(), history: [], last: null,
  device: { label: "this phone" },
  abort: null,
  installEvent: null,
};
const byId = new Map();
const extra = new Map();   // item-like copies and photos the scan did not suggest, by id (previews and removing need them)
const lookupAny = (id) => byId.get(id) || extra.get(id);
let care = null;
let access = null;

// ------------------------------------------------------------------ the places ARK Cleanup looks

async function permissionOf(root) {
  if (root.kind !== "folder") return "granted";
  try { return await root.handle.queryPermission({ mode: root.readonly ? "read" : "readwrite" }); }
  catch (e) { return "granted"; }
}

function resetScan() {
  if (S.abort) S.abort.aborted = true;
  S.scan = { status: "idle" };
  S.result = null;
  S.items = [];
  S.selected = new Set();
  S.gone = new Set();
  S.notes = new Map();
  S.dupKeep = new Map();
  if (S.sim.abort) S.sim.abort.aborted = true;
  S.sim = freshSim(S.sim);
  byId.clear();
  extra.clear();
  forgetThumbs();
}

async function loadRoots() {
  S.roots = [];
  for (const saved of await store.rootsAll()) {
    const root = { id: saved.id, name: saved.name, kind: "folder", handle: saved.handle, readonly: !!saved.readonly, state: "prompt" };
    root.state = await permissionOf(root);
    S.roots.push(root);
  }
  const sample = await loadSample();
  if (sample) S.roots.push(sample);
}

/** Opens Android's folder picker. Returns the folder's name, or null when nothing was added. */
let picking = false;
async function addFolder() {
  if (!CAN_PICK) { toast("This browser cannot open folders. Use “Check loose files” instead."); return null; }
  if (picking) return null;   // a second tap while the picker is open, or while the folder is being saved
  picking = true;
  try { return await pickFolder(); } finally { picking = false; }
}

async function pickFolder() {
  let handle;
  try { handle = await window.showDirectoryPicker({ id: "ark-cleanup", mode: "readwrite" }); }
  catch (e) {
    if (e.name !== "AbortError") toast(e.name === "SecurityError" ? "Android will not open that folder for any app. Pick a folder inside it." : "That folder could not be opened: " + e.message, 6000);
    return null;
  }
  for (const r of S.roots.filter((x) => x.kind === "folder")) {
    try {
      if (await r.handle.isSameEntry(handle)) { toast("“" + r.name + "” is already on the list."); return null; }
      if (await r.handle.resolve(handle)) { toast("“" + handle.name + "” is inside “" + r.name + "”, which is already on the list."); return null; }
      if (await handle.resolve(r.handle)) { await store.rootDelete(r.id); S.roots = S.roots.filter((x) => x.id !== r.id); }
    } catch (e) { /* Android cannot always compare folders; the scanner checks again */ }
  }
  let readonly = false;
  try { readonly = (await handle.queryPermission({ mode: "readwrite" })) !== "granted"; } catch (e) { /* assume writable */ }
  const root = { id: "r" + Date.now().toString(36) + Math.random().toString(36).slice(2, 6), name: handle.name || "Folder", kind: "folder", handle, readonly, state: "granted" };
  S.roots.push(root);
  await store.rootPut({ id: root.id, name: root.name, handle, readonly, addedAt: Date.now() });
  resetScan();
  render();
  toast(readonly ? "Added “" + root.name + "”. Android gave view-only access, so ARK Cleanup can check it but not remove from it." : "Added “" + root.name + "”. Add another, or start checking.");
  return root.name;
}

function addFiles(fileList) {
  const files = Array.from(fileList || []);
  if (!files.length) return;
  S.roots = S.roots.filter((r) => r.kind !== "files");
  S.roots.push({ id: "loose", name: "Picked files", kind: "files", files, readonly: true, state: "granted" });
  resetScan();
  render();
  startScan();
}

async function addSample() {
  if (!sampleSupported()) { toast("This browser has no private storage for the sample files."); return; }
  $("heroTitle").textContent = "Making the sample files…";
  try {
    const sample = await buildSample();
    S.roots = S.roots.filter((r) => r.kind !== "sample").concat(sample);
    resetScan();
    render();
    startScan();
  } catch (e) {
    toast("The sample files could not be made: " + e.message, 6000);
    render();
  }
}

async function removeRoot(id) {
  const root = S.roots.find((r) => r.id === id);
  if (!root) return;
  S.roots = S.roots.filter((r) => r.id !== id);
  if (root.kind === "folder") await store.rootDelete(id);
  if (root.kind === "sample") await removeSample();
  resetScan();
  render();
  toast(root.kind === "sample" ? "Sample files removed." : "Taken off the list. Nothing on the phone was touched.");
}

async function reconnect(root) {
  try { root.state = await root.handle.requestPermission({ mode: root.readonly ? "read" : "readwrite" }); }
  catch (e) { root.state = "prompt"; }
  return root.state === "granted";
}

async function reconnectAll() {
  for (const root of S.roots.filter((r) => r.state !== "granted")) await reconnect(root);
  render();
  const left = S.roots.filter((r) => r.state !== "granted").length;
  if (!left) startScan();
  // Android may answer for one folder per tap. Checking only some of them without saying so would mislead.
  else toast(left === S.roots.length ? "Android did not reconnect the folders. Tap Reconnect next to each one." : "Android reconnects one folder per tap. Tap Reconnect next to the " + (left === 1 ? "other one" : "others") + ", then Start checking.", 7000);
}

// ------------------------------------------------------------------ checking

let renderQueued = false;
function renderSoon() {
  if (renderQueued) return;
  renderQueued = true;
  setTimeout(() => { renderQueued = false; render(); }, 180);
}

async function startScan() {
  if (S.scan.status === "running") return;
  const ready = S.roots.filter((r) => r.state === "granted");
  if (!ready.length) { render(); return; }
  resetScan();
  const abort = { aborted: false };
  S.abort = abort;
  S.scan = { status: "running", files: 0, dirs: 0, bytes: 0, phase: "Opening folders", current: "" };
  render();
  const release = await keepAwake();
  const t0 = performance.now();
  try {
    const cores = navigator.hardwareConcurrency || 4;
    const res = await scan(ready, {
      keep: S.keep, signal: abort, concurrency: Math.max(2, Math.min(6, cores - 2)),
      onProgress: (p) => { if (S.abort === abort) { Object.assign(S.scan, p); renderSoon(); } },
    });
    if (S.abort !== abort) return;
    S.result = res;
    S.items = res.items;
    byId.clear();
    for (const it of res.items) byId.set(it.id, it);
    S.scan = { status: "done", files: res.stats.files, dirs: res.stats.dirs, bytes: res.stats.bytes, seconds: (performance.now() - t0) / 1000,
      problems: res.stats.errors.length, skipped: res.stats.overlaps + res.stats.aliases };
    S.last = { at: Date.now(), total: res.totals.all.size, count: res.totals.all.count, bytes: res.stats.bytes, files: res.stats.files,
      sample: ready.every((r) => r.kind === "sample") };
    if (!S.last.sample) await store.set("last", S.last);
    notifyDone(res.totals.all.size);
  } catch (e) {
    if (S.abort !== abort) return;
    S.scan = e instanceof ScanStopped ? { status: "idle" } : { status: "error", error: e.message || String(e) };
  } finally {
    release();
  }
  render();
}

function stopScan() {
  if (S.abort) S.abort.aborted = true;
  S.scan = { status: "idle" };
  render();
  toast("Stopped. Nothing was changed.");
}

async function notifyDone(total) {
  try {
    if (document.visibilityState === "visible") return;
    if (!("Notification" in window) || Notification.permission !== "granted" || !navigator.serviceWorker) return;
    const reg = await navigator.serviceWorker.getRegistration();
    if (reg) await reg.showNotification("ARK Cleanup finished checking", { body: total ? human(total) + " could be freed." : "Nothing obvious to clean up.", icon: "icons/icon-192.png", badge: "icons/icon-monochrome-512.png", tag: "ark-cleanup-done" });
  } catch (e) { /* a missed notification is not worth an error */ }
}

// ------------------------------------------------------------------ overview

const isGone = (id) => S.gone.has(id) || (byId.has(id) && !live(byId.get(id)));
/** Copies of a duplicate group still on the phone. */
const copiesLeft = (gkey) => (S.result && S.result.groups[gkey] ? S.result.groups[gkey].filter((m) => !isGone(m.id)).length : 0);
/** Still worth suggesting: a duplicate stops being one once its other copies were removed elsewhere. */
const stillSuggested = (it) => !it.dup || copiesLeft(it.dup) >= 2;
const suggested = () => S.items.filter(stillSuggested);
const tierItems = (t) => S.items.filter((it) => it.tier === t && live(it) && (S.showKept || !it.keep) && stillSuggested(it));
const selectedItems = () => S.items.filter((it) => S.selected.has(it.id) && live(it) && !it.keep && stillSuggested(it));
const sizeOf = (items) => items.reduce((a, it) => a + it.size, 0);
const cmp = (a, b) => (a < b ? -1 : a > b ? 1 : 0);

function render() {
  renderHero();
  renderPlaces();
  renderCards();
  renderExtra();
  renderFoot();
  if (S.view === "tier") renderTier();
  if (S.view === "dups") renderDups();
  if (S.view === "similar") renderSimilar();
  renderBar();
}

function renderHero() {
  const s = S.scan;
  const ready = S.roots.filter((r) => r.state === "granted");
  const C = 2 * Math.PI * 52;
  const acts = [];
  let title = "", sub = "", hint = "", pct = 0, ringText = "–", ringLabel = "can go";
  const running = s.status === "running";
  document.querySelector(".ring").classList.toggle("busy", running);
  $("progress").hidden = !running;

  if (running) {
    title = "Looking through your files…";
    sub = "Keep ARK Cleanup open. A phone full of photos can take a few minutes.";
    ringText = compact(s.files || 0);
    ringLabel = "checked";
    $("progressText").textContent = (s.phase || "") + (s.current ? " · " + s.current : "");
  } else if (s.status === "done") {
    const t = totalsOf(suggested());
    pct = s.bytes ? Math.min(100, Math.round((100 * t.all.size) / s.bytes)) : 0;
    ringText = pct + "%";
    title = t.all.size ? "You could free up to " + human(t.all.size) : (S.history.length ? "All clean for now" : "Nothing obvious to clean up");
    sub = "Checked " + human(s.bytes) + " in " + plural(s.files, "file") + (s.seconds ? ", in " + plural(Math.max(1, Math.round(s.seconds)), "second") + "." : ".");
    if (t.byTier[1].count) hint = "Start with the green card: it only removes scraps the phone rebuilds or no longer needs.";
    else if (t.all.count) hint = "Nothing here is selected for you. Open a card and pick what can go.";
    if (s.problems) hint += (hint ? " " : "") + plural(s.problems, "folder or file") + " could not be read and were skipped.";
  } else if (s.status === "error") {
    title = "The check ran into a problem";
    sub = s.error;
    acts.push(["scan", "Try again", "primary"]);
  } else if (!S.roots.length) {
    if (CAN_PICK) {
      title = "Let's find space on " + S.device.label;
      sub = "Choose the folders ARK Cleanup may look in: Camera, Pictures, WhatsApp. Nothing leaves your phone.";
      acts.push(["pick", "Choose a folder", "primary bigBtn"]);
      if (sampleSupported()) acts.push(["sample", "Try it with sample files", "link"]);
    } else {
      title = "This browser cannot open folders";
      sub = "In Chrome 132 or newer on Android, ARK Cleanup can open folders and clean them for you. Here it can still check files you pick and hand you a checklist.";
      acts.push(["files", "Check loose files", "primary bigBtn"]);
      if (sampleSupported()) acts.push(["sample", "Try it with sample files", "link"]);
    }
  } else if (!ready.length) {
    title = "Tap to reconnect your folders";
    sub = "Android asks again each time ARK Cleanup is reopened. Nothing is checked until you say so.";
    acts.push(["reconnect", "Reconnect and check", "primary bigBtn"]);
  } else {
    title = "Ready to check " + (ready.length === 1 ? "“" + ready[0].name + "”" : plural(ready.length, "place"));
    const waiting = S.roots.length - ready.length;
    sub = waiting ? plural(waiting, "folder") + " below still " + (waiting === 1 ? "needs" : "need") + " Reconnect. Starting now checks only the rest."
      : S.last && !ready.every((r) => r.kind === "sample") ? "Last check " + when(S.last.at) + ": " + human(S.last.total) + " could be freed." : "Add more folders below, or start now.";
    acts.push(["scan", "Start checking", "primary bigBtn"]);
  }

  $("ringFill").style.strokeDashoffset = String(C * (1 - pct / 100));
  $("ringPct").textContent = ringText;
  $("ringLabel").textContent = ringLabel;
  $("heroTitle").textContent = title;
  $("heroSub").textContent = sub;
  $("heroHint").hidden = !hint;
  $("heroHint").textContent = hint;
  $("heroActions").innerHTML = acts.map((a) => '<button class="btn ' + a[2] + '" type="button" data-act="' + a[0] + '">' + esc(a[1]) + "</button>").join("");
  const cleanView = CLEAN_VIEWS.has(S.view);   // these two buttons belong to the Clean tab only
  $("rescan").hidden = !(s.status === "done" && cleanView);
  $("stopScan").hidden = !(running && cleanView);
}

function renderPlaces() {
  const done = S.scan.status === "done" && S.result;
  $("placesCount").textContent = S.roots.length ? plural(S.roots.length, "place") : "Nothing yet";
  $("placeList").innerHTML = S.roots.map((r) => {
    const stat = done ? S.result.stats.roots.find((x) => x.id === r.id) : null;
    let sub;
    let warn = false;
    if (r.state !== "granted") { sub = "Tap Reconnect so ARK Cleanup may look again"; warn = true; }
    else if (stat && stat.error) { sub = "Could not be opened: " + stat.error; warn = true; }
    else if (stat && stat.skipped) sub = stat.skipped;
    else if (stat) sub = plural(stat.files, "file") + " · " + human(stat.bytes);
    else if (r.kind === "files") sub = plural(r.files.length, "file") + " you picked · look only";
    else if (r.kind === "sample") sub = "Pretend files for trying things out";
    else sub = r.readonly ? "Look only: Android gave view access" : "Ready";
    return '<div class="place' + (warn ? " warn" : "") + '" data-root="' + esc(r.id) + '">' +
      '<div class="pIcon">' + icon(r.kind === "files" ? "files" : r.kind === "sample" ? "sparkle" : "folder") + "</div>" +
      '<div class="pName"><b>' + esc(r.name) + "</b><span>" + esc(sub) + "</span></div>" +
      (r.state !== "granted" ? '<button class="btn small" type="button" data-act="reconnect">Reconnect</button>' : "") +
      '<button class="x" type="button" data-act="remove" aria-label="Take ' + esc(r.name) + ' off the list">' + icon("close", 18) + "</button></div>";
  }).join("");
  $("addFolder").hidden = !CAN_PICK;
  // The first screen already offers the sample; here it is for adding it next to real folders.
  $("addSample").hidden = !sampleSupported() || !S.roots.length || S.roots.some((r) => r.kind === "sample");
}

function renderCards() {
  const s = S.scan;
  const t = totalsOf(suggested());
  [1, 2, 3].forEach((n) => {
    const card = TIER_CARDS[n], tot = t.byTier[n];
    const running = s.status === "running";
    $("tierTitle" + n).textContent = card.title;
    $("tierTag" + n).textContent = card.tagline;
    $("tierSize" + n).textContent = s.status === "done" ? human(tot.size) : running ? "Counting…" : "–";
    $("tierSize" + n).classList.toggle("counting", running);
    $("tierMeta" + n).textContent = s.status === "done" ? (tot.count ? plural(tot.count, "item") : "nothing found") : running ? "" : "not checked yet";
    const cta = $("tierCta" + n);
    cta.textContent = card.cta;
    cta.disabled = s.status !== "done" || !tot.count;
    const peek = document.querySelector('.tier.t' + n + ' [data-act="open"]');   // only the green card has a second button
    if (peek) peek.hidden = s.status !== "done" || !tot.count;
  });
}

function renderFoot() {
  $("footDevice").textContent = "Runs only on " + S.device.label + ". Nothing is uploaded.";
  $("exportCsv").hidden = !S.items.length;
  const freed = S.history.reduce((a, h) => a + h.freed, 0);
  $("footFreed").textContent = freed ? "Freed so far: " + human(freed) : "";
  $("footVersion").textContent = "ARK Cleanup v" + VERSION;
}

function renderMoreWays() {
  $("hintGrid").innerHTML = MORE_WAYS.map((h) => '<details class="card hintCard"><summary>' + esc(h.title) + '</summary><div class="steps">' + esc(h.steps) + '</div><div class="note">' + esc(h.note) + "</div></details>").join("");
}

// ------------------------------------------------------------------ one tier

function groupsFor(t) {
  const q = S.search.trim().toLowerCase();
  const map = new Map();
  for (const it of tierItems(t)) {
    if (q && !(it.owner.toLowerCase().includes(q) || it.path.toLowerCase().includes(q) || it.label.toLowerCase().includes(q))) continue;
    let g = map.get(it.owner);
    if (!g) { g = { owner: it.owner, items: [], size: 0, labels: new Map() }; map.set(it.owner, g); }
    g.items.push(it);
    g.size += it.size;
    g.labels.set(it.label, (g.labels.get(it.label) || 0) + it.size);
  }
  const groups = Array.from(map.values());
  for (const g of groups) g.items.sort((a, b) => b.size - a.size || (a.path < b.path ? -1 : 1));
  return groups.sort((a, b) => b.size - a.size || (a.owner < b.owner ? -1 : 1));
}

function renderTier() {
  const t = S.tier, card = TIER_CARDS[t];
  $("tvTitle").textContent = card.title + " · " + human(totalsOf(suggested()).byTier[t].size);
  $("tvTag").textContent = card.tagline;
  const groups = groupsFor(t);
  const hidden = S.items.filter((it) => it.tier === t && it.keep && live(it)).length;
  if (!groups.length) {
    $("groups").innerHTML = '<div class="empty">' + (S.search ? "Nothing matches your search." : S.scan.status === "running" ? "Still looking…" : S.scan.status === "done" ? "Nothing here right now." : "Nothing has been checked yet.") +
      (hidden && !S.showKept ? "<br>" + plural(hidden, "hidden item") + ": tick “show hidden” to see them." : "") + "</div>";
    return;
  }
  $("groups").innerHTML = groups.map((g) => {
    const selectable = g.items.filter((it) => !it.keep);
    const sel = selectable.filter((it) => S.selected.has(it.id)).length;
    const state = sel === 0 ? "" : sel === selectable.length ? "checked" : "indeterminate";
    const open = S.open.has(g.owner);
    const labels = Array.from(g.labels.entries()).sort((a, b) => b[1] - a[1]).slice(0, 2).map((e) => e[0]).join(" · ");
    const limit = S.limit.get(g.owner) || PAGE;
    const shown = open ? g.items.slice(0, limit) : [];
    return '<div class="card group' + (open ? " open" : "") + '" data-owner="' + esc(g.owner) + '">' +
      '<div class="groupHead" role="button" tabindex="0" aria-expanded="' + open + '">' +
      '<label class="switch"><input type="checkbox" data-group="1" ' + (state === "checked" ? "checked" : "") + (selectable.length ? "" : " disabled") +
      ' data-ind="' + (state === "indeterminate") + '" aria-label="Select everything from ' + esc(g.owner) + '"><i></i></label>' +
      '<div class="avatar" style="background:hsl(' + hue(g.owner) + ' 55% 42%)">' + esc(g.owner.charAt(0).toUpperCase()) + "</div>" +
      '<div class="gName"><b>' + esc(g.owner) + "</b><span>" + plural(g.items.length, "item") + " · " + esc(labels) + "</span></div>" +
      '<div class="gSize">' + human(g.size) + '</div><div class="chev">⌄</div></div>' +
      (open ? '<div class="items">' + shown.map(renderItem).join("") +
        (g.items.length > shown.length ? '<div class="moreItems"><button class="btn small" type="button" data-act="more">Show ' + Math.min(PAGE, g.items.length - shown.length) + " more</button></div>" : "") + "</div>" : "") +
      "</div>";
  }).join("");
  $("groups").querySelectorAll('input[data-ind="true"]').forEach((i) => { i.indeterminate = true; });
  watchThumbs($("groups"), (id) => byId.get(id));
}

function folderOf(it) {
  const cut = it.path.lastIndexOf("/");
  return cut > 0 ? it.path.slice(0, cut) : it.path;
}

function renderItem(it) {
  const on = S.selected.has(it.id) && !it.keep;
  const err = it.status && it.status.startsWith("error") ? '<div class="err">Not removed: ' + esc(it.status.replace(/^error: /, "")) + "</div>" : "";
  const note = it.note ? '<div class="err">' + esc(it.note) + "</div>" : "";
  const pills = '<span class="pill">' + esc(it.label) + "</span>" +
    (it.readonly ? '<span class="pill ro">look only</span>' : "") +
    (it.copies ? '<span class="pill">' + (it.copies === 1 ? "1 identical copy elsewhere" : it.copies + " identical copies elsewhere") + "</span>" : "") +
    (it.keep ? '<span class="pill">hidden</span>' : "");
  // Top line: switch, preview, name, size. Underneath, at full width: what it is and what to do.
  return '<div class="item' + (it.keep ? " off" : "") + '" data-id="' + esc(it.id) + '">' +
    '<div class="iRow"><label class="switch sm"><input type="checkbox" data-item="1" ' + (on ? "checked" : "") + (it.keep ? " disabled" : "") + ' aria-label="Select ' + esc(it.name) + '"><i></i></label>' +
    thumbHtml(it) +
    '<div class="iBody"><b class="iName">' + esc(it.name) + (it.kind === "dir" ? "/" : "") + "</b>" +
    '<div class="iAge">' + (it.files > 1 ? plural(it.files, "file") + " · " : "") + ago(it.ageDays) + "</div></div>" +
    '<div class="iSize">' + human(it.size) + "</div></div>" +
    '<div class="iMore"><div class="pills">' + pills + "</div>" +
    '<div class="iWhat">' + esc(it.reason) + ". " + esc(it.after) + "</div>" +
    '<div class="iPath" title="' + esc(it.path) + '">' + esc(folderOf(it)) + "</div>" + err + note +
    '<div class="iActions"><button class="btn small ghost" data-act="show" type="button">Show me</button>' +
    '<button class="btn small ghost" data-act="keep" type="button">' + (it.keep ? "Suggest again" : "Hide this") + "</button></div></div></div>";
}

async function setKeep(it, keep) {
  it.keep = keep;
  if (keep) { S.keep.add(it.key); S.selected.delete(it.id); } else S.keep.delete(it.key);
  await store.set("keep", Array.from(S.keep));
  render();
  toast(keep ? "Hidden. ARK Cleanup will not suggest it again." : "Back in the list.");
}

/* opts.isOn / opts.toggle: what "Add to my list" means on the screen it was opened from;
 * opts.noToggle: the screen has no list (duplicates choose a copy instead). */
async function showItem(it, opts) {
  const o = opts || {};
  const isOn = o.isOn || ((x) => S.selected.has(x.id));
  const flip = o.toggle || ((x) => { if (S.selected.has(x.id)) S.selected.delete(x.id); else S.selected.add(x.id); });
  let url = "";
  let body = "";
  try {
    if (it.kind === "file" && it.media) {
      const file = await fileOfItem(it);
      url = URL.createObjectURL(file);
      if (it.media === "image") body = '<img class="pvMedia" id="pvMedia" src="' + url + '" alt="">';
      else if (it.media === "video") body = '<video class="pvMedia" id="pvMedia" src="' + url + '" controls playsinline preload="metadata"></video>';
      else body = '<audio id="pvMedia" src="' + url + '" controls style="width:100%;margin:12px 0"></audio>';
    } else if (it.kind === "dir") {
      const names = [];
      for await (const [name] of it.ref.handle.entries()) { names.push(name); if (names.length >= 12) break; }
      body = '<div class="pre">' + esc(names.sort().join("\n")) + (it.files > names.length ? "\n… and " + (it.files - names.length) + " more" : "") + "</div>";
    }
  } catch (e) {
    body = '<p class="info">It could not be opened: ' + esc(e.message) + "</p>";
  }
  const on = isOn(it);
  const card = openSheet(
    "<h2>" + esc(it.name) + (it.kind === "dir" ? "/" : "") + "</h2>" +
    '<p class="sub">' + esc(it.label) + " · " + human(it.size) + (it.files > 1 ? " · " + plural(it.files, "file") : "") + "</p>" + body +
    '<dl class="facts"><dt>Where</dt><dd>' + esc(folderOf(it)) + "</dd><dt>Belongs to</dt><dd>" + esc(it.owner) + "</dd><dt>Dated</dt><dd>" + dateText(it.mtime) + " · " + ago(it.ageDays) +
    "</dd><dt>Why</dt><dd>" + esc(it.reason) + ". " + esc(it.what) + "</dd><dt>If removed</dt><dd>" + esc(it.after) + "</dd></dl>" +
    '<div class="sheetActions"><button class="btn ghost" type="button" data-act="close">Close</button>' +
    (it.keep || o.noToggle ? "" : '<button class="btn primary" type="button" data-act="toggle" data-focus>' + (on ? "Take it off my list" : "Add to my list") + "</button>") + "</div>",
    {
      onClose: () => { if (url) URL.revokeObjectURL(url); },
      on: {
        close: () => closeSheet(),
        toggle: () => { flip(it); closeSheet(); render(); },
      },
    });
  const media = card.querySelector("#pvMedia");
  if (media) media.addEventListener("error", () => { media.outerHTML = '<p class="info">This kind of file cannot be previewed here. Open it in your Files or Gallery app to look at it.</p>'; });
}

// ------------------------------------------------------------------ copies and look-alikes: the two cards

const extraCopies = (n) => n + (n === 1 ? " extra copy" : " extra copies");

function renderExtra() {
  const s = S.scan, done = s.status === "done", running = s.status === "running";
  const groups = done ? dupGroups() : [];
  const going = groups.flatMap(dupGoing);
  $("dupSize").textContent = done ? human(sizeOf(going)) : running ? "Counting…" : "–";
  $("dupSize").classList.toggle("counting", running);
  $("dupMeta").textContent = done ? (groups.length ? plural(groups.length, "file") + " saved more than once · " + extraCopies(going.length) : "nothing saved twice") : running ? "" : "not checked yet";
  $("dupCta").disabled = !done || !groups.length;

  const sim = S.sim;
  const photos = done ? livePhotos().length : 0;
  let big = "–", meta = running ? "" : "not checked yet", counting = running;
  if (running) big = "Counting…";
  else if (sim.status === "running") { big = "Looking…"; counting = true; meta = sim.done + " of " + plural(sim.total, "photo") + " looked at"; }
  else if (sim.status === "done") {
    big = human(sim.groups.reduce((a, g) => a + g.spare, 0));
    meta = sim.groups.length ? plural(sim.groups.length, "group") + " of look-alikes · up to " + sim.pct + "% different" : "no look-alikes at " + sim.pct + "%";
  } else if (done) { big = plural(photos, "photo"); meta = photos >= 2 ? "not compared yet" : "nothing to compare"; }
  $("simSize").textContent = big;
  $("simSize").classList.toggle("counting", counting);
  $("simMeta").textContent = meta;
  $("simCta").textContent = sim.status === "done" ? "See the groups" : sim.status === "running" ? "See how far it got" : "Find similar photos";
  $("simCta").disabled = !done || photos < 2;
}

// ------------------------------------------------------------------ duplicate files

/** Duplicate groups with at least two copies left, the biggest saving first. */
function dupGroups() {
  if (!S.result) return [];
  const out = [];
  for (const key of Object.keys(S.result.groups)) {
    const members = S.result.groups[key].filter((m) => !isGone(m.id));
    if (members.length < 2) continue;
    const media = members[0].media;
    out.push({ key, members, size: members[0].size, kind: media === "image" || media === "video" ? media : "other" });
  }
  return out.sort((a, b) => (b.size * (b.members.length - 1) - a.size * (a.members.length - 1)) || cmp(a.key, b.key));
}

/** The copy that stays: the person's choice, else the scan's (the person's own folders first). */
function dupKeeper(g) {
  const want = S.dupKeep.get(g.key);
  return g.members.find((m) => m.id === want) || g.members[0];
}

/** An item for one copy, so it can be previewed and removed like anything else. */
function copyItem(m, keeper) {
  const it = {
    id: m.id, key: m.path, rootId: m.rootId, path: m.path, name: m.name, kind: "file", size: m.size, files: 1, mtime: m.mtime,
    ageDays: Math.max(0, Math.floor((Date.now() - m.mtime) / 86400000)),
    tier: 2, category: "duplicate", label: PLAIN.duplicate.label, what: PLAIN.duplicate.what, after: PLAIN.duplicate.after,
    reason: m === keeper ? "The copy that stays" : "Exactly the same as " + keeper.path + ", which stays",
    owner: folderOf(m), keep: false, readonly: m.readonly, dup: "", copies: 0, media: m.media, status: "",
    ref: { parent: m.parent, handle: null, file: m.file, realMtime: m.realMtime },
  };
  extra.set(it.id, it);
  return it;
}

/** The copies of a group that go: every one but the copy that stays, and never one an app needs. */
function dupGoing(g) {
  const keeper = dupKeeper(g);
  return g.members.filter((m) => m !== keeper && !m.protected).map((m) => copyItem(m, keeper));
}

function openDups() {
  S.dupSearch = "";
  $("dupSearch").value = "";
  S.dupLimit = SET_PAGE;
  showView("dups");
}

/** The groups the kind chips and the search leave on screen: what "Remove all extras" acts on. */
function dupVisible(all) {
  const q = S.dupSearch.trim().toLowerCase();
  return all.filter((g) => (S.dupKind === "all" || g.kind === S.dupKind) && (!q || g.members.some((m) => m.path.toLowerCase().includes(q))));
}

function renderDups() {
  const all = S.scan.status === "done" ? dupGroups() : [];
  const groups = dupVisible(all);
  $("dvTitle").textContent = "Duplicate files" + (all.length ? " · " + human(sizeOf(all.flatMap(dupGoing))) : "");
  document.querySelectorAll("#dupKinds .chip").forEach((c) => { const on = c.dataset.kind === S.dupKind; c.classList.toggle("on", on); c.setAttribute("aria-pressed", String(on)); });
  if (!groups.length) {
    $("dupGroups").innerHTML = '<div class="empty">' + (S.scan.status === "running" ? "Still looking…" : S.scan.status !== "done" ? "Nothing has been checked yet." :
      all.length ? "Nothing matches." : "No two files here are byte for byte the same.") + "</div>";
    return;
  }
  const shown = groups.slice(0, S.dupLimit);
  $("dupGroups").innerHTML = shown.map(dupHtml).join("") +
    (groups.length > shown.length ? '<div class="moreItems"><button class="btn small" type="button" data-act="dupMore">Show ' + Math.min(SET_PAGE, groups.length - shown.length) + " more</button></div>" : "");
  watchThumbs($("dupGroups"), lookupAny);
}

function dupHtml(g) {
  const keeper = dupKeeper(g);
  const going = dupGoing(g);
  const goSize = sizeOf(going);
  const rows = g.members.map((m) => {
    const stays = m === keeper;
    const pill = stays ? '<span class="pill ok">stays</span>' : m.protected ? '<span class="pill">always kept</span>' : m.readonly ? '<span class="pill ro">look only</span>' : '<span class="pill go">goes</span>';
    const note = S.notes.get(m.id);
    return '<label class="dupRow' + (stays ? " stays" : "") + '"><input type="radio" name="keep-' + esc(g.key) + '" value="' + esc(m.id) + '"' + (stays ? " checked" : "") +
      ' aria-label="Keep the copy in ' + esc(folderOf(m)) + '"><span class="dupWhere"><b>' + esc(folderOf(m)) + "</b><span>" + esc(m.name) + " · " + esc(dateText(m.mtime)) + "</span>" +
      (note ? '<span class="err">' + esc(note) + "</span>" : "") + "</span>" + pill + "</label>";
  }).join("");
  return '<div class="card dupSet" data-key="' + esc(g.key) + '">' +
    '<div class="dupHead">' + thumbHtml(copyItem(keeper, keeper)) + '<div class="gName"><b>' + esc(keeper.name) + "</b><span>" + g.members.length + " copies · " + human(g.size) + " each</span></div>" +
    '<div class="gSize">' + human(goSize) + "</div></div>" +
    '<div class="dupRows">' + rows + "</div>" +
    '<div class="iActions">' + (going.length ? '<button class="btn small" type="button" data-act="dupGo">Remove the other ' + (going.length === 1 ? "copy" : going.length + " copies") + " · " + human(goSize) + "</button>" : "") +
    '<button class="btn small ghost" type="button" data-act="dupShow">Show me</button></div></div>';
}

// ------------------------------------------------------------------ similar photos

const livePhotos = () => (S.result ? S.result.photos.filter((p) => !isGone(p.id)) : []);

async function searchSimilar() {
  if (S.sim.status === "running" || S.scan.status !== "done") return;
  const photos = livePhotos();
  if (photos.length < 2) return;
  const abort = { aborted: false };
  Object.assign(S.sim, { status: "running", abort, done: 0, total: photos.length, failed: 0, current: "", error: "" });
  render();
  const release = await keepAwake();
  try {
    const out = await fingerprintAll(photos, {
      signal: abort, concurrency: 2,
      onProgress: (done, total, p) => { if (S.sim.abort !== abort) return; S.sim.done = done; S.sim.total = total; S.sim.current = p ? p.path : ""; renderSoon(); },
    });
    if (S.sim.abort !== abort) return;
    Object.assign(S.sim, { status: "done", prints: out.prints, failed: out.failed.length, abort: null, limit: SET_PAGE });
    regroup();
  } catch (e) {
    if (S.sim.abort !== abort) return;
    S.sim.abort = null;
    if (e instanceof SearchStopped) { S.sim.status = "idle"; toast("Stopped. The photos looked at so far are remembered for next time."); }
    else { S.sim.status = "error"; S.sim.error = e.message || String(e); }
  } finally {
    release();
  }
  render();
}

function stopSimilar() { if (S.sim.abort) S.sim.abort.aborted = true; }

/** Groups again from the fingerprints already made: moving the slider costs no drawing. */
function regroup() {
  const sim = S.sim;
  if (!sim.prints) { sim.groups = []; return; }
  const list = [];
  for (const p of livePhotos()) { const h = sim.prints.get(p.id); if (h) list.push(Object.assign({}, p, { hash: h })); }
  sim.groups = groupSimilar(list, { pct: sim.pct, windowMs: sim.windowMs });
  // A pick lasts while its photo is in a group, and never for every photo of one.
  const inGroups = new Set(sim.groups.flatMap((g) => g.members.map((m) => m.photo.id)));
  for (const id of Array.from(sim.picked)) if (!inGroups.has(id)) sim.picked.delete(id);
  for (const g of sim.groups) if (g.members.every((m) => sim.picked.has(m.photo.id))) sim.picked.delete(g.members[0].photo.id);
}

let regroupTimer = 0;
function regroupSoon() {
  clearTimeout(regroupTimer);
  regroupTimer = setTimeout(() => { regroup(); saveSimOpts(); render(); }, 120);
}

function saveSimOpts() { store.set("similarOpts", { pct: S.sim.pct, windowMs: S.sim.windowMs, sort: S.sim.sort }); }

/** An item for one photo of a group, so it can be previewed and removed like anything else. */
function simItem(m, g) {
  const best = g.members[0].photo;
  const it = Object.assign({}, m.photo, {
    tier: 3, category: "similar", label: SIMILAR_PLAIN.label, what: SIMILAR_PLAIN.what, after: SIMILAR_PLAIN.after,
    reason: m.photo === best ? "The best shot of " + g.members.length + " look-alikes" : "Looks like " + best.name + " (" + m.pct + "% different), which stays",
    keep: false, dup: "", copies: 0, status: "",
  });
  delete it.hash;
  extra.set(it.id, it);
  return it;
}

function simPickedItems() {
  const out = [];
  for (const g of S.sim.groups) for (const m of g.members) if (S.sim.picked.has(m.photo.id) && !isGone(m.photo.id)) out.push(simItem(m, g));
  return out;
}

/** Every group keeps one photo, whatever is picked: the remover is told the groups, best shot first. */
function simCtx() {
  const groups = {};
  for (const g of S.sim.groups) {
    groups["similar:" + g.key] = g.members.map((m) => ({ id: m.photo.id, name: m.photo.name, size: m.photo.size, realMtime: m.photo.ref.realMtime, parent: m.photo.ref.parent, file: m.photo.ref.file }));
  }
  return { groups, keptNote: "Kept: one photo of each group always stays.", keptLine: " kept, because one photo of each group always stays." };
}

function simGroupOf(id) { return S.sim.groups.find((g) => g.members.some((m) => m.photo.id === id)); }

function simPick(id, on) {
  const g = simGroupOf(id);
  if (!g) return;
  if (on) {
    if (g.members.every((m) => m.photo.id === id || S.sim.picked.has(m.photo.id))) { toast("One photo of each group always stays. Untick another one first."); renderSimilar(); return; }
    S.sim.picked.add(id);
  } else S.sim.picked.delete(id);
  renderSimilar();
  renderBar();
}

/** Picks every photo of the group but the best shot (and none ARK Cleanup may only look at). */
function simPickOthers(g) {
  S.sim.picked.delete(g.members[0].photo.id);
  for (const m of g.members.slice(1)) if (!m.photo.readonly) S.sim.picked.add(m.photo.id);
}

function openSimilar() {
  showView("similar");
  if (S.sim.status === "idle") searchSimilar();
}

function simVisible() {
  const q = S.sim.search.trim().toLowerCase();
  const list = S.sim.groups.filter((g) => !q || g.members.some((m) => m.photo.path.toLowerCase().includes(q)));
  const newest = (g) => g.members.reduce((a, m) => Math.max(a, m.photo.mtime), 0);
  if (S.sim.sort === "space") return list.slice().sort((a, b) => (b.spare - a.spare) || cmp(a.key, b.key));
  if (S.sim.sort === "newest") return list.slice().sort((a, b) => (newest(b) - newest(a)) || cmp(a.key, b.key));
  return list;   // groupSimilar already puts the most alike first
}

function renderSimilar() {
  const sim = S.sim, done = S.scan.status === "done";
  const photos = done ? livePhotos().length : 0;
  const running = sim.status === "running";
  if ($("simPct").value !== String(sim.pct)) $("simPct").value = String(sim.pct);
  $("simPctText").textContent = "Up to " + sim.pct + "% different";
  if ($("simWindow").value !== String(sim.windowMs)) $("simWindow").value = String(sim.windowMs);
  if ($("simSort").value !== sim.sort) $("simSort").value = sim.sort;
  $("simGo").textContent = running ? "Stop" : sim.status === "done" ? "Search again" : "Search photos";
  $("simGo").disabled = !running && (!done || photos < 2);
  $("simProgress").hidden = !running;
  if (running) {
    $("simBar").style.setProperty("--pct", (sim.total ? Math.round((100 * sim.done) / sim.total) : 0) + "%");
    $("simProgressText").textContent = sim.done + " of " + plural(sim.total, "photo") + (sim.current ? " · " + sim.current : "");
  }
  let status;
  if (!done) status = S.scan.status === "running" ? "Waiting for the check to finish." : "Check your folders on the overview first.";
  else if (running) status = "Looking at each photo once, on the phone. Keep ARK Cleanup open.";
  else if (sim.status === "done") status = plural(sim.total, "photo") + " compared" + (sim.failed ? "; " + plural(sim.failed, "picture") + " could not be drawn by this browser (HEIC, for one)" : "") + ". Move the slider and the groups change at once.";
  else if (sim.status === "error") status = "The search ran into a problem: " + sim.error;
  else if (photos < 2) status = "There are fewer than two photos to compare.";
  else status = "ARK Cleanup looks at each of the " + plural(photos, "photo") + " once, on the phone. A few thousand take a minute or two, and it remembers them for next time.";
  $("simStatus").textContent = status;

  const groups = sim.status === "done" ? simVisible() : [];
  $("simTools").hidden = !groups.length;
  $("svTitle").textContent = "Similar photos" + (sim.status === "done" && sim.groups.length ? " · " + human(sim.groups.reduce((a, g) => a + g.spare, 0)) : "");
  if (sim.status !== "done") { $("simGroups").innerHTML = ""; return; }
  if (!groups.length) {
    $("simGroups").innerHTML = '<div class="empty">' + (sim.groups.length ? "Nothing matches your search." :
      "No photos are within " + sim.pct + "% of each other" + (sim.windowMs ? " and taken that close together" : "") + ". Move the slider to the right to allow more difference.") + "</div>";
    return;
  }
  const shown = groups.slice(0, sim.limit);
  $("simGroups").innerHTML = shown.map(simHtml).join("") +
    (groups.length > shown.length ? '<div class="moreItems"><button class="btn small" type="button" data-act="simMore">Show ' + Math.min(SET_PAGE, groups.length - shown.length) + " more groups</button></div>" : "");
  watchThumbs($("simGroups"), lookupAny);
}

function simHtml(g) {
  const others = g.members.slice(1).filter((m) => !m.photo.readonly);
  const tiles = g.members.map((m, i) => {
    const it = simItem(m, g);
    const on = S.sim.picked.has(it.id);
    const note = S.notes.get(it.id);
    return '<div class="simTile' + (i === 0 ? " best" : "") + (on ? " on" : "") + '" data-id="' + esc(it.id) + '">' +
      '<button class="simPic" type="button" data-act="simShow" aria-label="Look at ' + esc(it.name) + '">' + thumbHtml(it) + "</button>" +
      '<label class="simPick"><input type="checkbox" data-simpick="1"' + (on ? " checked" : "") + (it.readonly ? " disabled" : "") + ' aria-label="Remove ' + esc(it.name) + '"><span>' +
      (i === 0 ? "Best shot" : m.pct + "% different") + "</span></label>" +
      '<div class="simName" title="' + esc(it.path) + '">' + esc(it.name) + "</div>" +
      '<div class="simMeta">' + human(it.size) + " · " + esc(dateText(it.mtime)) + (it.readonly ? " · look only" : "") + "</div>" +
      (note ? '<div class="err">' + esc(note) + "</div>" : "") + "</div>";
  }).join("");
  const where = Array.from(new Set(g.members.map((m) => m.photo.owner))).join(", ");
  return '<div class="card simSet" data-key="' + esc(g.key) + '">' +
    '<div class="simHead"><div class="gName"><b>' + g.members.length + " photos · " + g.alike + "% alike</b><span>" + esc(spanText(g.span)) + " · " + esc(where) + "</span></div>" +
    '<div class="gSize">' + human(g.spare) + "</div></div>" +
    '<div class="simGrid">' + tiles + "</div>" +
    (others.length ? '<div class="iActions"><button class="btn small ghost" type="button" data-act="simOthers">Select the other ' + (others.length === 1 ? "one" : others.length) + "</button></div>" : "") +
    "</div>";
}

// ------------------------------------------------------------------ what you picked

/** What the bar offers on the screen in front: the picked suggestions, every extra copy, or the picked photos. */
function barPlan() {
  if (S.view === "dups") {
    const all = dupGroups(), shown = dupVisible(all);
    const going = shown.flatMap(dupGoing);
    return { items: going, size: human(sizeOf(going)) + " extra", count: shown.length < all.length ? plural(shown.length, "group") + " shown · one copy of each stays" : "One copy of each stays",
      go: "Remove all extras", clear: false,
      ctx: { groups: S.result ? S.result.groups : {} } };
  }
  if (S.view === "similar") {
    const items = simPickedItems();
    return { items, size: human(sizeOf(items)) + " selected", count: plural(items.length, "photo") + " · best shots stay", go: "Remove", clear: true, ctx: simCtx() };
  }
  const items = selectedItems();
  return { items, size: human(sizeOf(items)) + " selected", count: plural(items.length, "item") + (items.some((it) => it.tier === 3) ? " · includes things only you can judge" : ""),
    go: "Free up space", clear: true, ctx: null };
}

function renderBar() {
  const plan = barPlan();
  $("bar").hidden = !plan.items.length || S.scan.status === "running" || !CLEAN_VIEWS.has(S.view);
  $("barSize").textContent = plan.size;
  $("barCount").textContent = plan.count;
  $("barGo").textContent = plan.go;
  $("barClear").hidden = !plan.clear;
}

const SHEET_PARTS = [["safe to clean", 1], ["easy to get back", 2], ["worth a look", 3]];

/* list: what to remove (the picked suggestions when left out)
 * ctx:  { groups, keptNote, keptLine } the groups that must keep one member, and how to say it */
function openConfirm(list, ctx) {
  const items = (list || selectedItems()).filter((it) => live(it) && !isGone(it.id));
  if (!items.length) return;
  const removable = items.filter((it) => !it.readonly);
  const lookOnly = items.length - removable.length;
  const judged = removable.filter((it) => it.tier === 3).length;
  const lookAlikes = removable.filter((it) => it.category === "similar").length;
  const judgedText = lookAlikes === judged
    ? plural(judged, "photo") + (judged === 1 ? " is a look-alike" : " are look-alikes") + " of a photo that stays. Only you can tell which shot you like."
    : plural(judged, "item") + (judged === 1 ? " comes" : " come") + " from “Worth a look”: things only you can judge.";
  const parts = SHEET_PARTS.map(([word, t]) => [word, items.filter((it) => it.tier === t)]).filter((p) => p[1].length).map((p) => human(sizeOf(p[1])) + " " + p[0]).join(", ");
  const html =
    "<h2>Free up " + human(sizeOf(items)) + "?</h2>" +
    '<p class="sub">' + plural(items.length, "item") + " · " + parts + ".</p>" +
    '<div class="choices">' +
    '<label class="choice"><input type="radio" name="mode" value="remove"' + (removable.length ? " checked" : " disabled") + "><div><b>Remove now</b><span>The space comes back at once. Android gives a web app no bin to move things to, so this cannot be undone.</span></div></label>" +
    '<label class="choice"><input type="radio" name="mode" value="list"' + (removable.length ? "" : " checked") + "><div><b>Give me a checklist instead</b><span>Nothing is removed. You get the list to work through in your Files or Gallery app, where deleted things wait in the bin for 30 days.</span></div></label>" +
    "</div>" +
    (lookOnly ? '<p class="info">' + plural(lookOnly, "item") + " came from files you picked one by one. ARK Cleanup can look at those but not remove them, so they go on a checklist.</p>" : "") +
    (judged ? '<div class="warn" id="ackBox">' + esc(judgedText) + "<label><input type=\"checkbox\" id=\"ack\"> I have looked at them and they can go</label></div>" : "") +
    '<div class="sheetActions"><button class="btn ghost" type="button" data-act="cancel">Not now</button><button class="btn primary bigBtn" type="button" data-act="go" id="shGo" data-focus>Yes, free up space</button></div>';

  const sync = () => {
    const mode = document.querySelector('input[name="mode"]:checked').value;
    const ack = $("ack");
    if ($("ackBox")) $("ackBox").hidden = mode !== "remove";
    $("shGo").textContent = mode === "remove" ? "Yes, free up space" : "Make the checklist";
    $("shGo").disabled = mode === "remove" && !!judged && !(ack && ack.checked);
  };
  openSheet(html, {
    on: {
      cancel: () => closeSheet(),
      change: sync,
      go: () => {
        const mode = document.querySelector('input[name="mode"]:checked').value;
        if (mode === "list") showChecklist(items);
        else runRemove(removable, items.filter((it) => it.readonly), ctx);
      },
    },
  });
  sync();
}

async function runRemove(removable, lookOnly, ctx) {
  const c = ctx || {};
  const asked = new Map(removable.map((it) => [it.id, it]));
  setSheet('<div class="center"><div class="spinner" aria-hidden="true"></div><h2>Freeing up space…</h2><p class="sub" id="workText">Starting…</p>' +
    '<div class="progress"><div class="progressBar exact" id="workBar"><i></i></div></div><p class="hint">Keep ARK Cleanup open until this finishes.</p></div>', { lock: true });
  const release = await keepAwake();
  let out;
  try {
    out = await removeItems(removable, c.groups || (S.result ? S.result.groups : {}), {
      keptNote: c.keptNote,
      onProgress: (done, total, it) => {
        const text = $("workText"), bar = $("workBar");
        if (text) text.textContent = (done + 1) + " of " + total + " · " + it.name;
        if (bar) bar.style.setProperty("--pct", Math.round((100 * done) / total) + "%");
      },
    });
  } catch (e) {
    release();
    setSheet("<h2>Something went wrong</h2><p class=\"sub\">" + esc(e.message || String(e)) + '</p><div class="sheetActions"><button class="btn primary" type="button" data-act="close">Close</button></div>', { on: { close: () => closeSheet() } });
    return;
  }
  release();

  const bad = [];
  for (const r of out.results) {
    const it = byId.get(r.id);
    const name = (asked.get(r.id) || it || { name: r.id }).name;
    S.selected.delete(r.id);
    S.sim.picked.delete(r.id);
    S.notes.delete(r.id);
    if (r.ok) S.gone.add(r.id);
    else { S.notes.set(r.id, r.kept ? r.error : "Not removed: " + r.error); bad.push(name + ": " + r.error); }
    if (!it) continue;
    it.note = "";
    if (r.ok) it.status = "removed";
    else if (r.kept) it.note = r.error;
    else it.status = "error: " + r.error;
  }
  if (out.removed) {
    if (S.scan.status === "done") S.scan.bytes = Math.max(0, S.scan.bytes - out.freed);
    const sampleOnly = removable.every((it) => it.rootId === SAMPLE_ID);
    if (!sampleOnly) {
      S.history.push({ at: Date.now(), freed: out.freed, count: out.removed });
      await store.set("history", S.history.slice(-200));
    }
  }
  const lines = [];
  if (out.removed) lines.push(plural(out.removed, "item") + " removed.");
  if (out.kept) lines.push(plural(out.kept, "item") + (c.keptLine || " kept, because each was the last copy of a file."));
  if (out.failed) lines.push(plural(out.failed, "item") + " could not be removed.");
  setSheet(
    '<div class="center"><div class="checkMark" aria-hidden="true">' + icon("check", 34) + "</div>" +
    "<h2>" + (out.removed ? human(out.freed) + " freed" : "Nothing was removed") + "</h2>" +
    '<p class="sub">' + esc(lines.join(" ")) + "</p>" +
    (bad.length ? '<div class="pre">' + esc(bad.join("\n")) + "</div>" : "") +
    '<div class="sheetActions center">' + (lookOnly.length ? '<button class="btn ghost" type="button" data-act="list">Checklist for the other ' + lookOnly.length + "</button>" : "") +
    '<button class="btn primary" type="button" data-act="close" data-focus>Done</button></div></div>',
    { on: { close: () => closeSheet(), list: () => showChecklist(lookOnly) } });
  if (S.sim.status === "done") regroup();
  render();
}

function showChecklist(items) {
  const text = checklist(items, human);
  setSheet(
    "<h2>Your checklist</h2>" +
    '<p class="sub">' + plural(items.length, "item") + " · " + human(sizeOf(items)) + ". Nothing was removed. Tick these off in your Files or Gallery app.</p>" +
    '<div class="pre">' + esc(text) + "</div>" +
    '<div class="sheetActions"><button class="btn ghost" type="button" data-act="close">Done</button><button class="btn ghost" type="button" data-act="copy">Copy</button><button class="btn primary" type="button" data-act="share" data-focus>Share or save</button></div>',
    {
      on: {
        close: () => closeSheet(),
        copy: async () => { try { await navigator.clipboard.writeText(text); toast("Copied."); } catch (e) { toast("Copying is not allowed here. Use Share or save."); } },
        share: async () => { const how = await giveFile("ark-cleanup-checklist.txt", text, "text/plain"); if (how === "downloaded") toast("Saved to Downloads as ark-cleanup-checklist.txt."); },
      },
    });
}

// ------------------------------------------------------------------ moving between screens

function showView(name, push) {
  S.view = name;
  $("viewHome").hidden = name !== "home";
  $("viewTier").hidden = name !== "tier";
  $("viewDups").hidden = name !== "dups";
  $("viewSimilar").hidden = name !== "similar";
  $("viewCare").hidden = name !== "care";
  $("viewAccess").hidden = name !== "access";
  const tab = CLEAN_VIEWS.has(name) ? "home" : name;
  document.querySelectorAll("#tabs button").forEach((b) => { const on = b.dataset.view === tab; b.classList.toggle("on", on); b.setAttribute("aria-current", on ? "page" : "false"); });
  const hash = name === "tier" ? "#tier-" + S.tier : name === "home" ? "" : name === "dups" ? "#duplicates" : "#" + name;
  if (push !== false && location.hash !== hash) history.pushState(null, "", location.pathname + location.search + hash);
  window.scrollTo(0, 0);
  if (name === "care" && care) care.render();
  if (name === "access" && access) access.render();
  render();
}

function openTier(t) {
  S.tier = t;
  S.search = "";
  $("search").value = "";
  S.open = new Set();
  S.limit = new Map();
  showView("tier");
  const groups = groupsFor(t);
  if (groups.length === 1) { S.open.add(groups[0].owner); renderTier(); }
}

function applyHash() {
  const m = /^#tier-([123])$/.exec(location.hash);
  if (m) { S.tier = Number(m[1]); showView("tier", false); }
  else if (location.hash === "#duplicates") showView("dups", false);
  else if (location.hash === "#similar") showView("similar", false);
  else if (location.hash === "#care") showView("care", false);
  else if (location.hash === "#access") showView("access", false);
  else showView("home", false);
}

// ------------------------------------------------------------------ taps

function wire() {
  onBack(applyHash);
  document.querySelectorAll("#tabs [data-icon]").forEach((el) => { el.innerHTML = icon(el.dataset.icon, 22); });
  $("tabs").addEventListener("click", (e) => { const b = e.target.closest("button[data-view]"); if (b) showView(b.dataset.view); });
  $("rescan").onclick = () => startScan();
  $("stopScan").onclick = stopScan;
  $("addFolder").onclick = () => addFolder();
  $("addFiles").onclick = () => $("pickFiles").click();
  $("addSample").onclick = () => addSample();
  $("pickFiles").addEventListener("change", (e) => { addFiles(e.target.files); e.target.value = ""; });

  $("heroActions").addEventListener("click", (e) => {
    const b = e.target.closest("button[data-act]");
    if (!b) return;
    const act = b.dataset.act;
    if (act === "pick") addFolder();
    else if (act === "sample") addSample();
    else if (act === "files") $("pickFiles").click();
    else if (act === "scan") startScan();
    else if (act === "reconnect") reconnectAll();
  });

  $("placeList").addEventListener("click", async (e) => {
    const b = e.target.closest("button[data-act]");
    if (!b) return;
    const root = S.roots.find((r) => r.id === b.closest(".place").dataset.root);
    if (!root) return;
    if (b.dataset.act === "remove") removeRoot(root.id);
    else if (b.dataset.act === "reconnect") { const ok = await reconnect(root); render(); toast(ok ? "“" + root.name + "” is connected again." : "Android did not allow it."); }
  });

  $("tierCards").addEventListener("click", (e) => {
    const b = e.target.closest("button[data-act]");
    if (!b) return;
    const t = Number(b.dataset.tier);
    if (b.dataset.act === "cta" && t === 1) {
      for (const it of tierItems(1)) if (!it.keep) S.selected.add(it.id);
      renderBar();
      openConfirm();
    } else openTier(t);
  });
  $("extraCards").addEventListener("click", (e) => {
    const b = e.target.closest("button[data-act]");
    if (!b) return;
    if (b.dataset.act === "duplicates") openDups();
    else if (b.dataset.act === "similar") openSimilar();
  });
  document.querySelectorAll('.back[data-act="home"]').forEach((b) => { b.onclick = () => showView("home"); });

  $("back").onclick = () => showView("home");
  $("search").oninput = (e) => { S.search = e.target.value; renderTier(); };
  $("showKept").onchange = (e) => { S.showKept = e.target.checked; renderTier(); };
  $("selAll").onclick = () => { for (const g of groupsFor(S.tier)) for (const it of g.items) if (!it.keep) S.selected.add(it.id); renderTier(); renderBar(); };
  $("selNone").onclick = () => { for (const it of tierItems(S.tier)) S.selected.delete(it.id); renderTier(); renderBar(); };
  $("barClear").onclick = () => { if (S.view === "similar") S.sim.picked.clear(); else S.selected = new Set(); render(); };
  $("barGo").onclick = () => { const plan = barPlan(); openConfirm(plan.items, plan.ctx); };

  // duplicate files
  $("dupSearch").oninput = (e) => { S.dupSearch = e.target.value; S.dupLimit = SET_PAGE; renderDups(); renderBar(); };
  $("dupKinds").addEventListener("click", (e) => { const c = e.target.closest("[data-kind]"); if (c) { S.dupKind = c.dataset.kind; S.dupLimit = SET_PAGE; renderDups(); renderBar(); } });
  $("dupGroups").addEventListener("change", (e) => {
    const r = e.target;
    if (r.type !== "radio") return;
    S.dupKeep.set(r.closest(".dupSet").dataset.key, r.value);
    renderDups();
    renderBar();
  });
  $("dupGroups").addEventListener("click", (e) => {
    const b = e.target.closest("button[data-act]");
    if (!b) return;
    if (b.dataset.act === "dupMore") { S.dupLimit += SET_PAGE; renderDups(); return; }
    const g = dupGroups().find((x) => x.key === b.closest(".dupSet").dataset.key);
    if (!g) return;
    if (b.dataset.act === "dupGo") openConfirm(dupGoing(g), { groups: S.result.groups });
    else if (b.dataset.act === "dupShow") { const k = dupKeeper(g); showItem(copyItem(k, k), { noToggle: true }); }
  });

  // similar photos
  $("simWindow").innerHTML = WINDOWS.map(([ms, label]) => '<option value="' + ms + '">' + esc(label) + "</option>").join("");
  $("simPct").addEventListener("input", (e) => { S.sim.pct = clampPct(e.target.value); $("simPctText").textContent = "Up to " + S.sim.pct + "% different"; regroupSoon(); });
  $("simWindow").onchange = (e) => { S.sim.windowMs = Number(e.target.value) || 0; saveSimOpts(); regroup(); render(); };
  $("simSort").onchange = (e) => { S.sim.sort = SORTS.includes(e.target.value) ? e.target.value : "alike"; saveSimOpts(); renderSimilar(); };
  $("simSearch").oninput = (e) => { S.sim.search = e.target.value; S.sim.limit = SET_PAGE; renderSimilar(); };
  $("simGo").onclick = () => { if (S.sim.status === "running") stopSimilar(); else searchSimilar(); };
  $("simSelOthers").onclick = () => { for (const g of simVisible()) simPickOthers(g); renderSimilar(); renderBar(); };
  $("simSelNone").onclick = () => { S.sim.picked.clear(); renderSimilar(); renderBar(); };
  $("simGroups").addEventListener("change", (e) => {
    const input = e.target;
    if (!input.dataset.simpick) return;
    simPick(input.closest(".simTile").dataset.id, input.checked);
  });
  $("simGroups").addEventListener("click", (e) => {
    const b = e.target.closest("button[data-act]");
    if (!b) return;
    if (b.dataset.act === "simMore") { S.sim.limit += SET_PAGE; renderSimilar(); return; }
    const g = S.sim.groups.find((x) => x.key === b.closest(".simSet").dataset.key);
    if (!g) return;
    if (b.dataset.act === "simOthers") { simPickOthers(g); renderSimilar(); renderBar(); }
    else if (b.dataset.act === "simShow") {
      const m = g.members.find((x) => x.photo.id === b.closest(".simTile").dataset.id);
      if (m) showItem(simItem(m, g), { isOn: (x) => S.sim.picked.has(x.id), toggle: (x) => simPick(x.id, !S.sim.picked.has(x.id)) });
    }
  });

  $("groups").addEventListener("change", (e) => {
    const input = e.target;
    if (input.type !== "checkbox") return;
    const owner = input.closest(".group").dataset.owner;
    if (input.dataset.group) {
      const g = groupsFor(S.tier).find((x) => x.owner === owner);
      if (g) for (const it of g.items) { if (it.keep) continue; if (input.checked) S.selected.add(it.id); else S.selected.delete(it.id); }
    } else {
      const id = input.closest(".item").dataset.id;
      if (input.checked) S.selected.add(id); else S.selected.delete(id);
    }
    renderTier();
    renderBar();
  });
  $("groups").addEventListener("click", (e) => {
    const btn = e.target.closest("button[data-act]");
    if (btn) {
      if (btn.dataset.act === "more") {
        const owner = btn.closest(".group").dataset.owner;
        S.limit.set(owner, (S.limit.get(owner) || PAGE) + PAGE);
        renderTier();
        return;
      }
      const it = byId.get(btn.closest(".item").dataset.id);
      if (!it) return;
      if (btn.dataset.act === "show") showItem(it);
      else if (btn.dataset.act === "keep") setKeep(it, !it.keep);
      return;
    }
    if (e.target.closest("label.switch")) return;
    const head = e.target.closest(".groupHead");
    if (head) {
      const owner = head.closest(".group").dataset.owner;
      if (S.open.has(owner)) S.open.delete(owner); else S.open.add(owner);
      renderTier();
    }
  });
  $("groups").addEventListener("keydown", (e) => {
    if ((e.key === "Enter" || e.key === " ") && e.target.classList.contains("groupHead")) { e.preventDefault(); e.target.click(); }
  });

  $("exportCsv").addEventListener("click", async (e) => {
    e.preventDefault();
    const how = await giveFile("ark-cleanup-list.csv", toCsv(S.items), "text/csv");
    if (how === "downloaded") toast("Saved to Downloads as ark-cleanup-list.csv.");
  });

  window.addEventListener("beforeinstallprompt", (e) => { e.preventDefault(); S.installEvent = e; if (access) access.render(); });
  window.addEventListener("appinstalled", () => { S.installEvent = null; if (access) access.render(); toast("ARK Cleanup is on your home screen."); });
  document.addEventListener("visibilitychange", async () => {
    if (document.visibilityState !== "visible" || S.scan.status === "running") return;
    let changed = false;
    for (const r of S.roots) { const st = await permissionOf(r); if (st !== r.state) { r.state = st; changed = true; } }
    if (changed) render();
  });
}

function registerWorker() {
  if (!("serviceWorker" in navigator)) return;
  navigator.serviceWorker.register("sw.js").then((reg) => {
    reg.addEventListener("updatefound", () => {
      const fresh = reg.installing;
      if (!fresh) return;
      fresh.addEventListener("statechange", () => {
        if (fresh.state === "installed" && navigator.serviceWorker.controller) toast("A newer ARK Cleanup is ready. Close it and open it again to switch.", 8000);
      });
    });
  }).catch(() => { /* still works online without it */ });
}

// ------------------------------------------------------------------ start

async function boot() {
  wire();
  renderMoreWays();
  S.keep = new Set(await store.get("keep", []));
  S.history = (await store.get("history", [])) || [];
  S.last = await store.get("last", null);
  const so = await store.get("similarOpts", null);
  if (so) {
    S.sim.pct = clampPct(so.pct);
    S.sim.windowMs = WINDOWS.some((w) => w[0] === so.windowMs) ? so.windowMs : 0;
    S.sim.sort = SORTS.includes(so.sort) ? so.sort : "alike";
  }
  S.device = await deviceName(window);
  await loadRoots();

  care = initCare({ device: () => S.device });
  access = initAccess({
    folderState: () => (S.roots.some((r) => r.kind === "folder" && r.state === "granted") ? "granted" : S.roots.some((r) => r.kind === "folder") ? "prompt" : "prompt"),
    addFolder,
    registration: () => navigator.serviceWorker.ready,
    openTool: async (id) => { showView("care"); care.open(id); },
    install: {
      available: () => !!S.installEvent,
      prompt: async () => { const ev = S.installEvent; if (!ev) return false; S.installEvent = null; ev.prompt(); const choice = await ev.userChoice; return choice && choice.outcome === "accepted"; },
    },
  });

  applyHash();
  registerWorker();
  const wants = new URLSearchParams(location.search).get("do");
  if (wants === "scan" && S.roots.some((r) => r.state === "granted")) startScan();
  window.__arkCleanup = { state: S, version: VERSION };   // for the end-to-end test and for poking around in DevTools
}

boot().catch((e) => {
  $("heroTitle").textContent = "ARK Cleanup could not start";
  $("heroSub").textContent = e.message || String(e);
});
