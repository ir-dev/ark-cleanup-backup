"""Flask wrapper: the guided, plain-language screen on top of the same scanner and actions.

Two ways to run it: from a terminal (``ark-cleanup-app`` / ``app.py``), where Ctrl+C stops it, or in
*app mode* from the desktop launcher (:mod:`ark_cleanup.desktop`), where a :class:`~ark_cleanup.desktop.Lifecycle`
decides when to stop: the page sends a heartbeat, says goodbye when it unloads and has a Quit button.
"""
from __future__ import annotations

import logging
import os
import secrets
import threading
import time
import webbrowser
from pathlib import Path
from typing import Callable, Optional
from urllib.parse import quote

from flask import Flask, Response, abort, jsonify, render_template, request

from .. import __version__
from .. import drives as D
from .. import movecore as M
from .. import keychain
from .. import rules as R
from ..actions import ActionError, choose_folder, empty_trash, reveal, run_command
from ..backup import Backup, default_target, usual_folders
from ..dest import FtpDest, MoveError, at_home, make_ftp_folder, use_ftp_folder
from ..mover import Mover, check_drive, holds_backup, make_dest, remembered
from ..friendly import PLAIN, TIER_CARDS, decorate
from ..scanner import Scanner
from ..server import App, free_port
from ..util import human

log = logging.getLogger("ark_cleanup.web")

HERE = Path(__file__).parent
LOCAL_HOSTS = ("127.0.0.1", "localhost", "::1", "[::1]")
DEVICE = {"mac": "this Mac", "win": "this PC", "linux": "this computer"}


def _ftp_password(rec: dict):
    if rec.get("kind") != "ftp":
        return None
    return keychain.load(rec.get("host", ""), rec.get("user") or "anonymous", int(rec.get("port") or 21))


def create_app(scanner: Scanner, token: str = None, lifecycle=None, drive_ok: Optional[Callable[[str], bool]] = None,
               mover: Optional[Mover] = None, backup: Optional[Backup] = None,
               cloud_ok: Optional[Callable[[str], bool]] = None,
               choose: Optional[Callable[[str, str], Optional[str]]] = None) -> Flask:
    """Build the Flask app. With a lifecycle the screen runs in app mode (Quit button, heartbeat).

    choose(prompt, start) asks the person for a folder (a folder of their own for Back up by itself) and gives its
    path, or None when they cancelled; by default macOS's own Choose window.

    drive_ok(path) decides whether a folder may be a destination; by default only a drive macOS has connected (an
    external disk or a network share), never a folder on this Mac's own disk, where a move would free nothing."""
    flask_app = Flask("ark_cleanup.web", template_folder=str(HERE / "templates"), static_folder=str(HERE / "static"), static_url_path="/static")
    flask_app.json.sort_keys = False
    core = App(scanner)
    if token:
        core.token = token
    flask_app.config["ARK_CLEANUP_TOKEN"] = core.token
    flask_app.extensions["ark_cleanup"] = core
    app_mode = lifecycle is not None

    @flask_app.before_request
    def alive():
        if lifecycle is not None:
            lifecycle.begin()

    @flask_app.before_request
    def guard():
        host = (request.host or "").split(":")[0]
        if host not in LOCAL_HOSTS:
            abort(403)
        if request.path.startswith("/api/"):
            tok = request.headers.get("X-Ark-Cleanup-Token") or request.args.get("t", "")
            if not secrets.compare_digest(tok, core.token):
                abort(401)

    @flask_app.teardown_request
    def answered(_exc):
        if lifecycle is not None:
            lifecycle.end()

    @flask_app.after_request
    def no_store(resp):
        resp.headers["Cache-Control"] = "no-store"
        resp.headers["X-Content-Type-Options"] = "nosniff"
        return resp

    @flask_app.errorhandler(ActionError)
    def action_error(exc):
        return jsonify({"error": str(exc)}), 409

    @flask_app.errorhandler(MoveError)
    def move_error(exc):
        # code lets the screen tell "ask for the password again" (SignIn) and "ask before using this server"
        # (AskPlain, AskCert with the certificate's fingerprint) from other refusals
        out = {"error": exc.reason, "code": exc.__class__.__name__}
        if getattr(exc, "fingerprint", None):
            out["fingerprint"] = exc.fingerprint
        return jsonify(out), 409

    @flask_app.errorhandler(401)
    def unauthorised(_exc):
        return jsonify({"error": "unauthorised"}), 401

    @flask_app.errorhandler(403)
    def forbidden(_exc):
        return jsonify({"error": "bad host"}), 403

    @flask_app.errorhandler(404)
    def not_found(_exc):
        return jsonify({"error": "not found"}), 404

    @flask_app.get("/")
    def index():
        return render_template("index.html", token=core.token, version=__version__, platform=scanner.cfg.os_key,
                               device=DEVICE[scanner.cfg.os_key], app_mode=app_mode)

    @flask_app.get("/api/state")
    def state():
        sync_moving()
        snap = scanner.snapshot()
        home, os_key = snap["home"], snap["platform"]
        for it in snap["items"]:
            decorate(it, home, os_key)
        snap["plain"] = PLAIN
        snap["tier_cards"] = TIER_CARDS
        return jsonify(snap)

    @flask_app.get("/api/ping")
    def ping():
        """Heartbeat from the page; also how a second launch finds a running ARK Cleanup."""
        return jsonify({"ok": True, "version": __version__, "status": scanner.status, "app_mode": app_mode})

    @flask_app.post("/api/bye")
    def bye():
        """The page is unloading (sent with sendBeacon). In app mode ARK Cleanup stops unless a page comes back soon."""
        if lifecycle is not None:
            lifecycle.bye()
        return Response(status=204)

    @flask_app.post("/api/quit")
    def quit_app():
        if lifecycle is None:
            abort(404)
        lifecycle.quit()
        return jsonify({"ok": True})

    @flask_app.post("/api/scan")
    def scan():
        started = scanner.start()
        return jsonify({"started": started, "status": scanner.status}), (200 if started else 409)

    @flask_app.post("/api/delete")
    def delete():
        body = request.get_json(silent=True) or {}
        ids = body.get("ids") or []
        if not isinstance(ids, list) or len(ids) > 20000:
            raise ActionError("ids must be a list")
        return jsonify(core.delete(ids, body.get("mode", "trash")))

    @flask_app.post("/api/keep")
    def keep():
        body = request.get_json(silent=True) or {}
        it = scanner.set_keep(str(body.get("id", "")), bool(body.get("keep", True)))
        if not it:
            abort(404)
        return jsonify({"id": it.id, "keep": it.keep})

    @flask_app.post("/api/reveal")
    def reveal_item():
        body = request.get_json(silent=True) or {}
        it = scanner.get(str(body.get("id", "")))
        if not it:
            abort(404)
        reveal(it.path)
        return jsonify({"ok": True})

    @flask_app.post("/api/hint")
    def hint():
        body = request.get_json(silent=True) or {}
        hid = str(body.get("id", ""))
        h = next((x for x in R.HINTS if x.id == hid), None)
        if not h or not h.cmd or not h.runnable:
            abort(404)
        before = scanner.disk()
        code, out = run_command(h.cmd)
        after = scanner.disk()
        return jsonify({"code": code, "output": out, "freed": max(0, after["free"] - before["free"]), "freed_human": human(max(0, after["free"] - before["free"])), "disk": after})

    @flask_app.post("/api/empty-trash")
    def empty():
        if scanner.status == "running":
            raise ActionError("a scan is running")
        before = scanner.disk()
        removed, errors = empty_trash(scanner.cfg.home)
        after = scanner.disk()
        for it in scanner.sorted_items():
            if it.kind == "trash" and not it.status:
                it.status = "emptied"
        return jsonify({"removed": removed, "errors": errors, "freed": max(0, after["free"] - before["free"]), "disk": after})

    @flask_app.get("/api/export")
    def export():
        fmt = request.args.get("format", "csv")
        if fmt == "csv":
            return Response(core.export_csv(), mimetype="text/csv", headers={"Content-Disposition": 'attachment; filename="ark-cleanup-report.csv"'})
        snap = scanner.snapshot()
        snap.pop("categories", None)
        return jsonify(snap)

    # ------------------------------------------------------------------ Move to a drive (move-spec/SPEC.md)
    home = scanner.cfg.home

    def item_moved(item_id: str) -> None:
        it = scanner.get(item_id)
        if it is not None:
            it.status = "moved"

    mv = mover or Mover(home, on_item_moved=item_moved, passwords=_ftp_password)
    if mover is not None and mv.on_item_moved is None:
        mv.on_item_moved = item_moved
    flask_app.extensions["ark_cleanup_mover"] = mv
    # One name for this Mac in every folder the app makes on a drive: the backup's, when one was handed in.
    device = backup.device if backup is not None else D.device_name()
    bk = backup or Backup(home, passwords=_ftp_password, device=device)
    try:
        bk.ensure_agent()        # the app may have been moved or replaced since Back up by itself was turned on
    except Exception:            # never let this keep the screen from starting
        log.exception("could not refresh the Back up by itself agent")
    flask_app.extensions["ark_cleanup_backup"] = bk
    if lifecycle is not None and hasattr(lifecycle, "hold"):
        # Closing the tab does not cut off a move, a backup the person started or a restore; Quit still does
        # (each carries on later from where it was).
        lifecycle.hold = lambda: mv.moving() or bk.running() or bk.restoring.get("status") == "running"
    folder_ok = drive_ok or (lambda path: any(v["path"] == path for v in D.volumes(home)))
    cloud_path_ok = cloud_ok or (lambda path: any(c["path"] == path for c in D.cloud_folders(home)))
    guide_video = (HERE / "static" / "guide" / "drive-guide.mp4").is_file()

    def body() -> dict:
        b = request.get_json(silent=True)
        return b if isinstance(b, dict) else {}

    def drive_from(b: dict) -> dict:
        rec = b.get("drive")
        if not isinstance(rec, dict):
            raise MoveError("choose a drive")
        if rec.get("kind") == "ftp":
            out = {"kind": "ftp", "host": str(rec.get("host", "")), "port": int(rec.get("port") or 21),
                   "user": str(rec.get("user") or ""), "base": str(rec.get("base") or "/"),
                   "label": str(rec.get("label") or rec.get("host") or ""), "tls": rec.get("tls")}
            if rec.get("beyond"):       # a server the person typed and accepted (SPEC.md "Servers beyond home")
                out.update({"beyond": True, "pin": rec.get("pin") or None, "plainOk": bool(rec.get("plainOk"))})
            return out
        path = os.path.abspath(str(rec.get("path", "")))
        if rec.get("kind") == "cloud":
            if not cloud_path_ok(path):
                raise MoveError("choose one of the cloud folders on this Mac")
            return {"kind": "cloud", "path": path, "label": str(rec.get("label") or os.path.basename(path)),
                    "provider": str(rec.get("provider") or "")}
        if not folder_ok(path):
            raise MoveError("choose a drive plugged into this Mac or a shared drive; a folder on this Mac frees no space")
        out = {"kind": "folder", "path": path, "label": str(rec.get("label") or os.path.basename(path)),
               "fs": rec.get("fs"), "network": bool(rec.get("network"))}
        if out["network"] and rec.get("host"):
            out.update({"host": str(rec["host"]), "share": os.path.basename(path)})   # to reconnect it later
        return out

    def sync_moving() -> None:
        """Items in a move that has not finished are "moving": out of the lists and the totals, so nobody removes
        them twice. When the move ends, the ones that stayed come back. Runs on every state read, so it also holds
        after a new scan or a restart."""
        job = mv.job
        if not job:
            return
        finished = job.get("status") in ("done", "stopped", "failed")
        for item_id in job.get("items") or {}:
            it = scanner.get(item_id)
            if it is None:
                continue
            if not finished and not it.status:
                it.status = "moving"
            elif finished and it.status == "moving":
                it.status = ""

    @flask_app.get("/api/drives")
    def drives_list():
        vols = D.volumes(home)
        known_drives = []
        for rec in mv.drives.all():
            r = dict(rec)
            if r.get("kind") == "folder":
                hit = next((v for v in vols if v.get("id") == r["id"]), None)
                r["connected"] = hit is not None
                if hit:
                    r.update({"path": hit["path"], "free": hit["free"]})
            elif r.get("kind") == "cloud":
                r["connected"] = os.path.isdir(r.get("path", ""))
            else:
                r["connected"] = D.port_open(r.get("host", ""), int(r.get("port") or 21), 1.0, bool(r.get("beyond")))
                r["hasPassword"] = _ftp_password(r) is not None
            known_drives.append(r)
        known = {r["id"] for r in known_drives}
        taken = {r.get("path") for r in known_drives if r.get("kind") == "cloud"}
        return jsonify({"device": device, "remembered": known_drives,
                        "volumes": [v for v in vols if not v.get("id") or v["id"] not in known],
                        "clouds": [c for c in D.cloud_folders(home) if c["path"] not in taken],
                        "guideVideo": guide_video})

    @flask_app.post("/api/drives/find")
    def drives_find():
        return jsonify(D.find(home))

    @flask_app.get("/api/drives/mounted")
    def drives_mounted():
        return jsonify({"volume": D.mounted_from(request.args.get("host", ""), request.args.get("share", ""))})

    @flask_app.post("/api/drives/connect")
    def drives_connect():
        b = body()
        if b.get("address"):
            try:
                target = D.parse_address(str(b["address"]))
            except ValueError as e:
                raise MoveError(str(e))
            if target.get("bare") and target.get("host"):
                # Typed with no smb:// or ftp://. At home that is a shared drive, as before. File sharing never leaves
                # home, so beyond home it can only be an FTP server: the screen asks for its sign-in and sends it back
                # as ftp://, and "Servers beyond home" takes over (SPEC.md). Nothing is sent to the server here.
                where = at_home(target["host"], 445)
                if where is None:
                    raise MoveError("Nothing answered at that address.")
                if where is False:
                    h = target["host"]
                    port = target.get("port") if target.get("port") not in (None, 0, 445) else 21
                    user = target.get("user") or ""
                    address = ("ftp://" + (quote(user, safe="") + "@" if user else "")
                               + ("[" + h + "]" if ":" in h else h) + (":%d" % port if port != 21 else "")
                               + "/" + quote(target.get("share") or "", safe="/"))
                    return jsonify({"kind": "ftp", "signIn": True, "host": h, "user": user, "address": address})
        else:
            target = {"kind": b.get("kind", "smb"), "host": str(b.get("host", "")), "port": int(b.get("port") or 0),
                      "share": str(b.get("share") or ""), "user": str(b.get("user") or ""), "base": str(b.get("base") or "/")}
        if not target.get("host"):
            raise MoveError("type the drive's address")
        if target["kind"] == "smb":
            url = D.open_smb(target["host"], target.get("share", ""), target.get("port") or 445, target.get("user", ""))
            return jsonify({"kind": "smb", "opened": url, "host": target["host"], "share": target.get("share", "")})
        user = str(b.get("user") or target.get("user") or "")
        password = str(b.get("password") or "")
        # Only an address the person typed can lead off the home network, and then only as far as they agreed:
        # pin is the certificate they accepted, plainOk that they accepted no encryption. Without either, connect()
        # raises AskCert / AskPlain and the screen asks.
        typed = bool(b.get("address"))
        beyond = typed and not FtpDest.is_home(target["host"], target.get("port") or 21)
        dest = FtpDest(target["host"], target.get("port") or 21, user, password, target.get("base") or "/",
                       str(b.get("label") or target["host"]), beyond=beyond,
                       pin=str(b.get("pin") or "") or None, plain_ok=bool(b.get("plainOk")))
        # A remembered drive keeps its folder. A new one: the person chooses the folder next (SPEC.md "The person
        # chooses the folder"), starting at the folder typed in the address, else where the server put them.
        known = bool(b.get("known"))
        try:
            dest.connect()
            if not known:
                start = M.ftp_folder(target.get("base") or "/")
                dest.base = start if start != "/" and dest.is_folder(start) else dest.where()
        finally:
            dest.close()
        rec = dest.describe()
        rec["trust"] = dest.trust
        rec["label"] = str(b.get("label") or ("Your router's drive" if target["host"] == D.gateway() else target["host"]))
        if b.get("remember") and password:
            keychain.save(rec["host"], rec["user"] or "anonymous", rec["port"], password)
        return jsonify({"kind": "ftp", "drive": rec, "choose": not known})

    def ftp_drive(b: dict):
        """The FTP drive a folder call is about, and a way in to it: the password sent, else the Keychain's."""
        rec = drive_from(b)
        if rec.get("kind") != "ftp":
            raise MoveError("only an FTP drive has folders to choose from here")
        password = b.get("password")
        if password is None:
            password = _ftp_password(rec)
        return rec, make_dest(rec, password)

    @flask_app.post("/api/drives/folders")
    def drives_folders():
        """Choose a folder on an FTP server: the folders in one folder, after opening one, going up ("open": ".."),
        or making one ("create": name). Nothing is written unless a folder is made."""
        b = body()
        rec, dest = ftp_drive(b)
        path = M.ftp_folder(str(b.get("path") or rec.get("base") or "/"))
        try:
            dest.connect()
            if "create" in b:
                path = make_ftp_folder(dest, path, str(b.get("create") or ""))
            elif b.get("open"):
                path = M.ftp_folder(path, str(b["open"]))
                if path is None:
                    raise MoveError("That folder cannot be opened.")
            names, here = dest.folders(path)
        finally:
            dest.close()
        return jsonify({"path": path, "folders": names, "here": here})

    @flask_app.post("/api/drives/folder")
    def drives_folder():
        """Use this folder: tested (ARK Cleanup's folder made there, or found) before it becomes the drive's base."""
        b = body()
        rec, dest = ftp_drive(b)
        path = M.ftp_folder(str(b.get("path") or "/"))
        try:
            dest.connect()
            use_ftp_folder(dest, path)
        finally:
            dest.close()
        rec["base"] = path
        return jsonify({"drive": rec})

    @flask_app.post("/api/drives/forget")
    def drives_forget():
        gone = mv.drives.forget(str(body().get("id", "")))
        if gone and gone.get("kind") == "ftp":
            keychain.delete(gone.get("host", ""), gone.get("user") or "anonymous", int(gone.get("port") or 21))
        return jsonify({"ok": bool(gone)})

    @flask_app.post("/api/drives/check")
    def drives_check():
        """Check a drive and remember it, without planning a move: for Back up by itself and Bring everything back.
        "expect" (the backup's answer Sign in): the drive must hold that marker, else NotTheDrive and nothing is
        written or remembered (SPEC.md "Signing in again proves the drive"). "for": "backup" when the drive is being
        chosen for the backup; anything else (Bring everything back) refuses a drive that holds the backup drive's
        id at another place, with HoldsBackup (SPEC.md "The backup's id at another place")."""
        b = body()
        rec = drive_from(b)
        purpose = "backup" if b.get("for") == "backup" else "restore"
        expect = b.get("expect")
        expect = expect if isinstance(expect, str) and expect else None
        password = b.get("password")
        if password is None:
            password = _ftp_password(rec)
        dest = make_dest(rec, password)
        try:
            info = check_drive(dest, device, measure=False, expect=expect, label=str(rec.get("label") or ""),
                               vet=holds_backup(rec, purpose, bk.settings()["driveId"], mv.drives))
        finally:
            dest.close()
        return jsonify({"drive": mv.drives.remember(remembered(rec, info, dest))})

    # ------------------------------------------------------------------ Back up by itself, Make room, Bring everything back
    def backup_state() -> dict:
        # "today at 7:42 PM" or "today at 19:42": the page says how this Mac writes times (ui.js, X-Ark-Clock).
        out = bk.status(hour12=request.headers.get("X-Ark-Clock") == "12")
        # The folders a person can tick: the usual ones in the home folder, and any other already chosen that was not
        # added from the screen. The folders the person added, each with its folder on the drive, come in "added".
        usual = usual_folders(home)
        mine = {a["path"] for a in out["added"]}
        out["choices"] = [{"path": f, "shown": shown(f), "on": f in out["folders"]}
                          for f in usual + [f for f in out["folders"] if f not in usual and f not in mine]]
        out["room_now"] = bk.room_size()
        out["restore"] = bk.restoring
        out["drives"] = [{"id": d["id"], "label": d.get("label", ""), "kind": d.get("kind")} for d in mv.drives.all()]
        return out

    @flask_app.get("/api/backup")
    def backup_get():
        return jsonify(backup_state())

    @flask_app.post("/api/backup")
    def backup_set():
        before = bk.settings()
        after = bk.configure(body())
        if after["on"] and (not before["on"] or after["driveId"] != before["driveId"]) and not mv.moving():
            bk.start_now(force=False)          # the first run, at once, under the usual conditions
        return jsonify(backup_state())

    @flask_app.post("/api/backup/choose")
    def backup_choose():
        """Add a folder: macOS's Choose window, then what the screen needs to ask where on the drive it goes."""
        path = (choose or choose_folder)("Choose a folder to back up", str(home))
        if not path:
            return jsonify({"cancelled": True})
        code = bk.check_folder(path)
        return jsonify({"path": path, "shown": shown(path), "target": default_target(path, home),
                        "problem": bk.problem_text(code) if code else ""})

    @flask_app.post("/api/backup/now")
    def backup_now():
        if mv.moving():
            raise MoveError("a move is running; the backup starts when it has finished")
        bk.start_now()
        return jsonify(backup_state())

    @flask_app.post("/api/backup/room")
    def backup_room():
        if mv.moving():
            raise MoveError("a move is running; make room when it has finished")
        bk.start_room(done=scanner_touch)      # in the background: every copy is read back and compared first
        return jsonify(backup_state())

    @flask_app.post("/api/backup/check")
    def backup_check():
        if mv.moving():
            raise MoveError("a move is running; check your backup when it has finished")
        bk.start_check()                       # in the background: copies are read back from the drive and compared
        return jsonify(backup_state())

    @flask_app.get("/api/restore/list")
    def restore_list():
        return jsonify({"folders": bk.restore_list(request.args.get("drive", ""))})

    @flask_app.post("/api/restore/start")
    def restore_start():
        b = body()
        if mv.moving():
            raise MoveError("a move is running; bring things back when it has finished")
        return jsonify(bk.restore(str(b.get("drive", "")), str(b.get("folder", ""))))

    @flask_app.get("/api/restore/state")
    def restore_state():
        return jsonify(bk.restoring)

    def scanner_touch() -> None:
        """Files Make room removed are gone from the lists too."""
        for it in scanner.sorted_items():
            if not it.status and not os.path.lexists(it.path):
                it.status = "moved"

    @flask_app.post("/api/move/plan")
    def move_plan():
        if scanner.status == "running":
            raise MoveError("wait for the scan to finish")
        b = body()
        ids = b.get("ids") or []
        if not isinstance(ids, list) or len(ids) > 20000:
            raise MoveError("ids must be a list")
        rec = drive_from(b)
        items = [it for it in (scanner.get(str(i)) for i in ids) if it is not None and not it.keep
                 and (not it.status or it.status.startswith("error"))]
        password = b.get("password")
        if password is None:
            password = _ftp_password(rec)
        return jsonify(mv.plan(items, rec, password, device,
                               vet=holds_backup(rec, "move", bk.settings()["driveId"], mv.drives)))

    @flask_app.post("/api/move/start")
    def move_start():
        b = body()
        only = b.get("pick")
        password = b.get("password")
        plan = mv.plans.get(str(b.get("plan", "")))
        if password is None and plan:
            password = _ftp_password(plan["drive"])
        out = mv.start(str(b.get("plan", "")), only if isinstance(only, list) else None, password)
        sync_moving()
        return jsonify(out)

    @flask_app.get("/api/move/state")
    def move_state():
        sync_moving()
        return jsonify(mv.state())

    @flask_app.post("/api/move/pause")
    def move_pause():
        return jsonify(mv.pause())

    @flask_app.post("/api/move/resume")
    def move_resume():
        b = body()
        password = b.get("password")
        out = mv.resume(password)
        drive = (mv.job or {}).get("drive") or {}
        if b.get("remember") and password and drive.get("kind") == "ftp":
            keychain.save(drive.get("host", ""), drive.get("user") or "anonymous", int(drive.get("port") or 21), password)
        return jsonify(out)

    @flask_app.post("/api/move/stop")
    def move_stop():
        return jsonify(mv.stop())

    @flask_app.post("/api/move/close")
    def move_close():
        sync_moving()   # before the finished move is forgotten: what stayed comes back into the lists
        return jsonify(mv.close())

    def shown(path: str) -> str:
        """~/Movies/a.mov for a path in the home folder, else the path itself."""
        h = str(home).rstrip("/") + "/"
        return "~/" + path[len(h):] if path.startswith(h) else path

    released = {"at": None}

    def release_cloud() -> list:
        """Files now only in a cloud folder: ask its sync app again (at most once a minute) to free their space."""
        waiting = mv.releases.waiting()
        if waiting and (released["at"] is None or time.monotonic() - released["at"] > 60):
            released["at"] = time.monotonic()
            threading.Thread(target=mv.releases.work, name="ark-cleanup-release", daemon=True).start()
        return waiting

    @flask_app.get("/api/moved")
    def moved_list():
        all_ = sorted(mv.moved.all(), key=lambda r: r.get("moved", ""), reverse=True)
        waiting = release_cloud()
        to = ""
        if waiting:
            clouds = [d for d in mv.drives.all() if d.get("kind") == "cloud"]
            hit = next((d for d in clouds if waiting[0].get("path", "").startswith(d.get("path", "\0"))), None)
            to = (hit or {}).get("label", "")
        return jsonify({"moved": [dict(r, where=shown(r.get("source", ""))) for r in all_[:300]], "count": len(all_),
                        "uploading": len(waiting), "uploadingTo": to})

    @flask_app.post("/api/moved/bring-back")
    def moved_back():
        b = body()
        out = mv.bring_back(str(b.get("id", "")), b.get("password"))
        return jsonify(dict(out, folder=shown(out["folder"])))

    return flask_app


def _watch(server, lifecycle, interval: float = 1.0) -> None:
    """Stop the server once the lifecycle says the screen is gone or Quit was pressed."""
    while True:
        time.sleep(interval)
        reason = lifecycle.reason_to_exit()
        if reason:
            print("ARK Cleanup stopping: %s" % reason, flush=True)
            server.shutdown()
            return


def serve(scanner: Scanner, port: int = 0, open_browser: bool = True, lifecycle=None,
          on_ready: Optional[Callable[[str, int, str], None]] = None) -> None:
    """Run the guided screen on 127.0.0.1 until Ctrl+C or, with a lifecycle, until it says stop.

    on_ready(url, port, token) is called once the server is bound and before the scan starts.
    """
    from werkzeug.serving import make_server

    flask_app = create_app(scanner, lifecycle=lifecycle)
    token = flask_app.config["ARK_CLEANUP_TOKEN"]
    server = make_server("127.0.0.1", free_port(port), flask_app, threaded=True)
    server.daemon_threads = True
    port = server.server_address[1]
    url = "http://127.0.0.1:%d/?t=%s" % (port, token)
    print("ARK Cleanup %s (guided screen) is running at %s" % (__version__, url), flush=True)
    print("Press Ctrl+C to stop." if lifecycle is None else "Quit from the screen, or close its tab.", flush=True)
    if on_ready:
        on_ready(url, port, token)
    scanner.start()
    if open_browser:
        threading.Timer(0.8, lambda: webbrowser.open(url)).start()
    if lifecycle is not None:
        threading.Thread(target=_watch, args=(server, lifecycle), name="ark-cleanup-lifecycle", daemon=True).start()
    try:
        server.serve_forever(poll_interval=0.5)
    except KeyboardInterrupt:
        pass
    finally:
        scanner.cancel()
        flask_app.extensions["ark_cleanup_mover"].shutdown()
        flask_app.extensions["ark_cleanup_backup"].shutdown()
        server.server_close()
