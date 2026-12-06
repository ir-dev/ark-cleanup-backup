/* ARK Cleanup screen: polls /api/state, renders the ranked list, deletes what you tick. */
(function () {
  "use strict";
  const TOKEN = window.ARK_CLEANUP.token;
  const $ = (id) => document.getElementById(id);
  const state = { data: null, selected: new Set(), tier: 0, category: "", sort: "priority", minSize: 104857600,
                  search: "", showKept: false, limit: 300, preselected: false, pollTimer: null };

  // ---------------------------------------------------------------- api
  async function api(path, body, method) {
    const opts = { method: method || (body ? "POST" : "GET"), headers: { "X-Ark-Cleanup-Token": TOKEN } };
    if (body) { opts.headers["Content-Type"] = "application/json"; opts.body = JSON.stringify(body); }
    const res = await fetch(path, opts);
    const json = await res.json().catch(() => ({}));
    if (!res.ok) throw new Error(json.error || ("HTTP " + res.status));
    return json;
  }

  function human(n) {
    const u = ["B", "KB", "MB", "GB", "TB"]; let i = 0; n = Number(n) || 0;
    while (n >= 1024 && i < u.length - 1) { n /= 1024; i++; }
    return (i === 0 ? n.toFixed(0) : n.toFixed(1).replace(/\.0$/, "")) + " " + u[i];
  }
  function age(days) {
    if (days < 1) return "today";
    if (days < 60) return days + " d";
    if (days < 730) return Math.round(days / 30) + " mo";
    return (days / 365).toFixed(1) + " y";
  }
  function esc(s) { return String(s).replace(/[&<>"']/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c])); }
  function splitPath(p) {
    const sep = p.includes("\\") && !p.includes("/") ? "\\" : "/";
    const i = p.lastIndexOf(sep);
    return [p.slice(0, i + 1), p.slice(i + 1) || p];
  }
  function toast(msg, ms) {
    const t = $("toast"); t.textContent = msg; t.hidden = false;
    clearTimeout(toast.timer); toast.timer = setTimeout(() => { t.hidden = true; }, ms || 4000);
  }

  // ---------------------------------------------------------------- state
  async function refresh() {
    try {
      const data = await api("/api/state?t=" + encodeURIComponent(TOKEN));
      state.data = data;
      render();
      if (data.scan.status === "running") {
        state.pollTimer = setTimeout(refresh, 1200);
      } else if (!state.preselected && data.scan.status === "done") {
        state.preselected = true;
        selectTier(["1"]);
        render();
      }
    } catch (e) {
      $("status").textContent = "Lost contact with the local server: " + e.message;
      $("status").className = "status error";
      state.pollTimer = setTimeout(refresh, 3000);
    }
  }

  function live(it) { return !it.status || it.status.startsWith("error"); }

  function visibleItems() {
    const d = state.data; if (!d) return [];
    const q = state.search.trim().toLowerCase();
    let items = d.items.filter((it) => {
      if (!state.showKept && it.keep) return false;
      if (state.tier && it.tier !== state.tier) return false;
      if (state.category && it.category !== state.category) return false;
      if (it.size < state.minSize && live(it)) return false;
      if (q && !(it.path.toLowerCase().includes(q) || it.reason.toLowerCase().includes(q) || it.label.toLowerCase().includes(q))) return false;
      return true;
    });
    const cmp = {
      priority: (a, b) => a.tier - b.tier || b.size - a.size || a.path.localeCompare(b.path),
      score: (a, b) => b.score - a.score || a.path.localeCompare(b.path),
      size: (a, b) => b.size - a.size || a.path.localeCompare(b.path),
      age: (a, b) => b.age_days - a.age_days || b.size - a.size || a.path.localeCompare(b.path),
      path: (a, b) => a.path.localeCompare(b.path),
    }[state.sort];
    return items.sort(cmp);
  }

  function selectTier(tiers) {
    const d = state.data; if (!d) return;
    state.selected = new Set();
    d.items.forEach((it) => { if (tiers.includes(String(it.tier)) && !it.keep && live(it)) state.selected.add(it.id); });
  }

  // ---------------------------------------------------------------- render
  function render() {
    const d = state.data; if (!d) return;
    // disk
    const disk = d.disk;
    if (disk.total) {
      const pct = Math.round(100 * disk.used / disk.total);
      $("diskBar").style.width = pct + "%";
      $("diskText").textContent = human(disk.used) + " used · " + human(disk.free) + " free of " + human(disk.total) + " (" + pct + "%)";
    }
    // status
    const s = d.scan; const st = $("status");
    if (s.status === "running") {
      st.className = "status";
      st.textContent = "Scanning " + (s.phase ? s.phase.toLowerCase() : "") + " · " + s.files.toLocaleString() + " files · " + s.elapsed + " s · " + (s.current || "");
    } else if (s.status === "done") {
      st.className = "status done";
      st.textContent = "Scan finished in " + s.elapsed + " s · " + s.files.toLocaleString() + " files looked at · " + d.items.length + " items · up to " + human(d.totals.all.size) + " reclaimable";
    } else if (s.status === "error") {
      st.className = "status error"; st.textContent = "Scan failed: " + s.error;
    } else { st.className = "status"; st.textContent = "Idle"; }
    $("rescan").disabled = s.status === "running";
    // tiles
    [1, 2, 3].forEach((t) => {
      const b = d.totals.by_tier[t];
      $("tile" + t).textContent = human(b.size);
      $("tile" + t + "c").textContent = b.count + " items · " + d.tier_labels[t].toLowerCase();
      document.querySelector('.tile[data-tier="' + t + '"]').classList.toggle("active", state.tier === t);
    });
    // categories
    const sel = $("category");
    if (sel.options.length <= 1) {
      Object.keys(d.categories).sort((a, b) => d.categories[a].tier - d.categories[b].tier || d.categories[a].label.localeCompare(d.categories[b].label))
        .forEach((k) => { const o = document.createElement("option"); o.value = k; o.textContent = "T" + d.categories[k].tier + " · " + d.categories[k].label; sel.appendChild(o); });
    }
    renderRows();
    renderSelection();
    renderHints();
    $("exportCsv").href = "/api/export?format=csv&t=" + encodeURIComponent(TOKEN);
  }

  function renderRows() {
    const items = visibleItems();
    const rows = items.slice(0, state.limit);
    const tb = $("rows");
    const html = rows.map((it) => {
      const [dir, name] = splitPath(it.path);
      const cls = (it.keep ? "kept " : "") + (it.status && !it.status.startsWith("error") ? "gone" : "");
      const err = it.status && it.status.startsWith("error") ? '<span class="err">' + esc(it.status) + "</span>" : "";
      const gone = it.status && !it.status.startsWith("error") ? '<span class="err" style="color:var(--t1)">' + esc(it.status) + "</span>" : "";
      const dup = it.group ? ' <span class="dir">· group ' + esc(it.group.slice(-6)) + "</span>" : "";
      return '<tr class="' + cls + '" data-id="' + it.id + '">' +
        '<td class="c"><input type="checkbox" ' + (state.selected.has(it.id) ? "checked" : "") + (it.keep || !live(it) ? " disabled" : "") + "></td>" +
        '<td><div class="name">' + esc(name) + (it.kind !== "file" ? " /" : "") + '</div><div class="dir">' + esc(dir) + (it.files > 1 ? " · " + it.files.toLocaleString() + " files" : "") + dup + "</div>" + err + gone + "</td>" +
        '<td><span class="badge t' + it.tier + '">' + esc(it.label) + "</span></td>" +
        '<td class="reason">' + esc(it.reason) + "<small>" + esc(it.fix) + "</small></td>" +
        '<td class="num">' + human(it.size) + "</td>" +
        '<td class="num" title="last used">' + age(it.age_days) + "</td>" +
        '<td class="act"><button data-act="reveal" title="Show in file manager">Show</button><button data-act="keep">' + (it.keep ? "Unkeep" : "Keep") + "</button></td></tr>";
    }).join("");
    tb.innerHTML = html || '<tr><td colspan="7" style="color:var(--muted);text-align:center;padding:24px">' + (state.data.scan.status === "running" ? "Collecting…" : "Nothing matches these filters.") + "</td></tr>";
    $("more").hidden = items.length <= state.limit;
    $("shown").textContent = items.length ? "Showing " + Math.min(state.limit, items.length) + " of " + items.length + " items" : "";
    const allChecked = rows.length > 0 && rows.every((it) => state.selected.has(it.id) || it.keep || !live(it));
    $("checkAll").checked = allChecked;
  }

  function renderSelection() {
    const d = state.data; let size = 0, count = 0, t3 = 0;
    d.items.forEach((it) => { if (state.selected.has(it.id) && live(it) && !it.keep) { size += it.size; count++; if (it.tier === 3) t3++; } });
    $("selSize").textContent = human(size);
    $("selCount").textContent = count ? count + " items" + (t3 ? " · " + t3 + " need review" : "") : "nothing selected";
    $("deleteBtn").disabled = count === 0 || d.scan.status === "running";
  }

  function renderHints() {
    const box = $("hintCards"); const hints = state.data.hints || [];
    if (box.dataset.done === "1" || !hints.length) return;
    box.dataset.done = "1";
    box.innerHTML = hints.map((h) => '<div class="hint" data-id="' + h.id + '"><b>' + esc(h.title) + "</b>" +
      (h.cmd ? "<code>" + esc(h.cmd) + "</code>" : "") + (h.note ? '<div class="note">' + esc(h.note) + "</div>" : "") +
      (h.cmd ? '<div class="row"><button class="ghost" data-act="copy">Copy</button>' + (h.runnable ? '<button data-act="run">Run</button>' : '<span class="note">run this one yourself (needs admin or a terminal)</span>') + "</div>" : "") +
      "<pre hidden></pre></div>").join("");
  }

  // ---------------------------------------------------------------- events
  $("rescan").onclick = async () => {
    try { await api("/api/scan", {}); state.preselected = false; state.selected = new Set(); clearTimeout(state.pollTimer); refresh(); }
    catch (e) { toast(e.message); }
  };
  document.querySelectorAll(".tile[data-tier]").forEach((b) => b.onclick = () => { const t = Number(b.dataset.tier); state.tier = state.tier === t ? 0 : t; state.limit = 300; render(); });
  $("search").oninput = (e) => { state.search = e.target.value; state.limit = 300; renderRows(); };
  $("category").onchange = (e) => { state.category = e.target.value; state.limit = 300; renderRows(); };
  $("sort").onchange = (e) => { state.sort = e.target.value; renderRows(); };
  $("minSize").onchange = (e) => { state.minSize = Number(e.target.value); state.limit = 300; renderRows(); };
  $("showKept").onchange = (e) => { state.showKept = e.target.checked; renderRows(); };
  $("more").onclick = () => { state.limit += 500; renderRows(); };
  $("checkAll").onchange = (e) => {
    visibleItems().slice(0, state.limit).forEach((it) => { if (it.keep || !live(it)) return; if (e.target.checked) state.selected.add(it.id); else state.selected.delete(it.id); });
    renderRows(); renderSelection();
  };
  document.querySelectorAll("[data-select]").forEach((b) => b.onclick = () => {
    const which = b.dataset.select;
    if (which === "none") state.selected = new Set();
    else if (which === "visible") visibleItems().forEach((it) => { if (!it.keep && live(it)) state.selected.add(it.id); });
    else selectTier(which.split(""));
    renderRows(); renderSelection();
  });
  $("rows").addEventListener("change", (e) => {
    if (e.target.type !== "checkbox") return;
    const id = e.target.closest("tr").dataset.id;
    if (e.target.checked) state.selected.add(id); else state.selected.delete(id);
    renderSelection();
  });
  $("rows").addEventListener("click", async (e) => {
    const btn = e.target.closest("button"); if (!btn) return;
    const id = btn.closest("tr").dataset.id; const it = state.data.items.find((x) => x.id === id); if (!it) return;
    try {
      if (btn.dataset.act === "reveal") await api("/api/reveal", { id });
      if (btn.dataset.act === "keep") {
        const r = await api("/api/keep", { id, keep: !it.keep });
        it.keep = r.keep; if (it.keep) state.selected.delete(id);
        await refresh();
      }
    } catch (err) { toast(err.message); }
  });
  $("hintCards").addEventListener("click", async (e) => {
    const btn = e.target.closest("button"); if (!btn) return;
    const card = btn.closest(".hint"); const id = card.dataset.id; const pre = card.querySelector("pre");
    const hint = state.data.hints.find((h) => h.id === id);
    if (btn.dataset.act === "copy") { try { await navigator.clipboard.writeText(hint.cmd); toast("Copied: " + hint.cmd); } catch (_) { toast(hint.cmd, 8000); } return; }
    if (btn.dataset.act === "run") {
      if (!confirm("Run now?\n\n" + hint.cmd + (hint.note ? "\n\n" + hint.note : ""))) return;
      btn.disabled = true; btn.textContent = "Running…"; pre.hidden = false; pre.textContent = "…";
      try {
        const r = await api("/api/hint", { id });
        pre.textContent = (r.output || "(no output)") + "\n\nexit code " + r.code + " · freed " + human(r.freed);
        state.data.disk = r.disk; render(); toast("Freed " + human(r.freed));
      } catch (err) { pre.textContent = err.message; }
      btn.disabled = false; btn.textContent = "Run";
    }
  });

  // ---------------------------------------------------------------- delete modal
  const modal = $("modal");
  function selectedItems() { return state.data.items.filter((it) => state.selected.has(it.id) && live(it) && !it.keep); }
  $("deleteBtn").onclick = () => {
    const items = selectedItems(); if (!items.length) return;
    const by = { 1: [0, 0], 2: [0, 0], 3: [0, 0] }; let size = 0;
    items.forEach((it) => { by[it.tier][0]++; by[it.tier][1] += it.size; size += it.size; });
    $("mSummary").innerHTML = "<b>" + items.length + " items · " + human(size) + "</b><br>" +
      [1, 2, 3].filter((t) => by[t][0]).map((t) => '<span class="badge t' + t + '">' + state.data.tier_labels[t] + "</span> " + by[t][0] + " items · " + human(by[t][1])).join("<br>");
    const hasTrash = items.some((it) => it.kind === "trash");
    $("mWarn").hidden = !(by[3][0] || hasTrash);
    $("mWarn").textContent = (by[3][0] ? by[3][0] + " selected item(s) are in the review tier: large files only you can judge. " : "") +
      (hasTrash ? "The Trash itself is emptied permanently whichever mode you pick." : "");
    $("mResult").hidden = true; $("mEmptyTrash").hidden = true; $("mConfirm").hidden = false; $("mConfirm").disabled = false; $("mConfirm").textContent = "Delete";
    $("mCancel").textContent = "Cancel";
    modal.hidden = false;
  };
  $("mCancel").onclick = () => { modal.hidden = true; };
  $("mConfirm").onclick = async () => {
    const items = selectedItems(); const mode = document.querySelector('input[name="mode"]:checked').value;
    $("mConfirm").disabled = true; $("mConfirm").textContent = "Working…";
    try {
      const r = await api("/api/delete", { ids: items.map((it) => it.id), mode });
      const ok = r.results.filter((x) => x.ok), bad = r.results.filter((x) => !x.ok);
      $("mResult").hidden = false;
      $("mResult").textContent = ok.length + " removed (" + r.freed_human + ")" + (mode === "trash" ? " · moved to Trash, empty it to reclaim the space" : "") +
        (bad.length ? "\n\n" + bad.length + " failed:\n" + bad.map((x) => { const it = state.data.items.find((y) => y.id === x.id); return "  " + (it ? it.path : x.id) + " — " + x.error; }).join("\n") : "");
      $("mEmptyTrash").hidden = !(mode === "trash" && ok.length);
      $("mConfirm").hidden = true; $("mCancel").textContent = "Close";
      state.selected = new Set();
      await refresh();
    } catch (e) { $("mResult").hidden = false; $("mResult").textContent = e.message; $("mConfirm").disabled = false; $("mConfirm").textContent = "Delete"; }
  };
  $("mEmptyTrash").onclick = async () => {
    if (!confirm("Empty the Trash now? This cannot be undone.")) return;
    $("mEmptyTrash").disabled = true;
    try { const r = await api("/api/empty-trash", {}); toast("Trash emptied · freed " + human(r.freed) + (r.errors.length ? " · " + r.errors.length + " errors" : "")); await refresh(); }
    catch (e) { toast(e.message); }
    $("mEmptyTrash").disabled = false; $("mEmptyTrash").hidden = true;
  };
  modal.addEventListener("click", (e) => { if (e.target === modal && !$("mConfirm").disabled) modal.hidden = true; });

  refresh();
})();
