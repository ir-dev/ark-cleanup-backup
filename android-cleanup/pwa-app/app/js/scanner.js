/* ARK Cleanup for Android: the scanner.
 *
 * Works on anything shaped like the File System Access API (a directory handle with entries(),
 * a file handle with getFile()), so the same code runs on a folder the person granted in Chrome,
 * on the sample files in the browser's private storage, and on the fake tree the tests build.
 *
 * Six fixed phases, no sampling, sorted traversal: the same folders always give the same list.
 *   0 open      list the top of every granted folder; a folder granted twice is taken once
 *   1 walk      visit every folder in name order; cache-like folders become one item, unvisited
 *   2 measure   size up those folder items
 *   3 classify  one rule per file, first match wins (rules.js)
 *   4 duplicates  same size -> same first/last 64 KB -> same whole content; one copy always stays
 *   5 finalize  hidden items, friendly names, totals, order (tier, then size, then path)
 *
 * Besides the suggestions it hands back every duplicate group in full (the Duplicate files screen
 * lets the person pick the copy that stays) and the photos that may take part in a search for
 * similar photos (similar.js). Both cost nothing extra: the walk has already seen them.
 */
import { DEFAULTS, PLAIN, LEAVE, classifyDir, classifyFile, isProtected, ownerOf, keeperRank, mediaKind } from "./rules.js";
import { sampleKey, fullKey } from "./hash.js";
import { isCandidate } from "./similar.js";

const DAY = 86400000;

export class ScanStopped extends Error {
  constructor() { super("The check was stopped."); this.name = "ScanStopped"; }
}

/** An item can still be acted on unless it was removed (a failed removal can be retried). */
export function live(it) { return !it.status || it.status.startsWith("error"); }

export function totalsOf(items) {
  const t = { all: { size: 0, count: 0 }, byTier: { 1: { size: 0, count: 0 }, 2: { size: 0, count: 0 }, 3: { size: 0, count: 0 } } };
  for (const it of items) {
    if (it.keep || !live(it)) continue;
    t.all.size += it.size; t.all.count++;
    t.byTier[it.tier].size += it.size; t.byTier[it.tier].count++;
  }
  return t;
}

async function mapLimit(list, limit, fn) {
  let next = 0;
  const run = async () => { while (next < list.length) { const k = next++; await fn(list[k], k); } };
  await Promise.all(Array.from({ length: Math.max(1, Math.min(limit, list.length)) }, run));
}

const cmp = (a, b) => (a < b ? -1 : a > b ? 1 : 0);
const message = (e) => (e && e.message) || String(e);

async function listDir(handle) {
  const out = [];
  for await (const entry of handle.entries()) out.push(entry);
  out.sort((a, b) => cmp(a[0], b[0]));
  return out;
}

/** Names and kinds of what a folder holds: enough to recognise the same folder reached twice. */
function signature(entries) {
  return entries.map(([name, h]) => (h.kind === "directory" ? "d:" : "f:") + name).join("\n");
}

/**
 * roots: [{ id, name, handle }]                    a granted folder
 *        [{ id, name, files: File[], readonly }]   loose files the person picked (can be read, not removed)
 *        optional per root: opts (threshold overrides), mtimes (Map of relative path -> ms, used by the sample)
 * options: thresholds from rules.DEFAULTS, plus now, keep (Set of paths), signal ({aborted}), onProgress, concurrency
 */
export async function scan(roots, options) {
  const base = Object.assign({}, DEFAULTS, options || {});
  const now = base.now == null ? Date.now() : base.now;
  const signal = base.signal || { aborted: false };
  const keep = base.keep || new Set();
  const workers = Math.max(1, base.concurrency || 4);
  const started = Date.now();
  const st = { phase: "Opening folders", files: 0, dirs: 0, bytes: 0, current: "" };
  const emit = () => { if (base.onProgress) base.onProgress(Object.assign({}, st)); };
  const check = () => { if (signal.aborted) throw new ScanStopped(); };

  const records = [];   // every file seen, outside the folder items
  const folders = [];   // folders taken whole
  const errors = [];
  const rootStats = [];
  let overlaps = 0;
  let aliases = 0;

  // ---------------------------------------------------------------- phase 0: open
  const opened = [];
  for (const root of roots) {
    check();
    const rs = { id: root.id, name: root.name, files: 0, bytes: 0, error: "", skipped: "" };
    rootStats.push(rs);
    if (root.files) { opened.push({ root, rs, loose: true }); continue; }
    try {
      const entries = await listDir(root.handle);
      opened.push({ root, rs, entries, sig: signature(entries) });
    } catch (e) {
      rs.error = message(e);
    }
  }
  // The same folder granted twice would make every file look like its own duplicate.
  const firstWith = new Map();
  const sigsByName = new Map();
  for (const op of opened) {
    if (op.loose) continue;
    const key = op.root.name.toLowerCase() + "\n" + op.sig;
    if (firstWith.has(key)) { op.skip = true; op.rs.skipped = "Same folder as “" + firstWith.get(key) + "”"; continue; }
    firstWith.set(key, op.root.name);
    const low = op.root.name.toLowerCase();
    if (!sigsByName.has(low)) sigsByName.set(low, []);
    sigsByName.get(low).push({ rootId: op.root.id, sig: op.sig });
  }

  // ---------------------------------------------------------------- phase 1: walk
  st.phase = "Looking through folders";
  emit();
  for (const op of opened) {
    check();
    if (op.skip) continue;
    const root = op.root, rs = op.rs;
    const ro = Object.assign({}, base, root.opts || {});

    if (op.loose) {
      for (const file of root.files) {
        records.push({ root, ro, segs: [root.name], name: file.name, size: file.size, mtime: file.lastModified, realMtime: file.lastModified,
          parent: null, handle: null, file, siblings: null });
        st.files++; st.bytes += file.size; rs.files++; rs.bytes += file.size;
      }
      emit();
      continue;
    }

    const stack = [{ handle: root.handle, segs: [root.name], entries: op.entries }];
    while (stack.length) {
      check();
      const dir = stack.pop();
      let entries = dir.entries;
      if (!entries) {
        try { entries = await listDir(dir.handle); }
        catch (e) { errors.push({ path: dir.segs.join("/"), error: message(e) }); continue; }
        // A folder that is also granted on its own is left to that grant.
        const same = sigsByName.get(dir.segs[dir.segs.length - 1].toLowerCase());
        if (same) { const sig = signature(entries); if (same.some((x) => x.rootId !== root.id && x.sig === sig)) { overlaps++; continue; } }
      }
      st.dirs++;
      st.current = dir.segs.join("/");
      const siblings = new Set(entries.map((e) => e[0].toLowerCase()));
      const files = [];
      const subs = [];
      for (const [name, h] of entries) {
        if (h.kind === "directory") {
          const found = classifyDir(dir.segs, name, ro);
          if (found) folders.push({ root, ro, rs, segs: dir.segs, name, parent: dir.handle, handle: h, hit: found });
          else subs.push({ handle: h, segs: dir.segs.concat(name) });
        } else {
          files.push([name, h]);
        }
      }
      await mapLimit(files, workers, async ([name, h]) => {
        check();
        let f;
        try { f = await h.getFile(); }
        catch (e) { errors.push({ path: dir.segs.concat(name).join("/"), error: message(e) }); return; }
        const rel = dir.segs.slice(1).concat(name).join("/");
        const mtime = root.mtimes && root.mtimes.has(rel) ? root.mtimes.get(rel) : f.lastModified;
        records.push({ root, ro, segs: dir.segs, name, size: f.size, mtime, realMtime: f.lastModified, parent: dir.handle, handle: h, file: null, siblings });
        st.files++; st.bytes += f.size; rs.files++; rs.bytes += f.size;
        if (st.files % 40 === 0) emit();
      });
      for (let i = subs.length - 1; i >= 0; i--) stack.push(subs[i]);
      emit();
    }
  }

  // ---------------------------------------------------------------- phase 2: measure folder items
  st.phase = "Measuring temporary folders";
  emit();
  async function measure(handle, fo) {
    let entries;
    try { entries = await listDir(handle); } catch (e) { return; }
    const files = entries.filter((e) => e[1].kind !== "directory");
    await mapLimit(files, workers, async ([, h]) => {
      check();
      try {
        const f = await h.getFile();
        fo.size += f.size; fo.files++; fo.mtime = Math.max(fo.mtime, f.lastModified);
        st.files++; st.bytes += f.size; fo.rs.files++; fo.rs.bytes += f.size;
      } catch (e) { /* unreadable scraps still go with the folder */ }
    });
    for (const [, h] of entries) if (h.kind === "directory") { check(); await measure(h, fo); }
  }
  for (const fo of folders) {
    check();
    fo.size = 0; fo.files = 0; fo.mtime = 0;
    st.current = fo.segs.concat(fo.name).join("/");
    await measure(fo.handle, fo);
    if (!fo.mtime) fo.mtime = now;
    emit();
  }

  // ---------------------------------------------------------------- phase 3: classify
  st.phase = "Sorting what was found";
  st.current = "";
  emit();
  for (const r of records) r.path = r.segs.concat(r.name).join("/");
  records.sort((a, b) => cmp(a.path, b.path) || cmp(a.root.id, b.root.id));
  for (const r of records) {
    r.ageDays = Math.max(0, Math.floor((now - r.mtime) / DAY));
    r.protected = isProtected(r.segs, r.name);
    r.leave = false;
    r.hit = null;
    if (r.protected || r.size === 0) continue;
    const found = classifyFile({ segs: r.segs, name: r.name, size: r.size, ageDays: r.ageDays, siblings: r.siblings }, r.ro);
    if (found === LEAVE) r.leave = true; else r.hit = found;
  }

  // ---------------------------------------------------------------- phase 4: duplicates
  st.phase = "Looking for duplicate copies";
  emit();
  const groups = {};
  const bySize = new Map();
  for (const r of records) {
    if (r.leave || r.size < r.ro.dupMinBytes || r.size > r.ro.dupFullMaxBytes) continue;
    if (r.hit && PLAIN[r.hit.category].tier === 1) continue;   // scraps go anyway and must never be the copy that stays
    if (!bySize.has(r.size)) bySize.set(r.size, []);
    bySize.get(r.size).push(r);
  }
  const fileOf = async (r) => {
    const f = r.file || await r.handle.getFile();
    if (f.size !== r.size) throw new Error("changed during the check");
    return f;
  };
  const groupBy = (pairs) => {
    const m = new Map();
    for (const [r, k] of pairs) { if (k == null) continue; if (!m.has(k)) m.set(k, []); m.get(k).push(r); }
    return m;
  };
  const sizes = Array.from(bySize.keys()).sort((a, b) => b - a);
  for (const size of sizes) {
    check();
    // One file reached through two granted folders has the same name and timestamp in both. It is
    // one file, not two, so only the first sighting counts and the other is not offered at all.
    const first = new Map();
    const members = [];
    for (const r of bySize.get(size)) {
      const k = r.name + "\n" + r.realMtime;
      const prev = first.get(k);
      if (prev && prev.root !== r.root) { r.alias = true; r.hit = null; aliases++; continue; }
      if (!prev) first.set(k, r);
      members.push(r);
    }
    if (members.length < 2) continue;

    const sampled = [];
    await mapLimit(members, Math.min(workers, 3), async (r) => {
      check();
      st.current = r.path;
      try { sampled.push([r, await sampleKey(await fileOf(r))]); } catch (e) { /* unreadable: cannot be proven a duplicate */ }
    });
    emit();
    for (const [skey, some] of groupBy(sampled)) {
      if (some.length < 2) continue;
      let finals;
      if (skey.startsWith("w:")) {
        finals = new Map([[skey, some]]);
      } else {
        const full = [];
        await mapLimit(some, Math.min(workers, 2), async (r) => {
          check();
          st.current = r.path;
          try { full.push([r, await fullKey(await fileOf(r), check)]); } catch (e) { if (e instanceof ScanStopped) throw e; }
          emit();
        });
        finals = groupBy(full);
      }
      for (const [fkey, same] of finals) {
        if (same.length < 2) continue;
        same.sort((a, b) => (Number(b.protected) - Number(a.protected)) || (keeperRank(a.segs, a.name) - keeperRank(b.segs, b.name)) ||
          (a.mtime - b.mtime) || cmp(a.path, b.path) || cmp(a.root.id, b.root.id));
        const keeper = same[0];
        const gkey = size + ":" + fkey;
        groups[gkey] = same;
        keeper.dupKeeper = gkey;
        for (const r of same.slice(1)) {
          if (r.protected) continue;
          r.hit = { category: "duplicate", reason: "Exactly the same as " + keeper.path + ", which stays" };
          r.dup = gkey;
        }
      }
    }
  }

  // ---------------------------------------------------------------- phase 5: finalize
  st.phase = "Finishing";
  st.current = "";
  emit();
  const idOf = (r) => r.root.id + ":" + (r.path || r.segs.concat(r.name).join("/"));
  const items = [];
  const push = (r, kind) => {
    const plain = PLAIN[r.hit.category];
    const path = r.path || r.segs.concat(r.name).join("/");
    items.push({
      id: idOf(r), key: path, rootId: r.root.id, path, name: r.name, kind,
      size: r.size, files: kind === "dir" ? r.files : 1, mtime: r.mtime,
      ageDays: Math.max(0, Math.floor((now - r.mtime) / DAY)),
      tier: plain.tier, category: r.hit.category, label: plain.label, what: plain.what, after: plain.after, reason: r.hit.reason,
      owner: ownerOf(r.segs, r.name, r.hit.category),
      keep: keep.has(path), readonly: !!(r.root.readonly || !r.parent), dup: r.dup || "", copies: 0,
      media: kind === "file" ? mediaKind(r.name) : "", status: "",
      ref: { parent: r.parent, handle: r.handle, file: r.file || null, realMtime: r.realMtime },
    });
  };
  for (const fo of folders) if (fo.size > 0 || fo.files > 0) push(fo, "dir");
  for (const r of records) if (r.hit) push(r, "file");
  items.sort((a, b) => (a.tier - b.tier) || (b.size - a.size) || cmp(a.path, b.path) || cmp(a.id, b.id));

  // Every member of every duplicate group, kept copies included, for the last-copy guard.
  const outGroups = {};
  for (const gkey of Object.keys(groups)) {
    outGroups[gkey] = groups[gkey].map((r) => ({ id: idOf(r), rootId: r.root.id, path: r.path, name: r.name, size: r.size, mtime: r.mtime, realMtime: r.realMtime,
      protected: r.protected, readonly: !!(r.root.readonly || !r.parent), media: mediaKind(r.name), parent: r.parent, file: r.file || null }));
  }

  // The photos a search for similar ones may compare, in path order.
  const photos = [];
  for (const r of records) {
    if (!isCandidate(r)) continue;
    photos.push({
      id: idOf(r), key: r.path, rootId: r.root.id, path: r.path, name: r.name, kind: "file", size: r.size, files: 1, mtime: r.mtime,
      ageDays: Math.max(0, Math.floor((now - r.mtime) / DAY)), media: "image", readonly: !!(r.root.readonly || !r.parent),
      rank: keeperRank(r.segs, r.name), owner: ownerOf(r.segs, r.name, ""),
      ref: { parent: r.parent, handle: r.handle, file: r.file || null, realMtime: r.realMtime },
    });
  }
  const byId = new Map(items.map((it) => [it.id, it]));
  for (const gkey of Object.keys(outGroups)) {
    const keeper = byId.get(outGroups[gkey][0].id);
    if (keeper) keeper.copies = outGroups[gkey].length - 1;
  }

  return {
    items,
    groups: outGroups,
    photos,
    totals: totalsOf(items),
    stats: { files: st.files, dirs: st.dirs, bytes: st.bytes, elapsedMs: Date.now() - started, roots: rootStats, overlaps, aliases, errors },
  };
}
