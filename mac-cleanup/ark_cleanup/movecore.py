"""Move to a drive: the pure rules every ARK Cleanup app shares.

This file is the reference for `move-spec/SPEC.md`. `move-spec/make_vectors.py` runs these functions over fixed
inputs and writes the answers into each app's tests, so the Windows (C#) and Android (Kotlin) ports must give exactly
the same results. Change a rule here, regenerate the vectors, then change the ports until their tests pass.

Standard library only, Python 3.9.
"""
from __future__ import annotations

import base64
import hashlib
import ipaddress
from typing import Dict, Iterable, List, Optional

CHUNK = 4 * 1024 * 1024            # bytes per copy step; each one is hashed and recorded in the journal
FAT_LIMIT = 4294967295             # the largest file FAT32 can hold (4 GiB - 1)
FAT_NAMES = {"fat", "fat16", "fat32", "vfat", "msdos"}
TIGHT_BYTES = 500 * 1024 * 1024    # below this much free space the device is "tight"
ROOT = "ARK Cleanup"               # top folder on every drive
MARKER = ".ark-destination"        # inside ROOT: which drive this is
INDEX = ".ark-index.json"          # inside ROOT/<device>: every file moved there
PART_SUFFIX = ".ark-part"          # a copy that is not finished yet: ".<name>.ark-part"
MAX_NAME = 200                     # code points
_FORBIDDEN = set('\\/:*?"<>|')
_RESERVED = {"CON", "PRN", "AUX", "NUL"} | {f"COM{i}" for i in range(1, 10)} | {f"LPT{i}" for i in range(1, 10)}

_HOME_V4 = [ipaddress.ip_network(n) for n in ("10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16", "169.254.0.0/16", "127.0.0.0/8")]
_HOME_V6 = [ipaddress.ip_network(n) for n in ("fe80::/10", "fc00::/7", "::1/128")]


# ---------------------------------------------------------------------------------------------- the home network

def is_home_address(text: str) -> bool:
    """True for an address on the home network (or this device itself); False for everything else, names included.

    Private IPv4 (10/8, 172.16/12, 192.168/16), link-local (169.254/16, fe80::/10), IPv6 unique-local (fc00::/7) and
    loopback. An IPv4-mapped IPv6 address counts as its IPv4 address; an IPv6 zone ("%en0") is ignored. Carrier NAT
    (100.64/10), multicast, broadcast and 0.0.0.0 are not home. A host name is never accepted here: resolve it first
    and check every address it gives.
    """
    if not isinstance(text, str):
        return False
    s = text.strip()
    if s.startswith("[") and s.endswith("]"):
        s = s[1:-1]
    s = s.split("%", 1)[0]
    try:
        ip = ipaddress.ip_address(s)
    except ValueError:
        return False
    if ip.version == 6 and ip.ipv4_mapped is not None:
        ip = ip.ipv4_mapped
    nets = _HOME_V4 if ip.version == 4 else _HOME_V6
    return any(ip in n for n in nets)


# ---------------------------------------------------------------------------------------------- names on the drive

def _trim_end(name: str) -> str:
    while name and name[-1] in " .":
        name = name[:-1]
    return name


def safe_name(name: str) -> str:
    """A file or folder name every drive accepts (FAT32, exFAT, NTFS, Samba, FTP servers).

    1. Each of \\ / : * ? " < > | and every control character (below U+0020) becomes "_".
    2. Trailing spaces and dots are removed.
    3. Longer than 200 code points: keep an extension of up to 20 code points (from the last dot, when that dot is not
       the first character) and cut the part before it; otherwise cut the whole name. Then step 2 again.
    4. Nothing left: "_".
    5. The part before the first dot is a Windows device name (CON, PRN, AUX, NUL, COM1-9, LPT1-9, any case): prefix "_".
    No Unicode normalisation: the name keeps the form it came in.
    """
    out = "".join("_" if (ord(c) < 0x20 or c in _FORBIDDEN) else c for c in name)
    out = _trim_end(out)
    if len(out) > MAX_NAME:
        dot = out.rfind(".")
        ext = out[dot:] if dot > 0 else ""
        if 0 < len(ext) <= 20:
            out = out[:dot][: MAX_NAME - len(ext)] + ext
        else:
            out = out[:MAX_NAME]
        out = _trim_end(out)
    if not out:
        out = "_"
    if out.split(".", 1)[0].upper() in _RESERVED:
        out = "_" + out
    return out


def device_folder(device: str) -> str:
    """The folder under ROOT for this device: its name made safe, or "This device" when it has none."""
    d = (device or "").strip()
    return safe_name(d) if d else "This device"


def remote_path(device: str, relative: str) -> str:
    """Where a file goes on the drive, as "/"-separated text from the drive's top folder.

    relative is the file's place on this device ("/"-separated, see SPEC.md for what each app passes). Empty segments
    are dropped and every segment is made safe, so ".." can never climb out of the device folder.
    """
    parts = [safe_name(p) for p in relative.replace("\\", "/").split("/") if p != ""]
    if not parts:
        parts = ["_"]
    return "/".join([ROOT, device_folder(device)] + parts)


def part_name(name: str) -> str:
    """The name of the unfinished copy, next to where the file will end up."""
    return "." + name + PART_SUFFIX


def collision_name(name: str, n: int) -> str:
    """"clip.mp4" -> "clip (2).mp4"; "README" -> "README (2)"; ".hidden" -> ".hidden (2)" (a leading dot is no extension)."""
    dot = name.rfind(".")
    if dot > 0:
        return f"{name[:dot]} ({n}){name[dot:]}"
    return f"{name} ({n})"


# ---------------------------------------------------------------------------------------------- resuming

def resume_from(journal_offset: int, part_size: int, chunk: int = CHUNK) -> int:
    """Where to carry on copying: the smaller of what the journal recorded and what is on the drive, cut back to a
    whole chunk. part_size < 0 means there is no unfinished copy on the drive, so start again at 0."""
    if part_size < 0 or journal_offset <= 0 or chunk <= 0:
        return 0
    o = min(journal_offset, part_size)
    return (o // chunk) * chunk


def chunk_count(size: int, chunk: int = CHUNK) -> int:
    """How many chunks a file of this size has (an empty file has none)."""
    if size <= 0:
        return 0
    return (size + chunk - 1) // chunk


# ---------------------------------------------------------------------------------------------- room on the drive

def _with_slack(total: int) -> int:
    return total + (total + 99) // 100      # +1%, rounded up, for the drive's own bookkeeping


def fit_check(free: int, items: Iterable[Dict], fs: Optional[str] = None) -> Dict:
    """Will the selection fit on the drive?

    items: {"id": str, "size": int}. free < 0 means the drive does not say (some FTP servers): then everything
    "fits" and unknown is True. On a FAT drive (fs one of FAT_NAMES, any case) a file over 4 GiB - 1 cannot be stored
    at all: it is listed in tooBig and left out of the rest. needed = the other sizes + 1% (rounded up). pick = the
    biggest files that fit, biggest first (same size: lower id first), each added only while the running total + 1%
    still fits.
    """
    items = list(items)
    fat = (fs or "").strip().lower() in FAT_NAMES
    too_big = [it["id"] for it in items if fat and it["size"] > FAT_LIMIT]
    eligible = [it for it in items if not (fat and it["size"] > FAT_LIMIT)]
    total = sum(int(it["size"]) for it in eligible)
    needed = _with_slack(total)
    unknown = free < 0
    order = sorted(eligible, key=lambda it: (-int(it["size"]), it["id"]))
    if unknown:
        pick = [it["id"] for it in order]
    else:
        pick, running = [], 0
        for it in order:
            s = running + int(it["size"])
            if _with_slack(s) <= free:
                pick.append(it["id"])
                running = s
    return {
        "fits": (not too_big) and (unknown or needed <= free),
        "unknown": unknown,
        "needed": needed,
        "overBy": 0 if unknown else max(0, needed - free),
        "tooBig": too_big,
        "pick": pick,
    }


def device_space_tight(free: int, total: int) -> bool:
    """So little room left that the device should be given some back before a long move: under 500 MiB, or under 2%."""
    return free < TIGHT_BYTES or (total > 0 and free * 50 < total)


# ---------------------------------------------------------------------------------------------- time

def _round(x: float) -> int:
    return int(x + 0.5) if x >= 0 else -int(-x + 0.5)


def estimate(bytes_left: int, files_left: int, write_bps: float, read_bps: float, per_file_s: float,
             verify: bool = True, cv: float = 0.0) -> Optional[Dict]:
    """Seconds still to go, with a range. None while the write speed is not known yet.

    seconds = bytes / write speed + (bytes / read speed, for the check; the write speed when the read speed is not
    known) + files x the cost of one file, added in that order. spread = cv (how unsteady the speed is) held between
    0.1 and 0.6; low = seconds x (1 - spread / 2), high = seconds x (1 + spread). All three rounded half up.
    """
    if write_bps is None or write_bps <= 0:
        return None
    r = read_bps if (read_bps is not None and read_bps > 0) else write_bps
    seconds = bytes_left / write_bps
    if verify:
        seconds = seconds + bytes_left / r
    seconds = seconds + files_left * per_file_s
    spread = min(0.6, max(0.1, cv))
    return {"seconds": _round(seconds), "low": _round(seconds * (1 - spread / 2)), "high": _round(seconds * (1 + spread))}


def _minutes(x: int) -> int:
    return max(1, (x + 59) // 60)


def _hm(x: int) -> str:
    total = _minutes(x)
    h, m = divmod(total, 60)
    if h == 0:
        return f"{m} min"
    return f"{h} h" if m == 0 else f"{h} h {m} min"


def eta_text(low: int, high: int) -> str:
    """"Less than a minute left" / "About 12 min left" / "About 40–55 min left" / "About 1 h 5 min to 1 h 30 min left".

    The dash between minutes is an en dash (U+2013).
    """
    if high < 60:
        return "Less than a minute left"
    if high < 3600:
        lo, hi = _minutes(low), _minutes(high)
        return f"About {lo} min left" if lo == hi else f"About {lo}–{hi} min left"
    a, b = _hm(low), _hm(high)
    return f"About {a} left" if a == b else f"About {a} to {b} left"


# ---------------------------------------------------------------------------------------------- what is slowing it down

def diagnose(s: Dict) -> List[str]:
    """Advice codes, in this fixed order; SPEC.md has the words for each.

    s: rssi (dBm), linkMbps, band ("2.4" / "5" / "6"), throughputBps (bytes per second, measured), stalledSeconds,
    battery (percent), charging, hot. Any of them may be missing (None).
      stalled      no progress for 20 s or more
      weak_wifi    rssi below -70
      slow_band    on 2.4 GHz and the signal is not weak
      slow_drive   not stalled, signal not weak, and the measured speed is under 15% of the Wi-Fi link speed
      low_battery  under 20% and not charging
      hot          the device says it is hot
    """
    codes: List[str] = []
    stalled = (s.get("stalledSeconds") or 0) >= 20
    rssi = s.get("rssi")
    link = s.get("linkMbps")
    tp = s.get("throughputBps")
    battery = s.get("battery")
    weak = rssi is not None and rssi < -70
    if stalled:
        codes.append("stalled")
    if weak:
        codes.append("weak_wifi")
    if s.get("band") == "2.4" and not weak:
        codes.append("slow_band")
    if not stalled and not weak and link is not None and link > 0 and tp is not None and tp * 8 < link * 150000:
        codes.append("slow_drive")
    if battery is not None and battery < 20 and not s.get("charging"):
        codes.append("low_battery")
    if s.get("hot"):
        codes.append("hot")
    return codes


def should_pause(battery: Optional[int], charging: Optional[bool]) -> bool:
    """Pause the move to save the battery: 10% or less and not charging."""
    return battery is not None and battery <= 10 and not charging


# ---------------------------------------------------------------------------------------------- choosing an FTP folder

def folder_name_ok(name: str) -> bool:
    """A name the person may give a new folder on an FTP server: not empty, at most 120 characters, no / or \\, no
    control character, not starting with a dot (hidden, and . and ..), not ending in a space or a dot (a drive in
    NTFS or FAT format refuses those), and not ARK Cleanup itself (its folder would be nested in itself)."""
    if not isinstance(name, str) or not name or len(name) > 120 or name != name.strip():
        return False
    if any(c in "/\\" or ord(c) < 32 or ord(c) == 127 for c in name):
        return False
    return not name.startswith(".") and not name.endswith(".") and name.casefold() != ROOT.casefold()


def ftp_folder(cwd: str, name: str = "") -> Optional[str]:
    """The folder reached on an FTP server from cwd by opening name, as an absolute path without a trailing slash
    ("/" for the top). "" stays in cwd, ".." goes up one (never above "/"). Any other name is one the server listed:
    None when it holds / or \\ or a control character, starts with a dot (hidden, or .), or is ARK Cleanup itself;
    spaces and a trailing dot are kept as they are. (A new folder's name must also pass folder_name_ok.)
    cwd itself is tidied: backslashes read as slashes, empty, . and .. segments resolved."""
    parts: List[str] = []
    for seg in str(cwd or "").replace("\\", "/").split("/"):
        if seg in ("", "."):
            continue
        if seg == "..":
            if parts:
                parts.pop()
            continue
        parts.append(seg)
    if name == "..":
        if parts:
            parts.pop()
    elif name:
        if (not isinstance(name, str) or name.startswith(".") or name.casefold() == ROOT.casefold()
                or any(c in "/\\" or ord(c) < 32 or ord(c) == 127 for c in name)):
            return None
        parts.append(name)
    return "/" + "/".join(parts)


# ---------------------------------------------------------------------------------------------- folders of your own

def clean_target(text) -> str:
    """What the person typed as the folder an added backup folder goes to, below the device folder on the drive: "/"
    between names, whitespace around each name and empty names dropped (" Work / Client X/ " -> "Work/Client X")."""
    if not isinstance(text, str):
        return ""
    return "/".join(p.strip() for p in text.split("/") if p.strip())


def target_problem(target: str) -> str:
    """"" when a clean_target can be that folder, else why not: "no_target" (nothing typed), "own_target" (a name is
    ARK Cleanup, the folder of the app itself) or "bad_target". Each name must pass folder_name_ok and come through
    safe_name unchanged, so the folder on the drive has exactly the name the person typed. (SPEC.md "Folders of your
    own")"""
    if not isinstance(target, str) or not target:
        return "no_target"
    for name in target.split("/"):
        if name.casefold() == ROOT.casefold():
            return "own_target"
        if not folder_name_ok(name) or safe_name(name) != name:
            return "bad_target"
    return ""


# ---------------------------------------------------------------------------------------------- servers beyond home

def server_trust(home: bool, tls: bool, cert_ok: bool, fingerprint: Optional[str] = None,
                 pinned: Optional[str] = None, plain_ok: bool = False) -> str:
    """May the app use this FTP server, and what must the person be told first? (SPEC.md "Servers beyond home")

    home: every address of the server is on the home network. tls: the connection is encrypted. cert_ok: the
    server's certificate was checked against its name and the system's trusted roots. fingerprint: the SHA-256 of the
    certificate, in hex. pinned: the fingerprint the person accepted earlier. plain_ok: the person agreed to use this
    server without encryption.
      ok          use it
      plain_home  use it, with the plain-FTP note (a router's drive at home)
      plain       use it, unencrypted, because the person agreed
      ask_plain   ask first: the server does not encrypt
      ask_cert    ask first: the certificate could not be checked; remember its fingerprint when the person agrees
      changed     refuse: the certificate is not the one the person accepted
    At home a certificate is never checked (routers make their own), so tls there is always "ok".
    """
    if home:
        return "ok" if tls else "plain_home"
    if not tls:
        return "plain" if plain_ok else "ask_plain"
    if cert_ok:
        return "ok"
    if pinned:
        return "ok" if (fingerprint or "").strip().lower() == pinned.strip().lower() else "changed"
    return "ask_cert"


# ---------------------------------------------------------------------------------------------- back up by itself

AUTO_EVERY = 3600                  # seconds between looks for new files, when the last run went well
AUTO_RETRY_FIRST = 900             # after a run that could not finish: 15 min, doubling ...
AUTO_RETRY_MAX = 6 * 3600          # ... up to 6 hours
AUTO_BATTERY = 40                  # on battery (when allowed at all) only at this percentage or more
SETTLE_MS = 120_000                # a file changed in the last 2 minutes may still be being written: next time
ROOM_DAYS = 30                     # "safe on the drive for 30 days"
ROOM_FLOOR = 2 * 1024 ** 3         # "almost full": less free than this, or less than 10%
ROOM_GOAL = 4 * 1024 ** 3          # make room up to this, or 15%, whichever is more
DAY_MS = 86_400_000

MEMORY_EXT = {
    "jpg", "jpeg", "png", "heic", "heif", "gif", "webp", "bmp", "tif", "tiff", "avif", "jxl",
    "dng", "cr2", "cr3", "nef", "arw", "orf", "rw2", "raf", "srw", "pef",
    "mp4", "mov", "m4v", "3gp", "3g2", "mkv", "avi", "webm", "mts", "m2ts", "wmv", "mpg", "mpeg",
}


def is_memory(name: str) -> bool:
    """A photo or a video, by its extension (any case). A name starting with a dot never is."""
    if not name or name.startswith("."):
        return False
    dot = name.rfind(".")
    return dot > 0 and name[dot + 1:].lower() in MEMORY_EXT


def auto_may_run(s: Dict) -> str:
    """"" when an automatic backup may work now; otherwise why it waits (the first that applies). SPEC.md has the words.

    s: charging, battery (percent), saver (battery saver / Low Power Mode is on), hot, online, metered, local (the
    drive is plugged into this device, so no network is needed), onBattery and onMetered (what the person allowed).
    Any may be missing (None). A device with no battery (charging and battery both None) counts as on its charger;
    online None counts as online.
      wait_cool     the device says it is hot
      wait_saver    on battery with battery saver on
      wait_charger  on battery, and the person did not allow that
      wait_battery  on battery, allowed, but under 40%
      wait_wifi     the drive needs the network and there is none, or it is metered and the person did not allow that
    """
    if s.get("hot"):
        return "wait_cool"
    charging, battery = s.get("charging"), s.get("battery")
    on_power = bool(charging) or (charging is None and battery is None)
    if not on_power:
        if s.get("saver"):
            return "wait_saver"
        if not s.get("onBattery"):
            return "wait_charger"
        if battery is not None and battery < AUTO_BATTERY:
            return "wait_battery"
    if not s.get("local"):
        if s.get("online") is False:
            return "wait_wifi"
        if s.get("metered") and not s.get("onMetered"):
            return "wait_wifi"
    return ""


def auto_retry_seconds(failures: int) -> int:
    """How long to leave the drive alone after this many runs in a row that could not finish: 0, 15 min, 30 min,
    1 h, 2 h, 4 h, then 6 h."""
    if failures <= 0:
        return 0
    return min(AUTO_RETRY_FIRST * (2 ** min(failures - 1, 10)), AUTO_RETRY_MAX)


def auto_due(now_s: int, last_try_s: Optional[int], failures: int) -> bool:
    """Is it time for the next automatic run? Never tried: yes. After a good run: an hour later. After failures:
    auto_retry_seconds later. A clock that went backwards counts as due."""
    if last_try_s is None or now_s < last_try_s:
        return True
    wait = auto_retry_seconds(failures) if failures > 0 else AUTO_EVERY
    return now_s - last_try_s >= wait


def backup_pick(files: Iterable[Dict], index: Iterable[Dict], now_ms: int, kinds: str = "memories") -> List[str]:
    """Which files still need a copy on the drive, in the order to copy them: newest first (same time: by source).

    files: {"id", "source", "name", "size", "mtime"} (what is on the device). index: the drive's index entries
    ({"source", "size", "mtime"}; other keys ignored). A file is already safe when an entry has the same source,
    size and mtime. Left out: names starting with a dot; with kinds "memories", anything is_memory refuses; and a file
    changed within the last 2 minutes (0 <= now - mtime < SETTLE_MS), which waits for the next run.
    """
    have = {(e.get("source"), e.get("size"), e.get("mtime")) for e in index}
    out = []
    for f in files:
        name = f["name"]
        if not name or name.startswith("."):
            continue
        if kinds == "memories" and not is_memory(name):
            continue
        if 0 <= now_ms - f["mtime"] < SETTLE_MS:
            continue
        if (f["source"], f["size"], f["mtime"]) in have:
            continue
        out.append(f)
    out.sort(key=lambda f: (-f["mtime"], f["source"]))
    return [f["id"] for f in out]


def room_floor(total: int) -> int:
    """Below this much free space the device is "almost full" for Make room by itself: 2 GiB, or 10% if that is more."""
    return max(ROOM_FLOOR, total // 10 if total > 0 else 0)


def room_goal(total: int) -> int:
    """How much free space Make room by itself works towards: 4 GiB, or 15% if that is more."""
    return max(ROOM_GOAL, total * 15 // 100 if total > 0 else 0)


def free_up_pick(entries: Iterable[Dict], rule: str, now_ms: int, free: int, total: int) -> List[str]:
    """Which backed-up originals Make room by itself may remove now, oldest "safe" first (same time: by id).

    entries: {"id", "size", "safe"}: files whose original is still on the device and unchanged, with the time (ms
    since 1970) their copy on the drive was checked. rule:
      never  nothing
      age    every entry that has been safe for ROOM_DAYS days or more
      tight  only when free < room_floor(total): entries safe for a day or more, until their sizes add up to
             room_goal(total) - free (the entry that crosses the line is included)
      moved  every entry, however recently it became safe: the original goes in the same run that copied it
    The app still checks each copy on the drive again just before removing its original.
    """
    order = sorted(entries, key=lambda e: (e["safe"], e["id"]))
    if rule == "moved":
        return [e["id"] for e in order]
    if rule == "age":
        return [e["id"] for e in order if now_ms - e["safe"] >= ROOM_DAYS * DAY_MS]
    if rule == "tight":
        if free >= room_floor(total):
            return []
        need = room_goal(total) - free
        out, got = [], 0
        for e in order:
            if got >= need:
                break
            if now_ms - e["safe"] < DAY_MS:
                continue
            out.append(e["id"])
            got += int(e["size"])
        return out
    return []


# ---------------------------------------------------------------------------------------------- bringing everything back

RESTORED = "ARK Cleanup restored"   # where a file goes when its own place is not one a restore may write to
SYSTEM_TOPS = {"library", "appdata", "application data", "local settings", "android"}


def restore_relative(below: str) -> str:
    """Where a file from the drive goes, below this device's base folder (the home folder, the user profile, the
    phone's storage). below is the entry's "remote", or a source path taken below the base folder.

    The index is a file on a drive, so it is not trusted to choose any place it likes. Empty, "." and ".." segments
    are dropped. The path goes under "ARK Cleanup restored/" instead of its own place when its first segment is
    "Other" (it came from outside the base folder), when its first segment is one of the system's own folders
    (SYSTEM_TOPS, any case: a Mac's Library, Windows' AppData, a phone's Android), or when any segment starts with
    a dot (hidden). So a restore can never plant a file where the system would run or trust it.
    """
    parts = [p for p in below.replace("\\", "/").split("/") if p not in ("", ".", "..")]
    if not parts:
        parts = ["_"]
    if parts[0] == "Other" or parts[0].lower() in SYSTEM_TOPS or any(p.startswith(".") for p in parts):
        parts = [RESTORED] + parts
    return "/".join(parts)


def restore_pick(entries: Iterable[Dict]) -> List[str]:
    """The entries to bring back: one per source, the newest version (highest mtime; same: latest "moved"; same: the
    later entry). Returns their "remote" values, sorted."""
    best: Dict[str, Dict] = {}
    for e in entries:
        src = e.get("source") or e.get("remote") or ""
        cur = best.get(src)
        if cur is None or (e.get("mtime", 0), e.get("moved", "")) >= (cur.get("mtime", 0), cur.get("moved", "")):
            best[src] = e
    return sorted(e["remote"] for e in best.values())


# ---------------------------------------------------------------------------------------------- what a cloud says it holds

def dropbox_content_hash(chunk_hashes: Iterable[str]) -> str:
    """Dropbox's content_hash from the SHA-256 of each 4 MiB chunk (hex), which the journal already keeps:
    the SHA-256 of those digests joined, in hex. An empty file has no chunks."""
    h = hashlib.sha256()
    for c in chunk_hashes:
        h.update(bytes.fromhex(c))
    return h.hexdigest()


class QuickXor:
    """OneDrive's quickXorHash, fed in pieces: a 160-bit ring; byte i is XORed in at bit (i x 11) mod 160; at the
    end the length (64 bits, little-endian) is XORed into the last 8 of the 20 bytes. The answer is Base64."""
    WIDTH = 160
    SHIFT = 11

    def __init__(self) -> None:
        self._h = 0
        self._n = 0

    def update(self, data: bytes) -> "QuickXor":
        h, n = self._h, self._n
        for b in data:
            h ^= b << ((n * self.SHIFT) % self.WIDTH)
            n += 1
        mask = (1 << self.WIDTH) - 1
        while h >> self.WIDTH:
            h = (h & mask) ^ (h >> self.WIDTH)
        self._h, self._n = h, n
        return self

    def digest(self) -> bytes:
        out = bytearray(self._h.to_bytes(20, "little"))
        for i, b in enumerate((self._n & 0xFFFFFFFFFFFFFFFF).to_bytes(8, "little")):
            out[12 + i] ^= b
        return bytes(out)

    def base64(self) -> str:
        return base64.b64encode(self.digest()).decode("ascii")


def quick_xor_hash(data: bytes) -> str:
    return QuickXor().update(data).base64()
