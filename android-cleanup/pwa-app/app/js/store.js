/* What ARK Cleanup remembers between visits, all of it on the phone (IndexedDB):
 *   roots    the folders the person granted (Chrome lets a folder handle be stored)
 *   kv       hidden items, the last result, clean-up history, settings
 * If the browser refuses storage (private tab), everything still works for the session from memory.
 * The database name and store names are also read by sw.js: change them in both places.
 */

const DB = "ark-cleanup-android";
const VERSION = 1;
/* The database's name before the app became ARK Cleanup (1.2.0). Whatever an older install remembered there is copied
 * across on the first open, without overwriting anything already here, and the old database is then deleted. */
const OLD_DB = "reclaim-android";
const memory = { kv: new Map(), roots: new Map() };
let opening = null;

function open() {
  if (opening) return opening;
  opening = new Promise((resolve) => {
    try {
      const req = indexedDB.open(DB, VERSION);
      req.onupgradeneeded = () => {
        const db = req.result;
        if (!db.objectStoreNames.contains("kv")) db.createObjectStore("kv");
        if (!db.objectStoreNames.contains("roots")) db.createObjectStore("roots", { keyPath: "id" });
      };
      req.onsuccess = () => adoptOld(req.result).then(() => resolve(req.result));
      req.onerror = () => resolve(null);
      req.onblocked = () => resolve(null);
    } catch (e) {
      resolve(null);
    }
  });
  return opening;
}

/** Copy the pre-1.2.0 database into db, if there is one. Never rejects: storage trouble only means nothing is copied. */
function adoptOld(db) {
  return new Promise((resolve) => {
    let req;
    try { req = indexedDB.open(OLD_DB); } catch (e) { return resolve(); }
    req.onupgradeneeded = () => req.transaction.abort();       // it did not exist: do not create it
    req.onerror = () => resolve();
    req.onblocked = () => resolve();
    req.onsuccess = () => {
      const old = req.result;
      const stores = ["kv", "roots"].filter((s) => old.objectStoreNames.contains(s));
      const rows = { kv: [], roots: [] };
      const done = (copied) => { old.close(); if (copied) indexedDB.deleteDatabase(OLD_DB); resolve(); };
      if (!stores.length) return done(true);
      let read;
      try { read = old.transaction(stores, "readonly"); } catch (e) { return done(false); }
      for (const s of stores) {
        read.objectStore(s).openCursor().onsuccess = (e) => {
          const c = e.target.result;
          if (c) { rows[s].push([c.key, c.value]); c.continue(); }
        };
      }
      read.onabort = read.onerror = () => done(false);
      read.oncomplete = () => {
        let write;
        try { write = db.transaction(["kv", "roots"], "readwrite"); } catch (e) { return done(false); }
        const keep = (r) => { r.onerror = (e) => { e.preventDefault(); e.stopPropagation(); }; };   // already here: leave it
        for (const [k, v] of rows.kv) keep(write.objectStore("kv").add(v, k));
        for (const [, v] of rows.roots) keep(write.objectStore("roots").add(v));
        write.oncomplete = () => done(true);
        write.onabort = write.onerror = () => done(false);
      };
    };
  });
}

function run(store, mode, work) {
  return open().then((db) => {
    if (!db) return undefined;
    return new Promise((resolve) => {
      try {
        const tx = db.transaction(store, mode);
        const req = work(tx.objectStore(store));
        tx.oncomplete = () => resolve(req ? req.result : undefined);
        tx.onerror = () => resolve(undefined);
        tx.onabort = () => resolve(undefined);
      } catch (e) {
        resolve(undefined);
      }
    });
  });
}

export async function get(key, fallback) {
  const v = await run("kv", "readonly", (s) => s.get(key));
  if (v !== undefined) return v;
  return memory.kv.has(key) ? memory.kv.get(key) : fallback;
}

export async function set(key, value) {
  memory.kv.set(key, value);
  await run("kv", "readwrite", (s) => s.put(value, key));
}

export async function rootsAll() {
  const list = await run("roots", "readonly", (s) => s.getAll());
  const out = list && list.length ? list : Array.from(memory.roots.values());
  return out.sort((a, b) => (a.addedAt || 0) - (b.addedAt || 0));
}

export async function rootPut(root) {
  memory.roots.set(root.id, root);
  await run("roots", "readwrite", (s) => s.put(root));
}

export async function rootDelete(id) {
  memory.roots.delete(id);
  await run("roots", "readwrite", (s) => s.delete(id));
}
