/* ARK Cleanup guided screen. Talks to the Flask API, groups items by the app they belong to. */
(function () {
  "use strict";
  const CFG = window.ARK_CLEANUP;
  const $ = (id) => document.getElementById(id);
  const S = { data: null, selected: new Set(), view: "home", tier: 1, search: "", showKept: false, open: new Set(), poll: null, hintsDone: false, quit: false };

  // ---------------------------------------------------------------- helpers
  // How this Mac writes the time, 12-hour (7:42 PM) or 24-hour (19:42), so the server says "today at ..." the same way.
  const CLOCK = (() => {
    try {
      const o = new Intl.DateTimeFormat(undefined, { hour: "numeric" }).resolvedOptions();
      return (o.hourCycle ? o.hourCycle === "h11" || o.hourCycle === "h12" : !!o.hour12) ? "12" : "24";
    } catch (_) { return "24"; }
  })();
  async function api(path, body) {
    const opts = { method: body ? "POST" : "GET", headers: { "X-Ark-Cleanup-Token": CFG.token, "X-Ark-Clock": CLOCK } };
    if (body) { opts.headers["Content-Type"] = "application/json"; opts.body = JSON.stringify(body); }
    const res = await fetch(path, opts);
    const json = await res.json().catch(() => ({}));
    if (!res.ok) { const err = new Error(json.error || ("Something went wrong (" + res.status + ")")); err.code = json.code || ""; err.data = json; throw err; }
    return json;
  }
  function human(n) {
    const u = ["B", "KB", "MB", "GB", "TB"]; let i = 0; n = Number(n) || 0;
    while (n >= 1024 && i < u.length - 1) { n /= 1024; i++; }
    return (i === 0 ? n.toFixed(0) : n.toFixed(n >= 100 ? 0 : 1).replace(/\.0$/, "")) + " " + u[i];
  }
  function ago(days) {
    if (days < 1) return "used today";
    if (days === 1) return "used yesterday";
    if (days < 31) return "unused for " + days + " days";
    if (days < 365) return "unused for " + Math.round(days / 30) + " months";
    return "unused for " + (days / 365).toFixed(1).replace(/\.0$/, "") + " years";
  }
  function esc(s) { return String(s).replace(/[&<>"']/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c])); }
  function base(p) { const s = p.includes("\\") && !p.includes("/") ? "\\" : "/"; const t = p.replace(/[\\/]+$/, ""); return t.slice(t.lastIndexOf(s) + 1) || p; }
  function hue(str) { let h = 0; for (let i = 0; i < str.length; i++) h = (h * 31 + str.charCodeAt(i)) >>> 0; return h % 360; }
  function live(it) { return !it.status || it.status.startsWith("error"); }
  function toast(msg, ms) { const t = $("toast"); t.textContent = msg; t.hidden = false; clearTimeout(toast.t); toast.t = setTimeout(() => { t.hidden = true; }, ms || 4000); }
  function plural(n, word) { return n + " " + word + (n === 1 ? "" : "s"); }

  // ---------------------------------------------------------------- data
  async function refresh() {
    clearTimeout(S.poll);
    if (S.quit) return;
    try {
      const first = !S.data;
      S.data = await api("/api/state");
      if (first) applyHash();   // opens the list a #tier-N address asks for
      render();                 // always: a page opened after the scan finished gets no second poll to draw it
      if (S.data.scan.status === "running") S.poll = setTimeout(refresh, 1200);
    } catch (e) {
      $("heroTitle").textContent = "Lost contact with ARK Cleanup";
      $("heroSub").textContent = (CFG.app_mode ? "ARK Cleanup has stopped. Open it again from your Applications folder. " : "Is the app still running in the terminal? ") + e.message;
      S.poll = setTimeout(refresh, 3000);
    }
  }
  function tierItems(t) { return S.data.items.filter((it) => it.tier === t && live(it) && (S.showKept || !it.keep)); }
  function selectedItems() { return S.data.items.filter((it) => S.selected.has(it.id) && live(it) && !it.keep); }

  // ---------------------------------------------------------------- home
  function render() {
    if (!S.data) return;
    renderHome();
    if (S.view === "tier") renderTier();
    renderBar();
  }
  function renderHome() {
    const d = S.data, disk = d.disk, s = d.scan;
    const pct = disk.total ? Math.round(100 * disk.used / disk.total) : 0;
    const C = 2 * Math.PI * 52;
    $("ringFill").style.strokeDashoffset = String(C * (1 - pct / 100));
    $("ringFill").style.stroke = pct >= 90 ? "var(--red)" : pct >= 75 ? "var(--amber)" : "var(--green)";
    $("ringPct").textContent = pct + "%";
    const freeTxt = human(disk.free) + " free of " + human(disk.total);
    if (s.status === "running") {
      $("heroTitle").textContent = "Looking through your files…";
      $("heroSub").textContent = freeTxt + ". This usually takes a minute or two.";
      $("progress").hidden = false;
      $("progressText").textContent = s.files.toLocaleString() + " files checked · " + (s.phase || "").toLowerCase() + (s.current ? " · " + s.current : "");
      $("heroHint").hidden = true;
    } else if (s.status === "done") {
      const total = d.totals.all.size;
      $("heroTitle").textContent = total ? "You could free up to " + human(total) : "Nothing obvious to clean up";
      $("heroSub").textContent = freeTxt + (pct >= 90 ? ". " + (CFG.device[0].toUpperCase() + CFG.device.slice(1)) + " is nearly full." : ".");
      $("progress").hidden = true;
      $("heroHint").hidden = false;
      $("heroHint").textContent = total ? "Start with the green card: it only removes files your apps rebuild on their own. Checked " + s.files.toLocaleString() + " files in " + Math.round(s.elapsed) + " seconds." : "Checked " + s.files.toLocaleString() + " files.";
    } else if (s.status === "error") {
      $("heroTitle").textContent = "The scan ran into a problem";
      $("heroSub").textContent = s.error;
      $("progress").hidden = true;
    }
    $("rescan").disabled = s.status === "running";
    [1, 2, 3].forEach((t) => {
      const card = d.tier_cards[t], tot = d.totals.by_tier[t];
      $("tierTitle" + t).textContent = card.title;
      $("tierTag" + t).textContent = card.tagline;
      $("tierSize" + t).textContent = human(tot.size);
      $("tierSize" + t).classList.toggle("counting", s.status === "running");
      $("tierMeta" + t).textContent = s.status === "running" ? "still counting…" : (tot.count ? plural(tot.count, "item") : "nothing found");
      const cta = $("tierCta" + t);
      cta.textContent = s.status === "running" ? "Counting…" : card.cta;
      cta.disabled = s.status !== "done" || !tot.count;
    });
    if (!S.hintsDone && d.hints && d.hints.length && s.status === "done") {
      S.hintsDone = true;
      $("moreWays").hidden = false;
      $("hintGrid").innerHTML = d.hints.map((h) => '<div class="card hintCard" data-id="' + esc(h.id) + '"><b>' + esc(h.title) + "</b>" +
        (h.cmd ? "<code>" + esc(h.cmd) + "</code>" : "") + (h.note ? '<div class="note">' + esc(h.note) + "</div>" : "") +
        (h.cmd ? '<div class="row">' + (h.runnable ? '<button class="btn small primary" data-act="run" type="button">Run</button>' : '<span class="note">Run this one yourself in a terminal.</span>') + '<button class="btn small ghost" data-act="copy" type="button">Copy</button></div>' : "") +
        "<pre hidden></pre></div>").join("");
    }
    $("exportCsv").href = "/api/export?format=csv&t=" + encodeURIComponent(CFG.token);
  }

  // ---------------------------------------------------------------- tier view
  function groupsFor(t) {
    const q = S.search.trim().toLowerCase();
    const map = new Map();
    tierItems(t).forEach((it) => {
      if (q && !(it.owner.toLowerCase().includes(q) || it.path.toLowerCase().includes(q) || it.plain_label.toLowerCase().includes(q))) return;
      const g = map.get(it.owner) || { owner: it.owner, items: [], size: 0, labels: new Map() };
      g.items.push(it); g.size += it.size; g.labels.set(it.plain_label, (g.labels.get(it.plain_label) || 0) + it.size);
      map.set(it.owner, g);
    });
    const groups = [...map.values()];
    groups.forEach((g) => g.items.sort((a, b) => b.size - a.size || a.path.localeCompare(b.path)));
    return groups.sort((a, b) => b.size - a.size || a.owner.localeCompare(b.owner));
  }
  function renderTier() {
    const d = S.data, t = S.tier, card = d.tier_cards[t];
    $("tvTitle").textContent = card.title + " · " + human(d.totals.by_tier[t].size);
    $("tvTag").textContent = card.tagline;
    const groups = groupsFor(t);
    const hidden = d.items.filter((it) => it.tier === t && it.keep && live(it)).length;
    if (!groups.length) {
      $("groups").innerHTML = '<div class="empty">' + (S.search ? "Nothing matches your search." : (d.scan.status === "running" ? "Still looking…" : "Nothing here right now.")) + (hidden && !S.showKept ? "<br>" + plural(hidden, "hidden item") + " — tick “show hidden” to see them." : "") + "</div>";
      return;
    }
    $("groups").innerHTML = groups.map((g) => {
      const selectable = g.items.filter((it) => !it.keep);
      const sel = selectable.filter((it) => S.selected.has(it.id)).length;
      const state = sel === 0 ? "" : sel === selectable.length ? "checked" : "indeterminate";
      const open = S.open.has(g.owner);
      const labels = [...g.labels.entries()].sort((a, b) => b[1] - a[1]).slice(0, 2).map((e) => e[0]).join(" · ");
      return '<div class="card group' + (open ? " open" : "") + '" data-owner="' + esc(g.owner) + '">' +
        '<div class="groupHead" role="button" tabindex="0" aria-expanded="' + open + '">' +
        '<label class="switch" title="Select everything from ' + esc(g.owner) + '"><input type="checkbox" data-group="1" ' + (state === "checked" ? "checked" : "") + (selectable.length ? "" : " disabled") + ' data-ind="' + (state === "indeterminate") + '"><i></i></label>' +
        '<div class="avatar" style="background:hsl(' + hue(g.owner) + ' 30% 42%)">' + esc(g.owner.replace(/^Project: /, "")[0].toUpperCase()) + "</div>" +
        '<div class="gName"><b>' + esc(g.owner) + "</b><span>" + plural(g.items.length, "item") + " · " + esc(labels) + "</span></div>" +
        '<div class="gSize">' + human(g.size) + '</div><div class="chev">⌄</div></div>' +
        (open ? '<div class="items">' + g.items.map(renderItem).join("") + "</div>" : "") + "</div>";
    }).join("");
    $("groups").querySelectorAll('input[data-ind="true"]').forEach((i) => { i.indeterminate = true; });
  }
  function renderItem(it) {
    const on = S.selected.has(it.id) && !it.keep;
    const err = it.status && it.status.startsWith("error") ? '<div class="err">Could not remove: ' + esc(it.status.replace(/^error: /, "")) + "</div>" : "";
    return '<div class="item' + (it.keep ? " off" : "") + '" data-id="' + it.id + '">' +
      '<label class="switch sm"><input type="checkbox" data-item="1" ' + (on ? "checked" : "") + (it.keep ? " disabled" : "") + "><i></i></label>" +
      '<div class="iBody"><div class="iTop"><b>' + esc(base(it.path)) + (it.kind !== "file" ? "" : "") + '</b><span class="pill">' + esc(it.plain_label) + "</span>" + (it.keep ? '<span class="pill">hidden</span>' : "") + "</div>" +
      '<div class="iWhat">' + esc(it.reason.replace(/[.\s]+$/, "")) + ". " + esc(it.plain_after) + "</div>" +
      '<div class="iPath" title="' + esc(it.path) + '">' + esc(it.path) + "</div>" + err +
      '<div class="iActions"><button class="btn small ghost" data-act="reveal" type="button">Show me</button><button class="btn small ghost" data-act="keep" type="button">' + (it.keep ? "Suggest again" : "Hide this") + "</button></div></div>" +
      '<div><div class="iSize">' + human(it.size) + '</div><div class="iAge">' + (it.files > 1 ? plural(it.files, "file") + "<br>" : "") + ago(it.age_days) + "</div></div></div>";
  }

  // ---------------------------------------------------------------- selection bar
  function renderBar() {
    const items = selectedItems();
    const size = items.reduce((a, it) => a + it.size, 0);
    $("bar").hidden = items.length === 0 || S.data.scan.status === "running";
    $("barSize").textContent = human(size) + " selected";
    $("barCount").textContent = plural(items.length, "item") + (items.some((it) => it.tier === 3) ? " · includes files only you can judge" : "");
  }
  function showView(name) {
    S.view = name;
    $("viewHome").hidden = name !== "home";
    $("viewTier").hidden = name !== "tier";
    const hash = name === "tier" ? "#tier-" + S.tier : "";
    if (location.hash !== hash) history.pushState(null, "", location.pathname + location.search + hash);
    window.scrollTo({ top: 0, behavior: "smooth" });
    render();
  }
  function openTier(t) { S.tier = t; S.search = ""; $("search").value = ""; S.open = new Set(); showView("tier"); }
  function applyHash() {
    const m = /^#tier-([123])$/.exec(location.hash);
    if (m) { if (S.view !== "tier" || S.tier !== Number(m[1])) { S.tier = Number(m[1]); S.view = "tier"; $("viewHome").hidden = true; $("viewTier").hidden = false; render(); } }
    else if (S.view !== "home") { S.view = "home"; $("viewHome").hidden = false; $("viewTier").hidden = true; render(); }
  }
  window.addEventListener("popstate", () => { if (S.data) applyHash(); });

  // ---------------------------------------------------------------- events
  $("rescan").onclick = async () => { try { await api("/api/scan", {}); S.selected = new Set(); S.hintsDone = false; refresh(); } catch (e) { toast(e.message); } };
  document.querySelectorAll(".tier .btn").forEach((b) => b.onclick = () => {
    const t = Number(b.dataset.tier);
    if (b.dataset.act === "open") return openTier(t);
    if (t === 1) { tierItems(1).forEach((it) => { if (!it.keep) S.selected.add(it.id); }); renderBar(); openSheet(); }
    else openTier(t);
  });
  $("back").onclick = () => showView("home");
  $("search").oninput = (e) => { S.search = e.target.value; renderTier(); };
  $("showKept").onchange = (e) => { S.showKept = e.target.checked; renderTier(); };
  $("selAll").onclick = () => { groupsFor(S.tier).forEach((g) => g.items.forEach((it) => { if (!it.keep) S.selected.add(it.id); })); renderTier(); renderBar(); };
  $("selNone").onclick = () => { tierItems(S.tier).forEach((it) => S.selected.delete(it.id)); renderTier(); renderBar(); };
  $("barClear").onclick = () => { S.selected = new Set(); render(); };
  $("barGo").onclick = openSheet;
  $("barMove").onclick = () => { const items = selectedItems(); if (items.length && window.ArkMove) window.ArkMove.open(items); };

  $("groups").addEventListener("change", (e) => {
    const input = e.target; if (input.type !== "checkbox") return;
    const groupEl = input.closest(".group"); const owner = groupEl.dataset.owner;
    if (input.dataset.group) {
      const g = groupsFor(S.tier).find((x) => x.owner === owner);
      g.items.forEach((it) => { if (it.keep) return; if (input.checked) S.selected.add(it.id); else S.selected.delete(it.id); });
    } else {
      const id = input.closest(".item").dataset.id;
      if (input.checked) S.selected.add(id); else S.selected.delete(id);
    }
    renderTier(); renderBar();
  });
  $("groups").addEventListener("click", async (e) => {
    const btn = e.target.closest("button[data-act]");
    if (btn) {
      const id = btn.closest(".item").dataset.id; const it = S.data.items.find((x) => x.id === id);
      try {
        if (btn.dataset.act === "reveal") { await api("/api/reveal", { id }); toast("Opened its folder for you."); }
        if (btn.dataset.act === "keep") { const r = await api("/api/keep", { id, keep: !it.keep }); it.keep = r.keep; if (r.keep) S.selected.delete(id); await refresh(); toast(r.keep ? "Hidden. ARK Cleanup won't suggest it again." : "Back in the list."); }
      } catch (err) { toast(err.message); }
      return;
    }
    if (e.target.closest("label.switch")) return;
    const head = e.target.closest(".groupHead");
    if (head) { const owner = head.closest(".group").dataset.owner; if (S.open.has(owner)) S.open.delete(owner); else S.open.add(owner); renderTier(); }
  });
  $("groups").addEventListener("keydown", (e) => { if ((e.key === "Enter" || e.key === " ") && e.target.classList.contains("groupHead")) { e.preventDefault(); e.target.click(); } });

  $("hintGrid").addEventListener("click", async (e) => {
    const btn = e.target.closest("button[data-act]"); if (!btn) return;
    const card = btn.closest(".hintCard"); const hint = S.data.hints.find((h) => h.id === card.dataset.id); const pre = card.querySelector("pre");
    if (btn.dataset.act === "copy") { try { await navigator.clipboard.writeText(hint.cmd); toast("Copied. Paste it into a terminal."); } catch (_) { toast(hint.cmd, 8000); } return; }
    if (!confirm("Run this now?\n\n" + hint.cmd + (hint.note ? "\n\n" + hint.note : ""))) return;
    btn.disabled = true; btn.textContent = "Running…"; pre.hidden = false; pre.textContent = "Working…";
    try { const r = await api("/api/hint", { id: hint.id }); pre.textContent = (r.output || "Done.") + "\n\nFreed " + r.freed_human + "."; S.data.disk = r.disk; renderHome(); toast("Freed " + r.freed_human); }
    catch (err) { pre.textContent = err.message; }
    btn.disabled = false; btn.textContent = "Run";
  });

  // ---------------------------------------------------------------- sheet
  function openSheet() {
    const items = selectedItems(); if (!items.length) return;
    const size = items.reduce((a, it) => a + it.size, 0);
    const by = [1, 2, 3].map((t) => items.filter((it) => it.tier === t)).map((arr) => [arr.length, arr.reduce((a, it) => a + it.size, 0)]);
    $("shSize").textContent = human(size);
    $("shSummary").textContent = plural(items.length, "item") + " · " + [["safe to clean", 0], ["easy to get back", 1], ["worth a look", 2]].filter((x) => by[x[1]][0]).map((x) => human(by[x[1]][1]) + " " + x[0]).join(", ") + ".";
    const hasTrash = items.some((it) => it.kind === "trash");
    $("shWarn").hidden = !(by[2][0] || hasTrash);
    $("shWarn").textContent = (by[2][0] ? plural(by[2][0], "item") + " come from “Worth a look”: big files only you can judge. Double-check them. " : "") + (hasTrash ? "The Trash itself is emptied for good whichever option you pick." : "");
    $("stepConfirm").hidden = false; $("stepWorking").hidden = true; $("stepDone").hidden = true; $("shGo").disabled = false;
    goLabel();
    $("sheet").hidden = false; $("shGo").focus();
  }
  function goLabel() {
    const m = document.querySelector('input[name="mode"]:checked');
    $("shGo").textContent = m && m.value === "drive" ? "Choose a drive" : "Yes, free up space";
  }
  document.querySelectorAll('input[name="mode"]').forEach((r) => r.addEventListener("change", goLabel));
  $("shCancel").onclick = () => { $("sheet").hidden = true; };
  $("sheet").addEventListener("click", (e) => { if (e.target === $("sheet") && $("stepWorking").hidden) $("sheet").hidden = true; });
  document.addEventListener("keydown", (e) => { if (e.key === "Escape" && !$("sheet").hidden && $("stepWorking").hidden) $("sheet").hidden = true; });
  $("shGo").onclick = async () => {
    const items = selectedItems(); const mode = document.querySelector('input[name="mode"]:checked').value;
    if (mode === "drive") { $("sheet").hidden = true; if (window.ArkMove) window.ArkMove.open(items); return; }
    $("stepConfirm").hidden = true; $("stepWorking").hidden = false;
    try {
      const r = await api("/api/delete", { ids: items.map((it) => it.id), mode });
      const ok = r.results.filter((x) => x.ok), bad = r.results.filter((x) => !x.ok);
      $("stepWorking").hidden = true; $("stepDone").hidden = false;
      $("doneTitle").textContent = ok.length ? (mode === "trash" ? r.freed_human + " moved to the Trash" : r.freed_human + " freed") : "Nothing was removed";
      $("doneSub").textContent = (ok.length ? plural(ok.length, "item") + " removed. " : "") + (mode === "trash" && ok.length ? "Empty the Trash to get the space back." : "") + (bad.length ? " " + plural(bad.length, "item") + " could not be removed." : "");
      $("doneErrors").hidden = !bad.length;
      $("doneErrors").textContent = bad.map((x) => { const it = S.data.items.find((y) => y.id === x.id); return (it ? base(it.path) : x.id) + " — " + x.error; }).join("\n");
      $("doneEmpty").hidden = !(mode === "trash" && ok.length);
      S.selected = new Set();
      await refresh();
    } catch (e) { $("stepWorking").hidden = true; $("stepConfirm").hidden = false; toast(e.message, 6000); }
  };
  $("doneEmpty").onclick = async () => {
    if (!confirm("Empty the Trash now? This cannot be undone.")) return;
    $("doneEmpty").disabled = true;
    try { const r = await api("/api/empty-trash", {}); toast("Trash emptied. Freed " + human(r.freed) + "."); $("doneEmpty").hidden = true; await refresh(); }
    catch (e) { toast(e.message); }
    $("doneEmpty").disabled = false;
  };
  $("doneClose").onclick = () => { $("sheet").hidden = true; };

  // ---------------------------------------------------------------- app mode (ARK Cleanup.app): heartbeat, goodbye, Quit
  // The app has no window of its own, so it lives as long as this tab: a ping every 15 s keeps it up,
  // a goodbye when the tab closes lets it stop soon after, and Quit stops it right away.
  if (CFG.app_mode) {
    const ping = () => { if (!S.quit) api("/api/ping").catch(() => {}); };
    setInterval(ping, 15000);
    document.addEventListener("visibilitychange", () => { if (!document.hidden) ping(); });
    window.addEventListener("pagehide", () => { if (!S.quit && navigator.sendBeacon) navigator.sendBeacon("/api/bye?t=" + encodeURIComponent(CFG.token)); });
    $("quit").onclick = async () => {
      if (window.ArkMove && window.ArkMove.active()) {
        if (!confirm("A move to a drive is under way. If you quit, it stops after the current piece and carries on the next time you open ARK Cleanup. Quit anyway?")) return;
      } else if (S.data && S.data.scan.status === "running" && !confirm("ARK Cleanup is still looking through your files. Quit anyway?")) return;
      S.quit = true;
      clearTimeout(S.poll);
      try { await api("/api/quit", {}); } catch (e) { /* already gone */ }
      $("quit").disabled = true;
      $("rescan").disabled = true;
      $("bar").hidden = true;
      $("sheet").hidden = true;
      if (window.ArkMove) window.ArkMove.quit();
      if (window.ArkBackup) { window.ArkBackup.quit(); document.getElementById("backupBox").hidden = true; }
      showView("home");
      $("progress").hidden = true;
      $("heroHint").hidden = true;
      $("heroTitle").textContent = "ARK Cleanup has quit";
      $("heroSub").textContent = "You can close this tab. Open ARK Cleanup again from your Applications folder whenever you like.";
    };
  }

  // Helpers for move.js (Move to a drive).
  window.ArkUI = {
    api, human, esc, toast, plural, base, selectedItems, refresh,
    openTier: (t) => openTier(t),
    clearSelection: () => { S.selected = new Set(); render(); },
    quitting: () => S.quit,
  };

  refresh();
})();
