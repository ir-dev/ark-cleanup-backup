/* Shared screen helpers: element lookup, icons, toast, the bottom sheet, the full-screen stage,
 * and the Back handling that makes Android's back gesture close whatever is on top. */

export const $ = (id) => document.getElementById(id);

const PATHS = {
  folder: '<path d="M3 7a2 2 0 0 1 2-2h4l2 2h8a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2z"/>',
  files: '<path d="M14 3H7a2 2 0 0 0-2 2v14a2 2 0 0 0 2 2h10a2 2 0 0 0 2-2V8z"/><path d="M14 3v5h5"/>',
  sparkle: '<path d="M11 3l1.9 5.1L18 10l-5.1 1.9L11 17l-1.9-5.1L4 10l5.1-1.9z"/><path d="M18.5 15l.8 2.2 2.2.8-2.2.8-.8 2.2-.8-2.2-2.2-.8 2.2-.8z"/>',
  heart: '<path d="M12 20s-7.5-4.6-7.5-10A4.3 4.3 0 0 1 12 7.6 4.3 4.3 0 0 1 19.5 10c0 5.4-7.5 10-7.5 10z"/>',
  shield: '<path d="M12 3l7 3v5c0 4.5-3 8.3-7 10-4-1.7-7-5.5-7-10V6z"/><path d="M9 12l2 2 4-4"/>',
  speaker: '<path d="M4 10v4h3l5 4V6l-5 4z"/><path d="M16 9a4 4 0 0 1 0 6"/><path d="M18.5 6.5a8 8 0 0 1 0 11"/>',
  screen: '<rect x="6" y="3" width="12" height="18" rx="2.2"/><path d="M11 18h2"/>',
  grid: '<rect x="4" y="4" width="7" height="7" rx="1"/><rect x="13" y="4" width="7" height="7" rx="1"/><rect x="4" y="13" width="7" height="7" rx="1"/><rect x="13" y="13" width="7" height="7" rx="1"/>',
  clipboard: '<rect x="5" y="5" width="14" height="16" rx="2"/><path d="M9 5V4a1 1 0 0 1 1-1h4a1 1 0 0 1 1 1v1"/><path d="M9 11h6M9 15h4"/>',
  people: '<circle cx="9" cy="8" r="3.4"/><path d="M2.5 20a6.5 6.5 0 0 1 13 0"/><path d="M16 4.8a3.4 3.4 0 0 1 0 6.4"/><path d="M18 14.6a6 6 0 0 1 3.5 5.4"/>',
  pulse: '<path d="M3 12h4l2-6 4 12 2-6h6"/>',
  bell: '<path d="M6 16v-5a6 6 0 1 1 12 0v5l1.5 2h-15z"/><path d="M10 20a2 2 0 0 0 4 0"/>',
  pin: '<path d="M7 3h10v18l-5-3.6L7 21z"/>',
  sun: '<circle cx="12" cy="12" r="4"/><path d="M12 2v2M12 20v2M2 12h2M20 12h2M5 5l1.5 1.5M17.5 17.5L19 19M5 19l1.5-1.5M17.5 6.5L19 5"/>',
  clock: '<circle cx="12" cy="12" r="9"/><path d="M12 7v5l3 2"/>',
  mic: '<rect x="9" y="3" width="6" height="11" rx="3"/><path d="M6 11a6 6 0 0 0 12 0"/><path d="M12 17v4"/>',
  camera: '<path d="M4 8h3l1.5-2h7L17 8h3v11H4z"/><circle cx="12" cy="13.5" r="3"/>',
  pinmap: '<path d="M12 21s-6-5.6-6-10.5a6 6 0 0 1 12 0C18 15.4 12 21 12 21z"/><circle cx="12" cy="10.5" r="2"/>',
  move: '<path d="M12 3v18M3 12h18"/><path d="M9.5 5.5L12 3l2.5 2.5M9.5 18.5L12 21l2.5-2.5M5.5 9.5L3 12l2.5 2.5M18.5 9.5L21 12l-2.5 2.5"/>',
  compass: '<circle cx="12" cy="12" r="9"/><path d="M15 9l-1.8 4.2L9 15l1.8-4.2z"/>',
  bulb: '<path d="M9 17h6M10 20h4"/><path d="M12 3a6 6 0 0 0-3.5 10.9V15h7v-1.1A6 6 0 0 0 12 3z"/>',
  bluetooth: '<path d="M7 7l10 10-5 4V3l5 4L7 17"/>',
  nfc: '<rect x="4" y="4" width="16" height="16" rx="3"/><path d="M9 15V9l6 6V9"/>',
  usb: '<path d="M12 5v12"/><path d="M12 2.5L9.8 5.5h4.4z"/><path d="M7 9v3l5 3M17 8v4l-5 3"/><circle cx="12" cy="19" r="2"/>',
  plug: '<path d="M9 3v5M15 3v5"/><path d="M7 8h10v4a5 5 0 0 1-10 0z"/><path d="M12 17v4"/>',
  music: '<path d="M9 18V6l10-2v12"/><circle cx="6.5" cy="18" r="2.5"/><circle cx="16.5" cy="16" r="2.5"/>',
  moon: '<path d="M20 14.5A8 8 0 0 1 9.5 4a8 8 0 1 0 10.5 10.5z"/>',
  finger: '<path d="M12 11v5"/><path d="M8.5 20a9 9 0 0 1-1-4.5v-4a4.5 4.5 0 0 1 9 0v3"/><path d="M5 14v-2.5a7 7 0 0 1 14 0V16"/><path d="M15.5 19.5c.6-1.2 1-2.6 1-4"/>',
  cast: '<rect x="4" y="5" width="16" height="11" rx="1.5"/><path d="M9 20h6M12 16v4"/>',
  battery: '<rect x="3" y="8" width="16" height="8" rx="2"/><path d="M21 11v2"/><path d="M6.5 11v2M9.5 11v2"/>',
  chip: '<rect x="7" y="7" width="10" height="10" rx="1.5"/><path d="M10 3v4M14 3v4M10 17v4M14 17v4M3 10h4M3 14h4M17 10h4M17 14h4"/>',
  wifi: '<path d="M3 9a13 13 0 0 1 18 0"/><path d="M6 12.5a9 9 0 0 1 12 0"/><path d="M9 16a5 5 0 0 1 6 0"/><path d="M12 19.5h.01"/>',
  disk: '<ellipse cx="12" cy="6" rx="8" ry="3"/><path d="M4 6v12c0 1.7 3.6 3 8 3s8-1.3 8-3V6"/><path d="M4 12c0 1.7 3.6 3 8 3s8-1.3 8-3"/>',
  hand: '<path d="M9 11V5a1.5 1.5 0 0 1 3 0v5"/><path d="M12 10V8a1.5 1.5 0 0 1 3 0v3"/><path d="M15 11a1.5 1.5 0 0 1 3 0v4a6 6 0 0 1-6 6h-1a5 5 0 0 1-4.2-2.3L4 14.5a1.5 1.5 0 0 1 2.5-1.6L9 15"/>',
  vibrate: '<rect x="8" y="4" width="8" height="16" rx="1.5"/><path d="M4 9v6M20 9v6"/>',
  download: '<path d="M12 4v11"/><path d="M7 11l5 5 5-5"/><path d="M5 20h14"/>',
  image: '<rect x="4" y="5" width="16" height="14" rx="2"/><circle cx="9" cy="10" r="1.6"/><path d="M4 17l5-4 4 3 3-2 4 3"/>',
  play: '<rect x="4" y="5" width="16" height="14" rx="2"/><path d="M10.5 9.5l4 2.5-4 2.5z"/>',
  note: '<path d="M9 17V7l8-2v10"/><circle cx="7" cy="17" r="2"/><circle cx="15" cy="15" r="2"/>',
  box: '<path d="M4 8l8-4 8 4v8l-8 4-8-4z"/><path d="M4 8l8 4 8-4M12 12v8"/>',
  plus: '<path d="M12 5v14M5 12h14"/>',
  close: '<path d="M6 6l12 12M18 6L6 18"/>',
  check: '<path d="M5 12.5l4.5 4.5L19 7.5"/>',
  dot: '<circle cx="12" cy="12" r="3"/>',
};

export function icon(name, size) {
  const s = size || 22;
  return '<svg class="ic" width="' + s + '" height="' + s + '" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.9" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">' + (PATHS[name] || PATHS.dot) + "</svg>";
}

// ------------------------------------------------------------------ toast

let toastTimer = 0;
export function toast(msg, ms) {
  const t = $("toast");
  t.textContent = msg;
  t.classList.toggle("top", !$("sheet").hidden || !$("stage").hidden);   // a sheet's buttons are at the bottom
  t.hidden = false;
  clearTimeout(toastTimer);
  toastTimer = setTimeout(() => { t.hidden = true; }, ms || 4000);
}

// ------------------------------------------------------------------ layers and the Back gesture

/* A sheet or the full-screen stage is a "layer". Opening one adds a history entry, so Android's
 * back gesture closes the layer instead of leaving the app. A locked layer (work in progress)
 * cannot be dismissed. */
const layers = [];
let fallback = () => {};

export function onBack(handler) { fallback = handler; }
export function layerOpen() { return layers.length > 0; }

function pushLayer(layer) {
  layers.push(layer);
  history.pushState({ layer: layers.length }, "");
}

/* Closing goes through history.back(), which finishes a moment later. The promise resolves once the
 * layer is really gone, so a caller can safely navigate afterwards. */
let waiting = [];

function dropLayer(name) {
  const top = layers[layers.length - 1];
  if (!top || top.name !== name) return Promise.resolve();
  if (history.state && history.state.layer) {
    const gone = new Promise((resolve) => waiting.push(resolve));
    history.back();   // popstate does the closing
    return gone;
  }
  layers.pop();
  top.close();
  return Promise.resolve();
}

window.addEventListener("popstate", () => {
  const top = layers[layers.length - 1];
  if (!top) { fallback(); return; }
  if (top.locked && top.locked()) { history.pushState({ layer: layers.length }, ""); return; }
  layers.pop();
  top.close();
  const done = waiting;
  waiting = [];
  done.forEach((resolve) => resolve());
});

// ------------------------------------------------------------------ bottom sheet

let sheetState = null;   // { onClose, lock, on }

/* Buttons inside a sheet carry data-act="name"; the sheet's `on` map says what each one does.
 * `on.change` and `on.input` receive those events for the whole sheet. */
function wireSheet() {
  const card = $("sheetCard");
  card.addEventListener("click", (e) => {
    const b = e.target.closest("[data-act]");
    if (!b || !sheetState || b.disabled) return;
    const fn = sheetState.on[b.dataset.act];
    if (fn) fn(b, e);
  });
  for (const type of ["change", "input"]) {
    card.addEventListener(type, (e) => { if (sheetState && sheetState.on[type]) sheetState.on[type](e); });
  }
  $("sheet").addEventListener("click", (e) => { if (e.target === $("sheet") && sheetState && !sheetState.lock) closeSheet(); });
  document.addEventListener("keydown", (e) => { if (e.key === "Escape" && sheetState && !sheetState.lock) closeSheet(); });
}
let wired = false;

/** Show a sheet with this content. Opening another while one is open replaces its content. */
export function openSheet(html, opts) {
  const o = opts || {};
  const card = $("sheetCard");
  if (!wired) { wired = true; wireSheet(); }
  if (sheetState && sheetState.onClose) { try { sheetState.onClose(); } catch (e) { /* ignore */ } }
  card.innerHTML = html;
  card.scrollTop = 0;
  const fresh = !sheetState;
  sheetState = { onClose: o.onClose || null, lock: !!o.lock, on: o.on || {} };
  $("sheet").hidden = false;
  if (fresh) {
    $("toast").hidden = true;   // a message about the previous screen must not cover this one
    pushLayer({
      name: "sheet",
      locked: () => !!(sheetState && sheetState.lock),
      close: () => {
        const st = sheetState;
        sheetState = null;
        $("sheet").hidden = true;
        $("sheetCard").innerHTML = "";
        if (st && st.onClose) { try { st.onClose(); } catch (e) { /* ignore */ } }
      },
    });
  }
  const focus = card.querySelector("[data-focus]");
  if (focus) focus.focus();
  return card;
}

/** Replace the content of the open sheet without closing it (confirm -> working -> done). */
export function setSheet(html, opts) {
  if (!sheetState) return openSheet(html, opts);
  const o = opts || {};
  const card = $("sheetCard");
  card.innerHTML = html;
  card.scrollTop = 0;
  sheetState.lock = !!o.lock;
  sheetState.on = o.on || {};
  if ("onClose" in o) sheetState.onClose = o.onClose;
  const focus = card.querySelector("[data-focus]");
  if (focus) focus.focus();
  return card;
}

/** Resolves once the sheet is gone. */
export function closeSheet() {
  if (!sheetState) return Promise.resolve();
  sheetState.lock = false;
  return dropLayer("sheet");
}
export function sheetIsOpen() { return !!sheetState; }

// ------------------------------------------------------------------ full-screen stage

let stageState = null;

/** A black full-screen surface for the screen wipe, pixel check and touch test. */
export function openStage(html, opts) {
  const o = opts || {};
  const el = $("stage");
  el.innerHTML = html;
  el.hidden = false;
  el.style.background = o.background || "#000";
  stageState = { onClose: o.onClose || null };
  pushLayer({
    name: "stage",
    close: () => {
      const st = stageState;
      stageState = null;
      el.hidden = true;
      el.innerHTML = "";
      if (document.fullscreenElement) document.exitFullscreen().catch(() => {});
      if (st && st.onClose) { try { st.onClose(); } catch (e) { /* ignore */ } }
    },
  });
  if (o.fullscreen !== false && el.requestFullscreen) el.requestFullscreen({ navigationUI: "hide" }).catch(() => {});
  return el;
}

export function closeStage() { return stageState ? dropLayer("stage") : Promise.resolve(); }

// ------------------------------------------------------------------ small things

/** Keep the screen on. Returns a function that lets it sleep again. Never throws. */
export async function keepAwake() {
  try {
    if (!navigator.wakeLock) return () => {};
    const lock = await navigator.wakeLock.request("screen");
    return () => { lock.release().catch(() => {}); };
  } catch (e) {
    return () => {};
  }
}

/** Hand a text file to the person: Android's share sheet when it takes files, else a download. */
export async function giveFile(name, text, type) {
  const blob = new Blob([text], { type: type || "text/plain" });
  try {
    const file = new File([blob], name, { type: blob.type });
    if (navigator.canShare && navigator.canShare({ files: [file] })) { await navigator.share({ files: [file], title: name }); return "shared"; }
  } catch (e) {
    if (e && e.name === "AbortError") return "cancelled";
  }
  const url = URL.createObjectURL(blob);
  const a = document.createElement("a");
  a.href = url;
  a.download = name;
  document.body.appendChild(a);
  a.click();
  a.remove();
  setTimeout(() => URL.revokeObjectURL(url), 10000);
  return "downloaded";
}
