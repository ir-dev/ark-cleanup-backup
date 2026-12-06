"""Finding drives for "Move to a drive" on a Mac (move-spec/SPEC.md, "Reaching the drive").

Cloud folders (OneDrive, Dropbox, Google Drive, iCloud Drive) are the folders their own sync apps keep on this Mac:
they are listed from the places those apps register, and ARK Cleanup never signs in to a cloud itself.

Only when the person asks (Find my drive) and never as a sweep of the network: the drives macOS already has, the
router at the gateway address (TCP 445 and 21 only), and Bonjour announcements of SMB and FTP for three seconds.
macOS itself connects SMB shares (`open smb://…`): it asks for the password, keeps it in the Keychain and lets the
person choose the share. Every address this module contacts itself passes the home-network guard.
"""
from __future__ import annotations

import json
import os
import re
import socket
import subprocess
import sys
import threading
import time
from pathlib import Path
from typing import Dict, List, Optional
from urllib.parse import quote, unquote, urlsplit

from . import movecore as M
from .dest import NotHome, check_home

NETWORK_FS = {"smbfs", "afpfs", "nfs", "webdav", "cifs"}
LOCAL_FS = {"msdos", "exfat", "apfs", "hfs", "ntfs", "ufsd_ntfs", "tuxera_ntfs", "fusefs", "osxfuse", "macfuse", "ext4"}
SKIP_PREFIXES = ("/System/Volumes", "/private/var/vm", "/Volumes/com.apple.TimeMachine", "/Volumes/.timemachine",
                 "/Library/Developer/CoreSimulator")
_MOUNT = re.compile(r"^(?P<src>.+?) on (?P<path>/.*?) \((?P<opts>[^()]*)\)$")


def _run(cmd: List[str], timeout: float = 5.0) -> str:
    try:
        return subprocess.run(cmd, capture_output=True, text=True, timeout=timeout).stdout
    except (OSError, subprocess.SubprocessError):
        return ""


def device_name() -> str:
    name = _run(["scutil", "--get", "ComputerName"]).strip() if sys.platform == "darwin" else ""
    return name or socket.gethostname().split(".")[0] or "This Mac"


def mounts() -> List[Dict]:
    out = []
    for line in _run(["mount"]).splitlines():
        m = _MOUNT.match(line.strip())
        if not m:
            continue
        opts = [o.strip() for o in m.group("opts").split(",")]
        out.append({"source": m.group("src"), "path": m.group("path"), "fs": opts[0].lower() if opts else "",
                    "opts": opts[1:]})
    return out


def _smb_host(source: str) -> str:
    # //user:@host:port/share or //host/share
    s = source[2:] if source.startswith("//") else source
    s = s.split("/", 1)[0]
    s = s.rsplit("@", 1)[-1]
    if s.startswith("["):
        return s[1:].split("]", 1)[0]
    return s.split(":", 1)[0]


def _marker(path: str) -> Optional[str]:
    try:
        with open(os.path.join(path, M.ROOT, M.MARKER), "r", encoding="utf-8") as fh:
            return str(json.load(fh).get("id") or "") or None
    except (OSError, ValueError, AttributeError):
        return None


def volumes(home=None) -> List[Dict]:
    """Drives macOS has connected that ARK Cleanup could write to: external disks and network shares under /Volumes
    (or wherever a share was mounted), never the startup disk or the system's own volumes."""
    found = []
    for mt in mounts():
        path, fs, opts = mt["path"], mt["fs"], mt["opts"]
        if path == "/" or path.startswith(SKIP_PREFIXES) or "read-only" in opts or "rdonly" in opts:
            continue
        network = fs in NETWORK_FS
        if not network:
            if fs not in LOCAL_FS or not path.startswith("/Volumes/"):
                continue
        if home and os.path.abspath(str(home)).startswith(path.rstrip("/") + "/") and not network:
            continue
        try:
            st = os.statvfs(path)
            free, total = st.f_bavail * st.f_frsize, st.f_blocks * st.f_frsize
        except OSError:
            continue
        if not os.access(path, os.W_OK):
            continue
        host = _smb_host(mt["source"]) if fs in ("smbfs", "afpfs", "cifs") else ""
        name = os.path.basename(path.rstrip("/")) or path
        found.append({"key": path, "kind": "folder", "path": path, "fs": fs, "network": network, "host": host,
                      "label": name + (" on " + host if host else ""), "free": free, "total": total,
                      "id": _marker(path)})
    return found


# ---------------------------------------------------------------------------------------------- cloud folders

_CLOUDS = (("OneDrive", "onedrive", "OneDrive"), ("Dropbox", "dropbox", "Dropbox"),
           ("GoogleDrive", "gdrive", "Google Drive"), ("Box", "box", "Box"))


def _cloud_name(folder: str):
    """("onedrive", "OneDrive (Contoso)") from a ~/Library/CloudStorage folder name like "OneDrive-Contoso"."""
    head, _, tail = folder.partition("-")
    for prefix, provider, shown in _CLOUDS:
        if head == prefix or folder.startswith(prefix + " "):
            tail = (tail.strip() or folder[len(prefix):]).strip(" -()")
            plain = tail in ("", "Personal", prefix)
            return provider, shown if plain else "%s (%s)" % (shown, tail)
    return None


def cloud_base(folder: str) -> str:
    """Where ARK Cleanup's folder goes inside a cloud folder (SPEC.md "In a cloud folder"): next to a phone's
    backup when there is one (<cloud>/Apps/ARK Cleanup), otherwise at the top (<cloud>/ARK Cleanup)."""
    apps = os.path.join(folder, "Apps")
    return apps if os.path.isdir(os.path.join(apps, M.ROOT)) else folder


def cloud_folders(home) -> List[Dict]:
    """The cloud folders the sync apps keep on this Mac. Found, never typed; ARK Cleanup signs in to none of them."""
    home = str(home)
    found: List[Dict] = []
    seen = set()

    def add(path: str, provider: str, label: str) -> None:
        real = os.path.realpath(path)
        if real in seen or not os.path.isdir(path) or not os.access(path, os.W_OK):
            return
        seen.add(real)
        base = cloud_base(path)
        found.append({"key": base, "kind": "cloud", "provider": provider, "path": base, "label": label,
                      "network": False, "free": -1, "id": _marker(base)})

    storage = os.path.join(home, "Library", "CloudStorage")
    try:
        names = sorted(os.listdir(storage))
    except OSError:
        names = []
    for name in names:
        hit = _cloud_name(name)
        if not hit or name.startswith("."):
            continue
        path = os.path.join(storage, name)
        if hit[0] == "gdrive" and os.path.isdir(os.path.join(path, "My Drive")):
            path = os.path.join(path, "My Drive")     # the top of Google Drive's folder is not writable
        add(path, hit[0], hit[1])
    add(os.path.join(home, "Library", "Mobile Documents", "com~apple~CloudDocs"), "icloud", "iCloud Drive")
    try:
        tops = sorted(os.listdir(home))
    except OSError:
        tops = []
    for name in tops:       # the folders older sync apps kept in the home folder itself
        hit = _cloud_name(name.replace(" - ", "-", 1)) if name.startswith(("OneDrive", "Dropbox")) else None
        if hit:
            add(os.path.join(home, name), hit[0], hit[1])
    return found


def gateway() -> Optional[str]:
    out = _run(["route", "-n", "get", "default"])
    for line in out.splitlines():
        line = line.strip()
        if line.startswith("gateway:"):
            gw = line.split(":", 1)[1].strip()
            return gw if M.is_home_address(gw) else None
    return None


def port_open(host: str, port: int, timeout: float = 1.5, beyond: bool = False) -> bool:
    """Is something listening there? Only for an address on the home network, unless this is a drive the person
    typed and accepted as a server beyond home (beyond=True)."""
    try:
        addrs = check_home(host, port)
    except NotHome:
        if not beyond:
            return False
        addrs = [host]
    for a in addrs:
        try:
            with socket.create_connection((a, port), timeout=timeout):
                return True
        except OSError:
            continue
    return False


def browse(service: str, seconds: float = 3.0) -> List[Dict]:
    """Bonjour: devices announcing a service (e.g. "_smb._tcp"), resolved to host and port."""
    names: List[str] = []
    try:
        p = subprocess.Popen(["dns-sd", "-B", service, "local."], stdout=subprocess.PIPE, stderr=subprocess.DEVNULL, text=True)
    except OSError:
        return []
    time.sleep(seconds)
    p.terminate()
    try:
        out = p.communicate(timeout=2)[0]
    except subprocess.TimeoutExpired:
        p.kill()
        out = ""
    for line in out.splitlines():
        parts = line.split(None, 6)
        if len(parts) >= 7 and parts[1] == "Add":
            name = parts[6].strip()
            if name and name not in names:
                names.append(name)
    found = []
    for name in names[:12]:
        host, port = _resolve(name, service)
        if not host:
            continue
        try:
            check_home(host, port)
        except NotHome:
            continue
        found.append({"label": name, "host": host.rstrip("."), "port": port})
    return found


def _resolve(name: str, service: str):
    try:
        p = subprocess.Popen(["dns-sd", "-L", name, service, "local."], stdout=subprocess.PIPE, stderr=subprocess.DEVNULL, text=True)
    except OSError:
        return None, 0
    end = time.monotonic() + 2.5
    host, port = None, 0
    while time.monotonic() < end and p.stdout is not None:
        line = p.stdout.readline()
        if not line:
            break
        m = re.search(r"can be reached at (\S+):(\d+)", line)
        if m:
            host, port = m.group(1), int(m.group(2))
            break
    p.terminate()
    try:
        p.wait(timeout=1)
    except subprocess.TimeoutExpired:
        p.kill()
    return host, port


def find(home=None) -> Dict:
    """Find my drive: what macOS has, the router, and Bonjour. Takes about four seconds."""
    gw = gateway()
    found: List[Dict] = []
    results: Dict[str, object] = {}
    jobs = [("smb", lambda: browse("_smb._tcp")), ("ftp", lambda: browse("_ftp._tcp"))]
    if gw:
        jobs += [("445", lambda: port_open(gw, 445)), ("21", lambda: port_open(gw, 21))]
    threads = [threading.Thread(target=lambda k=k, fn=fn: results.__setitem__(k, fn()), daemon=True) for k, fn in jobs]
    for t in threads:
        t.start()
    for t in threads:
        t.join(8)
    if gw and results.get("445"):
        found.append({"kind": "smb", "label": "Your router (" + gw + ")", "host": gw, "port": 445, "router": True})
    if gw and results.get("21"):
        found.append({"kind": "ftp", "label": "Your router (" + gw + "), FTP", "host": gw, "port": 21, "router": True})
    for kind in ("smb", "ftp"):
        for d in results.get(kind) or []:
            if any(f["host"] == d["host"] and f["kind"] == kind for f in found):
                continue
            found.append({"kind": kind, "label": d["label"], "host": d["host"], "port": d["port"] or (445 if kind == "smb" else 21)})
    return {"gateway": gw, "found": found, "mounted": volumes(home)}


def parse_address(text: str) -> Dict:
    """host · host/share · smb://host/share · ftp://[user@]host[:port]/path → what to connect to.

    bare: typed with no smb:// or ftp:// in front. That means a shared drive at home; beyond home it can only be an
    FTP server (SPEC.md "Servers beyond home"), which the caller decides after looking the name up."""
    t = (text or "").strip()
    if not t:
        raise ValueError("type an address")
    bare = False
    if t.startswith("\\\\"):
        t = "smb://" + t[2:].replace("\\", "/")
    if "://" not in t:
        t, bare = "smb://" + t, True
    u = urlsplit(t)
    scheme = u.scheme.lower()
    if scheme in ("ftp", "ftps"):
        return {"kind": "ftp", "host": u.hostname or "", "port": u.port or 21, "user": unquote(u.username or ""),
                "base": unquote(u.path or "/") or "/"}
    if scheme in ("smb", "cifs"):
        share = unquote(u.path.strip("/"))
        out = {"kind": "smb", "host": u.hostname or "", "port": u.port or 445, "share": share, "user": unquote(u.username or "")}
        if bare:
            out["bare"] = True
        return out
    raise ValueError("ARK Cleanup can use a shared drive (smb://) or FTP (ftp://)")


def open_smb(host: str, share: str = "", port: int = 445, user: str = "") -> str:
    """Ask macOS to connect a share. macOS asks for the password and, without a share, which share to use."""
    check_home(host, port)
    h = ("[" + host + "]") if ":" in host and not host.startswith("[") else host
    auth = quote(user) + "@" if user else ""
    url = "smb://" + auth + h + (":%d" % port if port and port != 445 else "") + ("/" + quote(share) if share else "")
    subprocess.Popen(["open", url], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    return url


def mounted_from(host: str, share: str = "") -> Optional[Dict]:
    """The volume macOS mounted for host (and share), if it is there yet."""
    for v in volumes():
        if v["network"] and v["host"] == host and (not share or os.path.basename(v["path"]).lower() == share.lower()):
            return v
    return None


__all__ = ["device_name", "mounts", "volumes", "gateway", "port_open", "browse", "find", "parse_address", "open_smb",
           "mounted_from", "cloud_folders", "cloud_base"]
