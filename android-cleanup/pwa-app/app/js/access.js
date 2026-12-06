/* ARK Cleanup for Android: every kind of device access a web app can ask for.
 *
 * One entry per capability: what it is, why ARK Cleanup would want it (in plain words, tied to a
 * feature), whether this browser offers it, what the person has decided so far, and how to ask.
 * Everything is feature-detected: a phone or browser without NFC, USB or a light sensor simply
 * shows "not offered here". Nothing is requested until the person taps.
 *
 * Every function takes `w`, a window-like object, so the tests can pass a fake one.
 *
 * States:  granted      the person said yes
 *          denied       the person (or a setting) said no
 *          prompt       not asked yet
 *          ready        works without asking (vibration, keeping the screen on, ...)
 *          each         Android shows its own picker every time; nothing is remembered
 *          unsupported  this browser or phone does not offer it
 *          unknown      offered, but the browser will not say what was decided
 */

export const STATE_TEXT = Object.freeze({
  granted: "Allowed", denied: "Blocked", prompt: "Not asked yet", ready: "No permission needed",
  each: "Asks each time", unsupported: "Not offered here", unknown: "Unknown",
});

export const GROUPS = Object.freeze([
  { id: "clean", title: "For cleaning", sub: "What finding and removing files needs." },
  { id: "care", title: "For the care tools", sub: "Speaker clean, screen wipe, clipboard and contacts." },
  { id: "check", title: "For the device check-up", sub: "Sensors and radios, so each part of the phone can be tested." },
]);

async function query(w, descriptor) {
  try {
    if (!w.navigator.permissions || !w.navigator.permissions.query) return null;
    return (await w.navigator.permissions.query(descriptor)).state;
  } catch (e) {
    return null;   // this browser does not know that permission name
  }
}

const deniedBy = (e) => e && (e.name === "NotAllowedError" || e.name === "SecurityError" || e.name === "PermissionDeniedError");
const cancelled = (e) => e && (e.name === "NotFoundError" || e.name === "AbortError");

function stopStream(stream) {
  try { stream.getTracks().forEach((t) => t.stop()); } catch (e) { /* already stopped */ }
}

/** Start a sensor from the Generic Sensor API and wait for one reading. */
function trySensor(w, ctor, ms) {
  return new Promise((resolve) => {
    let sensor;
    let settled = false;
    const done = (r) => { if (settled) return; settled = true; try { sensor && sensor.stop(); } catch (e) { /* not started */ } resolve(r); };
    try { sensor = new w[ctor]({ frequency: 5 }); }
    catch (e) { return done({ state: deniedBy(e) ? "denied" : "unsupported", detail: e.message }); }
    sensor.onreading = () => done({ state: "granted", detail: "Sensor answered" });
    sensor.onerror = (ev) => {
      const err = ev.error || {};
      done({ state: deniedBy(err) ? "denied" : "unsupported", detail: err.name === "NotReadableError" ? "This phone has no such sensor" : err.message || "" });
    };
    try { sensor.start(); } catch (e) { return done({ state: "unsupported", detail: e.message }); }
    w.setTimeout(() => done({ state: "unknown", detail: "No reading arrived" }), ms || 2000);
  });
}

/** Wait for one event that proves a sensor is delivering data. */
function tryEvent(w, type, good, ms) {
  return new Promise((resolve) => {
    let settled = false;
    const finish = (r) => { if (settled) return; settled = true; w.removeEventListener(type, on); resolve(r); };
    const on = (ev) => { if (good(ev)) finish({ state: "granted", detail: "Sensor answered" }); };
    w.addEventListener(type, on);
    w.setTimeout(() => finish({ state: "unknown", detail: "No reading arrived. A phone lying still on a desk may not report any." }), ms || 2000);
  });
}

async function chooser(run, describe) {
  try {
    const picked = await run();
    return { state: "granted", detail: describe(picked) };
  } catch (e) {
    if (cancelled(e)) return { state: "prompt", detail: "Nothing was chosen" };
    if (deniedBy(e)) return { state: "denied", detail: e.message };
    return { state: "unknown", detail: e.message };
  }
}

/**
 * The catalogue. `ctx` is supplied by the app for the two entries that belong to it:
 *   ctx.folderState()  -> state of the granted folders
 *   ctx.addFolder()    -> opens the folder picker
 *   ctx.registration() -> the service worker registration (for background reminders)
 */
export const CAPS = Object.freeze([
  // ------------------------------------------------------------ for cleaning
  { id: "folders", group: "clean", icon: "folder", title: "Files and folders", ask: "Choose a folder",
    why: "Lets ARK Cleanup look inside the folders you choose and remove what you pick. This is the one it cannot work without.",
    supported: (w) => typeof w.showDirectoryPicker === "function",
    state: async (w, ctx) => (ctx && ctx.folderState ? ctx.folderState() : "prompt"),
    request: async (w, ctx) => { const added = ctx && ctx.addFolder ? await ctx.addFolder() : null; return { state: added ? "granted" : "prompt", detail: added ? "Added “" + added + "”" : "No folder chosen" }; } },

  { id: "persist", group: "clean", icon: "pin", title: "Keep ARK Cleanup's notes", ask: "Keep them",
    why: "Your folder list and the items you chose to hide stay on the phone even when Android is short of space.",
    supported: (w) => !!(w.navigator.storage && w.navigator.storage.persist),
    state: async (w) => ((await w.navigator.storage.persisted()) ? "granted" : "prompt"),
    request: async (w) => {
      const ok = await w.navigator.storage.persist();
      return { state: ok ? "granted" : "prompt", detail: ok ? "" : "Chrome decides this one by itself. Installing ARK Cleanup on the home screen usually settles it." };
    } },

  { id: "notifications", group: "clean", icon: "bell", title: "Notifications", ask: "Allow",
    why: "A note when a long check finishes while you are in another app, and a nudge when it has been a month.",
    supported: (w) => typeof w.Notification === "function",
    state: async (w) => (w.Notification.permission === "default" ? "prompt" : w.Notification.permission),
    request: async (w) => { const p = await w.Notification.requestPermission(); return { state: p === "default" ? "prompt" : p }; } },

  { id: "background", group: "clean", icon: "clock", title: "Monthly reminder in the background", ask: "Turn on",
    why: "Lets the phone wake ARK Cleanup now and then, only to check whether a month has passed since the last clean.",
    supported: (w) => !!(w.navigator.serviceWorker && w.PeriodicSyncManager),
    state: async (w) => {
      const q = await query(w, { name: "periodic-background-sync" });
      // Chrome answers "denied" for any site that is not installed. That is not the person's choice, so it is not "Blocked".
      const installed = !!(w.matchMedia && w.matchMedia("(display-mode: standalone)").matches);
      return q === "denied" && !installed ? "prompt" : q || "unknown";
    },
    request: async (w, ctx) => {
      try {
        const reg = ctx && ctx.registration ? await ctx.registration() : await w.navigator.serviceWorker.ready;
        await reg.periodicSync.register("ark-cleanup-nudge", { minInterval: 24 * 60 * 60 * 1000 });
        return { state: "granted", detail: "Android picks the moment, about once a day at most." };
      } catch (e) {
        return { state: "denied", detail: "Android only allows this for an installed app. Install ARK Cleanup on the home screen first." };
      }
    } },

  { id: "wakelock", group: "clean", icon: "sun", title: "Keep the screen on", ask: "Try it",
    why: "A long check or a speaker clean should not stop because the screen went dark.",
    supported: (w) => !!(w.navigator.wakeLock && w.navigator.wakeLock.request),
    state: async () => "ready",
    request: async (w) => {
      try { const lock = await w.navigator.wakeLock.request("screen"); await lock.release(); return { state: "ready", detail: "Works" }; }
      catch (e) { return { state: "denied", detail: "Battery saver is probably on." }; }
    } },

  // ------------------------------------------------------------ for the care tools
  { id: "vibration", group: "care", icon: "vibrate", title: "Vibration", ask: "Try it",
    why: "Shakes water and dust loose during a speaker clean, and tests the vibration motor.",
    supported: (w) => typeof w.navigator.vibrate === "function",
    state: async () => "ready",
    request: async (w) => ({ state: "ready", detail: w.navigator.vibrate(120) ? "Buzzed once" : "The phone refused: check that touch vibration is on." }) },

  { id: "microphone", group: "care", icon: "mic", title: "Microphone", ask: "Allow",
    why: "Listens for the test tone to tell you whether the speaker and the microphone both work. Nothing is recorded or kept.",
    supported: (w) => !!(w.navigator.mediaDevices && w.navigator.mediaDevices.getUserMedia),
    state: async (w) => (await query(w, { name: "microphone" })) || "unknown",
    request: async (w) => {
      try { stopStream(await w.navigator.mediaDevices.getUserMedia({ audio: true })); return { state: "granted" }; }
      catch (e) { return { state: deniedBy(e) ? "denied" : "unsupported", detail: deniedBy(e) ? "" : "No microphone answered" }; }
    } },

  { id: "camera", group: "care", icon: "camera", title: "Camera and torch", ask: "Allow",
    why: "Shows a live preview so you can spot a smudged lens, tests both cameras and switches the torch. Nothing is recorded or kept.",
    supported: (w) => !!(w.navigator.mediaDevices && w.navigator.mediaDevices.getUserMedia),
    state: async (w) => (await query(w, { name: "camera" })) || "unknown",
    request: async (w) => {
      try { stopStream(await w.navigator.mediaDevices.getUserMedia({ video: { facingMode: "environment" } })); return { state: "granted" }; }
      catch (e) { return { state: deniedBy(e) ? "denied" : "unsupported", detail: deniedBy(e) ? "" : "No camera answered" }; }
    } },

  { id: "clipboard", group: "care", icon: "clipboard", title: "Clipboard", ask: "Allow",
    why: "Lets ARK Cleanup tell you whether something is still sitting on the clipboard, such as a copied password, before you wipe it.",
    supported: (w) => !!(w.navigator.clipboard && w.navigator.clipboard.readText),
    state: async (w) => (await query(w, { name: "clipboard-read" })) || "unknown",
    request: async (w) => {
      try { await w.navigator.clipboard.readText(); return { state: "granted" }; }
      catch (e) { return { state: deniedBy(e) ? "denied" : "unknown", detail: deniedBy(e) ? "" : e.message }; }
    } },

  { id: "contacts", group: "care", icon: "people", title: "Contacts", ask: "Open the tool", tool: "contacts",
    why: "Android shows its own contact picker and hands over only the people you tick, so ARK Cleanup can find the ones saved twice.",
    supported: (w) => !!(w.navigator.contacts && w.navigator.contacts.select),
    state: async () => "each",
    request: async () => ({ state: "each" }) },

  { id: "fullscreen", group: "care", icon: "screen", title: "Full screen", ask: "",
    why: "The screen wipe and the pixel check fill the whole display.",
    supported: (w) => !!(w.document && w.document.documentElement && w.document.documentElement.requestFullscreen),
    state: async () => "ready",
    request: async () => ({ state: "ready" }) },

  // ------------------------------------------------------------ for the device check-up
  { id: "location", group: "check", icon: "pinmap", title: "Location (GPS)", ask: "Allow",
    why: "Checks that the phone can get a position fix and how accurate it is. The position is shown to you and never stored.",
    supported: (w) => !!w.navigator.geolocation,
    state: async (w) => (await query(w, { name: "geolocation" })) || "unknown",
    request: (w) => new Promise((resolve) => {
      w.navigator.geolocation.getCurrentPosition(
        (pos) => resolve({ state: "granted", detail: "Fix within about " + Math.round(pos.coords.accuracy) + " m" }),
        (err) => resolve(err.code === 1 ? { state: "denied" } : { state: "granted", detail: "Allowed, but no fix yet. Try near a window." }),
        { enableHighAccuracy: true, timeout: 15000, maximumAge: 0 });
    }) },

  { id: "motion", group: "check", icon: "move", title: "Motion sensors", ask: "Test",
    why: "Reads the accelerometer and gyroscope to check that tilt and rotation are sensed.",
    supported: (w) => typeof w.Accelerometer === "function" || typeof w.DeviceMotionEvent === "function",
    state: async (w) => (await query(w, { name: "accelerometer" })) || "unknown",
    request: async (w) => {
      if (w.DeviceMotionEvent && typeof w.DeviceMotionEvent.requestPermission === "function") {
        try { if ((await w.DeviceMotionEvent.requestPermission()) !== "granted") return { state: "denied" }; } catch (e) { return { state: "denied" }; }
      }
      if (typeof w.Accelerometer === "function") return trySensor(w, "Accelerometer");
      return tryEvent(w, "devicemotion", (ev) => !!(ev.accelerationIncludingGravity && ev.accelerationIncludingGravity.x != null));
    } },

  { id: "compass", group: "check", icon: "compass", title: "Compass", ask: "Test",
    why: "Reads the magnetometer to check that the phone knows which way it is facing.",
    supported: (w) => typeof w.Magnetometer === "function" || typeof w.AbsoluteOrientationSensor === "function" || "ondeviceorientationabsolute" in w,
    state: async (w) => (await query(w, { name: "magnetometer" })) || "unknown",
    request: async (w) => {
      if (typeof w.AbsoluteOrientationSensor === "function") return trySensor(w, "AbsoluteOrientationSensor");
      if (typeof w.Magnetometer === "function") return trySensor(w, "Magnetometer");
      return tryEvent(w, "deviceorientationabsolute", (ev) => ev.alpha != null);
    } },

  { id: "light", group: "check", icon: "bulb", title: "Light sensor", ask: "Test",
    why: "Reads the sensor that sets automatic brightness, to check it is not blocked by dirt.",
    supported: (w) => typeof w.AmbientLightSensor === "function",
    state: async (w) => (await query(w, { name: "ambient-light-sensor" })) || "unknown",
    request: (w) => trySensor(w, "AmbientLightSensor") },

  { id: "bluetooth", group: "check", icon: "bluetooth", title: "Bluetooth", ask: "Find a device",
    why: "Checks that the Bluetooth radio can see nearby devices. Android shows the list; ARK Cleanup learns only the one you tap.",
    supported: (w) => !!(w.navigator.bluetooth && w.navigator.bluetooth.requestDevice),
    state: async (w) => {
      try { if (w.navigator.bluetooth.getAvailability && !(await w.navigator.bluetooth.getAvailability())) return "denied"; } catch (e) { /* cannot tell */ }
      return "each";
    },
    request: (w) => chooser(() => w.navigator.bluetooth.requestDevice({ acceptAllDevices: true }), (d) => "Saw “" + (d.name || "an unnamed device") + "”") },

  { id: "nfc", group: "check", icon: "nfc", title: "NFC", ask: "Scan a tag",
    why: "Checks that the NFC reader works by reading a tag or a contactless card held to the back of the phone.",
    supported: (w) => typeof w.NDEFReader === "function",
    state: async (w) => (await query(w, { name: "nfc" })) || "unknown",
    request: async (w) => {
      const stop = new w.AbortController();
      try {
        await new w.NDEFReader().scan({ signal: stop.signal });
        w.setTimeout(() => stop.abort(), 200);
        return { state: "granted", detail: "The reader is on" };
      } catch (e) {
        return { state: deniedBy(e) ? "denied" : "unsupported", detail: deniedBy(e) ? "" : "NFC is switched off or missing" };
      }
    } },

  { id: "usb", group: "check", icon: "usb", title: "USB devices", ask: "Choose a device",
    why: "Checks the USB port by listing what is plugged in, such as a memory stick or a card reader.",
    supported: (w) => !!(w.navigator.usb && w.navigator.usb.requestDevice),
    state: async (w) => { try { return (await w.navigator.usb.getDevices()).length ? "granted" : "each"; } catch (e) { return "each"; } },
    request: (w) => chooser(() => w.navigator.usb.requestDevice({ filters: [] }), (d) => "Saw “" + (d.productName || "a USB device") + "”") },

  { id: "serial", group: "check", icon: "plug", title: "Serial devices", ask: "Choose a port",
    why: "Checks wired or Bluetooth serial accessories such as a GPS receiver or a diagnostics adapter.",
    supported: (w) => !!(w.navigator.serial && w.navigator.serial.requestPort),
    state: async (w) => { try { return (await w.navigator.serial.getPorts()).length ? "granted" : "each"; } catch (e) { return "each"; } },
    request: (w) => chooser(() => w.navigator.serial.requestPort(), () => "Port chosen") },

  { id: "hid", group: "check", icon: "plug", title: "Keyboards and controllers", ask: "Choose a device",
    why: "Checks game controllers and other input accessories connected to the phone.",
    supported: (w) => !!(w.navigator.hid && w.navigator.hid.requestDevice),
    state: async (w) => { try { return (await w.navigator.hid.getDevices()).length ? "granted" : "each"; } catch (e) { return "each"; } },
    request: (w) => chooser(() => w.navigator.hid.requestDevice({ filters: [] }), (list) => (list && list.length ? "Saw “" + (list[0].productName || "a device") + "”" : "Nothing was chosen")) },

  { id: "midi", group: "check", icon: "music", title: "MIDI instruments", ask: "Allow",
    why: "Checks a keyboard or other instrument connected over USB or Bluetooth.",
    supported: (w) => typeof w.navigator.requestMIDIAccess === "function",
    state: async (w) => (await query(w, { name: "midi" })) || "unknown",
    request: async (w) => {
      try { const access = await w.navigator.requestMIDIAccess(); return { state: "granted", detail: access.inputs.size + " input(s) connected" }; }
      catch (e) { return { state: deniedBy(e) ? "denied" : "unsupported", detail: "" }; }
    } },

  { id: "idle", group: "check", icon: "moon", title: "Idle detection", ask: "Allow",
    why: "Lets a long check notice when you have put the phone down, so it can carry on without the screen staying bright.",
    supported: (w) => typeof w.IdleDetector === "function",
    state: async (w) => (await query(w, { name: "idle-detection" })) || "unknown",
    request: async (w) => { try { return { state: await w.IdleDetector.requestPermission() }; } catch (e) { return { state: "denied" }; } } },

  { id: "biometric", group: "check", icon: "finger", title: "Fingerprint or face unlock", ask: "",
    why: "Only checks whether the phone has a working fingerprint or face sensor. ARK Cleanup never reads it.",
    supported: (w) => !!(w.PublicKeyCredential && w.PublicKeyCredential.isUserVerifyingPlatformAuthenticatorAvailable),
    state: async (w) => { try { return (await w.PublicKeyCredential.isUserVerifyingPlatformAuthenticatorAvailable()) ? "ready" : "unsupported"; } catch (e) { return "unknown"; } },
    request: async () => ({ state: "ready" }) },

  { id: "screenshare", group: "check", icon: "cast", title: "Screen capture", ask: "Allow",
    why: "Would let ARK Cleanup look at the screen to spot dead pixels by itself. Chrome on Android does not offer it, so the pixel check is done by eye.",
    supported: (w) => !!(w.navigator.mediaDevices && w.navigator.mediaDevices.getDisplayMedia),
    state: async (w) => (await query(w, { name: "display-capture" })) || "each",
    request: async (w) => {
      try { stopStream(await w.navigator.mediaDevices.getDisplayMedia({ video: true })); return { state: "each", detail: "Capture worked" }; }
      catch (e) { return { state: deniedBy(e) ? "prompt" : "unsupported", detail: deniedBy(e) ? "Nothing was shared" : e.message }; }
    } },
]);

export function capById(id) { return CAPS.find((c) => c.id === id) || null; }

/** Where a capability stands right now. Never throws. */
export async function stateOf(cap, w, ctx) {
  try {
    if (!cap.supported(w)) return "unsupported";
    return (await cap.state(w, ctx)) || "unknown";
  } catch (e) {
    return "unknown";
  }
}

export async function statesOf(w, ctx) {
  const out = {};
  for (const cap of CAPS) out[cap.id] = await stateOf(cap, w, ctx);
  return out;
}

/**
 * Ask for one capability. Must be called from a tap. Returns {state, detail}: the state is what the
 * browser reports afterwards when it will say, otherwise what the request itself showed.
 */
export async function requestCap(cap, w, ctx) {
  if (!cap.supported(w)) return { state: "unsupported", detail: "" };
  let res;
  try { res = (await cap.request(w, ctx)) || { state: "unknown" }; }
  catch (e) { res = { state: deniedBy(e) ? "denied" : "unknown", detail: (e && e.message) || "" }; }
  const after = await stateOf(cap, w, ctx);
  let state = after;
  // "ready", "each" and "unknown" say nothing about this attempt, so the attempt itself decides.
  if (after === "ready" || after === "each" || after === "unknown") state = res.state || after;
  // "Only this time" grants work now even though the browser still reports "ask".
  else if (after === "prompt" && res.state === "granted") state = "granted";
  return { state, detail: res.detail || "" };
}

/** A capability is worth walking through in "allow everything" when asking can still change something. */
export function askable(cap, state) {
  if (!cap.ask || cap.tool) return false;
  return state === "prompt" || state === "unknown" || state === "each";
}

export function summary(states) {
  const count = { granted: 0, ready: 0, denied: 0, prompt: 0, each: 0, unsupported: 0, unknown: 0 };
  for (const id of Object.keys(states)) count[states[id]] = (count[states[id]] || 0) + 1;
  return count;
}
