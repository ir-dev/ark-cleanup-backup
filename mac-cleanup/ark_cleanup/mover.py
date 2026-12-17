"""Move to a drive: copy the chosen files to a drive, check every copy, and only then remove the originals.

The engine follows `move-spec/SPEC.md` ("The move"): files go biggest first in 4 MiB chunks, each chunk hashed and
recorded in a journal (`~/.ark-cleanup/moves/<id>.json`) so a move carries on where it stopped after a pause, a lost
connection, or a restart. A copy is read back and compared chunk by chunk; only a copy that passed is kept, and only
then is the original removed, for good (a bin would keep the space taken; the drive holds the copy).

Standard library only, Python 3.9.
"""
from __future__ import annotations

import errno
import fcntl
import hashlib
import json
import os
import posixpath
import shutil
import stat
import statistics
import subprocess
import sys
import threading
import time
import uuid
from collections import deque
from datetime import datetime, timezone
from pathlib import Path
from typing import Callable, Dict, Iterable, List, Optional, Tuple

from . import movecore as M
from .actions import ActionError, assert_deletable
from .dest import (AskCert, AskPlain, CertChanged, CloudDest, DriveFull, DriveGone, FolderDest, FtpDest, HoldsBackup,
                   MoveError, NotHome, NotTheDrive, Refused, SignIn, cloud_release, cloud_uploaded)
from .util import alloc_size, data_dir, is_placeholder

PROBE_BYTES = 32 * 1024 * 1024
PROBE_SECONDS = 8.0
SAVE_EVERY = 2.0
RETRY = (2, 4, 8, 15, 30)

STATE_WORDS = {"waiting": "Waiting", "copying": "Copying", "copied": "Checking", "checking": "Checking",
               "safe": "Moved", "removed": "Moved", "done": "Moved"}
ADVICE = {
    "stalled": "The drive stopped answering. Is it still plugged in and powered?",
    "weak_wifi": "The Wi-Fi signal is weak here. Moving closer to the router speeds this up.",
    "slow_band": "You are on the slower 2.4 GHz Wi-Fi band. Your router's 5 GHz network, if it has one, is faster.",
    "slow_drive": "Your Wi-Fi is fast; the drive is the slow part. A blue (USB 3) port on the router can help.",
    "low_battery": "The battery is low. Plug in the charger so the move is not paused.",
    "hot": "The Mac is warm, so the move slows down to let it cool.",
}
PAUSED_BATTERY = "Paused to save the battery. Plug in the charger to carry on."
CHANGED = "the file changed while it was being moved"
GONE = "it is no longer here"
NOT_ALLOWED = M.DENIED_REASON           # "ARK Cleanup is not allowed to read it"
TOO_BIG = M.FAT32_REASON                # "it is over 4 GB and the drive's format (FAT32) cannot hold it"
MISMATCH = "the copy on the drive did not match"
ICLOUD = "it is stored in iCloud, not on this Mac"


def now_iso() -> str:
    return datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")


def mtime_ms(st: os.stat_result) -> int:
    return int(st.st_mtime_ns // 1_000_000)


def json_text(data, **kw) -> str:
    """JSON as UTF-8 text writes it, except when something in it cannot be UTF-8 (a lone surrogate such as "\\ud800",
    which only a damaged or hand-made file on a drive holds): then JSON's own \\u escapes are written instead, so one
    such name never stops an index, a status or a setting from being saved."""
    text = json.dumps(data, ensure_ascii=False, **kw)
    try:
        text.encode("utf-8")
    except UnicodeEncodeError:
        return json.dumps(data, ensure_ascii=True, **kw)
    return text


def write_json(path: Path, data) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    tmp = path.with_name(path.name + ".tmp")
    with open(tmp, "w", encoding="utf-8") as fh:
        fh.write(json_text(data, separators=(",", ":")))
        fh.flush()
        os.fsync(fh.fileno())
    os.replace(tmp, path)


def read_json(path: Path, default):
    try:
        with open(path, "r", encoding="utf-8") as fh:
            return json.load(fh)
    except (OSError, ValueError):
        return default


def human(n: float) -> str:
    units = ["B", "KB", "MB", "GB", "TB"]
    i = 0
    n = float(n or 0)
    while n >= 1024 and i < len(units) - 1:
        n /= 1024
        i += 1
    return ("%d" % n if i == 0 else ("%.0f" % n if n >= 100 else ("%.1f" % n).replace(".0", ""))) + " " + units[i]


def relative_for(path: str, home: Path) -> str:
    """SPEC.md: below the home folder as it is, anything else under Other/."""
    p = os.path.abspath(path)
    h = os.path.abspath(str(home))
    if p == h or p.startswith(h.rstrip(os.sep) + os.sep):
        return os.path.relpath(p, h).replace(os.sep, "/")
    return "Other/" + p.lstrip(os.sep).replace(os.sep, "/")


def eta_before(est: dict) -> str:
    """SPEC.md: before starting, eta_text without its trailing " left"."""
    text = M.eta_text(est["low"], est["high"])
    return text[: -len(" left")] if text.endswith(" left") else text


def file_id(path: str) -> str:
    return hashlib.sha1(path.encode("utf-8", "surrogateescape")).hexdigest()[:16]


# ---------------------------------------------------------------------------------------------- remembered drives

class Drives:
    """drives.json: every drive ARK Cleanup has checked, keyed by the id in the drive's marker. No passwords."""

    def __init__(self, path: Path):
        self.path = path
        self.lock = threading.Lock()

    def all(self) -> List[dict]:
        data = read_json(self.path, {"drives": []})
        return [d for d in data.get("drives", []) if isinstance(d, dict) and d.get("id")]

    def get(self, did: str) -> Optional[dict]:
        return next((d for d in self.all() if d["id"] == did), None)

    def remember(self, rec: dict) -> dict:
        with self.lock:
            drives = [d for d in self.all() if d["id"] != rec["id"]]
            drives.insert(0, rec)
            write_json(self.path, {"v": 1, "drives": drives})
        return rec

    def forget(self, did: str) -> Optional[dict]:
        with self.lock:
            drives = self.all()
            gone = next((d for d in drives if d["id"] == did), None)
            write_json(self.path, {"v": 1, "drives": [d for d in drives if d["id"] != did]})
        return gone


class MovedList:
    """moved.json: every file moved to a drive, for the Moved list and Bring back."""

    def __init__(self, path: Path):
        self.path = path
        self.lock = threading.Lock()

    def all(self) -> List[dict]:
        return read_json(self.path, {"moved": []}).get("moved", [])

    def get(self, mid: str) -> Optional[dict]:
        return next((m for m in self.all() if m.get("id") == mid), None)

    def add(self, rec: dict) -> None:
        with self.lock:
            moved = [m for m in self.all() if not (m.get("source") == rec["source"] and m.get("remote") == rec["remote"]
                                                   and m.get("driveId") == rec["driveId"] and not m.get("broughtBack"))]
            moved.insert(0, rec)
            write_json(self.path, {"v": 1, "moved": moved[:20000]})

    def update(self, mid: str, **changes) -> Optional[dict]:
        with self.lock:
            moved = self.all()
            hit = None
            for m in moved:
                if m.get("id") == mid:
                    m.update(changes)
                    hit = m
            write_json(self.path, {"v": 1, "moved": moved})
        return hit


def make_dest(rec: dict, password: Optional[str] = None):
    if rec.get("kind") == "ftp":
        return FtpDest(rec["host"], rec.get("port", 21), rec.get("user", ""), password or "", rec.get("base", "/"),
                       rec.get("label", ""), rec.get("tls"), bool(rec.get("beyond")), rec.get("pin"),
                       bool(rec.get("plainOk")))
    if rec.get("kind") == "cloud":
        return CloudDest(rec["path"], rec.get("label", ""), rec.get("provider", ""))
    return FolderDest(rec["path"], rec.get("label", ""), rec.get("fs"))


class WorkLock:
    """One job at a time, across processes: the app and the background backup share ~/.ark-cleanup/work.lock.

    A move the person starts asks a running backup to step aside (work.yield); the backup sees that at its next
    chunk, keeps its journal and carries on at its next run. A backup never asks: it waits for its next run."""
    ASK_SECONDS = 120

    def __init__(self, folder: Path):
        self.folder = folder
        self.path = folder / "work.lock"
        self.ask = folder / "work.yield"
        self.fd: Optional[int] = None

    def acquire(self, wait: float = 0.0, ask: bool = False) -> bool:
        self.folder.mkdir(parents=True, exist_ok=True)
        fd = os.open(str(self.path), os.O_RDWR | os.O_CREAT, 0o600)
        end = time.monotonic() + wait
        asked = False
        try:
            while True:
                try:
                    fcntl.flock(fd, fcntl.LOCK_EX | fcntl.LOCK_NB)
                    self.fd, fd = fd, None
                    return True
                except OSError:
                    if time.monotonic() >= end:
                        return False
                    if ask and not asked:
                        self.ask.write_text(str(os.getpid()))
                        asked = True
                    time.sleep(0.2)
        finally:
            if fd is not None:
                os.close(fd)
            if asked:
                try:
                    self.ask.unlink()
                except OSError:
                    pass

    def release(self) -> None:
        if self.fd is not None:
            try:
                fcntl.flock(self.fd, fcntl.LOCK_UN)
            finally:
                os.close(self.fd)
                self.fd = None

    def asked(self) -> bool:
        """Someone is waiting for this job to step aside (a request older than two minutes is a leftover)."""
        try:
            return time.time() - self.ask.stat().st_mtime < self.ASK_SECONDS
        except OSError:
            return False

    def held_elsewhere(self) -> bool:
        if self.fd is not None:
            return False
        if self.acquire():
            self.release()
            return False
        return True


class Releases:
    """release.json: files now only in a cloud folder, waiting for the sync app to make them online-only so their
    space really comes back (SPEC.md "Cloud folders change three steps"). Nothing here deletes anything: macOS
    refuses to evict a file the cloud does not hold yet, and then it simply stays on the list."""
    GIVE_UP_DAYS = 30

    def __init__(self, path: Path):
        self.path = path
        self.lock = threading.Lock()

    def _read(self) -> dict:
        data = read_json(self.path, {})
        if not isinstance(data, dict):
            data = {}
        data.setdefault("files", [])
        data.setdefault("freed", 0)
        return data

    def waiting(self) -> List[dict]:
        return self._read()["files"]

    def freed(self) -> int:
        return int(self._read()["freed"])

    def add(self, path: str, size: int) -> None:
        with self.lock:
            data = self._read()
            data["files"] = [f for f in data["files"] if f.get("path") != path]
            data["files"].append({"path": path, "size": int(size), "since": now_iso()})
            write_json(self.path, dict(data, v=1))

    def work(self, uploaded=cloud_uploaded, release=cloud_release) -> dict:
        """One pass: ask the sync app to free every file that is uploaded. Returns what was freed and what waits."""
        with self.lock:
            data = self._read()
            if not data["files"]:
                return {"freed": 0, "waiting": 0, "total": int(data["freed"])}
            freed, ask = 0, []
            for f in data["files"]:
                try:
                    st = os.lstat(f["path"])
                except OSError:
                    continue                      # the person moved or removed it: nothing left to free
                if is_placeholder(st):
                    freed += int(f["size"])
                else:
                    ask.append(f)
            keep = []
            if ask:
                ready = [f for f, up in zip(ask, uploaded([f["path"] for f in ask])) if up is not False]
                if ready:
                    release([f["path"] for f in ready])
                cutoff = time.time() - self.GIVE_UP_DAYS * 86400
                for f in ask:
                    try:
                        st = os.lstat(f["path"])
                    except OSError:
                        continue
                    if is_placeholder(st):
                        freed += int(f["size"])
                    elif _iso_seconds(f.get("since", "")) >= cutoff:
                        keep.append(f)
            data["files"] = keep
            data["freed"] = int(data["freed"]) + freed
            write_json(self.path, dict(data, v=1))
            return {"freed": freed, "waiting": len(keep), "total": int(data["freed"])}


def _iso_seconds(text: str) -> float:
    try:
        return datetime.strptime(text, "%Y-%m-%dT%H:%M:%SZ").replace(tzinfo=timezone.utc).timestamp()
    except (ValueError, TypeError):
        return 0.0


def remembered(rec: dict, info: dict, dest) -> dict:
    """The drive record to keep after a check: its marker id, format, speed, and (FTP) how it may be reached."""
    rec = {k: v for k, v in rec.items() if k != "password"}
    rec.update({"id": info["id"], "fs": info["fs"] if rec.get("kind") == "folder" else None,
                "speed": info.get("speed") or rec.get("speed"), "lastSeen": now_iso()})
    if rec.get("kind") == "ftp":
        rec["tls"] = dest.tls
        if dest.beyond:
            rec.update({"beyond": True, "pin": dest.pin, "plainOk": dest.plain_ok})
    return rec


# ---------------------------------------------------------------------------------------------- the check

def read_marker(dest) -> Optional[str]:
    text = dest.read_text(M.ROOT + "/" + M.MARKER)
    if not text:
        return None
    try:
        data = json.loads(text)
        mid = str(data.get("id") or "")
        return mid or None
    except (ValueError, AttributeError):
        return None


def ensure_readme(dest) -> bool:
    """Make sure the drive explains itself (SPEC.md "The drive explains itself"): write movecore.readme_text() into
    ARK Cleanup's folder when movecore.readme_due says so: when there is none, or the file there is exactly a text an
    earlier version wrote. Anything else of that name (the current text, or a file the family made or wrote notes
    in) is left as it is. True when it was written. Never fails a check or a run: a drive that refuses it, or a link
    in its place, simply leaves the drive without a Read me."""
    rel = M.ROOT + "/" + M.README
    try:
        size = dest.size(rel)
        digest = None
        if size >= 0:
            if size > 64 * 1024:
                return False
            h, got = hashlib.sha256(), 0
            for b in dest.read(rel):
                h.update(b)
                got += len(b)
                if got > 64 * 1024:
                    return False
            digest = h.hexdigest()
        if not M.readme_due(digest):
            return False
        dest.write_text(rel, M.readme_text())
        return True
    except (MoveError, OSError):
        return False


def probe(dest) -> Dict:
    """Measure the drive (SPEC.md "The check before a move"): write speed, read speed, cost of one file."""
    rel = M.ROOT + "/.ark-speedtest"
    block = os.urandom(1024 * 1024)
    t0 = time.monotonic()
    w = dest.open_writer(rel, 0)
    n = 0
    try:
        while n < PROBE_BYTES and time.monotonic() - t0 < PROBE_SECONDS:
            w.write(block)
            n += len(block)
        w.commit()
    finally:
        w.close()
    write_s = max(time.monotonic() - t0, 1e-3)
    t0 = time.monotonic()
    m = 0
    reader = dest.read(rel)
    try:
        for b in reader:
            m += len(b)
            if time.monotonic() - t0 > PROBE_SECONDS:
                break
    finally:
        close = getattr(reader, "close", None)
        if close:
            close()
    read_s = max(time.monotonic() - t0, 1e-3)
    dest.delete(rel)
    t0 = time.monotonic()
    names = [M.ROOT + "/.ark-probe-%d" % i for i in range(5)]
    for name in names:
        pw = dest.open_writer(name, 0)
        try:
            pw.write(b"x")
            pw.commit()
        finally:
            pw.close()
    per_file = (time.monotonic() - t0) / 5
    for name in names:
        dest.delete(name)
    return {"writeBps": n / write_s, "readBps": (m / read_s) if m else 0.0, "perFileS": per_file, "measured": now_iso()}


def same_place(a: dict, b: dict) -> bool:
    """Do two drive records name the same place (SPEC.md "The backup's id at another place")? The same kind and, for
    FTP, the same host (letter case aside), port and folder; for a drive, a shared folder or a cloud folder on this
    Mac, the same path."""
    def num(v, default: int) -> int:
        try:
            return int(v or default)
        except (TypeError, ValueError):
            return -1

    kind = a.get("kind") or "folder"
    if kind != (b.get("kind") or "folder"):
        return False
    if kind == "ftp":
        return (str(a.get("host") or "").lower() == str(b.get("host") or "").lower()
                and num(a.get("port"), 21) == num(b.get("port"), 21)
                and (str(a.get("base") or "/").rstrip("/") or "/") == (str(b.get("base") or "/").rstrip("/") or "/"))
    return os.path.normpath(str(a.get("path") or "")) == os.path.normpath(str(b.get("path") or ""))


def holds_backup(rec: dict, purpose: str, backup_id: str, drives: "Drives") -> Callable[[str], None]:
    """check_drive's vet for a drive chosen for `purpose` ("move", "backup" or "restore"): a drive that carries the
    backup drive's id at another place than the remembered one is refused with HoldsBackup, unless it was chosen for
    the backup itself (setting it up or Change, which may move the backup to a copy of its folder: SPEC.md "The
    backup's id at another place")."""
    def vet(found: str) -> None:
        if purpose == "backup" or not backup_id or found != backup_id:
            return
        known = drives.get(found)
        if known is not None and not same_place(known, rec):
            raise HoldsBackup(str(known.get("label") or ""))
    return vet


def check_drive(dest, device: str, measure: bool = True, expect: Optional[str] = None, label: str = "",
                vet: Optional[Callable[[str], None]] = None) -> Dict:
    """Connect, make sure ARK Cleanup's folders and the marker are there, and measure the drive.

    expect: signing in again to the backup's drive (SPEC.md "Signing in again proves the drive"). Its marker must be
    that id: another one, or none, raises NotTheDrive (label: the drive's name, for the words) before anything is
    written, so no marker is ever made on whatever answered at the drive's address. vet: called with the marker's id
    when the drive has one, before anything is written (holds_backup); it raises to refuse the drive."""
    dest.connect()
    found = read_marker(dest)
    if expect is not None and found != expect:
        raise NotTheDrive(label)
    if found and vet is not None:
        vet(found)
    dest.makedirs(M.ROOT)
    mid = found or read_marker(dest)
    if not mid:
        mid = str(uuid.uuid4())
        dest.write_text(M.ROOT + "/" + M.MARKER, json.dumps({"app": "ARK Cleanup", "v": 1, "id": mid, "created": now_iso()}))
    dest.makedirs(M.ROOT + "/" + M.device_folder(device))
    ensure_readme(dest)
    out = {"id": mid, "free": dest.free(), "fs": dest.fs(), "speed": None}
    if measure and dest.kind != "cloud":      # a speed test in a cloud folder would be uploaded
        out["speed"] = probe(dest)
    return out


def new_file(path: str, st: os.stat_result, home: Path, device: str, item_id: str = "", item_path: str = "",
             item_dir: bool = False, relative: Optional[str] = None) -> dict:
    """One file's entry in a journal, waiting to be copied. relative: its place below the device folder on the drive,
    when not the usual relative_for (a backup folder the person sent somewhere of their own choosing)."""
    rel = relative if relative is not None else relative_for(path, home)
    return {"id": file_id(path), "item": item_id, "itemPath": item_path, "itemDir": item_dir,
            "source": path, "name": os.path.basename(path),
            "size": st.st_size, "mtime": mtime_ms(st), "remote": M.remote_path(device, rel),
            "state": "waiting", "offset": 0, "chunks": [], "sha256": "", "reason": "", "freed": 0}


# ---------------------------------------------------------------------------------------------- choosing the files

def plan_files(items: Iterable, home: Path, device: str) -> Dict:
    """Turn the chosen scan items into the files to move. Safe-to-clean scraps, the Trash, protected places and
    iCloud placeholders are left out (and counted), folders become the files inside them."""
    files: List[dict] = []
    left_out = {"scraps": 0, "trash": 0, "protected": 0, "icloud": 0, "gone": 0}
    seen = set()

    def add(path: str, item_id: str, item_path: str, item_dir: bool) -> None:
        try:
            st = os.lstat(path)
        except OSError:
            left_out["gone"] += 1
            return
        if not stat.S_ISREG(st.st_mode) or path in seen:
            return
        if is_placeholder(st):
            left_out["icloud"] += 1
            return
        seen.add(path)
        files.append(new_file(path, st, home, device, item_id, item_path, item_dir))

    for it in items:
        if it.kind == "trash":
            left_out["trash"] += 1
            continue
        if it.tier == 1:
            left_out["scraps"] += 1
            continue
        try:
            assert_deletable(it.path, home)
        except ActionError:
            left_out["protected"] += 1
            continue
        if os.path.isdir(it.path) and not os.path.islink(it.path):
            for root, dirs, names in os.walk(it.path, followlinks=False):
                dirs[:] = [d for d in dirs if not os.path.islink(os.path.join(root, d))]
                for name in names:
                    add(os.path.join(root, name), it.id, it.path, True)
        else:
            add(it.path, it.id, it.path, False)
    files.sort(key=lambda f: (-f["size"], f["source"]))
    return {"files": files, "leftOut": left_out}


# ---------------------------------------------------------------------------------------------- battery and keeping awake

def read_battery():
    """(percent, charging) from pmset, or (None, None) on a Mac without a battery."""
    if sys.platform != "darwin":
        return None, None
    try:
        out = subprocess.run(["pmset", "-g", "batt"], capture_output=True, text=True, timeout=5).stdout
    except (OSError, subprocess.SubprocessError):
        return None, None
    charging = "AC Power" in out
    for part in out.replace(";", " ").split():
        if part.endswith("%") and part[:-1].isdigit():
            return int(part[:-1]), charging
    return None, None


class _Pause(Exception):
    pass


class _Stop(Exception):
    pass


def read_index(dest, device: str) -> dict:
    """The device's index on the drive, or a new empty one. Entries and keys this version does not know are kept."""
    return load_index(dest, device)[0]


def load_index(dest, device: str) -> Tuple[dict, bool]:
    """read_index, and whether the index could be read: False when something is there that is not an index (not
    JSON, or not an object with a "files" list; an empty file too) or that the drive would not let be read. Nothing
    there at all is no index yet, and reads as True (SPEC.md "Check my backup", what it says)."""
    rel = M.ROOT + "/" + M.device_folder(device) + "/" + M.INDEX
    text = dest.read_text(rel)
    try:
        index = json.loads(text or "null")
    except (ValueError, RecursionError):
        index = None
    readable = True
    if not isinstance(index, dict) or not isinstance(index.get("files"), list):
        if text is not None:
            readable = False
        else:
            try:
                readable = dest.size(rel) < 0       # read_text gives None for nothing there and for a refused read
            except (MoveError, OSError):
                readable = False
        index = {"app": "ARK Cleanup", "v": 1, "device": device, "files": []}
    index["files"] = [e for e in index["files"] if isinstance(e, dict)]
    return index, readable


def moved_record(f: dict, drive: dict, moved_at: str) -> dict:
    return {"id": uuid.uuid4().hex[:16], "name": f["name"], "source": f["source"], "remote": f["remote"],
            "driveId": drive["id"], "driveLabel": drive.get("label", ""), "size": f["size"], "mtime": f["mtime"],
            "sha256": f["sha256"], "moved": moved_at, "broughtBack": None}


# ---------------------------------------------------------------------------------------------- the engine

class Mover:
    """One move at a time. Runs in a background thread; the screen polls state().

    auto=True makes this the engine of Back up by itself: its journal is moves/auto.json, the originals stay, and
    it never waits for a person. It steps aside for a move (WorkLock), leaves when may_run says the conditions no
    longer hold or the drive is away, and says why in `left`."""

    def __init__(self, home, on_item_moved: Optional[Callable[[str], None]] = None,
                 battery: Callable = read_battery, keep_awake: bool = True,
                 passwords: Optional[Callable[[dict], Optional[str]]] = None, auto: bool = False):
        self.home = Path(home)
        self.dir = data_dir(home)
        self.moves_dir = self.dir / "moves"
        self.drives = Drives(self.dir / "drives.json")
        self.moved = MovedList(self.dir / "moved.json")
        self.releases = Releases(self.dir / "release.json")
        self.work = WorkLock(self.dir)
        self.auto = auto
        self.may_run: Optional[Callable[[], str]] = None
        self.left = ""
        self._may_at: Optional[float] = None
        self._index_dirty = 0
        self._index_at: Optional[float] = None
        self.on_item_moved = on_item_moved
        self.battery = battery
        self.keep_awake = keep_awake
        self.passwords = passwords or (lambda rec: None)
        self.lock = threading.RLock()
        self.job: Optional[dict] = None
        self.dest = None
        self.thread: Optional[threading.Thread] = None
        self.plans: Dict[str, dict] = {}
        self._pause = threading.Event()
        self._stop = threading.Event()
        self._wake = threading.Event()
        self._quitting = False
        self._last_save: Optional[float] = None   # time.monotonic() can start near 0
        self._index: Optional[dict] = None
        self._reset_speed()
        if not auto:
            self._load_interrupted()

    # -- speed and time
    def _reset_speed(self) -> None:
        self._samples = {"write": deque(maxlen=30), "read": deque(maxlen=30)}
        self._cur = {"write": [None, 0], "read": [None, 0]}
        self._phase = "write"
        self._last_progress = time.monotonic()
        self._battery = (None, None)
        self._battery_at: Optional[float] = None
        self._verified = {}

    def _progress(self, n: int, phase: str) -> None:
        sec = int(time.monotonic())
        cur = self._cur[phase]
        if cur[0] == sec:
            cur[1] += n
        else:
            if cur[0] is not None:
                self._samples[phase].append(cur[1])
                gap = sec - cur[0] - 1
                if 0 < gap <= 3:
                    self._samples[phase].extend([0] * gap)
            self._cur[phase] = [sec, n]
        self._phase = phase
        self._last_progress = time.monotonic()

    def _speed(self, phase: str) -> float:
        s = self._samples[phase]
        if s:
            return sum(s) / len(s)
        probe_ = (self.job or {}).get("probe") or {}
        return float(probe_.get("writeBps" if phase == "write" else "readBps") or 0)

    def _cv(self) -> float:
        s = list(self._samples[self._phase])
        if len(s) < 3:
            return 0.0
        mean = sum(s) / len(s)
        return statistics.pstdev(s) / mean if mean > 0 else 0.6

    # -- the journal
    def _journal_path(self, job: dict) -> Path:
        return self.moves_dir / ("auto.json" if job.get("auto") else job["id"] + ".json")

    def _save(self, force: bool = False) -> None:
        if not self.job:
            return
        t = time.monotonic()
        if force or self._last_save is None or t - self._last_save >= SAVE_EVERY:
            write_json(self._journal_path(self.job), self.job)
            self._last_save = t

    def _load_interrupted(self) -> None:
        if not self.moves_dir.is_dir():
            return
        jobs = []
        for p in self.moves_dir.glob("*.json"):
            j = read_json(p, None)
            if isinstance(j, dict) and j.get("v") == 1 and j.get("files") is not None and not j.get("auto"):
                jobs.append(j)
        jobs.sort(key=lambda j: j.get("created", ""), reverse=True)
        for j in jobs:
            if j.get("status") in ("running", "waiting", "paused", "starting"):
                j["status"] = "paused"
                j["interrupted"] = True
                self.job = j
                return
            if j.get("status") in ("done", "stopped", "failed") and not j.get("closed"):
                self.job = j
                return

    # -- planning and starting
    def plan(self, items, rec: dict, password: Optional[str], device: str,
             vet: Optional[Callable[[str], None]] = None) -> Dict:
        """Check the drive and work out what goes, with room and time. Nothing is moved yet. vet: as check_drive's."""
        if self.busy() and not (self.job and self.job.get("status") in ("done", "stopped", "failed")):
            raise MoveError("a move is already running")
        dest = make_dest(rec, password)
        try:
            info = check_drive(dest, device, vet=vet)
        finally:
            dest.close()
        rec = remembered(rec, info, dest)
        self.drives.remember(rec)
        picked = plan_files(items, self.home, device)
        files = picked["files"]
        fit = M.fit_check(info["free"], [{"id": f["id"], "size": f["size"]} for f in files], info["fs"])
        du = shutil.disk_usage(str(self.home))
        sp = info["speed"]
        total = sum(f["size"] for f in files)
        est = M.estimate(total, len(files), sp["writeBps"], sp["readBps"], sp["perFileS"], True, 0.0) if sp else None
        plan_id = uuid.uuid4().hex[:12]
        self.plans = {plan_id: {"drive": rec, "files": files, "device": device, "created": time.time()}}
        return {"plan": plan_id, "drive": rec, "files": len(files), "bytes": total, "free": info["free"],
                "fs": info["fs"], "fit": fit, "tight": M.device_space_tight(du.free, du.total),
                "leftOut": picked["leftOut"], "speed": sp, "tls": rec.get("tls"),
                "eta": None if est is None else {"low": est["low"], "high": est["high"], "text": eta_before(est)},
                "items": [{"id": f["id"], "name": f["name"], "size": f["size"]} for f in files[:500]]}

    def start(self, plan_id: str, only: Optional[List[str]] = None, password: Optional[str] = None) -> dict:
        with self.lock:
            if self.job and self.job.get("status") in ("done", "stopped", "failed"):
                self.close()
            if self.busy():
                raise MoveError("a move is already running")
            plan = self.plans.pop(plan_id, None)
            if not plan:
                raise MoveError("that plan is out of date; choose the drive again")
            files = plan["files"]
            if only is not None:
                keep = set(only)
                files = [f for f in files if f["id"] in keep]
            if not files:
                raise MoveError("nothing to move")
            items: Dict[str, dict] = {}
            for f in files:
                entry = items.setdefault(f["item"], {"path": f.get("itemPath", ""), "dir": bool(f.get("itemDir")), "files": []})
                entry["files"].append(f["id"])
            rec = plan["drive"]
            self.job = {"v": 1, "id": uuid.uuid4().hex, "created": now_iso(), "status": "starting", "interrupted": False,
                        "mode": "move", "drive": {k: v for k, v in rec.items() if k != "password"},
                        "device": plan["device"], "probe": rec.get("speed") or {}, "files": files, "items": items,
                        "error": "", "closed": False}
            self.dest = make_dest(rec, password)
            self._save(force=True)
            self._launch()
            return self.state()

    def start_backup(self, rec: dict, password: Optional[str], device: str, files: List[dict],
                     may_run: Optional[Callable[[], str]] = None) -> None:
        """Back up by itself: copy and check these files, keep the originals. Carries on from moves/auto.json where
        an earlier run was cut: a file still half copied keeps its checked chunks."""
        if not self.auto:
            raise MoveError("this engine does not run backups")
        with self.lock:
            if self.thread and self.thread.is_alive():
                raise MoveError("a backup is already running")
            old = read_json(self.moves_dir / "auto.json", None)
            carry: Dict[str, dict] = {}
            if isinstance(old, dict) and (old.get("drive") or {}).get("id") == rec.get("id"):
                for g in old.get("files") or []:
                    if g.get("state") in ("copying", "copied", "checking"):
                        carry[g.get("source", "")] = g
            for f in files:
                g = carry.pop(f["source"], None)
                if g and g.get("size") == f["size"] and g.get("mtime") == f["mtime"]:
                    f.update({k: g[k] for k in ("state", "offset", "chunks", "sha256", "remote") if k in g})
                elif g:
                    carry[f["source"]] = g        # changed since: its unfinished copy is of no use
            self.job = {"v": 1, "id": uuid.uuid4().hex, "created": now_iso(), "status": "starting", "interrupted": False,
                        "mode": "backup", "auto": True, "drive": {k: v for k, v in rec.items() if k != "password"},
                        "device": device, "probe": rec.get("speed") or {}, "files": files, "items": {},
                        "orphans": [g["remote"] for g in carry.values() if g.get("remote")], "error": "", "closed": False}
            self.may_run, self.left = may_run, ""
            self.dest = make_dest(rec, password)
            self._save(force=True)
            self._launch()

    def resume(self, password: Optional[str] = None) -> dict:
        with self.lock:
            if not self.job:
                return self.state()
            if self.job.get("status") == "paused" and self.thread is not None and self.thread.is_alive():
                self._pause.clear()
                self._wake.set()
                return self.state()
            if self.job.get("status") not in ("paused", "waiting") or (self.thread and self.thread.is_alive()):
                return self.state()
            rec = self.job["drive"]
            pw = password if password is not None else self.passwords(rec)
            if rec.get("kind") == "ftp":
                # A wrong or missing password must ask again, not fail the move: sign in once before carrying on.
                trial = make_dest(rec, pw)
                try:
                    trial.connect()
                except DriveGone:
                    pass          # not reachable yet: the move waits for it like any drive that went away
                finally:
                    trial.close()
            self.dest = make_dest(rec, pw)
            self.job["interrupted"] = False
            self._launch()
            return self.state()

    def _launch(self) -> None:
        self._pause.clear()
        self._stop.clear()
        self._wake.clear()
        self._reset_speed()
        self.thread = threading.Thread(target=self._run, name="ark-cleanup-move", daemon=True)
        self.thread.start()

    def moving(self) -> bool:
        """Files are being copied right now (not paused): the app should not quit by itself."""
        return bool(self.thread and self.thread.is_alive() and self.job
                    and self.job.get("status") in ("starting", "running", "waiting"))

    def shutdown(self, timeout: float = 10.0) -> None:
        """The app is quitting: leave the move interrupted, part files and journal kept, so the next start carries
        on from the last checked chunk. Unlike stop(), nothing on the drive is cleaned up."""
        if not (self.thread and self.thread.is_alive()):
            return
        self._quitting = True
        self._stop.set()
        self._wake.set()
        self.thread.join(timeout)

    def busy(self) -> bool:
        """A move is under way (running, waiting for the drive, or paused, interrupted ones included)."""
        alive = bool(self.thread and self.thread.is_alive())
        return alive or bool(self.job and self.job.get("status") in ("starting", "running", "waiting", "paused"))

    def pause(self) -> dict:
        self._pause.set()
        return self.state()

    def stop(self) -> dict:
        self._stop.set()
        self._wake.set()
        with self.lock:
            if self.job and self.job.get("status") == "paused" and not (self.thread and self.thread.is_alive()):
                try:
                    self.dest = make_dest(self.job["drive"], self.passwords(self.job["drive"]))
                    self.dest.connect()
                except Exception:
                    self.dest = None
                self._finish_stop()
                if self.dest is not None:
                    self.dest.close()
        return self.state()

    def close(self) -> dict:
        """The person has seen the result: forget the finished move."""
        with self.lock:
            if self.job and self.job.get("status") in ("done", "stopped", "failed"):
                self.job["closed"] = True
                try:
                    self._journal_path(self.job).unlink()
                except OSError:
                    pass
                self.job = None
        return self.state()

    def wait(self, timeout: float = None) -> None:
        if self.thread:
            self.thread.join(timeout)

    # -- the run
    def _gate(self) -> None:
        if self._stop.is_set():
            raise _Stop()
        if self._pause.is_set():
            raise _Pause()
        if self.auto:
            if self.work.asked():
                self._leave("busy")
            if self.may_run is not None and (self._may_at is None or time.monotonic() - self._may_at > 30):
                self._may_at = time.monotonic()
                code = self.may_run()
                if code:
                    self._leave(code)
        if self._battery_at is None or time.monotonic() - self._battery_at > 30:
            self._battery_at = time.monotonic()
            self._battery = self.battery()
            if M.should_pause(*self._battery):
                if self.auto:
                    self._leave("wait_charger")
                self.job["paused_battery"] = True
                raise _Pause()

    def _leave(self, code: str) -> None:
        """A backup steps back: the journal and the unfinished copy stay, and the next run carries on from them."""
        self.left = code
        raise _Stop()

    def _run(self) -> None:
        caffeinate = None
        if self.keep_awake and sys.platform == "darwin":
            try:
                caffeinate = subprocess.Popen(["caffeinate", "-i", "-w", str(os.getpid())])
            except OSError:
                caffeinate = None
        job = self.job
        self._may_at = None
        self._index, self._index_dirty, self._index_at = None, 0, None
        try:
            # A move the person started makes a running backup step aside; a backup just waits for its next run.
            if not self.work.acquire(wait=0.0 if self.auto else 60.0, ask=not self.auto):
                if self.auto:
                    self._leave("busy")
                raise MoveError("a backup is still finishing; try again in a moment")
            job["status"] = "running"
            job["error"] = ""
            self._save(force=True)
            self._connect_dest()
            for rel in job.pop("orphans", None) or []:
                d = posixpath.dirname(rel)
                try:
                    self.dest.delete(posixpath.join(d, M.part_name(posixpath.basename(rel))))
                except MoveError:
                    pass
            while True:
                pending = [f for f in job["files"] if f["state"] not in ("done", "failed", "skipped")]
                if not pending:
                    break
                f = pending[0]
                try:
                    self._gate()
                    self._do_file(f)
                except _Pause:
                    job["status"] = "paused"
                    self._save(force=True)
                    self._wait_paused()
                    job["status"] = "running"
                    job.pop("paused_battery", None)
                    self._save(force=True)
                except DriveGone:
                    if f.get("goneAt") == f["offset"]:
                        f["gone"] = f.get("gone", 0) + 1
                    else:
                        f["goneAt"], f["gone"] = f["offset"], 1
                    if f["gone"] >= 4:   # the drive answers again but keeps failing at the same place
                        self._delete_part(f)
                        f["state"], f["reason"] = "failed", DriveGone.reason
                        self._save(force=True)
                        continue
                    self._wait_for_drive()
                except DriveFull:
                    self.left = "full"
                    self._delete_part(f)
                    f["state"], f["reason"] = "failed", DriveFull.reason
                    f["offset"], f["chunks"] = 0, []
                    for g in job["files"]:
                        if g["state"] in ("waiting", "copying", "copied", "checking"):
                            if g["state"] != "waiting":
                                self._delete_part(g)
                            g["state"], g["reason"] = "skipped", DriveFull.reason
                    job["error"] = DriveFull.reason
                    self._save(force=True)
                except MoveError as e:
                    self._delete_part(f)
                    f["state"], f["reason"] = "failed", e.reason
                    self._save(force=True)
                except FileNotFoundError:
                    self._delete_part(f)
                    f["state"], f["reason"] = "skipped", GONE
                    self._save(force=True)
                except PermissionError:
                    self._delete_part(f)
                    f["state"], f["reason"] = "failed", NOT_ALLOWED
                    self._save(force=True)
                except OSError as e:
                    self._delete_part(f)
                    f["state"], f["reason"] = "failed", NOT_ALLOWED if e.errno in (errno.EACCES, errno.EPERM) else MISMATCH
                    self._save(force=True)
            self._flush_index()
            job["status"] = "failed" if job.get("error") else "done"
            self._save(force=True)
        except _Stop:
            if self._quitting or self.auto:
                job["status"], job["interrupted"] = "paused", True
                self._save(force=True)
            else:
                self._finish_stop()
        except Exception as e:   # the screen must never be left with a move that silently died
            if self.auto and isinstance(e, (SignIn, AskCert, AskPlain, CertChanged)):
                self.left = "sign_in"
            job["status"] = "failed"
            job["error"] = getattr(e, "reason", None) or str(e) or e.__class__.__name__
            self._save(force=True)
        finally:
            try:
                self._flush_index()
            except Exception:
                pass
            if self.dest is not None:
                try:
                    self.dest.close()
                except Exception:
                    pass
            self.work.release()
            if caffeinate is not None:
                caffeinate.terminate()
                try:
                    caffeinate.wait(timeout=2)
                except subprocess.SubprocessError:
                    pass
            if job.get("drive", {}).get("kind") == "cloud" and job.get("mode") != "backup":
                try:
                    self.releases.work()
                except Exception:
                    pass

    def _finish_stop(self) -> None:
        job = self.job
        for f in job["files"]:
            if f["state"] in ("copying", "copied", "checking"):
                self._delete_part(f)
                f["state"], f["offset"], f["chunks"] = "waiting", 0, []
        job["status"] = "stopped"
        self._save(force=True)

    def _wait_paused(self) -> None:
        while self._pause.is_set() or self.job.get("paused_battery"):
            if self._stop.is_set():
                raise _Stop()
            self._wake.wait(2)
            self._wake.clear()
            if self.job.get("paused_battery"):
                pct, charging = self.battery()
                if charging or (pct is not None and pct > 15):
                    self.job.pop("paused_battery", None)
        self._battery_at = time.monotonic()

    def _connect_dest(self) -> None:
        try:
            self.dest.connect()
            mid = read_marker(self.dest)
        except DriveGone:
            self._wait_for_drive()
            return
        if mid != self.job["drive"]["id"]:
            raise MoveError("this is not the drive the move started on")

    def _wait_for_drive(self) -> None:
        self.job["status"] = "waiting"
        self._save(force=True)
        i = 0
        while True:
            if self.auto and i >= 3:      # a backup does not sit waiting: its next run looks again
                self._leave("wait_drive")
            delay = RETRY[min(i, len(RETRY) - 1)]
            i += 1
            end = time.monotonic() + delay
            while time.monotonic() < end:
                if self._stop.is_set():
                    raise _Stop()
                self._wake.wait(min(1.0, max(0.0, end - time.monotonic())))
                self._wake.clear()
            try:
                self.dest.close()
                self._relocate()
                self.dest.connect()
                if read_marker(self.dest) == self.job["drive"]["id"]:
                    self.job["status"] = "running"
                    self._index = None
                    self._save(force=True)
                    return
            except (MoveError, OSError):
                continue

    def _relocate(self) -> None:
        """A share macOS mounted again may come back under another name ("share-1"): find it by its marker."""
        if not isinstance(self.dest, FolderDest) or os.path.isdir(self.dest.root):
            return
        from .drives import volumes
        for v in volumes(self.home):
            if v.get("id") == self.job["drive"]["id"]:
                self.dest.root = v["path"]
                self.job["drive"]["path"] = v["path"]
                return

    # -- one file
    def _paths(self, f: dict):
        final = f["remote"]
        d = posixpath.dirname(final)
        return d, final, posixpath.join(d, M.part_name(posixpath.basename(final)))

    def _delete_part(self, f: dict) -> None:
        if self.dest is None:
            return
        try:
            self.dest.delete(self._paths(f)[2])
        except Exception:
            pass

    def _do_file(self, f: dict) -> None:
        if f["state"] in ("waiting", "copying"):
            self._copy(f)
        if f["state"] in ("copied", "checking"):
            self._check(f)
        if f["state"] == "safe" and self.job.get("mode") == "backup":
            self._record(f, kept=True)       # a backup: the original stays
        if f["state"] == "safe":
            self._remove(f)
        if f["state"] == "removed":
            self._record(f)

    def _copy(self, f: dict) -> None:
        dest = self.dest
        d, final, part = self._paths(f)
        st = os.stat(f["source"])
        fresh = f["state"] == "waiting" or st.st_size != f["size"] or mtime_ms(st) != f["mtime"]
        if fresh:
            f["size"], f["mtime"], f["offset"], f["chunks"] = st.st_size, mtime_ms(st), 0, []
        if (dest.fs() or "").lower() in M.FAT_NAMES and f["size"] > M.FAT_LIMIT:
            f["state"], f["reason"] = "skipped", TOO_BIG
            self._save(force=True)
            return
        dest.makedirs(d)
        clone = getattr(dest, "clone_from", None)
        if clone is not None and clone(f["source"], part):
            # A cloud folder on the same disk: the copy is a clone and takes no room. The hashes still come from
            # reading the original, and the check that follows reads the clone.
            whole = hashlib.sha256()
            f["offset"], f["chunks"], f["state"] = 0, [], "copying"
            self._save(force=True)
            with open(f["source"], "rb") as fh:
                while True:
                    self._gate()
                    b = fh.read(M.CHUNK)
                    if not b:
                        break
                    f["chunks"].append(hashlib.sha256(b).hexdigest())
                    whole.update(b)
                    f["offset"] += len(b)
                    self._progress(len(b), "write")
            if f["offset"] != f["size"]:
                raise MoveError(CHANGED)
            f["sha256"] = whole.hexdigest()
            f["state"] = "copied"
            self._save(force=True)
            return
        start = M.resume_from(f["offset"], dest.size(part)) if not fresh else 0
        whole = hashlib.sha256()
        with open(f["source"], "rb") as fh:
            keep = start // M.CHUNK
            for i in range(keep):
                b = fh.read(M.CHUNK)
                if i >= len(f["chunks"]) or hashlib.sha256(b).hexdigest() != f["chunks"][i]:
                    start, keep, whole = 0, 0, hashlib.sha256()
                    fh.seek(0)
                    break
                whole.update(b)
            f["chunks"] = f["chunks"][:keep]
            f["offset"] = start
            f["state"] = "copying"
            self._save(force=True)
            w = dest.open_writer(part, start, truncate=True)
            try:
                while True:
                    self._gate()
                    b = fh.read(M.CHUNK)
                    if not b:
                        break
                    w.write(b)
                    w.commit()
                    f["chunks"].append(hashlib.sha256(b).hexdigest())
                    whole.update(b)
                    f["offset"] += len(b)
                    self._progress(len(b), "write")
                    self._save()
            finally:
                w.close()
        if f["offset"] != f["size"]:
            raise MoveError(CHANGED)
        f["sha256"] = whole.hexdigest()
        f["state"] = "copied"
        self._save(force=True)

    def _verify(self, part: str, f: dict):
        bad: List[int] = []
        total = 0
        i = 0
        self._verified[f["id"]] = 0
        reader = self.dest.read(part, 0, M.CHUNK)
        try:
            for b in reader:
                self._gate()
                if i >= len(f["chunks"]) or hashlib.sha256(b).hexdigest() != f["chunks"][i]:
                    bad.append(i)
                total += len(b)
                i += 1
                self._verified[f["id"]] = total
                self._progress(len(b), "read")
        finally:
            close = getattr(reader, "close", None)
            if close:
                close()
        bad.extend(range(i, len(f["chunks"])))
        return bad, total

    def _repair(self, part: str, f: dict, bad: List[int], size: int) -> None:
        dest = self.dest
        with open(f["source"], "rb") as fh:
            if dest.random_write:
                for i in bad:
                    if i >= len(f["chunks"]):
                        continue
                    fh.seek(i * M.CHUNK)
                    b = fh.read(M.CHUNK)
                    w = dest.open_writer(part, i * M.CHUNK, truncate=False)
                    try:
                        w.write(b)
                        w.commit()
                    finally:
                        w.close()
                if size > f["size"]:
                    dest.open_writer(part, f["size"], truncate=True).close()
            else:
                first = min(bad) if bad else len(f["chunks"])
                fh.seek(first * M.CHUNK)
                w = dest.open_writer(part, first * M.CHUNK)
                try:
                    while True:
                        b = fh.read(M.CHUNK)
                        if not b:
                            break
                        w.write(b)
                        self._progress(len(b), "write")
                finally:
                    w.close()

    def _check(self, f: dict) -> None:
        d, final, part = self._paths(f)
        f["state"] = "checking"
        self._save(force=True)
        for attempt in (1, 2):
            bad, size = self._verify(part, f)
            if not bad and size == f["size"]:
                break
            if attempt == 2:
                self.dest.delete(part)
                f["offset"], f["chunks"] = 0, []
                raise MoveError(MISMATCH)
            self._repair(part, f, bad, size)
        # Finish: the real name, unless something else already has it.
        existing = self.dest.size(final)
        if existing >= 0:
            if existing == f["size"] and self._remote_hash(final) == f["sha256"]:
                self.dest.delete(part)
            else:
                name = posixpath.basename(final)
                n = 2
                while self.dest.size(posixpath.join(d, M.collision_name(name, n))) >= 0:
                    n += 1
                final = posixpath.join(d, M.collision_name(name, n))
                f["remote"] = final
                self.dest.rename(part, final)
        else:
            self.dest.rename(part, final)
        self.dest.set_mtime(final, f["mtime"])
        f["state"] = "safe"
        self._save(force=True)

    def _remote_hash(self, rel: str) -> str:
        h = hashlib.sha256()
        for b in self.dest.read(rel):
            h.update(b)
        return h.hexdigest()

    def _remove(self, f: dict) -> None:
        try:
            st = os.stat(f["source"])
        except FileNotFoundError:
            f["state"], f["freed"] = "removed", 0
            self._save(force=True)
            return
        if st.st_size != f["size"] or mtime_ms(st) != f["mtime"]:
            f["state"], f["reason"] = "skipped", CHANGED
            self._save(force=True)
            return
        if self.dest.size(f["remote"]) != f["size"]:
            raise MoveError(MISMATCH)
        if self.dest.is_original(f["remote"], f["source"]):
            raise Refused()                  # the "copy" is the original itself: there is nothing else to keep
        try:
            assert_deletable(f["source"], self.home)
        except ActionError as e:
            f["state"], f["reason"] = "skipped", str(e)
            self._save(force=True)
            return
        freed = alloc_size(st)
        os.remove(f["source"])
        if isinstance(self.dest, CloudDest):
            # The file is now in the cloud folder only. Its space comes back when the sync app has uploaded it and
            # made it online-only, so nothing counts as freed yet.
            self.releases.add(self.dest.local_path(f["remote"]), f["size"])
            freed = 0
        f["state"], f["freed"] = "removed", freed
        self._save(force=True)

    def _index_rel(self) -> str:
        return M.ROOT + "/" + M.device_folder(self.job["device"]) + "/" + M.INDEX

    def _flush_index(self) -> None:
        if self._index is not None and self._index_dirty and self.dest is not None:
            self.dest.write_text(self._index_rel(), json_text(self._index, indent=1))
            self._index_dirty, self._index_at = 0, time.monotonic()

    def _record(self, f: dict, kept: bool = False) -> None:
        job = self.job
        devdir = M.ROOT + "/" + M.device_folder(job["device"])
        if self._index is None:
            self._index = read_index(self.dest, job["device"])
            self._index_at = time.monotonic()
        below = f["remote"][len(devdir) + 1:] if f["remote"].startswith(devdir + "/") else f["remote"]
        moved_at = now_iso()
        self._index["files"] = [e for e in self._index["files"] if e.get("remote") != below]
        entry = {"remote": below, "source": f["source"], "size": f["size"], "mtime": f["mtime"],
                 "sha256": f["sha256"], "moved": moved_at}
        if kept:
            entry["kept"] = True
        self._index["files"].append(entry)
        self._index_dirty += 1
        # A removed original is recorded at once. A kept one may wait a little: losing its entry only costs a
        # second check at the next run (SPEC.md "Index").
        if not kept or self._index_dirty >= 20 or time.monotonic() - (self._index_at or 0) >= 60:
            self._flush_index()
        if not kept:
            self.moved.add(moved_record(f, job["drive"], moved_at))
        f["state"] = "done"
        self._save(force=not kept)
        if not kept:
            self._item_check(f["item"])

    def _item_check(self, item_id: str) -> None:
        if not item_id:
            return
        entry = self.job["items"].get(item_id) or {}
        ids = set(entry.get("files", []))
        files = [g for g in self.job["files"] if g["id"] in ids]
        if not files or any(g["state"] != "done" for g in files):
            return
        root = entry.get("path") or ""
        if entry.get("dir") and root and os.path.isdir(root):
            # A folder item: take away the folders inside it that its files left empty, then the folder itself.
            # Never anything above it: the person's own folders (Movies, Downloads...) stay.
            for dirpath, _dirs, _names in sorted(os.walk(root, topdown=False, followlinks=False), key=lambda w: -len(w[0])):
                try:
                    os.rmdir(dirpath)
                except OSError:
                    pass
        if self.on_item_moved:
            try:
                self.on_item_moved(item_id)
            except Exception:
                pass

    # -- what the screen shows
    def state(self) -> dict:
        job = self.job
        if not job:
            return {"status": "idle", "moved": len(self.moved.all())}
        files = job["files"]
        rows = []
        bytes_left_write = 0
        files_left = 0
        done_bytes = 0
        progress = 0
        total = sum(f["size"] for f in files) or 1
        for f in files:
            s = f["state"]
            if s in ("done", "removed", "safe"):
                progress += 2 * f["size"]
                done_bytes += f["size"]
            elif s in ("copied", "checking"):
                progress += f["size"] + self._verified.get(f["id"], 0)
            elif s == "copying":
                progress += f["offset"]
            if s in ("waiting", "copying"):
                bytes_left_write += f["size"] - f["offset"]
                files_left += 1
            word = STATE_WORDS.get(s, "")
            if s == "copying":
                pct = int(100 * f["offset"] / f["size"]) if f["size"] else 0
                word = "Copying %d%%" % pct
            elif s == "failed":
                word = "Couldn't move: " + f["reason"]
            elif s == "skipped":
                word = "Skipped: " + f["reason"]
            rows.append({"id": f["id"], "name": f["name"], "size": f["size"], "state": s, "text": word})
        status = job["status"]
        write_bps, read_bps = self._speed("write"), self._speed("read")
        pr = job.get("probe") or {}
        est = M.estimate(bytes_left_write, files_left, write_bps, read_bps, float(pr.get("perFileS") or 0), True, self._cv())
        advice: List[str] = []
        if status == "running":
            speed_now = self._speed(self._phase)
            pct, charging = self._battery
            codes = M.diagnose({"throughputBps": speed_now if self._samples[self._phase] else None,
                                "stalledSeconds": time.monotonic() - self._last_progress, "battery": pct,
                                "charging": charging})
            advice = [ADVICE[c] for c in codes if c in ADVICE]
        if status == "paused" and job.get("paused_battery"):
            advice = [PAUSED_BATTERY]
        moved_n = sum(1 for f in files if f["state"] == "done")
        stayed = [f for f in files if f["state"] in ("failed", "skipped")]
        reasons = sorted({f["reason"] for f in stayed})
        return {
            "status": status, "interrupted": bool(job.get("interrupted")), "id": job["id"],
            "drive": {"id": job["drive"]["id"], "label": job["drive"].get("label", ""), "kind": job["drive"].get("kind"),
                      "user": job["drive"].get("user") or ""},
            "folder": M.device_folder(job["device"]), "files": rows, "count": len(files), "moved": moved_n,
            "stayed": len(stayed), "reasons": reasons, "bytes": sum(f["size"] for f in files), "movedBytes": done_bytes,
            "freed": sum(f.get("freed", 0) for f in files), "progress": progress / (2 * total),
            "speed": self._speed(self._phase) if status == "running" else 0, "phase": self._phase,
            "eta": None if (est is None or status not in ("running", "waiting")) else
            {"low": est["low"], "high": est["high"], "text": M.eta_text(est["low"], est["high"])},
            "advice": advice, "error": job.get("error", ""), "needsPassword": job["drive"].get("kind") == "ftp",
            "mode": job.get("mode", "move"), "cloud": job["drive"].get("kind") == "cloud",
            "uploading": len(self.releases.waiting()) if job["drive"].get("kind") == "cloud" else 0,
        }

    # -- bring back
    def bring_back(self, mid: str, password: Optional[str] = None) -> dict:
        rec = self.moved.get(mid)
        if not rec:
            raise MoveError("that file is not in the Moved list")
        drive = self.drives.get(rec["driveId"])
        if not drive:
            raise MoveError("ARK Cleanup no longer knows that drive")
        dest = make_dest(drive, password if password is not None else self.passwords(drive))
        if isinstance(dest, FolderDest) and not os.path.isdir(dest.root):
            from .drives import volumes
            hit = next((v for v in volumes(self.home) if v.get("id") == drive["id"]), None)
            if not hit:
                raise MoveError("connect the drive first")
            dest.root = hit["path"]
        try:
            dest.connect()
            if read_marker(dest) != drive["id"]:
                raise MoveError("this is not the drive the file was moved to")
            target = rec["source"]
            folder = os.path.dirname(target)
            os.makedirs(folder, exist_ok=True)
            if shutil.disk_usage(folder).free < rec["size"] + 50 * 1024 * 1024:
                raise MoveError("there is not enough room on this Mac to bring it back")
            name = os.path.basename(target)
            n = 2
            while os.path.exists(target):
                target = os.path.join(folder, M.collision_name(name, n))
                n += 1
            tmp = os.path.join(folder, M.part_name(os.path.basename(target)))
            h = hashlib.sha256()
            try:
                with open(tmp, "wb") as out:
                    for b in dest.read(rec["remote"]):
                        out.write(b)
                        h.update(b)
                    out.flush()
                    os.fsync(out.fileno())
                if h.hexdigest() != rec["sha256"]:
                    raise MoveError(MISMATCH)
                os.replace(tmp, target)
            except BaseException:
                try:
                    os.remove(tmp)
                except OSError:
                    pass
                raise
            ns = int(rec["mtime"]) * 1_000_000
            os.utime(target, ns=(ns, ns))
        finally:
            dest.close()
        self.moved.update(mid, broughtBack=now_iso(), broughtTo=target)
        return {"path": target, "folder": folder}


__all__ = ["Mover", "Drives", "MovedList", "Releases", "WorkLock", "make_dest", "check_drive", "plan_files", "probe",
           "relative_for", "new_file", "read_index", "read_marker", "ensure_readme", "moved_record", "remembered", "human", "ADVICE",
           "NotHome", "SignIn", "Refused"]
