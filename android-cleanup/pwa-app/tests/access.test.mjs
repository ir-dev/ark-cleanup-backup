import test from "node:test";
import assert from "node:assert/strict";
import { CAPS, GROUPS, STATE_TEXT, capById, stateOf, statesOf, requestCap, askable, summary } from "../app/js/access.js";

/** A window with nothing in it: what an old or locked-down browser looks like. */
const bare = () => ({ navigator: {}, document: {}, setTimeout, clearTimeout, addEventListener() {}, removeEventListener() {} });

function err(name) { const e = new Error(name); e.name = name; return e; }

/** A window where permissions can be queried and the given ones are in the given state. */
function withPermissions(states, extra) {
  const w = bare();
  w.navigator.permissions = { query: async (d) => { if (!(d.name in states)) throw new TypeError("unknown permission"); return { state: states[d.name] }; } };
  Object.assign(w.navigator, extra || {});
  return w;
}

test("the catalogue is complete and well-formed", () => {
  const ids = CAPS.map((c) => c.id);
  assert.equal(new Set(ids).size, ids.length, "ids are unique");
  for (const c of CAPS) {
    assert.ok(GROUPS.some((g) => g.id === c.group), c.id + " has a known group");
    assert.ok(c.title && c.icon, c.id);
    assert.ok(c.why.length > 30, c.id + " explains why in a full sentence");
    for (const fn of ["supported", "state", "request"]) assert.equal(typeof c[fn], "function", c.id + "." + fn);
  }
  // Everything a web page can ask a phone for. Dropping one should be a deliberate act.
  for (const id of ["folders", "persist", "notifications", "background", "wakelock", "vibration", "microphone", "camera", "clipboard", "contacts",
    "fullscreen", "location", "motion", "compass", "light", "bluetooth", "nfc", "usb", "serial", "hid", "midi", "idle", "biometric", "screenshare"]) {
    assert.ok(capById(id), "missing capability: " + id);
  }
  for (const s of ["granted", "denied", "prompt", "ready", "each", "unsupported", "unknown"]) assert.ok(STATE_TEXT[s], s);
});

test("a browser that offers nothing gets 'not offered here' everywhere, and nothing throws", async () => {
  const states = await statesOf(bare(), {});
  for (const c of CAPS) assert.equal(states[c.id], "unsupported", c.id);
  const res = await requestCap(capById("camera"), bare(), {});
  assert.equal(res.state, "unsupported");
  assert.equal(summary(states).unsupported, CAPS.length);
});

test("states come from the browser's own answers", async () => {
  const w = withPermissions({ camera: "granted", microphone: "denied", geolocation: "prompt" },
    { mediaDevices: { getUserMedia: async () => ({ getTracks: () => [] }) }, geolocation: {} });
  assert.equal(await stateOf(capById("camera"), w), "granted");
  assert.equal(await stateOf(capById("microphone"), w), "denied");
  assert.equal(await stateOf(capById("location"), w), "prompt");
});

test("a permission name the browser does not know reads as unknown, not as an error", async () => {
  const w = withPermissions({}, { clipboard: { readText: async () => "" } });
  assert.equal(await stateOf(capById("clipboard"), w), "unknown");
});

test("folders report what the app says about them", async () => {
  const w = bare();
  w.showDirectoryPicker = async () => ({});
  assert.equal(await stateOf(capById("folders"), w, { folderState: () => "granted" }), "granted");
  assert.equal(await stateOf(capById("folders"), w, { folderState: () => "prompt" }), "prompt");
  const added = await requestCap(capById("folders"), w, { folderState: () => "granted", addFolder: async () => "DCIM" });
  assert.deepEqual(added, { state: "granted", detail: "Added “DCIM”" });
  const none = await requestCap(capById("folders"), w, { folderState: () => "prompt", addFolder: async () => null });
  assert.equal(none.state, "prompt");
});

test("asking for the camera: allowed, blocked, dismissed", async () => {
  let stopped = 0;
  const stream = { getTracks: () => [{ stop: () => { stopped++; } }] };
  const ok = withPermissions({ camera: "granted" }, { mediaDevices: { getUserMedia: async () => stream } });
  assert.equal((await requestCap(capById("camera"), ok)).state, "granted");
  assert.equal(stopped, 1, "the camera is switched off again straight after asking");

  const blocked = withPermissions({ camera: "denied" }, { mediaDevices: { getUserMedia: async () => { throw err("NotAllowedError"); } } });
  assert.equal((await requestCap(capById("camera"), blocked)).state, "denied");

  // Dismissing the prompt throws the same error as blocking, but the browser still says "ask".
  const dismissed = withPermissions({ camera: "prompt" }, { mediaDevices: { getUserMedia: async () => { throw err("NotAllowedError"); } } });
  assert.equal((await requestCap(capById("camera"), dismissed)).state, "prompt");
});

test("an 'only this time' grant counts as allowed even though the browser still says ask", async () => {
  const w = withPermissions({ microphone: "prompt" }, { mediaDevices: { getUserMedia: async () => ({ getTracks: () => [] }) } });
  assert.equal((await requestCap(capById("microphone"), w)).state, "granted");
});

test("notifications map the browser's 'default' to 'not asked yet'", async () => {
  const w = bare();
  w.Notification = function () {};
  w.Notification.permission = "default";
  w.Notification.requestPermission = async () => { w.Notification.permission = "granted"; return "granted"; };
  assert.equal(await stateOf(capById("notifications"), w), "prompt");
  assert.equal((await requestCap(capById("notifications"), w)).state, "granted");
});

test("keeping the screen on needs no permission, but a refusal is still reported", async () => {
  const good = bare();
  let released = 0;
  good.navigator.wakeLock = { request: async () => ({ release: async () => { released++; } }) };
  assert.equal(await stateOf(capById("wakelock"), good), "ready");
  assert.equal((await requestCap(capById("wakelock"), good)).state, "ready");
  assert.equal(released, 1, "the test lock is let go");

  const saver = bare();
  saver.navigator.wakeLock = { request: async () => { throw err("NotAllowedError"); } };
  const res = await requestCap(capById("wakelock"), saver);
  assert.equal(res.state, "denied");
  assert.match(res.detail, /Battery saver/);
});

test("choosers: picking a device is a grant, backing out is not a block", async () => {
  const pick = bare();
  pick.navigator.bluetooth = { getAvailability: async () => true, requestDevice: async () => ({ name: "JBL Go" }) };
  assert.equal(await stateOf(capById("bluetooth"), pick), "each");
  assert.deepEqual(await requestCap(capById("bluetooth"), pick), { state: "granted", detail: "Saw “JBL Go”" });

  const cancel = bare();
  cancel.navigator.usb = { getDevices: async () => [], requestDevice: async () => { throw err("NotFoundError"); } };
  assert.deepEqual(await requestCap(capById("usb"), cancel), { state: "prompt", detail: "Nothing was chosen" });

  const off = bare();
  off.navigator.bluetooth = { getAvailability: async () => false, requestDevice: async () => ({}) };
  assert.equal(await stateOf(capById("bluetooth"), off), "denied", "a radio that is switched off cannot be used");

  const remembered = bare();
  remembered.navigator.usb = { getDevices: async () => [{ productName: "Card reader" }], requestDevice: async () => ({}) };
  assert.equal(await stateOf(capById("usb"), remembered), "granted");
});

test("the background reminder: 'denied' before installing means 'not yet', after installing it means blocked", async () => {
  const notInstalled = withPermissions({ "periodic-background-sync": "denied" }, { serviceWorker: {} });
  notInstalled.PeriodicSyncManager = function () {};
  notInstalled.matchMedia = () => ({ matches: false });
  assert.equal(await stateOf(capById("background"), notInstalled), "prompt");
  const res = await requestCap(capById("background"), notInstalled, { registration: async () => ({ periodicSync: { register: async () => { throw err("NotAllowedError"); } } }) });
  assert.equal(res.state, "prompt");
  assert.match(res.detail, /Install ARK Cleanup/);

  const installed = withPermissions({ "periodic-background-sync": "denied" }, { serviceWorker: {} });
  installed.PeriodicSyncManager = function () {};
  installed.matchMedia = () => ({ matches: true });
  assert.equal(await stateOf(capById("background"), installed), "denied");

  const allowed = withPermissions({ "periodic-background-sync": "granted" }, { serviceWorker: {} });
  allowed.PeriodicSyncManager = function () {};
  let tag = "";
  const ok = await requestCap(capById("background"), allowed, { registration: async () => ({ periodicSync: { register: async (t) => { tag = t; } } }) });
  assert.equal(ok.state, "granted");
  assert.equal(tag, "ark-cleanup-nudge", "the tag sw.js listens for");
});

test("location: a fix reports its accuracy; a refusal is a block; no signal is not a block", async () => {
  const fix = withPermissions({ geolocation: "granted" }, { geolocation: { getCurrentPosition: (ok) => ok({ coords: { accuracy: 11.6 } }) } });
  assert.deepEqual(await requestCap(capById("location"), fix), { state: "granted", detail: "Fix within about 12 m" });
  const refused = withPermissions({ geolocation: "denied" }, { geolocation: { getCurrentPosition: (ok, no) => no({ code: 1 }) } });
  assert.equal((await requestCap(capById("location"), refused)).state, "denied");
  const indoors = withPermissions({ geolocation: "granted" }, { geolocation: { getCurrentPosition: (ok, no) => no({ code: 3 }) } });
  assert.equal((await requestCap(capById("location"), indoors)).state, "granted");
});

test("motion sensors: a reading is a grant; a phone without the sensor says so", async () => {
  const w = withPermissions({ accelerometer: "granted" });
  w.Accelerometer = class { start() { setTimeout(() => this.onreading(), 5); } stop() {} };
  assert.equal((await requestCap(capById("motion"), w)).state, "granted");

  const none = withPermissions({});
  none.Accelerometer = class { start() { setTimeout(() => this.onerror({ error: err("NotReadableError") }), 5); } stop() {} };
  const res = await requestCap(capById("motion"), none);
  assert.equal(res.state, "unsupported");
  assert.match(res.detail, /no such sensor/);
});

test("a request that throws something unexpected never escapes", async () => {
  const w = bare();
  w.IdleDetector = function () {};
  w.IdleDetector.requestPermission = async () => { throw new Error("boom"); };
  assert.equal((await requestCap(capById("idle"), w)).state, "denied");
});

test("the walkthrough only includes what asking can still change", () => {
  const cam = capById("camera");
  assert.equal(askable(cam, "prompt"), true);
  assert.equal(askable(cam, "unknown"), true);
  assert.equal(askable(cam, "granted"), false);
  assert.equal(askable(cam, "denied"), false, "a blocked permission cannot be asked again; the phone's settings decide");
  assert.equal(askable(cam, "unsupported"), false);
  assert.equal(askable(capById("bluetooth"), "each"), true);
  assert.equal(askable(capById("contacts"), "each"), false, "the contact picker belongs to its tool, not to a permission");
  assert.equal(askable(capById("fullscreen"), "ready"), false);
  assert.equal(askable(capById("wakelock"), "ready"), false);
});

test("summary counts every state", () => {
  assert.deepEqual(summary({ a: "granted", b: "granted", c: "denied", d: "unsupported", e: "ready" }),
    { granted: 2, ready: 1, denied: 1, prompt: 0, each: 0, unsupported: 1, unknown: 0 });
});
