/* A stand-in for the File System Access API, just enough of it for the scanner and the remover.
 * Listing order is deliberately scrambled so the tests prove the scanner does its own sorting. */

const DAY = 86400000;
export const NOW = Date.UTC(2026, 10, 11, 12, 0, 0);

function domError(name, message) {
  const e = new Error(message || name);
  e.name = name;
  return e;
}

/** Deterministic bytes: the same seed always gives the same content. */
export function bytes(seed, n) {
  const out = new Uint8Array(n);
  let x = (Math.imul(seed + 1, 2654435761) >>> 0) || 1;
  for (let i = 0; i < n; i++) {
    x ^= x << 13; x >>>= 0; x ^= x >>> 17; x ^= x << 5; x >>>= 0;
    out[i] = x & 255;
  }
  return out;
}

export class FakeFile {
  constructor(name, data, lastModified) {
    this.kind = "file";
    this.name = name;
    this.data = data;
    this.lastModified = lastModified;
    this.reads = 0;
  }
  async getFile() {
    this.reads++;
    return new File([this.data], this.name, { lastModified: this.lastModified });
  }
  async isSameEntry(other) { return other === this; }
}

export class FakeDir {
  constructor(name) {
    this.kind = "directory";
    this.name = name;
    this.children = new Map();
    this.removed = [];
    this.failOn = new Map();   // name -> error name, to simulate Android refusing
  }
  async *entries() {
    const names = Array.from(this.children.keys()).sort().reverse();   // not the order the scanner wants
    for (const n of names) yield [n, this.children.get(n)];
  }
  async getDirectoryHandle(name, opts) {
    let c = this.children.get(name);
    if (!c && opts && opts.create) { c = new FakeDir(name); this.children.set(name, c); }
    if (!c || c.kind !== "directory") throw domError("NotFoundError");
    return c;
  }
  async getFileHandle(name) {
    const c = this.children.get(name);
    if (!c || c.kind !== "file") throw domError("NotFoundError");
    return c;
  }
  async removeEntry(name, opts) {
    if (this.failOn.has(name)) throw domError(this.failOn.get(name));
    const c = this.children.get(name);
    if (!c) throw domError("NotFoundError");
    if (c.kind === "directory" && c.children.size && !(opts && opts.recursive)) throw domError("InvalidModificationError");
    this.children.delete(name);
    this.removed.push(name);
  }
  async isSameEntry(other) { return other === this; }
  /** Test helper: does a slash-separated path still exist? */
  has(path) {
    let cur = this;
    for (const part of path.split("/")) { cur = cur.children && cur.children.get(part); if (!cur) return false; }
    return true;
  }
  at(path) {
    let cur = this;
    for (const part of path.split("/")) cur = cur.children.get(part);
    return cur;
  }
}

/**
 * tree("DCIM", { "Camera/a.jpg": { kb: 200, age: 10, seed: 1 }, ... })
 * kb may be fractional; `bytes` gives an exact size; `seed` picks the content; `age` is in days.
 */
export function tree(name, spec, now) {
  const root = new FakeDir(name);
  const base = now == null ? NOW : now;
  let auto = 1000;
  for (const path of Object.keys(spec)) {
    const s = spec[path];
    const parts = path.split("/");
    let dir = root;
    for (const p of parts.slice(0, -1)) {
      if (!dir.children.has(p)) dir.children.set(p, new FakeDir(p));
      dir = dir.children.get(p);
    }
    const size = s.bytes != null ? s.bytes : Math.round((s.kb == null ? 1 : s.kb) * 1024);
    const seed = s.seed == null ? auto++ : s.seed;
    const leaf = parts[parts.length - 1];
    dir.children.set(leaf, new FakeFile(leaf, bytes(seed, size), base - (s.age || 0) * DAY));
  }
  return root;
}

export const root = (id, handle, extra) => Object.assign({ id, name: handle.name, handle }, extra || {});
