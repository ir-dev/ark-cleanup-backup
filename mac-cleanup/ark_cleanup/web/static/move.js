/* Move to a drive (move-spec/SPEC.md): choose a drive, check it, move, follow the move, the Moved list.
   Talks to /api/drives*, /api/move/* and /api/moved*. Wording comes from SPEC.md "Wording". */
(function () {
  "use strict";
  const U = window.ArkUI;
  if (!U) return;
  const $ = (id) => document.getElementById(id);
  const { api, human, esc, toast, plural } = U;
  const DEVICE = "Mac";
  const ACTIVE = ["starting", "running", "waiting"];
  const FINISHED = ["done", "stopped", "failed"];
  const STEPS = ["mvPick", "mvWait", "mvSign", "mvTrust", "mvFolder", "mvRestore", "mvCheck", "mvMoving", "mvDone", "mvGuide"];
  const M = {
    ids: [], drives: null, rows: {}, plan: null, drive: null, password: null, sign: null,
    state: null, poll: null, waitTimer: null, open: false, step: null, seen: null, movedRows: [],
    purpose: "move",      // "move": plan a move; "backup" / "restore": only choose and check a drive
    onDrive: null, trust: null, restoreTimer: null,
    folder: null,         // Choose a folder on an FTP server: { drive, password, path, folders, here }
    expect: null,         // signing in again to the backup's drive: its marker id, which the check must find there
  };
  // SPEC.md "Wording": what the person is told before a server beyond home is used.
  const TRUST = {
    AskPlain: ["This server does not encrypt.", "Your sign-in and your files would travel across the internet unprotected. Use it only if it is your own server and you trust the networks in between."],
    AskCert: ["ARK Cleanup cannot confirm this server is who it says.", "Its security certificate could not be checked. If this is your own server, you can carry on. ARK Cleanup remembers this certificate and stops if it ever changes."],
    CertChanged: ["This server's certificate has changed.", "ARK Cleanup stopped, in case something is pretending to be your server. If you changed it yourself, forget this drive and add it again."],
  };

  // ---------------------------------------------------------------- sheet and steps
  function show(step) {
    M.step = step;
    STEPS.forEach((s) => { $(s).hidden = s !== step; });
    if (step !== "mvGuide") { const v = $("mvVideo"); if (!v.paused) v.pause(); }
  }
  function openSheet(step) { $("mv").hidden = false; M.open = true; show(step); }
  function closeSheet() {
    $("mv").hidden = true; M.open = false; M.password = null;
    clearInterval(M.waitTimer); clearInterval(M.restoreTimer);
    M.purpose = "move"; M.onDrive = null; M.trust = null; M.folder = null; M.expect = null;
    show("mvPick");
    schedule();
  }
  function note(id, text) { const el = $(id); el.textContent = text || ""; el.hidden = !text; }
  function para(cls, text) { return '<p class="' + cls + '">' + esc(text) + "</p>"; }
  function btn(id, label, cls) { return '<button class="btn ' + (cls || "") + '" type="button" data-plan="' + id + '">' + esc(label) + "</button>"; }
  function etaShort(text) { return String(text || "").replace(/ left$/, ""); }
  function isActive(st) { return !!st && ACTIVE.includes(st.status); }

  $("mvClose").onclick = closeSheet;
  $("mv").addEventListener("click", (e) => { if (e.target === $("mv")) closeSheet(); });
  document.addEventListener("keydown", (e) => { if (e.key === "Escape" && M.open) closeSheet(); });

  // ---------------------------------------------------------------- open: one move at a time
  async function open(items) {
    let st = null;
    try { st = await api("/api/move/state"); } catch (_) { /* shown below if it matters */ }
    if (st && (isActive(st) || st.status === "paused")) {
      apply(st);
      openSheet("mvMoving"); renderMoving(st);
      toast("One move at a time: this one has to finish first.");
      return;
    }
    if (st && FINISHED.includes(st.status)) { try { await api("/api/move/close", {}); } catch (_) {} }
    M.purpose = "move"; M.onDrive = null; M.expect = null;
    M.ids = items.map((it) => it.id);
    const size = items.reduce((a, it) => a + it.size, 0);
    $("mvPickSub").textContent = plural(items.length, "item") + " · " + human(size) + ". Each file is copied to your drive, checked, and only then removed from this " + DEVICE + ".";
    $("mvFound").innerHTML = ""; $("mvAddr").value = ""; note("mvPickWarn", "");
    openSheet("mvPick");
    await loadDrives();
  }
  // Choose and check a drive without planning a move: for Back up by itself and Bring everything back.
  async function pickDrive(purpose, sub, onDrive) {
    M.purpose = purpose; M.onDrive = onDrive; M.ids = []; M.expect = null;
    $("mvPickSub").textContent = sub;
    $("mvFound").innerHTML = ""; $("mvAddr").value = ""; note("mvPickWarn", "");
    openSheet("mvPick");
    await loadDrives();
  }

  // Sign in again to a drive ARK Cleanup already knows (the backup's answer "Sign in", SPEC.md "The answer's
  // buttons"): straight to its sign-in or check when it is remembered, else the picker as usual. Whatever answers
  // at its address asked for the password, so the check must find the drive's own marker there (M.expect; SPEC.md
  // "Signing in again proves the drive"). Picking another drive in the same window is Change: choose() lets it go.
  async function signInTo(id, sub, onDrive) {
    await pickDrive("backup", sub, onDrive);
    M.expect = id || null;
    const key = Object.keys(M.rows).find((k) => M.rows[k].type === "remembered" && M.rows[k].d.id === id);
    if (key && M.open && M.step === "mvPick") { note("mvPickWarn", ""); choose(M.rows[key]); }
  }

  // ---------------------------------------------------------------- choosing a drive
  function rowHtml(key, title, detail, enabled, forget) {
    return '<div class="mvDrive' + (enabled ? "" : " off") + '">' +
      '<button type="button" class="mvPickBtn" data-key="' + key + '"' + (enabled ? "" : " disabled") + "><b>" + esc(title) + "</b><span>" + esc(detail) + "</span></button>" +
      (forget ? '<button type="button" class="btn link small" data-forget="' + esc(forget) + '">Forget this drive</button>' : "") + "</div>";
  }
  function fsWord(fs) {
    const f = String(fs || "").toLowerCase();
    if (["msdos", "fat", "fat32", "vfat"].includes(f)) return "FAT32 (files up to 4 GB)";
    if (f === "exfat") return "exFAT";
    if (f.includes("ntfs")) return "NTFS";
    if (f === "apfs" || f === "hfs") return "Mac format";
    if (f === "smbfs") return "Shared drive";
    return "";
  }
  async function loadDrives() {
    $("mvLocal").innerHTML = '<p class="sub small">Looking…</p>'; $("mvNet").innerHTML = ""; $("mvCloud").innerHTML = "";
    try { M.drives = await api("/api/drives"); }
    catch (e) { $("mvLocal").innerHTML = ""; note("mvPickWarn", e.message); return; }
    const d = M.drives, local = [], net = [], cloud = [];
    M.rows = {};
    d.remembered.forEach((r, i) => {
      const key = "r" + i; M.rows[key] = { type: "remembered", d: r };
      if (r.kind === "cloud") {
        cloud.push(rowHtml(key, r.label, r.connected ? "A cloud folder on this " + DEVICE : "Its folder is not on this " + DEVICE + " right now", r.connected, r.id));
        return;
      }
      const isNet = r.kind === "ftp" || r.network;
      let detail;
      if (r.kind === "ftp" && r.beyond) detail = r.connected ? (r.tls ? "A server you added · encrypted" : "A server you added · not encrypted") : "Not reachable right now";
      else if (r.kind === "ftp") detail = r.connected ? "Your router's drive, over FTP" : "Not reachable on this Wi-Fi right now";
      else if (r.connected) detail = [human(r.free) + " free", fsWord(r.fs)].filter(Boolean).join(" · ");
      else detail = r.network ? "Not connected. Click to connect it again." : "Not plugged in";
      // The folder an FTP drive was set up in (SPEC.md "The person chooses the folder"): two folders, two drives.
      if (r.kind === "ftp" && r.base && r.base !== "/") detail += " · " + r.base.split("/").filter(Boolean).join(" › ");
      const enabled = r.kind === "ftp" ? r.connected : (r.connected || (r.network && !!r.host));
      (isNet ? net : local).push(rowHtml(key, r.label, detail, enabled, r.id));
    });
    d.volumes.forEach((v, i) => {
      const key = "v" + i; M.rows[key] = { type: "volume", d: v };
      (v.network ? net : local).push(rowHtml(key, v.label, [human(v.free) + " free", fsWord(v.fs)].filter(Boolean).join(" · "), true));
    });
    (d.clouds || []).forEach((c, i) => {
      const key = "c" + i; M.rows[key] = { type: "cloud", d: c };
      cloud.push(rowHtml(key, c.label, "A cloud folder on this " + DEVICE, true));
    });
    $("mvLocal").innerHTML = local.join("") || '<p class="sub small">No drive is plugged in.</p>';
    $("mvNet").innerHTML = net.join("");
    $("mvCloud").innerHTML = cloud.join("") ||
      '<div class="mvEmpty"><b>No cloud folder found on this ' + DEVICE + '.</b><span>Install OneDrive, Dropbox or Google Drive and sign in there. Its folder then shows up here.</span></div>';
    $("mvWatch").hidden = !d.guideVideo;
  }

  $("mv").addEventListener("click", async (e) => {
    const f = e.target.closest("[data-forget]");
    if (f) {
      if (!confirm("Forget this drive? Files already on it stay there.")) return;
      try { await api("/api/drives/forget", { id: f.dataset.forget }); await loadDrives(); } catch (err) { toast(err.message); }
      return;
    }
    const b = e.target.closest("[data-key]");
    if (b && M.rows[b.dataset.key]) { note("mvPickWarn", ""); choose(M.rows[b.dataset.key]); return; }
    const p = e.target.closest("[data-plan]");
    if (p) planAction(p.dataset.plan);
  });

  function folderDrive(v) {
    return { kind: "folder", path: v.path, label: v.label, fs: v.fs, network: !!v.network, host: v.host || "" };
  }
  function cloudDrive(c) { return { kind: "cloud", path: c.path, label: c.label, provider: c.provider || "" }; }
  function choose(row) {
    const d = row.d;
    if (M.expect && !(row.type === "remembered" && d.id === M.expect)) M.expect = null;     // another drive: that is Change
    if (row.type === "volume") return check(folderDrive(d), null);
    if (row.type === "cloud" || d.kind === "cloud") return check(cloudDrive(d), null);
    if (row.type === "found") {
      if (d.kind === "smb") return smbConnect({ kind: "smb", host: d.host, port: d.port }, d.label);
      return signIn({ mode: "connect", target: { kind: "ftp", host: d.host, port: d.port }, label: d.label, user: "" });
    }
    // remembered
    if (d.kind === "ftp") {
      if (d.hasPassword) return check(d, null);
      return signIn({ mode: "connect", target: { kind: "ftp", host: d.host, port: d.port, base: d.base, known: true }, label: d.label, user: d.user || "" });
    }
    if (d.connected) return check(folderDrive(d), null);
    return smbConnect({ kind: "smb", host: d.host, share: d.share || "" }, d.label);
  }

  $("mvFind").onclick = async () => {
    const b = $("mvFind"); b.disabled = true; b.textContent = "Looking on your home network…";
    $("mvFound").innerHTML = "";
    try {
      const r = await api("/api/drives/find", {});
      const found = r.found || [];
      if (!found.length) {
        $("mvFound").innerHTML = '<div class="mvEmpty"><b>No shared drive found on this network.</b><span>Check that the drive is plugged into the router and sharing is switched on, then try again.</span></div>';
      } else {
        $("mvFound").innerHTML = found.map((x, i) => {
          const key = "f" + i; M.rows[key] = { type: "found", d: x };
          return rowHtml(key, x.label, x.kind === "smb" ? "Shared drive · " + x.host : "FTP · " + x.host, true);
        }).join("");
      }
      if ((r.mounted || []).length) await loadDrives();
    } catch (err) { note("mvPickWarn", err.message); }
    b.disabled = false; b.textContent = "Find my drive";
  };
  $("mvHow").onclick = () => show("mvGuide");
  $("mvGuideBack").onclick = () => show("mvPick");
  $("mvWatch").onclick = () => {
    const v = $("mvVideo");
    if (!v.src) { v.poster = "/static/guide/drive-guide.jpg"; v.src = "/static/guide/drive-guide.mp4"; }
    v.hidden = false; $("mvWatch").hidden = true;
    v.play().catch(() => {});
  };

  $("mvAddrForm").onsubmit = async (e) => {
    e.preventDefault();
    const address = $("mvAddr").value.trim();
    if (!address) { note("mvPickWarn", "Type the drive's address, for example 192.168.1.1."); return; }
    M.expect = null;                                       // a drive typed by hand is a choice of its own (Change)
    if (/^ftps?:\/\//i.test(address)) {
      const m = /^ftps?:\/\/(?:([^@/]*)@)?/i.exec(address);
      return signIn({ mode: "connect", target: { address }, label: address.replace(/^ftps?:\/\/(?:[^@/]*@)?/i, "").replace(/[:/].*$/, ""), user: m && m[1] ? decodeURIComponent(m[1].split(":")[0]) : "" });
    }
    smbConnect({ address }, address.replace(/^smb:\/\//i, "").replace(/^\\\\/, "").split(/[\\/]/)[0]);
  };

  // ---------------------------------------------------------------- SMB: macOS connects, we wait for the volume
  async function smbConnect(target, label) {
    let r;
    try { r = await api("/api/drives/connect", target); }
    catch (e) { show("mvPick"); note("mvPickWarn", e.message); return; }
    // Typed without ftp:// but not on the home network: file sharing never leaves home, so it is an FTP server.
    if (r.kind === "ftp" && r.signIn) return signIn({ mode: "connect", target: { address: r.address }, label: r.host, user: r.user || "" });
    $("mvWaitTitle").textContent = "Sign in to " + (label || r.host);
    show("mvWait");
    const until = Date.now() + 120000;
    clearInterval(M.waitTimer);
    M.waitTimer = setInterval(async () => {
      if (M.step !== "mvWait" || !M.open) { clearInterval(M.waitTimer); return; }
      if (Date.now() > until) {
        clearInterval(M.waitTimer); show("mvPick");
        note("mvPickWarn", "macOS did not connect the drive. Try again, or type its address.");
        return;
      }
      try {
        const q = await api("/api/drives/mounted?host=" + encodeURIComponent(r.host) + "&share=" + encodeURIComponent(r.share || ""));
        if (q.volume) { clearInterval(M.waitTimer); check(folderDrive(q.volume), null); }
      } catch (_) { /* keep waiting */ }
    }, 2000);
  }
  $("mvWaitBack").onclick = () => { clearInterval(M.waitTimer); show("mvPick"); };

  // ---------------------------------------------------------------- FTP sign-in (connect, carry on, bring back)
  function signIn(ctx, warning) {
    M.sign = ctx;
    $("mvSignTitle").textContent = "Sign in to " + (ctx.label || "your drive");
    $("mvUser").value = ctx.user || ""; $("mvUser").disabled = ctx.mode !== "connect";
    $("mvPass").value = "";
    $("mvGuest").hidden = ctx.mode !== "connect";
    $("mvSignBack").textContent = ctx.mode === "connect" ? "Back" : "Not now";
    note("mvSignWarn", warning || "");
    if (!M.open) openSheet("mvSign"); else show("mvSign");
    (ctx.user ? $("mvPass") : $("mvUser")).focus();
  }
  $("mvSignBack").onclick = () => { if (M.sign && M.sign.mode === "connect") show("mvPick"); else closeSheet(); };
  $("mvSign").onsubmit = (e) => { e.preventDefault(); signSubmit(false); };
  $("mvGuest").onclick = () => signSubmit(true);
  async function signSubmit(guest) {
    const ctx = M.sign; if (!ctx) return;
    const password = guest ? "" : $("mvPass").value;
    const remember = !guest && $("mvRemember").checked;
    $("mvSignGo").disabled = true; $("mvGuest").disabled = true; note("mvSignWarn", "");
    try {
      if (ctx.mode === "connect") {
        const body = Object.assign({}, ctx.target, { user: guest ? "anonymous" : $("mvUser").value.trim(), password, remember, label: ctx.label });
        await connectFtp(body, password);
      } else if (ctx.mode === "resume") {
        await resume(password, remember);
      } else if (ctx.mode === "back") {
        closeSheet();
        await bringBack(ctx.id, password);
      }
    } catch (err) {
      note("mvSignWarn", err.code === "SignIn" ? "The user name or password was not accepted. Check them on your router's sharing page." : err.message);
    }
    $("mvSignGo").disabled = false; $("mvGuest").disabled = false;
  }

  // ---------------------------------------------------------------- a server beyond home: ask before using it
  async function connectFtp(body, password) {
    let r;
    try { r = await api("/api/drives/connect", body); }
    catch (err) {
      if (!TRUST[err.code]) throw err;
      M.trust = { body, password, code: err.code, fingerprint: (err.data || {}).fingerprint || "" };
      $("mvTrustTitle").textContent = TRUST[err.code][0];
      $("mvTrustText").textContent = TRUST[err.code][1];
      $("mvTrustGo").hidden = err.code === "CertChanged";     // never offered: a changed certificate stops here
      show("mvTrust");
      return;
    }
    if (r.choose) return folderOpen(r.drive, password);
    await check(r.drive, password);
  }
  $("mvTrustCancel").onclick = () => { M.trust = null; show("mvPick"); };
  $("mvTrustGo").onclick = async () => {
    const t = M.trust; if (!t || t.code === "CertChanged") return;
    const body = Object.assign({}, t.body, t.code === "AskCert" ? { pin: t.fingerprint } : { plainOk: true });
    $("mvTrustGo").disabled = true;
    try { await connectFtp(body, t.password); }
    catch (err) { show("mvSign"); note("mvSignWarn", err.code === "SignIn" ? "The user name or password was not accepted." : err.message); }
    $("mvTrustGo").disabled = false;
  };

  // ---------------------------------------------------------------- FTP: the person chooses the folder (SPEC.md)
  // Nothing is written while they look around: only New folder makes one, and Use this folder tests the folder
  // (ARK Cleanup's folder made there, or found) before the usual check.
  function folderBody(extra) {
    const f = M.folder, body = Object.assign({ drive: f.drive, path: f.path }, extra || {});
    if (f.password != null) body.password = f.password;
    return body;
  }
  function folderBusy(on) {
    ["mvFolderUse", "mvNewFolder", "mvNewGo", "mvFolderBack"].forEach((id) => { $(id).disabled = on; });
    $("mvFolderList").querySelectorAll("button").forEach((b) => { b.disabled = on; });
  }
  function folderForm(open) {
    $("mvNewForm").hidden = !open; $("mvNewFolder").hidden = open;
    if (open) { $("mvNewName").value = ""; $("mvNewName").focus(); }
  }
  async function folderOpen(drive, password) {
    M.folder = { drive, password, path: drive.base || "/", folders: [], here: false };
    $("mvFolderTitle").textContent = "Choose a folder on " + (drive.label || drive.host);
    $("mvFolderWhere").textContent = drive.label || drive.host;
    $("mvFolderList").innerHTML = '<p class="sub small">Looking…</p>'; $("mvFolderHere").hidden = true;
    folderForm(false); note("mvFolderWarn", "");
    show("mvFolder");
    await folderLoad({});
  }
  async function folderLoad(extra) {
    const f = M.folder; if (!f) return false;
    folderBusy(true);
    try {
      const r = await api("/api/drives/folders", folderBody(extra));
      if (M.folder !== f) return false;
      f.path = r.path; f.folders = r.folders || []; f.here = !!r.here;
      note("mvFolderWarn", "");
      folderRender();
      return true;
    } catch (e) {
      if (M.folder === f) note("mvFolderWarn", e.message);
      return false;
    } finally {
      if (M.folder === f) folderBusy(false);
    }
  }
  function folderRender() {
    const f = M.folder, segs = f.path.split("/").filter(Boolean);
    $("mvFolderWhere").textContent = [f.drive.label || f.drive.host].concat(segs).join(" › ");
    const rows = [];
    if (segs.length) rows.push('<div class="mvDrive"><button type="button" class="mvPickBtn mvUp" data-open="-1"><b>Up one folder</b></button></div>');
    f.folders.forEach((n, i) => rows.push('<div class="mvDrive"><button type="button" class="mvPickBtn" data-open="' + i + '"><b>' + esc(n) + "</b></button></div>"));
    if (!f.folders.length) rows.push('<p class="sub small">No folders here.</p>');
    $("mvFolderList").innerHTML = rows.join("");
    $("mvFolderList").scrollTop = 0;
    $("mvFolderHere").hidden = !f.here;
  }
  $("mvFolderList").addEventListener("click", (e) => {
    const b = e.target.closest("[data-open]"); const f = M.folder;
    if (!b || !f || b.disabled) return;
    const i = Number(b.dataset.open);
    folderForm(false);
    folderLoad({ open: i < 0 ? ".." : f.folders[i] });
  });
  $("mvNewFolder").onclick = () => { note("mvFolderWarn", ""); folderForm(true); };
  $("mvNewCancel").onclick = () => folderForm(false);
  $("mvNewForm").onsubmit = async (e) => {
    e.preventDefault();
    const name = $("mvNewName").value;
    if (!name.trim()) { $("mvNewName").focus(); return; }
    if (await folderLoad({ create: name })) folderForm(false);
  };
  $("mvFolderBack").onclick = () => { M.folder = null; show("mvPick"); };
  $("mvFolderUse").onclick = async () => {
    const f = M.folder; if (!f) return;
    folderBusy(true); note("mvFolderWarn", "");
    let r;
    try { r = await api("/api/drives/folder", folderBody()); }
    catch (e) { if (M.folder === f) { note("mvFolderWarn", e.message); folderBusy(false); } return; }
    if (M.folder !== f) return;
    folderBusy(false); M.folder = null;
    await check(r.drive, f.password);
  };

  // ---------------------------------------------------------------- the check before moving
  async function check(drive, password) {
    M.drive = drive; M.password = password;
    const moving = M.purpose === "move";
    $("mvCheckTitle").textContent = "Checking your drive…";
    $("mvLines").innerHTML = '<li class="busy">Found ' + esc(drive.label || drive.host || drive.path) + "</li>";
    $("mvPlanBox").innerHTML = moving && drive.kind !== "cloud" ? '<p class="sub small">Measuring how fast it writes and reads. This takes a few seconds.</p>' : "";
    $("mvPlanActions").innerHTML = btn("pick", "Pick again", "ghost");
    show("mvCheck");
    const body = moving ? { ids: M.ids, drive } : { drive, for: M.purpose };
    if (password != null) body.password = password;
    if (!moving && M.expect) body.expect = M.expect;
    let got;
    try {
      got = await api(moving ? "/api/move/plan" : "/api/drives/check", body);
    } catch (e) {
      if (M.step !== "mvCheck") return;
      if (e.code === "SignIn" && drive.kind === "ftp") {
        return signIn({ mode: "connect", target: { kind: "ftp", host: drive.host, port: drive.port, base: drive.base, known: true }, label: drive.label, user: drive.user || "" },
          "The user name or password was not accepted.");
      }
      $("mvCheckTitle").textContent = e.code === "NotTheDrive" ? "This is not " + (drive.label || "your drive")
        : e.code === "HoldsBackup" ? (drive.label || "This drive") + " holds your backup"
        : TRUST[e.code] ? TRUST[e.code][0] : "ARK Cleanup could not use this drive";
      $("mvLines").innerHTML = "";
      $("mvPlanBox").innerHTML = para("warn", TRUST[e.code] ? TRUST[e.code][1] : e.message);
      return;
    }
    if (M.step !== "mvCheck") return;
    if (moving) { M.plan = got; renderPlan(); return; }
    const done = M.onDrive;
    if (M.purpose === "restore") return restoreList(got.drive);
    closeSheet();
    if (done) done(got.drive);
  }

  // ---------------------------------------------------------------- Bring everything back
  async function restoreList(drive) {
    $("mvRestoreTitle").textContent = "Bring back from " + drive.label;
    $("mvRestoreSub").textContent = "Files go back where they were. Anything already here is left alone.";
    $("mvRestoreList").innerHTML = '<p class="sub small">Looking…</p>';
    $("mvRestoreMeterBox").hidden = true; note("mvRestoreWarn", "");
    $("mvRestoreBack").textContent = "Back";
    show("mvRestore");
    let r;
    try { r = await api("/api/restore/list?drive=" + encodeURIComponent(drive.id)); }
    catch (e) { $("mvRestoreList").innerHTML = ""; note("mvRestoreWarn", e.message); return; }
    const rows = (r.folders || []).filter((f) => f.files > 0);
    if (!rows.length) { $("mvRestoreList").innerHTML = '<div class="mvEmpty"><b>Nothing to bring back.</b><span>ARK Cleanup has not put any files on this drive yet.</span></div>'; return; }
    $("mvRestoreList").innerHTML = rows.map((f, i) =>
      '<div class="mvDrive"><button type="button" class="mvPickBtn" data-restore="' + i + '"><b>' + esc(f.folder) + "</b><span>" +
      esc(plural(f.files, "file") + " · " + human(f.bytes) + (f.own ? " · from this " + DEVICE : "")) + "</span></button></div>").join("");
    $("mvRestoreList").onclick = (e) => {
      const b = e.target.closest("[data-restore]"); if (!b) return;
      restoreStart(drive, rows[Number(b.dataset.restore)]);
    };
  }
  async function restoreStart(drive, folder) {
    $("mvRestoreList").innerHTML = ""; note("mvRestoreWarn", "");
    $("mvRestoreSub").textContent = "Bringing back 0 of " + folder.files;
    $("mvRestoreMeterBox").hidden = false; $("mvRestoreMeter").style.width = "0%";
    $("mvRestoreBack").textContent = "Hide";
    let st;
    try { st = await api("/api/restore/start", { drive: drive.id, folder: folder.folder }); }
    catch (e) { $("mvRestoreMeterBox").hidden = true; note("mvRestoreWarn", e.message); return; }
    restoreShow(st);
    clearInterval(M.restoreTimer);
    M.restoreTimer = setInterval(async () => {
      try { restoreShow(await api("/api/restore/state")); } catch (_) { /* keep asking */ }
    }, 1000);
  }
  function restoreShow(st) {
    if (st.status === "running") {
      $("mvRestoreSub").textContent = "Bringing back " + st.done + " of " + st.count;
      $("mvRestoreMeter").style.width = (st.count ? Math.round(1000 * st.done / st.count) / 10 : 0) + "%";
      return;
    }
    clearInterval(M.restoreTimer);
    $("mvRestoreMeterBox").hidden = true;
    $("mvRestoreBack").textContent = "Done";
    if (st.status === "failed") {
      $("mvRestoreTitle").textContent = "Nothing was brought back";
      note("mvRestoreWarn", st.needed ? "This " + DEVICE + " has " + human(st.free) + " free; bringing these back needs " + human(st.needed) + "." : st.error);
      $("mvRestoreSub").textContent = "";
      return;
    }
    $("mvRestoreTitle").textContent = st.done === 1 ? "Brought back 1 file" : "Brought back " + st.done + " files";
    const parts = [];
    if (st.already) parts.push(st.already + (st.already === 1 ? " was" : " were") + " already here.");
    if (st.failed) parts.push(st.failed + " could not be brought back: the copy on the drive did not match.");
    $("mvRestoreSub").textContent = parts.join(" ");
    U.refresh(); loadMoved();
  }
  $("mvRestoreBack").onclick = () => { if ($("mvRestoreBack").textContent === "Back") { show("mvPick"); loadDrives(); } else closeSheet(); };

  const LEFT_OUT = {
    scraps: (n) => plural(n, "item") + " from Safe to clean " + (n === 1 ? "is" : "are") + " not worth keeping, so " + (n === 1 ? "it stays" : "they stay") + " out. Remove them instead.",
    trash: () => "The Trash is emptied, not moved.",
    protected: (n) => plural(n, "item") + (n === 1 ? " is" : " are") + " in a place ARK Cleanup never touches.",
    icloud: (n) => plural(n, "file") + (n === 1 ? " is" : " are") + " stored in iCloud, not on this " + DEVICE + ".",
    gone: (n) => plural(n, "file") + (n === 1 ? " is" : " are") + " no longer here.",
  };
  function renderPlan() {
    const p = M.plan, fit = p.fit || {}, label = (p.drive && p.drive.label) || M.drive.label;
    const tooBig = fit.tooBig || [];
    const lines = ["Found " + label];
    if (p.drive && p.drive.kind === "ftp") lines.push("Signed in");
    if (!(p.drive && p.drive.kind === "cloud")) lines.push(p.free >= 0 ? human(p.free) + " free" : "Free space not reported");
    if (p.speed && p.speed.writeBps) lines.push("Writes about " + human(p.speed.writeBps) + "/s, reads about " + human(p.speed.readBps) + "/s");
    $("mvLines").innerHTML = lines.map((l) => '<li class="got">' + esc(l) + "</li>").join("");
    $("mvCheckTitle").textContent = "Move to " + label + "?";

    const out = [];
    const movable = p.files - tooBig.length;
    if (p.tight) {
      out.push('<div class="warn"><b>Your ' + DEVICE + ' is almost full.</b> Free a little room first, so the move can run safely.<div class="mvRow">' + btn("scraps", "Clean up scraps first", "small") + "</div></div>");
    }
    if (tooBig.length) {
      out.push(para("warn", tooBig.length === 1
        ? "1 file is over 4 GB. The drive's format (FAT32) cannot hold files that big, so it stays here."
        : tooBig.length + " files are over 4 GB. The drive's format (FAT32) cannot hold files that big, so they stay here."));
    }
    const isCloud = p.drive && p.drive.kind === "cloud";
    if (isCloud) out.push(para("note", "Your files go into ARK Cleanup in " + label + ". The space comes back on this " + DEVICE + " as " + label + " finishes uploading."));
    else if (fit.unknown) out.push(para("note", "This drive does not say how much room it has. If it fills up, ARK Cleanup stops cleanly and keeps the rest here."));
    if (p.drive && p.drive.kind === "ftp" && p.tls === false) {
      out.push(p.drive.beyond ? para("warn", TRUST.AskPlain[0] + " " + TRUST.AskPlain[1])
        : para("note", "This connection is not encrypted. That is usual for a router's drive at home."));
    }
    Object.keys(LEFT_OUT).forEach((k) => { const n = (p.leftOut || {})[k]; if (n) out.push(para("note", LEFT_OUT[k](n))); });

    const actions = [btn("pick", "Pick again", "ghost")];
    if (!p.files || movable <= 0) {
      out.unshift(para("warn", "Nothing you picked can be moved to a drive."));
    } else if (!fit.fits && !fit.unknown) {
      out.unshift('<div class="warn"><b>Your drive has ' + esc(human(p.free)) + " free; you picked " + esc(human(fit.needed)) + ".</b></div>");
      if ((fit.pick || []).length) actions.push(btn("fit", "Choose the biggest that fit", "primary"));
    } else {
      out.unshift('<p class="mvEta">' + esc(p.eta ? etaShort(p.eta.text) : "") + (p.eta ? " · " : "") + esc(plural(movable, "file") + ", " + human(p.bytes)) + "</p>");
      actions.push(btn("start", movable === 1 ? "Move 1 file" : "Move " + movable + " files", "primary"));
    }
    $("mvPlanBox").innerHTML = out.join("");
    $("mvPlanActions").innerHTML = actions.join("");
  }
  function planAction(what) {
    if (what === "pick") { show("mvPick"); loadDrives(); return; }
    if (what === "scraps") { closeSheet(); U.openTier(1); return; }
    if (what === "start") return start(null);
    if (what === "fit") return start(M.plan.fit.pick);
  }
  async function start(pick) {
    const body = { plan: M.plan.plan };
    if (pick) body.pick = pick;
    if (M.password != null) body.password = M.password;
    $("mvPlanActions").querySelectorAll("button").forEach((b) => { b.disabled = true; });
    try {
      const st = await api("/api/move/start", body);
      M.password = null;
      U.clearSelection();
      apply(st);
      show("mvMoving"); renderMoving(st);
      U.refresh();
    } catch (e) {
      $("mvPlanBox").insertAdjacentHTML("afterbegin", para("warn", e.message));
      $("mvPlanActions").querySelectorAll("button").forEach((b) => { b.disabled = false; });
    }
  }

  // ---------------------------------------------------------------- moving
  function renderMoving(st) {
    const label = st.drive.label, paused = st.status === "paused", waiting = st.status === "waiting";
    $("mvMovTitle").textContent = waiting ? "Waiting for the drive…" : paused ? (st.interrupted ? "The move to " + label + " was interrupted" : "Paused") : "Moving to " + label;
    let sub;
    if (waiting) sub = "It carries on by itself when the drive is back.";
    else if (paused) sub = st.interrupted ? "Carry on to finish it. Files already moved stay moved." : "Carry on when you are ready.";
    else sub = [st.eta && st.eta.text, st.speed ? human(st.speed) + "/s" : ""].filter(Boolean).join(" · ") || "Starting…";
    $("mvMovSub").textContent = sub;
    $("mvMeter").style.width = Math.round(1000 * (st.progress || 0)) / 10 + "%";
    $("mvMovCount").textContent = st.moved + " of " + plural(st.count, "file") + " moved" + (st.freed ? " · " + human(st.freed) + " free again" : "");
    $("mvAdvice").innerHTML = (st.advice || []).map((a) => para("warn", a)).join("");
    $("mvFiles").innerHTML = st.files.slice(0, 300).map((f) =>
      '<div class="mvFile s-' + esc(f.state) + '"><span class="n" title="' + esc(f.name) + '">' + esc(f.name) + '</span><span class="z">' + human(f.size) + '</span><span class="t">' + esc(f.text) + "</span></div>").join("") +
      (st.files.length > 300 ? '<p class="sub small">and ' + (st.files.length - 300) + " more</p>" : "");
    $("mvPause").hidden = paused; $("mvResume").hidden = !paused;
  }
  $("mvPause").onclick = async () => { try { apply(await api("/api/move/pause", {})); setTimeout(tick, 600); } catch (e) { toast(e.message); } };
  $("mvResume").onclick = () => resume(null, false);
  $("mvStop").onclick = () => stop();
  async function stop() {
    if (!confirm("Stop the move? Files already moved stay on the drive. The rest stay on this " + DEVICE + ", and the unfinished copy is deleted from the drive.")) return;
    try { apply(await api("/api/move/stop", {})); setTimeout(tick, 600); } catch (e) { toast(e.message); }
  }
  async function resume(password, remember) {
    const body = {};
    if (password != null) { body.password = password; body.remember = !!remember; }
    try {
      const st = await api("/api/move/resume", body);
      apply(st);
      if (M.open) { show("mvMoving"); renderMoving(st); }
      setTimeout(tick, 800);
    } catch (e) {
      if (e.code === "SignIn") {
        const d = (M.state && M.state.drive) || {};
        signIn({ mode: "resume", label: d.label, user: d.user }, password != null ? "The password was not accepted." : "");
        if (password != null) throw e;
        return;
      }
      toast(e.message, 6000);
    }
  }

  // ---------------------------------------------------------------- done
  function renderDone(st) {
    const label = st.drive.label;
    $("mvDoneMark").hidden = !st.moved;
    $("mvDoneTitle").textContent = st.moved ? (st.moved === 1 ? "Moved 1 file" : "Moved " + st.moved + " files") : "Nothing was moved";
    const parts = [];
    if (st.moved && st.cloud) parts.push(human(st.movedBytes) + " is in ARK Cleanup › " + st.folder + " on " + label + ". The space comes back on this " + DEVICE + " as " + label + " finishes uploading.");
    else if (st.moved) parts.push(human(st.freed) + " free again on this " + DEVICE + ". They are in ARK Cleanup › " + st.folder + " on " + label + ".");
    if (st.status === "stopped") parts.push("You stopped the move.");
    if (st.status === "failed" && st.error) parts.push("It stopped: " + st.error + ".");
    if (st.stayed) parts.push(st.stayed + " stayed here: " + st.reasons.join("; ") + ".");
    else if (st.status === "stopped" && st.count > st.moved) parts.push("The rest stay here.");
    $("mvDoneSub").textContent = parts.join(" ");
    const bad = st.files.filter((f) => f.state === "failed" || f.state === "skipped");
    $("mvDoneList").hidden = !bad.length;
    $("mvDoneList").textContent = bad.slice(0, 200).map((f) => f.name + " — " + f.text).join("\n");
  }
  $("mvDoneClose").onclick = async () => {
    try { await api("/api/move/close", {}); } catch (_) {}
    closeSheet();
    await tick();
    U.refresh(); loadMoved();
  };

  // ---------------------------------------------------------------- following the move: banner and polling
  function apply(st) {
    M.state = st;
    renderBanner(st);
    if (M.open && (M.step === "mvMoving" || M.step === "mvDone") && st.status !== "idle") {
      if (FINISHED.includes(st.status)) { show("mvDone"); renderDone(st); }
      else { show("mvMoving"); renderMoving(st); }
    }
    const seen = st.status + ":" + st.moved;
    if (M.seen !== null && seen !== M.seen) { U.refresh(); loadMoved(); }
    M.seen = seen;
    schedule();
  }
  function schedule() {
    clearTimeout(M.poll);
    if (U.quitting() || !isActive(M.state)) return;
    M.poll = setTimeout(tick, M.open ? 1000 : 3000);
  }
  async function tick() {
    clearTimeout(M.poll);
    if (U.quitting()) return;
    try { apply(await api("/api/move/state")); }
    catch (_) { M.poll = setTimeout(tick, 5000); }
  }
  function renderBanner(st) {
    const b = $("moveBanner");
    if (!st || st.status === "idle") { b.hidden = true; return; }
    const label = st.drive.label;
    let title, sub, acts = [];
    if (st.status === "paused" && st.interrupted) {
      title = "A move to " + label + " was interrupted";
      sub = st.moved + " of " + plural(st.count, "file") + " moved. The rest are still here.";
      acts = [["resume", "Carry on", "primary"], ["show", "Show", "ghost"], ["stop", "Stop", "ghost"]];
    } else if (st.status === "paused") {
      title = "The move to " + label + " is paused";
      sub = (st.advice && st.advice[0]) || st.moved + " of " + plural(st.count, "file") + " moved.";
      acts = [["resume", "Carry on", "primary"], ["show", "Show", "ghost"]];
    } else if (st.status === "waiting") {
      title = "Waiting for the drive…";
      sub = "It carries on by itself when the drive is back.";
      acts = [["show", "Show", "ghost"]];
    } else if (isActive(st)) {
      title = "Moving to " + label;
      sub = [st.moved + " of " + plural(st.count, "file") + " moved", st.eta && st.eta.text].filter(Boolean).join(" · ");
      acts = [["show", "Show", "ghost"]];
    } else {
      title = st.moved ? (st.moved === 1 ? "Moved 1 file to " : "Moved " + st.moved + " files to ") + label : "The move to " + label + " has ended";
      sub = !st.moved ? (st.error || "Nothing was moved.")
        : st.cloud ? "The space comes back on this " + DEVICE + " as " + label + " finishes uploading."
        : human(st.freed) + " free again on this " + DEVICE + ".";
      acts = [["show", "See what happened", "ghost"], ["close", "OK", "primary"]];
    }
    $("mbTitle").textContent = title; $("mbSub").textContent = sub;
    $("mbMeterBox").hidden = FINISHED.includes(st.status);
    $("mbMeter").style.width = Math.round(1000 * (st.progress || 0)) / 10 + "%";
    $("mbActions").innerHTML = acts.map((a) => '<button class="btn small ' + a[2] + '" type="button" data-mb="' + a[0] + '">' + esc(a[1]) + "</button>").join("");
    b.hidden = false;
  }
  $("mbActions").addEventListener("click", async (e) => {
    const a = e.target.closest("[data-mb]"); if (!a) return;
    const st = M.state;
    if (a.dataset.mb === "show") {
      openSheet(FINISHED.includes(st.status) ? "mvDone" : "mvMoving");
      if (FINISHED.includes(st.status)) renderDone(st); else renderMoving(st);
      tick();
    } else if (a.dataset.mb === "resume") resume(null, false);
    else if (a.dataset.mb === "stop") stop();
    else if (a.dataset.mb === "close") { try { await api("/api/move/close", {}); } catch (_) {} await tick(); U.refresh(); loadMoved(); }
  });

  // ---------------------------------------------------------------- Moved to a drive: list and Bring back
  async function loadMoved() {
    let r;
    try { r = await api("/api/moved"); } catch (_) { return; }
    M.movedRows = (r.moved || []).slice().sort((a, b) => String(b.moved).localeCompare(String(a.moved)));
    $("movedBox").hidden = !M.movedRows.length;
    // Files now only in a cloud folder, still waiting for its sync app to free their space on this Mac.
    note("movedUploading", r.uploading ? plural(r.uploading, "file") + (r.uploading === 1 ? " is" : " are") + " still being uploaded by " + (r.uploadingTo || "your cloud folder") +
      ". To free the space now, right-click the ARK Cleanup folder in " + (r.uploadingTo || "your cloud folder") + " and choose Free up space (Remove Download on a Mac)." : "");
    const rows = M.movedRows.slice(0, 50).map((x) => {
      const when = x.moved ? new Date(x.moved).toLocaleDateString() : "";
      const line = [x.name, human(x.size), x.driveLabel, when].filter(Boolean).join(" · ");
      return '<div class="movedRow" data-id="' + esc(x.id) + '"><div class="mrText"><b title="' + esc(x.source) + '">' + esc(line) + "</b><span>" + esc(x.where || x.source) + "</span></div>" +
        (x.broughtBack ? '<span class="pill">Back on this ' + DEVICE + "</span>" : '<button class="btn small" type="button" data-back="' + esc(x.id) + '">Bring back</button>') + "</div>";
    });
    if (M.movedRows.length > 50) rows.push('<p class="sub small">and ' + (M.movedRows.length - 50) + " more</p>");
    $("movedRows").innerHTML = rows.join("");
  }
  $("movedRows").addEventListener("click", (e) => {
    const b = e.target.closest("[data-back]"); if (b) bringBack(b.dataset.back, null, b);
  });
  async function bringBack(id, password, button) {
    const b = button || document.querySelector('[data-back="' + CSS.escape(id) + '"]');
    if (b) { b.disabled = true; b.textContent = "Bringing it back…"; }
    try {
      const body = { id };
      if (password != null) body.password = password;
      const r = await api("/api/moved/bring-back", body);
      toast("Back in " + r.folder + ". The copy on the drive stays there too.", 6000);
      loadMoved();
    } catch (e) {
      if (b) { b.disabled = false; b.textContent = "Bring back"; }
      if (e.code === "SignIn") {
        const rec = M.movedRows.find((x) => x.id === id) || {};
        signIn({ mode: "back", id, label: rec.driveLabel, user: "" }, password != null ? "The password was not accepted." : "");
        return;
      }
      toast(e.message, 6000);
    }
  }

  // ---------------------------------------------------------------- public
  window.ArkMove = {
    open, pickDrive, signInTo, loadMoved,
    active: () => isActive(M.state) || (!!M.state && M.state.status === "paused" && !M.state.interrupted),
    quit: () => { clearTimeout(M.poll); clearInterval(M.waitTimer); $("mv").hidden = true; $("moveBanner").hidden = true; },
  };
  tick();
  loadMoved();
})();
