/* ARK Cleanup for Android: the Care screen.
 *
 * Tools that look after the phone itself rather than its files, each using a piece of hardware:
 *   speaker clean      speaker + vibration motor + screen stays on
 *   screen wipe        full screen, touch locked, so the glass can be wiped
 *   pixel check        full screen colours to spot dead or stuck pixels
 *   clipboard wipe     overwrites whatever was copied last
 *   duplicate contacts Android's own contact picker
 * and a check-up that reads what the phone reports about itself and tests each part.
 */
import { human, esc, plural } from "./format.js";
import { $, icon, toast, openSheet, setSheet, closeSheet, openStage, closeStage, keepAwake } from "./ui.js";
import { findDuplicateContacts, maskNumber, startSpeakerClean, SPEAKER_SECONDS, beep, openMicrophone, measureRefreshRate } from "./care.js";

const has = {
  audio: () => !!(window.AudioContext || window.webkitAudioContext),
  vibrate: () => typeof navigator.vibrate === "function",
  media: () => !!(navigator.mediaDevices && navigator.mediaDevices.getUserMedia),
  contacts: () => !!(navigator.contacts && navigator.contacts.select),
  clipboard: () => !!(navigator.clipboard && navigator.clipboard.writeText),
};

const TOOLS = [
  { id: "speaker", icon: "speaker", title: "Speaker clean", text: "A low tone and vibration shake water and dust out of the speaker grille.", actions: [["speaker", "Start", "primary"]], ok: has.audio },
  { id: "wipe", icon: "screen", title: "Screen wipe", text: "Locks the touch screen so you can wipe the glass without opening or deleting anything. White shows smudges, black shows dust.", actions: [["wipe-light", "White", ""], ["wipe-dark", "Black", ""]], ok: () => true },
  { id: "pixels", icon: "grid", title: "Pixel check", text: "Fills the screen with one colour at a time so a dead or stuck pixel stands out.", actions: [["pixels", "Start", ""]], ok: () => true },
  { id: "clipboard", icon: "clipboard", title: "Clipboard wipe", text: "Clears the last thing you copied, such as a password or a card number, so no other app can read it.", actions: [["clip-wipe", "Wipe", "primary"], ["clip-peek", "What is on it?", "ghost"]], ok: has.clipboard },
  { id: "contacts", icon: "people", title: "Duplicate contacts", text: "Android shows its contact list; tick everyone and ARK Cleanup finds the people saved more than once.", actions: [["contacts", "Choose contacts", ""]], ok: has.contacts },
];

const NA = "Not offered by this browser";

// ------------------------------------------------------------------ speaker clean

function speakerClean() {
  let run = null;
  let release = () => {};
  const idle = () =>
    "<h2>Speaker clean</h2>" +
    '<p class="sub">Turn the media volume all the way up and hold the phone with the speaker facing down. It runs for ' + SPEAKER_SECONDS + " seconds.</p>" +
    '<div class="count" id="spCount">' + SPEAKER_SECONDS + "</div>" +
    '<div class="progress"><div class="progressBar exact" id="spBar"><i></i></div></div>' +
    '<p class="info">The tone is loud on purpose. Take headphones off first, and keep it away from your ear.</p>' +
    '<div class="sheetActions"><button class="btn ghost" type="button" data-act="close">Close</button><button class="btn primary bigBtn" type="button" data-act="start" id="spGo" data-focus>Start</button></div>';
  const stop = () => { if (run) { run.stop(); run = null; } release(); release = () => {}; };
  const on = {
    close: () => closeSheet(),
    start: async (btn) => {
      if (run) { stop(); return; }
      release = await keepAwake();
      btn.textContent = "Stop";
      try {
        run = startSpeakerClean(window, (elapsed, total) => {
          const count = $("spCount"), bar = $("spBar");
          if (count) count.textContent = String(Math.max(0, Math.ceil(total - elapsed)));
          if (bar) bar.style.setProperty("--pct", Math.round((100 * elapsed) / total) + "%");
        }, (finished) => {
          run = null;
          release();
          const go = $("spGo");
          if (go) go.textContent = "Run again";
          if (finished && $("spCount")) { $("spCount").textContent = "Done"; toast("Finished. Dab the grille dry and try a song."); }
        });
      } catch (e) {
        release();
        toast("The speaker could not be started: " + e.message);
      }
    },
  };
  openSheet(idle(), { on, onClose: stop });
}

// ------------------------------------------------------------------ full-screen tools

/** Press and hold anywhere for two seconds to leave. Returns a cleanup function. */
function holdToLeave(el, ms) {
  let timer = 0;
  let ring = null;
  const cancel = () => { clearTimeout(timer); timer = 0; if (ring) { ring.remove(); ring = null; } };
  const down = (e) => {
    cancel();
    ring = document.createElement("div");
    ring.className = "holdRing";
    ring.style.left = e.clientX + "px";
    ring.style.top = e.clientY + "px";
    el.appendChild(ring);
    timer = setTimeout(() => { cancel(); closeStage(); }, ms || 2000);
  };
  el.addEventListener("pointerdown", down);
  el.addEventListener("pointerup", cancel);
  el.addEventListener("pointercancel", cancel);
  el.addEventListener("pointerleave", cancel);
  el.addEventListener("contextmenu", (e) => e.preventDefault());
  return cancel;
}

async function screenWipe(light) {
  const release = await keepAwake();
  const el = openStage('<div class="stageNote" id="stNote">Touch is locked. Wipe the screen.<br><br>Press and hold anywhere for two seconds to finish.</div>',
    { background: light ? "#fff" : "#000", onClose: () => { release(); el.classList.remove("light"); toast("Screen unlocked."); } });
  el.classList.toggle("light", !!light);
  holdToLeave(el);
  setTimeout(() => { const n = $("stNote"); if (n) n.classList.add("fade"); }, 3500);
}

async function pixelCheck() {
  const colours = [["#ff0000", "Red"], ["#00ff00", "Green"], ["#0000ff", "Blue"], ["#ffffff", "White"], ["#000000", "Black"]];
  let i = 0;
  const release = await keepAwake();
  const el = openStage('<div class="stageNote" id="stNote"></div>', { background: colours[0][0], onClose: () => { release(); el.classList.remove("light"); } });
  const paint = () => {
    el.style.background = colours[i][0];
    el.classList.toggle("light", colours[i][1] === "White" || colours[i][1] === "Green");
    const n = $("stNote");
    if (n) { n.classList.remove("fade"); n.innerHTML = colours[i][1] + " · " + (i + 1) + " of " + colours.length + "<br><br>Look for a dot that stays dark or the wrong colour. Tap for the next colour, hold to finish."; setTimeout(() => n.classList.add("fade"), 2500); }
  };
  paint();
  let downAt = 0;
  el.addEventListener("pointerdown", () => { downAt = Date.now(); });
  el.addEventListener("pointerup", () => { if (Date.now() - downAt < 600) { i = (i + 1) % colours.length; paint(); } });
  holdToLeave(el);
}

function touchTest() {
  const cols = 7, rows = 13;
  const el = openStage('<div class="stageCount" id="ttCount"></div><div class="touchGrid" id="ttGrid" style="grid-template-columns:repeat(' + cols + ',1fr);grid-template-rows:repeat(' + rows + ',1fr)">' +
    new Array(cols * rows).fill("<i></i>").join("") + '</div><button class="stagePill" type="button" id="ttDone">Finish</button>', { background: "#0b0d10" });
  const cells = Array.from(el.querySelectorAll("#ttGrid i"));
  let hit = 0;
  let fingers = 0;
  const live = new Set();
  const count = () => { $("ttCount").textContent = hit + " of " + cells.length + " areas felt your finger · most fingers at once: " + fingers; };
  const mark = (e) => {
    const r = el.getBoundingClientRect();
    const cx = Math.min(cols - 1, Math.max(0, Math.floor(((e.clientX - r.left) / r.width) * cols)));
    const cy = Math.min(rows - 1, Math.max(0, Math.floor(((e.clientY - r.top) / r.height) * rows)));
    const cell = cells[cy * cols + cx];
    if (cell && !cell.classList.contains("hit")) { cell.classList.add("hit"); hit++; count(); if (hit === cells.length) toast("Every part of the screen responds."); }
  };
  el.addEventListener("pointerdown", (e) => { if (e.target.id === "ttDone") return; live.add(e.pointerId); fingers = Math.max(fingers, live.size); mark(e); count(); });
  el.addEventListener("pointermove", (e) => { if (live.has(e.pointerId)) mark(e); });
  const up = (e) => live.delete(e.pointerId);
  el.addEventListener("pointerup", up);
  el.addEventListener("pointercancel", up);
  $("ttDone").addEventListener("click", () => closeStage());
  count();
}

// ------------------------------------------------------------------ clipboard

async function clipWipe() {
  try {
    await navigator.clipboard.writeText("");
    toast("Clipboard cleared.");
  } catch (e) {
    try { await navigator.clipboard.writeText(" "); toast("Clipboard cleared."); }
    catch (e2) { toast("The browser did not allow it: " + e2.message); }
  }
}

async function clipPeek() {
  if (!navigator.clipboard.readText) { toast("This browser will not say what is on the clipboard."); return; }
  try {
    const text = await navigator.clipboard.readText();
    const trimmed = text.trim();
    if (!trimmed) toast("The clipboard is empty.");
    else toast("The clipboard holds " + plural(text.length, "character") + " of text" + (/\d{6,}/.test(trimmed) ? ", including a long number" : "") + ". ARK Cleanup has not kept it.", 6000);
  } catch (e) {
    toast(e.name === "NotAllowedError" ? "You did not allow ARK Cleanup to look at the clipboard." : "Nothing readable is on the clipboard.");
  }
}

// ------------------------------------------------------------------ contacts

async function contactsTool() {
  if (!has.contacts()) { toast("Only Chrome on Android offers the contact picker."); return; }
  let picked;
  try { picked = await navigator.contacts.select(["name", "tel", "email"], { multiple: true }); }
  catch (e) { toast("The contact picker could not be opened: " + e.message); return; }
  if (!picked || !picked.length) { toast("No contacts were chosen. Use “Select all” at the top of the picker."); return; }
  const res = findDuplicateContacts(picked);
  const body = res.groups.length
    ? res.groups.map((g) => '<div class="dupGroup"><div class="why">' + esc(g.reason) + "</div>" +
        g.members.map((m) => '<div class="who"><b>' + esc(m.name) + "</b><span>" + esc(m.tels.map(maskNumber).concat(m.emails).join(", ") || "no number") + "</span></div>").join("") + "</div>").join("")
    : '<p class="info">No two of them share a number, an email address or a name.</p>';
  openSheet(
    "<h2>" + (res.groups.length ? plural(res.groups.length, "group") + " of look-alikes" : "No duplicates") + "</h2>" +
    '<p class="sub">Checked ' + plural(res.checked, "contact") + ". ARK Cleanup has not kept any of them.</p>" + body +
    (res.groups.length ? '<p class="info">A web app cannot change your contacts. To merge them: Contacts › Fix &amp; manage › Merge &amp; fix.</p>' : "") +
    '<div class="sheetActions"><button class="btn primary" type="button" data-act="close" data-focus>Done</button></div>',
    { on: { close: () => closeSheet() } });
}

// ------------------------------------------------------------------ check-up tests

function micTest() {
  let mic = null;
  const stop = () => { if (mic) { mic.stop(); mic = null; } };
  openSheet(
    "<h2>Microphone</h2>" +
    '<p class="sub" id="micText">Opening the microphone…</p>' +
    '<div class="meter"><i id="micBar"></i></div>' +
    '<p class="info" id="micResult">Speak, or tap the phone. The bar should move.</p>' +
    '<div class="sheetActions"><button class="btn ghost" type="button" data-act="close">Close</button><button class="btn primary" type="button" data-act="tone" id="micTone" disabled>Test speaker and microphone together</button></div>',
    {
      onClose: stop,
      on: {
        close: () => closeSheet(),
        tone: async (btn) => {
          if (!mic) return;
          btn.disabled = true;
          $("micResult").textContent = "Playing a test tone and listening for it…";
          try {
            const r = await mic.toneTest();
            if ($("micResult")) $("micResult").textContent = r.heard
              ? "The microphone heard the speaker clearly (" + r.gain + " dB above the room). Both work."
              : "The tone was barely heard (" + r.gain + " dB above the room). Turn the volume up and try again; if it stays low, the speaker or microphone opening may be blocked.";
          } catch (e) { if ($("micResult")) $("micResult").textContent = "The test could not run: " + e.message; }
          btn.disabled = false;
        },
      },
    });
  openMicrophone(window, (db) => {
    const bar = $("micBar");
    if (bar) bar.style.width = Math.max(0, Math.min(100, ((db + 70) / 60) * 100)) + "%";
  }).then((m) => {
    if (!$("micText")) { m.stop(); return; }
    mic = m;
    $("micText").textContent = "The microphone is on. Nothing is recorded or kept.";
    $("micTone").disabled = false;
  }).catch((e) => {
    if ($("micText")) $("micText").textContent = e.name === "NotAllowedError" ? "You did not allow the microphone." : "No microphone answered: " + e.message;
  });
}

function cameraTest() {
  let stream = null;
  let facing = "environment";
  let torch = false;
  const stop = () => { if (stream) { stream.getTracks().forEach((t) => t.stop()); stream = null; } };
  const start = async () => {
    stop();
    torch = false;
    try {
      stream = await navigator.mediaDevices.getUserMedia({ video: { facingMode: facing } });
      const video = $("camVideo");
      if (!video) { stop(); return; }
      video.srcObject = stream;
      const track = stream.getVideoTracks()[0];
      const caps = track.getCapabilities ? track.getCapabilities() : {};
      const st = track.getSettings ? track.getSettings() : {};
      $("camText").textContent = (facing === "environment" ? "Back camera" : "Front camera") + (st.width ? " · " + st.width + "×" + st.height : "") + ". Hazy or streaky? Wipe the lens.";
      $("camTorch").hidden = !caps.torch;
    } catch (e) {
      if ($("camText")) $("camText").textContent = e.name === "NotAllowedError" ? "You did not allow the camera." : "That camera did not answer: " + e.message;
    }
  };
  openSheet(
    "<h2>Cameras</h2>" +
    '<p class="sub" id="camText">Opening the camera…</p>' +
    '<div class="camBox"><video id="camVideo" autoplay playsinline muted></video></div>' +
    '<div class="sheetActions"><button class="btn ghost" type="button" data-act="close">Close</button><button class="btn" type="button" data-act="torch" id="camTorch" hidden>Torch</button><button class="btn primary" type="button" data-act="flip">Other camera</button></div>',
    {
      onClose: stop,
      on: {
        close: () => closeSheet(),
        flip: () => { facing = facing === "environment" ? "user" : "environment"; start(); },
        torch: async () => {
          try { torch = !torch; await stream.getVideoTracks()[0].applyConstraints({ advanced: [{ torch }] }); }
          catch (e) { toast("The torch did not respond."); }
        },
      },
    });
  start();
}

function motionTest() {
  const fmt = (v) => (v == null ? "–" : v.toFixed(1));
  let moved = false;
  const onMotion = (e) => {
    const a = e.accelerationIncludingGravity || {};
    const r = e.rotationRate || {};
    if (!$("mvX")) return;
    $("mvX").textContent = fmt(a.x); $("mvY").textContent = fmt(a.y); $("mvZ").textContent = fmt(a.z);
    $("mvR").textContent = r.alpha == null ? "–" : Math.round(Math.abs(r.alpha) + Math.abs(r.beta) + Math.abs(r.gamma));
    if (a.x != null && !moved) { moved = true; $("mvText").textContent = "The sensors are answering. Tilt and turn the phone: the numbers should follow."; }
  };
  const onTurn = (e) => { if ($("mvH") && e.alpha != null) $("mvH").textContent = Math.round(e.webkitCompassHeading != null ? e.webkitCompassHeading : (360 - e.alpha) % 360) + "°"; };
  const turnEvent = "ondeviceorientationabsolute" in window ? "deviceorientationabsolute" : "deviceorientation";
  openSheet(
    "<h2>Motion and compass</h2>" +
    '<p class="sub" id="mvText">Waiting for the sensors… move the phone a little.</p>' +
    '<div class="readout"><div><b id="mvX">–</b><span>tilt left/right</span></div><div><b id="mvY">–</b><span>tilt up/down</span></div><div><b id="mvZ">–</b><span>face up/down</span></div></div>' +
    '<div class="readout"><div><b id="mvR">–</b><span>turning (°/s)</span></div><div><b id="mvH">–</b><span>compass</span></div><div><b>9.8</b><span>one axis at rest</span></div></div>' +
    '<div class="sheetActions"><button class="btn primary" type="button" data-act="close" data-focus>Done</button></div>',
    { on: { close: () => closeSheet() }, onClose: () => { window.removeEventListener("devicemotion", onMotion); window.removeEventListener(turnEvent, onTurn); } });
  const begin = () => { window.addEventListener("devicemotion", onMotion); window.addEventListener(turnEvent, onTurn); };
  if (window.DeviceMotionEvent && typeof DeviceMotionEvent.requestPermission === "function") DeviceMotionEvent.requestPermission().then((p) => { if (p === "granted") begin(); }).catch(() => {});
  else begin();
  setTimeout(() => { if (!moved && $("mvText")) $("mvText").textContent = "No reading yet. Some browsers switch motion sensors off for web pages; a phone lying flat and still also reports very little."; }, 4000);
}

function gpsTest() {
  openSheet('<div class="center"><div class="spinner"></div><h2>Finding where you are…</h2><p class="sub">This can take up to 20 seconds indoors.</p><div class="sheetActions center"><button class="btn ghost" type="button" data-act="close">Cancel</button></div></div>', { on: { close: () => closeSheet() } });
  navigator.geolocation.getCurrentPosition((pos) => {
    if (!document.querySelector("#sheetCard .spinner")) return;
    const c = pos.coords;
    setSheet("<h2>Location works</h2>" +
      '<p class="sub">Accurate to about ' + Math.round(c.accuracy) + " m" + (c.accuracy <= 25 ? ", which means satellites are being received." : ". Near a window or outdoors it should tighten to under 20 m.") + "</p>" +
      '<dl class="facts"><dt>Latitude</dt><dd>' + c.latitude.toFixed(4) + "</dd><dt>Longitude</dt><dd>" + c.longitude.toFixed(4) + "</dd>" +
      (c.altitude != null ? "<dt>Height</dt><dd>" + Math.round(c.altitude) + " m</dd>" : "") + "</dl>" +
      '<p class="info">Shown only to you. ARK Cleanup does not store or send it.</p>' +
      '<div class="sheetActions"><button class="btn primary" type="button" data-act="close" data-focus>Done</button></div>', { on: { close: () => closeSheet() } });
  }, (err) => {
    if (!document.querySelector("#sheetCard .spinner")) return;
    setSheet("<h2>No position</h2>" +
      '<p class="sub">' + (err.code === 1 ? "You did not allow location, or Location is switched off for the browser." : err.code === 3 ? "The phone did not get a fix in time. Try again near a window." : "The phone could not work out a position.") + "</p>" +
      '<div class="sheetActions"><button class="btn primary" type="button" data-act="close" data-focus>Done</button></div>', { on: { close: () => closeSheet() } });
  }, { enableHighAccuracy: true, timeout: 20000, maximumAge: 0 });
}

async function nfcTest() {
  const stop = new AbortController();
  openSheet('<div class="center"><div class="spinner"></div><h2>Hold a tag to the back of the phone</h2><p class="sub" id="nfcText">A contactless card, a transit card or an NFC sticker will do.</p><div class="sheetActions center"><button class="btn ghost" type="button" data-act="close">Close</button></div></div>',
    { on: { close: () => closeSheet() }, onClose: () => stop.abort() });
  try {
    const reader = new NDEFReader();
    await reader.scan({ signal: stop.signal });
    const say = (text) => { if ($("nfcText")) { $("nfcText").textContent = text; const sp = document.querySelector("#sheetCard .spinner"); if (sp) sp.remove(); } };
    reader.onreading = (e) => say("The reader works. Tag " + (e.serialNumber || "read") + (e.message && e.message.records ? ", " + plural(e.message.records.length, "record") + "." : "."));
    reader.onreadingerror = () => say("The reader works: it sensed a tag, though this kind cannot be read by a web page.");
  } catch (e) {
    if ($("nfcText")) $("nfcText").textContent = e.name === "NotAllowedError" ? "You did not allow NFC." : "NFC is switched off or this phone has none.";
  }
}

async function pick(run, describe, none) {
  try { toast(describe(await run()), 5000); }
  catch (e) { toast(e.name === "NotFoundError" || e.name === "AbortError" ? none : "It could not be opened: " + e.message); }
}

// ------------------------------------------------------------------ the check-up rows

const CHECKS = [
  { id: "battery", icon: "battery", title: "Battery", ok: () => typeof navigator.getBattery === "function",
    read: async () => { const b = await navigator.getBattery(); return Math.round(b.level * 100) + "%" + (b.charging ? ", charging" : ", on battery"); } },
  { id: "memory", icon: "chip", title: "Memory and processor", ok: () => true,
    read: async () => (navigator.deviceMemory ? (navigator.deviceMemory >= 8 ? "8 GB or more" : "about " + navigator.deviceMemory + " GB") + " of memory, " : "") + plural(navigator.hardwareConcurrency || 1, "processor core") },
  { id: "screen", icon: "screen", title: "Screen", ok: () => true,
    read: async () => { const hz = await measureRefreshRate(window); const d = window.devicePixelRatio || 1; return Math.round(screen.width * d) + " × " + Math.round(screen.height * d) + " pixels" + (hz ? ", " + hz + " Hz" : ""); } },
  { id: "network", icon: "wifi", title: "Connection", ok: () => true,
    read: async () => { const c = navigator.connection; if (!navigator.onLine) return "Offline"; if (!c) return "Online"; return (c.type && c.type !== "unknown" ? c.type + ", " : "") + (c.effectiveType || "online") + (c.downlink ? ", about " + c.downlink + " Mbit/s" : "") + (c.saveData ? ", data saver on" : ""); } },
  { id: "storage", icon: "disk", title: "ARK Cleanup's own data", ok: () => !!(navigator.storage && navigator.storage.estimate),
    read: async () => { const e = await navigator.storage.estimate(); return human(e.usage || 0) + " on this phone. A web page is not told how full the phone is."; } },
  { id: "touch", icon: "hand", title: "Touch screen", ok: () => true, test: touchTest,
    read: async () => (navigator.maxTouchPoints ? "Feels up to " + plural(navigator.maxTouchPoints, "finger") + " at once" : "No touch screen reported") },
  { id: "vibration", icon: "vibrate", title: "Vibration motor", ok: has.vibrate,
    read: async () => "Three buzzes: short, short, long", test: () => { navigator.vibrate([200, 120, 200, 120, 500]); toast("Three buzzes sent. Feel nothing? Check that touch vibration is on in Settings."); } },
  { id: "speaker", icon: "speaker", title: "Speaker", ok: has.audio,
    read: async () => "Plays two short notes", test: async () => { await beep(window, 660, 0.35); await beep(window, 990, 0.35); } },
  { id: "mic", icon: "mic", title: "Microphone", ok: has.media, read: async () => "Shows a live level; can listen for the speaker", test: micTest },
  { id: "camera", icon: "camera", title: "Cameras and torch", ok: has.media, test: cameraTest,
    read: async () => { try { const n = (await navigator.mediaDevices.enumerateDevices()).filter((d) => d.kind === "videoinput").length; return n ? plural(n, "camera") + " found" : "Live preview of each lens"; } catch (e) { return "Live preview of each lens"; } } },
  { id: "gps", icon: "pinmap", title: "Location (GPS)", ok: () => !!navigator.geolocation, read: async () => "Gets a fix and reports its accuracy", test: gpsTest },
  { id: "motion", icon: "move", title: "Motion sensors and compass", ok: () => "DeviceMotionEvent" in window, read: async () => "Live tilt, turning and heading", test: motionTest },
  { id: "bluetooth", icon: "bluetooth", title: "Bluetooth", ok: () => !!(navigator.bluetooth && navigator.bluetooth.requestDevice),
    read: async () => { try { return (await navigator.bluetooth.getAvailability()) ? "Radio is on" : "Radio is off"; } catch (e) { return "Lists nearby devices"; } },
    test: () => pick(() => navigator.bluetooth.requestDevice({ acceptAllDevices: true }), (d) => "Bluetooth works: saw “" + (d.name || "an unnamed device") + "”.", "No device chosen. If the list was empty, nothing nearby is advertising.") },
  { id: "nfc", icon: "nfc", title: "NFC", ok: () => typeof window.NDEFReader === "function", read: async () => "Reads a tag or contactless card", test: nfcTest },
  { id: "usb", icon: "usb", title: "USB port", ok: () => !!(navigator.usb && navigator.usb.requestDevice),
    read: async () => { try { const n = (await navigator.usb.getDevices()).length; return n ? plural(n, "device") + " already allowed" : "Lists what is plugged in"; } catch (e) { return "Lists what is plugged in"; } },
    test: () => pick(() => navigator.usb.requestDevice({ filters: [] }), (d) => "The port works: saw “" + (d.productName || "a USB device") + "”.", "No device chosen. An empty list means nothing is plugged in, or the cable only charges.") },
  { id: "biometric", icon: "finger", title: "Fingerprint or face unlock", ok: () => !!(window.PublicKeyCredential && PublicKeyCredential.isUserVerifyingPlatformAuthenticatorAvailable),
    read: async () => ((await PublicKeyCredential.isUserVerifyingPlatformAuthenticatorAvailable()) ? "Set up and available" : "Not set up on this phone") },
];

function renderTools() {
  $("toolGrid").innerHTML = TOOLS.map((t) => {
    const ok = t.ok();
    return '<div class="card tool" data-tool="' + t.id + '"><div class="tIcon">' + icon(t.icon, 24) + '</div><div class="tBody"><b>' + esc(t.title) + "</b><p>" + esc(t.text) + "</p>" +
      '<div class="tActions">' + (ok ? t.actions.map((a) => '<button class="btn small ' + a[2] + '" type="button" data-act="' + a[0] + '">' + esc(a[1]) + "</button>").join("") : '<span class="pill">' + NA + "</span>") + "</div></div></div>";
  }).join("");
}

function renderChecks() {
  $("checkRows").innerHTML = CHECKS.map((c) => {
    const ok = c.ok();
    return '<div class="row' + (ok ? "" : " na") + '" data-check="' + c.id + '"><div class="rIcon">' + icon(c.icon, 22) + '</div><div class="rBody"><b>' + esc(c.title) + '</b><span id="chk-' + c.id + '">' + (ok ? "…" : NA) + "</span></div>" +
      (ok && c.test ? '<button class="btn small" type="button" data-act="test">Test</button>' : "") + "</div>";
  }).join("");
  for (const c of CHECKS) {
    if (!c.ok() || !c.read) continue;
    c.read().then((text) => { const el = $("chk-" + c.id); if (el) el.textContent = text; }).catch(() => { const el = $("chk-" + c.id); if (el) el.textContent = "Could not be read"; });
  }
}

const ACTIONS = {
  speaker: speakerClean,
  "wipe-light": () => screenWipe(true),
  "wipe-dark": () => screenWipe(false),
  pixels: pixelCheck,
  "clip-wipe": clipWipe,
  "clip-peek": clipPeek,
  contacts: contactsTool,
};

export function initCare() {
  $("toolGrid").addEventListener("click", (e) => { const b = e.target.closest("button[data-act]"); if (b && ACTIONS[b.dataset.act]) ACTIONS[b.dataset.act](); });
  $("checkRows").addEventListener("click", (e) => {
    const b = e.target.closest("button[data-act]");
    if (!b) return;
    const c = CHECKS.find((x) => x.id === b.closest(".row").dataset.check);
    if (c && c.test) c.test();
  });
  return {
    render() { renderTools(); renderChecks(); },
    /** Open a tool by id (used by the Access screen). */
    open(id) { const el = document.querySelector('[data-tool="' + id + '"]'); if (el) el.scrollIntoView({ block: "center" }); },
  };
}
