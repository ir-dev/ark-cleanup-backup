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
import re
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


def is_damaged(entry) -> bool:
    """An index entry Check my backup marked: its copy on the drive could not be read back correctly. Its "damaged" is
    the time that was found, as text, and any text that is not empty counts; null, "", a number or true do not."""
    d = entry.get("damaged") if isinstance(entry, dict) else None
    return isinstance(d, str) and d != ""


def backup_pick(files: Iterable[Dict], index: Iterable[Dict], now_ms: int, kinds: str = "memories") -> List[str]:
    """Which files still need a copy on the drive, in the order to copy them: newest first (same time: by source).

    files: {"id", "source", "name", "size", "mtime"} (what is on the device). index: the drive's index entries
    ({"source", "size", "mtime", "damaged"}; other keys ignored). A file is already safe when an entry has the same
    source, size and mtime and is not marked damaged (is_damaged): a damaged copy is no copy, so the file is copied
    again. Left out: names starting with a dot; with kinds "memories", anything is_memory refuses; and a file changed
    within the last 2 minutes (0 <= now - mtime < SETTLE_MS), which waits for the next run.
    """
    have = {(e.get("source"), e.get("size"), e.get("mtime")) for e in index if not is_damaged(e)}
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


# ---------------------------------------------------------------------------------------------- a backup a family can live with
# The third round (2026-12-15, SPEC.md): one plain answer to "is everything safe?", everyone who backs up to the same
# drive, a drive that explains itself, copies that are read again while their originals are still around, and how long
# the drive's room will last. The words are rules too, so all three apps say exactly the same thing.

STATUS = ".ark-status.json"        # inside ROOT/<device>: how that device's backup stands (Everyone on the drive)
README = "Read me first.txt"       # inside ROOT: for whoever finds the drive
README_FIRST = "ARK Cleanup: your backup"   # its first line
STALE_DAYS = 7                     # this many days without a finished backup: say so
CHECK_REST_DAYS = 30               # a copy that was read back and found right is left alone this long
CHECK_FILES = 50                   # Check my backup in an automatic run: at most this many copies ...
CHECK_BYTES = 512 * 1024 * 1024    # ... or this much, and at most once in CHECK_EVERY seconds
CHECK_NOW_FILES = 200              # the person pressed Check my backup
CHECK_NOW_BYTES = 2 * 1024 ** 3
CHECK_EVERY = 86_400
RECENT_DAYS = 90                   # "the rate you add files": what was made in the last 90 days
NUDGE_DAYS = 7                     # a reminder at most this often
DAY_S = 86_400
MAX_COUNT = 2 ** 53                # the largest count or size taken from a file on a drive
STATUS_MAX_BYTES = 65_536          # a status file longer than this is not read at all
FAMILY_MAX = 50                    # at most this many device folders are looked at for Everyone on the drive
SYSTEMS = ("Android", "Windows", "macOS")

_ISO = re.compile(r"\A([0-9]{4})-([0-9]{2})-([0-9]{2})T([0-9]{2}):([0-9]{2}):([0-9]{2})Z\Z")


def iso_seconds(text) -> int:
    """Seconds since 1970 for a time written as "2026-12-15T07:42:00Z", the one form every time on the drive has.

    0 for anything else: not text, another form (no "Z", a fraction, an offset, digits that are not 0-9), a date that
    does not exist (30 February, hour 24, second 60) or a year before 1970. The days are counted by arithmetic, not by
    a library, so every port can copy it exactly.
    """
    if not isinstance(text, str):
        return 0
    m = _ISO.match(text)
    if not m:
        return 0
    y, mo, d, h, mi, s = (int(g) for g in m.groups())
    if y < 1970 or not 1 <= mo <= 12 or h > 23 or mi > 59 or s > 59:
        return 0
    leap = y % 4 == 0 and (y % 100 != 0 or y % 400 == 0)
    if not 1 <= d <= (31, 29 if leap else 28, 31, 30, 31, 30, 31, 31, 30, 31, 30, 31)[mo - 1]:
        return 0
    y2 = y - 1 if mo <= 2 else y               # the year as if it began in March, so the leap day comes last
    era = y2 // 400
    yoe = y2 - era * 400
    doy = (153 * (mo - 3 if mo > 2 else mo + 9) + 2) // 5 + d - 1
    days = era * 146097 + yoe * 365 + yoe // 4 - yoe // 100 + doy - 719468
    return days * DAY_S + h * 3600 + mi * 60 + s


def _count(v) -> int:
    """A whole number from 0 to MAX_COUNT as a file on a drive gave it, else -1 (not known). true and false are not
    numbers, and neither is a number with a fraction."""
    return v if isinstance(v, int) and not isinstance(v, bool) and 0 <= v <= MAX_COUNT else -1


def index_totals(entries: Iterable[Dict], now_ms: int) -> Dict:
    """What a device's index holds, for its status file: {"files", "bytes", "recent"}.

    entries: the index's entries ({"size", "mtime", "damaged"}; other keys ignored). An entry counts when its size is
    a whole number from 0 to MAX_COUNT and it is not marked damaged (is_damaged). recent adds up the sizes of the
    entries made in the last RECENT_DAYS days by their own date (mtime a whole number, 0 <= now - mtime < RECENT_DAYS
    days): the rate this device adds files, which a first backup of years of photos does not distort.
    """
    files = size = recent = 0
    span = RECENT_DAYS * DAY_MS
    for e in entries:
        n = _count(e.get("size"))
        if n < 0 or is_damaged(e):
            continue
        files += 1
        size += n
        m = e.get("mtime")
        if isinstance(m, int) and not isinstance(m, bool) and 0 <= now_ms - m < span:
            recent += n
    return {"files": files, "bytes": size, "recent": recent}


def _folder_order(name: str):
    """Sorting device folders: A-Z read as a-z, then the name as written; both compared by UTF-16 code unit, which
    is what C# (ordinal) and Kotlin compare strings by."""
    low = "".join(chr(ord(c) + 32) if "A" <= c <= "Z" else c for c in name)
    return (low.encode("utf-16-be", "surrogatepass"), name.encode("utf-16-be", "surrogatepass"))


def family_rows(folders: Iterable[Dict], own: str, now_s: int) -> List[Dict]:
    """Everyone on the drive: one row per device folder, this device's own first, then by folder name.

    folders: {"folder": the folder's name under ROOT, "status": what its STATUS file held (parsed JSON), or None}.
    own: this device's folder name. A status file is a file on a drive, so it is only ever shown, never acted on,
    and only what is sound in it is used:
      device   its "device" when that is text with something other than spaces in it and no control character
               (below U+0020, or U+007F); else the folder name
      system   its "system" when it is one of SYSTEMS; else ""
      files, bytes, recent   whole numbers from 0 to MAX_COUNT; else -1 (not known)
      lastOk   iso_seconds of its "lastOk"; 0 when that is unknown or more than a day ahead of now
      days     whole days since lastOk; -1 when lastOk is 0
      late     days >= STALE_DAYS
      own      the folder is this device's
    """
    rows = []
    for f in folders:
        folder = f.get("folder") or ""
        st = f.get("status")
        if not isinstance(st, dict):
            st = {}
        device = st.get("device")
        if not (isinstance(device, str) and device.strip(" ") and not any(ord(c) < 32 or ord(c) == 127 for c in device)):
            device = folder
        system = st.get("system")
        last = iso_seconds(st.get("lastOk"))
        if last > now_s + DAY_S:
            last = 0
        days = max(0, now_s - last) // DAY_S if last else -1
        rows.append({"folder": folder, "device": device, "system": system if system in SYSTEMS else "",
                     "files": _count(st.get("files")), "bytes": _count(st.get("bytes")),
                     "recent": _count(st.get("recent")), "lastOk": last, "days": days,
                     "late": days >= STALE_DAYS, "own": folder == own})
    rows.sort(key=lambda r: (not r["own"],) + _folder_order(r["folder"]))
    return rows


def health_days(now_s: int, last_ok_s: Optional[int], since_s: Optional[int]) -> int:
    """Whole days since a backup last finished, or, when none has since it was turned on or given another drive,
    since then (the later of the two). 0 when neither is known, or the clock went backwards."""
    base = max(int(last_ok_s or 0), int(since_s or 0))
    if base <= 0 or now_s <= base:
        return 0
    return (now_s - base) // DAY_S


def backup_health(s: Dict) -> str:
    """The one answer the backup opens with: the first of these that applies. health_words has the words.

    s: on, drive (a drive is chosen), running, now, lastOk and since (seconds), waiting (files known to be waiting),
    wait (an auto_text code, or ""), damaged and lost (copies Check my backup found wrong since the person last
    pressed OK), cannot (files the last full run could not copy for a reason of their own: cannot_why). Any may be
    missing (None).
      off      Back up by itself is off, or no drive is chosen
      damaged  copies on the drive could not be read back correctly
      act      only the person can get it going again: wait is sign_in or full
      working  a backup, Make room or a check is running now
      late     no backup has finished for STALE_DAYS days or more (health_days)
      first    the first backup has not finished yet
      cannot   some files cannot be backed up (everything else may be safe)
      waiting  files are waiting, or the backup is waiting for something
      safe     everything is on the drive
    """
    if not s.get("on") or not s.get("drive"):
        return "off"
    if (s.get("damaged") or 0) > 0 or (s.get("lost") or 0) > 0:
        return "damaged"
    wait = s.get("wait") or ""
    if wait in ("sign_in", "full"):
        return "act"
    if s.get("running"):
        return "working"
    if health_days(s.get("now") or 0, s.get("lastOk"), s.get("since")) >= STALE_DAYS:
        return "late"
    if not s.get("lastOk"):
        return "first"
    if (s.get("cannot") or 0) > 0:
        return "cannot"
    if (s.get("waiting") or 0) > 0 or wait:
        return "waiting"
    return "safe"


def _n(n: int, one: str, many: str) -> str:
    return one if n == 1 else many.replace("{n}", str(n))


def _which(n: int, names, one: str, many: str) -> str:
    """Up to three of n files by name, in plain English: "a.jpg", "a.jpg and b.jpg", "a.jpg, b.jpg and c.jpg",
    "a.jpg, b.jpg, c.jpg and 2 more". With no names: one ("1 file") or many ("{n} files")."""
    shown = [str(x) for x in (names or [])][:max(0, min(3, n))]
    if not shown:
        return _n(n, one, many)
    more = n - len(shown)
    if more > 0:
        return ", ".join(shown) + (" and 1 more" if more == 1 else " and %d more" % more)
    return shown[0] if len(shown) == 1 else ", ".join(shown[:-1]) + " and " + shown[-1]


def as_of(when: str) -> str:
    """{when} after "as of": "today at 7:42" stays as it is, "on 1 December" loses its "on"."""
    when = when or ""
    return when[3:] if when.startswith("on ") else when


FAT32_REASON = "it is over 4 GB and the drive's format (FAT32) cannot hold it"   # SPEC.md "Reasons"
DENIED_REASON = "ARK Cleanup is not allowed to read it"


def cannot_why(reason: str) -> str:
    """Why a file a backup run tried cannot be backed up, as a code, from the reason the run gave it (SPEC.md
    "Reasons"): "fat32" (too big for the drive's format) or "denied" (the app may not read it). "" for every other
    reason (the drive stopped answering or would not accept it, the copy did not match, the file changed or is gone,
    the drive is full): those are the run's, and the next run tries again as usual."""
    return {FAT32_REASON: "fat32", DENIED_REASON: "denied"}.get(reason if isinstance(reason, str) else "", "")


def health_words(code: str, f: Dict) -> Dict:
    """The words for a backup_health code: {"headline", "sentence", "button"} ("" where there is none).

    f, all optional: device ("phone", "PC" or "Mac"), drive (its name), days (health_days), waiting and safe (file
    counts), when (how the app says when a backup last finished, such as "today at 7:42"; "" when none has), auto
    (the auto_text sentence for the wait code, "" when there is none), wait (the code itself), job ("backup", "room"
    or "check") and progress (the line the running job shows), damaged and lost (counts), names (file names of lost
    copies, the first three are shown), cannot (a count), why (cannot_why's code when every one of them has the same,
    else "") and cannotNames (their file names, the first three are shown). A name comes from a file on a drive or
    on the device: show it as text, never as markup.
    """
    drive = f.get("drive") or "the drive"
    device = f.get("device") or "device"
    when = f.get("when") or ""
    auto = f.get("auto") or ""
    wait = f.get("wait") or ""
    head = text = button = ""
    if code == "off":
        head = "Not backed up yet"
        text = "Choose a drive once. ARK Cleanup then keeps your photos and videos copied there by itself."
        button = "Set up backup"
    elif code == "damaged":
        lost, damaged = int(f.get("lost") or 0), int(f.get("damaged") or 0)
        head = "Some copies on " + drive + " are damaged"
        if lost > 0:
            names = [str(x) for x in (f.get("names") or [])][:3]
            which = ", ".join(names)
            more = lost - len(names)
            if names and more > 0:
                which += " and 1 more" if more == 1 else " and %d more" % more
            text = _n(lost, "1 file could not be read back correctly, and it is no longer on this ",
                      "{n} files could not be read back correctly, and they are no longer on this ") + device
            if which:
                text += ": " + which
            text += ". The drive may be wearing out. Copy your ARK Cleanup folder to a new drive soon."
        else:
            text = _n(damaged, "1 copy could not be read back correctly. The original is still on this ",
                      "{n} copies could not be read back correctly. The originals are still on this ") + device
            text += ", so nothing is lost. If it happens again, the drive may be wearing out."
        button = "OK"
    elif code == "act":
        named = f.get("drive") or "The drive"
        if wait == "full":
            head = named + " is full"
            text = "Free some room on it, or move to a bigger drive. The backup carries on from where it stopped."
        else:
            head = named + " needs you to sign in again"
            text = "The backup carries on as soon as you have signed in."
            button = "Sign in"
    elif code == "working":
        job = f.get("job") or "backup"
        head = {"room": "Making room now", "check": "Checking your backup"}.get(job, "Backing up now")
        text = f.get("progress") or {"room": "Making room…", "check": "Reading copies back from " + drive + "…"}.get(
            job, "Looking for new files…")
    elif code == "late":
        days = int(f.get("days") or 0)
        head = _n(days, "Not backed up for 1 day", "Not backed up for {n} days")
        text = auto or "The backup has not been able to run."
        if wait == "wait_drive":
            text += " Check that it is plugged in and switched on."
        text += " Anything new since then is only on this " + device + "."
        button = "Back up now"
    elif code == "first":
        head = "The first backup is not finished yet"
        text = auto or "It carries on by itself."
    elif code == "cannot":
        n = max(1, int(f.get("cannot") or 0))
        head = _n(n, "1 file cannot be backed up", "{n} files cannot be backed up")
        which = _which(n, f.get("cannotNames"), "1 file", "{n} files")
        why = f.get("why") or ""
        if why == "fat32":
            text = which + (" is" if n == 1 else " are") + " over 4 GB. The format of " + drive + \
                " (FAT32) cannot hold files that big."
        elif why == "denied":
            text = "ARK Cleanup is not allowed to read " + which + "."
        else:
            text = which + " could not be copied."
        if int(f.get("waiting") or 0) <= 0 and not wait:
            text += " Everything else is safe."
        if when:
            text += " Last backed up " + when + "."
    elif code == "waiting":
        n = int(f.get("waiting") or 0)
        if n > 0:
            head = _n(n, "1 new file is waiting", "{n} new files are waiting")
            text = auto or ("The next backup copies it." if n == 1 else "The next backup copies them.")
            if when:
                text += " Last backed up " + when + "."
        else:
            head = "Safe as of " + as_of(when) if when else "Waiting"
            text = auto
    elif code == "safe":
        n = int(f.get("safe") or 0)
        head = "Everything is safe"
        if n > 0:
            text = _n(n, "1 file is on ", "{n} files are on ") + drive + "."
        else:
            text = "Nothing needed copying yet."
        if when:
            text += " Last backed up " + when + "."
    return {"headline": head, "sentence": text, "button": button}


def family_line(row: Dict, device_word: str, size: str = "", when: str = "") -> str:
    """One row of Everyone on the drive, from a family_rows row: "Pixel 8 (this phone) · 4212 files · 38 GB · safe as
    of today at 7:42". device_word: "phone", "PC" or "Mac". size: the row's bytes as the app writes sizes ("" leaves
    it out). when: how the app says the row's lastOk ("" gives just "safe"; "on 1 December" gives "safe as of 1
    December", as_of). The dots are middle dots (U+00B7)."""
    out = row.get("device") or row.get("folder") or ""
    if row.get("own"):
        out += " (this " + device_word + ")"
    files = row.get("files")
    if isinstance(files, int) and files >= 0:
        out += " · 1 file" if files == 1 else " · %d files" % files
        if size:
            out += " · " + size
    if not row.get("lastOk"):
        out += " · no backup date yet"
    elif row.get("late"):
        out += " · " + _n(int(row.get("days") or 0), "not backed up for 1 day", "not backed up for {n} days")
    else:
        out += " · safe as of " + as_of(when) if when else " · safe"
    return out


def sound_remote(r) -> bool:
    """An index entry's "remote" names a file inside its device folder: text, not empty, with no "\\" or NUL character
    and no empty, "." or ".." segment (so no leading or doubled "/"), so there is no way up or out of the folder."""
    return (isinstance(r, str) and r != "" and "\\" not in r and "\x00" not in r
            and all(p not in ("", ".", "..") for p in r.split("/")))


_HEX64 = re.compile(r"\A[0-9a-fA-F]{64}\Z")


def check_candidates(entries: Iterable) -> List[Dict]:
    """The index entries Check my backup may read again, in index order, as check_pick takes them:
    {"id": the remote, "size", "checked"}. Left out: an entry that is not an object; one whose remote is not sound
    (sound_remote) or was named by an earlier entry (any earlier entry, even one left out); one whose size is not a
    whole number from 0 to MAX_COUNT; one whose sha256 is not 64 hex digits (0-9, a-f, A-F); one marked damaged
    (is_damaged). checked: the later of iso_seconds of its "checked" and of its "moved", in ms (0 when neither reads).
    """
    seen = set()
    out: List[Dict] = []
    for e in entries:
        if not isinstance(e, dict):
            continue
        r = e.get("remote")
        if not sound_remote(r):
            continue
        if r in seen:
            continue
        seen.add(r)
        size, digest = _count(e.get("size")), e.get("sha256")
        if size < 0 or not (isinstance(digest, str) and _HEX64.match(digest)) or is_damaged(e):
            continue
        out.append({"id": r, "size": size,
                    "checked": max(iso_seconds(e.get("checked")), iso_seconds(e.get("moved"))) * 1000})
    return out


def check_pick(entries: Iterable[Dict], now_ms: int, max_files: int = CHECK_FILES, max_bytes: int = CHECK_BYTES) -> List[str]:
    """Which copies on the drive Check my backup reads again now: those left alone longest first (same time: by id).

    entries: {"id", "size", "checked"}: checked is when (ms since 1970) the copy was last read back and found right:
    the later of the index entry's "checked" and "moved", 0 when neither can be read. Left out: a copy checked within
    the last CHECK_REST_DAYS days (0 <= now - checked < that). Taken until there are max_files of them or their sizes
    add up to max_bytes (the entry that crosses that line is included, so a file bigger than the line still gets
    its turn).
    """
    rest = CHECK_REST_DAYS * DAY_MS
    order = sorted((e for e in entries if not 0 <= now_ms - e["checked"] < rest), key=lambda e: (e["checked"], e["id"]))
    out: List[str] = []
    got = 0
    for e in order:
        if len(out) >= max_files or got >= max_bytes:
            break
        out.append(e["id"])
        got += int(e["size"])
    return out


def check_text(checked: int, bad: int, drive: str, skipped: int, copies: int) -> str:
    """What Check my backup says when it has finished. checked: copies read back; bad: those that read wrong; skipped:
    copies it picked but could not look at just now (they come first again next time); copies: how many copies the
    index holds (check_candidates), or -1 when the index is on the drive but cannot be read. "Every copy ... was
    checked" is said only when there are copies and none was due: never for an index that is missing or unreadable."""
    drive = drive or "the drive"
    if checked <= 0:
        if skipped > 0:
            return "Could not check the copies on " + drive + " just now. ARK Cleanup tries again later."
        if copies < 0:
            return "ARK Cleanup could not read the list of copies on " + drive + ", so nothing was checked."
        if copies == 0:
            return "ARK Cleanup found no copies on " + drive + " to check."
        return "Every copy on " + drive + " was checked in the last %d days." % CHECK_REST_DAYS
    out = _n(checked, "Checked 1 copy on ", "Checked {n} copies on ") + drive + "."
    if bad <= 0:
        out += " It is intact." if checked == 1 else " All of them are intact."
    else:
        out += _n(bad, " 1 could not be read back correctly.", " {n} could not be read back correctly.")
    if skipped > 0:
        out += _n(skipped, " 1 more could not be checked just now.", " {n} more could not be checked just now.")
    return out


def damaged_name(name: str, n: int = 1) -> str:
    """Where a copy that reads wrong is put aside, next to its place, so a good copy can take its name: "clip.mp4" ->
    "clip (damaged).mp4", then "clip (damaged 2).mp4"; "README" -> "README (damaged)"; a leading dot is no extension."""
    tag = " (damaged)" if n <= 1 else " (damaged %d)" % n
    dot = name.rfind(".")
    return name[:dot] + tag + name[dot:] if dot > 0 else name + tag


def runway(free: int, recent: int, drive: str = "") -> Dict:
    """How long the drive's room will last at the rate files were added lately: {"days", "tight", "text"}.

    free: the drive's free bytes (below 0: it does not say). recent: the bytes added in the last RECENT_DAYS days by
    everyone who backs up to it (the sum of their status files' "recent"). days = free x RECENT_DAYS / recent, whole
    days, at most 36500; -1 with no text when it cannot be said (free unknown, or nothing added lately). tight: under
    60 days, which the apps show as a caution.
    """
    if free < 0 or recent <= 0:
        return {"days": -1, "tight": False, "text": ""}
    days = min(36500, free * RECENT_DAYS // recent)
    drive = drive or "The drive"
    if days < 1:
        text = drive + " is almost full."
    elif days < 14:
        text = drive + " is almost full: room for about " + _n(days, "1 more day", "{n} more days") + " of new files."
    elif days < 60:
        text = drive + " is filling up: room for about %d more weeks of new files." % (days // 7)
    elif days < 730:
        text = drive + " has room for about %d more months of new files." % (days // 30)
    elif days < 3650:
        text = drive + " has room for about %d more years of new files." % (days // 365)
    else:
        text = drive + " has room for more than 10 years of new files."
    return {"days": days, "tight": days < 60, "text": text}


def nudge_due(now_s: int, last_nudge_s: Optional[int], health: str) -> bool:
    """May the app remind the person now (a notification on a phone)? Only when the backup needs them (health late,
    act or damaged), and at most once in NUDGE_DAYS days. Never reminded yet, or a clock that went backwards: yes."""
    if health not in ("late", "act", "damaged"):
        return False
    if not last_nudge_s or now_s < last_nudge_s:
        return True
    return now_s - last_nudge_s >= NUDGE_DAYS * DAY_S


_README_LINES = (
    README_FIRST,
    "========================",
    "",
    "This folder holds the files that ARK Cleanup copied from your phones and",
    "computers. Please do not rename, move or delete anything inside it.",
    "",
    "What is in this folder",
    "----------------------",
    "Each phone or computer has a folder here with its own name. Inside it,",
    "every file keeps its name and its place: a photo from Pictures is in",
    "Pictures. (A few characters that drives cannot store are written as _.)",
    "They are ordinary files. You can open any photo, video or document",
    "straight from this drive, on any computer, without ARK Cleanup.",
    "",
    "To get your files back",
    "----------------------",
    "With ARK Cleanup: open the app on your phone or computer, choose Bring",
    "everything back, and choose this drive. Files go back where they were.",
    "Nothing that is already there is replaced.",
    "",
    "Without ARK Cleanup: copy the folders you want from this drive to your",
    "phone or computer.",
    "",
    "A new phone or computer",
    "-----------------------",
    "Install ARK Cleanup on it, choose Bring everything back, and choose this",
    "drive. Then turn on Back up by itself there too.",
    "",
    "A bigger drive",
    "--------------",
    "Copy this whole \"ARK Cleanup\" folder to the new drive. Then choose the",
    "new drive in the app. ARK Cleanup finds what is already there and copies",
    "only what is new.",
    "",
    "One drive is not enough for what you cannot replace",
    "---------------------------------------------------",
    "A drive can fail, get lost or be stolen. For photos and papers that",
    "matter, keep a second copy of this folder on another drive, in another",
    "place, and bring it up to date every few months.",
    "",
    "The hidden files",
    "----------------",
    "Files here whose names start with \".ark\" are the app's own notes: which",
    "files it copied, and when. Leave them where they are.",
    "",
    "ARK Cleanup is free: https://github.com/ir-dev/ark-cleanup-backup",
)


def readme_text() -> str:
    """What README says, the same from every app: plain ASCII with CR LF line ends, so the oldest Notepad shows it
    right. readme_due says when an app writes it."""
    return "\r\n".join(_README_LINES) + "\r\n"


# The SHA-256 (hex, lower case) of every README text an earlier version of the apps wrote. Only a file that is exactly
# one of these is replaced by the current text. None yet: this text is the first.
README_OLD: tuple = ()


def readme_due(sha256: Optional[str]) -> bool:
    """Should the app write README now? sha256: the hex SHA-256 of the file the drive holds under that name, None when
    it has none. Yes when it has none, or holds exactly a text an earlier version wrote (README_OLD, any case of
    hex). Anything else is left alone: the current text, a text a newer version wrote, or a file the family made or
    added notes to (one longer than 64 KiB is never read, and is left alone too)."""
    if sha256 is None:
        return True
    return isinstance(sha256, str) and sha256.lower() in README_OLD
