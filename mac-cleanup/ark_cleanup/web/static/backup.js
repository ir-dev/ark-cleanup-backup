/* Back up by itself, Make room by itself and the way into Bring everything back (move-spec/SPEC.md, second round).
   Talks to /api/backup*; choosing a drive and the restore steps live in move.js. Wording comes from SPEC.md. */
(function () {
  "use strict";
  const U = window.ArkUI, MV = window.ArkMove;
  if (!U || !MV) return;
  const $ = (id) => document.getElementById(id);
  const { api, human, esc, toast, plural } = U;
  const DEVICE = "Mac";
  const B = { st: null, poll: null };

  function when(seconds) {
    const d = new Date(seconds * 1000), now = new Date();
    const time = d.toLocaleTimeString([], { hour: "numeric", minute: "2-digit" });
    if (d.toDateString() === now.toDateString()) return "today at " + time;
    const y = new Date(now); y.setDate(now.getDate() - 1);
    if (d.toDateString() === y.toDateString()) return "yesterday at " + time;
    return "on " + d.toLocaleDateString();
  }

  function render(st) {
    B.st = st;
    const box = $("backupBox");
    box.hidden = false;
    box.classList.toggle("off", !st.on);
    $("bkOn").checked = !!st.on;
    $("bkWhere").textContent = st.drive ? st.drive.label : "No drive chosen yet";
    $("bkChoose").textContent = st.drive ? "Change" : "Choose a drive";
    document.querySelectorAll('input[name="bkKinds"]').forEach((r) => { r.checked = r.value === st.kinds; });
    document.querySelectorAll('input[name="bkRoomRule"]').forEach((r) => { r.checked = r.value === st.room; });
    $("bkBattery").checked = !!st.onBattery;
    $("bkFolders").innerHTML = (st.choices || []).map((c) =>
      '<label class="chk"><input type="checkbox" data-folder="' + esc(c.path) + '"' + (c.on ? " checked" : "") + "> " + esc(c.shown) + "</label>").join("");
    $("bkAdded").innerHTML = (st.added || []).map((a, i) =>
      '<div class="bkAddedRow"><label class="chk"><input type="checkbox" data-folder="' + esc(a.path) + '"' + (a.on ? " checked" : "") + "> " + esc(a.shown) + "</label>" +
      '<span class="bkTo" title="' + esc(where(a.target)) + '">→ ' + esc(a.target) + "</span>" +
      (a.here ? "" : '<span class="bkGone">Not on this ' + DEVICE + " just now</span>") +
      '<button class="btn link small" type="button" data-i="' + i + '" data-act="change">Change</button>' +
      '<button class="btn link small" type="button" data-i="' + i + '" data-act="remove">Remove</button></div>').join("");
    const lines = [];
    if (st.text) lines.push(st.text);
    if (!st.running && st.lastOk) lines.push("Last backed up " + when(st.lastOk) + ".");
    const status = $("bkStatus");
    status.textContent = lines.join(" ");
    status.hidden = !lines.length;
    $("bkNow").disabled = !st.drive || st.running;
    $("bkNow").textContent = st.running && !/^Making room/.test(st.text || "") ? "Backing up…" : "Back up now";
    const room = st.room_now || { files: 0, bytes: 0 };
    $("bkRoomNow").hidden = !room.files;
    $("bkRoomNow").textContent = "Make room now (" + human(room.bytes) + ")";
    $("bkRoomNow").disabled = !!st.running;
    if (B.rooming && !st.running) {              // Make room now has finished: say what it did
      B.rooming = false;
      const made = st.made || {};
      const label = (st.drive && st.drive.label) || "the drive";
      const cloud = st.drive && st.drive.kind === "cloud";   // still on this Mac until the sync app has uploaded them
      toast(made.removed && cloud ? "Those files are safe on " + label + ". The space comes back on this " + DEVICE + " as " + label + " finishes uploading."
        : made.removed ? "Made " + human(made.bytes) + " of room. Those files are safe on " + label + "."
        : made.error ? "Could not make room: " + made.error + "." : "Nothing could be removed just now.", 6000);
      U.refresh(); MV.loadMoved();
    }
    clearTimeout(B.poll);
    if (st.running && !U.quitting()) B.poll = setTimeout(load, 1500);
  }

  async function load() {
    try { render(await api("/api/backup")); } catch (_) { /* the panel simply stays as it was */ }
  }
  async function set(changes) {
    try { render(await api("/api/backup", changes)); }
    catch (e) { toast(e.message, 6000); load(); }
  }
  function chooseDrive(after) {
    MV.pickDrive("backup", "ARK Cleanup copies new photos and videos there and checks every copy. Nothing is removed from this " + DEVICE + ".",
      (drive) => set(Object.assign({ driveId: drive.id }, after || {})));
  }

  $("bkOn").onchange = () => {
    const on = $("bkOn").checked;
    if (on && !(B.st && B.st.drive)) { $("bkOn").checked = false; return chooseDrive({ on: true }); }
    set({ on });
  };
  $("bkChoose").onclick = () => chooseDrive();
  $("bkBattery").onchange = () => set({ onBattery: $("bkBattery").checked });
  document.querySelectorAll('input[name="bkKinds"]').forEach((r) => { r.onchange = () => { if (r.checked) set({ kinds: r.value }); }; });
  document.querySelectorAll('input[name="bkRoomRule"]').forEach((r) => { r.onchange = () => { if (r.checked) set({ room: r.value }); }; });
  function ticked() {
    const folders = Array.from(document.querySelectorAll("#bkFolders input:checked, #bkAdded input:checked")).map((i) => i.dataset.folder);
    if (!folders.length) { toast("Keep at least one folder ticked."); return load(); }
    set({ folders });
  }
  $("bkFolders").addEventListener("change", ticked);
  $("bkAdded").addEventListener("change", ticked);

  // ---- a folder of your own, and the folder on the drive its files go to (SPEC.md "Folders of your own")
  const MAP = { mode: "", path: "" };
  function driveLabel() { return (B.st && B.st.drive && B.st.drive.label) || "the drive"; }
  function cleanTarget(text) { return text.split("/").map((p) => p.trim()).filter(Boolean).join("/"); }
  function where(target) {
    const t = cleanTarget(target || "");
    return [driveLabel(), "ARK Cleanup", (B.st && B.st.deviceFolder) || DEVICE].concat(t ? t.split("/") : ["…"]).join(" › ");
  }
  function note(id, text) { const el = $(id); el.textContent = text || ""; el.hidden = !text; }
  function openMap(mode, folder, target) {
    MAP.mode = mode; MAP.path = folder.path;
    $("bkMapTitle").textContent = mode === "add" ? "Back up this folder" : "Where this folder goes";
    $("bkMapFolder").textContent = folder.shown;
    $("bkMapLabel").textContent = "Folder on " + driveLabel();
    $("bkMapTarget").value = target || "";
    $("bkMapPath").textContent = where(target);
    note("bkMapNote", mode === "add" ? "" : "Files already on " + driveLabel() + " stay where they are. New ones go to the new folder.");
    note("bkMapWarn", "");
    $("bkMapGo").textContent = mode !== "add" ? "Save" : (B.st && B.st.drive) ? "Add and back up now" : "Add";
    $("bkMap").hidden = false;
    $("bkMapTarget").focus();
    $("bkMapTarget").select();
  }
  function closeMap() { $("bkMap").hidden = true; MAP.mode = ""; }
  $("bkMapTarget").oninput = () => { $("bkMapPath").textContent = where($("bkMapTarget").value); note("bkMapWarn", ""); };
  $("bkMapCancel").onclick = closeMap;
  document.addEventListener("keydown", (e) => { if (e.key === "Escape" && !$("bkMap").hidden) closeMap(); });
  $("bkMapForm").onsubmit = async (e) => {
    e.preventDefault();
    const adding = MAP.mode === "add", target = $("bkMapTarget").value;
    $("bkMapGo").disabled = true;
    try {
      const st = await api("/api/backup", adding ? { add: { path: MAP.path, target } } : { retarget: { path: MAP.path, target } });
      closeMap();
      render(st);
      if (adding && st.drive) {             // "Add and back up now"
        try { render(await api("/api/backup/now", {})); } catch (err) { toast(err.message, 6000); }
      }
    } catch (err) { note("bkMapWarn", err.message); }
    finally { $("bkMapGo").disabled = false; }
  };
  $("bkAdd").onclick = async () => {
    const btn = $("bkAdd");
    btn.disabled = true;
    btn.textContent = "Choose a folder in the window that opened…";
    try {
      const r = await api("/api/backup/choose", {});
      if (r.cancelled) return;
      if (r.problem) { toast(r.problem, 6000); return; }
      openMap("add", r, r.target);
    } catch (err) { toast(err.message, 6000); }
    finally { btn.disabled = false; btn.textContent = "Add a folder…"; }
  };
  $("bkAdded").addEventListener("click", (e) => {
    const b = e.target.closest("button[data-act]");
    const a = b && B.st && (B.st.added || [])[+b.dataset.i];
    if (!a) return;
    if (b.dataset.act === "change") return openMap("change", a, a.target);
    if (confirm("Stop backing up " + a.shown + "? What is already on " + driveLabel() + " stays there.")) set({ remove: a.path });
  });
  $("bkNow").onclick = async () => {
    try { render(await api("/api/backup/now", {})); } catch (e) { toast(e.message, 6000); }
  };
  $("bkRoomNow").onclick = async () => {
    const room = (B.st && B.st.room_now) || { files: 0, bytes: 0 };
    const label = (B.st && B.st.drive && B.st.drive.label) || "the drive";
    if (!confirm("Remove " + plural(room.files, "file") + " (" + human(room.bytes) + ") from this " + DEVICE + "? Each one is safe on " + label +
      ", and ARK Cleanup checks its copy again first. You can bring any of them back.")) return;
    try {
      B.rooming = true;
      render(await api("/api/backup/room", {}));
    } catch (e) { B.rooming = false; toast(e.message, 6000); }
  };
  $("bkRestore").onclick = () => MV.pickDrive("restore", "Choose the drive your files are on.", null);

  window.ArkBackup = { refresh: load, quit: () => clearTimeout(B.poll) };
  load();
})();
