/* ARK Cleanup for Android: service worker.
 *
 * Two jobs:
 *   1. Make the app open without a connection. Pages and code are fetched from the network first so
 *      an update is picked up straight away, and from the saved copy when the network is away.
 *   2. Wake up now and then (only when the person turned the monthly reminder on and Android allows
 *      it) to say that it has been a while since the last clean.
 *
 * VERSION must match app/js/version.js; a test checks it.
 */
const VERSION = "1.2.0";
const CACHE = "ark-cleanup-android-" + VERSION;
const SHELL = [
  "./", "index.html", "privacy.html", "manifest.webmanifest", "css/app.css",
  "js/main.js", "js/version.js", "js/format.js", "js/rules.js", "js/hash.js", "js/scanner.js", "js/actions.js", "js/store.js",
  "js/sample.js", "js/thumbs.js", "js/similar.js", "js/photos.js", "js/ui.js", "js/access.js", "js/access-ui.js", "js/care.js", "js/care-ui.js",
  "icons/favicon.svg", "icons/mark.svg", "icons/mark-dark.svg", "icons/icon-192.png", "icons/icon-512.png", "icons/icon-maskable-512.png", "icons/icon-monochrome-512.png", "icons/apple-touch-icon.png",
  "privacy/windows.webp", "privacy/macos.webp", "privacy/android-web.webp", "privacy/android-web-access.webp",
];
const REMIND_AFTER_DAYS = 30;
const NAG_GAP_DAYS = 7;

self.addEventListener("install", (event) => {
  event.waitUntil(caches.open(CACHE).then((cache) => cache.addAll(SHELL)).then(() => self.skipWaiting()));
});

self.addEventListener("activate", (event) => {
  event.waitUntil(
    caches.keys()
      // "reclaim-android-" is what the saved copies were called before the app became ARK Cleanup (1.2.0).
      .then((keys) => Promise.all(keys.filter((k) => (k.startsWith("ark-cleanup-android-") || k.startsWith("reclaim-android-")) && k !== CACHE)
        .map((k) => caches.delete(k))))
      .then(() => self.clients.claim()));
});

self.addEventListener("fetch", (event) => {
  const req = event.request;
  if (req.method !== "GET") return;
  const url = new URL(req.url);
  if (url.origin !== self.location.origin) return;
  event.respondWith((async () => {
    try {
      const fresh = await fetch(req, { cache: "no-cache" });
      // Answer first; the saved copy is refreshed on the side and never holds the response up.
      if (fresh.ok && fresh.type === "basic") {
        const copy = fresh.clone();
        event.waitUntil(caches.open(CACHE).then((cache) => cache.put(req, copy)).catch(() => {}));
      }
      return fresh;
    } catch (offline) {
      const cache = await caches.open(CACHE);
      const hit = await cache.match(req, { ignoreSearch: req.mode === "navigate" });
      if (hit) return hit;
      if (req.mode === "navigate") { const shell = await cache.match("index.html"); if (shell) return shell; }
      throw offline;
    }
  })());
});

// ------------------------------------------------------------------ the monthly reminder

/** Read and write the same small key-value store the app uses (see app/js/store.js). */
function kv(mode, work) {
  return new Promise((resolve) => {
    let req;
    try { req = indexedDB.open("ark-cleanup-android", 1); } catch (e) { return resolve(undefined); }
    req.onupgradeneeded = () => {
      const db = req.result;
      if (!db.objectStoreNames.contains("kv")) db.createObjectStore("kv");
      if (!db.objectStoreNames.contains("roots")) db.createObjectStore("roots", { keyPath: "id" });
    };
    req.onerror = () => resolve(undefined);
    req.onsuccess = () => {
      try {
        const tx = req.result.transaction("kv", mode);
        const r = work(tx.objectStore("kv"));
        tx.oncomplete = () => resolve(r ? r.result : undefined);
        tx.onerror = () => resolve(undefined);
      } catch (e) { resolve(undefined); }
    };
  });
}

async function nudge() {
  if (!self.registration || Notification.permission !== "granted") return;
  const now = Date.now();
  const day = 86400000;
  const last = await kv("readonly", (s) => s.get("last"));
  const nagged = (await kv("readonly", (s) => s.get("nagged"))) || 0;
  if (!last || !last.at) return;                              // never used: nothing to remind about
  if (now - last.at < REMIND_AFTER_DAYS * day) return;
  if (now - nagged < NAG_GAP_DAYS * day) return;
  await kv("readwrite", (s) => s.put(now, "nagged"));
  await self.registration.showNotification("Time for a clean-up?", {
    body: "It has been " + Math.round((now - last.at) / day) + " days since ARK Cleanup last checked this phone.",
    icon: "icons/icon-192.png", badge: "icons/icon-monochrome-512.png", tag: "ark-cleanup-nudge",
  });
}

self.addEventListener("periodicsync", (event) => {
  if (event.tag === "ark-cleanup-nudge") event.waitUntil(nudge());
});

self.addEventListener("notificationclick", (event) => {
  event.notification.close();
  event.waitUntil((async () => {
    const all = await self.clients.matchAll({ type: "window", includeUncontrolled: true });
    for (const c of all) if ("focus" in c) return c.focus();
    return self.clients.openWindow("./?do=scan");
  })());
});
