/* Back up by itself, Make room by itself and the way into Bring everything back (move-spec/SPEC.md, second and third
   rounds). Talks to /api/backup*; choosing a drive and the restore steps live in move.js. Wording comes from SPEC.md;
   the answer, the rows of Everyone on the drive, the room line and the check result come from the server in
   movecore's words, and anything that came from a drive is only ever set as text. */
(function () {
  "use strict";
  const U = window.ArkUI, MV = window.ArkMove;
  if (!U || !MV) return;
  const $ = (id) => document.getElementById(id);
  const { api, human, esc, toast, plural } = U;
  const DEVICE = "Mac";
  const B = { st: null, poll: null };

  // The answer to "is everything safe?" (SPEC.md "Is everything safe?"): headline, sentence and at most one button.
  function renderAnswer(st) {
    $("bkAnswer").dataset.health = st.health || "off";
    $("bkHeadline").textContent = st.headline || "";
    $("bkSentence").textContent = st.sentence || "";
    const act = $("bkAct");
    act.textContent = st.button || "";
    act.hidden = !st.button;
    act.disabled = !!st.running;
  }
  function renderCheck(st) {
    const el = $("bkChecked"), got = st.checked, checking = st.checking && st.checking.running;
    let text = "", bad = false;
    if (checking) text = "";
    else if (got && got.error) { text = "Could not check your backup: " + got.error + "."; bad = true; }
    else if (got && got.text) { text = got.text; bad = (got.damaged || 0) + (got.lost || 0) > 0; }
    else if (st.checkedWhen) text = "Last checked " + st.checkedWhen + ".";
    el.textContent = text;
    el.hidden = !text;
    el.classList.toggle("bad", bad);
  }
  // Everyone on the drive (SPEC.md "Everyone on the drive"). Each row's words were made by the server from a status
  // file on the drive, which anyone can write: textContent only.
  function renderFamily(st) {
    const rows = st.family || [], box = $("bkFamily");
    box.hidden = !rows.length;
    if (!rows.length) return;
    $("bkFamilyTitle").textContent = "Everyone on " + driveLabel();
    const list = $("bkFamilyRows");
    list.textContent = "";
    rows.forEach((r) => {
      const li = document.createElement("li");
      li.textContent = r.line || r.folder || "";
      if (r.own) li.classList.add("own");
      if (!r.lastOk) li.classList.add("unknown");
      else if (r.late) li.classList.add("late");
      list.appendChild(li);
    });
    const notes = [];
    if (st.familyWhen) notes.push("As of " + st.familyWhen + ".");
    if (rows.length === 1 && rows[0].own) {
      notes.push("Other phones and computers at home can back up to " + driveLabel() + " too. Each gets its own folder and shows up here.");
    }
    $("bkFamilyNote").textContent = notes.join(" ");
  }

  function render(st) {
    B.st = st;
    const box = $("backupBox");
    box.hidden = false;
    box.classList.toggle("off", !st.on);
    renderAnswer(st);
    $("bkOn").checked = !!st.on;
    $("bkWhere").textContent = st.drive ? st.drive.label : "No drive chosen yet";
    $("bkChoose").textContent = st.drive ? "Change" : "Choose a drive";
    const runway = st.runway || {};
    $("bkRunway").textContent = runway.text || "";
    $("bkRunway").hidden = !runway.text;
    $("bkRunway").classList.toggle("tight", !!runway.tight);
    $("bkMixed").hidden = !st.mixed;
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
    const checking = !!(st.checking && st.checking.running);
    const rooming = /^Making room/.test(st.text || "");
    $("bkNow").disabled = !st.drive || st.running;
    $("bkNow").textContent = st.running && !checking && !rooming ? "Backing up…" : "Back up now";
    $("bkCheck").disabled = !st.drive || st.running;
    renderCheck(st);
    renderFamily(st);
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

  async function backUpNow() {
    try { render(await api("/api/backup/now", {})); } catch (e) { toast(e.message, 6000); }
  }
  // The answer's button (SPEC.md "The answer's buttons").
  $("bkAct").onclick = () => {
    const st = B.st || {};
    if (st.button === "Set up backup") {
      if (st.drive) return set({ on: true });     // the drive is known and was checked: just turn it on
      return chooseDrive({ on: true });
    }
    if (st.button === "Back up now") return backUpNow();
    if (st.button === "Sign in") {
      return MV.signInTo(st.driveId, "ARK Cleanup copies new photos and videos there and checks every copy. Nothing is removed from this " + DEVICE + ".",
        async (drive) => { await set({ driveId: drive.id }); backUpNow(); });
    }
    if (st.button === "OK") return set({ ack: true });
  };
  $("bkCheck").onclick = async () => {
    try { render(await api("/api/backup/check", {})); } catch (e) { toast(e.message, 6000); }
  };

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
  $("bkNow").onclick = backUpNow;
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
