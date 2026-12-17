"""Back up by itself, Make room by itself and Bring everything back (move-spec/SPEC.md, the second round).

* **Back up by itself** keeps chosen folders copied to one drive with no taps. It uses the same engine, journal and
  chunk check as a move (`mover.Mover(auto=True)`), but the originals stay. It works only while `auto_may_run`
  says so (on the charger, by default), steps aside for a move the person starts, and after anything that cuts it
  short it carries on from the last checked chunk at its next run.
* **Make room by itself** removes originals whose copy on the drive was checked, by the rule the person chose, and
  only after looking at the copy again.
* **Bring everything back** restores from the drive alone, on this Mac or a new one.

On a Mac the runs are started by a per-user LaunchAgent (`install_agent`), hourly and when a drive is connected:
`python -m ark_cleanup.backup` (or the app's own program with `--backup`) does the quick checks first and is gone
within a second when there is nothing to do.

Standard library only, Python 3.9.
"""
from __future__ import annotations

import hashlib
import json
import os
import plistlib
import pwd
import shutil
import stat
import subprocess
import sys
import threading
import time
from pathlib import Path
from typing import Callable, Dict, Iterator, List, Optional, Tuple

from . import movecore as M
from .actions import ActionError, assert_deletable
from .dest import (AskCert, AskPlain, CertChanged, CloudDest, DriveGone, FolderDest, MoveError, SignIn,
                   cloud_uploaded)
from .mover import (CHANGED, GONE, MISMATCH, Mover, _iso_seconds, ensure_readme, file_id, human, json_text, make_dest,
                    moved_record, mtime_ms, new_file, now_iso, read_battery, read_index, read_json, read_marker,
                    load_index,
                    relative_for, write_json)
from .util import data_dir, is_placeholder

AGENT_LABEL = "co.immanuel.arkcleanup.backup"
BUSY = "ARK Cleanup is busy with the backup; try again in a moment"
# Folders macOS shows as one item: a photo library is a database, not a folder of photos to copy file by file.
PACKAGES = (".photoslibrary", ".photolibrary", ".migratedphotolibrary", ".aplibrary", ".imovielibrary", ".fcpbundle",
            ".tvlibrary", ".musiclibrary", ".app", ".bundle", ".framework", ".logicx", ".band")
DEFAULTS = {"v": 1, "on": False, "driveId": "", "folders": [], "added": [], "kinds": "memories", "onBattery": False,
            "onMetered": False, "room": "never", "lastTry": 0, "lastOk": 0, "failures": 0, "wait": "", "safe": 0,
            "waiting": 0,
            # third round: when it was turned on or given this drive; Check my backup (when it last ran, and what it
            # has found wrong since the person last pressed OK); the files the last whole run could not copy for a
            # reason of their own (movecore.cannot_why), with that reason when they all share it
            "since": 0, "checkedAt": 0, "damaged": 0, "lost": 0, "lostNames": [],
            "cannot": 0, "cannotWhy": "", "cannotNames": []}
DEVICE_WORD = "Mac"                # {device} in the wording
SYSTEM = "macOS"                   # {system}, and what this app writes into its status file
# The folders the screen always offers to tick, when the home folder has them. Any other folder is "added".
USUAL = ("Pictures", "Movies", "Desktop", "Documents", "Downloads", "Music")
# Folders that belong to macOS or to the apps: never a folder to back up, nor anything inside them. In the home
# folder only Library and Applications are; elsewhere, these.
SYSTEM_DIRS = ("/System", "/Library", "/Applications", "/usr", "/bin", "/sbin", "/etc", "/var", "/private", "/opt",
               "/dev", "/cores", "/Network")
HOME_SYSTEM = ("Library", "Applications")
# Why a folder cannot be added, or a name on the drive cannot be used (SPEC.md "Folders of your own").
ADD_TEXT = {
    "gone": "That folder is not on this Mac any more.",
    "listed": "That folder is already in the list.",
    "too_big": "That folder holds too much to back up as one. Choose a folder inside it.",
    "system": "ARK Cleanup does not back up the folders of macOS or of your apps.",
    "hidden": "ARK Cleanup does not back up hidden folders, links or app packages.",
    "on_drive": "That folder is on {drive}, where the backup goes.",
    "no_target": "Type the name of a folder on {drive}.",
    "bad_target": "Use names without \\ : * ? \" < > | that do not start or end with a dot.",
    "own_target": "ARK Cleanup is the name of its own folder there. Choose another name.",
    "taken_target": "{folder} already goes to {target}. Choose another name.",
}
ROOM_RULES = ("never", "age", "tight", "moved")     # Make room by itself: movecore.free_up_pick's rules
AUTO_TEXT = {
    "wait_charger": "Waiting for the charger.",
    "wait_battery": "Waiting for the battery to reach 40%.",
    "wait_saver": "Paused while battery saver is on.",
    "wait_cool": "Waiting for this Mac to cool down.",
    "wait_wifi": "Waiting for Wi-Fi.",
    "wait_drive": "Waiting for {drive}.",
    "sign_in": "{drive} needs you to sign in again.",
    "full": "{drive} is full. The backup starts again when there is room.",
    "busy": "Waiting for the move to finish.",
}
# Conditions that are nobody's fault: the next wake simply looks again, with no back-off.
SOFT_WAITS = {"wait_charger", "wait_battery", "wait_saver", "wait_cool", "wait_wifi", "busy"}


class _Stopped(Exception):
    """Check my backup was asked to stop in the middle of a file: a move wants the drive, or the app is quitting."""


def default_folders(home) -> List[str]:
    return [str(Path(home) / n) for n in ("Pictures", "Movies") if (Path(home) / n).is_dir()]


def usual_folders(home) -> List[str]:
    return [str(Path(home) / n) for n in USUAL if (Path(home) / n).is_dir()]


# ---------------------------------------------------------------------------------------------- folders of your own

def default_target(path: str, home) -> str:
    """Where an added folder goes unless the person says otherwise: the place a move would give it (its path below
    the home folder), or for a folder outside the home folder its own name. "" when that is not a usable name."""
    rel = relative_for(path, Path(home))
    if rel == "." or rel.startswith("Other/"):
        rel = os.path.basename(os.path.normpath(path))
    out = "/".join(M.safe_name(p) for p in rel.split("/") if p)
    return "" if M.target_problem(out) else out


def _inside(path: str, top: str) -> bool:
    top = top.rstrip(os.sep)
    return path == top or path.startswith(top + os.sep)


def folder_problem(path: str, home) -> str:
    """"" when the person may add this folder to the backup, else the ADD_TEXT code. Refused: what is not a folder,
    a link, anything hidden or inside an app package (list_files would copy nothing from it), the home folder and
    the folders above it (too much at once, with all of Library), and the folders of macOS and the apps."""
    path = os.path.normpath(os.path.abspath(path))
    home = os.path.normpath(os.path.abspath(str(home)))
    if not os.path.isdir(path):
        return "gone"
    if os.path.islink(path):
        return "hidden"
    if path in (os.sep, "/Users", "/Volumes") or _inside(home, path):
        return "too_big"
    if _inside(path, home):
        parts = path[len(home) + 1:].split(os.sep)
        if parts[0] in HOME_SYSTEM:
            return "system"
    else:
        if any(_inside(path, d) for d in SYSTEM_DIRS):
            return "system"
        parts = path.lstrip(os.sep).split(os.sep)
    if any(p.startswith(".") or p.lower().endswith(PACKAGES) for p in parts):
        return "hidden"
    return ""


def read_power() -> Dict:
    """What auto_may_run needs to know about this Mac's power: battery, charging, Low Power Mode."""
    battery, charging = read_battery()
    saver = None
    if sys.platform == "darwin":
        try:
            out = subprocess.run(["pmset", "-g"], capture_output=True, text=True, timeout=5).stdout
            for line in out.splitlines():
                parts = line.split()
                if len(parts) >= 2 and parts[0] == "lowpowermode":
                    saver = parts[1] == "1"
        except (OSError, subprocess.SubprocessError):
            pass
    return {"battery": battery, "charging": charging if battery is not None else None, "saver": saver}


def damaged_reason(drive: str) -> str:
    """Why Make room removes nothing while copies a check found damaged wait for OK (SPEC.md "Not while copies are
    damaged"). The screen says "Could not make room: {this}."."""
    return "some copies on " + (drive or "the drive") + " are damaged; press OK first"


def _cannot(denied: List[str], lasting: List[dict]) -> Dict:
    """The cannot keys of a run that tried every file it picked: the folders this Mac would not let the app open
    (reason "denied", named by the folder), then the files that cannot be backed up for a reason of their own."""
    whys = {M.cannot_why(f.get("reason")) for f in lasting} | ({"denied"} if denied else set())
    names = [os.path.basename(p.rstrip(os.sep)) or p for p in denied] + \
            [f.get("name") or os.path.basename(f["source"]) for f in lasting]
    return {"cannot": len(denied) + len(lasting), "cannotWhy": whys.pop() if len(whys) == 1 else "",
            "cannotNames": names[:3]}


def list_files(folders: List[str], avoid: List[str],
               denied: Optional[List[str]] = None) -> Iterator[Tuple[str, os.stat_result]]:
    """Every file a backup may copy from these folders. Never followed or copied: hidden files and folders, links,
    packages macOS treats as one item, files a cloud keeps online-only, and anything inside `avoid` (the drive).

    denied: gets every folder (a chosen one, or one inside it) that is there but that this Mac would not let the app
    open, so the run can say it cannot be backed up instead of finding nothing to copy (SPEC.md "A run", step 3)."""
    avoid_real = [os.path.realpath(a).rstrip(os.sep) + os.sep for a in avoid if a]
    seen = set()

    def refused(err: OSError) -> None:
        if denied is not None and isinstance(err, PermissionError) and err.filename:
            denied.append(str(err.filename))

    for folder in folders:
        top = os.path.abspath(folder)
        if not os.path.isdir(top) or os.path.islink(top):
            continue
        for root, dirs, names in os.walk(top, onerror=refused, followlinks=False):
            real_root = os.path.realpath(root).rstrip(os.sep) + os.sep
            if any(real_root.startswith(a) for a in avoid_real):
                dirs[:] = []
                continue
            dirs[:] = sorted(d for d in dirs if not d.startswith(".") and not d.lower().endswith(PACKAGES)
                             and not os.path.islink(os.path.join(root, d)))
            for name in sorted(names):
                if name.startswith("."):
                    continue
                path = os.path.join(root, name)
                if path in seen:
                    continue
                try:
                    st = os.lstat(path)
                except OSError:
                    continue
                if not os.path.isfile(path) or os.path.islink(path) or is_placeholder(st):
                    continue
                seen.add(path)
                yield path, st


def would_back_up(path: str, folders: List[str], avoid: List[str], kinds: str) -> bool:
    """Is this a file the backup copies today: one list_files would yield (inside a chosen folder, not hidden, not in
    a package, not a link, not online-only, not on the drive itself) and of the kinds chosen ("memories": only what
    movecore.is_memory takes, as backup_pick)? Make room removes nothing else, whatever the drive's index says."""
    path = os.path.normpath(os.path.abspath(path))
    if kinds == "memories" and not M.is_memory(os.path.basename(path)):
        return False
    try:
        st = os.lstat(path)
    except (OSError, ValueError):       # ValueError: a name from a drive's index that no path can hold
        return False
    if not os.path.isfile(path) or os.path.islink(path) or is_placeholder(st):
        return False
    real = os.path.realpath(path)
    if any(real.startswith(os.path.realpath(a).rstrip(os.sep) + os.sep) for a in avoid if a):
        return False
    for folder in folders:
        top = os.path.abspath(folder).rstrip(os.sep)
        if os.path.islink(top) or not path.startswith(top + os.sep):
            continue
        parts = path[len(top) + 1:].split(os.sep)
        at, ok = top, True
        for i, part in enumerate(parts):
            at = os.path.join(at, part)
            last = i == len(parts) - 1
            if part.startswith(".") or (not last and (part.lower().endswith(PACKAGES) or os.path.islink(at))):
                ok = False
                break
        if ok:
            return True
    return False


def iso_of(seconds) -> str:
    """A time as the drive's files write it, "" for none."""
    return time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime(int(seconds))) if seconds else ""


MONTHS = ("January", "February", "March", "April", "May", "June", "July", "August", "September", "October", "November",
          "December")


def said_when(then_s, now_s, hour12: bool = False) -> str:
    """How the screen says when something happened: "today at 7:42", "yesterday at 21:10", "on 12 December" (with the
    year when it is not this one). hour12: the person's Mac writes times as "7:42 PM" (the page says which). The
    month is the English name whatever the Mac's language, as everywhere in the wording. "" for never."""
    if not then_s:
        return ""
    then, now = time.localtime(int(then_s)), time.localtime(int(now_s))
    if hour12:
        clock = "%d:%02d %s" % (then.tm_hour % 12 or 12, then.tm_min, "AM" if then.tm_hour < 12 else "PM")
    else:
        clock = "%d:%02d" % (then.tm_hour, then.tm_min)
    if (then.tm_year, then.tm_yday) == (now.tm_year, now.tm_yday):
        return "today at " + clock
    y = time.localtime(int(now_s) - M.DAY_S)
    if (then.tm_year, then.tm_yday) == (y.tm_year, y.tm_yday):
        return "yesterday at " + clock
    day = "on %d %s" % (then.tm_mday, MONTHS[then.tm_mon - 1])
    return day if then.tm_year == now.tm_year else "%s %d" % (day, then.tm_year)


sound_remote = M.sound_remote       # (it was here before it became a shared rule)


def file_sha256(path: str) -> Tuple[str, int]:
    h, n = hashlib.sha256(), 0
    with open(path, "rb") as fh:
        for b in iter(lambda: fh.read(M.CHUNK), b""):
            h.update(b)
            n += len(b)
    return h.hexdigest(), n


# ---------------------------------------------------------------------------------------------- the LaunchAgent

def agent_path(home) -> Path:
    return Path(home) / "Library" / "LaunchAgents" / (AGENT_LABEL + ".plist")


def agent_command() -> List[str]:
    if getattr(sys, "frozen", False):
        return [sys.executable, "--backup"]             # ARK Cleanup.app's own program
    return [sys.executable, "-m", "ark_cleanup.backup"]


def agent_workdir() -> Optional[str]:
    """Where launchd starts the agent. From a source checkout `-m ark_cleanup.backup` only imports from the folder that
    holds the package (launchd's default is /); the frozen app carries its code inside it and needs none."""
    if getattr(sys, "frozen", False):
        return None
    return str(Path(__file__).resolve().parents[1])


def agent_location_problem() -> str:
    """Why a LaunchAgent made now would stop working, or "" when it would keep working. An app opened straight from
    its disk image, or from the read-only copy macOS runs a downloaded app from (App Translocation), would leave
    launchd pointing at a place that is gone after the next eject or restart."""
    if not getattr(sys, "frozen", False):
        return ""
    exe = os.path.realpath(sys.executable)
    try:
        read_only = bool(os.statvfs(exe).f_flag & os.ST_RDONLY)
    except (OSError, AttributeError):
        read_only = False
    if read_only or "/AppTranslocation/" in exe:
        return "Move ARK Cleanup to your Applications folder first, then turn this on."
    return ""


def _real_home() -> str:
    try:
        return os.path.realpath(pwd.getpwuid(os.getuid()).pw_dir)
    except (KeyError, OSError):
        return ""


def _launchctl(args: List[str]) -> None:
    try:
        subprocess.run(["launchctl"] + args, capture_output=True, timeout=15)
    except (OSError, subprocess.SubprocessError):
        pass


def install_agent(home, launchctl: Callable[[List[str]], None] = _launchctl) -> Optional[Path]:
    """Write the LaunchAgent and load it: hourly, at login, and when a drive is connected. Low priority all round.

    launchd is only told when `home` is this user's real home: a test with a scratch home writes the file and
    stops there."""
    if sys.platform != "darwin":
        return None
    path = agent_path(home)
    log = Path(home) / "Library" / "Logs" / "ARK Cleanup" / "backup.log"
    plist = {
        "Label": AGENT_LABEL,
        "ProgramArguments": agent_command(),
        "StartInterval": M.AUTO_EVERY,
        "RunAtLoad": True,
        "StartOnMount": True,
        "ProcessType": "Background",       # macOS throttles it and keeps it off the performance cores
        "LowPriorityIO": True,
        "Nice": 10,
        "StandardOutPath": str(log),
        "StandardErrorPath": str(log),
    }
    workdir = agent_workdir()
    if workdir:
        plist["WorkingDirectory"] = workdir
    path.parent.mkdir(parents=True, exist_ok=True)
    log.parent.mkdir(parents=True, exist_ok=True)
    with open(path, "wb") as fh:
        plistlib.dump(plist, fh)
    if os.path.realpath(str(home)) == _real_home():
        domain = "gui/%d" % os.getuid()
        launchctl(["bootout", domain + "/" + AGENT_LABEL])
        launchctl(["bootstrap", domain, str(path)])
    return path


def remove_agent(home, launchctl: Callable[[List[str]], None] = _launchctl) -> None:
    if sys.platform != "darwin":
        return
    if os.path.realpath(str(home)) == _real_home():
        launchctl(["bootout", "gui/%d/%s" % (os.getuid(), AGENT_LABEL)])
    try:
        agent_path(home).unlink()
    except OSError:
        pass


# ---------------------------------------------------------------------------------------------- the backup

class Backup:
    """Settings, runs, Make room and Bring everything back for one home folder."""

    def __init__(self, home, passwords: Optional[Callable[[dict], Optional[str]]] = None, device: Optional[str] = None,
                 power: Callable[[], Dict] = read_power, clock: Callable[[], float] = time.time,
                 agent: bool = True, mover: Optional[Mover] = None, locate: Optional[Callable[[dict], Optional[str]]] = None):
        self.home = Path(home)
        self.dir = data_dir(home)
        self.path = self.dir / "backup.json"
        self.passwords = passwords or (lambda rec: None)
        self._device = device
        self.power = power
        self.clock = clock
        self.agent = agent
        self.mover = mover or Mover(home, passwords=self.passwords, auto=True, keep_awake=False, battery=self._battery)
        self.locate = locate or self._locate
        self.lock = threading.Lock()
        self.thread: Optional[threading.Thread] = None
        self.restoring: Dict = {"status": "idle"}
        self._stop_restore = threading.Event()
        self._stop_room = threading.Event()
        self.room_thread: Optional[threading.Thread] = None
        self.rooming: Dict = {"running": False, "done": 0, "count": 0}     # Make room, while it works
        self.made: Optional[Dict] = None                                    # what the last Make room now did
        self._stop_check = threading.Event()
        self.check_thread: Optional[threading.Thread] = None
        self.checking: Dict = {"running": False, "done": 0, "count": 0}    # Check my backup, while it works
        self.checked_now: Optional[Dict] = None                             # what the last Check my backup found

    def _battery(self):
        p = self.power()
        return p.get("battery"), p.get("charging")

    # -- settings
    @property
    def device(self) -> str:
        if not self._device:
            from .drives import device_name
            self._device = device_name()
        return self._device

    def settings(self) -> Dict:
        data = read_json(self.path, {})
        out = dict(DEFAULTS)
        if isinstance(data, dict):
            out.update({k: v for k, v in data.items() if k in DEFAULTS})
        if not out["folders"]:
            out["folders"] = default_folders(self.home)
        added, seen = [], set()
        for a in out["added"] if isinstance(out["added"], list) else []:
            if (isinstance(a, dict) and isinstance(a.get("path"), str) and os.path.isabs(a["path"])
                    and isinstance(a.get("target"), str) and not M.target_problem(a["target"]) and a["path"] not in seen):
                seen.add(a["path"])
                added.append({"path": a["path"], "target": a["target"]})
        out["added"] = added
        if out["kinds"] not in ("memories", "all"):
            out["kinds"] = "memories"
        if out["room"] not in ROOM_RULES:
            out["room"] = "never"
        for key in ("since", "checkedAt", "damaged", "lost", "cannot"):
            if not isinstance(out[key], int) or isinstance(out[key], bool) or out[key] < 0:
                out[key] = 0
        for key in ("lostNames", "cannotNames"):
            names = out[key] if isinstance(out[key], list) else []
            out[key] = [n for n in names if isinstance(n, str)][:3]
        if out["cannotWhy"] not in ("fat32", "denied"):
            out["cannotWhy"] = ""
        return out

    def _save(self, **changes) -> Dict:
        s = self.settings()
        s.update(changes)
        write_json(self.path, s)
        return s

    def configure(self, changes: Dict) -> Dict:
        """Change what the person can change. Turning it on needs a drive ARK Cleanup has already checked."""
        s = self.settings()
        new: Dict = {}
        if "driveId" in changes:
            did = str(changes["driveId"] or "")
            if did and not self.mover.drives.get(did):
                raise MoveError("choose a drive first")
            new["driveId"] = did
            if did != s["driveId"]:
                new.update({"lastTry": 0, "lastOk": 0, "failures": 0, "wait": "", "safe": 0, "waiting": 0,
                            "since": int(self.clock()), "checkedAt": 0, "damaged": 0, "lost": 0, "lostNames": [],
                            "cannot": 0, "cannotWhy": "", "cannotNames": []})
        folders, added = list(s["folders"]), list(s["added"])
        mine = {a["path"] for a in added}
        if "folders" in changes and isinstance(changes["folders"], list):
            folders = []
            for f in changes["folders"]:
                p = os.path.abspath(os.path.expanduser(str(f)))
                # an added folder on a disk that is not plugged in just now keeps its tick
                if (os.path.isdir(p) or p in mine) and p not in folders:
                    folders.append(p)
            new["folders"] = folders
        if isinstance(changes.get("add"), dict):
            # A folder of the person's own, ticked at once, with the folder on the drive its files go to.
            path = os.path.normpath(os.path.abspath(os.path.expanduser(str(changes["add"].get("path") or ""))))
            code = self.check_folder(path, s)
            if code:
                raise MoveError(self.problem_text(code, s))
            target = self._usable_target(changes["add"].get("target"), path, s)
            added.append({"path": path, "target": target})
            folders.append(path)
            new["added"], new["folders"] = added, folders
        if isinstance(changes.get("retarget"), dict):
            # Another folder on the drive for an added folder. What is already on the drive stays where it is.
            path = str(changes["retarget"].get("path") or "")
            if path not in mine:
                raise MoveError("that folder is not one you added")
            target = self._usable_target(changes["retarget"].get("target"), path, s)
            new["added"] = [dict(a, target=target) if a["path"] == path else a for a in added]
        if "remove" in changes:
            # No longer backed up. Its copies on the drive stay, and Make room never touches its files again.
            path = str(changes["remove"] or "")
            if path not in mine:
                raise MoveError("that folder is not one you added")
            new["added"] = [a for a in added if a["path"] != path]
            new["folders"] = [f for f in folders if f != path]
        if changes.get("kinds") in ("memories", "all"):
            new["kinds"] = changes["kinds"]
        if changes.get("room") in ROOM_RULES:
            new["room"] = changes["room"]
        for key in ("onBattery", "onMetered", "on"):
            if key in changes:
                new[key] = bool(changes[key])
        if new.get("on") and not s["on"]:
            # switched on: the first run is due now, and "not backed up for N days" counts from here
            new.update({"lastTry": 0, "failures": 0, "wait": "", "since": int(self.clock())})
        if changes.get("ack"):
            new.update({"damaged": 0, "lost": 0, "lostNames": []})     # the person pressed OK on the damaged notice
        if new.get("on", s["on"]) and not new.get("driveId", s["driveId"]):
            raise MoveError("choose a drive first")
        if self.agent and new.get("on") and not s["on"]:
            problem = agent_location_problem()
            if problem:
                raise MoveError(problem)
        s = self._save(**new)
        if self.agent and "on" in new:
            if s["on"]:
                install_agent(self.home)
            else:
                remove_agent(self.home)
        return self.status()

    # -- folders of your own
    def check_folder(self, path: str, s: Optional[Dict] = None) -> str:
        """"" when the person may add this folder, else the ADD_TEXT code: folder_problem, a folder the list already
        has, or a folder on the backup's own drive (a cloud folder, a disk), where the copies go."""
        s = s or self.settings()
        path = os.path.normpath(os.path.abspath(os.path.expanduser(path)))
        code = folder_problem(path, self.home)
        if code:
            return code
        if path in set(usual_folders(self.home)) | set(s["folders"]) | {a["path"] for a in s["added"]}:
            return "listed"
        rec = self._drive(s["driveId"])
        if rec and rec.get("kind") in ("folder", "cloud") and rec.get("path"):
            if _inside(os.path.realpath(path), os.path.realpath(rec["path"])):
                return "on_drive"
        return ""

    def problem_text(self, code: str, s: Optional[Dict] = None, **words: str) -> str:
        s = s or self.settings()
        rec = self.mover.drives.get(s["driveId"]) if s["driveId"] else None
        text = ADD_TEXT[code].replace("{drive}", (rec or {}).get("label") or "the drive")
        for k, v in words.items():
            text = text.replace("{" + k + "}", v)
        return text

    def _targets_in_use(self, s: Dict, skip: str = "") -> Dict[str, Tuple[str, str]]:
        """The folders on the drive that other folders of this backup already go to: casefolded target -> (folder,
        target). The usual folders keep their own names (Pictures goes to Pictures) whether they are ticked or not."""
        mine = {a["path"]: a["target"] for a in s["added"]}
        used: Dict[str, Tuple[str, str]] = {}
        for f in usual_folders(self.home) + s["folders"]:
            if f != skip and f not in mine:
                t = relative_for(f, self.home)
                used.setdefault(t.casefold(), (f, t))
        for f, t in mine.items():
            if f != skip:
                used.setdefault(t.casefold(), (f, t))
        return used

    def _usable_target(self, text, path: str, s: Dict) -> str:
        target = M.clean_target(text)
        code = M.target_problem(target)
        if code:
            raise MoveError(self.problem_text(code, s))
        other = self._targets_in_use(s, skip=path).get(target.casefold())
        if other:
            raise MoveError(self.problem_text("taken_target", s, folder=self._shown(other[0]), target=other[1]))
        return target

    def relative_in_backup(self, path: str, s: Dict) -> str:
        """A file's place below this Mac's folder on the drive: inside the innermost ticked added folder it is in, that
        folder's target followed by the path below it; else where a move would put it (relative_for)."""
        top, target = "", ""
        for a in s["added"]:
            p = a["path"].rstrip(os.sep)
            if a["path"] in s["folders"] and path.startswith(p + os.sep) and len(p) > len(top):
                top, target = p, a["target"]
        if not top:
            return relative_for(path, self.home)
        return target + "/" + path[len(top) + 1:].replace(os.sep, "/")

    def ensure_agent(self) -> bool:
        """At app start, while Back up by itself is on: make sure launchd still has a working agent. It is rewritten
        when it is missing, when the program it names is gone (the app was moved, replaced or opened from a disk
        image that is now ejected), or when it names this very program in an older form. An agent that names another
        copy of ARK Cleanup that still exists is left alone. True when it was (re)written."""
        if not self.agent or not self.settings()["on"] or agent_location_problem():
            return False
        want = agent_command()
        try:
            with open(agent_path(self.home), "rb") as fh:
                have = plistlib.load(fh)
        except (OSError, ValueError):
            have = {}
        args = have.get("ProgramArguments") or []
        program = args[0] if args and isinstance(args[0], str) else ""
        if program and os.path.exists(program) and program != want[0]:
            return False
        if args == want and have.get("WorkingDirectory") == agent_workdir():
            return False
        install_agent(self.home)
        return True

    # -- the drive
    def _locate(self, rec: dict) -> Optional[str]:
        """A drive macOS connected again may sit under another name: find it by its marker."""
        from .drives import cloud_folders, volumes
        pool = cloud_folders(self.home) if rec.get("kind") == "cloud" else volumes(self.home)
        hit = next((v for v in pool if v.get("id") == rec.get("id")), None)
        return hit["path"] if hit else None

    def _drive(self, did: str) -> Optional[dict]:
        rec = self.mover.drives.get(did) if did else None
        if rec and rec.get("kind") in ("folder", "cloud") and not os.path.isdir(rec.get("path", "")):
            path = self.locate(rec)
            if path:
                rec = dict(rec, path=path)
        return rec

    def _open(self, rec: dict):
        """Connect and make sure this is the drive the backup was set up with. Returns (dest, password)."""
        pw = self.passwords(rec)
        dest = make_dest(rec, pw)
        try:
            dest.connect()
            if read_marker(dest) != rec["id"]:
                raise DriveGone()
        except BaseException:
            dest.close()
            raise
        return dest, pw

    def conditions(self, rec: dict, s: Optional[Dict] = None) -> Dict:
        s = s or self.settings()
        local = rec.get("kind") == "cloud" or (rec.get("kind") == "folder" and not rec.get("network"))
        out = dict(self.power())
        out.update({"local": local, "onBattery": s["onBattery"], "onMetered": s["onMetered"]})
        return out

    # -- one run
    def run(self, force: bool = False) -> Dict:
        """One run of Back up by itself. force: the person pressed Back up now, so the timing and charger rules are
        skipped (a nearly empty battery still stops it)."""
        if not self.lock.acquire(blocking=False):
            return {"ran": False, "wait": "busy"}
        try:
            return self._run(force)
        finally:
            self.lock.release()

    def _run(self, force: bool) -> Dict:
        s = self.settings()
        if not s["driveId"] or (not s["on"] and not force):
            return {"ran": False, "wait": ""}
        now = int(self.clock())
        rec = self._drive(s["driveId"])
        if rec is None:
            self._save(wait="wait_drive")
            return {"ran": False, "wait": "wait_drive"}
        if not force:
            if not M.auto_due(now, s["lastTry"] or None, s["failures"]):
                return {"ran": False, "wait": s["wait"]}
            code = M.auto_may_run(self.conditions(rec, s))
            if code:
                self._save(wait=code)
                return {"ran": False, "wait": code}
        if self.mover.work.held_elsewhere():
            self._save(wait="busy")
            return {"ran": False, "wait": "busy"}

        copied = failed = room = 0
        wait = ""
        waiting = s["waiting"]
        safe = s["safe"]
        cannot: Dict = {}            # the cannot keys, once a run has tried every file it picked
        denied: List[str] = []       # chosen folders (or folders in them) this Mac would not let the app open
        try:
            dest, pw = self._open(rec)
            try:
                index = read_index(dest, self.device)
            finally:
                dest.close()
            avoid = [rec["path"]] if rec.get("kind") in ("folder", "cloud") else []
            found = {file_id(p): (p, st) for p, st in list_files(s["folders"], avoid, denied)}
            cands = [{"id": i, "source": p, "name": os.path.basename(p), "size": st.st_size, "mtime": mtime_ms(st)}
                     for i, (p, st) in found.items()]
            pick = M.backup_pick(cands, index["files"], now * 1000, s["kinds"])
            files = [new_file(found[i][0], found[i][1], self.home, self.device,
                              relative=self.relative_in_backup(found[i][0], s)) for i in pick]
            waiting = len(files)
            if not files:
                cannot = _cannot(denied, [])
            else:
                may = None if force else (lambda: M.auto_may_run(self.conditions(rec)))
                self.mover.keep_awake = bool(self.power().get("charging"))
                self.mover.start_backup(rec, pw, self.device, files, may_run=may)
                self.mover.wait()
                job = self.mover.job or {}
                ended = [f for f in job.get("files", []) if f["state"] in ("failed", "skipped")]
                # What a run counts (SPEC.md "Files that cannot be backed up"): a file too big for the drive's format,
                # or one the app may not read, cannot be backed up, and says so, but it does not make the run a failed
                # one, which would soon read "Not backed up for 8 days" while everything else is copied. A file that
                # went away is nothing to do; one that changed while it was copied simply waits for the next run.
                lasting, gone = [], 0
                for f in ended:
                    reason = f.get("reason")
                    if M.cannot_why(reason):
                        lasting.append(f)
                    elif reason == GONE:
                        gone += 1
                    elif reason != CHANGED:
                        failed += 1
                copied = sum(1 for f in job.get("files", []) if f["state"] == "done")
                wait = self.mover.left
                if not wait and job.get("status") == "failed":
                    wait = "wait_drive"
                waiting = max(0, len(files) - copied - len(lasting) - gone)
                if job.get("status") == "done" and not wait:
                    cannot = _cannot(denied, lasting)
            final = self.mover._index if (files and self.mover._index) else index
            safe = sum(1 for e in final["files"] if not M.is_damaged(e))
            self._remember_kept(rec, self._kept(final, s, rec))
            # Not while a check's damaged copies wait for OK: the drive may be wearing out (SPEC.md "Make room").
            if not wait and s["room"] != "never" and not (s["damaged"] or s["lost"]):
                may = None if force else (lambda: M.auto_may_run(self.conditions(rec)) == "")
                room = self.make_room(rule=s["room"], may_run=may).get("bytes", 0)
            if not wait:
                may = None if force else (lambda: M.auto_may_run(self.conditions(rec)) == "")
                # By the clock as the copying ended, so the check never reads back what this run has just copied.
                after = self._after_run(rec, s, int(self.clock()), last_ok=s["lastOk"] if failed else now,
                                        check=not force, may_run=may)
                if after is not None:
                    safe = after            # as the check left the index: a copy it put aside is no longer counted
        except (SignIn, AskCert, AskPlain, CertChanged):
            wait = "sign_in"
        except MoveError:
            wait = "wait_drive"
        try:
            self.mover.releases.work()
        except Exception:
            pass

        if wait in SOFT_WAITS:
            # The charger was pulled, a move took over...: not a failure, and the next wake may carry straight on.
            self._save(wait=wait, safe=safe, waiting=waiting, **cannot)
        elif wait or failed:
            self._save(wait=wait, safe=safe, waiting=waiting, lastTry=now, failures=s["failures"] + 1, **cannot)
        else:
            self._save(wait="", safe=safe, waiting=waiting, lastTry=now, lastOk=now, failures=0, **cannot)
        return {"ran": True, "wait": wait, "copied": copied, "failed": failed, "room": room,
                "cannot": cannot.get("cannot", s["cannot"])}

    def start_now(self, force: bool = True) -> Dict:
        """Back up now, from the screen: runs in the background of the app; status() shows how far it is.
        force=False is the run that follows turning it on: it keeps to the charger and Wi-Fi rules."""
        if self.thread is None or not self.thread.is_alive():
            self.thread = threading.Thread(target=lambda: self.run(force=force), name="ark-cleanup-backup", daemon=True)
            self.thread.start()
        return self.status()

    def start_room(self, done: Optional[Callable[[], None]] = None) -> Dict:
        """Make room now, from the screen: every original that is safe on the drive, each copy compared with its
        original first. Works in the background; status() shows how far it is and, afterwards, what it made."""
        if self.running():
            raise MoveError(BUSY)

        def work():
            if not self.lock.acquire(blocking=False):
                self.made = {"removed": 0, "bytes": 0, "error": BUSY}
                self.rooming = {"running": False, "done": 0, "count": 0}
                if done:
                    done()
                return
            try:
                self.made = self.make_room(everything=True)
            except MoveError as e:
                self.made = {"removed": 0, "bytes": 0, "error": e.reason}
            except Exception as e:      # the screen must never wait on a job that silently died
                self.made = {"removed": 0, "bytes": 0, "error": str(e) or e.__class__.__name__}
            finally:
                self.rooming = {"running": False, "done": 0, "count": 0}
                self.lock.release()
                if done:
                    done()

        self.made = None
        self._stop_room.clear()
        self.rooming = {"running": True, "done": 0, "count": 0}
        self.room_thread = threading.Thread(target=work, name="ark-cleanup-room", daemon=True)
        self.room_thread.start()
        return self.status()

    def wait_room(self, timeout: Optional[float] = None) -> Optional[Dict]:
        if self.room_thread:
            self.room_thread.join(timeout)
        return self.made

    def running(self) -> bool:
        return any(t is not None and t.is_alive() for t in (self.thread, self.room_thread, self.check_thread))

    def shutdown(self, timeout: float = 10.0) -> None:
        """The app is quitting: leave the backup where it is. Its journal stays, and the next run carries on."""
        self._stop_restore.set()
        self._stop_room.set()
        self._stop_check.set()
        self.mover.shutdown(timeout)
        for t in (self.room_thread, self.check_thread):
            if t:
                t.join(timeout)

    def status(self, hour12: bool = False) -> Dict:
        """Everything the screen shows. hour12: the person's Mac writes times as "7:42 PM" (said_when)."""
        s = self.settings()
        rec = self.mover.drives.get(s["driveId"]) if s["driveId"] else None
        label = (rec or {}).get("label", "")
        out = {k: s[k] for k in ("on", "driveId", "folders", "kinds", "onBattery", "onMetered", "room", "lastOk",
                                 "safe", "waiting", "wait")}
        out["drive"] = {"id": rec["id"], "label": label, "kind": rec.get("kind")} if rec else None
        out["running"] = self.running()
        out["shown"] = [self._shown(f) for f in s["folders"]]
        out["added"] = [{"path": a["path"], "shown": self._shown(a["path"]), "target": a["target"],
                         "on": a["path"] in s["folders"], "here": os.path.isdir(a["path"])} for a in s["added"]]
        out["deviceFolder"] = M.device_folder(self.device)
        job = self.mover.job if out["running"] else None
        out["made"] = self.made
        if self.checking.get("running") and self.checking.get("count"):
            out["text"] = "Checking: %d of %d" % (self.checking["done"], self.checking["count"])
        elif self.checking.get("running"):
            out["text"] = ""
        elif self.rooming.get("running") and self.rooming.get("count"):
            out["text"] = "Making room: %d of %d" % (self.rooming["done"], self.rooming["count"])
        elif self.rooming.get("running"):
            out["text"] = "Making room…"
        elif job and job.get("files"):
            done = sum(1 for f in job["files"] if f["state"] == "done")
            out["text"] = "Backing up: %d of %d" % (done, len(job["files"]))
        elif out["running"]:
            out["text"] = "Looking for new files…"
        elif s["wait"] in AUTO_TEXT:
            out["text"] = AUTO_TEXT[s["wait"]].replace("{drive}", label or "the drive")
        elif s["lastOk"]:
            n = s["safe"]
            out["text"] = "Up to date. %s safe on %s." % ("1 file is" if n == 1 else "%d files are" % n, label or "the drive")
        else:
            out["text"] = ""
        out["agent"] = agent_path(self.home).is_file()
        out["uploading"] = len(self.mover.releases.waiting())
        # The one plain answer the screen opens with (SPEC.md "Is everything safe?"), in movecore's words.
        now = int(self.clock())
        job = "check" if self.checking.get("running") else "room" if self.rooming.get("running") else "backup"
        code = M.backup_health({"on": s["on"], "drive": bool(rec), "running": out["running"], "now": now,
                                "lastOk": s["lastOk"], "since": s["since"], "waiting": s["waiting"], "wait": s["wait"],
                                "damaged": s["damaged"], "lost": s["lost"], "cannot": s["cannot"]})
        days = M.health_days(now, s["lastOk"], s["since"])
        words = M.health_words(code, {
            "device": DEVICE_WORD, "drive": label, "days": days, "waiting": s["waiting"], "safe": s["safe"],
            "when": said_when(s["lastOk"], now, hour12),
            "auto": AUTO_TEXT.get(s["wait"], "").replace("{drive}", label or "the drive"), "wait": s["wait"],
            "job": job, "progress": out["text"] if out["running"] else "",
            "damaged": s["damaged"], "lost": s["lost"], "names": s["lostNames"],
            "cannot": s["cannot"], "why": s["cannotWhy"], "cannotNames": s["cannotNames"]})
        out.update({"health": code, "days": days, "headline": words["headline"], "sentence": words["sentence"],
                    "button": words["button"], "since": s["since"], "damaged": s["damaged"], "lost": s["lost"],
                    "cannot": s["cannot"], "checkedAt": s["checkedAt"],
                    "checkedWhen": said_when(s["checkedAt"], now, hour12),
                    "checking": dict(self.checking), "checked": self.checked_now})
        out.update(self.family(rec, now, hour12))
        media = default_folders(self.home)
        # "Photos and videos" with a folder that is not one for photos: say that its papers are not being copied.
        out["mixed"] = s["kinds"] == "memories" and any(not any(_inside(f, m) for m in media) for f in s["folders"])
        return out

    # -- everyone on the drive, and the room that is left (SPEC.md "Everyone on the drive", "Room on the drive")
    def family(self, rec: Optional[dict], now: int, hour12: bool = False) -> Dict:
        """Who backs up to the drive, as the last run that reached it found them, and how long its room will last.
        familyWhen is when that was, said for "As of {when}." (movecore.as_of)."""
        note = read_json(self.dir / "family.json", {})
        if (not rec or not isinstance(note, dict) or note.get("driveId") != rec.get("id")
                or not isinstance(note.get("folders"), list)):
            return {"family": [], "familyAt": 0, "familyWhen": "", "runway": M.runway(-1, 0)}
        folders = [f for f in note["folders"] if isinstance(f, dict) and isinstance(f.get("folder"), str)]
        rows = M.family_rows(folders[:M.FAMILY_MAX], M.device_folder(self.device), now)
        for r in rows:
            r["line"] = M.family_line(r, DEVICE_WORD, human(r["bytes"]) if r["bytes"] >= 0 else "",
                                      said_when(r["lastOk"], now, hour12))
        free = note.get("free")
        if not isinstance(free, int) or isinstance(free, bool):
            free = -1
        recent = sum(r["recent"] for r in rows if r["recent"] > 0)
        at = note.get("at")
        at = at if isinstance(at, int) and not isinstance(at, bool) and at > 0 else 0
        return {"family": rows, "familyAt": at, "familyWhen": M.as_of(said_when(at, now, hour12)),
                "runway": M.runway(free, recent, rec.get("label") or "")}

    @staticmethod
    def _read_status(dest, folder: str) -> Optional[dict]:
        """A device's status file from the drive, when it is small enough to be one and holds an object. It is a file
        on a drive: what it says is shown (through movecore.family_rows), never acted on."""
        rel = M.ROOT + "/" + folder + "/" + M.STATUS
        try:
            if not 0 < dest.size(rel) <= M.STATUS_MAX_BYTES:
                return None
            data = json.loads(dest.read_text(rel) or "null")
        except (ValueError, MoveError, OSError, RecursionError):
            return None
        return data if isinstance(data, dict) else None

    def _after_run(self, rec: dict, s: Dict, now: int, last_ok: int, check: bool,
                   may_run: Optional[Callable[[], bool]] = None) -> Optional[int]:
        """What a run that reached the drive does once the copying is done (SPEC.md "After the copying"): it reads a
        few copies back when a check is due, leaves this Mac's status for the others who back up to the drive, notes
        who they are and how much room is left, and makes sure the drive explains itself. None of it can fail the
        run: whatever goes wrong here is simply tried again at the next one.

        now: the time the copying ended (the check goes by it, so it never reads back what this run just copied).
        Returns the copies the index holds that are not marked damaged, as the check left it (the run's "safe"), or
        None when it did not get that far."""
        work = self.mover.work
        if not work.acquire():
            return None
        dest = None
        safe: Optional[int] = None
        try:
            try:
                dest, _pw = self._open(rec)
                index, readable = load_index(dest, self.device)
            except Exception:           # never the run's problem
                return None
            if check and (now < s["checkedAt"] or now - s["checkedAt"] >= M.CHECK_EVERY):
                self.checking = {"running": True, "done": 0, "count": 0}     # the screen says "Checking your backup"
                try:
                    found = self._check(dest, rec, index, now, M.CHECK_FILES, M.CHECK_BYTES, may_run, readable)
                except Exception:
                    found = {"gone": False}
                finally:
                    self.checking = {"running": False, "done": 0, "count": 0}
                if found.get("gone"):
                    return None         # the drive went away while it was read: nothing more to do there now
            safe = sum(1 for e in index["files"] if not M.is_damaged(e))
            own = M.device_folder(self.device)
            totals = M.index_totals(index["files"], now * 1000)
            mine = {"app": "ARK Cleanup", "v": 1, "device": self.device, "system": SYSTEM, "files": totals["files"],
                    "bytes": totals["bytes"], "recent": totals["recent"], "lastOk": iso_of(last_ok), "written": now_iso()}
            try:
                # Written only when it says something new, or once a day: an idle run leaves the drive untouched.
                old = self._read_status(dest, own)
                if (old is None or any(old.get(k) != mine[k] for k in ("device", "system", "files", "bytes"))
                        or M.iso_seconds(mine["lastOk"]) - M.iso_seconds(old.get("lastOk")) >= M.DAY_S):
                    dest.write_text(M.ROOT + "/" + own + "/" + M.STATUS, json_text(mine))
            except Exception:
                pass
            try:
                # Everyone on the drive, as this run finds them: this Mac and at most FAMILY_MAX - 1 others, in the
                # order the screen lists them. Only from the drive this backup was set up with, while it answers.
                if read_marker(dest) == rec["id"]:
                    others = sorted((n for n in dest.list_dirs(M.ROOT) if n and not n.startswith(".") and n != own),
                                    key=M._folder_order)[:M.FAMILY_MAX - 1]
                    folders = [{"folder": own, "status": mine}] + [
                        {"folder": n, "status": self._read_status(dest, n)} for n in others]
                    write_json(self.dir / "family.json", {"v": 1, "driveId": rec["id"], "at": now, "free": dest.free(),
                                                          "folders": folders})
            except Exception:
                pass
            try:
                ensure_readme(dest)
            except Exception:
                pass
        finally:
            if dest is not None:
                dest.close()
            work.release()
        return safe

    # -- check my backup (SPEC.md "Check my backup")
    def _copy_state(self, dest, rec: dict, full: str, e: dict) -> str:
        """"intact", "damaged" or "skip" for one copy on the drive, against what the index recorded when it was made
        (its length and SHA-256). Only a file counts as a copy: a folder or anything else in its place is none.

        A copy counts as damaged only when two looks in a row disagree with the record, and the drive still answers
        and still holds the marker of the drive this backup was set up with (a drive that went away, or another drive
        in its place, shows no copies at all: DriveGone, and nothing is called damaged). "skip": it cannot be looked
        at just now (a read the drive refused), or it is a cloud folder's copy the sync app has made online-only and
        does not say is in the cloud. One it says is uploaded is taken on its word, as Make room takes it: reading
        it would download it again. _Stopped: a move asked for the drive, or the app is quitting."""
        for _look in (1, 2):
            try:
                size = dest.size(full)
                if size >= 0 and not dest.is_file(full):
                    size = -1                                   # a folder where the copy should be: no copy
                if size != e["size"]:
                    continue
                if isinstance(dest, CloudDest):
                    local = dest.local_path(full)
                    if is_placeholder(os.lstat(local)):
                        return "intact" if cloud_uploaded([local])[0] is True else "skip"
                h, got = hashlib.sha256(), 0
                for b in dest.read(full, 0):
                    if self._stop_check.is_set() or self.mover.work.asked():
                        raise _Stopped()
                    h.update(b)
                    got += len(b)
                    if got > e["size"]:
                        break
                if got == e["size"] and h.hexdigest() == e["sha256"].lower():
                    return "intact"
            except DriveGone:
                raise
            except (SignIn, AskCert, AskPlain, CertChanged):
                raise DriveGone()               # it wants to be signed in again: nothing more can be read there now
            except (MoveError, OSError):
                return "skip"
        try:
            if read_marker(dest) != rec["id"]:
                raise DriveGone()
        except (MoveError, OSError):
            raise DriveGone()
        return "damaged"

    def _original(self, dest, full: str, e: dict, s: Dict) -> str:
        """Where the original of a damaged copy stands. "here": a file is at its place, so nothing is lost while the
        drive's copy is made again. "gone": nothing is there, in a place that is (the drive had the only copy; also
        when the index names no place, or the "copy" is the original itself). "unknown": it cannot be told just now
        (this Mac may not look there, or it was on a disk that is not connected): the copy is left for next time."""
        src = e.get("source")
        if not isinstance(src, str) or not os.path.isabs(src):
            return "gone"
        try:
            st = os.lstat(src)
        except (FileNotFoundError, NotADirectoryError):
            return "unknown" if self._unplugged(src, s) else "gone"
        except OSError:
            return "unknown"
        try:
            if dest.is_original(full, src):
                return "gone"
        except (MoveError, OSError):
            return "unknown"
        return "here" if stat.S_ISREG(st.st_mode) else "gone"

    @staticmethod
    def _unplugged(src: str, s: Dict) -> bool:
        """Was this file on a disk that is not connected now: inside an added folder that is not here, or on a disk
        under /Volumes that is not mounted?"""
        if any(_inside(src, a["path"]) and not os.path.isdir(a["path"]) for a in s["added"]):
            return True
        parts = src.split(os.sep)
        return len(parts) > 3 and parts[1] == "Volumes" and not os.path.isdir(os.sep.join(parts[:3]))

    @staticmethod
    def _put_aside(dest, full: str) -> None:
        """Move a copy that reads wrong out of the way, under movecore.damaged_name, so the good copy the next backup
        makes can have its name. Only a file is ever moved, and nothing is ever deleted from the drive here. A copy
        that is gone, or a drive that refuses, leaves things as they are (the new copy then becomes "name (2)")."""
        folder, _, name = full.rpartition("/")
        try:
            if not dest.is_file(full):
                return
            for n in range(1, 10):
                aside = folder + "/" + M.damaged_name(name, n)
                if dest.size(aside) < 0:
                    dest.rename(full, aside)
                    return
        except (MoveError, OSError):
            pass

    def _check(self, dest, rec: dict, index: dict, now: int, max_files: int, max_bytes: int,
               may_run: Optional[Callable[[], bool]] = None, readable: bool = True) -> Dict:
        """Read copies back from the drive, those left alone longest first (movecore.check_candidates and
        check_pick), and compare each with what the index recorded (SPEC.md "Check my backup").

        An intact copy gets "checked". A damaged one: when its original is here and is a file the backup copies, the
        copy is put aside and leaves the index, so the next backup copies the original again (counted "damaged");
        when its original is here but no longer backed up, the entry is marked "damaged" and stays (also counted
        "damaged": nothing is lost); when its original is gone, the entry is marked "damaged" and the file counted
        "lost", by name. A marked entry no longer counts as a copy anywhere (movecore.is_damaged). When the
        original cannot be told, the copy is skipped, as are copies that cannot be read just now; they come first
        again next time. Nothing here removes an original or deletes anything on the drive.

        It stops between files when the conditions no longer hold (may_run), and within a file when a move asks for
        the drive or the app quits. Its findings are kept only while the backup still has this drive, and checkedAt
        moves on only when it went through everything it picked, and the index held copies to check (readable: the
        index on the drive could be read, load_index). Returns {"checked", "damaged", "lost", "skipped", "names",
        "complete", "gone", "copies"}; gone: the drive went away while it was read; copies: how many copies the index
        holds (check_candidates), -1 when it could not be read."""
        devdir = M.ROOT + "/" + M.device_folder(self.device)
        s = self.settings()
        avoid = [rec["path"]] if rec.get("kind") in ("folder", "cloud") else []
        first: Dict[str, dict] = {}
        for e in index["files"]:
            r = e.get("remote")
            if isinstance(r, str) and r not in first:
                first[r] = e
        cands = M.check_candidates(index["files"])
        pick = M.check_pick(cands, now * 1000, max_files, max_bytes)
        out: Dict = {"checked": 0, "damaged": 0, "lost": 0, "skipped": 0, "names": [], "complete": False,
                     "gone": False, "copies": len(cands) if readable else -1}
        self.checking = dict(self.checking, done=0, count=len(pick))
        stamp, dirty, stopped = iso_of(now), 0, False
        for remote in pick:
            if self._stop_check.is_set() or self.mover.work.asked() or (may_run is not None and not may_run()):
                stopped = True
                break
            e = first[remote]
            full = devdir + "/" + remote
            try:
                state = self._copy_state(dest, rec, full, e)
                where = self._original(dest, full, e, s) if state == "damaged" else ""
                if state == "skip" or where == "unknown":
                    out["skipped"] += 1
                elif state == "intact":
                    e["checked"] = stamp
                    out["checked"] += 1
                    dirty += 1
                elif where == "here" and would_back_up(e["source"], s["folders"], avoid, s["kinds"]):
                    self._put_aside(dest, full)
                    index["files"] = [x for x in index["files"] if x is not e]
                    out["checked"] += 1
                    out["damaged"] += 1
                    dirty += 1
                else:
                    e["damaged"] = stamp
                    out["checked"] += 1
                    dirty += 1
                    if where == "here":
                        out["damaged"] += 1
                    else:
                        out["lost"] += 1
                        out["names"].append(remote.rsplit("/", 1)[-1])
            except _Stopped:
                stopped = True
                break
            except DriveGone:
                out["skipped"] += 1
                stopped = out["gone"] = True
                break
            except Exception:            # one entry the index got wrong never stops the check
                out["skipped"] += 1
            finally:
                self.checking["done"] = self.checking.get("done", 0) + 1
            if dirty >= 20:
                self._write_index(dest, index)
                dirty = 0
        if dirty:
            try:
                self._write_index(dest, index)
            except (MoveError, OSError):
                pass                     # what was found is still said; the copies are simply read again next time
        out["complete"] = not stopped
        now_s = self.settings()
        if now_s["driveId"] == rec["id"] and (out["damaged"] or out["lost"] or out["complete"]):
            changes = {"damaged": now_s["damaged"] + out["damaged"], "lost": now_s["lost"] + out["lost"],
                       "lostNames": (out["names"] + now_s["lostNames"])[:3]}
            if out["complete"] and out["copies"] > 0:        # a check of nothing is no check: not dated
                changes["checkedAt"] = now
            self._save(**changes)
        return out

    def check_now(self, max_files: int = M.CHECK_NOW_FILES, max_bytes: int = M.CHECK_NOW_BYTES) -> Dict:
        """Check my backup, as the person asked for it: a bigger helping than an automatic run takes. Returns what
        it found and the sentence that says so."""
        s = self.settings()
        rec = self._drive(s["driveId"])
        if rec is None:
            raise MoveError("choose a drive first")
        work = self.mover.work
        if not work.acquire():
            raise MoveError("ARK Cleanup is busy with another move; try again in a moment")
        try:
            dest, _pw = self._open(rec)
            try:
                index, readable = load_index(dest, self.device)
                out = self._check(dest, rec, index, int(self.clock()), max_files, max_bytes, readable=readable)
            finally:
                dest.close()
        finally:
            work.release()
        out["text"] = M.check_text(out["checked"], out["damaged"] + out["lost"], rec.get("label") or "",
                                   out["skipped"], out["copies"])
        return out

    def start_check(self) -> Dict:
        """Check my backup, from the screen: works in the background; status() shows how far it is and, afterwards,
        what it found. Copies that were put aside are made again straight away."""
        if self.running():
            raise MoveError(BUSY)

        def failed(reason: str) -> Dict:
            return {"checked": 0, "damaged": 0, "lost": 0, "skipped": 0, "names": [], "text": "", "error": reason}

        def work():
            if not self.lock.acquire(blocking=False):
                self.checked_now = failed(BUSY)
                if self.checking is mine:   # a check already under way keeps showing how far it is
                    self.checking = {"running": False, "done": 0, "count": 0}
                return
            try:
                self.checking = {"running": True, "done": 0, "count": 0}
                found = self.check_now()
                if found["damaged"] and not self._stop_check.is_set():
                    self._run(force=True)
                self.checked_now = found
            except MoveError as e:
                self.checked_now = failed(e.reason)
            except Exception as e:      # the screen must never wait on a job that silently died
                self.checked_now = failed(str(e) or e.__class__.__name__)
            finally:
                self.checking = {"running": False, "done": 0, "count": 0}
                self.lock.release()

        self.checked_now = None
        self._stop_check.clear()
        mine = {"running": True, "done": 0, "count": 0}
        if not self.checking.get("running"):
            self.checking = mine
        self.check_thread = threading.Thread(target=work, name="ark-cleanup-check", daemon=True)
        self.check_thread.start()
        return self.status()

    def wait_check(self, timeout: Optional[float] = None) -> Optional[Dict]:
        if self.check_thread:
            self.check_thread.join(timeout)
        return self.checked_now

    def _shown(self, path: str) -> str:
        h = str(self.home).rstrip("/") + "/"
        return "~/" + path[len(h):] if path.startswith(h) else path

    # -- make room
    def _kept(self, index: dict, s: Dict, rec: dict) -> List[dict]:
        """Index entries whose original is still on this Mac, unchanged, and is a file the backup would copy today.
        The index is a file on the drive: it may only point at such files, never choose anything else to remove."""
        avoid = [rec["path"]] if rec.get("kind") in ("folder", "cloud") else []
        out = []
        for e in index["files"]:
            src = e.get("source")
            if not e.get("kept") or not isinstance(src, str) or not sound_remote(e.get("remote")) or M.is_damaged(e):
                continue
            try:
                st = os.lstat(src)
            except (OSError, ValueError):   # ValueError: a name from the index that no path can hold
                continue
            if (st.st_size == e.get("size") and mtime_ms(st) == e.get("mtime")
                    and would_back_up(src, s["folders"], avoid, s["kinds"])):
                out.append(e)
        return out

    def _same_copy(self, dest, full: str, e: dict) -> bool:
        """Is the copy on the drive, right now, the same file as the original? Nothing recorded is trusted for this:
        both are read and compared. A cloud folder's copy that its sync app has already made online-only is taken on
        the sync app's word that it is uploaded (reading it would download it again)."""
        if dest.size(full) != e["size"]:
            return False
        if dest.is_original(full, e["source"]):
            return False                     # the original itself, not a copy of it: comparing would always agree
        if isinstance(dest, CloudDest):
            local = dest.local_path(full)
            try:
                if is_placeholder(os.lstat(local)):
                    return cloud_uploaded([local])[0] is True
            except OSError:
                return False
        mine, n = file_sha256(e["source"])
        if n != e["size"]:
            return False
        h, got = hashlib.sha256(), 0
        for b in dest.read(full, 0):
            if self._stop_room.is_set():
                raise MoveError("stopped")
            h.update(b)
            got += len(b)
            if got > e["size"]:
                return False
        return got == e["size"] and h.hexdigest() == mine

    def room_size(self) -> Dict:
        """What Make room now would free, as far as the last look at the drive's index knows."""
        cache = read_json(self.dir / "backed.json", {})
        files = cache.get("files") if isinstance(cache, dict) and cache.get("driveId") == self.settings()["driveId"] else []
        n = size = 0
        for e in files or []:
            try:
                st = os.lstat(e["source"])
            except (OSError, KeyError, TypeError, ValueError):
                continue
            if st.st_size == e.get("size") and mtime_ms(st) == e.get("mtime"):
                n += 1
                size += st.st_size
        return {"files": n, "bytes": size}

    def make_room(self, rule: Optional[str] = None, everything: bool = False,
                  may_run: Optional[Callable[[], bool]] = None) -> Dict:
        """Remove originals whose copy is on the drive: by the rule, or all of them (Make room now).

        Just before each removal the copy is read back and compared with the original (_same_copy). One that is gone
        or differs keeps its original, and loses its index entry so the next run copies it again. It stops between
        files when a move asks for the drive, the app quits, or may_run says the conditions no longer hold.
        Nothing at all while copies a check found damaged wait for OK (SPEC.md "Not while copies are damaged")."""
        s = self.settings()
        rec = self._drive(s["driveId"])
        if rec is None:
            raise MoveError("choose a drive first")
        if s["damaged"] or s["lost"]:
            raise MoveError(damaged_reason(rec.get("label") or ""))
        work = self.mover.work
        if not work.acquire():
            raise MoveError("ARK Cleanup is busy with another move; try again in a moment")
        removed = size = 0
        cloud = rec.get("kind") == "cloud"
        try:
            dest, _pw = self._open(rec)
            try:
                index = read_index(dest, self.device)
                kept = self._kept(index, s, rec)
                self._remember_kept(rec, kept)
                by_remote = {e["remote"]: e for e in kept}
                if everything:
                    pick = sorted(by_remote)
                else:
                    du = shutil.disk_usage(str(self.home))
                    entries = [{"id": e["remote"], "size": e["size"], "safe": int(_iso_seconds(e.get("moved", "")) * 1000)}
                               for e in kept]
                    pick = M.free_up_pick(entries, rule or s["room"], int(self.clock() * 1000), du.free, du.total)
                devdir = M.ROOT + "/" + M.device_folder(self.device)
                dirty = 0
                if self.rooming.get("running"):
                    self.rooming = {"running": True, "done": 0, "count": len(pick)}
                for remote in pick:
                    if self._stop_room.is_set() or work.asked() or (may_run is not None and not may_run()):
                        break
                    e = by_remote[remote]
                    full = devdir + "/" + remote
                    try:
                        same = self._same_copy(dest, full, e)
                    except OSError:
                        continue                     # the original could not be read just now: leave both alone
                    if not same:
                        index["files"] = [x for x in index["files"] if x is not e]     # copy it again next run
                        dirty += 1
                        self.rooming["done"] = self.rooming.get("done", 0) + 1
                        continue
                    try:
                        st = os.lstat(e["source"])
                        if st.st_size != e["size"] or mtime_ms(st) != e["mtime"]:
                            continue                 # it changed while its copy was being read
                        assert_deletable(e["source"], self.home)
                        os.remove(e["source"])
                    except (OSError, ActionError):
                        continue
                    finally:
                        self.rooming["done"] = self.rooming.get("done", 0) + 1
                    e.pop("kept", None)
                    dirty += 1
                    removed += 1
                    size += e["size"]
                    if isinstance(dest, CloudDest):
                        self.mover.releases.add(dest.local_path(full), e["size"])
                    self.mover.moved.add(moved_record(
                        {"name": os.path.basename(e["source"]), "source": e["source"], "remote": full, "size": e["size"],
                         "mtime": e["mtime"], "sha256": e.get("sha256", "")}, rec, now_iso()))
                    if dirty >= 20:
                        self._write_index(dest, index)
                        dirty = 0
                if dirty:
                    self._write_index(dest, index)
                self._remember_kept(rec, self._kept(index, s, rec))
            finally:
                dest.close()
        finally:
            work.release()
        if removed and cloud:
            try:
                self.mover.releases.work()
            except Exception:
                pass
        return {"removed": removed, "bytes": size}

    def _write_index(self, dest, index: dict) -> None:
        rel = M.ROOT + "/" + M.device_folder(self.device) + "/" + M.INDEX
        dest.write_text(rel, json_text(index, indent=1))

    def _remember_kept(self, rec: dict, kept: List[dict]) -> None:
        """A small local note of what is backed up and still here, so the screen can say what Make room now would
        free without reaching the drive."""
        write_json(self.dir / "backed.json", {"v": 1, "driveId": rec["id"], "files": [
            {"source": e["source"], "size": e["size"], "mtime": e["mtime"]} for e in kept]})

    # -- bring everything back
    def restore_list(self, did: str) -> List[Dict]:
        """The device folders on the drive that can be brought back, this Mac's own first."""
        rec = self._drive(did)
        if rec is None:
            raise MoveError("ARK Cleanup no longer knows that drive")
        dest, _pw = self._open(rec)
        try:
            own = M.device_folder(self.device)
            out = []
            for name in dest.list_dirs(M.ROOT):
                index = self._read_folder_index(dest, name)
                if index is None:
                    continue
                picks = set(M.restore_pick(index["files"]))
                files = [e for e in index["files"] if e.get("remote") in picks]
                out.append({"folder": name, "device": str(index.get("device") or name), "files": len(files),
                            "bytes": sum(int(e.get("size") or 0) for e in files), "own": name == own})
            out.sort(key=lambda r: (not r["own"], r["folder"].lower()))
            return out
        finally:
            dest.close()

    @staticmethod
    def _read_folder_index(dest, folder: str) -> Optional[dict]:
        try:
            index = json.loads(dest.read_text(M.ROOT + "/" + folder + "/" + M.INDEX) or "null")
        except ValueError:
            return None
        if not isinstance(index, dict) or not isinstance(index.get("files"), list):
            return None
        def sound(e) -> bool:
            # A copy Check my backup marked damaged is no copy (movecore.is_damaged): it is neither offered nor
            # brought back, so the newest copy that is not damaged stands for its file.
            return (isinstance(e, dict) and sound_remote(e.get("remote")) and isinstance(e.get("size"), int)
                    and isinstance(e.get("mtime"), int) and e["size"] >= 0 and not M.is_damaged(e))

        index["files"] = [e for e in index["files"] if sound(e)]
        return index

    def restore_target(self, entry: dict, own: bool) -> str:
        """Where an entry goes on this Mac (SPEC.md "Bring everything back"). The index is not trusted: the file's
        old place is used only when it is inside the home folder and not hidden or in the system's own folders."""
        home = str(self.home).rstrip(os.sep)
        source = entry.get("source")
        if own and isinstance(source, str):
            src = os.path.normpath(source)
            if os.path.isabs(src) and src.startswith(home + os.sep):
                below = src[len(home) + 1:].replace(os.sep, "/")
                if M.restore_relative(below) == below:
                    return src
        return os.path.join(home, *M.restore_relative(entry["remote"]).split("/"))

    def restore(self, did: str, folder: str) -> Dict:
        """Bring everything back from one device folder, in the background. restoring shows how far it is."""
        if self.restoring.get("status") == "running":
            return self.restoring
        self._stop_restore.clear()
        self.restoring = {"status": "running", "done": 0, "count": 0, "already": 0, "failed": 0, "bytes": 0,
                          "folder": folder, "error": ""}
        t = threading.Thread(target=self._restore, args=(did, folder), name="ark-cleanup-restore", daemon=True)
        t.start()
        self._restore_thread = t
        return self.restoring

    def wait_restore(self, timeout: Optional[float] = None) -> Dict:
        t = getattr(self, "_restore_thread", None)
        if t:
            t.join(timeout)
        return self.restoring

    def _restore(self, did: str, folder: str) -> None:
        st = self.restoring
        work = self.mover.work
        got = False
        dest = None
        try:
            folder = M.safe_name(folder)
            rec = self._drive(did)
            if rec is None:
                raise MoveError("ARK Cleanup no longer knows that drive")
            got = work.acquire(wait=60.0, ask=True)
            if not got:
                raise MoveError("ARK Cleanup is busy with another move; try again in a moment")
            dest, _pw = self._open(rec)
            index = self._read_folder_index(dest, folder)
            if index is None:
                raise MoveError("there is nothing to bring back in that folder")
            own = folder == M.device_folder(self.device) and str(index.get("device") or "") == self.device
            picks = set(M.restore_pick(index["files"]))
            todo = []
            for e in sorted((e for e in index["files"] if e["remote"] in picks), key=lambda e: e["remote"]):
                try:
                    target = self._free_target(self.restore_target(e, own), e)
                except ValueError:          # a name from the index that no path on this Mac can hold
                    st["failed"] += 1
                    continue
                if target is None:
                    st["already"] += 1
                else:
                    todo.append((e, target))
            st["count"] = len(todo)
            need = sum(e["size"] for e, _t in todo)
            free = shutil.disk_usage(str(self.home)).free
            if need + 200 * 1024 * 1024 > free:
                st["needed"], st["free"] = need, free
                raise MoveError("there is not enough room on this Mac to bring these back")
            for e, target in todo:
                if self._stop_restore.is_set():
                    st["status"] = "stopped"
                    return
                try:
                    self._restore_one(dest, M.ROOT + "/" + folder + "/" + e["remote"], e, target)
                    st["done"] += 1
                    st["bytes"] += e["size"]
                except (MoveError, OSError, ValueError):     # one entry the index got wrong stops nothing
                    st["failed"] += 1
            st["status"] = "done"
        except MoveError as e:
            st["status"], st["error"] = "failed", e.reason
        except Exception as e:      # the screen must never be left waiting on a restore that silently died
            st["status"], st["error"] = "failed", str(e) or e.__class__.__name__
        finally:
            if dest is not None:
                dest.close()
            if got:
                work.release()

    @staticmethod
    def _free_target(target: str, e: dict) -> Optional[str]:
        """The path to write, or None when the file is already here (same size and date). Never overwrites: a
        different file in the way gets the "(2)" name beside it."""
        folder, name = os.path.dirname(target), os.path.basename(target)
        n = 1
        while True:
            path = target if n == 1 else os.path.join(folder, M.collision_name(name, n))
            try:
                st = os.lstat(path)
            except OSError:
                return path
            if os.path.isfile(path) and st.st_size == e["size"] and mtime_ms(st) == e["mtime"]:
                return None
            n += 1

    def _restore_one(self, dest, remote: str, e: dict, target: str) -> None:
        folder = os.path.dirname(target)
        os.makedirs(folder, exist_ok=True)
        part = os.path.join(folder, M.part_name(os.path.basename(target)))
        for attempt in (1, 2):
            h = hashlib.sha256()
            start = 0
            if attempt == 1 and os.path.isfile(part) and 0 < os.path.getsize(part) <= e["size"]:
                size = os.path.getsize(part)
                start = M.resume_from(size, size)          # carry on from the last whole chunk already here
                with open(part, "rb") as fh:
                    left = start
                    while left > 0:
                        b = fh.read(min(M.CHUNK, left))
                        if not b:
                            break
                        h.update(b)
                        left -= len(b)
            with open(part, "r+b" if start else "wb") as out:
                out.truncate(start)
                out.seek(start)
                written = start
                for b in dest.read(remote, start):
                    if self._stop_restore.is_set():
                        raise MoveError("stopped")
                    written += len(b)
                    if written > e["size"]:                # longer than the index says: not the file it describes
                        break
                    out.write(b)
                    h.update(b)
                out.flush()
                os.fsync(out.fileno())
            good = os.path.getsize(part) == e["size"] and (not e.get("sha256") or h.hexdigest() == e["sha256"])
            if good:
                os.replace(part, target)
                ns = int(e["mtime"]) * 1_000_000      # whole nanoseconds: a float would land a millisecond off
                os.utime(target, ns=(ns, ns))
                return
            try:
                os.remove(part)
            except OSError:
                pass
        raise MoveError(MISMATCH)


def main(argv=None, home=None) -> int:
    """What the LaunchAgent runs: one automatic run, then exit. Prints one line for the log."""
    from . import keychain

    def password(rec: dict):
        if rec.get("kind") != "ftp":
            return None
        return keychain.load(rec.get("host", ""), rec.get("user") or "anonymous", int(rec.get("port") or 21))

    force = "--now" in (argv if argv is not None else sys.argv[1:])
    out = Backup(Path(home) if home else Path.home(), passwords=password, agent=False).run(force=force)
    if out.get("ran") or out.get("wait"):
        print("%s backup: %s" % (now_iso(), json.dumps(out, sort_keys=True)), flush=True)
    return 0


if __name__ == "__main__":
    sys.exit(main())
