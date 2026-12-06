/* ARK Cleanup for Android: removing things, and the lists that leave the app.
 *
 * Android has no shared bin a web page can use, so a removal here is final. Three guards make up
 * for that:
 *   1. only items the scan produced can be removed, through the folder handle the scan read them from
 *   2. a file whose size or date changed since the scan is left alone
 *   3. a duplicate is only removed while another copy is known to remain; if the whole group was
 *      selected, the best copy is kept and reported. Groups of similar photos are guarded the same
 *      way: one photo of each group always stays.
 */

const fail = (error, extra) => Object.assign({ ok: false, freed: 0, error }, extra || {});

export function friendly(e) {
  const name = e && e.name;
  if (name === "NotAllowedError" || name === "SecurityError") return "Android did not allow it. Reconnect the folder and try again.";
  if (name === "NoModificationAllowedError") return "It is read-only or in use right now.";
  if (name === "InvalidModificationError") return "The folder changed while it was being removed.";
  if (name === "NotFoundError") return "It is no longer there.";
  return (e && e.message) || String(e);
}

/** Is this member of a duplicate group still on the phone, unchanged? */
async function stillThere(m) {
  if (!m.parent) return !!m.file;   // a loose file the person picked: ARK Cleanup cannot have removed it
  try {
    const f = await (await m.parent.getFileHandle(m.name)).getFile();
    return f.size === m.size && f.lastModified === m.realMtime;
  } catch (e) {
    return false;
  }
}

/**
 * batch:  items from the scan the person chose
 * groups: result.groups from the scan, or any { key: members, best first } to keep one of each
 * opts:   onProgress, signal, keptNote (what to say about the member that was kept back)
 * Returns { results: [{id, ok, freed, error, kept, note}], freed, removed, failed, kept }.
 */
export async function removeItems(batch, groups, opts) {
  const o = opts || {};
  const results = new Map();
  const order = batch.slice().sort((a, b) => (a.tier - b.tier) || (a.path < b.path ? -1 : a.path > b.path ? 1 : 0));
  const inBatch = new Set(order.map((it) => it.id));

  // Guard 3: never remove the last copy.
  const memberOf = new Map();
  for (const gkey of Object.keys(groups || {})) for (const m of groups[gkey]) memberOf.set(m.id, gkey);
  const touched = new Set();
  for (const it of order) { const g = memberOf.get(it.id); if (g) touched.add(g); }
  for (const gkey of touched) {
    const members = groups[gkey];
    let survivor = false;
    for (const m of members) {
      if (inBatch.has(m.id)) continue;
      if (await stillThere(m)) { survivor = true; break; }
    }
    if (survivor) continue;
    const spare = members.find((m) => inBatch.has(m.id));   // members are listed best copy first
    if (spare) {
      inBatch.delete(spare.id);
      results.set(spare.id, fail(o.keptNote || "Kept: this is the last copy of a file you were also removing as a duplicate.", { kept: true }));
    }
  }

  let done = 0;
  for (const it of order) {
    if (o.signal && o.signal.aborted) break;
    if (o.onProgress) o.onProgress(done, order.length, it);
    done++;
    if (results.has(it.id)) continue;
    if (it.readonly || !it.ref || !it.ref.parent) { results.set(it.id, fail("ARK Cleanup can only look at this one, not remove it.")); continue; }
    try {
      if (it.kind === "dir") {
        await it.ref.parent.removeEntry(it.name, { recursive: true });
      } else {
        let f;
        try { f = await (await it.ref.parent.getFileHandle(it.name)).getFile(); }
        catch (e) {
          if (e && e.name === "NotFoundError") { results.set(it.id, { ok: true, freed: 0, note: "Already gone" }); continue; }
          throw e;
        }
        // Guard 2: it must still be the file that was judged.
        if (f.size !== it.size || f.lastModified !== it.ref.realMtime) { results.set(it.id, fail("It changed since the check, so it was left alone.")); continue; }
        await it.ref.parent.removeEntry(it.name);
      }
      results.set(it.id, { ok: true, freed: it.size });
    } catch (e) {
      if (e && e.name === "NotFoundError") results.set(it.id, { ok: true, freed: 0, note: "Already gone" });
      else results.set(it.id, fail(friendly(e)));
    }
  }

  const out = [];
  let freed = 0, removed = 0, failed = 0, kept = 0;
  for (const it of order) {
    const r = results.get(it.id);
    if (!r) continue;   // stopped before reaching it
    out.push(Object.assign({ id: it.id }, r));
    if (r.ok) { removed++; freed += r.freed; } else if (r.kept) kept++; else failed++;
  }
  return { results: out, freed, removed, failed, kept };
}

function csvCell(v) {
  const s = String(v == null ? "" : v);
  return /[",\n]/.test(s) ? '"' + s.replace(/"/g, '""') + '"' : s;
}

/** The full list as CSV: tier, group, kind, size, age, path, why. */
export function toCsv(items) {
  const rows = [["tier", "belongs_to", "kind", "size_bytes", "age_days", "files", "path", "why", "after_removing", "hidden"]];
  for (const it of items) rows.push([it.tier, it.owner, it.label, it.size, it.ageDays, it.files, it.path, it.reason, it.after, it.keep ? "yes" : ""]);
  return rows.map((r) => r.map(csvCell).join(",")).join("\r\n") + "\r\n";
}

/** A plain-text list to work through in the Files or Gallery app, grouped by folder. */
export function checklist(items, human) {
  const fmt = human || ((n) => n + " bytes");
  const byFolder = new Map();
  let total = 0;
  for (const it of items) {
    const cut = it.path.lastIndexOf("/");
    const folder = cut > 0 ? it.path.slice(0, cut) : "(top folder)";
    if (!byFolder.has(folder)) byFolder.set(folder, []);
    byFolder.get(folder).push(it);
    total += it.size;
  }
  const lines = ["ARK Cleanup checklist: " + items.length + (items.length === 1 ? " item, " : " items, ") + fmt(total),
    "Remove these in your Files or Gallery app. They go to its bin for 30 days.", ""];
  for (const folder of Array.from(byFolder.keys()).sort()) {
    lines.push(folder);
    for (const it of byFolder.get(folder)) lines.push("  [ ] " + it.name + (it.kind === "dir" ? "/" : "") + "  (" + fmt(it.size) + ", " + it.label.toLowerCase() + ")");
    lines.push("");
  }
  return lines.join("\n");
}
